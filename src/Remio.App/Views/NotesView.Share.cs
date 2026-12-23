using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Remio.Core.Net;
using Remio.Core.Notes;
using Remio_App.Services;
using Windows.ApplicationModel.DataTransfer;

namespace Remio_App.Views;

/// Sharing one note and its public links (design WinOdkaz).
public sealed partial class NotesView
{
    private Button? _share;

    private void BuildShare()
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
        row.Children.Add(new FontIcon { Glyph = "\uE72D", FontSize = 14 });
        row.Children.Add(new TextBlock { Text = Loc.Get("Notes_Share") });
        _share = new Button { Content = row, MinHeight = 32, Background = Clear, BorderThickness = new(0) };
        AutomationProperties.SetAutomationId(_share, "Notes_Share");
        AutomationProperties.SetName(_share, Loc.Get("Notes_Share"));
        _share.Click += async (_, _) => await Share();
        _toolsRight.Children.Insert(1, _share);
    }

    /// Only members of the collection may share a note, and only those who can write in it.
    private bool MayShare => _open is { } note && Store.Tree is { } tree && tree.Node(note.Id) is { } node && tree.Collection(node.CollectionId)?.CanEdit == true;

    private async Task Share()
    {
        if (_open is not { } note || !MayShare || Session.Current.Api is not { } api || Store.Tree?.Node(note.Id) is not { } node) return;
        var people = new StackPanel { Spacing = 6 };
        var links = new StackPanel { Spacing = 6 };
        var problem = new InfoBar { Severity = InfoBarSeverity.Warning, IsClosable = false };
        var closed = false;

        void Fail(string key)
        {
            problem.Message = Loc.Get(key);
            problem.IsOpen = true;
        }
        async Task<bool> Try(Func<Task> work, string key = "Notes_Offline")
        {
            problem.IsOpen = false;
            try { await work(); return true; }
            catch (ApiException) { Fail(key); return false; }
        }

        Grid Person(string name, UIElement right)
        {
            var row = new Grid { ColumnSpacing = 10, MinHeight = 36 };
            row.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
            row.ColumnDefinitions.Add(new());
            row.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
            row.Children.Add(new PersonPicture { DisplayName = name, Width = 28, Height = 28 });
            var label = new TextBlock { Text = name, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
            Grid.SetColumn(label, 1);
            row.Children.Add(label);
            Grid.SetColumn((FrameworkElement)right, 2);
            row.Children.Add(right);
            return row;
        }

        async Task DrawPeople()
        {
            List<NotePerson> members = [], shares = [];
            if (!await Try(async () =>
            {
                members = await api.CollectionMembersAsync(node.CollectionId);
                shares = await api.NoteSharesAsync(note.Id);
            })) return;
            people.Children.Clear();
            foreach (var m in members)
            {
                var name = m.UserId == Session.Current.UserId ? Loc.Format("Notes_You", m.DisplayName) : m.DisplayName;
                var role = Faint(Loc.Get("Notes_Role_" + m.Role));
                role.VerticalAlignment = VerticalAlignment.Center;
                people.Children.Add(Person(name, role));
            }
            foreach (var s in shares)
            {
                var roles = new ComboBox { MinWidth = 120 };
                foreach (var key in new[] { "Notes_Role_editor", "Notes_Role_viewer", "Notes_Unshare" }) roles.Items.Add(Loc.Get(key));
                roles.SelectedIndex = s.Role == "editor" ? 0 : 1;
                AutomationProperties.SetName(roles, s.DisplayName);
                roles.SelectionChanged += async (_, _) =>
                {
                    var chosen = roles.SelectedIndex;
                    await Try(() => chosen == 2 ? api.RemoveNoteShareAsync(note.Id, s.UserId) : api.SetNoteShareAsync(note.Id, s.UserId, chosen == 0 ? "editor" : "viewer"));
                    await DrawPeople();
                };
                people.Children.Add(Person(s.DisplayName, roles));
            }
        }

        async Task DrawLinks()
        {
            List<NoteLink> made = [];
            if (!await Try(async () => made = await api.NoteLinksAsync(note.Id))) return;
            links.Children.Clear();
            foreach (var link in made)
            {
                var about = new List<string>
                {
                    NoteTree.Time(link.CreatedAt) is { } c ? Loc.Format("Notes_LinkMade", Format.Date(DateOnly.FromDateTime(c.ToLocalTime().Date), true)) : "",
                };
                if (link.HasPassword) about.Add(Loc.Get("Notes_LinkPassword").ToLower(Culture));
                if (NoteTree.Time(link.ExpiresAt) is { } e) about.Add(Loc.Format("Notes_LinkUntil", Format.Date(DateOnly.FromDateTime(e.ToLocalTime().Date), true)));
                var row = new Grid { ColumnSpacing = 10 };
                row.ColumnDefinitions.Add(new());
                row.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
                var text = Faint(string.Join(" · ", about));
                text.VerticalAlignment = VerticalAlignment.Center;
                row.Children.Add(text);
                var revoke = new HyperlinkButton { Content = Loc.Get("Notes_LinkRevoke") };
                revoke.Click += async (_, _) =>
                {
                    await Try(() => api.RevokeNoteLinkAsync(link.Id));
                    await DrawLinks();
                };
                Grid.SetColumn(revoke, 1);
                row.Children.Add(revoke);
                links.Children.Add(row);
            }
        }

        var add = new AutoSuggestBox { PlaceholderText = Loc.Get("Notes_PersonHint"), Header = Loc.Get("Notes_AddPerson"), DisplayMemberPath = "DisplayName" };
        AutomationProperties.SetAutomationId(add, "SharePerson");
        var asked = 0;
        add.TextChanged += async (_, args) =>
        {
            if (args.Reason != AutoSuggestionBoxTextChangeReason.UserInput) return;
            var query = add.Text.Trim();
            var mine = ++asked;
            if (query.Length < 2) { add.ItemsSource = null; return; }
            await Task.Delay(250);
            if (mine != asked) return;
            await Try(async () =>
            {
                var found = await api.SearchPeopleAsync(query);
                if (mine == asked) add.ItemsSource = found;
            });
        };
        add.SuggestionChosen += async (_, args) =>
        {
            if (args.SelectedItem is not Person person) return;
            if (await Try(() => api.SetNoteShareAsync(note.Id, person.Id, "editor"), "Notes_ShareFailed")) await DrawPeople();
            add.Text = "";
            add.ItemsSource = null;
        };

        var password = new PasswordBox { Header = Loc.Get("Notes_LinkPassword"), PlaceholderText = Loc.Get("Notes_NoPassword"), MaxLength = 200 };
        var expiry = new ComboBox { Header = Loc.Get("Notes_LinkExpiry"), HorizontalAlignment = HorizontalAlignment.Stretch };
        int[] days = [0, 1, 7, 30];
        foreach (var d in days) expiry.Items.Add(d == 0 ? Loc.Get("Notes_Never") : Plural("Notes_Days", d));
        expiry.SelectedIndex = 0;
        var copy = new Button { Content = Loc.Get("Notes_LinkCopy") };
        AutomationProperties.SetAutomationId(copy, "CopyLink");
        copy.Click += async (_, _) =>
        {
            if (password.Password.Length is > 0 and < 8) { Fail("Notes_PasswordShort"); return; }
            copy.IsEnabled = false;
            DateTimeOffset? until = days[expiry.SelectedIndex] is > 0 and var n ? DateTimeOffset.UtcNow.AddDays(n) : null;
            await Try(async () =>
            {
                var link = await api.CreateNoteLinkAsync(note.Id, password.Password.Length > 0 ? password.Password : null, until);
                CopyPrivately(new Uri(api.Server, link.Path).ToString());
                copy.Content = Loc.Get("Notes_LinkCopied");
            }, "Notes_LinkFailed");
            copy.IsEnabled = true;
            if (!closed) await DrawLinks();
        };

        var panel = new StackPanel
        {
            Spacing = 10, Width = 420,
            Children =
            {
                problem, add, people,
                new TextBlock { Text = Loc.Get("Notes_PublicLink"), FontWeight = FontWeights.SemiBold, Margin = new(0, 12, 0, 0) },
                Faint(Loc.Get("Notes_PublicLead")), password, expiry, links, copy, Faint(Loc.Get("Notes_LinkOnce")),
            },
        };
        var dialog = new ContentDialog
        {
            XamlRoot = XamlRoot, Title = Loc.Get("Notes_ShareTitle"), RequestedTheme = ActualTheme, CloseButtonText = Loc.Get("Notes_Done"),
            Content = new ScrollViewer { Content = panel },
        };
        _ = DrawPeople();
        _ = DrawLinks();
        await dialog.ShowAsync();
        closed = true;
    }

    private static Microsoft.UI.Dispatching.DispatcherQueueTimer? _forget;

    /// The address stays out of the clipboard history and other devices, and leaves the clipboard after ten minutes.
    private void CopyPrivately(string text)
    {
        var package = new DataPackage();
        package.SetText(text);
        Clipboard.SetContentWithOptions(package, new ClipboardContentOptions { IsAllowedInHistory = false, IsRoamable = false });
        _forget?.Stop();
        _forget = DispatcherQueue.CreateTimer();
        _forget.Interval = TimeSpan.FromMinutes(10);
        _forget.IsRepeating = false;
        _forget.Tick += async (_, _) =>
        {
            var content = Clipboard.GetContent();
            // only what is still ours: something else may have been copied since
            if (content.Contains(StandardDataFormats.Text) && await content.GetTextAsync() == text) Clipboard.Clear();
        };
        _forget.Start();
    }
}
