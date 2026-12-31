using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using OFluid.Json;

namespace OFluid
{
    public class SystemDef
    {
        public string Code { get; set; }
        public string Name { get; set; }
        public string Discipline { get; set; }
        /// <summary>Fallback ACI colour index (used only if needed).</summary>
        public short Color { get; set; }
        /// <summary>Ozil agreed dark-screen RGB colour (0xRRGGBB).</summary>
        public uint RgbScreen { get; set; }
        /// <summary>Ozil agreed white-paper RGB colour (0xRRGGBB).</summary>
        public uint RgbPaper { get; set; }
        public string DefaultFamily { get; set; }

        public uint GetRgb(string tone) =>
            LayerConfig.ResolveColorOverride(Code)
            ?? (string.Equals(tone, "Paper", StringComparison.OrdinalIgnoreCase) ? RgbPaper : RgbScreen);

        public override string ToString() => $"{Code} - {Name}";
    }

    /// <summary>
    /// Ozil agreed technical systems (16 systems across 4 disciplines).
    /// Source: TECHNICAL-COLOURS.md (approved Dec 12, 2026). Solid lines only; never used in brand chrome.
    /// </summary>
    public static class Systems
    {
        public static readonly string[] Disciplines = { "Water Supply", "Drainage", "Firefighting", "HVAC" };

        public static readonly List<SystemDef> All = new()
        {
            // Water Supply
            new() { Discipline = "Water Supply", Code = "CW",   Name = "Domestic cold water",  Color = 5,   RgbPaper = 0x003FFF, RgbScreen = 0x3D6DFF, DefaultFamily = "PPR" },
            new() { Discipline = "Water Supply", Code = "HW",   Name = "Domestic hot water",   Color = 230, RgbPaper = 0xE0115F, RgbScreen = 0xEC1264, DefaultFamily = "PPR" },
            new() { Discipline = "Water Supply", Code = "HWR",  Name = "Hot water return",     Color = 221, RgbPaper = 0xF06292, RgbScreen = 0xF06292, DefaultFamily = "PPR" },
            // Drainage
            new() { Discipline = "Drainage",     Code = "SAN",  Name = "Soil / waste",         Color = 30,  RgbPaper = 0xE87400, RgbScreen = 0xFF7F00, DefaultFamily = "PVCU" },
            new() { Discipline = "Drainage",     Code = "V",    Name = "Vent",                 Color = 40,  RgbPaper = 0xBD8D00, RgbScreen = 0xFFBF00, DefaultFamily = "PVCU" },
            new() { Discipline = "Drainage",     Code = "SD",   Name = "Storm drain",          Color = 34,  RgbPaper = 0x8B5A2B, RgbScreen = 0xA66C33, DefaultFamily = "PVCU" },
            // Firefighting
            new() { Discipline = "Firefighting", Code = "FP",   Name = "Fire water / sprinkler", Color = 1, RgbPaper = 0xFF0000, RgbScreen = 0xFF0000, DefaultFamily = "STEEL" },
            // HVAC
            new() { Discipline = "HVAC",         Code = "SA",   Name = "Supply air",           Color = 150, RgbPaper = 0x007FFF, RgbScreen = 0x007FFF, DefaultFamily = "DUCTR" },
            new() { Discipline = "HVAC",         Code = "RA",   Name = "Return air",           Color = 110, RgbPaper = 0x00AA5C, RgbScreen = 0x00C46A, DefaultFamily = "DUCTR" },
            new() { Discipline = "HVAC",         Code = "FA",   Name = "Fresh / outside air",  Color = 140, RgbPaper = 0x00A0D6, RgbScreen = 0x00BFFF, DefaultFamily = "DUCTR" },
            new() { Discipline = "HVAC",         Code = "EA",   Name = "Exhaust air",          Color = 54,  RgbPaper = 0x7A7A00, RgbScreen = 0x7D7D00, DefaultFamily = "DUCTR" },
            new() { Discipline = "HVAC",         Code = "SEX",  Name = "Smoke exhaust",        Color = 82,  RgbPaper = 0x54A800, RgbScreen = 0x7FFF00, DefaultFamily = "DUCTR" },
            new() { Discipline = "HVAC",         Code = "CHWS", Name = "Chilled water supply", Color = 200, RgbPaper = 0xD75DFF, RgbScreen = 0xEAAAFF, DefaultFamily = "STEEL" },
            new() { Discipline = "HVAC",         Code = "CHWR", Name = "Chilled water return", Color = 190, RgbPaper = 0xBF00FF, RgbScreen = 0xC20AFF, DefaultFamily = "STEEL" },
            new() { Discipline = "HVAC",         Code = "RF",   Name = "Refrigerant (AC)",     Color = 134, RgbPaper = 0x00897B, RgbScreen = 0x00897B, DefaultFamily = "COPPER" },
            new() { Discipline = "HVAC",         Code = "CD",   Name = "Condensate drain (AC)", Color = 9,  RgbPaper = 0x5D7A8C, RgbScreen = 0x5F7D8F, DefaultFamily = "PVCU" },
        };

        // Backwards compatibility for v1 drawings whose XData uses legacy system codes.
        static readonly Dictionary<string, SystemDef> Legacy = new(StringComparer.OrdinalIgnoreCase)
        {
            ["IRR"]  = new() { Discipline = "Water Supply", Code = "IRR",  Name = "Irrigation",            Color = 5,   RgbPaper = 0x003FFF, RgbScreen = 0x3D6DFF, DefaultFamily = "PPR" },
            ["SOIL"] = new() { Discipline = "Drainage",     Code = "SOIL", Name = "Soil",                  Color = 30,  RgbPaper = 0xE87400, RgbScreen = 0xFF7F00, DefaultFamily = "PVCU" },
            ["WST"]  = new() { Discipline = "Drainage",     Code = "WST",  Name = "Waste",                 Color = 30,  RgbPaper = 0xE87400, RgbScreen = 0xFF7F00, DefaultFamily = "PVCU" },
            ["VENT"] = new() { Discipline = "Drainage",     Code = "VENT", Name = "Vent",                  Color = 40,  RgbPaper = 0xBD8D00, RgbScreen = 0xFFBF00, DefaultFamily = "PVCU" },
            ["RAIN"] = new() { Discipline = "Drainage",     Code = "RAIN", Name = "Rain water",            Color = 34,  RgbPaper = 0x8B5A2B, RgbScreen = 0xA66C33, DefaultFamily = "PVCU" },
            ["FH"]   = new() { Discipline = "Firefighting", Code = "FH",   Name = "Fire hose / standpipe", Color = 1,   RgbPaper = 0xFF0000, RgbScreen = 0xFF0000, DefaultFamily = "STEEL" },
            ["SPR"]  = new() { Discipline = "Firefighting", Code = "SPR",  Name = "Sprinkler",             Color = 1,   RgbPaper = 0xFF0000, RgbScreen = 0xFF0000, DefaultFamily = "STEEL" },
            ["FM"]   = new() { Discipline = "Firefighting", Code = "FM",   Name = "Fire main",             Color = 1,   RgbPaper = 0xFF0000, RgbScreen = 0xFF0000, DefaultFamily = "STEEL" },
        };

        public static string NormalizeDiscipline(string disc)
        {
            if (string.IsNullOrWhiteSpace(disc)) return "Water Supply";
            return disc.Trim().ToLowerInvariant() switch
            {
                "plumbing" => "Water Supply",
                "water" => "Water Supply",
                "water supply" => "Water Supply",
                "drainage" => "Drainage",
                "fire" => "Firefighting",
                "fire fighting" => "Firefighting",
                "firefighting" => "Firefighting",
                "hvac" => "HVAC",
                _ => Disciplines.Contains(disc) ? disc : "Water Supply",
            };
        }

        public static SystemDef Get(string code)
        {
            if (!string.IsNullOrEmpty(code))
            {
                var cur = All.FirstOrDefault(s => string.Equals(s.Code, code, StringComparison.OrdinalIgnoreCase));
                if (cur != null) return cur;
                if (Legacy.TryGetValue(code, out var leg)) return leg;
            }
            return new SystemDef { Code = code ?? "GEN", Name = code ?? "General", Discipline = "Water Supply", Color = 7, RgbPaper = 0x0A0A0A, RgbScreen = 0xF2EBDF, DefaultFamily = "PPR" };
        }

        public static string BodyLayer(SystemDef s) => LayerConfig.ResolveBodyLayer(s.Discipline, s.Code);
        public static string CenterLayer(SystemDef s) => BodyLayer(s) + LayerConfig.Current.CenterSuffix;
        public static string TagLayer(SystemDef s) => BodyLayer(s) + LayerConfig.Current.TagSuffix;
        public static string PathLayer(SystemDef s) => BodyLayer(s) + LayerConfig.Current.PathSuffix;
        public static string InsulationLayer(SystemDef s) => BodyLayer(s) + LayerConfig.Current.InsulationSuffix;
    }

    /// <summary>Current drawing settings (what the next OFDRAW uses). Persisted per user.</summary>
    public class Settings
    {
        public string Discipline { get; set; } = "Water Supply";
        public string System { get; set; } = "CW";
        public string FamilyId { get; set; } = "PPR";
        public string SizeKey { get; set; } = "25";
        public bool AutoTag { get; set; } = false;
        public string TagSuffix { get; set; } = "";
        /// <summary>0 = derive from TagPaperHeightMm * PlotScale.</summary>
        public double TagHeight { get; set; } = 0;
        public double TagPaperHeightMm { get; set; } = 2.2;
        public double PlotScale { get; set; } = 100;
        public bool UseMLeader { get; set; } = false;
        public bool ShowCenterline { get; set; } = true;
        public bool ShowInsulation { get; set; } = true;
        /// <summary>Snap distance (in plan width multiples) used to detect a start on an existing run.</summary>
        public double SnapFactor { get; set; } = 0.75;
        /// <summary>Auto | mm | cm | m</summary>
        public string UnitMode { get; set; } = "Auto";
        /// <summary>Screen | Paper</summary>
        public string ColorTone { get; set; } = "Screen";
        /// <summary>C | L | R</summary>
        public string Justification { get; set; } = "C";
        public double WallOffsetMm { get; set; } = 0;
        public string Elevation { get; set; } = "";
        public string ElevRef { get; set; } = "BOD";
        public double Slope { get; set; } = 0;
        public double InsulationMm { get; set; } = 0;
        public bool DuctMitered { get; set; } = false;
        public bool DrainageWye90 { get; set; } = true;
        public bool TagShowElevation { get; set; } = true;
        public bool TagShowSlope { get; set; } = true;
        public bool TagShowInsulation { get; set; } = true;

        public static Settings Current { get; private set; } = new Settings();
        static string FilePath => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "OFluid", "settings.json");

        public static event Action Changed;

        public static void Load()
        {
            try
            {
                if (File.Exists(FilePath))
                    Current = JsonSerializer.Deserialize<Settings>(File.ReadAllText(FilePath)) ?? new Settings();
            }
            catch { Current = new Settings(); }
            Current.Normalize();
        }

        public void Normalize()
        {
            Discipline = Systems.NormalizeDiscipline(Discipline);
            // Map legacy default tag heights (40/100) to plot-scale driven auto height.
            if (Math.Abs(TagHeight - 100) < 1e-6 || Math.Abs(TagHeight - 40) < 1e-6) TagHeight = 0;
            if (TagPaperHeightMm <= 0) TagPaperHeightMm = 2.2;
            if (PlotScale <= 0) PlotScale = 100;
            if (SnapFactor <= 0.1) SnapFactor = 0.75;
            if (ColorTone != "Paper" && ColorTone != "Screen") ColorTone = "Screen";
            if (Justification != "L" && Justification != "R" && Justification != "C") Justification = "C";
            if (string.IsNullOrWhiteSpace(UnitMode)) UnitMode = "Auto";
            ElevRef = LevelModel.NormalizeRef(ElevRef, isDuct: true);
        }

        public static void Save()
        {
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(FilePath));
                File.WriteAllText(FilePath, JsonSerializer.Serialize(Current, new JsonSerializerOptions { WriteIndented = true }));
            }
            catch { /* settings are a convenience only */ }
            Changed?.Invoke();
        }

        public static void NotifyChanged() => Changed?.Invoke();
    }
}
