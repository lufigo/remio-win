using System.Text.Json.Nodes;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Remio.Core.Net;
using Remio.Core.Notes;
using Remio.Core.Sync;
using Remio_App.Services;

namespace Remio_App.Views;

/// The panel beside the note (design WinPoznamky and WinKomentare): properties, comments, links here.
public sealed partial class NotesView
{
    private readonly StackPanel _info = new() { Padding = new(16, 12, 16, 16), Spacing = 8 };
    private readonly Border _infoPane = new() { Width = 280, Visibility = Visibility.Collapsed };
    private bool _infoOpen = true, _commentsOpen, _resolvedOpen;
    private NoteInfo? _facts;
    private List<NoteComment> _comments = [];
    private List<NotePerson> _people = [];
    private string? _factsOf, _quote;
    /// What was being written under a thread ("" = a new one), kept while the panel is drawn again.
    private readonly Dictionary<string, string> _drafts = [];

    private JsonObject PropValues() => _open?.Doc.ReadMap(Props.Map) ?? [];

    // when the note was changed and its history, always at the bottom of the pane (design WinPoznamky)
    private readonly RichTextBlock _foot = new() { FontSize = 12, Margin = new(16, 8, 16, 12), IsTextSelectionEnabled = false };

    private Grid BuildInfoPane()
    {
        _infoPane.BorderBrush = Theme("DividerStrokeColorDefaultBrush");
        _infoPane.BorderThickness = new(1, 0, 0, 0);
        _infoPane.Background = Theme("LayerFillColorDefaultBrush");
        var pane = new Grid();
        pane.RowDefinitions.Add(new());
        pane.RowDefinitions.Add(new() { Height = GridLength.Auto });
        pane.Children.Add(new ScrollViewer { Content = _info });
        Grid.SetRow(_foot, 1);
        pane.Children.Add(_foot);
        _infoPane.Child = pane;
        return new Grid { Children = { _infoPane } };
    }

    /// Properties, comments and people of the open note from the server; without it the panel keeps what it has.
    private async Task LoadAround()
    {
        if (_open is not { } note || Session.Current.Api is not { } api) return;
        var id = note.Id;
        try
        {
            var facts = await api.NoteInfoAsync(id);
            var comments = await api.NoteCommentsAsync(id);
            if (_open?.Id != id) return;
            (_facts, _comments, _factsOf) = (facts, comments, id);
        }
        catch (ApiException) { return; }
        try
        {
            var collection = Store.Tree?.Node(id)?.CollectionId;
            _people = collection is null ? [] : await api.CollectionMembersAsync(collection);
        }
        catch (ApiException) { _people = []; }
        if (_open?.Id != id) return;
        DrawInfo();
        Render(force: false);
    }

    private void ForgetAround()
    {
        (_facts, _factsOf, _comments, _people, _quote, _commentsOpen, _resolvedOpen) = (null, null, [], [], null, false, false);
        _drafts.Clear();
        DrawInfo();
    }

    private void DrawInfo()
    {
        _info.Children.Clear();
        _foot.Blocks.Clear();
        _infoPane.Visibility = _infoOpen && _open is not null ? Visibility.Visible : Visibility.Collapsed;
        if (_open is null || !_infoOpen) return;
        if (_commentsOpen) DrawComments();
        else DrawFacts();
    }

    private static TextBlock Heading(string text) => new() { Text = text, FontSize = 12, FontWeight = FontWeights.SemiBold, Margin = new(0, 8, 0, 0) };

    private static TextBlock Faint(string text) => new()
    {
        Text = text, FontSize = 12, TextWrapping = TextWrapping.Wrap, Foreground = Theme("TextFillColorSecondaryBrush"),
    };

    private static Border Card(UIElement child, Thickness padding = default) => new()
    {
        Child = child, Padding = padding, CornerRadius = new(6), Background = Theme("CardBackgroundFillColorDefaultBrush"),
        BorderBrush = Theme("CardStrokeColorDefaultBrush"), BorderThickness = new(1),
    };

    private static Button CardRow(string glyph, string text, UIElement? value, string id)
    {
        var row = new Grid { ColumnSpacing = 10 };
        foreach (var width in new[] { GridLength.Auto, new GridLength(1, GridUnitType.Star), GridLength.Auto })
            row.ColumnDefinitions.Add(new() { Width = width });
        row.Children.Add(new FontIcon { Glyph = glyph, FontSize = 14 });
        var label = new TextBlock { Text = text, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center };
        Grid.SetColumn(label, 1);
        row.Children.Add(label);
        if (value is not null)
        {
            Grid.SetColumn((FrameworkElement)value, 2);
            row.Children.Add(value);
        }
        var button = new Button
        {
            Content = row, HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Stretch,
            Background = Clear, BorderThickness = new(0), MinHeight = 36, Padding = new(12, 6, 12, 6),
        };
        AutomationProperties.SetAutomationId(button, id);
        AutomationProperties.SetName(button, text);
        return button;
    }

    private static Border Pill(string text) => new()
    {
        CornerRadius = new(4), Padding = new(8, 2, 8, 2), Background = Theme("SubtleFillColorSecondaryBrush"),
        Child = new TextBlock { Text = text, FontSize = 12, TextTrimming = TextTrimming.CharacterEllipsis, MaxWidth = 130 },
    };

    private static string Glyph(string type) => type switch
    {
        "text" => "\uE8D2", "number" => "\uE8EF", "date" => "\uE787", "checkbox" => "\uE73A", "select" => "\uE7C1",
        "multi" => "\uE8EC", "url" => "\uE71B", "user" => "\uE77B", _ => "\uE8A5",
    };

    private string Shown(PropDef d, JsonNode? value) => d.Type switch
    {
        "number" => Props.Number(value)?.ToString(Culture) ?? "",
        "date" => Props.Date(value) is { } day ? Format.Date(day, true) : "",
        "multi" => string.Join(", ", Props.Many(value)),
        "user" => _people.FirstOrDefault(p => p.UserId == Props.Text(value))?.DisplayName ?? "",
        "note" => Store.Tree?.Node(Props.Text(value)) is { } n ? Named(n.Title) : "",
        _ => Props.Text(value),
    };

    /// The short labels under the date of a note: its choices and dates.
    private List<string> Chips()
    {
        var chips = new List<string>();
        if (_facts is null || _factsOf != _open?.Id) return chips;
        var values = PropValues();
        foreach (var d in Props.Shown(_facts.Properties, values))
        {
            var value = values[d.Id];
            if (d.Type == "select" && Props.Text(value) is { Length: > 0 } one) chips.Add(one);
            else if (d.Type == "multi") chips.AddRange(Props.Many(value));
            else if (d.Type == "date" && Props.Date(value) is { } day) chips.Add(d.Name + " " + Format.Date(day, day.Year != DateTime.Today.Year));
        }
        return chips;
    }

    private void DrawFacts()
    {
        _info.Children.Add(new TextBlock { Text = Loc.Get("Notes_Info"), FontWeight = FontWeights.SemiBold });
        if (_facts is null) return;
        var values = PropValues();

        _info.Children.Add(Heading(Loc.Get("Notes_Properties")));
        var rows = new StackPanel();
        foreach (var d in Props.Shown(_facts.Properties, values))
        {
            UIElement value = d.Type == "checkbox" ? new FontIcon { Glyph = Props.Checked(values[d.Id]) ? "\uE73D" : "\uE739", FontSize = 14 }
                : d.Type == "select" && Shown(d, values[d.Id]) is { Length: > 0 } pill ? Pill(pill)
                : new TextBlock { Text = Shown(d, values[d.Id]), MaxWidth = 130, TextTrimming = TextTrimming.CharacterEllipsis };
            var row = CardRow(Glyph(d.Type), d.Name, value, "Prop_" + d.Name);
            row.IsEnabled = CanWrite;
            row.Click += (_, _) => EditProperty(d, row);
            rows.Children.Add(row);
        }
        if (CanWrite)
        {
            var add = CardRow("\uE710", Loc.Get("Notes_AddProperty"), null, "AddProperty");
            add.Click += (_, _) => AddProperty(add);
            rows.Children.Add(add);
        }
        _info.Children.Add(Card(rows));

        var open = _comments.Count(c => NoteThread.Of(_comments).Any(t => !t.Resolved && (t.Root.Id == c.Id || t.Root.Id == c.ParentId)));
        _info.Children.Add(Heading(Loc.Format("Notes_CommentsCount", open)));
        var first = NoteThread.Of(_comments).FirstOrDefault(t => !t.Resolved);
        var summary = new StackPanel { Spacing = 2 };
        if (first is null) summary.Children.Add(new TextBlock { Text = Loc.Get("Notes_AddComment") });
        else
        {
            summary.Children.Add(Byline(first.Root));
            summary.Children.Add(new TextBlock { Text = first.Root.Body, TextWrapping = TextWrapping.Wrap, MaxLines = 3, TextTrimming = TextTrimming.CharacterEllipsis });
            if (first.Replies.Count > 0) summary.Children.Add(Faint(Plural("Notes_Replies", first.Replies.Count)));
        }
        var comments = new Button
        {
            Content = summary, HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Left,
            Padding = new(12, 10, 12, 10), Background = Theme("CardBackgroundFillColorDefaultBrush"),
        };
        AutomationProperties.SetAutomationId(comments, "OpenComments");
        AutomationProperties.SetName(comments, Loc.Get("Notes_Comments"));
        comments.Click += (_, _) => { _commentsOpen = true; DrawInfo(); };
        _info.Children.Add(comments);

        if (_facts.Backlinks.Count > 0)
        {
            _info.Children.Add(Heading(Loc.Get("Notes_Backlinks")));
            var links = new StackPanel();
            foreach (var link in _facts.Backlinks)
            {
                var row = CardRow("\uE8A5", Named(link.Title), null, "Backlink_" + link.Id);
                row.Click += (_, _) => Show(link.Id);
                links.Children.Add(row);
            }
            _info.Children.Add(Card(links));
        }

        var changed = NoteTree.Time(_facts.UpdatedAt) is { } at ? at.ToLocalTime() : (DateTimeOffset?)null;
        if (changed is { } when)
        {
            var day = when.Date == DateTime.Today ? Loc.Get("Date_Today").ToLower(Culture) : Format.Date(DateOnly.FromDateTime(when.Date), when.Year != DateTime.Today.Year);
            var line = new Microsoft.UI.Xaml.Documents.Paragraph { Foreground = Theme("TextFillColorSecondaryBrush") };
            line.Inlines.Add(new Microsoft.UI.Xaml.Documents.Run { Text = Loc.Format("Notes_Edited", day, when.ToString("H:mm", Culture), _facts.Words) });
            if (_open is { } shown && Store.Tree?.CanEdit(shown.Id) == true)
            {
                var history = new Microsoft.UI.Xaml.Documents.Hyperlink { UnderlineStyle = Microsoft.UI.Xaml.Documents.UnderlineStyle.None };
                history.Inlines.Add(new Microsoft.UI.Xaml.Documents.Run { Text = Loc.Get("Notes_History") });
                AutomationProperties.SetAutomationId(history, "Notes_HistoryLink");
                history.Click += async (_, _) => await History();
                line.Inlines.Add(new Microsoft.UI.Xaml.Documents.Run { Text = " · " });
                line.Inlines.Add(history);
            }
            _foot.Blocks.Add(line);
        }
    }

    private static string Plural(string key, int n) => Loc.Format(key + "_" + (n == 1 ? "one" : n is >= 2 and <= 4 ? "few" : "many"), n);

    // ---- properties ----

    private void SetProperty(string id, object? value)
    {
        if (!CanWrite) return;
        _open!.Edit(doc => doc.MapSet(Props.Map, id, value is string { Length: 0 } || value is List<string> { Count: 0 } ? null : value));
        DrawInfo();
        Render(force: false);
    }

    private void EditProperty(PropDef d, FrameworkElement at)
    {
        var value = PropValues()[d.Id];
        var remove = new MenuFlyoutItem { Text = Loc.Get("Notes_RemoveProperty") };
        remove.Click += (_, _) =>
        {
            _open?.Edit(doc => doc.MapRemove(Props.Map, d.Id));
            DrawInfo();
            Render(force: false);
        };

        if (d.Type == "checkbox")
        {
            var box = new MenuFlyout();
            var toggle = new ToggleMenuFlyoutItem { Text = d.Name, IsChecked = Props.Checked(value) };
            toggle.Click += (_, _) => SetProperty(d.Id, toggle.IsChecked);
            box.Items.Add(toggle);
            box.Items.Add(new MenuFlyoutSeparator());
            box.Items.Add(remove);
            box.ShowAt(at);
            return;
        }
        if (d.Type is "select" or "multi" or "user" or "note")
        {
            var menu = new MenuFlyout();
            var choices = d.Type switch
            {
                "user" => _people.Select(p => (Value: p.UserId, Name: p.DisplayName)),
                "note" => (Store.Tree?.Data.Nodes ?? []).Where(n => n.IsNote && n.Id != _open?.Id && n.CollectionId == Store.Tree?.Node(_open?.Id ?? "")?.CollectionId)
                    .Select(n => (Value: n.Id, Name: Named(n.Title))),
                _ => d.Options.Select(o => (Value: o.Name, o.Name)),
            };
            var chosen = d.Type == "multi" ? Props.Many(value) : [Props.Text(value)];
            foreach (var (choice, name) in choices)
            {
                var item = new ToggleMenuFlyoutItem { Text = name, IsChecked = chosen.Contains(choice) };
                item.Click += (_, _) =>
                {
                    if (d.Type != "multi") SetProperty(d.Id, item.IsChecked ? choice : null);
                    else SetProperty(d.Id, item.IsChecked ? [.. Props.Many(PropValues()[d.Id]), choice] : Props.Many(PropValues()[d.Id]).Where(x => x != choice).ToList());
                };
                menu.Items.Add(item);
            }
            menu.Items.Add(new MenuFlyoutSeparator());
            menu.Items.Add(remove);
            menu.ShowAt(at);
            return;
        }

        var flyout = new Flyout();
        var panel = new StackPanel { Spacing = 8, Width = 240 };
        Func<object?> read;
        if (d.Type == "date")
        {
            var date = new CalendarDatePicker { HorizontalAlignment = HorizontalAlignment.Stretch, Header = d.Name };
            if (Props.Date(value) is { } day) date.Date = new DateTimeOffset(day.ToDateTime(default));
            panel.Children.Add(date);
            read = () => date.Date is { } x ? DateOnly.FromDateTime(x.Date).ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture) : null;
        }
        else if (d.Type == "number")
        {
            var number = new NumberBox { Header = d.Name, Value = Props.Number(value) ?? double.NaN };
            panel.Children.Add(number);
            read = () => double.IsFinite(number.Value) ? number.Value : null;
        }
        else
        {
            var text = new TextBox { Header = d.Name, Text = Props.Text(value), MaxLength = 2000 };
            AutomationProperties.SetAutomationId(text, "PropValue");
            panel.Children.Add(text);
            read = () => text.Text.Trim();
        }
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, HorizontalAlignment = HorizontalAlignment.Right };
        var drop = new HyperlinkButton { Content = Loc.Get("Notes_RemoveProperty") };
        drop.Click += (_, _) =>
        {
            flyout.Hide();
            _open?.Edit(doc => doc.MapRemove(Props.Map, d.Id));
            DrawInfo();
            Render(force: false);
        };
        var save = new Button { Content = Loc.Get("Dialog_Save"), Style = (Style)Application.Current.Resources["AccentButtonStyle"] };
        save.Click += (_, _) => { flyout.Hide(); SetProperty(d.Id, read()); };
        buttons.Children.Add(drop);
        buttons.Children.Add(save);
        panel.Children.Add(buttons);
        flyout.Content = panel;
        flyout.ShowAt(at);
    }

    private void AddProperty(FrameworkElement at)
    {
        if (_facts is null) return;
        var values = PropValues();
        var menu = new MenuFlyout();
        foreach (var d in _facts.Properties.Where(d => !values.ContainsKey(d.Id)))
        {
            var item = new MenuFlyoutItem { Text = d.Name, Icon = new FontIcon { Glyph = Glyph(d.Type) } };
            item.Click += (_, _) => SetProperty(d.Id, null);
            menu.Items.Add(item);
        }
        if (menu.Items.Count > 0) menu.Items.Add(new MenuFlyoutSeparator());
        var fresh = new MenuFlyoutItem { Text = Loc.Get("Notes_NewProperty") };
        fresh.Click += async (_, _) => await NewProperty();
        menu.Items.Add(fresh);
        menu.ShowAt(at);
    }

    private async Task NewProperty()
    {
        if (_open is not { } note || _facts is null || Store.Tree?.Node(note.Id)?.CollectionId is not { } collection) return;
        var name = new TextBox { Header = Loc.Get("Notes_PropertyName"), MaxLength = 100 };
        AutomationProperties.SetAutomationId(name, "PropertyName");
        var type = new ComboBox { Header = Loc.Get("Notes_PropertyType"), HorizontalAlignment = HorizontalAlignment.Stretch };
        string[] types = ["text", "number", "date", "checkbox", "select", "multi", "url", "user", "note"];
        foreach (var t in types) type.Items.Add(Loc.Get("Notes_Type_" + t));
        type.SelectedIndex = 0;
        var options = new TextBox { Header = Loc.Get("Notes_PropertyOptions"), Visibility = Visibility.Collapsed };
        type.SelectionChanged += (_, _) => options.Visibility = types[type.SelectedIndex] is "select" or "multi" ? Visibility.Visible : Visibility.Collapsed;
        var dialog = new ContentDialog
        {
            XamlRoot = XamlRoot, Title = Loc.Get("Notes_NewProperty").TrimEnd('…'), RequestedTheme = ActualTheme, DefaultButton = ContentDialogButton.Primary,
            Content = new StackPanel { Spacing = 12, Children = { name, type, options } },
            PrimaryButtonText = Loc.Get("Dialog_Save"), CloseButtonText = Loc.Get("Dialog_Cancel"), IsPrimaryButtonEnabled = false,
        };
        name.TextChanged += (_, _) => dialog.IsPrimaryButtonEnabled = name.Text.Trim().Length > 0;
        if (await dialog.ShowAsync() != ContentDialogResult.Primary || _open != note) return;
        var id = Uuid7.New();
        var choices = types[type.SelectedIndex] is "select" or "multi"
            ? options.Text.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries).Distinct(StringComparer.OrdinalIgnoreCase).Take(50).ToList()
            : [];
        var last = _facts.Properties.Select(p => p.Position).Max(StringComparer.Ordinal);
        await Write(api => api.CreatePropertyAsync(collection, id, name.Text.Trim(), types[type.SelectedIndex], choices, FractionalIndex.Between(last, null)));
        await LoadAround();
        if (_facts?.Properties.Any(p => p.Id == id) == true) SetProperty(id, null);
    }

    // ---- comments ----

    private StackPanel Byline(NoteComment c)
    {
        var at = NoteTree.Time(c.CreatedAt)?.ToLocalTime();
        var time = at is not { } t ? "" : t.Date == DateTime.Today ? t.ToString("H:mm", Culture) : Format.Date(DateOnly.FromDateTime(t.Date), t.Year != DateTime.Today.Year);
        return new StackPanel
        {
            Orientation = Orientation.Horizontal, Spacing = 6,
            Children = { new TextBlock { Text = c.Author ?? "?", FontWeight = FontWeights.SemiBold }, Faint(time) },
        };
    }

    private void DrawComments()
    {
        var head = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        var back = new Button { Content = new FontIcon { Glyph = "\uE72B", FontSize = 12 }, Background = Clear, BorderThickness = new(0), Padding = new(6) };
        AutomationProperties.SetAutomationId(back, "CloseComments");
        AutomationProperties.SetName(back, Loc.Get("Notes_Info"));
        back.Click += (_, _) => { _commentsOpen = false; _quote = null; DrawInfo(); };
        head.Children.Add(back);
        head.Children.Add(new TextBlock { Text = Loc.Get("Notes_Comments"), FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center });
        _info.Children.Add(head);

        var threads = NoteThread.Of(_comments);
        foreach (var thread in threads.Where(t => !t.Resolved)) _info.Children.Add(Thread(thread));
        _info.Children.Add(Composer("", null, _quote));
        var resolved = threads.Where(t => t.Resolved).ToList();
        if (resolved.Count == 0) return;
        var toggle = new HyperlinkButton { Content = Loc.Format("Notes_Resolved", resolved.Count), Padding = new(0) };
        toggle.Click += (_, _) => { _resolvedOpen = !_resolvedOpen; DrawInfo(); };
        _info.Children.Add(toggle);
        if (_resolvedOpen) foreach (var thread in resolved) _info.Children.Add(Thread(thread));
    }

    private Border Thread(NoteThread thread)
    {
        var panel = new StackPanel { Spacing = 8 };
        if (thread.Root.Quote is { Length: > 0 } quote) panel.Children.Add(Faint("„" + quote + "“"));
        foreach (var c in thread.Replies.Prepend(thread.Root))
        {
            var one = new StackPanel { Spacing = 2, Background = Clear };
            one.Children.Add(Byline(c));
            one.Children.Add(new TextBlock { Text = c.Body, TextWrapping = TextWrapping.Wrap, IsTextSelectionEnabled = true });
            if (c.AuthorId == Session.Current.UserId)
            {
                var delete = new MenuFlyoutItem { Text = Loc.Get("Notes_Delete") };
                delete.Click += async (_, _) => await Comment(api => api.DeleteNoteCommentAsync(c.Id));
                one.ContextFlyout = new MenuFlyout { Items = { delete } };
            }
            panel.Children.Add(one);
        }
        if (!thread.Resolved) panel.Children.Add(Composer(thread.Root.Id, thread.Root.Id, null));
        if (thread.Root.AuthorId == Session.Current.UserId || Store.Tree?.CanEdit(_open!.Id) == true)
        {
            var resolve = new HyperlinkButton { Content = Loc.Get(thread.Resolved ? "Notes_Reopen" : "Notes_Resolve"), Padding = new(0) };
            resolve.Click += async (_, _) => await Comment(api => api.ResolveNoteCommentAsync(thread.Root.Id, !thread.Resolved));
            panel.Children.Add(resolve);
        }
        return Card(panel, new(12, 10, 12, 10));
    }

    private StackPanel Composer(string key, string? parent, string? quote)
    {
        var panel = new StackPanel { Spacing = 4 };
        if (quote is not null) panel.Children.Add(Faint("„" + quote + "“"));
        var box = new TextBox
        {
            PlaceholderText = Loc.Get(parent is null ? "Notes_NewComment" : "Notes_Reply"), TextWrapping = TextWrapping.Wrap,
            AcceptsReturn = true, MaxLength = 4000, Text = _drafts.GetValueOrDefault(key, ""),
        };
        AutomationProperties.SetAutomationId(box, parent is null ? "NewComment" : "Reply");
        var send = new Button { Content = Loc.Get("Notes_Send"), HorizontalAlignment = HorizontalAlignment.Right, IsEnabled = box.Text.Trim().Length > 0 };
        AutomationProperties.SetAutomationId(send, parent is null ? "SendComment" : "SendReply");
        box.TextChanged += (_, _) => { _drafts[key] = box.Text; send.IsEnabled = box.Text.Trim().Length > 0; };
        send.Click += async (_, _) =>
        {
            if (_open is not { } note) return;
            var body = box.Text.Trim();
            send.IsEnabled = false;
            _drafts.Remove(key);
            await Comment(api => api.AddNoteCommentAsync(note.Id, Uuid7.New(), parent, body, quote), () => { if (parent is null) _quote = null; }, () => _drafts[key] = body);
        };
        panel.Children.Add(box);
        panel.Children.Add(send);
        return panel;
    }

    private async Task Comment(Func<ApiClient, Task> write, Action? done = null, Action? failed = null)
    {
        if (Session.Current.Api is not { } api) return;
        _problem.IsOpen = false;
        try
        {
            await write(api);
            done?.Invoke();
        }
        catch (ApiException)
        {
            failed?.Invoke();
            _problem.Message = Loc.Get("Notes_Offline");
            _problem.IsOpen = true;
            DrawInfo();
            return;
        }
        await LoadAround();
    }

    /// A comment on the marked text.
    private void CommentOn(string text)
    {
        _quote = text.Length > 300 ? text[..300] : text;
        (_infoOpen, _commentsOpen) = (true, true);
        DrawInfo();
    }
}
