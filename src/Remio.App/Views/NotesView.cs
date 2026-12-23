using System.Globalization;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Documents;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using Remio.Core.Notes;
using Remio.Core.Sync;
using Remio_App.Services;

namespace Remio_App.Views;

/// The notes screen (design WinPoznamky): collections and folders, the notes of one, and the open note.
public sealed partial class NotesView : UserControl
{
    private enum Scope { Folder, Shared, Trash, Mentions }

    private readonly ListView _tree = new() { SelectionMode = ListViewSelectionMode.None, IsItemClickEnabled = true };
    private readonly ListView _notes = new() { SelectionMode = ListViewSelectionMode.None, IsItemClickEnabled = true, Padding = new(6, 0, 6, 0) };
    private readonly TextBlock _heading = new() { FontWeight = FontWeights.SemiBold };
    private readonly TextBlock _count = new() { FontSize = 12 };
    private readonly Button _newNote = new() { Content = new FontIcon { Glyph = "\uE710", FontSize = 14 }, Background = Clear, BorderThickness = new(0) };
    private readonly StackPanel _body = new() { Padding = new(40, 20, 40, 40), Spacing = 8, MaxWidth = 820, HorizontalAlignment = HorizontalAlignment.Left };
    private readonly InfoBar _problem = new() { Severity = InfoBarSeverity.Warning, IsOpen = false };
    private readonly HashSet<string> _expanded = [];

    private readonly Ellipse _syncDot = new() { Width = 8, Height = 8, VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBlock _syncText = new() { FontSize = 12 };

    private Scope _scope = Scope.Folder;
    private string? _collection, _folder, _selected;
    private NoteDocument? _open;

    private static NotesStore Store => NotesStore.Current;
    private static CultureInfo Culture => CultureInfo.CurrentUICulture;
    private static SolidColorBrush Clear => new(Microsoft.UI.Colors.Transparent);
    private static Brush Theme(string key) => (Brush)Application.Current.Resources[key];

    public NotesView()
    {
        var grid = new Grid();
        grid.ColumnDefinitions.Add(new() { Width = new(256) });
        grid.ColumnDefinitions.Add(new() { Width = new(300) });
        grid.ColumnDefinitions.Add(new());
        grid.ColumnDefinitions.Add(new() { Width = GridLength.Auto });

        _tree.Padding = new(4, 4, 8, 0);
        var narrow = new Style(typeof(ListViewItem)) { BasedOn = (Style)Application.Current.Resources["DefaultListViewItemStyle"] };
        narrow.Setters.Add(new Setter(MinHeightProperty, 34d));
        _tree.ItemContainerStyle = narrow;
        _tree.ItemClick += (_, e) => Choose((e.ClickedItem as FrameworkElement)?.Tag);
        var side = new Grid();
        side.RowDefinitions.Add(new());
        side.RowDefinitions.Add(new() { Height = GridLength.Auto });
        side.Children.Add(_tree);
        var status = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Padding = new(16, 8, 10, 10) };
        status.Children.Add(_syncDot);
        status.Children.Add(_syncText);
        Grid.SetRow(status, 1);
        side.Children.Add(status);
        grid.Children.Add(side);

        var head = new Grid { Padding = new(16, 8, 8, 8) };
        head.ColumnDefinitions.Add(new());
        head.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
        var titles = new StackPanel();
        titles.Children.Add(_heading);
        titles.Children.Add(_count);
        head.Children.Add(titles);
        AutomationProperties.SetAutomationId(_newNote, "NewNote");
        AutomationProperties.SetName(_newNote, Loc.Get("Notes_New"));
        ToolTipService.SetToolTip(_newNote, Loc.Get("Notes_New"));
        _newNote.Click += async (_, _) => await NewNote();
        Grid.SetColumn(_newNote, 1);
        head.Children.Add(_newNote);

        var middle = new Grid { Background = Theme("LayerFillColorDefaultBrush"), BorderBrush = Theme("DividerStrokeColorDefaultBrush"), BorderThickness = new(1, 0, 1, 0) };
        middle.RowDefinitions.Add(new() { Height = GridLength.Auto });
        middle.RowDefinitions.Add(new());
        middle.Children.Add(head);
        _notes.ItemClick += (_, e) => { if ((e.ClickedItem as FrameworkElement)?.Tag is string id) Show(id); };
        Grid.SetRow(_notes, 1);
        middle.Children.Add(_notes);
        Grid.SetColumn(middle, 1);
        grid.Children.Add(middle);

        var right = new Grid { Background = Theme("LayerFillColorDefaultBrush") };
        right.RowDefinitions.Add(new() { Height = GridLength.Auto });
        right.RowDefinitions.Add(new() { Height = GridLength.Auto });
        right.RowDefinitions.Add(new());
        BuildTools();
        right.Children.Add(Bar());
        Grid.SetRow(_problem, 1);
        right.Children.Add(_problem);
        BuildSelection();
        right.Children.Add(_keys);
        var scroll = new ScrollViewer { Content = _body };
        // a box keeps the number of lines it was first drawn with, so a new width draws the note again
        scroll.SizeChanged += (_, e) =>
        {
            if (e.NewSize.Width == e.PreviousSize.Width) return;
            _body.Width = Math.Min(_body.MaxWidth, e.NewSize.Width);
            Render(force: true);
        };
        Grid.SetRow(scroll, 2);
        right.Children.Add(scroll);
        Grid.SetColumn(right, 2);
        grid.Children.Add(right);
        var info = BuildInfoPane();
        Grid.SetColumn(info, 3);
        grid.Children.Add(info);
        Content = grid;

        Loaded += (_, _) =>
        {
            Store.Changed += OnChanged;
            if (Session.Current.Sync is { } sync) { sync.StateChanged += OnSync; ShowSync(sync.State); }
            Draw();
        };
        Unloaded += async (_, _) =>
        {
            Store.Changed -= OnChanged;
            if (Session.Current.Sync is { } sync) sync.StateChanged -= OnSync;
            await CloseNote();
        };
    }

    /// The tools on one line; in a column too narrow for both halves the right one goes under the left.
    private Grid Bar()
    {
        var bar = new Grid();
        bar.ColumnDefinitions.Add(new());
        bar.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
        bar.RowDefinitions.Add(new() { Height = GridLength.Auto });
        bar.RowDefinitions.Add(new() { Height = GridLength.Auto });
        Grid.SetColumn(_toolsRight, 1);
        bar.Children.Add(_tools);
        bar.Children.Add(_toolsRight);
        void Place()
        {
            var any = new Windows.Foundation.Size(double.PositiveInfinity, double.PositiveInfinity);
            _tools.Measure(any);
            _toolsRight.Measure(any);
            var under = bar.ActualWidth > 0 && _tools.DesiredSize.Width + _toolsRight.DesiredSize.Width > bar.ActualWidth;
            if (Grid.GetRow(_toolsRight) == (under ? 1 : 0)) return;
            Grid.SetRow(_toolsRight, under ? 1 : 0);
            Grid.SetColumn(_toolsRight, under ? 0 : 1);
            Grid.SetColumnSpan(_toolsRight, under ? 2 : 1);
        }
        bar.SizeChanged += (_, _) => Place();
        _toolsRight.SizeChanged += (_, _) => Place();
        _tools.SizeChanged += (_, _) => Place();
        return bar;
    }

    public async void Open()
    {
        Store.Load();
        Draw();
        await Store.RefreshAsync();
        _ = LoadMentions();
        if (_selected is not null && _open is null) Show(_selected);
    }

    public async Task Leave() => await CloseNote();

    private void OnSync(SyncState state) => DispatcherQueue.TryEnqueue(() => ShowSync(state));

    private void ShowSync(SyncState state)
    {
        var (key, brush) = state.Status switch
        {
            SyncStatus.Syncing => ("Sync_Syncing", "SystemFillColorAttentionBrush"),
            SyncStatus.Offline => ("Sync_Offline", "SystemFillColorNeutralBrush"),
            SyncStatus.Failed => ("Sync_Failed", "SystemFillColorCriticalBrush"),
            SyncStatus.AuthRequired => ("Sync_Auth", "SystemFillColorCriticalBrush"),
            _ => ("Sync_Idle", "SystemFillColorSuccessBrush"),
        };
        _syncText.Text = Loc.Get(key);
        _syncDot.Fill = Theme(brush);
    }

    private void OnChanged() => DispatcherQueue.TryEnqueue(async () => { Draw(); await LoadAround(); await LoadMentions(); });

    // ---- drawing ----

    private void Draw()
    {
        if (Store.Tree is not { } tree)
        {
            _heading.Text = "";
            _count.Text = Loc.Get("Notes_Loading");
            return;
        }
        if (_scope == Scope.Folder && (tree.Collection(_collection) is null || (_folder is not null && tree.Node(_folder) is null)))
        {
            (_collection, _folder) = (tree.Collections.FirstOrDefault()?.Id, null);
            if (_collection is not null) _expanded.Add(_collection);
        }
        DrawTree(tree);
        DrawNotes(tree);
    }

    private static Grid Row(string glyph, string text, string count, int depth, bool current, string? color = null, FrameworkElement? chevron = null)
    {
        var row = new Grid { ColumnSpacing = 8, MinHeight = 34, Padding = new(depth * 16, 0, 0, 0), Background = Clear };
        foreach (var width in new[] { new GridLength(16), GridLength.Auto, new GridLength(1, GridUnitType.Star), GridLength.Auto })
            row.ColumnDefinitions.Add(new() { Width = width });
        if (chevron is not null) row.Children.Add(chevron);
        var icon = new FontIcon { Glyph = glyph, FontSize = 14 };
        if (color is not null) icon.Foreground = Ui.Brush(color);
        Grid.SetColumn(icon, 1);
        row.Children.Add(icon);
        var label = new TextBlock { Text = text, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
        if (current) label.FontWeight = FontWeights.SemiBold;
        Grid.SetColumn(label, 2);
        row.Children.Add(label);
        var number = new TextBlock { Text = count, FontSize = 12, VerticalAlignment = VerticalAlignment.Center, Foreground = Theme("TextFillColorSecondaryBrush") };
        Grid.SetColumn(number, 3);
        row.Children.Add(number);
        AutomationProperties.SetName(row, text);
        return row;
    }

    private sealed record Place(Scope Scope, string? Collection = null, string? Folder = null);
    private sealed record Action_(string Name);

    private void DrawTree(NoteTree tree)
    {
        var items = new List<Grid>();
        var shared = tree.Data.Shared?.Count ?? 0;
        var mentions = Row("\uE910", Loc.Get("Notes_Mentions"), _mentions.Count > 0 ? _mentions.Count.ToString(Culture) : "", 0, _scope == Scope.Mentions);
        mentions.Tag = new Place(Scope.Mentions);
        items.Add(mentions);
        var top = Row("\uE77B", Loc.Get("Notes_Shared"), shared > 0 ? shared.ToString(Culture) : "", 0, _scope == Scope.Shared);
        top.Tag = new Place(Scope.Shared);
        items.Add(top);
        items.Add(new Grid
        {
            IsHitTestVisible = false,
            Children = { new TextBlock { Text = Loc.Get("Notes_Collections"), FontSize = 12, FontWeight = FontWeights.SemiBold, Margin = new(0, 12, 0, 4) } },
        });

        void Add(string collection, NoteNode? folder, string name, string? color, int depth)
        {
            var key = folder?.Id ?? collection;
            var kids = tree.Folders(collection, folder?.Id).ToList();
            var open = _expanded.Contains(key);
            Button? chevron = null;
            if (kids.Count > 0)
            {
                chevron = new Button
                {
                    Content = new FontIcon { Glyph = open ? "\uE70D" : "\uE76C", FontSize = 8 }, Padding = new(0), MinWidth = 0, Width = 16,
                    Height = 24, Background = Clear, BorderThickness = new(0),
                };
                AutomationProperties.SetName(chevron, name);
                chevron.Click += (_, _) => { if (!_expanded.Remove(key)) _expanded.Add(key); Draw(); };
            }
            var current = _scope == Scope.Folder && _collection == collection && _folder == folder?.Id;
            var row = Row("\uE8B7", name, tree.Notes(collection, folder?.Id).Count.ToString(Culture), depth, current, color, chevron);
            if (current) row.Background = Theme("SubtleFillColorSecondaryBrush");
            row.Tag = new Place(Scope.Folder, collection, folder?.Id);
            row.ContextFlyout = FolderMenu(tree, collection, folder);
            items.Add(row);
            if (open) foreach (var kid in kids) Add(collection, kid, kid.Title, kid.Color, depth + 1);
        }

        foreach (var c in tree.Collections) Add(c.Id, null, c.Name, c.Color, 0);

        // without a collection there is nothing a folder could go into
        var add = Row("\uE710", Loc.Get(tree.Collections.Count == 0 ? "Notes_NewCollection" : "Notes_NewFolder"), "", 0, false);
        add.Tag = new Action_("new");
        items.Add(add);
        var trash = Row("\uE74D", Loc.Get("Notes_Trash"), Store.Trash.Count > 0 ? Store.Trash.Count.ToString(Culture) : "", 0, _scope == Scope.Trash);
        trash.Tag = new Place(Scope.Trash);
        items.Add(trash);
        _tree.ItemsSource = items;
    }

    private MenuFlyout FolderMenu(NoteTree tree, string collection, NoteNode? folder)
    {
        var menu = new MenuFlyout();
        var c = tree.Collection(collection)!;
        MenuFlyoutItem Item(string key, Func<Task> action)
        {
            var item = new MenuFlyoutItem { Text = Loc.Get(key), IsEnabled = folder is null && key == "Notes_Delete" ? c.IsOwner : c.CanEdit };
            item.Click += async (_, _) => await action();
            menu.Items.Add(item);
            return item;
        }
        Item("Notes_NewFolder", () => NewFolder(collection, folder?.Id));
        Item("Menu_Edit", () => Rename(collection, folder));
        Item("Notes_Delete", () => Write(api => folder is null ? api.DeleteCollectionAsync(collection) : api.DeleteNodeAsync(folder.Id)));
        if (folder is null) Item("Notes_NewCollection", NewCollection);
        return menu;
    }

    private void DrawNotes(NoteTree tree)
    {
        _count.TextWrapping = TextWrapping.NoWrap;
        if (DrawFound()) return;
        var rows = new List<FrameworkElement>();
        _newNote.Visibility = _scope == Scope.Folder && tree.Collection(_collection)?.CanEdit == true ? Visibility.Visible : Visibility.Collapsed;
        if (_scope == Scope.Trash)
        {
            _heading.Text = Loc.Get("Notes_Trash");
            foreach (var c in Store.Trash.Collections) rows.Add(TrashRow(c.Name, () => Write(api => api.RestoreCollectionAsync(c.Id))));
            foreach (var n in Store.Trash.Nodes) rows.Add(TrashRow(Named(n.Title), () => Write(api => api.RestoreNodeAsync(n.Id))));
            _count.Text = rows.Count.ToString(Culture);
            _notes.ItemsSource = rows;
            return;
        }
        var items = _scope == Scope.Shared ? tree.SharedNotes() : _collection is null ? [] : tree.Notes(_collection, _folder);
        _heading.Text = _scope == Scope.Shared ? Loc.Get("Notes_Shared")
            : tree.Node(_folder)?.Title ?? tree.Collection(_collection)?.Name ?? Loc.Get("Rail_Notes/Text");
        _count.Text = Loc.Format("Notes_Count_" + (items.Count == 1 ? "one" : items.Count is >= 2 and <= 4 ? "few" : "many"), items.Count);
        var now = DateTime.Now;
        NoteGroup? last = null;
        foreach (var n in items)
        {
            var group = NoteTree.GroupOf(n.ChangedAt, now);
            if (group != last)
                rows.Add(new TextBlock
                {
                    Text = GroupName(group), FontSize = 12, FontWeight = FontWeights.SemiBold, Margin = new(8, 10, 0, 4),
                    Foreground = Theme("TextFillColorSecondaryBrush"), IsHitTestVisible = false,
                });
            last = group;
            var when = n.ChangedAt is not { } at ? "" : group.Age switch
            {
                NoteAge.Today => at.ToLocalTime().ToString("H:mm", Culture),
                NoteAge.Week => at.ToLocalTime().ToString("dddd", Culture),
                _ => Format.Date(DateOnly.FromDateTime(at.ToLocalTime().DateTime), group.Age == NoteAge.Year),
            };
            var panel = new StackPanel { Padding = new(8, 6, 8, 6), Tag = n.Id, CornerRadius = new(4), Background = n.Id == _selected ? Theme("SubtleFillColorSecondaryBrush") : Clear };
            panel.Children.Add(new TextBlock { Text = Named(n.Title), FontWeight = FontWeights.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis });
            panel.Children.Add(new TextBlock
            {
                Text = (when + " " + n.Preview.ReplaceLineEndings(" ")).Trim(), FontSize = 12, TextTrimming = TextTrimming.CharacterEllipsis,
                Foreground = Theme("TextFillColorSecondaryBrush"),
            });
            AutomationProperties.SetName(panel, Named(n.Title));
            if (tree.CanEdit(n.Id) && _scope == Scope.Folder)
            {
                var delete = new MenuFlyoutItem { Text = Loc.Get("Notes_Delete") };
                delete.Click += async (_, _) =>
                {
                    if (_selected == n.Id) { _selected = null; await CloseNote(); }
                    await Write(api => api.DeleteNodeAsync(n.Id));
                };
                panel.ContextFlyout = new MenuFlyout { Items = { delete } };
            }
            rows.Add(panel);
        }
        _notes.ItemsSource = rows;
    }

    private static string Named(string title) => title.Length > 0 ? title : Loc.Get("Notes_Untitled");

    private static string GroupName(NoteGroup g) => g.Age switch
    {
        NoteAge.Today => Loc.Get("Date_Today"),
        NoteAge.Week => Loc.Get("Notes_Week"),
        NoteAge.Month => Capital(new DateTime(g.Year, g.Month, 1).ToString("MMMM", Culture)),
        NoteAge.Year => g.Year.ToString(Culture),
        _ => Loc.Get("Notes_Undated"),
    };

    private static string Capital(string s) => s.Length == 0 ? s : char.ToUpper(s[0], Culture) + s[1..];

    private static StackPanel TrashRow(string title, Func<Task> restore)
    {
        var row = new StackPanel { Padding = new(8, 6, 8, 6), Spacing = 4 };
        row.Children.Add(new TextBlock { Text = title, TextTrimming = TextTrimming.CharacterEllipsis });
        var button = new HyperlinkButton { Content = Loc.Get("Trash_Restore"), Padding = new(0) };
        button.Click += async (_, _) => await restore();
        row.Children.Add(button);
        return row;
    }

    // ---- choosing and writing ----

    private async void Choose(object? tag)
    {
        if (tag is Action_)
        {
            if (_collection is null) await NewCollection();
            else await NewFolder(_collection, _folder);
            return;
        }
        if (tag is not Place p) return;
        if (_query.Length > 0)
        {
            (_query, _hits) = ("", []);
            SearchDropped?.Invoke();
        }
        (_scope, _collection, _folder) = (p.Scope, p.Collection ?? _collection, p.Folder);
        if (p.Folder is { } folder) _expanded.Add(folder);
        else if (p.Collection is { } c) _expanded.Add(c);
        Draw();
    }

    private async Task Write(Func<Remio.Core.Net.ApiClient, Task> write)
    {
        _problem.IsOpen = false;
        if (await Store.WriteAsync(write)) return;
        _problem.Message = Loc.Get("Notes_Offline");
        _problem.IsOpen = true;
    }

    private async Task<string?> AskName(string title, string current)
    {
        var box = new TextBox { Text = current };
        AutomationProperties.SetAutomationId(box, "NoteName");
        var dialog = new ContentDialog
        {
            XamlRoot = XamlRoot, Title = title, Content = box, RequestedTheme = ActualTheme, DefaultButton = ContentDialogButton.Primary,
            PrimaryButtonText = Loc.Get("Dialog_Save"), CloseButtonText = Loc.Get("Dialog_Cancel"), IsPrimaryButtonEnabled = current.Length > 0,
        };
        box.TextChanged += (_, _) => dialog.IsPrimaryButtonEnabled = box.Text.Trim().Length > 0;
        return await dialog.ShowAsync() == ContentDialogResult.Primary ? box.Text.Trim() : null;
    }

    private async Task NewCollection()
    {
        if (await AskName(Loc.Get("Notes_NewCollection"), "") is not { } name || Store.Tree is not { } tree) return;
        var id = Uuid7.New();
        (_scope, _collection, _folder) = (Scope.Folder, id, null);
        await Write(api => api.CreateCollectionAsync(id, name, null, tree.CollectionPositionLast()));
    }

    private async Task NewFolder(string collection, string? parent)
    {
        if (await AskName(Loc.Get("Notes_NewFolder"), "") is not { } name || Store.Tree is not { } tree) return;
        _expanded.Add(parent ?? collection);
        await Write(api => api.CreateNodeAsync(Uuid7.New(), collection, parent, "folder", name, tree.PositionLast(collection, parent)));
    }

    private async Task Rename(string collection, NoteNode? folder)
    {
        var current = folder?.Title ?? Store.Tree?.Collection(collection)?.Name ?? "";
        if (await AskName(Loc.Get("Menu_Edit"), current) is not { } name || name == current) return;
        await Write(api => folder is null
            ? api.PatchCollectionAsync(collection, new Dictionary<string, object?> { ["name"] = name })
            : api.PatchNodeAsync(folder.Id, new Dictionary<string, object?> { ["title"] = name }));
    }

    private async Task NewNote()
    {
        if (Store.Tree is not { } tree || _collection is not { } collection) return;
        var id = Uuid7.New();
        var folder = _folder;
        await Write(api => api.CreateNodeAsync(id, collection, folder, "note", "", tree.PositionLast(collection, folder)));
        if (Store.Tree?.Node(id) is not null) Show(id);
    }

    // ---- the open note ----

    private async Task CloseNote()
    {
        if (_open is not { } note) return;
        await SaveTitle(note);
        if (_open != note) return;
        _open = null;
        _caret = null;
        note.Changed -= NoteChanged;
        note.PeersChanged -= DrawPeers;
        ForgetAround();
        Render(force: true);
        DrawPeers();
        await note.CloseAsync();
        // the preview and the time of the change come with the tree
        _ = Store.RefreshAsync();
    }

    private async void Show(string id)
    {
        if (_open?.Id == id) return;
        _selected = id;
        await CloseNote();
        Draw();
        // another note may have been chosen while the last one was closing
        if (_selected != id || _open is not null || Session.Current.Api is not { } api) return;
        var me = new NotePeer(Session.Current.Database.GetMeta("user_name") ?? "", "#0067c0");
        _open = new NoteDocument(id, api, me, DispatcherQueue);
        _open.Changed += NoteChanged;
        _open.PeersChanged += DrawPeers;
        _open.Open();
        DrawNote();
        DrawInfo();
        await LoadAround();
    }

    private void Block(YNode n, int[] path, Panel into, bool title = false)
    {
        switch (n.Tag)
        {
            case "paragraph" or "heading" or "detailsSummary" or "codeBlock":
                var level = n.Tag == "heading" ? (int?)n.Attrs["level"] ?? 1 : 0;
                var size = title ? 28 : level switch { 1 => 24, 2 => 20, 3 => 17, _ => 14 };
                var strong = title || level > 0 || n.Tag == "detailsSummary";
                FrameworkElement line;
                if (NoteEditor.CanEdit(n)) line = Line(n, path, size, strong);
                else
                {
                    var text = Inline(n, size);
                    if (strong) text.FontWeight = FontWeights.SemiBold;
                    line = text;
                }
                if (level > 0 && !title) line.Margin = new(0, 10, 0, 0);
                into.Children.Add(n.Tag == "codeBlock" ? Boxed(line) : line);
                break;
            case "bulletList" or "orderedList" or "taskList":
                var number = (int?)n.Attrs["start"] ?? 1;
                for (var i = 0; i < n.Children.Count; i++)
                {
                    var item = n.Children[i];
                    int[] at = [.. path, i];
                    FrameworkElement mark;
                    if (n.Tag == "taskList")
                    {
                        var check = new CheckBox { IsChecked = (bool?)item.Attrs["checked"] == true, IsEnabled = CanWrite, MinWidth = 0, MinHeight = 0, Height = 22, Padding = new(0) };
                        AutomationProperties.SetName(check, item.Text);
                        check.Click += (_, _) =>
                        {
                            _typing = true;
                            Edit(doc => NoteEditor.Check(doc, at, check.IsChecked == true));
                            _typing = false;
                            _drawn = Signature();
                        };
                        mark = check;
                    }
                    else mark = new TextBlock { Text = n.Tag == "orderedList" ? number++ + "." : "•", MinWidth = 20, Margin = new(0, 2, 0, 0) };
                    mark.VerticalAlignment = VerticalAlignment.Top;
                    var row = new Grid { ColumnSpacing = 8 };
                    row.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
                    row.ColumnDefinitions.Add(new());
                    row.Children.Add(mark);
                    var content = new StackPanel { Spacing = 4, VerticalAlignment = VerticalAlignment.Center };
                    for (var j = 0; j < item.Children.Count; j++) Block(item.Children[j], [.. at, j], content);
                    Grid.SetColumn(content, 1);
                    row.Children.Add(content);
                    into.Children.Add(row);
                }
                break;
            case "blockquote" or "callout" or "details" or "detailsContent":
                var inner = new StackPanel { Spacing = 6 };
                for (var i = 0; i < n.Children.Count; i++) Block(n.Children[i], [.. path, i], inner);
                if (n.Tag == "detailsContent") into.Children.Add(inner);
                else if (n.Tag == "blockquote")
                    into.Children.Add(new Border { Child = inner, BorderThickness = new(3, 0, 0, 0), BorderBrush = Theme("DividerStrokeColorDefaultBrush"), Padding = new(12, 0, 0, 0) });
                else into.Children.Add(Boxed(inner));
                break;
            case "horizontalRule":
                into.Children.Add(new Border { Height = 1, Background = Theme("DividerStrokeColorDefaultBrush"), Margin = new(0, 8, 0, 8) });
                break;
            case "table":
                into.Children.Add(Table(n, path));
                break;
            case "image":
                into.Children.Add(Picture(n, path));
                break;
            case "attachment":
                into.Children.Add(Attachment(n, path));
                break;
            default:
                // a block this version does not know still shows its text
                if (n.Text.Length > 0) into.Children.Add(new TextBlock { Text = n.Text, TextWrapping = TextWrapping.Wrap });
                break;
        }
    }

    private static Border Boxed(UIElement child) => new()
    {
        Child = child, Padding = new(12, 8, 12, 8), CornerRadius = new(6), Background = Theme("CardBackgroundFillColorDefaultBrush"),
        BorderBrush = Theme("CardStrokeColorDefaultBrush"), BorderThickness = new(1),
    };

    private Grid Table(YNode table, int[] path)
    {
        var grid = new Grid();
        var columns = table.Children.Count == 0 ? 0 : table.Children.Max(r => r.Children.Count);
        for (var c = 0; c < columns; c++) grid.ColumnDefinitions.Add(new() { Width = new(1, GridUnitType.Star) });
        for (var r = 0; r < table.Children.Count; r++)
        {
            grid.RowDefinitions.Add(new() { Height = GridLength.Auto });
            for (var c = 0; c < table.Children[r].Children.Count; c++)
            {
                var cell = table.Children[r].Children[c];
                var content = new StackPanel { Spacing = 4 };
                for (var i = 0; i < cell.Children.Count; i++) Block(cell.Children[i], [.. path, r, c, i], content);
                var border = new Border
                {
                    Child = content, Padding = new(10, 5, 10, 5), BorderThickness = new(c == 0 ? 1 : 0, r == 0 ? 1 : 0, 1, 1),
                    BorderBrush = Theme("DividerStrokeColorDefaultBrush"),
                };
                Grid.SetRow(border, r);
                Grid.SetColumn(border, c);
                grid.Children.Add(border);
            }
        }
        return grid;
    }

    private static RichTextBlock Inline(YNode n, double size)
    {
        var paragraph = new Paragraph();
        foreach (var child in n.Children)
        {
            if (!child.IsText)
            {
                var label = child.Tag switch
                {
                    "noteLink" or "taskRef" => (string?)child.Attrs["title"] ?? "…",
                    "mention" => "@" + (string?)child.Attrs["name"],
                    "emoji" => ":" + (string?)child.Attrs["name"] + ":",
                    "hardBreak" => "\n",
                    _ => child.Text,
                };
                paragraph.Inlines.Add(new Run { Text = label });
                continue;
            }
            foreach (var run in child.Runs)
            {
                var r = new Run { Text = run.Text };
                if (run.Marks.ContainsKey("bold")) r.FontWeight = FontWeights.Bold;
                if (run.Marks.ContainsKey("italic")) r.FontStyle = Windows.UI.Text.FontStyle.Italic;
                if (run.Marks.ContainsKey("strike")) r.TextDecorations |= Windows.UI.Text.TextDecorations.Strikethrough;
                if (run.Marks.ContainsKey("underline")) r.TextDecorations |= Windows.UI.Text.TextDecorations.Underline;
                if (run.Marks.ContainsKey("code")) r.FontFamily = new("Cascadia Mono, Consolas");
                if (run.Marks.ContainsKey("link")) r.Foreground = Theme("AccentTextFillColorPrimaryBrush");
                paragraph.Inlines.Add(r);
            }
        }
        var block = new RichTextBlock { FontSize = size, TextWrapping = TextWrapping.Wrap };
        block.Blocks.Add(paragraph);
        return block;
    }
}
