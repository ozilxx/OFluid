using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using OFluid.Json;

namespace OFluid
{
    public class ValveType
    {
        [JsonPropertyName("id")] public string Id { get; set; }
        [JsonPropertyName("name")] public string Name { get; set; }
        [JsonPropertyName("symbol")] public string Symbol { get; set; }
        [JsonPropertyName("families")] public List<string> Families { get; set; } = new();
        [JsonPropertyName("len")] public Dictionary<string, double> Len { get; set; } = new();
        [JsonPropertyName("factor")] public double Factor { get; set; } = 3;
        [JsonPropertyName("min")] public double Min { get; set; } = 60;

        /// <summary>Face-to-face length (mm) for a pipe/duct size.</summary>
        public double Length(Dims d)
        {
            if (Len.TryGetValue($"{d.Fam.Id}:{d.Key}", out var l)) return l;
            return Math.Max(Min, Factor * d.W);
        }

        public override string ToString() => Name;
    }

    /// <summary>Pure valve catalogue loader (no AutoCAD dependency).</summary>
    public static class ValveCatalog
    {
        class FileModel { [JsonPropertyName("valves")] public List<ValveType> Valves { get; set; } = new(); }

        public static List<ValveType> All { get; private set; } = new();

        public static void Reset() => All = new();

        public static void Load(string catalogFolder)
        {
            var f = Path.Combine(catalogFolder ?? ".", "Valves", "valves.json");
            if (!File.Exists(f))
            {
                All = new();
                return;
            }
            var parsed = JsonSerializer.Deserialize<FileModel>(
                File.ReadAllText(f),
                new JsonSerializerOptions { ReadCommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true });
            if (parsed == null) throw new InvalidDataException("valves.json is empty or invalid.");
            All = parsed.Valves ?? new();
        }

        public static void MergeFrom(string catalogFolder)
        {
            var f = Path.Combine(catalogFolder, "Valves", "valves.json");
            if (!File.Exists(f)) return;
            var extra = JsonSerializer.Deserialize<FileModel>(File.ReadAllText(f), new JsonSerializerOptions { ReadCommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true })?.Valves;
            if (extra == null) return;
            foreach (var v in extra)
            {
                if (string.IsNullOrEmpty(v?.Id)) continue;
                int idx = All.FindIndex(x => string.Equals(x.Id, v.Id, StringComparison.OrdinalIgnoreCase));
                if (idx >= 0) All[idx] = v;
                else All.Add(v);
            }
        }

        public static ValveType Get(string id) =>
            All.FirstOrDefault(v => string.Equals(v.Id, id, StringComparison.OrdinalIgnoreCase));

        public static IEnumerable<ValveType> For(string familyId) =>
            All.Where(v => v.Families.Contains(familyId, StringComparer.OrdinalIgnoreCase));
    }
}
