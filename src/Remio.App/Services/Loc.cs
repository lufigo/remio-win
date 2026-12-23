using Microsoft.Windows.ApplicationModel.Resources;

namespace Remio_App.Services;

/// Texts used from code (XAML uses x:Uid). Czech addresses the user formally (D-120).
public static class Loc
{
    private static readonly ResourceLoader Loader = new();
    public static string Get(string key) => Loader.GetString(key);
    public static string Format(string key, params object[] args) => string.Format(Get(key), args);
}
