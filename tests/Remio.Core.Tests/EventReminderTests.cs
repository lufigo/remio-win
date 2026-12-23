using Remio.Core.Calendar;
using Remio.Core.Store;
using Remio.Core.Sync;

namespace Remio.Core.Tests;

public class EventReminderTests
{
    [Fact]
    public void TimedAndAllDayAlarmsRingBeforeTheStart()
    {
        var path = Path.Combine(Path.GetTempPath(), $"remio-rem-{Guid.NewGuid():N}.db");
        using (var db = new LocalDatabase(path))
        {
            var engine = new SyncEngine(db, null!, "device");
            var start = DateTime.Today.AddDays(3).AddHours(10);
            var day = DateTime.Today.AddDays(5);
            static Dictionary<string, object?> Alarm(string ev, int offset) => new() { ["event_id"] = ev, ["offset_min"] = offset };
            engine.Commit(
                new Edit(Entities.Calendar, "c", "c", new Dictionary<string, object?> { ["name"] = "Home" }),
                new Edit(Entities.CalendarMember, "m", "c", new Dictionary<string, object?> { ["user_id"] = "u", ["role"] = "owner" }),
                new Edit(Entities.Event, "e", "c", SeriesEdits.NewEvent("a", Wall.Format(start, false), Wall.Format(start.AddHours(1), false), Wall.DeviceZone)),
                new Edit(Entities.Event, "d", "c", SeriesEdits.NewEvent("b", Wall.Date(day), Wall.Date(day.AddDays(1)), Wall.DeviceZone)),
                new Edit(Entities.EventAlarm, "a1", "c", Alarm("e", -15)),
                new Edit(Entities.EventAlarm, "a2", "c", Alarm("d", -900)));

            var planned = EventReminders.Upcoming(new CalendarData(db.Records(), "u"), DateTime.Now);

            Assert.Equal([start.AddMinutes(-15), day.AddDays(-1).AddHours(9)], planned.Select(p => p.At));
        }
        File.Delete(path);
    }
}
