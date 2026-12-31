using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.EditorInput;
using Autodesk.AutoCAD.Geometry;
using Autodesk.AutoCAD.Runtime;

namespace OFluid
{
    public partial class Commands
    {
        /// <summary>Converts selected single-line Line / Polyline entities into smart OFluid runs.</summary>
        [CommandMethod("OFCONVERT", CommandFlags.Modal | CommandFlags.UsePickSet)]
        public void ConvertToRuns()
        {
            var fam = Catalog.Get(Settings.Current.FamilyId);
            if (fam == null || Catalog.Resolve(fam, Settings.Current.SizeKey) == null)
            { Msg("Select a valid family and size first."); return; }

            var sel = Ed.GetSelection(new PromptSelectionOptions { MessageForAdding = "\nSelect Line or Polyline entities to convert to OFluid: " });
            if (sel.Status != PromptStatus.OK) return;

            var created = new List<ObjectId>();
            int skipped = 0;
            using (Doc.LockDocument())
            using (var tr = Doc.Database.TransactionManager.StartTransaction())
            {
                var db = Doc.Database;
                DrawingConfig.EnsureSaved(db, tr);
                var sys = Systems.Get(Settings.Current.System);
                Generator.EnsureLayers(db, tr, sys);
                RunData.EnsureApp(db, tr);
                string pathLayer = Systems.PathLayer(sys);
                var cache = Engine.GetCache(db, tr);
                var space = (BlockTableRecord)tr.GetObject(db.CurrentSpaceId, OpenMode.ForWrite);
                var baseData = NewRunFromSettings(fam);

                foreach (var id in sel.Value.GetObjectIds())
                {
                    if (id.IsNull || id.IsErased) continue;
                    var ent = tr.GetObject(id, OpenMode.ForRead) as Entity;
                    if (ent == null || RunData.IsPath(ent) || RunData.GenOwner(ent) != null) { skipped++; continue; }
                    var lr = (LayerTableRecord)tr.GetObject(ent.LayerId, OpenMode.ForRead);
                    if (lr.IsLocked) { skipped++; continue; }

                    Polyline pl = null;
                    if (ent is Line ln)
                    {
                        if (ln.Length < 1e-4) { skipped++; continue; }
                        pl = new Polyline { Elevation = ln.StartPoint.Z };
                        pl.AddVertexAt(0, new Point2d(ln.StartPoint.X, ln.StartPoint.Y), 0, 0, 0);
                        pl.AddVertexAt(1, new Point2d(ln.EndPoint.X, ln.EndPoint.Y), 0, 0, 0);
                        ent.UpgradeOpen();
                        ent.Erase();
                    }
                    else if (ent is Polyline src && src.NumberOfVertices >= 2)
                    {
                        pl = (Polyline)src.Clone();
                        src.UpgradeOpen();
                        src.Erase();
                    }
                    else { skipped++; continue; }

                    pl.Layer = pathLayer;
                    pl.ColorIndex = 256;
                    space.AppendEntity(pl);
                    tr.AddNewlyCreatedDBObject(pl, true);
                    baseData.Clone().Write(pl);
                    cache.Paths.Add(pl.ObjectId);
                    created.Add(pl.ObjectId);
                    Engine.Enqueue(pl.ObjectId);
                }
                tr.Commit();
            }
            Engine.Process(Doc);
            Msg($"Converted {created.Count} line(s) to {Settings.Current.System} {Settings.Current.SizeKey}{(skipped > 0 ? $" ({skipped} skipped)" : "")}.");
        }

        /// <summary>Matches discipline, system, material, size, elevation, slope, and insulation from an existing run.</summary>
        [CommandMethod("OFMATCH", CommandFlags.Modal)]
        public void MatchRun()
        {
            if (!PickRun("Pick an OFluid pipe/duct to match: ", out var run, out _, out _, out _, out _, out _)) return;
            using var tr = Doc.Database.TransactionManager.StartTransaction();
            var d = RunData.Read(tr.GetObject(run, OpenMode.ForRead));
            tr.Commit();
            if (d == null) return;
            var s = Settings.Current;
            var sys = Systems.Get(d.System);
            s.Discipline = sys.Discipline;
            s.System = d.System;
            s.FamilyId = d.FamilyId;
            s.SizeKey = d.SizeKey;
            s.ElevRef = LevelModel.NormalizeRef(d.ElevRef, Catalog.Get(d.FamilyId)?.IsDuct ?? false);
            s.Elevation = d.Elevation.HasValue ? LevelModel.FormatElev(d.Elevation.Value, s.ElevRef) : "";
            s.Slope = d.Slope;
            s.InsulationMm = d.InsulationMm;
            s.DuctMitered = d.MiteredElbow;
            Settings.Save();
            Msg($"Matched: {s.Discipline} | {s.System} | {Catalog.Get(s.FamilyId)?.ShortName ?? s.FamilyId} | {s.SizeKey}{(s.Elevation != "" ? $" | {s.ElevRef} {s.Elevation}" : "")}{(s.InsulationMm > 0 ? $" | INS {s.InsulationMm:0} mm" : "")}.");
        }

        /// <summary>Flips valve flow/actuator side, toggles mitered/radius duct elbow, flips shoe/wye flow, or cycles reducer alignment.</summary>
        [CommandMethod("OFFLIP", CommandFlags.Modal)]
        public void FlipRun()
        {
            if (!PickRun("Pick pipe/duct or near a valve to flip: ", out var run, out _, out double alongMm, out _, out _, out _)) return;
            var kr = Ed.GetKeywords(new PromptKeywordOptions("\nFlip [ValveFlow/Actuator/Elbow/BranchFlow/ReducerAlign]", "ValveFlow Actuator Elbow BranchFlow ReducerAlign") { AllowNone = true });
            if (kr.Status == PromptStatus.Cancel) return;
            string mode = kr.Status == PromptStatus.OK ? kr.StringResult : "ValveFlow";
            string msg = "";
            Edit(new[] { run }, (pl, d) =>
            {
                if (mode is "ValveFlow" or "Actuator")
                {
                    if (d.Valves.Count == 0) { msg = "No valve on this run."; return; }
                    var v = d.Valves.OrderBy(x => Math.Abs(x.Dist - alongMm)).First();
                    char bit = mode == "ValveFlow" ? 'F' : 'M';
                    v.Flags = GeometryMath.ToggleFlag(v.Flags, bit);
                    msg = $"Valve {v.Type} flipped ({(string.IsNullOrEmpty(v.Flags) ? "default" : v.Flags)}).";
                }
                else if (mode == "Elbow")
                {
                    d.MiteredElbow = !d.MiteredElbow;
                    msg = d.MiteredElbow ? "Duct elbows set to mitered with turning vanes." : "Duct elbows set to radius.";
                }
                else if (mode == "BranchFlow")
                {
                    d.FlipFlow = !d.FlipFlow;
                    msg = d.FlipFlow ? "Branch shoe / wye direction reversed." : "Branch shoe / wye direction set to default.";
                }
                else if (mode == "ReducerAlign")
                {
                    string nextAlign = d.Align == "C" ? "L" : d.Align == "L" ? "R" : "C";
                    bool applied = true;
                    if (pl != null)
                    {
                        var tr = pl.Database.TransactionManager.TopTransaction;
                        var b = new Batch(pl.Database, tr);
                        var pInfo = b.Find(pl.ObjectId);
                        if (pInfo?.D != null && pInfo.D.Fam.IsDuct && b.Graph != null)
                        {
                            for (int port = 0; port < 2; port++)
                            {
                                var gc = b.Graph.GetConn(pInfo.H.ToString(), port);
                                if (gc == null || (gc.Kind != ConnKind.Inline && gc.Kind != ConnKind.FlushInline)) continue;
                                var qInfo = b.FindByHandle(gc.Other.Id);
                                if (qInfo?.D == null || !qInfo.D.Fam.IsDuct || qInfo.Size <= pInfo.Size) continue;

                                string ph = pInfo.H.ToString();
                                bool hasHosted = b.Paths.Any(r => r != pInfo && (
                                    (b.Graph.GetConn(r.H.ToString(), 0)?.Kind == ConnKind.BodyBranch && string.Equals(b.Graph.GetConn(r.H.ToString(), 0)?.Other?.Id, ph, StringComparison.OrdinalIgnoreCase)) ||
                                    (b.Graph.GetConn(r.H.ToString(), 1)?.Kind == ConnKind.BodyBranch && string.Equals(b.Graph.GetConn(r.H.ToString(), 1)?.Other?.Id, ph, StringComparison.OrdinalIgnoreCase))));
                                bool farConnSingleSeg = pl.NumberOfVertices == 2 && b.Graph.GetConn(ph, 1 - port) != null;
                                if (hasHosted || farConnSingleSeg)
                                {
                                    msg = hasHosted
                                        ? "ReducerAlign refused: small run hosts branch take-offs that would disconnect."
                                        : "ReducerAlign refused: single-segment run has its far end connected.";
                                    applied = false;
                                    break;
                                }

                                var outDir = pInfo.PortOut(port);
                                var latPerp = outDir.GetPerpendicularVector();
                                double curLat = (pInfo.PortPt(port) - qInfo.PortPt(gc.OtherPort)).DotProduct(latPerp);
                                double halfDiff = Math.Abs(qInfo.D.W - pInfo.D.W) * 0.5 * b.Scale;
                                bool bigWider = qInfo.D.W >= pInfo.D.W;
                                double targetLat = nextAlign == "L" ? (bigWider ? halfDiff : -halfDiff) : nextAlign == "R" ? (bigWider ? -halfDiff : halfDiff) : 0.0;
                                double delta = targetLat - curLat;
                                if (Math.Abs(delta) > 1e-4 * b.Scale)
                                {
                                    var pts2d = new List<Pt2>(pl.NumberOfVertices);
                                    for (int i = 0; i < pl.NumberOfVertices; i++)
                                    {
                                        var vp = pl.GetPoint2dAt(i);
                                        pts2d.Add(new Pt2(vp.X, vp.Y));
                                    }
                                    var shifted = GeometryMath.ShiftEndSegment(pts2d, port, new Pt2(latPerp.X, latPerp.Y), delta);
                                    SetPts(pl, shifted.Select(sp => new Point2d(sp.X, sp.Y)).ToList());
                                    Engine.Enqueue(qInfo.Id);
                                }
                                break;
                            }
                        }
                    }
                    if (applied)
                    {
                        d.Align = nextAlign;
                        msg = $"Reducer alignment set to {(d.Align == "C" ? "Concentric" : d.Align == "L" ? "Flat-Left" : "Flat-Right")}.";
                    }
                }
            });
            if (msg != "") Msg(msg);
        }

        /// <summary>Creates a 45 deg / 90 deg plan dogleg offset or an up/down vertical jump between two points on a run.</summary>
        [CommandMethod("OFOFFSET", CommandFlags.Modal)]
        public void OffsetObstacle()
        {
            if (!PickRun("Pick start of offset on pipe/duct: ", out var run, out _, out double d1Mm, out _, out _, out _)) return;
            var p2 = Ed.GetPoint(new PromptPointOptions("\nPick end of offset on the same run: "));
            if (p2.Status != PromptStatus.OK) return;
            var kr = Ed.GetKeywords(new PromptKeywordOptions("\nMode [Plan45/Plan90/JumpUp/JumpDown] <Plan45>: ", "Plan45 Plan90 JumpUp JumpDown") { AllowNone = true });
            if (kr.Status == PromptStatus.Cancel) return;
            string mode = kr.Status == PromptStatus.OK ? kr.StringResult : "Plan45";

            double d2Mm;
            using (var tr = Doc.Database.TransactionManager.StartTransaction())
            {
                var b = new Batch(Doc.Database, tr);
                var p = b.Find(run);
                if (p == null) { tr.Commit(); return; }
                var wp = p2.Value.TransformBy(Ed.CurrentUserCoordinateSystem);
                p.Project(new Point2d(wp.X, wp.Y), out _, out _, out double alongDu);
                d2Mm = alongDu * b.MmPerUnit;
                tr.Commit();
            }

            double lo = Math.Min(d1Mm, d2Mm), hi = Math.Max(d1Mm, d2Mm);
            if (hi - lo < 20) { Msg("Pick two points further apart."); return; }

            if (mode is "JumpUp" or "JumpDown")
            {
                var hRes = Ed.GetDouble(new PromptDoubleOptions("\nJump height in m <0.45>: ") { DefaultValue = 0.45, AllowNegative = false, AllowZero = false });
                if (hRes.Status != PromptStatus.OK) return;
                double jumpM = hRes.Value;
                var ev = mode == "JumpUp" ? VEvt.Up : VEvt.Down;
                using (Doc.LockDocument())
                using (var tr = Doc.Database.TransactionManager.StartTransaction())
                {
                    var pl = (Polyline)tr.GetObject(run, OpenMode.ForWrite);
                    var d = RunData.Read(pl);
                    double mmPerUnit = UnitScale.MmPerUnit(DrawingConfig.GetUnit(Doc.Database, tr));
                    double S = 1.0 / mmPerUnit;
                    var pts = new List<Pt2>();
                    for (int i = 0; i < pl.NumberOfVertices; i++) pts.Add(new Pt2(pl.GetPoint2dAt(i).X * mmPerUnit, pl.GetPoint2dAt(i).Y * mmPerUnit));

                    var (aMm, restMm) = GeometryMath.SplitPolylineAt(pts, lo);
                    var (mMm, bMm) = GeometryMath.SplitPolylineAt(restMm, hi - lo);
                    if (aMm.Count < 2 || mMm.Count < 2 || bMm.Count < 2)
                    {
                        Msg("Pick jump points strictly inside the run.");
                        return;
                    }

                    var allTees = d.Tees.ToList();
                    var allValves = d.Valves.ToList();
                    var origEndEvt = d.EndEvt;
                    double origEndRise = d.EndRiseM;

                    var dm = d.Clone(); var db2 = d.Clone();
                    d.EndEvt = ev; d.EndRiseM = jumpM; d.Breaks.Clear();
                    d.Tees = allTees.Where(t => t.Dist < lo).Select(t => new TeeEvt { Dist = t.Dist, Kind = t.Kind }).ToList();
                    d.Valves = allValves.Where(v => v.Dist < lo).Select(v => new ValveEvt { Dist = v.Dist, Type = v.Type, Flags = v.Flags }).ToList();

                    dm.StartEvt = VEvt.None; dm.EndEvt = VEvt.None; dm.StartRiseM = 0; dm.EndRiseM = 0; dm.Breaks.Clear();
                    dm.Tees = allTees.Where(t => t.Dist >= lo && t.Dist < hi).Select(t => new TeeEvt { Dist = Math.Round(t.Dist - lo, 1), Kind = t.Kind }).ToList();
                    dm.Valves = allValves.Where(v => v.Dist >= lo && v.Dist < hi).Select(v => new ValveEvt { Dist = Math.Round(v.Dist - lo, 1), Type = v.Type, Flags = v.Flags }).ToList();
                    if (dm.Elevation.HasValue) dm.Elevation += mode == "JumpUp" ? jumpM : -jumpM;

                    db2.StartEvt = ev; db2.StartRiseM = jumpM; db2.EndEvt = origEndEvt; db2.EndRiseM = origEndRise; db2.Breaks.Clear();
                    db2.Tees = allTees.Where(t => t.Dist >= hi).Select(t => new TeeEvt { Dist = Math.Round(t.Dist - hi, 1), Kind = t.Kind }).ToList();
                    db2.Valves = allValves.Where(v => v.Dist >= hi).Select(v => new ValveEvt { Dist = Math.Round(v.Dist - hi, 1), Type = v.Type, Flags = v.Flags }).ToList();

                    var space = (BlockTableRecord)tr.GetObject(pl.OwnerId, OpenMode.ForWrite);
                    var pm = (Polyline)pl.Clone(); var pb = (Polyline)pl.Clone();
                    SetPts(pl, aMm.Select(q => new Point2d(q.X * S, q.Y * S)).ToList());
                    SetPts(pm, mMm.Select(q => new Point2d(q.X * S, q.Y * S)).ToList());
                    SetPts(pb, bMm.Select(q => new Point2d(q.X * S, q.Y * S)).ToList());
                    space.AppendEntity(pm); tr.AddNewlyCreatedDBObject(pm, true);
                    space.AppendEntity(pb); tr.AddNewlyCreatedDBObject(pb, true);
                    d.Write(pl); dm.Write(pm); db2.Write(pb);
                    tr.Commit();
                    Engine.Enqueue(run); Engine.Enqueue(pm.ObjectId); Engine.Enqueue(pb.ObjectId);
                }
                Engine.Process(Doc);
                Msg($"Created {mode} vertical jump ({jumpM:0.##} m).");
                return;
            }

            var dr = Ed.GetDouble(new PromptDoubleOptions("\nOffset distance in mm (positive = left, negative = right) <300>: ") { DefaultValue = 300, AllowNegative = true, AllowZero = false });
            if (dr.Status != PromptStatus.OK) return;
            double ang = mode == "Plan90" ? 90 : 45;
            using (Doc.LockDocument())
            using (var tr = Doc.Database.TransactionManager.StartTransaction())
            {
                var pl = (Polyline)tr.GetObject(run, OpenMode.ForWrite);
                double mmPerUnit = UnitScale.MmPerUnit(DrawingConfig.GetUnit(Doc.Database, tr));
                double S = 1.0 / mmPerUnit;
                var pts = new List<Pt2>();
                for (int i = 0; i < pl.NumberOfVertices; i++) pts.Add(new Pt2(pl.GetPoint2dAt(i).X * mmPerUnit, pl.GetPoint2dAt(i).Y * mmPerUnit));
                var newPts = GeometryMath.ComputePlanOffsetPts(pts, lo, hi, dr.Value, ang);
                SetPts(pl, newPts.Select(q => new Point2d(q.X * S, q.Y * S)).ToList());
                tr.Commit();
                Engine.Enqueue(run);
            }
            Engine.Process(Doc);
            Msg($"Applied {mode} offset ({dr.Value:0} mm).");
        }

        /// <summary>Adds 2D crossing breaks (hidden dashed lower segment) manually or automatically by elevation.</summary>
        [CommandMethod("OFBREAK", CommandFlags.Modal)]
        public void CrossingBreak()
        {
            var kr = Ed.GetKeywords(new PromptKeywordOptions("\nCrossing break mode [Manual/Auto/Clear] <Manual>: ", "Manual Auto Clear") { AllowNone = true });
            if (kr.Status == PromptStatus.Cancel) return;
            string mode = kr.Status == PromptStatus.OK ? kr.StringResult : "Manual";

            if (mode == "Clear")
            {
                var runs = SelectRuns("Select runs to clear crossing breaks: ");
                Edit(runs, (pl, d) => d.Breaks.Clear());
                Msg("Crossing breaks cleared.");
                return;
            }

            if (mode == "Manual")
            {
                if (!PickRun("Pick UPPER pipe/duct: ", out var upper, out _, out _, out _, out _, out _)) return;
                if (!PickRun("Pick LOWER pipe/duct: ", out var lower, out _, out _, out _, out _, out _)) return;
                if (upper == lower) return;
                int added = 0;
                using (Doc.LockDocument())
                using (var tr = Doc.Database.TransactionManager.StartTransaction())
                {
                    var b = new Batch(Doc.Database, tr);
                    added = ApplyBreakPair(tr, b, b.Find(upper), b.Find(lower));
                    tr.Commit();
                }
                Engine.Process(Doc);
                Msg(added > 0 ? $"Added {added} crossing break(s)." : "No intersection found between selected runs.");
                return;
            }

            // Auto: inspect all runs with Elevation set using full vertical envelopes (incl. insulation and wall thickness)
            int total = 0, clashes = 0;
            using (Doc.LockDocument())
            using (var tr = Doc.Database.TransactionManager.StartTransaction())
            {
                var b = new Batch(Doc.Database, tr);
                foreach (var p in b.Paths)
                {
                    // Preserve manual breaks on runs without elevations
                    if (!p.Data.Elevation.HasValue || p.IsLocked) continue;
                    if (p.Data.Breaks.Count > 0)
                    {
                        var ent = (Entity)tr.GetObject(p.Id, OpenMode.ForWrite);
                        p.Data.Breaks.Clear();
                        p.Data.Write(ent);
                    }
                }
                (double bottomMm, double centerMm, double topMm)? EnvelopeMm(PathInfo p) =>
                    p.Data.Elevation.HasValue && p.D != null
                        ? LevelModel.VerticalEnvelopeMm(p.Data.Elevation.Value, LevelModel.NormalizeRef(p.Data.ElevRef, p.D.Fam.IsDuct), p.D.H, p.Data.InsulationMm, p.D.WallMm)
                        : null;
                for (int i = 0; i < b.Paths.Count; i++)
                {
                    var ea = EnvelopeMm(b.Paths[i]);
                    if (!ea.HasValue) continue;
                    for (int j = i + 1; j < b.Paths.Count; j++)
                    {
                        var eb = EnvelopeMm(b.Paths[j]);
                        if (!eb.HasValue) continue;
                        var rel = LevelModel.CompareCrossingEnvelopes(ea.Value, eb.Value);
                        if (rel == LevelModel.CrossingRelation.AClearOverB)
                            total += ApplyBreakPair(tr, b, b.Paths[i], b.Paths[j]);
                        else if (rel == LevelModel.CrossingRelation.BClearOverA)
                            total += ApplyBreakPair(tr, b, b.Paths[j], b.Paths[i]);
                        else if (HasPlanCrossing(b, b.Paths[i], b.Paths[j]))
                            clashes++;
                    }
                }
                tr.Commit();
            }
            Engine.Process(Doc);
            Msg($"Auto-break applied {total} crossing(s) using vertical envelopes{(clashes > 0 ? $" ({clashes} vertical clash(es) skipped - envelopes overlap)" : "")}.");
        }

        static bool HasPlanCrossing(Batch b, PathInfo a, PathInfo c)
        {
            if (a == null || c == null) return false;
            for (int su = 0; su < a.N - 1; su++)
            {
                var u0 = a.Pts[su]; var u1 = a.Pts[su + 1];
                var ud = u1 - u0;
                double mU = Math.Min(0.05, (5.0 * b.Scale) / Math.Max(ud.Length, 1e-6));
                for (int sl = 0; sl < c.N - 1; sl++)
                {
                    var l0 = c.Pts[sl]; var l1 = c.Pts[sl + 1];
                    var ld = l1 - l0;
                    double mL = Math.Min(0.05, (5.0 * b.Scale) / Math.Max(ld.Length, 1e-6));
                    double den = ud.X * ld.Y - ud.Y * ld.X;
                    if (Math.Abs(den) < 1e-8) continue;
                    var w = l0 - u0;
                    double tu = (w.X * ld.Y - w.Y * ld.X) / den;
                    double tl = (w.X * ud.Y - w.Y * ud.X) / den;
                    if (tu > mU && tu < 1.0 - mU && tl > mL && tl < 1.0 - mL) return true;
                }
            }
            return false;
        }

        static int ApplyBreakPair(Transaction tr, Batch b, PathInfo upper, PathInfo lower)
        {
            if (upper == null || lower == null || upper.D == null || lower.D == null || lower.IsLocked) return 0;
            int count = 0;
            double pad = (upper.D.W * 0.5 + upper.Data.InsulationMm + 25.0);
            for (int su = 0; su < upper.N - 1; su++)
            {
                var u0 = upper.Pts[su]; var u1 = upper.Pts[su + 1];
                var ud = u1 - u0;
                double mU = Math.Min(0.05, (5.0 * b.Scale) / Math.Max(ud.Length, 1e-6));
                for (int sl = 0; sl < lower.N - 1; sl++)
                {
                    var l0 = lower.Pts[sl]; var l1 = lower.Pts[sl + 1];
                    var ld = l1 - l0;
                    double mL = Math.Min(0.05, (5.0 * b.Scale) / Math.Max(ld.Length, 1e-6));
                    double den = ud.X * ld.Y - ud.Y * ld.X;
                    if (Math.Abs(den) < 1e-8) continue;
                    var w = l0 - u0;
                    double tu = (w.X * ld.Y - w.Y * ld.X) / den;
                    double tl = (w.X * ud.Y - w.Y * ud.X) / den;
                    if (tu <= mU || tu >= 1.0 - mU || tl <= mL || tl >= 1.0 - mL) continue;
                    double sinAng = Math.Abs(den) / (ud.Length * ld.Length);
                    double halfMm = pad / Math.Max(0.25, sinAng);
                    double midMm = tl * ld.Length * b.MmPerUnit;
                    double segLenMm = ld.Length * b.MmPerUnit;
                    double aMm = Math.Max(0, midMm - halfMm);
                    double bMm = Math.Min(segLenMm, midMm + halfMm);
                    if (bMm > aMm + 1)
                    {
                        lower.Data.Breaks.Add((sl, Math.Round(aMm, 1), Math.Round(bMm, 1)));
                        count++;
                    }
                }
            }
            if (count > 0)
            {
                var ent = (Entity)tr.GetObject(lower.Id, OpenMode.ForWrite);
                lower.Data.Write(ent);
                Engine.Enqueue(lower.Id);
            }
            return count;
        }

        /// <summary>Draws a corrugated flexible duct (round spiral family) between clicked points.</summary>
        [CommandMethod("OFFLEX", CommandFlags.Modal)]
        public void DrawFlex()
        {
            var fam = Catalog.Get("DUCTO") ?? Catalog.Get(Settings.Current.FamilyId);
            if (fam == null) { Msg("Round duct catalogue not found."); return; }
            string size = Catalog.Resolve(fam, Settings.Current.SizeKey) != null && fam.Shape == "round"
                ? Settings.Current.SizeKey : "200";
            var k = AskSize(fam, size);
            if (k == null) return;

            var pts = new List<Point3d>();
            string hostSys = null;
            while (true)
            {
                var po = pts.Count == 0
                    ? new PromptPointOptions("\nFlex duct start point: ")
                    : new PromptPointOptions("\nNext point <finish>: ") { UseBasePoint = true, BasePoint = pts[pts.Count - 1].TransformBy(Ed.CurrentUserCoordinateSystem.Inverse()), AllowNone = true };
                var pr = Ed.GetPoint(po);
                if (pr.Status != PromptStatus.OK) break;
                var rawWcs = pr.Value.TransformBy(Ed.CurrentUserCoordinateSystem);
                if (pts.Count == 0)
                {
                    rawWcs = Snap(rawWcs, ObjectId.Null, ObjectId.Null, out var si);
                    if (si != null)
                    {
                        Msg($"  -> snapped to {si.What}.");
                        if (si.Data != null && Systems.Get(si.Data.System).Discipline == "HVAC") hostSys = si.Data.System;
                    }
                }
                pts.Add(rawWcs);
            }
            if (pts.Count < 2) return;
            // Snap only the end point after finishing intermediate vertices
            var endSnap = Snap(pts[pts.Count - 1], ObjectId.Null, ObjectId.Null, out var endSi);
            if (endSi != null)
            {
                pts[pts.Count - 1] = endSnap;
                Msg($"  -> snapped end to {endSi.What}.");
                if (hostSys == null && endSi.Data != null && Systems.Get(endSi.Data.System).Discipline == "HVAC")
                    hostSys = endSi.Data.System;
            }

            ObjectId id;
            using (Doc.LockDocument())
            using (var tr = Doc.Database.TransactionManager.StartTransaction())
            {
                var db = Doc.Database;
                DrawingConfig.EnsureSaved(db, tr);
                string sysCode = hostSys ?? (Systems.Get(Settings.Current.System).Discipline == "HVAC" ? Settings.Current.System : "SA");
                var sys = Systems.Get(sysCode);
                Generator.EnsureLayers(db, tr, sys);
                RunData.EnsureApp(db, tr);
                var pl = new Polyline { Elevation = pts[0].Z, Layer = Systems.PathLayer(sys), ColorIndex = 256 };
                for (int i = 0; i < pts.Count; i++) pl.AddVertexAt(i, new Point2d(pts[i].X, pts[i].Y), 0, 0, 0);
                var space = (BlockTableRecord)tr.GetObject(db.CurrentSpaceId, OpenMode.ForWrite);
                space.AppendEntity(pl);
                tr.AddNewlyCreatedDBObject(pl, true);
                var d = new RunData
                {
                    FamilyId = fam.Id, SizeKey = k, System = sys.Code, IsFlex = true,
                    Tag = Settings.Current.AutoTag, Suffix = Settings.Current.TagSuffix,
                };
                d.Write(pl);
                id = pl.ObjectId;
                Engine.Enqueue(id);
                tr.Commit();
            }
            Engine.Process(Doc);
            Msg($"Flexible duct {k} mm created.");
        }

        /// <summary>Toggles an end cap or blind flange at a free run end.</summary>
        [CommandMethod("OFCAP", CommandFlags.Modal)]
        public void EndCap() => SetEndEvent(VEvt.Cap);

        /// <summary>Draws N parallel runs (pipe/duct rack) with fixed spacing in one pass.</summary>
        [CommandMethod("OFMULTI", CommandFlags.Modal)]
        public void MultiRun()
        {
            var fam = Catalog.Get(Settings.Current.FamilyId);
            var dims = Catalog.Resolve(fam, Settings.Current.SizeKey);
            if (fam == null || dims == null) { Msg("Select a valid family and size first."); return; }

            var ci = Ed.GetInteger(new PromptIntegerOptions("\nNumber of parallel runs <2>: ") { DefaultValue = 2, LowerLimit = 2, UpperLimit = 12 });
            if (ci.Status != PromptStatus.OK) return;
            double defSpace = Math.Round(dims.W + 150, 0);
            var sd = Ed.GetDouble(new PromptDoubleOptions($"\nCentre-to-centre spacing (mm) <{defSpace:0}>: ") { DefaultValue = defSpace, AllowNegative = false, AllowZero = false });
            if (sd.Status != PromptStatus.OK) return;

            var pts = new List<Pt2>();
            double z = 0;
            while (true)
            {
                var po = pts.Count == 0
                    ? new PromptPointOptions("\nRack start point: ")
                    : new PromptPointOptions("\nNext point <finish>: ") { AllowNone = true, UseBasePoint = true, BasePoint = new Point3d(pts[pts.Count - 1].X, pts[pts.Count - 1].Y, z).TransformBy(Ed.CurrentUserCoordinateSystem.Inverse()) };
                var pr = Ed.GetPoint(po);
                if (pr.Status != PromptStatus.OK) break;
                var w = pr.Value.TransformBy(Ed.CurrentUserCoordinateSystem);
                if (pts.Count == 0) z = w.Z;
                pts.Add(new Pt2(w.X, w.Y));
            }
            if (pts.Count < 2) return;

            using (Doc.LockDocument())
            using (var tr = Doc.Database.TransactionManager.StartTransaction())
            {
                var db = Doc.Database;
                DrawingConfig.EnsureSaved(db, tr);
                double uScale = UnitScale.ScaleFromMm(DrawingConfig.GetUnit(db, tr));
                var sys = Systems.Get(Settings.Current.System);
                Generator.EnsureLayers(db, tr, sys);
                RunData.EnsureApp(db, tr);
                var space = (BlockTableRecord)tr.GetObject(db.CurrentSpaceId, OpenMode.ForWrite);
                var baseData = NewRunFromSettings(fam);

                for (int r = 0; r < ci.Value; r++)
                {
                    double off = r * sd.Value * uScale;
                    var path = GeometryMath.ComputeParallelPath(pts, off);
                    var pl = new Polyline { Elevation = z, Layer = Systems.PathLayer(sys), ColorIndex = 256 };
                    for (int i = 0; i < path.Count; i++) pl.AddVertexAt(i, new Point2d(path[i].X, path[i].Y), 0, 0, 0);
                    space.AppendEntity(pl);
                    tr.AddNewlyCreatedDBObject(pl, true);
                    baseData.Clone().Write(pl);
                    Engine.Enqueue(pl.ObjectId);
                }
                tr.Commit();
            }
            Engine.Process(Doc);
            Msg($"Created {ci.Value} parallel {Settings.Current.System} runs spaced at {sd.Value:0} mm.");
        }

        /// <summary>Sets Elevation (BOD/COD/TOD/BOP/COP/TOP/IL), Slope (%), and Insulation (mm) non-destructively (Enter=keep).</summary>
        [CommandMethod("OFELEV", CommandFlags.Modal | CommandFlags.UsePickSet)]
        public void SetElevation()
        {
            var runs = SelectRuns("Select pipes/ducts to set elevation/slope/insulation: ");
            if (runs.Count == 0) return;

            var rk = Ed.GetKeywords(new PromptKeywordOptions("\nReference [BOD/COD/TOD/BOP/COP/TOP/IL/Keep] <Keep>: ", "BOD COD TOD BOP COP TOP IL Keep") { AllowNone = true });
            if (rk.Status == PromptStatus.Cancel) return;
            string eRef = rk.Status == PromptStatus.OK && rk.StringResult != "Keep" ? rk.StringResult : null;

            var es = Ed.GetString(new PromptStringOptions("\nElevation in m (Enter=keep, '.'=clear): ") { AllowSpaces = false });
            if (es.Status == PromptStatus.Cancel) return;
            bool setEl = false; double? el = null;
            string elRaw = (es.StringResult ?? "").Trim();
            if (elRaw == ".") { setEl = true; el = null; }
            else if (elRaw.Length > 0 && double.TryParse(elRaw.TrimStart('+'), NumberStyles.Float, CultureInfo.InvariantCulture, out double ev)) { setEl = true; el = ev; }

            var ss = Ed.GetString(new PromptStringOptions("\nSlope % (Enter=keep): ") { AllowSpaces = false });
            if (ss.Status == PromptStatus.Cancel) return;
            bool setSlope = false; double slopeVal = 0;
            string slRaw = (ss.StringResult ?? "").Trim();
            if (slRaw.Length > 0 && double.TryParse(slRaw, NumberStyles.Float, CultureInfo.InvariantCulture, out double sv) && sv >= 0) { setSlope = true; slopeVal = sv; }

            var isRes = Ed.GetString(new PromptStringOptions("\nInsulation thickness per side in mm (Enter=keep, 0=none): ") { AllowSpaces = false });
            if (isRes.Status == PromptStatus.Cancel) return;
            bool setIns = false; double insVal = 0;
            string insRaw = (isRes.StringResult ?? "").Trim();
            if (insRaw.Length > 0 && double.TryParse(insRaw, NumberStyles.Float, CultureInfo.InvariantCulture, out double iv) && iv >= 0) { setIns = true; insVal = iv; }

            if (eRef == null && !setEl && !setSlope && !setIns) { Msg("No changes specified."); return; }

            Edit(runs, (pl, d) =>
            {
                if (eRef != null) d.ElevRef = eRef;
                if (setEl) d.Elevation = el;
                if (setSlope) d.Slope = slopeVal;
                if (setIns) d.InsulationMm = insVal;
            });
            Msg($"Updated {runs.Count} run(s){(eRef != null ? $" | Ref={eRef}" : "")}{(setEl ? $" | El={(el.HasValue ? LevelModel.FormatElev(el.Value, eRef ?? Settings.Current.ElevRef) + " m" : "cleared")}" : "")}{(setSlope ? $" | S={slopeVal:0.##}%" : "")}{(setIns ? $" | INS={insVal:0} mm" : "")}.");
        }

        /// <summary>Configures per-drawing units (Auto/mm/cm/m) and plot scale without modifying INSUNITS.</summary>
        [CommandMethod("OFUNITS", CommandFlags.Modal)]
        public void SetUnits()
        {
            string curU = "Auto";
            double curPS = Settings.Current.PlotScale > 0 ? Settings.Current.PlotScale : 100;
            using (var tr = Doc.Database.TransactionManager.StartTransaction())
            {
                if (DrawingConfig.TryRead(Doc.Database, tr, out string u, out double ps)) { curU = u; if (ps > 0) curPS = ps; }
                tr.Commit();
            }
            var uOpts = new PromptKeywordOptions($"\nDrawing units <{curU}>: ") { AllowNone = true };
            uOpts.Keywords.Add("Auto", "Auto", "Auto");
            uOpts.Keywords.Add("MM", "MM", "MM");
            uOpts.Keywords.Add("CM", "CM", "CM");
            uOpts.Keywords.Add("M", "M", "M");
            var uk = Ed.GetKeywords(uOpts);
            if (uk.Status == PromptStatus.Cancel) return;
            string uMode = uk.Status == PromptStatus.OK
                ? uk.StringResult switch { "MM" => "mm", "CM" => "cm", "M" => "m", _ => "Auto" }
                : curU;

            var pr = Ed.GetDouble(new PromptDoubleOptions($"\nPlot scale denominator (e.g. 50, 100, 200) <{curPS:0}>: ") { DefaultValue = curPS, AllowNegative = false, AllowZero = false });
            if (pr.Status != PromptStatus.OK) return;

            using (Doc.LockDocument())
            using (var tr = Doc.Database.TransactionManager.StartTransaction())
            {
                DrawingConfig.Save(Doc.Database, tr, uMode, pr.Value);
                tr.Commit();
            }
            Settings.Current.PlotScale = pr.Value;
            Settings.Save();
            Engine.RegenAll(Doc);
            Msg($"Drawing config saved: Units={uMode} | Scale 1:{pr.Value:0} (INSUNITS untouched).");
        }

        /// <summary>Joins two open run ends by moving only their endpoint vertices (elbow or bridge; never merges metadata).</summary>
        [CommandMethod("OFJOIN", CommandFlags.Modal)]
        public void JoinRuns()
        {
            if (!PickRun("Pick first pipe/duct near the open end to join: ", out var r1, out _, out double along1, out _, out _, out _)) return;
            if (!PickRun("Pick second pipe/duct near the open end to join: ", out var r2, out _, out double along2, out _, out _, out _)) return;
            if (r1 == r2) { Msg("Select two different runs."); return; }

            string mode = "";
            string err = null;
            using (Doc.LockDocument())
            using (var tr = Doc.Database.TransactionManager.StartTransaction())
            {
                var b = new Batch(Doc.Database, tr);
                var p1 = b.Find(r1);
                var p2 = b.Find(r2);
                if (p1 == null || p2 == null || p1.D == null || p2.D == null) { err = "Invalid run selection."; }
                else if (p1.IsLocked || p2.IsLocked) { err = "Cannot join runs on a locked layer."; }
                else if (!string.Equals(p1.Data.FamilyId, p2.Data.FamilyId, StringComparison.OrdinalIgnoreCase)) { err = $"Cannot join different families ({p1.Data.FamilyId} vs {p2.Data.FamilyId})."; }
                else if (!string.Equals(p1.Data.System, p2.Data.System, StringComparison.OrdinalIgnoreCase)) { err = $"Cannot join different systems ({p1.Data.System} vs {p2.Data.System})."; }
                else
                {
                    int port1 = along1 <= p1.Length * b.MmPerUnit * 0.5 ? 0 : 1;
                    int port2 = along2 <= p2.Length * b.MmPerUnit * 0.5 ? 0 : 1;
                    if (p1.PortEvt(port1) != VEvt.None || p2.PortEvt(port2) != VEvt.None)
                        err = "Picked ends must not already have a riser or cap.";
                    else if (b.Graph != null && (b.Graph.GetConn(p1.H.ToString(), port1) != null || b.Graph.GetConn(p2.H.ToString(), port2) != null))
                        err = "Picked end is already connected.";
                    else
                    {
                        double? c1 = p1.Data.Elevation.HasValue ? LevelModel.ToCenterMm(p1.Data.Elevation.Value, LevelModel.NormalizeRef(p1.Data.ElevRef, p1.D.Fam.IsDuct), p1.D.H, p1.D.WallMm) : null;
                        double? c2 = p2.Data.Elevation.HasValue ? LevelModel.ToCenterMm(p2.Data.Elevation.Value, LevelModel.NormalizeRef(p2.Data.ElevRef, p2.D.Fam.IsDuct), p2.D.H, p2.D.WallMm) : null;
                        double elevTol = Math.Abs(p1.D.H - p2.D.H) * 0.5 + 50.0;
                        if (c1.HasValue && c2.HasValue && Math.Abs(c1.Value - c2.Value) > elevTol)
                            err = $"Elevation mismatch ({c1.Value:0} vs {c2.Value:0} mm centerline).";
                        else
                        {
                            var pts1 = p1.Pts.Select(pt => new Pt2(pt.X * b.MmPerUnit, pt.Y * b.MmPerUnit)).ToList();
                            var pts2 = p2.Pts.Select(pt => new Pt2(pt.X * b.MmPerUnit, pt.Y * b.MmPerUnit)).ToList();
                            double flushLat = p1.D.Fam.IsDuct ? Math.Abs(p1.D.W - p2.D.W) * 0.5 : 0;
                            var jr = GeometryMath.ComputeJoinTarget(pts1, port1, pts2, port2, Generator.TolMm, flushLat);
                            if (!jr.Ok) err = jr.Error;
                            else
                            {
                                mode = jr.Mode;
                                var pl1 = (Polyline)tr.GetObject(r1, OpenMode.ForWrite);
                                var pl2 = (Polyline)tr.GetObject(r2, OpenMode.ForWrite);
                                int v1 = port1 == 0 ? 0 : pl1.NumberOfVertices - 1;
                                int v2 = port2 == 0 ? 0 : pl2.NumberOfVertices - 1;
                                pl1.SetPointAt(v1, new Point2d(jr.TargetA.X * b.Scale, jr.TargetA.Y * b.Scale));
                                pl2.SetPointAt(v2, new Point2d(jr.TargetB.X * b.Scale, jr.TargetB.Y * b.Scale));
                                Engine.Enqueue(r1);
                                Engine.Enqueue(r2);
                            }
                        }
                    }
                }
                if (err == null) tr.Commit();
            }
            if (err != null) { Msg("OFJOIN: " + err); return; }
            Engine.Process(Doc);
            Msg($"OFJOIN: joined runs ({mode}).");
        }

        /// <summary>Read-only QA checker over the connection graph with interactive zoom-to-issue.</summary>
        [CommandMethod("OFCHECK", CommandFlags.Modal)]
        public void CheckDrawing()
        {
            var problems = new List<(CheckIssue issue, double runW)>();
            var opens = new List<(CheckIssue issue, double runW)>();
            var notes = new List<string>();
            double uScale = 1.0;
            using (var tr = Doc.Database.TransactionManager.StartTransaction())
            {
                var b = new Batch(Doc.Database, tr);
                uScale = b.Scale;
                if (b.Paths.Count == 0) { tr.Commit(); Msg("OFCHECK: no OFluid runs found."); return; }
                foreach (var p in b.Paths)
                {
                    if (p.D == null)
                        problems.Add((new CheckIssue { Code = "GEOM", Severity = CheckSeverity.Error, RunId = p.H.ToString(), PointMm = new Pt2(p.Pts[0].X * b.MmPerUnit, p.Pts[0].Y * b.MmPerUnit), Message = $"Unknown family/size '{p.Data.FamilyId} {p.Data.SizeKey}' on run {p.H}." }, 300));
                    if (p.IsLocked)
                        notes.Add($"Run {p.H} is on a locked layer.");
                }
                if (b.Graph != null)
                {
                    foreach (var iss in b.Graph.FindIssues(nearMissMaxMm: 50.0))
                    {
                        double w = b.FindByHandle(iss.RunId)?.D?.W ?? 300;
                        if (iss.Code == "OPEN") opens.Add((iss, w));
                        else problems.Add((iss, w));
                    }
                }
                tr.Commit();
            }

            Msg($"OFCHECK: {problems.Count} issue(s) found | {opens.Count} open end(s) (listed separately).");
            for (int i = 0; i < problems.Count; i++)
            {
                var it = problems[i].issue;
                Msg($"  [{i + 1}] {it.Code} ({it.Severity}): {it.Message}");
            }
            if (opens.Count > 0)
                Msg($"  Open ends ({opens.Count}): " + string.Join(", ", opens.Take(12).Select(o => o.issue.RunId)) + (opens.Count > 12 ? ", ..." : ""));
            foreach (var n in notes) Msg("  Note: " + n);

            if (problems.Count == 0 && opens.Count == 0) return;

            int nextIdx = 0;
            while (true)
            {
                var kr = Ed.GetKeywords(new PromptKeywordOptions("\nZoom to [Next/Number/Open/Exit] <Exit>: ", "Next Number Open Exit") { AllowNone = true });
                if (kr.Status != PromptStatus.OK || kr.StringResult == "Exit") break;
                if (kr.StringResult == "Next" && problems.Count > 0)
                {
                    var target = problems[nextIdx % problems.Count];
                    ZoomToMm(target.issue.PointMm, Math.Max(2000, target.runW * 6), uScale);
                    Msg($"Zoomed to issue [{(nextIdx % problems.Count) + 1}]: {target.issue.Message}");
                    nextIdx++;
                }
                else if (kr.StringResult == "Number" && problems.Count > 0)
                {
                    var ni = Ed.GetInteger(new PromptIntegerOptions($"\nIssue number (1..{problems.Count}): ") { LowerLimit = 1, UpperLimit = problems.Count });
                    if (ni.Status == PromptStatus.OK)
                    {
                        var target = problems[ni.Value - 1];
                        ZoomToMm(target.issue.PointMm, Math.Max(2000, target.runW * 6), uScale);
                        Msg($"Zoomed to issue [{ni.Value}]: {target.issue.Message}");
                    }
                }
                else if (kr.StringResult == "Open" && opens.Count > 0)
                {
                    var target = opens[nextIdx % opens.Count];
                    ZoomToMm(target.issue.PointMm, Math.Max(2000, target.runW * 6), uScale);
                    Msg($"Zoomed to open end [{(nextIdx % opens.Count) + 1}/{opens.Count}]: {target.issue.Message}");
                    nextIdx++;
                }
            }
        }

        static void ZoomToMm(Pt2 centerMm, double boxMm, double uScale)
        {
            try
            {
                using var v = Ed.GetCurrentView();
                v.Target = new Point3d(centerMm.X * uScale, centerMm.Y * uScale, v.Target.Z);
                v.CenterPoint = Point2d.Origin;
                double sz = boxMm * uScale;
                v.Height = sz;
                v.Width = sz * 1.4;
                Ed.SetCurrentView(v);
            }
            catch { }
        }

        /// <summary>Layer-based grey architecture background prep (supports xrefs via VISRETAIN=1, colour books, and save/reopen restore).</summary>
        [CommandMethod("OFGREY", CommandFlags.Modal)]
        public void GreyArchitecture()
        {
            const string BackupKey = "OFLUID_GREY_BACKUP";
            const string MetaVisretain = "META:VISRETAIN";
            var kr = Ed.GetKeywords(new PromptKeywordOptions("\nGrey architecture [Apply/Restore/Status] <Apply>: ", "Apply Restore Status") { AllowNone = true });
            if (kr.Status == PromptStatus.Cancel) return;
            string mode = kr.Status == PromptStatus.OK ? kr.StringResult : "Apply";

            if (mode == "Status")
            {
                using var tr = Doc.Database.TransactionManager.StartTransaction();
                var nod = (DBDictionary)tr.GetObject(Doc.Database.NamedObjectsDictionaryId, OpenMode.ForRead);
                if (!nod.Contains(BackupKey)) Msg("OFGREY: not currently applied.");
                else
                {
                    var xr = (Xrecord)tr.GetObject(nod.GetAt(BackupKey), OpenMode.ForRead);
                    int cnt = 0;
                    using (var rb = xr.Data)
                    {
                        if (rb != null)
                            foreach (var tv in rb.AsArray())
                                if (tv.Value is string row && !row.StartsWith("META:", StringComparison.OrdinalIgnoreCase)) cnt++;
                    }
                    Msg($"OFGREY: active ({cnt} backed-up layer(s)).");
                }
                tr.Commit();
                return;
            }

            if (mode == "Restore")
            {
                int restored = 0;
                bool? savedVisretain = null;
                using (Doc.LockDocument())
                using (var tr = Doc.Database.TransactionManager.StartTransaction())
                {
                    var nod = (DBDictionary)tr.GetObject(Doc.Database.NamedObjectsDictionaryId, OpenMode.ForRead);
                    if (!nod.Contains(BackupKey)) { Msg("OFGREY: no backup found to restore."); tr.Commit(); return; }
                    var xr = (Xrecord)tr.GetObject(nod.GetAt(BackupKey), OpenMode.ForRead);
                    var lt = (LayerTable)tr.GetObject(Doc.Database.LayerTableId, OpenMode.ForRead);
                    var remainingLayerValues = new List<TypedValue>();
                    TypedValue? metaVisTv = null;
                    using (var rb = xr.Data)
                    {
                        if (rb != null)
                        {
                            foreach (var tv in rb.AsArray())
                            {
                                if (tv.Value is not string row) continue;
                                int bar = row.LastIndexOf('|');
                                if (bar <= 0) continue;
                                string layerName = row.Substring(0, bar);
                                string spec = row.Substring(bar + 1);
                                if (string.Equals(layerName, MetaVisretain, StringComparison.OrdinalIgnoreCase))
                                {
                                    metaVisTv = tv;
                                    savedVisretain = spec == "1";
                                    continue;
                                }
                                if (!lt.Has(layerName)) { remainingLayerValues.Add(tv); continue; }
                                var lr = (LayerTableRecord)tr.GetObject(lt[layerName], OpenMode.ForRead);
                                if (spec.StartsWith("BOOK:", StringComparison.OrdinalIgnoreCase))
                                {
                                    var parts = spec.Substring(5).Split('\t');
                                    Autodesk.AutoCAD.Colors.Color col = null;
                                    if (parts.Length >= 2)
                                    {
                                        try { col = Autodesk.AutoCAD.Colors.Color.FromNames(parts[1], parts[0]); }
                                        catch { col = null; }
                                    }
                                    if (col == null && parts.Length >= 3)
                                    {
                                        var rgb = parts[2].Split(',');
                                        if (rgb.Length == 3 && byte.TryParse(rgb[0], out byte r) && byte.TryParse(rgb[1], out byte g) && byte.TryParse(rgb[2], out byte bl))
                                            col = Autodesk.AutoCAD.Colors.Color.FromRgb(r, g, bl);
                                    }
                                    if (col != null) { lr.UpgradeOpen(); lr.Color = col; restored++; }
                                    else remainingLayerValues.Add(tv);
                                }
                                else if (spec.StartsWith("RGB:", StringComparison.OrdinalIgnoreCase))
                                {
                                    var rgb = spec.Substring(4).Split(',');
                                    if (rgb.Length == 3 && byte.TryParse(rgb[0], out byte r) && byte.TryParse(rgb[1], out byte g) && byte.TryParse(rgb[2], out byte bl))
                                    { lr.UpgradeOpen(); lr.Color = Autodesk.AutoCAD.Colors.Color.FromRgb(r, g, bl); restored++; }
                                    else remainingLayerValues.Add(tv);
                                }
                                else if (spec.StartsWith("ACI:", StringComparison.OrdinalIgnoreCase) && short.TryParse(spec.Substring(4), out short aci))
                                { lr.UpgradeOpen(); lr.Color = Autodesk.AutoCAD.Colors.Color.FromColorIndex(Autodesk.AutoCAD.Colors.ColorMethod.ByAci, aci); restored++; }
                                else remainingLayerValues.Add(tv);
                            }
                        }
                    }
                    if (remainingLayerValues.Count > 0)
                    {
                        if (metaVisTv.HasValue) remainingLayerValues.Insert(0, metaVisTv.Value);
                        var xrW = (Xrecord)tr.GetObject(nod.GetAt(BackupKey), OpenMode.ForWrite);
                        xrW.Data = new ResultBuffer(remainingLayerValues.ToArray());
                    }
                    else
                    {
                        if (savedVisretain.HasValue) Doc.Database.Visretain = savedVisretain.Value;
                        nod.UpgradeOpen();
                        var xrW = tr.GetObject(nod.GetAt(BackupKey), OpenMode.ForWrite);
                        nod.Remove(BackupKey);
                        xrW.Erase();
                    }
                    tr.Commit();
                }
                Ed.Regen();
                Msg($"OFGREY: restored {restored} layer colour(s){(savedVisretain.HasValue ? $" (VISRETAIN={(savedVisretain.Value ? 1 : 0)})" : "")}.");
                return;
            }

            // Apply
            int greyed = 0, hardCoded = 0, nestedHardCoded = 0;
            using (Doc.LockDocument())
            using (var tr = Doc.Database.TransactionManager.StartTransaction())
            {
                var db = Doc.Database;
                var nod = (DBDictionary)tr.GetObject(db.NamedObjectsDictionaryId, OpenMode.ForRead);
                if (nod.Contains(BackupKey)) { Msg("OFGREY: already applied. Run OFGREY Restore first."); tr.Commit(); return; }

                var b = new Batch(db, tr);
                var ofLayers = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "Defpoints" };
                foreach (var sys in Systems.All)
                {
                    ofLayers.Add(Systems.BodyLayer(sys));
                    ofLayers.Add(Systems.CenterLayer(sys));
                    ofLayers.Add(Systems.TagLayer(sys));
                    ofLayers.Add(Systems.PathLayer(sys));
                    ofLayers.Add(Systems.InsulationLayer(sys));
                }
                foreach (var code in new[] { "IRR", "SOIL", "WST", "VENT", "RAIN", "FH", "SPR", "FM" })
                {
                    var sys = Systems.Get(code);
                    ofLayers.Add(Systems.BodyLayer(sys));
                    ofLayers.Add(Systems.CenterLayer(sys));
                    ofLayers.Add(Systems.TagLayer(sys));
                    ofLayers.Add(Systems.PathLayer(sys));
                    ofLayers.Add(Systems.InsulationLayer(sys));
                }
                foreach (var p in b.Paths)
                {
                    if (tr.GetObject(p.Id, OpenMode.ForRead) is Entity pe) ofLayers.Add(pe.Layer);
                }
                foreach (var kv in b.Gens)
                {
                    foreach (var gid in kv.Value)
                        if (!gid.IsNull && !gid.IsErased && tr.GetObject(gid, OpenMode.ForRead) is Entity ge)
                            ofLayers.Add(ge.Layer);
                }

                bool origVisretain = db.Visretain;
                var lt = (LayerTable)tr.GetObject(db.LayerTableId, OpenMode.ForRead);
                var greyLayerSet = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                var backupValues = new List<TypedValue>
                {
                    new((int)DxfCode.Text, $"{MetaVisretain}|{(origVisretain ? "1" : "0")}"),
                };
                var greyCol = Autodesk.AutoCAD.Colors.Color.FromColorIndex(Autodesk.AutoCAD.Colors.ColorMethod.ByAci, 8);
                foreach (ObjectId lid in lt)
                {
                    var lr = (LayerTableRecord)tr.GetObject(lid, OpenMode.ForRead);
                    if (ofLayers.Contains(lr.Name)) continue;
                    string spec;
                    if (!string.IsNullOrEmpty(lr.Color.BookName) && !string.IsNullOrEmpty(lr.Color.ColorName))
                        spec = $"BOOK:{lr.Color.BookName}\t{lr.Color.ColorName}\t{lr.Color.Red},{lr.Color.Green},{lr.Color.Blue}";
                    else if (lr.Color.ColorMethod == Autodesk.AutoCAD.Colors.ColorMethod.ByColor)
                        spec = $"RGB:{lr.Color.Red},{lr.Color.Green},{lr.Color.Blue}";
                    else
                        spec = $"ACI:{lr.Color.ColorIndex}";
                    backupValues.Add(new TypedValue((int)DxfCode.Text, lr.Name + "|" + spec));
                    lr.UpgradeOpen();
                    lr.Color = greyCol;
                    greyLayerSet.Add(lr.Name);
                    greyed++;
                }

                if (greyed > 0)
                {
                    db.Visretain = true;
                    nod.UpgradeOpen();
                    var xr = new Xrecord { Data = new ResultBuffer(backupValues.ToArray()) };
                    nod.SetAt(BackupKey, xr);
                    tr.AddNewlyCreatedDBObject(xr, true);
                }

                var bt = (BlockTable)tr.GetObject(db.BlockTableId, OpenMode.ForRead);
                var ms = (BlockTableRecord)tr.GetObject(bt[BlockTableRecord.ModelSpace], OpenMode.ForRead);
                var visitedBlocks = new HashSet<ObjectId>();
                void ScanBlock(ObjectId btrId)
                {
                    if (btrId.IsNull || btrId.IsErased || !visitedBlocks.Add(btrId)) return;
                    if (tr.GetObject(btrId, OpenMode.ForRead) is not BlockTableRecord btr) return;
                    if (btr.Name.StartsWith("OF_", StringComparison.OrdinalIgnoreCase)) return;
                    foreach (ObjectId nid in btr)
                    {
                        if (nid.IsNull || nid.IsErased) continue;
                        if (tr.GetObject(nid, OpenMode.ForRead) is not Entity ne) continue;
                        if (RunData.IsPath(ne) || RunData.GenOwner(ne) != null) continue;
                        if (ne.ColorIndex != 256 && ne.ColorIndex != 0 &&
                            (string.Equals(ne.Layer, "0", StringComparison.OrdinalIgnoreCase) || greyLayerSet.Contains(ne.Layer)))
                            nestedHardCoded++;
                        if (ne is BlockReference nbr) ScanBlock(nbr.BlockTableRecord);
                    }
                }
                foreach (ObjectId eid in ms)
                {
                    if (eid.IsNull || eid.IsErased) continue;
                    if (tr.GetObject(eid, OpenMode.ForRead) is not Entity ent) continue;
                    if (RunData.IsPath(ent) || RunData.GenOwner(ent) != null) continue;
                    if (greyLayerSet.Contains(ent.Layer) && ent.ColorIndex != 256 && ent.ColorIndex != 0) hardCoded++;
                    if (ent is BlockReference br) ScanBlock(br.BlockTableRecord);
                }
                tr.Commit();
            }
            Ed.Regen();
            string note = "";
            if (hardCoded > 0 || nestedHardCoded > 0)
                note = $" Note: {hardCoded} top-level and {nestedHardCoded} nested block entity/entities have hard-coded non-ByLayer colours.";
            Msg($"OFGREY: set {greyed} layer(s) to ACI 8{(greyed > 0 ? " (VISRETAIN=1, OFluid layers untouched)." : ".")}{note}");
        }

        /// <summary>Bill of Quantities: lengths (m), duct area/gauge/weight (m2, kg), fittings (true A->B sizes), and valves to Excel .xlsx, AutoCAD Table, and/or UTF-8 CSV.</summary>
        [CommandMethod("OFBOQ", CommandFlags.Modal)]
        public void Boq()
        {
            var report = new BoqReport();
            double uScale = 1.0, ps = 100.0;
            using (var tr = Doc.Database.TransactionManager.StartTransaction())
            {
                var b = new Batch(Doc.Database, tr);
                uScale = b.Scale;
                ps = b.PlotScale > 0 ? b.PlotScale : 100.0;
                double wf = DuctGaugeCatalog.Current.WasteFactor;
                foreach (var p in b.Paths)
                {
                    if (p.D == null) continue;
                    var sys = Systems.Get(p.Data.System);
                    double lenM = p.Length * b.MmPerUnit / 1000.0;
                    double riseM = (RunGraph.IsRiser(p.Data.StartEvt) ? Math.Max(0, p.Data.StartRiseM) : 0)
                                 + (RunGraph.IsRiser(p.Data.EndEvt) ? Math.Max(0, p.Data.EndRiseM) : 0);
                    double totalM = lenM + riseM;
                    if (p.Data.IsFlex)
                    {
                        report.Add(sys.Discipline, sys.Code, "Flex", "Flexible duct", p.D.Label, "m", lenM);
                    }
                    else if (p.D.Fam.IsDuct)
                    {
                        var (ga, thk, kgM2) = DuctGaugeCatalog.Lookup(p.D);
                        double areaM2 = BoqBuilder.DuctAreaM2(p.D, totalM);
                        report.Add(sys.Discipline, sys.Code, "Duct", p.D.Fam.ShortName, p.D.Label, "m", totalM);
                        report.Add(sys.Discipline, sys.Code, "Duct", $"{p.D.Fam.ShortName} sheet area ({ga} ga)", p.D.Label, "m2", areaM2);
                        report.Add(sys.Discipline, sys.Code, "Duct", $"{p.D.Fam.ShortName} weight ({ga} ga)", p.D.Label, "kg", areaM2 * wf * kgM2);
                        report.AddDuctGauge(sys.Code, ga, thk, kgM2, areaM2, wf);
                    }
                    else
                    {
                        report.Add(sys.Discipline, sys.Code, "Pipe", p.D.Fam.ShortName, p.D.Label, "m", totalM);
                    }
                    if (p.Data.InsulationMm > 0)
                        report.Add(sys.Discipline, sys.Code, "Insulation", $"Insulation {p.Data.InsulationMm:0} mm", p.D.Label, "m", p.Data.IsFlex ? lenM : totalM);

                    string hs = p.H.ToString();
                    if (b.Gens.TryGetValue(hs, out var gens))
                    {
                        foreach (var gid in gens)
                        {
                            if (gid.IsNull || gid.IsErased || gid.ObjectClass.DxfName != "INSERT") continue;
                            var ge = tr.GetObject(gid, OpenMode.ForRead);
                            var role = RunData.GenRole(ge) ?? "";
                            string cat = role.StartsWith("VALVE", StringComparison.OrdinalIgnoreCase) ? "Valve" : "Fitting";
                            string sz = BoqBuilder.ExtractRoleSize(role, p.D.Label);
                            report.Add(sys.Discipline, sys.Code, cat, BoqBuilder.DescribeRole(role), sz, "nos", 1);
                        }
                    }
                }
                tr.Commit();
            }

            foreach (var line in report.ToSummaryLines()) Msg(line);
            Msg(BoqReport.MeasurementNote);
            if (report.Items.Count == 0) return;

            var ok = Ed.GetKeywords(new PromptKeywordOptions("\nOutput [Table/Xlsx/CSV/All/None] <Xlsx>: ", "Table Xlsx CSV All None") { AllowNone = true });
            if (ok.Status == PromptStatus.Cancel) return;
            string mode = ok.Status == PromptStatus.OK ? ok.StringResult : "Xlsx";
            if (mode == "None") return;

            bool ConfirmOverwrite(string path)
            {
                if (!File.Exists(path)) return true;
                var ow = Ed.GetKeywords(new PromptKeywordOptions($"\nFile already exists ({path}). Overwrite? [Yes/No] <No>: ", "Yes No") { AllowNone = true });
                return ow.Status == PromptStatus.OK && ow.StringResult == "Yes";
            }

            string fallbackDir = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);

            if (mode is "Xlsx" or "All")
            {
                var defXlsx = BoqBuilder.BuildDefaultExportPath(Doc?.Name, fallbackDir, "xlsx");
                var pr = Ed.GetString(new PromptStringOptions($"\nExcel .xlsx path <{defXlsx}>: ") { AllowSpaces = true });
                if (pr.Status == PromptStatus.OK)
                {
                    var path = string.IsNullOrWhiteSpace(pr.StringResult) ? defXlsx : pr.StringResult.Trim().Trim('"');
                    if (!ConfirmOverwrite(path))
                        Msg("XLSX export skipped.");
                    else
                    {
                        try
                        {
                            XlsxWriter.Write(path, report.ToXlsxSheets());
                            Msg("BOQ Excel workbook written to " + path);
                        }
                        catch (System.Exception ex) { Msg("XLSX write failed: " + ex.Message); }
                    }
                }
            }

            if (mode is "CSV" or "All")
            {
                var defPath = BoqBuilder.BuildDefaultExportPath(Doc?.Name, fallbackDir, "csv");
                var pr = Ed.GetString(new PromptStringOptions($"\nCSV file path <{defPath}>: ") { AllowSpaces = true });
                if (pr.Status == PromptStatus.OK)
                {
                    var path = string.IsNullOrWhiteSpace(pr.StringResult) ? defPath : pr.StringResult.Trim().Trim('"');
                    if (!ConfirmOverwrite(path))
                        Msg("CSV export skipped.");
                    else
                    {
                        try
                        {
                            Directory.CreateDirectory(Path.GetDirectoryName(path) ?? ".");
                            File.WriteAllText(path, report.ToCsv(), new UTF8Encoding(true));
                            Msg("BOQ CSV (UTF-8 BOM) written to " + path);
                        }
                        catch (System.Exception ex) { Msg("CSV write failed: " + ex.Message); }
                    }
                }
            }

            if (mode is "Table" or "All")
            {
                var ptRes = Ed.GetPoint(new PromptPointOptions("\nInsertion point for BOQ table: "));
                if (ptRes.Status != PromptStatus.OK) return;
                var items = report.Sorted();
                using (Doc.LockDocument())
                using (var tr = Doc.Database.TransactionManager.StartTransaction())
                {
                    var db = Doc.Database;
                    bool inPaper = !db.TileMode && db.CurrentSpaceId != SymbolUtilityServices.GetBlockModelSpaceId(db);
                    double tblUnit = inPaper ? 1.0 : ps * uScale;
                    var tbl = new Table
                    {
                        TableStyle = db.Tablestyle,
                        Position = ptRes.Value.TransformBy(Ed.CurrentUserCoordinateSystem),
                    };
                    tbl.SetSize(items.Count + 3, 7);
                    double mar = 1.0 * tblUnit;
                    #pragma warning disable CS0618
                    for (int r = 0; r < items.Count + 3; r++)
                        for (int c = 0; c < 7; c++)
                            tbl.SetMargin(r, c, CellMargins.Top | CellMargins.Bottom | CellMargins.Left | CellMargins.Right, mar);
                    #pragma warning restore CS0618
                    double rowH = 8.0 * tblUnit;
                    double txtH = 2.6 * tblUnit;
                    tbl.SetRowHeight(rowH * 1.2);
                    double[] widths = { 34, 18, 22, 58, 30, 16, 22 };
                    for (int c = 0; c < widths.Length; c++) tbl.Columns[c].Width = widths[c] * tblUnit;
                    tbl.MergeCells(CellRange.Create(tbl, 0, 0, 0, 6));
                    tbl.Cells[0, 0].TextString = "OFluid Bill of Quantities (Ozil)";
                    tbl.Cells[0, 0].TextHeight = txtH * 1.2;
                    tbl.Cells[0, 0].Alignment = CellAlignment.MiddleCenter;
                    string[] hdr = { "Discipline", "System", "Category", "Description", "Size", "Unit", "Qty" };
                    for (int c = 0; c < hdr.Length; c++)
                    {
                        tbl.Cells[1, c].TextString = hdr[c];
                        tbl.Cells[1, c].TextHeight = txtH;
                    }
                    for (int r = 0; r < items.Count; r++)
                    {
                        var it = items[r];
                        tbl.Cells[r + 2, 0].TextString = it.Discipline;
                        tbl.Cells[r + 2, 1].TextString = it.System;
                        tbl.Cells[r + 2, 2].TextString = it.Category;
                        tbl.Cells[r + 2, 3].TextString = it.Description;
                        tbl.Cells[r + 2, 4].TextString = it.Size;
                        tbl.Cells[r + 2, 5].TextString = it.Unit;
                        tbl.Cells[r + 2, 6].TextString = it.Quantity.ToString("0.00", CultureInfo.InvariantCulture);
                        for (int c = 0; c < 7; c++) tbl.Cells[r + 2, c].TextHeight = txtH * 0.9;
                    }
                    int footerRow = items.Count + 2;
                    tbl.MergeCells(CellRange.Create(tbl, footerRow, 0, footerRow, 6));
                    tbl.Cells[footerRow, 0].TextString = BoqReport.MeasurementNote;
                    tbl.Cells[footerRow, 0].TextHeight = txtH * 0.72;
                    tbl.GenerateLayout();
                    var space = (BlockTableRecord)tr.GetObject(db.CurrentSpaceId, OpenMode.ForWrite);
                    space.AppendEntity(tbl);
                    tr.AddNewlyCreatedDBObject(tbl, true);
                    tr.Commit();
                }
                Msg($"Inserted BOQ table ({items.Count} rows).");
            }
        }
    }
}
