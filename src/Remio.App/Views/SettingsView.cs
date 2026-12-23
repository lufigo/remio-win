using System.Globalization;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.Windows.Storage.Pickers;
using Remio.Core.Net;
using Remio.Core.Sync;
using Remio.Core.Tasks;
using Remio_App.Services;
using Windows.ApplicationModel.DataTransfer;
using Windows.System;

namespace Remio_App.Views;

/// Settings (design WinNastaveni*): sections on the left, cards on the right.
public sealed partial class SettingsView : UserControl
{
    private static readonly (string Key, string Glyph)[] Sections =
        [("Settings_General", "\uE713"), ("Settings_Account", "\uE77B"), ("Settings_Reminders", "\uEA8F"), ("Settings_Sync", "\uE8EE"), ("Settings_CalendarApps", "\uE787")];

    private readonly ListView _nav = new() { SelectionMode = ListViewSelectionMode.Single };
    private readonly StackPanel _page = new() { MaxWidth = 780, HorizontalAlignment = HorizontalAlignment.Left, Padding = new(40, 20, 40, 24), Spacing = 4 };
    private readonly InfoBar _notice = new() { Margin = new(0, 8, 0, 0) };
    private static Session Session => Session.Current;

    public Func<Task>? SignOut { get; set; }

    public SettingsView()
    {
        foreach (var (key, glyph) in Sections)
        {
            var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 12 };
            row.Children.Add(new FontIcon { Glyph = glyph, FontSize = 14 });
            row.Children.Add(new TextBlock { Text = Loc.Get(key) });
            var item = new ListViewItem { Content = row, Tag = key };
            AutomationProperties.SetAutomationId(item, key);
            AutomationProperties.SetName(item, Loc.Get(key));
            _nav.Items.Add(item);
        }
        _nav.SelectedIndex = 0;
        _nav.SelectionChanged += (_, _) => Draw();
        var side = new StackPanel { Spacing = 8, Padding = new(4, 8, 8, 8) };
        side.Children.Add(new TextBlock { Text = Loc.Get("Settings_Title"), FontSize = 18, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, Margin = new(10, 0, 0, 4) });
        side.Children.Add(_nav);

        var content = new Grid
        {
            Background = (Brush)Application.Current.Resources["LayerFillColorDefaultBrush"],
            CornerRadius = new(8, 0, 0, 0), Children = { new ScrollViewer { Content = _page } },
        };
        var grid = new Grid();
        grid.ColumnDefinitions.Add(new() { Width = new GridLength(256) });
        grid.ColumnDefinitions.Add(new());
        Grid.SetColumn(content, 1);
        grid.Children.Add(side);
        grid.Children.Add(content);
        Content = grid;
        Unloaded += (_, _) => { if (Session.Sync is { } s) s.StateChanged -= OnSync; };
    }

    public void Open()
    {
        if (Session.Sync is { } s)
        {
            s.StateChanged -= OnSync;
            s.StateChanged += OnSync;
        }
        Draw();
    }

    private void OnSync(SyncState state) => DispatcherQueue.TryEnqueue(() =>
    {
        if (Visibility == Visibility.Visible && Section == "Settings_Sync") Draw();
    });

    private string Section => (string)((ListViewItem)_nav.SelectedItem).Tag;

    private void Draw()
    {
        _page.Children.Clear();
        _notice.IsOpen = false;
        _page.Children.Add(new TextBlock { Text = Loc.Get(Section), FontSize = 28, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold });
        switch (Section)
        {
            case "Settings_General": General(); break;
            case "Settings_Account": Account(); break;
            case "Settings_Reminders": Remindering(); break;
            case "Settings_CalendarApps": CalendarApps(); break;
            default: Syncing(); break;
        }
        _page.Children.Add(_notice);
    }

    private void Header(string key) =>
        _page.Children.Add(new TextBlock { Text = Loc.Get(key), FontSize = 12, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, Margin = new(0, 14, 0, 4) });

    private void Card(string glyph, string title, string sub, params FrameworkElement[] controls)
    {
        var grid = new Grid { ColumnSpacing = 14, MinHeight = 40 };
        grid.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new());
        grid.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
        grid.Children.Add(new FontIcon { Glyph = glyph, FontSize = 16 });
        var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        text.Children.Add(new TextBlock { Text = title, TextWrapping = TextWrapping.Wrap });
        if (sub.Length > 0)
            text.Children.Add(new TextBlock { Text = sub, FontSize = 12, TextWrapping = TextWrapping.Wrap, Foreground = (Brush)Application.Current.Resources["TextFillColorSecondaryBrush"] });
        Grid.SetColumn(text, 1);
        grid.Children.Add(text);
        var right = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, VerticalAlignment = VerticalAlignment.Center };
        foreach (var c in controls) right.Children.Add(c);
        Grid.SetColumn(right, 2);
        grid.Children.Add(right);
        _page.Children.Add(new Border
        {
            Child = grid, Padding = new(16, 12, 16, 12), CornerRadius = new(6), BorderThickness = new(1), MinWidth = 560,
            Background = (Brush)Application.Current.Resources["CardBackgroundFillColorDefaultBrush"],
            BorderBrush = (Brush)Application.Current.Resources["CardStrokeColorDefaultBrush"],
        });
    }

    private static Button Action(string key, string id, Func<Task> work)
    {
        var button = new Button { Content = Loc.Get(key) };
        AutomationProperties.SetAutomationId(button, id);
        button.Click += async (_, _) => await work();
        return button;
    }

    private static ComboBox Choice(string id, IEnumerable<string> items, int selected, Action<int> chosen)
    {
        var box = new ComboBox { ItemsSource = items.ToList(), SelectedIndex = selected, MinWidth = 140 };
        AutomationProperties.SetAutomationId(box, id);
        box.SelectionChanged += (_, _) => { if (box.SelectedIndex >= 0) chosen(box.SelectedIndex); };
        return box;
    }

    private void Note(string key, InfoBarSeverity severity)
    {
        _notice.Message = Loc.Get(key);
        _notice.Severity = severity;
        _notice.IsOpen = true;
    }

    private void General()
    {
        var lists = new Library(Session.Database.Records(), Day.Format(DateOnly.FromDateTime(DateTime.Now))).Lists;
        Header("Settings_QuickHeader");
        var current = Math.Max(0, lists.ToList().FindIndex(l => l.Id == Prefs.DefaultList));
        Card("\uE8FD", Loc.Get("Settings_DefaultList"), Loc.Get("Settings_DefaultListSub"),
            Choice("DefaultList", lists.Select(l => l.Name), lists.Count > 0 ? current : -1, i => Prefs.DefaultList = lists[i].Id));
        Card("\uE946", Loc.Format("Settings_About", Session.Version), "");
    }

    private void Account()
    {
        var name = Session.Database.GetMeta("user_name") ?? "";
        var email = Session.Database.GetMeta("user_email") ?? "";
        Header("Settings_Profile");
        Card("\uE77B", name, $"{email} · {Session.Server?.Authority}", Action("Settings_Rename", "Rename", Rename));
        Card("\uE72E", Loc.Get("Settings_Password"), Loc.Get("Settings_PasswordSub"), Action("Settings_ChangePassword", "ChangePassword", ChangePassword));
        Header("Settings_Session");
        Card("\uE711", Loc.Get("Dialog_SignOut"), Loc.Get("Settings_SignOutSub"), Action("Dialog_SignOut", "SettingsSignOut", () => SignOut!()));
        Header("Settings_Danger");
        var delete = Action("Settings_Delete", "DeleteAccount", DeleteAccount);
        delete.Foreground = (Brush)Application.Current.Resources["SystemFillColorCriticalBrush"];
        Card("\uE74D", Loc.Get("Settings_Delete"), Loc.Get("Settings_DeleteSub"), delete);
    }

    private async Task<bool> Ask(string titleKey, string actionKey, FrameworkElement content) => await new ContentDialog
    {
        XamlRoot = XamlRoot, Title = Loc.Get(titleKey), Content = content, PrimaryButtonText = Loc.Get(actionKey),
        CloseButtonText = Loc.Get("Dialog_Cancel"), DefaultButton = ContentDialogButton.Close, RequestedTheme = ActualTheme,
    }.ShowAsync() == ContentDialogResult.Primary;

    private async Task Try(Func<Task> work)
    {
        try { await work(); }
        catch (ApiException e)
        {
            Note(e.Failure == ApiFailure.Network ? "Settings_Offline" : e.Code == "wrong_password" ? "Settings_WrongPassword"
                : e.Code == "validation" ? "Err_validation" : "Share_Failed", InfoBarSeverity.Error);
        }
    }

    private async Task Rename()
    {
        var box = new TextBox { Header = Loc.Get("Settings_Name"), Text = Session.Database.GetMeta("user_name") ?? "", Width = 320 };
        AutomationProperties.SetAutomationId(box, "NewName");
        if (!await Ask("Settings_Rename", "Dialog_Save", box) || box.Text.Trim().Length == 0) return;
        await Try(async () => { Session.Keep(await Session.Api!.RenameAsync(box.Text.Trim())); Draw(); });
    }

    private async Task ChangePassword()
    {
        var current = new PasswordBox { Header = Loc.Get("Settings_Current") };
        var next = new PasswordBox { Header = Loc.Get("Settings_New") };
        AutomationProperties.SetAutomationId(current, "CurrentPassword");
        AutomationProperties.SetAutomationId(next, "NewPassword");
        var panel = new StackPanel { Spacing = 12, Width = 320, Children = { current, next } };
        if (!await Ask("Settings_ChangePassword", "Dialog_Save", panel)) return;
        await Try(async () =>
        {
            await Session.Api!.ChangePasswordAsync(current.Password, next.Password);
            Note("Settings_PasswordDone", InfoBarSeverity.Success);
        });
    }

    private async Task DeleteAccount()
    {
        var password = new PasswordBox { Header = Loc.Get("Settings_Password") };
        AutomationProperties.SetAutomationId(password, "DeletePassword");
        var panel = new StackPanel
        {
            Spacing = 12, Width = 360,
            Children = { new TextBlock { Text = Loc.Get("Settings_DeleteText"), TextWrapping = TextWrapping.Wrap }, password },
        };
        if (!await Ask("Settings_Delete", "Settings_Delete", panel)) return;
        await Try(async () =>
        {
            await Session.Api!.DeleteAccountAsync(password.Password);
            await SignOut_();
        });
    }

    /// After the account is gone there is nothing to confirm.
    private async Task SignOut_()
    {
        await Session.SignOutAsync();
        App.Window.ShowLogin();
    }

    private void Remindering()
    {
        Header("Settings_Notifications");
        Card("\uEA8F", Loc.Get("Settings_WindowsNotifications"), Loc.Get(Reminders.Allowed ? "Settings_Allowed" : "Settings_Blocked"),
            Action("Settings_OpenWindows", "OpenNotifications", async () => await Launcher.LaunchUriAsync(new Uri("ms-settings:notifications"))));
        Card("\uE823", Loc.Get("Settings_Sound"), Loc.Get("Settings_SoundSub"),
            Choice("Sound", Enumerable.Range(1, 10).Select(i => Loc.Format("Settings_SoundName", i)), Prefs.Sound - 1, i => { Prefs.Sound = i + 1; Session.Replan(); }),
            Action("Settings_Play", "PlaySound", () => { Reminders.Test(); return Task.CompletedTask; }));
        Header("Settings_Defaults");
        var times = Enumerable.Range(10, 19).Select(i => new TimeOnly(i / 2, i % 2 * 30)).ToList(); // 5:00 to 14:00
        Card("\uE787", Loc.Get("Settings_AllDay"), Loc.Get("Settings_AllDaySub"),
            Choice("AllDay", times.Select(t => t.ToString("H:mm", CultureInfo.InvariantCulture)), times.IndexOf(Prefs.AllDay),
                i => { Prefs.AllDay = times[i]; Session.Replan(); }));
        int[] snooze = [5, 10, 30, 60];
        Card("\uE8EE", Loc.Get("Settings_Snooze"), Loc.Get("Settings_SnoozeSub"),
            Choice("Snooze", snooze.Select(m => Loc.Get("Snooze_" + m)), Array.IndexOf(snooze, Prefs.Snooze),
                i => { Prefs.Snooze = snooze[i]; Session.Replan(); }));
    }

    private void Syncing()
    {
        var state = Session.Sync?.State ?? new(SyncStatus.Idle);
        var last = Session.LastSync is { } t
            ? Loc.Format("Settings_LastSync", $"{Format.Date(DateOnly.FromDateTime(t), t.Year != DateTime.Now.Year)} {t.ToString("H:mm", CultureInfo.InvariantCulture)}")
            : Loc.Get("Settings_Never");
        var pending = Session.Database.Pending;
        if (pending > 0) last += " · " + Loc.Format("Settings_Pending", pending);
        Header("Settings_State");
        Card("\uE8EE", Loc.Get(state.Status switch
        {
            SyncStatus.Syncing => "Sync_Syncing", SyncStatus.Offline => "Sync_Offline", SyncStatus.Failed => "Sync_Failed",
            SyncStatus.AuthRequired => "Sync_Auth", _ => "Sync_Idle",
        }), last, Action("Settings_SyncNow", "SyncNow", () => Session.Sync?.SyncAsync() ?? Task.CompletedTask));
        Header("Settings_Server");
        Card("\uE71B", Session.Server?.Authority ?? "", Loc.Get("Settings_ServerSub"), Action("Settings_Copy", "CopyServer", () =>
        {
            var data = new DataPackage();
            data.SetText(Session.Server?.ToString() ?? "");
            Clipboard.SetContent(data);
            return Task.CompletedTask;
        }));
        Card("\uE9D9", Loc.Get("Settings_Diagnostics"), Loc.Get("Settings_DiagnosticsSub"), Action("Settings_SaveLog", "SaveLog", async () =>
        {
            var picker = new FileSavePicker(XamlRoot.ContentIslandEnvironment.AppWindowId) { SuggestedFileName = "remio-sync" };
            picker.FileTypeChoices.Add("Log", [".log"]);
            if (await picker.PickSaveFileAsync() is { } file && File.Exists(Session.Log)) File.Copy(Session.Log, file.Path, true);
        }));
    }
}
