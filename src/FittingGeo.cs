using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.Geometry;

namespace OFluid
{
    /// <summary>
    /// Builds true-size plan fitting blocks (in mm; scaled at insertion by drawing unit factor):
    ///  - PP-R / Copper: socket fusion/brazed body with pipe-stop line (160 mm PP-R uses butt fusion).
    ///  - Steel: malleable threaded body with bead, or long-radius grooved + bolted couplings.
    ///  - PVC-U: push-fit sockets; 45 deg Wye + elbow for horizontal drainage branches.
    ///  - HDPE: electrofusion collars.
    ///  - Ducts: radius elbows (rect) / mitered elbows with turning vanes / gored elbows (round), flanges, shoe / conical taps.
    /// </summary>
    public static partial class FittingGeo
    {
        const double Deg = Math.PI / 180.0;
        public const string Prefix = "OF4_";

        static string F(double v) => v.ToString("0.#", CultureInfo.InvariantCulture);
        static string Clean(string s) => Regex.Replace(s ?? "", "[^A-Za-z0-9.x-]", "_");

        public static string Name(Dims d, string kind) => Clean($"{Prefix}{d.Fam.Id}_{d.Key}_{kind}");

        static readonly Dictionary<Entity, double> HiddenEnts = new();
        static T Hid<T>(T e, double size) where T : Entity { HiddenEnts[e] = size; return e; }

        public static ObjectId GetBlock(Database db, Transaction tr, string name, Func<List<Entity>> build)
        {
            var bt = (BlockTable)tr.GetObject(db.BlockTableId, OpenMode.ForRead);
            if (bt.Has(name)) return bt[name];
            var btr = new BlockTableRecord { Name = name, Origin = Point3d.Origin, Units = UnitsValue.Millimeters };
            bt.UpgradeOpen();
            var id = bt.Add(btr);
            tr.AddNewlyCreatedDBObject(btr, true);
            PopulateBlock(db, tr, btr, build());
            return id;
        }

        static void PopulateBlock(Database db, Transaction tr, BlockTableRecord btr, List<Entity> built)
        {
            try
            {
                foreach (var e in built)
                {
                    e.Layer = "0";
                    e.ColorIndex = 0; // ByBlock
                    if (HiddenEnts.TryGetValue(e, out double sz))
                    {
                        HiddenEnts.Remove(e);
                        e.Linetype = EnsureHidden(db, tr, out double pat);
                        e.LinetypeScale = Math.Max(0.02, Math.Max(6, sz * 0.25) / (pat * (db.Ltscale > 1e-9 ? db.Ltscale : 1)));
                    }
                    else e.Linetype = "ByBlock";
                    e.LineWeight = LineWeight.ByBlock;
                    btr.AppendEntity(e);
                    tr.AddNewlyCreatedDBObject(e, true);
                }
            }
            finally
            {
                foreach (var e in built) HiddenEnts.Remove(e);
            }
        }

        /// <summary>Erases unused OF4_* blocks so edited catalogue dimensions take effect on OFCATALOG.</summary>
        public static int RefreshBlocks(Database db, Transaction tr)
        {
            int removed = 0;
            var bt = (BlockTable)tr.GetObject(db.BlockTableId, OpenMode.ForRead);
            var ids = new List<ObjectId>();
            foreach (ObjectId id in bt)
            {
                var btr = (BlockTableRecord)tr.GetObject(id, OpenMode.ForRead);
                if (btr.Name.StartsWith(Prefix, StringComparison.OrdinalIgnoreCase)) ids.Add(id);
            }
            if (ids.Count == 0) return 0;
            var idSet = new HashSet<ObjectId>(ids);
            foreach (var id in idSet)
            {
                var btr = (BlockTableRecord)tr.GetObject(id, OpenMode.ForRead);
                if (btr.GetBlockReferenceIds(true, false).Count == 0)
                {
                    try { btr.UpgradeOpen(); btr.Erase(); removed++; } catch { }
                }
            }
            return removed;
        }

        static string EnsureHidden(Database db, Transaction tr, out double pat)
        {
            pat = 9.525;
            var ltt = (LinetypeTable)tr.GetObject(db.LinetypeTableId, OpenMode.ForRead);
            if (!ltt.Has("HIDDEN")) { try { db.LoadLineTypeFile("HIDDEN", "acadiso.lin"); } catch { try { db.LoadLineTypeFile("HIDDEN", "acad.lin"); } catch { return "ByBlock"; } } }
            var rec = (LinetypeTableRecord)tr.GetObject(ltt["HIDDEN"], OpenMode.ForRead);
            if (rec.PatternLength > 1e-6) pat = rec.PatternLength;
            return "HIDDEN";
        }

        // ---------- small geometry helpers ----------
        static Vector2d Dir(double angRad) => new(Math.Cos(angRad), Math.Sin(angRad));

        static Polyline Poly(bool closed, params (Point2d p, double bulge)[] pts)
        {
            var pl = new Polyline();
            for (int i = 0; i < pts.Length; i++) pl.AddVertexAt(i, pts[i].p, pts[i].bulge, 0, 0);
            pl.Closed = closed;
            return pl;
        }

        static Polyline Poly(bool closed, params Point2d[] pts)
        {
            var pl = new Polyline();
            for (int i = 0; i < pts.Length; i++) pl.AddVertexAt(i, pts[i], 0, 0, 0);
            pl.Closed = closed;
            return pl;
        }

        static Polyline Rect(Point2d c, Vector2d u, double len, double width)
        {
            var n = u.GetPerpendicularVector();
            var a = c - u * (len / 2); var b = c + u * (len / 2);
            return Poly(true, a - n * (width / 2), b - n * (width / 2), b + n * (width / 2), a + n * (width / 2));
        }

        static Polyline Rect(double x0, double y0, double x1, double y1) =>
            Poly(true, new Point2d(x0, y0), new Point2d(x1, y0), new Point2d(x1, y1), new Point2d(x0, y1));

        static Line L(Point2d a, Point2d b) => new(new Point3d(a.X, a.Y, 0), new Point3d(b.X, b.Y, 0));
        static Line L(double x0, double y0, double x1, double y1) => L(new Point2d(x0, y0), new Point2d(x1, y1));
        static Circle C(Point2d c, double r) => new(new Point3d(c.X, c.Y, 0), Vector3d.ZAxis, r);
        static Circle C(double x, double y, double r) => C(new Point2d(x, y), r);

        static Point2d? Intersect(Point2d p1, Vector2d d1, Point2d p2, Vector2d d2)
        {
            double den = d1.X * d2.Y - d1.Y * d2.X;
            if (Math.Abs(den) < 1e-9) return null;
            var w = p2 - p1;
            double t = (w.X * d2.Y - w.Y * d2.X) / den;
            return p1 + d1 * t;
        }

        // ---------- end details ----------
        public static void FaceDetail(List<Entity> ents, Dims d, Point2d face, Vector2d uOut)
        {
            if (d.Butt)
            {
                // Butt fusion seam line
                var n0 = uOut.GetPerpendicularVector();
                ents.Add(L(face - n0 * (d.W / 2), face + n0 * (d.W / 2)));
                return;
            }
            var n = uOut.GetPerpendicularVector();
            switch (d.Style)
            {
                case "socket":
                    {
                        double sd = d.Socket, w = d.FitW;
                        var p = face - uOut * sd;
                        ents.Add(L(p - n * (w / 2), p + n * (w / 2)));
                        double c = Math.Min(w * 0.06, 2.5);
                        ents.Add(L(face - n * (w / 2 - c), face + n * (w / 2 - c)));
                        break;
                    }
                case "steel":
                    if (d.Grooved && d.CplX > 0)
                    {
                        ents.Add(Rect(face, uOut, d.CplZ, d.CplX));
                        double lug = d.CplX * 0.16;
                        ents.Add(Rect(face + n * (d.CplX / 2 + lug / 2), uOut, d.CplZ * 0.55, lug));
                        ents.Add(Rect(face - n * (d.CplX / 2 + lug / 2), uOut, d.CplZ * 0.55, lug));
                        ents.Add(L(face + n * (d.CplX / 2 + lug), face - n * (d.CplX / 2 + lug)));
                    }
                    else
                    {
                        double bl = Math.Max(d.FitW * 0.18, 3);
                        ents.Add(Rect(face - uOut * (bl / 2), uOut, bl, d.FitW * 1.12));
                    }
                    break;
                case "pvc":
                    {
                        double sd = d.Socket;
                        ents.Add(Rect(face - uOut * (sd / 2), uOut, sd, d.FitW));
                        break;
                    }
                case "hdpe":
                    {
                        double cw = Math.Max(d.W * 0.22, 22);
                        ents.Add(Rect(face, uOut, cw, d.FitW));
                        ents.Add(L(face - n * (d.FitW / 2), face + n * (d.FitW / 2)));
                        break;
                    }
                case "duct":
                    {
                        double fl = 12, ext = d.Fam.IsRect ? 30 : 20;
                        ents.Add(Rect(face - uOut * (fl / 2), uOut, fl, d.W + 2 * ext));
                        break;
                    }
            }
        }

        // ---------- Elbows ----------
        public static (double ce, double hub, double r) ElbowGeom(Dims d, double defl, bool mitered = false)
        {
            if (mitered && d.Fam.IsRect && Math.Abs(Math.Abs(defl) - 90) <= 1.5)
            {
                double ceM = d.W / 2 + d.Fam.Collar;
                return (ceM, d.Fam.Collar, 0);
            }
            double a = Math.Abs(defl) * Deg;
            double ce = d.ElbowCE(defl);
            double hub = d.ElbowHub(ce);
            double r = (ce - hub) / Math.Tan(a / 2);
            return (ce, hub, r);
        }

        /// <summary>SMACNA square/mitered 90 deg rectangular duct elbow with schematic turning vanes.</summary>
        public static List<Entity> MiteredElbow(Dims d, double defl)
        {
            var ents = new List<Entity>();
            double s = Math.Sign(defl); if (s == 0) s = 1;
            double w = d.W, hw = w / 2, col = d.Fam.Collar, ce = hw + col;
            var d1 = new Vector2d(1, 0);
            var d2 = new Vector2d(0, s);
            var n1 = new Vector2d(0, s);
            var O = Point2d.Origin;

            // Outer L-corner to inner corner
            var p1o = O - d1 * ce - n1 * hw;
            var cornerOut = new Point2d(hw, -s * hw);
            var p2o = new Point2d(hw, s * ce);
            var p2i = new Point2d(-hw, s * ce);
            var cornerIn = new Point2d(-hw, s * hw);
            var p1i = new Point2d(-ce, s * hw);
            ents.Add(Poly(true, p1o, cornerOut, p2o, p2i, cornerIn, p1i));

            // Curved turning vanes evenly spaced along the 45 deg diagonal from inner corner (-hw, s*hw) to outer corner (+hw, -s*hw)
            int vanes = Math.Max(3, Math.Min(7, (int)Math.Round(w / 140.0)));
            double rv = Math.Min((w / (vanes + 1.0)) * 0.85, 110.0);
            double bul = Math.Tan(Math.PI / 8) * s;
            for (int i = 1; i <= vanes; i++)
            {
                double f = (double)i / (vanes + 1);
                double dx = -hw + w * f;
                double dy = hw - w * f;
                var vStart = new Point2d(dx - 0.70710678 * rv, s * (dy - 0.29289322 * rv));
                var vEnd = new Point2d(dx + 0.29289322 * rv, s * (dy + 0.70710678 * rv));
                ents.Add(Poly(false, (vStart, bul), (vEnd, 0)));
            }
            FaceDetail(ents, d, O - d1 * ce, -d1);
            FaceDetail(ents, d, O + d2 * ce, d2);
            return ents;
        }

        public static List<Entity> Elbow(Dims d, double defl)
        {
            var ents = new List<Entity>();
            double a = Math.Abs(defl) * Deg, s = Math.Sign(defl);
            var (ce, hub, r) = ElbowGeom(d, defl);
            double w = d.BodyW, t = ce - hub;
            var d1 = new Vector2d(1, 0); var d2 = Dir(defl * Deg);
            var n1 = d1.GetPerpendicularVector(); var n2 = d2.GetPerpendicularVector();
            var O = Point2d.Origin;
            double bul = Math.Tan(a / 4) * s;
            var f1o = O - d1 * ce - n1 * (s * w / 2); var p1o = O - d1 * t - n1 * (s * w / 2);
            var p2o = O + d2 * t - n2 * (s * w / 2); var f2o = O + d2 * ce - n2 * (s * w / 2);
            var f1i = O - d1 * ce + n1 * (s * w / 2); var f2i = O + d2 * ce + n2 * (s * w / 2);
            var pts = new List<(Point2d, double)> { (f1o, 0), (p1o, bul), (p2o, 0), (f2o, 0), (f2i, 0) };
            if (r - w / 2 > w * 0.04)
            {
                var p2i = O + d2 * t + n2 * (s * w / 2); var p1i = O - d1 * t + n1 * (s * w / 2);
                pts.Add((p2i, -bul)); pts.Add((p1i, 0));
            }
            else pts.Add((Intersect(f1i, d1, f2i, d2) ?? O, 0));
            pts.Add((f1i, 0));
            ents.Add(Poly(true, pts.ToArray()));

            if (d.Fam.Shape == "round" && Math.Abs(defl) > 20)
            {
                int gores = Math.Abs(defl) > 60 ? 4 : 2;
                var c = O - d1 * t + n1 * (s * r);
                var v0 = (O - d1 * t) - c;
                for (int i = 0; i < gores; i++)
                {
                    double ang = (i + 0.5) / gores * a * s;
                    var v = v0.RotateBy(ang).GetNormal();
                    ents.Add(L(c + v * (r - w / 2), c + v * (r + w / 2)));
                }
            }
            FaceDetail(ents, d, O - d1 * ce, -d1);
            FaceDetail(ents, d, O + d2 * ce, d2);
            return ents;
        }

        // ---------- Tee / Take-off / Cross / Drainage 45 Wye ----------
        public struct TeeSize { public double CERun, CEBranch, WRun, WBranch; }

        public static TeeSize TeeSizing(Dims run, Dims br, double branchAng)
        {
            bool y45 = Math.Abs(Math.Abs(branchAng) - 45) < 3;
            var (ceR, ceB) = Catalog.TeeDims(run, br, y45);
            double wr = run.BodyW;
            double wb = run.Fam.IsDuct ? br.W : Math.Min(run.BodyW, br.Fam == run.Fam ? br.BodyW : run.BodyW);
            double a = Math.Abs(branchAng) * Deg;
            double need = wb / 2 / Math.Max(Math.Sin(a), 0.2) + (wr / 2) / Math.Max(Math.Tan(a), 0.2) + 10;
            if (run.Style == "pvc") need += run.Socket * 0.5;
            ceR = Math.Max(ceR, need);
            ceB = Math.Max(ceB, (wr / 2 + Math.Cos(a) * wb / 2) / Math.Max(Math.Sin(a), 0.2) + 10 + (run.Style == "pvc" ? run.Socket : 0));
            return new TeeSize { CERun = ceR, CEBranch = ceB, WRun = wr, WBranch = wb };
        }

        static List<Entity> TakeOff(Dims run, Dims br, double branchAng, bool flipFlow = false)
        {
            var ents = new List<Entity>();
            double a = Math.Abs(branchAng) * Deg;
            if (Math.Abs(Math.Sin(a)) < 0.08) return ents;
            var ts = TeeSizing(run, br, branchAng);
            double s = Math.Sign(branchAng); if (s == 0) s = 1;
            var b = new Vector2d(Math.Cos(a), Math.Sin(a));
            var nb = b.GetPerpendicularVector();
            double wr = ts.WRun, wb = ts.WBranch, ceB = ts.CEBranch;
            Point2d qr(double t) => Point2d.Origin - nb * (wb / 2) + b * t;
            Point2d ql(double t) => Point2d.Origin + nb * (wb / 2) + b * t;
            double tr = (wr / 2 + nb.Y * wb / 2) / b.Y;
            double tl = (wr / 2 - nb.Y * wb / 2) / b.Y;
            var pts = new List<Point2d>();
            if (run.Fam.IsRect && br.Fam.Shape == "round")
            {
                // Conical / bellmouth spin-in collar from rectangular main wall to round branch
                double c = Math.Min(wb * 0.18, 40.0);
                double baseT = Math.Max(tr, tl);
                double mid = baseT + Math.Min(65.0, Math.Max(20.0, (ceB - baseT) * 0.4));
                pts.Add(qr(tr) - nb * c); pts.Add(qr(mid)); pts.Add(qr(ceB));
                pts.Add(ql(ceB)); pts.Add(ql(mid)); pts.Add(ql(tl) + nb * c);
            }
            else if (run.Fam.IsRect && Math.Abs(Math.Abs(branchAng) - 90) < 3)
            {
                double sh = Math.Min(Catalog.Shoe(wb), Math.Max(0, ceB - wr / 2 - 60));
                pts.Add(qr(tr)); pts.Add(qr(ceB)); pts.Add(ql(ceB));
                if (sh > 5) { pts.Add(ql(tl + sh)); pts.Add(ql(tl) + nb * sh); }
                else pts.Add(ql(tl));
            }
            else if (run.Fam.Shape == "round")
            {
                double c = wb * 0.15, mid = tl + (ceB - tl) * 0.4;
                pts.Add(qr(tr) - nb * c); pts.Add(qr(mid)); pts.Add(qr(ceB)); pts.Add(ql(ceB)); pts.Add(ql(mid)); pts.Add(ql(tl) + nb * c);
            }
            else { pts.Add(qr(tr)); pts.Add(qr(ceB)); pts.Add(ql(ceB)); pts.Add(ql(tl)); }
            if (s < 0) for (int i = 0; i < pts.Count; i++) pts[i] = new Point2d(pts[i].X, -pts[i].Y);
            bool effFlip = flipFlow && Math.Abs(Math.Abs(branchAng) - 90) <= 5;
            if (effFlip) for (int i = 0; i < pts.Count; i++) pts[i] = new Point2d(-pts[i].X, pts[i].Y);
            ents.Add(Poly(false, pts.ToArray()));
            var bdir = new Vector2d(effFlip ? -b.X : b.X, b.Y * s);
            var brDetail = (br.Fam == run.Fam || (run.Fam.IsDuct && br.Fam.IsDuct)) ? br : run;
            FaceDetail(ents, brDetail, Point2d.Origin + bdir * ceB, bdir);
            return ents;
        }

        public static List<Entity> Tee(Dims run, Dims br, double branchAng, bool flipFlow = false)
        {
            if (run.Fam.IsDuct) return TakeOff(run, br, branchAng, flipFlow);
            var ents = new List<Entity>();
            double a = Math.Abs(branchAng) * Deg;
            if (Math.Abs(Math.Sin(a)) < 0.08) return ents;
            var ts = TeeSizing(run, br, branchAng);
            double s = Math.Sign(branchAng); if (s == 0) s = 1;
            var b = new Vector2d(Math.Cos(a), Math.Sin(a));
            var nb = b.GetPerpendicularVector();
            double wr = ts.WRun, wb = ts.WBranch, ceR = ts.CERun, ceB = ts.CEBranch;
            Point2d qr(double t) => Point2d.Origin - nb * (wb / 2) + b * t;
            Point2d ql(double t) => Point2d.Origin + nb * (wb / 2) + b * t;
            double tr = (wr / 2 + nb.Y * wb / 2) / b.Y;
            double tl = (wr / 2 - nb.Y * wb / 2) / b.Y;
            var pts = new List<Point2d> { new(-ceR, -wr / 2), new(ceR, -wr / 2), new(ceR, wr / 2), qr(tr), qr(ceB), ql(ceB), ql(tl), new(-ceR, wr / 2) };
            if (s < 0) for (int i = 0; i < pts.Count; i++) pts[i] = new Point2d(pts[i].X, -pts[i].Y);
            ents.Add(Poly(true, pts.ToArray()));
            var bdir = new Vector2d(b.X, b.Y * s);
            FaceDetail(ents, run, new Point2d(-ceR, 0), new Vector2d(-1, 0));
            FaceDetail(ents, run, new Point2d(ceR, 0), new Vector2d(1, 0));
            FaceDetail(ents, br.Fam == run.Fam ? br : run, Point2d.Origin + bdir * ceB, bdir);
            return ents;
        }

        /// <summary>4-way cross fitting for pipes (main along X, branches on +Y and -Y).</summary>
        public static List<Entity> Cross(Dims run, Dims brLeft, Dims brRight)
        {
            var ents = new List<Entity>();
            var tL = TeeSizing(run, brLeft, 90);
            var tR = TeeSizing(run, brRight, -90);
            double ceR = Math.Max(tL.CERun, tR.CERun);
            double wr = run.BodyW, wbL = tL.WBranch, wbR = tR.WBranch;
            double ceBL = tL.CEBranch, ceBR = tR.CEBranch;
            ents.Add(Poly(true,
                new Point2d(-ceR, -wr / 2), new Point2d(-wbR / 2, -wr / 2),
                new Point2d(-wbR / 2, -ceBR), new Point2d(wbR / 2, -ceBR),
                new Point2d(wbR / 2, -wr / 2), new Point2d(ceR, -wr / 2),
                new Point2d(ceR, wr / 2), new Point2d(wbL / 2, wr / 2),
                new Point2d(wbL / 2, ceBL), new Point2d(-wbL / 2, ceBL),
                new Point2d(-wbL / 2, wr / 2), new Point2d(-ceR, wr / 2)));
            FaceDetail(ents, run, new Point2d(-ceR, 0), new Vector2d(-1, 0));
            FaceDetail(ents, run, new Point2d(ceR, 0), new Vector2d(1, 0));
            FaceDetail(ents, brLeft.Fam == run.Fam ? brLeft : run, new Point2d(0, ceBL), new Vector2d(0, 1));
            FaceDetail(ents, brRight.Fam == run.Fam ? brRight : run, new Point2d(0, -ceBR), new Vector2d(0, -1));
            return ents;
        }

        /// <summary>Drainage horizontal 90 deg branch rendered as a 45 deg Wye + 45 deg elbow sweep.</summary>
        public static (double ceRun, double ceBranch) DrainageWye90Sizing(Dims run, Dims br)
        {
            var y = TeeSizing(run, br, 45);
            double ceB = y.CEBranch * 0.7071 + br.ElbowCE(45) * 0.5 + br.W * 0.4;
            return (y.CERun, Math.Max(ceB, run.BodyW / 2 + br.ElbowCE(45) + 20));
        }

        public static List<Entity> DrainageWye90(Dims run, Dims br, double sign, bool flipFlow = false)
        {
            var ents = new List<Entity>();
            var sz = DrainageWye90Sizing(run, br);
            double s = sign < 0 ? -1 : 1;
            double wr = run.BodyW, wb = Math.Min(wr, br.BodyW);
            double ceR = sz.ceRun, ceB = sz.ceBranch;
            double sweep = Math.Min(wb * 0.75 + 25, ceB - wr / 2 - 15);
            double xShift = flipFlow ? sweep : -sweep;

            // Main pipe + swept 45-degree branch leg curving into 90 degrees
            var pts = new List<Point2d>
            {
                new(-ceR, -wr / 2), new(ceR, -wr / 2), new(ceR, wr / 2),
                new(Math.Max(wb / 2, xShift + wb / 2 + sweep * 0.4), wr / 2),
                new(wb / 2, wr / 2 + sweep),
                new(wb / 2, ceB),
                new(-wb / 2, ceB),
                new(-wb / 2, wr / 2 + sweep * 0.7),
                new(Math.Min(-wb / 2, xShift - wb / 2 + sweep * 0.2), wr / 2),
                new(-ceR, wr / 2),
            };
            if (flipFlow)
                pts = new List<Point2d>
                {
                    new(-ceR, -wr / 2), new(ceR, -wr / 2), new(ceR, wr / 2),
                    new(Math.Max(wb / 2, sweep + wb * 0.35), wr / 2),
                    new(wb / 2, wr / 2 + sweep * 0.7),
                    new(wb / 2, ceB),
                    new(-wb / 2, ceB),
                    new(-wb / 2, wr / 2 + sweep),
                    new(-wb / 2 - sweep * 0.4, wr / 2),
                    new(-ceR, wr / 2),
                };
            if (s < 0) for (int i = 0; i < pts.Count; i++) pts[i] = new Point2d(pts[i].X, -pts[i].Y);
            ents.Add(Poly(true, pts.ToArray()));
            // Swept hub seam line
            ents.Add(L(-wb / 2, s * (wr / 2 + sweep), wb / 2, s * (wr / 2 + sweep)));
            FaceDetail(ents, run, new Point2d(-ceR, 0), new Vector2d(-1, 0));
            FaceDetail(ents, run, new Point2d(ceR, 0), new Vector2d(1, 0));
            FaceDetail(ents, br.Fam == run.Fam ? br : run, new Point2d(0, s * ceB), new Vector2d(0, s));
            return ents;
        }

        // ---------- Reducer / transition ----------
        /// <summary>From x=0 (big end) to x=len (small end). align: C (concentric) | L (top flush) | R (bottom flush).</summary>
        public static List<Entity> Reducer(Dims big, Dims small, double len, string align = "C")
        {
            var ents = new List<Entity>();
            double w1 = big.Fam.IsDuct ? big.W : big.BodyW;
            double w2 = small.Fam.IsDuct ? small.W : Math.Min(small.BodyW, w1);
            double h1 = big.Style == "socket" || big.Style == "pvc" || big.Style == "hdpe" ? Math.Min(big.Socket, len * 0.35) : 0;
            double h2 = small.Style == "socket" || small.Style == "hdpe" ? Math.Min(small.Socket, len * 0.3) : 0;
            string effAlign = string.IsNullOrEmpty(align) ? (big.Fam.EccentricReducer ? "R" : "C") : align;
            var coords = GeometryMath.ComputeReducerCoords(w1, w2, len, h1, h2, effAlign);
            ents.Add(Poly(true, coords.Select(p => new Point2d(p.X, p.Y)).ToArray()));

            // Height-only rectangular duct transition indicator (X lines)
            if (big.Fam.IsRect && Math.Abs(big.W - small.W) < 0.5 && Math.Abs(big.H - small.H) > 0.5)
            {
                ents.Add(L(0, -w1 / 2, len, w1 / 2));
                ents.Add(L(0, w1 / 2, len, -w1 / 2));
            }
            FaceDetail(ents, big, new Point2d(0, 0), new Vector2d(-1, 0));
            double ySmall = (coords[3].Y + coords[4].Y) / 2.0;
            if (small.Style != "pvc") FaceDetail(ents, small, new Point2d(len, ySmall), new Vector2d(1, 0));
            return ents;
        }

        // ---------- End cap / blind flange ----------
        public static List<Entity> EndCap(Dims d)
        {
            var ents = new List<Entity>();
            if (d.Fam.IsDuct)
            {
                double ext = d.Fam.IsRect ? 30 : 20;
                double w = d.W;
                ents.Add(Rect(0, -w / 2 - ext, 14, w / 2 + ext));
                ents.Add(L(14, -w / 2, 14, w / 2));
                ents.Add(L(0, -w / 2, 14, w / 2));
                ents.Add(L(0, w / 2, 14, -w / 2));
                return ents;
            }
            double r = d.BodyW / 2;
            double len = Math.Max(18, d.W * 0.45);
            ents.Add(Poly(true,
                (new Point2d(0, -r), 0),
                (new Point2d(len * 0.45, -r), 1.0),
                (new Point2d(len * 0.45, r), 0),
                (new Point2d(0, r), 0)));
            FaceDetail(ents, d, Point2d.Origin, new Vector2d(-1, 0));
            return ents;
        }

        // ---------- Vertical fittings ----------
        public static double VertElbowCE(Dims d) => d.Fam.IsRect ? Math.Max(d.H, 150) : d.E90;

        public static double VertTeeCE(Dims d) =>
            d.Fam.IsRect ? d.H / 2 + 100 : d.Fam.IsDuct ? d.W / 2 + 75 : Math.Max(d.TeeRun, d.BodyW / 2 + 5);

        public static double RiserRadius(Dims d) => d.Fam.IsRect ? d.H / 2 : d.BodyW / 2;

        static void SectionSymbol(List<Entity> ents, Dims d, VEvt kind)
        {
            if (d.Fam.IsRect)
            {
                double hx = d.H / 2, hy = d.W / 2;
                ents.Add(Rect(-hx, -hy, hx, hy));
                ents.Add(L(-hx, -hy, hx, hy));
                if (kind != VEvt.Down) ents.Add(L(-hx, hy, hx, -hy));
                if (kind == VEvt.Both) ents.Add(Rect(-hx * 0.45, -hy * 0.45, hx * 0.45, hy * 0.45));
            }
            else
            {
                double r = d.BodyW / 2;
                ents.Add(C(0, 0, r));
                if (d.Style == "socket" || d.Style == "pvc" || d.Style == "hdpe") ents.Add(C(0, 0, d.W / 2));
                double k = r * Math.Sqrt(0.5);
                ents.Add(L(-k, -k, k, k));
                if (kind != VEvt.Down) ents.Add(L(-k, k, k, -k));
                if (kind != VEvt.Up) ents.Add(C(0, 0, r * 0.3));
            }
        }

        public static List<Entity> VertElbow(Dims d, bool up)
        {
            var ents = new List<Entity>();
            double ce = VertElbowCE(d), w = d.BodyW;
            if (d.Fam.IsRect)
                ents.Add(Rect(-ce, -w / 2, -d.H / 2, w / 2));
            else
                ents.Add(Poly(true, (new Point2d(-ce, -w / 2), 0), (new Point2d(0, -w / 2), 1), (new Point2d(0, w / 2), 0), (new Point2d(-ce, w / 2), 0)));
            SectionSymbol(ents, d, up ? VEvt.Up : VEvt.Down);
            FaceDetail(ents, d, new Point2d(-ce, 0), new Vector2d(-1, 0));
            return ents;
        }

        public static double RiserJoinCE(Dims d, double edge) => Math.Max(VertElbowCE(d), edge + Math.Max(50, d.BodyW * 0.5));

        public static List<Entity> RiserJoin(Dims d, double edge)
        {
            var ents = new List<Entity>();
            double ce = RiserJoinCE(d, edge), w = d.BodyW;
            double x0 = d.Fam.IsRect ? edge : Math.Sqrt(Math.Max(edge * edge - w * w / 4, 0));
            if (!d.Fam.IsRect && edge < w / 2) x0 = 0;
            ents.Add(Poly(true, new Point2d(-ce, -w / 2), new Point2d(-x0, -w / 2), new Point2d(-x0, w / 2), new Point2d(-ce, w / 2)));
            FaceDetail(ents, d, new Point2d(-ce, 0), new Vector2d(-1, 0));
            return ents;
        }

        public static List<Entity> UpperElbow(Dims d)
        {
            var ents = new List<Entity>();
            double ce = VertElbowCE(d), w = d.BodyW;
            if (d.Fam.IsRect)
            {
                double hx = d.H / 2, hy = d.W / 2;
                ents.Add(Rect(-ce, -w / 2, hx, w / 2));
                ents.Add(L(-hx, -w / 2, -hx, w / 2));
                ents.Add(Hid(L(-hx, -hy, hx, hy), w));
                ents.Add(Hid(L(-hx, hy, hx, -hy), w));
            }
            else
                ents.Add(Poly(true, (new Point2d(-ce, -w / 2), 0), (new Point2d(0, -w / 2), 1), (new Point2d(0, w / 2), 0), (new Point2d(-ce, w / 2), 0)));
            FaceDetail(ents, d, new Point2d(-ce, 0), new Vector2d(-1, 0));
            return ents;
        }

        public static List<Entity> LowerElbow(Dims d, double t)
        {
            var ents = new List<Entity>();
            double ce = VertElbowCE(d), w = d.BodyW;
            double far = d.Fam.IsRect ? d.H / 2 : 0;
            if (t >= ce - 0.5)
            {
                if (d.Fam.IsRect) ents.Add(Hid(Rect(-ce, -w / 2, far, w / 2), w));
                else ents.Add(Hid(Poly(true, (new Point2d(-ce, -w / 2), 0), (new Point2d(0, -w / 2), 1), (new Point2d(0, w / 2), 0), (new Point2d(-ce, w / 2), 0)), w));
                int k = ents.Count;
                FaceDetail(ents, d, new Point2d(-ce, 0), new Vector2d(-1, 0));
                for (int i = k; i < ents.Count; i++) Hid(ents[i], w);
                return ents;
            }
            ents.Add(Poly(false, new Point2d(-t, -w / 2), new Point2d(-ce, -w / 2), new Point2d(-ce, w / 2), new Point2d(-t, w / 2)));
            if (d.Fam.IsRect)
                ents.Add(Hid(Poly(false, new Point2d(-t, -w / 2), new Point2d(far, -w / 2), new Point2d(far, w / 2), new Point2d(-t, w / 2)), w));
            else
                ents.Add(Hid(Poly(false, (new Point2d(-t, -w / 2), 0), (new Point2d(0, -w / 2), 1), (new Point2d(0, w / 2), 0), (new Point2d(-t, w / 2), 0)), w));
            FaceDetail(ents, d, new Point2d(-ce, 0), new Vector2d(-1, 0));
            return ents;
        }

        public static double CoverLength(Dims upper, Vector2d uDir, Dims lower, Vector2d lDir)
        {
            double ce = VertElbowCE(lower);
            double cos = uDir.DotProduct(lDir), sin = Math.Sqrt(Math.Max(0, 1 - cos * cos));
            double hw = lower.BodyW / 2;
            double r, side;
            if (upper.Fam.IsRect)
            {
                double hx = upper.H / 2, hy = upper.W / 2;
                double cx = Math.Abs(lDir.DotProduct(uDir)), cy = Math.Abs(lDir.DotProduct(uDir.GetPerpendicularVector()));
                r = Math.Min(cx < 1e-6 ? double.MaxValue : hx / cx, cy < 1e-6 ? double.MaxValue : hy / cy);
                side = hy;
            }
            else { r = upper.BodyW / 2; side = r; }
            if (cos > Math.Cos(25 * Deg)) return ce;
            double t = r;
            if (cos > 1e-6) t = Math.Max(r, (side + hw * cos) / Math.Max(sin, 1e-6));
            return Math.Min(t, ce);
        }

        public static List<Entity> VertTee(Dims d, bool up)
        {
            var ents = new List<Entity>();
            double ce = VertTeeCE(d), w = d.BodyW;
            ents.Add(Rect(-ce, -w / 2, ce, w / 2));
            SectionSymbol(ents, d, up ? VEvt.Up : VEvt.Down);
            FaceDetail(ents, d, new Point2d(-ce, 0), new Vector2d(-1, 0));
            FaceDetail(ents, d, new Point2d(ce, 0), new Vector2d(1, 0));
            return ents;
        }

        public static List<Entity> RiserTee(Dims d)
        {
            var ents = new List<Entity>();
            double ce = VertTeeCE(d), w = d.BodyW;
            double r = RiserRadius(d);
            if (d.Fam.IsRect) ents.Add(Rect(-ce, -w / 2, -d.H / 2, w / 2));
            else ents.Add(Poly(true, new Point2d(-ce, -w / 2), new Point2d(-Math.Sqrt(Math.Max(r * r - w * w / 4, 0)), -w / 2),
                                     new Point2d(-Math.Sqrt(Math.Max(r * r - w * w / 4, 0)), w / 2), new Point2d(-ce, w / 2)));
            SectionSymbol(ents, d, VEvt.Both);
            FaceDetail(ents, d, new Point2d(-ce, 0), new Vector2d(-1, 0));
            return ents;
        }

        public static string ElbowKind(double defl, bool mitered = false) =>
            (mitered ? (defl >= 0 ? "EML" : "EMR") : defl >= 0 ? "EL" : "ER") + F(Math.Round(Math.Abs(defl), 1));
        public static string TeeKind(Dims br, double ang, bool flip = false) =>
            $"T{F(Math.Round(ang, 1))}_{(flip ? "F_" : "")}{br.Fam.Id}{br.Key}";
    }
}
