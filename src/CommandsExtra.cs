using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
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
            s.ElevRef = string.IsNullOrEmpty(d.ElevRef) ? "BOD" : d.ElevRef;
            s.Elevation = d.Elevation.HasValue ? d.Elevation.Value.ToString("+0.00;-0.00;0.00", CultureInfo.InvariantCulture) : "";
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
                    string cur = v.Flags ?? "";
                    v.Flags = cur.IndexOf(bit) >= 0 ? cur.Replace(bit.ToString(), "") : cur + bit;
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
                    d.Align = d.Align == "C" ? "L" : d.Align == "L" ? "R" : "C";
                    msg = $"Reducer alignment set to {(d.Align == "C" ? "Concentric" : d.Align == "L" ? "Flat-Left" : "Flat-Right")}.";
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
                // Split out the middle section into a separate jumped run with paired risers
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
                    GeometryMath.Locate(pts, lo, out var pLo);
                    GeometryMath.Locate(pts, hi, out var pHi);

                    var aPts = new List<Point2d> { pl.GetPoint2dAt(0), new(pLo.X * S, pLo.Y * S) };
                    var mPts = new List<Point2d> { new(pLo.X * S, pLo.Y * S), new(pHi.X * S, pHi.Y * S) };
                    var bPts = new List<Point2d> { new(pHi.X * S, pHi.Y * S), pl.GetPoint2dAt(pl.NumberOfVertices - 1) };

                    var dm = d.Clone(); var db2 = d.Clone();
                    d.EndEvt = ev; d.Tees.Clear(); d.Valves.Clear();
                    dm.StartEvt = VEvt.None; dm.EndEvt = VEvt.None; dm.Tees.Clear(); dm.Valves.Clear();
                    if (dm.Elevation.HasValue) dm.Elevation += mode == "JumpUp" ? 0.45 : -0.45;
                    db2.StartEvt = ev; db2.Tees.Clear(); db2.Valves.Clear();

                    var space = (BlockTableRecord)tr.GetObject(pl.OwnerId, OpenMode.ForWrite);
                    var pm = (Polyline)pl.Clone(); var pb = (Polyline)pl.Clone();
                    SetPts(pl, aPts); SetPts(pm, mPts); SetPts(pb, bPts);
                    space.AppendEntity(pm); tr.AddNewlyCreatedDBObject(pm, true);
                    space.AppendEntity(pb); tr.AddNewlyCreatedDBObject(pb, true);
                    d.Write(pl); dm.Write(pm); db2.Write(pb);
                    tr.Commit();
                    Engine.Enqueue(run); Engine.Enqueue(pm.ObjectId); Engine.Enqueue(pb.ObjectId);
                }
                Engine.Process(Doc);
                Msg($"Created {mode} vertical jump.");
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

            // Auto: inspect all runs with Elevation set
            int total = 0;
            using (Doc.LockDocument())
            using (var tr = Doc.Database.TransactionManager.StartTransaction())
            {
                var b = new Batch(Doc.Database, tr);
                foreach (var p in b.Paths)
                {
                    if (p.Data.Breaks.Count > 0)
                    {
                        var ent = (Entity)tr.GetObject(p.Id, OpenMode.ForWrite);
                        p.Data.Breaks.Clear();
                        p.Data.Write(ent);
                    }
                }
                for (int i = 0; i < b.Paths.Count; i++)
                {
                    for (int j = i + 1; j < b.Paths.Count; j++)
                    {
                        var a = b.Paths[i]; var c = b.Paths[j];
                        if (!a.Data.Elevation.HasValue || !c.Data.Elevation.HasValue) continue;
                        if (Math.Abs(a.Data.Elevation.Value - c.Data.Elevation.Value) < 0.01) continue;
                        var upper = a.Data.Elevation.Value > c.Data.Elevation.Value ? a : c;
                        var lower = upper == a ? c : a;
                        total += ApplyBreakPair(tr, b, upper, lower);
                    }
                }
                tr.Commit();
            }
            Engine.Process(Doc);
            Msg($"Auto-break applied {total} crossing(s) based on run elevations.");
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
                for (int sl = 0; sl < lower.N - 1; sl++)
                {
                    var l0 = lower.Pts[sl]; var l1 = lower.Pts[sl + 1];
                    var ld = l1 - l0;
                    double den = ud.X * ld.Y - ud.Y * ld.X;
                    if (Math.Abs(den) < 1e-8) continue;
                    var w = l0 - u0;
                    double tu = (w.X * ld.Y - w.Y * ld.X) / den;
                    double tl = (w.X * ud.Y - w.Y * ud.X) / den;
                    if (tu <= 0.01 || tu >= 0.99 || tl <= 0.01 || tl >= 0.99) continue;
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
            while (true)
            {
                var po = pts.Count == 0
                    ? new PromptPointOptions("\nFlex duct start point: ")
                    : new PromptPointOptions("\nNext point <finish>: ") { UseBasePoint = true, BasePoint = pts[pts.Count - 1].TransformBy(Ed.CurrentUserCoordinateSystem.Inverse()), AllowNone = true };
                var pr = Ed.GetPoint(po);
                if (pr.Status != PromptStatus.OK) break;
                pts.Add(pr.Value.TransformBy(Ed.CurrentUserCoordinateSystem));
            }
            if (pts.Count < 2) return;

            ObjectId id;
            using (Doc.LockDocument())
            using (var tr = Doc.Database.TransactionManager.StartTransaction())
            {
                var db = Doc.Database;
                var sys = Systems.Get(Systems.Get(Settings.Current.System).Discipline == "HVAC" ? Settings.Current.System : "SA");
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

        /// <summary>Sets Elevation (BOD/BOP/COP/IL), Slope (%), and Insulation (mm) on selected runs.</summary>
        [CommandMethod("OFELEV", CommandFlags.Modal | CommandFlags.UsePickSet)]
        public void SetElevation()
        {
            var runs = SelectRuns("Select pipes/ducts to set elevation/slope/insulation: ");
            if (runs.Count == 0) return;

            var rk = Ed.GetKeywords(new PromptKeywordOptions($"\nReference [BOD/BOP/COP/IL] <{Settings.Current.ElevRef}>: ", "BOD BOP COP IL") { AllowNone = true });
            if (rk.Status == PromptStatus.Cancel) return;
            string eRef = rk.Status == PromptStatus.OK ? rk.StringResult : Settings.Current.ElevRef;

            var es = Ed.GetString(new PromptStringOptions($"\nElevation in m ('.' to clear) <{Settings.Current.Elevation}>: "));
            if (es.Status != PromptStatus.OK) return;
            double? el = null;
            string elRaw = string.IsNullOrWhiteSpace(es.StringResult) ? Settings.Current.Elevation : es.StringResult.Trim();
            if (elRaw != "." && double.TryParse(elRaw.TrimStart('+'), NumberStyles.Float, CultureInfo.InvariantCulture, out double ev)) el = ev;

            var sl = Ed.GetDouble(new PromptDoubleOptions($"\nSlope % <{Settings.Current.Slope:0.##}>: ") { DefaultValue = Settings.Current.Slope, AllowNegative = false });
            if (sl.Status != PromptStatus.OK) return;

            var ins = Ed.GetDouble(new PromptDoubleOptions($"\nInsulation thickness per side (mm) <{Settings.Current.InsulationMm:0}>: ") { DefaultValue = Settings.Current.InsulationMm, AllowNegative = false });
            if (ins.Status != PromptStatus.OK) return;

            Settings.Current.ElevRef = eRef;
            Settings.Current.Elevation = el.HasValue ? el.Value.ToString("+0.00;-0.00;0.00", CultureInfo.InvariantCulture) : "";
            Settings.Current.Slope = sl.Value;
            Settings.Current.InsulationMm = ins.Value;
            Settings.Save();

            Edit(runs, (pl, d) =>
            {
                d.ElevRef = eRef;
                d.Elevation = el;
                d.Slope = sl.Value;
                d.InsulationMm = ins.Value;
            });
            Msg($"Updated {runs.Count} run(s): {eRef} {(el.HasValue ? el.Value.ToString("+0.00;-0.00;0.00", CultureInfo.InvariantCulture) + " m" : "unset")} | S={sl.Value:0.##}% | INS={ins.Value:0} mm.");
        }

        /// <summary>Configures per-drawing units (Auto/mm/cm/m) and plot scale without modifying INSUNITS.</summary>
        [CommandMethod("OFUNITS", CommandFlags.Modal)]
        public void SetUnits()
        {
            string curU = Settings.Current.UnitMode;
            double curPS = Settings.Current.PlotScale;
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
            Settings.Current.UnitMode = uMode;
            Settings.Current.PlotScale = pr.Value;
            Settings.Save();
            Engine.RegenAll(Doc);
            Msg($"Drawing config saved: Units={uMode} | Scale 1:{pr.Value:0} (INSUNITS untouched).");
        }

        /// <summary>Bill of Quantities: lengths (m), duct area (m2), fittings, and valves to AutoCAD Table and/or CSV.</summary>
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
                foreach (var p in b.Paths)
                {
                    if (p.D == null) continue;
                    var sys = Systems.Get(p.Data.System);
                    double lenM = p.Length * b.MmPerUnit / 1000.0;
                    if (p.Data.IsFlex)
                    {
                        report.Add(sys.Discipline, sys.Code, "Flex", "Flexible duct", p.D.Label, "m", lenM);
                    }
                    else if (p.D.Fam.IsDuct)
                    {
                        report.Add(sys.Discipline, sys.Code, "Duct", p.D.Fam.ShortName, p.D.Label, "m", lenM);
                        report.Add(sys.Discipline, sys.Code, "Duct", p.D.Fam.ShortName + " sheet area", p.D.Label, "m2", BoqBuilder.DuctAreaM2(p.D, lenM));
                    }
                    else
                    {
                        report.Add(sys.Discipline, sys.Code, "Pipe", p.D.Fam.ShortName, p.D.Label, "m", lenM);
                    }
                    if (p.Data.InsulationMm > 0)
                        report.Add(sys.Discipline, sys.Code, "Insulation", $"Insulation {p.Data.InsulationMm:0} mm", p.D.Label, "m", lenM);

                    string hs = p.H.ToString();
                    if (b.Gens.TryGetValue(hs, out var gens))
                    {
                        foreach (var gid in gens)
                        {
                            if (gid.IsNull || gid.IsErased || gid.ObjectClass.DxfName != "INSERT") continue;
                            var ge = tr.GetObject(gid, OpenMode.ForRead);
                            var role = RunData.GenRole(ge) ?? "";
                            string cat = role.StartsWith("VALVE", StringComparison.OrdinalIgnoreCase) ? "Valve" : "Fitting";
                            report.Add(sys.Discipline, sys.Code, cat, BoqBuilder.DescribeRole(role), p.D.Label, "nos", 1);
                        }
                    }
                }
                tr.Commit();
            }

            foreach (var line in report.ToSummaryLines()) Msg(line);
            if (report.Items.Count == 0) return;

            var ok = Ed.GetKeywords(new PromptKeywordOptions("\nOutput [Table/CSV/Both/Cancel] <Both>: ", "Table CSV Both Cancel") { AllowNone = true });
            if (ok.Status == PromptStatus.Cancel) return;
            string mode = ok.Status == PromptStatus.OK ? ok.StringResult : "Both";
            if (mode == "Cancel") return;

            if (mode is "CSV" or "Both")
            {
                var defPath = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), "OFluid_BOQ.csv");
                var pr = Ed.GetString(new PromptStringOptions($"\nCSV file path <{defPath}>: ") { AllowSpaces = true });
                if (pr.Status == PromptStatus.OK)
                {
                    var path = string.IsNullOrWhiteSpace(pr.StringResult) ? defPath : pr.StringResult.Trim().Trim('"');
                    try
                    {
                        Directory.CreateDirectory(Path.GetDirectoryName(path) ?? ".");
                        File.WriteAllText(path, report.ToCsv());
                        Msg("BOQ CSV written to " + path);
                    }
                    catch (System.Exception ex) { Msg("CSV write failed: " + ex.Message); }
                }
            }

            if (mode is "Table" or "Both")
            {
                var ptRes = Ed.GetPoint(new PromptPointOptions("\nInsertion point for BOQ table: "));
                if (ptRes.Status != PromptStatus.OK) return;
                var items = report.Sorted();
                using (Doc.LockDocument())
                using (var tr = Doc.Database.TransactionManager.StartTransaction())
                {
                    var db = Doc.Database;
                    var tbl = new Table
                    {
                        TableStyle = db.Tablestyle,
                        Position = ptRes.Value.TransformBy(Ed.CurrentUserCoordinateSystem),
                    };
                    tbl.SetSize(items.Count + 2, 7);
                    double mar = 1.0 * ps * uScale;
                    #pragma warning disable CS0618
                    for (int r = 0; r < items.Count + 2; r++)
                        for (int c = 0; c < 7; c++)
                            tbl.SetMargin(r, c, CellMargins.Top | CellMargins.Bottom | CellMargins.Left | CellMargins.Right, mar);
                    #pragma warning restore CS0618
                    double rowH = 8.0 * ps * uScale;
                    double txtH = 2.6 * ps * uScale;
                    tbl.SetRowHeight(rowH * 1.2);
                    double[] widths = { 34, 18, 22, 56, 24, 16, 22 };
                    for (int c = 0; c < widths.Length; c++) tbl.Columns[c].Width = widths[c] * ps * uScale;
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
