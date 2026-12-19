using System.Windows;
using System.Windows.Media;
using Microsoft.Win32;

namespace AgentCode;

public static class ThemeManager
{
    public static event Action ThemeChanged;

    public static readonly List<ThemePreset> BuiltInPresets = new()
    {
        new() { Name = "Dark",        IsLight = false, Bg = "#191919", SideBg = "#1E1E1E", Card = "#262626", Hover = "#2C2C2C", Selected = "#333333", Border = "#333333", Text = "#E6E6E6", Muted = "#8F8F8F", Accent = "#D97757", AccentHover = "#E58A6B", EditorBg = "#141414", TerminalBg = "#121212" },
        new() { Name = "Light",       IsLight = true,  Bg = "#F7F7F8", SideBg = "#EFEFF1", Card = "#FFFFFF", Hover = "#E6E6EA", Selected = "#DCDCE2", Border = "#D4D4DC", Text = "#1E1E24", Muted = "#686875", Accent = "#C85D3B", AccentHover = "#D97757", EditorBg = "#FFFFFF", TerminalBg = "#F3F3F5" },
        new() { Name = "Dracula",     IsLight = false, Bg = "#282A36", SideBg = "#21222C", Card = "#313442", Hover = "#3B3E50", Selected = "#44475A", Border = "#44475A", Text = "#F8F8F2", Muted = "#9EA4C2", Accent = "#BD93F9", AccentHover = "#CAA9FA", EditorBg = "#1E1F29", TerminalBg = "#191A22" },
        new() { Name = "Nord",        IsLight = false, Bg = "#2E3440", SideBg = "#272C36", Card = "#3B4252", Hover = "#434C5E", Selected = "#4C566A", Border = "#4C566A", Text = "#ECEFF4", Muted = "#9BA5B8", Accent = "#88C0D0", AccentHover = "#9FD0DE", EditorBg = "#242933", TerminalBg = "#20252E" },
        new() { Name = "Catppuccin",  IsLight = false, Bg = "#1E1E2E", SideBg = "#181825", Card = "#26263A", Hover = "#313244", Selected = "#3B3D54", Border = "#36384E", Text = "#CDD6F4", Muted = "#9399B2", Accent = "#CBA6F7", AccentHover = "#D7B9FA", EditorBg = "#161622", TerminalBg = "#13131E" },
        new() { Name = "GitHub",      IsLight = false, Bg = "#0D1117", SideBg = "#161B22", Card = "#1F242C", Hover = "#262C36", Selected = "#30363D", Border = "#30363D", Text = "#E6EDF3", Muted = "#8B949E", Accent = "#58A6FF", AccentHover = "#79B8FF", EditorBg = "#090C10", TerminalBg = "#080B0F" },
        new() { Name = "One Dark",    IsLight = false, Bg = "#282C34", SideBg = "#21252B", Card = "#2F343E", Hover = "#383E4A", Selected = "#404754", Border = "#3E4451", Text = "#ABB2BF", Muted = "#7D8596", Accent = "#61AFEF", AccentHover = "#7ABDF3", EditorBg = "#1E2228", TerminalBg = "#1B1E24" },
        new() { Name = "Tokyo Night", IsLight = false, Bg = "#1A1B26", SideBg = "#16161E", Card = "#24283B", Hover = "#292E42", Selected = "#343B58", Border = "#2F3549", Text = "#C0CAF5", Muted = "#787C99", Accent = "#7AA2F7", AccentHover = "#8FB3FA", EditorBg = "#14151E", TerminalBg = "#11121A" },
    };

    public static ThemePreset Current { get; private set; } = BuiltInPresets[0];
    public static AppearanceSettings CurrentAppearance { get; private set; } = new();

    public static IReadOnlyList<string> AllThemeNames() =>
        new[] { "Dark", "Light", "System", "Dracula", "Nord", "Catppuccin", "GitHub", "One Dark", "Tokyo Night", "Custom" };

    public static bool IsSystemLight()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
            return key?.GetValue("AppsUseLightTheme") is int v && v == 1;
        }
        catch { return false; }
    }

    public static ThemePreset Resolve(AppearanceSettings ap)
    {
        ap ??= new();
        ThemePreset basePreset;
        if (string.Equals(ap.ThemeName, "System", StringComparison.OrdinalIgnoreCase))
            basePreset = BuiltInPresets.First(p => p.Name == (IsSystemLight() ? "Light" : "Dark"));
        else if (string.Equals(ap.ThemeName, "Custom", StringComparison.OrdinalIgnoreCase) && ap.CustomTheme != null)
            basePreset = ap.CustomTheme;
        else
            basePreset = BuiltInPresets.FirstOrDefault(p => string.Equals(p.Name, ap.ThemeName, StringComparison.OrdinalIgnoreCase)) ?? BuiltInPresets[0];

        var resolved = new ThemePreset
        {
            Name = basePreset.Name,
            IsLight = basePreset.IsLight,
            Bg = !string.IsNullOrWhiteSpace(ap.CustomUiBg) ? ap.CustomUiBg : basePreset.Bg,
            SideBg = basePreset.SideBg,
            Card = basePreset.Card,
            Hover = basePreset.Hover,
            Selected = basePreset.Selected,
            Border = basePreset.Border,
            Text = basePreset.Text,
            Muted = basePreset.Muted,
            Accent = !string.IsNullOrWhiteSpace(ap.AccentColor) ? ap.AccentColor : basePreset.Accent,
            AccentHover = !string.IsNullOrWhiteSpace(ap.AccentColor) ? ap.AccentColor : basePreset.AccentHover,
            EditorBg = !string.IsNullOrWhiteSpace(ap.CustomEditorBg) ? ap.CustomEditorBg : basePreset.EditorBg,
            TerminalBg = basePreset.TerminalBg,
        };
        return resolved;
    }

    static SolidColorBrush SafeBrush(string hex, string fallback)
    {
        try { return (SolidColorBrush)new BrushConverter().ConvertFromString(hex)!; }
        catch { return (SolidColorBrush)new BrushConverter().ConvertFromString(fallback)!; }
    }

    public static void Apply(AppSettings settings)
    {
        if (settings == null) return;
        CurrentAppearance = settings.Appearance ?? new();
        var t = Resolve(CurrentAppearance);
        Current = t;
        Anim.Enabled = CurrentAppearance.EnableAnimations;

        var res = Application.Current?.Resources;
        if (res != null)
        {
            res["Bg"] = SafeBrush(t.Bg, "#191919");
            res["SideBg"] = SafeBrush(t.SideBg, "#1E1E1E");
            res["Card"] = SafeBrush(t.Card, "#262626");
            res["Hover"] = SafeBrush(t.Hover, "#2C2C2C");
            res["Selected"] = SafeBrush(t.Selected, "#333333");
            res["Border"] = SafeBrush(t.Border, "#333333");
            res["Text"] = SafeBrush(t.Text, "#E6E6E6");
            res["Muted"] = SafeBrush(t.Muted, "#8F8F8F");
            res["Accent"] = SafeBrush(t.Accent, "#D97757");
            res["AccentHover"] = SafeBrush(t.AccentHover, "#E58A6B");
            res["EditorBg"] = SafeBrush(t.EditorBg, "#141414");
            res["TerminalBg"] = SafeBrush(t.TerminalBg, "#121212");

            double r = CurrentAppearance.SquaredCorners ? 2 : 8;
            double rLarge = CurrentAppearance.SquaredCorners ? 3 : 12;
            res["AppCornerRadius"] = new CornerRadius(r);
            res["CardCornerRadius"] = new CornerRadius(rLarge);
            res["UiFont"] = new FontFamily(string.IsNullOrWhiteSpace(CurrentAppearance.UiFontFamily) ? "Segoe UI" : CurrentAppearance.UiFontFamily);
            res["UiFontSize"] = Math.Clamp(CurrentAppearance.UiFontSize, 11, 20);
        }

        Theme.RefreshBrushes(t);

        if (Application.Current != null)
        {
            foreach (Window w in Application.Current.Windows)
            {
                try
                {
                    w.Opacity = Math.Clamp(CurrentAppearance.WindowOpacity, 0.75, 1.0);
                    w.FontFamily = new FontFamily(string.IsNullOrWhiteSpace(CurrentAppearance.UiFontFamily) ? "Segoe UI" : CurrentAppearance.UiFontFamily);
                    w.FontSize = Math.Clamp(CurrentAppearance.UiFontSize, 11, 20);
                    Theme.DarkTitleBar(w, !t.IsLight);
                }
                catch { }
            }
        }

        ThemeChanged?.Invoke();
    }
}
