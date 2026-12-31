using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Xunit;

namespace OFluid.Tests
{
    public class OFluidTests
    {
        public OFluidTests()
        {
            LayerConfig.Reset();
            Catalog.Load();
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
    }
}
