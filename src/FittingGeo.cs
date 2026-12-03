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
    /// Builds true-size plan fitting blocks that look like the real product:
    ///  - PP-R (socket fusion): wide socket body, pipe-stop line inside each socket, tight bend.
    ///  - Steel threaded: malleable body with beaded ends.  Steel grooved: long-radius body + bolted couplings.
    ///  - PVC-U drainage: pipe-size body with push-fit sockets at every end.
    ///  - Ducts: radius elbows (rect) / gored elbows (round), flanges at joints, shoe / conical branches.
    /// Each fitting is a named block (OF2_...) on layer 0 / ByBlock.
    /// </summary>
    public static partial class FittingGeo
    {
        const double Deg = Math.PI / 180.0;
        public const string Prefix = "OF3_";

        static string F(double v) => v.ToString("0.#", CultureInfo.InvariantCulture);
        static string Clean(string s) => Regex.Replace(s ?? "", "[^A-Za-z0-9.x-]", "_");

        public static string Name(Dims d, string kind) => Clean($"{Prefix}{d.Fam.Id}_{d.Key}_{kind}");

        public static ObjectId GetBlock(Database db, Transaction tr, string name, Func<List<Entity>> build)
        {
            var bt = (BlockTable)tr.GetObject(db.BlockTableId, OpenMode.ForRead);
            if (bt.Has(name)) return bt[name];
            var btr = new BlockTableRecord { Name = name, Origin = Point3d.Origin, Units = UnitsValue.Millimeters };
            bt.UpgradeOpen();
            var id = bt.Add(btr);
            tr.AddNewlyCreatedDBObject(btr, true);
            foreach (var e in build())
            {
                e.Layer = "0";
                e.ColorIndex = 0;          // ByBlock
                if (HiddenEnts.TryGetValue(e, out double sz) && HiddenEnts.Remove(e))
                {
                    // parts of a fitting that lie under another one (seen from above): dashed
                    e.Linetype = EnsureHidden(db, tr, out double pat);
                    e.LinetypeScale = Math.Max(0.02, Math.Max(6, sz * 0.25) / (pat * (db.Ltscale > 1e-9 ? db.Ltscale : 1)));
                }
                else e.Linetype = "ByBlock";
                e.LineWeight = LineWeight.ByBlock;
                btr.AppendEntity(e);
                tr.AddNewlyCreatedDBObject(e, true);
            }
            return id;
        }

        static readonly Dictionary<Entity, double> HiddenEnts = new();
        /// <summary>Marks a fitting entity as hidden (drawn dashed). size = pipe/duct width, sets the dash length.</summary>
        static T Hid<T>(T e, double size) where T : Entity { HiddenEnts[e] = size; return e; }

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
        static Vector2d Rot(Vector2d v, double deg) => v.RotateBy(deg * Deg);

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

        /// <summary>Rectangle centred on c, length along u, width across u.</summary>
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

        // ---------- end details (what makes a fitting look real) ----------
        /// <summary>Adds the detail of one fitting face. face = point on the centreline, uOut = direction out of the fitting.</summary>
        public static void FaceDetail(List<Entity> ents, Dims d, Point2d face, Vector2d uOut)
        {
            var n = uOut.GetPerpendicularVector();
            switch (d.Style)
            {
                case "socket":
                    {
                        // pipe-stop line at the bottom of the fusion socket + slight chamfer of the socket mouth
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
                        // rigid coupling: housing + two bolt pads
                        ents.Add(Rect(face, uOut, d.CplZ, d.CplX));
                        double lug = d.CplX * 0.16;
                        ents.Add(Rect(face + n * (d.CplX / 2 + lug / 2), uOut, d.CplZ * 0.55, lug));
                        ents.Add(Rect(face - n * (d.CplX / 2 + lug / 2), uOut, d.CplZ * 0.55, lug));
                        ents.Add(L(face + n * (d.CplX / 2 + lug), face - n * (d.CplX / 2 + lug)));
                    }
                    else
                    {
                        // malleable fitting bead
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
                case "duct":
                    {
                        // transverse joint: TDF/TDC T30 flange pair (two 30 mm profiles back to back)
                        double fl = 12, ext = d.Fam.IsRect ? 30 : 20;
                        ents.Add(Rect(face - uOut * (fl / 2), uOut, fl, d.W + 2 * ext));
                        break;
                    }
            }
        }

        // ---------- Elbow in plan ----------
        /// <summary>Geometry of an elbow: centre-to-face, straight hub from face, bend radius.</summary>
        public static (double ce, double hub, double r) ElbowGeom(Dims d, double defl)
        {
            double a = Math.Abs(defl) * Deg;
            double ce = d.ElbowCE(defl);
            double hub = d.ElbowHub(ce);
            double r = (ce - hub) / Math.Tan(a / 2);
            return (ce, hub, r);
        }

        /// <summary>
        /// Elbow with signed deflection (deg, +left/-right). Local frame: flow arrives along +X
        /// to the origin (vertex); first leg lies on -X, second leg leaves at angle = deflection.
        /// </summary>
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
            // outer side = opposite to the turn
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
                // gored elbow: 2 half gores + n full gores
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

        // ---------- Tee / Y-branch in plan ----------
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

        /// <summary>
        /// Duct take-off (the main duct stays continuous, the branch neck is fixed on its side).
        /// Rect 90 deg: DW144 shoe (45 deg entry) on the side towards the start of the main (the fan),
        /// so its slope faces the air flow. Round main: conical tap. Branch face has a flange.
        /// </summary>
        static List<Entity> TakeOff(Dims run, Dims br, double branchAng)
        {
            var ents = new List<Entity>();
            var ts = TeeSizing(run, br, branchAng);
            double s = Math.Sign(branchAng); if (s == 0) s = 1;
            double a = Math.Abs(branchAng) * Deg;
            var b = new Vector2d(Math.Cos(a), Math.Sin(a));
            var nb = b.GetPerpendicularVector();          // side towards -X (start of the main = upstream for supply)
            double wr = ts.WRun, wb = ts.WBranch, ceB = ts.CEBranch;
            Point2d qr(double t) => Point2d.Origin - nb * (wb / 2) + b * t;
            Point2d ql(double t) => Point2d.Origin + nb * (wb / 2) + b * t;
            double tr = (wr / 2 + nb.Y * wb / 2) / b.Y;
            double tl = (wr / 2 - nb.Y * wb / 2) / b.Y;
            var pts = new List<Point2d>();
            if (run.Fam.IsRect && Math.Abs(Math.Abs(branchAng) - 90) < 3)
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
            ents.Add(Poly(false, pts.ToArray()));
            var bdir = new Vector2d(b.X, b.Y * s);
            FaceDetail(ents, br.Fam == run.Fam ? br : run, Point2d.Origin + bdir * ceB, bdir);
            return ents;
        }

        /// <summary>Run along X centred on origin; branch leaves at signed angle (deg, +left).</summary>
        public static List<Entity> Tee(Dims run, Dims br, double branchAng)
        {
            if (run.Fam.IsDuct) return TakeOff(run, br, branchAng);
            var ents = new List<Entity>();
            var ts = TeeSizing(run, br, branchAng);
            double s = Math.Sign(branchAng); if (s == 0) s = 1;
            double a = Math.Abs(branchAng) * Deg;
            var b = new Vector2d(Math.Cos(a), Math.Sin(a));
            var nb = b.GetPerpendicularVector();          // left of branch (upstream side for a 90 deg branch)
            double wr = ts.WRun, wb = ts.WBranch, ceR = ts.CERun, ceB = ts.CEBranch;
            Point2d qr(double t) => Point2d.Origin - nb * (wb / 2) + b * t;
            Point2d ql(double t) => Point2d.Origin + nb * (wb / 2) + b * t;
            double tr = (wr / 2 + nb.Y * wb / 2) / b.Y;
            double tl = (wr / 2 - nb.Y * wb / 2) / b.Y;
            var pts = new List<Point2d> { new(-ceR, -wr / 2), new(ceR, -wr / 2), new(ceR, wr / 2) };
            bool rectDuct = run.Fam.IsRect, roundDuct = run.Fam.Shape == "round";
            if (rectDuct && Math.Abs(Math.Abs(branchAng) - 90) < 3)
            {
                // shoe (45 deg entry) branch take-off on the upstream side
                double sh = Math.Min(Math.Max(wb * 0.25, 75), ceB - wr / 2 - 40);
                if (sh < 10) sh = 0;
                pts.Add(qr(tr)); pts.Add(qr(ceB)); pts.Add(ql(ceB));
                if (sh > 0) { pts.Add(ql(tl + sh)); pts.Add(ql(tl) + nb * sh); }
                else pts.Add(ql(tl));
            }
            else if (roundDuct)
            {
                // conical take-off: wider where it meets the main
                double c = wb * 0.15, mid = tl + (ceB - tl) * 0.45;
                pts.Add(qr(tr) - nb * c); pts.Add(qr(mid)); pts.Add(qr(ceB)); pts.Add(ql(ceB)); pts.Add(ql(mid)); pts.Add(ql(tl) + nb * c);
            }
            else { pts.Add(qr(tr)); pts.Add(qr(ceB)); pts.Add(ql(ceB)); pts.Add(ql(tl)); }
            pts.Add(new(-ceR, wr / 2));
            if (s < 0) for (int i = 0; i < pts.Count; i++) pts[i] = new Point2d(pts[i].X, -pts[i].Y);
            ents.Add(Poly(true, pts.ToArray()));
            var bdir = new Vector2d(b.X, b.Y * s);
            FaceDetail(ents, run, new Point2d(-ceR, 0), new Vector2d(-1, 0));
            FaceDetail(ents, run, new Point2d(ceR, 0), new Vector2d(1, 0));
            FaceDetail(ents, br.Fam == run.Fam ? br : run, Point2d.Origin + bdir * ceB, bdir);
            return ents;
        }

        // ---------- Reducer / transition ----------
        /// <summary>From x=0 (big end) to x=len (small end).</summary>
        public static List<Entity> Reducer(Dims big, Dims small, double len)
        {
            var ents = new List<Entity>();
            double w1 = big.Fam.IsDuct ? big.W : big.BodyW, w2 = small.Fam.IsDuct ? small.W : Math.Min(small.BodyW, w1);
            // keep a straight hub at each end, taper in between
            double h1 = big.Style == "socket" || big.Style == "pvc" ? Math.Min(big.Socket, len * 0.35) : 0;
            double h2 = small.Style == "socket" ? Math.Min(small.Socket, len * 0.3) : 0;
            if (big.Fam.EccentricReducer)
                ents.Add(Poly(true, new Point2d(0, -w1 / 2), new Point2d(len, -w1 / 2), new Point2d(len, -w1 / 2 + w2),
                    new Point2d(len - h2, -w1 / 2 + w2), new Point2d(h1, w1 / 2), new Point2d(0, w1 / 2)));
            else
                ents.Add(Poly(true, new Point2d(0, -w1 / 2), new Point2d(h1, -w1 / 2), new Point2d(len - h2, -w2 / 2), new Point2d(len, -w2 / 2),
                    new Point2d(len, w2 / 2), new Point2d(len - h2, w2 / 2), new Point2d(h1, w1 / 2), new Point2d(0, w1 / 2)));
            FaceDetail(ents, big, new Point2d(0, 0), new Vector2d(-1, 0));
            if (small.Style != "pvc") FaceDetail(ents, small, new Point2d(len, 0), new Vector2d(1, 0));
            return ents;
        }

        // ---------- Vertical fittings (elbow up / down, tee up / down, riser tee) ----------
        public static double VertElbowCE(Dims d) => d.Fam.IsRect ? Math.Max(d.H, 150) : d.E90;

        public static double VertTeeCE(Dims d) =>
            d.Fam.IsRect ? d.H / 2 + 100 : d.Fam.IsDuct ? d.W / 2 + 75 : Math.Max(d.TeeRun, d.BodyW / 2 + 5);

        /// <summary>Radius of the riser symbol (what a pipe continuing from a rise/drop is trimmed to).</summary>
        public static double RiserRadius(Dims d) => d.Fam.IsRect ? d.H / 2 : d.BodyW / 2;

        /// <summary>up: X; down: diagonal + dot; both (riser tee): X + inner ring.</summary>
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
                if (d.Style == "socket" || d.Style == "pvc") ents.Add(C(0, 0, d.W / 2));
                double k = r * Math.Sqrt(0.5);
                ents.Add(L(-k, -k, k, k));
                if (kind != VEvt.Down) ents.Add(L(-k, k, k, -k));
                if (kind != VEvt.Up) ents.Add(C(0, 0, r * 0.3));
            }
        }

        /// <summary>Elbow turned up/down at the end of a run. Leg lies on -X, vertical axis at origin.</summary>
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

        /// <summary>Centre-to-end of the elbow of a run that continues from a riser drawn by another run (edge = riser symbol edge).</summary>
        public static double RiserJoinCE(Dims d, double edge) => Math.Max(VertElbowCE(d), edge + Math.Max(50, d.BodyW * 0.5));

        /// <summary>
        /// Elbow of a run that continues from a riser (rise/drop or tee up/down) of another run on the other level:
        /// the leg on -X meets the riser symbol at x = -edge; the symbol itself belongs to the other run.
        /// </summary>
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

        // ---------- Two runs on different levels joined by a riser (seen from above, as one assembly) ----------
        // lower run -> elbow up -> riser -> elbow -> upper run. Looking down on the plan:
        //  * the UPPER elbow is on top: its leg ends in its rounded back over the riser, drawn solid;
        //  * the riser and the LOWER elbow are under it: hidden (dashed); only the part of the lower leg
        //    that sticks out from under the upper elbow is solid.
        // Ducts (SMACNA): the riser section under the upper elbow shows dashed diagonals (= going down).

        /// <summary>Upper elbow of a riser assembly. Leg on -X, riser axis at the origin.</summary>
        public static List<Entity> UpperElbow(Dims d)
        {
            var ents = new List<Entity>();
            double ce = VertElbowCE(d), w = d.BodyW;
            if (d.Fam.IsRect)
            {
                double hx = d.H / 2, hy = d.W / 2;
                ents.Add(Rect(-ce, -w / 2, hx, w / 2));             // leg + heel of the elbow over the riser
                ents.Add(L(-hx, -w / 2, -hx, w / 2));               // where the turn down starts
                ents.Add(Hid(L(-hx, -hy, hx, hy), w));              // riser below: dashed section marks
                ents.Add(Hid(L(-hx, hy, hx, -hy), w));
            }
            else
                ents.Add(Poly(true, (new Point2d(-ce, -w / 2), 0), (new Point2d(0, -w / 2), 1), (new Point2d(0, w / 2), 0), (new Point2d(-ce, w / 2), 0)));
            FaceDetail(ents, d, new Point2d(-ce, 0), new Vector2d(-1, 0));
            return ents;
        }

        /// <summary>
        /// Lower elbow of a riser assembly. Leg on -X, riser axis at the origin. From x = -t to the riser it lies
        /// under the upper elbow and is dashed (t >= centre-to-end: the whole elbow is hidden).
        /// </summary>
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

        /// <summary>
        /// How far from the riser axis the lower elbow's leg (direction lDir) stays under the upper elbow
        /// (leg direction uDir). Both directions point away from the riser.
        /// </summary>
        public static double CoverLength(Dims upper, Vector2d uDir, Dims lower, Vector2d lDir)
        {
            double ce = VertElbowCE(lower);
            double cos = uDir.DotProduct(lDir), sin = Math.Sqrt(Math.Max(0, 1 - cos * cos));
            double hw = lower.BodyW / 2;
            double r, side;            // footprint of the upper elbow over the riser / half width of its leg
            if (upper.Fam.IsRect)
            {
                double hx = upper.H / 2, hy = upper.W / 2;
                // the section rectangle of the upper elbow, measured along lDir
                double cx = Math.Abs(lDir.DotProduct(uDir)), cy = Math.Abs(lDir.DotProduct(uDir.GetPerpendicularVector()));
                r = Math.Min(cx < 1e-6 ? double.MaxValue : hx / cx, cy < 1e-6 ? double.MaxValue : hy / cy);
                side = hy;
            }
            else { r = upper.BodyW / 2; side = r; }
            if (cos > Math.Cos(25 * Deg)) return ce;                         // lower leg runs under the upper one
            double t = r;
            if (cos > 1e-6) t = Math.Max(r, (side + hw * cos) / Math.Max(sin, 1e-6));   // leaves the upper leg sideways
            return Math.Min(t, ce);
        }

        /// <summary>Tee whose branch turns up/down (run horizontal in plan). Run along X centred on origin.</summary>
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

        /// <summary>Riser tee: the run is vertical (one leg up, one down), the horizontal pipe is the branch on -X.</summary>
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

        public static string ElbowKind(double defl) => (defl >= 0 ? "EL" : "ER") + F(Math.Round(Math.Abs(defl), 1));
        public static string TeeKind(Dims br, double ang) => $"T{F(Math.Round(ang, 1))}_{br.Fam.Id}{br.Key}";
    }
}
