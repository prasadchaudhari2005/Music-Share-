using System.Windows;
using System.Windows.Media;

namespace UniversalAudioShare.Themes
{
    public static class ThemeManager
    {
        public static bool IsDarkMode { get; private set; }

        public static void ApplyTheme(bool darkMode)
        {
            IsDarkMode = darkMode;
            var res = Application.Current != null ? Application.Current.Resources : null;
            if (res == null) return;

            if (darkMode)
            {
                SetBrush(res, "BgBrush", "#0F172A");
                SetBrush(res, "CardBrush", "#1E293B");
                SetBrush(res, "CardAltBrush", "#162032");
                SetBrush(res, "BorderBrushTheme", "#334155");
                SetBrush(res, "TextPrimaryBrush", "#F1F5F9");
                SetBrush(res, "TextSecondaryBrush", "#94A3B8");
                SetBrush(res, "AccentBrush", "#3B82F6");
                SetBrush(res, "AccentHoverBrush", "#2563EB");
                SetBrush(res, "SuccessBrush", "#22C55E");
                SetBrush(res, "DangerBrush", "#EF4444");
                SetBrush(res, "WarningBgBrush", "#451A03");
                SetBrush(res, "WarningTextBrush", "#FCD34D");
                SetBrush(res, "BadgeBgBrush", "#334155");
            }
            else
            {
                SetBrush(res, "BgBrush", "#F4F6F9");
                SetBrush(res, "CardBrush", "#FFFFFF");
                SetBrush(res, "CardAltBrush", "#F8FAFC");
                SetBrush(res, "BorderBrushTheme", "#DCE2EA");
                SetBrush(res, "TextPrimaryBrush", "#111827");
                SetBrush(res, "TextSecondaryBrush", "#5B6475");
                SetBrush(res, "AccentBrush", "#2563EB");
                SetBrush(res, "AccentHoverBrush", "#1D4ED8");
                SetBrush(res, "SuccessBrush", "#16A34A");
                SetBrush(res, "DangerBrush", "#DC2626");
                SetBrush(res, "WarningBgBrush", "#FEF3C7");
                SetBrush(res, "WarningTextBrush", "#92400E");
                SetBrush(res, "BadgeBgBrush", "#E2E8F0");
            }
        }

        private static void SetBrush(ResourceDictionary res, string key, string hex)
        {
            var color = (Color)ColorConverter.ConvertFromString(hex);
            var brush = new SolidColorBrush(color);
            brush.Freeze();
            res[key] = brush;
        }
    }
}
