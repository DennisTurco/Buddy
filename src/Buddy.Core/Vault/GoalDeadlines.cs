using System.Globalization;
using System.Text.RegularExpressions;

namespace Buddy.Core.Vault;

/// <summary>Where a goal stands against its date: no date, on track, at risk, past its date, reached.</summary>
public enum GoalPace
{
    None,
    OnTrack,
    AtRisk,
    Late,
    Reached,
}

/// <summary>
/// The date a goal is due, read from how it is written ("entro il 15/01/2027", "entro 2027-03-31", "entro fine marzo
/// 2027", "nel 2027"), and whether the work keeps up with it. The rule is plain on purpose, so the chip can say why:
/// at risk when the date is close (<see cref="WarnDays"/>) and less than three quarters of the tasks are closed, or
/// when it is a quarter away and nothing has been planned for it yet.
/// </summary>
public static partial class GoalDeadlines
{
    /// <summary>Days before its date a goal not nearly done becomes "a rischio".</summary>
    public const int WarnDays = 45;

    /// <summary>Days before its date a goal without any task becomes "a rischio".</summary>
    public const int EmptyWarnDays = 90;

    private static readonly string[] Months =
        ["gennaio", "febbraio", "marzo", "aprile", "maggio", "giugno", "luglio", "agosto", "settembre", "ottobre", "novembre", "dicembre"];

    /// <summary>The goal's date from its name and description; null when it has none.</summary>
    public static DateOnly? Of(Goal goal) => Parse($"{goal.Name} {goal.Description}");

    public static DateOnly? Parse(string text)
    {
        // What is in brackets is a remark, not the goal's date: "12 licenze (nel 2026 erano 4)".
        text = Regex.Replace(text, @"\([^)]*\)", " ");
        if (DayMonthYear().Match(text) is { Success: true } dmy
            && DateOnly.TryParseExact($"{int.Parse(dmy.Groups["d"].Value, CultureInfo.InvariantCulture):00}/{int.Parse(dmy.Groups["m"].Value, CultureInfo.InvariantCulture):00}/{dmy.Groups["y"].Value}",
                "dd/MM/yyyy", CultureInfo.InvariantCulture, DateTimeStyles.None, out var day))
        {
            return day;
        }

        if (Iso().Match(text) is { Success: true } iso && DateOnly.TryParseExact(iso.Value, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var isoDay))
        {
            return isoDay;
        }

        if (MonthYear().Match(text) is { Success: true } my)
        {
            var month = Array.IndexOf(Months, my.Groups["m"].Value.ToLowerInvariant()) + 1;
            var year = int.Parse(my.Groups["y"].Value, CultureInfo.InvariantCulture);
            return new DateOnly(year, month, DateTime.DaysInMonth(year, month));
        }

        return Year().Match(text) is { Success: true } y ? new DateOnly(int.Parse(y.Groups["y"].Value, CultureInfo.InvariantCulture), 12, 31) : null;
    }

    public static GoalPace Pace(GoalProgress progress, DateOnly today)
    {
        if (Of(progress.Goal) is not { } due)
        {
            return GoalPace.None;
        }

        if (progress.Open.Count == 0 && progress.Done.Count > 0)
        {
            return GoalPace.Reached;
        }

        if (due < today)
        {
            return GoalPace.Late;
        }

        var left = due.DayNumber - today.DayNumber;
        var nothingYet = progress.Open.Count + progress.Done.Count == 0;
        return (left <= WarnDays && (progress.Percent ?? 0) < 75) || (nothingYet && left <= EmptyWarnDays) ? GoalPace.AtRisk : GoalPace.OnTrack;
    }

    /// <summary>"entro 15 gen 2027 · a rischio": the chip of a goal with a date; null without one.</summary>
    public static string? Label(GoalProgress progress, DateOnly today)
    {
        if (Of(progress.Goal) is not { } due)
        {
            return null;
        }

        var date = due.ToString("d MMM yyyy", CultureInfo.GetCultureInfo("it-IT"));
        var left = due.DayNumber - today.DayNumber;
        return Pace(progress, today) switch
        {
            GoalPace.Reached => $"entro {date} · raggiunto",
            GoalPace.Late => $"scaduto il {date}",
            GoalPace.AtRisk => $"entro {date} · a rischio ({left} giorni)",
            _ => $"entro {date}",
        };
    }

    // "15/01/2027", "15-1-2027", "15.01.2027"
    [GeneratedRegex(@"\b(?<d>\d{1,2})[/.-](?<m>\d{1,2})[/.-](?<y>20\d{2})\b")]
    private static partial Regex DayMonthYear();

    [GeneratedRegex(@"\b20\d{2}-\d{2}-\d{2}\b")]
    private static partial Regex Iso();

    // "entro fine marzo 2027", "entro marzo 2027", "a marzo 2027"
    [GeneratedRegex(@"\b(?<m>gennaio|febbraio|marzo|aprile|maggio|giugno|luglio|agosto|settembre|ottobre|novembre|dicembre)\s+(?<y>20\d{2})\b", RegexOptions.IgnoreCase)]
    private static partial Regex MonthYear();

    // "nel 2027", "entro il 2027", "entro fine 2027"
    [GeneratedRegex(@"\b(?:nel|entro(?:\s+il|\s+fine)?|per il|a fine)\s+(?<y>20\d{2})\b", RegexOptions.IgnoreCase)]
    private static partial Regex Year();
}
