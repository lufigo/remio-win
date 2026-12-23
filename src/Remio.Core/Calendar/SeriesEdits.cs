using System.Text.Json;
using Remio.Core.Sync;
using Patch = System.Collections.Generic.Dictionary<string, object?>;

namespace Remio.Core.Calendar;

// Edits of recurring events (D-101, D-103), as `series.ts` on the web and `Series.swift`: "this one" makes an override
// with only the changed fields, "this and following" splits the series on the client, "all" changes the master and moves
// the overrides by the same delta. Every method returns plain edits, committed in one batch and in order.

public enum SeriesScope { This, Following, All }

public static class SeriesEdits
{
    private static readonly HashSet<string> TimeKeys = ["start", "start_tz", "end", "end_tz"];

    private static Edit Set(string id, string calendar, Patch fields) => new(Entities.Event, id, calendar, fields);
    private static Edit Trash(string id, string calendar) => new(Entities.Event, id, calendar, Delete: true);
    private static bool Same(string a, string b) => Wall.Diff(a, b) == 0;
    /// a at or after b
    private static bool From(string a, string b) => Wall.Diff(b, a) >= 0;

    private static Patch FieldsOf(Rec r) => r.Fields.ToDictionary(f => f.Key, f => (object?)f.Value.V);

    private static string? Str(object? v) => v switch
    {
        string s => s,
        JsonElement { ValueKind: JsonValueKind.String } e => e.GetString(),
        _ => null,
    };

    private static string? Str(Patch p, string key) => p.TryGetValue(key, out var v) ? Str(v) : null;

    private static List<Rec> OverridesOf(CalendarData data, string masterId) =>
        data.Events.Where(r => !r.IsDeleted && r.Text("series_id") == masterId).ToList();

    public static List<Edit> Change(CalendarData data, Occurrence o, SeriesScope scope, Patch patch)
    {
        var m = o.Master;
        if (!o.Recurring) return [Set(o.Event.Id, m.CalendarId, patch)];
        if (scope == SeriesScope.This)
        {
            if (o.Event.Id != m.Id) return [Set(o.Event.Id, m.CalendarId, patch)]; // already an override
            var fields = new Patch
            {
                ["uid"] = m.Uid, ["series_id"] = m.Id, ["recurrence_id"] = o.RecurrenceId ?? o.Start,
                ["start"] = o.Start, ["start_tz"] = o.StartTz, ["end"] = o.End, ["end_tz"] = o.EndTz,
            };
            foreach (var (k, v) in patch) fields[k] = v;
            return [Set(Uuid7.New(), m.CalendarId, fields)];
        }
        if (scope == SeriesScope.Following && o.RecurrenceId is { } rid && !Same(rid, m.Start)) return Split(data, o, patch);
        return All(data, o, patch);
    }

    /// Moves the master by the change of this occurrence, and every override with it, so they still line up (D-101).
    private static List<Edit> All(CalendarData data, Occurrence o, Patch patch)
    {
        var m = o.Master;
        var newStart = Str(patch, "start");
        var dStart = newStart is null ? 0 : Wall.Diff(o.Start, newStart);
        var dEnd = Str(patch, "end") is { } e ? Wall.Diff(o.End, e) : 0;
        var allDayChanged = newStart is not null && Wall.IsAllDay(newStart) != Wall.IsAllDay(m.Start);
        var fields = patch.Where(p => !TimeKeys.Contains(p.Key)).ToDictionary();
        if (allDayChanged)
        {
            fields["start"] = patch["start"];
            fields["end"] = patch.GetValueOrDefault("end");
            fields["start_tz"] = patch.GetValueOrDefault("start_tz");
            fields["end_tz"] = patch.GetValueOrDefault("end_tz");
        }
        else
        {
            if (dStart != 0 || dEnd != 0)
            {
                fields["start"] = Wall.Shift(m.Start, dStart);
                fields["end"] = Wall.Shift(m.End, dEnd);
            }
            if (dStart != 0)
            {
                fields["exdates"] = m.Exdates.Select(x => Wall.Shift(x, dStart)).ToList();
                fields["rdates"] = m.Rdates.Select(x => Wall.Shift(x, dStart)).ToList();
            }
            // another zone picked for the whole series
            foreach (var key in new[] { "start_tz", "end_tz" })
                if (patch.TryGetValue(key, out var tz) && Str(tz) != (key == "start_tz" ? m.StartTz : m.EndTz)) fields[key] = tz;
        }
        var result = new List<Edit> { Set(m.Id, m.CalendarId, fields) };
        if (dStart == 0 && !allDayChanged) return result;
        // recurrence_id is immutable: an override of a moved series is replaced by one at the new place
        foreach (var over in OverridesOf(data, m.Id))
        {
            result.Add(Trash(over.Id, m.CalendarId));
            if (allDayChanged) continue; // the old times no longer fit an all-day series
            var f = FieldsOf(over);
            if (over.Text("recurrence_id") is { } r) f["recurrence_id"] = Wall.Shift(r, dStart);
            if (Str(f, "start") is { } s) f["start"] = Wall.Shift(s, dStart);
            if (Str(f, "end") is { } end) f["end"] = Wall.Shift(end, dEnd);
            result.Add(Set(Uuid7.New(), m.CalendarId, f));
        }
        return result;
    }

    /// "This and following": the old series ends before this occurrence, a new one (new UID, split_from) carries on.
    private static List<Edit> Split(CalendarData data, Occurrence o, Patch patch)
    {
        var m = o.Master;
        var rid = o.RecurrenceId!;
        var dStart = Str(patch, "start") is { } s0 ? Wall.Diff(o.Start, s0) : 0;
        var dEnd = Str(patch, "end") is { } e0 ? Wall.Diff(o.End, e0) : 0;
        var (oldRule, newRule) = SplitRule(m, rid);
        var newId = Uuid7.New();
        List<string> Keep(IReadOnlyList<string> xs) => xs.Where(x => !From(x, rid)).ToList();
        List<string> Move(IReadOnlyList<string> xs) => xs.Where(x => From(x, rid)).Select(x => Wall.Shift(x, dStart)).ToList();

        var rest = patch.Where(p => !TimeKeys.Contains(p.Key)).ToDictionary();
        var length = Wall.Diff(m.Start, m.End);
        var ridWall = rid[..(Wall.IsAllDay(rid) ? 10 : 16)];
        var uid = $"{Guid.NewGuid():D}@remio";
        var master = data.EventRecord(m.Id) is { } rec ? FieldsOf(rec) : [];
        master.Remove("raw_ical"); // write-only
        foreach (var (k, v) in rest) master[k] = v;
        master["uid"] = uid;
        master["split_from"] = m.Id;
        master["rrule"] = patch.TryGetValue("rrule", out var changedRule) ? changedRule : newRule;
        master["start"] = Wall.Shift(ridWall, dStart);
        master["end"] = Wall.Shift(Wall.Shift(ridWall, length), dEnd);
        master["exdates"] = Move(m.Exdates);
        master["rdates"] = Move(m.Rdates);
        foreach (var key in new[] { "start_tz", "end_tz" })
            if (patch.TryGetValue(key, out var tz)) master[key] = tz;

        var result = new List<Edit>
        {
            Set(m.Id, m.CalendarId, new() { ["rrule"] = oldRule, ["exdates"] = Keep(m.Exdates), ["rdates"] = Keep(m.Rdates) }),
            Set(newId, m.CalendarId, master),
        };
        foreach (var over in OverridesOf(data, m.Id))
        {
            if (over.Text("recurrence_id") is not { } r || !From(r, rid)) continue;
            result.Add(Trash(over.Id, m.CalendarId));
            var f = FieldsOf(over);
            f["series_id"] = newId;
            f["uid"] = uid;
            f["recurrence_id"] = Wall.Shift(r, dStart);
            if (Same(r, rid)) foreach (var (k, v) in rest.Where(p => p.Key != "rrule")) f[k] = v; // the occurrence being edited
            if (Str(f, "start") is { } s) f["start"] = Wall.Shift(s, dStart);
            if (Str(f, "end") is { } end) f["end"] = Wall.Shift(end, dEnd);
            result.Add(Set(Uuid7.New(), m.CalendarId, f));
        }
        return result;
    }

    /// UNTIL just before `rid` for the old series; COUNT is shared between the two by the occurrences already past.
    public static (string? Old, string? New) SplitRule(EventInfo m, string rid)
    {
        if (m.Rrule is not { } rule) return (null, null);
        var parts = rule.Split(';', StringSplitOptions.RemoveEmptyEntries);
        var basis = parts.Where(p => !p.StartsWith("UNTIL=") && !p.StartsWith("COUNT=")).ToList();
        string Join(string? extra) => string.Join(';', extra is null ? basis : basis.Append(extra));
        if (parts.FirstOrDefault(p => p.StartsWith("COUNT=")) is { } c && int.TryParse(c.AsSpan(6), out var count))
        {
            var all = CalCore.Expand(new SeriesIn(m.Start, m.End, m.StartTz, m.EndTz, rule),
                new(1900, 1, 1, 0, 0, 0, TimeSpan.Zero), new(2200, 1, 1, 0, 0, 0, TimeSpan.Zero), m.StartTz ?? "Etc/UTC", limit: Math.Max(1, count));
            var before = all.Count(x => !From(x.RecurrenceId, rid));
            return (Join($"COUNT={Math.Max(1, before)}"), Join($"COUNT={Math.Max(1, count - before)}"));
        }
        var previous = Wall.IsAllDay(rid) ? Wall.Shift(rid, -1440) : Wall.Shift(rid[..16], -1);
        var until = RepeatRules.Until(Wall.IsAllDay(previous) ? previous : previous + ":59", m.Start, m.StartTz);
        return (Join($"UNTIL={until}"), Join(parts.FirstOrDefault(p => p.StartsWith("UNTIL="))));
    }

    /// Deletes go to the trash (D-042); a single occurrence becomes an EXDATE of its series.
    public static List<Edit> Remove(CalendarData data, Occurrence o, SeriesScope scope)
    {
        var m = o.Master;
        if (!o.Recurring) return [Trash(o.Event.Id, m.CalendarId)];
        var overrides = OverridesOf(data, m.Id);
        var rid = o.RecurrenceId ?? o.Start;
        if (scope == SeriesScope.This)
        {
            var one = new List<Edit> { Set(m.Id, m.CalendarId, new() { ["exdates"] = m.Exdates.Append(rid).ToList() }) };
            if (o.Event.Id != m.Id) one.Add(Trash(o.Event.Id, m.CalendarId));
            return one;
        }
        if (scope == SeriesScope.Following && !Same(rid, m.Start))
        {
            var result = new List<Edit>
            {
                Set(m.Id, m.CalendarId, new()
                {
                    ["rrule"] = SplitRule(m, rid).Old,
                    ["exdates"] = m.Exdates.Where(x => !From(x, rid)).ToList(), ["rdates"] = m.Rdates.Where(x => !From(x, rid)).ToList(),
                }),
            };
            result.AddRange(overrides.Where(r => r.Text("recurrence_id") is { } x && From(x, rid)).Select(r => Trash(r.Id, m.CalendarId)));
            return result;
        }
        return overrides.Select(r => r.Id).Prepend(m.Id).Select(id => Trash(id, m.CalendarId)).ToList();
    }

    /// A record cannot change its container: the event, its overrides and my alarms are copied to the other calendar and
    /// the old ones go to the trash. Returns the edits and the new id of the master, or null when there is nothing to move.
    public static (List<Edit> Edits, string Id)? Move(CalendarData data, string masterId, string calendarId)
    {
        if (data.EventRecord(masterId) is not { IsDeleted: false } master || master.ListId == calendarId) return null;
        var sources = OverridesOf(data, masterId).Prepend(master).ToList();
        var ids = sources.ToDictionary(r => r.Id, _ => Uuid7.New());
        var result = new List<Edit>();
        foreach (var src in sources)
        {
            var f = FieldsOf(src);
            if (Str(f, "series_id") is { } s && ids.TryGetValue(s, out var moved)) f["series_id"] = moved;
            result.Add(Set(ids[src.Id], calendarId, f));
        }
        foreach (var a in data.Alarms.Where(a => ids.ContainsKey(a.EventId)))
        {
            var f = new Patch { ["event_id"] = ids[a.EventId], ["urgent"] = a.Urgent };
            if (a.OffsetMin is { } offset) f["offset_min"] = offset;
            if (a.At is { } at) f["at"] = at;
            result.Add(new(Entities.EventAlarm, Uuid7.New(), calendarId, f));
        }
        result.AddRange(sources.AsEnumerable().Reverse().Select(r => Trash(r.Id, r.ListId!)));
        return (result, ids[masterId]);
    }

    /// The fields of a new event, with the times in the device's zone (or as dates when all-day).
    public static Patch NewEvent(string title, string start, string end, string? zone = null)
    {
        var allDay = Wall.IsAllDay(start);
        var tz = allDay ? null : zone ?? Wall.DeviceZone;
        return new()
        {
            ["uid"] = $"{Guid.NewGuid():D}@remio", ["title"] = title, ["notes"] = "", ["start"] = start, ["start_tz"] = tz,
            ["end"] = end, ["end_tz"] = tz, ["rdates"] = Array.Empty<string>(), ["exdates"] = Array.Empty<string>(),
            ["status"] = "confirmed", ["transparency"] = allDay ? "free" : "busy", ["private"] = false,
        };
    }
}
