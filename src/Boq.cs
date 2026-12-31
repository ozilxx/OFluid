using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;

namespace OFluid
{
    public sealed class BoqItem
    {
        public string Discipline { get; set; } = "";
        public string System { get; set; } = "";
        public string Category { get; set; } = "";   // Pipe | Duct | Flex | Insulation | Fitting | Valve
        public string Description { get; set; } = "";
        public string Size { get; set; } = "";
        public string Unit { get; set; } = "nos";     // m | m2 | kg | nos
        public double Quantity { get; set; }
    }

    public sealed class DuctGaugeRow
    {
        public string System { get; set; } = "";
        public int Gauge { get; set; }
        public double ThicknessMm { get; set; }
        public double KgPerM2 { get; set; }
        public double AreaM2 { get; set; }
        public double WasteFactor { get; set; } = 1.0;
        public double WeightKg => AreaM2 * WasteFactor * KgPerM2;
    }

    public sealed class BoqReport
    {
        public const string MeasurementNote =
            "Measurement rule: centerline length (incl. fittings & recorded riser heights); duct sheet area = perimeter x centerline length (no separate fitting area added); editable project gauge schedule (not an automated SMACNA compliance certification).";

        public List<BoqItem> Items { get; set; } = new();
        public List<DuctGaugeRow> DuctGauges { get; set; } = new();

        public void Add(string discipline, string system, string category, string desc, string size, string unit, double qty)
        {
            if (qty <= 0) return;
            var hit = Items.FirstOrDefault(i =>
                string.Equals(i.Discipline, discipline, StringComparison.OrdinalIgnoreCase) &&
                string.Equals(i.System, system, StringComparison.OrdinalIgnoreCase) &&
                string.Equals(i.Category, category, StringComparison.OrdinalIgnoreCase) &&
                string.Equals(i.Description, desc, StringComparison.OrdinalIgnoreCase) &&
                string.Equals(i.Size, size, StringComparison.OrdinalIgnoreCase) &&
                string.Equals(i.Unit, unit, StringComparison.OrdinalIgnoreCase));
            if (hit != null) hit.Quantity += qty;
            else Items.Add(new BoqItem
            {
                Discipline = discipline ?? "",
                System = system ?? "",
                Category = category ?? "",
                Description = desc ?? "",
                Size = size ?? "",
                Unit = unit ?? "nos",
                Quantity = qty,
            });
        }

        public void AddDuctGauge(string system, int gauge, double thicknessMm, double kgPerM2, double areaM2, double wasteFactor = 1.0)
        {
            if (areaM2 <= 0 || gauge <= 0) return;
            double wf = wasteFactor > 0 ? wasteFactor : 1.0;
            var hit = DuctGauges.FirstOrDefault(g =>
                string.Equals(g.System, system, StringComparison.OrdinalIgnoreCase) &&
                g.Gauge == gauge &&
                Math.Abs(g.ThicknessMm - thicknessMm) < 1e-4);
            if (hit != null) { hit.AreaM2 += areaM2; hit.WasteFactor = wf; }
            else DuctGauges.Add(new DuctGaugeRow
            {
                System = system ?? "",
                Gauge = gauge,
                ThicknessMm = thicknessMm,
                KgPerM2 = kgPerM2,
                AreaM2 = areaM2,
                WasteFactor = wf,
            });
        }

        public List<BoqItem> Sorted() =>
            Items.OrderBy(i => i.Discipline)
                 .ThenBy(i => i.System)
                 .ThenBy(i => i.Category)
                 .ThenBy(i => i.Size)
                 .ThenBy(i => i.Description)
                 .ToList();

        public string ToCsv()
        {
            var sb = new StringBuilder();
            sb.AppendLine("Discipline,System,Category,Description,Size,Unit,Quantity");
            foreach (var it in Sorted())
            {
                sb.Append(Esc(it.Discipline)).Append(',')
                  .Append(Esc(it.System)).Append(',')
                  .Append(Esc(it.Category)).Append(',')
                  .Append(Esc(it.Description)).Append(',')
                  .Append(Esc(it.Size)).Append(',')
                  .Append(Esc(it.Unit)).Append(',')
                  .AppendLine(it.Quantity.ToString("0.00", CultureInfo.InvariantCulture));
            }
            return sb.ToString();
        }

        public List<XlsxSheet> ToXlsxSheets()
        {
            var sorted = Sorted();
            double pipeM = sorted.Where(i => i.Category == "Pipe" && i.Unit == "m").Sum(i => i.Quantity);
            double ductM = sorted.Where(i => i.Category == "Duct" && i.Unit == "m").Sum(i => i.Quantity);
            double ductM2 = sorted.Where(i => i.Category == "Duct" && i.Unit == "m2").Sum(i => i.Quantity);
            double ductKg = DuctGauges.Sum(g => g.WeightKg);
            double flexM = sorted.Where(i => i.Category == "Flex" && i.Unit == "m").Sum(i => i.Quantity);
            double insM = sorted.Where(i => i.Category == "Insulation" && i.Unit == "m").Sum(i => i.Quantity);
            double fitCnt = sorted.Where(i => i.Category == "Fitting").Sum(i => i.Quantity);
            double vlvCnt = sorted.Where(i => i.Category == "Valve").Sum(i => i.Quantity);

            var summary = new XlsxSheet
            {
                Name = "Summary",
                Headers = new List<string> { "Metric", "Value", "Unit" },
                Rows = new List<object[]>
                {
                    new object[] { "Line items", sorted.Count, "rows" },
                    new object[] { "Pipe length", pipeM, "m" },
                    new object[] { "Duct length", ductM, "m" },
                    new object[] { "Duct sheet area", ductM2, "m2" },
                    new object[] { "Duct sheet weight", ductKg, "kg" },
                    new object[] { "Flexible duct length", flexM, "m" },
                    new object[] { "Insulation length", insM, "m" },
                    new object[] { "Fittings", fitCnt, "nos" },
                    new object[] { "Valves & dampers", vlvCnt, "nos" },
                },
                Notes = new List<string> { MeasurementNote },
            };

            var gaugeRows = DuctGauges.OrderBy(g => g.System).ThenByDescending(g => g.Gauge)
                .Select(g => new object[] { g.System, g.Gauge, g.ThicknessMm, g.KgPerM2, g.AreaM2, g.WasteFactor, g.WeightKg })
                .ToList();
            bool hasGaugeTotal = gaugeRows.Count > 0;
            if (hasGaugeTotal)
            {
                gaugeRows.Add(new object[]
                {
                    "TOTAL", "", "", "", DuctGauges.Sum(g => g.AreaM2), "", DuctGauges.Sum(g => g.WeightKg),
                });
            }
            var ductGaugeSheet = new XlsxSheet
            {
                Name = "Duct by Gauge",
                Headers = new List<string> { "System", "Gauge (ga)", "Thickness (mm)", "kg/m2", "Area (m2)", "Waste Factor", "Weight (kg)" },
                Rows = gaugeRows,
                LastRowIsTotal = hasGaugeTotal,
                Notes = new List<string> { MeasurementNote },
            };

            XlsxSheet CatSheet(string name, Func<BoqItem, bool> pred) => new()
            {
                Name = name,
                Headers = new List<string> { "Discipline", "System", "Category", "Description", "Size", "Unit", "Quantity" },
                Rows = sorted.Where(pred)
                    .Select(i => new object[] { i.Discipline, i.System, i.Category, i.Description, i.Size, i.Unit, i.Quantity })
                    .ToList(),
                Notes = new List<string> { MeasurementNote },
            };

            return new List<XlsxSheet>
            {
                summary,
                ductGaugeSheet,
                CatSheet("Ducts & Flex", i => i.Category == "Duct" || i.Category == "Flex"),
                CatSheet("Pipes", i => i.Category == "Pipe"),
                CatSheet("Fittings & Valves", i => i.Category == "Fitting" || i.Category == "Valve"),
                CatSheet("Insulation", i => i.Category == "Insulation"),
            };
        }

        public IEnumerable<string> ToSummaryLines()
        {
            var sorted = Sorted();
            if (sorted.Count == 0) { yield return "No OFluid elements found for BOQ."; yield break; }
            double pipeM = sorted.Where(i => i.Category == "Pipe" && i.Unit == "m").Sum(i => i.Quantity);
            double ductM = sorted.Where(i => i.Category == "Duct" && i.Unit == "m").Sum(i => i.Quantity);
            double ductM2 = sorted.Where(i => i.Category == "Duct" && i.Unit == "m2").Sum(i => i.Quantity);
            double ductKg = DuctGauges.Sum(g => g.WeightKg);
            double flexM = sorted.Where(i => i.Category == "Flex" && i.Unit == "m").Sum(i => i.Quantity);
            double fitCnt = sorted.Where(i => i.Category == "Fitting").Sum(i => i.Quantity);
            double vlvCnt = sorted.Where(i => i.Category == "Valve").Sum(i => i.Quantity);
            string kgPart = ductKg > 0 ? $", {ductKg:0.0} kg" : "";
            yield return $"BOQ: {sorted.Count} line items | Pipe {pipeM:0.00} m | Duct {ductM:0.00} m ({ductM2:0.00} m2{kgPart}) | Flex {flexM:0.00} m | Fittings {fitCnt:0} nos | Valves {vlvCnt:0} nos";
        }

        static string Esc(string s)
        {
            s ??= "";
            if (s.IndexOfAny(new[] { ',', '"', '\n', '\r' }) >= 0)
                return "\"" + s.Replace("\"", "\"\"") + "\"";
            return s;
        }
    }

    public static class BoqBuilder
    {
        /// <summary>Computes duct sheet metal area in m2 from millimetres (W, H) and length in metres.</summary>
        public static double DuctAreaM2(Dims d, double lengthM)
        {
            if (d == null || lengthM <= 0) return 0;
            if (d.Fam.IsRect) return 2.0 * (d.W + d.H) / 1000.0 * lengthM;
            if (d.Fam.Shape == "round") return Math.PI * d.W / 1000.0 * lengthM;
            return 0;
        }

        /// <summary>Extracts true fitting size from ROLE:SIZE XData role tags, falling back to host run size.</summary>
        public static string ExtractRoleSize(string role, string fallbackSize)
        {
            if (string.IsNullOrEmpty(role)) return fallbackSize ?? "";
            if (role.StartsWith("VALVE:", StringComparison.OrdinalIgnoreCase)) return fallbackSize ?? "";
            int colon = role.IndexOf(':');
            if (colon >= 0 && colon < role.Length - 1)
            {
                string sz = role.Substring(colon + 1).Split('@')[0].Trim();
                if (sz.Length > 0) return sz;
            }
            return fallbackSize ?? "";
        }

        public static string DescribeRole(string role)
        {
            if (string.IsNullOrEmpty(role)) return "Fitting";
            if (role.StartsWith("VALVE:", StringComparison.OrdinalIgnoreCase)) return "Valve: " + role.Substring(6).Split('@')[0];
            if (role.StartsWith("VALVE@", StringComparison.OrdinalIgnoreCase)) return "Valve";
            int colon = role.IndexOf(':');
            string kind = colon >= 0 ? role.Substring(0, colon) : role;
            if (kind.StartsWith("ELBOW-MITER", StringComparison.OrdinalIgnoreCase)) return "Elbow mitered (vanes)";
            if (kind.StartsWith("ELBOW-90", StringComparison.OrdinalIgnoreCase)) return "Elbow 90 deg";
            if (kind.StartsWith("ELBOW-45", StringComparison.OrdinalIgnoreCase)) return "Elbow 45 deg";
            if (kind.StartsWith("ELBOW-UP", StringComparison.OrdinalIgnoreCase)) return "Elbow up";
            if (kind.StartsWith("ELBOW-DOWN", StringComparison.OrdinalIgnoreCase)) return "Elbow down";
            if (kind.StartsWith("ELBOW", StringComparison.OrdinalIgnoreCase)) return "Elbow";
            if (kind.StartsWith("Y-BRANCH", StringComparison.OrdinalIgnoreCase)) return "Y-branch 45 deg";
            if (kind.StartsWith("CROSS", StringComparison.OrdinalIgnoreCase)) return "Cross 4-way";
            if (kind.StartsWith("TAKEOFF", StringComparison.OrdinalIgnoreCase)) return "Shoe / conical take-off";
            if (kind.StartsWith("TEE-UP", StringComparison.OrdinalIgnoreCase)) return "Tee up";
            if (kind.StartsWith("TEE-DOWN", StringComparison.OrdinalIgnoreCase)) return "Tee down";
            if (kind.StartsWith("TEE", StringComparison.OrdinalIgnoreCase)) return "Tee";
            if (kind.StartsWith("RISER", StringComparison.OrdinalIgnoreCase)) return "Riser tee";
            if (kind.StartsWith("REDUCER", StringComparison.OrdinalIgnoreCase)) return "Reducer / transition";
            if (kind.StartsWith("CAP", StringComparison.OrdinalIgnoreCase)) return "End cap";
            if (kind.StartsWith("COUPLING", StringComparison.OrdinalIgnoreCase)) return "Grooved coupling";
            return kind;
        }

        /// <summary>Builds a non-overwriting export path named after the active drawing, falling back to fallbackDir when unsaved.</summary>
        public static string BuildDefaultExportPath(string drawingFilePath, string fallbackDir, string extension, Func<string, bool> fileExists = null)
        {
            string ext = (extension ?? "xlsx").Trim().TrimStart('.');
            fileExists ??= System.IO.File.Exists;
            string dir = fallbackDir;
            string baseName = "OFluid_BOQ";
            if (!string.IsNullOrWhiteSpace(drawingFilePath))
            {
                try
                {
                    string stem = System.IO.Path.GetFileNameWithoutExtension(drawingFilePath);
                    if (!string.IsNullOrWhiteSpace(stem))
                    {
                        foreach (char ch in System.IO.Path.GetInvalidFileNameChars())
                            stem = stem.Replace(ch, '_');
                        baseName = stem.Trim() + "_BOQ";
                    }
                    if (System.IO.Path.IsPathRooted(drawingFilePath))
                    {
                        string dwgDir = System.IO.Path.GetDirectoryName(drawingFilePath);
                        if (!string.IsNullOrWhiteSpace(dwgDir) && System.IO.Directory.Exists(dwgDir))
                            dir = dwgDir;
                    }
                }
                catch { }
            }
            if (string.IsNullOrWhiteSpace(dir)) dir = ".";
            string candidate = System.IO.Path.Combine(dir, $"{baseName}.{ext}");
            if (!fileExists(candidate)) return candidate;
            for (int n = 2; n < 10000; n++)
            {
                candidate = System.IO.Path.Combine(dir, $"{baseName}_{n}.{ext}");
                if (!fileExists(candidate)) return candidate;
            }
            return System.IO.Path.Combine(dir, $"{baseName}_{Guid.NewGuid():N}.{ext}");
        }
    }
}
