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
        public string Unit { get; set; } = "nos";     // m | m2 | nos
        public double Quantity { get; set; }
    }

    public sealed class BoqReport
    {
        public List<BoqItem> Items { get; set; } = new();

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

        public IEnumerable<string> ToSummaryLines()
        {
            var sorted = Sorted();
            if (sorted.Count == 0) { yield return "No OFluid elements found for BOQ."; yield break; }
            double pipeM = sorted.Where(i => i.Category == "Pipe" && i.Unit == "m").Sum(i => i.Quantity);
            double ductM = sorted.Where(i => i.Category == "Duct" && i.Unit == "m").Sum(i => i.Quantity);
            double ductM2 = sorted.Where(i => i.Category == "Duct" && i.Unit == "m2").Sum(i => i.Quantity);
            double flexM = sorted.Where(i => i.Category == "Flex" && i.Unit == "m").Sum(i => i.Quantity);
            double fitCnt = sorted.Where(i => i.Category == "Fitting").Sum(i => i.Quantity);
            double vlvCnt = sorted.Where(i => i.Category == "Valve").Sum(i => i.Quantity);
            yield return $"BOQ: {sorted.Count} line items | Pipe {pipeM:0.00} m | Duct {ductM:0.00} m ({ductM2:0.00} m2) | Flex {flexM:0.00} m | Fittings {fitCnt:0} nos | Valves {vlvCnt:0} nos";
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

        public static string DescribeRole(string role)
        {
            if (string.IsNullOrEmpty(role)) return "Fitting";
            if (role.StartsWith("ELBOW-MITER", StringComparison.OrdinalIgnoreCase)) return "Elbow mitered (vanes)";
            if (role.StartsWith("ELBOW-90", StringComparison.OrdinalIgnoreCase)) return "Elbow 90 deg";
            if (role.StartsWith("ELBOW-45", StringComparison.OrdinalIgnoreCase)) return "Elbow 45 deg";
            if (role.StartsWith("ELBOW-UP", StringComparison.OrdinalIgnoreCase)) return "Elbow up";
            if (role.StartsWith("ELBOW-DOWN", StringComparison.OrdinalIgnoreCase)) return "Elbow down";
            if (role.StartsWith("ELBOW", StringComparison.OrdinalIgnoreCase)) return "Elbow";
            if (role.StartsWith("Y-BRANCH", StringComparison.OrdinalIgnoreCase)) return "Y-branch 45 deg";
            if (role.StartsWith("CROSS", StringComparison.OrdinalIgnoreCase)) return "Cross 4-way";
            if (role.StartsWith("TAKEOFF", StringComparison.OrdinalIgnoreCase)) return "Shoe / conical take-off";
            if (role.StartsWith("TEE-UP", StringComparison.OrdinalIgnoreCase)) return "Tee up";
            if (role.StartsWith("TEE-DOWN", StringComparison.OrdinalIgnoreCase)) return "Tee down";
            if (role.StartsWith("TEE", StringComparison.OrdinalIgnoreCase)) return "Tee";
            if (role.StartsWith("RISER", StringComparison.OrdinalIgnoreCase)) return "Riser tee";
            if (role.StartsWith("REDUCER", StringComparison.OrdinalIgnoreCase)) return "Reducer / transition";
            if (role.StartsWith("CAP", StringComparison.OrdinalIgnoreCase)) return "End cap";
            if (role.StartsWith("COUPLING", StringComparison.OrdinalIgnoreCase)) return "Grooved coupling";
            if (role.StartsWith("VALVE:", StringComparison.OrdinalIgnoreCase)) return "Valve: " + role.Substring(6).Split('@')[0];
            if (role.StartsWith("VALVE@", StringComparison.OrdinalIgnoreCase)) return "Valve";
            return role;
        }
    }
}
