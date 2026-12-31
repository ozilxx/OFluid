using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using OFluid.Json;

namespace OFluid
{
    public class LayerOverride
    {
        [JsonPropertyName("layer")] public string Layer { get; set; }
        [JsonPropertyName("color")] public string Color { get; set; }
    }

    public class LayerConfigModel
    {
        [JsonPropertyName("pattern")] public string Pattern { get; set; } = "OF-{DISC}-{SYS}";
        [JsonPropertyName("centerSuffix")] public string CenterSuffix { get; set; } = "-CL";
        [JsonPropertyName("tagSuffix")] public string TagSuffix { get; set; } = "-TAG";
        [JsonPropertyName("pathSuffix")] public string PathSuffix { get; set; } = "-PATH";
        [JsonPropertyName("insulationSuffix")] public string InsulationSuffix { get; set; } = "-INS";
        [JsonPropertyName("overrides")] public Dictionary<string, LayerOverride> Overrides { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>Optional consultant layer naming and colour overrides loaded from Catalogs/layers.json.</summary>
    public static class LayerConfig
    {
        public static LayerConfigModel Current { get; private set; } = new LayerConfigModel();

        public static void Load(string catalogFolder)
        {
            var path = Path.Combine(catalogFolder ?? ".", "layers.json");
            if (!File.Exists(path))
            {
                Current = new LayerConfigModel();
                return;
            }
            var loaded = JsonSerializer.Deserialize<LayerConfigModel>(
                File.ReadAllText(path),
                new JsonSerializerOptions { ReadCommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true });
            if (loaded == null) throw new InvalidDataException("layers.json is empty or invalid.");
            if (string.IsNullOrWhiteSpace(loaded.Pattern)) loaded.Pattern = "OF-{DISC}-{SYS}";
            if (string.IsNullOrEmpty(loaded.CenterSuffix)) loaded.CenterSuffix = "-CL";
            if (string.IsNullOrEmpty(loaded.TagSuffix)) loaded.TagSuffix = "-TAG";
            if (string.IsNullOrEmpty(loaded.PathSuffix)) loaded.PathSuffix = "-PATH";
            if (string.IsNullOrEmpty(loaded.InsulationSuffix)) loaded.InsulationSuffix = "-INS";
            if (loaded.Overrides == null) loaded.Overrides = new(StringComparer.OrdinalIgnoreCase);
            Current = loaded;
        }

        public static void Reset() => Current = new LayerConfigModel();

        static string DiscAbbr(string disc) => disc switch
        {
            "Water Supply" => "W",
            "Drainage" => "D",
            "Firefighting" => "F",
            "HVAC" => "M",
            _ => "X",
        };

        public static string ResolveBodyLayer(string discipline, string systemCode)
        {
            if (Current.Overrides != null && Current.Overrides.TryGetValue(systemCode ?? "", out var ov) && !string.IsNullOrWhiteSpace(ov?.Layer))
                return ov.Layer.Trim();
            return Current.Pattern
                .Replace("{DISC}", DiscAbbr(discipline))
                .Replace("{SYS}", systemCode ?? "GEN");
        }

        public static uint? ResolveColorOverride(string systemCode)
        {
            if (Current.Overrides != null && Current.Overrides.TryGetValue(systemCode ?? "", out var ov) && !string.IsNullOrWhiteSpace(ov?.Color))
            {
                var hex = ov.Color.Trim().TrimStart('#');
                if (hex.Length == 6 && uint.TryParse(hex, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out uint rgb))
                    return rgb;
            }
            return null;
        }
    }
}
