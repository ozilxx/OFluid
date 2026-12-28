using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace OFluid
{
    public readonly struct Pt2
    {
        public readonly double X, Y;
        public Pt2(double x, double y) { X = x; Y = y; }
        public static Pt2 operator +(Pt2 a, Pt2 b) => new(a.X + b.X, a.Y + b.Y);
        public static Pt2 operator -(Pt2 a, Pt2 b) => new(a.X - b.X, a.Y - b.Y);
        public static Pt2 operator *(Pt2 a, double s) => new(a.X * s, a.Y * s);
        public double Length => Math.Sqrt(X * X + Y * Y);
        public Pt2 Norm() { double l = Length; return l < 1e-12 ? new Pt2(0, 0) : new Pt2(X / l, Y / l); }
        public Pt2 Perp() => new(-Y, X);
        public double Dot(Pt2 b) => X * b.X + Y * b.Y;
        public double Cross(Pt2 b) => X * b.Y - Y * b.X;
        public double DistTo(Pt2 b) => (this - b).Length;
    }

    public sealed class RunExtras
    {
        public double? Elevation;
        public string ElevRef = "";
        public double Slope;
        public double InsulationMm;
        public string Align = "C";
        public bool MiteredElbow;
        public bool FlipFlow;
        public bool UseMLeader;
        public bool IsFlex;
        public List<(int seg, double a, double b)> Breaks = new();
    }

    /// <summary>Pure 2D geometry helpers with zero AutoCAD dependencies (fully unit-tested).</summary>
    public static class GeometryMath
    {
        public static double TotalLength(IReadOnlyList<Pt2> pts)
        {
            double s = 0;
            for (int i = 0; i < pts.Count - 1; i++) s += pts[i].DistTo(pts[i + 1]);
            return s;
        }

        public static bool Locate(IReadOnlyList<Pt2> pts, double dist, out Pt2 point)
        {
            point = default;
            if (pts == null || pts.Count < 2) return false;
            double acc = 0;
            for (int k = 0; k < pts.Count - 1; k++)
            {
                double l = pts[k].DistTo(pts[k + 1]);
                if (dist <= acc + l + 1e-6)
                {
                    double s = Math.Max(0, Math.Min(l, dist - acc));
                    point = pts[k] + (pts[k + 1] - pts[k]).Norm() * s;
                    return true;
                }
                acc += l;
            }
            point = pts[pts.Count - 1];
            return true;
        }

        public static double Project(IReadOnlyList<Pt2> pts, Pt2 p, out double along)
        {
            double best = double.MaxValue, acc = 0;
            along = 0;
            for (int k = 0; k < pts.Count - 1; k++)
            {
                var a = pts[k];
                var v = pts[k + 1] - a;
                double l = v.Length;
                if (l < 1e-9) continue;
                var u = v.Norm();
                double t = Math.Max(0, Math.Min(l, (p - a).Dot(u)));
                double dd = (a + u * t).DistTo(p);
                if (dd < best) { best = dd; along = acc + t; }
                acc += l;
            }
            return best;
        }

        /// <summary>
        /// Keeps valves and tees anchored to their physical world point when a run's start vertex is stretched,
        /// while preserving relative stations across rigid moves, rotations, and mirrors.
        /// </summary>
        public static double ReprojectDist(IReadOnlyList<Pt2> oldPts, IReadOnlyList<Pt2> newPts, double oldDist)
        {
            if (oldPts == null || newPts == null || oldPts.Count < 2 || newPts.Count < 2) return oldDist;
            if (oldPts.Count == newPts.Count)
            {
                bool rigid = true;
                for (int i = 0; i < oldPts.Count - 1; i++)
                {
                    if (Math.Abs(oldPts[i].DistTo(oldPts[i + 1]) - newPts[i].DistTo(newPts[i + 1])) > 1e-3)
                    {
                        rigid = false;
                        break;
                    }
                }
                if (rigid) return oldDist;
            }
            if (!Locate(oldPts, oldDist, out var worldPt)) return oldDist;
            Project(newPts, worldPt, out double newAlong);
            double maxLen = TotalLength(newPts);
            return Math.Round(Math.Max(0, Math.Min(maxLen, newAlong)), 1);
        }

        /// <summary>Computes reducer polygon vertices for Concentric (C), Flat-Left (L), or Flat-Right (R).</summary>
        public static List<Pt2> ComputeReducerCoords(double w1, double w2, double len, double h1, double h2, string align)
        {
            string a = (align ?? "C").ToUpperInvariant();
            double yTop1 = w1 / 2, yBot1 = -w1 / 2;
            double yTop2, yBot2;
            if (a == "L")      // top (+Y) edge flush
            {
                yTop2 = yTop1;
                yBot2 = yTop1 - w2;
            }
            else if (a == "R") // bottom (-Y) edge flush
            {
                yBot2 = yBot1;
                yTop2 = yBot1 + w2;
            }
            else               // concentric
            {
                yTop2 = w2 / 2;
                yBot2 = -w2 / 2;
            }
            return new List<Pt2>
            {
                new(0, yBot1),
                new(h1, yBot1),
                new(len - h2, yBot2),
                new(len, yBot2),
                new(len, yTop2),
                new(len - h2, yTop2),
                new(h1, yTop1),
                new(0, yTop1),
            };
        }

        /// <summary>Computes a clean 45-degree or 90-degree plan dogleg offset between dist1 and dist2 along a polyline.</summary>
        public static List<Pt2> ComputePlanOffsetPts(IReadOnlyList<Pt2> pts, double dist1, double dist2, double offsetSigned, double angleDeg = 45)
        {
            if (pts == null || pts.Count < 2 || Math.Abs(offsetSigned) < 1e-3) return pts?.ToList() ?? new List<Pt2>();
            double d1 = Math.Min(dist1, dist2), d2 = Math.Max(dist1, dist2);
            double total = TotalLength(pts);
            d1 = Math.Max(0, Math.Min(total, d1));
            d2 = Math.Max(0, Math.Min(total, d2));
            if (d2 - d1 < 1e-3) return pts.ToList();

            double legRun = Math.Abs(angleDeg - 90) < 1 ? 0 : Math.Abs(offsetSigned) / Math.Tan(Math.Max(15, Math.Min(89, angleDeg)) * Math.PI / 180.0);
            if (legRun * 2 > d2 - d1) legRun = (d2 - d1) * 0.49;

            Pt2 DirAt(double dist)
            {
                double acc = 0;
                for (int k = 0; k < pts.Count - 1; k++)
                {
                    double l = pts[k].DistTo(pts[k + 1]);
                    if (dist <= acc + l + 1e-6) return (pts[k + 1] - pts[k]).Norm();
                    acc += l;
                }
                return (pts[pts.Count - 1] - pts[pts.Count - 2]).Norm();
            }

            var result = new List<Pt2>();
            double acc0 = 0;
            bool addedOffset = false;
            for (int k = 0; k < pts.Count - 1; k++)
            {
                var a = pts[k]; var b = pts[k + 1];
                double l = a.DistTo(b);
                if (k == 0) result.Add(a);
                if (!addedOffset && acc0 + l >= d1 - 1e-6)
                {
                    Locate(pts, d1, out var p1);
                    Locate(pts, d1 + legRun, out var p2);
                    Locate(pts, d2 - legRun, out var p3);
                    Locate(pts, d2, out var p4);
                    var n2 = DirAt(d1 + legRun).Perp();
                    var n3 = DirAt(d2 - legRun).Perp();
                    AddIfFar(result, p1);
                    AddIfFar(result, p2 + n2 * offsetSigned);
                    AddIfFar(result, p3 + n3 * offsetSigned);
                    AddIfFar(result, p4);
                    addedOffset = true;
                    // continue adding vertices strictly past d2
                    double check = acc0 + l;
                    if (check > d2 + 1e-3) AddIfFar(result, b);
                }
                else if (addedOffset)
                {
                    if (acc0 + l > d2 + 1e-3) AddIfFar(result, b);
                }
                else
                {
                    AddIfFar(result, b);
                }
                acc0 += l;
            }
            return result;
        }

        static void AddIfFar(List<Pt2> list, Pt2 p)
        {
            if (list.Count == 0 || list[list.Count - 1].DistTo(p) > 1e-3) list.Add(p);
        }

        static Pt2? LineIntersect(Pt2 p1, Pt2 d1, Pt2 p2, Pt2 d2)
        {
            double den = d1.Cross(d2);
            if (Math.Abs(den) < 1e-8) return null;
            double t = (p2 - p1).Cross(d2) / den;
            return p1 + d1 * t;
        }

        /// <summary>Computes a clean mitered parallel polyline shifted to the left (+offset) or right (-offset).</summary>
        public static List<Pt2> ComputeParallelPath(IReadOnlyList<Pt2> pts, double signedOffset)
        {
            if (pts == null || pts.Count < 2 || Math.Abs(signedOffset) < 1e-6) return pts?.ToList() ?? new List<Pt2>();
            var segDirs = new List<Pt2>();
            var segPts = new List<Pt2>();
            for (int k = 0; k < pts.Count - 1; k++)
            {
                var d = (pts[k + 1] - pts[k]).Norm();
                segDirs.Add(d);
                segPts.Add(pts[k] + d.Perp() * signedOffset);
            }
            var res = new List<Pt2> { segPts[0] };
            for (int i = 1; i < pts.Count - 1; i++)
            {
                var ix = LineIntersect(segPts[i - 1], segDirs[i - 1], segPts[i], segDirs[i]);
                if (ix.HasValue && ix.Value.DistTo(pts[i]) <= Math.Abs(signedOffset) * 6.0)
                    res.Add(ix.Value);
                else
                    res.Add(pts[i] + segDirs[i].Perp() * signedOffset);
            }
            var lastD = segDirs[segDirs.Count - 1];
            res.Add(pts[pts.Count - 1] + lastD.Perp() * signedOffset);
            return res;
        }

        public static string FormatExtras(RunExtras ex)
        {
            if (ex == null) return "";
            var parts = new List<string>();
            if (ex.Elevation.HasValue) parts.Add("el=" + ex.Elevation.Value.ToString("0.###", CultureInfo.InvariantCulture));
            if (!string.IsNullOrWhiteSpace(ex.ElevRef)) parts.Add("ref=" + San(ex.ElevRef));
            if (Math.Abs(ex.Slope) > 1e-6) parts.Add("sl=" + ex.Slope.ToString("0.###", CultureInfo.InvariantCulture));
            if (ex.InsulationMm > 0) parts.Add("ins=" + ex.InsulationMm.ToString("0.#", CultureInfo.InvariantCulture));
            if (!string.IsNullOrEmpty(ex.Align) && ex.Align != "C") parts.Add("al=" + ex.Align);
            if (ex.MiteredElbow) parts.Add("mit=1");
            if (ex.FlipFlow) parts.Add("flp=1");
            if (ex.UseMLeader) parts.Add("ml=1");
            if (ex.IsFlex) parts.Add("flx=1");
            if (ex.Breaks != null && ex.Breaks.Count > 0)
            {
                var bs = string.Join(",", ex.Breaks.Select(b =>
                    $"{b.seg}:{b.a.ToString("0.#", CultureInfo.InvariantCulture)}-{b.b.ToString("0.#", CultureInfo.InvariantCulture)}"));
                parts.Add("brk=" + bs);
            }
            return string.Join(";", parts);
        }

        public static RunExtras ParseExtras(string raw)
        {
            var ex = new RunExtras();
            if (string.IsNullOrWhiteSpace(raw)) return ex;
            foreach (var tok in raw.Split(new[] { ';' }, StringSplitOptions.RemoveEmptyEntries))
            {
                int eq = tok.IndexOf('=');
                if (eq <= 0) continue;
                string k = tok.Substring(0, eq).Trim().ToLowerInvariant();
                string v = tok.Substring(eq + 1).Trim();
                switch (k)
                {
                    case "el":
                        if (double.TryParse(v, NumberStyles.Float, CultureInfo.InvariantCulture, out double el)) ex.Elevation = el;
                        break;
                    case "ref": ex.ElevRef = v; break;
                    case "sl":
                        if (double.TryParse(v, NumberStyles.Float, CultureInfo.InvariantCulture, out double sl)) ex.Slope = sl;
                        break;
                    case "ins":
                        if (double.TryParse(v, NumberStyles.Float, CultureInfo.InvariantCulture, out double ins) && ins >= 0) ex.InsulationMm = ins;
                        break;
                    case "al":
                        if (v == "L" || v == "R" || v == "C") ex.Align = v;
                        break;
                    case "mit": ex.MiteredElbow = v == "1" || v == "true"; break;
                    case "flp": ex.FlipFlow = v == "1" || v == "true"; break;
                    case "ml": ex.UseMLeader = v == "1" || v == "true"; break;
                    case "flx": ex.IsFlex = v == "1" || v == "true"; break;
                    case "brk":
                        foreach (var bt in v.Split(new[] { ',' }, StringSplitOptions.RemoveEmptyEntries))
                        {
                            var cp = bt.Split(':');
                            if (cp.Length != 2) continue;
                            var rp = cp[1].Split('-');
                            if (rp.Length != 2) continue;
                            if (int.TryParse(cp[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out int seg)
                                && double.TryParse(rp[0], NumberStyles.Float, CultureInfo.InvariantCulture, out double a)
                                && double.TryParse(rp[1], NumberStyles.Float, CultureInfo.InvariantCulture, out double b)
                                && b > a)
                                ex.Breaks.Add((seg, a, b));
                        }
                        break;
                }
            }
            return ex;
        }

        static string San(string s) => (s ?? "").Replace(";", "").Replace("=", "").Trim();
    }
}
