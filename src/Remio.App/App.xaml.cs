using Microsoft.UI.Xaml;
using Microsoft.Windows.AppLifecycle;
using Windows.ApplicationModel.Activation;

namespace Remio_App;

public partial class App : Application
{
    public static MainWindow Window { get; private set; } = null!;

    /// Completed by the browser's redirect back into the app.
    public static TaskCompletionSource<Uri>? OAuthCallback { get; set; }

    public App() => InitializeComponent();

    protected override void OnLaunched(Microsoft.UI.Xaml.LaunchActivatedEventArgs args)
    {
        Window = new MainWindow();
        Window.Activate();
        Open(AppInstance.GetCurrent().GetActivatedEventArgs()); // started by a notification
    }

    public static void OnRedirected(AppActivationArguments args)
    {
        Window?.DispatcherQueue.TryEnqueue(() =>
        {
            Open(args);
            Window.Activate();
        });
    }

    /// What a notification asked for, waiting for the task screen.
    public static Uri? Pending { get; private set; }
    public static event Action? Asked;

    public static Uri? TakePending()
    {
        var uri = Pending;
        Pending = null;
        return uri;
    }

    private static void Open(AppActivationArguments args)
    {
        if (args.Kind != ExtendedActivationKind.Protocol || args.Data is not IProtocolActivatedEventArgs p) return;
        if (p.Uri.AbsolutePath is "/task" or "/done" or "/event")
        {
            Pending = p.Uri;
            Asked?.Invoke();
        }
        else OAuthCallback?.TrySetResult(p.Uri);
    }
}
