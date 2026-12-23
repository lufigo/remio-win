using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media.Imaging;

namespace Remio_App.Views;

public sealed partial class LoginArt : UserControl
{
    public LoginArt()
    {
        InitializeComponent();
        ActualThemeChanged += (_, _) => SetShots();
        Loaded += (_, _) => SetShots();
        // the first card hangs 22 px from the right edge, whatever its text measures
        SizeChanged += (_, _) => PlaceCard();
        Card1.SizeChanged += (_, _) => PlaceCard();
    }

    private void PlaceCard() => Canvas.SetLeft(Card1, Math.Max(0, ActualWidth - 22 - Card1.ActualWidth));

    private void SetShots()
    {
        var dark = ActualTheme == ElementTheme.Dark;
        CalendarShot.Source = new BitmapImage(new Uri($"ms-appx:///Assets/Login/win-kalendar{(dark ? "-tmavy" : "")}.png"));
        TasksShot.Source = new BitmapImage(new Uri($"ms-appx:///Assets/Login/win-ukoly{(dark ? "-tmave" : "")}.png"));
    }
}
