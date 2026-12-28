using System.Windows;
using System.Windows.Media;
using Windows.UI.ViewManagement;
using Color = System.Windows.Media.Color;

namespace LocalBackup.App;

/// <summary>Follows the light/dark setting and accent colour of Windows, also while running.</summary>
public static class Theme
{
    private static readonly UISettings Settings = new();
    public static bool Dark { get; private set; }
    public static event Action? Changed;

    public static void Start()
    {
        Apply();
        Settings.ColorValuesChanged += (_, _) => Application.Current?.Dispatcher.BeginInvoke(Apply);
        Microsoft.Win32.SystemEvents.UserPreferenceChanged += (_, e) =>
        {
            if (e.Category is Microsoft.Win32.UserPreferenceCategory.General or Microsoft.Win32.UserPreferenceCategory.Accessibility or Microsoft.Win32.UserPreferenceCategory.Color)
                Application.Current?.Dispatcher.BeginInvoke(Apply);
        };
    }

    private static Color C(string hex) => (Color)ColorConverter.ConvertFromString(hex);
    private static Color System(UIColorType t) { var c = Settings.GetColorValue(t); return Color.FromRgb(c.R, c.G, c.B); }

    private static void Apply()
    {
        using var key = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
        Dark = App.DemoTheme is { } t ? t == "dark" : key?.GetValue("AppsUseLightTheme") is 0;
        var contrast = SystemParameters.HighContrast;
        var accent = System(Dark ? UIColorType.AccentLight2 : UIColorType.AccentDark1);
        var r = Application.Current.Resources;
        void Set(string name, Color light, Color dark, Color? hc = null)
        {
            var b = new SolidColorBrush(contrast && hc is { } h ? h : Dark ? dark : light);
            b.Freeze();
            r[name] = b;
        }
        Color text = SystemColors.WindowTextColor, back = SystemColors.WindowColor, hi = SystemColors.HighlightColor, hiText = SystemColors.HighlightTextColor;
        Set("Base", C("#F3F5F8"), C("#1B1D21"), back);
        Set("Card", C("#FFFFFF"), C("#272A30"), back);
        Set("Line", C("#E4E8EE"), C("#363A42"), text);
        Set("Text", C("#15181D"), C("#F5F7FA"), text);
        Set("Muted", C("#5B626D"), C("#B4BAC4"), text);
        Set("Warn", C("#9D3500"), C("#FFB287"), text);
        Set("WarnSoft", C("#1CC2500F"), C("#2BFF9A62"), back);
        Set("WarnFill", C("#C2500F"), C("#FF9A62"), text);
        Set("Violet", C("#6A3FB0"), C("#CDB6FF"), text);
        Set("VioletSoft", C("#1F7A4FB5"), C("#33A078FF"), back);
        Set("Hover", C("#0E0F1E3C"), C("#12FFFFFF"), back);
        Set("Control", C("#FFFFFF"), C("#30343B"), back);
        Set("ControlLine", C("#D3D9E2"), C("#474C56"), text);
        Set("ControlEdge", C("#858D99"), C("#8A919D"), text);
        Set("Good", C("#1FA66F"), C("#3ECF8E"), text);
        Set("Track", C("#DFE4EB"), C("#3E434C"), text);
        Set("Accent", accent, accent, hi);
        Set("OnAccent", Colors.White, C("#00131F"), hiText);
        var soft = accent; soft.A = (byte)(Dark ? 0x24 : 0x14);
        Set("AccentSoft", soft, soft, back);
        var rim = accent; rim.A = (byte)(Dark ? 0x80 : 0x73);
        Set("Rim", rim, rim, hi);
        Changed?.Invoke();
    }
}
