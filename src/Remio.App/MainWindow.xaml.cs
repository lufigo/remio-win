using System.Runtime.InteropServices;
using Microsoft.UI;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Remio_App.Services;
using Remio_App.Views;
using Windows.Graphics;

namespace Remio_App;

public sealed partial class MainWindow : Window
{
    [DllImport("user32.dll")]
    private static extern uint GetDpiForWindow(nint hWnd);

    public MainWindow()
    {
        InitializeComponent();
        ExtendsContentIntoTitleBar = true;
        SetTitleBar(DragArea);
        AppWindow.SetIcon("Assets/AppIcon.ico");

        Session.Current.SignedOut += () => DispatcherQueue.TryEnqueue(ShowLogin);
        if (Session.Current.IsSignedIn) ShowMain();
        else ShowLogin();
    }

    /// Login: a fixed 1000 × 640 window (design WinPrihlaseniPremium).
    public void ShowLogin()
    {
        SetSize(1000, 640, fixedSize: true);
        AppWindow.TitleBar.ButtonForegroundColor = Colors.White; // they sit on the art panel
        AppWindow.TitleBar.ButtonHoverForegroundColor = Colors.White;
        AppWindow.TitleBar.ButtonHoverBackgroundColor = Windows.UI.Color.FromArgb(40, 255, 255, 255);
        RootFrame.Navigate(typeof(LoginPage));
        RootFrame.BackStack.Clear();
    }

    public void ShowMain()
    {
        SetSize(1384, 844, fixedSize: false);
        AppWindow.TitleBar.ButtonForegroundColor = null;
        AppWindow.TitleBar.ButtonHoverForegroundColor = null;
        AppWindow.TitleBar.ButtonHoverBackgroundColor = null;
        Session.Current.Start();
        RootFrame.Navigate(typeof(HomePage));
        RootFrame.BackStack.Clear();
    }

    private void SetSize(int width, int height, bool fixedSize)
    {
        var hwnd = Win32Interop.GetWindowFromWindowId(AppWindow.Id);
        var scale = GetDpiForWindow(hwnd) / 96.0;
        if (AppWindow.Presenter is OverlappedPresenter p)
        {
            p.IsResizable = !fixedSize;
            p.IsMaximizable = !fixedSize;
        }
        var area = DisplayArea.GetFromWindowId(AppWindow.Id, DisplayAreaFallback.Nearest).WorkArea;
        var w = Math.Min((int)(width * scale), area.Width);
        var h = Math.Min((int)(height * scale), area.Height);
        AppWindow.MoveAndResize(new RectInt32(area.X + (area.Width - w) / 2, area.Y + (area.Height - h) / 2, w, h));
    }
}
