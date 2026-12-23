using System.Security;
using System.Security.Cryptography;
using System.Text;
using Remio.Core.Calendar;
using Remio.Core.Tasks;
using Windows.Data.Xml.Dom;
using Windows.UI.Notifications;

namespace Remio_App.Services;

/// Reminders are scheduled Windows notifications, so they ring even when remio is closed. The schedule follows the
/// local database: every change keeps what still applies and replaces the rest.
public static class Reminders
{
    private static readonly int[] SnoozeChoices = [5, 10, 30, 60];
    private static readonly Lock Gate = new();

    public static bool Allowed => ToastNotificationManager.CreateToastNotifier().Setting == NotificationSetting.Enabled;

    public static void Plan(Library lib, string? userId, CalendarData calendar)
    {
        lock (Gate)
        {
            var notifier = ToastNotificationManager.CreateToastNotifier();
            var now = DateTime.Now;
            var planned = ReminderPlan.Upcoming(lib, userId, now, Prefs.AllDay).ToDictionary(r => (r.Task.Id, Tag(r)));
            var open = lib.Tasks.Concat(lib.Subtasks.SelectMany(g => g)).Where(t => !t.IsDone).Select(t => t.Id).ToHashSet();
            var events = EventReminders.Upcoming(calendar, now).ToDictionary(r => ("e:" + Hash(r.Occurrence.Key), Tag(r)));
            var kept = new HashSet<(string, string)>();
            foreach (var old in notifier.GetScheduledToastNotifications())
            {
                var key = (old.Group, old.Tag);
                // one whose time has passed is a snoozed one, it stays while the task is open
                var snoozed = open.Contains(old.Group) && old.Tag.Length > 12
                    && DateTime.TryParseExact(old.Tag[..12], "yyyyMMddHHmm", null, default, out var at) && at <= now;
                if (planned.ContainsKey(key) || events.ContainsKey(key)) kept.Add(key);
                else if (!snoozed) notifier.RemoveFromSchedule(old);
            }
            foreach (var (key, r) in planned)
                if (!kept.Contains(key))
                    notifier.AddToSchedule(new ScheduledToastNotification(Toast(r), new DateTimeOffset(r.At)) { Group = key.Item1, Tag = key.Item2 });
            foreach (var (key, r) in events)
                if (!kept.Contains(key))
                    notifier.AddToSchedule(new ScheduledToastNotification(Toast(r), new DateTimeOffset(r.At)) { Group = key.Item1, Tag = key.Item2 });
        }
    }

    public static void Clear()
    {
        lock (Gate)
        {
            var notifier = ToastNotificationManager.CreateToastNotifier();
            foreach (var old in notifier.GetScheduledToastNotifications()) notifier.RemoveFromSchedule(old);
            ToastNotificationManager.History.Clear();
        }
    }

    /// Plays the chosen alarm sound the way a reminder would: as a notification.
    public static void Test() =>
        ToastNotificationManager.CreateToastNotifier().Show(new ToastNotification(Load(
            $"<toast><visual><binding template=\"ToastGeneric\"><text>{Esc(Loc.Get("Settings_Sound"))}</text></binding></visual>" +
            $"<audio src=\"{SoundSource}\"/></toast>")));

    private static string SoundSource => "ms-winsoundevent:Notification.Looping.Alarm" + (Prefs.Sound > 1 ? Prefs.Sound.ToString() : "");

    /// Changes whenever the notification would look or sound different; starts with its time.
    private static string Tag(PlannedReminder r)
    {
        var text = string.Join('\n', r.Task.Title, r.Task.Notes, r.Task.Urgent, r.Due.ToString("s"), r.Task.RemindDate, Prefs.Snooze, Prefs.Sound);
        return r.At.ToString("yyyyMMddHHmm") + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text)))[..16];
    }

    private static XmlDocument Toast(PlannedReminder r)
    {
        var t = r.Task;
        var urgent = t.Urgent && !r.Early;
        var when = (urgent ? Loc.Get("Meta_Urgent") + " · " : "") + Format.Time(r.Due.ToString("HH:mm"));
        var tomorrow = (int)(r.At.Date.AddDays(1).Add(Prefs.AllDay.ToTimeSpan()) - r.At).TotalMinutes;
        var choices = string.Concat(SnoozeChoices.Select(m => $"<selection id=\"{m}\" content=\"{Esc(Loc.Get("Snooze_" + m))}\"/>"))
            + $"<selection id=\"{tomorrow}\" content=\"{Esc(Loc.Get("Snooze_tomorrow"))}\"/>";
        var notes = t.Notes.Length > 200 ? t.Notes[..200] : t.Notes;
        return Load(
            $"<toast activationType=\"protocol\" launch=\"cz.remio.app:/task?id={t.Id}\"{(urgent ? " scenario=\"alarm\"" : "")}>" +
            $"<visual><binding template=\"ToastGeneric\"><text>{Esc(t.Title)}</text><text>{Esc(when)}</text>" +
            (notes.Length > 0 ? $"<text>{Esc(notes)}</text>" : "") + "</binding></visual><actions>" +
            $"<input id=\"snooze\" type=\"selection\" defaultInput=\"{Prefs.Snooze}\">{choices}</input>" +
            $"<action content=\"{Esc(Loc.Get("Toast_Done"))}\" activationType=\"protocol\" arguments=\"cz.remio.app:/done?id={t.Id}&amp;d={t.RemindDate}\"/>" +
            $"<action content=\"{Esc(Loc.Get("Toast_Snooze"))}\" activationType=\"system\" arguments=\"snooze\" hint-inputId=\"snooze\"/>" +
            "</actions>" + (urgent ? $"<audio src=\"{SoundSource}\" loop=\"true\"/>" : "") + "</toast>");
    }

    private static string Hash(string text) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text)))[..16];

    private static string Tag(EventReminder r)
    {
        var e = r.Occurrence.Event;
        return r.At.ToString("yyyyMMddHHmm") + Hash(string.Join('\n', e.Title, e.Location, r.Occurrence.Start, r.Urgent, Prefs.Sound));
    }

    /// A click opens the calendar on the day of the event.
    private static XmlDocument Toast(EventReminder r)
    {
        var o = r.Occurrence;
        var start = o.AllDay ? Wall.Parse(o.Start) : o.StartAt.LocalDateTime;
        var when = o.AllDay ? start.ToString("d") : start.ToString("d") + " " + Format.Time(start.ToString("HH:mm"));
        var title = string.IsNullOrEmpty(o.Event.Title) ? Loc.Get("Cal_Untitled") : o.Event.Title;
        return Load(
            $"<toast activationType=\"protocol\" launch=\"cz.remio.app:/event?day={start:yyyy-MM-dd}\"{(r.Urgent ? " scenario=\"alarm\"" : "")}>" +
            $"<visual><binding template=\"ToastGeneric\"><text>{Esc(title)}</text><text>{Esc(when)}</text>" +
            (string.IsNullOrEmpty(o.Event.Location) ? "" : $"<text>{Esc(o.Event.Location)}</text>") + "</binding></visual>" +
            (r.Urgent ? $"<actions><action content=\"\" activationType=\"system\" arguments=\"dismiss\"/></actions><audio src=\"{SoundSource}\" loop=\"true\"/>" : "") +
            "</toast>");
    }

    private static string Esc(string s) => SecurityElement.Escape(new string(s.Where(c => c >= ' ' || c == '\n').ToArray()));

    private static XmlDocument Load(string xml)
    {
        var d = new XmlDocument();
        d.LoadXml(xml);
        return d;
    }
}
