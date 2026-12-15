using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Media.Imaging;

namespace Buddy.App.Project;

/// <summary>
/// The project's own image (its logo) in place of the buddy at the top of the side bar and as the window's icon: a
/// project of the company Shard shows Shard's logo. Chosen from the project menu or the image's right click, copied
/// into Buddy's data folder (so it stays when the original moves) and saved with the project.
/// </summary>
public partial class ProjectWindow
{
    /// <summary>The buddy's image given at startup, shown when the project has no image of its own.</summary>
    private IImage? _buddyMascot;

    /// <summary>Raised when the project's image changes: the settings (and the project's preset) are saved.</summary>
    internal Action? ProjectIconChanged { get; set; }

    /// <summary>Shows the project's image when it has one that can be read, else the buddy.</summary>
    private void ApplyProjectIcon()
    {
        Bitmap? image = null;
        if (_settings.ProjectIcon is { Length: > 0 } path && File.Exists(path))
        {
            try
            {
                image = new Bitmap(path);
            }
            catch (Exception ex) when (ex is IOException or ArgumentException or NotSupportedException or InvalidOperationException)
            {
                image = null; // not an image after all: the buddy
            }
        }

        var shown = (IImage?)image ?? _buddyMascot;
        Mascot.Source = shown;
        // Pixel art stays crisp without smoothing; a logo or the vector face needs it to scale down cleanly.
        RenderOptions.SetBitmapInterpolationMode(Mascot, image is not null || shown is RenderTargetBitmap ? BitmapInterpolationMode.HighQuality : BitmapInterpolationMode.None);
        Mascot.IsVisible = shown is not null;
        Mascot.ContextMenu = ProjectIconMenu();
        ToolTip.SetTip(Mascot, image is null ? "Clic destro: usa l'immagine del progetto (il suo logo) al posto del buddy" : "Clic destro: cambia o togli l'immagine del progetto");
        if (image is not null)
        {
            try
            {
                Icon = new WindowIcon(_settings.ProjectIcon);
            }
            catch (Exception ex) when (ex is IOException or ArgumentException or NotSupportedException or InvalidOperationException)
            {
                // The window keeps the buddy's icon.
            }
        }
    }

    /// <summary>The image's right click (also in the project menu): choose an image, or go back to the buddy.</summary>
    private ContextMenu ProjectIconMenu()
    {
        var menu = new ContextMenu();
        foreach (var item in ProjectIconItems())
        {
            menu.Items.Add(item);
        }

        return menu;
    }

    private IEnumerable<MenuItem> ProjectIconItems()
    {
        var choose = new MenuItem { Header = _settings.ProjectIcon.Length > 0 ? "Cambia l'immagine del progetto…" : "Immagine del progetto…" };
        choose.Click += async (_, _) => await ChooseProjectIconAsync();
        yield return choose;
        if (_settings.ProjectIcon.Length > 0)
        {
            var reset = new MenuItem { Header = "Torna al buddy" };
            reset.Click += (_, _) => SetProjectIcon("");
            yield return reset;
        }
    }

    private async Task ChooseProjectIconAsync()
    {
        if (await Settings.Dialogs.PickFileAsync(this, _settings.ProjectIcon, "Immagini", "*.png", "*.jpg", "*.jpeg", "*.bmp", "*.gif", "*.webp", "*.ico") is not { } picked)
        {
            return;
        }

        try
        {
            using (new Bitmap(picked))
            {
                // Readable: go on.
            }

            var folder = Path.Combine(SettingsStore.Folder, "project-icons");
            Directory.CreateDirectory(folder);
            var name = string.Concat((ActiveProjectName ?? Path.GetFileName(_settings.ProjectPath.TrimEnd('/', '\\'))).Split(Path.GetInvalidFileNameChars()));
            var target = Path.Combine(folder, $"{name}-{DateTime.Now:yyyyMMddHHmmss}{Path.GetExtension(picked).ToLowerInvariant()}");
            File.Copy(picked, target, overwrite: true);
            SetProjectIcon(target);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException or InvalidOperationException)
        {
            await Settings.Dialogs.ShowMessageAsync(this, $"Non riesco a usare questa immagine: {ex.Message}");
        }
    }

    private void SetProjectIcon(string path)
    {
        var old = _settings.ProjectIcon;
        _settings.ProjectIcon = path;
        if (_settings.Presets.FirstOrDefault(p => p.Name == _settings.ActivePreset) is { } preset)
        {
            preset.ProjectIcon = path;
        }

        if (path.Length == 0)
        {
            Icon = _buddyIcon;
        }

        ApplyProjectIcon();
        ProjectIconChanged?.Invoke();
        // The copy made for the old image is no longer used (only ours, in the data folder).
        if (old.Length > 0 && old != path && old.StartsWith(Path.Combine(SettingsStore.Folder, "project-icons"), StringComparison.OrdinalIgnoreCase)
            && !_settings.Presets.Any(p => p.ProjectIcon == old))
        {
            try
            {
                File.Delete(old);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // Left there: harmless.
            }
        }
    }

    /// <summary>The window's icon before the project's image replaced it.</summary>
    private WindowIcon? _buddyIcon;
}
