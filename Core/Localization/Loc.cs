namespace NtfyDesktop.Core.Localization;

/// <summary>
/// Short static entry point for translating from code — the C# counterpart of
/// <c>{loc:Tr key}</c> in XAML. Code-behind, view models and services all read through here so
/// there's one lookup path, and switching language only has to notify one place.
///
/// Values read through <see cref="T(string)"/> are snapshots: a string handed to a non-bound
/// consumer (a toast, a tray tooltip) is in whatever language was active when it was built.
/// Anything that must re-translate live is bound instead.
/// </summary>
public static class Loc
{
    /// <summary>The string for <paramref name="key"/> in the active language.</summary>
    public static string T(string key) => LocalizationManager.Instance.Get(key);

    /// <summary>
    /// The string for <paramref name="key"/> with its ICU placeholders filled. Counts go through
    /// the same call — the plural forms live inside the message, not in separate keys, so a
    /// language that needs three forms is the translator's problem to solve rather than the
    /// call site's.
    /// </summary>
    public static string T(string key, params object?[] args) =>
        LocalizationManager.Instance.Format(key, args);

    /// <summary>The English string for <paramref name="key"/>, whatever language is active. Only
    /// for recovering from a translation that can't be used at all, not for ordinary lookup.</summary>
    public static string Base(string key) => LocalizationManager.Instance.GetBase(key);

    /// <summary>The label for an enum value, e.g. <c>enum.Priority.Urgent</c>. Keeps every
    /// enum-to-text mapping in the translation files instead of scattered switch expressions.</summary>
    public static string Enum<TEnum>(TEnum value) where TEnum : struct, System.Enum =>
        T($"Enum.{typeof(TEnum).Name}.{value}");
}
