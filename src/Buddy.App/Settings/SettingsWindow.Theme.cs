using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Buddy.App.Pet;
using Buddy.Core;

namespace Buddy.App.Settings;

/// <summary>
/// Look: theme colors and presets, the pet's colors, character and logo.
/// </summary>
public partial class SettingsWindow
{
    private void BuildThemeRows()
    {
        var t = _settings.Appearance.Theme;
        AddColorRow(ThemeColors, "Sfondo", () => t.Background, v => t.Background = v);
        AddColorRow(ThemeColors, "Bordo", () => t.Border, v => t.Border = v);
        AddColorRow(ThemeColors, "Testo", () => t.Text, v => t.Text = v);
        AddColorRow(ThemeColors, "Testo secondario", () => t.MutedText, v => t.MutedText = v);
        AddColorRow(ThemeColors, "Fumetto utente", () => t.UserBubble, v => t.UserBubble = v);
        AddColorRow(ThemeColors, "Fumetto locale", () => t.LocalBubble, v => t.LocalBubble = v);
        AddColorRow(ThemeColors, "Accento locale", () => t.LocalAccent, v => t.LocalAccent = v);
        AddColorRow(ThemeColors, "Fumetto Claude", () => t.ClaudeBubble, v => t.ClaudeBubble = v);
        AddColorRow(ThemeColors, "Accento Claude", () => t.ClaudeAccent, v => t.ClaudeAccent = v);
        AddColorRow(ThemeColors, "Campo di testo", () => t.Input, v => t.Input = v);
        AddColorRow(ThemeColors, "Fumetto mentore", () => t.MentorBubble, v => t.MentorBubble = v);
        AddColorRow(ThemeColors, "Accento mentore", () => t.MentorAccent, v => t.MentorAccent = v);
    }

    private void BuildPetColorRows()
    {
        var p = _settings.Pet;
        AddColorRow(PetColors, "Colore (locale)", () => p.LocalColor, v => p.LocalColor = v);
        AddColorRow(PetColors, "Colore (Claude)", () => p.ClaudeColor, v => p.ClaudeColor = v);
    }

    /// <summary>A label, a #RRGGBB text box and a live swatch, added as a new row of <paramref name="grid"/>.</summary>
    private void AddColorRow(Grid grid, string label, Func<string> get, Action<string> set)
    {
        var row = grid.RowDefinitions.Count;
        grid.RowDefinitions.Add(new RowDefinition(GridLength.Auto));

        var text = new TextBlock { Text = label, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 4, 12, 4) };
        var box = new TextBox
        {
            Text = get(),
            Width = 110,
            HorizontalAlignment = HorizontalAlignment.Left,
            FontFamily = (FontFamily)this.FindResource("MonoFont")!,
        };
        var swatch = new Border
        {
            Width = 40,
            Height = 22,
            CornerRadius = new CornerRadius(4),
            BorderBrush = Brushes.Gray,
            BorderThickness = new Thickness(1),
            VerticalAlignment = VerticalAlignment.Center,
        };

        void Update()
        {
            set(box.Text?.Trim() ?? "");
            swatch.Background = new SolidColorBrush(PetSprites.ParseColor(box.Text, Colors.Transparent));
        }

        box.TextChanged += (_, _) => Update();
        Update();

        Grid.SetRow(text, row);
        Grid.SetRow(box, row);
        Grid.SetColumn(box, 1);
        Grid.SetRow(swatch, row);
        Grid.SetColumn(swatch, 2);
        grid.Children.Add(text);
        grid.Children.Add(box);
        grid.Children.Add(swatch);
    }

    private void ApplyTheme(ThemeColors theme)
    {
        _settings.Appearance.Theme = theme.Clone();
        ThemeColors.Children.Clear();
        ThemeColors.RowDefinitions.Clear();
        BuildThemeRows();
        BuildThemePresets();
    }

    /// <summary>The built-in themes and the saved ones, as buttons with a preview of their colours; the current one is marked.</summary>
    private void BuildThemePresets()
    {
        ThemePresets.Children.Clear();
        var current = _settings.Appearance.Theme;
        var themes = Buddy.Core.ThemeColors.BuiltIn.Select(t => (t.Name, Colors: t.Create(), Custom: false))
            .Concat(_settings.Appearance.CustomThemes.Select(t => (t.Name, t.Colors, Custom: true)));
        string? selectedCustom = null;
        foreach (var (name, colors, custom) in themes)
        {
            var selected = colors.SameAs(current);
            if (selected && custom)
            {
                selectedCustom = name;
            }

            ThemePresets.Children.Add(ThemeButton(name, colors, custom, selected));
        }

        DeleteThemeButton.IsVisible = selectedCustom is not null;
        DeleteThemeButton.Tag = selectedCustom;
    }

    private Button ThemeButton(string name, ThemeColors colors, bool custom, bool selected)
    {
        Border Swatch(string color) => new()
        {
            Width = 14,
            Height = 14,
            CornerRadius = new CornerRadius(7),
            Background = new SolidColorBrush(PetSprites.ParseColor(color, Colors.Gray)),
            BorderBrush = new SolidColorBrush(PetSprites.ParseColor(colors.Border, Colors.Gray)),
            BorderThickness = new Thickness(1),
        };

        var swatches = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 3, Margin = new Thickness(0, 4, 0, 0) };
        foreach (var color in new[] { colors.UserBubble, colors.LocalAccent, colors.ClaudeAccent, colors.MentorAccent })
        {
            swatches.Children.Add(Swatch(color));
        }

        var label = new TextBlock
        {
            Text = (custom ? "★ " : "") + name,
            FontWeight = FontWeight.SemiBold,
            Foreground = new SolidColorBrush(PetSprites.ParseColor(colors.Text, Colors.Black)),
        };
        var content = new StackPanel();
        content.Children.Add(label);
        content.Children.Add(swatches);
        var button = new Button
        {
            Content = content,
            Margin = new Thickness(0, 0, 8, 8),
            Padding = new Thickness(12, 8),
            MinWidth = 110,
            Background = new SolidColorBrush(PetSprites.ParseColor(colors.Background, Colors.White)),
            BorderBrush = selected ? new SolidColorBrush(PetSprites.ParseColor(colors.ClaudeAccent, Colors.Gray)) : Brushes.Gray,
            BorderThickness = new Thickness(selected ? 3 : 1),
            CornerRadius = new CornerRadius(10),
        };
        // Hovered or pressed it keeps its own colours (Fluent would turn it grey, and the name unreadable).
        var back = (IBrush)button.Background;
        var ink = label.Foreground!;
        foreach (var key in new[] { "ButtonBackgroundPointerOver", "ButtonBackgroundPressed" })
        {
            button.Resources[key] = back;
        }

        foreach (var key in new[] { "ButtonForegroundPointerOver", "ButtonForegroundPressed" })
        {
            button.Resources[key] = ink;
        }

        button.Resources["ButtonBorderBrushPointerOver"] = new SolidColorBrush(PetSprites.ParseColor(colors.ClaudeAccent, Colors.Gray));
        ToolTip.SetTip(button, custom ? $"Tema personale «{name}»" : $"Tema {name}");
        button.Click += (_, _) => ApplyTheme(colors);
        return button;
    }

    /// <summary>Logo: the vector speech bubble or the pixel-art face (applied when Buddy restarts, like the rest).</summary>
    private void OnCharacterChanged(object? sender, RoutedEventArgs e)
    {
        if (CharacterBruce is null || CharacterBruceClassic is null || CharacterSlime is null)
        {
            return; // still loading
        }

        _settings.Pet.Character = CharacterSlime.IsChecked == true ? "slime" : CharacterBruceClassic.IsChecked == true ? "bruce32" : "bruce";
    }

    private void OnLogoChanged(object? sender, RoutedEventArgs e)
    {
        if (LogoPixel is null || LogoModern is null || LogoGreyhound is null)
        {
            return; // still loading
        }

        _settings.Appearance.Logo = LogoPixel.IsChecked == true ? Logo.Pixel : LogoGreyhound.IsChecked == true ? Logo.Greyhound : Logo.Modern;
    }

    private async void OnSaveThemeClick(object? sender, RoutedEventArgs e)
    {
        var current = _settings.Appearance.CustomThemes.FirstOrDefault(t => t.Colors.SameAs(_settings.Appearance.Theme))?.Name ?? "";
        if (await Dialogs.AskAsync(this, "Salva tema", "Nome del tema (uno esistente viene sovrascritto):", current) is not { } name)
        {
            return;
        }

        name = name.Trim();
        if (Buddy.Core.ThemeColors.BuiltIn.Any(t => string.Equals(t.Name, name, StringComparison.OrdinalIgnoreCase)))
        {
            await Dialogs.ShowMessageAsync(this, $"«{name}» è un tema già incluso: scegli un altro nome.");
            return;
        }

        var themes = _settings.Appearance.CustomThemes;
        themes.RemoveAll(t => string.Equals(t.Name, name, StringComparison.OrdinalIgnoreCase));
        themes.Add(new NamedTheme { Name = name, Colors = _settings.Appearance.Theme.Clone() });
        BuildThemePresets();
    }

    private void OnDeleteThemeClick(object? sender, RoutedEventArgs e)
    {
        if (DeleteThemeButton.Tag is string name)
        {
            _settings.Appearance.CustomThemes.RemoveAll(t => t.Name == name);
            BuildThemePresets();
        }
    }
}
