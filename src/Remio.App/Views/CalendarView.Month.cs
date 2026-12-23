using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Remio_App.Services;

namespace Remio_App.Views;

/// The month, the year and the agenda (with it the results of a search).
public sealed partial class CalendarView
{
    private void DrawMonth()
    {
        var first = new DateOnly(_date.Year, _date.Month, 1);
        var start = Monday(first);
        var weeks = (int)Math.Ceiling((first.AddMonths(1).DayNumber - start.DayNumber) / 7.0);
        var items = Items(start, start.AddDays(7 * weeks - 1));
        _body.RowDefinitions.Add(new() { Height = new(28) });
        for (var w = 0; w < weeks; w++) _body.RowDefinitions.Add(new());
        for (var i = 0; i < 7; i++) _body.ColumnDefinitions.Add(new());

        for (var i = 0; i < 7; i++)
        {
            var name = Secondary(DayName((DayOfWeek)((i + 1) % 7)));
            name.Margin = new(8, 5, 8, 0);
            var head = Cell(i, name, bottom: true);
            head.BorderThickness = new(0, 0, 0, 1);
            _body.Children.Add(head);
        }

        // as many chips as the row holds, then "and more"
        var room = Math.Max(1, (int)(((_body.ActualHeight - 28) / weeks - 30) / 20));
        for (var n = 0; n < 7 * weeks; n++)
        {
            var day = start.AddDays(n);
            var cell = new StackPanel { Spacing = 1, Padding = new(3, 2, 3, 0) };
            var number = new Button
            {
                Content = day.Day.ToString(Culture), FontSize = 12, Padding = new(6, 0, 6, 1), MinWidth = 0, MinHeight = 0, Height = 18,
                CornerRadius = new(9), BorderThickness = new(0),
            };
            if (day == Today) number.Style = (Style)Application.Current.Resources["AccentButtonStyle"];
            else number.Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent);
            if (day != Today && day.Month != _date.Month) number.Foreground = Theme("TextFillColorSecondaryBrush");
            var picked = day;
            number.Click += (_, _) => GoTo(picked, View.Day);
            AutomationProperties.SetName(number, day.ToString("D", Culture));
            cell.Children.Add(number);

            var here = items.Where(x => x.First <= day && x.Last >= day).ToList();
            var shown = here.Count <= room ? here.Count : room - 1;
            foreach (var item in here.Take(shown)) cell.Children.Add(Chip(item));
            if (here.Count > shown)
            {
                var more = new HyperlinkButton { Content = Loc.Format("Cal_More", here.Count - shown), FontSize = 12, Padding = new(6, 0, 6, 0), MinHeight = 0 };
                more.Click += (_, _) => GoTo(picked, View.Day);
                cell.Children.Add(more);
            }

            var box = Cell(n % 7, cell, bottom: true);
            box.Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent);
            box.DoubleTapped += (_, e) =>
            {
                if (e.OriginalSource == box || e.OriginalSource == cell) NewEvent(picked.ToDateTime(TimeOnly.MinValue), box);
            };
            Grid.SetRow(box, n / 7 + 1);
            _body.Children.Add(box);
        }
    }

    private void DrawYear()
    {
        var months = new Grid { ColumnSpacing = 40, RowSpacing = 20, Padding = new(32, 20, 32, 20), MaxWidth = 1100 };
        for (var i = 0; i < 4; i++) months.ColumnDefinitions.Add(new());
        for (var i = 0; i < 3; i++) months.RowDefinitions.Add(new() { Height = GridLength.Auto });
        for (var m = 0; m < 12; m++)
        {
            var month = new DateOnly(_date.Year, m + 1, 1);
            var panel = new StackPanel();
            var name = new HyperlinkButton
            {
                Content = MonthName(month), FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, Padding = new(4, 0, 4, 0),
                Foreground = Theme("TextFillColorPrimaryBrush"),
            };
            name.Click += (_, _) => GoTo(month, View.Month);
            panel.Children.Add(name);
            panel.Children.Add(MiniMonth(month, weekdays: false, otherMonths: false, cell: 26, day => GoTo(day, View.Day)));
            Grid.SetRow(panel, m / 4);
            Grid.SetColumn(panel, m % 4);
            months.Children.Add(panel);
        }
        _body.Children.Add(new ScrollViewer { Content = months });
    }

    /// Two months from the chosen day; this month starts today.
    private void DrawAgenda()
    {
        var from = _date.Year == Today.Year && _date.Month == Today.Month && _date < Today ? Today : _date;
        var last = from.AddDays(60);
        DrawRows(from, last, Items(from, last), Loc.Get("Cal_NothingPlanned"));
    }

    private void DrawFound()
    {
        var from = Today.AddYears(-1);
        var last = Today.AddYears(1);
        bool Matches(string? text) => text?.Contains(_search, StringComparison.CurrentCultureIgnoreCase) == true;
        var found = Items(from, last).Where(x => Matches(x.Title) || Matches(x.Event?.Event.Location) || Matches(x.Event?.Event.Notes)).ToList();
        _title.Text = _search;
        DrawRows(from, last, found, Loc.Get("Cal_NothingFound"));
    }

    private void DrawRows(DateOnly from, DateOnly last, List<Item> items, string empty)
    {
        var list = new StackPanel { Spacing = 4, Padding = new(24, 16, 24, 24), MaxWidth = 900, HorizontalAlignment = HorizontalAlignment.Left };
        var byDay = items.GroupBy(x => x.First < from ? from : x.First).OrderBy(g => g.Key);
        foreach (var group in byDay)
        {
            var day = group.Key;
            var date = day.ToString(Format.Czech ? "dddd d. MMMM" : "dddd, MMMM d", Culture);
            var head = day == Today ? $"{Loc.Get("Cal_Today")}, {date}"
                : day == Today.AddDays(1) ? $"{Loc.Get("Cal_Tomorrow")}, {date}" : Capital(date);
            if (day.Year != Today.Year) head += $" {day.Year}";
            var title = Secondary(head);
            title.FontWeight = Microsoft.UI.Text.FontWeights.SemiBold;
            title.Margin = new(0, 8, 0, 2);
            list.Children.Add(title);
            foreach (var item in group) list.Children.Add(Row(item));
        }
        if (list.Children.Count == 0) list.Children.Add(Secondary(empty));
        _body.Children.Add(new ScrollViewer { Content = list });
    }

    private FrameworkElement Row(Item item)
    {
        var line = new Grid { ColumnSpacing = 16, Width = 820 };
        line.ColumnDefinitions.Add(new() { Width = new(88) });
        line.ColumnDefinitions.Add(new() { Width = new(4) });
        line.ColumnDefinitions.Add(new());
        var time = Secondary(item.AllDay ? Loc.Get("Cal_AllDay") : $"{Clock(item.Start)}–{Clock(item.End)}");
        time.VerticalAlignment = VerticalAlignment.Center;
        line.Children.Add(time);
        var bar = new Border { Width = 4, Height = 32, CornerRadius = new(2), Background = Ui.Brush(item.Color) };
        Grid.SetColumn(bar, 1);
        line.Children.Add(bar);
        var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        text.Children.Add(new TextBlock { Text = item.Title, TextTrimming = TextTrimming.CharacterEllipsis });
        var link = item.Event?.Event.ConferenceUrl;
        // a video call names its service; a holiday says where it comes from
        var parts = new[] { SafeWeb(link) is { } url ? Service(url) : null, item.Detail,
            item.Event is { Calendar.Kind: "holidays" } h ? h.Calendar.Name : null }.Where(p => !string.IsNullOrEmpty(p)).ToList();
        if (parts.Count > 0) text.Children.Add(Secondary(string.Join(" · ", parts)));
        Grid.SetColumn(text, 2);
        line.Children.Add(text);

        var button = new Button
        {
            Content = line, Padding = new(14, 9, 14, 9), CornerRadius = new(6), HorizontalContentAlignment = HorizontalAlignment.Left,
        };
        button.Click += (_, _) => Open(item, button);
        AutomationProperties.SetName(button, $"{item.Title}, {time.Text}");
        if (SafeWeb(link) is not { } join) return button;
        var row = new Grid();
        row.Children.Add(button);
        var connect = new Button
        {
            Content = Loc.Get("Cal_Join"), HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Center, Margin = new(0, 0, 14, 0),
        };
        connect.Click += async (_, _) => await Windows.System.Launcher.LaunchUriAsync(join);
        row.Children.Add(connect);
        return row;
    }

    /// Only web addresses without a name or password in them are opened.
    private static Uri? SafeWeb(string? text) =>
        Uri.TryCreate(text, UriKind.Absolute, out var u) && (u.Scheme == Uri.UriSchemeHttps || u.Scheme == Uri.UriSchemeHttp) && u.UserInfo.Length == 0 ? u : null;

    private static string Service(Uri u) => u.Host switch
    {
        "meet.google.com" => "Google Meet",
        "teams.microsoft.com" or "teams.live.com" => "Microsoft Teams",
        var h when h == "zoom.us" || h.EndsWith(".zoom.us", StringComparison.Ordinal) => "Zoom",
        var h => h,
    };
}
