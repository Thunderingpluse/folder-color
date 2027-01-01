// Folder Color v2.1.0.0 — Production (WinUI 3 Dark/Light Tokens & Fast Ambient Glow)
// Blood-Inspired Blueprint: pkg/ui/tokens -> Tokens.cs
// Immutable, frozen design tokens for Dark & Light Windows 11 Acrylic "Studio Split" UI.
// Zero BlurEffect / zero per-frame allocations; clean theme refresh on summon.

using System;
using System.Windows;
using System.Windows.Media;

namespace FolderColor.Flyout.V1
{
    public static class FrostScale
    {
        public static readonly int[] Levels = new[] { 0, 12, 25, 38, 50, 62, 75, 88, 100 };

        public static int Snap(int pct)
        {
            int best = Levels[0];
            int bestDist = Math.Abs(pct - best);
            for (int i = 1; i < Levels.Length; i++)
            {
                int d = Math.Abs(pct - Levels[i]);
                if (d < bestDist)
                {
                    bestDist = d;
                    best = Levels[i];
                }
            }
            return best;
        }

        public static int IndexOf(int pct)
        {
            int snapped = Snap(pct);
            for (int i = 0; i < Levels.Length; i++)
            {
                if (Levels[i] == snapped) return i;
            }
            return 5; // default 62 ("Satin Glass")
        }

        public static string Label(int pct)
        {
            if (pct <= 12) return "Crystal";
            if (pct <= 38) return "Clear Tint";
            if (pct <= 62) return "Satin Glass";
            if (pct <= 88) return "Soft Frost";
            return "Full Frosted";
        }
    }

    public static class ColorMath
    {
        public static void RgbToHsv(byte r, byte g, byte b, out double h, out double s, out double v)
        {
            double rf = r / 255.0, gf = g / 255.0, bf = b / 255.0;
            double max = Math.Max(rf, Math.Max(gf, bf));
            double min = Math.Min(rf, Math.Min(gf, bf));
            double d = max - min;
            v = max;
            s = (max <= 1e-6) ? 0.0 : d / max;
            if (d <= 1e-6) h = 0.0;
            else if (max == rf) h = ((gf - bf) / d + (gf < bf ? 6.0 : 0.0)) / 6.0;
            else if (max == gf) h = ((bf - rf) / d + 2.0) / 6.0;
            else h = ((rf - gf) / d + 4.0) / 6.0;
        }

        public static Color HsvToColor(double h, double s, double v)
        {
            h = ((h % 1.0) + 1.0) % 1.0;
            s = Math.Max(0.0, Math.Min(1.0, s));
            v = Math.Max(0.0, Math.Min(1.0, v));
            int i = (int)Math.Floor(h * 6.0);
            double f = h * 6.0 - i;
            double p = v * (1.0 - s), q = v * (1.0 - f * s), t = v * (1.0 - (1.0 - f) * s);
            double r, g, b;
            switch (i % 6)
            {
                case 0: r = v; g = t; b = p; break;
                case 1: r = q; g = v; b = p; break;
                case 2: r = p; g = v; b = t; break;
                case 3: r = p; g = q; b = v; break;
                case 4: r = t; g = p; b = v; break;
                default: r = v; g = p; b = q; break;
            }
            return Color.FromRgb(
                (byte)Math.Max(0, Math.Min(255, (int)Math.Round(r * 255.0))),
                (byte)Math.Max(0, Math.Min(255, (int)Math.Round(g * 255.0))),
                (byte)Math.Max(0, Math.Min(255, (int)Math.Round(b * 255.0))));
        }

        public static string ToHex(Color c) { return string.Format("#{0:X2}{1:X2}{2:X2}", c.R, c.G, c.B); }

        public static bool TryParseHex(string text, out Color color)
        {
            color = Colors.Blue;
            if (string.IsNullOrWhiteSpace(text)) return false;
            string s = text.Trim().TrimStart('#');
            if (s.Length == 3)
                s = new string(new[] { s[0], s[0], s[1], s[1], s[2], s[2] });
            if (s.Length != 6) return false;
            int val;
            if (!int.TryParse(s, System.Globalization.NumberStyles.HexNumber, null, out val)) return false;
            color = Color.FromRgb((byte)((val >> 16) & 0xFF), (byte)((val >> 8) & 0xFF), (byte)(val & 0xFF));
            return true;
        }

        public static bool TryParseRgb(string text, out Color color)
        {
            color = Colors.Blue;
            if (string.IsNullOrWhiteSpace(text)) return false;
            string s = text.Trim();
            if (s.StartsWith("rgb(", StringComparison.OrdinalIgnoreCase) && s.EndsWith(")"))
                s = s.Substring(4, s.Length - 5);
            var p = s.Split(',');
            byte r, g, b;
            if (p.Length == 3 &&
                byte.TryParse(p[0].Trim(), out r) &&
                byte.TryParse(p[1].Trim(), out g) &&
                byte.TryParse(p[2].Trim(), out b))
            {
                color = Color.FromRgb(r, g, b);
                return true;
            }
            return false;
        }

        public static Brush Frozen(Brush b)
        {
            if (b != null && b.CanFreeze) b.Freeze();
            return b;
        }

        public static SolidColorBrush FrozenSolid(Color c)
        {
            var b = new SolidColorBrush(c);
            b.Freeze();
            return b;
        }
    }

    public sealed class FlyoutTokens
    {
        public const double WindowWidth = 492.0;
        public const double WindowHeight = 395.0; // Exact fixed Studio Split height — eliminates SizeToContent 2nd layout pass
        public const double CornerRadiusPx = 10.0;
        public const int DefaultAcrylicOpacityPct = 50;

        public readonly bool Dark;
        public readonly Color Accent;
        public readonly SolidColorBrush CardBg;
        public readonly SolidColorBrush CardElevatedBg;
        public readonly SolidColorBrush ControlBg;
        public readonly SolidColorBrush ControlHoverBg;
        public readonly SolidColorBrush BorderSubtle;
        public readonly SolidColorBrush BorderStrong;
        public readonly SolidColorBrush MenuBg;
        public readonly SolidColorBrush TextPrimary;
        public readonly SolidColorBrush TextSecondary;
        public readonly SolidColorBrush TextTertiary;
        public readonly SolidColorBrush AccentBrush;
        public readonly SolidColorBrush AccentHoverBrush;
        public readonly SolidColorBrush AccentTextBrush;
        public readonly SolidColorBrush PillTrackBg;
        public readonly SolidColorBrush PillActiveBg;
        public readonly SolidColorBrush PillHoverBg;
        public readonly SolidColorBrush DisabledGray;
        public readonly SolidColorBrush DotOff;
        public readonly SolidColorBrush DotOn;
        public readonly SolidColorBrush SliderThumbFill;

        private FlyoutTokens(bool dark, Color accent)
        {
            Dark = dark;
            Accent = accent;
            double luma = 0.299 * accent.R + 0.587 * accent.G + 0.114 * accent.B;
            Color accentFg = (luma > 135.0) ? Color.FromRgb(0x0B, 0x0B, 0x0D) : Colors.White;

            CardBg          = ColorMath.FrozenSolid(dark ? Color.FromArgb(0x11, 0xFF, 0xFF, 0xFF) : Color.FromArgb(0xB8, 0xFF, 0xFF, 0xFF));
            CardElevatedBg  = ColorMath.FrozenSolid(dark ? Color.FromArgb(0x1C, 0xFF, 0xFF, 0xFF) : Color.FromArgb(0xDC, 0xFF, 0xFF, 0xFF));
            ControlBg       = ColorMath.FrozenSolid(dark ? Color.FromArgb(0x16, 0xFF, 0xFF, 0xFF) : Color.FromArgb(0xD2, 0xFF, 0xFF, 0xFF));
            ControlHoverBg  = ColorMath.FrozenSolid(dark ? Color.FromArgb(0x26, 0xFF, 0xFF, 0xFF) : Color.FromArgb(0xEE, 0xF5, 0xF7, 0xFA));
            BorderSubtle    = ColorMath.FrozenSolid(dark ? Color.FromArgb(0x1A, 0xFF, 0xFF, 0xFF) : Color.FromArgb(0x18, 0x00, 0x00, 0x00));
            BorderStrong    = ColorMath.FrozenSolid(dark ? Color.FromArgb(0x2E, 0xFF, 0xFF, 0xFF) : Color.FromArgb(0x28, 0x00, 0x00, 0x00));
            MenuBg          = ColorMath.FrozenSolid(dark ? Color.FromArgb(0xF5, 0x26, 0x26, 0x29) : Color.FromArgb(0xF8, 0xFB, 0xFB, 0xFD));
            TextPrimary     = ColorMath.FrozenSolid(dark ? Color.FromRgb(0xF5, 0xF5, 0xF7)       : Color.FromRgb(0x18, 0x18, 0x1B));
            TextSecondary   = ColorMath.FrozenSolid(dark ? Color.FromRgb(0xB4, 0xB4, 0xBE)       : Color.FromRgb(0x5A, 0x5E, 0x66));
            TextTertiary    = ColorMath.FrozenSolid(dark ? Color.FromRgb(0x88, 0x88, 0x94)       : Color.FromRgb(0x78, 0x7C, 0x86));
            AccentBrush     = ColorMath.FrozenSolid(accent);
            AccentHoverBrush = ColorMath.FrozenSolid(Color.FromArgb(0xDE, accent.R, accent.G, accent.B));
            AccentTextBrush  = ColorMath.FrozenSolid(accentFg);
            PillTrackBg     = ColorMath.FrozenSolid(dark ? Color.FromArgb(0x36, 0x00, 0x00, 0x00) : Color.FromArgb(0x14, 0x00, 0x00, 0x00));
            PillActiveBg    = ColorMath.FrozenSolid(dark ? Color.FromArgb(0x28, 0xFF, 0xFF, 0xFF) : Color.FromArgb(0xFA, 0xFF, 0xFF, 0xFF));
            PillHoverBg     = ColorMath.FrozenSolid(dark ? Color.FromArgb(0x12, 0xFF, 0xFF, 0xFF) : Color.FromArgb(0x55, 0xFF, 0xFF, 0xFF));
            DisabledGray    = ColorMath.FrozenSolid(dark ? Color.FromRgb(0x6E, 0x6E, 0x76)       : Color.FromRgb(0x9E, 0xA2, 0xAA));
            DotOff          = ColorMath.FrozenSolid(dark ? Color.FromArgb(0x55, 0xFF, 0xFF, 0xFF) : Color.FromArgb(0x45, 0x00, 0x00, 0x00));
            DotOn           = ColorMath.FrozenSolid(dark ? Color.FromArgb(0xCC, 0xFF, 0xFF, 0xFF) : Color.FromArgb(0xBB, 0xFF, 0xFF, 0xFF));
            SliderThumbFill = ColorMath.FrozenSolid(dark ? Color.FromRgb(0x3D, 0x3D, 0x42)       : Colors.White);
        }

        public static FlyoutTokens Create(bool dark, Color accent) { return new FlyoutTokens(dark, accent); }

        /// <summary>
        /// Zero-BlurEffect ambient glow brush (replaces slow WPF BlurEffect(Radius=28) on first frame).
        /// Multi-stop smooth Gaussian-like radial falloff renders in a single GPU pass.
        /// </summary>
        public static RadialGradientBrush CreateFastAmbientGlow(Color color, bool glassEnabled)
        {
            byte peak = glassEnabled ? (byte)0x54 : (byte)0x6C;
            byte mid  = glassEnabled ? (byte)0x28 : (byte)0x36;
            byte soft = glassEnabled ? (byte)0x0C : (byte)0x12;

            var brush = new RadialGradientBrush(new GradientStopCollection
            {
                new GradientStop(Color.FromArgb(peak, color.R, color.G, color.B), 0.00),
                new GradientStop(Color.FromArgb(mid,  color.R, color.G, color.B), 0.38),
                new GradientStop(Color.FromArgb(soft, color.R, color.G, color.B), 0.72),
                new GradientStop(Color.FromArgb(0x00, color.R, color.G, color.B), 1.00)
            });
            brush.Freeze();
            return brush;
        }
    }
}
