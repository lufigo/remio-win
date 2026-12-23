using System.Text.Json;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Remio.Core.Calendar;
using Remio.Core.Net;
using Remio_App.Services;
using Windows.ApplicationModel.DataTransfer;

namespace Remio_App.Views;

/// Bookings and free time (design WinRezervace, WinTypSchuzky, WinVolnyCas), shown in place of the grid.
public sealed partial class CalendarView
{
    private const string Bookings = "bookings", FreeTime = "free";
    private static readonly int[] TypeDurations = [15, 30, 45, 60, 90, 120];
    private static readonly int[] Buffers = [0, 5, 10, 15, 30, 60];
    private static readonly int[] Notices = [60, 240, 720, 1440, 2880, 10080];
    private static readonly string[] Places = ["none", "video", "place", "phone"];
    private static readonly string[] HostModes = ["solo", "collective", "round_robin"];
    private static readonly string[] Sharing_ = ["nobody", "instance"];

    private string? _planning;
    private Grid? _toolbar;
    private readonly StackPanel _planBar = new() { Orientation = Orientation.Horizontal, Padding = new(12, 0, 12, 0), BorderThickness = new(0, 0, 0, 1), Visibility = Visibility.Collapsed };
    private readonly ScrollViewer _planScroll = new() { Visibility = Visibility.Collapsed };
    private readonly StackPanel _plan = new() { Padding = new(24, 20, 24, 24), Spacing = 6, MaxWidth = 920, HorizontalAlignment = HorizontalAlignment.Left, Width = 920 };
    private readonly InfoBar _planNotice = new() { IsClosable = true };

    private void BuildPlanning(Grid main, Grid toolbar)
    {
        _toolbar = toolbar;
        _planBar.BorderBrush = Theme("DividerStrokeColorDefaultBrush");
        var add = new Button { Content = IconText("\uE710", Loc.Get("Book_NewType")), Style = (Style)Application.Current.Resources["AccentButtonStyle"], VerticalAlignment = VerticalAlignment.Center };
        add.Click += async (_, _) => await EditType(null);
        Id(add, "BookNew");
        _planBar.Children.Add(add);
        _planScroll.Content = _plan;
        Grid.SetRow(_planScroll, 1);
        main.Children.Add(_planBar);
        main.Children.Add(_planScroll);
    }

    partial void DrawPlanning()
    {
        _side.Children.Add(Section(Loc.Get("Plan_Title")));
        foreach (var (key, glyph, label) in new[] { (Bookings, "\uE71B", "Plan_Bookings"), (FreeTime, "\uE823", "Plan_FreeTime") })
        {
            var button = new Button
            {
                Content = IconText(glyph, Loc.Get(label)), HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Left,
                MinHeight = 36, Padding = new(10, 4, 10, 4), BorderThickness = new(0),
                Background = _planning == key ? Theme("SubtleFillColorSecondaryBrush") : new SolidColorBrush(Microsoft.UI.Colors.Transparent),
            };
            button.Click += async (_, _) => await OpenPlanning(key);
            Id(button, "Plan_" + key);
            AutomationProperties.SetName(button, Loc.Get(label));
            _side.Children.Add(button);
        }
    }

    private async Task OpenPlanning(string page)
    {
        _planning = page;
        ShowPlanning();
        DrawSide();
        await DrawPlan();
    }

    /// Back to the grid; the callers draw what they show.
    private void LeavePlanning()
    {
        if (_planning is null) return;
        _planning = null;
        ShowPlanning();
        DrawSide();
    }

    private void ShowPlanning()
    {
        var on = _planning is not null;
        _toolbar!.Visibility = _body.Visibility = on ? Visibility.Collapsed : Visibility.Visible;
        _planScroll.Visibility = on ? Visibility.Visible : Visibility.Collapsed;
        _planBar.Visibility = _planning == Bookings ? Visibility.Visible : Visibility.Collapsed;
        Grid.SetRow(_planScroll, _planning == Bookings ? 1 : 0);
        Grid.SetRowSpan(_planScroll, _planning == Bookings ? 1 : 2);
    }

    private static TextBlock PlanSection(string text) => new() { Text = text, FontSize = 12, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, Margin = new(0, 14, 0, 4) };

    private async Task DrawPlan()
    {
        var page = _planning;
        _plan.Children.Clear();
        _planNotice.IsOpen = false;
        _plan.Children.Add(new TextBlock { Text = Loc.Get(page == Bookings ? "Plan_Bookings" : "Plan_FreeTime"), FontSize = 28, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold });
        _plan.Children.Add(Secondary(Loc.Get(page == Bookings ? "Book_Lead" : "Free_Lead")));
        _plan.Children.Add(_planNotice);
        var body = new StackPanel { Spacing = 6 };
        if (page == Bookings) await DrawBookings(body);
        else await DrawFreeTime(body);
        // the answer of the server may come after the user moved on
        if (_planning == page && !_plan.Children.Contains(body))
        {
            while (_plan.Children.Count > 3) _plan.Children.RemoveAt(3);
            _plan.Children.Add(body);
        }
    }

    // ---- bookings ----

    private static string Span(JsonElement booking, bool withEnd)
    {
        if (!DateTimeOffset.TryParse(Str(booking, "start"), out var start) || !DateTimeOffset.TryParse(Str(booking, "end"), out var end)) return "";
        var from = start.ToLocalTime();
        var day = from.ToString(Format.Czech ? "ddd d. M." : "ddd MMM d", Culture);
        var time = Format.Time(from.ToString("HH:mm"));
        return withEnd ? $"{day} · {time}–{Format.Time(end.ToLocalTime().ToString("HH:mm"))}" : $"{day} {time}";
    }

    private string BookingLink(JsonElement type)
    {
        var url = Str(type, "url");
        return url.StartsWith('/') && Session.Api is { } api ? api.Server.ToString().TrimEnd('/') + url : url;
    }

    private async Task DrawBookings(StackPanel into)
    {
        await Try(_planNotice, async api =>
        {
            var info = await api.JsonAsync(HttpMethod.Get, "booking");
            _planBar.IsHitTestVisible = info.GetProperty("available").ValueKind == JsonValueKind.True;
            _planBar.Opacity = _planBar.IsHitTestVisible ? 1 : 0.4;
            if (info.GetProperty("available").ValueKind != JsonValueKind.True)
            {
                into.Children.Add(new TextBlock { Text = Loc.Get("Book_Unavailable"), TextWrapping = TextWrapping.Wrap, Margin = new(0, 12, 0, 0) });
                return;
            }
            var pending = List(await api.JsonAsync(HttpMethod.Get, "bookings?scope=pending"));
            var types = List(await api.JsonAsync(HttpMethod.Get, "booking/types"));
            var upcoming = List(await api.JsonAsync(HttpMethod.Get, "bookings?scope=upcoming")).Where(b => Str(b, "status") == "confirmed").ToList();

            if (pending.Count > 0) into.Children.Add(PlanSection(Loc.Format("Book_Pending", pending.Count)));
            foreach (var b in pending) into.Children.Add(Waiting(b));

            into.Children.Add(PlanSection(Loc.Get("Book_Types")));
            if (types.Count == 0) into.Children.Add(Secondary(Loc.Get("Book_NoTypes")));
            foreach (var t in types) into.Children.Add(TypeRow(t));

            if (upcoming.Count > 0) into.Children.Add(PlanSection(Loc.Get("Book_Upcoming")));
            foreach (var b in upcoming)
            {
                var who = IconText("\uE77B", $"{Str(b, "guest_name")} · {Str(b, "type_title")}");
                into.Children.Add(Framed(Line(who, Secondary(Span(b, false)))));
            }
        });
    }

    private Border Waiting(JsonElement booking)
    {
        var id = Str(booking, "id");
        var panel = new StackPanel { Spacing = 4, Margin = new(0, 6, 0, 6) };
        panel.Children.Add(new TextBlock { Text = Str(booking, "guest_name"), FontWeight = Microsoft.UI.Text.FontWeights.SemiBold });
        panel.Children.Add(Secondary($"{Str(booking, "type_title")} · {Span(booking, true)} · {Str(booking, "guest_email")}"));
        if (booking.TryGetProperty("answers", out var answers))
            foreach (var a in List(answers).Where(a => Str(a, "answer").Length > 0))
                panel.Children.Add(new TextBlock { Text = $"„{Str(a, "answer")}“", TextWrapping = TextWrapping.Wrap });
        var actions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Margin = new(0, 6, 0, 0) };
        foreach (var (key, action) in new[] { ("Book_Approve", "approve"), ("Book_Propose", "propose"), ("Book_Decline", "decline") })
        {
            var button = new Button { Content = Loc.Get(key) };
            if (action == "approve") button.Style = (Style)Application.Current.Resources["AccentButtonStyle"];
            Id(button, "Book_" + action);
            button.Click += async (_, _) =>
            {
                actions.IsHitTestVisible = false;
                if (await Try(_planNotice, a => a.JsonAsync(HttpMethod.Post, $"bookings/{id}/{action}")))
                {
                    await SyncNow();
                    await DrawPlan();
                }
                else actions.IsHitTestVisible = true;
            };
            actions.Children.Add(button);
        }
        panel.Children.Add(actions);
        var card = Framed(panel);
        card.BorderBrush = Theme("AccentFillColorDefaultBrush");
        card.BorderThickness = new(3, 0, 0, 0);
        return card;
    }

    private Border TypeRow(JsonElement type)
    {
        var id = Str(type, "id");
        var mine = type.TryGetProperty("mine", out var m) && m.ValueKind == JsonValueKind.True;
        var link = BookingLink(type);
        var where = Str(type, "location_kind") switch
        {
            "video" => Loc.Get("Book_Place_video").ToLower(Culture),
            "phone" => Loc.Get("Book_Place_phone").ToLower(Culture),
            "place" => Str(type, "location"),
            _ => "",
        };
        var text = new StackPanel();
        text.Children.Add(new TextBlock { Text = Str(type, "title") });
        text.Children.Add(Secondary(string.Join(" · ", new[] { Loc.Format("Cal_Minutes", Int(type, "duration_min")), where, link.Replace("https://", "").Replace("http://", "") }.Where(s => s.Length > 0))));
        var left = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 12 };
        left.Children.Add(new FontIcon { Glyph = "\uE71B", FontSize = 14 });
        left.Children.Add(text);

        var right = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        var enabled = type.GetProperty("enabled").ValueKind == JsonValueKind.True;
        if (mine)
        {
            var state = new TextBlock { Text = Loc.Get(enabled ? "Book_On" : "Book_Off"), VerticalAlignment = VerticalAlignment.Center };
            var toggle = new ToggleSwitch { IsOn = enabled, OnContent = null, OffContent = null, MinWidth = 0 };
            AutomationProperties.SetName(toggle, Str(type, "title"));
            toggle.Toggled += async (_, _) =>
            {
                await Try(_planNotice, a => a.JsonAsync(HttpMethod.Patch, "booking/types/" + id, new { enabled = toggle.IsOn }));
                await DrawPlan();
            };
            right.Children.Add(state);
            right.Children.Add(toggle);
        }
        var copy = new Button { Content = Loc.Get("Book_CopyLink"), VerticalAlignment = VerticalAlignment.Center };
        copy.Click += (_, _) =>
        {
            var data = new DataPackage();
            data.SetText(link);
            Clipboard.SetContent(data);
        };
        right.Children.Add(copy);
        if (mine)
        {
            var edit = new Button { Content = Loc.Get("Book_Edit"), VerticalAlignment = VerticalAlignment.Center };
            edit.Click += async (_, _) => await EditType(type);
            Id(edit, "BookEdit");
            right.Children.Add(edit);
        }
        return Framed(Line(left, right));
    }

    // ---- a meeting type ----

    private static ComboBox Choice(string header, IReadOnlyList<string> items, int selected) =>
        new() { Header = header, ItemsSource = items.ToList(), SelectedIndex = selected, HorizontalAlignment = HorizontalAlignment.Stretch };

    /// The offered values with the stored one among them, so that saving never changes it by itself.
    private static List<int> With(int[] offered, int stored) => offered.Append(stored).Distinct().Order().ToList();

    private static string Ahead(int minutes) => minutes % 1440 == 0 && minutes >= 2880 ? Loc.Format("Book_Days", minutes / 1440)
        : minutes % 60 == 0 ? Loc.Format("Book_Hours", minutes / 60) : Loc.Format("Cal_Minutes", minutes);

    private async Task EditType(JsonElement? existing)
    {
        var t = existing ?? default;
        var has = existing is not null;
        var calendars = _data.Writable.Where(c => c.Kind == "local").ToList();
        if (calendars.Count == 0) return;

        var title = new TextBox { Header = Loc.Get("Cal_Name"), Text = has ? Str(t, "title") : "", MaxLength = 200 };
        Id(title, "TypeTitle");
        var about = new TextBox { Header = Loc.Get("Book_Description"), Text = has ? Str(t, "description") : "", MaxLength = 2000 };
        var durations = With(TypeDurations, has ? Int(t, "duration_min") : 30);
        var duration = Choice(Loc.Get("Book_Duration"), durations.Select(m => Loc.Format("Cal_Minutes", m)).ToList(), durations.IndexOf(has ? Int(t, "duration_min") : 30));
        var calendar = Choice(Loc.Get("Cal_Calendar"), calendars.Select(c => c.Name).ToList(),
            Math.Max(0, calendars.FindIndex(c => c.Id == (has ? Str(t, "calendar_id") : _data.DefaultCalendar?.Id))));
        var kind = Choice(Loc.Get("Book_Place"), Places.Select(p => Loc.Get("Book_Place_" + p)).ToList(), Math.Max(0, Array.IndexOf(Places, has ? Str(t, "location_kind") : "video")));
        var buffers = With(Buffers, has ? Int(t, "buffer_min") : 0);
        var buffer = Choice(Loc.Get("Book_Buffer"), buffers.Select(m => m == 0 ? Loc.Get("Book_NoBuffer") : Loc.Format("Cal_Minutes", m)).ToList(), buffers.IndexOf(has ? Int(t, "buffer_min") : 0));
        var address = new TextBox { Header = Loc.Get("Book_Address"), Text = has ? Str(t, "location") : "", MaxLength = 500 };
        void ShowAddress() => address.Visibility = Places[kind.SelectedIndex] is "video" or "place" ? Visibility.Visible : Visibility.Collapsed;
        kind.SelectionChanged += (_, _) => ShowAddress();
        ShowAddress();

        // hosts besides the owner
        var mode = Math.Max(0, Array.IndexOf(HostModes, has ? Str(t, "hosts_mode") : "solo"));
        var hosts = has ? List(t.GetProperty("hosts")).Select(h => new Person(Str(h, "user_id"), Str(h, "name"))).ToList() : [];
        var people = new StackPanel { Spacing = 4 };
        var chosen = new StackPanel { Spacing = 4 };
        var add = new AutoSuggestBox { PlaceholderText = Loc.Get("Cal_PeopleHint"), TextMemberPath = "DisplayName", DisplayMemberPath = "DisplayName" };
        void Hosts()
        {
            people.Visibility = mode == 0 ? Visibility.Collapsed : Visibility.Visible;
            chosen.Children.Clear();
            foreach (var p in hosts)
            {
                var remove = new Button { Content = Loc.Get("Cal_Role_remove") };
                remove.Click += (_, _) =>
                {
                    hosts.Remove(p);
                    Hosts();
                };
                chosen.Children.Add(Framed(Line(new TextBlock { Text = p.DisplayName }, remove)));
            }
        }
        var asked = 0;
        add.TextChanged += async (_, e) =>
        {
            if (e.Reason != AutoSuggestionBoxTextChangeReason.UserInput) return;
            var query = add.Text.Trim();
            var turn = ++asked;
            var found = new List<Person>();
            if (query.Length >= 2 && Session.Api is { } api)
                try { found = (await api.SearchPeopleAsync(query)).Where(p => p.Id != Session.UserId && hosts.All(h => h.Id != p.Id)).ToList(); }
                catch (ApiException) { }
            if (turn == asked) add.ItemsSource = found;
        };
        add.SuggestionChosen += (_, e) =>
        {
            if (e.SelectedItem is not Person p) return;
            hosts.Add(p);
            add.Text = "";
            Hosts();
        };
        people.Children.Add(chosen);
        people.Children.Add(add);
        var who = new StackPanel { Spacing = 4 };
        who.Children.Add(new TextBlock { Text = Loc.Get("Book_Hosts") });
        who.Children.Add(Tabs(HostModes.Select(h => Loc.Get("Book_Hosts_" + h)).ToList(), mode, n =>
        {
            mode = n;
            Hosts();
        }));
        who.Children.Add(people);
        Hosts();

        // the working hours of free time, or hours of its own
        var own = has && t.GetProperty("hours").ValueKind == JsonValueKind.Object;
        var hours = own ? Hours(t.GetProperty("hours")) : DefaultHours();
        var when = Choice(Loc.Get("Book_When"), [Loc.Get("Book_WorkHours"), Loc.Get("Book_OwnHours")], own ? 1 : 0);
        var notices = With(Notices, has ? Int(t, "notice_min") : 1440);
        var notice = Choice(Loc.Get("Book_Notice"), notices.Select(Ahead).ToList(), notices.IndexOf(has ? Int(t, "notice_min") : 1440));
        var week = new StackPanel { Spacing = 4 };
        void Week()
        {
            week.Visibility = when.SelectedIndex == 1 ? Visibility.Visible : Visibility.Collapsed;
            week.Children.Clear();
            foreach (var row in WeekRows(hours, () => Week())) week.Children.Add(row);
        }
        when.SelectionChanged += (_, _) => Week();
        Week();

        var approval = new CheckBox { Content = Loc.Get("Book_Approval"), IsChecked = has && t.GetProperty("approval").ValueKind == JsonValueKind.True };
        var on = new CheckBox { Content = Loc.Get("Book_On"), IsChecked = !has || t.GetProperty("enabled").ValueKind == JsonValueKind.True };
        var bar = new InfoBar { IsClosable = false };

        var content = new StackPanel { Spacing = 10, Width = 530 };
        foreach (var part in new FrameworkElement[] { title, about, Pair(duration, calendar), Pair(kind, buffer), address, who, Pair(when, notice), week, approval, on, bar })
            content.Children.Add(part);
        var dialog = Dialog(has ? Str(t, "title") : Loc.Get("Book_NewType"), new ScrollViewer { Content = content, MaxHeight = 520, Padding = new(0, 0, 14, 0) }, Loc.Get("Book_Save"));
        dialog.Resources["ContentDialogMaxWidth"] = 640.0;
        dialog.PrimaryButtonClick += async (_, e) =>
        {
            if (title.Text.Trim().Length == 0)
            {
                e.Cancel = true;
                title.Focus(FocusState.Programmatic);
                return;
            }
            var deferral = e.GetDeferral();
            var body = new Dictionary<string, object?>
            {
                ["title"] = title.Text.Trim(), ["description"] = about.Text.Trim(), ["duration_min"] = durations[duration.SelectedIndex],
                ["calendar_id"] = calendars[calendar.SelectedIndex].Id, ["location_kind"] = Places[kind.SelectedIndex],
                ["location"] = address.Visibility == Visibility.Visible && address.Text.Trim().Length > 0 ? address.Text.Trim() : null,
                ["buffer_min"] = buffers[buffer.SelectedIndex], ["notice_min"] = notices[notice.SelectedIndex],
                ["hosts_mode"] = HostModes[mode], ["hosts"] = mode == 0 ? [] : hosts.Select(p => p.Id).ToArray(),
                ["hours"] = when.SelectedIndex == 1 ? hours : null, ["approval"] = approval.IsChecked == true, ["enabled"] = on.IsChecked == true,
            };
            if (!has) body["timezone"] = Wall.DeviceZone;
            e.Cancel = !await Try(bar, a => has
                ? a.JsonAsync(HttpMethod.Patch, "booking/types/" + Str(t, "id"), body)
                : a.JsonAsync(HttpMethod.Post, "booking/types", body));
            deferral.Complete();
        };
        if (await dialog.ShowAsync() == ContentDialogResult.Primary) await DrawPlan();
    }

    // ---- working hours ----

    private static Dictionary<string, List<List<string>>> DefaultHours() =>
        Enumerable.Range(1, 5).ToDictionary(d => d.ToString(), _ => new List<List<string>> { new() { "09:00", "17:00" } });

    private static Dictionary<string, List<List<string>>> Hours(JsonElement e) =>
        e.EnumerateObject().ToDictionary(p => p.Name, p => p.Value.EnumerateArray().Select(r => r.EnumerateArray().Select(x => x.GetString()!).ToList()).ToList());

    private static double Minutes(string time) => int.Parse(time.AsSpan(0, 2)) * 60 + int.Parse(time.AsSpan(3, 2));

    /// Monday to Sunday as bars over 7:00–21:00; a press on a day changes its hours.
    private IEnumerable<FrameworkElement> WeekRows(Dictionary<string, List<List<string>>> hours, Action changed)
    {
        const double from = 7 * 60, to = 21 * 60;
        for (var i = 1; i <= 7; i++)
        {
            var key = i.ToString();
            var ranges = hours.GetValueOrDefault(key) ?? [];
            var name = Culture.DateTimeFormat.GetAbbreviatedDayName((DayOfWeek)(i % 7));
            name = char.ToUpper(name[0], Culture) + name[1..];
            var row = new Grid { ColumnSpacing = 10 };
            row.ColumnDefinitions.Add(new() { Width = new(26) });
            row.ColumnDefinitions.Add(new());
            row.ColumnDefinitions.Add(new() { Width = new(96) });
            row.Children.Add(new TextBlock { Text = name, VerticalAlignment = VerticalAlignment.Center });

            var track = new Grid { Height = 22, Background = Theme("SubtleFillColorSecondaryBrush"), CornerRadius = new(4) };
            foreach (var range in ranges)
            {
                var a = Math.Clamp(Minutes(range[0]), from, to);
                var b = Math.Clamp(Minutes(range[1]), from, to);
                if (b <= a) continue;
                var part = new Grid();
                part.ColumnDefinitions.Add(new() { Width = new(a - from, GridUnitType.Star) });
                part.ColumnDefinitions.Add(new() { Width = new(b - a, GridUnitType.Star) });
                part.ColumnDefinitions.Add(new() { Width = new(to - b, GridUnitType.Star) });
                var fill = new Border { BorderThickness = new(1), CornerRadius = new(4), BorderBrush = Theme("AccentFillColorDefaultBrush"), Background = Theme("SubtleFillColorTertiaryBrush") };
                Grid.SetColumn(fill, 1);
                part.Children.Add(fill);
                track.Children.Add(part);
            }
            Grid.SetColumn(track, 1);
            row.Children.Add(track);
            var text = ranges.Count == 0 ? Loc.Get("Free_Off") : string.Join(", ", ranges.Select(r => $"{Format.Time(r[0])}–{Format.Time(r[1])}"));
            var label = Secondary(text);
            label.VerticalAlignment = VerticalAlignment.Center;
            Grid.SetColumn(label, 2);
            row.Children.Add(label);

            var button = new Button
            {
                Content = row, HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Stretch,
                Padding = new(0, 3, 0, 3), BorderThickness = new(0), Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent),
            };
            AutomationProperties.SetName(button, $"{name} {text}");
            Id(button, "Day" + key);
            var times = Enumerable.Range(0, 48).Select(n => $"{n / 2:00}:{n % 2 * 30:00}").Append("24:00").ToList();
            var first = ranges.Count > 0 ? ranges[0] : ["09:00", "17:00"];
            var start = new ComboBox { Header = Loc.Get("Free_From"), ItemsSource = times.Union([first[0]]).Order().ToList(), SelectedItem = first[0] };
            var end = new ComboBox { Header = Loc.Get("Free_To"), ItemsSource = times.Union([first[1]]).Order().ToList(), SelectedItem = first[1] };
            var ok = new Button { Content = Loc.Get("Cal_Done"), Style = (Style)Application.Current.Resources["AccentButtonStyle"] };
            var off = new Button { Content = Loc.Get("Free_SetOff") };
            var fields = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
            fields.Children.Add(start);
            fields.Children.Add(end);
            var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
            buttons.Children.Add(ok);
            buttons.Children.Add(off);
            var panel = new StackPanel { Spacing = 10 };
            panel.Children.Add(fields);
            panel.Children.Add(buttons);
            var flyout = new Flyout { Content = panel };
            button.Flyout = flyout;
            ok.Click += (_, _) =>
            {
                var (a, b) = ((string)start.SelectedItem, (string)end.SelectedItem);
                if (string.CompareOrdinal(a, b) >= 0) return;
                hours[key] = [[a, b]];
                flyout.Hide();
                changed();
            };
            off.Click += (_, _) =>
            {
                hours.Remove(key);
                flyout.Hide();
                changed();
            };
            yield return button;
        }
    }

    // ---- free time ----

    private async Task DrawFreeTime(StackPanel into)
    {
        await Try(_planNotice, async api =>
        {
            var a = await api.AvailabilityAsync();
            a.Hours ??= DefaultHours();
            a.Timezone ??= Wall.DeviceZone;
            async void Save()
            {
                await Try(_planNotice, async x => await x.SaveAvailabilityAsync(a));
            }

            var text = new StackPanel();
            text.Children.Add(new TextBlock { Text = Loc.Get("Free_Count") });
            text.Children.Add(Secondary(Loc.Get("Free_CountHint")));
            var toggle = new ToggleSwitch { IsOn = a.Enabled, OnContent = null, OffContent = null, MinWidth = 0, IsEnabled = a.Allowed };
            AutomationProperties.SetName(toggle, Loc.Get("Free_Count"));
            toggle.Toggled += (_, _) =>
            {
                a.Enabled = toggle.IsOn;
                Save();
            };
            into.Children.Add(Framed(Line(text, toggle)));

            into.Children.Add(PlanSection(Loc.Get("Free_Busy")));
            var boxes = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 16 };
            foreach (var c in _data.Calendars.Where(c => c.Role == CalRole.Owner && c.Kind != "holidays"))
            {
                var box = new CheckBox { Content = c.Name, IsChecked = a.CalendarIds.Contains(c.Id), MinWidth = 0 };
                box.Click += (_, _) =>
                {
                    a.CalendarIds.Remove(c.Id);
                    if (box.IsChecked == true) a.CalendarIds.Add(c.Id);
                    Save();
                };
                boxes.Children.Add(box);
            }
            into.Children.Add(boxes);

            into.Children.Add(PlanSection(Loc.Get("Free_Who")));
            var who = new ComboBox { ItemsSource = Sharing_.Select(v => Loc.Get("Free_Visibility_" + v)).ToList(), SelectedIndex = Math.Max(0, Array.IndexOf(Sharing_, a.Visibility)) };
            AutomationProperties.SetName(who, Loc.Get("Free_Who"));
            who.SelectionChanged += (_, _) =>
            {
                a.Visibility = Sharing_[who.SelectedIndex];
                Save();
            };
            into.Children.Add(Framed(Line(IconText("\uE77B", Loc.Get("Free_People")), who)));

            into.Children.Add(PlanSection(Loc.Format("Free_Hours", a.Timezone)));
            var week = new StackPanel { Spacing = 4 };
            void Week()
            {
                week.Children.Clear();
                foreach (var row in WeekRows(a.Hours, () =>
                {
                    Week();
                    Save();
                })) week.Children.Add(row);
            }
            Week();
            into.Children.Add(week);
        });
    }
}
