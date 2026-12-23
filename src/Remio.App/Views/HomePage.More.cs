using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Navigation;
using Microsoft.Windows.Storage.Pickers;
using Remio.Core.Net;
using Remio.Core.Sync;
using Remio.Core.Tasks;
using Remio_App.Services;
using Windows.ApplicationModel.DataTransfer;
using Windows.Storage;
using Windows.System;

namespace Remio_App.Views;

/// Sharing, attachments, dragging, a list in its own window, settings and what notifications ask for.
public sealed partial class HomePage
{
    private static readonly List<Window> Windows_ = [];
    private Window? _owner; // set when this page shows one list in its own window
    private bool _solo;
    private string? _dragged;

    private void SetUpMore()
    {
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(MoreButton, Loc.Get("Cmd_More"));
        foreach (var (key, step) in new[] { (VirtualKey.Up, -1), (VirtualKey.Down, 1) })
        {
            var accelerator = new KeyboardAccelerator { Key = key, Modifiers = VirtualKeyModifiers.Menu };
            accelerator.Invoked += (_, args) =>
            {
                if (_mode == Mode.List && Selected is { IsDone: false } t) Nudge(t, step);
                args.Handled = true;
            };
            TasksView.KeyboardAccelerators.Add(accelerator);
        }
        Settings.SignOut = SignOut;
    }

    protected override void OnNavigatedTo(NavigationEventArgs e)
    {
        if (e.Parameter is not string listId) return;
        _solo = true;
        (_mode, _id) = (Mode.List, listId);
        RailColumn.Width = SideColumn.Width = new GridLength(0);
        Rail.Visibility = Sidebar.Visibility = SearchBox.Visibility = Visibility.Collapsed;
        var rows = ((Grid)Content).RowDefinitions;
        rows[0].Height = new GridLength(0);
        ((Grid)Content).Children[0].Visibility = Visibility.Collapsed;
    }

    private void DrawCommands()
    {
        if (_solo && _mode != Mode.List) { _owner?.Close(); return; }
        var inList = _mode == Mode.List && SearchBox.Text.Trim().Length == 0;
        ShareButton.Visibility = MoreButton.Visibility = inList ? Visibility.Visible : Visibility.Collapsed;
        TasksView.CanDragItems = _mode != Mode.Trash;
        TasksView.CanReorderItems = TasksView.AllowDrop = inList;
    }

    private void Notice(string text)
    {
        NoticeBar.Message = text;
        NoticeBar.IsOpen = true;
    }

    private void OnFileRefused(string name) => DispatcherQueue.TryEnqueue(() => Notice(Loc.Format("File_Refused", name)));

    // ---- list menu, sharing, own window ----

    private void FillListMenu(MenuFlyout menu, TaskList list, bool share)
    {
        menu.Items.Add(Item("Menu_Edit", async () => await EditList(list)));
        if (share) menu.Items.Add(Item("Menu_Share", async () => await ShowShare(list)));
        if (!_solo) menu.Items.Add(Item("Menu_Window", () => OpenWindow(list.Id), VirtualKey.O, VirtualKeyModifiers.Control | VirtualKeyModifiers.Shift));
        menu.Items.Add(Item("Menu_AllDone", () => Commit(_lib.OpenIn(list.Id).SelectMany(t => Edits.ToggleDone(t, Session.UserId ?? "", _lib.Today)).ToList())));
        menu.Items.Add(new MenuFlyoutSeparator());
        if (_lib.IsMemberOnly(list.Id, Session.UserId))
            menu.Items.Add(Item("Menu_Leave", async () => await Leave(list)));
        else
            menu.Items.Add(Item("Menu_DeleteList", async () =>
            {
                if (await Confirm(Loc.Get("Menu_DeleteList"), Loc.Format("Dialog_DeleteList", list.Name), Loc.Get("Menu_Delete")))
                    Commit(new Edit(Entities.List, list.Id, list.Id, Delete: true));
            }));
    }

    private void More_Click(object sender, RoutedEventArgs e)
    {
        if (_lib.List(_id) is not { } list) return;
        var menu = new MenuFlyout();
        FillListMenu(menu, list, share: false);
        menu.ShowAt((FrameworkElement)sender);
    }

    private async Task Leave(TaskList list)
    {
        if (!await Confirm(Loc.Get("Menu_Leave"), Loc.Format("Dialog_Leave", list.Name), Loc.Get("Menu_Leave"))) return;
        try
        {
            await Session.Api!.RemoveMemberAsync(list.Id, Session.UserId!);
            await Session.Sync!.SyncAsync();
        }
        catch (ApiException) { Notice(Loc.Get("Share_Offline")); }
    }

    private async void Share_Click(object sender, RoutedEventArgs e)
    {
        if (_lib.List(_id) is { } list) await ShowShare(list);
    }

    private sealed class Found(Person person)
    {
        public Person Person { get; } = person;
        public override string ToString() => Person.DisplayName ?? "";
    }

    private async Task ShowShare(TaskList list)
    {
        if (Session.Api is not { } api || Session.Sync is not { } sync) return;
        await sync.SyncAsync(); // a list made a moment ago must be on the server first
        var me = Session.UserId;
        var members = new StackPanel { Spacing = 8 };
        var note = new TextBlock { FontSize = 12, TextWrapping = TextWrapping.Wrap, Text = Loc.Get("Share_Note") };
        var search = new AutoSuggestBox { Header = Loc.Get("Share_Add"), PlaceholderText = Loc.Get("Share_Placeholder"), IsEnabled = false };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetAutomationId(search, "SharePerson");

        async Task Try(Func<Task> work)
        {
            try { await work(); note.Text = Loc.Get("Share_Note"); }
            catch (ApiException x) { note.Text = Loc.Get(x.Failure == ApiFailure.Network ? "Share_Offline" : "Share_Failed"); }
        }

        async Task Reload()
        {
            var people = await api.MembersAsync(list.Id);
            var owner = people.Any(p => p.UserId == me && p.Role == "owner");
            search.IsEnabled = owner;
            members.Children.Clear();
            foreach (var p in people)
            {
                var name = p.DisplayName ?? "?";
                var row = new Grid { ColumnSpacing = 10, MinHeight = 36 };
                row.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
                row.ColumnDefinitions.Add(new());
                row.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
                row.Children.Add(new PersonPicture { DisplayName = name, Width = 28, Height = 28 });
                var label = new TextBlock { Text = p.UserId == me ? Loc.Format("Share_You", name) : name, VerticalAlignment = VerticalAlignment.Center };
                Grid.SetColumn(label, 1);
                row.Children.Add(label);
                FrameworkElement role;
                if (owner && p.Role != "owner")
                {
                    var box = new ComboBox { ItemsSource = new[] { Loc.Get("Share_Member"), Loc.Get("Share_Remove") }, SelectedIndex = 0, MinWidth = 100 };
                    Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(box, name);
                    box.SelectionChanged += async (_, _) =>
                    {
                        if (box.SelectedIndex == 1) await Try(async () => { await api.RemoveMemberAsync(list.Id, p.UserId); await Reload(); });
                    };
                    role = box;
                }
                else role = new TextBlock { Text = Loc.Get(p.Role == "owner" ? "Share_Owner" : "Share_Member"), VerticalAlignment = VerticalAlignment.Center };
                Grid.SetColumn(role, 2);
                row.Children.Add(role);
                members.Children.Add(row);
            }
        }

        search.TextChanged += async (_, args) =>
        {
            var q = search.Text.Trim();
            if (args.Reason != AutoSuggestionBoxTextChangeReason.UserInput) return;
            if (q.Length < 2) { search.ItemsSource = null; return; }
            await Try(async () =>
            {
                var found = await api.SearchPeopleAsync(q);
                if (search.Text.Trim() == q) search.ItemsSource = found.Select(p => new Found(p)).ToList();
            });
        };
        search.SuggestionChosen += async (_, args) =>
        {
            if (args.SelectedItem is not Found f) return;
            await Try(async () => { await api.AddMemberAsync(list.Id, f.Person.Id); await Reload(); });
            search.Text = "";
            search.ItemsSource = null;
        };

        var panel = new StackPanel { Spacing = 12, Width = 420 };
        panel.Children.Add(search);
        panel.Children.Add(members);
        panel.Children.Add(note);
        await Try(Reload);
        await new ContentDialog
        {
            XamlRoot = XamlRoot, Title = Loc.Format("Share_Title", list.Name), Content = panel,
            CloseButtonText = Loc.Get("Share_Done"), DefaultButton = ContentDialogButton.Close, RequestedTheme = ActualTheme,
        }.ShowAsync();
        await sync.SyncAsync();
    }

    private void OpenWindow(string listId)
    {
        if (_solo || _lib.List(listId) is not { } list) return;
        var window = new Window { Title = list.Name, SystemBackdrop = new MicaBackdrop() };
        var frame = new Frame();
        window.Content = frame;
        frame.Navigate(typeof(HomePage), listId);
        ((HomePage)frame.Content)._owner = window;
        window.AppWindow.SetIcon("Assets/AppIcon.ico");
        window.AppWindow.TitleBar.PreferredTheme = Microsoft.UI.Windowing.TitleBarTheme.UseDefaultAppMode;
        var scale = XamlRoot.RasterizationScale;
        window.AppWindow.Resize(new((int)(760 * scale), (int)(640 * scale)));
        Windows_.Add(window);
        window.Closed += (_, _) => Windows_.Remove(window);
        App.Window.Closed -= CloseWindows;
        App.Window.Closed += CloseWindows;
        window.Activate();
    }

    private static void CloseWindows(object sender, WindowEventArgs args) => CloseWindows();
    private static void CloseWindows()
    {
        foreach (var w in Windows_.ToList()) w.Close();
    }

    // ---- attachments ----

    private void DrawFiles(TaskItem t)
    {
        FileRows.Children.Clear();
        foreach (var f in _lib.Files[t.Id])
        {
            var row = new Grid { ColumnSpacing = 8 };
            row.ColumnDefinitions.Add(new());
            row.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
            var size = f.Size < 1024 * 1024 ? $"{Math.Max(1, f.Size / 1024)} kB" : $"{f.Size / 1048576.0:0.#} MB";
            var text = new StackPanel();
            text.Children.Add(new TextBlock { Text = f.Name, TextTrimming = TextTrimming.CharacterEllipsis });
            text.Children.Add(new TextBlock
            {
                Text = f.Uploaded ? size : size + " · " + Loc.Get("File_Waiting"), FontSize = 11,
                Foreground = (Brush)Application.Current.Resources["TextFillColorSecondaryBrush"],
            });
            var open = new Button { Content = text, HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Left };
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(open, f.Name);
            open.Click += async (_, _) => await OpenFile(f);
            var remove = new Button { Content = new FontIcon { Glyph = "\uE711", FontSize = 12 }, VerticalAlignment = VerticalAlignment.Stretch };
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(remove, $"{Loc.Get("File_Remove")} {f.Name}");
            ToolTipService.SetToolTip(remove, Loc.Get("File_Remove"));
            remove.Click += (_, _) => Commit(new Edit(Entities.Attachment, f.Id, f.ListId, Delete: true));
            Grid.SetColumn(remove, 1);
            row.Children.Add(open);
            row.Children.Add(remove);
            FileRows.Children.Add(row);
        }
    }

    private async Task OpenFile(FileItem f)
    {
        try
        {
            var path = await Services.Files.FetchAsync(f, Session.Api!);
            await Launcher.LaunchFileAsync(await StorageFile.GetFileFromPathAsync(path));
        }
        catch (Exception e) when (e is ApiException or IOException or HttpRequestException) { Notice(Loc.Format("File_OpenFailed", f.Name)); }
    }

    private async Task AddFiles(IEnumerable<string> paths)
    {
        if (Selected is not { } t) return;
        var edits = new List<Edit>();
        foreach (var path in paths)
        {
            try { edits.Add(await Services.Files.AddAsync(path, t.Id, t.ListId)); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Notice(Loc.Format("File_OpenFailed", Path.GetFileName(path))); }
        }
        Commit(edits);
    }

    private async void AddFile_Click(object sender, RoutedEventArgs e)
    {
        var picker = new FileOpenPicker(XamlRoot.ContentIslandEnvironment.AppWindowId);
        var files = await picker.PickMultipleFilesAsync();
        await AddFiles(files.Select(f => f.Path));
    }

    private void Files_DragOver(object sender, DragEventArgs e)
    {
        if (e.DataView.Contains(StandardDataFormats.StorageItems)) e.AcceptedOperation = DataPackageOperation.Copy;
    }

    private async void Files_Drop(object sender, DragEventArgs e)
    {
        if (!e.DataView.Contains(StandardDataFormats.StorageItems)) return;
        var items = await e.DataView.GetStorageItemsAsync();
        await AddFiles(items.OfType<StorageFile>().Select(f => f.Path));
    }

    // ---- moving and dragging ----

    /// A record stays in its list (SYNC.md): a moved task is a copy there and the original goes to the trash.
    private async Task Move(TaskItem t, string listId)
    {
        if (t.ListId == listId || t.ParentId is not null) return;
        var subs = _lib.Subtasks[t.Id].ToList();
        var files = new List<(FileItem File, string Path)>();
        try
        {
            foreach (var f in subs.Prepend(t).SelectMany(x => _lib.Files[x.Id]).ToList())
                files.Add((f, await Services.Files.FetchAsync(f, Session.Api!)));
        }
        catch (Exception e) when (e is ApiException or IOException or HttpRequestException)
        {
            Notice(Loc.Get("File_MoveFailed"));
            Refresh();
            return;
        }
        var ids = subs.Prepend(t).ToDictionary(x => x.Id, _ => Uuid7.New());
        var records = Session.Database.Records(Entities.Task);
        Edit Copy(TaskItem from, string? parent)
        {
            var fields = records.First(r => r.Id == from.Id).Fields
                .Where(f => f.Key != "created_by") // the server sets it
                .ToDictionary(f => f.Key, f => (object?)f.Value.V);
            fields["parent_id"] = parent;
            // the server refuses an assignee who is not a member of the list
            if (from.AssigneeId is { } who && !_lib.MembersOf(listId).Contains(who)) fields["assignee_id"] = null;
            if (parent is null) fields["position"] = _lib.NextTaskPosition(listId);
            return new(Entities.Task, ids[from.Id], listId, fields);
        }
        var edits = new List<Edit> { Copy(t, null) };
        edits.AddRange(subs.Select(s => Copy(s, ids[t.Id])));
        edits.AddRange(Edits.AddTags(_lib, ids[t.Id], listId, _lib.TagsOf[t.Id].Select(g => g.Name).ToList()));
        foreach (var (f, path) in files) edits.Add(await Services.Files.AddAsync(path, ids[f.TaskId], listId));
        edits.AddRange(Edits.Delete([t, .. subs]));
        if (_selected == t.Id) _selected = ids[t.Id];
        Commit(edits);
    }

    private void Tasks_DragStarting(object sender, DragItemsStartingEventArgs e)
    {
        if (e.Items.FirstOrDefault() is TaskRow row) _dragged = row.Key;
        else e.Cancel = true;
    }

    private void Tasks_DragCompleted(ListViewBase sender, DragItemsCompletedEventArgs args)
    {
        var id = _dragged;
        _dragged = null;
        if (id is null || !TasksView.CanReorderItems || _lib.Task(id) is not { IsDone: false } t) { Refresh(); return; }
        var at = _rows.ToList().FindIndex(r => r.Key == id);
        var before = _rows.Take(at).OfType<TaskRow>().LastOrDefault(r => !r.Done) is { } p ? _lib.Task(p.Key)?.Position : null;
        var after = _rows.Skip(at + 1).OfType<TaskRow>().FirstOrDefault(r => !r.Done) is { } n ? _lib.Task(n.Key)?.Position : null;
        var fits = (before is null || string.CompareOrdinal(before, t.Position) < 0) && (after is null || string.CompareOrdinal(t.Position, after) < 0);
        if (!fits)
        {
            try { Commit(Edits.Set(t, ("position", FractionalIndex.Between(before, after)))); }
            catch (ArgumentException) { /* equal neighbour positions leave no room */ }
        }
        Refresh();
    }

    private void List_DragOver(object sender, DragEventArgs e)
    {
        if (_dragged is not null) e.AcceptedOperation = DataPackageOperation.Move;
    }

    private async void List_Drop(object sender, DragEventArgs e)
    {
        var id = _dragged;
        _dragged = null;
        if (id is not null && _lib.Task(id) is { } t) await Move(t, (string)((FrameworkElement)sender).Tag);
    }

    // ---- settings and notifications ----

    private enum Module { Tasks, Notes, Calendar, Settings }

    private void ShowSettings(bool show) => ShowModule(show ? Module.Settings : Module.Tasks);

    private Module _module;

    private async void ShowModule(Module module)
    {
        Sidebar.Visibility = Main.Visibility = module == Module.Tasks ? Visibility.Visible : Visibility.Collapsed;
        Settings.Visibility = module == Module.Settings ? Visibility.Visible : Visibility.Collapsed;
        Notes.Visibility = module == Module.Notes ? Visibility.Visible : Visibility.Collapsed;
        Calendar.Visibility = module == Module.Calendar ? Visibility.Visible : Visibility.Collapsed;
        // the box in the title bar searches what is in front
        SearchBox.PlaceholderText = Loc.Get(module switch { Module.Notes => "Notes_Search", Module.Calendar => "Cal_Search", _ => "Search_Box/PlaceholderText" });
        SearchBox.Text = "";
        _module = module;
        var active = (Brush)Application.Current.Resources["SubtleFillColorSecondaryBrush"];
        foreach (var (button, bar, own) in new (Button, FrameworkElement, Module)[]
                 { (TasksRail, TasksBar, Module.Tasks), (NotesRail, NotesBar, Module.Notes), (CalendarRail, CalendarBar, Module.Calendar), (SettingsRail, SettingsBar, Module.Settings) })
        {
            button.Background = own == module ? active : new SolidColorBrush(Microsoft.UI.Colors.Transparent);
            bar.Visibility = own == module ? Visibility.Visible : Visibility.Collapsed;
        }
        if (module == Module.Notes) Notes.Open();
        if (module == Module.Calendar) Calendar.Open();
        else await Notes.Leave();
        if (module == Module.Settings) Settings.Open();
        else if (module == Module.Tasks) Refresh();
    }

    private void TasksRail_Click(object sender, RoutedEventArgs e) => ShowModule(Module.Tasks);
    private void CalendarRail_Click(object sender, RoutedEventArgs e) => ShowModule(Module.Calendar);

    /// A task picked in the calendar opens in its list.
    private void ShowTask(TaskItem task)
    {
        (_mode, _id, _selected) = (Mode.List, task.ListId, task.Id);
        ShowModule(Module.Tasks);
    }

    private void NotesRail_Click(object sender, RoutedEventArgs e) => ShowModule(Module.Notes);
    private void SettingsRail_Click(object sender, RoutedEventArgs e) => ShowModule(Module.Settings);

    /// "Done" or a click on a reminder notification.
    private void OnAsked()
    {
        if (_solo || App.TakePending() is not { } uri) return;
        var query = uri.Query.TrimStart('?').Split('&').Select(p => p.Split('=', 2)).Where(p => p.Length == 2)
            .ToDictionary(p => p[0], p => Uri.UnescapeDataString(p[1]));
        if (uri.AbsolutePath == "/event")
        {
            ShowModule(Module.Calendar);
            if (query.TryGetValue("day", out var day) && DateOnly.TryParse(day, out var date)) Calendar.ShowDay(date);
            return;
        }
        if (!query.TryGetValue("id", out var id) || _lib.Task(id) is not { } t) return;
        if (uri.AbsolutePath == "/done")
        {
            // the date keeps a second click from finishing the next repeat too
            if (!t.IsDone && query.GetValueOrDefault("d") == t.RemindDate) Toggle(t);
            return;
        }
        ShowSettings(false);
        Go(Mode.List, id: t.ListId);
        _selected = id;
        Refresh();
    }
}
