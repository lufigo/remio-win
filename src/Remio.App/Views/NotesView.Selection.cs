using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Remio.Core.Notes;
using Windows.ApplicationModel.DataTransfer;
using Windows.Foundation;
using Windows.System;

namespace Remio_App.Views;

/// Selecting text over several lines. Within one line the box's own selection does; as soon as it reaches another line,
/// the lines are highlighted here and an unseen box takes the keys, so that typing replaces the selection.
public sealed partial class NotesView
{
    private readonly record struct Spot(int Line, int Offset);

    private readonly TextBox _keys = new() { Width = 1, Height = 1, MinWidth = 0, MinHeight = 0, Opacity = 0, IsTabStop = true, IsHitTestVisible = false, IsSpellCheckEnabled = false, AcceptsReturn = false, HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top };
    private Spot? _anchor, _end;
    private Spot? _pressed;

    private bool Selecting => _anchor is { } a && _end is { } e && a.Line != e.Line && a.Line < _lines.Count && e.Line < _lines.Count;

    private (Spot From, Spot To) Ordered()
    {
        var (a, e) = (_anchor!.Value, _end!.Value);
        return a.Line < e.Line ? (a, e) : (e, a);
    }

    private NoteCaret Caret(Spot s) => new(_lines[s.Line].Path, s.Offset);

    private void BuildSelection()
    {
        _body.AddHandler(PointerPressedEvent, new PointerEventHandler(OnPressed), true);
        _body.AddHandler(PointerMovedEvent, new PointerEventHandler(OnMoved), true);
        _body.AddHandler(PointerReleasedEvent, new PointerEventHandler(OnReleased), true);
        _keys.PreviewKeyDown += OnSelectionKey;
        // TextChanged comes with drawing, which this box never does
        _keys.TextChanging += (_, _) => DispatcherQueue.TryEnqueue(TypeOver);
        _keys.Paste += async (_, e) =>
        {
            e.Handled = true;
            var content = Clipboard.GetContent();
            if (content.Contains(StandardDataFormats.Text)) Paste(await content.GetTextAsync());
        };
    }

    // ---- with the mouse ----

    /// The line under a point of the note, or the nearest one.
    private Spot? SpotAt(Point point)
    {
        var best = -1;
        var distance = double.MaxValue;
        for (var i = 0; i < _lines.Count; i++)
        {
            var box = _lines[i].Box;
            var area = box.TransformToVisual(_body).TransformBounds(new Rect(0, 0, box.ActualWidth, box.ActualHeight));
            var dy = Math.Max(0, Math.Max(area.Top - point.Y, point.Y - area.Bottom));
            var dx = Math.Max(0, Math.Max(area.Left - point.X, point.X - area.Right));
            var d = dy * 1000 + dx;
            if (d < distance) (best, distance) = (i, d);
        }
        if (best < 0) return null;
        var target = _lines[best].Box;
        var local = _body.TransformToVisual(target).TransformPoint(point);
        var inside = new Point(Math.Clamp(local.X, 0, Math.Max(0, target.ActualWidth - 1)), Math.Clamp(local.Y, 0, Math.Max(0, target.ActualHeight - 1)));
        var range = target.Document.GetRangeFromPoint(inside, PointOptions.ClientCoordinates);
        var offset = local.Y < 0 ? 0 : local.Y > target.ActualHeight ? TextOf(target).Length : Math.Min(range.StartPosition, TextOf(target).Length);
        return new(best, offset);
    }

    private void OnPressed(object sender, PointerRoutedEventArgs e)
    {
        var point = e.GetCurrentPoint(_body);
        if (!point.Properties.IsLeftButtonPressed || SpotAt(point.Position) is not { } spot) return;
        if (Held(VirtualKey.Shift) && (_anchor ?? CurrentSpot()) is { } from && from.Line != spot.Line)
        {
            Extend(from, spot);
            return;
        }
        ClearSelection();
        _pressed = spot;
    }

    private void OnMoved(object sender, PointerRoutedEventArgs e)
    {
        if (_pressed is not { } from) return;
        var point = e.GetCurrentPoint(_body);
        if (!point.Properties.IsLeftButtonPressed) { _pressed = null; return; }
        if (SpotAt(point.Position) is not { } spot) return;
        if (spot.Line == from.Line && !Selecting) return;
        (_anchor, _end) = (from, spot);
        Highlight();
    }

    private void OnReleased(object sender, PointerRoutedEventArgs e)
    {
        _pressed = null;
        if (Selecting) Settle();
    }

    // ---- state ----

    private Spot? CurrentSpot()
    {
        if (_current is not { } line) return null;
        var index = _lines.FindIndex(l => l.Box == line.Box);
        return index < 0 ? null : new(index, line.Box.Document.Selection.EndPosition);
    }

    private void Extend(Spot from, Spot to)
    {
        (_anchor, _end) = (from, to);
        if (from.Line == to.Line)
        {
            // back in one line: its own selection takes over
            ClearSelection();
            var box = _lines[to.Line].Box;
            box.Focus(FocusState.Programmatic);
            box.Document.Selection.SetRange(from.Offset, to.Offset);
            return;
        }
        Highlight();
        Settle();
    }

    /// The keys go to the unseen box; the boxes of the lines show only the highlight.
    private void Settle() => DispatcherQueue.TryEnqueue(() =>
    {
        if (!Selecting) return;
        var box = _lines[_anchor!.Value.Line].Box;
        box.Document.Selection.SetRange(_anchor.Value.Offset, _anchor.Value.Offset);
        _keys.Text = "";
        _keys.Focus(FocusState.Programmatic);
    });

    private void SelectAll()
    {
        if (_lines.Count < 2) return;
        _anchor = new(0, 0);
        _end = new(_lines.Count - 1, TextOf(_lines[^1].Box).Length);
        Highlight();
        Settle();
    }

    private void ClearSelection()
    {
        if (_anchor is null) return;
        (_anchor, _end) = (null, null);
        Highlight();
    }

    private void Highlight()
    {
        var accent = (Windows.UI.Color)Application.Current.Resources[ActualTheme == ElementTheme.Light ? "SystemAccentColorLight2" : "SystemAccentColorDark2"];
        var (from, to) = Selecting ? Ordered() : default;
        for (var i = 0; i < _lines.Count; i++)
        {
            var box = _lines[i].Box;
            var length = TextOf(box).Length;
            var readOnly = box.IsReadOnly;
            box.IsReadOnly = false;
            box.Document.GetRange(0, length).CharacterFormat.BackgroundColor = TextConstants.AutoColor;
            if (Selecting && i >= from.Line && i <= to.Line)
            {
                var start = i == from.Line ? Math.Min(from.Offset, length) : 0;
                var end = i == to.Line ? Math.Min(to.Offset, length) : length;
                box.Document.GetRange(start, end).CharacterFormat.BackgroundColor = accent;
            }
            box.IsReadOnly = readOnly;
        }
    }

    // ---- with a selection ----

    /// Removes the selected lines' text and does `then` at the place left, as one step to take back.
    private void ReplaceSelection(Func<YDoc, NoteCaret, NoteCaret?>? then = null)
    {
        if (!Selecting || !CanWrite) return;
        var (from, to) = Ordered();
        var (first, last) = (Caret(from), Caret(to));
        (_anchor, _end) = (null, null);
        _typing = true;
        Edit(doc =>
        {
            var caret = NoteEditor.DeleteRange(doc, first, last);
            _caret = then?.Invoke(doc, caret) ?? caret;
        }, first, () => _caret);
        _typing = false;
        Render(force: true);
    }

    private void TypeOver()
    {
        var typed = _keys.Text;
        if (typed.Length == 0 || !Selecting) return;
        _keys.Text = "";
        ReplaceSelection((doc, at) =>
        {
            NoteEditor.ReplaceRange(doc, at.Path, at.Offset, 0, typed);
            return at with { Offset = at.Offset + typed.Length };
        });
    }

    private void Paste(string pasted) => ReplaceSelection((doc, at) => Insert(doc, at, pasted));

    private void Copy()
    {
        if (!Selecting || _open is null) return;
        var (from, to) = Ordered();
        var package = new DataPackage();
        package.SetText(NoteEditor.Text(_open.Doc.Read(), Caret(from), Caret(to)).ReplaceLineEndings("\r\n"));
        Clipboard.SetContent(package);
    }

    private void OnSelectionKey(object sender, KeyRoutedEventArgs e)
    {
        if (!Selecting) return;
        var (from, to) = Ordered();
        var control = Held(VirtualKey.Control);
        var shift = Held(VirtualKey.Shift);
        e.Handled = true;
        switch (e.Key)
        {
            case VirtualKey.Delete or VirtualKey.Back:
                ReplaceSelection();
                break;
            case VirtualKey.Enter:
                ReplaceSelection((doc, at) => NoteEditor.Split(doc, at.Path, at.Offset));
                break;
            case VirtualKey.C when control:
                Copy();
                break;
            case VirtualKey.X when control:
                Copy();
                ReplaceSelection();
                break;
            case VirtualKey.A when control:
                SelectAll();
                break;
            case VirtualKey.Z when control && !shift:
                History(redo: false);
                break;
            case VirtualKey.Y when control:
            case VirtualKey.Z when control:
                History(redo: true);
                break;
            case VirtualKey.B or VirtualKey.I or VirtualKey.U when control:
                var mark = e.Key == VirtualKey.B ? "bold" : e.Key == VirtualKey.I ? "italic" : "underline";
                Mark(mark);
                break;
            case VirtualKey.Up or VirtualKey.Down or VirtualKey.Left or VirtualKey.Right when shift:
                var spot = _end!.Value;
                var length = TextOf(_lines[spot.Line].Box).Length;
                var next = e.Key switch
                {
                    VirtualKey.Up when spot.Line > 0 => new Spot(spot.Line - 1, spot.Offset),
                    VirtualKey.Down when spot.Line < _lines.Count - 1 => new Spot(spot.Line + 1, spot.Offset),
                    VirtualKey.Left when spot.Offset > 0 => spot with { Offset = spot.Offset - 1 },
                    VirtualKey.Left when spot.Line > 0 => new Spot(spot.Line - 1, TextOf(_lines[spot.Line - 1].Box).Length),
                    VirtualKey.Right when spot.Offset < length => spot with { Offset = spot.Offset + 1 },
                    VirtualKey.Right when spot.Line < _lines.Count - 1 => new Spot(spot.Line + 1, 0),
                    _ => spot,
                };
                Extend(_anchor!.Value, next with { Offset = Math.Min(next.Offset, TextOf(_lines[next.Line].Box).Length) });
                break;
            case VirtualKey.Escape or VirtualKey.Up or VirtualKey.Left or VirtualKey.Down or VirtualKey.Right or VirtualKey.Home or VirtualKey.End:
                var back = e.Key is VirtualKey.Up or VirtualKey.Left or VirtualKey.Home ? from : to;
                ClearSelection();
                var target = _lines[back.Line].Box;
                target.Focus(FocusState.Programmatic);
                target.Document.Selection.SetRange(back.Offset, back.Offset);
                break;
            default:
                e.Handled = false;
                break;
        }
    }

    private void Mark(string mark)
    {
        if (!Selecting || !CanWrite) return;
        var (from, to) = Ordered();
        var (anchor, end) = (_anchor, _end);
        var lines = Enumerable.Range(from.Line, to.Line - from.Line + 1).Select(i => (
            _lines[i].Path,
            Start: i == from.Line ? from.Offset : 0,
            End: i == to.Line ? to.Offset : TextOf(_lines[i].Box).Length)).ToList();
        _typing = true;
        Edit(doc =>
        {
            foreach (var line in lines) NoteEditor.ToggleMark(doc, line.Path, line.Start, line.End - line.Start, mark);
        });
        _typing = false;
        Render(force: true);
        (_anchor, _end) = (anchor, end);
        // the new boxes are not laid out yet
        DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () => { if (Selecting) { Highlight(); Settle(); } });
    }
}
