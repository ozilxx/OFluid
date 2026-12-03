using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.Geometry;

namespace OFluid
{
    public class PathInfo
    {
        public ObjectId Id;
        public Handle H;
        public RunData Data;
        public Dims D;
        public List<Point2d> Pts = new();
        public double Elev;
        public ObjectId Owner;
        public double MinX, MinY, MaxX, MaxY;

        public int N => Pts.Count;
        public Point2d PortPt(int i) => i == 0 ? Pts[0] : Pts[N - 1];
        /// <summary>Direction pointing from the port into the run.</summary>
        public Vector2d PortOut(int i) => i == 0 ? (Pts[1] - Pts[0]).GetNormal() : (Pts[N - 2] - Pts[N - 1]).GetNormal();
        public VEvt PortEvt(int i) => i == 0 ? Data.StartEvt : Data.EndEvt;
        public double Size => D == null ? 0 : D.W * D.H;
        public bool Near(Point2d p, double tol) => p.X >= MinX - tol && p.X <= MaxX + tol && p.Y >= MinY - tol && p.Y <= MaxY + tol;

        /// <summary>Total length along the centreline up to the start of segment k.</summary>
        public double DistTo(int k) { double s = 0; for (int i = 0; i < k; i++) s += Pts[i].GetDistanceTo(Pts[i + 1]); return s; }
        public double Length => DistTo(N - 1);

        /// <summary>Locate a distance along the run: segment index and offset in it.</summary>
        public bool Locate(double dist, out int seg, out double s)
        {
            double acc = 0;
            for (int k = 0; k < N - 1; k++)
            {
                double l = Pts[k].GetDistanceTo(Pts[k + 1]);
                if (dist <= acc + l + 1e-6) { seg = k; s = Math.Max(0, dist - acc); return true; }
                acc += l;
            }
            seg = -1; s = 0; return false;
        }

        /// <summary>Projects p on the run; returns distance from centreline, segment, offset, distance along.</summary>
        public double Project(Point2d p, out int seg, out double s, out double along)
        {
            double best = double.MaxValue, acc = 0; seg = -1; s = 0; along = 0;
            for (int k = 0; k < N - 1; k++)
            {
                var a = Pts[k]; var v = Pts[k + 1] - a; double l = v.Length;
                if (l < 1e-9) continue;
                double t = Math.Max(0, Math.Min(l, (p - a).DotProduct(v) / l));
                double dd = (a + v.GetNormal() * t).GetDistanceTo(p);
                if (dd < best) { best = dd; seg = k; s = t; along = acc + t; }
                acc += l;
            }
            return best;
        }
    }

    public class Batch
    {
        public Database Db;
        public Transaction Tr;
        public List<PathInfo> Paths = new();
        public Dictionary<ObjectId, PathInfo> ById = new();
        public Dictionary<string, List<ObjectId>> Gens = new();
        public List<string> Messages = new();

        public Batch(Database db, Transaction tr)
        {
            Db = db; Tr = tr;
            RunData.EnsureApp(db, tr);
            var bt = (BlockTable)tr.GetObject(db.BlockTableId, OpenMode.ForRead);
            foreach (var spaceName in new[] { BlockTableRecord.ModelSpace })
            {
                var ms = (BlockTableRecord)tr.GetObject(bt[spaceName], OpenMode.ForRead);
                foreach (ObjectId id in ms)
                {
                    if (id.IsErased) continue;
                    var cls = id.ObjectClass.DxfName;
                    if (cls != "LWPOLYLINE" && cls != "INSERT" && cls != "MTEXT") continue;
                    var o = tr.GetObject(id, OpenMode.ForRead);
                    var owner = RunData.GenOwner(o);
                    if (owner != null)
                    {
                        if (!Gens.TryGetValue(owner, out var l)) Gens[owner] = l = new List<ObjectId>();
                        l.Add(id);
                        continue;
                    }
                    if (o is Polyline pl && RunData.IsPath(pl)) Add(pl);
                }
            }
        }

        PathInfo Add(Polyline pl)
        {
            var p = new PathInfo { Id = pl.ObjectId, H = pl.Handle, Data = RunData.Read(pl), Elev = pl.Elevation, Owner = pl.OwnerId };
            for (int i = 0; i < pl.NumberOfVertices; i++)
            {
                var q = pl.GetPoint2dAt(i);
                if (p.Pts.Count == 0 || p.Pts[p.Pts.Count - 1].GetDistanceTo(q) > 1e-3) p.Pts.Add(q);
            }
            if (p.Pts.Count == 0) return null;
            // extra clicks on a straight line are not real vertices: the pipe/duct is one straight piece there
            for (int i = p.Pts.Count - 2; i >= 1; i--)
            {
                var a = p.Pts[i] - p.Pts[i - 1]; var c = p.Pts[i + 1] - p.Pts[i];
                if (a.Length < 1e-9 || c.Length < 1e-9) continue;
                double ang = Math.Abs(Math.Atan2(a.X * c.Y - a.Y * c.X, a.X * c.X + a.Y * c.Y));
                if (ang < 0.5 * Math.PI / 180.0) p.Pts.RemoveAt(i);
            }
            p.MinX = p.Pts.Min(q => q.X); p.MaxX = p.Pts.Max(q => q.X);
            p.MinY = p.Pts.Min(q => q.Y); p.MaxY = p.Pts.Max(q => q.Y);
            p.D = Catalog.Resolve(Catalog.Get(p.Data.FamilyId), p.Data.SizeKey);
            Paths.Add(p); ById[p.Id] = p;
            return p;
        }

        public PathInfo Find(ObjectId id) => ById.TryGetValue(id, out var p) ? p : null;

        public void EraseGens(string handle, ObjectId keep = default)
        {
            if (!Gens.TryGetValue(handle, out var l)) return;
            foreach (var id in l)
            {
                if (id.IsErased || id == keep) continue;
                var e = Tr.GetObject(id, OpenMode.ForWrite, false, true);
                e.Erase();
            }
            Gens.Remove(handle);
        }
    }

    public static class Generator
    {
        public const double Tol = 1.0;
        const double Deg = Math.PI / 180.0;

        /// <summary>Tag MText of each run (so picking a run's pipe also picks its tag).</summary>
        public static readonly Dictionary<ObjectId, ObjectId> TagOf = new();
        /// <summary>Every generated object (outline, centreline, fittings, tag) of each run.</summary>
        public static readonly Dictionary<ObjectId, List<ObjectId>> GensOf = new();

        static double Ang(Vector2d v) => Math.Atan2(v.Y, v.X);
        static double Signed(Vector2d from, Vector2d to) => Math.Atan2(from.X * to.Y - from.Y * to.X, from.X * to.X + from.Y * to.Y) / Deg;
        static string N1(double v) => v.ToString("0.#", CultureInfo.InvariantCulture);

        class Conn
        {
            public PathInfo Other;
            public bool Inline;
            public int OtherPort;   // inline: port index of the other run
            public int Seg;         // tee: segment of the host
            public double S, Along;
        }

        /// <summary>What is the given port of P connected to (inline with another run's end, or on another run = tee)?</summary>
        static Conn PortConn(Batch b, PathInfo p, int port)
        {
            var pt = p.PortPt(port);
            foreach (var q in b.Paths)
            {
                if (q == p || q.N < 2 || !q.Near(pt, Tol)) continue;
                for (int j = 0; j < 2; j++)
                    if (q.PortPt(j).GetDistanceTo(pt) <= Tol) return new Conn { Other = q, Inline = true, OtherPort = j };
            }
            foreach (var q in b.Paths)
            {
                if (q == p || q.N < 2 || !q.Near(pt, Tol)) continue;
                if (q.Project(pt, out int seg, out double s, out double along) <= Tol)
                    return new Conn { Other = q, Inline = false, Seg = seg, S = s, Along = along };
            }
            return null;
        }

        /// <summary>Is P the run that draws the elbow of an inline junction with Q?</summary>
        static bool OwnsJunction(PathInfo p, PathInfo q)
        {
            if (Math.Abs(p.Size - q.Size) > 1e-6) return p.Size > q.Size;
            return p.H.Value < q.H.Value;
        }

        /// <summary>Signed branch angle snapped to 90/45; flips the run direction when the branch points backwards.</summary>
        static double BranchAngle(ref Vector2d runDir, Vector2d branchOut)
        {
            double a = Signed(runDir, branchOut);
            if (Math.Abs(a) > 95) { runDir = -runDir; a = Signed(runDir, branchOut); }
            double aa = Math.Abs(a);
            if (Math.Abs(aa - 90) <= 5) return 90 * Math.Sign(a);
            if (Math.Abs(aa - 45) <= 5) return 45 * Math.Sign(a);
            return Math.Round(a, 1);
        }

        static ObjectId Linetype(Database db, Transaction tr, string name)
        {
            var ltt = (LinetypeTable)tr.GetObject(db.LinetypeTableId, OpenMode.ForRead);
            if (!ltt.Has(name)) { try { db.LoadLineTypeFile(name, "acadiso.lin"); } catch { try { db.LoadLineTypeFile(name, "acad.lin"); } catch { } } }
            return ltt.Has(name) ? ltt[name] : ObjectId.Null;
        }

        static void EnsureLayer(Database db, Transaction tr, string name, short color, string lt = null, bool path = false)
        {
            var lt0 = (LayerTable)tr.GetObject(db.LayerTableId, OpenMode.ForRead);
            if (lt0.Has(name))
            {
                if (lt == null) return;
                // upgrade older drawings (centrelines used CENTER2)
                var ex = (LayerTableRecord)tr.GetObject(lt0[name], OpenMode.ForRead);
                var want = Linetype(db, tr, lt);
                if (!want.IsNull && ex.LinetypeObjectId != want) { ex.UpgradeOpen(); ex.LinetypeObjectId = want; }
                return;
            }
            var rec = new LayerTableRecord { Name = name, Color = Autodesk.AutoCAD.Colors.Color.FromColorIndex(Autodesk.AutoCAD.Colors.ColorMethod.ByAci, color) };
            if (lt != null) { var id = Linetype(db, tr, lt); if (!id.IsNull) rec.LinetypeObjectId = id; }
            if (path)
            {
                rec.IsPlottable = false;
                rec.Description = "OFluid run paths (edit these; not plotted)";
            }
            lt0.UpgradeOpen();
            lt0.Add(rec);
            tr.AddNewlyCreatedDBObject(rec, true);
            if (path) rec.Transparency = new Autodesk.AutoCAD.Colors.Transparency((byte)45);   // ~82 % transparent
        }

        /// <summary>Entity linetype scale giving a CENTER pattern of about 1.5 x the pipe width (60..900 mm).</summary>
        static double CenterScale(Database db, Transaction tr, double w)
        {
            double pat = 31.75;
            var ltt = (LinetypeTable)tr.GetObject(db.LinetypeTableId, OpenMode.ForRead);
            if (ltt.Has("CENTER"))
            {
                var rec = (LinetypeTableRecord)tr.GetObject(ltt["CENTER"], OpenMode.ForRead);
                if (rec.PatternLength > 1e-6) pat = rec.PatternLength;
            }
            double want = Math.Max(60, Math.Min(900, w * 1.5));
            double global = db.Ltscale > 1e-9 ? db.Ltscale : 1;
            return Math.Max(0.01, want / (pat * global));
        }

        /// <summary>OFluid works in millimetres: decimal units, mm insertion units, metric.</summary>
        public static void EnsureMillimetres(Database db)
        {
            try
            {
                if (db.Insunits != UnitsValue.Millimeters) db.Insunits = UnitsValue.Millimeters;
                if (db.Measurement != MeasurementValue.Metric) db.Measurement = MeasurementValue.Metric;
                if (db.Lunits != 2) db.Lunits = 2;
            }
            catch { }
        }

        public static void EnsureLayers(Database db, Transaction tr, SystemDef sys)
        {
            EnsureMillimetres(db);
            EnsureLayer(db, tr, Systems.BodyLayer(sys), sys.Color);
            EnsureLayer(db, tr, Systems.CenterLayer(sys), sys.Color, "CENTER");
            EnsureLayer(db, tr, Systems.TagLayer(sys), 7);
            EnsureLayer(db, tr, Systems.PathLayer(sys), 8, null, path: true);
        }

        /// <summary>
        /// Distance from a riser centre to the edge of its section symbol along direction u
        /// (a pipe/duct joining a riser stops there). axis = local X of the riser symbol.
        /// </summary>
        static double RiserTrim(Dims d, Vector2d axis, Vector2d u)
        {
            if (!d.Fam.IsRect) return FittingGeo.RiserRadius(d);
            double hx = d.H / 2, hy = d.W / 2;
            double cx = Math.Abs(u.DotProduct(axis)), cy = Math.Abs(u.DotProduct(axis.GetPerpendicularVector()));
            double tx = cx < 1e-6 ? double.MaxValue : hx / cx, ty = cy < 1e-6 ? double.MaxValue : hy / cy;
            return Math.Min(tx, ty);
        }

        /// <summary>Re-creates every generated object of run P. Returns the runs P is connected to.</summary>
        public static HashSet<ObjectId> Regen(Batch b, PathInfo p)
        {
            var related = new HashSet<ObjectId>();
            string hs = p.H.ToString();
            // keep the tag text where the user placed it
            ObjectId tagId = ObjectId.Null;
            if (b.Gens.TryGetValue(hs, out var olds))
                tagId = olds.FirstOrDefault(i => !i.IsErased && i.ObjectClass.DxfName == "MTEXT");
            b.EraseGens(hs, tagId);
            TagOf.Remove(p.Id);
            var mine = new List<ObjectId>();
            GensOf[p.Id] = mine;
            void DropTag() { if (!tagId.IsNull) { b.Tr.GetObject(tagId, OpenMode.ForWrite).Erase(); tagId = ObjectId.Null; } }
            if (p.N < 2) { DropTag(); return related; }
            if (p.D == null)
            {
                DropTag();
                b.Messages.Add($"OFluid: run {p.H} has unknown family/size '{p.Data.FamilyId} {p.Data.SizeKey}' - only the path is shown.");
                return related;
            }
            var sys = Systems.Get(p.Data.System);
            EnsureLayers(b.Db, b.Tr, sys);
            string body = Systems.BodyLayer(sys), clLayer = Systems.CenterLayer(sys);
            var space = (BlockTableRecord)b.Tr.GetObject(p.Owner, OpenMode.ForWrite);
            var D = p.D;
            int n = p.N;

            // the path itself lives on the faint, non-plotting PATH layer
            {
                var pathEnt = (Entity)b.Tr.GetObject(p.Id, OpenMode.ForRead);
                if (pathEnt.Layer != Systems.PathLayer(sys)) { pathEnt.UpgradeOpen(); pathEnt.Layer = Systems.PathLayer(sys); }
            }

            void Put(Entity e, string role, string layer = null)
            {
                e.Layer = layer ?? body;
                RunData.MarkGenerated(e, p.H, role);
                space.AppendEntity(e);
                mine.Add(e.ObjectId);
                b.Tr.AddNewlyCreatedDBObject(e, true);
            }
            void Insert(string kind, Dims dims, Func<List<Entity>> build, Point2d at, double rot, string role)
            {
                var id = FittingGeo.GetBlock(b.Db, b.Tr, FittingGeo.Name(dims, kind), build);
                var br = new BlockReference(new Point3d(at.X, at.Y, p.Elev), id) { Rotation = rot };
                Put(br, role);
            }
            double ltScale = CenterScale(b.Db, b.Tr, D.W);
            void CenterLine(params (Point2d pt, double bulge)[] v)
            {
                if (v.Length < 2) return;
                var pl = new Polyline();
                for (int i = 0; i < v.Length; i++) pl.AddVertexAt(i, v[i].pt, v[i].bulge, 0, 0);
                if (pl.Length < 1) { pl.Dispose(); return; }
                pl.Elevation = p.Elev;
                pl.LinetypeScale = ltScale;
                pl.Plinegen = true;      // one continuous dash pattern through all vertices
                Put(pl, "CL", clLayer);
            }

            // ---- directions & interior elbows
            var dirs = new List<Vector2d>(); var lens = new List<double>();
            for (int k = 0; k < n - 1; k++) { var v = p.Pts[k + 1] - p.Pts[k]; dirs.Add(v.GetNormal()); lens.Add(v.Length); }
            var ce = new double[n];
            var straightAt = new bool[n];   // interior vertex on a straight line (extra click): no joint
            var arcT = new double[n];
            var defls = new double[n];
            for (int i = 1; i < n - 1; i++)
            {
                double defl = Signed(dirs[i - 1], dirs[i]);
                if (Math.Abs(defl) < 0.5) { straightAt[i] = true; continue; }
                if (Math.Abs(defl) > 179) { b.Messages.Add($"OFluid: run {p.H} doubles back on itself at vertex {i}."); continue; }
                double dd = Math.Round(defl, 1);
                var g = FittingGeo.ElbowGeom(D, dd);
                ce[i] = g.ce; arcT[i] = g.ce - g.hub; defls[i] = dd;
                Insert(FittingGeo.ElbowKind(dd), D, () => FittingGeo.Elbow(D, dd), p.Pts[i], Ang(dirs[i - 1]), "ELBOW");
            }

            // ---- the two ends
            var trim = new double[2];
            void RiserJoin(int port, Point2d at, Vector2d outDir, double edge)
            {
                double e = Math.Round(edge, 1);
                trim[port] = FittingGeo.RiserJoinCE(D, e);
                Insert("EJ" + N1(e), D, () => FittingGeo.RiserJoin(D, e), at, Ang(-outDir), "ELBOW");
            }
            var clTrim = new double[2];
            var seamless = new bool[2];   // straight, same-size continuation: no joint line across the pipe
            for (int port = 0; port < 2; port++)
            {
                var pt = p.PortPt(port); var outDir = p.PortOut(port);
                var evt = p.PortEvt(port);
                var c = PortConn(b, p, port);
                if (c != null) related.Add(c.Other.Id);
                if (evt != VEvt.None)
                {
                    if (evt == VEvt.Both)
                    {
                        trim[port] = FittingGeo.VertTeeCE(D);
                        Insert("RTEE", D, () => FittingGeo.RiserTee(D), pt, Ang(-outDir), $"RISER@{port}");
                    }
                    else
                    {
                        trim[port] = FittingGeo.VertElbowCE(D);
                        bool up = evt == VEvt.Up;
                        string role = (up ? "ELBOW-UP@" : "ELBOW-DOWN@") + port;
                        // another run continues from this riser on the other level: draw the pair as one assembly
                        var j = c != null && c.Inline && c.Other.D != null && c.Other.PortEvt(c.OtherPort) == VEvt.None ? c.Other : null;
                        if (j == null)
                            Insert(up ? "EUP" : "EDN", D, () => FittingGeo.VertElbow(D, up), pt, Ang(-outDir), role);
                        else if (!up)
                            Insert("EUPPER", D, () => FittingGeo.UpperElbow(D), pt, Ang(-outDir), role);   // this run is the upper one
                        else
                        {
                            double t = Math.Round(FittingGeo.CoverLength(j.D, j.PortOut(c.OtherPort), D, outDir), 1);
                            Insert("ELOWER" + N1(t), D, () => FittingGeo.LowerElbow(D, t), pt, Ang(-outDir), role);
                        }
                    }
                    continue;
                }
                if (c == null || c.Other.D == null || c.Other.D.Fam.Id != D.Fam.Id) continue;
                var q = c.Other;
                if (c.Inline)
                {
                    var qe = q.PortEvt(c.OtherPort);
                    if (qe != VEvt.None)
                    {
                        // continuing from the riser of another run (other level): the other elbow of the assembly
                        if (qe == VEvt.Both)
                            RiserJoin(port, pt, outDir, RiserTrim(q.D, -q.PortOut(c.OtherPort), outDir));
                        else if (qe == VEvt.Up)
                        {
                            // q turns up into this run: this run is the upper one
                            trim[port] = FittingGeo.VertElbowCE(D);
                            Insert("EUPPER", D, () => FittingGeo.UpperElbow(D), pt, Ang(-outDir), "ELBOW");
                        }
                        else
                        {
                            // q comes down to this run: this run is the lower one, partly under q's elbow
                            trim[port] = FittingGeo.VertElbowCE(D);
                            double tc = Math.Round(FittingGeo.CoverLength(q.D, q.PortOut(c.OtherPort), D, outDir), 1);
                            Insert("ELOWER" + N1(tc), D, () => FittingGeo.LowerElbow(D, tc), pt, Ang(-outDir), "ELBOW");
                        }
                        continue;
                    }
                    bool owner = OwnsJunction(p, q);
                    var ownerRun = owner ? p : q;
                    var tIn = owner ? -outDir : -q.PortOut(c.OtherPort);
                    var tOut = owner ? q.PortOut(c.OtherPort) : outDir;
                    double defl = Math.Round(Signed(tIn, tOut), 1);
                    bool bend = !(Math.Abs(defl) < 0.5 || Math.Abs(defl) > 179);
                    double elbowCE = 0, t = 0;
                    if (bend) { var g = FittingGeo.ElbowGeom(ownerRun.D, defl); elbowCE = g.ce; t = g.ce - g.hub; }
                    clTrim[port] = t;
                    if (!bend && q.D.Key == D.Key) { seamless[port] = true; continue; }
                    if (owner)
                    {
                        trim[port] = elbowCE;
                        if (bend)
                        {
                            Insert(FittingGeo.ElbowKind(defl), D, () => FittingGeo.Elbow(D, defl), pt, Ang(tIn), "ELBOW");
                            CenterLine((pt - tIn * t, Math.Tan(defl * Deg / 4)), (pt + tOut * t, 0));
                        }
                    }
                    else
                    {
                        double red = 0;
                        if (q.D.Key != D.Key)
                        {
                            var big = q.D; var small = D;
                            red = Catalog.ReducerLength(big, small);
                            double rl = red;
                            Insert($"R{small.Key}", big, () => FittingGeo.Reducer(big, small, rl), pt + outDir * elbowCE, Ang(outDir), "REDUCER");
                        }
                        trim[port] = elbowCE + red;
                    }
                }
                else
                {
                    // ending on another run's body: plan tee, unless that point is a tee up/down of the host
                    if (q.Data.Tees.Any(t => Math.Abs(t.Dist - c.Along) <= Tol * 2))
                    {
                        RiserJoin(port, pt, outDir, RiserTrim(q.D, (q.Pts[c.Seg + 1] - q.Pts[c.Seg]).GetNormal(), outDir));
                        continue;
                    }
                    var runDir = (q.Pts[c.Seg + 1] - q.Pts[c.Seg]).GetNormal();
                    double ang = BranchAngle(ref runDir, outDir);
                    trim[port] = FittingGeo.TeeSizing(q.D, D, ang).CEBranch;
                }
            }

            // ---- cut-outs along the run: tees hosted on this run, tee up/down events, valves
            var cuts = new List<(int seg, double a, double b)>();
            foreach (var r in b.Paths)
            {
                if (r == p || r.N < 2) continue;
                for (int port = 0; port < 2; port++)
                {
                    var pt = r.PortPt(port);
                    if (!p.Near(pt, Tol) || r.PortEvt(port) != VEvt.None) continue;
                    if (p.PortPt(0).GetDistanceTo(pt) <= Tol || p.PortPt(1).GetDistanceTo(pt) <= Tol) continue; // inline, not a tee
                    if (p.Project(pt, out int seg, out double s, out double along) > Tol) continue;
                    related.Add(r.Id);
                    if (p.Data.Tees.Any(t => Math.Abs(t.Dist - along) <= Tol * 2)) continue;   // joins the vertical tee
                    var runDir = dirs[seg];
                    double ang = BranchAngle(ref runDir, r.PortOut(port));
                    var brD = r.D != null && r.D.Fam.Id == D.Fam.Id ? r.D : D;
                    var ts = FittingGeo.TeeSizing(D, brD, ang);
                    double a2 = ang;
                    Insert(FittingGeo.TeeKind(brD, a2), D, () => FittingGeo.Tee(D, brD, a2), p.Pts[seg] + dirs[seg] * s, Ang(runDir), D.Fam.IsDuct ? "TAKEOFF" : Math.Abs(ang) == 45 ? "Y-BRANCH" : "TEE");
                    if (!D.Fam.IsDuct) cuts.Add((seg, s - ts.CERun, s + ts.CERun));   // a duct take-off sits on the continuous main
                }
            }
            foreach (var t in p.Data.Tees)
            {
                if (!p.Locate(t.Dist, out int seg, out double s)) continue;
                double vce = FittingGeo.VertTeeCE(D);
                bool up = t.Kind == VEvt.Up;
                Insert(up ? "TUP" : "TDN", D, () => FittingGeo.VertTee(D, up), p.Pts[seg] + dirs[seg] * s, Ang(dirs[seg]), (up ? "TEE-UP@" : "TEE-DOWN@") + N1(t.Dist));
                cuts.Add((seg, s - vce, s + vce));
            }
            foreach (var v in p.Data.Valves)
            {
                var vt = ValveCatalog.Get(v.Type);
                if (vt == null) { b.Messages.Add($"OFluid: valve type '{v.Type}' is not in the valve catalogue."); continue; }
                if (!p.Locate(v.Dist, out int seg, out double s)) continue;
                double len = vt.Length(D);
                Insert($"V{vt.Id}_{N1(len)}", D, () => FittingGeo.Valve(D, vt, len), p.Pts[seg] + dirs[seg] * s, Ang(dirs[seg]), "VALVE@" + N1(v.Dist));
                cuts.Add((seg, s - len / 2, s + len / 2));
            }

            // ---- straight pieces
            (Point2d a, Point2d b, double len, Vector2d dir) longest = default;
            for (int k = 0; k < n - 1; k++)
            {
                double a = k == 0 ? trim[0] : ce[k];
                double e = lens[k] - (k == n - 2 ? trim[1] : ce[k + 1]);
                if (e - a < -0.5) { b.Messages.Add($"OFluid: segment {k + 1} of run {p.H} is too short for its fittings."); continue; }
                var pieces = new List<(double, double)> { (a, e) };
                bool noCapA = k == 0 ? seamless[0] : straightAt[k], noCapE = k == n - 2 ? seamless[1] : straightAt[k + 1];
                foreach (var c in cuts.Where(c => c.seg == k).OrderBy(c => c.a))
                {
                    var next = new List<(double, double)>();
                    foreach (var (x0, x1) in pieces)
                    {
                        if (c.b <= x0 || c.a >= x1) { next.Add((x0, x1)); continue; }
                        if (c.a > x0) next.Add((x0, c.a));
                        if (c.b < x1) next.Add((c.b, x1));
                    }
                    pieces = next;
                }
                foreach (var (x0, x1) in pieces)
                {
                    if (x1 - x0 < 0.5) continue;
                    var pa = p.Pts[k] + dirs[k] * x0; var pb = p.Pts[k] + dirs[k] * x1;
                    var nrm = dirs[k].GetPerpendicularVector() * (D.W / 2);
                    bool capA = !(noCapA && Math.Abs(x0 - a) < 1e-6), capB = !(noCapE && Math.Abs(x1 - e) < 1e-6);
                    string role = D.Fam.IsDuct ? "DUCT" : "PIPE";
                    if (capA && capB)
                    {
                        var pl = new Polyline();
                        pl.AddVertexAt(0, pa - nrm, 0, 0, 0); pl.AddVertexAt(1, pb - nrm, 0, 0, 0);
                        pl.AddVertexAt(2, pb + nrm, 0, 0, 0); pl.AddVertexAt(3, pa + nrm, 0, 0, 0);
                        pl.Closed = true; pl.Elevation = p.Elev;
                        Put(pl, role);
                    }
                    else
                    {
                        // open outline: no joint line where the pipe simply continues
                        var v = capA ? new List<Point2d> { pb - nrm, pa - nrm, pa + nrm, pb + nrm }
                              : capB ? new List<Point2d> { pa - nrm, pb - nrm, pb + nrm, pa + nrm }
                              : new List<Point2d> { pa - nrm, pb - nrm };
                        var pl = new Polyline();
                        for (int i = 0; i < v.Count; i++) pl.AddVertexAt(i, v[i], 0, 0, 0);
                        pl.Elevation = p.Elev;
                        Put(pl, role);
                        if (!capA && !capB)
                        {
                            var p2 = new Polyline();
                            p2.AddVertexAt(0, pa + nrm, 0, 0, 0); p2.AddVertexAt(1, pb + nrm, 0, 0, 0);
                            p2.Elevation = p.Elev;
                            Put(p2, role);
                        }
                    }
                    if (x1 - x0 > longest.len) longest = (pa, pb, x1 - x0, dirs[k]);
                }
            }

            // ---- centreline (CENTER linetype) that follows the bends of the elbows
            {
                var v = new List<(Point2d, double)> { (p.Pts[0] + dirs[0] * Math.Min(clTrim[0], lens[0]), 0) };
                for (int i = 1; i < n - 1; i++)
                {
                    if (ce[i] <= 0) { v.Add((p.Pts[i], 0)); continue; }
                    v.Add((p.Pts[i] - dirs[i - 1] * arcT[i], Math.Tan(defls[i] * Deg / 4)));
                    v.Add((p.Pts[i] + dirs[i] * arcT[i], 0));
                }
                v.Add((p.Pts[n - 1] - dirs[n - 2] * Math.Min(clTrim[1], lens[n - 2]), 0));
                CenterLine(v.ToArray());
            }

            // ---- tag (separate text: move it anywhere, it stays there)
            if (!p.Data.Tag || longest.len <= 0) { DropTag(); return related; }
            double h = Settings.Current.TagHeight;
            double rot = Ang(longest.dir);
            var dir = longest.dir;
            if (rot > Math.PI / 2 + 1e-6 || rot <= -Math.PI / 2 + 1e-6) { rot += Math.PI; dir = -dir; }
            var side = dir.GetPerpendicularVector();
            var mid = new Point2d((longest.a.X + longest.b.X) / 2, (longest.a.Y + longest.b.Y) / 2) + side * (D.W / 2 + h * 0.8);
            if (!tagId.IsNull)
            {
                var mt = (MText)b.Tr.GetObject(tagId, OpenMode.ForWrite);
                mt.Contents = TagText(p);
                mt.TextHeight = h;
                mt.Layer = Systems.TagLayer(sys);
                var loc = new Point2d(mt.Location.X, mt.Location.Y);
                // the run was moved far away from its tag: bring the tag back next to it
                if (p.Project(loc, out _, out _, out _) > D.W / 2 + h * 15)
                {
                    mt.Location = new Point3d(mid.X, mid.Y, p.Elev);
                    mt.Rotation = rot;
                }
                TagOf[p.Id] = tagId;
                mine.Add(tagId);
            }
            else
            {
                var mt = new MText
                {
                    Contents = TagText(p),
                    TextHeight = h,
                    Location = new Point3d(mid.X, mid.Y, p.Elev),
                    Rotation = rot,
                    Attachment = AttachmentPoint.MiddleCenter,
                    TextStyleId = b.Db.Textstyle,
                };
                Put(mt, "TAG", Systems.TagLayer(sys));
                TagOf[p.Id] = mt.ObjectId;
            }
            return related;
        }

        public static string TagText(PathInfo p)
        {
            var d = p.D;
            string size = d.Fam.IsRect ? d.Label : d.Fam.TagPrefix + d.Label;
            string joint = d.Joint == "GRV" ? " GRV" : d.Joint == "THR" ? " THR" : "";
            string s = $"{size}{joint} {p.Data.System}";
            if (!string.IsNullOrWhiteSpace(p.Data.Suffix)) s += " " + p.Data.Suffix.Trim();
            return s;
        }
    }
}
