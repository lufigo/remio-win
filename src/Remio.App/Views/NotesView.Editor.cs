using System.Text.Json;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Input;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Remio.Core.Notes;
using Remio_App.Services;
using Windows.ApplicationModel.DataTransfer;
using Windows.System;
using Windows.UI.Core;

namespace Remio_App.Views;

/// The block editor (selection over several lines is in NotesView.Selection.cs): one text box per line, every change written into the note's document through NoteEditor.
public sealed partial class NotesView
{
    /// The boxes of the text blocks in reading order.
    private readonly List<(int[] Path, RichEditBox Box)> _lines = [];
    private readonly StackPanel _toolsRight = new() { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Top, Spacing = 2, Padding = new(8, 6, 8, 6), Visibility = Visibility.Collapsed };
    private readonly StackPanel _tools = new() { Orientation = Orientation.Horizontal, Spacing = 2, Padding = new(8, 6, 8, 6), Visibility = Visibility.Collapsed };
    private Microsoft.UI.Dispatching.DispatcherQueueTimer? _title;
    private NoteCaret? _caret;
    private (int[] Path, RichEditBox Box)? _current;
    private string _drawn = "";
    private bool _typing;

    private bool CanWrite => _open is { Ready: true } note && Store.Tree?.CanEdit(note.Id) == true;

    private ToggleButton _infoToggle = null!;

    private void BuildTools()
    {
        _infoToggle = new ToggleButton
        {
            Content = new FontIcon { Glyph = "\uE89F", FontSize = 16 }, IsChecked = true, MinHeight = 32, Background = Clear, BorderThickness = new(0),
        };
        AutomationProperties.SetAutomationId(_infoToggle, "Notes_InfoToggle");
        AutomationProperties.SetName(_infoToggle, Loc.Get("Notes_InfoToggle"));
        ToolTipService.SetToolTip(_infoToggle, Loc.Get("Notes_InfoToggle"));
        _infoToggle.Click += (_, _) => { _infoOpen = _infoToggle.IsChecked == true; DrawInfo(); };
        _toolsRight.Children.Add(_infoToggle);

        Button Tool(object content, string name, Action? click = null)
        {
            var button = new Button
            {
                Content = content, Background = Clear, BorderThickness = new(0), MinHeight = 32, AllowFocusOnInteraction = false,
            };
            AutomationProperties.SetAutomationId(button, name);
            AutomationProperties.SetName(button, Loc.Get(name));
            ToolTipService.SetToolTip(button, Loc.Get(name));
            if (click is not null) button.Click += (_, _) => click();
            _tools.Children.Add(button);
            return button;
        }

        var styles = new MenuFlyout { AllowFocusOnInteraction = false };
        for (var i = 0; i <= 3; i++)
        {
            var level = i;
            var item = new MenuFlyoutItem { Text = level == 0 ? Loc.Get("Notes_Text") : Loc.Format("Notes_Heading", level), AllowFocusOnInteraction = false };
            item.Click += (_, _) => Restructure((doc, path, offset) => NoteEditor.SetKind(doc, path, level, offset));
            styles.Items.Add(item);
        }
        foreach (var (key, shortcut, apply) in Styles())
        {
            if (key is null) continue;
            var item = new MenuFlyoutItem { Text = Loc.Get(key), AllowFocusOnInteraction = false, KeyboardAcceleratorTextOverride = "Ctrl+Shift+" + shortcut.Name };
            item.Click += (_, _) => Restructure(apply);
            styles.Items.Add(item);
        }
        // the keys are written beside every style (design WinPoznamkaOkno)
        for (var i = 0; i <= 3; i++) ((MenuFlyoutItem)styles.Items[i]).KeyboardAcceleratorTextOverride = "Ctrl+Shift+" + Styles()[i].Shortcut.Name;
        var style = Tool(Loc.Get("Notes_Text"), "Notes_Style");
        style.Flyout = styles;
        Tool(new FontIcon { Glyph = "\uE9D5", FontSize = 16 }, "Notes_Checklist",
            () => Restructure((doc, path, offset) => NoteEditor.ToggleList(doc, path, "taskList", offset)));
        Tool(new FontIcon { Glyph = "\uE8FD", FontSize = 16 }, "Notes_List",
            () => Restructure((doc, path, offset) => NoteEditor.ToggleList(doc, path, "bulletList", offset)));
        BuildInsertTools(Tool);
    }

    private delegate NoteCaret? Restyle(Remio.Core.Notes.YDoc doc, int[] path, int offset);

    /// The styles and their keys: the first four (text and headings) are listed in the menu by level, the rest by name.
    private static List<(string? Key, (Windows.System.VirtualKey Code, string Name) Shortcut, Func<Remio.Core.Notes.YDoc, int[], int, NoteCaret> Apply)> Styles() =>
    [
        (null, ((Windows.System.VirtualKey)'B', "B"), (d, p, o) => NoteEditor.SetKind(d, p, 0, o)),
        (null, ((Windows.System.VirtualKey)'T', "T"), (d, p, o) => NoteEditor.SetKind(d, p, 1, o)),
        (null, ((Windows.System.VirtualKey)'H', "H"), (d, p, o) => NoteEditor.SetKind(d, p, 2, o)),
        (null, ((Windows.System.VirtualKey)'J', "J"), (d, p, o) => NoteEditor.SetKind(d, p, 3, o)),
        ("Notes_Code", ((Windows.System.VirtualKey)'M', "M"), NoteEditor.ToggleCode),
        ("Notes_Bullets", (Windows.System.VirtualKey.Number7, "7"), (d, p, o) => NoteEditor.ToggleList(d, p, "bulletList", o)),
        ("Notes_Numbered", (Windows.System.VirtualKey.Number9, "9"), (d, p, o) => NoteEditor.ToggleList(d, p, "orderedList", o)),
        ("Notes_CheckList", ((Windows.System.VirtualKey)'L', "L"), (d, p, o) => NoteEditor.ToggleList(d, p, "taskList", o)),
        ("Notes_Quote", ((Windows.System.VirtualKey)'Q', "Q"), (d, p, o) => NoteEditor.ToggleWrap(d, p, "blockquote", o)),
        ("Notes_Callout", ((Windows.System.VirtualKey)'U', "U"), (d, p, o) => NoteEditor.ToggleWrap(d, p, "callout", o)),
    ];

    /// The title is the first line (D-065); the server is told shortly after it stops changing.
    private void TitleLater()
    {
        if (_title is null)
        {
            _title = DispatcherQueue.CreateTimer();
            _title.Interval = TimeSpan.FromSeconds(1);
            _title.IsRepeating = false;
            _title.Tick += async (_, _) => await SaveTitle(_open);
        }
        _title.Stop();
        _title.Start();
    }

    private async Task SaveTitle(NoteDocument? note)
    {
        _title?.Stop();
        if (note is not { Ready: true, Edited: true } || Store.Tree?.CanEdit(note.Id) != true) return;
        var title = NoteEditor.Title(note.Doc.Read());
        if (title == (Store.Tree.Node(note.Id)?.Title ?? Store.Tree.Shared(note.Id)?.Title)) return;
        await Store.WriteAsync(api => api.PatchNodeAsync(note.Id, new Dictionary<string, object?> { ["title"] = title }));
    }

    private void Edit(Action<YDoc> edit, NoteCaret? before = null, Func<NoteCaret?>? after = null, string? key = null)
    {
        if (!CanWrite) return;
        _open!.Edit(edit, before, after, key);
        TitleLater();
    }

    private void History(bool redo)
    {
        if (!CanWrite) return;
        (_anchor, _end) = (null, null);
        _typing = true;
        _caret = redo ? _open!.Redo() : _open!.Undo();
        _typing = false;
        if (_caret is null) return;
        TitleLater();
        Render(force: true);
    }

    /// A change of the blocks themselves: the note is drawn again and the caret goes where the edit says.
    private void Restructure(Func<YDoc, int[], int, NoteCaret?> edit)
    {
        if (_current is not { } line || !CanWrite) return;
        var offset = line.Box.Document.Selection.StartPosition;
        _typing = true;
        Edit(doc =>
        {
            if (NoteEditor.At(doc.Read(), line.Path) is null) NoteEditor.EnsureBlock(doc);
            _caret = edit(doc, line.Path, offset);
        }, new(line.Path, offset), () => _caret);
        _typing = false;
        if (_caret is not null) Render(force: true);
    }

    private static string TextOf(RichEditBox box)
    {
        box.Document.GetText(TextGetOptions.None, out var text);
        // the control ends every document with a paragraph mark of its own
        if (text.EndsWith('\r')) text = text[..^1];
        return text.Replace('\r', '\n').Replace('\v', '\n');
    }

    private RichEditBox Line(YNode block, int[] path, double size, bool strong)
    {
        var box = new RichEditBox
        {
            FontSize = size, TextWrapping = TextWrapping.Wrap, BorderThickness = new(0), Background = Clear, Padding = new(0, 1, 0, 1),
            MinHeight = 0, AcceptsReturn = true, IsReadOnly = !CanWrite, SelectionFlyout = null, AllowDrop = false,
            DisabledFormattingAccelerators = DisabledFormattingAccelerators.All,
        };
        foreach (var key in new[] { "TextControlBackgroundPointerOver", "TextControlBackgroundFocused", "TextControlBorderBrushPointerOver", "TextControlBorderBrushFocused" })
            box.Resources[key] = Clear;
        box.Resources["TextControlBorderThemeThicknessFocused"] = new Thickness(0);
        box.Resources["TextControlThemeMinHeight"] = 0d;
        if (strong) box.FontWeight = FontWeights.SemiBold;
        if (block.Tag == "codeBlock") box.FontFamily = new("Cascadia Mono, Consolas");
        AutomationProperties.SetAutomationId(box, "Line" + string.Join("_", path));

        var readOnly = box.IsReadOnly;
        box.IsReadOnly = false;
        box.Document.UndoLimit = 0;
        box.Document.SetText(TextSetOptions.None, NoteEditor.Flat(block));
        Decorate(box, block);
        box.IsReadOnly = readOnly;

        box.GotFocus += (_, _) => _current = (path, box);
        box.TextChanged += (_, _) =>
        {
            if (!_lines.Any(l => l.Box == box) || !CanWrite) return;
            var text = TextOf(box);
            var doc = _open!.Doc;
            var now = NoteEditor.At(doc.Read(), path);
            var old = now is null ? "" : NoteEditor.Flat(now);
            if (text == old) return;
            var caret = box.Document.Selection.EndPosition;
            _typing = true;
            Edit(d =>
            {
                if (now is null) NoteEditor.EnsureBlock(d);
                NoteEditor.SetText(d, path, text, caret);
            }, new(path, Math.Max(0, caret - (text.Length - old.Length))), () => new(path, caret), "type" + string.Join("_", path));
            _typing = false;
            _drawn = Signature();
            // a link or a mention went as a whole: show what is left
            var left = NoteEditor.At(_open.Doc.Read(), path);
            if (left is not null && NoteEditor.Flat(left) != text)
            {
                _caret = new(path, Math.Min(caret, NoteEditor.Flat(left).Length));
                Render(force: true);
            }
        };
        box.PreviewKeyDown += (_, e) => OnKey(path, box, e);
        box.Paste += async (_, e) =>
        {
            e.Handled = true;
            var content = Clipboard.GetContent();
            if (content.Contains(StandardDataFormats.Text)) PasteText(path, box, await content.GetTextAsync());
        };
        box.ContextFlyout = LineMenu(path, box, TableAt(path));
        _lines.Add((path, box));
        return box;
    }

    private static void Decorate(RichEditBox box, YNode block)
    {
        var start = 0;
        var accent = ((SolidColorBrush)Theme("AccentTextFillColorPrimaryBrush")).Color;
        foreach (var piece in block.Children)
        {
            if (!piece.IsText)
            {
                // a link or a mention reads as one, in the accent colour
                var length = NoteEditor.Label(piece).Length;
                box.Document.GetRange(start, start + length).CharacterFormat.ForegroundColor = accent;
                start += length;
                continue;
            }
            foreach (var run in piece.Runs)
            {
                var format = box.Document.GetRange(start, start + run.Text.Length).CharacterFormat;
                start += run.Text.Length;
                if (run.Marks.ContainsKey("bold")) format.Bold = FormatEffect.On;
                if (run.Marks.ContainsKey("italic")) format.Italic = FormatEffect.On;
                if (run.Marks.ContainsKey("strike")) format.Strikethrough = FormatEffect.On;
                if (run.Marks.ContainsKey("underline")) format.Underline = UnderlineType.Single;
                if (run.Marks.ContainsKey("code")) format.Name = "Cascadia Mono";
                if (run.Marks.ContainsKey("link")) format.ForegroundColor = accent;
            }
        }
    }

    // ---- tables ----

    private sealed record Cell(int[] Table, int Row, int Column);

    private Cell? TableAt(int[] path)
    {
        if (path.Length < 4 || _open is null) return null;
        return NoteEditor.At(_open.Doc.Read(), path[..^1])?.Tag is "tableCell" or "tableHeader" ? new(path[..^3], path[^3], path[^2]) : null;
    }

    private void ChangeTable(Action<YDoc> change, int[] focus)
    {
        _typing = true;
        Edit(change);
        _typing = false;
        _caret = new(focus, 0);
        Render(force: true);
    }

    private MenuFlyout LineMenu(int[] path, RichEditBox box, Cell? at)
    {
        var menu = new MenuFlyout();
        void Add(string key, Action action, bool writes = true)
        {
            var item = new MenuFlyoutItem { Text = Loc.Get(key), IsEnabled = !writes || CanWrite };
            item.Click += (_, _) => action();
            menu.Items.Add(item);
        }
        Add("Notes_Cut", () => box.Document.Selection.Cut());
        Add("Notes_Copy", () => box.Document.Selection.Copy(), writes: false);
        Add("Notes_Paste", async () =>
        {
            var content = Clipboard.GetContent();
            if (content.Contains(StandardDataFormats.Text)) PasteText(path, box, await content.GetTextAsync());
        });
        Add("Notes_Comment", () =>
        {
            var marked = box.Document.Selection.Text.Replace('\r', ' ').Trim();
            if (marked.Length > 0) CommentOn(marked);
        }, writes: false);
        if (at is not { } cell) return menu;
        menu.Items.Add(new MenuFlyoutSeparator());
        int[] Line(int row, int column) => [.. cell.Table, row, column, 0];
        Add("Notes_RowAbove", () => ChangeTable(d => NoteEditor.InsertRow(d, cell.Table, cell.Row), Line(cell.Row, cell.Column)));
        Add("Notes_RowBelow", () => ChangeTable(d => NoteEditor.InsertRow(d, cell.Table, cell.Row + 1), Line(cell.Row + 1, cell.Column)));
        Add("Notes_ColumnLeft", () => ChangeTable(d => NoteEditor.InsertColumn(d, cell.Table, cell.Column), Line(cell.Row, cell.Column)));
        Add("Notes_ColumnRight", () => ChangeTable(d => NoteEditor.InsertColumn(d, cell.Table, cell.Column + 1), Line(cell.Row, cell.Column + 1)));
        menu.Items.Add(new MenuFlyoutSeparator());
        Add("Notes_DeleteRow", () => ChangeTable(d => NoteEditor.DeleteRow(d, cell.Table, cell.Row), Line(Math.Max(0, cell.Row - 1), cell.Column)));
        Add("Notes_DeleteColumn", () => ChangeTable(d => NoteEditor.DeleteColumn(d, cell.Table, cell.Column), Line(cell.Row, Math.Max(0, cell.Column - 1))));
        Add("Notes_DeleteTable", () => ChangeTable(d => NoteEditor.DeleteTable(d, cell.Table), cell.Table));
        return menu;
    }

    /// Tab goes to the next cell, Shift+Tab back; past the last one a new row begins.
    private void TabInTable(int[] path, Cell cell, bool back)
    {
        var table = NoteEditor.At(_open!.Doc.Read(), cell.Table)!;
        var index = _lines.FindIndex(l => l.Path.SequenceEqual(path));
        var next = back
            ? _lines.Take(index).LastOrDefault(l => InTable(l.Path, cell.Table) && !SameCell(l.Path, path))
            : _lines.Skip(index + 1).FirstOrDefault(l => InTable(l.Path, cell.Table) && !SameCell(l.Path, path));
        if (next.Box is { } box)
        {
            box.Focus(FocusState.Programmatic);
            box.Document.Selection.SetRange(0, TextOf(box).Length);
        }
        else if (!back && CanWrite)
            ChangeTable(d => NoteEditor.InsertRow(d, cell.Table, table.Children.Count), [.. cell.Table, table.Children.Count, 0, 0]);

        static bool InTable(int[] line, int[] table) => line.Length > table.Length && line.AsSpan(0, table.Length).SequenceEqual(table);
        static bool SameCell(int[] a, int[] b) => a.AsSpan(0, a.Length - 1).SequenceEqual(b.AsSpan(0, b.Length - 1));
    }

    private static bool Held(VirtualKey key) => InputKeyboardSource.GetKeyStateForCurrentThread(key).HasFlag(CoreVirtualKeyStates.Down);

    private void OnKey(int[] path, RichEditBox box, KeyRoutedEventArgs e)
    {
        var selection = box.Document.Selection;
        var (start, end) = (selection.StartPosition, selection.EndPosition);
        var length = TextOf(box).Length;
        var index = _lines.FindIndex(l => l.Box == box);
        if (Held(VirtualKey.Control) && Held(VirtualKey.Shift) && Styles().FirstOrDefault(s => s.Shortcut.Code == e.Key) is { Apply: { } apply })
        {
            e.Handled = true;
            Restructure(apply.Invoke);
            return;
        }

        void Go(int to, bool atEnd)
        {
            if (to < 0 || to >= _lines.Count) return;
            var other = _lines[to].Box;
            other.Focus(FocusState.Programmatic);
            var at = atEnd ? TextOf(other).Length : 0;
            other.Document.Selection.SetRange(at, at);
            e.Handled = true;
        }

        var shift = Held(VirtualKey.Shift);
        if (e.Key == VirtualKey.Tab && TableAt(path) is { } cell)
        {
            e.Handled = true;
            TabInTable(path, cell, shift);
            return;
        }
        // selecting past the edge of the line goes on in the next one
        if (shift && index >= 0 && e.Key is VirtualKey.Up or VirtualKey.Down or VirtualKey.Left or VirtualKey.Right)
        {
            var up = e.Key is VirtualKey.Up or VirtualKey.Left;
            var moving = up ? start : end;
            var leaves = e.Key is VirtualKey.Left or VirtualKey.Right ? moving == (up ? 0 : length) : true;
            if (e.Key is VirtualKey.Up or VirtualKey.Down)
            {
                box.Document.GetRange(moving, moving).GetRect(PointOptions.ClientCoordinates, out var here, out _);
                box.Document.GetRange(up ? 0 : length, up ? 0 : length).GetRect(PointOptions.ClientCoordinates, out var there, out _);
                leaves = Math.Abs(here.Y - there.Y) < 2;
            }
            var to = index + (up ? -1 : 1);
            if (leaves && to >= 0 && to < _lines.Count)
            {
                e.Handled = true;
                var other = TextOf(_lines[to].Box).Length;
                var column = e.Key switch { VirtualKey.Left => other, VirtualKey.Right => 0, _ => Math.Min(moving, other) };
                Extend(new(index, up ? end : start), new(to, column));
            }
            return;
        }
        if (e.Key == VirtualKey.Up || e.Key == VirtualKey.Down)
        {
            if (start != end) return;
            // only from the first or last line of the box does the caret leave it
            box.Document.Selection.GetRect(PointOptions.ClientCoordinates, out var here, out _);
            var edge = e.Key == VirtualKey.Up ? 0 : length;
            box.Document.GetRange(edge, edge).GetRect(PointOptions.ClientCoordinates, out var there, out _);
            if (Math.Abs(here.Y - there.Y) < 2) Go(index + (e.Key == VirtualKey.Up ? -1 : 1), e.Key == VirtualKey.Up);
            return;
        }
        if (e.Key == VirtualKey.A && Held(VirtualKey.Control) && _lines.Count > 1 && start == 0 && end >= length)
        {
            // the first Ctrl+A takes the line, the next one the whole note
            e.Handled = true;
            SelectAll();
            return;
        }
        if (e.Key == VirtualKey.Left && start == 0 && end == 0) { Go(index - 1, true); return; }
        if (e.Key == VirtualKey.Right && start == length && end == length) { Go(index + 1, false); return; }
        if (!CanWrite) return;

        if (Held(VirtualKey.Control))
        {
            if (e.Key is VirtualKey.Z or VirtualKey.Y)
            {
                e.Handled = true;
                History(redo: e.Key == VirtualKey.Y || shift);
                return;
            }
            var mark = e.Key switch { VirtualKey.B => "bold", VirtualKey.I => "italic", VirtualKey.U => "underline", _ => null };
            if (mark is null) return;
            e.Handled = true;
            if (start == end) return;
            _typing = true;
            Edit(doc => NoteEditor.ToggleMark(doc, path, start, end - start, mark));
            _typing = false;
            _caret = new(path, end);
            Render(force: true);
        }
        else if (e.Key == VirtualKey.Enter)
        {
            e.Handled = true;
            _current = (path, box);
            Restructure((doc, at, _) =>
            {
                if (end > start) NoteEditor.ReplaceRange(doc, at, start, end - start, "");
                return NoteEditor.Split(doc, at, start);
            });
        }
        else if (e.Key == VirtualKey.Back && start == 0 && end == 0)
        {
            e.Handled = true;
            _current = (path, box);
            Restructure((doc, at, _) => NoteEditor.Backspace(doc, at));
        }
    }

    /// Plain text only; every further line becomes a block of its own. Returns the place after what went in.
    private static NoteCaret Insert(YDoc doc, NoteCaret at, string pasted)
    {
        var rows = pasted.ReplaceLineEndings("\n").Split('\n');
        NoteEditor.ReplaceRange(doc, at.Path, at.Offset, 0, rows[0]);
        var caret = at with { Offset = at.Offset + rows[0].Length };
        foreach (var row in rows.Skip(1))
        {
            caret = NoteEditor.Split(doc, caret.Path, caret.Offset);
            NoteEditor.ReplaceRange(doc, caret.Path, 0, 0, row);
            caret = caret with { Offset = row.Length };
        }
        return caret;
    }

    private void PasteText(int[] path, RichEditBox box, string pasted)
    {
        if (!CanWrite) return;
        var selection = box.Document.Selection;
        var (start, end) = (selection.StartPosition, selection.EndPosition);
        _current = (path, box);
        Restructure((doc, at, _) =>
        {
            NoteEditor.ReplaceRange(doc, at, start, end - start, "");
            return Insert(doc, new(at, start), pasted);
        });
    }

    private string Signature() => _open is null ? "" : JsonSerializer.Serialize(_open.Doc.Read()) + CanWrite + string.Join("|", Chips());

    /// The document changed: the text, or the values of the properties shown beside it.
    private void NoteChanged()
    {
        Render(force: false);
        // not while something is being written in the panel
        if (!_commentsOpen) DrawInfo();
    }

    private void DrawNote() => Render(force: false);

    private void AddChips()
    {
        var chips = Chips();
        if (chips.Count == 0) return;
        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, Margin = new(0, 0, 0, 6) };
        foreach (var chip in chips) row.Children.Add(Pill(chip));
        _body.Children.Add(row);
    }

    private void Render(bool force)
    {
        if (_open is not { } note) { _body.Children.Clear(); _lines.Clear(); _tools.Visibility = _toolsRight.Visibility = Visibility.Collapsed; _drawn = ""; return; }
        if (_typing) return;
        var signature = Signature();
        if (!force && signature == _drawn) return;
        _drawn = signature;
        // a change from elsewhere keeps the caret in its line
        if (_caret is null && _current is { } line && line.Box.FocusState != FocusState.Unfocused)
            _caret = new(line.Path, line.Box.Document.Selection.StartPosition);
        _body.Children.Clear();
        _lines.Clear();
        _current = null;
        (_anchor, _end, _pressed) = (null, null, null);
        _tools.Visibility = CanWrite ? Visibility.Visible : Visibility.Collapsed;
        _toolsRight.Visibility = Visibility.Visible;
        if (_share is not null) _share.Visibility = MayShare ? Visibility.Visible : Visibility.Collapsed;

        var changed = Store.Tree?.Node(note.Id)?.ChangedAt ?? Store.Tree?.Shared(note.Id)?.ChangedAt;
        if (NoteTree.Time(changed) is { } at)
            _body.Children.Add(new TextBlock
            {
                Text = at.ToLocalTime().ToString(Loc.Get("Notes_Date"), Culture), FontSize = 12, Foreground = Theme("TextFillColorSecondaryBrush"),
            });
        var blocks = note.Doc.Read();
        for (var i = 0; i < blocks.Count; i++)
        {
            Block(blocks[i], [i], _body, i == 0);
            if (i == 0) AddChips();
        }
        // an empty note: a line to type in, the paragraph is made with the first letter
        if (blocks.Count == 0 && note.Ready) _body.Children.Add(Line(new YNode("paragraph", [], [], []), [0], 28, true));

        if (_caret is not { } caret) return;
        _caret = null;
        if (_lines.FirstOrDefault(l => l.Path.SequenceEqual(caret.Path)).Box is not { } target) return;
        void Place()
        {
            target.Focus(FocusState.Programmatic);
            target.Document.Selection.SetRange(caret.Offset, caret.Offset);
            _current = (caret.Path, target);
        }
        target.Loaded += (_, _) => Place();
    }
}
