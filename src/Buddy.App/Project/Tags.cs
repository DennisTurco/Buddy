using System.ComponentModel;
using System.Globalization;
using System.Text.RegularExpressions;
using Avalonia.Media;
using Buddy.Core.Vault;

namespace Buddy.App.Project;

/// <summary>
/// Item tags ([tag:: bug] in the note): a few common ones with fixed colours; any other name gets a stable colour
/// from the same palette.
/// </summary>
public static class Tags
{
    public static readonly (string Name, string Color)[] Defaults =
    [
        ("ticket", "#8AB4F8"),
        ("feature", "#7FD1AE"),
        ("bug", "#E57373"),
        ("analisi", "#F2B544"),
        ("miglioria", "#B99BF5"),
        ("refactoring", "#A29DB8"),
        ("documentazione", "#80CBC4"),
        ("supporto", "#F48FB1"),
    ];

    private static readonly string[] Palette = ["#8AB4F8", "#7FD1AE", "#F2B544", "#B99BF5", "#80CBC4", "#F48FB1", "#FFAB91", "#C5E1A5"];

    public static IBrush Brush(string tag)
    {
        var known = Defaults.FirstOrDefault(d => d.Name.Equals(tag, StringComparison.OrdinalIgnoreCase));
        var color = known.Name is not null
            ? known.Color
            : Palette[(int)((uint)tag.ToLowerInvariant().Aggregate(17, (h, c) => (h * 31) + c) % Palette.Length)];
        return new SolidColorBrush(Color.Parse(color));
    }
}

/// <summary>A tag in the side panel's picker or the board's filter bar.</summary>
public sealed record TagOption(string Name, IBrush Brush, bool IsSelected, int Count = 0)
{
    public string Label => Count > 0 ? $"{Name} {Count}" : Name;

    /// <summary>The tag's colour at 20%: the label's background, with the name in the full colour (like GitHub's labels).</summary>
    public IBrush Tint => Brush is ISolidColorBrush solid ? new SolidColorBrush(solid.Color, 0.2) : Brush;
}
