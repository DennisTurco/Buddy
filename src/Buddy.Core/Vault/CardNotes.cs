namespace Buddy.Core.Vault;

/// <summary>Short dated notes under a card ("  - 2026-12-14: sentito Gino"), added from its panel without the form.</summary>
public static class CardNotes
{
    /// <summary>The card with one more nested line at its end, dated <paramref name="day"/>.</summary>
    public static string Add(string raw, string text, DateOnly day)
    {
        var line = string.Join(' ', text.Split('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries));
        return raw.Replace("\r\n", "\n").TrimEnd('\n') + $"\n  - {day:yyyy-MM-dd}: {line}";
    }
}
