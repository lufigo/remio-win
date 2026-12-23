using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Remio_App.Services;
using Remio.Core.Calendar;

namespace Remio_App.Views;

/// The day and the week: a row of all-day items over a column of hours for each day.
public sealed partial class CalendarView
{
    private const double Hour = 40, Gutter = 52;
    private double _scrolled = 8 * Hour;

    private void DrawDays(DateOnly first, int count)
    {
        var items = Items(first, first.AddDays(count - 1));
        _body.RowDefinitions.Add(new() { Height = new(56) });
        _body.RowDefinitions.Add(new() { Height = GridLength.Auto });
        _body.RowDefinitions.Add(new());

        var head = Columns(count);
        var allDay = Columns(count);
        allDay.Children.Add(Cell(0, new TextBlock
        {
            Text = Loc.Get("Cal_AllDay"), FontSize = 10, Foreground = Theme("TextFillColorSecondaryBrush"), Margin = new(2, 8, 2, 0),
        }, bottom: true));
        head.Children.Add(Cell(0, null, bottom: true));
        for (var i = 0; i < count; i++)
        {
            var day = first.AddDays(i);
            var label = new StackPanel { Padding = new(10, 6, 10, 0) };
            label.Children.Add(Secondary(DayName(day.DayOfWeek)));
            label.Children.Add(new TextBlock { Text = day.Day.ToString(Culture), FontSize = 20, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold });
            var cell = Cell(i + 1, label, bottom: true);
            if (day == Today)
            {
                cell.Child = null;
                var stack = new Grid();
                stack.Children.Add(label);
                stack.Children.Add(new Border { Height = 3, VerticalAlignment = VerticalAlignment.Top, Background = Theme("AccentFillColorDefaultBrush") });
                cell.Child = stack;
            }
            head.Children.Add(cell);

            var chips = new StackPanel { Spacing = 2, Padding = new(4), MinHeight = 32 };
            foreach (var item in items.Where(x => InAllDayRow(x) && x.First <= day && x.Last >= day)) chips.Children.Add(Chip(item));
            allDay.Children.Add(Cell(i + 1, chips, bottom: true));
        }
        _body.Children.Add(head);
        // a few all-day items fit, the rest scrolls
        var allDayScroll = new ScrollViewer { Content = allDay, MaxHeight = 120 };
        Grid.SetRow(allDayScroll, 1);
        _body.Children.Add(allDayScroll);

        var hours = Columns(count);
        hours.Height = 24 * Hour;
        var gutter = new Grid();
        for (var h = 1; h < 24; h++)
        {
            var text = Secondary(Clock(new DateTimeOffset(DateTime.Today.AddHours(h))));
            text.HorizontalAlignment = HorizontalAlignment.Right;
            text.VerticalAlignment = VerticalAlignment.Top;
            text.Margin = new(0, h * Hour + 2, 6, 0);
            gutter.Children.Add(text);
        }
        hours.Children.Add(Cell(0, gutter));
        for (var i = 0; i < count; i++) hours.Children.Add(Cell(i + 1, DayColumn(first.AddDays(i), items)));

        var scroll = new ScrollViewer { Content = hours };
        scroll.Loaded += (_, _) => scroll.ChangeView(null, _scrolled, null, disableAnimation: true);
        scroll.ViewChanged += (_, _) => _scrolled = scroll.VerticalOffset;
        Grid.SetRow(scroll, 2);
        _body.Children.Add(scroll);
    }

    /// Whole days and anything a day long or longer goes to the top row.
    private static bool InAllDayRow(Item item) => item.AllDay || item.End - item.Start >= TimeSpan.FromDays(1);

    private Grid DayColumn(DateOnly day, List<Item> items)
    {
        var column = new Grid { Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent) };
        for (var h = 1; h <= 24; h++)
            column.Children.Add(new Border
            {
                Height = 1, VerticalAlignment = VerticalAlignment.Top, Margin = new(0, h * Hour - 1, 0, 0),
                Background = Theme("DividerStrokeColorDefaultBrush"), IsHitTestVisible = false,
            });
        // an empty place makes a new event at that half hour
        column.DoubleTapped += (_, e) =>
        {
            if (e.OriginalSource != column) return;
            var half = (int)(e.GetPosition(column).Y / (Hour / 2));
            NewEvent(day.ToDateTime(TimeOnly.MinValue).AddMinutes(half * 30), column);
        };

        var start = new DateTimeOffset(day.ToDateTime(TimeOnly.MinValue));
        var end = start.AddDays(1);
        var timed = items.Where(x => !InAllDayRow(x) && x.First <= day && x.Last >= day);
        foreach (var placed in CalendarData.Layout(timed, x => x.Start, x => x.End))
        {
            var item = placed.Item;
            var from = item.Start > start ? item.Start : start;
            var to = item.End < end ? item.End : end;
            var minutes = from.ToLocalTime().TimeOfDay.TotalMinutes;
            var height = Math.Max(19, (to - from).TotalMinutes / 60 * Hour - 3);

            var lane = new Grid { Margin = new(3, minutes / 60 * Hour + 1, 3, 0), Height = height, VerticalAlignment = VerticalAlignment.Top, ColumnSpacing = 2 };
            for (var i = 0; i < placed.Columns; i++) lane.ColumnDefinitions.Add(new());
            var block = Block(item, height);
            Grid.SetColumn(block, placed.Column);
            lane.Children.Add(block);
            column.Children.Add(lane);
        }
        return column;
    }

    /// An event in the hours: a bar of its colour, the title and, when there is room, the time and the place.
    private Button Block(Item item, double height)
    {
        var text = new StackPanel();
        text.Children.Add(new TextBlock { Text = item.Title, FontSize = 12, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis });
        if (height >= 32)
        {
            var time = _view == View.Day ? $"{Clock(item.Start)}–{Clock(item.End)}" : Clock(item.Start);
            text.Children.Add(new TextBlock
            {
                Text = item.Event is not null && item.Detail is { Length: > 0 } place ? $"{time} · {place}" : time,
                FontSize = 12, TextWrapping = TextWrapping.Wrap,
            });
        }
        var button = Tile(item, text, new(6, 1, 4, 1));
        button.Height = height;
        button.VerticalContentAlignment = VerticalAlignment.Top;
        return button;
    }

    private Button Chip(Item item)
    {
        var button = Tile(item, new TextBlock { Text = item.Title, FontSize = 12, TextTrimming = TextTrimming.CharacterEllipsis }, new(6, 0, 4, 1));
        button.Height = 19;
        return button;
    }

    /// The common look of an item: a button filled with its colour, with a bar on the left.
    private Button Tile(Item item, FrameworkElement content, Thickness padding)
    {
        var fill = Tint(item.Color);
        var button = new Button
        {
            Content = content, Padding = padding, MinHeight = 0, MinWidth = 0, CornerRadius = new(4), Background = fill,
            BorderBrush = Ui.Brush(item.Color), BorderThickness = new(3, 0, 0, 0),
            HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Left,
        };
        foreach (var state in new[] { "PointerOver", "Pressed" })
        {
            button.Resources["ButtonBackground" + state] = fill;
            button.Resources["ButtonBorderBrush" + state] = Ui.Brush(item.Color);
        }
        // a tentative or not yet answered invitation looks lighter
        if (item.Event is { } o && (o.Event.Status == "tentative" || o.Invite?.Response == CalResponse.NeedsAction)) button.Opacity = 0.7;
        button.Click += (_, _) => Open(item, button);
        button.DoubleTapped += (_, e) => e.Handled = true;
        var when = item.AllDay ? Loc.Get("Cal_AllDay") : $"{Clock(item.Start)}–{Clock(item.End)}";
        AutomationProperties.SetName(button, $"{item.Title}, {when}");
        ToolTipService.SetToolTip(button, $"{item.Title}\n{when}");
        return button;
    }

    private static Grid Columns(int count)
    {
        var grid = new Grid();
        grid.ColumnDefinitions.Add(new() { Width = new(Gutter) });
        for (var i = 0; i < count; i++) grid.ColumnDefinitions.Add(new());
        return grid;
    }

    private static Border Cell(int column, FrameworkElement? child, bool bottom = false)
    {
        var cell = new Border { Child = child, BorderBrush = Theme("DividerStrokeColorDefaultBrush"), BorderThickness = new(0, 0, 1, bottom ? 1 : 0) };
        Grid.SetColumn(cell, column);
        return cell;
    }
}
