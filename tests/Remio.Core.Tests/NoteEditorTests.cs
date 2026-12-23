using System.Text.Json.Nodes;
using Remio.Core.Notes;
using Xunit;

namespace Remio.Core.Tests;

public class NoteEditorTests
{
    private static YDoc Doc(params string[] lines)
    {
        var doc = new YDoc();
        for (var i = 0; i < lines.Length; i++)
        {
            doc.InsertElement([], i, "paragraph");
            NoteEditor.SetText(doc, [i], lines[i]);
        }
        return doc;
    }

    /// The document written short: tag(children) with marked runs in braces.
    private static string Show(IReadOnlyList<YNode> nodes) => string.Join(",", nodes.Select(n => n.IsText
        ? string.Concat(n.Runs.Select(r => r.Marks.Count == 0 ? r.Text : "{" + r.Text + "}"))
        : n.Tag + "(" + Show(n.Children) + ")"));

    [Fact]
    public void TypingChangesOnlyWhatDiffersAndKeepsMarks()
    {
        using var doc = Doc("Ahoj světe 😀");
        NoteEditor.ToggleMark(doc, [0], 0, 4, "bold");
        NoteEditor.SetText(doc, [0], "Ahoj krásný světe 😁");
        Assert.Equal("paragraph({Ahoj} krásný světe 😁)", Show(doc.Read()));
        NoteEditor.ToggleMark(doc, [0], 0, 4, "bold");
        Assert.Equal("paragraph(Ahoj krásný světe 😁)", Show(doc.Read()));
    }

    [Fact]
    public void EnterSplitsAndBackspaceJoins()
    {
        using var doc = Doc("raz dva");
        NoteEditor.ToggleMark(doc, [0], 0, 3, "bold");
        var caret = NoteEditor.Split(doc, [0], 3);
        Assert.Equal([1], caret.Path);
        Assert.Equal("paragraph({raz}),paragraph( dva)", Show(doc.Read()));
        caret = NoteEditor.Backspace(doc, [1])!;
        Assert.Equal([0], caret.Path);
        Assert.Equal(3, caret.Offset);
        Assert.Equal("paragraph({raz} dva)", Show(doc.Read()));
    }

    [Fact]
    public void ChecklistGrowsAndEnds()
    {
        using var doc = Doc("mléko");
        var caret = NoteEditor.ToggleList(doc, [0], "taskList", 5);
        Assert.Equal("taskList(taskItem(paragraph(mléko)))", Show(doc.Read()));
        NoteEditor.Check(doc, [0, 0], true);
        caret = NoteEditor.Split(doc, caret.Path, 5);
        Assert.Equal([0, 1, 0], caret.Path);
        Assert.True((bool)doc.Read()[0].Children[0].Attrs["checked"]!);
        Assert.False((bool)doc.Read()[0].Children[1].Attrs["checked"]!);
        // Enter on the empty item leaves the list
        caret = NoteEditor.Split(doc, caret.Path, 0);
        Assert.Equal([1], caret.Path);
        Assert.Equal("taskList(taskItem(paragraph(mléko))),paragraph()", Show(doc.Read()));
    }

    [Fact]
    public void AnItemInTheMiddleLeavesTheListInTwo()
    {
        using var doc = Doc("a");
        var caret = NoteEditor.ToggleList(doc, [0], "bulletList", 1);
        caret = NoteEditor.Split(doc, caret.Path, 1);
        NoteEditor.SetText(doc, caret.Path, "b");
        caret = NoteEditor.Split(doc, caret.Path, 1);
        NoteEditor.SetText(doc, caret.Path, "c");
        caret = NoteEditor.Backspace(doc, [0, 1, 0])!;
        Assert.Equal([1], caret.Path);
        Assert.Equal("bulletList(listItem(paragraph(a))),paragraph(b),bulletList(listItem(paragraph(c)))", Show(doc.Read()));
    }

    [Fact]
    public void HeadingsAndTitle()
    {
        using var doc = Doc("Nadpis", "text");
        NoteEditor.SetKind(doc, [0], 1, 0);
        Assert.Equal(1, (int)doc.Read()[0].Attrs["level"]!);
        Assert.Equal("Nadpis", NoteEditor.Title(doc.Read()));
        var caret = NoteEditor.Split(doc, [0], 6);
        Assert.Equal("paragraph", doc.Read()[caret.Path[0]].Tag);
        NoteEditor.Backspace(doc, [0]);
        Assert.Equal("paragraph(Nadpis),paragraph(),paragraph(text)", Show(doc.Read()));
    }

    [Fact]
    public void AnEmptyNoteGetsAParagraph()
    {
        using var doc = new YDoc();
        Assert.Equal([0], NoteEditor.EnsureBlock(doc).Path);
        Assert.Equal("paragraph()", Show(doc.Read()));
    }

    [Fact]
    public void LinksAndMentionsStayOnePieceWhileTheLineIsEdited()
    {
        using var doc = Doc("Ahoj ");
        doc.InsertElement([0], 1, "mention", new Dictionary<string, object?> { ["name"] = "Jana" });
        NoteEditor.SetText(doc, [0], "Ahoj @Jana!", 11);
        NoteEditor.SetText(doc, [0], "Čau, Ahoj @Jana!", 5);
        Assert.Equal("paragraph(Čau, Ahoj ,mention(),!)", Show(doc.Read()));
        // Enter before the mention carries it to the next line, Backspace brings it back
        NoteEditor.Split(doc, [0], 10);
        Assert.Equal("paragraph(Čau, Ahoj ),paragraph(mention(),!)", Show(doc.Read()));
        NoteEditor.Backspace(doc, [1]);
        Assert.Equal("Čau, Ahoj @Jana!", NoteEditor.Flat(doc.Read()[0]));
        // Backspace after the mention takes all of it
        NoteEditor.SetText(doc, [0], "Čau, Ahoj @Jan!", 14);
        Assert.Equal("Čau, Ahoj !", NoteEditor.Flat(doc.Read()[0]));
    }

    [Fact]
    public void ARangeOverSeveralLinesGoesAndTheEndsJoin()
    {
        using var doc = Doc("první řádek", "a", "seznam", "poslední řádek");
        NoteEditor.ToggleList(doc, [1], "bulletList", 0);
        NoteEditor.ToggleList(doc, [2], "taskList", 0);
        var from = new NoteCaret([0], 5);
        var to = new NoteCaret([3], 9);
        Assert.Equal(" řádek\na\nseznam\nposlední ", NoteEditor.Text(doc.Read(), from, to));
        NoteEditor.DeleteRange(doc, from, to);
        Assert.Equal("paragraph(prvnířádek)", Show(doc.Read()));
    }

    [Fact]
    public void TableRowsAndColumns()
    {
        using var doc = new YDoc();
        doc.InsertElement([], 0, "table");
        doc.InsertElement([0], 0, "tableRow");
        doc.InsertElement([0, 0], 0, "tableHeader");
        doc.InsertElement([0, 0, 0], 0, "paragraph");
        NoteEditor.InsertColumn(doc, [0], 1);
        NoteEditor.InsertRow(doc, [0], 1);
        var table = doc.Read()[0];
        Assert.Equal(["tableHeader", "tableHeader"], table.Children[0].Children.Select(c => c.Tag!));
        Assert.Equal(["tableCell", "tableCell"], table.Children[1].Children.Select(c => c.Tag!));
        NoteEditor.DeleteColumn(doc, [0], 0);
        Assert.Single(doc.Read()[0].Children[1].Children);
        NoteEditor.DeleteRow(doc, [0], 1);
        NoteEditor.DeleteRow(doc, [0], 0);
        Assert.Equal("paragraph()", Show(doc.Read()));
    }

    [Fact]
    public void UndoTakesBackOwnStepsAndLeavesOthersAlone()
    {
        using var doc = Doc("jedna", "dvě");
        var history = new NoteHistory();
        history.Run(doc, () => NoteEditor.SetText(doc, [0], "jedna!"), key: "0");
        history.Run(doc, () => NoteEditor.SetText(doc, [0], "jedna!!"), key: "0");
        history.Run(doc, () => NoteEditor.Split(doc, [1], 2));
        NoteEditor.SetText(doc, [0], "jedna!! od někoho jiného");
        history.Undo(doc);
        Assert.Equal("paragraph(jedna!! od někoho jiného),paragraph(dvě)", Show(doc.Read()));
        // the first line has been written over meanwhile: nothing to take back there
        Assert.Null(history.Undo(doc));
        history.Redo(doc);
        Assert.Equal("paragraph(jedna!! od někoho jiného),paragraph(dv),paragraph(ě)", Show(doc.Read()));
    }

    [Fact]
    public void TypingGoesBackAsOneStep()
    {
        using var doc = Doc("a");
        var history = new NoteHistory();
        foreach (var text in new[] { "ab", "abc", "abcd" }) history.Run(doc, () => NoteEditor.SetText(doc, [0], text), key: "0");
        history.Undo(doc);
        Assert.Equal("paragraph(a)", Show(doc.Read()));
        history.Redo(doc);
        Assert.Equal("paragraph(abcd)", Show(doc.Read()));
    }
}

public sealed class NoteInsertTests
{
    private static YDoc Line(string text)
    {
        var doc = new YDoc();
        doc.InsertElement([], 0, "paragraph");
        NoteEditor.SetText(doc, [0], text);
        return doc;
    }

    [Theory]
    [InlineData(0, "@Jana |ahoj svete")]
    [InlineData(5, "ahoj @Jana |svete")]
    [InlineData(10, "ahoj svete@Jana |")]
    public void AMentionGoesWhereTheCaretIs(int at, string expected)
    {
        using var doc = Line("ahoj svete");
        var caret = NoteEditor.InsertInline(doc, [0], at, 0, "mention", new Dictionary<string, object?> { ["userId"] = "u", ["name"] = "Jana" });
        var flat = NoteEditor.Flat(doc.Read()[0]);
        Assert.Equal(expected, flat.Insert(caret.Offset, "|"));
        Assert.Contains(doc.Read()[0].Children, c => c.Tag == "mention");
    }

    [Fact]
    public void APictureGetsALineBehindIt()
    {
        using var doc = Line("text");
        var caret = NoteEditor.InsertBlock(doc, [0], "image", new Dictionary<string, object?> { ["src"] = "/api/v1/notes/files/x" });
        Assert.Equal(["paragraph", "image", "paragraph"], doc.Read().Select(n => n.Tag));
        Assert.Equal([2], caret.Path);
    }
}

public sealed class NoteStyleTests
{
    private static YDoc Line(string text)
    {
        var doc = new YDoc();
        doc.InsertElement([], 0, "paragraph");
        NoteEditor.SetText(doc, [0], text);
        return doc;
    }

    [Theory]
    [InlineData("blockquote")]
    [InlineData("callout")]
    public void ALineGoesIntoABoxAndOutAgain(string tag)
    {
        using var doc = Line("ahoj");
        var caret = NoteEditor.ToggleWrap(doc, [0], tag, 2);
        Assert.Equal(tag, doc.Read()[0].Tag);
        Assert.Equal([0, 0], caret.Path);
        caret = NoteEditor.ToggleWrap(doc, caret.Path, tag, 2);
        Assert.Equal("paragraph", doc.Read()[0].Tag);
        Assert.Equal([0], caret.Path);
        Assert.Equal("ahoj", NoteEditor.Flat(doc.Read()[0]));
    }

    [Fact]
    public void ALineBecomesCodeAndBack()
    {
        using var doc = Line("x = 1");
        NoteEditor.ToggleCode(doc, [0], 0);
        Assert.Equal("codeBlock", doc.Read()[0].Tag);
        NoteEditor.ToggleCode(doc, [0], 0);
        Assert.Equal("paragraph", doc.Read()[0].Tag);
        Assert.Equal("x = 1", NoteEditor.Flat(doc.Read()[0]));
    }
}
