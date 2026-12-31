using System;
using System.Collections.Generic;
using System.Linq;

namespace OFluid
{
    public enum ConnKind { None = 0, Inline = 1, FlushInline = 2, BodyBranch = 3, RiserJoin = 4 }
    public enum CheckSeverity { Info = 0, Warning = 1, Error = 2 }

    public sealed class GraphRun
    {
        public string Id = "";
        public ulong HandleVal;
        public string FamilyId = "";
        public bool IsDuct;
        public bool IsRect;
        public string SizeKey = "";
        public double WidthMm;
        public double HeightMm;
        public string System = "";
        public string Discipline = "";
        public double? CenterElevMm;
        public double InsulationMm;
        public bool IsFlex;
        public VEvt StartEvt;
        public VEvt EndEvt;
        public List<Pt2> PtsMm = new();
        public List<double> VertTeeDistsMm = new();
        public double MinX, MinY, MaxX, MaxY;

        public int N => PtsMm.Count;
        public double SizeArea => WidthMm * HeightMm;
        public double TotalLengthMm => GeometryMath.TotalLength(PtsMm);
        public Pt2 PortPt(int i) => i == 0 ? PtsMm[0] : PtsMm[N - 1];
        /// <summary>Direction pointing from the port INTO the run.</summary>
        public Pt2 PortOut(int i) => i == 0 ? (PtsMm[1] - PtsMm[0]).Norm() : (PtsMm[N - 2] - PtsMm[N - 1]).Norm();
        public VEvt PortEvt(int i) => i == 0 ? StartEvt : EndEvt;
        public bool Near(Pt2 p, double tol) => p.X >= MinX - tol && p.X <= MaxX + tol && p.Y >= MinY - tol && p.Y <= MaxY + tol;

        public void RefreshBounds()
        {
            if (PtsMm == null || PtsMm.Count == 0) { MinX = MinY = MaxX = MaxY = 0; return; }
            MinX = MaxX = PtsMm[0].X;
            MinY = MaxY = PtsMm[0].Y;
            for (int i = 1; i < PtsMm.Count; i++)
            {
                if (PtsMm[i].X < MinX) MinX = PtsMm[i].X;
                if (PtsMm[i].X > MaxX) MaxX = PtsMm[i].X;
                if (PtsMm[i].Y < MinY) MinY = PtsMm[i].Y;
                if (PtsMm[i].Y > MaxY) MaxY = PtsMm[i].Y;
            }
        }

        public double Project(Pt2 p, out int seg, out double s, out double along)
        {
            double best = double.MaxValue, acc = 0;
            seg = -1; s = 0; along = 0;
            for (int k = 0; k < N - 1; k++)
            {
                var a = PtsMm[k];
                var v = PtsMm[k + 1] - a;
                double l = v.Length;
                if (l < 1e-9) continue;
                var u = v.Norm();
                double t = Math.Max(0, Math.Min(l, (p - a).Dot(u)));
                double dd = (a + u * t).DistTo(p);
                if (dd < best) { best = dd; seg = k; s = t; along = acc + t; }
                acc += l;
            }
            return best;
        }
    }

    public sealed class GraphConn
    {
        public GraphRun Other;
        public ConnKind Kind;
        public int OtherPort;
        public int Seg;
        public double SMm;
        public double AlongMm;
        /// <summary>Lateral offset (selfPort - otherPort) projected onto self.PortOut(selfPort).Perp() in mm.</summary>
        public double LatOffsetInSelfOutFrameMm;

        public bool IsInline => Kind == ConnKind.Inline || Kind == ConnKind.FlushInline || Kind == ConnKind.RiserJoin;
    }

    public sealed class CheckIssue
    {
        public string Code = "";      // NEAR-MISS | OVERLAP | CONFLICT | GEOM | OPEN
        public CheckSeverity Severity;
        public string RunId = "";
        public string OtherRunId = "";
        public Pt2 PointMm;
        public string Message = "";
    }

    /// <summary>
    /// AutoCAD-free connection graph for OFluid runs with 2D spatial hash indexing.
    /// </summary>
    public sealed class RunGraph
    {
        const double CellMm = 2000.0;
        const int MaxSpanCells = 4096;

        public double TolMm { get; private set; }
        public double ElevTolMm { get; private set; }
        public List<GraphRun> Runs { get; } = new();
        public Dictionary<string, GraphRun> ById { get; } = new(StringComparer.OrdinalIgnoreCase);
        public Dictionary<string, HashSet<string>> Adjacency { get; } = new(StringComparer.OrdinalIgnoreCase);
        public List<CheckIssue> Conflicts { get; } = new();

        readonly Dictionary<string, GraphConn> _conns = new(StringComparer.OrdinalIgnoreCase);
        readonly HashSet<string> _hostedPortKeys = new(StringComparer.OrdinalIgnoreCase);
        readonly List<(GraphRun run, int port, Pt2 pt)> _ports = new();
        readonly Dictionary<long, List<int>> _portGrid = new();
        readonly Dictionary<long, List<int>> _runGrid = new();
        readonly List<int> _oversizedRuns = new();
        double _maxRunWidthMm;
        double _maxInsMm;
        bool _conflictsComputed;

        static string PortKey(string id, int port) => id + "#" + port;
        static int CellCoord(double v) => (int)Math.Floor(v / CellMm);
        static long CellKey(int cx, int cy) => ((long)cx << 32) | (uint)cy;

        static bool SpanTooLarge(double minX, double minY, double maxX, double maxY)
        {
            double sx = Math.Floor(maxX / CellMm) - Math.Floor(minX / CellMm) + 1.0;
            double sy = Math.Floor(maxY / CellMm) - Math.Floor(minY / CellMm) + 1.0;
            return sx <= 0 || sy <= 0 || sx > MaxSpanCells || sy > MaxSpanCells || sx * sy > MaxSpanCells;
        }

        static void AddGridEntry(Dictionary<long, List<int>> grid, long key, int idx)
        {
            if (!grid.TryGetValue(key, out var list)) grid[key] = list = new List<int>(4);
            list.Add(idx);
        }

        void IndexPort(int idx, Pt2 pt) => AddGridEntry(_portGrid, CellKey(CellCoord(pt.X), CellCoord(pt.Y)), idx);

        void IndexRun(int idx, GraphRun r)
        {
            if (SpanTooLarge(r.MinX, r.MinY, r.MaxX, r.MaxY))
            {
                _oversizedRuns.Add(idx);
                return;
            }
            int x0 = CellCoord(r.MinX), x1 = CellCoord(r.MaxX);
            int y0 = CellCoord(r.MinY), y1 = CellCoord(r.MaxY);
            for (int cx = x0; cx <= x1; cx++)
                for (int cy = y0; cy <= y1; cy++)
                    AddGridEntry(_runGrid, CellKey(cx, cy), idx);
        }

        List<int> QueryPortIndices(Pt2 pt, double radiusMm)
        {
            double minX = pt.X - radiusMm, maxX = pt.X + radiusMm;
            double minY = pt.Y - radiusMm, maxY = pt.Y + radiusMm;
            var res = new List<int>();
            if (SpanTooLarge(minX, minY, maxX, maxY))
            {
                for (int i = 0; i < _ports.Count; i++) res.Add(i);
                return res;
            }
            int x0 = CellCoord(minX), x1 = CellCoord(maxX);
            int y0 = CellCoord(minY), y1 = CellCoord(maxY);
            for (int cx = x0; cx <= x1; cx++)
            {
                for (int cy = y0; cy <= y1; cy++)
                {
                    if (_portGrid.TryGetValue(CellKey(cx, cy), out var list))
                        res.AddRange(list);
                }
            }
            return res;
        }

        List<int> QueryRunIndices(double minX, double minY, double maxX, double maxY)
        {
            var res = new List<int>();
            if (SpanTooLarge(minX, minY, maxX, maxY))
            {
                for (int i = 0; i < Runs.Count; i++) res.Add(i);
                return res;
            }
            var seen = new HashSet<int>();
            foreach (var ov in _oversizedRuns)
                if (seen.Add(ov)) res.Add(ov);
            int x0 = CellCoord(minX), x1 = CellCoord(maxX);
            int y0 = CellCoord(minY), y1 = CellCoord(maxY);
            for (int cx = x0; cx <= x1; cx++)
            {
                for (int cy = y0; cy <= y1; cy++)
                {
                    if (!_runGrid.TryGetValue(CellKey(cx, cy), out var list)) continue;
                    for (int k = 0; k < list.Count; k++)
                    {
                        int ri = list[k];
                        if (seen.Add(ri)) res.Add(ri);
                    }
                }
            }
            return res;
        }

        public static bool IsRiser(VEvt e) => e == VEvt.Up || e == VEvt.Down || e == VEvt.Both;
        public static bool SameSystem(GraphRun a, GraphRun b) =>
            string.Equals(a.System, b.System, StringComparison.OrdinalIgnoreCase);
        public static bool InlineFamilyOk(GraphRun a, GraphRun b) =>
            string.Equals(a.FamilyId, b.FamilyId, StringComparison.OrdinalIgnoreCase);
        public static bool BranchFamilyOk(GraphRun br, GraphRun host) =>
            string.Equals(br.FamilyId, host.FamilyId, StringComparison.OrdinalIgnoreCase) || (br.IsDuct && host.IsDuct);

        public static bool OwnsJunction(GraphRun p, GraphRun q)
        {
            if (Math.Abs(p.SizeArea - q.SizeArea) > 1e-6) return p.SizeArea > q.SizeArea;
            if (p.HandleVal != q.HandleVal) return p.HandleVal < q.HandleVal;
            return string.CompareOrdinal(p.Id, q.Id) < 0;
        }

        public bool LevelCompatible(GraphRun a, GraphRun b, bool riserInvolved)
        {
            if (riserInvolved) return true;
            if (!a.CenterElevMm.HasValue || !b.CenterElevMm.HasValue) return true;
            double tol = Math.Abs(a.HeightMm - b.HeightMm) * 0.5 + ElevTolMm;
            return Math.Abs(a.CenterElevMm.Value - b.CenterElevMm.Value) <= tol;
        }

        public GraphConn GetConn(string runId, int port) =>
            _conns.TryGetValue(PortKey(runId, port), out var c) ? c : null;

        public IEnumerable<string> GetNeighbors(string runId) =>
            Adjacency.TryGetValue(runId, out var set) ? set : Enumerable.Empty<string>();

        void SetConn(GraphRun p, int port, GraphConn conn)
        {
            _conns[PortKey(p.Id, port)] = conn;
            if (conn?.Other != null && conn.Other != p) LinkAdj(p.Id, conn.Other.Id);
        }

        void LinkAdj(string a, string b)
        {
            if (string.IsNullOrEmpty(a) || string.IsNullOrEmpty(b) || string.Equals(a, b, StringComparison.OrdinalIgnoreCase)) return;
            if (!Adjacency.TryGetValue(a, out var sa)) Adjacency[a] = sa = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            if (!Adjacency.TryGetValue(b, out var sb)) Adjacency[b] = sb = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            sa.Add(b);
            sb.Add(a);
        }

        /// <summary>Same-system, compatible-family, level-compatible non-flex run whose straight interior passes through pt.</summary>
        public GraphRun HostAt(GraphRun self, Pt2 pt, out int seg, out double s, out double along)
        {
            seg = -1; s = 0; along = 0;
            if (self == null) return null;
            GraphRun best = null;
            var cand = QueryRunIndices(pt.X - TolMm, pt.Y - TolMm, pt.X + TolMm, pt.Y + TolMm);
            for (int ci = 0; ci < cand.Count; ci++)
            {
                var q = Runs[cand[ci]];
                if (q == self || q.N < 2 || q.IsFlex || !q.Near(pt, TolMm)) continue;
                if (!SameSystem(q, self) || !BranchFamilyOk(self, q) || !LevelCompatible(self, q, false)) continue;
                if (q.PortPt(0).DistTo(pt) <= TolMm || q.PortPt(1).DistTo(pt) <= TolMm) continue;
                if (q.Project(pt, out int k, out double t, out double a) > TolMm) continue;
                double segLen = q.PtsMm[k].DistTo(q.PtsMm[k + 1]);
                if (t <= TolMm || t >= segLen - TolMm) continue;
                if (q.VertTeeDistsMm.Any(v => Math.Abs(v - a) <= TolMm * 2.0)) continue;
                if (best != null && !OwnsJunction(q, best)) continue;
                best = q; seg = k; s = t; along = a;
            }
            return best;
        }

        public static RunGraph Build(IReadOnlyList<GraphRun> runs, double tolMm = 1.0, double elevTolMm = 50.0, bool includeConflicts = true)
        {
            var g = new RunGraph { TolMm = tolMm, ElevTolMm = elevTolMm };
            if (runs == null) return g;
            foreach (var r in runs)
            {
                if (r == null || string.IsNullOrEmpty(r.Id) || r.N < 2) continue;
                r.RefreshBounds();
                int ri = g.Runs.Count;
                g.Runs.Add(r);
                g.ById[r.Id] = r;
                g.Adjacency[r.Id] = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                if (r.WidthMm > g._maxRunWidthMm) g._maxRunWidthMm = r.WidthMm;
                if (r.InsulationMm > g._maxInsMm) g._maxInsMm = r.InsulationMm;
                g.IndexRun(ri, r);

                int p0Idx = g._ports.Count;
                var p0 = r.PortPt(0);
                g._ports.Add((r, 0, p0));
                g.IndexPort(p0Idx, p0);

                int p1Idx = g._ports.Count;
                var p1 = r.PortPt(1);
                g._ports.Add((r, 1, p1));
                g.IndexPort(p1Idx, p1);
            }

            // 1. Cluster compatible touching ports (<= tolMm) via spatial grid
            var visited = new bool[g._ports.Count];
            for (int i = 0; i < g._ports.Count; i++)
            {
                if (visited[i]) continue;
                var cluster = new List<int>();
                var q = new Queue<int>();
                visited[i] = true;
                q.Enqueue(i);
                while (q.Count > 0)
                {
                    int cur = q.Dequeue();
                    cluster.Add(cur);
                    var ca = g._ports[cur];
                    var nearPorts = g.QueryPortIndices(ca.pt, tolMm);
                    for (int ni = 0; ni < nearPorts.Count; ni++)
                    {
                        int j = nearPorts[ni];
                        if (visited[j]) continue;
                        var cb = g._ports[j];
                        if (ca.run == cb.run) continue;
                        if (ca.pt.DistTo(cb.pt) > tolMm) continue;
                        bool riser = IsRiser(ca.run.PortEvt(ca.port)) || IsRiser(cb.run.PortEvt(cb.port));
                        if (!SameSystem(ca.run, cb.run) || !g.LevelCompatible(ca.run, cb.run, riser)) continue;
                        visited[j] = true;
                        q.Enqueue(j);
                    }
                }
                if (cluster.Count >= 2)
                    g.ResolveCluster(cluster.Select(idx => g._ports[idx]).ToList());
            }

            // 2. Flush-edge inline duct transitions for still-unresolved duct ports
            foreach (var p in g.Runs)
            {
                if (!p.IsDuct) continue;
                double flushPad = Math.Max(p.WidthMm, g._maxRunWidthMm) * 0.5 + tolMm * 4.0;
                for (int port = 0; port < 2; port++)
                {
                    if (g.GetConn(p.Id, port) != null) continue;
                    var pt = p.PortPt(port);
                    var pDir = p.PortOut(port);
                    var pPerp = pDir.Perp();
                    var cand = g.QueryRunIndices(pt.X - flushPad, pt.Y - flushPad, pt.X + flushPad, pt.Y + flushPad);
                    foreach (var ri in cand)
                    {
                        var q = g.Runs[ri];
                        if (q == p || !q.IsDuct || !InlineFamilyOk(p, q) || !SameSystem(p, q)) continue;
                        double expectLat = Math.Abs(p.WidthMm - q.WidthMm) * 0.5;
                        if (expectLat < tolMm) continue;
                        if (!q.Near(pt, expectLat + tolMm * 3.0)) continue;
                        bool matched = false;
                        for (int j = 0; j < 2; j++)
                        {
                            var qPt = q.PortPt(j);
                            var qDir = q.PortOut(j);
                            if (Math.Abs(qDir.Dot(pDir)) < 0.99) continue;
                            bool riser = IsRiser(p.PortEvt(port)) || IsRiser(q.PortEvt(j));
                            if (!g.LevelCompatible(p, q, riser)) continue;
                            var delta = pt - qPt;
                            double alongD = Math.Abs(delta.Dot(pDir));
                            double latInSelf = delta.Dot(pPerp);
                            if (alongD <= tolMm * 2.0 && Math.Abs(Math.Abs(latInSelf) - expectLat) <= tolMm * 4.0)
                            {
                                g.SetConn(p, port, new GraphConn
                                {
                                    Other = q,
                                    Kind = ConnKind.FlushInline,
                                    OtherPort = j,
                                    LatOffsetInSelfOutFrameMm = latInSelf,
                                });
                                matched = true;
                                break;
                            }
                        }
                        if (matched) break;
                    }
                }
            }

            // 3. Port landing on another non-flex run's interior body (tee / cross / wye / takeoff / flex takeoff)
            foreach (var p in g.Runs)
            {
                for (int port = 0; port < 2; port++)
                {
                    if (g.GetConn(p.Id, port) != null) continue;
                    var pt = p.PortPt(port);
                    bool riser = IsRiser(p.PortEvt(port));
                    GraphRun best = null;
                    int bestSeg = -1; double bestS = 0, bestAlong = 0;
                    var cand = g.QueryRunIndices(pt.X - tolMm, pt.Y - tolMm, pt.X + tolMm, pt.Y + tolMm);
                    foreach (var ri in cand)
                    {
                        var q = g.Runs[ri];
                        if (q == p || q.IsFlex || !q.Near(pt, tolMm)) continue;
                        if (!SameSystem(p, q) || !BranchFamilyOk(p, q) || !g.LevelCompatible(p, q, riser)) continue;
                        if (q.PortPt(0).DistTo(pt) <= tolMm || q.PortPt(1).DistTo(pt) <= tolMm) continue;
                        if (q.Project(pt, out int seg, out double s, out double along) > tolMm) continue;
                        if (best != null && !OwnsJunction(q, best)) continue;
                        best = q; bestSeg = seg; bestS = s; bestAlong = along;
                    }
                    if (best != null)
                    {
                        g.SetConn(p, port, new GraphConn
                        {
                            Other = best,
                            Kind = ConnKind.BodyBranch,
                            OtherPort = -1,
                            Seg = bestSeg,
                            SMm = bestS,
                            AlongMm = bestAlong,
                        });
                    }
                }
            }

            // 4. Touching conflicts are optional so normal editing/snapping stays fast; OFCHECK calls EnsureConflicts().
            if (includeConflicts)
                g.EnsureConflicts();
            return g;
        }

        public void EnsureConflicts()
        {
            if (_conflictsComputed) return;
            _conflictsComputed = true;
            DetectConflicts(_ports);
        }

        void ResolveCluster(List<(GraphRun run, int port, Pt2 pt)> members)
        {
            // Link every pair in the cluster for adjacency rebuild safety
            for (int i = 0; i < members.Count; i++)
                for (int j = i + 1; j < members.Count; j++)
                    LinkAdj(members[i].run.Id, members[j].run.Id);

            if (members.Count >= 3)
            {
                // Multi-end node: only pair collinear runs when the largest run in the cluster participates
                // (prevents two small collinear branches from outranking a larger perpendicular main at a bullhead node).
                double maxArea = members.Max(m => m.run.SizeArea);
                int idxA = -1, idxB = -1;
                double bestArea = -1;
                for (int i = 0; i < members.Count; i++)
                {
                    for (int j = i + 1; j < members.Count; j++)
                    {
                        var a = members[i]; var b = members[j];
                        if (!InlineFamilyOk(a.run, b.run)) continue;
                        if (Math.Max(a.run.SizeArea, b.run.SizeArea) < maxArea - 1e-6) continue;
                        if (a.run.PortOut(a.port).Dot(b.run.PortOut(b.port)) < -0.95)
                        {
                            double area = a.run.SizeArea + b.run.SizeArea;
                            if (area > bestArea) { bestArea = area; idxA = i; idxB = j; }
                        }
                    }
                }
                if (idxA >= 0)
                {
                    var a = members[idxA]; var b = members[idxB];
                    bool riser = IsRiser(a.run.PortEvt(a.port)) || IsRiser(b.run.PortEvt(b.port));
                    var kind = riser ? ConnKind.RiserJoin : ConnKind.Inline;
                    SetConn(a.run, a.port, new GraphConn { Other = b.run, Kind = kind, OtherPort = b.port });
                    SetConn(b.run, b.port, new GraphConn { Other = a.run, Kind = kind, OtherPort = a.port });

                    var owner = OwnsJunction(a.run, b.run) ? a : b;
                    int oSeg = owner.port == 0 ? 0 : owner.run.N - 2;
                    double oSegLen = owner.run.PtsMm[oSeg].DistTo(owner.run.PtsMm[oSeg + 1]);
                    double oS = owner.port == 0 ? 0 : oSegLen;
                    double oAlong = owner.port == 0 ? 0 : owner.run.TotalLengthMm;
                    for (int k = 0; k < members.Count; k++)
                    {
                        if (k == idxA || k == idxB) continue;
                        var m = members[k];
                        if (!BranchFamilyOk(m.run, owner.run)) continue;
                        SetConn(m.run, m.port, new GraphConn
                        {
                            Other = owner.run,
                            Kind = ConnKind.BodyBranch,
                            OtherPort = -1,
                            Seg = oSeg,
                            SMm = oS,
                            AlongMm = oAlong,
                        });
                    }
                    return;
                }

                // Fallback (including bullhead nodes): largest run owns node, others attach as BodyBranch.
                var top = members.OrderByDescending(m => m.run.SizeArea).ThenBy(m => m.run.HandleVal).First();
                int tSeg = top.port == 0 ? 0 : top.run.N - 2;
                double tSegLen = top.run.PtsMm[tSeg].DistTo(top.run.PtsMm[tSeg + 1]);
                double tS = top.port == 0 ? 0 : tSegLen;
                double tAlong = top.port == 0 ? 0 : top.run.TotalLengthMm;
                int attached = 0;
                foreach (var m in members)
                {
                    if (m.run == top.run) continue;
                    if (BranchFamilyOk(m.run, top.run))
                    {
                        SetConn(m.run, m.port, new GraphConn { Other = top.run, Kind = ConnKind.BodyBranch, OtherPort = -1, Seg = tSeg, SMm = tS, AlongMm = tAlong });
                        attached++;
                    }
                }
                if (attached > 0) _hostedPortKeys.Add(PortKey(top.run.Id, top.port));
                return;
            }

            // Exactly 2 compatible ports touching
            var p1 = members[0]; var p2 = members[1];
            bool p1Riser = IsRiser(p1.run.PortEvt(p1.port));
            bool p2Riser = IsRiser(p2.run.PortEvt(p2.port));
            if (p1Riser || p2Riser)
            {
                if (InlineFamilyOk(p1.run, p2.run))
                {
                    SetConn(p1.run, p1.port, new GraphConn { Other = p2.run, Kind = ConnKind.RiserJoin, OtherPort = p2.port });
                    SetConn(p2.run, p2.port, new GraphConn { Other = p1.run, Kind = ConnKind.RiserJoin, OtherPort = p1.port });
                }
                return;
            }

            // HostAt override: two level ports meeting on the body of a matching straight run -> Cross / paired branches
            var mid = (p1.pt + p2.pt) * 0.5;
            var host = HostAt(p1.run, mid, out int hk, out double hs, out double ha);
            if (host != null && host != p2.run && BranchFamilyOk(p2.run, host) && LevelCompatible(p2.run, host, false))
            {
                LinkAdj(p1.run.Id, host.Id);
                LinkAdj(p2.run.Id, host.Id);
                SetConn(p1.run, p1.port, new GraphConn { Other = host, Kind = ConnKind.BodyBranch, OtherPort = -1, Seg = hk, SMm = hs, AlongMm = ha });
                SetConn(p2.run, p2.port, new GraphConn { Other = host, Kind = ConnKind.BodyBranch, OtherPort = -1, Seg = hk, SMm = hs, AlongMm = ha });
                return;
            }

            if (InlineFamilyOk(p1.run, p2.run))
            {
                SetConn(p1.run, p1.port, new GraphConn { Other = p2.run, Kind = ConnKind.Inline, OtherPort = p2.port });
                SetConn(p2.run, p2.port, new GraphConn { Other = p1.run, Kind = ConnKind.Inline, OtherPort = p1.port });
            }
        }

        void DetectConflicts(List<(GraphRun run, int port, Pt2 pt)> ports)
        {
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            void AddConflict(string aId, string bId, Pt2 pt, string msg)
            {
                string key = string.CompareOrdinal(aId, bId) <= 0 ? $"{aId}|{bId}|{msg}" : $"{bId}|{aId}|{msg}";
                if (!seen.Add(key)) return;
                Conflicts.Add(new CheckIssue { Code = "CONFLICT", Severity = CheckSeverity.Error, RunId = aId, OtherRunId = bId, PointMm = pt, Message = msg });
            }

            // Port-to-port conflicts via spatial grid
            for (int i = 0; i < ports.Count; i++)
            {
                var a = ports[i];
                var nearPorts = QueryPortIndices(a.pt, TolMm);
                for (int ni = 0; ni < nearPorts.Count; ni++)
                {
                    int j = nearPorts[ni];
                    if (j <= i) continue;
                    var b = ports[j];
                    if (a.run == b.run || a.pt.DistTo(b.pt) > TolMm) continue;

                    // Skip valid resolved pairs (e.g. opposite cross-family duct take-offs hosted on the same main, or bullhead attachments)
                    var caConn = GetConn(a.run.Id, a.port);
                    var cbConn = GetConn(b.run.Id, b.port);
                    if (caConn?.Other == b.run || cbConn?.Other == a.run) continue;
                    if (caConn != null && cbConn != null && caConn.Other != null && caConn.Other == cbConn.Other) continue;

                    bool riser = IsRiser(a.run.PortEvt(a.port)) || IsRiser(b.run.PortEvt(b.port));
                    if (!SameSystem(a.run, b.run))
                        AddConflict(a.run.Id, b.run.Id, a.pt, $"System mismatch ({a.run.System} touches {b.run.System}).");
                    else if (!InlineFamilyOk(a.run, b.run))
                        AddConflict(a.run.Id, b.run.Id, a.pt, $"Incompatible families end-to-end ({a.run.FamilyId} touches {b.run.FamilyId}).");
                    else if (!LevelCompatible(a.run, b.run, riser))
                        AddConflict(a.run.Id, b.run.Id, a.pt, $"Elevation mismatch ({a.run.CenterElevMm:0} vs {b.run.CenterElevMm:0} mm centerline, no riser).");
                }
            }

            // Port-to-body conflicts via spatial grid
            foreach (var p in ports)
            {
                bool riser = IsRiser(p.run.PortEvt(p.port));
                var cand = QueryRunIndices(p.pt.X - TolMm, p.pt.Y - TolMm, p.pt.X + TolMm, p.pt.Y + TolMm);
                foreach (var ri in cand)
                {
                    var q = Runs[ri];
                    if (q == p.run || q.IsFlex || !q.Near(p.pt, TolMm)) continue;
                    if (q.PortPt(0).DistTo(p.pt) <= TolMm || q.PortPt(1).DistTo(p.pt) <= TolMm) continue;
                    if (q.Project(p.pt, out _, out _, out _) > TolMm) continue;
                    if (!SameSystem(p.run, q))
                        AddConflict(p.run.Id, q.Id, p.pt, $"System mismatch ({p.run.System} end touches {q.System} run).");
                    else if (!BranchFamilyOk(p.run, q))
                        AddConflict(p.run.Id, q.Id, p.pt, $"Incompatible families ({p.run.FamilyId} end touches {q.FamilyId} run).");
                    else if (!LevelCompatible(p.run, q, riser))
                        AddConflict(p.run.Id, q.Id, p.pt, $"Elevation mismatch ({p.run.CenterElevMm:0} vs {q.CenterElevMm:0} mm centerline, no riser).");
                }
            }
        }

        public List<CheckIssue> FindIssues(double nearMissMaxMm = 50.0)
        {
            EnsureConflicts();
            var issues = new List<CheckIssue>();
            issues.AddRange(Conflicts);

            // Geometry issues per run
            foreach (var p in Runs)
            {
                for (int k = 0; k < p.N - 1; k++)
                {
                    double l = p.PtsMm[k].DistTo(p.PtsMm[k + 1]);
                    if (l < TolMm)
                        issues.Add(new CheckIssue { Code = "GEOM", Severity = CheckSeverity.Warning, RunId = p.Id, PointMm = p.PtsMm[k], Message = $"Very short segment ({l:0.##} mm) on run {p.Id}." });
                }
                for (int i = 1; i < p.N - 1; i++)
                {
                    var d1 = (p.PtsMm[i] - p.PtsMm[i - 1]).Norm();
                    var d2 = (p.PtsMm[i + 1] - p.PtsMm[i]).Norm();
                    double angDeg = Math.Abs(Math.Atan2(d1.Cross(d2), d1.Dot(d2))) * 180.0 / Math.PI;
                    if (angDeg > 179.0)
                        issues.Add(new CheckIssue { Code = "GEOM", Severity = CheckSeverity.Error, RunId = p.Id, PointMm = p.PtsMm[i], Message = $"Doubled-back vertex ({angDeg:0.0} deg) on run {p.Id}." });
                }
            }

            // Bad branch angles
            foreach (var p in Runs)
            {
                for (int port = 0; port < 2; port++)
                {
                    var c = GetConn(p.Id, port);
                    if (c == null || c.Kind != ConnKind.BodyBranch || c.Seg < 0 || c.Seg >= c.Other.N - 1) continue;
                    var runDir = (c.Other.PtsMm[c.Seg + 1] - c.Other.PtsMm[c.Seg]).Norm();
                    var brDir = p.PortOut(port);
                    double angDeg = Math.Abs(Math.Atan2(runDir.Cross(brDir), runDir.Dot(brDir))) * 180.0 / Math.PI;
                    if (angDeg < 10.0 || angDeg > 170.0)
                        issues.Add(new CheckIssue { Code = "GEOM", Severity = CheckSeverity.Warning, RunId = p.Id, OtherRunId = c.Other.Id, PointMm = p.PortPt(port), Message = $"Shallow/parallel branch angle ({angDeg:0.0} deg) onto run {c.Other.Id}." });
                }
            }

            // Collinear overlapping segments (same-system and cross-system with vertical envelope check)
            for (int i = 0; i < Runs.Count; i++)
            {
                var a = Runs[i];
                double padA = (a.WidthMm * 0.5 + a.InsulationMm) + (_maxRunWidthMm * 0.5 + _maxInsMm) + TolMm;
                var cand = QueryRunIndices(a.MinX - padA, a.MinY - padA, a.MaxX + padA, a.MaxY + padA);
                for (int ci = 0; ci < cand.Count; ci++)
                {
                    int j = cand[ci];
                    if (j <= i) continue;
                    var b = Runs[j];
                    bool sameSys = SameSystem(a, b);
                    bool bothElev = a.CenterElevMm.HasValue && b.CenterElevMm.HasValue;
                    if (bothElev)
                    {
                        double aHalf = a.HeightMm * 0.5 + a.InsulationMm;
                        double bHalf = b.HeightMm * 0.5 + b.InsulationMm;
                        double aBot = a.CenterElevMm.Value - aHalf, aTop = a.CenterElevMm.Value + aHalf;
                        double bBot = b.CenterElevMm.Value - bHalf, bTop = b.CenterElevMm.Value + bHalf;
                        if (aBot >= bTop - 1.0 || bBot >= aTop - 1.0) continue;
                    }
                    double latTol = !sameSys && bothElev
                        ? (a.WidthMm * 0.5 + a.InsulationMm) + (b.WidthMm * 0.5 + b.InsulationMm) - 1.0
                        : Math.Min(Math.Max(10, a.WidthMm), Math.Max(10, b.WidthMm)) * 0.25 + TolMm;
                    if (latTol < TolMm) latTol = TolMm;
                    bool found = false;
                    for (int sa = 0; sa < a.N - 1 && !found; sa++)
                    {
                        var a0 = a.PtsMm[sa]; var a1 = a.PtsMm[sa + 1];
                        var va = a1 - a0; double la = va.Length; if (la < TolMm) continue;
                        var ua = va.Norm();
                        for (int sb = 0; sb < b.N - 1 && !found; sb++)
                        {
                            var b0 = b.PtsMm[sb]; var b1 = b.PtsMm[sb + 1];
                            var vb = b1 - b0; double lb = vb.Length; if (lb < TolMm) continue;
                            var ub = vb.Norm();
                            if (Math.Abs(ua.Dot(ub)) < 0.995) continue;
                            double lat = Math.Abs((b0 - a0).Cross(ua));
                            if (lat > latTol) continue;
                            double tb0 = (b0 - a0).Dot(ua);
                            double tb1 = (b1 - a0).Dot(ua);
                            double ov0 = Math.Max(0, Math.Min(tb0, tb1));
                            double ov1 = Math.Min(la, Math.Max(tb0, tb1));
                            double ov = ov1 - ov0;
                            if (ov > TolMm * 5.0)
                            {
                                var mid = a0 + ua * ((ov0 + ov1) * 0.5);
                                var sev = (sameSys || bothElev) ? CheckSeverity.Error : CheckSeverity.Warning;
                                string msg = sameSys
                                    ? $"Collinear overlap ({ov:0} mm) between {a.Id} and {b.Id} ({a.System})."
                                    : $"Cross-system collinear overlap ({ov:0} mm) between {a.Id} ({a.System}) and {b.Id} ({b.System}).";
                                issues.Add(new CheckIssue { Code = "OVERLAP", Severity = sev, RunId = a.Id, OtherRunId = b.Id, PointMm = mid, Message = msg });
                                found = true;
                            }
                        }
                    }
                }
            }

            // Near-misses, branches stopping at duct walls, and open ends (free ports with VEvt.None)
            double queryRad = Math.Max(nearMissMaxMm, _maxRunWidthMm * 0.5 + 15.0);
            foreach (var p in Runs)
            {
                for (int port = 0; port < 2; port++)
                {
                    if (GetConn(p.Id, port) != null || p.PortEvt(port) != VEvt.None) continue;
                    if (_hostedPortKeys.Contains(PortKey(p.Id, port))) continue;
                    var pt = p.PortPt(port);
                    var pOut = p.PortOut(port);
                    double bestGap = double.MaxValue;
                    GraphRun bestRun = null;
                    double bestWallErr = double.MaxValue;
                    GraphRun bestWallRun = null;

                    var cand = QueryRunIndices(pt.X - queryRad, pt.Y - queryRad, pt.X + queryRad, pt.Y + queryRad);
                    foreach (var ri in cand)
                    {
                        var q = Runs[ri];
                        if (q == p || !SameSystem(p, q) || !LevelCompatible(p, q, false)) continue;
                        if (q.Near(pt, nearMissMaxMm))
                        {
                            if (InlineFamilyOk(p, q))
                            {
                                for (int j = 0; j < 2; j++)
                                {
                                    double d = q.PortPt(j).DistTo(pt);
                                    if (d > TolMm && d <= nearMissMaxMm && d < bestGap) { bestGap = d; bestRun = q; }
                                }
                            }
                            if (!q.IsFlex && BranchFamilyOk(p, q))
                            {
                                double d = q.Project(pt, out _, out _, out _);
                                if (d > TolMm && d <= nearMissMaxMm && d < bestGap) { bestGap = d; bestRun = q; }
                            }
                        }
                        if (q.IsDuct && !q.IsFlex && q.WidthMm > TolMm * 4.0 && BranchFamilyOk(p, q) && q.Near(pt, q.WidthMm * 0.5 + 15.0))
                        {
                            double d = q.Project(pt, out int seg, out double s, out _);
                            if (seg >= 0 && seg < q.N - 1)
                            {
                                double segLen = q.PtsMm[seg].DistTo(q.PtsMm[seg + 1]);
                                double wallErr = Math.Abs(d - q.WidthMm * 0.5);
                                var segDir = (q.PtsMm[seg + 1] - q.PtsMm[seg]).Norm();
                                if (s > TolMm && s < segLen - TolMm && wallErr <= 15.0 && Math.Abs(pOut.Dot(segDir)) < 0.85 && wallErr < bestWallErr)
                                {
                                    bestWallErr = wallErr;
                                    bestWallRun = q;
                                }
                            }
                        }
                    }
                    if (bestRun != null)
                        issues.Add(new CheckIssue { Code = "NEAR-MISS", Severity = CheckSeverity.Warning, RunId = p.Id, OtherRunId = bestRun.Id, PointMm = pt, Message = $"Near-miss gap ({bestGap:0.#} mm) from {p.Id} to {bestRun.Id}." });
                    else if (bestWallRun != null)
                        issues.Add(new CheckIssue { Code = "NEAR-MISS", Severity = CheckSeverity.Warning, RunId = p.Id, OtherRunId = bestWallRun.Id, PointMm = pt, Message = $"Branch {p.Id} stops at duct wall of {bestWallRun.Id} ({bestWallRun.WidthMm:0} mm wide) instead of centreline." });
                    else
                        issues.Add(new CheckIssue { Code = "OPEN", Severity = CheckSeverity.Info, RunId = p.Id, PointMm = pt, Message = $"Open end on {p.System} {p.SizeKey} ({p.Id})." });
                }
            }

            return issues;
        }
    }
}
