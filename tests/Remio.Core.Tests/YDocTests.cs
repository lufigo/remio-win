using Remio.Core.Notes;
using Xunit;

namespace Remio.Core.Tests;

public class YDocTests
{
    private static YDoc Paragraph(string text)
    {
        var doc = new YDoc();
        doc.InsertElement([], 0, "paragraph");
        doc.InsertTextNode([0], 0);
        doc.InsertText([0, 0], 0, text);
        return doc;
    }

    [Fact]
    public void EditsTravelAsUpdatesAndMerge()
    {
        using var a = Paragraph("Příliš 😀 kůň");
        using var b = new YDoc();
        foreach (var update in a.TakeUpdates()) b.Apply(update);
        Assert.Empty(b.TakeUpdates());

        a.InsertText([0, 0], 0, "A ");
        b.Format([0, 0], 0, 6, new Dictionary<string, object?> { ["bold"] = new { } });
        var fromA = a.Diff(b.StateVector());
        a.Apply(b.Diff(a.StateVector()));
        b.Apply(fromA);

        var paragraph = Assert.Single(a.Read());
        Assert.Equal("paragraph", paragraph.Tag);
        Assert.Equal("A Příliš 😀 kůň", paragraph.Text);
        Assert.Equal(a.Read()[0].Text, b.Read()[0].Text);
        Assert.Contains(b.Read()[0].Children[0].Runs, r => r.Marks.ContainsKey("bold"));
    }

    [Fact]
    public void AttributesAndPropsKeepTheirJsonTypes()
    {
        using var doc = new YDoc();
        doc.InsertElement([], 0, "heading", new Dictionary<string, object?> { ["level"] = 2 });
        doc.MapSet("props", "done", true);
        Assert.Equal(2, (int)doc.Read()[0].Attrs["level"]!);
        Assert.True((bool)doc.ReadMap("props")["done"]!);
    }

    [Fact]
    public void BadPathIsAnErrorNotACrash()
    {
        using var doc = new YDoc();
        Assert.Throws<YDocException>(() => doc.InsertText([3, 0], 0, "x"));
    }
}
