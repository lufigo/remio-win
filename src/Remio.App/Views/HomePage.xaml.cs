using System.Collections.ObjectModel;
using System.Globalization;
using Microsoft.UI.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Remio.Core.Sync;
using Remio.Core.Tasks;
using Remio_App.Services;
using Windows.System;

namespace Remio_App.Views;

/// The task screens (design WinUkoly): everything shown is rebuilt from the local database after each change.
public sealed partial class HomePage : Page
{
    private enum Mode { Smart, List, Tag, Trash }

    /// List colours offered when creating a list, the same as on the web.
    private static readonly string[] ListColors = ["#0a84ff", "#34c759", "#ff9f0a", "#ff375f", "#af52de", "#5e5ce6", "#64d2ff", "#8e8e93"];
    private static readonly (Smart Smart, string Glyph, string Color)[] SmartTiles =
    [
        (Smart.Today, "\uE787", "#0067c0"), (Smart.Scheduled, "\uE8BF", "#b3261e"), (Smart.All, "\uE71D", "#3a3a3c"),
        (Smart.Urgent, "\uE823", "#c32d52"), (Smart.Done, "\uE73E", "#5f6b78"),
    ];
    private static readonly int[] EarlyChoices = [0, 5, 15, 30, 60, 1440];

    private readonly ObservableCollection<Row> _rows = [];
    private Library _lib = new([], Day.Format(DateOnly.FromDateTime(DateTime.Now)));
    private Mode _mode = Mode.Smart;
    private Smart _smart = Smart.Today;
    private string _id = ""; // list id or tag name
    private string? _selected;
    private List<TaskItem> _deleted = [];
    private bool _filling;
    private readonly DispatcherTimer _day = new() { Interval = TimeSpan.FromMinutes(1) };

    private static Session Session => Session.Current;
    private static CultureInfo Culture => CultureInfo.CurrentUICulture;

    public HomePage()
    {
        InitializeComponent();
        Notes.SearchDropped += () => SearchBox.Text = "";
        Calendar.TaskPicked += ShowTask;
        TasksView.ItemsSource = _rows;
        RepeatBox.ItemsSource = Enum.GetValues<RepeatPreset>().Select(p => Loc.Get("Repeat_" + p.ToString().ToLowerInvariant())).ToList();
        EarlyBox.ItemsSource = EarlyChoices.Select(m => Loc.Get("Early_" + m)).ToList();
        // half hours to pick from, any other time can be typed; the empty item clears it
        TimeBox.ItemsSource = new[] { "" }.Concat(Enumerable.Range(0, 48).Select(i => $"{i / 2}:{i % 2 * 30:00}")).ToList();
        if (Format.Czech) DatePicker.DateFormat = "{day.integer}. {month.integer}. {year.full}";
        PriorityBox.ItemsSource = Enumerable.Range(0, 4).Select(i => Loc.Get("Priority_" + i)).ToList();
        SignOutItem.Text = Loc.Get("Dialog_SignOut");
        UndoButton.Content = Loc.Get("Undo_Button");
        SetUpMore();
        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
        // midnight moves tasks between Today and Overdue
        _day.Tick += (_, _) => { if (_lib.Today != Today) Refresh(); };
    }

    private static string Today => Day.Format(DateOnly.FromDateTime(DateTime.Now));

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        Session.Database.Changed += OnDataChanged;
        Session.Sync!.StateChanged += OnSyncState;
        ShowSync(Session.Sync.State);
        _day.Start();
        SizeChanged += (_, _) => PassThroughSearch();
        Session.FileRefused += OnFileRefused;
        Session.PeopleChanged += OnDataChanged;
        App.Asked += OnAsked;
        Refresh();
        OnAsked();
    }

    private void OnUnloaded(object sender, RoutedEventArgs e)
    {
        Session.Database.Changed -= OnDataChanged;
        if (Session.Sync is { } s) s.StateChanged -= OnSyncState;
        _day.Stop();
        Session.FileRefused -= OnFileRefused;
        Session.PeopleChanged -= OnDataChanged;
        App.Asked -= OnAsked;
        if (!_solo) InputNonClientPointerSource.GetForWindowId(App.Window.AppWindow.Id).ClearRegionRects(NonClientRegionKind.Passthrough);
    }

    /// The search box sits in the title bar: it takes clicks, the rest of the bar still drags the window.
    private void PassThroughSearch()
    {
        if (_solo || XamlRoot is null || SearchBox.ActualWidth == 0) return;
        var r = SearchBox.TransformToVisual(null).TransformBounds(new Windows.Foundation.Rect(0, 0, SearchBox.ActualWidth, SearchBox.ActualHeight));
        var s = XamlRoot.RasterizationScale;
        InputNonClientPointerSource.GetForWindowId(App.Window.AppWindow.Id).SetRegionRects(NonClientRegionKind.Passthrough,
            [new((int)(r.X * s), (int)(r.Y * s), (int)(r.Width * s), (int)(r.Height * s))]);
    }

    private void OnDataChanged() => DispatcherQueue.TryEnqueue(Refresh);
    private void OnSyncState(SyncState s) => DispatcherQueue.TryEnqueue(() => ShowSync(s));

    private void ShowSync(SyncState s)
    {
        var (key, brush) = s.Status switch
        {
            SyncStatus.Syncing => ("Sync_Syncing", "SystemFillColorAttentionBrush"),
            SyncStatus.Offline => ("Sync_Offline", "SystemFillColorNeutralBrush"),
            SyncStatus.Failed => ("Sync_Failed", "SystemFillColorCriticalBrush"),
            SyncStatus.AuthRequired => ("Sync_Auth", "SystemFillColorCriticalBrush"),
            _ => ("Sync_Idle", "SystemFillColorSuccessBrush"),
        };
        SyncText.Text = Loc.Get(key) + (s.Code is null ? "" : $" ({s.Code})");
        SyncDot.Fill = (Brush)Application.Current.Resources[brush];
        Calendar.ShowSync(SyncText.Text, SyncDot.Fill);
    }

    /// Saves the edits locally and sends them in the background.
    private void Commit(params IReadOnlyList<Edit> edits)
    {
        if (edits.Count == 0 || Session.Sync is not { } sync) return;
        sync.Commit(edits);
        _ = sync.SyncAsync();
    }

    // ---- drawing ----

    private void Refresh()
    {
        if (Session.Sync is null) return;
        _lib = new Library(Session.Database.Records(), Today);
        if (_mode == Mode.List && _lib.List(_id) is null) { _mode = Mode.Smart; _smart = Smart.Today; }
        _filling = true;
        AccountButton.Content = Session.Database.GetMeta("user_name") is { Length: > 0 } n ? n[..1].ToUpper(Culture) : "?";
        DrawSidebar();
        DrawList();
        DrawDetail();
        DrawCommands();
        _filling = false;
    }

    private void DrawSidebar()
    {
        Tiles.Children.Clear();
        for (var i = 0; i < SmartTiles.Length; i++)
        {
            var (smart, glyph, color) = SmartTiles[i];
            var name = Loc.Get("Smart_" + smart);
            var count = _lib.Count(smart).ToString(Culture);
            var top = new Grid { HorizontalAlignment = HorizontalAlignment.Stretch };
            var content = new StackPanel { Spacing = 4, HorizontalAlignment = HorizontalAlignment.Stretch };
            top.Children.Add(new FontIcon { Glyph = glyph, FontSize = 14, HorizontalAlignment = HorizontalAlignment.Left });
            top.Children.Add(new TextBlock { Text = count, FontSize = smart == Smart.Done ? 12 : 20, FontWeight = Microsoft.UI.Text.FontWeights.Bold, HorizontalAlignment = HorizontalAlignment.Right });
            var label = new TextBlock { Text = name, FontSize = 12, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold };
            if (smart == Smart.Done)
            {
                top.Children.RemoveAt(0);
                label.HorizontalAlignment = HorizontalAlignment.Left;
                top.Children.Add(label);
                content.Children.Add(top);
            }
            else
            {
                content.Children.Add(top);
                content.Children.Add(label);
            }
            var tile = new Button
            {
                Content = content, Tag = smart, Background = Ui.Brush(color), Foreground = Ui.Brush("#ffffff"), Padding = new(10, 8, 10, 8),
                CornerRadius = new(6), HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Stretch,
                BorderThickness = new(2),
                BorderBrush = _mode == Mode.Smart && _smart == smart ? (Brush)Application.Current.Resources["TextFillColorPrimaryBrush"] : Ui.Brush("#00000000"),
            };
            // the hover state of a button would otherwise wash the tile colour out
            tile.Resources["ButtonBackgroundPointerOver"] = Ui.Brush(color);
            tile.Resources["ButtonBackgroundPressed"] = Ui.Brush(color);
            tile.Resources["ButtonForegroundPointerOver"] = Ui.Brush("#ffffff");
            tile.Resources["ButtonForegroundPressed"] = Ui.Brush("#ffffff");
            tile.Click += Tile_Click;
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(tile, $"{name}, {count}");
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetAutomationId(tile, "Smart" + smart);
            Grid.SetRow(tile, i / 2);
            Grid.SetColumn(tile, i % 2);
            if (smart == Smart.Done) Grid.SetColumnSpan(tile, 2);
            Tiles.Children.Add(tile);
        }

        var lists = _lib.Lists.Select(l => new ListRow(l.Id, l.Name, l.Color ?? "#0a84ff", _lib.Count(l.Id).ToString(Culture))).ToList();
        ListsView.ItemsSource = lists;
        ListsView.SelectedItem = _mode == Mode.List ? lists.FirstOrDefault(l => l.Id == _id) : null;

        var tags = _lib.Tags.Select(g => "#" + g.Name).Distinct(StringComparer.CurrentCultureIgnoreCase).ToList();
        TagsHeader.Visibility = tags.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        TagsView.ItemsSource = tags;
    }

    private void DrawList()
    {
        var trash = _mode == Mode.Trash;
        var search = SearchBox.Text.Trim();
        TrashView.Visibility = trash ? Visibility.Visible : Visibility.Collapsed;
        TasksView.Visibility = trash ? Visibility.Collapsed : Visibility.Visible;
        AddRow.Visibility = NewTaskButton.Visibility = trash ? Visibility.Collapsed : Visibility.Visible;

        if (trash)
        {
            var rows = _lib.Trash.Select(t => new TrashRow(t.Entity, t.Id, t.ListId, t.Title,
                Loc.Format("Trash_Days", Math.Max(0, 30 - (int)(DateTimeOffset.UtcNow - t.DeletedAt).TotalDays)), Loc.Get("Trash_Restore"))).ToList();
            TrashView.ItemsSource = rows;
            Heading.Text = Loc.Get("Trash_Title");
            Subheading.Text = Loc.Get("Trash_Lead");
            Empty.Text = rows.Count == 0 ? Loc.Get("Trash_Empty") : "";
            Sync([]);
            return;
        }

        List<TaskItem> open, done = [];
        if (search.Length > 0)
        {
            var all = _lib.Tasks.Concat(_lib.Subtasks.SelectMany(g => g))
                .Where(t => Matches(t.Title, search) || Matches(t.Notes, search)).ToList();
            open = all.Where(t => !t.IsDone).ToList();
            done = all.Where(t => t.IsDone).ToList();
            Heading.Text = search;
        }
        else if (_mode == Mode.List)
        {
            open = _lib.OpenIn(_id);
            done = _lib.DoneIn(_id);
            Heading.Text = _lib.List(_id)!.Name;
        }
        else if (_mode == Mode.Tag)
        {
            var tagged = _lib.Tasks.Where(t => _lib.TagsOf[t.Id].Any(g => string.Equals("#" + g.Name, _id, StringComparison.CurrentCultureIgnoreCase))).ToList();
            open = tagged.Where(t => !t.IsDone).ToList();
            done = tagged.Where(t => t.IsDone).ToList();
            Heading.Text = _id;
        }
        else
        {
            if (_smart == Smart.Done) done = _lib.In(Smart.Done);
            open = _smart == Smart.Done ? [] : _lib.In(_smart);
            // the design counts what was finished today under Today
            if (_smart == Smart.Today) done = _lib.In(Smart.Done).Where(t => DoneToday(t)).ToList();
            Heading.Text = Loc.Get("Smart_" + _smart);
        }

        var summary = Plural("Tasks", open.Count);
        if (done.Count > 0) summary += ", " + Plural("Done", done.Count);
        Subheading.Text = _mode == Mode.Smart && _smart == Smart.Today && search.Length == 0
            ? DateTime.Now.ToString(Loc.Get("Date_Long"), Culture) + " · " + summary : summary;

        var items = new List<Row>();
        var showList = _mode != Mode.List || search.Length > 0;
        if (_mode == Mode.Smart && _smart == Smart.Today && search.Length == 0)
        {
            var late = open.Where(t => t.IsOverdue(_lib.Today)).ToList();
            var today = open.Where(t => !t.IsOverdue(_lib.Today)).ToList();
            if (late.Count > 0) items.Add(new GroupRow("g-late", Loc.Get("Group_Overdue"), true));
            items.AddRange(late.Select(t => ToRow(t, showList)));
            if (today.Count > 0) items.Add(new GroupRow("g-today", Loc.Get("Group_Today"), false));
            items.AddRange(today.Select(t => ToRow(t, showList)));
        }
        else items.AddRange(open.Select(t => ToRow(t, showList)));
        if (done.Count > 0 && !(_mode == Mode.Smart && _smart == Smart.Done))
            items.Add(new GroupRow("g-done", Loc.Get("Group_Done"), false));
        items.AddRange(done.Select(t => ToRow(t, showList)));
        Sync(items);
        Empty.Text = items.Count > 0 ? "" : Loc.Get(_lib.Lists.Count == 0 ? "Empty_NoList" : "Empty_Tasks");
    }

    private static bool Matches(string text, string query) =>
        Culture.CompareInfo.IndexOf(text, query, CompareOptions.IgnoreCase | CompareOptions.IgnoreNonSpace) >= 0;

    private bool DoneToday(TaskItem t) =>
        DateTimeOffset.TryParse(t.CompletedAt, CultureInfo.InvariantCulture, DateTimeStyles.None, out var at)
        && Day.Format(DateOnly.FromDateTime(at.ToLocalTime().DateTime)) == _lib.Today;

    private static string Plural(string key, int n) =>
        Loc.Format(key + (n == 1 ? "_one" : n is >= 2 and <= 4 ? "_few" : "_many"), n);

    private string When(TaskItem t)
    {
        if (Day.Parse(t.RemindDate) is not { } d) return "";
        var today = Day.Parse(_lib.Today)!.Value;
        var day = d == today ? (t.RemindTime is null ? Loc.Get("Date_Today") : "")
            : d == today.AddDays(-1) ? Loc.Get("Date_Yesterday")
            : d == today.AddDays(1) ? Loc.Get("Date_Tomorrow")
            : Format.Date(d, d.Year != today.Year);
        return (day + " " + Format.Time(t.RemindTime)).Trim();
    }

    private TaskRow ToRow(TaskItem t, bool showList)
    {
        var meta = new List<string>();
        if (When(t) is { Length: > 0 } when) meta.Add(when);
        if (t.Urgent) meta.Add(Loc.Get("Meta_Urgent"));
        if (t.Flagged) meta.Add("⚑ " + Loc.Get("Meta_Flagged"));
        if (t.Recurring) meta.Add("↻ " + Loc.Get("Repeat_" + RepeatRule.PresetOf(t.Rule, true).ToString().ToLowerInvariant()));
        var subs = _lib.Subtasks[t.Id].ToList();
        if (subs.Count > 0) meta.Add($"☑ {subs.Count(s => s.IsDone)}/{subs.Count}");
        if (_lib.Files[t.Id].Count() is > 0 and var files) meta.Add($"\U0001F4CE {files}");
        if (AssigneeName(t) is { Length: > 0 } who) meta.Add("\U0001F464 " + who);
        meta.AddRange(_lib.TagsOf[t.Id].Select(g => "#" + g.Name));
        if (showList && _lib.List(t.ListId) is { } l) meta.Add(l.Name);
        return new TaskRow(t.Id, t.Title, new string('!', Math.Clamp(t.Priority, 0, 3)), t.IsDone, string.Join("   ", meta),
            t.IsOverdue(_lib.Today), _lib.List(t.ListId)?.Color ?? "#8a8a8a");
    }

    private bool IsShared(string listId) => _lib.MembersOf(listId).Count > 1;

    private string AssigneeName(TaskItem t) =>
        t.AssigneeId is { } id && IsShared(t.ListId) ? Session.People(t.ListId).FirstOrDefault(p => p.UserId == id)?.DisplayName ?? "" : "";

    /// Changes the shown rows in place, so scrolling, focus and selection survive a sync.
    private void Sync(List<Row> next)
    {
        for (var i = 0; i < next.Count; i++)
        {
            var at = -1;
            for (var j = i; j < _rows.Count; j++) if (_rows[j].Key == next[i].Key) { at = j; break; }
            if (at < 0) _rows.Insert(i, next[i]);
            else
            {
                if (at != i) _rows.Move(at, i);
                if (!_rows[i].Equals(next[i])) _rows[i] = next[i];
            }
        }
        while (_rows.Count > next.Count) _rows.RemoveAt(_rows.Count - 1);
        TasksView.SelectedItem = _rows.OfType<TaskRow>().FirstOrDefault(r => r.Key == _selected);
    }

    private TaskItem? Selected => _selected is null ? null : _lib.Task(_selected);

    private void DrawDetail()
    {
        var t = _mode == Mode.Trash ? null : Selected;
        Detail.Visibility = t is not null && DetailsToggle.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        if (t is null) return;
        var other = (string?)Detail.Tag != t.Id;
        Detail.Tag = t.Id;
        // never overwrite what is being typed
        if (other || TitleBox.FocusState == FocusState.Unfocused) TitleBox.Text = t.Title;
        if (other || NotesBox.FocusState == FocusState.Unfocused) NotesBox.Text = t.Notes;
        DatePicker.Date = Day.Parse(t.RemindDate) is { } d ? new DateTimeOffset(d.ToDateTime(new TimeOnly(12, 0))) : null;
        TimeBox.SelectedItem = Format.Time(t.RemindTime);
        TimeBox.Text = Format.Time(t.RemindTime);
        UrgentSwitch.IsOn = t.Urgent;
        RepeatBox.SelectedIndex = (int)RepeatRule.PresetOf(t.Rule, t.Recurring);
        EarlyBox.SelectedIndex = Array.IndexOf(EarlyChoices, t.EarlyOffsetMin ?? 0);
        PriorityBox.SelectedIndex = Math.Clamp(t.Priority, 0, 3);
        ListBox.ItemsSource = _lib.Lists.ToList();
        ListBox.SelectedItem = _lib.List(t.ListId);
        ListBox.IsEnabled = t.ParentId is null;
        var people = IsShared(t.ListId) ? Session.People(t.ListId) : [];
        AssigneeRow.Visibility = people.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        var choices = people.Select(p => new Assignee(p.UserId, p.DisplayName ?? "?")).Prepend(new Assignee(null, Loc.Get("Assignee_None"))).ToList();
        // the same choices stay, so an open drop-down is not closed by a sync
        if (AssigneeBox.ItemsSource is not List<Assignee> shown || !shown.SequenceEqual(choices)) AssigneeBox.ItemsSource = choices;
        AssigneeBox.SelectedItem = ((List<Assignee>)AssigneeBox.ItemsSource).FirstOrDefault(c => c.Id == t.AssigneeId);
        DrawFiles(t);
        SubtasksPanel.Visibility = t.ParentId is null ? Visibility.Visible : Visibility.Collapsed;
        Subtasks.Children.Clear();
        foreach (var s in _lib.Subtasks[t.Id])
        {
            var box = new CheckBox { Content = s.Title, IsChecked = s.IsDone, Tag = s.Id };
            box.Click += Subtask_Click;
            Subtasks.Children.Add(box);
        }
    }

    // ---- navigation ----

    private void Go(Mode mode, Smart smart = Smart.Today, string id = "")
    {
        (_mode, _smart, _id) = (mode, smart, id);
        _selected = null;
        SearchBox.Text = "";
        Refresh();
    }

    private void Tile_Click(object sender, RoutedEventArgs e) => Go(Mode.Smart, (Smart)((Button)sender).Tag);
    private void List_Click(object sender, ItemClickEventArgs e) => Go(Mode.List, id: ((ListRow)e.ClickedItem).Id);
    private void Tag_Click(object sender, RoutedEventArgs e) => Go(Mode.Tag, id: (string)((Button)sender).Tag);
    private void Trash_Click(object sender, RoutedEventArgs e) => Go(Mode.Trash);

    private void Search_Changed(object sender, TextChangedEventArgs e)
    {
        if (_filling) return;
        if (_module == Module.Notes)
        {
            Notes.Search(SearchBox.Text);
            return;
        }
        if (_module == Module.Calendar)
        {
            Calendar.Search(SearchBox.Text.Trim());
            return;
        }
        if (SearchBox.Text.Length > 0 && _mode == Mode.Trash) _mode = Mode.Smart;
        Refresh();
    }

    private void Search_Invoked(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs args)
    {
        SearchBox.Focus(FocusState.Keyboard);
        args.Handled = true;
    }

    private void Task_Selected(object sender, SelectionChangedEventArgs e)
    {
        if (_filling) return;
        _selected = (TasksView.SelectedItem as TaskRow)?.Key;
        _filling = true;
        DrawDetail();
        _filling = false;
    }

    private void Details_Click(object sender, RoutedEventArgs e) { _filling = true; DrawDetail(); _filling = false; }

    // ---- adding ----

    private string? TargetList() => _mode == Mode.List ? _id : (_lib.List(Prefs.DefaultList) ?? _lib.Lists.FirstOrDefault())?.Id;

    private void NewTask_Click(object sender, RoutedEventArgs e) => AddBox.Focus(FocusState.Keyboard);

    private void NewTask_Invoked(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs args)
    {
        if (_module == Module.Calendar)
        {
            Calendar.AddEvent();
            args.Handled = true;
            return;
        }
        AddBox.Focus(FocusState.Keyboard);
        args.Handled = true;
    }

    private void Add_KeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key != VirtualKey.Enter || AddBox.Text.Trim().Length == 0) return;
        if (TargetList() is not { } list)
        {
            Empty.Text = Loc.Get("Empty_NoList");
            return;
        }
        var p = SmartEntry.Parse(AddBox.Text, DateOnly.FromDateTime(DateTime.Now));
        var fields = new List<(string, object?)>();
        if (p.Priority is { } prio) fields.Add(("priority", prio));
        var date = p.RemindDate is { } d ? Day.Format(d) : null;
        // added under Today or Urgent, the task must show up there
        if (date is null && _mode == Mode.Smart && _smart is Smart.Today or Smart.Scheduled) date = _lib.Today;
        if (date is not null) fields.Add(("remind_date", date));
        if (p.RemindTime is { } time) fields.Add(("remind_time", time));
        if (p.RepeatRule is { } rule) fields.Add(("repeat_rule", rule.ToValue()));
        if (_mode == Mode.Smart && _smart == Smart.Urgent) fields.Add(("urgent", true));
        var id = Uuid7.New();
        var tags = p.Tags.ToList();
        if (_mode == Mode.Tag) tags.Add(_id.TrimStart('#'));
        AddBox.Text = "";
        _selected = id;
        Commit([Edits.NewTask(id, list, p.Title, _lib.NextTaskPosition(list), [.. fields]),
            .. Edits.AddTags(_lib, id, list, tags.Distinct(StringComparer.OrdinalIgnoreCase))]);
    }

    // ---- editing ----

    private void Toggle(TaskItem t) => Commit(Edits.ToggleDone(t, Session.UserId ?? "", _lib.Today));

    private void Check_Click(object sender, RoutedEventArgs e)
    {
        if (_lib.Task((string)((Button)sender).Tag) is { } t) Toggle(t);
    }

    private void Edit(Func<TaskItem, Edit?> change)
    {
        if (!_filling && Selected is { } t && (string?)Detail.Tag == t.Id && change(t) is { } edit) Commit(edit);
    }

    private void SaveTitle()
    {
        if (Detail.Tag is string id && _lib.Task(id) is { } t && TitleBox.Text.Trim() is { Length: > 0 } title && title != t.Title)
            Commit(Edits.Set(t, ("title", title)));
    }

    private void Title_LostFocus(object sender, RoutedEventArgs e) => SaveTitle();
    private void Title_KeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key != VirtualKey.Enter) return;
        SaveTitle();
        e.Handled = true;
    }

    private void Notes_LostFocus(object sender, RoutedEventArgs e)
    {
        // TextBox keeps line breaks as \r, the other clients use \n
        var notes = NotesBox.Text.Replace("\r\n", "\n").Replace('\r', '\n');
        if (Detail.Tag is string id && _lib.Task(id) is { } t && notes != t.Notes) Commit(Edits.Set(t, ("notes", notes)));
    }

    private void Date_Changed(CalendarDatePicker sender, CalendarDatePickerDateChangedEventArgs args) => Edit(t =>
    {
        var date = args.NewDate is { } d ? Day.Format(DateOnly.FromDateTime(d.Date)) : null;
        return date == t.RemindDate ? null : Edits.SetDate(t, date);
    });

    private void SetTime(string? typed)
    {
        var time = TimeOnly.TryParse(typed, CultureInfo.InvariantCulture, out var v) ? v.ToString("HH:mm", CultureInfo.InvariantCulture) : null;
        if (time is null && !string.IsNullOrWhiteSpace(typed)) return; // not a time: the next redraw puts the old one back
        Edit(t => time == t.RemindTime ? null
            : time is not null && t.RemindDate is null ? Edits.Set(t, ("remind_time", time), ("remind_date", _lib.Today))
            : Edits.Set(t, ("remind_time", time)));
    }

    private void Time_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (TimeBox.SelectedItem is string s) SetTime(s);
    }

    private void Time_Submitted(ComboBox sender, ComboBoxTextSubmittedEventArgs args)
    {
        args.Handled = true;
        SetTime(args.Text.Trim());
    }

    private void Urgent_Toggled(object sender, RoutedEventArgs e) =>
        Edit(t => UrgentSwitch.IsOn == t.Urgent ? null : Edits.Set(t, ("urgent", UrgentSwitch.IsOn)));

    private void Repeat_Changed(object sender, SelectionChangedEventArgs e) => Edit(t =>
    {
        var preset = (RepeatPreset)RepeatBox.SelectedIndex;
        // "Custom" only shows a rule made elsewhere, choosing it changes nothing
        if (RepeatBox.SelectedIndex < 0 || preset == RepeatPreset.Custom || preset == RepeatRule.PresetOf(t.Rule, t.Recurring)) return null;
        var day = (Day.Parse(t.RemindDate) ?? Day.Parse(_lib.Today)!.Value).Day;
        return Edits.SetRepeat(t, RepeatRule.From(preset, t.Rule, day), _lib.Today);
    });

    private void Early_Changed(object sender, SelectionChangedEventArgs e) => Edit(t =>
    {
        if (EarlyBox.SelectedIndex < 0 || EarlyChoices[EarlyBox.SelectedIndex] == (t.EarlyOffsetMin ?? 0)) return null;
        var m = EarlyChoices[EarlyBox.SelectedIndex];
        return Edits.Set(t, ("early_offset_min", m == 0 ? null : m));
    });

    private void Assignee_Changed(object sender, SelectionChangedEventArgs e) => Edit(t =>
        AssigneeBox.SelectedItem is not Assignee a || a.Id == t.AssigneeId ? null : Edits.Set(t, ("assignee_id", a.Id)));

    private void Priority_Changed(object sender, SelectionChangedEventArgs e) =>
        Edit(t => PriorityBox.SelectedIndex < 0 || PriorityBox.SelectedIndex == t.Priority ? null : Edits.Set(t, ("priority", PriorityBox.SelectedIndex)));

    private async void Move_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (_filling || Selected is not { } t || ListBox.SelectedItem is not TaskList list || list.Id == t.ListId) return;
        await Move(t, list.Id);
    }
    private void Subtask_KeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key != VirtualKey.Enter || SubtaskBox.Text.Trim().Length == 0 || Selected is not { ParentId: null } t) return;
        var last = _lib.Subtasks[t.Id].Max(s => s.Position);
        var position = FractionalIndex.Between(string.IsNullOrEmpty(last) ? null : last, null);
        var title = SubtaskBox.Text;
        SubtaskBox.Text = "";
        Commit(Edits.NewTask(Uuid7.New(), t.ListId, title, position, ("parent_id", t.Id)));
    }

    private void Subtask_Click(object sender, RoutedEventArgs e)
    {
        if (_lib.Task((string)((CheckBox)sender).Tag) is { } s) Toggle(s);
    }

    // ---- deleting and undo ----

    private void Delete(TaskItem t)
    {
        _deleted = [t, .. _lib.Subtasks[t.Id]];
        _selected = null;
        Commit(Edits.Delete(_deleted));
        UndoBar.Message = Loc.Format("Undo_Deleted", t.Title);
        UndoBar.IsOpen = true;
    }

    private void Undo()
    {
        Commit(Edits.Restore(_deleted));
        _deleted = [];
        UndoBar.IsOpen = false;
    }

    private void Undo_Click(object sender, RoutedEventArgs e) => Undo();

    private void Undo_Invoked(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs args)
    {
        if (_module == Module.Calendar && FocusManager.GetFocusedElement(XamlRoot) is not TextBox)
        {
            Calendar.Undo();
            args.Handled = true;
            return;
        }
        // Ctrl+Z inside a text box stays the text box's own undo
        if (_deleted.Count == 0 || FocusManager.GetFocusedElement(XamlRoot) is TextBox) return;
        Undo();
        args.Handled = true;
    }

    private void Restore_Click(object sender, RoutedEventArgs e)
    {
        var r = (TrashRow)((Button)sender).Tag;
        var edits = new List<Edit> { new(r.Entity, r.Id, r.ListId, Restore: true) };
        if (r.Entity == Entities.Task)
            edits.AddRange(Session.Database.Records(Entities.Task).Where(x => x.IsDeleted && x.Text("parent_id") == r.Id)
                .Select(x => new Edit(Entities.Task, x.Id, r.ListId, Restore: true)));
        Commit(edits);
    }

    // ---- keyboard and menus ----

    private static bool Down(VirtualKey key) =>
        InputKeyboardSource.GetKeyStateForCurrentThread(key).HasFlag(Windows.UI.Core.CoreVirtualKeyStates.Down);

    private void Tasks_KeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (Selected is not { } t) return;
        if (e.Key == VirtualKey.Delete) Delete(t);
        else if (e.Key == VirtualKey.O && Down(VirtualKey.Control) && Down(VirtualKey.Shift)) OpenWindow(t.ListId);
        else if (e.Key == VirtualKey.Enter && Down(VirtualKey.Control)) Toggle(t);
        else if (e.Key == VirtualKey.Enter) TitleBox.Focus(FocusState.Keyboard);
        else if (e.Key == VirtualKey.F && Down(VirtualKey.Control) && Down(VirtualKey.Shift)) Commit(Edits.Set(t, ("flagged", !t.Flagged)));
        else return;
        e.Handled = true;
    }

    /// Order can be changed where the list shows its own order: inside a list.
    private void Nudge(TaskItem t, int step)
    {
        var open = _lib.OpenIn(t.ListId);
        var i = open.FindIndex(x => x.Id == t.Id);
        var to = i + step;
        if (i < 0 || to < 0 || to >= open.Count) return;
        var before = step < 0 ? (to > 0 ? open[to - 1].Position : null) : open[to].Position;
        var after = step < 0 ? open[to].Position : (to + 1 < open.Count ? open[to + 1].Position : null);
        try { Commit(Edits.Set(t, ("position", FractionalIndex.Between(before, after)))); }
        catch (ArgumentException) { /* equal neighbour positions leave no room */ }
    }

    private static MenuFlyoutItem Item(string key, Action action, VirtualKey? shortcut = null, VirtualKeyModifiers modifiers = VirtualKeyModifiers.None)
    {
        var item = new MenuFlyoutItem { Text = Loc.Get(key) };
        if (shortcut is { } k) item.KeyboardAcceleratorTextOverride = (modifiers == VirtualKeyModifiers.None ? "" : modifiers.ToString().Replace("Control", "Ctrl").Replace(", ", "+").Replace("Menu", "Alt") + "+") + k;
        item.Click += (_, _) => action();
        return item;
    }

    private void Task_RightTapped(object sender, RightTappedRoutedEventArgs e)
    {
        var row = (e.OriginalSource as FrameworkElement)?.DataContext as TaskRow ?? (e.OriginalSource as ListViewItem)?.Content as TaskRow;
        if (row is null) return;
        if (_lib.Task(row.Key) is not { } t) return;
        TasksView.SelectedItem = row;
        var menu = new MenuFlyout();
        menu.Items.Add(Item(t.IsDone ? "Menu_Reopen" : "Menu_Done", () => Toggle(t), VirtualKey.Enter, VirtualKeyModifiers.Control));
        menu.Items.Add(Item("Menu_Edit", () => TitleBox.Focus(FocusState.Keyboard), VirtualKey.Enter));
        menu.Items.Add(Item(t.Flagged ? "Menu_Unflag" : "Menu_Flag", () => Commit(Edits.Set(t, ("flagged", !t.Flagged)))));
        var priority = new MenuFlyoutSubItem { Text = Loc.Get("Menu_Priority") };
        for (var i = 0; i < 4; i++)
        {
            var n = i;
            priority.Items.Add(Item("Priority_" + n, () => Commit(Edits.Set(t, ("priority", n)))));
        }
        menu.Items.Add(priority);
        if (_mode == Mode.List && !t.IsDone)
        {
            menu.Items.Add(Item("Menu_Up", () => Nudge(t, -1)));
            menu.Items.Add(Item("Menu_Down", () => Nudge(t, 1)));
        }
        menu.Items.Add(new MenuFlyoutSeparator());
        menu.Items.Add(Item("Menu_Delete", () => Delete(t), VirtualKey.Delete));
        menu.ShowAt(TasksView, e.GetPosition(TasksView));
        e.Handled = true;
    }

    private void List_RightTapped(object sender, RightTappedRoutedEventArgs e)
    {
        var element = (FrameworkElement)sender;
        if (_lib.List((string)element.Tag) is not { } list) return;
        var menu = new MenuFlyout();
        FillListMenu(menu, list, share: true);
        menu.ShowAt(element, e.GetPosition(element));
        e.Handled = true;
    }

    // ---- dialogs ----

    private async Task<bool> Confirm(string title, string text, string action)
    {
        var dialog = new ContentDialog
        {
            XamlRoot = XamlRoot, Title = title, Content = new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap },
            PrimaryButtonText = action, CloseButtonText = Loc.Get("Dialog_Cancel"), DefaultButton = ContentDialogButton.Close,
            RequestedTheme = ActualTheme,
        };
        return await dialog.ShowAsync() == ContentDialogResult.Primary;
    }

    private async void NewList_Click(object sender, RoutedEventArgs e) => await EditList(null);

    private async Task EditList(TaskList? list)
    {
        var name = new TextBox { Header = Loc.Get("Dialog_ListName"), Text = list?.Name ?? "" };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetAutomationId(name, "ListName");
        var colors = new GridView { SelectionMode = ListViewSelectionMode.Single };
        foreach (var c in ListColors)
            colors.Items.Add(new Border { Width = 24, Height = 24, CornerRadius = new(12), Background = Ui.Brush(c), Tag = c });
        colors.SelectedIndex = Math.Max(0, Array.IndexOf(ListColors, list?.Color));
        var panel = new StackPanel { Spacing = 12, Width = 320 };
        panel.Children.Add(name);
        panel.Children.Add(colors);
        var dialog = new ContentDialog
        {
            XamlRoot = XamlRoot, Title = Loc.Get(list is null ? "Dialog_NewList" : "Dialog_EditList"), Content = panel,
            PrimaryButtonText = Loc.Get(list is null ? "Dialog_Add" : "Dialog_Save"), CloseButtonText = Loc.Get("Dialog_Cancel"),
            DefaultButton = ContentDialogButton.Primary, IsPrimaryButtonEnabled = name.Text.Length > 0, RequestedTheme = ActualTheme,
        };
        name.TextChanged += (_, _) => dialog.IsPrimaryButtonEnabled = name.Text.Trim().Length > 0;
        if (await dialog.ShowAsync() != ContentDialogResult.Primary) return;
        var color = (string)((Border)colors.SelectedItem).Tag;
        if (list is not null)
        {
            Commit(new Edit(Entities.List, list.Id, list.Id, new Dictionary<string, object?> { ["name"] = name.Text.Trim(), ["color"] = color }));
            return;
        }
        var id = Uuid7.New();
        Commit(Edits.NewList(id, name.Text, color, _lib.NextListPosition()));
        Go(Mode.List, id: id);
    }

    private async void SignOut_Click(object sender, RoutedEventArgs e) => await SignOut();

    private async Task SignOut()
    {
        if (!await Confirm(Loc.Get("Dialog_SignOut"), Loc.Get("Dialog_SignOutText"), Loc.Get("Dialog_SignOut"))) return;
        CloseWindows();
        await Session.SignOutAsync();
        App.Window.ShowLogin();
    }
}
