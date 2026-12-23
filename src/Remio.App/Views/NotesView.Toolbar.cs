using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.Windows.Storage.Pickers;
using Remio.Core.Net;
using Remio.Core.Notes;
using Remio_App.Services;

namespace Remio_App.Views;

/// What the toolbar puts into the note (design WinPoznamky): pictures and files, links to notes, mentions; and who
/// else is in it.
public sealed partial class NotesView
{
    private readonly StackPanel _present = new() { Orientation = Orientation.Horizontal, Spacing = 4, Margin = new(0, 0, 6, 0) };

    private void BuildInsertTools(Func<object, string, Action?, Button> tool)
    {
        tool(new FontIcon { Glyph = "\uE723", FontSize = 16 }, "Notes_Attach", async () => await Attach());
        var link = tool(new FontIcon { Glyph = "\uE71B", FontSize = 16 }, "Notes_LinkNote", null);
        link.Click += (_, _) => PickNote(link);
        var mention = tool(new FontIcon { Glyph = "\uE910", FontSize = 16 }, "Notes_Mention", null);
        mention.Click += (_, _) => PickPerson(mention);
        _toolsRight.Children.Insert(0, _present);
        BuildShare();
        BuildMore();
    }

    /// The line the insertion goes into and the marked part of it; without a caret the last line.
    private (int[] Path, int Start, int Length)? Target()
    {
        if (!CanWrite) return null;
        if (_current is { } line)
        {
            var selection = line.Box.Document.Selection;
            return (line.Path, selection.StartPosition, selection.EndPosition - selection.StartPosition);
        }
        var blocks = NoteEditor.TextBlocks(_open!.Doc.Read());
        if (blocks.Count == 0) return ([0], 0, 0);
        var last = blocks[^1];
        return (last.Path, NoteEditor.Flat(last.Node).Length, 0);
    }

    private void InsertInline((int[] Path, int Start, int Length) at, string tag, Dictionary<string, object?> attrs)
    {
        _typing = true;
        Edit(doc =>
        {
            if (NoteEditor.At(doc.Read(), at.Path) is null) NoteEditor.EnsureBlock(doc);
            _caret = NoteEditor.InsertInline(doc, at.Path, at.Start, at.Length, tag, attrs);
        }, new(at.Path, at.Start), () => _caret);
        _typing = false;
        Render(force: true);
    }

    private void Pick(FrameworkElement at, IEnumerable<(string Name, Action Choose)> choices, string empty)
    {
        var menu = new MenuFlyout { AllowFocusOnInteraction = false };
        foreach (var (name, choose) in choices)
        {
            var item = new MenuFlyoutItem { Text = name, AllowFocusOnInteraction = false };
            item.Click += (_, _) => choose();
            menu.Items.Add(item);
        }
        if (menu.Items.Count == 0) menu.Items.Add(new MenuFlyoutItem { Text = empty, IsEnabled = false });
        menu.ShowAt(at);
    }

    /// A link to another note of the same collection.
    private void PickNote(FrameworkElement at)
    {
        if (Target() is not { } target || Store.Tree is not { } tree) return;
        var collection = tree.Node(_open!.Id)?.CollectionId;
        Pick(at, tree.Data.Nodes.Where(n => n.IsNote && n.CollectionId == collection && n.Id != _open.Id)
            .OrderBy(n => n.Title, StringComparer.CurrentCulture)
            .Select(n => (Named(n.Title), (Action)(() => InsertInline(target, "noteLink", new() { ["noteId"] = n.Id, ["title"] = n.Title })))),
            Loc.Get("Notes_NoNotes"));
    }

    private void PickPerson(FrameworkElement at)
    {
        if (Target() is not { } target) return;
        Pick(at, _people.Select(p => (p.DisplayName, (Action)(() => InsertInline(target, "mention", new() { ["userId"] = p.UserId, ["name"] = p.DisplayName })))),
            Loc.Get("Notes_NoPeople"));
    }

    private async Task Attach()
    {
        if (Target() is not { } target || _open is not { } note) return;
        var picker = new FileOpenPicker(XamlRoot.ContentIslandEnvironment.AppWindowId);
        var files = await picker.PickMultipleFilesAsync();
        await AddFiles(note, target.Path, files.Select(f => f.Path).ToList());
    }

    /// Uploads the files to the note and puts each into a block of its own, one behind the other.
    private async Task AddFiles(NoteDocument note, int[] path, IReadOnlyList<string> files)
    {
        if (Session.Current.Api is not { } api) return;
        foreach (var file in files)
        {
            NoteFile uploaded;
            try { uploaded = await api.UploadNoteFileAsync(note.Id, file); }
            catch (Exception e) when (e is ApiException or IOException)
            {
                _problem.Message = Loc.Format("Notes_UploadFailed", Path.GetFileName(file));
                _problem.IsOpen = true;
                continue;
            }
            // the note may have been left while the file was on its way
            if (_open != note || !CanWrite) return;
            var image = uploaded.Kind == "image";
            var attrs = image
                ? new Dictionary<string, object?> { ["src"] = "/api/v1/notes/files/" + uploaded.Id, ["alt"] = uploaded.Name }
                : new Dictionary<string, object?> { ["id"] = uploaded.Id, ["name"] = uploaded.Name, ["size"] = uploaded.Size };
            _typing = true;
            Edit(doc =>
            {
                _caret = NoteEditor.InsertBlock(doc, path, image ? "image" : "attachment", attrs);
            }, new(path, 0), () => _caret);
            _typing = false;
            if (_caret is { } next) path = next.Path;
            Render(force: true);
        }
    }

    /// Initials of the others who have the note open, in their colours.
    private void DrawPeers()
    {
        _present.Children.Clear();
        foreach (var peer in (_open?.Sync.Peers ?? []).Take(5))
        {
            var color = peer.Color.StartsWith('#') && peer.Color.Length == 7 ? peer.Color : "#0067c0";
            var circle = new Grid
            {
                Width = 26, Height = 26, CornerRadius = new(13), Background = Ui.Brush(color),
                Children =
                {
                    new TextBlock
                    {
                        Text = peer.Name.Length > 0 ? System.Globalization.StringInfo.GetNextTextElement(peer.Name).ToUpper(Culture) : "?",
                        FontSize = 12, Foreground = new Microsoft.UI.Xaml.Media.SolidColorBrush(Microsoft.UI.Colors.White),
                        HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
                    },
                },
            };
            ToolTipService.SetToolTip(circle, peer.Name);
            AutomationProperties.SetName(circle, peer.Name);
            _present.Children.Add(circle);
        }
    }
}
