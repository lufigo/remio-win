using System.Text;
using System.Text.Json;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.Windows.Storage.Pickers;
using Remio.Core.Net;
using Remio.Core.Notes;
using Remio.Core.Sync;
using Remio_App.Services;

namespace Remio_App.Views;

/// "More options" of the open note: history (WinHistorie), moving (WinPresun), templates (WinSablony),
/// export and import (WinExport) and a window of its own (WinPoznamkaOkno).
public sealed partial class NotesView
{
    private Button? _more;
    private Window? _window; // set when this view shows one note in its own window
    private static readonly List<Window> NoteWindows = [];

    private void BuildMore()
    {
        _more = new Button { Content = new FontIcon { Glyph = "\uE712", FontSize = 16 }, MinHeight = 32, Background = Clear, BorderThickness = new(0) };
        AutomationProperties.SetAutomationId(_more, "Notes_More");
        AutomationProperties.SetName(_more, Loc.Get("Notes_More"));
        ToolTipService.SetToolTip(_more, Loc.Get("Notes_More"));
        var menu = new MenuFlyout();
        menu.Opening += (_, _) => FillMore(menu);
        _more.Flyout = menu;
        _toolsRight.Children.Insert(2, _more);
    }

    private void FillMore(MenuFlyout menu)
    {
        menu.Items.Clear();
        if (_open is not { } note || Store.Tree is not { } tree) return;
        var can = tree.CanEdit(note.Id);
        void Item(string key, Func<Task> action, bool enabled = true)
        {
            var item = new MenuFlyoutItem { Text = Loc.Get(key), IsEnabled = enabled };
            AutomationProperties.SetAutomationId(item, key);
            item.Click += async (_, _) => await action();
            menu.Items.Add(item);
        }
        Item("Notes_History", History, can);
        // only a member of the collection may move a note
        Item("Notes_Move", () => Move(note.Id), MayShare);
        Item("Notes_Templates", Templates, _collection is not null && tree.Collection(_collection)?.CanEdit == true);
        Item("Notes_Export", Export);
        if (_window is null) Item("Notes_Window", () => { OpenNoteWindow(note.Id); return Task.CompletedTask; });
    }

    private ContentDialog Dialog(string title, object content) =>
        new() { XamlRoot = XamlRoot, Title = title, Content = content, RequestedTheme = ActualTheme };

    // ---- history ----

    private static string When(string iso)
    {
        if (NoteTree.Time(iso) is not { } at) return "";
        var local = at.ToLocalTime();
        var day = DateOnly.FromDateTime(local.Date);
        var today = DateOnly.FromDateTime(DateTime.Today);
        var name = day == today ? Loc.Get("Date_Today") : day == today.AddDays(-1) ? Loc.Get("Date_Yesterday") : Format.Date(day, day.Year != today.Year);
        return name + " " + local.ToString("H:mm", Culture);
    }

    /// The text of a stored version, a line for every block.
    private static void Words(JsonElement node, StringBuilder into)
    {
        var type = node.TryGetProperty("type", out var t) ? t.GetString() : null;
        if (node.TryGetProperty("text", out var text)) into.Append(text.GetString());
        else if (node.TryGetProperty("attrs", out var attrs) && type is "mention" or "noteLink" or "attachment" or "taskLink")
            foreach (var key in new[] { "name", "title" })
                if (attrs.TryGetProperty(key, out var v) && v.ValueKind == JsonValueKind.String)
                {
                    into.Append(type == "mention" ? "@" : "").Append(v.GetString());
                    break;
                }
        if (node.TryGetProperty("content", out var content))
            foreach (var child in content.EnumerateArray()) Words(child, into);
        if (type is "paragraph" or "heading" or "codeBlock" or "attachment" && into.Length > 0 && into[^1] != '\n') into.Append('\n');
    }

    private async Task History()
    {
        if (_open is not { } note || Session.Current.Api is not { } api) return;
        var list = new ListView { Width = 180, SelectionMode = ListViewSelectionMode.Single };
        var preview = new TextBlock { TextWrapping = TextWrapping.Wrap, IsTextSelectionEnabled = true };
        var grid = new Grid { Width = 640, Height = 420, ColumnSpacing = 16 };
        grid.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new());
        grid.Children.Add(list);
        var scroll = new ScrollViewer { Content = preview };
        Grid.SetColumn(scroll, 1);
        grid.Children.Add(scroll);
        var dialog = Dialog(Loc.Get("Notes_HistoryTitle"), grid);
        dialog.Resources["ContentDialogMaxWidth"] = 720d;
        dialog.PrimaryButtonText = Loc.Get("Notes_Restore");
        dialog.SecondaryButtonText = Loc.Get("Notes_SaveVersion");
        dialog.CloseButtonText = Loc.Get("Notes_Close");
        dialog.IsPrimaryButtonEnabled = false;
        string? chosen = null;

        async Task Load()
        {
            try
            {
                var versions = await api.NoteVersionsAsync(note.Id);
                list.Items.Clear();
                preview.Text = versions.Count == 0 ? Loc.Get("Notes_NoVersions") : "";
                foreach (var v in versions)
                {
                    var row = new StackPanel { Padding = new(0, 6, 0, 6), Tag = v.Id };
                    row.Children.Add(new TextBlock { Text = When(v.CreatedAt), FontWeight = FontWeights.SemiBold });
                    row.Children.Add(Faint(v.CreatedBy ?? ""));
                    AutomationProperties.SetName(row, When(v.CreatedAt));
                    list.Items.Add(row);
                }
                if (list.Items.Count > 0) list.SelectedIndex = 0;
            }
            catch (ApiException) { preview.Text = Loc.Get("Notes_Offline"); }
        }

        list.SelectionChanged += async (_, _) =>
        {
            dialog.IsPrimaryButtonEnabled = false;
            if (list.SelectedItem is not FrameworkElement { Tag: string id }) return;
            chosen = id;
            try
            {
                var version = await api.NoteVersionAsync(id);
                if (chosen != id) return;
                var text = new StringBuilder();
                Words(version.GetProperty("doc"), text);
                preview.Text = text.ToString().TrimEnd();
                dialog.IsPrimaryButtonEnabled = true;
            }
            catch (ApiException) { preview.Text = Loc.Get("Notes_Offline"); }
        };
        dialog.SecondaryButtonClick += async (_, e) =>
        {
            e.Cancel = true;
            try { await api.SaveNoteVersionAsync(note.Id); }
            catch (ApiException) { preview.Text = Loc.Get("Notes_Offline"); return; }
            await Load();
        };
        _ = Load();
        if (await dialog.ShowAsync() == ContentDialogResult.Primary && chosen is { } version)
            await Write(a => a.RestoreNoteVersionAsync(version));
    }

    // ---- moving ----

    private async Task Move(string noteId)
    {
        if (Store.Tree is not { } tree || tree.Node(noteId) is not { } node) return;
        var places = new List<(string Collection, string? Folder, string Name, int Depth)>();
        void Folders(string collection, string? parent, int depth)
        {
            foreach (var f in tree.Folders(collection, parent))
            {
                places.Add((collection, f.Id, f.Title, depth));
                Folders(collection, f.Id, depth + 1);
            }
        }
        foreach (var c in tree.Collections.Where(c => c.CanEdit))
        {
            places.Add((c.Id, null, c.Name, 0));
            Folders(c.Id, null, 1);
        }
        var find = new TextBox { PlaceholderText = Loc.Get("Notes_FolderName"), Header = Loc.Get("Notes_FindFolder") };
        AutomationProperties.SetAutomationId(find, "FindFolder");
        var list = new ListView { Height = 280, SelectionMode = ListViewSelectionMode.Single };
        var panel = new StackPanel { Width = 380, Spacing = 8, Children = { find, list } };
        var dialog = Dialog(Loc.Format("Notes_MoveTitle", Named(node.Title)), panel);
        dialog.PrimaryButtonText = Loc.Get("Notes_MoveHere");
        dialog.CloseButtonText = Loc.Get("Dialog_Cancel");
        dialog.DefaultButton = ContentDialogButton.Primary;
        void Fill()
        {
            list.Items.Clear();
            var query = find.Text.Trim();
            foreach (var p in places.Where(p => query.Length == 0 || Has(p.Name, query)))
            {
                var row = Row(p.Folder is null ? "\uE8B7" : "\uE8D5", p.Name, "", query.Length == 0 ? p.Depth : 0, false);
                row.Tag = p;
                list.Items.Add(row);
            }
            dialog.IsPrimaryButtonEnabled = false;
        }
        find.TextChanged += (_, _) => Fill();
        list.SelectionChanged += (_, _) =>
            dialog.IsPrimaryButtonEnabled = list.SelectedItem is FrameworkElement { Tag: ValueTuple<string, string?, string, int> to }
                && (to.Item1 != node.CollectionId || to.Item2 != node.ParentId);
        Fill();
        if (await dialog.ShowAsync() != ContentDialogResult.Primary || list.SelectedItem is not FrameworkElement { Tag: ValueTuple<string, string?, string, int> target }) return;
        var (collection, folder, _, _) = target;
        await Write(api => api.PatchNodeAsync(noteId, new Dictionary<string, object?>
        {
            ["collection_id"] = collection, ["parent_id"] = folder, ["position"] = tree.PositionLast(collection, folder),
        }));
        (_scope, _collection, _folder) = (Scope.Folder, collection, folder);
        _expanded.Add(collection);
        Draw();
    }

    // ---- templates ----

    private async Task Templates()
    {
        if (Store.Tree is not { } tree || _collection is not { } collection) return;
        var folder = _folder;
        var list = new ListView { MaxHeight = 320, SelectionMode = ListViewSelectionMode.Single };
        void Add(string? id, string name, string lead)
        {
            var row = new StackPanel { Padding = new(0, 6, 0, 6), Tag = id ?? "" };
            row.Children.Add(new TextBlock { Text = name, FontWeight = FontWeights.SemiBold });
            if (lead.Length > 0) row.Children.Add(Faint(lead));
            AutomationProperties.SetName(row, name);
            if (id is not null)
            {
                var drop = new MenuFlyoutItem { Text = Loc.Get("Notes_Delete") };
                drop.Click += async (_, _) => { list.Items.Remove(row); await Write(api => api.DeleteNodeAsync(id)); };
                row.ContextFlyout = new MenuFlyout { Items = { drop } };
            }
            list.Items.Add(row);
        }
        foreach (var t in tree.Data.Nodes.Where(n => n.IsNote && n.Template && n.CollectionId == collection).OrderBy(n => n.Title, StringComparer.CurrentCulture))
            Add(t.Id, Named(t.Title), t.Preview.ReplaceLineEndings(" "));
        Add(null, Loc.Get("Notes_Blank"), Loc.Get("Notes_BlankLead"));
        list.SelectedIndex = 0;

        var save = new HyperlinkButton { Content = Loc.Get("Notes_SaveTemplate"), Padding = new(0) };
        AutomationProperties.SetAutomationId(save, "SaveTemplate");
        var panel = new StackPanel { Width = 380, Spacing = 8, Children = { list, save } };
        var dialog = Dialog(Loc.Get("Notes_Templates"), panel);
        dialog.PrimaryButtonText = Loc.Get("Notes_Create");
        dialog.CloseButtonText = Loc.Get("Dialog_Cancel");
        dialog.DefaultButton = ContentDialogButton.Primary;
        save.IsEnabled = _open is not null;
        save.Click += async (_, _) =>
        {
            if (_open is not { } note || Store.Tree?.Node(note.Id) is not { } node) return;
            dialog.Hide();
            // a copy becomes the template: the note itself stays in the list
            await SaveTitle(note);
            var copy = Uuid7.New();
            await Write(api => api.DuplicateNoteAsync(note.Id, copy, Store.Tree!.PositionLast(node.CollectionId, node.ParentId), Named(Store.Tree.Node(note.Id)?.Title ?? "")));
            await Write(api => api.PatchNodeAsync(copy, new Dictionary<string, object?> { ["template"] = true }));
        };
        if (await dialog.ShowAsync() != ContentDialogResult.Primary || list.SelectedItem is not FrameworkElement { Tag: string template }) return;
        if (template.Length == 0) { await NewNote(); return; }
        var id = Uuid7.New();
        await Write(api => api.InstantiateNoteAsync(template, id, folder, Store.Tree!.PositionLast(collection, folder)));
        if (Store.Tree?.Node(id) is not null) Show(id);
    }

    // ---- export and import ----

    private async Task Export()
    {
        if (_open is not { } note || Store.Tree is not { } tree || tree.Node(note.Id) is not { } node || Session.Current.Api is not { } api) return;
        var folder = tree.Node(node.ParentId);
        var holder = folder?.Title ?? tree.Collection(node.CollectionId)?.Name;
        var what = new RadioButtons { Header = Loc.Get("Notes_What") };
        what.Items.Add(Loc.Get("Notes_ThisNote"));
        if (holder is not null) what.Items.Add(Loc.Format("Notes_ThisFolder", holder, Plural("Notes_Count", tree.Notes(node.CollectionId, folder?.Id).Count)));
        what.Items.Add(Loc.Get("Notes_Everything"));
        what.SelectedIndex = 0;
        var said = new InfoBar { IsClosable = false };
        var choose = new Button { Content = Loc.Get("Notes_Choose"), IsEnabled = tree.Collection(node.CollectionId)?.CanEdit == true };
        AutomationProperties.SetAutomationId(choose, "ImportFiles");
        var panel = new StackPanel
        {
            Width = 380, Spacing = 10,
            Children =
            {
                said, what,
                new TextBlock { Text = Loc.Get("Notes_Format") }, Faint("Markdown"),
                new TextBlock { Text = Loc.Get("Notes_ImportLead"), Margin = new(0, 12, 0, 0) }, choose,
            },
        };
        var dialog = Dialog(Loc.Get("Notes_ExportTitle"), panel);
        dialog.PrimaryButtonText = Loc.Get("Notes_DoExport");
        dialog.CloseButtonText = Loc.Get("Dialog_Cancel");

        void Say(InfoBarSeverity severity, string message) => (said.Severity, said.Message, said.IsOpen) = (severity, message, true);
        choose.Click += async (_, _) =>
        {
            var picker = new FileOpenPicker(XamlRoot.ContentIslandEnvironment.AppWindowId) { FileTypeFilter = { ".md", ".zip" } };
            var files = await picker.PickMultipleFilesAsync();
            if (files.Count == 0) return;
            var done = 0;
            foreach (var file in files)
            {
                try { await api.ImportNotesAsync(node.CollectionId, folder?.Id, file.Path); done++; }
                catch (Exception e) when (e is ApiException or IOException or UnauthorizedAccessException) { Say(InfoBarSeverity.Warning, Loc.Get("Notes_ImportFailed")); }
            }
            if (done == files.Count) Say(InfoBarSeverity.Success, Loc.Format("Notes_Imported", done));
            await Store.RefreshAsync();
        };
        dialog.PrimaryButtonClick += async (_, e) =>
        {
            e.Cancel = true;
            var wait = e.GetDeferral();
            try
            {
                var targets = new List<(string What, string Id, string Name)>();
                if (what.SelectedIndex == 0) targets.Add(("nodes", note.Id, Named(node.Title)));
                else if (holder is not null && what.SelectedIndex == 1)
                    targets.Add(folder is null ? ("collections", node.CollectionId, holder) : ("nodes", folder.Id, holder));
                else targets.AddRange(tree.Collections.Select(c => ("collections", c.Id, c.Name)));
                if (await SaveExport(api, targets)) e.Cancel = false;
            }
            catch (Exception x) when (x is ApiException or IOException or UnauthorizedAccessException) { Say(InfoBarSeverity.Warning, Loc.Get("Notes_ExportFailed")); }
            finally { wait.Complete(); }
        };
        await dialog.ShowAsync();
    }

    private static string FileName(string name) =>
        string.Concat(name.Split(Path.GetInvalidFileNameChars())).Trim().TrimEnd('.') is { Length: > 0 } clean ? clean[..Math.Min(clean.Length, 100)] : "remio";

    /// One thing is saved where the user says; several go as separate files into a chosen folder.
    private async Task<bool> SaveExport(ApiClient api, List<(string What, string Id, string Name)> targets)
    {
        var window = XamlRoot.ContentIslandEnvironment.AppWindowId;
        if (targets is [var one])
        {
            var (data, zip) = await api.ExportNotesAsync(one.What, one.Id);
            var picker = new FileSavePicker(window) { SuggestedFileName = FileName(one.Name) };
            picker.FileTypeChoices.Add(zip ? "ZIP" : "Markdown", [zip ? ".zip" : ".md"]);
            if (await picker.PickSaveFileAsync() is not { } file) return false;
            await File.WriteAllBytesAsync(file.Path, data);
            return true;
        }
        if (await new FolderPicker(window).PickSingleFolderAsync() is not { } into) return false;
        foreach (var t in targets)
        {
            var (data, zip) = await api.ExportNotesAsync(t.What, t.Id);
            var name = FileName(t.Name);
            var path = Path.Combine(into.Path, name + (zip ? ".zip" : ".md"));
            // nothing already in the folder is written over
            for (var i = 2; File.Exists(path); i++) path = Path.Combine(into.Path, $"{name} ({i}){(zip ? ".zip" : ".md")}");
            await File.WriteAllBytesAsync(path, data);
        }
        return true;
    }

    // ---- a window of its own ----

    private void OpenNoteWindow(string noteId)
    {
        if (Store.Tree?.Node(noteId) is not { } node) return;
        var view = new NotesView();
        var window = new Window { Title = Named(node.Title), SystemBackdrop = new MicaBackdrop(), Content = view };
        view.ShowAlone(window, noteId);
        window.AppWindow.SetIcon("Assets/AppIcon.ico");
        window.AppWindow.TitleBar.PreferredTheme = Microsoft.UI.Windowing.TitleBarTheme.UseDefaultAppMode;
        var scale = XamlRoot.RasterizationScale;
        window.AppWindow.Resize(new((int)(760 * scale), (int)(640 * scale)));
        NoteWindows.Add(window);
        window.Closed += async (_, _) => { NoteWindows.Remove(window); await view.Leave(); };
        App.Window.Closed -= CloseNoteWindows;
        App.Window.Closed += CloseNoteWindows;
        window.Activate();
    }

    private static void CloseNoteWindows(object sender, WindowEventArgs args)
    {
        foreach (var w in NoteWindows.ToList()) w.Close();
    }

    private void ShowAlone(Window window, string noteId)
    {
        _window = window;
        var columns = ((Grid)Content).ColumnDefinitions;
        columns[0].Width = columns[1].Width = new(0);
        foreach (var child in ((Grid)Content).Children.OfType<FrameworkElement>().Where(c => Grid.GetColumn(c) < 2)) child.Visibility = Visibility.Collapsed;
        _selected = noteId;
        _infoOpen = false;
        _infoToggle.IsChecked = false;
        Open();
    }
}
