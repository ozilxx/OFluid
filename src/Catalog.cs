using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using OFluid.Json;

namespace OFluid
{
    public class SizeRow
    {
        [JsonPropertyName("key")] public string Key { get; set; }
        [JsonPropertyName("label")] public string Label { get; set; }
        [JsonPropertyName("od")] public double Od { get; set; }
        [JsonPropertyName("fitOd")] public double FitOd { get; set; }
        [JsonPropertyName("e90")] public double E90 { get; set; }
        [JsonPropertyName("e45")] public double E45 { get; set; }
        [JsonPropertyName("teeRun")] public double TeeRun { get; set; }
        [JsonPropertyName("teeBranch")] public double TeeBranch { get; set; }
        [JsonPropertyName("yRun")] public double YRun { get; set; }
        [JsonPropertyName("yBranch")] public double YBranch { get; set; }
        [JsonPropertyName("red")] public double Red { get; set; }
        [JsonPropertyName("joint")] public string Joint { get; set; }
        [JsonPropertyName("cplX")] public double CplX { get; set; }
        [JsonPropertyName("cplZ")] public double CplZ { get; set; }
        [JsonPropertyName("wallMm")] public double WallMm { get; set; }
    }

    public class DuctGaugeRule
    {
        [JsonPropertyName("maxSideMm")] public double MaxSideMm { get; set; }
        [JsonPropertyName("gauge")] public int Gauge { get; set; }
        [JsonPropertyName("thicknessMm")] public double ThicknessMm { get; set; }
    }

    public class DuctGaugeSchedule
    {
        [JsonPropertyName("note")] public string Note { get; set; } = "Editable project duct gauge schedule (not an automated SMACNA compliance certification).";
        [JsonPropertyName("material")] public string Material { get; set; } = "Galvanised steel";
        [JsonPropertyName("densityKgM3")] public double DensityKgM3 { get; set; } = 7850;
        [JsonPropertyName("wasteFactor")] public double WasteFactor { get; set; } = 1.0;
        [JsonPropertyName("rect")] public List<DuctGaugeRule> Rect { get; set; } = new();
        [JsonPropertyName("round")] public List<DuctGaugeRule> Round { get; set; } = new();

        public static DuctGaugeSchedule CreateDefault() => new()
        {
            Rect = new List<DuctGaugeRule>
            {
                new() { MaxSideMm = 300, Gauge = 26, ThicknessMm = 0.55 },
                new() { MaxSideMm = 750, Gauge = 24, ThicknessMm = 0.70 },
                new() { MaxSideMm = 1350, Gauge = 22, ThicknessMm = 0.85 },
                new() { MaxSideMm = 2100, Gauge = 20, ThicknessMm = 1.00 },
                new() { MaxSideMm = 99999, Gauge = 18, ThicknessMm = 1.30 },
            },
            Round = new List<DuctGaugeRule>
            {
                new() { MaxSideMm = 350, Gauge = 26, ThicknessMm = 0.55 },
                new() { MaxSideMm = 630, Gauge = 24, ThicknessMm = 0.70 },
                new() { MaxSideMm = 900, Gauge = 22, ThicknessMm = 0.85 },
                new() { MaxSideMm = 1250, Gauge = 20, ThicknessMm = 1.00 },
                new() { MaxSideMm = 99999, Gauge = 18, ThicknessMm = 1.30 },
            },
        };
    }

    public static class DuctGaugeCatalog
    {
        public static DuctGaugeSchedule Current { get; private set; } = DuctGaugeSchedule.CreateDefault();

        public static void Reset() => Current = DuctGaugeSchedule.CreateDefault();

        public static void Load(string folder)
        {
            try
            {
                var path = Path.Combine(folder ?? ".", "duct_gauges.json");
                if (!File.Exists(path)) return;
                var loaded = JsonSerializer.Deserialize<DuctGaugeSchedule>(
                    File.ReadAllText(path),
                    new JsonSerializerOptions { ReadCommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true });
                if (loaded == null) return;
                if (loaded.DensityKgM3 <= 0) loaded.DensityKgM3 = 7850;
                if (loaded.WasteFactor <= 0) loaded.WasteFactor = 1.0;
                if (loaded.Rect == null || loaded.Rect.Count == 0) loaded.Rect = DuctGaugeSchedule.CreateDefault().Rect;
                if (loaded.Round == null || loaded.Round.Count == 0) loaded.Round = DuctGaugeSchedule.CreateDefault().Round;
                Current = loaded;
            }
            catch { }
        }

        public static (int gauge, double thicknessMm, double kgPerM2) Lookup(Dims d)
        {
            if (d == null || !d.Fam.IsDuct) return (0, 0, 0);
            double maxSide = d.Fam.IsRect ? Math.Max(d.W, d.H) : d.W;
            var table = d.Fam.IsRect ? Current.Rect : Current.Round;
            var rule = table.OrderBy(r => r.MaxSideMm).FirstOrDefault(r => maxSide <= r.MaxSideMm)
                       ?? table.OrderByDescending(r => r.MaxSideMm).FirstOrDefault()
                       ?? new DuctGaugeRule { Gauge = 24, ThicknessMm = 0.70 };
            double kgPerM2 = (rule.ThicknessMm / 1000.0) * Current.DensityKgM3;
            return (rule.Gauge, rule.ThicknessMm, kgPerM2);
        }
    }

    public class ReducerRow
    {
        [JsonPropertyName("big")] public string Big { get; set; }
        [JsonPropertyName("small")] public string Small { get; set; }
        [JsonPropertyName("len")] public double Len { get; set; }
    }

    public class Family
    {
        [JsonPropertyName("id")] public string Id { get; set; }
        [JsonPropertyName("name")] public string Name { get; set; }
        [JsonPropertyName("source")] public string Source { get; set; }
        [JsonPropertyName("disciplines")] public List<string> Disciplines { get; set; } = new();
        [JsonPropertyName("material")] public string Material { get; set; }
        /// <summary>pipe | rect | round</summary>
        [JsonPropertyName("shape")] public string Shape { get; set; } = "pipe";
        [JsonPropertyName("tagPrefix")] public string TagPrefix { get; set; } = "";
        [JsonPropertyName("elbowRadiusFactor")] public double ElbowRadiusFactor { get; set; } = 1.0;
        /// <summary>Rectangular duct radius elbow: minimum inner (throat) radius, mm.</summary>
        [JsonPropertyName("throatRadius")] public double ThroatRadius { get; set; } = 120;
        /// <summary>Straight collar of duct fittings before the flange, mm.</summary>
        [JsonPropertyName("collar")] public double Collar { get; set; } = 50;
        [JsonPropertyName("eccentricReducer")] public bool EccentricReducer { get; set; }
        /// <summary>Short name shown in the palette (no manufacturer).</summary>
        [JsonPropertyName("display")] public string Display { get; set; }
        /// <summary>Drawing style: socket (PP-R/Copper fusion), steel (threaded / grooved), pvc (push-fit sockets), hdpe (electrofusion), duct.</summary>
        [JsonPropertyName("style")] public string Style { get; set; }
        [JsonPropertyName("sizes")] public List<SizeRow> Sizes { get; set; } = new();
        [JsonPropertyName("reducers")] public List<ReducerRow> Reducers { get; set; } = new();

        public bool IsDuct => Shape == "rect" || Shape == "round";
        public bool IsRect => Shape == "rect";
        public string StyleOrDefault => Style ?? (IsDuct ? "duct" : Id switch
        {
            "PPR" => "socket",
            "COPPER" => "socket",
            "PVCU" => "pvc",
            "HDPE" => "hdpe",
            "STEEL" => "steel",
            _ => "socket",
        });
        public string ShortName => Display ?? (IsRect ? "Rectangular duct" : Shape == "round" ? "Round duct" : Material ?? Name);

        public override string ToString() => Name;
    }

    /// <summary>
    /// Real dimensions of one size of one family, resolved from the catalogue
    /// (pipes) or from SMACNA rules (ducts). All values in millimetres (mm).
    /// </summary>
    public class Dims
    {
        public Family Fam;
        public string Key;          // "32", "100", "600x400"
        public string Label;        // "32", "4\"", "600x400"
        public double W;            // plan width of the straight (pipe OD / duct width)
        public double H;            // duct height (rect) else = W
        public double FitW;         // plan width of fitting bodies
        public double E90, E45;     // centre-to-face of elbows
        public double TeeRun, TeeBranch, YRun, YBranch;
        public double Red;          // default reducer length when this is the big end
        public string Joint = "";   // THR / GRV / BUTT / ""
        public double CplX, CplZ;   // grooved coupling housing OD / width
        public double WallMm;       // optional pipe wall thickness (mm)
        public double R;            // ducts: centreline bend radius

        public bool Grooved => Joint == "GRV";
        public bool Threaded => Joint == "THR";
        public bool Butt => Joint == "BUTT";
        public bool Custom;         // size typed by the user, scaled from the nearest catalogue size

        public string Style => Fam.StyleOrDefault;
        /// <summary>Plan width of fitting bodies (sockets / malleable bodies are wider than the pipe).</summary>
        public double BodyW => Butt ? W : (Style == "socket" || (Style == "steel" && Threaded) ? FitW : W);
        /// <summary>Socket (hub) depth from the fitting face.</summary>
        public double Socket => Butt ? 0 : Style switch
        {
            "socket" => 0.33 * W + 8,
            "pvc" => 0.4 * W + 20,
            "hdpe" => 0.25 * W + 18,
            _ => 0,
        };

        /// <summary>Straight length from the face before the bend of an elbow starts.</summary>
        public double ElbowHub(double ce) => Butt ? 0 : Style switch
        {
            "socket" => Math.Min(Socket, ce * 0.7),
            "pvc" => Math.Min(Socket, ce * 0.5),
            "hdpe" => Math.Min(Socket, ce * 0.45),
            "steel" when Threaded => ce * 0.45,
            "duct" => Math.Min(Fam.Collar, ce * 0.5),
            _ => 0,
        };

        /// <summary>Centre-to-face length of an elbow with the given deflection (degrees, 0..180).</summary>
        public double ElbowCE(double deflDeg)
        {
            double a = Math.Abs(deflDeg);
            if (a < 0.5) return 0;
            if (Fam.IsDuct) return R * Math.Tan(a * Math.PI / 360.0) + Fam.Collar;
            if (Math.Abs(a - 90) <= 3) return E90;
            if (Math.Abs(a - 45) <= 3) return E45;
            double r = E90;
            double ce = r * Math.Tan(a * Math.PI / 360.0);
            return Math.Max(ce, FitW * 0.6);
        }

        /// <summary>Centreline radius used to draw the elbow arc for a deflection.</summary>
        public double ElbowRadius(double deflDeg)
        {
            double a = Math.Abs(deflDeg);
            double ce = ElbowCE(a);
            if (a < 0.5) return 0;
            return ce / Math.Tan(a * Math.PI / 360.0);
        }
    }

    public static class Catalog
    {
        public static List<Family> Families { get; private set; } = new();
        public static string Folder { get; private set; }
        public static string UserFolder => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "OFluid", "Catalogs");
        public static string LoadReport { get; private set; } = "";

        static bool IsReservedJson(string fileName) =>
            string.Equals(fileName, "layers.json", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(fileName, "duct_gauges.json", StringComparison.OrdinalIgnoreCase);

        static void LoadFamiliesFrom(string dir, List<Family> list, List<string> report, bool allowOverride)
        {
            foreach (var f in Directory.GetFiles(dir, "*.json").OrderBy(x => x))
            {
                if (IsReservedJson(Path.GetFileName(f))) continue;
                try
                {
                    var fam = JsonSerializer.Deserialize<Family>(File.ReadAllText(f), new JsonSerializerOptions { ReadCommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true });
                    if (fam?.Id == null) { report.Add($"skipped {Path.GetFileName(f)} (missing id)"); continue; }
                    int existing = list.FindIndex(x => string.Equals(x.Id, fam.Id, StringComparison.OrdinalIgnoreCase));
                    if (existing >= 0 && !allowOverride) { report.Add($"skipped {Path.GetFileName(f)} (duplicate id)"); continue; }
                    if (fam.Disciplines != null)
                        fam.Disciplines = fam.Disciplines.Select(Systems.NormalizeDiscipline).Distinct().ToList();
                    foreach (var s in fam.Sizes) if (string.IsNullOrEmpty(s.Label)) s.Label = s.Key;
                    if (existing >= 0) { list[existing] = fam; report.Add($"user override {fam.Id}"); }
                    else list.Add(fam);
                }
                catch (Exception ex) { report.Add($"error in {Path.GetFileName(f)}: {ex.Message}"); }
            }
        }

        public static void Load(string customFolder = null)
        {
            var list = new List<Family>();
            var report = new List<string>();
            string dir = customFolder ?? Path.Combine(Path.GetDirectoryName(typeof(Catalog).Assembly.Location) ?? ".", "Catalogs");
            Folder = dir;
            if (Directory.Exists(dir))
                LoadFamiliesFrom(dir, list, report, allowOverride: false);
            else
                report.Add("Catalogs folder not found: " + dir);

            try { LayerConfig.Load(dir); } catch (Exception ex) { report.Add("layers: " + ex.Message); }
            try { DuctGaugeCatalog.Reset(); DuctGaugeCatalog.Load(dir); } catch (Exception ex) { report.Add("duct_gauges: " + ex.Message); }
            try { ValveCatalog.Load(dir); report.Add($"{ValveCatalog.All.Count} valve types"); }
            catch (Exception ex) { report.Add("valves: " + ex.Message); }

            // Upgrade-safe user override folder (%APPDATA%\OFluid\Catalogs)
            if (customFolder == null && Directory.Exists(UserFolder))
            {
                LoadFamiliesFrom(UserFolder, list, report, allowOverride: true);
                if (File.Exists(Path.Combine(UserFolder, "layers.json")))
                    try { LayerConfig.Load(UserFolder); } catch (Exception ex) { report.Add("user layers: " + ex.Message); }
                if (File.Exists(Path.Combine(UserFolder, "duct_gauges.json")))
                    try { DuctGaugeCatalog.Load(UserFolder); } catch (Exception ex) { report.Add("user duct_gauges: " + ex.Message); }
                if (File.Exists(Path.Combine(UserFolder, "Valves", "valves.json")))
                    try { ValveCatalog.MergeFrom(UserFolder); } catch (Exception ex) { report.Add("user valves: " + ex.Message); }
            }
            Families = list;
            LoadReport = string.Join("\n", report);
        }

        public static Family Get(string id) => Families.FirstOrDefault(f => string.Equals(f.Id, id, StringComparison.OrdinalIgnoreCase));

        public static IEnumerable<Family> ForDiscipline(string disc)
        {
            var norm = Systems.NormalizeDiscipline(disc);
            return Families.Where(f => f.Disciplines.Contains(norm, StringComparer.OrdinalIgnoreCase));
        }

        static double P(string s) => double.Parse(s, CultureInfo.InvariantCulture);

        /// <summary>Parse/validate a size key; returns null if invalid for the family.</summary>
        public static Dims Resolve(Family fam, string key)
        {
            if (fam == null || string.IsNullOrWhiteSpace(key)) return null;
            key = key.Trim().ToLowerInvariant().Replace("*", "x").Replace(" ", "");
            var d = new Dims { Fam = fam };
            if (fam.IsRect)
            {
                var parts = key.Split('x');
                if (parts.Length != 2 || !double.TryParse(parts[0], NumberStyles.Float, CultureInfo.InvariantCulture, out double w)
                    || !double.TryParse(parts[1], NumberStyles.Float, CultureInfo.InvariantCulture, out double h) || w <= 0 || h <= 0)
                    return null;
                d.Key = $"{w:0.#}x{h:0.#}"; d.Label = d.Key;
                d.W = w; d.H = h; d.FitW = w;
                double r = fam.ElbowRadiusFactor > 0
                    ? Math.Max(w * fam.ElbowRadiusFactor, w / 2 + Math.Min(fam.ThroatRadius, 100))
                    : w / 2 + fam.ThroatRadius;
                d.R = r;
                d.E90 = r + fam.Collar; d.E45 = r * Math.Tan(Math.PI / 8) + fam.Collar;
                d.TeeRun = 0; d.TeeBranch = 100;
                d.YRun = 0; d.YBranch = 150;
                d.Red = 0;
                return d;
            }
            if (fam.Shape == "round")
            {
                if (!double.TryParse(key.TrimStart('ø', 'Ø'), NumberStyles.Float, CultureInfo.InvariantCulture, out double dia) || dia <= 0) return null;
                d.Key = $"{dia:0.#}"; d.Label = d.Key;
                d.W = d.H = d.FitW = dia;
                double r = dia * fam.ElbowRadiusFactor;
                d.R = r;
                d.E90 = r + fam.Collar; d.E45 = r * Math.Tan(Math.PI / 8) + fam.Collar;
                d.TeeBranch = 75; d.YBranch = 120;
                return d;
            }
            var row = fam.Sizes.FirstOrDefault(s => string.Equals(s.Key, key, StringComparison.OrdinalIgnoreCase)
                                                 || string.Equals(s.Label.Replace(" ", ""), key, StringComparison.OrdinalIgnoreCase));
            double scale = 1;
            if (row == null)
            {
                if (!double.TryParse(key.TrimStart('ø', 'Ø', 'd', 'D'), NumberStyles.Float, CultureInfo.InvariantCulture, out double v) || v < 5 || v > 3000) return null;
                var near = fam.Sizes.Where(z => double.TryParse(z.Key, NumberStyles.Float, CultureInfo.InvariantCulture, out _))
                                    .OrderBy(z => Math.Abs(P(z.Key) - v)).FirstOrDefault();
                if (near == null) return null;
                row = near; scale = v / P(near.Key);
                d.Custom = true;
                d.Key = v.ToString("0.#", CultureInfo.InvariantCulture); d.Label = d.Key;
            }
            else { d.Key = row.Key; d.Label = row.Label; }
            row = Scaled(row, scale);
            d.W = row.Od; d.H = row.Od; d.FitW = row.FitOd > 0 ? row.FitOd : row.Od;
            d.E90 = row.E90; d.E45 = row.E45 > 0 ? row.E45 : row.E90 * 0.6;
            d.TeeRun = row.TeeRun > 0 ? row.TeeRun : row.E90; d.TeeBranch = row.TeeBranch > 0 ? row.TeeBranch : d.TeeRun;
            d.YRun = row.YRun > 0 ? row.YRun : d.TeeRun; d.YBranch = row.YBranch > 0 ? row.YBranch : d.TeeBranch * 1.25;
            d.Red = row.Red > 0 ? row.Red : row.Od;
            d.Joint = row.Joint ?? ""; d.CplX = row.CplX; d.CplZ = row.CplZ;
            d.WallMm = row.WallMm;
            return d;
        }

        static SizeRow Scaled(SizeRow r, double k)
        {
            if (Math.Abs(k - 1) < 1e-9) return r;
            return new SizeRow
            {
                Key = r.Key, Label = r.Label, Od = r.Od * k, FitOd = r.FitOd * k, E90 = r.E90 * k, E45 = r.E45 * k,
                TeeRun = r.TeeRun * k, TeeBranch = r.TeeBranch * k, YRun = r.YRun * k, YBranch = r.YBranch * k,
                Red = r.Red * k, Joint = r.Joint, CplX = r.CplX * k, CplZ = r.CplZ * k, WallMm = r.WallMm * k,
            };
        }

        /// <summary>Length of the reducer/transition between two sizes of the same family.</summary>
        public static double ReducerLength(Dims big, Dims small)
        {
            var fam = big.Fam;
            if (fam.IsDuct)
            {
                double dw = Math.Max(Math.Abs(big.W - small.W), Math.Abs(big.H - small.H));
                return Math.Max(150, Math.Round((dw / 2) / Math.Tan(15 * Math.PI / 180) / 10) * 10);
            }
            var row = fam.Reducers.FirstOrDefault(r => r.Big == big.Key && r.Small == small.Key);
            if (row != null) return row.Len;
            return big.Red;
        }

        /// <summary>DW144 shoe branch: extra length A of the 45 deg entry by branch width.</summary>
        public static double Shoe(double wb) => wb <= 200 ? 75 : wb <= 300 ? 100 : wb <= 400 ? 125 : wb <= 600 ? 150 : 200;

        /// <summary>Run centre-to-face and branch centre-to-face of a tee (equal or reducing).</summary>
        public static (double run, double branch) TeeDims(Dims run, Dims br, bool y45)
        {
            if (run.Fam.IsDuct)
            {
                double collar = Shoe(br.W) + 100;
                double r = br.W / 2 + 50;
                if (y45) return (br.W / Math.Sin(Math.PI / 4) / 2 + 75, run.W / 2 + collar + 75);
                return (r, run.W / 2 + collar);
            }
            if (y45) return (run.YRun, Math.Max(run.YBranch * (0.6 + 0.4 * br.W / run.W), br.FitW));
            return (run.TeeRun, run.TeeBranch);
        }
    }
}
