using System.Globalization;
using Windows.Storage;

namespace Remio_App.Services;

/// Settings of this computer only.
public static class Prefs
{
    private static string Get(string key, string fallback) => ApplicationData.Current.LocalSettings.Values[key] as string ?? fallback;
    private static void Set(string key, string value) => ApplicationData.Current.LocalSettings.Values[key] = value;

    public static string CalendarView { get => Get("calendar_view", ""); set => Set("calendar_view", value); }
    public static string DefaultList { get => Get("default_list", ""); set => Set("default_list", value); }
    public static TimeOnly AllDay
    {
        get => TimeOnly.TryParse(Get("all_day", "09:00"), CultureInfo.InvariantCulture, out var t) ? t : new(9, 0);
        set => Set("all_day", value.ToString("HH:mm", CultureInfo.InvariantCulture));
    }
    public static int Snooze { get => int.TryParse(Get("snooze", ""), out var m) ? m : 10; set => Set("snooze", value.ToString(CultureInfo.InvariantCulture)); }
    /// The number of the Windows looping alarm sound, 1 is the plain "Alarm".
    public static int Sound { get => int.TryParse(Get("alarm_sound", ""), out var n) ? n : 1; set => Set("alarm_sound", value.ToString(CultureInfo.InvariantCulture)); }
}
