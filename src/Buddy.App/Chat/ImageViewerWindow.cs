using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;

namespace Buddy.App.Chat;

/// <summary>
/// An image of a note at full size, for when it is too small to read in the page: it opens fitted to the window,
/// the wheel zooms where the pointer is, dragging moves it, a double click switches between fitted and 100%, Esc
/// closes.
/// </summary>
public sealed class ImageViewerWindow : Window
{
    private readonly IImage _image;
    private readonly Image _view;
    private readonly ScrollViewer _scroll;
    private readonly TextBlock _zoomLabel;
    private double _zoom = 1;
    private Point? _dragFrom;
    private Vector _dragOffset;

    public ImageViewerWindow(IImage image)
    {
        _image = image;
        Title = "Immagine";
        Background = new SolidColorBrush(Color.FromRgb(0x14, 0x16, 0x18));
        WindowStartupLocation = WindowStartupLocation.CenterOwner;

        _view = new Image { Source = image, Stretch = Stretch.Fill, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        RenderOptions.SetBitmapInterpolationMode(_view, Avalonia.Media.Imaging.BitmapInterpolationMode.HighQuality);
        _scroll = new ScrollViewer
        {
            HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            Content = _view,
            Cursor = new Cursor(StandardCursorType.SizeAll),
        };

        _zoomLabel = new TextBlock { Foreground = Brushes.Gainsboro, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 12, 0) };
        Button Tool(string text, string tip, Action click)
        {
            var button = new Button { Content = text, Margin = new Thickness(0, 0, 6, 0), Padding = new Thickness(10, 3) };
            ToolTip.SetTip(button, tip);
            button.Click += (_, _) => click();
            return button;
        }

        var bar = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Margin = new Thickness(12, 8),
            Children =
            {
                _zoomLabel,
                Tool("−", "Rimpicciolisci (rotella)", () => ZoomAt(_zoom / 1.25, null)),
                Tool("+", "Ingrandisci (rotella)", () => ZoomAt(_zoom * 1.25, null)),
                Tool("Adatta", "Tutta l'immagine nella finestra (doppio click)", Fit),
                Tool("100%", "Dimensione reale (doppio click)", () => ZoomAt(1, null)),
            },
        };
        DockPanel.SetDock(bar, Dock.Bottom);
        Content = new DockPanel { Children = { bar, _scroll } };

        var screen = Screens.Primary?.WorkingArea.Size.ToSize(Screens.Primary.Scaling) ?? new Size(1600, 1000);
        var size = image.Size;
        Width = Math.Clamp(size.Width + 40, 480, screen.Width * 0.9);
        Height = Math.Clamp(size.Height + 90, 360, screen.Height * 0.9);

        Opened += (_, _) => Fit();
        KeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape)
            {
                Close();
            }
        };

        _scroll.AddHandler(PointerWheelChangedEvent, (_, e) =>
        {
            ZoomAt(_zoom * (e.Delta.Y > 0 ? 1.15 : 1 / 1.15), e.GetPosition(_scroll));
            e.Handled = true;
        }, Avalonia.Interactivity.RoutingStrategies.Tunnel);
        _scroll.AddHandler(PointerPressedEvent, (_, e) =>
        {
            if (e.ClickCount == 2)
            {
                if (Math.Abs(_zoom - FitZoom()) < 0.01)
                {
                    ZoomAt(1, e.GetPosition(_scroll));
                }
                else
                {
                    Fit();
                }

                return;
            }

            _dragFrom = e.GetPosition(this);
            _dragOffset = _scroll.Offset;
            e.Pointer.Capture(_scroll);
        }, Avalonia.Interactivity.RoutingStrategies.Tunnel);
        _scroll.AddHandler(PointerMovedEvent, (_, e) =>
        {
            if (_dragFrom is { } from)
            {
                var moved = e.GetPosition(this) - from;
                _scroll.Offset = new Vector(_dragOffset.X - moved.X, _dragOffset.Y - moved.Y);
            }
        }, Avalonia.Interactivity.RoutingStrategies.Tunnel);
        _scroll.AddHandler(PointerReleasedEvent, (_, e) =>
        {
            _dragFrom = null;
            e.Pointer.Capture(null);
        }, Avalonia.Interactivity.RoutingStrategies.Tunnel);
    }

    /// <summary>Opens the image over <paramref name="owner"/>'s window.</summary>
    public static void Show(IImage image, Visual? owner)
    {
        var window = new ImageViewerWindow(image);
        if (owner is not null && TopLevel.GetTopLevel(owner) is Window parent)
        {
            window.Show(parent);
        }
        else
        {
            window.Show();
        }
    }

    /// <summary>The zoom that shows all of the image in the window, never more than twice its size.</summary>
    private double FitZoom()
    {
        var room = _scroll.Bounds.Size;
        var size = _image.Size;
        if (room.Width <= 0 || room.Height <= 0 || size.Width <= 0 || size.Height <= 0)
        {
            return 1;
        }

        return Math.Min(2, Math.Min((room.Width - 4) / size.Width, (room.Height - 4) / size.Height));
    }

    private void Fit() => ZoomAt(FitZoom(), null);

    /// <summary>Sets the zoom keeping the point under <paramref name="anchor"/> (or the centre) where it is.</summary>
    private void ZoomAt(double zoom, Point? anchor)
    {
        zoom = Math.Clamp(zoom, 0.05, 8);
        var at = anchor ?? new Point(_scroll.Viewport.Width / 2, _scroll.Viewport.Height / 2);
        var content = new Point((_scroll.Offset.X + at.X) / _zoom, (_scroll.Offset.Y + at.Y) / _zoom);
        _zoom = zoom;
        _view.Width = _image.Size.Width * zoom;
        _view.Height = _image.Size.Height * zoom;
        _zoomLabel.Text = $"{zoom * 100:0}%";
        _scroll.UpdateLayout();
        _scroll.Offset = new Vector(Math.Max(0, content.X * zoom - at.X), Math.Max(0, content.Y * zoom - at.Y));
    }
}
