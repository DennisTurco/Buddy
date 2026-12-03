using Buddy.Core.Text;

namespace Buddy.Core.Tests;

public class MarkdownFormatTests
{
    [Test]
    public void Bold_wraps_the_selection_and_keeps_it_selected()
    {
        var r = MarkdownFormat.Apply("un testo qui", 3, 8, "bold");
        Assert.That(r.Text, Is.EqualTo("un **testo** qui"));
        Assert.That(r.Text[r.SelectionStart..r.SelectionEnd], Is.EqualTo("testo"));
    }

    [Test]
    public void Bold_again_removes_it()
    {
        var r = MarkdownFormat.Apply("un **testo** qui", 5, 10, "bold");
        Assert.That(r.Text, Is.EqualTo("un testo qui"));
        Assert.That(r.Text[r.SelectionStart..r.SelectionEnd], Is.EqualTo("testo"));
    }

    [Test]
    public void Without_a_selection_a_placeholder_is_inserted_and_selected()
    {
        var r = MarkdownFormat.Apply("ciao ", 5, 5, "italic");
        Assert.That(r.Text, Is.EqualTo("ciao *testo in corsivo*"));
        Assert.That(r.Text[r.SelectionStart..r.SelectionEnd], Is.EqualTo("testo in corsivo"));
    }

    [Test]
    public void Code_on_several_lines_becomes_a_block()
    {
        Assert.That(MarkdownFormat.Apply("a\nb", 0, 3, "code").Text, Is.EqualTo("```\na\nb\n```"));
    }

    [Test]
    public void A_list_marks_every_selected_line_and_a_second_click_removes_it()
    {
        var r = MarkdownFormat.Apply("titolo\nuno\ndue\nfine", 9, 12, "list");
        Assert.That(r.Text, Is.EqualTo("titolo\n- uno\n- due\nfine"));
        Assert.That(MarkdownFormat.Apply(r.Text, r.SelectionStart, r.SelectionEnd, "list").Text, Is.EqualTo("titolo\nuno\ndue\nfine"));
    }

    [Test]
    public void Numbered_lists_count_and_replace_another_mark()
    {
        Assert.That(MarkdownFormat.Apply("- uno\n- due", 0, 11, "numbered").Text, Is.EqualTo("1. uno\n2. due"));
        Assert.That(MarkdownFormat.Apply("- uno", 2, 2, "h1").Text, Is.EqualTo("# uno"));
    }

    [Test]
    public void A_link_selects_the_address_to_fill_in()
    {
        var r = MarkdownFormat.Apply("vedi docs", 5, 9, "link");
        Assert.That(r.Text, Is.EqualTo("vedi [docs](https://)"));
        Assert.That(r.Text[r.SelectionStart..r.SelectionEnd], Is.EqualTo("https://"));
    }

    [Test]
    public void A_table_goes_on_its_own_lines_after_the_current_one()
    {
        var r = MarkdownFormat.Apply("prima\ndopo", 2, 2, "table");
        Assert.That(r.Text, Does.StartWith("prima\n\n| Colonna | Colonna |\n|---|---|\n| | |\n\ndopo"));
    }
}

public class IndentTests
{
    [Test]
    public void Tab_on_a_selection_indents_every_line_it_touches_but_not_empty_ones()
    {
        var text = "prima\nif (x)\n\n    y();\ndopo";
        var r = MarkdownFormat.Indent(text, 8, 20, outdent: false); // from inside "if (x)" to inside "y();"
        Assert.That(r.Text, Is.EqualTo("prima\n\tif (x)\n\n\t    y();\ndopo"));
        Assert.That(r.Text[r.SelectionStart..r.SelectionEnd], Is.EqualTo(text[8..20].Replace("\n    y", "\n\t    y")));
    }

    [Test]
    public void Whole_lines_selected_keep_the_next_line_alone()
    {
        var r = MarkdownFormat.Indent("a\nb\nc", 0, 4, outdent: false);
        Assert.That(r.Text, Is.EqualTo("\ta\n\tb\nc"));
        Assert.That(r.Text[r.SelectionStart..r.SelectionEnd], Is.EqualTo("\ta\n\tb\n"));
    }

    [Test]
    public void Shift_tab_removes_a_tab_or_up_to_four_spaces()
    {
        var r = MarkdownFormat.Indent("\ta\n      b\n c\nd", 0, 13, outdent: true);
        Assert.That(r.Text, Is.EqualTo("a\n  b\nc\nd"));
        Assert.That(r.Text[r.SelectionStart..r.SelectionEnd], Is.EqualTo("a\n  b\nc"));

        var caret = MarkdownFormat.Indent("x\n\tcodice", 5, 5, outdent: true);
        Assert.That(caret.Text, Is.EqualTo("x\ncodice"));
        Assert.That((caret.SelectionStart, caret.SelectionEnd), Is.EqualTo((4, 4)));
    }
}
