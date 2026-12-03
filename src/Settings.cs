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
        public short Color { get; set; }
        public string DefaultFamily { get; set; }
        public override string ToString() => $"{Code} - {Name}";
    }

    public static class Systems
    {
        public static readonly string[] Disciplines = { "Plumbing", "Drainage", "Fire Fighting", "HVAC" };

        public static readonly List<SystemDef> All = new()
        {
            new() { Discipline = "Plumbing", Code = "CW",   Name = "Cold Water",            Color = 4,   DefaultFamily = "PPR" },
            new() { Discipline = "Plumbing", Code = "HW",   Name = "Hot Water",             Color = 1,   DefaultFamily = "PPR" },
            new() { Discipline = "Plumbing", Code = "HWR",  Name = "Hot Water Return",      Color = 6,   DefaultFamily = "PPR" },
            new() { Discipline = "Plumbing", Code = "IRR",  Name = "Irrigation",            Color = 82,  DefaultFamily = "PPR" },
            new() { Discipline = "Drainage", Code = "SOIL", Name = "Soil",                  Color = 30,  DefaultFamily = "PVCU" },
            new() { Discipline = "Drainage", Code = "WST",  Name = "Waste",                 Color = 34,  DefaultFamily = "PVCU" },
            new() { Discipline = "Drainage", Code = "VENT", Name = "Vent",                  Color = 8,   DefaultFamily = "PVCU" },
            new() { Discipline = "Drainage", Code = "RAIN", Name = "Rain Water",            Color = 5,   DefaultFamily = "PVCU" },
            new() { Discipline = "Fire Fighting", Code = "FH",  Name = "Fire Hose / Standpipe", Color = 1,  DefaultFamily = "STEEL" },
            new() { Discipline = "Fire Fighting", Code = "SPR", Name = "Sprinkler",          Color = 2,   DefaultFamily = "STEEL" },
            new() { Discipline = "Fire Fighting", Code = "FM",  Name = "Fire Main",          Color = 10,  DefaultFamily = "STEEL" },
            new() { Discipline = "HVAC", Code = "SA",   Name = "Supply Air",                Color = 150, DefaultFamily = "DUCTR" },
            new() { Discipline = "HVAC", Code = "RA",   Name = "Return Air",                Color = 30,  DefaultFamily = "DUCTR" },
            new() { Discipline = "HVAC", Code = "FA",   Name = "Fresh Air",                 Color = 3,   DefaultFamily = "DUCTR" },
            new() { Discipline = "HVAC", Code = "EA",   Name = "Exhaust Air",               Color = 8,   DefaultFamily = "DUCTR" },
            new() { Discipline = "HVAC", Code = "CHWS", Name = "Chilled Water Supply",      Color = 5,   DefaultFamily = "STEEL" },
            new() { Discipline = "HVAC", Code = "CHWR", Name = "Chilled Water Return",      Color = 140, DefaultFamily = "STEEL" },
            new() { Discipline = "HVAC", Code = "CD",   Name = "Condensate Drain",          Color = 9,   DefaultFamily = "PVCU" },
        };

        public static SystemDef Get(string code) =>
            All.FirstOrDefault(s => string.Equals(s.Code, code, StringComparison.OrdinalIgnoreCase))
            ?? new SystemDef { Code = code ?? "GEN", Name = code ?? "General", Discipline = "Plumbing", Color = 7 };

        static string Abbr(string disc) => disc switch { "Plumbing" => "P", "Drainage" => "D", "Fire Fighting" => "F", "HVAC" => "M", _ => "X" };

        public static string BodyLayer(SystemDef s) => $"OF-{Abbr(s.Discipline)}-{s.Code}";
        public static string CenterLayer(SystemDef s) => BodyLayer(s) + "-CL";
        public static string TagLayer(SystemDef s) => BodyLayer(s) + "-TAG";
        /// <summary>Layer of the editable run path (faint, not plotted).</summary>
        public static string PathLayer(SystemDef s) => BodyLayer(s) + "-PATH";
    }

    /// <summary>Current drawing settings (what the next OFDRAW uses). Persisted per user.</summary>
    public class Settings
    {
        public string Discipline { get; set; } = "Plumbing";
        public string System { get; set; } = "CW";
        public string FamilyId { get; set; } = "PPR";
        public string SizeKey { get; set; } = "25";
        public bool AutoTag { get; set; } = false;
        public string TagSuffix { get; set; } = "";
        public double TagHeight { get; set; } = 40;
        public bool ShowCenterline { get; set; } = true;
        /// <summary>Snap distance (in plan width multiples) used to detect a start on an existing run.</summary>
        public double SnapFactor { get; set; } = 0.75;

        public static Settings Current { get; private set; } = new Settings();
        static string FilePath => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "OFluid", "settings.json");

        public static event Action Changed;

        public static void Load()
        {
            try { if (File.Exists(FilePath)) Current = JsonSerializer.Deserialize<Settings>(File.ReadAllText(FilePath)) ?? new Settings(); }
            catch { Current = new Settings(); }
            if (Math.Abs(Current.TagHeight - 100) < 1e-6) Current.TagHeight = 40;   // old default was too big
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
    }
}
