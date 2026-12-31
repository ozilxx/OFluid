using System;

namespace OFluid
{
    public enum DrawingUnit { Millimeters = 0, Centimeters = 1, Meters = 2 }

    /// <summary>Converts between catalogue millimetres and the drawing's working units.</summary>
    public static class UnitScale
    {
        public static double ScaleFromMm(DrawingUnit u) => u switch
        {
            DrawingUnit.Centimeters => 0.1,
            DrawingUnit.Meters => 0.001,
            _ => 1.0,
        };

        public static double MmPerUnit(DrawingUnit u) => u switch
        {
            DrawingUnit.Centimeters => 10.0,
            DrawingUnit.Meters => 1000.0,
            _ => 1.0,
        };

        public static DrawingUnit Parse(string mode, DrawingUnit fallback = DrawingUnit.Millimeters)
        {
            if (string.IsNullOrWhiteSpace(mode)) return fallback;
            switch (mode.Trim().ToLowerInvariant())
            {
                case "mm":
                case "millimeters":
                case "millimetres":
                    return DrawingUnit.Millimeters;
                case "cm":
                case "centimeters":
                case "centimetres":
                    return DrawingUnit.Centimeters;
                case "m":
                case "meter":
                case "meters":
                case "metre":
                case "metres":
                    return DrawingUnit.Meters;
                case "auto":
                default:
                    return fallback;
            }
        }

        public static string Label(DrawingUnit u) => u switch
        {
            DrawingUnit.Centimeters => "cm",
            DrawingUnit.Meters => "m",
            _ => "mm",
        };

        /// <summary>
        /// Returns the model-space tag text height in millimetres.
        /// If explicitMm &gt; 0 it is used directly; otherwise paperHeightMm * plotScale (e.g. 2.2 * 100 = 220 mm).
        /// </summary>
        public static double TagModelHeightMm(double paperHeightMm, double plotScale, double explicitMm)
        {
            if (explicitMm > 0) return explicitMm;
            double ph = paperHeightMm > 0 ? paperHeightMm : 2.2;
            double ps = plotScale > 0 ? plotScale : 100;
            return ph * ps;
        }
    }
}
