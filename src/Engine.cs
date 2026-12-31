using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Autodesk.AutoCAD.ApplicationServices;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.EditorInput;
using AcApp = Autodesk.AutoCAD.ApplicationServices.Core.Application;

namespace OFluid
{
    /// <summary>Per-drawing configuration stored in the Named Objects Dictionary (never mutates INSUNITS).</summary>
    public static class DrawingConfig
    {
        const string Key = "OFLUID_CFG";

        public static DrawingUnit DetectFromDb(Database db)
        {
            try
            {
                return db.Insunits switch
                {
                    UnitsValue.Meters => DrawingUnit.Meters,
                    UnitsValue.Centimeters => DrawingUnit.Centimeters,
                    _ => DrawingUnit.Millimeters,
                };
            }
            catch { return DrawingUnit.Millimeters; }
        }

        public static DrawingUnit GetUnit(Database db, Transaction tr)
        {
            if (TryRead(db, tr, out string unitMode, out _))
                return UnitScale.Parse(unitMode, DetectFromDb(db));
            return DetectFromDb(db);
        }

        public static void EnsureSaved(Database db, Transaction tr)
        {
            if (!TryRead(db, tr, out _, out _))
                Save(db, tr, "Auto", Settings.Current.PlotScale > 0 ? Settings.Current.PlotScale : 100);
        }

        public static double GetPlotScale(Database db, Transaction tr)
        {
            if (TryRead(db, tr, out _, out double ps) && ps > 0) return ps;
            return Settings.Current.PlotScale > 0 ? Settings.Current.PlotScale : 100;
        }

        public static bool TryRead(Database db, Transaction tr, out string unitMode, out double plotScale)
        {
            unitMode = "Auto";
            plotScale = 0;
            try
            {
                var nod = (DBDictionary)tr.GetObject(db.NamedObjectsDictionaryId, OpenMode.ForRead);
                if (!nod.Contains(Key)) return false;
                var xr = (Xrecord)tr.GetObject(nod.GetAt(Key), OpenMode.ForRead);
                using var rb = xr.Data;
                if (rb == null) return false;
                var arr = rb.AsArray();
                if (arr.Length > 0 && arr[0].Value is string u) unitMode = u;
                if (arr.Length > 1) plotScale = Convert.ToDouble(arr[1].Value, CultureInfo.InvariantCulture);
                return true;
            }
            catch { return false; }
        }

        public static void Save(Database db, Transaction tr, string unitMode, double plotScale)
        {
            var nod = (DBDictionary)tr.GetObject(db.NamedObjectsDictionaryId, OpenMode.ForWrite);
            Xrecord xr;
            if (nod.Contains(Key)) xr = (Xrecord)tr.GetObject(nod.GetAt(Key), OpenMode.ForWrite);
            else
            {
                xr = new Xrecord();
                nod.SetAt(Key, xr);
                tr.AddNewlyCreatedDBObject(xr, true);
            }
            xr.Data = new ResultBuffer(
                new TypedValue((int)DxfCode.Text, unitMode ?? "Auto"),
                new TypedValue((int)DxfCode.Real, plotScale > 0 ? plotScale : 100));
        }
    }

    /// <summary>Incremental cache of OFluid entity ObjectIds per drawing to avoid full ModelSpace scans.</summary>
    public sealed class DbCache
    {
        public bool Ready;
        public readonly HashSet<ObjectId> Paths = new();
        public readonly Dictionary<string, List<ObjectId>> Gens = new(StringComparer.OrdinalIgnoreCase);
        public readonly Dictionary<ObjectId, HashSet<ObjectId>> GraphAdj = new();

        public void AddGen(string owner, ObjectId id)
        {
            if (string.IsNullOrEmpty(owner) || id.IsNull) return;
            if (!Gens.TryGetValue(owner, out var list)) Gens[owner] = list = new List<ObjectId>();
            if (!list.Contains(id)) list.Add(id);
        }

        public void Clear()
        {
            Ready = false;
            Paths.Clear();
            Gens.Clear();
            GraphAdj.Clear();
        }
    }

    /// <summary>
    /// Keeps the drawing smart: watches OFluid runs (centrelines). When a run is moved, copied,
    /// stretched, grip-edited, mirrored, rotated, erased or un-erased, its outlines, fittings,
    /// insulation and tag are rebuilt cleanly — with full Undo/Redo safety and cached indexing.
    /// </summary>
    public static class Engine
    {
        static readonly HashSet<ObjectId> Pending = new();
        static readonly Dictionary<Database, HashSet<string>> ErasedRuns = new();
        static readonly Dictionary<ObjectId, HashSet<ObjectId>> Related = new();
        static readonly Dictionary<ObjectId, List<Pt2>> LastPtsMm = new();
        static readonly Dictionary<Database, DbCache> Caches = new();
        static readonly HashSet<Database> Hooked = new();
        static readonly List<(Database db, string owner, string role)> ErasedEvents = new();
        static readonly List<ObjectId> CopiedGens = new();
        static readonly HashSet<Database> NeedsCacheInvalidation = new();
        static bool _busy;
        static bool _undoing;
        static string _activeCmd = "";

        static readonly HashSet<string> UndoCmds = new(StringComparer.OrdinalIgnoreCase)
            { "U", "UNDO", "REDO", "MREDO", "OOPS" };

        class GenGrips : GripOverrule
        {
            public override bool IsApplicable(Autodesk.AutoCAD.Runtime.RXObject o)
            {
                try { return o is Entity e && !RunData.IsPath(e) && RunData.GenOwner(e) != null; } catch { return false; }
            }
            static bool Hide(Entity e) { try { return !RunData.IsPath(e) && RunData.GenOwner(e) != null; } catch { return false; } }
            public override void GetGripPoints(Entity entity, GripDataCollection grips, double curViewUnitSize, int gripSize, Autodesk.AutoCAD.Geometry.Vector3d curViewDir, GetGripPointsFlags bitFlags)
            {
                if (!Hide(entity)) base.GetGripPoints(entity, grips, curViewUnitSize, gripSize, curViewDir, bitFlags);
            }
            public override void GetGripPoints(Entity entity, Autodesk.AutoCAD.Geometry.Point3dCollection gripPoints, Autodesk.AutoCAD.Geometry.IntegerCollection snapModes, Autodesk.AutoCAD.Geometry.IntegerCollection geometryIds)
            {
                if (!Hide(entity)) base.GetGripPoints(entity, gripPoints, snapModes, geometryIds);
            }
        }
        static GenGrips _grips;

        public static void Init()
        {
            try
            {
                _grips = new GenGrips();
                _grips.SetXDataFilter(RunData.App);
                Autodesk.AutoCAD.Runtime.Overrule.AddOverrule(Autodesk.AutoCAD.Runtime.RXObject.GetClass(typeof(Entity)), _grips, true);
                Autodesk.AutoCAD.Runtime.Overrule.Overruling = true;
            }
            catch (Exception ex) { Log.Write("grip overrule: " + ex.Message); }
            foreach (Document d in AcApp.DocumentManager) Hook(d);
            AcApp.DocumentManager.DocumentCreated += (s, e) => Hook(e.Document);
            AcApp.DocumentManager.DocumentToBeDestroyed += (s, e) => Cleanup(e.Document?.Database);
            AcApp.Idle += (s, e) =>
            {
                var doc = AcApp.DocumentManager.MdiActiveDocument;
                if (doc != null && string.IsNullOrEmpty(doc.CommandInProgress)) Process(doc);
            };
        }

        static void Cleanup(Database db)
        {
            if (db == null) return;
            Hooked.Remove(db);
            Caches.Remove(db);
            ErasedRuns.Remove(db);
            NeedsCacheInvalidation.Remove(db);
            ErasedEvents.RemoveAll(x => x.db == db);
            CopiedGens.RemoveAll(x => x.IsNull || x.Database == db);
            foreach (var id in Pending.Where(i => i.IsNull || i.Database == db).ToList()) Pending.Remove(id);
            foreach (var id in Related.Keys.Where(i => i.IsNull || i.Database == db).ToList()) Related.Remove(id);
            foreach (var id in LastPtsMm.Keys.Where(i => i.IsNull || i.Database == db).ToList()) LastPtsMm.Remove(id);
            foreach (var id in Generator.GensOf.Keys.Where(i => i.IsNull || i.Database == db).ToList()) Generator.GensOf.Remove(id);
            foreach (var id in Generator.TagOf.Keys.Where(i => i.IsNull || i.Database == db).ToList()) Generator.TagOf.Remove(id);
        }

        static void Hook(Document doc)
        {
            if (doc == null) return;
            var db = doc.Database;
            if (Hooked.Add(db))
            {
                db.ObjectModified += OnChanged;
                db.ObjectAppended += OnChanged;
                db.ObjectErased += OnErased;
            }
            doc.Editor.SelectionAdded += OnSelectionAdded;
            doc.CommandWillStart += (s, e) =>
            {
                _activeCmd = (e.GlobalCommandName ?? "").Trim();
                if (UndoCmds.Contains(_activeCmd)) _undoing = true;
            };
            doc.CommandEnded += (s, e) => FinishCommand(doc);
            doc.CommandCancelled += (s, e) => FinishCommand(doc);
            doc.CommandFailed += (s, e) => FinishCommand(doc);
        }

        static void FinishCommand(Document doc)
        {
            bool wasUndo = _undoing;
            _undoing = false;
            _activeCmd = "";
            if (wasUndo && doc?.Database != null)
            {
                InvalidateCache(doc.Database);
                foreach (var id in Pending.Where(i => i.Database == doc.Database).ToList()) Pending.Remove(id);
                ErasedEvents.RemoveAll(x => x.db == doc.Database);
                CopiedGens.RemoveAll(x => x.Database == doc.Database);
                if (ErasedRuns.TryGetValue(doc.Database, out var set)) set.Clear();
                return;
            }
            Process(doc);
        }

        public static DbCache GetCache(Database db, Transaction tr)
        {
            if (!Caches.TryGetValue(db, out var cache)) Caches[db] = cache = new DbCache();
            if (NeedsCacheInvalidation.Remove(db)) cache.Clear();
            if (cache.Ready) return cache;

            cache.Clear();
            var bt = (BlockTable)tr.GetObject(db.BlockTableId, OpenMode.ForRead);
            var ms = (BlockTableRecord)tr.GetObject(bt[BlockTableRecord.ModelSpace], OpenMode.ForRead);
            foreach (ObjectId id in ms)
            {
                if (id.IsNull || id.IsErased) continue;
                var cls = id.ObjectClass.DxfName;
                if (cls != "LWPOLYLINE" && cls != "INSERT" && cls != "MTEXT" && cls != "MULTILEADER") continue;
                var o = tr.GetObject(id, OpenMode.ForRead);
                var owner = RunData.GenOwner(o);
                if (owner != null) { cache.AddGen(owner, id); continue; }
                if (o is Polyline && RunData.IsPath(o)) cache.Paths.Add(id);
            }
            cache.Ready = true;
            foreach (var kv in cache.Gens)
            {
                if (db.TryGetObjectId(new Handle(Convert.ToInt64(kv.Key, 16)), out var rid))
                    Generator.GensOf[rid] = new List<ObjectId>(kv.Value);
            }
            // Build read-only connection graph on cache load / drawing reopen so the first edit rebuilds neighbours immediately.
            try
            {
                double mmPerUnit = UnitScale.MmPerUnit(DrawingConfig.GetUnit(db, tr));
                var byHandle = new Dictionary<string, ObjectId>(StringComparer.OrdinalIgnoreCase);
                var gRuns = new List<GraphRun>();
                foreach (var id in cache.Paths)
                {
                    if (id.IsNull || id.IsErased) continue;
                    if (tr.GetObject(id, OpenMode.ForRead) is not Polyline pl || pl.NumberOfVertices < 2) continue;
                    var data = RunData.Read(pl);
                    if (data == null) continue;
                    var dims = Catalog.Resolve(Catalog.Get(data.FamilyId), data.SizeKey);
                    var pts = new List<Pt2>(pl.NumberOfVertices);
                    for (int i = 0; i < pl.NumberOfVertices; i++)
                    {
                        var v = pl.GetPoint2dAt(i);
                        var p2 = new Pt2(v.X * mmPerUnit, v.Y * mmPerUnit);
                        if (pts.Count == 0 || pts[pts.Count - 1].DistTo(p2) > 1e-3) pts.Add(p2);
                    }
                    if (pts.Count < 2) continue;
                    bool isDuct = dims?.Fam.IsDuct ?? false;
                    double? centerMm = data.Elevation.HasValue && dims != null
                        ? LevelModel.ToCenterMm(data.Elevation.Value, LevelModel.NormalizeRef(data.ElevRef, isDuct), dims.H, dims.WallMm)
                        : null;
                    string hs = pl.Handle.ToString();
                    byHandle[hs] = id;
                    if (!LastPtsMm.ContainsKey(id)) LastPtsMm[id] = pts;
                    gRuns.Add(new GraphRun
                    {
                        Id = hs,
                        HandleVal = (ulong)pl.Handle.Value,
                        FamilyId = data.FamilyId ?? "",
                        IsDuct = isDuct,
                        IsRect = dims?.Fam.IsRect ?? false,
                        SizeKey = data.SizeKey ?? "",
                        WidthMm = dims?.W ?? 0,
                        HeightMm = dims?.H ?? 0,
                        System = data.System ?? "",
                        Discipline = Systems.Get(data.System).Discipline,
                        CenterElevMm = centerMm,
                        InsulationMm = data.InsulationMm,
                        IsFlex = data.IsFlex,
                        StartEvt = data.StartEvt,
                        EndEvt = data.EndEvt,
                        PtsMm = pts,
                        VertTeeDistsMm = data.Tees.Select(t => t.Dist).ToList(),
                    });
                }
                if (gRuns.Count > 0)
                {
                    var graph = RunGraph.Build(gRuns, Generator.TolMm, includeConflicts: false);
                    foreach (var kv in graph.Adjacency)
                    {
                        if (!byHandle.TryGetValue(kv.Key, out var srcId)) continue;
                        var set = new HashSet<ObjectId>();
                        foreach (var nh in kv.Value)
                            if (byHandle.TryGetValue(nh, out var nid)) set.Add(nid);
                        cache.GraphAdj[srcId] = set;
                        if (!Related.TryGetValue(srcId, out var existing)) Related[srcId] = new HashSet<ObjectId>(set);
                        else foreach (var nid in set) existing.Add(nid);
                    }
                }
            }
            catch (Exception ex) { Log.Write("cache graph: " + ex.Message); }
            return cache;
        }

        public static void InvalidateCache(Database db)
        {
            if (db == null) return;
            if (Caches.TryGetValue(db, out var cache)) cache.Clear();
            NeedsCacheInvalidation.Add(db);
            foreach (var id in LastPtsMm.Keys.Where(i => i.Database == db).ToList()) LastPtsMm.Remove(id);
        }

        public static void RecordLastPts(ObjectId id, List<Pt2> ptsMm)
        {
            if (!id.IsNull && ptsMm != null) LastPtsMm[id] = ptsMm;
        }

        public static void ForgetLastPts(ObjectId id)
        {
            if (!id.IsNull) LastPtsMm.Remove(id);
        }

        public static void Suppress(Action act)
        {
            bool prev = _busy;
            _busy = true;
            try { act(); }
            finally { _busy = prev; }
        }

        static bool IsUndoingObj(DBObject o)
        {
            try { return o.IsUndoing; } catch { return false; }
        }

        static void OnChanged(object sender, ObjectEventArgs e)
        {
            if (_busy || _undoing) return;
            try
            {
                var o = e.DBObject;
                if (o == null || IsUndoingObj(o)) return;
                var db = o.Database;
                if (RunData.IsPath(o))
                {
                    Pending.Add(o.ObjectId);
                    if (Caches.TryGetValue(db, out var cache) && cache.Ready) cache.Paths.Add(o.ObjectId);
                }
                else
                {
                    var owner = RunData.GenOwner(o);
                    if (owner != null)
                    {
                        if (o.IsNewObject) CopiedGens.Add(o.ObjectId);
                        else if (Caches.TryGetValue(db, out var cache) && cache.Ready) cache.AddGen(owner, o.ObjectId);
                    }
                }
            }
            catch { }
        }

        static void OnErased(object sender, ObjectErasedEventArgs e)
        {
            if (_busy || _undoing) return;
            try
            {
                var o = e.DBObject;
                if (o == null || IsUndoingObj(o)) return;
                var id = o.ObjectId;
                var db = id.Database;
                if (!RunData.IsPath(o))
                {
                    if (!e.Erased) return;
                    var owner = RunData.GenOwner(o);
                    if (owner == null) return;
                    var role = RunData.GenRole(o) ?? "";
                    if (role.Contains('@') || role == "TAG") ErasedEvents.Add((db, owner, role));
                    return;
                }
                if (e.Erased)
                {
                    if (Caches.TryGetValue(db, out var cache) && cache.Ready) cache.Paths.Remove(id);
                    if (!ErasedRuns.TryGetValue(db, out var set)) ErasedRuns[db] = set = new HashSet<string>();
                    set.Add(o.Handle.ToString());
                    if (Related.TryGetValue(id, out var rel)) foreach (var r in rel) Pending.Add(r);
                }
                else
                {
                    if (Caches.TryGetValue(db, out var cache) && cache.Ready) cache.Paths.Add(id);
                    Pending.Add(id);
                }
            }
            catch { }
        }

        static bool IsLayerLocked(Transaction tr, Entity e)
        {
            try
            {
                var lr = (LayerTableRecord)tr.GetObject(e.LayerId, OpenMode.ForRead);
                return lr.IsLocked;
            }
            catch { return false; }
        }

        /// <summary>
        /// Picking any generated outline selects its full run for MOVE/COPY/ROTATE/MIRROR/ERASE.
        /// Skips expansion during STRETCH so stretching one end does not drag the entire run.
        /// </summary>
        static void OnSelectionAdded(object sender, SelectionAddedEventArgs e)
        {
            if (_busy || _undoing || e.AddedObjects == null || e.AddedObjects.Count == 0) return;
            try
            {
                var doc = AcApp.DocumentManager.MdiActiveDocument;
                string cmd = (doc?.CommandInProgress ?? _activeCmd ?? "").ToUpperInvariant();
                if (cmd.Contains("STRETCH") || cmd.Contains("GRIP_STRETCH")) return;

                var have = new HashSet<ObjectId>(e.Selection.GetObjectIds());
                foreach (var id in e.AddedObjects.GetObjectIds()) have.Add(id);
                var db = e.AddedObjects[0].ObjectId.Database;
                var add = new List<ObjectId>();
                var runs = new HashSet<ObjectId>();
                using var tr = db.TransactionManager.StartOpenCloseTransaction();
                foreach (var id in e.AddedObjects.GetObjectIds())
                {
                    if (id.IsNull || id.IsErased) continue;
                    var cls = id.ObjectClass.DxfName;
                    if (cls != "LWPOLYLINE") continue;
                    var o = tr.GetObject(id, OpenMode.ForRead) as Entity;
                    if (o == null || IsLayerLocked(tr, o)) continue;
                    if (RunData.IsPath(o)) { runs.Add(id); continue; }
                    var h = RunData.GenOwner(o);
                    if (h == null) continue;
                    if (db.TryGetObjectId(new Handle(Convert.ToInt64(h, 16)), out var rid) && !rid.IsErased)
                    {
                        var pe = tr.GetObject(rid, OpenMode.ForRead) as Entity;
                        if (pe != null && !IsLayerLocked(tr, pe)) runs.Add(rid);
                    }
                }
                if (runs.Count > 0) GetCache(db, tr);
                foreach (var rid in runs)
                {
                    if (have.Add(rid)) add.Add(rid);
                    if (Generator.GensOf.TryGetValue(rid, out var gens))
                        foreach (var g in gens) if (!g.IsNull && !g.IsErased && have.Add(g)) add.Add(g);
                }
                tr.Commit();
                foreach (var rid in add) e.Add(new SelectedObject(rid, SelectionMethod.NonGraphical, IntPtr.Zero));
            }
            catch { }
        }

        public static void Enqueue(ObjectId id) { if (!id.IsNull) Pending.Add(id); }

        /// <summary>Rebuild all runs of the drawing and remove orphans.</summary>
        public static void RegenAll(Document doc)
        {
            using (doc.LockDocument())
            using (var tr = doc.Database.TransactionManager.StartTransaction())
            {
                InvalidateCache(doc.Database);
                var b = new Batch(doc.Database, tr);
                foreach (var p in b.Paths) Pending.Add(p.Id);
                foreach (var h in b.Gens.Keys.ToList())
                    if (!b.Paths.Any(p => p.H.ToString() == h)) b.EraseGens(h);
                tr.Commit();
            }
            Process(doc, force: true);
        }

        static ObjectId ApplyErasedEvent(Database db, Transaction tr, string owner, string role)
        {
            try
            {
                if (!db.TryGetObjectId(new Handle(Convert.ToInt64(owner, 16)), out var rid) || rid.IsErased) return ObjectId.Null;
                var ent = tr.GetObject(rid, OpenMode.ForRead) as Polyline;
                if (ent == null || IsLayerLocked(tr, ent)) return ObjectId.Null;
                var d = RunData.Read(ent);
                if (d == null) return ObjectId.Null;
                ent.UpgradeOpen();
                int at = role.IndexOf('@');
                string kind = at < 0 ? role : role.Substring(0, at);
                string arg = at < 0 ? "" : role.Substring(at + 1);
                double.TryParse(arg, NumberStyles.Float, CultureInfo.InvariantCulture, out double v);
                if (kind.StartsWith("VALVE:", StringComparison.OrdinalIgnoreCase)) kind = "VALVE";
                switch (kind)
                {
                    case "TAG": d.Tag = false; break;
                    case "ELBOW-UP": case "ELBOW-DOWN": case "RISER": case "CAP":
                        if (arg == "0") { d.StartEvt = VEvt.None; d.StartRiseM = 0; }
                        else { d.EndEvt = VEvt.None; d.EndRiseM = 0; }
                        break;
                    case "TEE-UP": case "TEE-DOWN":
                        d.Tees.RemoveAll(t => Math.Abs(t.Dist - v) < 0.8); break;
                    case "VALVE":
                        d.Valves.RemoveAll(x => Math.Abs(x.Dist - v) < 0.8); break;
                    default: return ObjectId.Null;
                }
                d.Write(ent);
                return rid;
            }
            catch { return ObjectId.Null; }
        }

        static void ReprojectRunEvents(Transaction tr, PathInfo p, double mmPerUnit)
        {
            if (!LastPtsMm.TryGetValue(p.Id, out var oldPts) || oldPts == null || oldPts.Count < 2) return;
            if (p.Data.Tees.Count == 0 && p.Data.Valves.Count == 0) return;
            var newPts = p.Pts.Select(pt => new Pt2(pt.X * mmPerUnit, pt.Y * mmPerUnit)).ToList();
            bool changed = false;
            foreach (var t in p.Data.Tees)
            {
                double nd = GeometryMath.ReprojectDist(oldPts, newPts, t.Dist);
                if (Math.Abs(nd - t.Dist) > 0.2) { t.Dist = nd; changed = true; }
            }
            foreach (var v in p.Data.Valves)
            {
                double nd = GeometryMath.ReprojectDist(oldPts, newPts, v.Dist);
                if (Math.Abs(nd - v.Dist) > 0.2) { v.Dist = nd; changed = true; }
            }
            if (!changed) return;
            var ent = (Entity)tr.GetObject(p.Id, OpenMode.ForRead);
            if (IsLayerLocked(tr, ent)) return;
            ent.UpgradeOpen();
            p.Data.Write(ent);
        }

        public static void Process(Document doc, bool force = false)
        {
            if (_busy || _undoing || doc == null) return;
            var db = doc.Database;
            ErasedRuns.TryGetValue(db, out var erased);
            var mine = Pending.Where(i => i.Database == db).ToList();
            var edits = ErasedEvents.Where(x => x.db == db).ToList();
            ErasedEvents.RemoveAll(x => x.db == db);
            var copies = CopiedGens.Where(x => x.Database == db).ToList();
            CopiedGens.RemoveAll(x => x.Database == db);
            if (!force && mine.Count == 0 && edits.Count == 0 && copies.Count == 0 && (erased == null || erased.Count == 0)) return;
            _busy = true;
            var messages = new List<string>();
            try
            {
                using (doc.LockDocument())
                using (var tr = db.TransactionManager.StartTransaction())
                {
                    foreach (var cid in copies)
                    {
                        if (cid.IsNull || cid.IsErased) continue;
                        try
                        {
                            var ce = tr.GetObject(cid, OpenMode.ForRead) as Entity;
                            if (ce != null && !IsLayerLocked(tr, ce)) { ce.UpgradeOpen(); ce.Erase(); }
                        }
                        catch { }
                    }
                    foreach (var ed in edits)
                    {
                        var rid = ApplyErasedEvent(db, tr, ed.owner, ed.role);
                        if (!rid.IsNull) mine.Add(rid);
                    }
                    var b = new Batch(db, tr);
                    double mmPerUnit = UnitScale.MmPerUnit(b.Unit);
                    if (erased != null)
                    {
                        foreach (var h in erased) if (!b.Paths.Any(p => p.H.ToString() == h)) b.EraseGens(h);
                        erased.Clear();
                    }
                    var queue = new Queue<ObjectId>();
                    var seen = new HashSet<ObjectId>();
                    foreach (var id in mine)
                    {
                        if (seen.Add(id)) queue.Enqueue(id);
                        if (Related.TryGetValue(id, out var old)) foreach (var r in old) if (seen.Add(r)) queue.Enqueue(r);
                    }
                    while (queue.Count > 0)
                    {
                        var id = queue.Dequeue();
                        var p = b.Find(id);
                        if (p == null) { Related.Remove(id); LastPtsMm.Remove(id); continue; }
                        try
                        {
                            ReprojectRunEvents(tr, p, mmPerUnit);
                            var rel = Generator.Regen(b, p);
                            Related[id] = rel;
                            LastPtsMm[id] = p.Pts.Select(pt => new Pt2(pt.X * mmPerUnit, pt.Y * mmPerUnit)).ToList();
                            foreach (var r in rel) if (seen.Add(r)) queue.Enqueue(r);
                        }
                        catch (Exception runEx)
                        {
                            messages.Add($"OFluid: run {p.H} failed to rebuild - {runEx.Message}");
                            Log.Write($"regen {p.H}: " + runEx);
                        }
                    }
                    messages.AddRange(b.Messages.Distinct());
                    tr.Commit();
                }
            }
            catch (Exception ex)
            {
                messages.Add("OFluid: update failed - " + ex.Message);
                Log.Write("process: " + ex);
            }
            finally
            {
                foreach (var id in mine) Pending.Remove(id);
                _busy = false;
            }
            if (messages.Count > 0)
                foreach (var m in messages) doc.Editor.WriteMessage("\n" + m);
        }
    }
}
