using System.Text.RegularExpressions;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media.Imaging;
using Remio.Core.Net;
using Remio.Core.Notes;
using Remio_App.Services;
using Windows.Storage;
using Windows.System;

namespace Remio_App.Views;

/// Pictures and attached files of a note.
public sealed partial class NotesView
{
    private readonly Dictionary<string, BitmapImage> _pictures = [];

    /// Only the server's own files are fetched: a picture elsewhere would tell its owner who reads the note.
    [GeneratedRegex("^/api/v1/notes/files/([0-9a-fA-F-]{36})$")]
    private static partial Regex OwnFile();

    private FrameworkElement Picture(YNode node, int[] path)
    {
        var match = OwnFile().Match(node.Attrs["src"]?.ToString() ?? "");
        var name = node.Attrs["alt"]?.ToString() is { Length: > 0 } alt ? alt : Loc.Get("Notes_Picture");
        if (!match.Success) return Removable(Boxed(new TextBlock { Text = name }), path);
        var id = match.Groups[1].Value;
        var image = new Image { Stretch = Microsoft.UI.Xaml.Media.Stretch.Uniform, HorizontalAlignment = HorizontalAlignment.Left, MaxWidth = 740 };
        if (double.TryParse(node.Attrs["width"]?.ToString(), out var width) && width > 0) image.MaxWidth = Math.Min(width, 740);
        AutomationProperties.SetName(image, name);
        if (_pictures.TryGetValue(id, out var known))
        {
            image.MaxWidth = Math.Min(image.MaxWidth, known.PixelWidth);
            image.Source = known;
        }
        else Load();
        return Removable(image, path);

        async void Load()
        {
            try
            {
                if (await NotesStore.FetchFileAsync(id, "picture") is not { } file) return;
                var bitmap = new BitmapImage();
                using var stream = File.OpenRead(file);
                await bitmap.SetSourceAsync(stream.AsRandomAccessStream());
                image.MaxWidth = Math.Min(image.MaxWidth, bitmap.PixelWidth);
                image.Source = _pictures[id] = bitmap;
            }
            catch (Exception e) when (e is ApiException or IOException or System.Runtime.InteropServices.COMException) { Problem("Notes_PictureFailed"); }
        }
    }

    private FrameworkElement Attachment(YNode node, int[] path)
    {
        var id = node.Attrs["id"]?.ToString() ?? "";
        var name = node.Attrs["name"]?.ToString() is { Length: > 0 } given ? given : Loc.Get("Notes_File");
        var size = long.TryParse(node.Attrs["size"]?.ToString(), out var bytes) && bytes > 0
            ? bytes < 1024 * 1024 ? $" ({Math.Max(1, (bytes + 512) / 1024)} kB)" : $" ({(bytes / 1048576.0).ToString("0.0", Culture)} MB)"
            : "";
        var content = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        content.Children.Add(new FontIcon { Glyph = "\uE723", FontSize = 16 });
        content.Children.Add(new TextBlock { Text = name + size });
        var button = new Button { Content = content };
        AutomationProperties.SetName(button, name);
        button.Click += async (_, _) =>
        {
            try
            {
                if (await NotesStore.FetchFileAsync(id, name) is { } file)
                    await Launcher.LaunchFileAsync(await StorageFile.GetFileFromPathAsync(file));
            }
            catch (Exception e) when (e is ApiException or IOException or HttpRequestException) { Problem("Notes_FileFailed"); }
        };
        return Removable(button, path);
    }

    private FrameworkElement Removable(FrameworkElement element, int[] path)
    {
        if (!CanWrite) return element;
        var delete = new MenuFlyoutItem { Text = Loc.Get("Notes_Delete") };
        delete.Click += (_, _) =>
        {
            _typing = true;
            Edit(doc =>
            {
                var parent = path[..^1];
                if (parent.Length == 0 && doc.Read().Count == 1) doc.InsertElement([], 1, "paragraph");
                doc.RemoveChildren(parent, path[^1]);
            });
            _typing = false;
            Render(force: true);
        };
        element.ContextFlyout = new MenuFlyout { Items = { delete } };
        return element;
    }

    private void Problem(string key)
    {
        _problem.Message = Loc.Get(key);
        _problem.IsOpen = true;
    }
}
