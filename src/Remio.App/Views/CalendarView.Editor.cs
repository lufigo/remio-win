using System.Globalization;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Remio.Core.Calendar;
using Remio.Core.Net;
using Remio.Core.Sync;
using Remio_App.Services;

namespace Remio_App.Views;

/// The new and edit dialog of an event (design WinNovaUdalost) and "find a time" (WinNajitCas).
public sealed partial class CalendarView
{
    private static readonly int[] TimedAlarms = [0, -5, -10, -15, -30, -60, -120, -1440, -10080];
    private static readonly int[] AllDayAlarms = [540, -900, -2340, -9540];

    /// Someone invited: a user of the server, or an address.
    private sealed record Invitee(string? UserId, string? Email, string Name);

    /// What the dialog holds while it is open (it closes for "find a time" and comes back).
    private sealed class Draft
    {
        public string Title = "", Place = "", Notes = "", CalendarId = "";
        public DateTime Start, End; // the end of an all-day event is its last day
        public bool AllDay;
        public string Zone = "";
        public string? Rule;
        public int? Alarm;
        public List<Invitee> Invited = [];
    }

    partial void NewEvent(DateTime? at, FrameworkElement anchor)
    {
        if (_data.DefaultCalendar is not { } calendar) return;
        var day = _view is View.Day or View.Week ? _date : Today;
        var start = at ?? day.ToDateTime(new TimeOnly(Math.Min(22, DateTime.Now.Hour + 1), 0));
        var draft = new Draft { CalendarId = calendar.Id, Start = start, End = start.AddHours(1), Zone = Wall.DeviceZone, Alarm = DefaultAlarm(calendar, false) };
        // a place picked in the month is a whole day
        if (at is { TimeOfDay.Ticks: 0 } && _view == View.Month) (draft.AllDay, draft.End, draft.Alarm) = (true, start, DefaultAlarm(calendar, true));
        _ = ShowEditor(draft, null);
    }

    private static int? DefaultAlarm(CalendarInfo c, bool allDay)
    {
        var list = allDay ? c.DefaultAlarms.AllDay : c.DefaultAlarms.Timed;
        return list.Count > 0 ? list[0] : null;
    }

    private void Edit(Occurrence o)
    {
        var allDay = o.AllDay;
        var start = Wall.Parse(o.Start);
        var draft = new Draft
        {
            Title = o.Event.Title, Notes = o.Event.Notes, CalendarId = o.Calendar.Id, AllDay = allDay, Start = start,
            End = allDay ? Wall.Parse(o.End).AddDays(-1) : Wall.Parse(o.End),
            Place = o.Event.Location is { Length: > 0 } l ? l : o.Event.ConferenceUrl ?? "",
            Zone = o.StartTz ?? Wall.DeviceZone, Rule = o.Master.Rrule,
            Alarm = _data.AlarmsOf(o.Master.Id).FirstOrDefault(a => a.OffsetMin is not null)?.OffsetMin,
        };
        if (draft.End < draft.Start) draft.End = draft.Start;
        var id = o.Master.Id;
        foreach (var r in _data.Attendees.Where(r => !r.IsDeleted && r.Text("event_id") == id))
            draft.Invited.Add(new(r.Text("user_id"), null, "…"));
        foreach (var r in _data.Guests.Where(r => !r.IsDeleted && r.Text("event_id") == id))
            draft.Invited.Add(new(null, r.Text("email"), r.Text("name") is { Length: > 0 } n ? n : r.Text("email") ?? ""));
        _ = ShowEditor(draft, o);
    }

    private async Task ShowEditor(Draft d, Occurrence? o)
    {
        // names of the invited users, and whether addresses may be invited at all
        var mail = false;
        if (Session.Api is { } api)
        {
            try
            {
                if (o is not null && d.Invited.Any(i => i.UserId is not null))
                {
                    var names = (await api.AttendeesAsync(o.Master.CalendarId, o.Master.Id)).Attendees.ToDictionary(a => a.UserId, a => a.DisplayName ?? "…");
                    d.Invited = d.Invited.Select(i => i.UserId is { } u && names.TryGetValue(u, out var n) ? i with { Name = n } : i).ToList();
                }
                mail = (await api.InvitationsAsync()).Enabled;
            }
            catch (ApiException) { /* offline: people can be added later */ }
        }

        var before = Clone(d);
        while (true)
        {
            var (dialog, findTime) = BuildEditor(d, o, mail);
            var wantsTime = false;
            findTime.Click += (_, _) => { wantsTime = true; dialog.Hide(); };
            var result = await dialog.ShowAsync();
            if (wantsTime)
            {
                await ShowFindTime(d, o);
                continue;
            }
            if (result == ContentDialogResult.Primary && !await Save(d, before, o)) continue;
            return;
        }
    }

    private static Draft Clone(Draft d) => new()
    {
        Title = d.Title, Place = d.Place, Notes = d.Notes, CalendarId = d.CalendarId, Start = d.Start, End = d.End, AllDay = d.AllDay,
        Zone = d.Zone, Rule = d.Rule, Alarm = d.Alarm, Invited = [.. d.Invited],
    };

    private (ContentDialog, Button) BuildEditor(Draft d, Occurrence? o, bool mail)
    {
        var form = new StackPanel { Spacing = 10, Width = 500 };

        var title = new TextBox { Header = Loc.Get("Cal_Name"), Text = d.Title };
        title.TextChanged += (_, _) => d.Title = title.Text;
        Id(title, "EventTitle");
        form.Children.Add(title);

        // start and end: a day and a time of each; moving the start keeps the length
        var times = Enumerable.Range(0, 48).Select(i => Clock(new DateTimeOffset(DateTime.Today.AddMinutes(30 * i)))).Prepend(Loc.Get("Cal_AllDay")).ToList();
        CalendarDatePicker Day(string name)
        {
            var picker = new CalendarDatePicker { MinWidth = 0, HorizontalAlignment = HorizontalAlignment.Stretch, FirstDayOfWeek = Windows.Globalization.DayOfWeek.Monday };
            picker.DateFormat = Format.Czech ? "{dayofweek.abbreviated} {day.integer}. {month.integer}." : "{dayofweek.abbreviated} {month.integer}/{day.integer}";
            AutomationProperties.SetName(picker, name);
            return picker;
        }
        ComboBox Time(string name)
        {
            var box = new ComboBox { IsEditable = true, ItemsSource = times, Width = 110 };
            AutomationProperties.SetName(box, name);
            return box;
        }
        var startDay = Day(Loc.Get("Cal_Start"));
        var endDay = Day(Loc.Get("Cal_End"));
        var startTime = Time(Loc.Get("Cal_StartTime"));
        var endTime = Time(Loc.Get("Cal_EndTime"));
        Id(startTime, "EventStartTime");
        Id(endTime, "EventEndTime");
        var filling = false;
        // an editable box keeps a typed time only as text, one of the list as its selection
        void Pick(ComboBox box, DateTime at)
        {
            var text = d.AllDay ? times[0] : Clock(new DateTimeOffset(at));
            box.SelectedIndex = times.IndexOf(text);
            if (box.SelectedIndex < 0) box.Text = text;
        }
        void ShowTimes()
        {
            filling = true;
            startDay.Date = new DateTimeOffset(d.Start.Date);
            endDay.Date = new DateTimeOffset(d.End.Date);
            Pick(startTime, d.Start);
            Pick(endTime, d.End);
            filling = false;
        }
        var reminder = new ComboBox { Header = Loc.Get("Cal_Reminder"), HorizontalAlignment = HorizontalAlignment.Stretch };
        var offsets = new List<int?>();
        void ShowAlarms()
        {
            offsets = [null, .. (d.AllDay ? AllDayAlarms : TimedAlarms).Select(x => (int?)x)];
            if (d.Alarm is { } own && !offsets.Contains(own)) offsets.Add(own);
            reminder.ItemsSource = offsets.Select(x => x is { } m ? AlarmText(m, d.AllDay) : Loc.Get("Cal_NoReminder")).ToList();
            reminder.SelectedIndex = offsets.IndexOf(d.Alarm);
        }
        var zone = new ComboBox { Header = Loc.Get("Cal_Zone"), HorizontalAlignment = HorizontalAlignment.Stretch };
        var zones = Zones(d.Zone);
        zone.ItemsSource = zones;
        zone.SelectedItem = d.Zone;
        zone.IsEnabled = !d.AllDay;
        zone.SelectionChanged += (_, _) => d.Zone = zone.SelectedItem as string ?? d.Zone;

        void SetAllDay(bool allDay)
        {
            if (d.AllDay == allDay) return;
            d.AllDay = allDay;
            if (allDay) (d.Start, d.End) = (d.Start.Date, d.End.Date);
            else (d.Start, d.End) = (d.Start.Date.AddHours(9), d.End.Date.AddHours(10));
            zone.IsEnabled = !allDay;
            d.Alarm = _data.ById.TryGetValue(d.CalendarId, out var c) ? DefaultAlarm(c, allDay) : null;
            ShowAlarms();
        }
        void Start(DateTime value)
        {
            var length = d.End - d.Start;
            d.Start = value;
            d.End = value + length;
        }
        void Read(ComboBox box, string text, bool isStart)
        {
            if (filling) return;
            if (text == times[0]) SetAllDay(true);
            else if (TimeOnly.TryParse(text, Culture, out var t))
            {
                SetAllDay(false);
                if (isStart) Start(d.Start.Date + t.ToTimeSpan());
                else d.End = d.End.Date + t.ToTimeSpan();
            }
            ShowTimes();
        }
        startTime.SelectionChanged += (_, _) => { if (startTime.SelectedItem is string s) Read(startTime, s, true); };
        endTime.SelectionChanged += (_, _) => { if (endTime.SelectedItem is string s) Read(endTime, s, false); };
        startTime.TextSubmitted += (_, e) => Read(startTime, e.Text, true);
        endTime.TextSubmitted += (_, e) => Read(endTime, e.Text, false);
        startDay.DateChanged += (_, e) =>
        {
            if (filling || e.NewDate is not { } date) return;
            Start(date.Date + d.Start.TimeOfDay);
            ShowTimes();
        };
        endDay.DateChanged += (_, e) =>
        {
            if (filling || e.NewDate is not { } date) return;
            d.End = date.Date + d.End.TimeOfDay;
            ShowTimes();
        };
        ShowTimes();
        startTime.Loaded += (_, _) => ShowTimes();
        endTime.Loaded += (_, _) => ShowTimes();

        FrameworkElement Moment(string header, CalendarDatePicker day, ComboBox time)
        {
            var panel = new StackPanel { Spacing = 4 };
            panel.Children.Add(new TextBlock { Text = header });
            var line = new Grid { ColumnSpacing = 4 };
            line.ColumnDefinitions.Add(new());
            line.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
            line.Children.Add(day);
            Grid.SetColumn(time, 1);
            line.Children.Add(time);
            panel.Children.Add(line);
            return panel;
        }
        form.Children.Add(Pair(Moment(Loc.Get("Cal_Start"), startDay, startTime), Moment(Loc.Get("Cal_End"), endDay, endTime)));

        var calendars = _data.Writable.ToList();
        var calendar = new ComboBox { Header = Loc.Get("Cal_Calendar"), HorizontalAlignment = HorizontalAlignment.Stretch, ItemsSource = calendars.Select(c => c.Name).ToList() };
        calendar.SelectedIndex = calendars.FindIndex(c => c.Id == d.CalendarId);
        // an invited person changes the event where it is
        calendar.IsEnabled = o is null || _data.CanEdit(o.Master.CalendarId);
        Id(calendar, "EventCalendar");

        var presets = Enum.GetValues<EventRepeat>().Where(p => p != EventRepeat.Custom || RepeatRules.Preset(d.Rule) == EventRepeat.Custom).ToList();
        var repeat = new ComboBox { Header = Loc.Get("Cal_Repeat"), HorizontalAlignment = HorizontalAlignment.Stretch };
        repeat.ItemsSource = presets.Select(p => p == EventRepeat.Custom ? Describe(d) : Loc.Get("Cal_Repeat_" + p)).ToList();
        repeat.SelectedIndex = presets.IndexOf(RepeatRules.Preset(d.Rule));
        var original = d.Rule;
        repeat.SelectionChanged += (_, _) =>
        {
            var p = presets[Math.Max(0, repeat.SelectedIndex)];
            d.Rule = p == RepeatRules.Preset(original) ? original : RepeatRules.Rule(p, Wall.Format(d.Start, d.AllDay), original);
        };
        Id(repeat, "EventRepeat");
        form.Children.Add(Pair(calendar, repeat));

        var place = new TextBox { Header = Loc.Get("Cal_Place"), PlaceholderText = Loc.Get("Cal_PlaceHint"), Text = d.Place };
        place.TextChanged += (_, _) => d.Place = place.Text;
        Id(place, "EventPlace");
        form.Children.Add(place);

        var people = People(d, o, mail);
        form.Children.Add(people);
        calendar.SelectionChanged += (_, _) =>
        {
            if (calendar.SelectedIndex < 0) return;
            d.CalendarId = calendars[calendar.SelectedIndex].Id;
            people.Visibility = CanInvite(d, o) ? Visibility.Visible : Visibility.Collapsed;
        };
        people.Visibility = CanInvite(d, o) ? Visibility.Visible : Visibility.Collapsed;

        ShowAlarms();
        reminder.SelectionChanged += (_, _) => { if (reminder.SelectedIndex >= 0) d.Alarm = offsets[reminder.SelectedIndex]; };
        Id(reminder, "EventReminder");
        form.Children.Add(Pair(reminder, zone));

        var notes = new TextBox { Header = Loc.Get("Cal_Notes"), Text = d.Notes, AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, MaxHeight = 100 };
        notes.TextChanged += (_, _) => d.Notes = notes.Text.Replace("\r\n", "\n").Replace('\r', '\n');
        Id(notes, "EventNotes");
        form.Children.Add(notes);

        var find = new Button { Content = Loc.Get("Cal_FindTime") };
        Id(find, "FindTime");
        form.Children.Add(find);

        var dialog = Dialog(Loc.Get(o is null ? "Cal_New" : "Cal_EditTitle"), new ScrollViewer { Content = form, Padding = new(0, 0, 12, 0) },
            Loc.Get(o is null ? "Cal_Add" : "Cal_Save"));
        dialog.Resources["ContentDialogMaxWidth"] = 600.0;
        dialog.Opened += (_, _) => title.Focus(FocusState.Programmatic);
        return (dialog, find);
    }

    private static Grid Pair(FrameworkElement left, FrameworkElement right)
    {
        var grid = new Grid { ColumnSpacing = 10 };
        grid.ColumnDefinitions.Add(new());
        grid.ColumnDefinitions.Add(new());
        grid.Children.Add(left);
        Grid.SetColumn(right, 1);
        grid.Children.Add(right);
        return grid;
    }

    private static List<string> Zones(string own) =>
        TimeZoneInfo.GetSystemTimeZones()
            .Select(z => z.HasIanaId ? z.Id : Wall.Iana(z.Id))
            .OfType<string>().Append(own).Append(Wall.DeviceZone).Distinct().Order(StringComparer.Ordinal).ToList();

    private static string Describe(Draft d)
    {
        if (d.Rule is null) return Loc.Get("Cal_Repeat_Custom");
        try
        {
            return CalCore.Describe(d.Rule, Wall.Format(d.Start, d.AllDay), d.AllDay ? null : d.Zone, Format.Czech ? "cs" : "en");
        }
        catch (CalCoreException) { return Loc.Get("Cal_Repeat_Custom"); }
    }

    /// People are invited by the organizer, into a calendar kept here (D-091).
    private bool CanInvite(Draft d, Occurrence? o) =>
        _data.ById.TryGetValue(d.CalendarId, out var c) && c.Kind == "local" && (o is null || _data.CanEdit(o.Master.CalendarId));

    private StackPanel People(Draft d, Occurrence? o, bool mail)
    {
        var panel = new StackPanel { Spacing = 4 };
        var chips = new StackPanel { Spacing = 2 };
        var box = new AutoSuggestBox { Header = Loc.Get("Cal_People"), PlaceholderText = Loc.Get("Cal_PeopleHint"), TextMemberPath = "Name", DisplayMemberPath = "Name" };
        Id(box, "EventPeople");

        void Draw()
        {
            chips.Children.Clear();
            foreach (var person in d.Invited)
            {
                var row = new Grid { ColumnSpacing = 8 };
                row.ColumnDefinitions.Add(new());
                row.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
                row.Children.Add(new TextBlock { Text = person.Name, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis });
                var remove = Icon("\uE711", Loc.Format("Cal_Remove", person.Name), "RemovePerson", () => { d.Invited.Remove(person); Draw(); });
                Grid.SetColumn(remove, 1);
                row.Children.Add(remove);
                chips.Children.Add(row);
            }
        }
        void Add(Invitee person)
        {
            if (!d.Invited.Any(i => i.UserId == person.UserId && i.Email == person.Email)) d.Invited.Add(person);
            box.Text = "";
            box.ItemsSource = null;
            Draw();
        }
        var asked = 0;
        box.TextChanged += async (_, e) =>
        {
            if (e.Reason != AutoSuggestionBoxTextChangeReason.UserInput) return;
            var query = box.Text.Trim();
            var turn = ++asked;
            var found = new List<Invitee>();
            if (query.Length >= 2 && Session.Api is { } api)
                try { found = (await api.SearchPeopleAsync(query)).Where(p => p.Id != Session.UserId).Select(p => new Invitee(p.Id, null, p.DisplayName ?? p.Id)).ToList(); }
                catch (ApiException) { }
            if (mail && LooksLikeEmail(query)) found.Add(new(null, query.ToLowerInvariant(), query.ToLowerInvariant()));
            if (turn == asked) box.ItemsSource = found;
        };
        box.QuerySubmitted += (_, e) =>
        {
            var text = e.QueryText.Trim();
            if (e.ChosenSuggestion is Invitee chosen) Add(chosen);
            else if (mail && LooksLikeEmail(text)) Add(new(null, text.ToLowerInvariant(), text.ToLowerInvariant()));
        };
        panel.Children.Add(box);
        panel.Children.Add(chips);
        Draw();
        return panel;
    }

    private static bool LooksLikeEmail(string s) => System.Text.RegularExpressions.Regex.IsMatch(s, @"^[^\s@]+@[^\s@]+\.[^\s@]+$");

    // ---- saving ----

    private static (string Start, string End) WireTimes(Draft d) => d.AllDay
        ? (Wall.Date(d.Start), Wall.Date(d.End.AddDays(1)))
        : (Wall.Format(d.Start, false), Wall.Format(d.End, false));

    /// False keeps the dialog open: the times do not make sense, or the person backed out of the series question.
    private async Task<bool> Save(Draft d, Draft before, Occurrence? o)
    {
        if (d.End < d.Start)
        {
            await Dialog(Loc.Get("Cal_BadTimes"), Loc.Get("Cal_EndBeforeStart"), null).ShowAsync();
            return false;
        }
        var (start, end) = WireTimes(d);
        var zone = d.AllDay ? null : d.Zone;
        var isUrl = SafeWeb(d.Place.Trim()) is not null;
        var edits = new List<Edit>();
        string master;

        if (o is null)
        {
            master = Uuid7.New();
            var fields = SeriesEdits.NewEvent(d.Title.Trim(), start, end, d.Zone);
            fields["notes"] = d.Notes;
            if (d.Place.Trim().Length > 0) fields[isUrl ? "conference_url" : "location"] = d.Place.Trim();
            if (d.Rule is not null) fields["rrule"] = d.Rule;
            edits.Add(new(Entities.Event, master, d.CalendarId, fields));
        }
        else
        {
            master = o.Master.Id;
            var patch = new Dictionary<string, object?>();
            if (d.Title != before.Title) patch["title"] = d.Title.Trim();
            if (d.Notes != before.Notes) patch["notes"] = d.Notes;
            if (d.Place != before.Place)
            {
                var text = d.Place.Trim();
                // the field shows the place, or the call when there is no place
                if (isUrl) (patch["conference_url"], patch["location"]) = (text, null);
                else if (o.Event.Location is { Length: > 0 } || o.Event.ConferenceUrl is null) patch["location"] = text.Length > 0 ? text : null;
                else (patch["location"], patch["conference_url"]) = (text.Length > 0 ? text : null, null);
            }
            var timesChanged = d.Start != before.Start || d.End != before.End || d.AllDay != before.AllDay || d.Zone != before.Zone;
            if (timesChanged)
            {
                (patch["start"], patch["end"]) = (start, end);
                (patch["start_tz"], patch["end_tz"]) = (zone, zone);
                if (d.AllDay != before.AllDay) patch["transparency"] = d.AllDay ? "free" : "busy";
            }
            var ruleChanged = d.Rule != before.Rule;
            if (ruleChanged) patch["rrule"] = d.Rule;

            if (patch.Count > 0)
            {
                var scope = SeriesScope.All;
                if (o.Recurring)
                {
                    if (await AskScope(Loc.Get("Cal_SaveTitle"), Loc.Get("Cal_Save"), onlyThisAllowed: !ruleChanged) is not { } picked) return false;
                    scope = picked;
                }
                edits.AddRange(SeriesEdits.Change(_data, o, scope, patch));
                // a split puts the rest of the series under a new event
                if (edits.FirstOrDefault(e => e.Fields?.GetValueOrDefault("split_from") as string == o.Master.Id) is { } split) master = split.Id;
            }
        }

        if (o is null || d.Alarm != before.Alarm) AlarmEdits(edits, master, o is null ? d.CalendarId : o.Master.CalendarId, d.Alarm, o is null);
        if (CanInvite(d, o)) PeopleEdits(edits, master, o is null ? d.CalendarId : o.Master.CalendarId, before.Invited, d.Invited, o is null);
        Commit(edits);

        // another calendar: the whole series moves there, once the changes are written
        if (o is not null && d.CalendarId != before.CalendarId && o.Invite is null)
        {
            var fresh = new CalendarData(Session.Database.Records(), Session.UserId ?? "");
            if (SeriesEdits.Move(fresh, master, d.CalendarId) is { } moved) Commit(moved.Edits);
        }
        return true;
    }

    private void AlarmEdits(List<Edit> edits, string eventId, string calendarId, int? offset, bool isNew)
    {
        var old = isNew ? null : _data.AlarmsOf(eventId).FirstOrDefault(a => a.OffsetMin is not null);
        if (old is not null)
        {
            if (offset is null) edits.Add(new(Entities.EventAlarm, old.Id, old.CalendarId, Delete: true));
            else edits.Add(new(Entities.EventAlarm, old.Id, old.CalendarId, new Dictionary<string, object?> { ["offset_min"] = offset }));
        }
        else if (offset is not null)
            edits.Add(new(Entities.EventAlarm, Uuid7.New(), calendarId,
                new Dictionary<string, object?> { ["event_id"] = eventId, ["offset_min"] = offset, ["urgent"] = false }));
    }

    /// A removed person's row goes to the trash; inviting them again brings the same row back.
    private void PeopleEdits(List<Edit> edits, string eventId, string calendarId, List<Invitee> before, List<Invitee> after, bool isNew)
    {
        Rec? Row(Invitee p) => isNew ? null : (p.UserId is not null ? _data.Attendees : _data.Guests)
            .FirstOrDefault(r => r.Text("event_id") == eventId && (p.UserId is not null ? r.Text("user_id") == p.UserId : r.Text("email") == p.Email));
        string Entity(Invitee p) => p.UserId is not null ? Entities.EventAttendee : Entities.EventGuest;
        bool Same(Invitee a, Invitee b) => a.UserId == b.UserId && a.Email == b.Email;

        foreach (var p in before.Where(p => !isNew && !after.Any(a => Same(a, p))))
            if (Row(p) is { } row) edits.Add(new(Entity(p), row.Id, calendarId, Delete: true));
        foreach (var p in after.Where(p => isNew || !before.Any(b => Same(b, p))))
        {
            if (Row(p) is { } row) { edits.Add(new(Entity(p), row.Id, calendarId, Restore: true)); continue; }
            var fields = new Dictionary<string, object?> { ["event_id"] = eventId };
            if (p.UserId is not null) fields["user_id"] = p.UserId;
            else fields["email"] = p.Email;
            edits.Add(new(Entity(p), Uuid7.New(), calendarId, fields));
        }
    }

    // ---- find a time ----

    private static readonly int[] Durations = [15, 30, 45, 60, 90, 120, 180, 240];

    private async Task ShowFindTime(Draft d, Occurrence? o)
    {
        var guests = d.Invited.Where(i => i.UserId is not null).ToList();
        var ids = guests.Select(g => g.UserId!).Prepend(Session.UserId ?? "").ToList();
        var zone = d.AllDay ? Wall.DeviceZone : d.Zone;
        var start = d.AllDay ? d.Start.Date.AddHours(9) : d.Start;
        var minutes = d.AllDay ? 60 : (int)Math.Max(15, (d.End - d.Start).TotalMinutes);
        var from = DateOnly.FromDateTime(start);

        FreeBusy? busy = null;
        Availability? mine = null;
        if (Session.Api is { } api)
            try
            {
                var begin = new DateTimeOffset(from.ToDateTime(TimeOnly.MinValue));
                busy = await api.FreeBusyAsync(ids, begin, begin.AddDays(8), o?.Master.Id);
                mine = await api.AvailabilityAsync();
            }
            catch (ApiException) { }
        if (busy is null)
        {
            await Dialog(Loc.Get("Cal_FindTime"), Loc.Get("Cal_NeedsServer"), null).ShowAsync();
            return;
        }

        var known = busy.Users.Where(u => u.Known)
            .Select(u => (IReadOnlyList<(DateTimeOffset, DateTimeOffset)>)u.Busy.Select(b => (b.Start, b.End)).ToList()).ToList();
        var picked = Wall.Instant(Wall.Format(start, false), zone);
        var length = minutes;
        var workOnly = true;
        var content = new StackPanel { Spacing = 8, Width = 720 };

        // five days of each person as bars over the hours 8–20
        var week = from;
        var days = Enumerable.Range(0, 7).Select(i => week.AddDays(i)).Where(x => x.DayOfWeek is not (System.DayOfWeek.Saturday or System.DayOfWeek.Sunday)).Take(5).ToList();
        var bars = new Grid { ColumnSpacing = 4, RowSpacing = 8 };
        var suggestions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        var startBox = new TextBox { Header = Loc.Get("Cal_Start"), IsReadOnly = true };
        void DrawBars()
        {
            bars.Children.Clear();
            bars.RowDefinitions.Clear();
            bars.ColumnDefinitions.Clear();
            bars.ColumnDefinitions.Add(new() { Width = new(120) });
            foreach (var _ in days) bars.ColumnDefinitions.Add(new());
            for (var i = 0; i <= ids.Count; i++) bars.RowDefinitions.Add(new() { Height = GridLength.Auto });
            void Put(FrameworkElement e, int row, int column, int span = 1)
            {
                Grid.SetRow(e, row);
                Grid.SetColumn(e, column);
                Grid.SetColumnSpan(e, span);
                bars.Children.Add(e);
            }
            for (var i = 0; i < days.Count; i++)
            {
                var head = Secondary(days[i].ToString(Format.Czech ? "ddd d. M." : "ddd M/d", Culture));
                head.HorizontalAlignment = HorizontalAlignment.Center;
                Put(head, 0, i + 1);
            }
            for (var row = 0; row < ids.Count; row++)
            {
                var user = busy.Users.FirstOrDefault(u => u.UserId == ids[row]);
                Put(new TextBlock { Text = row == 0 ? Loc.Get("Cal_You") : guests[row - 1].Name, TextTrimming = TextTrimming.CharacterEllipsis }, row + 1, 0);
                if (user is not { Known: true })
                {
                    Put(Secondary(Loc.Get("Cal_NotShared")), row + 1, 1, days.Count);
                    continue;
                }
                for (var i = 0; i < days.Count; i++)
                {
                    const double width = 108;
                    var track = new Canvas { Height = 24, Width = width };
                    track.Children.Add(new Microsoft.UI.Xaml.Shapes.Rectangle { Width = width, Height = 24, RadiusX = 4, RadiusY = 4, Fill = Theme("SubtleFillColorSecondaryBrush") });
                    var open = Wall.Instant(Wall.Format(days[i].ToDateTime(new TimeOnly(8, 0)), false), zone);
                    void Block(DateTimeOffset a, DateTimeOffset b, bool chosen)
                    {
                        var x = Math.Clamp((a - open).TotalHours / 12, 0, 1) * width;
                        var y = Math.Clamp((b - open).TotalHours / 12, 0, 1) * width;
                        if (y - x <= 0) return;
                        var block = new Microsoft.UI.Xaml.Shapes.Rectangle { Width = y - x, Height = 24, RadiusX = 3, RadiusY = 3 };
                        if (chosen) (block.Stroke, block.StrokeThickness) = (Theme("AccentFillColorDefaultBrush"), 2);
                        else block.Fill = Theme("ControlStrongFillColorDefaultBrush");
                        Canvas.SetLeft(block, x);
                        track.Children.Add(block);
                    }
                    foreach (var b in user.Busy) Block(b.Start, b.End, false);
                    Block(picked, picked.AddMinutes(length), true);
                    Put(track, row + 1, i + 1);
                }
            }
        }
        void DrawChoices()
        {
            suggestions.Children.Clear();
            var found = FindTime.Suggestions(known, from, zone, length, mine?.Hours, workOnly, DateTimeOffset.Now);
            foreach (var at in found)
            {
                var a = TimeZoneInfo.ConvertTime(at, Wall.Zone(zone));
                var button = new Button { Content = $"{a.ToString("ddd", Culture)} {a.ToString("t", Culture)}–{a.AddMinutes(length).ToString("t", Culture)}" };
                if (at == picked) button.Style = (Style)Application.Current.Resources["AccentButtonStyle"];
                button.Click += (_, _) => { picked = at; Redraw(); };
                suggestions.Children.Add(button);
            }
            if (found.Count == 0) suggestions.Children.Add(Secondary(Loc.Get("Cal_NoTime")));
        }
        void Redraw()
        {
            var a = TimeZoneInfo.ConvertTime(picked, Wall.Zone(zone));
            startBox.Text = a.ToString(Format.Czech ? "ddd d. M. · H:mm" : "ddd M/d · t", Culture);
            DrawBars();
            DrawChoices();
        }

        var durations = Durations.Append(length).Distinct().Order().ToList();
        var duration = new ComboBox
        {
            Header = Loc.Get("Cal_Duration"), HorizontalAlignment = HorizontalAlignment.Stretch,
            ItemsSource = durations.Select(m => Loc.Format(m < 60 ? "Cal_Minutes" : "Cal_Hours", m < 60 ? m : (m / 60.0).ToString("0.##", Culture))).ToList(),
            SelectedIndex = durations.IndexOf(length),
        };
        duration.SelectionChanged += (_, _) => { length = durations[duration.SelectedIndex]; Redraw(); };
        var work = new CheckBox { Content = Loc.Get("Cal_WorkOnly"), IsChecked = true };
        work.Click += (_, _) => { workOnly = work.IsChecked == true; Redraw(); };

        content.Children.Add(bars);
        content.Children.Add(Pair(startBox, duration));
        content.Children.Add(work);
        content.Children.Add(Secondary(Loc.Get("Cal_AllFree")));
        content.Children.Add(suggestions);
        Redraw();

        var dialog = Dialog(Loc.Get("Cal_FindTime"), content, Loc.Get("Cal_Use"));
        dialog.Resources["ContentDialogMaxWidth"] = 820.0;
        if (await dialog.ShowAsync() != ContentDialogResult.Primary) return;
        d.AllDay = false;
        d.Zone = zone;
        d.Start = TimeZoneInfo.ConvertTime(picked, Wall.Zone(zone)).DateTime;
        d.End = d.Start.AddMinutes(length);
    }
}
