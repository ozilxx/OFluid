using System;
using System.Globalization;

namespace OFluid
{
    /// <summary>
    /// Single vertical elevation reference model (BOD/COD/TOD/BOP/COP/TOP/IL).
    /// Zero AutoCAD dependencies; unit-tested.
    /// </summary>
    public static class LevelModel
    {
        public static string NormalizeRef(string r, bool isDuct)
        {
            string dflt = isDuct ? "BOD" : "BOP";
            if (string.IsNullOrWhiteSpace(r)) return dflt;
            string u = r.Trim().ToUpperInvariant();
            return u switch
            {
                "BOD" => "BOD",
                "COD" => "COD",
                "TOD" => "TOD",
                "BOP" => "BOP",
                "COP" => "COP",
                "TOP" => "TOP",
                "IL" => "IL",
                _ => dflt,
            };
        }

        /// <summary>Converts an elevation reading (metres) at elevRef into centerline elevation in mm.</summary>
        public static double ToCenterMm(double elevM, string elevRef, double heightMm, double wallMm = 0)
        {
            double mm = elevM * 1000.0;
            double h = Math.Max(0, heightMm);
            double w = Math.Max(0, wallMm);
            string r = (elevRef ?? "BOD").Trim().ToUpperInvariant();
            return r switch
            {
                "BOD" or "BOP" => mm + h * 0.5,
                "TOD" or "TOP" => mm - h * 0.5,
                "COD" or "COP" => mm,
                "IL" => mm + Math.Max(0, h * 0.5 - w),
                _ => mm + h * 0.5,
            };
        }

        /// <summary>Converts centerline elevation in mm back to targetRef in metres.</summary>
        public static double FromCenterMm(double centerMm, string targetRef, double heightMm, double wallMm = 0)
        {
            double h = Math.Max(0, heightMm);
            double w = Math.Max(0, wallMm);
            string r = (targetRef ?? "BOD").Trim().ToUpperInvariant();
            double mm = r switch
            {
                "BOD" or "BOP" => centerMm - h * 0.5,
                "TOD" or "TOP" => centerMm + h * 0.5,
                "COD" or "COP" => centerMm,
                "IL" => centerMm - Math.Max(0, h * 0.5 - w),
                _ => centerMm - h * 0.5,
            };
            return mm / 1000.0;
        }

        /// <summary>Formats an elevation value: 3 decimals for IL (inverts), 2 decimals for all others.</summary>
        public static string FormatElev(double elevM, string elevRef)
        {
            bool isIl = string.Equals((elevRef ?? "").Trim(), "IL", StringComparison.OrdinalIgnoreCase);
            string sign = elevM > 0 || Math.Abs(elevM) < 1e-9 ? (Math.Abs(elevM) < 1e-9 ? "" : "+") : "";
            string fmt = isIl ? "0.000" : "0.00";
            return sign + elevM.ToString(fmt, CultureInfo.InvariantCulture);
        }

        /// <summary>Returns vertical envelope (bottom, center, top) in mm including optional insulation per side.</summary>
        public static (double bottomMm, double centerMm, double topMm) VerticalEnvelopeMm(
            double elevM, string elevRef, double heightMm, double insMm = 0, double wallMm = 0)
        {
            double c = ToCenterMm(elevM, elevRef, heightMm, wallMm);
            double half = Math.Max(0, heightMm) * 0.5 + Math.Max(0, insMm);
            return (c - half, c, c + half);
        }
    }
}
