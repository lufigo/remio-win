using System.Text.Json;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Remio.Core.Net;
using Remio_App.Services;
using Windows.ApplicationModel.DataTransfer;

namespace Remio_App.Views;

/// App passwords for other calendar apps (design WinNastaveniKalendare, D-106).
public sealed partial class SettingsView
{
    private async void CalendarApps()
    {
        _page.Children.Add(new TextBlock { Text = Loc.Get("Apps_Lead"), FontSize = 12 });
        var into = new StackPanel { Spacing = 4 };
        _page.Children.Add(into);
        await DrawApps(into, null);
    }

    private async Task DrawApps(StackPanel into, (string User, string Password)? made)
    {
        if (Session.Api is not { } api) return;
        JsonElement got;
        try { got = await api.JsonAsync(HttpMethod.Get, "me/app-passwords"); }
        catch (ApiException e)
        {
            Say(e.Failure == ApiFailure.Network ? Loc.Get("Cal_NeedsServer") : Loc.Format("Cal_Refused", e.Code));
            return;
        }
        if (Section != "Settings_CalendarApps") return;
        into.Children.Clear();
        if (got.GetProperty("enabled").ValueKind != JsonValueKind.True)
        {
            into.Children.Add(new TextBlock { Text = Loc.Get("Apps_Disabled"), Margin = new(0, 12, 0, 0), TextWrapping = TextWrapping.Wrap });
            return;
        }

        Button Copy(string text)
        {
            var button = new Button { Content = Loc.Get("Cal_Copy") };
            button.Click += (_, _) =>
            {
                var data = new DataPackage();
                data.SetText(text);
                Clipboard.SetContent(data);
            };
            return button;
        }
        var url = got.GetProperty("server_url").GetString()!;
        var user = got.GetProperty("username").GetString()!;
        AppHeader(into, "Apps_Server");
        AppCard(into, url, Loc.Get("Apps_ServerHint"), Copy(url));
        AppCard(into, user, Loc.Get("Apps_User"), Copy(user));

        AppHeader(into, "Apps_Passwords");
        if (made is { } m)
            AppCard(into, m.Password, Loc.Get("Apps_Once"), Copy(m.Password));
        foreach (var item in got.GetProperty("items").EnumerateArray())
        {
            var id = item.GetProperty("id").GetString()!;
            var name = item.GetProperty("name").GetString() ?? "";
            string Day(string field) => item.TryGetProperty(field, out var v) && v.ValueKind == JsonValueKind.String
                && DateTimeOffset.TryParse(v.GetString(), out var t) ? t.ToLocalTime().ToString("d") : "";
            var used = Day("last_used_at");
            var revoke = new Button { Content = Loc.Get("Apps_Revoke") };
            revoke.Click += async (_, _) =>
            {
                var ask = new ContentDialog
                {
                    XamlRoot = XamlRoot, Title = Loc.Get("Apps_Revoke"), Content = Loc.Format("Apps_RevokeText", name),
                    PrimaryButtonText = Loc.Get("Apps_Revoke"), CloseButtonText = Loc.Get("Dialog_Cancel"), RequestedTheme = ActualTheme,
                };
                if (await ask.ShowAsync() != ContentDialogResult.Primary) return;
                try { await api.JsonAsync(HttpMethod.Delete, "me/app-passwords/" + id); }
                catch (ApiException e) { Say(Loc.Format("Cal_Refused", e.Code)); }
                await DrawApps(into, null);
            };
            AppCard(into, name, used.Length > 0 ? Loc.Format("Apps_Used", used) : Loc.Format("Apps_Created", Day("created_at")), revoke);
        }

        var add = new Button { Content = Loc.Get("Apps_New"), Style = (Style)Application.Current.Resources["AccentButtonStyle"], Margin = new(0, 8, 0, 0) };
        add.Click += async (_, _) =>
        {
            var name = new TextBox { Header = Loc.Get("Apps_Name"), MaxLength = 100 };
            var ask = new ContentDialog
            {
                XamlRoot = XamlRoot, Title = Loc.Get("Apps_New"), Content = name, PrimaryButtonText = Loc.Get("Cal_Create"),
                CloseButtonText = Loc.Get("Dialog_Cancel"), DefaultButton = ContentDialogButton.Primary, RequestedTheme = ActualTheme,
            };
            if (await ask.ShowAsync() != ContentDialogResult.Primary || name.Text.Trim().Length == 0) return;
            try
            {
                var created = await api.JsonAsync(HttpMethod.Post, "me/app-passwords", new { name = name.Text.Trim() });
                await DrawApps(into, (created.GetProperty("username").GetString()!, created.GetProperty("password").GetString()!));
            }
            catch (ApiException e) { Say(Loc.Format("Cal_Refused", e.Code)); }
        };
        into.Children.Add(add);
    }

    private void Say(string text)
    {
        _notice.Severity = InfoBarSeverity.Error;
        _notice.Message = text;
        _notice.IsOpen = true;
    }

    private static void AppHeader(StackPanel into, string key) =>
        into.Children.Add(new TextBlock { Text = Loc.Get(key), FontSize = 12, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, Margin = new(0, 14, 0, 4) });

    /// Like Card, but into a panel that is drawn again after the server answered.
    private void AppCard(StackPanel into, string title, string sub, Button button)
    {
        Card("\uE787", title, sub, button);
        var card = _page.Children[^1];
        _page.Children.RemoveAt(_page.Children.Count - 1);
        into.Children.Add(card);
    }
}
