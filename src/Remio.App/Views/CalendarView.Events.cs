using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Media;
using Remio.Core.Calendar;
using Remio.Core.Net;
using Remio.Core.Sync;
using Remio_App.Services;

namespace Remio_App.Views;

/// The card of an event (design WinUdalost), the question about a series (WinSerie) and deleting with an undo.
public sealed partial class CalendarView
{
    private readonly InfoBar _undoBar = new() { IsClosable = true, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Bottom, Margin = new(16) };
    private List<Edit> _undo = [];

    public void Undo()
    {
        if (!_undoBar.IsOpen) return;
        Commit(_undo);
        _undoBar.IsOpen = false;
    }

    partial void OpenEvent(Occurrence occurrence, FrameworkElement anchor) => ShowCard(occurrence, anchor);

    private void ShowCard(Occurrence o, FrameworkElement anchor)
    {
        var flyout = new Flyout { Placement = FlyoutPlacementMode.Right };
        var panel = new StackPanel { Width = 320, Spacing = 8 };
        var title = o.Event.Busy ? Loc.Get("Cal_BusyEvent") : o.Event.Title.Length > 0 ? o.Event.Title : Loc.Get("Cal_Untitled");

        var head = new Grid { ColumnSpacing = 2 };
        head.ColumnDefinitions.Add(new());
        for (var i = 0; i < 3; i++) head.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
        head.Children.Add(new TextBlock { Text = title, FontSize = 20, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap });
        void Action(int column, string glyph, string key, Action click)
        {
            var button = Icon(glyph, Loc.Get(key), key, () => { flyout.Hide(); click(); });
            button.VerticalAlignment = VerticalAlignment.Top;
            Grid.SetColumn(button, column);
            head.Children.Add(button);
        }
        var editable = _data.CanEdit(o);
        if (editable) Action(1, "\uE8A5", "Cal_Edit", () => Edit(o));
        if (editable && _data.ById.ContainsKey(o.Master.CalendarId)) Action(2, "\uE74D", "Cal_Delete", async () => await Delete(o));
        Action(3, "\uE711", "Cal_Close", () => { });
        panel.Children.Add(head);
        panel.Children.Add(Secondary(When(o)));

        var card = new StackPanel();
        void Line(string glyph, string text, FrameworkElement? right)
        {
            var row = new Grid { ColumnSpacing = 10, MinHeight = 40, Padding = new(0, 4, 0, 4) };
            row.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
            row.ColumnDefinitions.Add(new());
            row.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
            row.Children.Add(new FontIcon { Glyph = glyph, FontSize = 14 });
            var label = new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center };
            Grid.SetColumn(label, 1);
            row.Children.Add(label);
            if (right is not null)
            {
                right.VerticalAlignment = VerticalAlignment.Center;
                Grid.SetColumn(right, 2);
                row.Children.Add(right);
            }
            card.Children.Add(new Border { Child = row, BorderBrush = Theme("DividerStrokeColorDefaultBrush"), BorderThickness = new(0, 0, 0, 1) });
        }

        if (SafeWeb(o.Event.ConferenceUrl) is { } call)
        {
            var join = new Button { Content = Loc.Get("Cal_Join"), Style = (Style)Application.Current.Resources["AccentButtonStyle"] };
            join.Click += async (_, _) => await Windows.System.Launcher.LaunchUriAsync(call);
            Line("\uE71B", Service(call), join);
        }
        if (o.Event.Location is { Length: > 0 } place)
        {
            var map = new Button { Content = Loc.Get("Cal_Maps") };
            map.Click += async (_, _) => await Windows.System.Launcher.LaunchUriAsync(new Uri("https://www.bing.com/maps?q=" + Uri.EscapeDataString(place)));
            Line("\uE707", place, map);
        }
        if (SafeWeb(o.Event.Url) is { } page)
            Line("\uE774", page.Host, new HyperlinkButton { Content = Loc.Get("Cal_OpenLink"), NavigateUri = page });

        var people = new StackPanel { Spacing = 4 };
        card.Children.Add(people);
        _ = FillPeople(people, o);

        Line("\uE787", Loc.Get("Cal_Calendar"), Secondary(o.Calendar.Name));
        var alarms = _data.AlarmsOf(o.Master.Id);
        if (alarms.Count > 0) Line("\uEA8F", Loc.Get("Cal_Reminder"), Secondary(string.Join(", ", alarms.Select(a => AlarmText(a, o.AllDay)))));
        panel.Children.Add(card);
        if (o.Event.Notes.Length > 0)
            panel.Children.Add(new TextBlock { Text = o.Event.Notes, TextWrapping = TextWrapping.Wrap, IsTextSelectionEnabled = true, MaxLines = 8 });

        flyout.Content = new ScrollViewer { Content = panel, MaxHeight = 520 };
        flyout.ShowAt(anchor);
    }

    /// The invited people with their answers; names come from the server, so offline only the count shows.
    private async Task FillPeople(StackPanel into, Occurrence o)
    {
        var id = o.Master.Id;
        var users = _data.Attendees.Where(r => !r.IsDeleted && r.Text("event_id") == id).ToList();
        var guests = _data.Guests.Where(r => !r.IsDeleted && r.Text("event_id") == id).ToList();
        if (users.Count + guests.Count == 0) return;
        into.Children.Add(Secondary(Loc.Format("Cal_Attendees", users.Count + guests.Count)));

        var names = new Dictionary<string, string>();
        if (users.Count > 0 && Session.Api is { } api)
            try
            {
                var got = await api.AttendeesAsync(o.Master.CalendarId, id);
                foreach (var a in got.Attendees) names[a.UserId] = a.DisplayName ?? "";
            }
            catch (ApiException) { /* offline: the answers show without names */ }

        void Person(string name, string? response)
        {
            var row = new Grid { ColumnSpacing = 10, MinHeight = 32 };
            row.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
            row.ColumnDefinitions.Add(new());
            row.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
            row.Children.Add(new PersonPicture { DisplayName = name, Width = 28, Height = 28 });
            var label = new TextBlock { Text = name, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
            Grid.SetColumn(label, 1);
            row.Children.Add(label);
            var answer = Secondary(Loc.Get("Cal_Response_" + (response ?? "needs_action")));
            answer.VerticalAlignment = VerticalAlignment.Center;
            Grid.SetColumn(answer, 2);
            row.Children.Add(answer);
            into.Children.Add(row);
        }
        foreach (var r in users) Person(names.GetValueOrDefault(r.Text("user_id") ?? "") is { Length: > 0 } n ? n : "…", r.Text("response"));
        foreach (var r in guests) Person(r.Text("name") is { Length: > 0 } n ? n : r.Text("email") ?? "", r.Text("response"));
    }

    private static string When(Occurrence o)
    {
        var long_ = Format.Czech ? "dddd d. MMMM" : "dddd, MMMM d";
        if (o.AllDay)
        {
            var (first, last) = o.Days();
            var from = first.ToString(long_, Culture);
            return first == last ? from : $"{from} – {last.ToString(long_, Culture)}";
        }
        var start = o.StartAt.ToLocalTime();
        var end = o.EndAt.ToLocalTime();
        return start.Date == end.Date
            ? $"{start.ToString(long_, Culture)} · {Clock(start)}–{Clock(end)}"
            : $"{start.ToString(long_, Culture)} {Clock(start)} – {end.ToString(long_, Culture)} {Clock(end)}";
    }

    // ---- series, delete, undo ----

    /// Asks which events of a series a change is for; null when the person backs out.
    private async Task<SeriesScope?> AskScope(string title, string action, bool onlyThisAllowed = true)
    {
        var choices = new RadioButtons();
        var scopes = onlyThisAllowed ? Enum.GetValues<SeriesScope>() : [SeriesScope.Following, SeriesScope.All];
        foreach (var s in scopes) choices.Items.Add(Loc.Get("Cal_Scope_" + s));
        choices.SelectedIndex = 0;
        var content = new StackPanel { Spacing = 8 };
        content.Children.Add(new TextBlock { Text = Loc.Get("Cal_Repeats") });
        content.Children.Add(choices);
        var dialog = Dialog(title, content, action);
        return await dialog.ShowAsync() == ContentDialogResult.Primary ? scopes[Math.Max(0, choices.SelectedIndex)] : null;
    }

    private ContentDialog Dialog(string title, object content, string? action) => new()
    {
        XamlRoot = XamlRoot, Title = title, Content = content, PrimaryButtonText = action ?? "",
        CloseButtonText = Loc.Get(action is null ? "Cal_Close" : "Dialog_Cancel"),
        DefaultButton = action is null ? ContentDialogButton.Close : ContentDialogButton.Primary, RequestedTheme = ActualTheme,
    };

    private async Task Delete(Occurrence o)
    {
        var scope = SeriesScope.All;
        if (o.Recurring)
        {
            if (await AskScope(Loc.Get("Cal_DeleteTitle"), Loc.Get("Cal_Delete")) is not { } picked) return;
            scope = picked;
        }
        CommitWithUndo(SeriesEdits.Remove(_data, o, scope), Loc.Get("Cal_Deleted"));
    }

    /// Commits the edits and offers to take them back: what went to the trash returns, changed fields get their old values.
    private void CommitWithUndo(List<Edit> edits, string message)
    {
        var back = new List<Edit>();
        foreach (var e in edits)
        {
            if (e.Delete) back.Add(e with { Delete = false, Restore = true });
            else if (e.Fields is { } fields && Session.Database.Record(e.Entity, e.Id) is { } before)
                back.Add(e with { Fields = fields.Keys.ToDictionary(k => k, k => (object?)before.Value(k)) });
        }
        _undo = back;
        Commit(edits);
        _undoBar.Message = message;
        var undo = new Button { Content = Loc.Get("Undo_Button") };
        undo.Click += (_, _) => Undo();
        _undoBar.ActionButton = undo;
        _undoBar.IsOpen = true;
    }

    private static string AlarmText(EventAlarm a, bool allDay) =>
        a.OffsetMin is { } m ? AlarmText(m, allDay)
        : DateTimeOffset.TryParse(a.At, out var at) ? at.ToLocalTime().ToString("g", Culture) : "";

    /// Minutes from the start; for an all-day event from the midnight that opens it.
    private static string AlarmText(int offset, bool allDay)
    {
        if (allDay)
        {
            var at = new DateTime(2000, 1, 10).AddMinutes(offset);
            var days = (new DateTime(2000, 1, 10) - at.Date).Days;
            var time = at.ToString("t", Culture);
            return days switch { 0 => Loc.Format("Cal_Alarm_SameDay", time), 1 => Loc.Format("Cal_Alarm_DayBefore", time), _ => Loc.Format("Cal_Alarm_DaysBefore", days, time) };
        }
        var before = -offset;
        return before switch
        {
            0 => Loc.Get("Cal_Alarm_AtStart"),
            < 0 => Loc.Format("Cal_Alarm_After", -before),
            < 60 => Loc.Format("Cal_Alarm_Minutes", before),
            60 => Loc.Get("Cal_Alarm_Hour"),
            1440 => Loc.Get("Cal_Alarm_Day"),
            10080 => Loc.Get("Cal_Alarm_Week"),
            _ when before % 1440 == 0 => Loc.Format("Cal_Alarm_Days", before / 1440),
            _ when before % 60 == 0 => Loc.Format("Cal_Alarm_Hours", before / 60),
            _ => Loc.Format("Cal_Alarm_Minutes", before),
        };
    }
}
