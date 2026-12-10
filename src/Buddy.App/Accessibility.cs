using System.Globalization;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Interactivity;

namespace Buddy.App;

/// <summary>
/// Names for screen readers: many buttons show only an icon or an emoji ("↻", "🙈", a drawn arrow), which a reader
/// announces as "button" or reads as a symbol. Each button without its own name gets its tooltip as name, or its text
/// without the emoji. Registered once for every button of every window.
/// </summary>
internal static class Accessibility
{
    public static void Register() =>
        Control.LoadedEvent.AddClassHandler<Button>((button, _) => Name(button), RoutingStrategies.Direct);

    private static void Name(Button button)
    {
        if (!string.IsNullOrWhiteSpace(AutomationProperties.GetName(button)))
        {
            return;
        }

        var text = button.Content as string;
        var words = text is null ? "" : Words(text);
        var name = words.Length > 0 && words.Any(char.IsLetter) ? words
            : ToolTip.GetTip(button) as string is { Length: > 0 } tip ? tip
            : words;
        if (name.Length > 0)
        {
            AutomationProperties.SetName(button, name);
        }
    }

    /// <summary>"🙈 Nascondi" → "Nascondi": symbols and emoji out, letters, digits and punctuation kept.</summary>
    internal static string Words(string text) =>
        new string(text.Where(c => char.GetUnicodeCategory(c) is not (UnicodeCategory.OtherSymbol or UnicodeCategory.Surrogate
            or UnicodeCategory.NonSpacingMark or UnicodeCategory.Format or UnicodeCategory.MathSymbol)).ToArray()).Trim();
}
