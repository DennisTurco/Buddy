using System.ComponentModel;
using System.Globalization;
using System.Text.RegularExpressions;
using Avalonia.Media;
using Buddy.Core.Vault;

namespace Buddy.App.Project;

/// <summary>
/// A card of a generic page (your pages, Decisioni, Glossario, PR, Settimana, Costi): title, chips, markdown body.
/// <paramref name="Target"/> is the note opened by a click (or an http link, opened in the browser).
/// </summary>
public sealed record PageCard(string Title, string? Subtitle, IReadOnlyList<Chip> Chips, string? Markdown, string? Target, string? Accent = null)
{
    /// <summary>Buttons on the card itself (a call's actions and open points): each sends its request to Claude.</summary>
    public IReadOnlyList<PageCardAction> Actions { get; init; } = [];

    public bool HasActions => Actions.Count > 0;

    /// <summary>Nothing to show (a day with nothing registered): drawn a step back.</summary>
    public bool IsQuiet { get; init; }

    public bool HasSubtitle => !string.IsNullOrWhiteSpace(Subtitle);

    public bool HasChips => Chips.Count > 0;

    public bool HasMarkdown => !string.IsNullOrWhiteSpace(Markdown);

    public bool HasTarget => Target is not null;

    public Avalonia.Media.IBrush AccentBrush => Accent is { } color
        ? new Avalonia.Media.SolidColorBrush(Avalonia.Media.Color.Parse(color))
        : Avalonia.Media.Brushes.Transparent;
}

/// <summary>A button on a page's card: its label (with an emoji drawn as icon), the full text as tooltip, the request to Claude.</summary>
public sealed record PageCardAction(string Label, string Tip, string Request)
{
    /// <summary>An action the board runs itself instead of asking Claude (e.g. "said:done:Registro.md#12").</summary>
    public string? Local { get; init; }
}

/// <summary>A button in a page's tool bar: what it says and the action it runs.</summary>
public sealed record PageButton(string Label, string Action, string? Tip = null);

/// <summary>What a generic page shows: a line under the title, an optional markdown header (tables), the cards.</summary>
public sealed record PageContent(string Subtitle, string? Header, IReadOnlyList<PageCard> Cards, IReadOnlyList<PageButton> Buttons, string Empty)
{
    /// <summary>Panels with charts, between the header and the cards (Il mio profilo).</summary>
    public IReadOnlyList<Avalonia.Controls.Control> Charts { get; init; } = [];

    /// <summary>The charts above the header instead of under it (Costi: the picture first, the tables after).</summary>
    public bool ChartsFirst { get; init; }
}

/// <summary>A result of the Ctrl+K box: what it is, and what Enter does with it.</summary>
public sealed record PaletteItem(string Icon, string Title, string? Subtitle, string Kind, Action Open, int Score)
{
    public bool HasSubtitle => !string.IsNullOrWhiteSpace(Subtitle);
}
