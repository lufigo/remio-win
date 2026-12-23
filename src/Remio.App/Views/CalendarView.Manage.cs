using System.Text.Json;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Media;
using Microsoft.Windows.Storage.Pickers;
using Remio.Core.Calendar;
using Remio.Core.Net;
using Remio.Core.Sync;
using Remio_App.Services;
using Windows.ApplicationModel.DataTransfer;

namespace Remio_App.Views;

/// Adding a calendar (design WinPridatKalendar), its settings, sharing and source (WinKalendar*) and import (WinImport).
public sealed partial class CalendarView
{
    private static readonly int[] RefreshChoices = [15, 60, 360, 1440];
    private static readonly string[] ShareRoles = ["write", "read", "busy"];

    private void MoreMenu(FrameworkElement anchor)
    {
        var menu = new MenuFlyout();
        var add = new MenuFlyoutItem { Text = Loc.Get("Cal_AddCalendar") };
        add.Click += async (_, _) => await AddCalendar(0);
        Id(add, "CalAddCalendar");
        var import = new MenuFlyoutItem { Text = Loc.Get("Cal_Import") };
        import.Click += async (_, _) => await Import();
        Id(import, "CalImport");
        menu.Items.Add(add);
        menu.Items.Add(import);
        menu.ShowAt(anchor, new FlyoutShowOptions { Placement = FlyoutPlacementMode.BottomEdgeAlignedRight });
    }

    partial void CalendarMenu(FrameworkElement row, CalendarInfo calendar)
    {
        var menu = new MenuFlyout();
        var settings = new MenuFlyoutItem { Text = Loc.Get("Cal_Settings") };
        settings.Click += async (_, _) => await ShowCalendarSettings(calendar.Id);
        Id(settings, "CalSettings");
        menu.Items.Add(settings);
        row.ContextFlyout = menu;
    }

    // ---- pieces ----

    /// Tabs looking like the view switch of the toolbar.
    private Border Tabs(IReadOnlyList<string> names, int chosen, Action<int> pick)
    {
        var line = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 2 };
        var buttons = new List<ToggleButton>();
        for (var i = 0; i < names.Count; i++)
        {
            var n = i;
            var b = new ToggleButton
            {
                Content = names[i], IsChecked = i == chosen, BorderThickness = new(0), Padding = new(12, 3, 12, 3), MinHeight = 26,
                Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent),
            };
            b.Click += (_, _) =>
            {
                for (var j = 0; j < buttons.Count; j++) buttons[j].IsChecked = j == n;
                pick(n);
            };
            buttons.Add(b);
            line.Children.Add(b);
        }
        return new Border
        {
            Child = line, Padding = new(2), CornerRadius = new(4), BorderThickness = new(1),
            BorderBrush = Theme("CardStrokeColorDefaultBrush"), Background = Theme("CardBackgroundFillColorDefaultBrush"),
        };
    }

    /// The six colours of the design as dots, the chosen one in a ring; a calendar may carry another of its own.
    private static StackPanel Colors(string chosen, Action<string> pick)
    {
        var panel = new StackPanel { Spacing = 6 };
        panel.Children.Add(new TextBlock { Text = Loc.Get("Cal_Color") });
        var line = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4 };
        var c = CalendarInfo.Colors;
        string[] six = [c[0], c[1], c[2], c[3], c[5], c[4]];
        var all = six.Contains(chosen) ? six : [.. six, chosen];
        var rings = new List<(Border Ring, string Color)>();
        void Mark(string color)
        {
            foreach (var (ring, own) in rings)
                ring.BorderBrush = own == color ? Theme("TextFillColorPrimaryBrush") : new SolidColorBrush(Microsoft.UI.Colors.Transparent);
        }
        foreach (var color in all)
        {
            var ring = new Border
            {
                Width = 28, Height = 28, CornerRadius = new(14), BorderThickness = new(2),
                Child = new Microsoft.UI.Xaml.Shapes.Ellipse { Width = 20, Height = 20, Fill = Ui.Brush(color) },
            };
            var dot = new Button { Content = ring, Padding = new(0), MinWidth = 0, MinHeight = 0, BorderThickness = new(0), CornerRadius = new(14), Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent) };
            dot.Click += (_, _) =>
            {
                Mark(color);
                pick(color);
            };
            AutomationProperties.SetName(dot, color);
            rings.Add((ring, color));
            line.Children.Add(dot);
        }
        Mark(chosen);
        panel.Children.Add(line);
        return panel;
    }

    private ComboBox AlarmChoice(string header, int? chosen, bool allDay, Action<int?> pick)
    {
        List<int?> offsets = [null, .. (allDay ? AllDayAlarms : TimedAlarms).Select(x => (int?)x)];
        if (chosen is { } own && !offsets.Contains(own)) offsets.Add(own);
        var box = new ComboBox
        {
            Header = header, HorizontalAlignment = HorizontalAlignment.Stretch,
            ItemsSource = offsets.Select(x => x is { } m ? AlarmText(m, allDay) : Loc.Get("Cal_NoReminder")).ToList(),
            SelectedIndex = offsets.IndexOf(chosen),
        };
        box.SelectionChanged += (_, _) => { if (box.SelectedIndex >= 0) pick(offsets[box.SelectedIndex]); };
        return box;
    }

    private static Dictionary<string, object?> AlarmLists(int? timed, int? allDay) => new()
    {
        ["timed"] = timed is { } t ? new[] { t } : Array.Empty<int>(), ["all_day"] = allDay is { } a ? new[] { a } : Array.Empty<int>(),
    };

    private static string Str(JsonElement e, string name) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString()! : "";
    private static int Int(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number ? v.GetInt32() : 0;
    private static List<JsonElement> List(JsonElement e) => e.ValueKind == JsonValueKind.Array ? e.EnumerateArray().ToList() : [];

    private static string Problem(ApiException e) =>
        e.Failure == ApiFailure.Network ? Loc.Get("Cal_NeedsServer") : Loc.Format("Cal_Refused", e.Code);

    /// Runs a call of the server; a refusal is written into the bar and false comes back.
    private async Task<bool> Try(InfoBar bar, Func<ApiClient, Task> work)
    {
        bar.IsOpen = false;
        if (Session.Api is not { } api) return false;
        try
        {
            await work(api);
            return true;
        }
        catch (ApiException e)
        {
            bar.Severity = InfoBarSeverity.Error;
            bar.Message = Problem(e);
            bar.IsOpen = true;
            return false;
        }
    }

    /// What the server made or changed arrives by sync.
    private async Task SyncNow()
    {
        if (Session.Sync is { } sync) await sync.SyncAsync();
        Refresh();
    }

    private async Task<string?> PickIcs()
    {
        var picker = new FileOpenPicker(App.Window.AppWindow.Id);
        picker.FileTypeFilter.Add(".ics");
        return (await picker.PickSingleFileAsync())?.Path;
    }

    // ---- add a calendar ----

    private async Task AddCalendar(int tab)
    {
        var body = new StackPanel { Spacing = 10 };
        var bar = new InfoBar { IsClosable = false };
        var content = new StackPanel { Spacing = 12, Width = 500 };
        Func<Task<bool>> create = () => Task.FromResult(true);
        ContentDialog dialog = null!;
        var fromFile = false;

        void Draw()
        {
            body.Children.Clear();
            bar.IsOpen = false;
            fromFile = tab == 4;
            var name = new TextBox { Header = Loc.Get(tab is 0 ? "Cal_Name" : "Cal_NameOptional") };
            Id(name, "NewCalName");
            var color = CalendarInfo.Colors[0];
            dialog.PrimaryButtonText = Loc.Get(tab is 0 ? "Cal_Create" : tab is 4 ? "Cal_ChooseFile" : "Cal_Add");
            switch (tab)
            {
                case 0:
                {
                    int? timed = -15, allDay = -900;
                    body.Children.Add(name);
                    body.Children.Add(Colors(color, c => color = c));
                    body.Children.Add(AlarmChoice(Loc.Get("Cal_Reminder"), timed, false, v => timed = v));
                    body.Children.Add(AlarmChoice(Loc.Get("Cal_AllDayEvents"), allDay, true, v => allDay = v));
                    create = async () =>
                    {
                        if (name.Text.Trim().Length == 0) return false;
                        var id = Uuid7.New();
                        var last = _data.Calendars.Where(c => c.Role == CalRole.Owner).Select(c => c.Position).DefaultIfEmpty("a0").Max(StringComparer.Ordinal)!;
                        Commit(new Edit(Entities.Calendar, id, id, new Dictionary<string, object?> { ["name"] = name.Text.Trim(), ["color"] = color, ["position"] = last + "V" }));
                        // the server makes my membership; the reminders of the calendar are kept on it
                        await SyncNow();
                        if (_data.ById.TryGetValue(id, out var made) && made.MemberId is { } member)
                            Commit(new Edit(Entities.CalendarMember, member, id, new Dictionary<string, object?> { ["default_alarms"] = AlarmLists(timed, allDay) }));
                        return true;
                    };
                    break;
                }
                case 1:
                {
                    var url = new TextBox { Header = Loc.Get("Cal_Address"), PlaceholderText = "https://… / webcal://…" };
                    var every = new ComboBox
                    {
                        Header = Loc.Get("Cal_Refresh"), HorizontalAlignment = HorizontalAlignment.Stretch,
                        ItemsSource = RefreshChoices.Select(m => Loc.Get("Cal_Every_" + m)).ToList(), SelectedIndex = 1,
                    };
                    body.Children.Add(url);
                    body.Children.Add(name);
                    body.Children.Add(Colors(color, c => color = c));
                    body.Children.Add(every);
                    create = () => Try(bar, async api =>
                    {
                        var request = new Dictionary<string, object> { ["url"] = url.Text.Trim(), ["color"] = color, ["refresh_min"] = RefreshChoices[every.SelectedIndex] };
                        if (name.Text.Trim().Length > 0) request["name"] = name.Text.Trim();
                        await api.JsonAsync(HttpMethod.Post, "calendars/subscriptions", request);
                        await SyncNow();
                    });
                    break;
                }
                case 2:
                {
                    var regions = CalCore.HolidayRegions(Format.Czech ? "cs" : "en");
                    var region = new ComboBox
                    {
                        Header = Loc.Get("Cal_Region"), HorizontalAlignment = HorizontalAlignment.Stretch,
                        ItemsSource = regions.Select(r => r.Name).ToList(), SelectedIndex = 0,
                    };
                    body.Children.Add(region);
                    create = () => Try(bar, async api =>
                    {
                        await api.JsonAsync(HttpMethod.Post, "calendars/holidays", new { region = regions[region.SelectedIndex].Code });
                        await SyncNow();
                    });
                    break;
                }
                case 3:
                {
                    var url = new TextBox { Header = Loc.Get("Cal_ServerAddress"), PlaceholderText = "https://…" };
                    var user = new TextBox { Header = Loc.Get("Cal_User") };
                    var password = new PasswordBox { Header = Loc.Get("Cal_Password") };
                    var found = new StackPanel();
                    var boxes = new List<CheckBox>();
                    var account = "";
                    body.Children.Add(url);
                    body.Children.Add(user);
                    body.Children.Add(password);
                    body.Children.Add(found);
                    // first the account is checked and its calendars listed, then the chosen ones are connected
                    create = async () =>
                    {
                        if (account.Length == 0)
                        {
                            await Try(bar, async api =>
                            {
                                var got = await api.JsonAsync(HttpMethod.Post, "calendars/caldav/accounts",
                                    new { url = url.Text.Trim(), username = user.Text.Trim(), password = password.Password });
                                account = Str(got, "id");
                                password.Password = "";
                                url.IsEnabled = user.IsEnabled = password.IsEnabled = false;
                                foreach (var c in List(got.GetProperty("remote")))
                                {
                                    var box = new CheckBox { Content = Str(c, "name"), Tag = Str(c, "url"), IsChecked = true };
                                    boxes.Add(box);
                                    found.Children.Add(box);
                                }
                            });
                            return false;
                        }
                        var done = await Try(bar, async api =>
                        {
                            foreach (var box in boxes.Where(b => b.IsChecked == true))
                                await api.JsonAsync(HttpMethod.Post, $"calendars/caldav/accounts/{account}/calendars", new { url = (string)box.Tag });
                        });
                        await SyncNow();
                        return done;
                    };
                    break;
                }
                default:
                    body.Children.Add(new TextBlock { Text = Loc.Get("Cal_FromFileHint"), TextWrapping = TextWrapping.Wrap });
                    create = () => Task.FromResult(true);
                    break;
            }
        }

        content.Children.Add(Tabs(new[] { "Cal_TabNew", "Cal_TabAddress", "Cal_TabHolidays", "Cal_TabCalDav", "Cal_TabFile" }.Select(Loc.Get).ToList(), tab, n =>
        {
            tab = n;
            Draw();
        }));
        content.Children.Add(body);
        content.Children.Add(bar);
        dialog = Dialog(Loc.Get("Cal_AddCalendar").TrimEnd('…'), content, Loc.Get("Cal_Create"));
        dialog.Resources["ContentDialogMaxWidth"] = 600.0;
        dialog.PrimaryButtonClick += async (_, e) =>
        {
            var deferral = e.GetDeferral();
            dialog.IsPrimaryButtonEnabled = false;
            e.Cancel = !await create();
            dialog.IsPrimaryButtonEnabled = true;
            deferral.Complete();
        };
        Draw();
        if (await dialog.ShowAsync() == ContentDialogResult.Primary && fromFile) await Import();
    }

    // ---- settings of a calendar ----

    private async Task ShowCalendarSettings(string id)
    {
        if (!_data.ById.TryGetValue(id, out var calendar)) return;
        var owner = calendar.Role == CalRole.Owner;
        var name = calendar.Name;
        var color = calendar.Color;
        int? timed = calendar.DefaultAlarms.Timed.Count > 0 ? calendar.DefaultAlarms.Timed[0] : null;
        int? allDay = calendar.DefaultAlarms.AllDay.Count > 0 ? calendar.DefaultAlarms.AllDay[0] : null;
        var alarmsChanged = false;
        var notify = calendar.NotifyChanges;

        var body = new StackPanel { Spacing = 10 };
        var bar = new InfoBar { IsClosable = false };
        var tabs = new List<string> { "Cal_TabGeneral" };
        if (owner) tabs.Add("Cal_TabSharing");
        if (owner && calendar.Kind != "local") tabs.Add("Cal_TabSource");
        var leave = false;

        void General()
        {
            var title = new TextBox { Header = Loc.Get("Cal_Name"), Text = name, IsEnabled = owner };
            title.TextChanged += (_, _) => name = title.Text;
            body.Children.Add(title);
            body.Children.Add(Colors(color, c => color = c));
            body.Children.Add(AlarmChoice(Loc.Get("Cal_NewEventReminder"), timed, false, v => (timed, alarmsChanged) = (v, true)));
            body.Children.Add(AlarmChoice(Loc.Get("Cal_AllDayEvents"), allDay, true, v => (allDay, alarmsChanged) = (v, true)));
            var box = new CheckBox { Content = Loc.Get("Cal_NotifyChanges"), IsChecked = notify };
            box.Click += (_, _) => notify = box.IsChecked == true;
            body.Children.Add(box);
        }
        async Task Draw(string tab)
        {
            body.Children.Clear();
            bar.IsOpen = false;
            if (tab == "Cal_TabGeneral") General();
            else if (tab == "Cal_TabSharing") await Sharing(body, bar, calendar);
            else await Source(body, bar, calendar);
        }

        var content = new StackPanel { Spacing = 12, Width = 500 };
        if (tabs.Count > 1) content.Children.Add(Tabs(tabs.Select(Loc.Get).ToList(), 0, async n => await Draw(tabs[n])));
        content.Children.Add(body);
        content.Children.Add(bar);
        await Draw("Cal_TabGeneral");

        var dialog = Dialog(calendar.Name, new ScrollViewer { Content = content, Padding = new(0, 0, 12, 0) }, Loc.Get("Cal_Done"));
        dialog.CloseButtonText = "";
        dialog.SecondaryButtonText = Loc.Get(owner ? "Cal_DeleteCalendar" : "Cal_Leave");
        dialog.SecondaryButtonClick += (_, _) => leave = true;
        dialog.Resources["ContentDialogMaxWidth"] = 600.0;
        await dialog.ShowAsync();

        if (leave)
        {
            var ask = Dialog(Loc.Get(owner ? "Cal_DeleteCalendar" : "Cal_Leave").TrimEnd('…'),
                new TextBlock { Text = Loc.Format(owner ? "Cal_DeleteCalendarText" : "Cal_LeaveText", calendar.Name), TextWrapping = TextWrapping.Wrap },
                Loc.Get(owner ? "Cal_Delete" : "Cal_LeaveButton"));
            ask.DefaultButton = ContentDialogButton.Close;
            if (await ask.ShowAsync() != ContentDialogResult.Primary) return;
            if (owner) CommitWithUndo([new Edit(Entities.Calendar, id, id, Delete: true)], Loc.Get("Cal_CalendarDeleted"));
            else if (await Try(bar, api => api.JsonAsync(HttpMethod.Delete, $"calendars/{id}/members/{Session.UserId}"))) await SyncNow();
            return;
        }

        var edits = new List<Edit>();
        if (owner)
        {
            var fields = new Dictionary<string, object?>();
            if (name.Trim().Length > 0 && name.Trim() != calendar.Name) fields["name"] = name.Trim();
            if (color != calendar.Color) fields["color"] = color;
            if (fields.Count > 0) edits.Add(new(Entities.Calendar, id, id, fields));
        }
        if (calendar.MemberId is { } member)
        {
            var mine = new Dictionary<string, object?>();
            if (!owner && color != calendar.Color) mine["color"] = color;
            if (alarmsChanged) mine["default_alarms"] = AlarmLists(timed, allDay);
            if (notify != calendar.NotifyChanges) mine["notify_changes"] = notify;
            if (mine.Count > 0) edits.Add(new(Entities.CalendarMember, member, id, mine));
        }
        Commit(edits);
    }

    private static Border Framed(FrameworkElement child) => new()
    {
        Child = child, Padding = new(12, 6, 12, 6), CornerRadius = new(6), BorderThickness = new(1),
        BorderBrush = Theme("CardStrokeColorDefaultBrush"), Background = Theme("CardBackgroundFillColorDefaultBrush"),
    };

    private static Grid Line(FrameworkElement left, FrameworkElement? right)
    {
        var row = new Grid { ColumnSpacing = 12, MinHeight = 32 };
        row.ColumnDefinitions.Add(new());
        row.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
        left.VerticalAlignment = VerticalAlignment.Center;
        row.Children.Add(left);
        if (right is not null)
        {
            right.VerticalAlignment = VerticalAlignment.Center;
            Grid.SetColumn(right, 1);
            row.Children.Add(right);
        }
        return row;
    }

    private async Task Sharing(StackPanel into, InfoBar bar, CalendarInfo calendar)
    {
        var path = $"calendars/{calendar.Id}";
        var members = new StackPanel { Spacing = 4 };
        var icsBox = new StackPanel { Spacing = 4 };

        async Task Members()
        {
            await Try(bar, async api =>
            {
                var got = List(await api.JsonAsync(HttpMethod.Get, path + "/members"));
                members.Children.Clear();
                foreach (var m in got)
                {
                    var user = Str(m, "user_id");
                    var me = user == Session.UserId;
                    var person = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10 };
                    person.Children.Add(new PersonPicture { DisplayName = Str(m, "display_name"), Width = 28, Height = 28 });
                    person.Children.Add(new TextBlock { Text = Str(m, "display_name") + (me ? $" ({Loc.Get("Cal_You").ToLower(Culture)})" : ""), VerticalAlignment = VerticalAlignment.Center });
                    FrameworkElement right;
                    if (Str(m, "role") == "owner") right = Secondary(Loc.Get("Cal_Role_owner"));
                    else
                    {
                        var role = new ComboBox { ItemsSource = ShareRoles.Append("remove").Select(r => Loc.Get("Cal_Role_" + r)).ToList() };
                        role.SelectedIndex = Array.IndexOf(ShareRoles, Str(m, "role"));
                        AutomationProperties.SetName(role, Str(m, "display_name"));
                        role.SelectionChanged += async (_, _) =>
                        {
                            var remove = role.SelectedIndex == ShareRoles.Length;
                            await Try(bar, a => remove
                                ? a.JsonAsync(HttpMethod.Delete, $"{path}/members/{user}")
                                : a.JsonAsync(HttpMethod.Patch, $"{path}/members/{user}", new { role = ShareRoles[role.SelectedIndex] }));
                            if (remove) await Members();
                        };
                        right = role;
                    }
                    members.Children.Add(Framed(Line(person, right)));
                }
            });
        }

        var add = new AutoSuggestBox { Header = Loc.Get("Cal_AddPerson"), PlaceholderText = Loc.Get("Cal_PeopleHint"), TextMemberPath = "DisplayName", DisplayMemberPath = "DisplayName" };
        var asked = 0;
        add.TextChanged += async (_, e) =>
        {
            if (e.Reason != AutoSuggestionBoxTextChangeReason.UserInput) return;
            var query = add.Text.Trim();
            var turn = ++asked;
            var found = new List<Person>();
            if (query.Length >= 2 && Session.Api is { } api)
                try { found = (await api.SearchPeopleAsync(query)).Where(p => p.Id != Session.UserId).ToList(); }
                catch (ApiException) { }
            if (turn == asked) add.ItemsSource = found;
        };
        add.SuggestionChosen += async (_, e) =>
        {
            if (e.SelectedItem is not Person p) return;
            if (await Try(bar, a => a.JsonAsync(HttpMethod.Post, path + "/members", new { user_id = p.Id, role = "read" })))
            {
                add.Text = "";
                await Members();
                await SyncNow();
            }
        };

        async Task Link(JsonElement? made = null)
        {
            await Try(bar, async api =>
            {
                var state = await api.JsonAsync(HttpMethod.Get, path + "/ics");
                icsBox.Children.Clear();
                if (!state.TryGetProperty("available", out var available) || available.ValueKind != JsonValueKind.True) return;
                icsBox.Children.Add(Section(Loc.Get("Cal_IcsLink")));
                var text = new StackPanel();
                text.Children.Add(new TextBlock { Text = Loc.Get("Cal_IcsFor") });
                text.Children.Add(Secondary(Loc.Get("Cal_IcsWarning")));
                var enabled = state.GetProperty("enabled").ValueKind == JsonValueKind.True;
                var button = new Button { Content = Loc.Get(enabled ? "Cal_IcsRevoke" : "Cal_IcsMake") };
                button.Click += async (_, _) =>
                {
                    if (enabled)
                    {
                        if (await Try(bar, a => a.JsonAsync(HttpMethod.Delete, path + "/ics"))) await Link();
                    }
                    else
                    {
                        JsonElement got = default;
                        if (await Try(bar, async a => got = await a.JsonAsync(HttpMethod.Post, path + "/ics", new { detail = "full" }))) await Link(got);
                    }
                };
                icsBox.Children.Add(Framed(Line(text, button)));
                // the address is shown once, right after it was made
                if (made is { } m && Str(m, "url") is { Length: > 0 } url)
                {
                    var copy = new Button { Content = Loc.Get("Cal_Copy") };
                    copy.Click += (_, _) =>
                    {
                        var data = new DataPackage();
                        data.SetText(url);
                        Clipboard.SetContent(data);
                    };
                    icsBox.Children.Add(Framed(Line(new TextBlock { Text = url, TextWrapping = TextWrapping.Wrap, IsTextSelectionEnabled = true }, copy)));
                }
            });
        }

        into.Children.Add(members);
        into.Children.Add(add);
        into.Children.Add(Secondary(Loc.Get("Cal_RolesHint")));
        into.Children.Add(icsBox);
        await Members();
        await Link();
    }

    private static string Moment(string iso) =>
        DateTimeOffset.TryParse(iso, out var t) ? t.ToLocalTime().ToString("g", Culture) : Loc.Get("Cal_Never");

    private async Task Source(StackPanel into, InfoBar bar, CalendarInfo calendar)
    {
        var rows = new StackPanel { Spacing = 4 };
        into.Children.Add(rows);
        void Fact(string key, string value) => rows.Children.Add(Framed(Line(new TextBlock { Text = Loc.Get(key) }, Secondary(value))));
        Button Action(string key, Func<Task> click)
        {
            var b = new Button { Content = Loc.Get(key) };
            b.Click += async (_, _) => await click();
            rows.Children.Add(b);
            return b;
        }

        if (calendar.Kind == "holidays")
        {
            var region = CalCore.HolidayRegions(Format.Czech ? "cs" : "en").FirstOrDefault(r => r.Code == calendar.HolidayRegion);
            Fact("Cal_Region", region?.Name ?? calendar.HolidayRegion ?? "");
        }
        else if (calendar.Kind == "subscription")
        {
            await Try(bar, async api =>
            {
                var s = await api.JsonAsync(HttpMethod.Get, $"calendars/{calendar.Id}/subscription");
                if (Str(s, "url") is { Length: > 0 } url) rows.Children.Add(Framed(new TextBlock { Text = url, TextWrapping = TextWrapping.Wrap, IsTextSelectionEnabled = true }));
                var every = RefreshChoices.Append(Int(s, "refresh_min")).Where(m => m > 0).Distinct().Order().ToList();
                var box = new ComboBox
                {
                    Header = Loc.Get("Cal_Refresh"), HorizontalAlignment = HorizontalAlignment.Stretch,
                    ItemsSource = every.Select(m => RefreshChoices.Contains(m) ? Loc.Get("Cal_Every_" + m) : Loc.Format("Cal_Minutes", m)).ToList(),
                    SelectedIndex = every.IndexOf(Int(s, "refresh_min")),
                };
                box.SelectionChanged += async (_, _) =>
                    await Try(bar, a => a.JsonAsync(HttpMethod.Patch, $"calendars/{calendar.Id}/subscription", new { refresh_min = every[box.SelectedIndex] }));
                rows.Children.Add(box);
                Fact("Cal_LastSync", Moment(Str(s, "fetched_at")));
                if (Str(s, "error") is { Length: > 0 } error) Fact("Cal_LastError", error);
                Action("Cal_SyncNow", async () =>
                {
                    if (await Try(bar, a => a.JsonAsync(HttpMethod.Post, $"calendars/{calendar.Id}/subscription/refresh"))) await SyncNow();
                });
            });
        }
        else if (calendar.Kind == "caldav")
        {
            await Try(bar, async api =>
            {
                var s = await api.JsonAsync(HttpMethod.Get, $"calendars/{calendar.Id}/caldav");
                Fact("Cal_CalDavAccount", Str(s, "host"));
                Fact("Cal_LastSync", Moment(Str(s, "synced_at")));
                Fact("Cal_Pending", Int(s, "pending").ToString(Culture));
                if (Str(s, "error") is { Length: > 0 } error) Fact("Cal_LastError", error);
                Action("Cal_SyncNow", async () =>
                {
                    if (await Try(bar, a => a.JsonAsync(HttpMethod.Post, $"calendars/{calendar.Id}/caldav/sync"))) await SyncNow();
                });
                var account = Str(s, "account_id");
                var disconnect = new Button { Content = Loc.Get("Cal_Disconnect"), Foreground = Theme("SystemFillColorCriticalBrush") };
                var armed = false;
                disconnect.Click += async (_, _) =>
                {
                    // the second press does it: a dialog cannot open over this one
                    if (!armed)
                    {
                        armed = true;
                        disconnect.Content = Loc.Get("Cal_DisconnectConfirm");
                        return;
                    }
                    if (await Try(bar, a => a.JsonAsync(HttpMethod.Delete, $"calendars/caldav/accounts/{account}")))
                    {
                        rows.Children.Clear();
                        await SyncNow();
                    }
                };
                var text = new StackPanel();
                text.Children.Add(new TextBlock { Text = Loc.Get("Cal_DisconnectTitle") });
                text.Children.Add(Secondary(Loc.Get("Cal_DisconnectText")));
                rows.Children.Add(Framed(Line(text, disconnect)));
            });
        }
    }

    // ---- import ----

    private async Task Import()
    {
        var targets = _data.Writable.Where(c => c.Kind == "local").ToList();
        if (targets.Count == 0 || await PickIcs() is not { } file) return;
        var bar = new InfoBar { IsClosable = false };
        if (new FileInfo(file).Length > 5_000_000)
        {
            await Dialog(Loc.Get("Cal_Import").TrimEnd('…'), Loc.Get("Cal_TooBig"), null).ShowAsync();
            return;
        }
        var ics = await File.ReadAllTextAsync(file);

        var content = new StackPanel { Spacing = 10, Width = 500 };
        content.Children.Add(new TextBox { Header = Loc.Get("Cal_File"), Text = Path.GetFileName(file), IsReadOnly = true });
        var into = new ComboBox { Header = Loc.Get("Cal_Into"), HorizontalAlignment = HorizontalAlignment.Stretch, ItemsSource = targets.Select(c => c.Name).ToList(), SelectedIndex = 0 };
        content.Children.Add(into);
        var preview = new StackPanel { Spacing = 4 };
        content.Children.Add(preview);
        content.Children.Add(bar);
        var dialog = Dialog(Loc.Get("Cal_Import").TrimEnd('…'), new ScrollViewer { Content = content, MaxHeight = 460, Padding = new(0, 0, 12, 0) }, Loc.Get("Cal_ImportButton"));
        dialog.Resources["ContentDialogMaxWidth"] = 600.0;

        async Task Look()
        {
            preview.Children.Clear();
            dialog.IsPrimaryButtonEnabled = false;
            await Try(bar, async api =>
            {
                var got = await api.JsonAsync(HttpMethod.Post, $"calendars/{targets[into.SelectedIndex].Id}/import/preview", new { ics });
                var counts = got.GetProperty("counts");
                var (fresh, changed, same) = (Int(counts, "new"), Int(counts, "changed"), Int(counts, "same"));
                preview.Children.Add(Secondary(Loc.Format("Cal_ImportCounts", fresh, changed, same)));
                foreach (var item in List(got.GetProperty("items")).Where(i => Str(i, "status") != "same").Take(100))
                {
                    var text = new StackPanel();
                    text.Children.Add(new TextBlock { Text = Str(item, "title") is { Length: > 0 } t ? t : Loc.Get("Cal_Untitled") });
                    var start = Str(item, "start");
                    var when = start.Length == 0 ? "" : Wall.IsAllDay(start) ? Wall.Parse(start).ToString("d", Culture) : Wall.Parse(start).ToString("g", Culture);
                    if (Str(item, "rrule").Length > 0) when += ", " + Loc.Get("Cal_RepeatsShort");
                    text.Children.Add(Secondary(when));
                    preview.Children.Add(Framed(Line(text, Secondary(Loc.Get("Cal_Import_" + Str(item, "status"))))));
                }
                preview.Children.Add(Secondary(Loc.Get("Cal_ImportHint")));
                var warnings = List(got.GetProperty("warnings")).Count;
                if (warnings > 0)
                {
                    var warn = Secondary(Loc.Format("Cal_ImportWarnings", warnings));
                    warn.Foreground = Theme("SystemFillColorCriticalBrush");
                    preview.Children.Add(warn);
                }
                dialog.PrimaryButtonText = $"{Loc.Get("Cal_ImportButton")} ({fresh + changed})";
                dialog.IsPrimaryButtonEnabled = fresh + changed > 0;
            });
        }
        into.SelectionChanged += async (_, _) => await Look();
        dialog.Opened += async (_, _) => await Look();
        if (await dialog.ShowAsync() != ContentDialogResult.Primary) return;

        var calendar = targets[into.SelectedIndex].Id;
        var id = "";
        var result = new InfoBar();
        if (!await Try(result, async api => id = Str(await api.JsonAsync(HttpMethod.Post, $"calendars/{calendar}/import", new { ics }), "import_id")))
        {
            await Dialog(Loc.Get("Cal_Import").TrimEnd('…'), result.Message, null).ShowAsync();
            return;
        }
        await SyncNow();
        _undoBar.Message = Loc.Get("Cal_Imported");
        if (id.Length == 0) _undoBar.ActionButton = null;
        else
        {
            var undo = new Button { Content = Loc.Get("Cal_UndoImport") };
            undo.Click += async (_, _) =>
            {
                _undoBar.IsOpen = false;
                if (await Try(result, a => a.JsonAsync(HttpMethod.Post, $"calendars/{calendar}/import/{id}/undo"))) await SyncNow();
            };
            _undoBar.ActionButton = undo;
        }
        _undo = [];
        _undoBar.IsOpen = true;
    }
}
