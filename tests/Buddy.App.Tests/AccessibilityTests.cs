using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless.NUnit;
using Avalonia.Threading;
using NUnit.Framework;

namespace Buddy.App.Tests;

/// <summary>Buttons made of an icon or an emoji get a name a screen reader can say.</summary>
public class AccessibilityTests
{
    [TestCase("🙈 Nascondi", "Nascondi")]
    [TestCase("↻ Aggiorna", "Aggiorna")]
    [TestCase("👁️ Mostra", "Mostra")]
    [TestCase("⧉", "")]
    [TestCase("Esporta backup…", "Esporta backup…")]
    public void Emoji_and_symbols_are_left_out_of_the_name(string text, string expected) =>
        Assert.That(Accessibility.Words(text), Is.EqualTo(expected));

    [AvaloniaTest]
    public void An_icon_button_is_named_after_its_tooltip_and_a_named_one_is_left_alone()
    {
        Accessibility.Register();
        var icon = new Button { Content = "⧉" };
        ToolTip.SetTip(icon, "Copia la risposta");
        var text = new Button { Content = "🙈 Nascondi" };
        ToolTip.SetTip(text, "Toglila dalla barra laterale");
        var named = new Button { Content = "↻" };
        AutomationProperties.SetName(named, "Ricarica");
        var window = new Window { Content = new StackPanel { Children = { icon, text, named } } };
        window.Show();
        Dispatcher.UIThread.RunJobs();

        Assert.That(AutomationProperties.GetName(icon), Is.EqualTo("Copia la risposta"));
        Assert.That(AutomationProperties.GetName(text), Is.EqualTo("Nascondi"));
        Assert.That(AutomationProperties.GetName(named), Is.EqualTo("Ricarica"));
        window.Close();
    }
}
