using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Xml.Linq;
using Xunit;

namespace OFluid.Tests
{
    public class OFluidTests
    {
        public OFluidTests()
        {
            LayerConfig.Reset();
            DuctGaugeCatalog.Reset();
            Catalog.Load(Path.Combine(AppContext.BaseDirectory, "Catalogs"));
        }

        [Fact]
        public void Catalogs_Load_AllSevenFamilies_WithoutErrors()
        {
            var ids = Catalog.Families.Select(f => f.Id).OrderBy(x => x).ToList();
            Assert.Contains("PPR", ids);
            Assert.Contains("PVCU", ids);
            Assert.Contains("STEEL", ids);
            Assert.Contains("DUCTR", ids);
            Assert.Contains("DUCTO", ids);
            Assert.Contains("COPPER", ids);
            Assert.Contains("HDPE", ids);
            Assert.Equal(7, Catalog.Families.Count);
            Assert.DoesNotContain("skipped", Catalog.LoadReport, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("error", Catalog.LoadReport, StringComparison.OrdinalIgnoreCase);
        }

        [Fact]
        public void Catalogs_IncludeNewSizes_AndButtFusion()
        {
            var ppr125 = Catalog.Resolve(Catalog.Get("PPR"), "125");
            Assert.NotNull(ppr125);
            Assert.Equal(125, ppr125.W, 1);

            var ppr160 = Catalog.Resolve(Catalog.Get("PPR"), "160");
            Assert.True(ppr160.Butt);
            Assert.Equal(0, ppr160.Socket);
            Assert.Equal(160, ppr160.BodyW);

            Assert.NotNull(Catalog.Resolve(Catalog.Get("PVCU"), "40"));
            Assert.NotNull(Catalog.Resolve(Catalog.Get("PVCU"), "200"));
            Assert.True(Catalog.Resolve(Catalog.Get("PVCU"), "25").Custom);
            Assert.False(Catalog.Get("PVCU").EccentricReducer);

            Assert.NotNull(Catalog.Resolve(Catalog.Get("COPPER"), "12.7"));
            Assert.NotNull(Catalog.Resolve(Catalog.Get("HDPE"), "160"));
        }

        [Fact]
        public void DuctRect_ElbowRadius_HonorsFactor()
        {
            var fam = Catalog.Get("DUCTR");
            var d = Catalog.Resolve(fam, "1500x600");
            Assert.NotNull(d);
            // SMACNA R/W = 1.0 -> R = 1500 mm (previously wrongly clamped to 870 mm!)
            Assert.Equal(1500, d.R, 1);
            Assert.Equal(1550, d.E90, 1);
        }

        [Fact]
        public void ValveCatalog_LoadsAllValvesIncludingNewOnes()
        {
            Assert.NotNull(ValveCatalog.Get("BALL"));
            Assert.NotNull(ValveCatalog.Get("CLEANOUT"));
            Assert.NotNull(ValveCatalog.Get("PRV"));
            Assert.NotNull(ValveCatalog.Get("FSD"));
            Assert.Contains(ValveCatalog.For("COPPER"), v => v.Id == "BALL");
            Assert.Contains(ValveCatalog.For("HDPE"), v => v.Id == "BWV");
            Assert.Contains(ValveCatalog.For("DUCTR"), v => v.Id == "FSD");
        }

        [Fact]
        public void OzilSystems_Exact16ApprovedSystemsAndColours()
        {
            Assert.Equal(16, Systems.All.Count);
            Assert.Equal(new[] { "Water Supply", "Drainage", "Firefighting", "HVAC" }, Systems.Disciplines);
            Assert.Equal(0x3D6DFFu, Systems.Get("CW").RgbScreen);
            Assert.Equal(0x003FFFu, Systems.Get("CW").RgbPaper);
            Assert.Equal(0xEC1264u, Systems.Get("HW").RgbScreen);
            Assert.Equal(0xFF7F00u, Systems.Get("SAN").RgbScreen);
            Assert.Equal(0xFF0000u, Systems.Get("FP").RgbScreen);
            Assert.Equal(0x007FFFu, Systems.Get("SA").RgbScreen);
            Assert.Equal(0x00C46Au, Systems.Get("RA").RgbScreen);
            Assert.Equal(0x00897Bu, Systems.Get("RF").RgbScreen);
            Assert.Equal(0x5F7D8Fu, Systems.Get("CD").RgbScreen);

            // Legacy compatibility
            Assert.Equal("Water Supply", Systems.NormalizeDiscipline("Plumbing"));
            Assert.Equal("Firefighting", Systems.NormalizeDiscipline("Fire Fighting"));
            Assert.Equal(0xFF7F00u, Systems.Get("SOIL").RgbScreen);
            Assert.Equal(0xFF0000u, Systems.Get("SPR").RgbScreen);
        }

        [Fact]
        public void UnitScale_And_PlotScaleTagHeight()
        {
            Assert.Equal(1.0, UnitScale.ScaleFromMm(DrawingUnit.Millimeters));
            Assert.Equal(0.1, UnitScale.ScaleFromMm(DrawingUnit.Centimeters));
            Assert.Equal(0.001, UnitScale.ScaleFromMm(DrawingUnit.Meters));
            Assert.Equal(1000.0, UnitScale.MmPerUnit(DrawingUnit.Meters));
            Assert.Equal(DrawingUnit.Meters, UnitScale.Parse("m"));
            Assert.Equal(DrawingUnit.Centimeters, UnitScale.Parse("Auto", DrawingUnit.Centimeters));
            Assert.Equal(220.0, UnitScale.TagModelHeightMm(2.2, 100, 0), 1);
            Assert.Equal(150.0, UnitScale.TagModelHeightMm(2.2, 100, 150), 1);
        }

        [Fact]
        public void LayerConfig_OverridesBodyLayerAndColor()
        {
            string tmp = Path.Combine(Path.GetTempPath(), "ofluid_test_layers_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(tmp);
            try
            {
                File.WriteAllText(Path.Combine(tmp, "layers.json"), @"{
                  ""pattern"": ""MEP-{DISC}-{SYS}"",
                  ""overrides"": { ""CW"": { ""layer"": ""WS-CW-MAIN"", ""color"": ""#112233"" } }
                }");
                LayerConfig.Load(tmp);
                Assert.Equal("WS-CW-MAIN", Systems.BodyLayer(Systems.Get("CW")));
                Assert.Equal("WS-CW-MAIN-INS", Systems.InsulationLayer(Systems.Get("CW")));
                Assert.Equal(0x112233u, Systems.Get("CW").GetRgb("Screen"));
                Assert.Equal("MEP-M-SA", Systems.BodyLayer(Systems.Get("SA")));
            }
            finally
            {
                LayerConfig.Reset();
                Directory.Delete(tmp, true);
            }
        }

        [Fact]
        public void ReducerCoords_Concentric_Left_Right()
        {
            var c = GeometryMath.ComputeReducerCoords(110, 50, 96, 10, 0, "C");
            Assert.Equal(25, c[4].Y, 3);
            Assert.Equal(-25, c[3].Y, 3);

            var l = GeometryMath.ComputeReducerCoords(600, 400, 380, 0, 0, "L");
            Assert.Equal(300, l[4].Y, 3);  // top flush with +300
            Assert.Equal(-100, l[3].Y, 3); // 300 - 400

            var r = GeometryMath.ComputeReducerCoords(600, 400, 380, 0, 0, "R");
            Assert.Equal(-300, r[3].Y, 3); // bottom flush with -300
            Assert.Equal(100, r[4].Y, 3);  // -300 + 400
        }

        [Fact]
        public void ReprojectDist_PreservesValveWorldPosOnStartStretch_AndMove()
        {
            var oldPts = new List<Pt2> { new(0, 0), new(2000, 0) };
            // Rigid move (+500, +300): station stays 1000
            var moved = new List<Pt2> { new(500, 300), new(2500, 300) };
            Assert.Equal(1000, GeometryMath.ReprojectDist(oldPts, moved, 1000), 1);

            // Start stretched left by 500 mm: old world x=1000 is now station 1500
            var stretched = new List<Pt2> { new(-500, 0), new(2000, 0) };
            Assert.Equal(1500, GeometryMath.ReprojectDist(oldPts, stretched, 1000), 1);
        }

        [Fact]
        public void ComputePlanOffset_And_ParallelPath()
        {
            var line = new List<Pt2> { new(0, 0), new(3000, 0) };
            var off = GeometryMath.ComputePlanOffsetPts(line, 500, 2000, 300, 45);
            Assert.True(off.Count >= 6);
            Assert.Equal(300, off[2].Y, 1);
            Assert.Equal(300, off[3].Y, 1);
            Assert.Equal(0, off.Last().Y, 1);

            var lShape = new List<Pt2> { new(0, 0), new(1000, 0), new(1000, 1000) };
            var par = GeometryMath.ComputeParallelPath(lShape, 200);
            Assert.Equal(3, par.Count);
            Assert.Equal(200, par[0].Y, 1);
            Assert.Equal(800, par[1].X, 1);
            Assert.Equal(200, par[1].Y, 1);
            Assert.Equal(800, par[2].X, 1);
        }

        [Fact]
        public void Extras_RoundTrip()
        {
            var orig = new RunExtras
            {
                Elevation = 3.15,
                ElevRef = "BOD",
                Slope = 1.5,
                InsulationMm = 25,
                Align = "L",
                MiteredElbow = true,
                FlipFlow = true,
                UseMLeader = true,
                IsFlex = false,
                Breaks = new List<(int, double, double)> { (0, 200, 450.5), (1, 100, 250) },
            };
            string encoded = GeometryMath.FormatExtras(orig);
            var parsed = GeometryMath.ParseExtras(encoded);
            Assert.Equal(3.15, parsed.Elevation.Value, 3);
            Assert.Equal("BOD", parsed.ElevRef);
            Assert.Equal(1.5, parsed.Slope, 3);
            Assert.Equal(25, parsed.InsulationMm, 1);
            Assert.Equal("L", parsed.Align);
            Assert.True(parsed.MiteredElbow);
            Assert.True(parsed.FlipFlow);
            Assert.True(parsed.UseMLeader);
            Assert.Equal(2, parsed.Breaks.Count);
            Assert.Equal(450.5, parsed.Breaks[0].b, 1);
        }

        [Fact]
        public void Boq_AggregatesArea_Roles_AndCsv()
        {
            var dRect = Catalog.Resolve(Catalog.Get("DUCTR"), "600x400");
            // 2 * (0.6 + 0.4) * 5 = 10 m2
            Assert.Equal(10.0, BoqBuilder.DuctAreaM2(dRect, 5.0), 3);
            var dRnd = Catalog.Resolve(Catalog.Get("DUCTO"), "300");
            Assert.Equal(Math.PI * 0.3 * 2.0, BoqBuilder.DuctAreaM2(dRnd, 2.0), 3);

            Assert.Equal("Elbow 90 deg", BoqBuilder.DescribeRole("ELBOW-90"));
            Assert.Equal("Elbow mitered (vanes)", BoqBuilder.DescribeRole("ELBOW-MITER"));
            Assert.Equal("Valve: GATE", BoqBuilder.DescribeRole("VALVE:GATE@500"));
            Assert.Equal("Cross 4-way", BoqBuilder.DescribeRole("CROSS"));

            var rep = new BoqReport();
            rep.Add("HVAC", "SA", "Duct", "Rectangular duct", "600x400", "m", 5);
            rep.Add("HVAC", "SA", "Duct", "Rectangular duct", "600x400", "m", 3);
            rep.Add("HVAC", "SA", "Duct", "Rectangular duct, insulated", "600x400", "m2", 16);
            string csv = rep.ToCsv();
            Assert.Contains("8.00", csv);
            Assert.Contains("\"Rectangular duct, insulated\"", csv);
        }

        [Fact]
        public void LevelModel_Conversions_And_Formatting()
        {
            // Duct 600x400: BOD +3.00 -> center 3200 mm -> TOD +3.40 -> COD +3.20
            double c = LevelModel.ToCenterMm(3.00, "BOD", 400);
            Assert.Equal(3200.0, c, 3);
            Assert.Equal(3.40, LevelModel.FromCenterMm(c, "TOD", 400), 4);
            Assert.Equal(3.20, LevelModel.FromCenterMm(c, "COD", 400), 4);

            // Pipe OD 110, wall 3.2 mm: IL +1.235 -> center 1235 + (55 - 3.2) = 1286.8 mm
            double ci = LevelModel.ToCenterMm(1.235, "IL", 110, 3.2);
            Assert.Equal(1286.8, ci, 3);
            Assert.Equal(1.235, LevelModel.FromCenterMm(ci, "IL", 110, 3.2), 4);

            // Formatting: 3 decimals for IL, 2 decimals for BOD/COP
            Assert.Equal("+1.235", LevelModel.FormatElev(1.235, "IL"));
            Assert.Equal("-0.450", LevelModel.FormatElev(-0.45, "IL"));
            Assert.Equal("+3.10", LevelModel.FormatElev(3.1, "BOD"));
            Assert.Equal("0.00", LevelModel.FormatElev(0.0, "COP"));

            // Envelope with 25 mm insulation
            var env = LevelModel.VerticalEnvelopeMm(3.00, "BOD", 400, insMm: 25);
            Assert.Equal(2975.0, env.bottomMm, 2);
            Assert.Equal(3200.0, env.centerMm, 2);
            Assert.Equal(3425.0, env.topMm, 2);
        }

        [Fact]
        public void Extras_Chunking_And_UnknownKeyPreservation()
        {
            var breaks = Enumerable.Range(0, 25)
                .Select(i => (i % 3, (double)(i * 100), (double)(i * 100 + 65.5)))
                .ToList();
            var orig = new RunExtras
            {
                SchemaVersion = 21,
                Elevation = 2.85,
                ElevRef = "BOD",
                StartRiseM = 1.25,
                EndRiseM = 0.65,
                Breaks = breaks,
                Unknown = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) { ["fut"] = "abc", ["tagx"] = "42" },
            };
            string encoded = GeometryMath.FormatExtras(orig);
            Assert.True(encoded.Length > 255);
            var chunks = GeometryMath.SplitStringChunks(encoded, 200);
            Assert.True(chunks.Count >= 2);
            Assert.All(chunks, c => Assert.True(c.Length <= 200));

            var parsed = GeometryMath.ParseExtras(GeometryMath.JoinStringChunks(chunks));
            Assert.Equal(21, parsed.SchemaVersion);
            Assert.Equal(1.25, parsed.StartRiseM, 3);
            Assert.Equal(0.65, parsed.EndRiseM, 3);
            Assert.Equal(25, parsed.Breaks.Count);
            Assert.Equal("abc", parsed.Unknown["fut"]);
            Assert.Equal("42", parsed.Unknown["tagx"]);
        }

        [Fact]
        public void SplitPolylineAt_And_ReverseBreaks()
        {
            // Multi-vertex L/U polyline: (0,0)->(1000,0)->(1000,1000)->(2000,1000)
            var u = new List<Pt2> { new(0, 0), new(1000, 0), new(1000, 1000), new(2000, 1000) };
            var (before, after) = GeometryMath.SplitPolylineAt(u, 1500);
            Assert.Equal(3, before.Count);
            Assert.Equal(1000, before[1].X, 2);
            Assert.Equal(0, before[1].Y, 2);
            Assert.Equal(1000, before[2].X, 2);
            Assert.Equal(500, before[2].Y, 2);
            Assert.Equal(3, after.Count);
            Assert.Equal(1000, after[0].X, 2);
            Assert.Equal(500, after[0].Y, 2);
            Assert.Equal(1000, after[1].X, 2);
            Assert.Equal(1000, after[1].Y, 2);
            Assert.Equal(2000, after[2].X, 2);

            // Reverse breaks: 3 segments of [1000, 1000, 1000]; seg 0 [200..400] -> seg 2 [600..800]
            var rev = GeometryMath.ReverseBreaks(new[] { (0, 200.0, 400.0), (2, 100.0, 250.0) }, new[] { 1000.0, 1000.0, 1000.0 });
            Assert.Equal(2, rev.Count);
            Assert.Contains(rev, b => b.seg == 2 && Math.Abs(b.a - 600) < 0.2 && Math.Abs(b.b - 800) < 0.2);
            Assert.Contains(rev, b => b.seg == 0 && Math.Abs(b.a - 750) < 0.2 && Math.Abs(b.b - 900) < 0.2);
            Assert.Equal("F", GeometryMath.ToggleFlag("", 'F'));
            Assert.Equal("FM", GeometryMath.ToggleFlag("F", 'M'));
            Assert.Equal("M", GeometryMath.ToggleFlag("FM", 'F'));
        }

        [Fact]
        public void RunGraph_FlushReducerSign_InOwnOutgoingFrame()
        {
            // Case 1: big duct on left (0..1000, Y=0), small duct starts flush at X=1000 (1000..2500, Y=+100) -> outDir=(+1,0), perp=(0,+1), lat=+100 ("L")
            var big1 = new GraphRun { Id = "A", HandleVal = 1, FamilyId = "DUCTR", IsDuct = true, IsRect = true, WidthMm = 600, HeightMm = 400, System = "SA", PtsMm = new() { new(0, 0), new(1000, 0) } };
            var sm1 = new GraphRun { Id = "B", HandleVal = 2, FamilyId = "DUCTR", IsDuct = true, IsRect = true, WidthMm = 400, HeightMm = 400, System = "SA", PtsMm = new() { new(1000, 100), new(2500, 100) } };
            var g1 = RunGraph.Build(new[] { big1, sm1 });
            var c1 = g1.GetConn("B", 0);
            Assert.NotNull(c1);
            Assert.Equal(ConnKind.FlushInline, c1.Kind);
            Assert.True(c1.LatOffsetInSelfOutFrameMm > 0, "Expected positive (+L) offset in small run's own outgoing frame");

            // Case 2: big duct on right (1380..2500, Y=0), small duct ends flush at X=1380 (0..1380, Y=+100) -> outDir=(-1,0), perp=(0,-1), lat=-100 ("R")
            var big2 = new GraphRun { Id = "C", HandleVal = 3, FamilyId = "DUCTR", IsDuct = true, IsRect = true, WidthMm = 600, HeightMm = 400, System = "SA", PtsMm = new() { new(1380, 0), new(2500, 0) } };
            var sm2 = new GraphRun { Id = "D", HandleVal = 4, FamilyId = "DUCTR", IsDuct = true, IsRect = true, WidthMm = 400, HeightMm = 400, System = "SA", PtsMm = new() { new(0, 100), new(1380, 100) } };
            var g2 = RunGraph.Build(new[] { big2, sm2 });
            var c2 = g2.GetConn("D", 1);
            Assert.NotNull(c2);
            Assert.Equal(ConnKind.FlushInline, c2.Kind);
            Assert.True(c2.LatOffsetInSelfOutFrameMm < 0, "Expected negative (-R) offset in reversed small run's own outgoing frame");
        }

        [Fact]
        public void RunGraph_CrossFamilyDuctTakeoff_And_FlexNeighbor()
        {
            var main = new GraphRun { Id = "M", HandleVal = 1, FamilyId = "DUCTR", IsDuct = true, IsRect = true, WidthMm = 600, HeightMm = 400, System = "SA", PtsMm = new() { new(0, 0), new(4000, 0) } };
            var rnd = new GraphRun { Id = "R", HandleVal = 2, FamilyId = "DUCTO", IsDuct = true, WidthMm = 200, HeightMm = 200, System = "SA", PtsMm = new() { new(1500, 0), new(1500, 1500) } };
            var flx = new GraphRun { Id = "F", HandleVal = 3, FamilyId = "DUCTO", IsDuct = true, IsFlex = true, WidthMm = 200, HeightMm = 200, System = "SA", PtsMm = new() { new(3000, 0), new(3000, -1200) } };
            var g = RunGraph.Build(new[] { main, rnd, flx });

            Assert.Equal(ConnKind.BodyBranch, g.GetConn("R", 0)?.Kind);
            Assert.Equal("M", g.GetConn("R", 0)?.Other.Id);
            Assert.Equal(ConnKind.BodyBranch, g.GetConn("F", 0)?.Kind);
            Assert.Equal("M", g.GetConn("F", 0)?.Other.Id);
            Assert.Contains("F", g.GetNeighbors("M"));
            Assert.Contains("R", g.GetNeighbors("M"));
            Assert.Contains("M", g.GetNeighbors("F"));
        }

        [Fact]
        public void RunGraph_SystemAndElevationIsolation_And_Conflicts()
        {
            var chws = new GraphRun { Id = "S1", HandleVal = 1, FamilyId = "STEEL", WidthMm = 60, HeightMm = 60, System = "CHWS", CenterElevMm = 3000, PtsMm = new() { new(0, 0), new(3000, 0) } };
            var chwr = new GraphRun { Id = "R1", HandleVal = 2, FamilyId = "STEEL", WidthMm = 60, HeightMm = 60, System = "CHWR", CenterElevMm = 3000, PtsMm = new() { new(1500, 0), new(1500, 1500) } };
            var chwsHigh = new GraphRun { Id = "S2", HandleVal = 3, FamilyId = "STEEL", WidthMm = 60, HeightMm = 60, System = "CHWS", CenterElevMm = 3500, PtsMm = new() { new(2500, 0), new(2500, 1500) } };
            var chwsRiser = new GraphRun { Id = "S3", HandleVal = 4, FamilyId = "STEEL", WidthMm = 60, HeightMm = 60, System = "CHWS", CenterElevMm = 3500, StartEvt = VEvt.Down, PtsMm = new() { new(500, 0), new(500, -1000) } };
            var g = RunGraph.Build(new[] { chws, chwr, chwsHigh, chwsRiser });

            Assert.Null(g.GetConn("R1", 0));
            Assert.Null(g.GetConn("S2", 0));
            Assert.NotNull(g.GetConn("S3", 0)); // riser allows elevation jump
            Assert.Contains(g.Conflicts, c => c.RunId == "R1" || c.OtherRunId == "R1");
            Assert.Contains(g.Conflicts, c => c.RunId == "S2" || c.OtherRunId == "S2");
            Assert.DoesNotContain(g.Conflicts, c => c.RunId == "S3" || c.OtherRunId == "S3");
        }

        [Fact]
        public void RunGraph_MultiEndNode_3Ends_And_4WayCross()
        {
            // 3-end node at (1000,0): two collinear mains + one perpendicular branch
            var m1 = new GraphRun { Id = "M1", HandleVal = 1, FamilyId = "PPR", WidthMm = 63, HeightMm = 63, System = "CW", PtsMm = new() { new(0, 0), new(1000, 0) } };
            var m2 = new GraphRun { Id = "M2", HandleVal = 2, FamilyId = "PPR", WidthMm = 63, HeightMm = 63, System = "CW", PtsMm = new() { new(1000, 0), new(2000, 0) } };
            var b1 = new GraphRun { Id = "B1", HandleVal = 3, FamilyId = "PPR", WidthMm = 32, HeightMm = 32, System = "CW", PtsMm = new() { new(1000, 0), new(1000, 1000) } };
            var g3 = RunGraph.Build(new[] { m1, m2, b1 });
            Assert.Equal(ConnKind.Inline, g3.GetConn("M1", 1)?.Kind);
            Assert.Equal("M2", g3.GetConn("M1", 1)?.Other.Id);
            Assert.Equal(ConnKind.BodyBranch, g3.GetConn("B1", 0)?.Kind);

            // 4-way cross: straight main + two opposite branches landing at (1500, 0)
            var main = new GraphRun { Id = "H", HandleVal = 10, FamilyId = "PPR", WidthMm = 63, HeightMm = 63, System = "CW", PtsMm = new() { new(0, 0), new(3000, 0) } };
            var up = new GraphRun { Id = "U", HandleVal = 11, FamilyId = "PPR", WidthMm = 50, HeightMm = 50, System = "CW", PtsMm = new() { new(1500, 0), new(1500, 1000) } };
            var dn = new GraphRun { Id = "D", HandleVal = 12, FamilyId = "PPR", WidthMm = 50, HeightMm = 50, System = "CW", PtsMm = new() { new(1500, 0), new(1500, -1000) } };
            var gx = RunGraph.Build(new[] { main, up, dn });
            Assert.Equal(ConnKind.BodyBranch, gx.GetConn("U", 0)?.Kind);
            Assert.Equal("H", gx.GetConn("U", 0)?.Other.Id);
            Assert.Equal(ConnKind.BodyBranch, gx.GetConn("D", 0)?.Kind);
            Assert.Equal("H", gx.GetConn("D", 0)?.Other.Id);
        }

        [Fact]
        public void RunGraph_FindIssues_NearMiss_Overlap_And_OpenEnds()
        {
            var r1 = new GraphRun { Id = "R1", HandleVal = 1, FamilyId = "DUCTR", IsDuct = true, IsRect = true, WidthMm = 400, HeightMm = 300, System = "SA", PtsMm = new() { new(0, 0), new(2000, 0) } };
            var r2 = new GraphRun { Id = "R2", HandleVal = 2, FamilyId = "DUCTR", IsDuct = true, IsRect = true, WidthMm = 400, HeightMm = 300, System = "SA", PtsMm = new() { new(2015, 0), new(3500, 0) } };
            var ov = new GraphRun { Id = "OV", HandleVal = 3, FamilyId = "DUCTR", IsDuct = true, IsRect = true, WidthMm = 400, HeightMm = 300, System = "SA", PtsMm = new() { new(500, 10), new(1200, 10) } };
            var g = RunGraph.Build(new[] { r1, r2, ov });
            var issues = g.FindIssues(nearMissMaxMm: 50.0);

            Assert.Contains(issues, i => i.Code == "NEAR-MISS" && i.RunId == "R1");
            Assert.Contains(issues, i => i.Code == "OVERLAP");
            Assert.Contains(issues, i => i.Code == "OPEN" && i.Severity == CheckSeverity.Info);
            Assert.DoesNotContain(issues, i => i.Code == "OPEN" && i.Severity != CheckSeverity.Info);
        }

        [Fact]
        public void ComputeJoinTarget_Elbow_Bridge_And_FlushDuct()
        {
            // Angled elbow
            var a = new List<Pt2> { new(0, 0), new(1000, 0) };
            var b = new List<Pt2> { new(1500, 500), new(1500, 2000) };
            var jElb = GeometryMath.ComputeJoinTarget(a, 1, b, 0);
            Assert.True(jElb.Ok);
            Assert.Equal("Elbow", jElb.Mode);
            Assert.Equal(1500, jElb.TargetA.X, 2);
            Assert.Equal(0, jElb.TargetA.Y, 2);

            // Collinear bridge
            var c = new List<Pt2> { new(1400, 0), new(3000, 0) };
            var jBr = GeometryMath.ComputeJoinTarget(a, 1, c, 0);
            Assert.True(jBr.Ok);
            Assert.Equal("Bridge", jBr.Mode);
            Assert.Equal(1200, jBr.TargetA.X, 2);
            Assert.Equal(1200, jBr.TargetB.X, 2);

            // Flush duct bridge (100 mm lateral offset)
            var d = new List<Pt2> { new(1400, 100), new(3000, 100) };
            var jFlush = GeometryMath.ComputeJoinTarget(a, 1, d, 0, tolMm: 1.0, flushLatMm: 100.0);
            Assert.True(jFlush.Ok);
            Assert.Equal("Bridge", jFlush.Mode);
            Assert.Equal(0, jFlush.TargetA.Y, 2);
            Assert.Equal(100, jFlush.TargetB.Y, 2);

            // Parallel offset refusal
            var e = new List<Pt2> { new(1400, 500), new(3000, 500) };
            var jBad = GeometryMath.ComputeJoinTarget(a, 1, e, 0);
            Assert.False(jBad.Ok);
        }

        [Fact]
        public void DuctGaugeCatalog_And_Boq_RoleSizes_And_XlsxWriter()
        {
            DuctGaugeCatalog.Reset();
            var d600 = Catalog.Resolve(Catalog.Get("DUCTR"), "600x400");
            var (ga, thk, kgM2) = DuctGaugeCatalog.Lookup(d600);
            Assert.Equal(24, ga);
            Assert.Equal(0.70, thk, 2);
            Assert.Equal(5.495, kgM2, 3);

            Assert.Equal("600x400->400x400", BoqBuilder.ExtractRoleSize("REDUCER:600x400->400x400", "400x400"));
            Assert.Equal("600x400->Ø200", BoqBuilder.ExtractRoleSize("TAKEOFF:600x400->Ø200", "600x400"));
            Assert.Equal("63->32", BoqBuilder.ExtractRoleSize("TEE:63->32", "63"));
            Assert.Equal("63->50/50", BoqBuilder.ExtractRoleSize("CROSS:63->50/50", "63"));
            Assert.Equal("110", BoqBuilder.ExtractRoleSize("VALVE:GATE@500", "110"));
            Assert.Equal("Shoe / conical take-off", BoqBuilder.DescribeRole("TAKEOFF:600x400->Ø200"));
            Assert.Equal("Reducer / transition", BoqBuilder.DescribeRole("REDUCER:600x400->400x400"));

            var rep = new BoqReport();
            rep.Add("HVAC", "SA", "Duct", "Rectangular duct", "600x400", "m", 5.0);
            rep.Add("HVAC", "SA", "Duct", "Rectangular duct sheet area (24 ga)", "600x400", "m2", 10.0);
            rep.Add("HVAC", "SA", "Fitting", "Shoe / conical take-off", "600x400->Ø200", "nos", 2);
            rep.AddDuctGauge("SA", ga, thk, kgM2, 10.0, 1.0);

            using var ms = new MemoryStream();
            XlsxWriter.WriteToStream(ms, rep.ToXlsxSheets());
            ms.Position = 0;
            using var zip = new ZipArchive(ms, ZipArchiveMode.Read);
            var wbXml = XDocument.Load(zip.GetEntry("xl/workbook.xml").Open());
            var sheetNames = wbXml.Descendants().Where(x => x.Name.LocalName == "sheet").Select(x => (string)x.Attribute("name")).ToList();
            Assert.Equal(6, sheetNames.Count);
            Assert.Contains("Summary", sheetNames);
            Assert.Contains("Duct by Gauge", sheetNames);
            Assert.Contains("Fittings & Valves", sheetNames);
            for (int i = 1; i <= 6; i++)
            {
                var sx = XDocument.Load(zip.GetEntry($"xl/worksheets/sheet{i}.xml").Open());
                string allText = string.Join(" ", sx.Descendants().Where(x => x.Name.LocalName == "t").Select(x => x.Value));
                Assert.Contains("Measurement rule:", allText);
            }
            var fitDoc = XDocument.Load(zip.GetEntry("xl/worksheets/sheet5.xml").Open());
            string fitText = string.Join(" ", fitDoc.Descendants().Where(x => x.Name.LocalName == "t").Select(x => x.Value));
            Assert.Contains("600x400->Ø200", fitText);
        }

        [Fact]
        public void RunGraph_BodAlignedDifferentHeights_Compatible()
        {
            // 600x400 main (BOD +3.00 -> center 3200) + 300x200 branch (BOD +3.00 -> center 3100) + 300x200 inline reducer
            double cMain = LevelModel.ToCenterMm(3.00, "BOD", 400);
            double cBr = LevelModel.ToCenterMm(3.00, "BOD", 200);
            var main = new GraphRun { Id = "M", HandleVal = 1, FamilyId = "DUCTR", IsDuct = true, IsRect = true, WidthMm = 600, HeightMm = 400, System = "SA", CenterElevMm = cMain, PtsMm = new() { new(0, 0), new(4000, 0) } };
            var br = new GraphRun { Id = "B", HandleVal = 2, FamilyId = "DUCTR", IsDuct = true, IsRect = true, WidthMm = 300, HeightMm = 200, System = "SA", CenterElevMm = cBr, PtsMm = new() { new(2000, 0), new(2000, 1500) } };
            var red = new GraphRun { Id = "R", HandleVal = 3, FamilyId = "DUCTR", IsDuct = true, IsRect = true, WidthMm = 300, HeightMm = 200, System = "SA", CenterElevMm = cBr, PtsMm = new() { new(4000, 0), new(5500, 0) } };
            var g = RunGraph.Build(new[] { main, br, red });

            Assert.Equal(ConnKind.BodyBranch, g.GetConn("B", 0)?.Kind);
            Assert.Equal(ConnKind.Inline, g.GetConn("R", 0)?.Kind);
            Assert.Empty(g.Conflicts);
        }

        [Fact]
        public void FlushReducer_NarrowerLargerAreaDuct_SignAndCenter()
        {
            // 500x400 (area 200000, narrower) -> 700x250 (area 175000, wider): big.W < small.W
            var big = new Dims { W = 500, H = 400 };
            var small = new Dims { W = 700, H = 250 };
            double latInOut = 100.0; // small center shifted +100 mm in small outgoing frame
            string rAlign = (latInOut > 0) == (big.W >= small.W) ? "L" : "R";
            Assert.Equal("R", rAlign);
            var coords = GeometryMath.ComputeReducerCoords(big.W, small.W, 380, 0, 0, rAlign);
            double smallCenterY = (coords[3].Y + coords[4].Y) * 0.5;
            Assert.Equal(100.0, smallCenterY, 3);
            Assert.Equal(-250.0, coords[3].Y, 3); // bottom flush at -250
            Assert.Equal(450.0, coords[4].Y, 3);  // top at +450

            // Opposite side (-100) -> "L" (top flush at +250, center -100)
            string rAlignL = (-100.0 > 0) == (big.W >= small.W) ? "L" : "R";
            Assert.Equal("L", rAlignL);
            var coordsL = GeometryMath.ComputeReducerCoords(big.W, small.W, 380, 0, 0, rAlignL);
            Assert.Equal(-100.0, (coordsL[3].Y + coordsL[4].Y) * 0.5, 3);
            Assert.Equal(250.0, coordsL[4].Y, 3);
        }

        [Fact]
        public void ComputeJoinTarget_RefusesSameDirectionParallelEnds()
        {
            // Both end ports point +X (far end of B picked against far end of A)
            var a = new List<Pt2> { new(0, 0), new(1000, 0) };
            var b = new List<Pt2> { new(1400, 0), new(3000, 0) };
            var res = GeometryMath.ComputeJoinTarget(a, 1, b, 1);
            Assert.False(res.Ok);
            Assert.Contains("same direction", res.Error, StringComparison.OrdinalIgnoreCase);
        }

        [Fact]
        public void Boq_AddDuctGauge_SeparatesSameGaugeDifferentThickness()
        {
            var rep = new BoqReport();
            rep.AddDuctGauge("SA", 24, 0.70, 5.495, 10.0, 1.0);
            rep.AddDuctGauge("SA", 24, 0.75, 5.8875, 8.0, 1.0);
            Assert.Equal(2, rep.DuctGauges.Count);
            Assert.Equal(54.95, rep.DuctGauges[0].WeightKg, 2);
            Assert.Equal(47.10, rep.DuctGauges[1].WeightKg, 2);
        }

        [Fact]
        public void ShiftEndSegment_And_SnapEndToShiftedPath()
        {
            // 3-vertex L-duct: port 0 at (0,0) -> corner (2000,0) -> far end (2000,2000)
            var lPts = new List<Pt2> { new(0, 0), new(2000, 0), new(2000, 2000) };
            var shifted = GeometryMath.ShiftEndSegment(lPts, port: 0, perpDir: new Pt2(0, 1), delta: 100.0);
            Assert.Equal(3, shifted.Count);
            Assert.Equal(100.0, shifted[0].Y, 3);
            Assert.Equal(100.0, shifted[1].Y, 3);
            Assert.Equal(2000.0, shifted[1].X, 3);
            // Far end stays completely anchored!
            Assert.Equal(2000.0, shifted[2].X, 3);
            Assert.Equal(2000.0, shifted[2].Y, 3);

            // SnapEndToShiftedPath keeps 90 deg corner without skew
            var raw = new List<Pt2> { new(0, 0), new(2000, 0) };
            var sh = new List<Pt2> { new(0, -300), new(2000, -300) };
            var snapped = GeometryMath.SnapEndToShiftedPath(sh, raw, new Pt2(2000, 1500));
            Assert.Equal(3, snapped.Count);
            Assert.Equal(2000.0, snapped[1].X, 3);
            Assert.Equal(-300.0, snapped[1].Y, 3);
            Assert.Equal(2000.0, snapped[2].X, 3);
            Assert.Equal(1500.0, snapped[2].Y, 3);
            var v1 = snapped[1] - snapped[0];
            var v2 = snapped[2] - snapped[1];
            Assert.Equal(0.0, v1.Dot(v2), 3);
        }
    }
}
