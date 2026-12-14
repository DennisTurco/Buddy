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

    /// <summary>A click opens the card in the side panel (whole text, its buttons, its task, its note) instead of its note.</summary>
    public bool OpensPanel { get; init; }

    /// <summary>The task the card is about (a decision's), opened from the side panel.</summary>
    public string? TaskId { get; init; }

    public bool HasTaskId => TaskId is not null;

    /// <summary>The panel's text when longer than the card's (a call's whole summary, its decisions and open points).</summary>
    public string? PanelMarkdown { get; init; }

    public string? PanelText => PanelMarkdown ?? Markdown;

    public bool HasPanelText => !string.IsNullOrWhiteSpace(PanelText);

    /// <summary>Boxes to tick from the panel (a call's actions), written back in the note.</summary>
    public IReadOnlyList<PanelCheck> Checks { get; init; } = [];

    public bool HasChecks => Checks.Count > 0;

    /// <summary>The target is a note of the vault (not a page, a project, a link): the panel offers to open it.</summary>
    public bool HasNote => Target is { } t && t.EndsWith(".md", StringComparison.OrdinalIgnoreCase);

    /// <summary>Nothing to show (a day with nothing registered): drawn a step back.</summary>
    public bool IsQuiet { get; init; }

    public bool HasSubtitle => !string.IsNullOrWhiteSpace(Subtitle);

    public bool HasChips => Chips.Count > 0;

    public bool HasMarkdown => !string.IsNullOrWhiteSpace(Markdown);

    /// <summary>A text too long for the card: cut with "Mostra tutto" (lists and paragraphs counted roughly).</summary>
    public bool IsLong => Markdown is { } text && text.Length + 60 * text.Count(c => c == '\n') > 900;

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

/// <summary>The culture of the dates the window shows ("16 ott"), whatever the system's.</summary>
public static class Cultures
{
    public static CultureInfo Italian { get; } = CultureInfo.GetCultureInfo("it-IT");
}

/// <summary>A month of the Archivio: "dic 2026 · 12", its totals in the tooltip; a click shows only that month.</summary>
public sealed record MonthChip(string Key, string Label, string Tip, bool IsSelected);

/// <summary>A "- [ ]" line of a note shown in the side panel: ticking it writes the box (<see cref="VaultWriter.SetCheckbox"/>).</summary>
public sealed record PanelCheck(string Text, bool Done, string Path, int Index, string Raw);

/// <summary>One line of a card's "Fatto quando", ticked when it starts with "✓ ".</summary>
public sealed record DoneWhenStep(int Index, string Text, bool Done);
