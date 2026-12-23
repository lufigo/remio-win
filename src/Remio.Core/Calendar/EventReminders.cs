using System.Globalization;

namespace Remio.Core.Calendar;

public sealed record EventReminder(Occurrence Occurrence, DateTime At, bool Urgent);

public static class EventReminders
{
    /// Events are planned this far ahead, as on Apple.
    public const int Days = 14;

    /// The notifications of events still ahead. An all-day alarm counts from midnight of the first day, -900 is
    /// the day before at 9:00; a changed occurrence uses the alarms of its series unless it has its own.
    public static List<EventReminder> Upcoming(CalendarData data, DateTime now, string? zone = null, int max = 100)
    {
        var from = new DateTimeOffset(now);
        var until = now.AddDays(Days);
        var all = new List<EventReminder>();
        // alarms reach back at most a few weeks, so events that start later than the window count too
        foreach (var o in data.Occurrences(from.AddDays(-2), from.AddDays(Days + 29), zone))
        {
            var alarms = data.AlarmsOf(o.Event.Id);
            if (alarms.Count == 0 && o.Event.Id != o.Master.Id) alarms = data.AlarmsOf(o.Master.Id);
            foreach (var a in alarms)
            {
                DateTime at;
                if (a.OffsetMin is { } minutes)
                    at = o.AllDay ? Wall.Parse(o.Start).Date.AddMinutes(minutes) : o.StartAt.LocalDateTime.AddMinutes(minutes);
                else if (!o.Recurring && DateTimeOffset.TryParse(a.At, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var fixedAt))
                    at = fixedAt.LocalDateTime;
                else continue;
                if (at > now && at <= until) all.Add(new(o, at, a.Urgent));
            }
        }
        return all.OrderBy(r => r.At).Take(max).ToList();
    }
}
