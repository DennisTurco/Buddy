namespace Buddy.Core;

public sealed class AppearanceSettings
{
    /// <summary>The character's name, shown in the bubble header and the tooltip: Bruce, the greyhound, unless changed.</summary>
    public string Name { get; set; } = "Bruce";

    public string FontFamily { get; set; } = "Segoe UI";
    public double FontSize { get; set; } = 13;

    /// <summary>Zoom of the chat's messages (Ctrl+ / Ctrl- / Ctrl+0 in the bubble), 1 = as designed.</summary>
    public double ChatZoom { get; set; } = 1;

    public ThemeColors Theme { get; set; } = ThemeColors.Light();

    /// <summary>
    /// The app's icon (windows, tray, board header): "levriero", a greyhound's face drawn like an illustration,
    /// "moderno", the vector speech bubble, or "pixel", the face of the pixel-art character. The character on the desk
    /// is the same either way.
    /// </summary>
    public string Logo { get; set; } = "levriero";

    /// <summary>Colour sets saved by the user from Impostazioni → Aspetto, next to the built-in ones (<see cref="ThemeColors.BuiltIn"/>).</summary>
    public List<NamedTheme> CustomThemes { get; set; } = [];

    /// <summary>
    /// With the system in dark mode the windows use <see cref="DarkThemeName"/> instead of <see cref="Theme"/>, and switch
    /// back when it turns light again, while running. <see cref="Theme"/> stays the one chosen for the light mode.
    /// </summary>
    public bool FollowSystemTheme { get; set; }

    /// <summary>The theme (built-in or saved) used while the system is dark, with <see cref="FollowSystemTheme"/>.</summary>
    public string DarkThemeName { get; set; } = "Scuro";

    /// <summary>The colours to draw with: the dark theme when following a dark system, the chosen one otherwise.</summary>
    public ThemeColors Effective(bool systemIsDark)
    {
        if (!FollowSystemTheme || !systemIsDark)
        {
            return Theme;
        }

        return ThemeColors.BuiltIn.FirstOrDefault(t => string.Equals(t.Name, DarkThemeName, StringComparison.OrdinalIgnoreCase)).Create?.Invoke()
               ?? CustomThemes.FirstOrDefault(t => string.Equals(t.Name, DarkThemeName, StringComparison.OrdinalIgnoreCase))?.Colors
               ?? ThemeColors.Dark();
    }
}

/// <summary>A colour set with a name: a built-in theme or one saved by the user.</summary>
public sealed class NamedTheme
{
    public string Name { get; set; } = "";

    public ThemeColors Colors { get; set; } = new();
}

/// <summary>Bubble colours as #RRGGBB strings.</summary>
public sealed class ThemeColors
{
    public string Background { get; set; } = "";
    public string Border { get; set; } = "";
    public string Text { get; set; } = "";
    public string MutedText { get; set; } = "";
    public string UserBubble { get; set; } = "";
    public string LocalBubble { get; set; } = "";
    public string LocalAccent { get; set; } = "";
    public string ClaudeBubble { get; set; } = "";
    public string ClaudeAccent { get; set; } = "";
    public string Input { get; set; } = "";
    public string MentorBubble { get; set; } = "";
    public string MentorAccent { get; set; } = "";

    public static ThemeColors Light() => new()
    {
        Background = "#FFFDF7",
        Border = "#241F36",
        Text = "#241F36",
        MutedText = "#6B6680",
        UserBubble = "#E9E6F2",
        LocalBubble = "#E3F6EC",
        LocalAccent = "#7FD1AE",
        ClaudeBubble = "#EFE8FF",
        ClaudeAccent = "#B99BF5",
        Input = "#FFFFFF",
        MentorBubble = "#FFF4DC",
        MentorAccent = "#F2B544",
    };

    /// <summary>The built-in themes, in the order they are offered.</summary>
    public static IReadOnlyList<(string Name, Func<ThemeColors> Create)> BuiltIn { get; } =
    [
        ("Chiaro", Light),
        ("Scuro", Dark),
        ("Notte blu", NightBlue),
        ("Foresta", Forest),
        ("Smeraldo", Emerald),
        ("Tramonto", Sunset),
        ("Alto contrasto", HighContrast),
    ];

    public ThemeColors Clone() => (ThemeColors)MemberwiseClone();

    /// <summary>Same colours, ignoring case and spaces: tells which theme the current colours come from.</summary>
    public bool SameAs(ThemeColors other) =>
        typeof(ThemeColors).GetProperties().Where(p => p.PropertyType == typeof(string))
            .All(p => string.Equals(((string?)p.GetValue(this))?.Trim(), ((string?)p.GetValue(other))?.Trim(), StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// For low vision or a bright room: black, white and saturated accents, every text above 7:1 against its bubble
    /// (WCAG AAA), muted text included.
    /// </summary>
    public static ThemeColors HighContrast() => new()
    {
        Background = "#000000",
        Border = "#FFFFFF",
        Text = "#FFFFFF",
        MutedText = "#D0D0D0",
        UserBubble = "#1A1A1A",
        LocalBubble = "#002B1F",
        LocalAccent = "#3DFFB5",
        ClaudeBubble = "#14143A",
        ClaudeAccent = "#9DB4FF",
        Input = "#0D0D0D",
        MentorBubble = "#2E2400",
        MentorAccent = "#FFD84D",
    };

    public static ThemeColors NightBlue() => new()
    {
        Background = "#141B2D",
        Border = "#6B7A99",
        Text = "#E6ECF7",
        MutedText = "#97A3BA",
        UserBubble = "#26324D",
        LocalBubble = "#173A36",
        LocalAccent = "#5ED3B8",
        ClaudeBubble = "#2B2E5C",
        ClaudeAccent = "#8EA8FF",
        Input = "#1C2540",
        MentorBubble = "#3A3220",
        MentorAccent = "#F2C14E",
    };

    public static ThemeColors Forest() => new()
    {
        Background = "#18221C",
        Border = "#7E9A86",
        Text = "#E7F0E9",
        MutedText = "#9DB3A3",
        UserBubble = "#2A3A30",
        LocalBubble = "#1E3F2E",
        LocalAccent = "#86D6A0",
        ClaudeBubble = "#33304A",
        ClaudeAccent = "#C3A6F2",
        Input = "#202C25",
        MentorBubble = "#3B3520",
        MentorAccent = "#E8C15A",
    };

    /// <summary>
    /// Green through and through, and dark: a forest-green paper (not black), brighter greens for the bubbles and the
    /// text box, green borders and secondary text, a vivid emerald-lime accent (buttons, links, focus), lime for the
    /// local model and a green-gold for the mentor. Foresta is the quiet grey-green one, with violet.
    /// </summary>
    public static ThemeColors Emerald() => new()
    {
        Background = "#123A28",
        Border = "#7CC79C",
        Text = "#F0FFF5",
        MutedText = "#A9DABD",
        UserBubble = "#1D5A3D",
        LocalBubble = "#235C2C",
        LocalAccent = "#B5E655",
        ClaudeBubble = "#175843",
        ClaudeAccent = "#4ADE80",
        Input = "#18493A",
        MentorBubble = "#47481C",
        MentorAccent = "#E3D55A",
    };

    public static ThemeColors Sunset() => new()
    {
        Background = "#FFF6EE",
        Border = "#3A2A2A",
        Text = "#3A2A2A",
        MutedText = "#7A5F57",
        UserBubble = "#F5E3D8",
        LocalBubble = "#E4F4E6",
        LocalAccent = "#6CC28C",
        ClaudeBubble = "#F7E4F0",
        ClaudeAccent = "#D98BB8",
        Input = "#FFFFFF",
        MentorBubble = "#FFEBC7",
        MentorAccent = "#F0A33A",
    };

    public static ThemeColors Dark() => new()
    {
        Background = "#1F1C2C",
        Border = "#8A84A3",
        Text = "#ECE9F5",
        MutedText = "#A29DB8",
        UserBubble = "#3A3550",
        LocalBubble = "#1F3B31",
        LocalAccent = "#7FD1AE",
        ClaudeBubble = "#352B52",
        ClaudeAccent = "#B99BF5",
        Input = "#2A2639",
        MentorBubble = "#3D3320",
        MentorAccent = "#F2B544",
    };
}
