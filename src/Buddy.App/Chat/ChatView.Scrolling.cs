using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;

namespace Buddy.App.Chat;

/// <summary>
/// Text size (Ctrl+ / Ctrl- / Ctrl+0 and Ctrl+wheel) and scrolling, sticking to the end while it is in view.
/// </summary>
public partial class ChatView
{
    // ---- Text size (Ctrl+ / Ctrl- / Ctrl+0) -------------------------------------------------------------------

    private const double ZoomStep = 0.1;
    private const double MinZoom = 0.7;
    private const double MaxZoom = 2.0;

    /// <summary>Zooms the messages by <paramref name="step"/> (0 = back to normal); remembered in the settings.</summary>
    internal void Zoom(double step)
    {
        var zoom = step == 0 ? 1 : Math.Round(Math.Clamp(_settings.Appearance.ChatZoom + step, MinZoom, MaxZoom), 2);
        if (Math.Abs(zoom - _settings.Appearance.ChatZoom) < 0.001 && step != 0)
        {
            return;
        }

        _settings.Appearance.ChatZoom = zoom;
        ZoomChanged?.Invoke(); // every chat on screen (bubble and board) follows
        ScrollToEnd();
        _zoomSave.Stop();
        _zoomSave.Start(); // saved once the keys stop, not at every step
    }

    private void ApplyZoom()
    {
        var zoom = _settings.Appearance.ChatZoom is > 0 and var z ? Math.Clamp(z, MinZoom, MaxZoom) : 1;
        EntriesZoom.LayoutTransform = Math.Abs(zoom - 1) < 0.001 ? null : new Avalonia.Media.ScaleTransform(zoom, zoom);
    }

    private readonly DispatcherTimer _zoomSave = new() { Interval = TimeSpan.FromSeconds(1) };

    // ---- Scrolling --------------------------------------------------------------------------------------------

    private void OnScrollChanged(object? sender, ScrollChangedEventArgs e)
    {
        // Only a move of the offset (the user, or ScrollToEnd) changes the decision; content growing keeps it.
        if (e.OffsetDelta.Y != 0)
        {
            _stickToEnd = Scroller.Offset.Y + Scroller.Viewport.Height >= Scroller.Extent.Height - 30;
        }

        JumpToEndButton.IsVisible = !_stickToEnd && Scroller.Extent.Height > Scroller.Viewport.Height + 30;
    }

    private void OnJumpToEndClick(object? sender, RoutedEventArgs e) => ScrollToEnd(force: true);

    private void ScrollToEnd() => ScrollToEnd(force: false);

    private void ScrollToEnd(bool force)
    {
        if (force)
        {
            _stickToEnd = true;
        }

        // Coalesce the many streamed chunks into one scroll per layout pass.
        if (_scrollPending || !_stickToEnd)
        {
            return;
        }

        _scrollPending = true;
        Dispatcher.UIThread.Post(() =>
        {
            _scrollPending = false;
            Scroller.ScrollToEnd();
        }, DispatcherPriority.Background);
    }

    /// <summary>The markdown viewers would swallow the mouse wheel; scroll the whole chat instead.</summary>
    private void OnWheel(object? sender, PointerWheelEventArgs e)
    {
        if (e.KeyModifiers.HasFlag(KeyModifiers.Control))
        {
            Zoom(e.Delta.Y > 0 ? ZoomStep : -ZoomStep);
            e.Handled = true;
            return;
        }

        if (Input.IsPointerOver)
        {
            return;
        }

        Scroller.Offset = Scroller.Offset.WithY(Math.Max(0, Scroller.Offset.Y - e.Delta.Y * 50));
        e.Handled = true;
    }
}
