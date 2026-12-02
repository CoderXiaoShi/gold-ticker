using System;
using System.Drawing;

namespace GoldTicker
{
    /// <summary>
    /// 主题调色板：悬浮窗与走势图窗口共用同一套颜色，保证视觉一致。
    /// 数值与 FloatingWindow 原内联配色完全一致。
    /// </summary>
    internal struct ThemePalette
    {
        public Color BgTop;
        public Color BgBottom;
        public Color Border;         // 未悬浮时的边框
        public Color BorderHover;    // 悬浮时的边框
        public Color PrimaryText;
        public Color SecondaryText;
        public Color MutedText;
        public Color Divider;
        public Color GoldAccent;

        public Color BorderColor(bool hover)
        {
            return hover ? BorderHover : Border;
        }

        public static bool IsLight(WidgetTheme theme)
        {
            return theme == WidgetTheme.LightClean;
        }

        public static ThemePalette Get(WidgetTheme theme, bool hover)
        {
            ThemePalette p = new ThemePalette();

            if (theme == WidgetTheme.BlackGold)
            {
                p.BgTop = Color.FromArgb(244, 22, 20, 16);
                p.BgBottom = Color.FromArgb(248, 12, 11, 9);
                p.Border = Color.FromArgb(120, 212, 175, 55);
                p.BorderHover = Color.FromArgb(190, 232, 193, 94);
                p.PrimaryText = Color.FromArgb(255, 247, 214, 118);
                p.SecondaryText = Color.FromArgb(240, 228, 216, 190);
                p.MutedText = Color.FromArgb(220, 198, 184, 152);
                p.Divider = Color.FromArgb(42, 212, 175, 55);
                p.GoldAccent = Color.FromArgb(255, 234, 191, 82);
            }
            else if (theme == WidgetTheme.LightClean)
            {
                p.BgTop = Color.FromArgb(248, 252, 253, 255);
                p.BgBottom = Color.FromArgb(246, 241, 245, 249);
                p.Border = Color.FromArgb(46, 15, 23, 42);
                p.BorderHover = Color.FromArgb(95, 180, 123, 9);
                p.PrimaryText = Color.FromArgb(255, 15, 23, 42);
                p.SecondaryText = Color.FromArgb(255, 51, 65, 85);
                p.MutedText = Color.FromArgb(200, 100, 116, 139);
                p.Divider = Color.FromArgb(28, 15, 23, 42);
                p.GoldAccent = Color.FromArgb(255, 184, 122, 10);
            }
            else // DarkFrost
            {
                p.BgTop = Color.FromArgb(240, 27, 32, 43);
                p.BgBottom = Color.FromArgb(244, 18, 22, 30);
                p.Border = Color.FromArgb(52, 255, 255, 255);
                p.BorderHover = Color.FromArgb(125, 245, 196, 81);
                p.PrimaryText = Color.FromArgb(255, 248, 250, 252);
                p.SecondaryText = Color.FromArgb(240, 203, 213, 225);
                p.MutedText = Color.FromArgb(228, 168, 182, 200);
                p.Divider = Color.FromArgb(28, 255, 255, 255);
                p.GoldAccent = Color.FromArgb(255, 245, 196, 81);
            }

            return p;
        }

        public static Color GetChangeColor(double changePct, bool isLight, bool redUpGreenDown)
        {
            if (Math.Abs(changePct) < 0.0001)
            {
                return isLight ? Color.FromArgb(255, 100, 116, 139) : Color.FromArgb(255, 148, 163, 184);
            }
            bool isUp = changePct > 0;
            bool useRed = redUpGreenDown ? isUp : !isUp;
            if (useRed)
            {
                return isLight ? Color.FromArgb(255, 220, 38, 38) : Color.FromArgb(255, 255, 96, 110);
            }
            return isLight ? Color.FromArgb(255, 5, 150, 105) : Color.FromArgb(255, 45, 212, 143);
        }

        public static Color GetDirectionColor(int dir, bool isLight, bool redUpGreenDown)
        {
            if (dir == 0) return isLight ? Color.Black : Color.White;
            bool useRed = redUpGreenDown ? (dir > 0) : (dir < 0);
            if (useRed)
            {
                return isLight ? Color.FromArgb(255, 220, 38, 38) : Color.FromArgb(255, 255, 106, 118);
            }
            return isLight ? Color.FromArgb(255, 5, 150, 105) : Color.FromArgb(255, 52, 220, 152);
        }

        public static Color GetHealthColor(DataHealth health)
        {
            switch (health)
            {
                case DataHealth.Live: return Color.FromArgb(255, 45, 212, 143);
                case DataHealth.Fallback: return Color.FromArgb(255, 245, 180, 56);
                case DataHealth.Offline: return Color.FromArgb(255, 244, 63, 94);
                default: return Color.FromArgb(255, 148, 163, 184);
            }
        }
    }
}
