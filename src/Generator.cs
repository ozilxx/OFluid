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
        public List<Point2d> Pts = new(); // in drawing units
        public double Elev;
        public ObjectId Owner;
        public double MinX, MinY, MaxX, MaxY;
        public bool IsLocked;

        public int N => Pts.Count;
        public Point2d PortPt(int i) => i == 0 ? Pts[0] : Pts[N - 1];
        /// <summary>Direction pointing from the port into the run.</summary>
        public Vector2d PortOut(int i) => i == 0 ? (Pts[1] - Pts[0]).GetNormal() : (Pts[N - 2] - Pts[N - 1]).GetNormal();
        public VEvt PortEvt(int i) => i == 0 ? Data.StartEvt : Data.EndEvt;
        public double Size => D == null ? 0 : D.W * D.H;
        public bool Near(Point2d p, double tol) => p.X >= MinX - tol && p.X <= MaxX + tol && p.Y >= MinY - tol && p.Y <= MaxY + tol;

        public double DistTo(int k) { double s = 0; for (int i = 0; i < k; i++) s += Pts[i].GetDistanceTo(Pts[i + 1]); return s; }
        public double Length => DistTo(N - 1);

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
        public DrawingUnit Unit;
        public double Scale;       // mm -> drawing units
        public double MmPerUnit;   // drawing units -> mm
        public double PlotScale;
        public List<PathInfo> Paths = new();
        public Dictionary<ObjectId, PathInfo> ById = new();
        public Dictionary<string, PathInfo> ByHandle = new(StringComparer.OrdinalIgnoreCase);
        public Dictionary<string, List<ObjectId>> Gens = new(StringComparer.OrdinalIgnoreCase);
        public List<string> Messages = new();
        RunGraph _graph;
        public RunGraph Graph => _graph ??= BuildGraph(includeConflicts: false);

        public Batch(Database db, Transaction tr)
        {
            Db = db; Tr = tr;
            Unit = DrawingConfig.GetUnit(db, tr);
            Scale = UnitScale.ScaleFromMm(Unit);
            MmPerUnit = UnitScale.MmPerUnit(Unit);
            PlotScale = DrawingConfig.GetPlotScale(db, tr);
            RunData.EnsureApp(db, tr);

            var cache = Engine.GetCache(db, tr);
            foreach (var kv in cache.Gens)
            {
                var live = kv.Value.Where(id => !id.IsNull && !id.IsErased).ToList();
                if (live.Count > 0) Gens[kv.Key] = live;
            }
            foreach (var id in cache.Paths.ToList())
            {
                if (id.IsNull || id.IsErased) { cache.Paths.Remove(id); continue; }
                try
                {
                    if (tr.GetObject(id, OpenMode.ForRead) is Polyline pl && RunData.IsPath(pl))
                        Add(pl);
                }
                catch { }
            }
        }

        public void RebuildGraph(bool includeConflicts = false)
        {
            _graph = BuildGraph(includeConflicts);
        }

        RunGraph BuildGraph(bool includeConflicts)
        {
            var gRuns = new List<GraphRun>(Paths.Count);
            foreach (var p in Paths)
            {
                if (p.N < 2) continue;
                var sys = Systems.Get(p.Data.System);
                bool isDuct = p.D?.Fam.IsDuct ?? false;
                double? centerMm = p.Data.Elevation.HasValue && p.D != null
                    ? LevelModel.ToCenterMm(p.Data.Elevation.Value, LevelModel.NormalizeRef(p.Data.ElevRef, isDuct), p.D.H, p.D.WallMm)
                    : null;
                gRuns.Add(new GraphRun
                {
                    Id = p.H.ToString(),
                    HandleVal = (ulong)p.H.Value,
                    FamilyId = p.Data.FamilyId ?? "",
                    IsDuct = isDuct,
                    IsRect = p.D?.Fam.IsRect ?? false,
                    SizeKey = p.Data.SizeKey ?? "",
                    WidthMm = p.D?.W ?? 0,
                    HeightMm = p.D?.H ?? 0,
                    System = p.Data.System ?? "",
                    Discipline = sys.Discipline,
                    CenterElevMm = centerMm,
                    InsulationMm = p.Data.InsulationMm,
                    IsFlex = p.Data.IsFlex,
                    StartEvt = p.Data.StartEvt,
                    EndEvt = p.Data.EndEvt,
                    PtsMm = p.Pts.Select(pt => new Pt2(pt.X * MmPerUnit, pt.Y * MmPerUnit)).ToList(),
                    VertTeeDistsMm = p.Data.Tees.Select(t => t.Dist).ToList(),
                });
            }
            return RunGraph.Build(gRuns, Generator.TolMm, includeConflicts: includeConflicts);
        }

        PathInfo Add(Polyline pl)
        {
            bool locked = false;
            try { locked = ((LayerTableRecord)Tr.GetObject(pl.LayerId, OpenMode.ForRead)).IsLocked; } catch { }
            var data = RunData.Read(pl);
            if (data == null) return null;
            var p = new PathInfo { Id = pl.ObjectId, H = pl.Handle, Data = data, Elev = pl.Elevation, Owner = pl.OwnerId, IsLocked = locked };
            double dupTol = 1e-3 * Scale;
            for (int i = 0; i < pl.NumberOfVertices; i++)
            {
                var q = pl.GetPoint2dAt(i);
                if (p.Pts.Count == 0 || p.Pts[p.Pts.Count - 1].GetDistanceTo(q) > dupTol) p.Pts.Add(q);
            }
            if (p.Pts.Count == 0) return null;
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
            Paths.Add(p); ById[p.Id] = p; ByHandle[p.H.ToString()] = p;
            return p;
        }

        public PathInfo Find(ObjectId id) => ById.TryGetValue(id, out var p) ? p : null;
        public PathInfo FindByHandle(string h) => !string.IsNullOrEmpty(h) && ByHandle.TryGetValue(h, out var p) ? p : null;

        public void EraseGens(string handle, ObjectId keep = default)
        {
            if (!Gens.TryGetValue(handle, out var l)) return;
            foreach (var id in l)
            {
                if (id.IsNull || id.IsErased || id == keep) continue;
                try
                {
                    var e = Tr.GetObject(id, OpenMode.ForRead) as Entity;
                    if (e == null) continue;
                    var lr = (LayerTableRecord)Tr.GetObject(e.LayerId, OpenMode.ForRead);
                    if (lr.IsLocked) continue;
                    e.UpgradeOpen();
                    e.Erase();
                }
                catch { }
            }
            Gens.Remove(handle);
        }
    }

    public static class Generator
    {
        public const double TolMm = 1.0;
        const double Deg = Math.PI / 180.0;

        public static readonly Dictionary<ObjectId, ObjectId> TagOf = new();
        public static readonly Dictionary<ObjectId, List<ObjectId>> GensOf = new();

        static double Ang(Vector2d v) => Math.Atan2(v.Y, v.X);
        static double Signed(Vector2d from, Vector2d to) => Math.Atan2(from.X * to.Y - from.Y * to.X, from.X * to.X + from.Y * to.Y) / Deg;
        static string N1(double v) => v.ToString("0.#", CultureInfo.InvariantCulture);

        class Conn
        {
            public PathInfo Other;
            public bool Inline;
            public int OtherPort;
            public int Seg;
            public double S, Along;
            public double LatOffset; // lateral offset between run centrelines (du)
        }

        /// <summary>Same-family (or duct-to-duct), same-system, level-compatible run whose straight interior body passes through pt.</summary>
        internal static PathInfo HostAt(Batch b, PathInfo self, Point2d pt, out int seg, out double s, out double along)
        {
            seg = -1; s = 0; along = 0;
            if (self == null || b?.Graph == null) return null;
            if (!b.Graph.ById.TryGetValue(self.H.ToString(), out var gr)) return null;
            var host = b.Graph.HostAt(gr, new Pt2(pt.X * b.MmPerUnit, pt.Y * b.MmPerUnit), out seg, out double sMm, out double aMm);
            if (host == null) return null;
            s = sMm * b.Scale;
            along = aMm * b.Scale;
            return b.FindByHandle(host.Id);
        }

        static Conn PortConn(Batch b, PathInfo p, int port)
        {
            if (b?.Graph == null || p == null) return null;
            var gc = b.Graph.GetConn(p.H.ToString(), port);
            if (gc == null || gc.Other == null) return null;
            var other = b.FindByHandle(gc.Other.Id);
            if (other == null) return null;
            return new Conn
            {
                Other = other,
                Inline = gc.IsInline,
                OtherPort = gc.OtherPort,
                Seg = gc.Seg,
                S = gc.SMm * b.Scale,
                Along = gc.AlongMm * b.Scale,
                LatOffset = gc.LatOffsetInSelfOutFrameMm * b.Scale,
            };
        }

        static bool OwnsJunction(PathInfo p, PathInfo q)
        {
            if (Math.Abs(p.Size - q.Size) > 1e-6) return p.Size > q.Size;
            return p.H.Value < q.H.Value;
        }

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

        static Autodesk.AutoCAD.Colors.Color TrueRgb(uint rgb) =>
            Autodesk.AutoCAD.Colors.Color.FromRgb((byte)((rgb >> 16) & 0xFF), (byte)((rgb >> 8) & 0xFF), (byte)(rgb & 0xFF));

        static void EnsureLayer(Database db, Transaction tr, string name, uint rgb, string lt = null, bool path = false, bool ins = false)
        {
            var lt0 = (LayerTable)tr.GetObject(db.LayerTableId, OpenMode.ForRead);
            var col = TrueRgb(rgb);
            if (lt0.Has(name))
            {
                var ex = (LayerTableRecord)tr.GetObject(lt0[name], OpenMode.ForRead);
                if (ex.IsLocked) return;
                bool chgLt = false;
                ObjectId want = ObjectId.Null;
                if (lt != null) { want = Linetype(db, tr, lt); chgLt = !want.IsNull && ex.LinetypeObjectId != want; }
                bool chgCol = !path && !ins && ex.Color != col;
                if (chgLt || chgCol)
                {
                    ex.UpgradeOpen();
                    if (chgLt) ex.LinetypeObjectId = want;
                    if (chgCol) ex.Color = col;
                }
                return;
            }
            var rec = new LayerTableRecord { Name = name, Color = col };
            if (lt != null) { var id = Linetype(db, tr, lt); if (!id.IsNull) rec.LinetypeObjectId = id; }
            if (path)
            {
                rec.IsPlottable = false;
                rec.Description = "OFluid run paths (edit these; not plotted)";
            }
            else if (ins)
            {
                rec.Description = "OFluid insulation envelope";
            }
            lt0.UpgradeOpen();
            lt0.Add(rec);
            tr.AddNewlyCreatedDBObject(rec, true);
            if (path) rec.Transparency = new Autodesk.AutoCAD.Colors.Transparency((byte)45);
        }

        static double DashScale(Database db, Transaction tr, string ltName, double desiredMm, double uScale)
        {
            double pat = ltName == "HIDDEN" ? 9.525 : 31.75;
            var ltt = (LinetypeTable)tr.GetObject(db.LinetypeTableId, OpenMode.ForRead);
            if (ltt.Has(ltName))
            {
                var rec = (LinetypeTableRecord)tr.GetObject(ltt[ltName], OpenMode.ForRead);
                if (rec.PatternLength > 1e-6) pat = rec.PatternLength;
            }
            double want = desiredMm * uScale;
            double global = db.Ltscale > 1e-9 ? db.Ltscale : 1;
            return Math.Max(0.001, want / (pat * global));
        }

        public static void EnsureLayers(Database db, Transaction tr, SystemDef sys)
        {
            uint rgb = sys.GetRgb(Settings.Current.ColorTone);
            EnsureLayer(db, tr, Systems.BodyLayer(sys), rgb);
            EnsureLayer(db, tr, Systems.CenterLayer(sys), rgb, "CENTER");
            EnsureLayer(db, tr, Systems.TagLayer(sys), Settings.Current.ColorTone == "Paper" ? 0x0A0A0Au : 0xF2EBDFu);
            EnsureLayer(db, tr, Systems.PathLayer(sys), 0xA39C93u, null, path: true);
            EnsureLayer(db, tr, Systems.InsulationLayer(sys), rgb, "HIDDEN", ins: true);
        }

        static double RiserTrim(Dims d, Vector2d axis, Vector2d u)
        {
            if (!d.Fam.IsRect) return FittingGeo.RiserRadius(d);
            double hx = d.H / 2, hy = d.W / 2;
            double cx = Math.Abs(u.DotProduct(axis)), cy = Math.Abs(u.DotProduct(axis.GetPerpendicularVector()));
            double tx = cx < 1e-6 ? double.MaxValue : hx / cx, ty = cy < 1e-6 ? double.MaxValue : hy / cy;
            return Math.Min(tx, ty);
        }

        public static HashSet<ObjectId> Regen(Batch b, PathInfo p)
        {
            var related = new HashSet<ObjectId>();
            if (p.IsLocked)
            {
                b.Messages.Add($"OFluid: run {p.H} is on a locked layer - skipped.");
                return related;
            }

            double S = b.Scale;        // mm -> du
            double tol = TolMm * S;
            string hs = p.H.ToString();

            ObjectId tagId = ObjectId.Null;
            if (b.Gens.TryGetValue(hs, out var olds))
                tagId = olds.FirstOrDefault(i => !i.IsNull && !i.IsErased && (i.ObjectClass.DxfName == "MTEXT" || i.ObjectClass.DxfName == "MULTILEADER"));
            b.EraseGens(hs, tagId);
            TagOf.Remove(p.Id);
            var mine = new List<ObjectId>();
            GensOf[p.Id] = mine;

            void DropTag()
            {
                if (!tagId.IsNull && !tagId.IsErased)
                {
                    try { var e = (Entity)b.Tr.GetObject(tagId, OpenMode.ForWrite); e.Erase(); } catch { }
                    tagId = ObjectId.Null;
                }
            }

            if (p.N < 2) { DropTag(); return related; }
            if (p.D == null)
            {
                DropTag();
                b.Messages.Add($"OFluid: run {p.H} has unknown family/size '{p.Data.FamilyId} {p.Data.SizeKey}' - only path shown.");
                return related;
            }

            var sys = Systems.Get(p.Data.System);
            EnsureLayers(b.Db, b.Tr, sys);
            string body = Systems.BodyLayer(sys), clLayer = Systems.CenterLayer(sys), insLayer = Systems.InsulationLayer(sys);
            var space = (BlockTableRecord)b.Tr.GetObject(p.Owner, OpenMode.ForWrite);
            var cache = Engine.GetCache(b.Db, b.Tr);
            var D = p.D;
            int n = p.N;

            // Keep path on its non-plotting layer
            {
                var pathEnt = (Entity)b.Tr.GetObject(p.Id, OpenMode.ForRead);
                string wantPath = Systems.PathLayer(sys);
                if (pathEnt.Layer != wantPath) { pathEnt.UpgradeOpen(); pathEnt.Layer = wantPath; }
            }

            void Put(Entity e, string role, string layer = null)
            {
                e.Layer = layer ?? body;
                RunData.MarkGenerated(e, p.H, role);
                space.AppendEntity(e);
                mine.Add(e.ObjectId);
                cache.AddGen(hs, e.ObjectId);
                b.Tr.AddNewlyCreatedDBObject(e, true);
            }
            void Insert(string kind, Dims dims, Func<List<Entity>> build, Point2d at, double rot, string role)
            {
                var id = FittingGeo.GetBlock(b.Db, b.Tr, FittingGeo.Name(dims, kind), build);
                var br = new BlockReference(new Point3d(at.X, at.Y, p.Elev), id)
                {
                    Rotation = rot,
                    ScaleFactors = new Scale3d(S, S, S),
                };
                Put(br, role);
            }
            double clScale = DashScale(b.Db, b.Tr, "CENTER", Math.Max(60, Math.Min(900, D.W * 1.5)), S);
            double hidScale = DashScale(b.Db, b.Tr, "HIDDEN", Math.Max(20, Math.Min(250, D.W * 0.5)), S);

            void CenterLine(params (Point2d pt, double bulge)[] v)
            {
                if (v.Length < 2) return;
                var pl = new Polyline();
                for (int i = 0; i < v.Length; i++) pl.AddVertexAt(i, v[i].pt, v[i].bulge, 0, 0);
                if (pl.Length < tol) { pl.Dispose(); return; }
                pl.Elevation = p.Elev;
                pl.LinetypeScale = clScale;
                pl.Plinegen = true;
                Put(pl, "CL", clLayer);
            }

            // Populate related from graph adjacency (covers multi-end nodes & flex ducts)
            if (b.Graph != null)
            {
                foreach (var nid in b.Graph.GetNeighbors(hs))
                {
                    var np = b.FindByHandle(nid);
                    if (np != null) related.Add(np.Id);
                }
            }

            // ---- flexible duct special renderer
            if (p.Data.IsFlex)
            {
                DrawFlexDuct(b, p, D, S, tol, related, Put, CenterLine);
                EmitTag(b, p, sys, ref tagId, mine, cache, space, hs, DropTag,
                    p.Pts[0], p.Pts[n - 1], (p.Pts[n - 1] - p.Pts[0]).GetNormal(), p.Length, S, Put);
                return related;
            }

            // ---- directions & interior elbows
            var dirs = new List<Vector2d>(); var lens = new List<double>();
            for (int k = 0; k < n - 1; k++) { var v = p.Pts[k + 1] - p.Pts[k]; dirs.Add(v.GetNormal()); lens.Add(v.Length); }
            var ce = new double[n];          // drawing units
            var straightAt = new bool[n];
            var arcT = new double[n];        // drawing units
            var defls = new double[n];
            bool useMiter = D.Fam.IsRect && p.Data.MiteredElbow;

            for (int i = 1; i < n - 1; i++)
            {
                double defl = Signed(dirs[i - 1], dirs[i]);
                if (Math.Abs(defl) < 0.5) { straightAt[i] = true; continue; }
                if (Math.Abs(defl) > 179) { b.Messages.Add($"OFluid: run {p.H} doubles back on itself at vertex {i}."); continue; }
                double dd = Math.Round(defl, 1);
                bool miterThis = useMiter && Math.Abs(Math.Abs(dd) - 90) <= 1.5;
                var g = FittingGeo.ElbowGeom(D, dd, miterThis);
                ce[i] = g.ce * S;
                arcT[i] = miterThis ? 0 : (g.ce - g.hub) * S;
                defls[i] = dd;
                string role = miterThis ? "ELBOW-MITER" : Math.Abs(Math.Abs(dd) - 90) <= 5 ? "ELBOW-90" : Math.Abs(Math.Abs(dd) - 45) <= 5 ? "ELBOW-45" : "ELBOW";
                if (miterThis)
                    Insert(FittingGeo.ElbowKind(dd, true), D, () => FittingGeo.MiteredElbow(D, dd), p.Pts[i], Ang(dirs[i - 1]), role);
                else
                    Insert(FittingGeo.ElbowKind(dd), D, () => FittingGeo.Elbow(D, dd), p.Pts[i], Ang(dirs[i - 1]), role);
            }

            // ---- the two ends
            var trim = new double[2];    // drawing units
            var clTrim = new double[2];  // drawing units
            var seamless = new bool[2];
            void RiserJoin(int port, Point2d at, Vector2d outDir, double edgeMm)
            {
                double e = Math.Round(edgeMm, 1);
                trim[port] = FittingGeo.RiserJoinCE(D, e) * S;
                Insert("EJ" + N1(e), D, () => FittingGeo.RiserJoin(D, e), at, Ang(-outDir), "ELBOW");
            }

            for (int port = 0; port < 2; port++)
            {
                var pt = p.PortPt(port); var outDir = p.PortOut(port);
                var evt = p.PortEvt(port);
                var c = PortConn(b, p, port);
                if (c != null) related.Add(c.Other.Id);
                if (evt != VEvt.None)
                {
                    if (evt == VEvt.Cap)
                    {
                        trim[port] = 0;
                        Insert("CAP", D, () => FittingGeo.EndCap(D), pt, Ang(-outDir), $"CAP@{port}");
                    }
                    else if (evt == VEvt.Both)
                    {
                        trim[port] = FittingGeo.VertTeeCE(D) * S;
                        Insert("RTEE", D, () => FittingGeo.RiserTee(D), pt, Ang(-outDir), $"RISER@{port}");
                    }
                    else
                    {
                        trim[port] = FittingGeo.VertElbowCE(D) * S;
                        bool up = evt == VEvt.Up;
                        string role = (up ? "ELBOW-UP@" : "ELBOW-DOWN@") + port;
                        var j = c != null && c.Inline && c.Other.D != null && c.Other.PortEvt(c.OtherPort) == VEvt.None ? c.Other : null;
                        if (j == null)
                            Insert(up ? "EUP" : "EDN", D, () => FittingGeo.VertElbow(D, up), pt, Ang(-outDir), role);
                        else if (!up)
                            Insert("EUPPER", D, () => FittingGeo.UpperElbow(D), pt, Ang(-outDir), role);
                        else
                        {
                            double t = Math.Round(FittingGeo.CoverLength(j.D, j.PortOut(c.OtherPort), D, outDir), 1);
                            Insert("ELOWER" + N1(t), D, () => FittingGeo.LowerElbow(D, t), pt, Ang(-outDir), role);
                        }
                    }
                    continue;
                }
                if (c == null || c.Other.D == null || (c.Other.D.Fam.Id != D.Fam.Id && !(D.Fam.IsDuct && c.Other.D.Fam.IsDuct && !c.Inline))) continue;
                var q = c.Other;
                if (c.Inline)
                {
                    var qe = q.PortEvt(c.OtherPort);
                    if (qe != VEvt.None && qe != VEvt.Cap)
                    {
                        if (qe == VEvt.Both)
                            RiserJoin(port, pt, outDir, RiserTrim(q.D, -q.PortOut(c.OtherPort), outDir));
                        else if (qe == VEvt.Up)
                        {
                            trim[port] = FittingGeo.VertElbowCE(D) * S;
                            Insert("EUPPER", D, () => FittingGeo.UpperElbow(D), pt, Ang(-outDir), "ELBOW");
                        }
                        else
                        {
                            trim[port] = FittingGeo.VertElbowCE(D) * S;
                            double tc = Math.Round(FittingGeo.CoverLength(q.D, q.PortOut(c.OtherPort), D, outDir), 1);
                            Insert("ELOWER" + N1(tc), D, () => FittingGeo.LowerElbow(D, tc), pt, Ang(-outDir), "ELBOW");
                        }
                        continue;
                    }
                    if (qe == VEvt.Cap) continue;

                    bool owner = OwnsJunction(p, q);
                    var ownerRun = owner ? p : q;
                    var tIn = owner ? -outDir : -q.PortOut(c.OtherPort);
                    var tOut = owner ? q.PortOut(c.OtherPort) : outDir;
                    double defl = Math.Round(Signed(tIn, tOut), 1);
                    bool bend = !(Math.Abs(defl) < 0.5 || Math.Abs(defl) > 179);
                    double elbowCEMm = 0, tMm = 0;
                    bool miterJ = ownerRun.D.Fam.IsRect && ownerRun.Data.MiteredElbow && Math.Abs(Math.Abs(defl) - 90) <= 1.5;
                    if (bend) { var g = FittingGeo.ElbowGeom(ownerRun.D, defl, miterJ); elbowCEMm = g.ce; tMm = miterJ ? 0 : (g.ce - g.hub); }

                    // 3-end pipe node: trim non-owner collinear main (and offset its reducer) clear of the hosted tee body
                    double nodeTeeCeMm = 0;
                    if (!owner && !D.Fam.IsDuct && b.Graph != null)
                    {
                        string qh = q.H.ToString();
                        bool qWye90 = Settings.Current.DrainageWye90 && Systems.Get(q.Data.System).Discipline == "Drainage";
                        foreach (var br in b.Paths)
                        {
                            if (br == p || br == q || br.N < 2 || br.D == null) continue;
                            for (int bp = 0; bp < 2; bp++)
                            {
                                var bgc = b.Graph.GetConn(br.H.ToString(), bp);
                                if (bgc == null || bgc.Kind != ConnKind.BodyBranch || !string.Equals(bgc.Other?.Id, qh, StringComparison.OrdinalIgnoreCase)) continue;
                                if (br.PortPt(bp).GetDistanceTo(pt) > tol) continue;
                                var qRunDir = -q.PortOut(c.OtherPort);
                                double bAng = BranchAngle(ref qRunDir, br.PortOut(bp));
                                var brD = br.D.Fam.Id == q.D.Fam.Id ? br.D : q.D;
                                double ceR = qWye90 && Math.Abs(Math.Abs(bAng) - 90) <= 5
                                    ? FittingGeo.DrainageWye90Sizing(q.D, brD).ceRun
                                    : FittingGeo.TeeSizing(q.D, brD, bAng).CERun;
                                if (ceR > nodeTeeCeMm) nodeTeeCeMm = ceR;
                            }
                        }
                    }

                    clTrim[port] = tMm * S;
                    if (!bend && q.D.Key == D.Key && nodeTeeCeMm <= 0) { seamless[port] = true; continue; }
                    if (owner)
                    {
                        trim[port] = elbowCEMm * S;
                        if (bend)
                        {
                            string rKind = miterJ ? "ELBOW-MITER" : Math.Abs(Math.Abs(defl) - 90) <= 5 ? "ELBOW-90" : Math.Abs(Math.Abs(defl) - 45) <= 5 ? "ELBOW-45" : "ELBOW";
                            if (miterJ)
                                Insert(FittingGeo.ElbowKind(defl, true), D, () => FittingGeo.MiteredElbow(D, defl), pt, Ang(tIn), rKind);
                            else
                                Insert(FittingGeo.ElbowKind(defl), D, () => FittingGeo.Elbow(D, defl), pt, Ang(tIn), rKind);
                            if (tMm > 0) CenterLine((pt - tIn * (tMm * S), Math.Tan(defl * Deg / 4)), (pt + tOut * (tMm * S), 0));
                        }
                    }
                    else
                    {
                        double redMm = 0;
                        if (q.D.Key != D.Key)
                        {
                            var big = q.D; var small = D;
                            redMm = Catalog.ReducerLength(big, small);
                            string rAlign = p.Data.Align;
                            if (q.D.Fam.IsDuct)
                            {
                                // Always compute flush side in small run's OWN outgoing frame, accounting for big.W < small.W when larger-area duct is narrower
                                double latInOut = (pt - q.PortPt(c.OtherPort)).DotProduct(outDir.GetPerpendicularVector());
                                rAlign = Math.Abs(latInOut) <= tol ? "C" : ((latInOut > 0) == (big.W >= small.W) ? "L" : "R");
                            }
                            double rl = redMm;
                            var insPt = q.PortPt(c.OtherPort) + outDir * ((elbowCEMm + nodeTeeCeMm) * S);
                            Insert($"R{small.Key}_{rAlign}", big, () => FittingGeo.Reducer(big, small, rl, rAlign), insPt, Ang(outDir), $"REDUCER:{big.Label}->{small.Label}");
                        }
                        trim[port] = (elbowCEMm + nodeTeeCeMm + redMm) * S;
                    }
                }
                else
                {
                    if (q.Data.Tees.Any(t => Math.Abs(t.Dist * S - c.Along) <= tol * 2))
                    {
                        RiserJoin(port, pt, outDir, RiserTrim(q.D, (q.Pts[c.Seg + 1] - q.Pts[c.Seg]).GetNormal(), outDir));
                        continue;
                    }
                    var runDir = (q.Pts[c.Seg + 1] - q.Pts[c.Seg]).GetNormal();
                    double rawAbs = Math.Abs(Signed(runDir, outDir));
                    if (rawAbs < 10.0 || rawAbs > 170.0)
                    {
                        b.Messages.Add($"OFluid: branch {p.H} meets run {q.H} at shallow angle ({rawAbs:0.0} deg) - untrimmed.");
                        continue;
                    }
                    double ang = BranchAngle(ref runDir, outDir);
                    bool useWye90 = Settings.Current.DrainageWye90 && Systems.Get(q.Data.System).Discipline == "Drainage" && !q.D.Fam.IsDuct && Math.Abs(Math.Abs(ang) - 90) <= 5;
                    trim[port] = (useWye90 ? FittingGeo.DrainageWye90Sizing(q.D, D).ceBranch : FittingGeo.TeeSizing(q.D, D, ang).CEBranch) * S;
                }
            }

            // ---- cut-outs along the run: hosted branches (tee / cross / wye / takeoff), vertical tees, valves
            var cuts = new List<(int seg, double a, double b)>();
            var branchHits = new List<(int seg, double s, double along, PathInfo br, double ang, int brPort)>();
            if (b.Graph != null)
            {
                foreach (var r in b.Paths)
                {
                    if (r == p || r.N < 2) continue;
                    for (int port = 0; port < 2; port++)
                    {
                        var gc = b.Graph.GetConn(r.H.ToString(), port);
                        if (gc == null || gc.Kind != ConnKind.BodyBranch || !string.Equals(gc.Other?.Id, hs, StringComparison.OrdinalIgnoreCase)) continue;
                        if (r.PortEvt(port) != VEvt.None) continue;
                        double along = gc.AlongMm * S;
                        if (p.Data.Tees.Any(t => Math.Abs(t.Dist * S - along) <= tol * 2)) continue;
                        int seg = Math.Max(0, Math.Min(dirs.Count - 1, gc.Seg));
                        double s = gc.SMm * S;
                        related.Add(r.Id);
                        var runDir = dirs[seg];
                        double rawAbs = Math.Abs(Signed(runDir, r.PortOut(port)));
                        if (rawAbs < 10.0 || rawAbs > 170.0)
                        {
                            b.Messages.Add($"OFluid: branch {r.H} meets run {p.H} at shallow angle ({rawAbs:0.0} deg) - take-off skipped.");
                            continue;
                        }
                        double ang = BranchAngle(ref runDir, r.PortOut(port));
                        branchHits.Add((seg, s, along, r, ang, port));
                    }
                }
            }

            // Group opposite branches meeting the same station on a pipe run -> single 4-way CROSS
            var usedHits = new HashSet<int>();
            for (int i = 0; i < branchHits.Count; i++)
            {
                if (usedHits.Contains(i)) continue;
                var h1 = branchHits[i];
                int pairIdx = -1;
                bool wye90 = Settings.Current.DrainageWye90 && sys.Discipline == "Drainage" && !D.Fam.IsDuct;
                if (!D.Fam.IsDuct && !wye90 && Math.Abs(Math.Abs(h1.ang) - 90) <= 5)
                {
                    for (int j = i + 1; j < branchHits.Count; j++)
                    {
                        if (usedHits.Contains(j)) continue;
                        var h2 = branchHits[j];
                        if (h2.seg == h1.seg && Math.Abs(h2.s - h1.s) <= tol * 2 && Math.Abs(Math.Abs(h2.ang) - 90) <= 5 && Math.Sign(h2.ang) != Math.Sign(h1.ang))
                        {
                            pairIdx = j; break;
                        }
                    }
                }
                if (pairIdx >= 0)
                {
                    usedHits.Add(i); usedHits.Add(pairIdx);
                    var h2 = branchHits[pairIdx];
                    var brL = h1.ang > 0 ? h1.br : h2.br;
                    var brR = h1.ang > 0 ? h2.br : h1.br;
                    var dL = brL.D != null && brL.D.Fam.Id == D.Fam.Id ? brL.D : D;
                    var dR = brR.D != null && brR.D.Fam.Id == D.Fam.Id ? brR.D : D;
                    double ceR = Math.Max(FittingGeo.TeeSizing(D, dL, 90).CERun, FittingGeo.TeeSizing(D, dR, -90).CERun) * S;
                    Insert($"X_{dL.Key}_{dR.Key}", D, () => FittingGeo.Cross(D, dL, dR), p.Pts[h1.seg] + dirs[h1.seg] * h1.s, Ang(dirs[h1.seg]), $"CROSS:{D.Label}->{dL.Label}/{dR.Label}");
                    cuts.Add((h1.seg, h1.s - ceR, h1.s + ceR));
                }
                else
                {
                    usedHits.Add(i);
                    var runDir = dirs[h1.seg];
                    double ang = BranchAngle(ref runDir, h1.br.PortOut(h1.brPort));
                    var brD = h1.br.D != null && (h1.br.D.Fam.Id == D.Fam.Id || (D.Fam.IsDuct && h1.br.D.Fam.IsDuct)) ? h1.br.D : D;
                    bool useWye90 = Settings.Current.DrainageWye90 && sys.Discipline == "Drainage" && !D.Fam.IsDuct && Math.Abs(Math.Abs(ang) - 90) <= 5;
                    if (useWye90)
                    {
                        var wsz = FittingGeo.DrainageWye90Sizing(D, brD);
                        bool flp = p.Data.FlipFlow;
                        Insert($"WY90_{brD.Key}_{(ang > 0 ? "L" : "R")}{(flp ? "F" : "")}", D,
                            () => FittingGeo.DrainageWye90(D, brD, Math.Sign(ang), flp),
                            p.Pts[h1.seg] + dirs[h1.seg] * h1.s, Ang(runDir), $"Y-BRANCH:{D.Label}->{brD.Label}");
                        cuts.Add((h1.seg, h1.s - wsz.ceRun * S, h1.s + wsz.ceRun * S));
                    }
                    else
                    {
                        var ts = FittingGeo.TeeSizing(D, brD, ang);
                        bool flp = D.Fam.IsDuct && p.Data.FlipFlow && Math.Abs(Math.Abs(ang) - 90) <= 5;
                        string role = D.Fam.IsDuct
                            ? $"TAKEOFF:{D.Label}->{brD.Fam.TagPrefix}{brD.Label}"
                            : $"{(Math.Abs(ang) == 45 ? "Y-BRANCH" : "TEE")}:{D.Label}->{brD.Label}";
                        Insert(FittingGeo.TeeKind(brD, ang, flp), D, () => FittingGeo.Tee(D, brD, ang, flp),
                            p.Pts[h1.seg] + dirs[h1.seg] * h1.s, Ang(runDir), role);
                        if (!D.Fam.IsDuct) cuts.Add((h1.seg, h1.s - ts.CERun * S, h1.s + ts.CERun * S));
                    }
                }
            }

            foreach (var t in p.Data.Tees)
            {
                if (!p.Locate(t.Dist * S, out int seg, out double s)) continue;
                double vce = FittingGeo.VertTeeCE(D) * S;
                bool up = t.Kind == VEvt.Up;
                Insert(up ? "TUP" : "TDN", D, () => FittingGeo.VertTee(D, up), p.Pts[seg] + dirs[seg] * s, Ang(dirs[seg]), (up ? "TEE-UP@" : "TEE-DOWN@") + N1(t.Dist));
                cuts.Add((seg, s - vce, s + vce));
            }

            foreach (var v in p.Data.Valves)
            {
                var vt = ValveCatalog.Get(v.Type);
                if (vt == null) { b.Messages.Add($"OFluid: valve type '{v.Type}' is not in the valve catalogue."); continue; }
                if (!p.Locate(v.Dist * S, out int seg, out double s)) continue;
                double lenMm = vt.Length(D);
                string flags = v.Flags ?? "";
                bool flipAng = flags.IndexOf('F') >= 0;
                double rot = Ang(dirs[seg]) + (flipAng ? Math.PI : 0);
                string mirTag = flags.IndexOf('M') >= 0 ? "_M" : "";
                Insert($"V{vt.Id}_{N1(lenMm)}{mirTag}", D, () => FittingGeo.Valve(D, vt, lenMm, flags),
                    p.Pts[seg] + dirs[seg] * s, rot, $"VALVE:{vt.Id}@" + N1(v.Dist));
                cuts.Add((seg, s - lenMm * 0.5 * S, s + lenMm * 0.5 * S));
            }

            // ---- straight pieces (+ insulation + 2D crossing breaks)
            (Point2d a, Point2d b, double len, Vector2d dir) longest = default;
            double halfW = D.W * 0.5 * S;
            double insThk = Settings.Current.ShowInsulation && p.Data.InsulationMm > 0 ? p.Data.InsulationMm * S : 0;

            for (int k = 0; k < n - 1; k++)
            {
                double a = k == 0 ? trim[0] : ce[k];
                double e = lens[k] - (k == n - 2 ? trim[1] : ce[k + 1]);
                if (e - a < -0.5 * S) { b.Messages.Add($"OFluid: segment {k + 1} of run {p.H} is too short for its fittings."); continue; }
                var pieces = new List<(double x0, double x1, bool hidden)> { (a, e, false) };
                bool noCapA = k == 0 ? seamless[0] : straightAt[k], noCapE = k == n - 2 ? seamless[1] : straightAt[k + 1];

                // Apply fitting cuts (removed completely)
                foreach (var c in cuts.Where(c => c.seg == k).OrderBy(c => c.a))
                {
                    var next = new List<(double, double, bool)>();
                    foreach (var (x0, x1, h) in pieces)
                    {
                        if (c.b <= x0 || c.a >= x1) { next.Add((x0, x1, h)); continue; }
                        if (c.a > x0) next.Add((x0, c.a, h));
                        if (c.b < x1) next.Add((c.b, x1, h));
                    }
                    pieces = next;
                }

                // Apply 2D crossing breaks (drawn dashed on HIDDEN linetype)
                foreach (var brk in p.Data.Breaks.Where(x => x.seg == k).OrderBy(x => x.a))
                {
                    double ba = brk.a * S, bb = brk.b * S;
                    var next = new List<(double, double, bool)>();
                    foreach (var (x0, x1, h) in pieces)
                    {
                        if (h || bb <= x0 || ba >= x1) { next.Add((x0, x1, h)); continue; }
                        if (ba > x0) next.Add((x0, ba, false));
                        next.Add((Math.Max(x0, ba), Math.Min(x1, bb), true));
                        if (bb < x1) next.Add((bb, x1, false));
                    }
                    pieces = next;
                }

                foreach (var (x0, x1, isHidden) in pieces)
                {
                    if (x1 - x0 < 0.5 * S) continue;
                    var pa = p.Pts[k] + dirs[k] * x0; var pb = p.Pts[k] + dirs[k] * x1;
                    var nrm = dirs[k].GetPerpendicularVector() * halfW;
                    string role = D.Fam.IsDuct ? "DUCT" : "PIPE";

                    if (isHidden)
                    {
                        // Crossing-under segment: two dashed side lines (no caps)
                        foreach (double sgn in new[] { -1.0, 1.0 })
                        {
                            var pl = new Polyline();
                            pl.AddVertexAt(0, pa + nrm * sgn, 0, 0, 0);
                            pl.AddVertexAt(1, pb + nrm * sgn, 0, 0, 0);
                            pl.Elevation = p.Elev;
                            pl.Linetype = "HIDDEN";
                            pl.LinetypeScale = hidScale;
                            Put(pl, role);
                        }
                    }
                    else
                    {
                        bool capA = !(noCapA && Math.Abs(x0 - a) < 1e-6 * S), capB = !(noCapE && Math.Abs(x1 - e) < 1e-6 * S);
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
                    }

                    // Insulation outer lines
                    if (insThk > 0)
                    {
                        var iNrm = dirs[k].GetPerpendicularVector() * (halfW + insThk);
                        foreach (double sgn in new[] { -1.0, 1.0 })
                        {
                            var il = new Polyline();
                            il.AddVertexAt(0, pa + iNrm * sgn, 0, 0, 0);
                            il.AddVertexAt(1, pb + iNrm * sgn, 0, 0, 0);
                            il.Elevation = p.Elev;
                            il.LinetypeScale = hidScale;
                            Put(il, "INS", insLayer);
                        }
                    }

                    if (!isHidden && x1 - x0 > longest.len) longest = (pa, pb, x1 - x0, dirs[k]);
                }
            }

            // ---- centreline
            {
                var v = new List<(Point2d, double)> { (p.Pts[0] + dirs[0] * Math.Min(clTrim[0], lens[0]), 0) };
                for (int i = 1; i < n - 1; i++)
                {
                    if (ce[i] <= 0 || arcT[i] <= 0) { v.Add((p.Pts[i], 0)); continue; }
                    v.Add((p.Pts[i] - dirs[i - 1] * arcT[i], Math.Tan(defls[i] * Deg / 4)));
                    v.Add((p.Pts[i] + dirs[i] * arcT[i], 0));
                }
                v.Add((p.Pts[n - 1] - dirs[n - 2] * Math.Min(clTrim[1], lens[n - 2]), 0));
                CenterLine(v.ToArray());
            }

            // ---- tag (MText or MLeader)
            EmitTag(b, p, sys, ref tagId, mine, cache, space, hs, DropTag,
                longest.a, longest.b, longest.dir, longest.len, S, Put);
            return related;
        }

        static void DrawFlexDuct(Batch b, PathInfo p, Dims D, double S, double tol, HashSet<ObjectId> related, Action<Entity, string, string> put, Action<(Point2d, double)[]> centerLine)
        {
            var drawPts = new List<Point2d>(p.Pts);
            for (int port = 0; port < 2; port++)
            {
                var c = PortConn(b, p, port);
                if (c == null) continue;
                related.Add(c.Other.Id);
                if (!c.Inline && c.Other.D != null && c.Other.D.Fam.IsDuct && D.Fam.IsDuct)
                {
                    var runDir = (c.Other.Pts[c.Seg + 1] - c.Other.Pts[c.Seg]).GetNormal();
                    double rawAbs = Math.Abs(Signed(runDir, p.PortOut(port)));
                    if (rawAbs < 10.0 || rawAbs > 170.0) continue;
                    double ang = BranchAngle(ref runDir, p.PortOut(port));
                    double trimDu = FittingGeo.TeeSizing(c.Other.D, D, ang).CEBranch * S;
                    if (port == 0 && drawPts.Count >= 2)
                    {
                        double segLen = drawPts[0].GetDistanceTo(drawPts[1]);
                        if (segLen > tol)
                            drawPts[0] = drawPts[0] + (drawPts[1] - drawPts[0]).GetNormal() * Math.Min(trimDu, Math.Max(0, segLen - tol));
                    }
                    else if (port == 1 && drawPts.Count >= 2)
                    {
                        int last = drawPts.Count - 1;
                        double segLen = drawPts[last - 1].GetDistanceTo(drawPts[last]);
                        if (segLen > tol)
                            drawPts[last] = drawPts[last] + (drawPts[last - 1] - drawPts[last]).GetNormal() * Math.Min(trimDu, Math.Max(0, segLen - tol));
                    }
                }
            }

            double hw = D.W * 0.5 * S;
            double pitch = Math.Max(15.0, D.W * 0.18) * S;
            double amp = Math.Max(4.0, D.W * 0.08) * S;
            var left = new Polyline { Elevation = p.Elev };
            var right = new Polyline { Elevation = p.Elev };
            var clPts = new List<(Point2d, double)>();
            int li = 0, ri = 0;

            for (int k = 0; k < drawPts.Count - 1; k++)
            {
                var a = drawPts[k]; var bPt = drawPts[k + 1];
                double len = a.GetDistanceTo(bPt);
                if (len < 1e-6) continue;
                var dir = (bPt - a).GetNormal();
                var nrm = dir.GetPerpendicularVector();
                int steps = Math.Max(4, (int)Math.Ceiling(len / pitch));
                for (int i = 0; i <= steps; i++)
                {
                    if (k > 0 && i == 0) continue;
                    double t = (double)i / steps;
                    var pt = a + dir * (len * t);
                    double wave = (i % 2 == 0) ? amp : -amp;
                    left.AddVertexAt(li++, pt + nrm * (hw + wave), 0, 0, 0);
                    right.AddVertexAt(ri++, pt - nrm * (hw + wave), 0, 0, 0);
                    if (i == 0 || i == steps) clPts.Add((pt, 0));
                }
            }
            if (li >= 2) put(left, "FLEX", null); else left.Dispose();
            if (ri >= 2) put(right, "FLEX", null); else right.Dispose();
            centerLine(clPts.ToArray());
        }

        static void EmitTag(Batch b, PathInfo p, SystemDef sys, ref ObjectId tagId, List<ObjectId> mine, DbCache cache, BlockTableRecord space, string hs, Action dropTag,
            Point2d la, Point2d lb, Vector2d ldir, double llen, double S, Action<Entity, string, string> put)
        {
            if (!p.Data.Tag || llen <= 0) { dropTag(); return; }
            double hMm = UnitScale.TagModelHeightMm(Settings.Current.TagPaperHeightMm, b.PlotScale, Settings.Current.TagHeight);
            double h = hMm * S;
            double ins = Settings.Current.ShowInsulation ? p.Data.InsulationMm * S : 0;
            double rot = Ang(ldir);
            var dir = ldir;
            if (rot > Math.PI / 2 + 1e-6 || rot <= -Math.PI / 2 + 1e-6) { rot += Math.PI; dir = -dir; }
            var side = dir.GetPerpendicularVector();
            var anchor = new Point2d((la.X + lb.X) / 2, (la.Y + lb.Y) / 2) + side * (p.D.W * 0.5 * S + ins);
            var mid = anchor + side * (h * 0.85);
            string contents = TagText(p);
            bool wantMLeader = p.Data.UseMLeader || Settings.Current.UseMLeader;

            if (!tagId.IsNull && !tagId.IsErased)
            {
                bool isMl = tagId.ObjectClass.DxfName == "MULTILEADER";
                if (isMl == wantMLeader)
                {
                    if (!isMl)
                    {
                        var mt = (MText)b.Tr.GetObject(tagId, OpenMode.ForWrite);
                        mt.Contents = contents;
                        mt.TextHeight = h;
                        mt.Layer = Systems.TagLayer(sys);
                        var loc = new Point2d(mt.Location.X, mt.Location.Y);
                        if (p.Project(loc, out _, out _, out _) > p.D.W * 0.5 * S + h * 15)
                        {
                            mt.Location = new Point3d(mid.X, mid.Y, p.Elev);
                            mt.Rotation = rot;
                        }
                    }
                    else
                    {
                        var ml = (MLeader)b.Tr.GetObject(tagId, OpenMode.ForWrite);
                        ml.Layer = Systems.TagLayer(sys);
                        var mt = ml.MText;
                        if (mt != null) { mt.Contents = contents; mt.TextHeight = h; ml.MText = mt; }
                    }
                    TagOf[p.Id] = tagId;
                    mine.Add(tagId);
                    cache.AddGen(hs, tagId);
                    return;
                }
                dropTag();
            }

            if (wantMLeader)
            {
                var ml = new MLeader();
                ml.SetDatabaseDefaults(b.Db);
                ml.ContentType = ContentType.MTextContent;
                var mt = new MText
                {
                    Contents = contents,
                    TextHeight = h,
                    TextStyleId = b.Db.Textstyle,
                    Attachment = AttachmentPoint.BottomLeft,
                };
                ml.MText = mt;
                ml.ArrowSize = h * 0.85;
                int li = ml.AddLeader();
                int lli = ml.AddLeaderLine(li);
                var tip = new Point3d(anchor.X, anchor.Y, p.Elev);
                var land = new Point3d(mid.X + dir.X * h * 1.4, mid.Y + dir.Y * h * 1.4 + side.Y * h * 0.6, p.Elev);
                ml.AddFirstVertex(lli, tip);
                ml.AddLastVertex(lli, land);
                put(ml, "TAG", Systems.TagLayer(sys));
                TagOf[p.Id] = ml.ObjectId;
            }
            else
            {
                var mt = new MText
                {
                    Contents = contents,
                    TextHeight = h,
                    Location = new Point3d(mid.X, mid.Y, p.Elev),
                    Rotation = rot,
                    Attachment = AttachmentPoint.MiddleCenter,
                    TextStyleId = b.Db.Textstyle,
                };
                put(mt, "TAG", Systems.TagLayer(sys));
                TagOf[p.Id] = mt.ObjectId;
            }
        }

        public static string TagText(PathInfo p)
        {
            var d = p.D;
            string size = d.Fam.IsRect ? d.Label : d.Fam.TagPrefix + d.Label;
            string joint = d.Joint == "GRV" ? " GRV" : d.Joint == "THR" ? " THR" : d.Joint == "BUTT" ? " BUTT" : "";
            string s = $"{size}{joint} {p.Data.System}";
            if (Settings.Current.TagShowInsulation && p.Data.InsulationMm > 0) s += $" INS{p.Data.InsulationMm:0}";
            if (Settings.Current.TagShowSlope && Math.Abs(p.Data.Slope) > 1e-6) s += $" S={p.Data.Slope:0.##}%";
            if (Settings.Current.TagShowElevation && p.Data.Elevation.HasValue)
            {
                string r = LevelModel.NormalizeRef(p.Data.ElevRef, d.Fam.IsDuct);
                s += $" {r} {LevelModel.FormatElev(p.Data.Elevation.Value, r)}";
            }
            if (!string.IsNullOrWhiteSpace(p.Data.Suffix)) s += " " + p.Data.Suffix.Trim();
            return s;
        }
    }
}
