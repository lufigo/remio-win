using System.Globalization;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using Remio.Core.Calendar;
using Remio.Core.Sync;
using Remio.Core.Tasks;
using Remio_App.Services;

namespace Remio_App.Views;

/// The calendar module (design WinKalendar, WinDen, WinMesic, WinRok, WinAgenda): its own sidebar and the views.
/// Everything shown is rebuilt from the local database.
public sealed partial class CalendarView : UserControl
{
    private enum View { Day, Week, Month, Year, Agenda }

    /// What a day shows: an event's occurrence, or a task with a date.
    private sealed record Item(Occurrence? Event, TaskItem? Task, string Title, string Color, string? Detail, bool AllDay,
        DateTimeOffset Start, DateTimeOffset End, DateOnly First, DateOnly Last);

    private static Session Session => Session.Current;
    private static CultureInfo Culture => CultureInfo.CurrentUICulture;
    private static DateOnly Today => DateOnly.FromDateTime(DateTime.Now);

    private readonly Grid _root = new();
    private readonly StackPanel _side = new();
    private readonly Ellipse _syncDot = new() { Width = 8, Height = 8, VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBlock _syncText = Secondary("");
    private readonly TextBlock _title = new() { FontSize = 20, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center, Margin = new(8, 0, 0, 0) };
    private readonly Dictionary<View, ToggleButton> _views = [];
    private readonly Grid _body = new();
    private readonly DispatcherTimer _minute = new() { Interval = TimeSpan.FromMinutes(1) };

    private CalendarData _data = CalendarData.Empty;
    private Library _lib = new([], "");
    private View _view;
    private DateOnly _date = Today, _month = Today, _drawn;
    private string _search = "";

    /// A task picked in the calendar: the tasks module shows it.
    public event Action<TaskItem>? TaskPicked;

    public CalendarView()
    {
        _view = Enum.TryParse<View>(Prefs.CalendarView, out var v) ? v : View.Week;
        Build();
        Content = _root;
        Loaded += (_, _) =>
        {
            Session.Database.Changed += OnDataChanged;
            _minute.Start();
        };
        Unloaded += (_, _) =>
        {
            Session.Database.Changed -= OnDataChanged;
            _minute.Stop();
        };
        // midnight moves the today mark
        _minute.Tick += (_, _) => { if (Visibility == Visibility.Visible && _drawn != Today) Refresh(); };
        ActualThemeChanged += (_, _) => Refresh();
    }

    private void OnDataChanged() => DispatcherQueue.TryEnqueue(() => { if (Visibility == Visibility.Visible) Refresh(); });

    public void Open() => Refresh();

    public void ShowDay(DateOnly day)
    {
        LeavePlanning();
        _date = day;
        _month = day;
        Refresh();
    }

    /// Ctrl+N in this module.
    public void AddEvent()
    {
        LeavePlanning();
        NewEvent(null, this);
    }

    public void Search(string text)
    {
        if (_search == text) return;
        _search = text;
        if (text.Length > 0) LeavePlanning();
        DrawBody();
    }

    public void ShowSync(string text, Brush dot)
    {
        _syncText.Text = text;
        _syncDot.Fill = dot;
    }

    private void Refresh()
    {
        if (Session.Sync is null) return;
        var records = Session.Database.Records();
        _data = new CalendarData(records, Session.UserId ?? "", _data);
        _lib = new Library(records, Wall.Date(Today));
        _drawn = Today;
        DrawSide();
        DrawBody();
    }

    private void Commit(params IReadOnlyList<Edit> edits)
    {
        if (edits.Count == 0 || Session.Sync is not { } sync) return;
        sync.Commit(edits);
        _ = sync.SyncAsync();
    }

    // ---- shell ----

    private void Build()
    {
        _root.ColumnDefinitions.Add(new() { Width = new(256) });
        _root.ColumnDefinitions.Add(new());

        var side = new Grid { Padding = new(4, 4, 8, 10) };
        side.RowDefinitions.Add(new());
        side.RowDefinitions.Add(new() { Height = GridLength.Auto });
        side.Children.Add(new ScrollViewer { Content = _side });
        var sync = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Padding = new(10, 8, 10, 0) };
        sync.Children.Add(_syncDot);
        sync.Children.Add(_syncText);
        Grid.SetRow(sync, 1);
        side.Children.Add(sync);
        _root.Children.Add(side);

        var main = new Grid
        {
            Background = Theme("LayerFillColorDefaultBrush"), BorderBrush = Theme("CardStrokeColorDefaultBrush"),
            BorderThickness = new(1, 1, 0, 0), CornerRadius = new(8, 0, 0, 0),
        };
        main.RowDefinitions.Add(new() { Height = new(52) });
        main.RowDefinitions.Add(new());

        var bar = new Grid { Padding = new(12, 0, 12, 0), BorderBrush = Theme("DividerStrokeColorDefaultBrush"), BorderThickness = new(0, 0, 0, 1), ColumnSpacing = 8 };
        bar.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
        bar.ColumnDefinitions.Add(new());
        bar.ColumnDefinitions.Add(new() { Width = GridLength.Auto });

        var left = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4, VerticalAlignment = VerticalAlignment.Center };
        var add = new Button { Content = IconText("\uE710", Loc.Get("Cal_New")), Style = (Style)Application.Current.Resources["AccentButtonStyle"] };
        add.Click += (_, _) => NewEvent(null, add);
        Id(add, "CalNew");
        left.Children.Add(add);
        var today = new Button { Content = IconText("\uE787", Loc.Get("Cal_Today")) };
        today.Click += (_, _) => GoTo(Today);
        Id(today, "CalToday");
        left.Children.Add(today);
        left.Children.Add(Icon("\uE76B", Loc.Get("Cal_Previous"), "CalPrev", () => Step(-1)));
        left.Children.Add(Icon("\uE76C", Loc.Get("Cal_Next"), "CalNext", () => Step(1)));
        bar.Children.Add(left);
        _title.TextTrimming = TextTrimming.CharacterEllipsis;
        AutomationProperties.SetHeadingLevel(_title, Microsoft.UI.Xaml.Automation.Peers.AutomationHeadingLevel.Level1);
        Grid.SetColumn(_title, 1);
        bar.Children.Add(_title);

        var segments = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 2 };
        foreach (var view in Enum.GetValues<View>())
        {
            var button = new ToggleButton
            {
                Content = Loc.Get("Cal_View_" + view), IsChecked = view == _view, BorderThickness = new(0), Padding = new(12, 3, 12, 3),
                MinHeight = 26, Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent),
            };
            button.Click += (_, _) => Show(view);
            Id(button, "CalView" + view);
            _views[view] = button;
            segments.Children.Add(button);
        }
        var box = new Border
        {
            Child = segments, Padding = new(2), CornerRadius = new(4), BorderThickness = new(1), VerticalAlignment = VerticalAlignment.Center,
            BorderBrush = Theme("CardStrokeColorDefaultBrush"), Background = Theme("CardBackgroundFillColorDefaultBrush"),
        };
        var right = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, VerticalAlignment = VerticalAlignment.Center };
        right.Children.Add(box);
        var more = Icon("\uE712", Loc.Get("Cmd_More"), "CalMore", () => { });
        more.Click += (_, _) => MoreMenu(more);
        right.Children.Add(more);
        Grid.SetColumn(right, 2);
        bar.Children.Add(right);
        main.Children.Add(bar);
        BuildPlanning(main, bar);

        Grid.SetRow(_body, 1);
        _body.SizeChanged += (_, e) => { if (_view == View.Month && e.NewSize.Height != e.PreviousSize.Height) DrawBody(); };
        main.Children.Add(_body);
        Grid.SetRow(_undoBar, 1);
        main.Children.Add(_undoBar);
        Grid.SetColumn(main, 1);
        _root.Children.Add(main);
    }

    private void Show(View view)
    {
        LeavePlanning();
        _view = view;
        Prefs.CalendarView = view.ToString();
        foreach (var (v, button) in _views) button.IsChecked = v == view;
        DrawBody();
    }

    private void GoTo(DateOnly date, View? view = null)
    {
        LeavePlanning();
        _date = _month = date;
        DrawSide();
        if (view is { } v) Show(v);
        else DrawBody();
    }

    private void Step(int by) => GoTo(_view switch
    {
        View.Day => _date.AddDays(by),
        View.Week => _date.AddDays(7 * by),
        View.Year => _date.AddYears(by),
        _ => _date.AddMonths(by),
    });

    // ---- sidebar: mini month, calendars ----

    private void DrawSide()
    {
        _side.Children.Clear();
        var head = new Grid { Padding = new(8, 0, 0, 0) };
        head.ColumnDefinitions.Add(new());
        head.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
        head.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
        head.Children.Add(new TextBlock { Text = MonthTitle(_month), FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center });
        var back = Icon("\uE76B", Loc.Get("Cal_PreviousMonth"), "MiniPrev", () => { _month = _month.AddMonths(-1); DrawSide(); });
        var next = Icon("\uE76C", Loc.Get("Cal_NextMonth"), "MiniNext", () => { _month = _month.AddMonths(1); DrawSide(); });
        Grid.SetColumn(back, 1);
        Grid.SetColumn(next, 2);
        head.Children.Add(back);
        head.Children.Add(next);
        _side.Children.Add(head);
        _side.Children.Add(MiniMonth(_month, weekdays: true, otherMonths: true, cell: 26, day => GoTo(day, _view is View.Year ? View.Day : null)));

        var mine = _data.Calendars.Where(c => c.Role == CalRole.Owner).ToList();
        var shared = _data.Calendars.Where(c => c.Role != CalRole.Owner).ToList();
        if (mine.Count > 0) _side.Children.Add(Section(Loc.Get("Cal_Mine")));
        foreach (var c in mine) _side.Children.Add(CalendarRow(c));
        if (shared.Count > 0) _side.Children.Add(Section(Loc.Get("Cal_Shared")));
        foreach (var c in shared) _side.Children.Add(CalendarRow(c));
        DrawPlanning();
    }

    partial void DrawPlanning();

    private FrameworkElement CalendarRow(CalendarInfo c)
    {
        var mark = new Border
        {
            Width = 18, Height = 18, CornerRadius = new(4), BorderThickness = new(1.5), BorderBrush = Ui.Brush(c.Color),
            Background = c.Hidden ? new SolidColorBrush(Microsoft.UI.Colors.Transparent) : Ui.Brush(c.Color),
            Child = c.Hidden ? null : new FontIcon { Glyph = "\uE73E", FontSize = 11, Foreground = Ui.Brush("#ffffff") },
        };
        var row = new Grid { ColumnSpacing = 10 };
        row.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
        row.ColumnDefinitions.Add(new());
        row.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
        row.Children.Add(mark);
        var name = new TextBlock { Text = c.Name, TextTrimming = TextTrimming.CharacterEllipsis };
        Grid.SetColumn(name, 1);
        row.Children.Add(name);
        if (c.Role == CalRole.Busy)
        {
            var note = Secondary(Loc.Get("Cal_Busy"));
            Grid.SetColumn(note, 2);
            row.Children.Add(note);
        }
        var button = new ToggleButton
        {
            Content = row, IsChecked = !c.Hidden, HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Stretch,
            MinHeight = 36, Padding = new(10, 4, 10, 4), BorderThickness = new(0),
        };
        // the row looks the same checked or not: the square says it
        foreach (var key in new[] { "Background", "BackgroundChecked" })
            button.Resources["ToggleButton" + key] = new SolidColorBrush(Microsoft.UI.Colors.Transparent);
        button.Resources["ToggleButtonBackgroundPointerOver"] = button.Resources["ToggleButtonBackgroundCheckedPointerOver"] = Theme("SubtleFillColorSecondaryBrush");
        button.Resources["ToggleButtonBackgroundPressed"] = button.Resources["ToggleButtonBackgroundCheckedPressed"] = Theme("SubtleFillColorTertiaryBrush");
        foreach (var key in new[] { "ForegroundChecked", "ForegroundCheckedPointerOver", "ForegroundCheckedPressed" })
            button.Resources["ToggleButton" + key] = Theme("TextFillColorPrimaryBrush");
        button.Click += (_, _) =>
        {
            if (c.MemberId is { } member)
                Commit(new Edit(Entities.CalendarMember, member, c.Id, new Dictionary<string, object?> { ["hidden"] = !c.Hidden }));
        };
        CalendarMenu(button, c);
        AutomationProperties.SetName(button, c.Name);
        return button;
    }

    partial void CalendarMenu(FrameworkElement row, CalendarInfo calendar);
    partial void NewEvent(DateTime? at, FrameworkElement anchor);
    partial void OpenEvent(Occurrence occurrence, FrameworkElement anchor);

    private void Open(Item item, FrameworkElement anchor)
    {
        if (item.Task is { } task) TaskPicked?.Invoke(task);
        else if (item.Event is { } o) OpenEvent(o, anchor);
    }

    // ---- what the views show ----

    /// Events and dated tasks that touch the days, in the order of their start.
    private List<Item> Items(DateOnly first, DateOnly last)
    {
        var from = new DateTimeOffset(first.ToDateTime(TimeOnly.MinValue));
        var to = new DateTimeOffset(last.AddDays(1).ToDateTime(TimeOnly.MinValue));
        var items = _data.Occurrences(from, to).Select(o =>
        {
            var days = o.Days();
            var title = o.Event.Busy ? Loc.Get("Cal_BusyEvent") : o.Event.Title.Length > 0 ? o.Event.Title : Loc.Get("Cal_Untitled");
            return new Item(o, null, title, o.Event.Color is { Length: > 0 } own ? own : o.Calendar.Color, o.Event.Location, o.AllDay,
                o.StartAt, o.EndAt, days.First, days.Last);
        }).ToList();
        foreach (var t in _lib.Tasks)
        {
            if (t.IsDone || t.RemindDate is not { } date || !DateOnly.TryParseExact(date, "yyyy-MM-dd", out var day) || day < first || day > last) continue;
            var list = _lib.List(t.ListId);
            var timed = TimeOnly.TryParse(t.RemindTime, CultureInfo.InvariantCulture, out var time);
            var at = new DateTimeOffset(day.ToDateTime(timed ? time : TimeOnly.MinValue));
            items.Add(new(null, t, t.Title, list?.Color ?? "#0a84ff", Loc.Format("Cal_TaskIn", list?.Name ?? ""), !timed,
                at, timed ? at.AddMinutes(30) : at, day, day));
        }
        return items.Where(i => i.Last >= first && i.First <= last)
            .OrderBy(i => i.First).ThenByDescending(i => i.AllDay).ThenBy(i => i.Start).ThenBy(i => i.Title, StringComparer.CurrentCulture).ToList();
    }

    private void DrawBody()
    {
        _body.Children.Clear();
        _body.RowDefinitions.Clear();
        _body.ColumnDefinitions.Clear();
        _title.Text = _view switch
        {
            View.Day => _date.ToString(Format.Czech ? "d. MMMM yyyy" : "MMMM d, yyyy", Culture),
            View.Week => MonthTitle(Monday(_date).AddDays(3)),
            View.Year => _date.Year.ToString(Culture),
            _ => MonthTitle(_date),
        };
        if (_search.Length > 0) DrawFound();
        else if (_view == View.Day) DrawDays(_date, 1);
        else if (_view == View.Week) DrawDays(Monday(_date), 7);
        else if (_view == View.Month) DrawMonth();
        else if (_view == View.Year) DrawYear();
        else DrawAgenda();
    }

    // ---- pieces ----

    private static DateOnly Monday(DateOnly d) => d.AddDays(-(((int)d.DayOfWeek + 6) % 7));
    private static string Capital(string s) => s.Length == 0 ? s : char.ToUpper(s[0], Culture) + s[1..];
    private static string MonthName(DateOnly d) => Capital(Culture.DateTimeFormat.MonthNames[d.Month - 1]);
    private static string MonthTitle(DateOnly d) => $"{MonthName(d)} {d.Year}";
    private static string DayName(DayOfWeek d) => Capital(Culture.DateTimeFormat.AbbreviatedDayNames[(int)d]);
    private static string Clock(DateTimeOffset at) => at.ToLocalTime().ToString("t", Culture);

    private static Brush Theme(string key) => (Brush)Application.Current.Resources[key];

    /// The colour of a calendar over the background, as an event's fill.
    private static SolidColorBrush Tint(string color)
    {
        var brush = Ui.Brush(color);
        var c = brush.Color;
        return new SolidColorBrush(Windows.UI.Color.FromArgb(0x2e, c.R, c.G, c.B));
    }

    private static TextBlock Secondary(string text) => new() { Text = text, FontSize = 12, Foreground = Theme("TextFillColorSecondaryBrush") };

    private static TextBlock Section(string text) => new() { Text = text, FontSize = 12, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, Margin = new(10, 16, 10, 4) };

    private static StackPanel IconText(string glyph, string text)
    {
        var panel = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        panel.Children.Add(new FontIcon { Glyph = glyph, FontSize = 13 });
        panel.Children.Add(new TextBlock { Text = text });
        return panel;
    }

    private static void Id(FrameworkElement element, string id) => AutomationProperties.SetAutomationId(element, id);

    private static Button Icon(string glyph, string name, string id, Action click)
    {
        var button = new Button
        {
            Content = new FontIcon { Glyph = glyph, FontSize = 12 }, Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent),
            BorderThickness = new(0), MinWidth = 32, Height = 32,
        };
        button.Click += (_, _) => click();
        AutomationProperties.SetName(button, name);
        ToolTipService.SetToolTip(button, name);
        Id(button, id);
        return button;
    }

    /// A small month: the sidebar's and the twelve of the year view.
    private Grid MiniMonth(DateOnly month, bool weekdays, bool otherMonths, double cell, Action<DateOnly> pick)
    {
        var grid = new Grid { RowSpacing = 2, Margin = new(4, 4, 4, 0) };
        for (var i = 0; i < 7; i++) grid.ColumnDefinitions.Add(new());
        var row = 0;
        void Place(FrameworkElement element, int column)
        {
            while (grid.RowDefinitions.Count <= row) grid.RowDefinitions.Add(new() { Height = new(cell) });
            Grid.SetRow(element, row);
            Grid.SetColumn(element, column);
            grid.Children.Add(element);
        }
        if (weekdays)
        {
            for (var i = 0; i < 7; i++)
            {
                var name = Secondary(DayName((DayOfWeek)((i + 1) % 7)));
                name.HorizontalAlignment = HorizontalAlignment.Center;
                name.VerticalAlignment = VerticalAlignment.Center;
                Place(name, i);
            }
            row++;
        }
        var first = new DateOnly(month.Year, month.Month, 1);
        var end = first.AddMonths(1);
        for (var day = Monday(first); day < end || (otherMonths && (int)day.DayOfWeek != 1); day = day.AddDays(1))
        {
            var column = ((int)day.DayOfWeek + 6) % 7;
            var outside = day.Month != month.Month;
            if (!outside || otherMonths)
            {
                var d = day;
                var button = new Button
                {
                    Content = d.Day.ToString(Culture), FontSize = 12, Padding = new(0), MinWidth = 0, MinHeight = 0, Width = cell + 6, Height = cell,
                    CornerRadius = new(cell / 2), BorderThickness = new(0), HorizontalAlignment = HorizontalAlignment.Center,
                };
                if (outside) button.Foreground = Theme("TextFillColorSecondaryBrush");
                if (d == Today && !outside) button.Style = (Style)Application.Current.Resources["AccentButtonStyle"];
                else button.Background = d == _date && !outside ? Theme("SubtleFillColorSecondaryBrush") : new SolidColorBrush(Microsoft.UI.Colors.Transparent);
                button.Click += (_, _) => pick(d);
                AutomationProperties.SetName(button, d.ToString("D", Culture));
                Place(button, column);
            }
            if (column == 6) row++;
        }
        return grid;
    }
}
