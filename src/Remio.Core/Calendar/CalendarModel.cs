using System.Text.Json;
using Remio.Core.Sync;

namespace Remio.Core.Calendar;

// The calendar module (D-089 to D-103): records to view models and the occurrences the core expands. The same rules as
// `web/src/lib/calendar.ts`, `Calendar.kt` on Android and `CalendarModel.swift`, so the clients agree.

public enum CalRole { Owner, Write, Read, Busy }

public enum CalResponse { NeedsAction, Accepted, Tentative, Declined }

public sealed record CalAlarms(IReadOnlyList<int> Timed, IReadOnlyList<int> AllDay)
{
    public static readonly CalAlarms Defaults = new([-15], [-900]);
}

public sealed record CalendarInfo(
    string Id, string Name, string Color, string? Icon, string Position, string Kind, CalRole Role, bool Hidden, bool NotifyChanges,
    CalAlarms DefaultAlarms, string? MemberId, bool Shared, string? SyncedAt = null, string? SyncError = null, string? HolidayRegion = null)
{
    public static readonly string[] Colors = ["#0071e3", "#1b8a3d", "#c46f00", "#8e3fc8", "#0e7c86", "#c0204a", "#5e5ce6", "#6b7785"];

    /// Events of these come only from outside (D-093, D-104), whatever the role.
    public bool ReadOnly => Kind is "subscription" or "holidays";
}

public sealed record EventInfo(
    string Id, string CalendarId, string Uid, string? SeriesId, string? RecurrenceId, string Title, string? Location, string Notes,
    string? Url, string? ConferenceUrl, string Start, string? StartTz, string End, string? EndTz, string? Rrule,
    IReadOnlyList<string> Rdates, IReadOnlyList<string> Exdates, string Status, string Transparency, string? Color, bool Private,
    int? TravelMin, bool Busy, bool AttendeesEdit);

/// My invitation to someone's event (D-091); the row lives in the organizer's calendar.
public sealed record Invite(string Id, string EventId, string CalendarId, CalResponse Response, string? DisplayCalendarId);

/// Where an invited event shows: the chosen calendar (colour, hiding) and the invitation itself.
public sealed record InvitedAt(CalendarInfo Calendar, Invite Invite);

/// One occurrence on screen. Times are kept as on the wire and as instants.
public sealed record Occurrence(
    string Key, EventInfo Event, EventInfo Master, string? RecurrenceId, bool Recurring, string Start, string? StartTz, string End,
    string? EndTz, DateTimeOffset StartAt, DateTimeOffset EndAt, CalendarInfo Calendar, Invite? Invite)
{
    public bool AllDay => Wall.IsAllDay(Start);

    /// The local dates it covers: all-day up to the exclusive end, timed every day it touches.
    public (DateOnly First, DateOnly Last) Days()
    {
        if (AllDay)
        {
            var first = Wall.Day(Start);
            var last = Wall.Day(End).AddDays(-1);
            return (first, last < first ? first : last);
        }
        var end = EndAt > StartAt ? EndAt.AddTicks(-1) : StartAt;
        return (DateOnly.FromDateTime(StartAt.ToLocalTime().DateTime), DateOnly.FromDateTime(end.ToLocalTime().DateTime));
    }
}

public sealed record EventAlarm(string Id, string CalendarId, string EventId, int? OffsetMin, string? At, bool Urgent);

public sealed record Placed<T>(T Item, int Column, int Columns);

/// What the calendar screens read; built anew after every change of the records.
public sealed class CalendarData
{
    public static readonly CalendarData Empty = new([], "");

    public string UserId { get; }
    public IReadOnlyList<CalendarInfo> Calendars { get; }
    /// Events of live calendars and of events I am invited to, trashed ones too: an override needs its master's state.
    public IReadOnlyList<Rec> Events { get; }
    public IReadOnlyList<EventAlarm> Alarms { get; }
    public IReadOnlyList<Rec> Links { get; }
    public IReadOnlyList<Rec> Attendees { get; }
    public IReadOnlyList<Rec> Guests { get; }
    public IReadOnlyDictionary<string, CalendarInfo> ById { get; }
    /// My invitations by event id.
    public IReadOnlyDictionary<string, Invite> Invites { get; }
    private readonly Dictionary<string, InvitedAt> _invited = [], _invitedAll = [];
    private readonly Dictionary<string, (string Sig, IReadOnlyList<Expanded> Got)> _cache;

    /// The cache of expanded series is taken over from the data built before.
    public CalendarData(IReadOnlyList<Rec> records, string userId, CalendarData? previous = null)
    {
        UserId = userId;
        _cache = previous?._cache ?? [];

        var mine = new Dictionary<string, Rec>();
        var members = new Dictionary<string, int>();
        foreach (var m in records.Where(r => r.Entity == Entities.CalendarMember && !r.IsDeleted))
        {
            var cal = m.ListId ?? "";
            members[cal] = members.GetValueOrDefault(cal) + 1;
            if (m.Text("user_id") == userId) mine[cal] = m;
        }

        string Position(CalendarInfo c) => mine.GetValueOrDefault(c.Id)?.Text("position") ?? c.Position;
        Calendars = records.Where(r => r.Entity == Entities.Calendar && !r.IsDeleted)
            .Select(r => ToCalendar(r, mine.GetValueOrDefault(r.Id), members.GetValueOrDefault(r.Id, 1)))
            .OrderBy(c => c.Role == CalRole.Owner ? 0 : 1)
            .ThenBy(Position, StringComparer.Ordinal).ThenBy(c => c.Id, StringComparer.Ordinal).ToList();
        ById = Calendars.ToDictionary(c => c.Id);

        Attendees = records.Where(r => r.Entity == Entities.EventAttendee).ToList();
        var invites = new Dictionary<string, Invite>();
        foreach (var r in Attendees.Where(r => !r.IsDeleted && userId.Length > 0 && r.Text("user_id") == userId))
            if (r.Text("event_id") is { } ev)
                invites[ev] = new(r.Id, ev, r.ListId ?? "", ResponseOf(r.Text("response")), r.Text("display_calendar_id"));
        Invites = invites;

        bool Kept(Rec r, string? eventId) => ById.ContainsKey(r.ListId ?? "") || (eventId is not null && invites.ContainsKey(eventId));
        Events = records.Where(r => r.Entity == Entities.Event && (Kept(r, r.Id) || Kept(r, r.Text("series_id")))).ToList();
        Alarms = records.Where(r => r.Entity == Entities.EventAlarm && !r.IsDeleted && Kept(r, r.Text("event_id")))
            .Select(r => new EventAlarm(r.Id, r.ListId ?? "", r.Text("event_id") ?? "", r.Number("offset_min"), r.Text("at"), r.Flag("urgent"))).ToList();
        Links = records.Where(r => r.Entity == Entities.Link && !r.IsDeleted).ToList();
        Guests = records.Where(r => r.Entity == Entities.EventGuest && Kept(r, r.Text("event_id"))).ToList();

        var fallback = DefaultCalendar ?? Calendars.FirstOrDefault();
        foreach (var invite in Invites.Values)
        {
            var cal = invite.DisplayCalendarId is { } d && ById.TryGetValue(d, out var chosen) ? chosen : fallback;
            if (cal is null) continue;
            _invitedAll[invite.EventId] = new(cal, invite);
            if (invite.Response != CalResponse.Declined) _invited[invite.EventId] = new(cal, invite);
        }
    }

    /// Where a new event goes: the first visible calendar the user may write to.
    public CalendarInfo? DefaultCalendar => Calendars.FirstOrDefault(c => !c.Hidden && CanEdit(c.Id)) ?? Calendars.FirstOrDefault(c => CanEdit(c.Id));

    public bool CanEdit(string calendarId) =>
        ById.TryGetValue(calendarId, out var c) && !c.ReadOnly && c.Role is CalRole.Owner or CalRole.Write;

    /// A member goes by the calendar, an invited person only when the organizer lets attendees edit (D-091).
    public bool CanEdit(Occurrence o) =>
        !o.Event.Busy && (ById.ContainsKey(o.Master.CalendarId) ? CanEdit(o.Master.CalendarId) : o.Invite is not null && o.Master.AttendeesEdit);

    public IReadOnlyList<CalendarInfo> Writable => Calendars.Where(c => CanEdit(c.Id)).ToList();

    public IReadOnlyList<EventAlarm> AlarmsOf(string eventId) => Alarms.Where(a => a.EventId == eventId).OrderBy(a => a.OffsetMin ?? 0).ToList();

    public Rec? EventRecord(string id) => Events.FirstOrDefault(r => r.Id == id);

    public EventInfo? Event(string id) => EventRecord(id) is { IsDeleted: false } r ? ToEvent(r) : null;

    /// Invitations still waiting for an answer, soonest first.
    public IReadOnlyList<(Invite Invite, EventInfo Event)> PendingInvites =>
        Invites.Values.Where(i => i.Response == CalResponse.NeedsAction)
            .Select(i => (Invite: i, Event: Event(i.EventId)))
            .Where(p => p.Event is not null)
            .Select(p => (p.Invite, p.Event!))
            .OrderBy(p => p.Item2.Start, StringComparer.Ordinal).ToList();

    /// Every occurrence of visible calendars and of accepted or open invitations that touches the range.
    public IReadOnlyList<Occurrence> Occurrences(DateTimeOffset from, DateTimeOffset to, string? zone = null) =>
        Occurrences(Events, from, to, zone ?? Wall.DeviceZone, _invited, true);

    /// The occurrence a selection points at, in hidden calendars and declined invitations too.
    public Occurrence? Find(string id, string? recurrenceId, string? zone = null)
    {
        var master = EventRecord(id);
        if (master is null || master.IsDeleted) return null;
        var over = recurrenceId is null ? null : Events.FirstOrDefault(r => !r.IsDeleted && r.Text("series_id") == id
            && r.Text("recurrence_id") is { } x && Wall.Diff(x, recurrenceId) == 0);
        if ((over?.Text("start") ?? recurrenceId ?? master.Text("start")) is not { } at) return null;
        var around = Wall.Instant(at, null);
        var length = TimeSpan.FromMinutes(Math.Max(0, Wall.Diff(master.Text("start") ?? at, master.Text("end") ?? at)));
        var records = over is null ? new[] { master } : [master, over];
        return Occurrences(records, around.AddDays(-3), around.AddDays(3) + length, zone ?? Wall.DeviceZone, _invitedAll, false)
            .FirstOrDefault(o => recurrenceId is null || (o.RecurrenceId is { } r && Wall.Diff(r, recurrenceId) == 0));
    }

    private IReadOnlyList<Occurrence> Occurrences(IReadOnlyList<Rec> events, DateTimeOffset from, DateTimeOffset to, string zone,
        Dictionary<string, InvitedAt> invited, bool skipHidden)
    {
        InvitedAt? Invitation(Rec r) => invited.GetValueOrDefault(r.Text("series_id") ?? r.Id);
        var live = events.Where(r => !r.IsDeleted && (ById.ContainsKey(r.ListId ?? "") || Invitation(r) is not null)).ToList();
        var known = events.Select(r => r.Id).ToHashSet();
        var overrides = live.Where(r => r.Text("series_id") is not null).ToLookup(r => r.Text("series_id")!);
        var result = new List<Occurrence>();
        foreach (var r in live)
        {
            var series = r.Text("series_id");
            if (series is not null && known.Contains(series)) continue; // expanded with its master, or in the trash with it
            var at = Invitation(r);
            var cal = ById.GetValueOrDefault(r.ListId ?? "") ?? at?.Calendar;
            if (cal is null || (skipHidden && cal.Hidden)) continue;
            var changed = series is not null ? [] : overrides[r.Id].ToList();
            var master = ToEvent(r);
            var recurring = series is null && (master.Rrule is not null || master.Rdates.Count > 0);
            foreach (var o in Expand(r, master, changed, from, to, zone, series is null))
            {
                var over = o.OverrideId is null ? null : changed.FirstOrDefault(x => x.Id == o.OverrideId);
                var ev = over is null ? master : ToEvent(over, r);
                if (ev.Status == "cancelled") continue;
                result.Add(new($"{r.Id}/{o.RecurrenceId}", ev, master, recurring ? o.RecurrenceId : null, recurring,
                    o.Start, o.StartTz, o.End, o.EndTz, o.StartUtc, o.EndUtc, cal, at?.Invite));
            }
        }
        return result.OrderBy(o => o.StartAt).ThenByDescending(o => o.EndAt).ThenBy(o => o.Key, StringComparer.Ordinal).ToList();
    }

    private IReadOnlyList<Expanded> Expand(Rec r, EventInfo m, List<Rec> changed, DateTimeOffset from, DateTimeOffset to, string zone, bool series)
    {
        var key = $"{r.Id}@{from.ToUnixTimeSeconds()}@{to.ToUnixTimeSeconds()}@{zone}";
        var sig = string.Join('|', changed.Prepend(r).Select(x =>
            $"{x.Id}:{string.Join(',', x.Fields.OrderBy(f => f.Key, StringComparer.Ordinal).Select(f => f.Value.Hlc))}:{x.Deleted}:{x.Restored}"));
        lock (_cache)
            if (_cache.TryGetValue(key, out var hit) && hit.Sig == sig) return hit.Got;

        var input = new SeriesIn(m.Start, m.End, m.StartTz, m.EndTz, series ? m.Rrule : null, series ? m.Rdates : [], series ? m.Exdates : []);
        // a field the override never set is the master's; one set to null means floating
        var overrides = changed.Select(o => new OverrideIn(o.Id, o.Text("recurrence_id") ?? "", o.Text("start") ?? m.Start, o.Text("end") ?? m.End,
            o.Fields.ContainsKey("start_tz") ? o.Text("start_tz") : m.StartTz,
            o.Fields.ContainsKey("end_tz") ? o.Text("end_tz") : m.EndTz)).ToList();
        IReadOnlyList<Expanded> got;
        // a record the core cannot read stays out of the view instead of breaking it
        try { got = CalCore.Expand(input, from, to, zone, overrides, 2000); }
        catch (CalCoreException) { got = []; }
        lock (_cache)
        {
            if (_cache.Count > 5000) _cache.Clear();
            _cache[key] = (sig, got);
        }
        return got;
    }

    private static readonly HashSet<string> SeriesOnly = ["uid", "series_id", "recurrence_id", "split_from", "rrule", "rdates", "exdates"];

    /// An override carries only what it changed (D-101): the rest is its master's.
    public static EventInfo ToEvent(Rec r, Rec? master = null)
    {
        var m = r;
        if (master is not null)
        {
            var fields = master.Fields.Where(f => !SeriesOnly.Contains(f.Key)).ToDictionary();
            foreach (var (k, v) in r.Fields) fields[k] = v;
            m = new Rec { Entity = r.Entity, Id = r.Id, ListId = r.ListId, Fields = fields };
        }
        var status = m.Text("status");
        return new(r.Id, r.ListId ?? "", m.Text("uid") ?? "", m.Text("series_id"), m.Text("recurrence_id"), m.Text("title") ?? "",
            m.Text("location"), m.Text("notes") ?? "", m.Text("url"), m.Text("conference_url"), m.Text("start") ?? "", m.Text("start_tz"),
            m.Text("end") ?? "", m.Text("end_tz"), m.Text("rrule"), Strings(m, "rdates"), Strings(m, "exdates"),
            status is "tentative" or "cancelled" ? status : "confirmed", m.Text("transparency") == "free" ? "free" : "busy",
            m.Text("color"), m.Flag("private"), m.Number("travel_min"), r.Busy || master?.Busy == true, (master ?? r).Flag("attendees_can_edit"));
    }

    private static IReadOnlyList<string> Strings(Rec r, string field) =>
        r.Value(field) is { ValueKind: JsonValueKind.Array } a
            ? a.EnumerateArray().Where(x => x.ValueKind == JsonValueKind.String).Select(x => x.GetString()!).ToList() : [];

    private static IReadOnlyList<int> Ints(JsonElement o, string name) =>
        o.TryGetProperty(name, out var a) && a.ValueKind == JsonValueKind.Array ? a.EnumerateArray().Select(x => x.GetInt32()).ToList() : [];

    private static CalendarInfo ToCalendar(Rec r, Rec? mine, int members)
    {
        var alarms = CalAlarms.Defaults;
        if (mine?.Value("default_alarms") is { ValueKind: JsonValueKind.Object } o) alarms = new(Ints(o, "timed"), Ints(o, "all_day"));
        var color = new[] { mine?.Text("color"), r.Text("color") }.FirstOrDefault(c => !string.IsNullOrEmpty(c)) ?? CalendarInfo.Colors[0];
        var role = mine?.Text("role") switch { "owner" => CalRole.Owner, "write" => CalRole.Write, "busy" => CalRole.Busy, _ => CalRole.Read };
        return new(r.Id, r.Text("name") ?? "", color, r.Text("icon"), r.Text("position") ?? "", r.Text("kind") ?? "local", role,
            mine?.Flag("hidden") == true, mine?.Flag("notify_changes") == true, alarms, mine?.Id, members > 1,
            r.Text("synced_at"), r.Text("sync_error"), r.Text("holiday_region"));
    }

    private static CalResponse ResponseOf(string? s) => s switch
    {
        "accepted" => CalResponse.Accepted, "tentative" => CalResponse.Tentative, "declined" => CalResponse.Declined, _ => CalResponse.NeedsAction,
    };

    /// Columns for overlapping timed events of one day: each gets its column and how many its cluster has.
    public static List<Placed<T>> Layout<T>(IEnumerable<T> items, Func<T, DateTimeOffset> start, Func<T, DateTimeOffset> end)
    {
        var result = new List<Placed<T>>();
        var cluster = new List<Placed<T>>();
        var ends = new List<DateTimeOffset>();
        var clusterEnd = DateTimeOffset.MinValue;
        void Flush()
        {
            result.AddRange(cluster.Select(p => p with { Columns = ends.Count }));
            cluster.Clear();
            ends.Clear();
        }
        foreach (var item in items.OrderBy(start).ThenByDescending(end))
        {
            var from = start(item);
            var to = end(item) > from.AddMinutes(15) ? end(item) : from.AddMinutes(15); // a zero-length event still takes room
            if (from >= clusterEnd) { Flush(); clusterEnd = DateTimeOffset.MinValue; }
            var column = ends.FindIndex(e => e <= from);
            if (column < 0) { column = ends.Count; ends.Add(to); }
            else ends[column] = to;
            cluster.Add(new(item, column, 0));
            if (to > clusterEnd) clusterEnd = to;
        }
        Flush();
        return result;
    }
}
