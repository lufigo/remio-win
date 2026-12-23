using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace Remio_App.Views;

/// Items of the task list: group headings and tasks. Records, so an unchanged row is not redrawn.
public abstract record Row(string Key);

public sealed record GroupRow(string Key, string Title, bool Late) : Row(Key)
{
    public Brush Foreground => (Brush)Application.Current.Resources[Late ? "SystemFillColorCriticalBrush" : "TextFillColorSecondaryBrush"];
}

public sealed record TaskRow(string Key, string Title, string Priority, bool Done, string Meta, bool Late, string Color) : Row(Key)
{
    public Visibility MetaVisibility => Meta.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
    public Brush Ring => Ui.Brush(Color);
    public string CheckGlyph => Done ? "\uE73E" : "";
    public Brush CheckFill => Done ? Ui.Brush(Color) : Ui.Brush("#00000000");
    public Brush MetaBrush => (Brush)Application.Current.Resources[Late ? "SystemFillColorCriticalBrush" : "TextFillColorSecondaryBrush"];
}

public sealed record ListRow(string Id, string Name, string Color, string Count)
{
    public Brush Fill => Ui.Brush(Color);
}

public sealed record TrashRow(string Entity, string Id, string ListId, string Title, string Left, string Restore);

public sealed partial class RowSelector : DataTemplateSelector
{
    public DataTemplate? Group { get; set; }
    public DataTemplate? Task { get; set; }
    protected override DataTemplate SelectTemplateCore(object item) => item is GroupRow ? Group! : Task!;
    protected override DataTemplate SelectTemplateCore(object item, DependencyObject container) => SelectTemplateCore(item);
}

public static class Ui
{
    public static SolidColorBrush Brush(string hex)
    {
        var h = hex.TrimStart('#');
        if (h.Length == 6) h = "FF" + h;
        return uint.TryParse(h, System.Globalization.NumberStyles.HexNumber, null, out var v)
            ? new SolidColorBrush(Windows.UI.Color.FromArgb((byte)(v >> 24), (byte)(v >> 16), (byte)(v >> 8), (byte)v))
            : new SolidColorBrush(Windows.UI.Color.FromArgb(255, 142, 142, 147));
    }
}

/// An item of the assignee box; no id means nobody.
public sealed record Assignee(string? Id, string Name);
