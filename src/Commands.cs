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
    public partial class Commands
    {
        internal static Document Doc => AcApp.DocumentManager.MdiActiveDocument;
        internal static Editor Ed => Doc.Editor;
        internal static void Msg(string s) => Ed.WriteMessage("\n" + s);

        // ------------------------------------------------------------------ helpers

        internal static ObjectId ToRun(Transaction tr, ObjectId id)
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

        internal static List<ObjectId> SelectRuns(string prompt)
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
            if (res.Count == 0) Msg("No OFluid pipes or ducts selected.");
            return res;
        }

        internal static bool PickRun(string prompt, out ObjectId run, out double alongDu, out double alongMm, out Point2d onLine, out int segIdx, out double segS)
        {
            run = ObjectId.Null; alongDu = 0; alongMm = 0; onLine = default; segIdx = 0; segS = 0;
            var r = Ed.GetEntity(new PromptEntityOptions("\n" + prompt));
            if (r.Status != PromptStatus.OK) return false;
            using var tr = Doc.Database.TransactionManager.StartTransaction();
            run = ToRun(tr, r.ObjectId);
            if (run.IsNull) { Msg("That is not an OFluid pipe or duct."); return false; }
            var b = new Batch(Doc.Database, tr);
            var p = b.Find(run);
            if (p == null || p.N < 2) return false;
            var wp = r.PickedPoint.TransformBy(Ed.CurrentUserCoordinateSystem);
            p.Project(new Point2d(wp.X, wp.Y), out segIdx, out segS, out alongDu);
            alongMm = alongDu * b.MmPerUnit;
            onLine = p.Pts[segIdx] + (p.Pts[segIdx + 1] - p.Pts[segIdx]).GetNormal() * segS;
            tr.Commit();
            return true;
        }

        internal static void Edit(IEnumerable<ObjectId> runs, Action<Polyline, RunData> change)
        {
            using (Doc.LockDocument())
            using (var tr = Doc.Database.TransactionManager.StartTransaction())
            {
                foreach (var id in runs)
                {
                    var ent = tr.GetObject(id, OpenMode.ForRead) as Polyline;
                    if (ent == null) continue;
                    var lr = (LayerTableRecord)tr.GetObject(ent.LayerId, OpenMode.ForRead);
                    if (lr.IsLocked) { Msg($"Skipped locked run {ent.Handle}."); continue; }
                    var d = RunData.Read(ent);
                    if (d == null) continue;
                    ent.UpgradeOpen();
                    change(ent, d);
                    d.Write(ent);
                }
                tr.Commit();
            }
            Engine.Process(Doc);
        }

        internal class SnapInfo
        {
            public string What;
            public ObjectId Run;
            public int Port = -1;
            public VEvt TeeKind;
            public RunData Data;
            public double AlongDu;
        }

        internal static Point3d Snap(Point3d wcs, ObjectId exclude, ObjectId exclude2, out SnapInfo info)
        {
            info = null;
            var p2 = new Point2d(wcs.X, wcs.Y);
            using var tr = Doc.Database.TransactionManager.StartTransaction();
            var b = new Batch(Doc.Database, tr);
            double S = b.Scale;
            Point2d? best = null; double bestD = double.MaxValue; int bestRank = 9;
            foreach (var q in b.Paths)
            {
                if (q.Id == exclude || q.Id == exclude2 || q.N < 2) continue;
                double tol = Math.Max(Generator.TolMm, Settings.Current.SnapFactor * (q.D?.W ?? 0)) * S;
                if (!q.Near(p2, tol)) continue;
                for (int j = 0; j < 2; j++)
                {
                    double d = q.PortPt(j).GetDistanceTo(p2);
                    if (d <= tol && (bestRank > 0 || d < bestD))
                    {
                        bestD = d; bestRank = 0; best = q.PortPt(j);
                        info = new SnapInfo
                        {
                            What = q.PortEvt(j) != VEvt.None && q.PortEvt(j) != VEvt.Cap ? "riser of run" : "end of run",
                            Run = q.Id, Port = j, Data = q.Data, AlongDu = j == 0 ? 0 : q.Length,
                        };
                    }
                }
                foreach (var t in q.Data.Tees)
                {
                    if (!q.Locate(t.Dist * S, out int sg, out double ss)) continue;
                    var at = q.Pts[sg] + (q.Pts[sg + 1] - q.Pts[sg]).GetNormal() * ss;
                    double d = at.GetDistanceTo(p2);
                    if (d <= tol && (bestRank > 1 || d < bestD) && bestRank >= 1)
                    {
                        bestD = d; bestRank = 1; best = at;
                        info = new SnapInfo { What = $"tee {t.Kind.ToString().ToLower()}", Run = q.Id, TeeKind = t.Kind, Data = q.Data, AlongDu = t.Dist * S };
                    }
                }
                if (bestRank < 2) continue;
                double dd = q.Project(p2, out int seg, out double s, out double along);
                if (dd <= tol && dd < bestD)
                {
                    bestD = dd; bestRank = 2; best = q.Pts[seg] + (q.Pts[seg + 1] - q.Pts[seg]).GetNormal() * s;
                    info = new SnapInfo { What = "branch (tee)", Run = q.Id, Data = q.Data, AlongDu = along };
                }
            }
            tr.Commit();
            return best.HasValue ? new Point3d(best.Value.X, best.Value.Y, wcs.Z) : wcs;
        }

        static List<Point2d> BuildSnapCache(ObjectId exclude, ObjectId exclude2, out double S, out List<(ObjectId id, List<Point2d> pts, RunData data, Dims dims)> runs)
        {
            runs = new();
            using var tr = Doc.Database.TransactionManager.StartTransaction();
            var b = new Batch(Doc.Database, tr);
            S = b.Scale;
            foreach (var q in b.Paths)
            {
                if (q.Id == exclude || q.Id == exclude2 || q.N < 2) continue;
                runs.Add((q.Id, new List<Point2d>(q.Pts), q.Data.Clone(), q.D));
            }
            tr.Commit();
            return null;
        }

        static SnapTarget QuickSnap(Point3d wcs, double S, List<(ObjectId id, List<Point2d> pts, RunData data, Dims dims)> runs)
        {
            if (runs == null || runs.Count == 0) return null;
            var p2 = new Point2d(wcs.X, wcs.Y);
            Point2d? best = null; double bestD = double.MaxValue; string lbl = "";
            foreach (var (_, pts, _, d) in runs)
            {
                double tol = Math.Max(Generator.TolMm, Settings.Current.SnapFactor * (d?.W ?? 0)) * S;
                var p0 = pts[0]; var p1 = pts[pts.Count - 1];
                double d0 = p0.GetDistanceTo(p2);
                if (d0 <= tol && d0 < bestD) { bestD = d0; best = p0; lbl = "end"; }
                double d1 = p1.GetDistanceTo(p2);
                if (d1 <= tol && d1 < bestD) { bestD = d1; best = p1; lbl = "end"; }
            }
            return best.HasValue ? new SnapTarget { Point = new Point3d(best.Value.X, best.Value.Y, wcs.Z), Label = lbl } : null;
        }

        internal static void ReverseRun(Polyline pl, RunData d, double mmPerUnit)
        {
            var segLensMm = new List<double>();
            for (int i = 0; i < pl.NumberOfVertices - 1; i++)
                segLensMm.Add(pl.GetPoint2dAt(i).GetDistanceTo(pl.GetPoint2dAt(i + 1)) * mmPerUnit);
            double lenMm = pl.Length * mmPerUnit;
            var pts = new List<Point2d>();
            for (int i = pl.NumberOfVertices - 1; i >= 0; i--) pts.Add(pl.GetPoint2dAt(i));
            SetPts(pl, pts);
            (d.StartEvt, d.EndEvt) = (d.EndEvt, d.StartEvt);
            (d.StartRiseM, d.EndRiseM) = (d.EndRiseM, d.StartRiseM);
            d.FlipFlow = !d.FlipFlow;
            foreach (var t in d.Tees) t.Dist = Math.Round(lenMm - t.Dist, 1);
            foreach (var v in d.Valves)
            {
                v.Dist = Math.Round(lenMm - v.Dist, 1);
                v.Flags = GeometryMath.ToggleFlag(v.Flags, 'F');
            }
            d.Breaks = GeometryMath.ReverseBreaks(d.Breaks, segLensMm);
        }

        internal static string AskSize(Family fam, string current)
        {
            if (fam.IsDuct)
            {
                var ps = new PromptStringOptions($"\n{(fam.IsRect ? "Duct size WxH (mm)" : "Duct diameter (mm)")} <{current}>: ") { AllowSpaces = false };
                var r = Ed.GetString(ps);
                if (r.Status != PromptStatus.OK) return null;
                var k = string.IsNullOrWhiteSpace(r.StringResult) ? current : r.StringResult;
                var res = Catalog.Resolve(fam, k);
                return res == null ? Fail($"'{k}' is not a valid size.") : res.Key;
            }
            Msg($"Sizes of {fam.ShortName}: " + string.Join(", ", fam.Sizes.Select(s => s.Label)) + "  (or type any size in mm)");
            var pr = Ed.GetString(new PromptStringOptions($"\nSize <{current}>: ") { AllowSpaces = false });
            if (pr.Status != PromptStatus.OK) return null;
            var key = string.IsNullOrWhiteSpace(pr.StringResult) ? current : pr.StringResult;
            var d = Catalog.Resolve(fam, key);
            if (d != null && d.Custom) Msg($"Custom size {d.Key} - dimensions scaled from nearest catalogue size.");
            return d == null ? Fail($"'{key}' is not a valid size.") : d.Key;
        }

        internal static void SetPts(Polyline pl, List<Point2d> pts)
        {
            while (pl.NumberOfVertices > pts.Count) pl.RemoveVertexAt(pl.NumberOfVertices - 1);
            for (int i = 0; i < pts.Count; i++)
                if (i < pl.NumberOfVertices) { pl.SetPointAt(i, pts[i]); pl.SetBulgeAt(i, 0); }
                else pl.AddVertexAt(i, pts[i], 0, 0, 0);
        }

        internal static string Fail(string m) { Msg(m); return null; }

        internal static RunData NewRunFromSettings(Family fam)
        {
            var s = Settings.Current;
            double? el = null;
            if (!string.IsNullOrWhiteSpace(s.Elevation) && double.TryParse(s.Elevation.Trim().TrimStart('+'), NumberStyles.Float, CultureInfo.InvariantCulture, out double ev))
                el = ev;
            return new RunData
            {
                FamilyId = fam.Id,
                SizeKey = Catalog.Resolve(fam, s.SizeKey).Key,
                System = s.System,
                Tag = s.AutoTag,
                Suffix = s.TagSuffix,
                Elevation = el,
                ElevRef = s.ElevRef,
                Slope = s.Slope,
                InsulationMm = s.InsulationMm,
                MiteredElbow = fam.IsRect && s.DuctMitered,
                UseMLeader = s.UseMLeader,
            };
        }

        // ------------------------------------------------------------------ core commands

        [CommandMethod("OFLUID", CommandFlags.Modal)]
        public void ShowPalette() => Palette.Show();

        [CommandMethod("OFSET", CommandFlags.Modal)]
        public void SetCurrent()
        {
            var s = Settings.Current;
            while (true)
            {
                var fam = Catalog.Get(s.FamilyId);
                Msg($"Current: {s.Discipline} | {s.System} | {fam?.Name ?? s.FamilyId} | {s.SizeKey} | Justify {s.Justification} | Scale 1:{s.PlotScale:0} | Tag {(s.AutoTag ? "On" : "Off")} | Tone {s.ColorTone}");
                var ko = new PromptKeywordOptions("\nChange [Discipline/System/Family/sIze/Justify/Tag/Centreline/eXit]", "Discipline System Family sIze Justify Tag Centreline eXit") { AllowNone = true };
                var r = Ed.GetKeywords(ko);
                if (r.Status != PromptStatus.OK || r.StringResult == "eXit") break;
                switch (r.StringResult)
                {
                    case "Discipline":
                        {
                            var k = new PromptKeywordOptions("\nDiscipline [WaterSupply/Drainage/Firefighting/HVAC]", "WaterSupply Drainage Firefighting HVAC");
                            var kr = Ed.GetKeywords(k); if (kr.Status != PromptStatus.OK) break;
                            ApplyDiscipline(kr.StringResult == "WaterSupply" ? "Water Supply" : kr.StringResult);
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
                    case "Justify":
                        {
                            var kr = Ed.GetKeywords(new PromptKeywordOptions("\nJustification [Center/Left/Right]", "Center Left Right"));
                            if (kr.Status == PromptStatus.OK) { s.Justification = kr.StringResult.Substring(0, 1); Settings.Save(); }
                            break;
                        }
                    case "Tag":
                        {
                            var k = new PromptKeywordOptions("\nAuto tag [ON/OFF/Suffix/MLeader]", "ON OFF Suffix MLeader");
                            var kr = Ed.GetKeywords(k); if (kr.Status != PromptStatus.OK) break;
                            if (kr.StringResult == "Suffix")
                            {
                                var sr = Ed.GetString(new PromptStringOptions("\nTag suffix ('.' for none): ") { AllowSpaces = true });
                                if (sr.Status == PromptStatus.OK) s.TagSuffix = sr.StringResult == "." ? "" : sr.StringResult;
                            }
                            else if (kr.StringResult == "MLeader") s.UseMLeader = !s.UseMLeader;
                            else s.AutoTag = string.Equals(kr.StringResult, "ON", StringComparison.OrdinalIgnoreCase);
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
            disc = Systems.NormalizeDiscipline(disc);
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
            s.Discipline = sys.Discipline;
            var fam = Catalog.Get(s.FamilyId);
            if (fam == null || !fam.Disciplines.Contains(sys.Discipline)) ApplyFamily(sys.DefaultFamily, save: false);
            Settings.Save();
        }

        public static void ApplyFamily(string id, bool save = true)
        {
            var s = Settings.Current;
            var fam = Catalog.Get(id) ?? Catalog.ForDiscipline(s.Discipline).FirstOrDefault();
            if (fam == null) return;
            var prev = Catalog.Get(s.FamilyId);
            bool changed = prev == null || !string.Equals(prev.Id, fam.Id, StringComparison.OrdinalIgnoreCase);
            bool pipeToDuct = changed && fam.IsDuct && prev?.IsDuct != true;
            s.FamilyId = fam.Id;
            var resolvedSize = Catalog.Resolve(fam, s.SizeKey);
            if (resolvedSize == null || (changed && resolvedSize.Custom) || pipeToDuct)
                s.SizeKey = fam.IsRect ? "600x400" : fam.Shape == "round" ? "300" : (fam.Sizes.Count > 1 ? fam.Sizes[1].Key : fam.Sizes[0].Key);
            if (save) Settings.Save();
        }

        public static void ApplyCenterlineVisibility(Document doc)
        {
            var centerLayers = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var sys in Systems.All) centerLayers.Add(Systems.CenterLayer(sys));
            foreach (var code in new[] { "IRR", "SOIL", "WST", "VENT", "RAIN", "FH", "SPR", "FM" })
                centerLayers.Add(Systems.CenterLayer(Systems.Get(code)));
            using (doc.LockDocument())
            using (var tr = doc.Database.TransactionManager.StartTransaction())
            {
                var lt = (LayerTable)tr.GetObject(doc.Database.LayerTableId, OpenMode.ForRead);
                string suf = LayerConfig.Current.CenterSuffix;
                foreach (ObjectId id in lt)
                {
                    var l = (LayerTableRecord)tr.GetObject(id, OpenMode.ForRead);
                    bool isCenter = centerLayers.Contains(l.Name) || (l.Name.StartsWith("OF-") && l.Name.EndsWith(suf));
                    if (isCenter && l.IsOff == Settings.Current.ShowCenterline)
                    {
                        l.UpgradeOpen(); l.IsOff = !Settings.Current.ShowCenterline;
                    }
                }
                tr.Commit();
            }
        }

        [CommandMethod("OFDRAW", CommandFlags.Modal)]
        public void Draw()
        {
            var s = Settings.Current;
            var fam = Catalog.Get(s.FamilyId);
            if (fam == null) { Msg($"Family '{s.FamilyId}' not found. Use OFSET or OFLUID palette."); return; }
            if (Catalog.Resolve(fam, s.SizeKey) == null) { Msg($"Size '{s.SizeKey}' is not valid for {fam.ShortName}."); return; }

            var data = NewRunFromSettings(fam);
            var db = Doc.Database;
            DrawingUnit unit; double uScale, mmPerUnit;
            using (var tr = db.TransactionManager.StartTransaction())
            {
                unit = DrawingConfig.GetUnit(db, tr);
                uScale = UnitScale.ScaleFromMm(unit);
                mmPerUnit = UnitScale.MmPerUnit(unit);
                tr.Commit();
            }

            var pts = new List<Point3d>();
            var rawPts = new List<Point3d>();
            bool startedSnapped = false;
            var runId = ObjectId.Null;
            int keep = 0;
            var otherLevel = ObjectId.Null;
            string normRef = LevelModel.NormalizeRef(data.ElevRef, fam.IsDuct);
            string elBanner = data.Elevation.HasValue ? $" | {normRef} {LevelModel.FormatElev(data.Elevation.Value, normRef)}" : "";
            string insBanner = data.InsulationMm > 0 ? $" | INS {data.InsulationMm:0} mm" : "";
            Msg($"OFluid [{UnitScale.Label(unit)}]: {Systems.Get(data.System)} - {fam.ShortName} {data.SizeKey} | Justify {s.Justification}{(s.WallOffsetMm != 0 ? $" +{s.WallOffsetMm:0} mm" : "")}{elBanner}{insBanner}");

            void Commit(Action<Transaction> act)
            {
                using (var tr = db.TransactionManager.StartTransaction()) { act(tr); tr.Commit(); }
                Engine.Process(Doc);
            }

            RunData Fresh(RunData d)
            {
                var n = d.Clone();
                n.StartEvt = VEvt.None; n.EndEvt = VEvt.None; n.StartRiseM = 0; n.EndRiseM = 0;
                n.Tees.Clear(); n.Valves.Clear(); n.Breaks.Clear();
                return n;
            }

            void NewRunFromLast(RunData d, bool keepWallRef = false)
            {
                var last = pts.Count > 0 ? pts[pts.Count - 1] : (Point3d?)null;
                var lastRaw = rawPts.Count > 0 ? rawPts[rawPts.Count - 1] : last;
                pts.Clear(); rawPts.Clear(); runId = ObjectId.Null; keep = 0;
                if (keepWallRef)
                {
                    if (lastRaw.HasValue) { pts.Add(lastRaw.Value); rawPts.Add(lastRaw.Value); }
                }
                else
                {
                    startedSnapped = true;
                    if (last.HasValue) { pts.Add(last.Value); rawPts.Add(last.Value); }
                }
                data = d;
            }

            bool OnOtherRunBody(Point3d wcs, ObjectId runAtPoint)
            {
                using var tr = db.TransactionManager.StartTransaction();
                var b = new Batch(db, tr);
                bool hit = Generator.HostAt(b, b.Find(runAtPoint), new Point2d(wcs.X, wcs.Y), out _, out _, out _) != null;
                tr.Commit();
                return hit;
            }

            void AdoptBranchContext(RunData other)
            {
                data.System = other.System;
                var otherFam = Catalog.Get(other.FamilyId);
                var myFam = Catalog.Get(data.FamilyId);
                bool bothDucts = otherFam?.IsDuct == true && myFam?.IsDuct == true;
                if (other.FamilyId != data.FamilyId && !bothDucts) { data.FamilyId = other.FamilyId; data.SizeKey = other.SizeKey; }
            }

            void StartOn(Point3d at, SnapInfo si)
            {
                if (si == null || si.Data == null) return;
                var other = si.Data;
                if (si.Port >= 0)
                {
                    var ev = si.Port == 0 ? other.StartEvt : other.EndEvt;
                    if (ev != VEvt.None && ev != VEvt.Cap)
                    {
                        data = Fresh(other); data.Tag = s.AutoTag && other.Tag;
                        if (ev != VEvt.Both) otherLevel = si.Run;
                        Msg($"  -> continuing from riser ({(ev == VEvt.Up ? "upper" : ev == VEvt.Down ? "lower" : "same")} level), size {data.SizeKey}.");
                        return;
                    }
                    // If this port sits on the body of a matching host run, keep the new branch separate so a 4-way Cross (or two wyes) forms.
                    if (ev == VEvt.None && OnOtherRunBody(at, si.Run))
                    {
                        AdoptBranchContext(other);
                        Msg("  -> new branch at existing junction.");
                        return;
                    }
                    if (other.IsFlex != data.IsFlex)
                    {
                        AdoptBranchContext(other);
                        Msg("  -> starting separate run from flex/rigid end.");
                        return;
                    }
                    bool sameFam = other.FamilyId == data.FamilyId;
                    if (sameFam && other.SizeKey != data.SizeKey)
                    {
                        data.System = other.System;
                        Msg($"  -> new size {data.SizeKey} from end of {other.SizeKey} run (reducer added).");
                        return;
                    }
                    var id = si.Run;
                    var loaded = new List<Point3d>();
                    Commit(tr =>
                    {
                        var pl = (Polyline)tr.GetObject(id, OpenMode.ForWrite);
                        var d = RunData.Read(pl);
                        if (si.Port == 0) { ReverseRun(pl, d, mmPerUnit); Engine.ForgetLastPts(id); d.Write(pl); }
                        for (int i = 0; i < pl.NumberOfVertices; i++) { var v = pl.GetPoint2dAt(i); loaded.Add(new Point3d(v.X, v.Y, pl.Elevation)); }
                        data = d;
                    });
                    pts.Clear(); pts.AddRange(loaded);
                    rawPts.Clear(); rawPts.AddRange(loaded);
                    runId = id; keep = pts.Count;
                    Msg($"  -> continuing run ({data.SizeKey} {data.System}).");
                    return;
                }
                if (si.TeeKind != VEvt.None)
                {
                    data = Fresh(other); data.Tag = s.AutoTag && other.Tag;
                    otherLevel = si.Run;
                    Msg($"  -> branch from tee {si.TeeKind.ToString().ToLower()}, size {data.SizeKey}.");
                    return;
                }
                AdoptBranchContext(other);
            }

            while (true)
            {
                var curFam = Catalog.Get(data.FamilyId) ?? fam;
                var curDims = Catalog.Resolve(curFam, data.SizeKey);
                uint sysRgb = Systems.Get(data.System).GetRgb(s.ColorTone);

                string[] kws = pts.Count == 0
                    ? new[] { "Size", "Justify", "Offset", "Elevation", "Rise", "Drop", "riserTee", "Cap" }
                    : new[] { "Size", "Justify", "Offset", "Elevation", "Rise", "Drop", "riserTee", "Cap", "Undo" };
                string prText = pts.Count == 0
                    ? "\nStart point: "
                    : "\nNext point <finish>: ";

                BuildSnapCache(runId, pts.Count == 0 ? ObjectId.Null : otherLevel, out double snapS, out var snapRuns);
                string activeJust = startedSnapped ? "C" : s.Justification;
                var jigBase = rawPts.Count > 0 ? rawPts[rawPts.Count - 1] : Point3d.Origin;
                var jig = new RunDrawJig(rawPts.Count > 0, jigBase,
                    curDims, data.InsulationMm, snapS, activeJust, s.WallOffsetMm, sysRgb, prText, kws,
                    p => QuickSnap(p, snapS, snapRuns));

                var jr = Ed.Drag(jig);
                if (jr.Status == PromptStatus.None || jr.Status == PromptStatus.Cancel) break;

                if (jr.Status == PromptStatus.Keyword)
                {
                    switch (jig.Keyword)
                    {
                        case "Size":
                            {
                                var k = AskSize(curFam, data.SizeKey);
                                if (k == null || k == data.SizeKey) break;
                                if (runId.IsNull) data.SizeKey = k;
                                else { var d = Fresh(data); d.SizeKey = k; NewRunFromLast(d, keepWallRef: !startedSnapped); }
                                Msg($"Size {k}{(pts.Count > 0 ? " - reducer added at change point" : "")}.");
                                break;
                            }
                        case "Justify":
                            {
                                var kr = Ed.GetKeywords(new PromptKeywordOptions("\nJustification [Center/Left/Right]", "Center Left Right"));
                                if (kr.Status == PromptStatus.OK) { s.Justification = kr.StringResult.Substring(0, 1); Settings.Save(); }
                                break;
                            }
                        case "Offset":
                            {
                                var dr = Ed.GetDouble(new PromptDoubleOptions($"\nWall clearance offset (mm) <{s.WallOffsetMm:0}>: ") { AllowNegative = false, DefaultValue = s.WallOffsetMm });
                                if (dr.Status == PromptStatus.OK) { s.WallOffsetMm = dr.Value; Settings.Save(); }
                                break;
                            }
                        case "Elevation":
                            {
                                var sr = Ed.GetString(new PromptStringOptions($"\nElevation in m (e.g. +3.10, '.' clear) <{s.Elevation}>: "));
                                if (sr.Status == PromptStatus.OK)
                                {
                                    s.Elevation = sr.StringResult == "." ? "" : sr.StringResult.Trim();
                                    Settings.Save();
                                    if (double.TryParse(s.Elevation.TrimStart('+'), NumberStyles.Float, CultureInfo.InvariantCulture, out double elv)) data.Elevation = elv;
                                    else data.Elevation = null;
                                }
                                break;
                            }
                        case "Rise":
                        case "Drop":
                        case "riserTee":
                        case "Cap":
                            {
                                var ev = jig.Keyword == "Rise" ? VEvt.Up : jig.Keyword == "Drop" ? VEvt.Down : jig.Keyword == "Cap" ? VEvt.Cap : VEvt.Both;
                                string word = ev == VEvt.Both ? "riser tee" : ev == VEvt.Cap ? "end cap" : ev == VEvt.Up ? "elbow up" : "elbow down";
                                if (runId.IsNull)
                                {
                                    data.StartEvt = data.StartEvt == ev ? VEvt.None : ev;
                                    Msg(data.StartEvt == VEvt.None ? "Start event removed." : $"Run starts with {word}.");
                                    break;
                                }
                                double riseH = 0;
                                if (ev == VEvt.Up || ev == VEvt.Down)
                                {
                                    var hr = Ed.GetDouble(new PromptDoubleOptions("\nRise/drop height in m (Enter=0) <0>: ") { AllowNegative = false, DefaultValue = 0 });
                                    if (hr.Status == PromptStatus.OK) riseH = hr.Value;
                                }
                                var rid = runId; var dd = data;
                                Commit(tr =>
                                {
                                    var pl = (Polyline)tr.GetObject(rid, OpenMode.ForWrite);
                                    dd.EndEvt = ev;
                                    if (riseH > 1e-6) dd.EndRiseM = riseH;
                                    dd.Write(pl);
                                });
                                if (ev == VEvt.Both || ev == VEvt.Cap) { Msg($"{word} added."); return; }
                                var nd = Fresh(data);
                                if (nd.Elevation.HasValue && riseH > 1e-6)
                                    nd.Elevation += ev == VEvt.Up ? riseH : -riseH;
                                NewRunFromLast(nd);
                                otherLevel = rid;
                                Msg($"{word} added{(riseH > 1e-6 ? $" ({riseH:0.##} m)" : "")}. Continue on {(ev == VEvt.Up ? "upper" : "lower")} level (Enter to finish).");
                                break;
                            }
                        case "Undo":
                            {
                                if (pts.Count == 0) break;
                                if (!runId.IsNull && pts.Count <= keep) { Msg("Nothing more to undo in this command."); break; }
                                pts.RemoveAt(pts.Count - 1);
                                if (rawPts.Count > 0) rawPts.RemoveAt(rawPts.Count - 1);
                                if (!runId.IsNull)
                                {
                                    var id = runId;
                                    if (pts.Count < 2) { Commit(tr => tr.GetObject(id, OpenMode.ForWrite).Erase()); runId = ObjectId.Null; }
                                    else
                                    {
                                        double undoShift = startedSnapped ? 0 : jig.LateralShiftDu();
                                        if (!startedSnapped && rawPts.Count >= 2)
                                        {
                                            var raw2d = rawPts.Select(p => new Pt2(p.X, p.Y)).ToList();
                                            var shifted = Math.Abs(undoShift) > 1e-6 ? GeometryMath.ComputeParallelPath(raw2d, undoShift) : raw2d;
                                            pts.Clear();
                                            foreach (var sp in shifted) pts.Add(new Point3d(sp.X, sp.Y, rawPts[0].Z));
                                            Commit(tr => { var pl = (Polyline)tr.GetObject(id, OpenMode.ForWrite); SetPts(pl, pts.Select(p => new Point2d(p.X, p.Y)).ToList()); });
                                        }
                                        else Commit(tr => { var pl = (Polyline)tr.GetObject(id, OpenMode.ForWrite); pl.RemoveVertexAt(pl.NumberOfVertices - 1); });
                                    }
                                }
                                break;
                            }
                    }
                    continue;
                }

                if (jr.Status != PromptStatus.OK) break;

                var wcs = jig.CurrentPointWcs;
                wcs = Snap(wcs, runId, pts.Count == 0 ? ObjectId.Null : otherLevel, out SnapInfo si);

                if (pts.Count == 0)
                {
                    startedSnapped = si != null;
                    rawPts.Add(wcs);
                    pts.Add(wcs);
                    if (si != null) StartOn(wcs, si);
                    continue;
                }
                if (si != null) Msg($"  -> connected to {si.What}.");
                if (rawPts[rawPts.Count - 1].DistanceTo(wcs) < 1e-3 * uScale) continue;

                double latShift = startedSnapped ? 0 : jig.LateralShiftDu();
                if (!startedSnapped && si == null)
                {
                    rawPts.Add(wcs);
                    var raw2d = rawPts.Select(p => new Pt2(p.X, p.Y)).ToList();
                    var shifted = Math.Abs(latShift) > 1e-6 ? GeometryMath.ComputeParallelPath(raw2d, latShift) : raw2d;
                    pts.Clear();
                    foreach (var sp in shifted) pts.Add(new Point3d(sp.X, sp.Y, wcs.Z));
                }
                else if (!startedSnapped && si != null && Math.Abs(latShift) > 1e-6 && pts.Count >= 2)
                {
                    var shifted2d = pts.Select(p => new Pt2(p.X, p.Y)).ToList();
                    var raw2d = rawPts.Select(p => new Pt2(p.X, p.Y)).ToList();
                    var joined = GeometryMath.SnapEndToShiftedPath(shifted2d, raw2d, new Pt2(wcs.X, wcs.Y));
                    pts.Clear();
                    foreach (var sp in joined) pts.Add(new Point3d(sp.X, sp.Y, wcs.Z));
                    rawPts.Add(wcs);
                }
                else
                {
                    rawPts.Add(wcs);
                    pts.Add(wcs);
                }

                if (runId.IsNull)
                {
                    var p0 = pts[0]; var p1 = pts[pts.Count - 1];
                    var d = data;
                    Commit(tr =>
                    {
                        DrawingConfig.EnsureSaved(db, tr);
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
                    if (!s.ShowCenterline) ApplyCenterlineVisibility(Doc);
                }
                else
                {
                    var id = runId;
                    var finalPts = pts.Select(p => new Point2d(p.X, p.Y)).ToList();
                    Commit(tr => { var pl = (Polyline)tr.GetObject(id, OpenMode.ForWrite); SetPts(pl, finalPts); });
                }

                bool mergeElevOk = true;
                if (si?.Data != null && data.Elevation.HasValue && si.Data.Elevation.HasValue)
                {
                    var dMe = Catalog.Resolve(Catalog.Get(data.FamilyId), data.SizeKey);
                    var dOt = Catalog.Resolve(Catalog.Get(si.Data.FamilyId), si.Data.SizeKey);
                    if (dMe != null && dOt != null)
                    {
                        double cMe = LevelModel.ToCenterMm(data.Elevation.Value, LevelModel.NormalizeRef(data.ElevRef, dMe.Fam.IsDuct), dMe.H, dMe.WallMm);
                        double cOt = LevelModel.ToCenterMm(si.Data.Elevation.Value, LevelModel.NormalizeRef(si.Data.ElevRef, dOt.Fam.IsDuct), dOt.H, dOt.WallMm);
                        mergeElevOk = Math.Abs(cMe - cOt) <= Math.Abs(dMe.H - dOt.H) * 0.5 + 50.0;
                    }
                }
                if (si != null && si.Port >= 0 && si.Run != runId && si.Data != null
                    && (si.Port == 0 ? si.Data.StartEvt : si.Data.EndEvt) == VEvt.None
                    && si.Data.IsFlex == data.IsFlex && mergeElevOk
                    && si.Data.FamilyId == data.FamilyId && si.Data.SizeKey == data.SizeKey && si.Data.System == data.System
                    && !OnOtherRunBody(wcs, si.Run))
                {
                    var me = runId; var other = si.Run; int oport = si.Port;
                    Commit(tr =>
                    {
                        var pl = (Polyline)tr.GetObject(me, OpenMode.ForWrite);
                        var op = (Polyline)tr.GetObject(other, OpenMode.ForWrite);
                        var d = RunData.Read(pl); var od = RunData.Read(op);
                        if (oport == 1) ReverseRun(op, od, mmPerUnit);
                        int baseSegs = Math.Max(0, pl.NumberOfVertices - 1);
                        double lenMm = pl.Length * mmPerUnit;
                        for (int i = 1; i < op.NumberOfVertices; i++) pl.AddVertexAt(pl.NumberOfVertices, op.GetPoint2dAt(i), 0, 0, 0);
                        d.EndEvt = od.EndEvt;
                        d.EndRiseM = od.EndRiseM;
                        foreach (var t in od.Tees) d.Tees.Add(new TeeEvt { Dist = Math.Round(t.Dist + lenMm, 1), Kind = t.Kind });
                        foreach (var v in od.Valves) d.Valves.Add(new ValveEvt { Dist = Math.Round(v.Dist + lenMm, 1), Type = v.Type, Flags = v.Flags });
                        foreach (var brk in od.Breaks) d.Breaks.Add((brk.seg + baseSegs, brk.a, brk.b));
                        d.Tag = d.Tag || od.Tag;
                        Engine.ForgetLastPts(me);
                        Engine.ForgetLastPts(other);
                        d.Write(pl);
                        op.Erase();
                    });
                    Msg("Joined to existing run.");
                    break;
                }
                if (si != null) { Msg("Run connected."); break; }
            }
        }

        [CommandMethod("OFELBOWUP", CommandFlags.Modal)] public void ElbowUp() => SetEndEvent(VEvt.Up);
        [CommandMethod("OFELBOWDOWN", CommandFlags.Modal)] public void ElbowDown() => SetEndEvent(VEvt.Down);
        [CommandMethod("OFRISERTEE", CommandFlags.Modal)] public void RiserTee() => SetEndEvent(VEvt.Both);

        internal static void SetEndEvent(VEvt ev)
        {
            string lbl = ev == VEvt.Up ? "turns up" : ev == VEvt.Down ? "turns down" : ev == VEvt.Cap ? "gets end cap" : "meets riser tee";
            if (!PickRun($"Select pipe/duct near the end that {lbl}: ", out var run, out _, out double alongMm, out _, out _, out _)) return;
            double mmPerUnit;
            using (var tr = Doc.Database.TransactionManager.StartTransaction())
            { mmPerUnit = UnitScale.MmPerUnit(DrawingConfig.GetUnit(Doc.Database, tr)); tr.Commit(); }
            Edit(new[] { run }, (pl, d) =>
            {
                double lenMm = pl.Length * mmPerUnit;
                if (alongMm <= lenMm / 2)
                {
                    d.StartEvt = ev == VEvt.Cap && d.StartEvt == VEvt.Cap ? VEvt.None : ev;
                    d.StartRiseM = 0;
                }
                else
                {
                    d.EndEvt = ev == VEvt.Cap && d.EndEvt == VEvt.Cap ? VEvt.None : ev;
                    d.EndRiseM = 0;
                }
            });
        }

        [CommandMethod("OFTEEUP", CommandFlags.Modal)] public void TeeUp() => AddTeeEvent(VEvt.Up);
        [CommandMethod("OFTEEDOWN", CommandFlags.Modal)] public void TeeDown() => AddTeeEvent(VEvt.Down);

        static void AddTeeEvent(VEvt ev)
        {
            while (true)
            {
                if (!PickRun($"Pick point on pipe/duct for tee {(ev == VEvt.Up ? "up" : "down")} <exit>: ", out var run, out _, out double alongMm, out _, out _, out _)) return;
                Edit(new[] { run }, (pl, d) => d.Tees.Add(new TeeEvt { Dist = Math.Round(alongMm, 1), Kind = ev }));
            }
        }

        static string _lastValve = "GATE";

        [CommandMethod("OFVALVE", CommandFlags.Modal)]
        public void Valve()
        {
            if (ValveCatalog.All.Count == 0) { Msg("No valve catalogue loaded (Catalogs/Valves/valves.json)."); return; }
            var ids = ValveCatalog.All.Select(v => v.Id).ToList();
            var pk = new PromptKeywordOptions($"\nValve type [{string.Join("/", ids)}] <{_lastValve}>: ", string.Join(" ", ids)) { AllowNone = true };
            var kr = Ed.GetKeywords(pk);
            if (kr.Status == PromptStatus.Cancel || kr.Status == PromptStatus.Error) return;
            if (kr.Status == PromptStatus.OK && !string.IsNullOrEmpty(kr.StringResult)) _lastValve = kr.StringResult;
            var vt = ValveCatalog.Get(_lastValve);
            if (vt == null) { Msg($"Unknown valve '{_lastValve}'."); return; }

            while (true)
            {
                if (!PickRun($"Pick point on pipe/duct for {vt.Name.ToLower()} <exit>: ", out var run, out _, out double alongMm, out _, out int segIdx, out _)) return;
                string note = null;
                Edit(new[] { run }, (pl, d) =>
                {
                    if (!vt.Families.Contains(d.FamilyId, StringComparer.OrdinalIgnoreCase))
                    {
                        note = $"{vt.Name} is not made for {Catalog.Get(d.FamilyId)?.ShortName ?? d.FamilyId}. Options: " +
                               string.Join(", ", ValveCatalog.For(d.FamilyId).Select(v => v.Id));
                        return;
                    }
                    var dims = Catalog.Resolve(Catalog.Get(d.FamilyId), d.SizeKey);
                    if (dims == null) return;
                    double half = vt.Length(dims) * 0.5;
                    var tx = pl.Database.TransactionManager.TopTransaction;
                    double mmPerUnit = UnitScale.MmPerUnit(DrawingConfig.GetUnit(pl.Database, tx));
                    var bInfo = new Batch(pl.Database, tx).Find(pl.ObjectId);
                    var pPts = bInfo != null && bInfo.Pts.Count >= 2 ? bInfo.Pts : null;
                    int segCount = pPts != null ? pPts.Count - 1 : pl.NumberOfVertices - 1;
                    int sIdx = Math.Max(0, Math.Min(segCount - 1, segIdx));
                    Point2d PtAt(int idx) => pPts != null ? pPts[idx] : pl.GetPoint2dAt(idx);
                    // Clamp within the picked pruned straight segment away from interior elbows
                    double segStart = 0;
                    for (int i = 0; i < sIdx; i++) segStart += PtAt(i).GetDistanceTo(PtAt(i + 1)) * mmPerUnit;
                    double segLen = PtAt(sIdx).GetDistanceTo(PtAt(sIdx + 1)) * mmPerUnit;
                    double elbowPad = sIdx > 0 ? dims.E90 : 0;
                    double elbowPadEnd = sIdx < segCount - 1 ? dims.E90 : 0;
                    double minAt = segStart + elbowPad + half;
                    double maxAt = segStart + segLen - elbowPadEnd - half;
                    if (maxAt < minAt)
                    {
                        note = "Segment is too short for this valve clear of adjacent elbows.";
                        return;
                    }
                    double clamped = Math.Max(minAt, Math.Min(maxAt, alongMm));
                    d.Valves.Add(new ValveEvt { Dist = Math.Round(clamped, 1), Type = vt.Id });
                });
                if (note != null) Msg(note);
            }
        }

        [CommandMethod("OFVREMOVE", CommandFlags.Modal)]
        public void RemoveVertical()
        {
            if (!PickRun("Pick near the rise/drop, cap, or valve to remove: ", out var run, out _, out double alongMm, out _, out _, out _)) return;
            double mmPerUnit;
            using (var tr = Doc.Database.TransactionManager.StartTransaction())
            { mmPerUnit = UnitScale.MmPerUnit(DrawingConfig.GetUnit(Doc.Database, tr)); tr.Commit(); }
            Edit(new[] { run }, (pl, d) =>
            {
                double lenMm = pl.Length * mmPerUnit;
                var cands = new List<(double dist, Action act)>();
                if (d.StartEvt != VEvt.None) cands.Add((alongMm, () => { d.StartEvt = VEvt.None; d.StartRiseM = 0; }));
                if (d.EndEvt != VEvt.None) cands.Add((lenMm - alongMm, () => { d.EndEvt = VEvt.None; d.EndRiseM = 0; }));
                foreach (var t in d.Tees.ToList()) cands.Add((Math.Abs(t.Dist - alongMm), () => d.Tees.Remove(t)));
                foreach (var v in d.Valves.ToList()) cands.Add((Math.Abs(v.Dist - alongMm), () => d.Valves.Remove(v)));
                if (cands.Count == 0) { Msg("This run has no rise/drop, cap, or valve."); return; }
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
            var r = Ed.GetKeywords(new PromptKeywordOptions("\nTag [ON/OFF/Suffix/MLeader/MText]", "ON OFF Suffix MLeader MText") { AllowNone = false });
            if (r.Status != PromptStatus.OK) return;
            if (r.StringResult == "Suffix")
            {
                var sr = Ed.GetString(new PromptStringOptions("\nSuffix text ('.' to clear): ") { AllowSpaces = true });
                if (sr.Status != PromptStatus.OK) return;
                var suf = sr.StringResult == "." ? "" : sr.StringResult;
                Edit(runs, (pl, d) => { d.Suffix = suf; d.Tag = true; });
            }
            else if (r.StringResult == "MLeader") Edit(runs, (pl, d) => { d.UseMLeader = true; d.Tag = true; });
            else if (r.StringResult == "MText") Edit(runs, (pl, d) => { d.UseMLeader = false; d.Tag = true; });
            else
            {
                bool on = string.Equals(r.StringResult, "ON", StringComparison.OrdinalIgnoreCase);
                Edit(runs, (pl, d) => d.Tag = on);
            }
        }

        [CommandMethod("OFSPLIT", CommandFlags.Modal)]
        public void Split()
        {
            if (!PickRun("Pick split point on pipe/duct: ", out var run, out double alongDu, out double alongMm, out var at, out _, out _)) return;
            using (Doc.LockDocument())
            using (var tr = Doc.Database.TransactionManager.StartTransaction())
            {
                var pl = (Polyline)tr.GetObject(run, OpenMode.ForWrite);
                var d = RunData.Read(pl);
                double mmPerUnit = UnitScale.MmPerUnit(DrawingConfig.GetUnit(Doc.Database, tr));
                double lenMm = pl.Length * mmPerUnit;
                if (alongMm < 1 || alongMm > lenMm - 1) { Msg("Pick away from the ends."); return; }
                var first = new List<Point2d>(); var second = new List<Point2d>();
                double acc = 0; bool split = false;
                for (int i = 0; i < pl.NumberOfVertices; i++)
                {
                    var v = pl.GetPoint2dAt(i);
                    if (i > 0) acc += pl.GetPoint2dAt(i - 1).GetDistanceTo(v);
                    if (!split && acc >= alongDu - 1e-6)
                    {
                        first.Add(at); second.Add(at); split = true;
                        if (v.GetDistanceTo(at) > 1e-3 / mmPerUnit) second.Add(v);
                    }
                    else if (!split) first.Add(v); else second.Add(v);
                }
                var d2 = d.Clone();
                d.EndEvt = VEvt.None; d.EndRiseM = 0;
                d2.StartEvt = VEvt.None; d2.StartRiseM = 0;
                d.Breaks.Clear(); d2.Breaks.Clear();
                d.Tees = d.Tees.Where(t => t.Dist < alongMm).ToList();
                d2.Tees = d2.Tees.Where(t => t.Dist >= alongMm).Select(t => new TeeEvt { Dist = Math.Round(t.Dist - alongMm, 1), Kind = t.Kind }).ToList();
                d.Valves = d.Valves.Where(v => v.Dist < alongMm).ToList();
                d2.Valves = d2.Valves.Where(v => v.Dist >= alongMm).Select(v => new ValveEvt { Dist = Math.Round(v.Dist - alongMm, 1), Type = v.Type, Flags = v.Flags }).ToList();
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
            Msg("OFluid: all pipes and ducts rebuilt.");
        }

        [CommandMethod("OFINFO", CommandFlags.Modal)]
        public void Info()
        {
            if (!PickRun("Select pipe/duct: ", out var run, out _, out _, out _, out _, out _)) return;
            using var tr = Doc.Database.TransactionManager.StartTransaction();
            var b = new Batch(Doc.Database, tr);
            var p = b.Find(run);
            if (p == null) { tr.Commit(); return; }
            var fam = Catalog.Get(p.Data.FamilyId);
            double lenM = p.Length * b.MmPerUnit / 1000.0;
            string eRef = LevelModel.NormalizeRef(p.Data.ElevRef, fam?.IsDuct ?? false);
            string el = p.Data.Elevation.HasValue ? $"{eRef} {LevelModel.FormatElev(p.Data.Elevation.Value, eRef)} m" : "unset";
            Msg($"Run {p.H}: {Systems.Get(p.Data.System)} | {fam?.ShortName ?? p.Data.FamilyId} {p.Data.SizeKey}" +
                $" | L={lenM:0.00} m | El={el} | Slope={p.Data.Slope:0.##}% | Ins={p.Data.InsulationMm:0} mm" +
                $" | Align={p.Data.Align} | Miter={p.Data.MiteredElbow} | Valves={p.Data.Valves.Count} | Unit={UnitScale.Label(b.Unit)}");
            if (fam != null) Msg("Source: " + fam.Source);
            tr.Commit();
        }

        [CommandMethod("OFCATALOG", CommandFlags.Modal)]
        public void ReloadCatalog()
        {
            Catalog.Load();
            int removed = 0;
            Engine.Suppress(() =>
            {
                using (Doc.LockDocument())
                using (var tr = Doc.Database.TransactionManager.StartTransaction())
                {
                    var b = new Batch(Doc.Database, tr);
                    foreach (var kv in b.Gens)
                    {
                        foreach (var gid in kv.Value)
                        {
                            if (gid.IsNull || gid.IsErased || gid.ObjectClass.DxfName != "INSERT") continue;
                            try
                            {
                                var ge = tr.GetObject(gid, OpenMode.ForRead) as Entity;
                                if (ge == null) continue;
                                var lr = (LayerTableRecord)tr.GetObject(ge.LayerId, OpenMode.ForRead);
                                if (lr.IsLocked) continue;
                                ge.UpgradeOpen();
                                ge.Erase();
                            }
                            catch { }
                        }
                    }
                    removed = FittingGeo.RefreshBlocks(Doc.Database, tr);
                    tr.Commit();
                }
            });
            Msg($"OFluid: {Catalog.Families.Count} families, {ValveCatalog.All.Count} valves loaded ({removed} fitting blocks refreshed).");
            if (!string.IsNullOrEmpty(Catalog.LoadReport)) Msg("OFluid catalogue notes: " + Catalog.LoadReport);
            Msg($"User override folder (upgrade-safe): {Catalog.UserFolder}");
            Engine.RegenAll(Doc);
        }
    }
}
