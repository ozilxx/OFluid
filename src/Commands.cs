using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Autodesk.AutoCAD.ApplicationServices;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.EditorInput;
using Autodesk.AutoCAD.Geometry;
using Autodesk.AutoCAD.Runtime;
using AcApp = Autodesk.AutoCAD.ApplicationServices.Core.Application;

[assembly: CommandClass(typeof(OFluid.Commands))]

namespace OFluid
{
    public class Commands
    {
        static Document Doc => AcApp.DocumentManager.MdiActiveDocument;
        static Editor Ed => Doc.Editor;
        static void Msg(string s) => Ed.WriteMessage("\n" + s);

        // ------------------------------------------------------------------ helpers

        /// <summary>Maps any picked OFluid object (centreline, outline, fitting, tag) to its run.</summary>
        static ObjectId ToRun(Transaction tr, ObjectId id)
        {
            if (id.IsNull || id.IsErased) return ObjectId.Null;
            var o = tr.GetObject(id, OpenMode.ForRead);
            if (RunData.IsPath(o)) return id;
            var h = RunData.GenOwner(o);
            if (h == null) return ObjectId.Null;
            try
            {
                if (id.Database.TryGetObjectId(new Handle(Convert.ToInt64(h, 16)), out var rid) && !rid.IsErased) return rid;
            }
            catch { }
            return ObjectId.Null;
        }

        static List<ObjectId> SelectRuns(string prompt)
        {
            var res = new List<ObjectId>();
            var opts = new PromptSelectionOptions { MessageForAdding = prompt };
            var sel = Ed.GetSelection(opts);
            if (sel.Status != PromptStatus.OK) return res;
            using var tr = Doc.Database.TransactionManager.StartTransaction();
            foreach (var id in sel.Value.GetObjectIds())
            {
                var r = ToRun(tr, id);
                if (!r.IsNull && !res.Contains(r)) res.Add(r);
            }
            tr.Commit();
            if (res.Count == 0) Msg("No OFluid pipes/ducts selected.");
            return res;
        }

        /// <summary>Pick one run and the point on its centreline nearest the pick.</summary>
        static bool PickRun(string prompt, out ObjectId run, out double along, out Point2d onLine)
        {
            run = ObjectId.Null; along = 0; onLine = default;
            var r = Ed.GetEntity(new PromptEntityOptions("\n" + prompt));
            if (r.Status != PromptStatus.OK) return false;
            using var tr = Doc.Database.TransactionManager.StartTransaction();
            run = ToRun(tr, r.ObjectId);
            if (run.IsNull) { Msg("That is not an OFluid pipe/duct."); return false; }
            var b = new Batch(Doc.Database, tr);
            var p = b.Find(run);
            if (p == null || p.N < 2) return false;
            var wp = r.PickedPoint.TransformBy(Ed.CurrentUserCoordinateSystem);
            p.Project(new Point2d(wp.X, wp.Y), out int seg, out double s, out along);
            onLine = p.Pts[seg] + (p.Pts[seg + 1] - p.Pts[seg]).GetNormal() * s;
            tr.Commit();
            return true;
        }

        static void Edit(IEnumerable<ObjectId> runs, Action<Polyline, RunData> change)
        {
            using (Doc.LockDocument())
            using (var tr = Doc.Database.TransactionManager.StartTransaction())
            {
                foreach (var id in runs)
                {
                    var pl = (Polyline)tr.GetObject(id, OpenMode.ForWrite);
                    var d = RunData.Read(pl);
                    if (d == null) continue;
                    change(pl, d);
                    d.Write(pl);
                }
                tr.Commit();
            }
            Engine.Process(Doc);
        }

        class SnapInfo
        {
            public string What;
            public ObjectId Run;
            public int Port = -1;          // snapped on an end of Run
            public VEvt TeeKind;           // snapped on a tee up/down of Run
            public RunData Data;
            public double Along;
        }

        /// <summary>Snaps a picked point onto an existing run (its end, a tee up/down, or its centreline = tee).</summary>
        static Point3d Snap(Point3d wcs, ObjectId exclude, out string what) { var r = Snap(wcs, exclude, out SnapInfo si); what = si?.What; return r; }

        static Point3d Snap(Point3d wcs, ObjectId exclude, out SnapInfo info) => Snap(wcs, exclude, ObjectId.Null, out info);

        /// <summary>exclude2: the run on the other level (a run continuing from a rise/drop never snaps onto it).</summary>
        static Point3d Snap(Point3d wcs, ObjectId exclude, ObjectId exclude2, out SnapInfo info)
        {
            info = null;
            var p2 = new Point2d(wcs.X, wcs.Y);
            using var tr = Doc.Database.TransactionManager.StartTransaction();
            var b = new Batch(Doc.Database, tr);
            Point2d? best = null; double bestD = double.MaxValue; int bestRank = 9;
            foreach (var q in b.Paths)
            {
                if (q.Id == exclude || q.Id == exclude2 || q.N < 2) continue;
                double tol = Math.Max(Generator.Tol, Settings.Current.SnapFactor * (q.D?.W ?? 0));
                if (!q.Near(p2, tol)) continue;
                for (int j = 0; j < 2; j++)
                {
                    double d = q.PortPt(j).GetDistanceTo(p2);
                    if (d <= tol && (bestRank > 0 || d < bestD))
                    {
                        bestD = d; bestRank = 0; best = q.PortPt(j);
                        info = new SnapInfo { What = q.PortEvt(j) != VEvt.None ? "riser of run" : "end of run", Run = q.Id, Port = j, Data = q.Data, Along = j == 0 ? 0 : q.Length };
                    }
                }
                foreach (var t in q.Data.Tees)
                {
                    if (!q.Locate(t.Dist, out int sg, out double ss)) continue;
                    var at = q.Pts[sg] + (q.Pts[sg + 1] - q.Pts[sg]).GetNormal() * ss;
                    double d = at.GetDistanceTo(p2);
                    if (d <= tol && (bestRank > 1 || d < bestD) && bestRank >= 1)
                    {
                        bestD = d; bestRank = 1; best = at;
                        info = new SnapInfo { What = $"tee {t.Kind.ToString().ToLower()}", Run = q.Id, TeeKind = t.Kind, Data = q.Data, Along = t.Dist };
                    }
                }
                if (bestRank < 2) continue;
                double dd = q.Project(p2, out int seg, out double s, out double along);
                if (dd <= tol && dd < bestD)
                {
                    bestD = dd; bestRank = 2; best = q.Pts[seg] + (q.Pts[seg + 1] - q.Pts[seg]).GetNormal() * s;
                    info = new SnapInfo { What = "branch (tee)", Run = q.Id, Data = q.Data, Along = along };
                }
            }
            tr.Commit();
            return best.HasValue ? new Point3d(best.Value.X, best.Value.Y, wcs.Z) : wcs;
        }

        static VEvt Opposite(VEvt e) => e == VEvt.Up ? VEvt.Down : e == VEvt.Down ? VEvt.Up : VEvt.None;

        /// <summary>Reverses a run (so it can be continued from its first point), keeping its events in place.</summary>
        static void ReverseRun(Polyline pl, RunData d)
        {
            double len = pl.Length;
            var pts = new List<Point2d>();
            for (int i = pl.NumberOfVertices - 1; i >= 0; i--) pts.Add(pl.GetPoint2dAt(i));
            SetPts(pl, pts);
            (d.StartEvt, d.EndEvt) = (d.EndEvt, d.StartEvt);
            foreach (var t in d.Tees) t.Dist = Math.Round(len - t.Dist, 1);
            foreach (var v in d.Valves) v.Dist = Math.Round(len - v.Dist, 1);
        }

        static string AskSize(Family fam, string current)
        {
            if (fam.IsDuct)
            {
                var ps = new PromptStringOptions($"\n{(fam.IsRect ? "Duct size WxH (mm)" : "Duct diameter (mm)")} <{current}>: ") { AllowSpaces = false };
                var r = Ed.GetString(ps);
                if (r.Status != PromptStatus.OK) return null;
                var k = string.IsNullOrWhiteSpace(r.StringResult) ? current : r.StringResult;
                return Catalog.Resolve(fam, k) == null ? Fail($"'{k}' is not a valid size.") : Catalog.Resolve(fam, k).Key;
            }
            Msg($"Sizes of {fam.ShortName}: " + string.Join(", ", fam.Sizes.Select(s => s.Label)) + "  (or type any other size in mm)");
            var pr = Ed.GetString(new PromptStringOptions($"\nSize <{current}>: ") { AllowSpaces = false });
            if (pr.Status != PromptStatus.OK) return null;
            var key = string.IsNullOrWhiteSpace(pr.StringResult) ? current : pr.StringResult;
            var d = Catalog.Resolve(fam, key);
            if (d != null && d.Custom) Msg($"Custom size {d.Key} - dimensions scaled from the nearest catalogue size.");
            return d == null ? Fail($"'{key}' is not a valid size.") : d.Key;
        }

        static void SetPts(Polyline pl, List<Point2d> pts)
        {
            while (pl.NumberOfVertices > pts.Count) pl.RemoveVertexAt(pl.NumberOfVertices - 1);
            for (int i = 0; i < pts.Count; i++)
                if (i < pl.NumberOfVertices) { pl.SetPointAt(i, pts[i]); pl.SetBulgeAt(i, 0); }
                else pl.AddVertexAt(i, pts[i], 0, 0, 0);
        }

        static string Fail(string m) { Msg(m); return null; }

        // ------------------------------------------------------------------ commands

        [CommandMethod("OFLUID", CommandFlags.Modal)]
        public void ShowPalette() => Palette.Show();

        [CommandMethod("OFSET", CommandFlags.Modal)]
        public void SetCurrent()
        {
            var s = Settings.Current;
            while (true)
            {
                var fam = Catalog.Get(s.FamilyId);
                Msg($"Current: {s.Discipline} | {s.System} | {fam?.Name ?? s.FamilyId} | {s.SizeKey} | Tag {(s.AutoTag ? "On" : "Off")}{(s.TagSuffix != "" ? " +" + s.TagSuffix : "")} | Centreline {(s.ShowCenterline ? "On" : "Off")}");
                var ko = new PromptKeywordOptions("\nChange [Discipline/System/Family/sIze/Tag/Centreline/eXit]", "Discipline System Family sIze Tag Centreline eXit") { AllowNone = true };
                var r = Ed.GetKeywords(ko);
                if (r.Status != PromptStatus.OK || r.StringResult == "eXit") break;
                switch (r.StringResult)
                {
                    case "Discipline":
                        {
                            var k = new PromptKeywordOptions("\nDiscipline [Plumbing/Drainage/Fire/Hvac]", "Plumbing Drainage Fire Hvac");
                            var kr = Ed.GetKeywords(k); if (kr.Status != PromptStatus.OK) break;
                            var disc = kr.StringResult switch { "Fire" => "Fire Fighting", "Hvac" => "HVAC", var x => x };
                            ApplyDiscipline(disc);
                            break;
                        }
                    case "System":
                        {
                            var list = Systems.All.Where(x => x.Discipline == s.Discipline).ToList();
                            var k = new PromptKeywordOptions($"\nSystem [{string.Join("/", list.Select(x => x.Code))}]", string.Join(" ", list.Select(x => x.Code)));
                            var kr = Ed.GetKeywords(k); if (kr.Status != PromptStatus.OK) break;
                            ApplySystem(kr.StringResult);
                            break;
                        }
                    case "Family":
                        {
                            var fams = Catalog.ForDiscipline(s.Discipline).ToList();
                            if (fams.Count == 0) { Msg("No catalogue for this discipline."); break; }
                            var k = new PromptKeywordOptions($"\nFamily [{string.Join("/", fams.Select(f => f.Id))}]", string.Join(" ", fams.Select(f => f.Id)));
                            var kr = Ed.GetKeywords(k); if (kr.Status != PromptStatus.OK) break;
                            ApplyFamily(kr.StringResult);
                            break;
                        }
                    case "sIze":
                        {
                            if (fam == null) break;
                            var k = AskSize(fam, s.SizeKey); if (k != null) { s.SizeKey = k; Settings.Save(); }
                            break;
                        }
                    case "Tag":
                        {
                            var k = new PromptKeywordOptions("\nAuto tag new runs [On/Off/Suffix]", "On Off Suffix");
                            var kr = Ed.GetKeywords(k); if (kr.Status != PromptStatus.OK) break;
                            if (kr.StringResult == "Suffix")
                            {
                                var sr = Ed.GetString(new PromptStringOptions("\nTag suffix (e.g. @+3.20 / FFL+2.80, '.' for none): ") { AllowSpaces = true });
                                if (sr.Status == PromptStatus.OK) s.TagSuffix = sr.StringResult == "." ? "" : sr.StringResult;
                            }
                            else s.AutoTag = kr.StringResult == "On";
                            Settings.Save();
                            break;
                        }
                    case "Centreline":
                        s.ShowCenterline = !s.ShowCenterline; Settings.Save(); ApplyCenterlineVisibility(Doc); break;
                }
            }
        }

        public static void ApplyDiscipline(string disc)
        {
            var s = Settings.Current;
            s.Discipline = disc;
            var sys = Systems.All.First(x => x.Discipline == disc);
            s.System = sys.Code;
            ApplyFamily(sys.DefaultFamily, save: false);
            Settings.Save();
        }

        public static void ApplySystem(string code)
        {
            var s = Settings.Current;
            var sys = Systems.Get(code);
            s.System = sys.Code;
            var fam = Catalog.Get(s.FamilyId);
            if (fam == null || !fam.Disciplines.Contains(sys.Discipline)) ApplyFamily(sys.DefaultFamily, save: false);
            Settings.Save();
        }

        public static void ApplyFamily(string id, bool save = true)
        {
            var s = Settings.Current;
            var fam = Catalog.Get(id) ?? Catalog.ForDiscipline(s.Discipline).FirstOrDefault();
            if (fam == null) return;
            s.FamilyId = fam.Id;
            if (Catalog.Resolve(fam, s.SizeKey) == null)
                s.SizeKey = fam.IsRect ? "600x400" : fam.Shape == "round" ? "300" : (fam.Sizes.Count > 1 ? fam.Sizes[1].Key : fam.Sizes[0].Key);
            if (save) Settings.Save();
        }

        public static void ApplyCenterlineVisibility(Document doc)
        {
            using (doc.LockDocument())
            using (var tr = doc.Database.TransactionManager.StartTransaction())
            {
                var lt = (LayerTable)tr.GetObject(doc.Database.LayerTableId, OpenMode.ForRead);
                foreach (ObjectId id in lt)
                {
                    var l = (LayerTableRecord)tr.GetObject(id, OpenMode.ForRead);
                    if (l.Name.StartsWith("OF-") && l.Name.EndsWith("-CL") && l.IsOff == Settings.Current.ShowCenterline)
                    {
                        l.UpgradeOpen(); l.IsOff = !Settings.Current.ShowCenterline;
                    }
                }
                tr.Commit();
            }
        }

        /// <summary>
        /// Draw pipes/ducts. Starting on the end of a run continues that run; starting on a riser or a
        /// tee up/down continues on the other level; ending on a run makes an elbow/reducer/tee.
        /// Up/Down while drawing puts an elbow up/down and goes on drawing from the riser.
        /// </summary>
        [CommandMethod("OFDRAW", CommandFlags.Modal)]
        public void Draw()
        {
            var s = Settings.Current;
            var fam = Catalog.Get(s.FamilyId);
            if (fam == null) { Msg($"Family '{s.FamilyId}' not found. Use OFSET or the OFLUID palette. {Catalog.LoadReport}"); return; }
            if (Catalog.Resolve(fam, s.SizeKey) == null) { Msg($"Size '{s.SizeKey}' is not valid for {fam.ShortName}."); return; }
            var data = new RunData { FamilyId = fam.Id, SizeKey = Catalog.Resolve(fam, s.SizeKey).Key, System = s.System, Tag = s.AutoTag, Suffix = s.TagSuffix };
            var db = Doc.Database;
            var pts = new List<Point3d>();
            var runId = ObjectId.Null;
            int keep = 0;   // vertices that existed before this command (continued run): Undo stops there
            var otherLevel = ObjectId.Null;   // run on the other level this one continues from (rise/drop): no snapping onto it
            Msg($"OFluid: {Systems.Get(data.System)} - {fam.ShortName} {data.SizeKey}");

            void Commit(Action<Transaction> act)
            {
                using (var tr = db.TransactionManager.StartTransaction()) { act(tr); tr.Commit(); }
                Engine.Process(Doc);
            }

            RunData Fresh(RunData d)
            {
                var n = d.Clone();
                n.StartEvt = VEvt.None; n.EndEvt = VEvt.None; n.Tees.Clear(); n.Valves.Clear();
                return n;
            }

            void NewRunFromLast(RunData d)
            {
                var last = pts.Count > 0 ? pts[pts.Count - 1] : (Point3d?)null;
                pts.Clear(); runId = ObjectId.Null; keep = 0;
                if (last.HasValue) pts.Add(last.Value);
                data = d;
            }

            /// first point: continue what it lands on
            void StartOn(Point3d at, SnapInfo si)
            {
                if (si == null || si.Data == null) return;
                var other = si.Data;
                if (si.Port >= 0)
                {
                    var ev = si.Port == 0 ? other.StartEvt : other.EndEvt;
                    if (ev != VEvt.None)
                    {
                        data = Fresh(other); data.Tag = s.AutoTag && other.Tag;
                        if (ev != VEvt.Both) otherLevel = si.Run;
                        Msg($"  -> continuing from the riser ({(ev == VEvt.Up ? "upper" : ev == VEvt.Down ? "lower" : "same")} level), size {data.SizeKey}.");
                        return;
                    }
                    bool sameFam = other.FamilyId == data.FamilyId;
                    if (sameFam && other.SizeKey != data.SizeKey)
                    {
                        data.System = other.System;
                        Msg($"  -> new size {data.SizeKey} from the end of a {other.SizeKey} run (reducer added).");
                        return;
                    }
                    // same size (or another material): extend that run
                    var id = si.Run;
                    var loaded = new List<Point3d>();
                    Commit(tr =>
                    {
                        var pl = (Polyline)tr.GetObject(id, OpenMode.ForWrite);
                        var d = RunData.Read(pl);
                        if (si.Port == 0) { ReverseRun(pl, d); d.Write(pl); }
                        for (int i = 0; i < pl.NumberOfVertices; i++) { var v = pl.GetPoint2dAt(i); loaded.Add(new Point3d(v.X, v.Y, pl.Elevation)); }
                        data = d;
                    });
                    pts.Clear(); pts.AddRange(loaded); runId = id; keep = pts.Count;
                    Msg($"  -> continuing the run ({data.SizeKey} {data.System}).");
                    return;
                }
                if (si.TeeKind != VEvt.None)
                {
                    data = Fresh(other); data.Tag = s.AutoTag && other.Tag;
                    otherLevel = si.Run;
                    Msg($"  -> branch from the tee {si.TeeKind.ToString().ToLower()} on the other level, size {data.SizeKey}.");
                    return;
                }
                // branch from the body of a run: same system; material of that run
                data.System = other.System;
                if (other.FamilyId != data.FamilyId) { data.FamilyId = other.FamilyId; data.SizeKey = other.SizeKey; }
            }

            while (true)
            {
                PromptPointOptions po;
                if (pts.Count == 0)
                {
                    po = new PromptPointOptions($"\nStart point [Size/Rise/Drop/riserTee]{(data.StartEvt != VEvt.None ? " (starts with " + (data.StartEvt == VEvt.Up ? "elbow up" : data.StartEvt == VEvt.Down ? "elbow down" : "riser tee") + ")" : "")}: ", "Size Rise Drop riserTee");
                }
                else
                {
                    po = new PromptPointOptions("\nNext point or [Size/Rise/Drop/riserTee/Undo] <finish>: ", "Size Rise Drop riserTee Undo")
                    { UseBasePoint = true, BasePoint = pts[pts.Count - 1].TransformBy(Ed.CurrentUserCoordinateSystem.Inverse()) };
                }
                po.AllowNone = true;
                var r = Ed.GetPoint(po);
                if (r.Status == PromptStatus.None || r.Status == PromptStatus.Cancel) break;
                if (r.Status == PromptStatus.Keyword)
                {
                    switch (r.StringResult)
                    {
                        case "Size":
                            {
                                var k = AskSize(Catalog.Get(data.FamilyId) ?? fam, data.SizeKey);
                                if (k == null || k == data.SizeKey) break;
                                if (runId.IsNull) data.SizeKey = k;
                                else { var d = Fresh(data); d.SizeKey = k; NewRunFromLast(d); }
                                Msg($"Size {k}{(pts.Count > 0 ? " - a reducer is added at the change point" : "")}.");
                                break;
                            }
                        case "Rise":
                        case "Drop":
                        case "riserTee":
                            {
                                var ev = r.StringResult == "Rise" ? VEvt.Up : r.StringResult == "Drop" ? VEvt.Down : VEvt.Both;
                                string word = ev == VEvt.Both ? "riser tee (up and down)" : ev == VEvt.Up ? "elbow up" : "elbow down";
                                if (runId.IsNull)
                                {
                                    data.StartEvt = data.StartEvt == ev ? VEvt.None : ev;
                                    Msg(data.StartEvt == VEvt.None ? "Start riser removed." : $"Run starts with a {word}.");
                                    break;
                                }
                                var rid = runId; var dd = data;
                                Commit(tr => { var pl = (Polyline)tr.GetObject(rid, OpenMode.ForWrite); dd.EndEvt = ev; dd.Write(pl); });
                                if (ev == VEvt.Both) { Msg("Riser tee added at the end of the run."); return; }
                                // go on drawing on the other level from the riser
                                var nd = Fresh(data);           // joins the riser it starts on (one riser symbol only)
                                NewRunFromLast(nd);
                                otherLevel = rid;
                                Msg($"{char.ToUpper(word[0]) + word.Substring(1)} added. Continue on the {(ev == VEvt.Up ? "upper" : "lower")} level (Enter to finish).");
                                break;
                            }
                        case "Undo":
                            {
                                if (pts.Count == 0) break;
                                if (!runId.IsNull && pts.Count <= keep) { Msg("Nothing more to undo in this command."); break; }
                                pts.RemoveAt(pts.Count - 1);
                                if (!runId.IsNull)
                                {
                                    var id = runId;
                                    if (pts.Count < 2)
                                    {
                                        Commit(tr => tr.GetObject(id, OpenMode.ForWrite).Erase());
                                        runId = ObjectId.Null;
                                    }
                                    else Commit(tr => { var pl = (Polyline)tr.GetObject(id, OpenMode.ForWrite); pl.RemoveVertexAt(pl.NumberOfVertices - 1); });
                                }
                                break;
                            }
                    }
                    continue;
                }
                if (r.Status != PromptStatus.OK) break;

                var wcs = r.Value.TransformBy(Ed.CurrentUserCoordinateSystem);
                wcs = Snap(wcs, runId, pts.Count == 0 ? ObjectId.Null : otherLevel, out SnapInfo si);
                if (pts.Count == 0)
                {
                    pts.Add(wcs);
                    if (si != null) StartOn(wcs, si);
                    continue;
                }
                if (si != null) Msg($"  -> connected to {si.What}.");
                if (pts[pts.Count - 1].DistanceTo(wcs) < 1e-3) continue;
                pts.Add(wcs);

                if (runId.IsNull)
                {
                    var p0 = pts[pts.Count - 2]; var p1 = pts[pts.Count - 1];
                    var d = data;
                    Commit(tr =>
                    {
                        var sys = Systems.Get(d.System);
                        Generator.EnsureLayers(db, tr, sys);
                        RunData.EnsureApp(db, tr);
                        var pl = new Polyline();
                        pl.AddVertexAt(0, new Point2d(p0.X, p0.Y), 0, 0, 0);
                        pl.AddVertexAt(1, new Point2d(p1.X, p1.Y), 0, 0, 0);
                        pl.Elevation = p0.Z;
                        pl.Layer = Systems.PathLayer(sys);
                        pl.ColorIndex = 256;
                        var space = (BlockTableRecord)tr.GetObject(db.CurrentSpaceId, OpenMode.ForWrite);
                        space.AppendEntity(pl);
                        tr.AddNewlyCreatedDBObject(pl, true);
                        d.Write(pl);
                        runId = pl.ObjectId;
                    });
                    if (!Settings.Current.ShowCenterline) ApplyCenterlineVisibility(Doc);
                }
                else
                {
                    var id = runId; var p1 = pts[pts.Count - 1];
                    Commit(tr => { var pl = (Polyline)tr.GetObject(id, OpenMode.ForWrite); pl.AddVertexAt(pl.NumberOfVertices, new Point2d(p1.X, p1.Y), 0, 0, 0); });
                }
                // landing on the free end of a run of the same size and system: join both into one run
                if (si != null && si.Port >= 0 && si.Run != runId && si.Data != null
                    && (si.Port == 0 ? si.Data.StartEvt : si.Data.EndEvt) == VEvt.None
                    && si.Data.FamilyId == data.FamilyId && si.Data.SizeKey == data.SizeKey && si.Data.System == data.System)
                {
                    var me = runId; var other = si.Run; int oport = si.Port;
                    Commit(tr =>
                    {
                        var pl = (Polyline)tr.GetObject(me, OpenMode.ForWrite);
                        var op = (Polyline)tr.GetObject(other, OpenMode.ForWrite);
                        var d = RunData.Read(pl); var od = RunData.Read(op);
                        if (oport == 1) ReverseRun(op, od);
                        double len = pl.Length;
                        for (int i = 1; i < op.NumberOfVertices; i++) pl.AddVertexAt(pl.NumberOfVertices, op.GetPoint2dAt(i), 0, 0, 0);
                        d.EndEvt = od.EndEvt;
                        foreach (var t in od.Tees) d.Tees.Add(new TeeEvt { Dist = Math.Round(t.Dist + len, 1), Kind = t.Kind });
                        foreach (var v in od.Valves) d.Valves.Add(new ValveEvt { Dist = Math.Round(v.Dist + len, 1), Type = v.Type });
                        d.Tag = d.Tag || od.Tag;
                        d.Write(pl);
                        op.Erase();
                    });
                    Msg("Joined to the existing run - finished.");
                    break;
                }
                // the run ends when it lands on another run (tee or continuation)
                if (si != null) { Msg("Run connected - finished."); break; }
            }
        }

        [CommandMethod("OFELBOWUP", CommandFlags.Modal)] public void ElbowUp() => SetEndEvent(VEvt.Up);
        [CommandMethod("OFELBOWDOWN", CommandFlags.Modal)] public void ElbowDown() => SetEndEvent(VEvt.Down);

        static void SetEndEvent(VEvt ev)
        {
            if (!PickRun($"Select pipe/duct near the end that {(ev == VEvt.Up ? "turns up" : ev == VEvt.Down ? "turns down" : "meets the riser (riser tee)")}: ", out var run, out double along, out _)) return;
            Edit(new[] { run }, (pl, d) =>
            {
                double len = pl.Length;
                if (along <= len / 2) d.StartEvt = ev; else d.EndEvt = ev;
            });
        }

        [CommandMethod("OFTEEUP", CommandFlags.Modal)] public void TeeUp() => AddTeeEvent(VEvt.Up);
        [CommandMethod("OFTEEDOWN", CommandFlags.Modal)] public void TeeDown() => AddTeeEvent(VEvt.Down);

        static void AddTeeEvent(VEvt ev)
        {
            while (true)
            {
                if (!PickRun($"Pick point on pipe/duct for tee {(ev == VEvt.Up ? "up" : "down")} <exit>: ", out var run, out double along, out _)) return;
                Edit(new[] { run }, (pl, d) => d.Tees.Add(new TeeEvt { Dist = Math.Round(along, 1), Kind = ev }));
            }
        }

        /// <summary>Riser tee: the end of the run meets a vertical pipe that goes both up and down.</summary>
        [CommandMethod("OFRISERTEE", CommandFlags.Modal)] public void RiserTee() => SetEndEvent(VEvt.Both);

        static string _lastValve = "GATE";

        /// <summary>Insert valves on runs: OFVALVE [type id], then pick points on pipes/ducts.</summary>
        [CommandMethod("OFVALVE", CommandFlags.Modal)]
        public void Valve()
        {
            if (ValveCatalog.All.Count == 0) { Msg("No valve catalogue loaded (Catalogs\\Valves\\valves.json)."); return; }
            var ids = ValveCatalog.All.Select(v => v.Id).ToList();
            var pk = new PromptKeywordOptions($"\nValve type [{string.Join("/", ids)}] <{_lastValve}>: ", string.Join(" ", ids)) { AllowNone = true };
            var kr = Ed.GetKeywords(pk);
            if (kr.Status == PromptStatus.Cancel || kr.Status == PromptStatus.Error) return;
            if (kr.Status == PromptStatus.OK && !string.IsNullOrEmpty(kr.StringResult)) _lastValve = kr.StringResult;
            var vt = ValveCatalog.Get(_lastValve);
            if (vt == null) { Msg($"Unknown valve '{_lastValve}'."); return; }
            while (true)
            {
                if (!PickRun($"Pick point on pipe/duct for the {vt.Name.ToLower()} <exit>: ", out var run, out double along, out _)) return;
                string bad = null;
                Edit(new[] { run }, (pl, d) =>
                {
                    if (!vt.Families.Contains(d.FamilyId)) { bad = d.FamilyId; return; }
                    double len = pl.Length;
                    var dims = Catalog.Resolve(Catalog.Get(d.FamilyId), d.SizeKey);
                    double half = dims == null ? 0 : vt.Length(dims) / 2;
                    double at = Math.Max(half, Math.Min(len - half, along));
                    d.Valves.Add(new ValveEvt { Dist = Math.Round(at, 1), Type = vt.Id });
                });
                if (bad != null)
                    Msg($"A {vt.Name.ToLower()} is not made for {Catalog.Get(bad)?.ShortName ?? bad}. Valves for it: " +
                        string.Join(", ", ValveCatalog.For(bad).Select(v => v.Id)));
            }
        }

        /// <summary>Removes the rise/drop (elbow or tee up/down), riser tee or valve nearest to the picked point.</summary>
        [CommandMethod("OFVREMOVE", CommandFlags.Modal)]
        public void RemoveVertical()
        {
            if (!PickRun("Pick near the rise/drop or valve to remove: ", out var run, out double along, out _)) return;
            Edit(new[] { run }, (pl, d) =>
            {
                double len = pl.Length;
                var cands = new List<(double dist, Action act)>();
                if (d.StartEvt != VEvt.None) cands.Add((along, () => d.StartEvt = VEvt.None));
                if (d.EndEvt != VEvt.None) cands.Add((len - along, () => d.EndEvt = VEvt.None));
                foreach (var t in d.Tees.ToList()) cands.Add((Math.Abs(t.Dist - along), () => d.Tees.Remove(t)));
                foreach (var v in d.Valves.ToList()) cands.Add((Math.Abs(v.Dist - along), () => d.Valves.Remove(v)));
                if (cands.Count == 0) { Msg("This run has no rise/drop or valve."); return; }
                cands.OrderBy(c => c.dist).First().act();
            });
        }

        [CommandMethod("OFSIZE", CommandFlags.Modal | CommandFlags.UsePickSet)]
        public void ChangeSize()
        {
            var runs = SelectRuns("Select pipes/ducts to resize: ");
            if (runs.Count == 0) return;
            string famId, cur;
            using (var tr = Doc.Database.TransactionManager.StartTransaction())
            {
                var d0 = RunData.Read(tr.GetObject(runs[0], OpenMode.ForRead));
                famId = d0.FamilyId; cur = d0.SizeKey; tr.Commit();
            }
            var fam = Catalog.Get(famId);
            if (fam == null) { Msg("Unknown family."); return; }
            var k = AskSize(fam, cur);
            if (k == null) return;
            int skipped = 0;
            Edit(runs, (pl, d) => { if (d.FamilyId == famId) d.SizeKey = k; else skipped++; });
            if (skipped > 0) Msg($"{skipped} run(s) of another family were not changed.");
        }

        [CommandMethod("OFSYSTEM", CommandFlags.Modal | CommandFlags.UsePickSet)]
        public void ChangeSystem()
        {
            var runs = SelectRuns("Select pipes/ducts to change system: ");
            if (runs.Count == 0) return;
            var codes = Systems.All.Select(x => x.Code).ToList();
            var k = new PromptKeywordOptions($"\nNew system [{string.Join("/", codes)}]", string.Join(" ", codes));
            var r = Ed.GetKeywords(k);
            if (r.Status != PromptStatus.OK) return;
            var sys = Systems.Get(r.StringResult);
            Edit(runs, (pl, d) =>
            {
                d.System = sys.Code;
                Generator.EnsureLayers(pl.Database, pl.Database.TransactionManager.TopTransaction, sys);
                pl.Layer = Systems.PathLayer(sys);
            });
        }

        [CommandMethod("OFTAG", CommandFlags.Modal | CommandFlags.UsePickSet)]
        public void Tag()
        {
            var runs = SelectRuns("Select pipes/ducts to tag/untag: ");
            if (runs.Count == 0) return;
            var r = Ed.GetKeywords(new PromptKeywordOptions("\nTag [On/Off/Suffix]", "On Off Suffix") { AllowNone = false });
            if (r.Status != PromptStatus.OK) return;
            if (r.StringResult == "Suffix")
            {
                var sr = Ed.GetString(new PromptStringOptions("\nSuffix text ('.' to clear): ") { AllowSpaces = true });
                if (sr.Status != PromptStatus.OK) return;
                var suf = sr.StringResult == "." ? "" : sr.StringResult;
                Edit(runs, (pl, d) => { d.Suffix = suf; d.Tag = true; });
            }
            else
            {
                bool on = r.StringResult == "On";
                Edit(runs, (pl, d) => d.Tag = on);
            }
        }

        /// <summary>Splits a run in two at a point (e.g. to change size or system from there).</summary>
        [CommandMethod("OFSPLIT", CommandFlags.Modal)]
        public void Split()
        {
            if (!PickRun("Pick split point on pipe/duct: ", out var run, out double along, out var at)) return;
            using (Doc.LockDocument())
            using (var tr = Doc.Database.TransactionManager.StartTransaction())
            {
                var pl = (Polyline)tr.GetObject(run, OpenMode.ForWrite);
                var d = RunData.Read(pl);
                double len = pl.Length;
                if (along < 1 || along > len - 1) { Msg("Pick away from the ends."); return; }
                var first = new List<Point2d>(); var second = new List<Point2d>();
                double acc = 0; bool split = false;
                for (int i = 0; i < pl.NumberOfVertices; i++)
                {
                    var v = pl.GetPoint2dAt(i);
                    if (i > 0) acc += pl.GetPoint2dAt(i - 1).GetDistanceTo(v);
                    if (!split && acc >= along - 1e-6)
                    {
                        first.Add(at); second.Add(at); split = true;
                        if (v.GetDistanceTo(at) > 1e-3) second.Add(v);
                    }
                    else if (!split) first.Add(v); else second.Add(v);
                }
                var d2 = d.Clone();
                d.EndEvt = VEvt.None; d2.StartEvt = VEvt.None;
                d.Tees = d.Tees.Where(t => t.Dist < along).ToList();
                d2.Tees = d2.Tees.Where(t => t.Dist >= along).Select(t => new TeeEvt { Dist = t.Dist - along, Kind = t.Kind }).ToList();
                d.Valves = d.Valves.Where(v => v.Dist < along).ToList();
                d2.Valves = d2.Valves.Where(v => v.Dist >= along).Select(v => new ValveEvt { Dist = v.Dist - along, Type = v.Type }).ToList();
                var np = (Polyline)pl.Clone();
                SetPts(pl, first); SetPts(np, second);
                var space = (BlockTableRecord)tr.GetObject(pl.OwnerId, OpenMode.ForWrite);
                space.AppendEntity(np); tr.AddNewlyCreatedDBObject(np, true);
                d.Write(pl); d2.Write(np);
                tr.Commit();
            }
            Engine.Process(Doc);
            Msg("Run split in two.");
        }

        [CommandMethod("OFREGEN", CommandFlags.Modal)]
        public void Regen()
        {
            Engine.RegenAll(Doc);
            Msg("OFluid: all pipes/ducts rebuilt.");
        }

        [CommandMethod("OFINFO", CommandFlags.Modal)]
        public void Info()
        {
            if (!PickRun("Select pipe/duct: ", out var run, out _, out _)) return;
            using var tr = Doc.Database.TransactionManager.StartTransaction();
            var b = new Batch(Doc.Database, tr);
            var p = b.Find(run);
            var fam = Catalog.Get(p.Data.FamilyId);
            Msg($"Run {p.H}: {Systems.Get(p.Data.System)} | {fam?.Name} | size {p.Data.SizeKey}" +
                (p.D != null ? $" | OD/W {p.D.W:0.#} mm{(p.D.Joint != "" ? " " + p.D.Joint : "")}" : "") +
                $" | length {p.Length:0} | start {p.Data.StartEvt} | end {p.Data.EndEvt} | tees up/down {p.Data.Tees.Count} | valves {p.Data.Valves.Count} | tag {(p.Data.Tag ? "on" : "off")}");
            if (fam != null) Msg("Source: " + fam.Source);
            tr.Commit();
        }

        [CommandMethod("OFCATALOG", CommandFlags.Modal)]
        public void ReloadCatalog()
        {
            Catalog.Load();
            Msg($"OFluid: {Catalog.Families.Count} families loaded from {Catalog.Folder}. {Catalog.LoadReport.Replace("\n", "; ")}");
            Engine.RegenAll(Doc);
        }
    }
}
