using System.Windows.Media;

namespace OFluid
{
    /// <summary>
    /// Approved Ozil brand design tokens (BRAND.md v12, Dec 12, 2026).
    /// WPF controls use solid Carbon (#151515) with a thin Cream rim in place of web Liquid Glass.
    /// </summary>
    public static class OzilTheme
    {
        static SolidColorBrush B(uint argb)
        {
            var b = new SolidColorBrush(Color.FromArgb(
                (byte)(argb >> 24), (byte)(argb >> 16), (byte)(argb >> 8), (byte)argb));
            b.Freeze();
            return b;
        }

        // Core brand palette (dark ground default)
        public static readonly Color ColorBlack = Color.FromRgb(0x0A, 0x0A, 0x0A);
        public static readonly Color ColorCream = Color.FromRgb(0xF2, 0xEB, 0xDF);
        public static readonly Color ColorWineRed = Color.FromRgb(0x80, 0x1A, 0x22);
        public static readonly Color ColorClaret = Color.FromRgb(0xBB, 0x26, 0x32);
        public static readonly Color ColorInkBlue = Color.FromRgb(0x1E, 0x3A, 0x6E);
        public static readonly Color ColorInkLight = Color.FromRgb(0x5B, 0x86, 0xD6);
        public static readonly Color ColorAsh = Color.FromRgb(0xA3, 0x9C, 0x93);
        public static readonly Color ColorCarbon = Color.FromRgb(0x15, 0x15, 0x15);
        public static readonly Color ColorLine = Color.FromRgb(0x2B, 0x2B, 0x2B);

        public static readonly Brush Bg = B(0xFF0A0A0A);             // true black ground
        public static readonly Brush Surface = B(0xFF151515);        // carbon cards & controls
        public static readonly Brush SurfaceHover = B(0xFF1F1F1F);   // subtle hover step
        public static readonly Brush Line = B(0xFF2B2B2B);           // hairline dividers
        public static readonly Brush Text = B(0xFFF2EBDF);           // cream text (16.7:1 on black)
        public static readonly Brush TextSoft = B(0xB8F2EBDF);       // unselected cream (~72%)
        public static readonly Brush TextOnCream = B(0xFF0A0A0A);    // black text on solid cream fill
        public static readonly Brush Muted = B(0xFFA39C93);          // ash (7.3:1 on black)
        public static readonly Brush Rim = B(0x59F2EBDF);            // 35% cream rim
        public static readonly Brush RimBright = B(0x99F2EBDF);      // 60% cream rim
        public static readonly Brush WineRed = B(0xFF801A22);        // single primary highlight
        public static readonly Brush WineRedHover = B(0xFF962029);   // hover for primary CTA
        public static readonly Brush Claret = B(0xFFBB2632);         // logo dot only (never body text)
        public static readonly Brush InkLight = B(0xFF5B86D6);       // info accent (5.5:1 on black)

        public static readonly FontFamily HeadingFont = new("Fraunces, Georgia");
        public static readonly FontFamily BodyFont = new("DM Sans, Segoe UI");

        public static Brush TechnicalBrush(uint rgb) => B(0xFF000000u | (rgb & 0xFFFFFFu));
    }
}
