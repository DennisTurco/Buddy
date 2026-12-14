using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Buddy.Core.Vault;

namespace Buddy.App.Project;

/// <summary>
/// The Bacheca's Calendario: the dates written on the open cards (deadline, reminder, review or waiting day) on a
/// month grid. A click opens the card; dragging an entry to another day writes the new date (Annulla takes it back).
/// </summary>
public partial class ProjectWindow
{
    /// <summary>A date on a card, as the calendar shows it: which field it is, so moving it rewrites the right one.</summary>
    internal sealed record CalendarEntry(CardView Card, string Field, string Icon, DateOnly Day);

    private int _calendarOffset;

    private CalendarEntry? _calendarDrag;

    private PointerPressedEventArgs? _calendarPress;

    private Point _calendarStart;

    /// <summary>The dates of the open cards: [scadenza::], [promemoria::] and the "fino"/"rivedere" day.</summary>
    internal IReadOnlyList<CalendarEntry> CalendarEntries() =>
        _cards.Where(c => !c.IsClosed && c.Item.Raw.Length > 0).SelectMany(c =>
        {
            var list = new List<CalendarEntry>();
            if (c.Item.Deadline is { } deadline)
            {
                list.Add(new CalendarEntry(c, "scadenza", "📅", deadline));
            }

            if (c.Item.Field(Reminders.Field) is { } text && DateOnly.TryParse(text, CultureInfo.InvariantCulture, out var remind))
            {
                list.Add(new CalendarEntry(c, Reminders.Field, "🔔", remind));
            }

            if (c.Item.Due is { } due && c.Item.Field("rivedere", "fino") is not null)
            {
                list.Add(new CalendarEntry(c, c.Item.Field("rivedere") is not null ? "rivedere" : "fino", c.Column.Key == "valutare" ? "⏰" : "⏸", due));
            }

            return list;
        }).ToList();

    private void RenderCalendar()
    {
        var today = DateOnly.FromDateTime(DateTime.Today);
        var month = new DateOnly(today.Year, today.Month, 1).AddMonths(_calendarOffset);
        CalendarTitle.Text = Italian.TextInfo.ToTitleCase(month.ToString("MMMM yyyy", Italian));
        var start = month.AddDays(-(((int)month.DayOfWeek + 6) % 7)); // the Monday on or before the 1st
        var weeks = (int)Math.Ceiling((month.AddMonths(1).DayNumber - start.DayNumber) / 7.0);
        var entries = CalendarEntries().ToLookup(e => e.Day);

        CalendarGrid.Children.Clear();
        CalendarGrid.ColumnDefinitions.Clear();
        CalendarGrid.RowDefinitions.Clear();
        for (var c = 0; c < 7; c++)
        {
            CalendarGrid.ColumnDefinitions.Add(new ColumnDefinition(GridLength.Star));
        }

        CalendarGrid.RowDefinitions.Add(new RowDefinition(GridLength.Auto));
        for (var r = 0; r < weeks; r++)
        {
            CalendarGrid.RowDefinitions.Add(new RowDefinition(GridLength.Star));
        }

        for (var c = 0; c < 7; c++)
        {
            var head = new TextBlock
            {
                Text = Italian.DateTimeFormat.GetAbbreviatedDayName((DayOfWeek)((c + 1) % 7)).ToUpperInvariant(),
                FontSize = TextSize.Caption, FontWeight = FontWeight.SemiBold, Margin = new Thickness(6, 0, 0, 6),
            };
            head.Classes.Add("muted");
            Grid.SetColumn(head, c);
            CalendarGrid.Children.Add(head);
        }

        for (var i = 0; i < weeks * 7; i++)
        {
            var day = start.AddDays(i);
            var cell = DayCell(day, day.Month == month.Month, day == today, entries[day].ToList());
            Grid.SetRow(cell, 1 + i / 7);
            Grid.SetColumn(cell, i % 7);
            CalendarGrid.Children.Add(cell);
        }
    }

    private Border DayCell(DateOnly day, bool inMonth, bool isToday, IReadOnlyList<CalendarEntry> entries)
    {
        var list = new StackPanel { Spacing = 3 };
        var number = new TextBlock { Text = day.Day.ToString(CultureInfo.InvariantCulture), FontWeight = isToday ? FontWeight.Bold : FontWeight.Normal, Margin = new Thickness(2, 0, 0, 2) };
        if (!inMonth)
        {
            number.Classes.Add("muted");
        }

        list.Children.Add(number);
        foreach (var entry in entries.Take(4))
        {
            list.Children.Add(EntryButton(entry, day < DateOnly.FromDateTime(DateTime.Today)));
        }

        if (entries.Count > 4)
        {
            var more = new TextBlock { Text = $"+ altri {entries.Count - 4}", FontSize = TextSize.Caption, Margin = new Thickness(4, 0, 0, 0) };
            more.Classes.Add("muted");
            ToolTip.SetTip(more, string.Join("\n", entries.Skip(4).Select(e => $"{e.Card.Id ?? ""} {e.Card.Title}")));
            list.Children.Add(more);
        }

        var cell = new Border
        {
            Child = new ScrollViewer { Content = list, VerticalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Hidden },
            Padding = new Thickness(6), Margin = new Thickness(2), CornerRadius = new CornerRadius(8), MinHeight = 86,
            Tag = day, Opacity = inMonth ? 1 : 0.55,
        };
        cell.Classes.Add("calday");
        cell.Classes.Set("today", isToday);
        DragDrop.SetAllowDrop(cell, true);
        cell.AddHandler(DragDrop.DragOverEvent, (_, e) =>
        {
            e.DragEffects = _calendarDrag is not null ? DragDropEffects.Move : DragDropEffects.None;
            cell.Classes.Set("drop", _calendarDrag is not null);
        });
        cell.AddHandler(DragDrop.DragLeaveEvent, (_, _) => cell.Classes.Set("drop", false));
        cell.AddHandler(DragDrop.DropEvent, async (_, _) =>
        {
            cell.Classes.Set("drop", false);
            if (_calendarDrag is { } dragged)
            {
                _calendarDrag = null;
                await MoveCalendarEntryAsync(dragged, day);
            }
        });
        return cell;
    }

    private Button EntryButton(CalendarEntry entry, bool past)
    {
        var text = new TextBlock
        {
            Text = $"{(entry.Card.Id is { } id ? id + " " : "")}{entry.Card.Title}", TextTrimming = TextTrimming.CharacterEllipsis,
            FontSize = TextSize.Small,
        };
        var button = new Button
        {
            Content = new DockPanel
            {
                Children =
                {
                    new Border { Width = 3, CornerRadius = new CornerRadius(2), Background = entry.Card.Accent, Margin = new Thickness(0, 0, 5, 0), [DockPanel.DockProperty] = Dock.Left },
                    new Buddy.App.Chat.LineIcon { Data = (Geometry?)Application.Current!.FindResource(Buddy.App.Chat.Icons.Split(entry.Icon + " x").Key ?? "IconCalendar"), Size = 11, Margin = new Thickness(0, 0, 4, 0), [DockPanel.DockProperty] = Dock.Left },
                    text,
                },
            },
            HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Stretch,
            Padding = new Thickness(4, 2), DataContext = entry,
        };
        button.Classes.Add("calentry");
        button.Classes.Set("late", past && entry.Field == "scadenza");
        ToolTip.SetTip(button, CardPreview(entry.Card) + $"\n\nTrascina su un altro giorno per spostare: {FieldName(entry.Field)}");
        button.Click += (_, _) =>
        {
            if (entry.Card.Id is { } taskId)
            {
                OpenTask(taskId);
            }
        };
        button.AddHandler(PointerPressedEvent, (_, e) =>
        {
            if (e.GetCurrentPoint(this).Properties.IsLeftButtonPressed)
            {
                _calendarPress = e;
                _calendarStart = e.GetPosition(this);
            }
        }, RoutingStrategies.Tunnel);
        button.AddHandler(PointerMovedEvent, async (_, e) =>
        {
            if (_calendarPress is not { } press || (e.GetPosition(this) - _calendarStart) is var d && Math.Abs(d.X) + Math.Abs(d.Y) < 8)
            {
                return;
            }

            _calendarPress = null;
            _calendarDrag = entry;
            var data = new DataTransfer();
            data.Add(DataTransferItem.CreateText("buddy-date"));
            await DragDrop.DoDragDropAsync(press, data, DragDropEffects.Move);
        }, RoutingStrategies.Tunnel);
        button.AddHandler(PointerReleasedEvent, (_, _) => _calendarPress = null, RoutingStrategies.Tunnel);
        return button;
    }

    private static string FieldName(string field) => field switch
    {
        "scadenza" => "la scadenza",
        "promemoria" => "il promemoria",
        "rivedere" => "il giorno in cui rivederla",
        _ => "il giorno fino a cui aspetta",
    };

    /// <summary>Writes the entry's date as <paramref name="day"/> on its card.</summary>
    internal async Task MoveCalendarEntryAsync(CalendarEntry entry, DateOnly day)
    {
        if (entry.Day == day)
        {
            return;
        }

        await ReplaceCardAsync(entry.Card, ItemFields.Set(entry.Card.Item.Raw, entry.Field, day.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)),
            $"{entry.Card.Id ?? "Voce"}: {FieldName(entry.Field)} al {day.ToString("d MMM", Italian)}");
        RenderCalendar();
    }

    private void OnCalendarPrevClick(object? sender, RoutedEventArgs e)
    {
        _calendarOffset--;
        RenderCalendar();
    }

    private void OnCalendarNextClick(object? sender, RoutedEventArgs e)
    {
        _calendarOffset++;
        RenderCalendar();
    }

    private void OnCalendarTodayClick(object? sender, RoutedEventArgs e)
    {
        _calendarOffset = 0;
        RenderCalendar();
    }
}
