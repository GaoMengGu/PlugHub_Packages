using System.Windows;
using System.Windows.Media;
using Autodesk.Revit.UI;

namespace PlugHub.ShenzhenParameters
{
    internal static class WindowTheme
    {
        internal static void Apply(Window window)
        {
            bool dark = IsDarkTheme();
            var resources = window.Resources;

            // Match PlugHub.Wpf.RevitUiPalette without a runtime dependency on the host UI assembly.
            var control = Set("ControlBrush", 0xFFFFFF, 0x3D4044);
            var text = Set("TextBrush", 0x1F2329, 0xEFF2F6);
            var panel = Set("PanelBrush", 0xFFFFFF, 0x323538);
            var selection = Set("SelectionBrush", 0xDCEEFC, 0x234662);
            var muted = Set("MutedBrush", 0x5C6370, 0xBEC5CD);
            var accent = Set("AccentBrush", 0x0078D4, 0x5BAAE2);
            Set("WindowBrush", 0xF5F6F8, 0x292B2E);
            Set("SurfaceBrush", 0xFAFBFC, 0x3A3D41);
            Set("HeaderBrush", 0xEFF2F6, 0x3D4146);
            Set("BorderBrush", 0xC6CCD3, 0x5C6168);
            Set("ChipBrush", 0xF2F4F7, 0x3F444A);
            Set("DangerBrush", 0xB42B24, 0xFFAAA3);
            Set("DangerSoftBrush", 0xFDE8E6, 0x58302D);
            Set("SuccessBrush", 0x168941, 0x70CC92);
            Set("PrimaryBrush", 0x0069B8, 0x226493);

            resources[SystemColors.WindowBrushKey] = control;
            resources[SystemColors.ControlBrushKey] = control;
            resources[SystemColors.WindowTextBrushKey] = text;
            resources[SystemColors.ControlTextBrushKey] = text;
            resources[SystemColors.HighlightBrushKey] = selection;
            resources[SystemColors.HighlightTextBrushKey] = text;
            resources[SystemColors.InactiveSelectionHighlightBrushKey] = selection;
            resources[SystemColors.InactiveSelectionHighlightTextBrushKey] = text;
            resources[SystemColors.MenuBrushKey] = panel;
            resources[SystemColors.MenuTextBrushKey] = text;
            resources[SystemColors.GrayTextBrushKey] = muted;
            resources[SystemColors.HotTrackBrushKey] = accent;

            SolidColorBrush Set(string key, int lightRgb, int darkRgb)
            {
                int rgb = dark ? darkRgb : lightRgb;
                var brush = new SolidColorBrush(Color.FromRgb((byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb));
                brush.Freeze();
                resources[key] = brush;
                return brush;
            }
        }

        private static bool IsDarkTheme()
        {
            try { return UIThemeManager.CurrentTheme == UITheme.Dark; }
            catch (Autodesk.Revit.Exceptions.ApplicationException)
            {
                return Equals(Microsoft.Win32.Registry.GetValue(
                    @"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize",
                    "AppsUseLightTheme", 1), 0);
            }
        }
    }
}
