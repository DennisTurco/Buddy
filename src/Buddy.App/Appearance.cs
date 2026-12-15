using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Styling;
using Buddy.Core;

namespace Buddy.App;

/// <summary>
/// The Appearance settings (colours, font) applied to a window: they replace the theme brushes of Theme.axaml in the
/// window's resources, so its templates pick them up through DynamicResource.
/// </summary>
internal static class Appearance
{
    /// <summary>The desktop is in dark mode (set at startup and when it changes; see <see cref="FollowSystem"/>).</summary>
    public static bool SystemIsDark { get; private set; }

    public static void Apply(Window window, AppearanceSettings appearance, bool font = true)
    {
        var theme = appearance.Effective(SystemIsDark);
        var defaults = ThemeColors.Light();
        void Brush(string key, string value, string fallback) =>
            window.Resources[key] = new SolidColorBrush(Pet.PetSprites.ParseColor(value, Color.Parse(fallback)));

        Brush("Paper", theme.Background, defaults.Background);
        Brush("Frame", theme.Border, defaults.Border);
        Brush("Ink", theme.Text, defaults.Text);
        Brush("Muted", theme.MutedText, defaults.MutedText);
        Brush("UserBubble", theme.UserBubble, defaults.UserBubble);
        Brush("LocalBubble", theme.LocalBubble, defaults.LocalBubble);
        Brush("LocalAccent", theme.LocalAccent, defaults.LocalAccent);
        Brush("ClaudeBubble", theme.ClaudeBubble, defaults.ClaudeBubble);
        Brush("ClaudeAccent", theme.ClaudeAccent, defaults.ClaudeAccent);
        Brush("InputBack", theme.Input, defaults.Input);
        Brush("MentorBubble", theme.MentorBubble, defaults.MentorBubble);
        Brush("MentorAccent", theme.MentorAccent, defaults.MentorAccent);

        // Derived for markdown: code background = a touch of ink over the paper, links = the Claude accent pulled
        // towards the ink until it reads well (on a light paper the pastel accent alone is too faint).
        var paper = ((SolidColorBrush)window.Resources["Paper"]!).Color;
        var ink = ((SolidColorBrush)window.Resources["Ink"]!).Color;
        var accent = ((SolidColorBrush)window.Resources["ClaudeAccent"]!).Color;
        window.Resources["CodeBack"] = new SolidColorBrush(Mix(paper, ink, 0.12));

        // Claude's permission and question box: a touch of the mentor's amber over the paper, light or dark alike.
        var amber = ((SolidColorBrush)window.Resources["MentorAccent"]!).Color;
        window.Resources["PermissionBack"] = new SolidColorBrush(Mix(paper, amber, 0.18));
        window.Resources["PermissionBorder"] = new SolidColorBrush(amber);

        // Inline code: the same look as a see-through ink, because the markdown viewer paints it over the selection
        // highlight; an opaque background hid the selected `code` while copying.
        // In the manner of Notion: a warm grey wash and a coral ink (lighter on a dark paper, where the light one
        // would be too dark to read).
        var darkPaper = Luminance(paper) < 0.5;
        var warmGrey = Color.FromRgb(135, 131, 120);
        window.Resources["InlineCodeBack"] = new SolidColorBrush(SeeThrough(warmGrey, darkPaper ? 0.26 : 0.15));
        window.Resources["InlineCodeBackSoft"] = new SolidColorBrush(SeeThrough(warmGrey, darkPaper ? 0.16 : 0.09));
        window.Resources["InlineCodeInk"] = new SolidColorBrush(Color.Parse(darkPaper ? "#FF7B72" : "#EB5757"));
        window.Resources["Divider"] = new SolidColorBrush(SeeThrough(ink, 0.12));
        // The selected card: a ring in the accent and a soft glow of it around.
        window.Resources["SelectionRing"] = new BoxShadows(new BoxShadow { Spread = 1.5, Color = accent },
            [new BoxShadow { OffsetY = 6, Blur = 20, Spread = -4, Color = Color.FromArgb(Luminance(paper) < 0.5 ? (byte)110 : (byte)80, accent.R, accent.G, accent.B) }]);
        window.Resources["LinkInk"] = new SolidColorBrush(Luminance(paper) < 0.5 ? accent : Mix(accent, ink, 0.45));

        // Code colours readable on the paper: One Dark on a dark one, One Light on a light one.
        var dark = Luminance(paper) < 0.5;
        Tokens(window, paper, ink, accent, dark);
        foreach (var (key, light, night) in new[]
                 {
                     ("SynKeyword", "#A626A4", "#C678DD"), ("SynString", "#3E8E3C", "#98C379"), ("SynComment", "#8A8798", "#7F848E"),
                     ("SynNumber", "#B76B01", "#D19A66"), ("SynType", "#2F6BD9", "#61AFEF"), ("SynTag", "#D2453A", "#E06C75"),
                 })
        {
            window.Resources[key] = new SolidColorBrush(Color.Parse(dark ? night : light));
        }

        if (font)
        {
            // A missing font (e.g. "Segoe UI" on Linux) falls back to the system default.
            if (!string.IsNullOrWhiteSpace(appearance.FontFamily))
            {
                window.FontFamily = new FontFamily($"{UiFont(appearance.FontFamily)}, {FontFamily.Default.Name}");
            }

            window.FontSize = Math.Clamp(appearance.FontSize, 9, 24);
        }

        // Text inside templates (markdown included) inherits the window's ink.
        window.Foreground = (IBrush)window.Resources["Ink"]!;
    }

    /// <summary>
    /// The neutral layer of the look, derived from any theme's paper, ink and accent so every colour set gets it:
    /// hover and pressed as a see-through ink, the selection as a tint of the accent, hairline borders, three steps of
    /// elevation (stronger on a dark paper, where light shadows vanish), the focus ring and the ink on accent fills.
    /// </summary>
    private static void Tokens(Window window, Color paper, Color ink, Color accent, bool dark)
    {
        window.Resources["Hover"] = new SolidColorBrush(SeeThrough(ink, dark ? 0.08 : 0.05));
        window.Resources["Pressed"] = new SolidColorBrush(SeeThrough(ink, dark ? 0.13 : 0.09));
        window.Resources["Selected"] = new SolidColorBrush(SeeThrough(accent, dark ? 0.20 : 0.16));
        window.Resources["Hairline"] = new SolidColorBrush(Mix(paper, ink, dark ? 0.18 : 0.13));
        window.Resources["Surface"] = new SolidColorBrush(dark ? Mix(paper, Colors.White, 0.045) : Mix(paper, Colors.White, 0.7));
        window.Resources["Canvas"] = new SolidColorBrush(dark ? Mix(paper, Colors.Black, 0.18) : Mix(paper, ink, 0.035));
        window.Resources["OnAccent"] = new SolidColorBrush(Luminance(accent) > 0.55 ? Color.Parse("#17151F") : Colors.White);
        window.Resources["AccentSoft"] = new SolidColorBrush(SeeThrough(accent, 0.12));

        // Gradients from the accent: a filled button that catches the light (lighter at the top left), and a glow
        // that fades from the top of a page or of the chat into the paper.
        var lift = Mix(accent, Colors.White, dark ? 0.22 : 0.28);
        window.Resources["AccentGradient"] = new LinearGradientBrush
        {
            StartPoint = new Avalonia.RelativePoint(0, 0, Avalonia.RelativeUnit.Relative),
            EndPoint = new Avalonia.RelativePoint(1, 1, Avalonia.RelativeUnit.Relative),
            GradientStops = { new GradientStop(lift, 0), new GradientStop(accent, 1) },
        };
        window.Resources["AccentGlow"] = new LinearGradientBrush
        {
            StartPoint = new Avalonia.RelativePoint(0, 0, Avalonia.RelativeUnit.Relative),
            EndPoint = new Avalonia.RelativePoint(0, 1, Avalonia.RelativeUnit.Relative),
            GradientStops =
            {
                new GradientStop(Color.FromArgb(dark ? (byte)34 : (byte)26, accent.R, accent.G, accent.B), 0),
                new GradientStop(Color.FromArgb(0, accent.R, accent.G, accent.B), 1),
            },
        };
        window.Resources["AccentLine"] = new LinearGradientBrush
        {
            StartPoint = new Avalonia.RelativePoint(0, 0, Avalonia.RelativeUnit.Relative),
            EndPoint = new Avalonia.RelativePoint(1, 0, Avalonia.RelativeUnit.Relative),
            GradientStops = { new GradientStop(Color.FromArgb(0, accent.R, accent.G, accent.B), 0), new GradientStop(accent, 0.5), new GradientStop(Color.FromArgb(0, accent.R, accent.G, accent.B), 1) },
        };
        window.Resources["FocusRing"] = new BoxShadows(new BoxShadow { Spread = 3, Color = Color.FromArgb(dark ? (byte)80 : (byte)64, accent.R, accent.G, accent.B) });

        static BoxShadows Shadows(params (double Y, double Blur, double Spread, byte Alpha)[] layers)
        {
            var list = layers.Select(l => new BoxShadow { OffsetY = l.Y, Blur = l.Blur, Spread = l.Spread, Color = Color.FromArgb(l.Alpha, 0, 0, 0) }).ToArray();
            return new BoxShadows(list[0], list[1..]);
        }

        window.Resources["Elevation1"] = dark ? Shadows((1, 2, 0, 90), (0, 0, 0, 0)) : Shadows((1, 2, 0, 14), (1, 3, 0, 10));
        window.Resources["Elevation2"] = dark ? Shadows((8, 20, -6, 140), (2, 4, 0, 70)) : Shadows((8, 20, -6, 38), (2, 4, 0, 14));
        window.Resources["Elevation3"] = dark ? Shadows((18, 44, -10, 170), (4, 12, 0, 90)) : Shadows((18, 44, -10, 64), (4, 12, 0, 26));
        window.Resources["BubbleShadow"] = dark ? Shadows((1, 2, 0, 60), (0, 0, 0, 0)) : Shadows((1, 2, 0, 12), (0, 0, 0, 0));
    }

    /// <summary>
    /// The default "Segoe UI" becomes Windows 11's Segoe UI Variable (drawn for reading at text sizes), with the
    /// classic one behind it on Windows 10, and the built-in Inter elsewhere. A font the user picked is kept as it is.
    /// </summary>
    internal static string UiFont(string family) =>
        !family.Trim().Equals("Segoe UI", StringComparison.OrdinalIgnoreCase) ? family
        : OperatingSystem.IsWindows() ? "Segoe UI Variable Text, Segoe UI"
        : Inter;

    /// <summary>The Inter font shipped with the app (Avalonia.Fonts.Inter): the default text font outside Windows.</summary>
    internal const string Inter = "fonts:Inter#Inter";

    /// <summary>
    /// A colour with its transparency in its alpha, not in the brush's Opacity: the hover and selection fades
    /// (BrushTransition) blend colours only, so a brush Opacity would flash the full colour for a moment.
    /// </summary>
    private static Color SeeThrough(Color color, double opacity) =>
        Color.FromArgb((byte)Math.Round(255 * opacity), color.R, color.G, color.B);

    private static Color Mix(Color from, Color to, double amount) => Color.FromRgb(
        (byte)(from.R + ((to.R - from.R) * amount)),
        (byte)(from.G + ((to.G - from.G) * amount)),
        (byte)(from.B + ((to.B - from.B) * amount)));

    private static double Luminance(Color c) => ((0.299 * c.R) + (0.587 * c.G) + (0.114 * c.B)) / 255;

    /// <summary>
    /// Fluent controls in the window's colours: its accent (selection, links, focus) is the system one, often orange on
    /// Linux, and its dark text boxes are black. Uses the chat's Claude colour, the paper for text boxes and green for
    /// ticks and progress.
    /// </summary>
    public static void ApplyControls(Window window, AppearanceSettings appearance)
    {
        var accent = Pet.PetSprites.ParseColor(appearance.Effective(SystemIsDark).ClaudeAccent, Color.Parse("#B99BF5"));
        foreach (var key in new[] { "SystemAccentColor", "SystemAccentColorDark1", "SystemAccentColorDark2", "SystemAccentColorDark3",
                     "SystemAccentColorLight1", "SystemAccentColorLight2", "SystemAccentColorLight3" })
        {
            window.Resources[key] = accent;
        }

        var paper = (IBrush)window.Resources["Paper"]!;
        foreach (var key in new[] { "TextControlBackground", "TextControlBackgroundPointerOver", "TextControlBackgroundFocused" })
        {
            window.Resources[key] = paper;
        }

        window.Resources["TextControlBorderBrushFocused"] = new SolidColorBrush(accent);

        // Sliders keep brushes made from the system accent (red on many Windows setups): the chat's accent instead.
        var accentBrush = new SolidColorBrush(accent);
        foreach (var key in new[] { "SliderThumbBackground", "SliderThumbBackgroundPointerOver", "SliderThumbBackgroundPressed",
                     "SliderTrackValueFill", "SliderTrackValueFillPointerOver", "SliderTrackValueFillPressed",
                     "RadioButtonOuterEllipseCheckedFill", "RadioButtonOuterEllipseCheckedFillPointerOver", "RadioButtonOuterEllipseCheckedFillPressed",
                     "RadioButtonOuterEllipseCheckedStroke", "RadioButtonOuterEllipseCheckedStrokePointerOver", "RadioButtonOuterEllipseCheckedStrokePressed",
                     "ToggleSwitchFillOn", "ToggleSwitchFillOnPointerOver", "ToggleSwitchFillOnPressed" })
        {
            window.Resources[key] = accentBrush;
        }
        var green = new SolidColorBrush(Color.Parse("#5FBF77"));
        foreach (var key in new[] { "CheckBoxCheckBackgroundFillChecked", "CheckBoxCheckBackgroundFillCheckedPointerOver",
                     "CheckBoxCheckBackgroundFillCheckedPressed", "CheckBoxCheckBackgroundStrokeChecked",
                     "CheckBoxCheckBackgroundStrokeCheckedPointerOver", "CheckBoxCheckBackgroundStrokeCheckedPressed",
                     "ProgressBarForeground" })
        {
            window.Resources[key] = green;
        }
    }

    /// <summary>The Appearance every form window follows: set at startup, the built-in light one until then (first run, tests).</summary>
    public static AppearanceSettings Current { get; set; } = new();

    /// <summary>
    /// A form window (settings, first run, dialogs, entry forms) in the same colours as the chat and the board: the
    /// Appearance brushes, dark or light Fluent controls to match, the accent of the chat, and the paper as background.
    /// </summary>
    public static void Form(Window window, AppearanceSettings? appearance = null)
    {
        appearance ??= Current;
        Apply(window, appearance, font: false);
        window.RequestedThemeVariant = Variant(appearance);
        ApplyControls(window, appearance);
        window.Resources["WindowBack"] = window.Resources["Paper"];
    }

    /// <summary>Dark or light Fluent controls (text boxes, tabs, lists), following the chat's background.</summary>
    public static ThemeVariant Variant(AppearanceSettings appearance)
    {
        var back = Pet.PetSprites.ParseColor(appearance.Effective(SystemIsDark).Background, Color.Parse(ThemeColors.Light().Background));
        var luminance = (0.299 * back.R + 0.587 * back.G + 0.114 * back.B) / 255;
        return luminance < 0.5 ? ThemeVariant.Dark : ThemeVariant.Light;
    }

    /// <summary>
    /// Reads the desktop's light or dark mode and, with "segui il tema del sistema", repaints the open windows when it
    /// changes (GNOME and Windows tell the app; nothing to restart). Windows opened later pick it up by themselves.
    /// </summary>
    public static void FollowSystem(Avalonia.Application app, AppearanceSettings appearance)
    {
        if (app.PlatformSettings is not { } platform)
        {
            return;
        }

        SystemIsDark = platform.GetColorValues().ThemeVariant == Avalonia.Platform.PlatformThemeVariant.Dark;
        platform.ColorValuesChanged += (_, values) =>
        {
            var dark = values.ThemeVariant == Avalonia.Platform.PlatformThemeVariant.Dark;
            if (dark == SystemIsDark)
            {
                return;
            }

            SystemIsDark = dark;
            if (!appearance.FollowSystemTheme || app.ApplicationLifetime is not Avalonia.Controls.ApplicationLifetimes.IClassicDesktopStyleApplicationLifetime desktop)
            {
                return;
            }

            Avalonia.Threading.Dispatcher.UIThread.Post(() =>
            {
                foreach (var window in desktop.Windows)
                {
                    Apply(window, appearance, font: false);
                    window.RequestedThemeVariant = Variant(appearance);
                    if (window.Resources.ContainsKey("WindowBack"))
                    {
                        ApplyControls(window, appearance);
                        window.Resources["WindowBack"] = window.Resources["Paper"];
                    }
                }
            });
        };
    }
}
