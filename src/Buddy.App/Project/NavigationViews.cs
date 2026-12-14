using System.ComponentModel;
using System.Globalization;
using System.Text.RegularExpressions;
using Avalonia.Media;
using Buddy.Core.Vault;

namespace Buddy.App.Project;

/// <summary>
/// One line of the Panoramica: a task, a commitment, a checklist… with what makes it urgent on the right. A click
/// opens <see cref="Target"/>: "task:ID" (the card on the board) or "view:key" (a page).
/// </summary>
public sealed record AttentionRow(string? Id, string Title, string Meta, string Target, IBrush Accent, bool IsLate = false)
{
    public bool HasId => Id is not null;

    /// <summary>A button on the line that settles it from here (✓ Fatto, +7 giorni, Sentita); null: none.</summary>
    public string? Quick { get; init; }

    /// <summary>What the button does: "said:" + entry key, "review:" + card, "heard:" + person.</summary>
    public string QuickKey { get; init; } = "";

    public string? QuickTip { get; init; }

    public bool HasQuick => Quick is not null;

    /// <summary>A task's card in a few lines (column, priority, deadline, Fatto quando), shown on hover; else the title.</summary>
    public string? Preview { get; init; }

    public string Tip => Preview ?? Title;
}

/// <summary>A reason to look at something today, with its first lines; "+ altri N" opens <see cref="MoreTarget"/>.</summary>
public sealed record AttentionGroup(string Title, IBrush Accent, IReadOnlyList<AttentionRow> Rows, int Total, string MoreTarget)
{
    public const int Shown = 5;

    public string CountText => Total.ToString(CultureInfo.InvariantCulture);

    public bool HasMore => Total > Rows.Count;

    public string MoreText => $"+ altr{(Total - Rows.Count == 1 ? "o" : "i")} {Total - Rows.Count}";
}

/// <summary>One folder in the graph legend, with its colour.</summary>
public sealed record GraphLegendItem(string Folder, Avalonia.Media.IBrush Color);

/// <summary>
/// A side-bar entry: a page, or the heading of a group of pages (<see cref="IsHeader"/>) that folds and unfolds
/// them; a folded heading shows its pages' numbers in its badge.
/// </summary>
public sealed record NavItem(string Key, string Label, string Badge, bool IsHeader = false, bool IsOpen = true)
{
    public bool HasBadge => Badge.Length > 0;
    public bool IsPage => !IsHeader;
    public string Chevron => IsOpen ? "▾" : "▸";
}

/// <summary>A page in the side bar's rail (the side bar folded to its icons).</summary>
public sealed record RailItem(string Key, string Icon, string Label, string Badge, bool IsCurrent, bool StartsGroup)
{
    public bool HasBadge => Badge.Length > 0;
    public string Tip => HasBadge ? $"{Label} · {Badge}" : Label;
    public Avalonia.Thickness Margin => new(0, StartsGroup ? 10 : 0, 0, 2);
}

/// <summary>A folder's heading in the notes list: click to fold or unfold its notes.</summary>
/// <param name="Folder">The folder relative to the project ("" for the notes at the top).</param>
public sealed record NoteFolderHeader(string Folder, int Count, bool IsOpen)
{
    public string Title => Folder.Length == 0 ? "Progetto" : Folder.Replace('\\', '/').Replace("/", " / ");
    public string Chevron => IsOpen ? "▾" : "▸";
}

/// <summary>A "Stato attuale" line: label and markdown value.</summary>
public sealed record StatusView(string Label, string Value, IReadOnlySet<string>? TaskIds = null)
{
    public string Markdown => NoteLinks.LinkTasks(NoteLinks.ToMarkdown(ProjectBoard.StatusMarkdown(Value)), TaskIds ?? new HashSet<string>());
}

/// <summary>A periodic check in the Panoramica: when it last ran, what came out, whether it is time to run it again.</summary>
public sealed record PeriodicCheckView(CheckStatus Status)
{
    private static readonly CultureInfo Italian = CultureInfo.GetCultureInfo("it-IT");

    public string Title => Status.Check.Title;
    public string Description => Status.Check.Description;
    public bool CanRun => Status.Installed;
    public bool IsDue => Status.IsDue;

    /// <summary>"Mai lanciato", "12 ott · 2 problemi trovati", or why it cannot run.</summary>
    public string Last => !Status.Installed
        ? $"Skill {Status.Check.Command} non installata: Impostazioni → Comandi"
        : Status.Last is not { } run
            ? "Mai lanciato"
            : $"Ultimo: {run.Date.ToString("d MMM yyyy", Italian)}" + (run.Outcome.Length > 0 ? $" · {run.Outcome}" : "");

    /// <summary>"Da rifare", "Da fare", or nothing while it is recent.</summary>
    public string Badge => !IsDue ? "" : Status.Last is null ? "Da fare" : "Da rifare";

    public string Tip => $"{Status.Check.Command} · consigliato ogni {Status.Check.EveryDays} giorni"
                         + (Status.DueOn is { } due && !IsDue ? $" (il prossimo dal {due.ToString("d MMM", Italian)})" : "");
}

/// <summary>A vault note in the notes list.</summary>
public sealed record NoteView(VaultNote Note, string? Root = null)
{
    public string Title => Note.Title;

    public string Folder => Path.GetDirectoryName(Note.RelativePath) is { Length: > 0 } folder ? folder : "";

    public bool HasFolder => Folder.Length > 0;

    /// <summary>The note for the viewer: no front matter, Obsidian links turned into clickable ones.</summary>
    public string Markdown => NoteLinks.ToMarkdown(StripFrontMatter(Note.Content), FullFolder, Root);

    /// <summary>The note's folder on disk, where its images are; null without a project folder.</summary>
    public string? FullFolder => Root is null ? null : Path.GetDirectoryName(Path.Combine(Root, Note.RelativePath));

    internal static string StripFrontMatter(string content)
    {
        var text = content.Replace("\r\n", "\n");
        if (!text.StartsWith("---\n", StringComparison.Ordinal))
        {
            return text;
        }

        var end = text.IndexOf("\n---", 4, StringComparison.Ordinal);
        return end < 0 ? text : text[(end + 4)..].TrimStart('-', '\n');
    }
}

/// <summary>A line of the overview's strategy panel: a decision (with its date and reason) or an open point.</summary>
public sealed record StrategyLine(string Text, string? Sub = null)
{
    public bool HasSub => !string.IsNullOrWhiteSpace(Sub);
}
