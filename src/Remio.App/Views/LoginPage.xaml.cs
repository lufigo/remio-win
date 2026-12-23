using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Remio.Core.Net;
using Remio_App.Services;
using Windows.System;

namespace Remio_App.Views;

/// Sign-in: the server address first, then e-mail and password, OIDC as a button, registration when the server
/// offers it (D-074, D-075). The same steps and messages as the Mac app.
public sealed partial class LoginPage : Page
{
    private const string Redirect = "cz.remio.app:/oauth";

    private ApiClient? _api;
    private AuthConfig? _config;
    private string _version = "";
    private bool _busy;

    public LoginPage()
    {
        InitializeComponent();
        Loaded += OnLoaded;
    }

    private async void OnLoaded(object sender, RoutedEventArgs e)
    {
        // an ended session already knows its server: show the sign-in form right away
        if (Session.Current.Server is { } url)
        {
            AddressBox.Text = ServerAddress.Display(url);
            Show(ServerStep);
            await Run(() => Probe(url.ToString()));
        }
        else
        {
            Show(ServerStep);
            AddressBox.Focus(FocusState.Programmatic);
        }
    }

    private void Show(StackPanel step)
    {
        ServerStep.Visibility = step == ServerStep ? Visibility.Visible : Visibility.Collapsed;
        SignInStep.Visibility = step == SignInStep ? Visibility.Visible : Visibility.Collapsed;
        RegisterStep.Visibility = step == RegisterStep ? Visibility.Visible : Visibility.Collapsed;
        HelpLink.Visibility = ServerStep.Visibility;
        ServerChip.Visibility = step == SignInStep ? Visibility.Visible : Visibility.Collapsed;
        Message.IsOpen = false;
        UpdateButtons();
    }

    private void UpdateButtons()
    {
        ContinueButton.IsEnabled = !_busy && AddressBox.Text.Trim().Length > 0;
        SignInButton.IsEnabled = !_busy && EmailBox.Text.Trim().Length > 0 && PasswordInput.Password.Length > 0;
        CreateButton.IsEnabled = !_busy && NameBox.Text.Trim().Length > 0 && NewEmailBox.Text.Trim().Length > 0 && NewPasswordInput.Password.Length >= 10;
        OidcButton.IsEnabled = !_busy;
        Busy.Visibility = _busy ? Visibility.Visible : Visibility.Collapsed;
    }

    private void Form_Changed(object sender, TextChangedEventArgs e) => UpdateButtons();
    private void Password_Changed(object sender, RoutedEventArgs e) => UpdateButtons();

    private void Say(string key, InfoBarSeverity severity = InfoBarSeverity.Error)
    {
        Message.Message = Loc.Get(key);
        Message.Severity = severity;
        Message.IsOpen = true;
    }

    private async Task Run(Func<Task> work)
    {
        if (_busy) return;
        _busy = true;
        Message.IsOpen = false;
        UpdateButtons();
        try { await work(); }
        catch (ApiException e) { Say("Err_" + Known(e)); }
        catch (Exception e) when (e is HttpRequestException or IOException or OperationCanceledException) { Say("Err_network"); }
        finally
        {
            _busy = false;
            UpdateButtons();
        }
    }

    private static string Known(ApiException e) => e.Code switch
    {
        "invalid_credentials" or "blocked" or "email_unverified" or "email_taken" or "registration_closed"
            or "local_disabled" or "validation" or "rate" or "denied" => e.Code,
        _ => e.Failure == ApiFailure.Network ? "network" : "failed",
    };

    private async Task Probe(string address)
    {
        var (url, problem) = ServerAddress.Normalize(address, Session.AllowLocalHttp);
        if (url is null)
        {
            Say(problem switch
            {
                AddressProblem.Empty => "Err_address_empty",
                AddressProblem.NotHttps => "Err_address_https",
                _ => "Err_address_invalid",
            });
            return;
        }
        var api = Session.Current.Client(url);
        AuthConfig config;
        Health health;
        try
        {
            health = await api.HealthAsync();
            config = await api.AuthConfigAsync();
        }
        catch (ApiException) { Say("Err_network"); return; }
        _api = api;
        _config = config;
        _version = health.Version ?? "";
        Session.Current.Server = url;
        ShowSignIn();
    }

    private void ShowSignIn()
    {
        var c = _config!;
        ChipText.Text = ServerAddress.Display(_api!.Server) + (_version.Length > 0 ? " · " + Loc.Format("Chip_Version", _version) : "");
        PasswordForm.Visibility = c.Local ? Visibility.Visible : Visibility.Collapsed;
        OidcButton.Visibility = c.Oidc is null ? Visibility.Collapsed : Visibility.Visible;
        OrDivider.Visibility = c.Local && c.Oidc is not null ? Visibility.Visible : Visibility.Collapsed;
        RegisterRow.Visibility = c.Local && (c.Registration || c.Setup) ? Visibility.Visible : Visibility.Collapsed;
        if (c.Oidc is not null) OidcText.Text = Loc.Format("Sign_With", c.Oidc.Name ?? "OIDC");
        Show(SignInStep);
        if (!c.Local && c.Oidc is null) Say("Err_no_method", InfoBarSeverity.Warning);
        else if (c.Setup) Say("Note_setup", InfoBarSeverity.Informational);
        if (c.Local) EmailBox.Focus(FocusState.Programmatic);
    }

    private async void Continue_Click(object sender, RoutedEventArgs e) => await Run(() => Probe(AddressBox.Text));

    private async void AddressBox_KeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key == VirtualKey.Enter && ContinueButton.IsEnabled) await Run(() => Probe(AddressBox.Text));
    }

    private Task SignIn() => Run(async () =>
    {
        await _api!.LoginAsync(EmailBox.Text.Trim(), PasswordInput.Password, Session.Device);
        App.Window.ShowMain();
    });

    private async void SignIn_Click(object sender, RoutedEventArgs e) => await SignIn();

    private async void SignIn_KeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key == VirtualKey.Enter && SignInButton.IsEnabled) await SignIn();
    }

    private Task Create() => Run(async () =>
    {
        var email = NewEmailBox.Text.Trim();
        if (await _api!.RegisterAsync(NameBox.Text.Trim(), email, NewPasswordInput.Password, Session.Device))
        {
            App.Window.ShowMain();
            return;
        }
        ShowSignIn();
        EmailBox.Text = email;
        Say("Note_verify", InfoBarSeverity.Success);
    });

    private async void Create_Click(object sender, RoutedEventArgs e) => await Create();

    private async void Register_KeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key == VirtualKey.Enter && CreateButton.IsEnabled) await Create();
    }

    private void ShowRegister_Click(object sender, RoutedEventArgs e)
    {
        RegisterServer.Text = Loc.Format("Register_Server", ServerAddress.Display(_api!.Server));
        NewEmailBox.Text = EmailBox.Text;
        Show(RegisterStep);
        NameBox.Focus(FocusState.Programmatic);
    }

    private void Back_Click(object sender, RoutedEventArgs e) => ShowSignIn();

    private void ChangeServer_Click(object sender, RoutedEventArgs e)
    {
        Show(ServerStep);
        AddressBox.Focus(FocusState.Programmatic);
    }

    private async void Forgot_Click(object sender, RoutedEventArgs e)
    {
        var email = EmailBox.Text.Trim();
        if (email.Length == 0) { Say("Note_forgot_email", InfoBarSeverity.Informational); return; }
        await Run(async () =>
        {
            var sent = await _api!.ForgotPasswordAsync(email);
            Say(sent ? "Note_forgot_sent" : "Note_forgot_nomail", InfoBarSeverity.Informational);
        });
    }

    /// Authorization code with PKCE in the system browser (D-017); the code comes back through the app's protocol.
    private async void Oidc_Click(object sender, RoutedEventArgs e) => await Run(async () =>
    {
        var oidc = _config!.Oidc!;
        var issuer = oidc.Issuer.TrimEnd('/');
        using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(30) };
        using var doc = System.Text.Json.JsonDocument.Parse(await http.GetStringAsync(issuer + "/.well-known/openid-configuration"));
        var endpoint = doc.RootElement.GetProperty("authorization_endpoint").GetString()!;
        if (!endpoint.StartsWith("https://", StringComparison.Ordinal)) throw new ApiException(ApiFailure.Server, "denied");

        var verifier = Pkce.Random(32);
        var state = Pkce.Random(16);
        var query = string.Join("&", new (string, string)[]
        {
            ("response_type", "code"), ("client_id", oidc.ClientId), ("redirect_uri", Redirect),
            ("scope", string.Join(" ", oidc.Scopes ?? ["openid", "profile", "email"])),
            ("state", state), ("code_challenge", Pkce.Challenge(verifier)), ("code_challenge_method", "S256"),
        }.Select(p => p.Item1 + "=" + Uri.EscapeDataString(p.Item2)));

        var callback = new TaskCompletionSource<Uri>(TaskCreationOptions.RunContinuationsAsynchronously);
        App.OAuthCallback?.TrySetCanceled();
        App.OAuthCallback = callback;
        await Launcher.LaunchUriAsync(new Uri(endpoint + (endpoint.Contains('?') ? "&" : "?") + query));

        Uri answer;
        try { answer = await callback.Task.WaitAsync(TimeSpan.FromMinutes(5)); }
        catch (Exception x) when (x is TimeoutException or TaskCanceledException) { return; } // the user gave up
        var got = answer.Query.TrimStart('?').Split('&', StringSplitOptions.RemoveEmptyEntries)
            .Select(p => p.Split('=', 2)).Where(p => p.Length == 2)
            .ToDictionary(p => p[0], p => Uri.UnescapeDataString(p[1]));
        if (got.GetValueOrDefault("state") != state || got.GetValueOrDefault("code") is not { } code)
            throw new ApiException(ApiFailure.Server, "denied");
        await _api!.ExchangeAsync(code, verifier, Redirect, Session.Device);
        App.Window.ShowMain();
    });
}
