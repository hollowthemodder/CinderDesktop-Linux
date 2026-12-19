using System.Diagnostics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Shapes;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;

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
        // 1. xdg-desktop-portal (works across GNOME, KDE, Sway, Hyprland, etc.)
        try
        {
            var psi = new ProcessStartInfo("gdbus",
                "call --session --dest org.freedesktop.portal.Desktop --object-path /org/freedesktop/portal/desktop --method org.freedesktop.portal.Settings.Read org.freedesktop.appearance color-scheme")
            {
                RedirectStandardOutput = true, UseShellExecute = false, CreateNoWindow = true
            };
            using var p = Process.Start(psi);
            if (p != null)
            {
                var outStr = p.StandardOutput.ReadToEnd();
                p.WaitForExit(400);
                // 1 = prefer dark, 2 = prefer light, 0 = no preference
                if (outStr.Contains("uint32 2", StringComparison.OrdinalIgnoreCase)) return true;
                if (outStr.Contains("uint32 1", StringComparison.OrdinalIgnoreCase)) return false;
            }
        }
        catch { }

        // 2. GNOME gsettings
        try
        {
            var psi = new ProcessStartInfo("gsettings", "get org.gnome.desktop.interface color-scheme")
            {
                RedirectStandardOutput = true, UseShellExecute = false, CreateNoWindow = true
            };
            using var p = Process.Start(psi);
            if (p != null)
            {
                var outStr = p.StandardOutput.ReadToEnd();
                p.WaitForExit(400);
                if (outStr.Contains("prefer-light", StringComparison.OrdinalIgnoreCase))
                    return true;
                if (outStr.Contains("prefer-dark", StringComparison.OrdinalIgnoreCase))
                    return false;
            }
        }
        catch { }

        // 3. KDE Plasma kdeglobals
        try
        {
            var kdeglobals = System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "kdeglobals");
            if (File.Exists(kdeglobals))
            {
                var text = File.ReadAllText(kdeglobals);
                if (text.Contains("BreezeLight", StringComparison.OrdinalIgnoreCase)) return true;
                if (text.Contains("BreezeDark", StringComparison.OrdinalIgnoreCase)) return false;
            }
        }
        catch { }

        // 4. GTK_THEME fallback
        var gtk = Environment.GetEnvironmentVariable("GTK_THEME") ?? "";
        if (gtk.Contains("light", StringComparison.OrdinalIgnoreCase) && !gtk.Contains("dark", StringComparison.OrdinalIgnoreCase))
            return true;

        return false;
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

        return new ThemePreset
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
    }

    static SolidColorBrush SafeBrush(string hex, string fallback)
    {
        try { return new SolidColorBrush(Color.Parse(hex)); }
        catch { return new SolidColorBrush(Color.Parse(fallback)); }
    }

    static Color SafeColor(string hex, string fallback)
    {
        try { return Color.Parse(hex); }
        catch { return Color.Parse(fallback); }
    }

    public static void Apply(AppSettings settings)
    {
        if (settings == null) return;
        CurrentAppearance = settings.Appearance ?? new();
        var t = Resolve(CurrentAppearance);
        Current = t;

        var app = Application.Current;
        if (app != null)
        {
            app.RequestedThemeVariant = t.IsLight ? Avalonia.Styling.ThemeVariant.Light : Avalonia.Styling.ThemeVariant.Dark;
            var res = app.Resources;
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
            res["SystemAccentColor"] = SafeColor(t.Accent, "#D97757");

            double r = CurrentAppearance.SquaredCorners ? 2 : 8;
            double rLarge = CurrentAppearance.SquaredCorners ? 3 : 12;
            res["AppCornerRadius"] = new CornerRadius(r);
            res["CardCornerRadius"] = new CornerRadius(rLarge);

            var fontName = ResolveFont(CurrentAppearance.UiFontFamily);
            res["UiFont"] = new FontFamily(fontName);
            res["UiFontSize"] = Math.Clamp(CurrentAppearance.UiFontSize, 11, 20);
        }

        CTheme.RefreshBrushes(t);

        if (app?.ApplicationLifetime is Avalonia.Controls.ApplicationLifetimes.IClassicDesktopStyleApplicationLifetime desktop)
        {
            var fontName = ResolveFont(CurrentAppearance.UiFontFamily);
            foreach (var w in desktop.Windows)
            {
                try
                {
                    w.Opacity = Math.Clamp(CurrentAppearance.WindowOpacity, 0.75, 1.0);
                    w.FontFamily = new FontFamily(fontName);
                    w.FontSize = Math.Clamp(CurrentAppearance.UiFontSize, 11, 20);
                }
                catch { }
            }
        }

        ThemeChanged?.Invoke();
    }

    public static string ResolveFont(string pref)
    {
        if (string.IsNullOrWhiteSpace(pref) || pref.Equals("Segoe UI", StringComparison.OrdinalIgnoreCase))
            return "DejaVu Sans, Inter, Noto Sans, Liberation Sans, sans-serif";
        return pref;
    }
}

public static class CTheme
{
    public static SolidColorBrush B(string hex)
    {
        try { return new SolidColorBrush(Color.Parse(hex)); }
        catch { return new SolidColorBrush(Colors.Gray); }
    }

    public static void Bind(AvaloniaObject target, AvaloniaProperty prop, string resourceKey)
    {
        if (Application.Current is { } app)
            target.Bind(prop, app.GetResourceObservable(resourceKey));
    }

    public static IBrush Bg = B("#191919"), SideBg = B("#1E1E1E"), Card = B("#262626"), Hover = B("#2C2C2C"),
        Selected = B("#333333"), Border = B("#333333"), Text = B("#E6E6E6"), Muted = B("#8F8F8F"),
        Accent = B("#D97757"), AccentHover = B("#E58A6B"), Code = B("#141414"), EditorBg = B("#141414"),
        TerminalBg = B("#121212"), Green = B("#6FBF73"), Red = B("#E5706B"), DiffAdd = B("#1F3A27"), DiffDel = B("#47252A");

    public static readonly FontFamily Mono = new("Noto Sans Mono, DejaVu Sans Mono, monospace");

    public static void RefreshBrushes(ThemePreset t)
    {
        Bg = B(t.Bg); SideBg = B(t.SideBg); Card = B(t.Card); Hover = B(t.Hover);
        Selected = B(t.Selected); Border = B(t.Border); Text = B(t.Text); Muted = B(t.Muted);
        Accent = B(t.Accent); AccentHover = B(t.AccentHover); Code = B(t.EditorBg);
        EditorBg = B(t.EditorBg); TerminalBg = B(t.TerminalBg);
        DiffAdd = t.IsLight ? B("#D4F4DC") : B("#1F3A27");
        DiffDel = t.IsLight ? B("#FADADD") : B("#47252A");
        Green = t.IsLight ? B("#2E8540") : B("#6FBF73");
        Red = t.IsLight ? B("#C42B1C") : B("#E5706B");
    }

    static string _cachedAvatarKey = "";
    static Bitmap _cachedAvatarImg;

    public static Grid BuildAvatar(AppSettings s, double size, double fontSize)
    {
        var g = new Grid { Width = size, Height = size };
        if (s != null && !string.IsNullOrWhiteSpace(s.ProfileAvatarPath) && File.Exists(s.ProfileAvatarPath))
        {
            try
            {
                var stamp = File.GetLastWriteTimeUtc(s.ProfileAvatarPath).Ticks;
                var key = $"{s.ProfileAvatarPath}|{stamp}";
                Bitmap img = _cachedAvatarKey == key ? _cachedAvatarImg : null;
                if (img == null)
                {
                    img = new Bitmap(s.ProfileAvatarPath);
                    _cachedAvatarKey = key;
                    _cachedAvatarImg = img;
                }
                g.Children.Add(new Ellipse
                {
                    Width = size, Height = size,
                    Fill = new ImageBrush(img) { Stretch = Stretch.UniformToFill }
                });
                return g;
            }
            catch { }
        }

        IBrush fill = B(string.IsNullOrWhiteSpace(s?.ProfileColor) ? "#B14F80" : s.ProfileColor);
        var name = s?.DisplayName() ?? Environment.UserName;
        var initial = name.Length > 0 ? char.ToUpper(name[0]).ToString() : "C";
        g.Children.Add(new Ellipse { Width = size, Height = size, Fill = fill });
        g.Children.Add(new TextBlock
        {
            Text = initial, FontSize = fontSize, FontWeight = FontWeight.SemiBold,
            Foreground = Brushes.White, HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center
        });
        return g;
    }
}
