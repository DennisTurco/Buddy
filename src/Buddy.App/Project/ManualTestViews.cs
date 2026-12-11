using System.ComponentModel;
using System.Globalization;
using System.Text.RegularExpressions;
using Avalonia.Media;
using Buddy.Core.Vault;

namespace Buddy.App.Project;

/// <summary>A manual test checklist in the list: task, progress, what is left.</summary>
public sealed class ManualDocView(ManualTestDoc doc, string? taskTitle)
{
    private static readonly CultureInfo Culture = CultureInfo.GetCultureInfo("it-IT");

    public ManualTestDoc Doc { get; } = doc;

    public string Title => Doc.TaskId is { } id && taskTitle is not null ? $"{id} · {taskTitle}" : Doc.TaskId ?? Doc.Title;

    public string? TaskId => Doc.TaskId;

    public double Percent => Doc.Total == 0 ? 0 : Doc.Done * 100.0 / Doc.Total;

    public bool IsComplete => Doc.Total > 0 && Doc.Done == Doc.Total;

    public string Progress => Doc.Total == 0 ? "nessun caso"
        : IsComplete ? $"✅ tutti i {Doc.Total} casi"
        : $"{Doc.Done}/{Doc.Total} casi" + (Doc.Redo > 0 ? $" · 🔁 {Doc.Redo} da rifare" : "");

    public string Updated => Doc.Updated is { } d ? "aggiornato il " + d.ToString("d MMM yyyy", Culture) : "";
}

/// <summary>A section of a checklist: title, its own progress and its lines.</summary>
public sealed record ManualSectionView(string Title, string Progress, IReadOnlyList<object> Items)
{
    public bool HasTitle => Title.Length > 0;
}

/// <summary>Plain lines between the cases (notes, queries, rollback), shown as markdown.</summary>
public sealed record ManualTextView(string Markdown);

/// <summary>
/// One case of a checklist. Ticking it writes "- [x]" in the note through <see cref="Toggle"/>; when the write is
/// refused (the note changed meanwhile) the box goes back.
/// </summary>
public sealed class CheckView(ManualTestLine line, Func<CheckView, bool, bool> toggle) : INotifyPropertyChanged
{
    private bool _checked = line.Checked;

    public event PropertyChangedEventHandler? PropertyChanged;

    public ManualTestLine Line { get; private set; } = line;

    /// <summary>The case without markdown marks, for the check box.</summary>
    public string Text { get; } = Regex.Replace(line.Text, @"\*\*|`|~~", "");

    public bool IsRedo => Line.IsRedo;

    public bool IsStruck => Line.IsStruck;

    public Avalonia.Thickness Indent => new(Line.Indented ? 26 : 0, 1, 0, 1);

    public bool IsChecked
    {
        get => _checked;
        set
        {
            if (_checked == value)
            {
                return;
            }

            if (toggle(this, value))
            {
                _checked = value;
                Line = Line with
                {
                    Checked = value,
                    Raw = Regex.Replace(Line.Raw, @"\[[ xX]\]", value ? "[x]" : "[ ]", RegexOptions.None, TimeSpan.FromSeconds(1)),
                };
            }

            // Notify in both cases: a refused write puts the box back.
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsChecked)));
        }
    }
}

/// <summary>A saved browser script from the "Test web" note.</summary>
public sealed record ScriptView(WebTestScript Script)
{
    public string RunTip => $"Lancia «{WebTestRun.CommandOf(Script)}» nella cartella degli script, senza Claude";

    private static readonly CultureInfo Culture = CultureInfo.GetCultureInfo("it-IT");

    public string Name => Script.Name;

    /// <summary>What the script covers, plus any remark written after the outcome ("Nota: …").</summary>
    public string? Covers => string.Join("\n", new[] { Script.Covers, Remark }.Where(t => !string.IsNullOrWhiteSpace(t))).Replace("`", "");

    public bool HasCovers => !string.IsNullOrWhiteSpace(Covers);

    /// <summary>The same text as markdown (bold, code, [[links]]), one paragraph per part.</summary>
    public string CoversMarkdown => NoteLinks.ToMarkdown(string.Join("\n\n",
        new[] { Script.Covers, Remark }.Where(t => !string.IsNullOrWhiteSpace(t))));

    /// <summary>"(2/2, senza invio)" from "(2/2, senza invio). Nota: …": the short outcome for the chip.</summary>
    private string? Outcome => Script.Outcome is { } o && o.StartsWith('(') && o.IndexOf(')') is > 0 and var end ? o[..(end + 1)] : Script.Outcome is { Length: <= 30 } shortOne ? shortOne : null;

    private string? Remark => Script.Outcome is { } o && Outcome is { } shown && o.Length > shown.Length ? o[shown.Length..].Trim(' ', '.', '·') : Outcome is null ? Script.Outcome : null;

    public IReadOnlyList<Chip> Chips => new[]
        {
            Script.LastRun is { } run
                ? new Chip($"{(Script.Passed == false ? "❌" : Script.Passed == true ? "✅" : "▶")} {run.ToString("d MMM yyyy", Culture)}"
                           + (Outcome is { } o ? $" {o}" : ""), Script.Passed == false ? ChipKind.Hot : Script.Passed == true ? ChipKind.Good : ChipKind.Plain)
                : null,
            Script.Path is { } path ? new Chip($"📄 {path}", ChipKind.Plain) : null,
            Script.Command is { } command ? new Chip($"▶ {command}", ChipKind.Plain) : null,
        }
        .OfType<Chip>()
        .ToList();
}

/// <summary>The screenshots of one task's browser test.</summary>
public sealed record ShotGroupView(string Title, IReadOnlyList<ShotView> Shots);

public sealed record ShotView(WebTestScreenshot Shot, Avalonia.Media.Imaging.Bitmap? Thumbnail)
{
    public string Caption => Shot.Step is { } step ? $"{step} · {Shot.Caption}" : Shot.Caption;

    public string Tip => $"{Path.GetFileName(Shot.FullPath)} — click per aprirla";
}
