using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Buddy.Core;

namespace Buddy.App.Project;

/// <summary>
/// The saved projects as menu entries, grouped by company (<see cref="ProjectGroups"/>): each company's name as a
/// heading over its projects, set in a little; the projects of no company after them, as before.
/// </summary>
internal static class ProjectMenu
{
    public static IEnumerable<Control> Items(BuddySettings settings, MenuItemToggleType toggle, Action<ProjectPreset> pick, bool clickCurrent)
    {
        var groups = ProjectGroups.Of(settings);
        var grouped = groups.Any(g => g.Company is not null);
        foreach (var group in groups)
        {
            if (group.Company is { } company)
            {
                yield return Heading(company);
            }
            else if (grouped)
            {
                yield return Heading("Altri progetti");
            }

            foreach (var preset in group.Projects)
            {
                var current = string.Equals(preset.Name, settings.ActivePreset, StringComparison.OrdinalIgnoreCase);
                var item = new MenuItem
                {
                    Header = new TextBlock { Text = preset.Name, Margin = grouped ? new Thickness(8, 0, 0, 0) : default },
                    ToggleType = toggle,
                    IsChecked = current,
                };
                ToolTip.SetTip(item, group.Company is { } of ? $"{of} · {preset.ProjectPath}" : preset.ProjectPath);
                if (clickCurrent || !current)
                {
                    item.Click += (_, _) => pick(preset);
                }

                yield return item;
            }
        }
    }

    /// <summary>A company's name over its projects: not clickable, smaller and muted.</summary>
    private static MenuItem Heading(string text)
    {
        var heading = new TextBlock { Text = text.ToUpperInvariant(), FontSize = 11, FontWeight = FontWeight.SemiBold, Opacity = 0.65, LetterSpacing = 0.6 };
        return new MenuItem { Header = heading, IsHitTestVisible = false, Focusable = false };
    }
}
