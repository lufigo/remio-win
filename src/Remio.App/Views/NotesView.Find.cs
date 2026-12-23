using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Remio.Core.Net;
using Remio.Core.Notes;
using Remio_App.Services;

namespace Remio_App.Views;

/// The lists that are not a folder: where you are mentioned (design WinZminky) and what the search found.
public sealed partial class NotesView
{
    private List<NoteMention> _mentions = [];
    private string _query = "";
    private List<NoteSearchHit> _hits = [];
    private int _asked;

    /// A folder was chosen while searching: the box in the title bar is to be emptied.
    public event Action? SearchDropped;

    private async Task LoadMentions()
    {
        if (Session.Current.Api is not { } api) return;
        try
        {
            var mentions = await api.NoteMentionsAsync();
            if (mentions.SequenceEqual(_mentions)) return;
            _mentions = mentions;
            Draw();
        }
        catch (ApiException) { /* offline: the last list stays */ }
    }

    /// Called as the box in the title bar is typed in; an empty query goes back to where one was.
    public async void Search(string query)
    {
        query = query.Trim();
        if (query == _query) return;
        _query = query;
        var asked = ++_asked;
        if (query.Length == 0)
        {
            _hits = [];
            Draw();
            return;
        }
        await Task.Delay(250);
        if (asked != _asked) return;
        List<NoteSearchHit> found;
        try
        {
            if (Session.Current.Api is not { } api) return;
            found = await api.SearchNotesAsync(query.Length > 200 ? query[..200] : query);
        }
        catch (ApiException)
        {
            // without the server the titles and first lines on this computer are all there is to look through
            found = (Store.Tree?.Data.Nodes ?? [])
                .Where(n => n.IsNote && (Has(n.Title, query) || Has(n.Preview ?? "", query)))
                .Select(n => new NoteSearchHit(n.Id, n.Title, n.CollectionId, n.Preview ?? "")).ToList();
        }
        if (asked != _asked) return;
        _hits = found;
        Draw();
    }

    private static bool Has(string text, string part) =>
        Culture.CompareInfo.IndexOf(text, part, System.Globalization.CompareOptions.IgnoreCase | System.Globalization.CompareOptions.IgnoreNonSpace) >= 0;

    private FrameworkElement FoundRow(string id, string title, string under)
    {
        var panel = new StackPanel { Padding = new(8, 6, 8, 6), Tag = id, CornerRadius = new(4), Background = id == _selected ? Theme("SubtleFillColorSecondaryBrush") : Clear };
        panel.Children.Add(new TextBlock { Text = Named(title), FontWeight = FontWeights.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis });
        panel.Children.Add(new TextBlock
        {
            Text = under.ReplaceLineEndings(" "), FontSize = 12, TextWrapping = TextWrapping.Wrap, MaxLines = 2, TextTrimming = TextTrimming.CharacterEllipsis,
            Foreground = Theme("TextFillColorSecondaryBrush"),
        });
        AutomationProperties.SetName(panel, Named(title));
        return panel;
    }

    /// True when the middle column shows the search or the mentions and is drawn.
    private bool DrawFound()
    {
        if (_query.Length > 0)
        {
            _newNote.Visibility = Visibility.Collapsed;
            _heading.Text = _query;
            _count.Text = Plural("Notes_Count", _hits.Count);
            _notes.ItemsSource = _hits.Select(h => FoundRow(h.Id, h.Title, h.Snippet)).ToList();
            return true;
        }
        if (_scope != Scope.Mentions) return false;
        _newNote.Visibility = Visibility.Collapsed;
        _heading.Text = Loc.Get("Notes_Mentions");
        _count.Text = Loc.Get("Notes_MentionsLead");
        _count.TextWrapping = TextWrapping.Wrap;
        _notes.ItemsSource = _mentions.Select(m => FoundRow(m.Id, m.Title,
            NoteTree.Time(m.UpdatedAt) is { } at ? Format.Date(DateOnly.FromDateTime(at.ToLocalTime().Date), at.Year != DateTime.Today.Year) : "")).ToList();
        return true;
    }
}
