using System;
using System.Collections.Generic;
using System.Linq;
using Autodesk.AutoCAD.ApplicationServices;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.EditorInput;
using AcApp = Autodesk.AutoCAD.ApplicationServices.Core.Application;

namespace OFluid
{
    /// <summary>
    /// Keeps the drawing "smart": watches every OFluid run (centreline). When a run is
    /// moved, copied, stretched, grip-edited, mirrored, rotated, erased or un-erased,
    /// its pipe/duct outlines, fittings and tag are rebuilt at the end of the command,
    /// together with every run connected to it (so tees, elbows and reducers follow).
    /// </summary>
    public static class Engine
    {
        static readonly HashSet<ObjectId> Pending = new();
        static readonly Dictionary<Database, HashSet<string>> ErasedRuns = new();
        static readonly Dictionary<ObjectId, HashSet<ObjectId>> Related = new();
        static readonly HashSet<Database> Hooked = new();
        /// <summary>Generated pieces the user erased that carry an event (rise/drop, valve, tag): the run is edited to match.</summary>
        static readonly List<(Database db, string owner, string role)> ErasedEvents = new();
        static bool _busy;

        /// <summary>Generated objects have no grips: the run is edited by its path grips only.</summary>
        class GenGrips : GripOverrule
        {
            public override bool IsApplicable(Autodesk.AutoCAD.Runtime.RXObject o)
            {
                try { return o is Entity e && !RunData.IsPath(e) && RunData.GenOwner(e) != null; } catch { return false; }
            }
            // the run path ALWAYS keeps its own grips (grip-stretch of pipes/ducts depends on it)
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

        /// <summary>Copies of generated objects made by COPY / MIRROR / ARRAY (the copied run makes its own).</summary>
        static readonly List<ObjectId> CopiedGens = new();
        static readonly HashSet<Database> Indexed = new();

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
            AcApp.Idle += (s, e) =>
            {
                var doc = AcApp.DocumentManager.MdiActiveDocument;
                if (doc != null && string.IsNullOrEmpty(doc.CommandInProgress)) Process(doc);
            };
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
            doc.CommandEnded += (s, e) => Process(doc);
            doc.CommandCancelled += (s, e) => Process(doc);
            doc.CommandFailed += (s, e) => Process(doc);
        }

        static void OnChanged(object sender, ObjectEventArgs e)
        {
            if (_busy) return;
            try
            {
                if (RunData.IsPath(e.DBObject)) Pending.Add(e.DBObject.ObjectId);
                else if (e.DBObject.IsNewObject && RunData.GenOwner(e.DBObject) != null) CopiedGens.Add(e.DBObject.ObjectId);
            }
            catch { }
        }

        static void OnErased(object sender, ObjectErasedEventArgs e)
        {
            if (_busy) return;
            try
            {
                if (!RunData.IsPath(e.DBObject))
                {
                    // the user erased a fitting: valves, rises/drops and tags are removed from the run;
                    // plain elbows/tees/reducers just stay erased (pipe ends open) until the run is rebuilt.
                    if (!e.Erased) return;
                    var owner = RunData.GenOwner(e.DBObject);
                    if (owner == null) return;
                    var role = RunData.GenRole(e.DBObject) ?? "";
                    if (role.Contains('@') || role == "TAG") ErasedEvents.Add((e.DBObject.Database, owner, role));
                    return;
                }
                var id = e.DBObject.ObjectId;
                if (e.Erased)
                {
                    if (!ErasedRuns.TryGetValue(id.Database, out var set)) ErasedRuns[id.Database] = set = new HashSet<string>();
                    set.Add(e.DBObject.Handle.ToString());
                    if (Related.TryGetValue(id, out var rel)) foreach (var r in rel) Pending.Add(r);
                }
                else Pending.Add(id);
            }
            catch { }
        }

        /// <summary>
        /// Picking any generated piece (outline, fitting, tag) also selects its run centreline,
        /// so MOVE / COPY / STRETCH / ROTATE / MIRROR / ERASE act on the whole smart run.
        /// </summary>
        static void OnSelectionAdded(object sender, SelectionAddedEventArgs e)
        {
            if (_busy || e.AddedObjects == null || e.AddedObjects.Count == 0) return;
            try
            {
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
                    // a fitting, valve or tag picked on its own stays alone (erase it = remove just that one);
                    // the path, the centreline or the pipe/duct outline select the whole run
                    if (cls != "LWPOLYLINE") continue;
                    var o = tr.GetObject(id, OpenMode.ForRead);
                    if (RunData.IsPath(o)) { runs.Add(id); continue; }
                    var h = RunData.GenOwner(o);
                    if (h == null) continue;
                    if (db.TryGetObjectId(new Handle(Convert.ToInt64(h, 16)), out var rid) && !rid.IsErased) runs.Add(rid);
                }
                if (runs.Count > 0) EnsureIndex(db, tr);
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

        /// <summary>Builds the run -> generated objects index of a drawing (once, after it is opened).</summary>
        static void EnsureIndex(Database db, Transaction tr)
        {
            if (!Indexed.Add(db)) return;
            var bt = (BlockTable)tr.GetObject(db.BlockTableId, OpenMode.ForRead);
            var ms = (BlockTableRecord)tr.GetObject(bt[BlockTableRecord.ModelSpace], OpenMode.ForRead);
            var byHandle = new Dictionary<string, List<ObjectId>>();
            foreach (ObjectId id in ms)
            {
                var cls = id.ObjectClass.DxfName;
                if (cls != "LWPOLYLINE" && cls != "INSERT" && cls != "MTEXT") continue;
                var h = RunData.GenOwner(tr.GetObject(id, OpenMode.ForRead));
                if (h == null) continue;
                if (!byHandle.TryGetValue(h, out var l)) byHandle[h] = l = new List<ObjectId>();
                l.Add(id);
            }
            foreach (var kv in byHandle)
                if (db.TryGetObjectId(new Handle(Convert.ToInt64(kv.Key, 16)), out var rid) && !Generator.GensOf.ContainsKey(rid))
                    Generator.GensOf[rid] = kv.Value;
        }

        public static void Enqueue(ObjectId id) { if (!id.IsNull) Pending.Add(id); }

        /// <summary>Rebuild all runs of the drawing.</summary>
        public static void RegenAll(Document doc)
        {
            using (doc.LockDocument())
            using (var tr = doc.Database.TransactionManager.StartTransaction())
            {
                var b = new Batch(doc.Database, tr);
                foreach (var p in b.Paths) Pending.Add(p.Id);
                // orphans (generated objects whose run no longer exists)
                foreach (var h in b.Gens.Keys.ToList())
                    if (!b.Paths.Any(p => p.H.ToString() == h)) b.EraseGens(h);
                tr.Commit();
            }
            Process(doc, force: true);
        }

        /// <summary>Removes from the run the event whose generated piece the user erased. Returns the run, or Null.</summary>
        static ObjectId ApplyErasedEvent(Database db, Transaction tr, string owner, string role)
        {
            try
            {
                if (!db.TryGetObjectId(new Handle(Convert.ToInt64(owner, 16)), out var rid) || rid.IsErased) return ObjectId.Null;
                var pl = tr.GetObject(rid, OpenMode.ForWrite) as Polyline;
                var d = pl == null ? null : RunData.Read(pl);
                if (d == null) return ObjectId.Null;
                int at = role.IndexOf('@');
                string kind = at < 0 ? role : role.Substring(0, at);
                string arg = at < 0 ? "" : role.Substring(at + 1);
                double.TryParse(arg, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out double v);
                switch (kind)
                {
                    case "TAG": d.Tag = false; break;
                    case "ELBOW-UP": case "ELBOW-DOWN": case "RISER":
                        if (arg == "0") d.StartEvt = VEvt.None; else d.EndEvt = VEvt.None; break;
                    case "TEE-UP": case "TEE-DOWN":
                        d.Tees.RemoveAll(t => Math.Abs(t.Dist - v) < 0.6); break;
                    case "VALVE":
                        d.Valves.RemoveAll(x => Math.Abs(x.Dist - v) < 0.6); break;
                    default: return ObjectId.Null;
                }
                d.Write(pl);
                return rid;
            }
            catch { return ObjectId.Null; }
        }

        public static void Process(Document doc, bool force = false)
        {
            if (_busy || doc == null) return;
            var db = doc.Database;
            ErasedRuns.TryGetValue(db, out var erased);
            var mine = Pending.Where(i => i.Database == db).ToList();
            var edits = ErasedEvents.Where(x => x.db == db).ToList();
            ErasedEvents.RemoveAll(x => x.db == db);
            var copies = CopiedGens.Where(x => x.Database == db).ToList();
            CopiedGens.RemoveAll(x => x.Database == db);
            if (mine.Count == 0 && edits.Count == 0 && copies.Count == 0 && (erased == null || erased.Count == 0)) return;
            _busy = true;
            var messages = new List<string>();
            try
            {
                using (doc.LockDocument())
                using (var tr = db.TransactionManager.StartTransaction())
                {
                    foreach (var cid in copies)
                        if (!cid.IsErased) tr.GetObject(cid, OpenMode.ForWrite, false, true).Erase();
                    foreach (var ed in edits)
                    {
                        var rid = ApplyErasedEvent(db, tr, ed.owner, ed.role);
                        if (!rid.IsNull) mine.Add(rid);
                    }
                    var b = new Batch(db, tr);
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
                        if (p == null) { Related.Remove(id); continue; }
                        var rel = Generator.Regen(b, p);
                        Related[id] = rel;
                        foreach (var r in rel) if (seen.Add(r)) queue.Enqueue(r);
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
