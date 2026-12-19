using System.Runtime.CompilerServices;

namespace NtfyDesktop.Localization;

/// <summary>Short accessors for application code (XAML uses <see cref="LocExtension"/>).</summary>
public static class Strings
{
    public static LocalizationService Current => LocalizationService.Instance;

    public static string Get(string key) => Current.Get(key);

    public static string Format(string key, params object?[] args) => Current.Format(key, args);
}
