using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Text.Json;

namespace NtfyDesktop.Localization;

/// <summary>
/// Resolves the effective UI language and supplies translated strings.
///
/// English is the neutral resource and therefore the fallback for every unsupported system
/// language (and for any key missing from a translation). Simplified Chinese resources are
/// keyed by <c>zh-CN</c>. The indexer raises <see cref="PropertyChanged"/> so XAML bound
/// through <see cref="LocExtension"/> updates in place when the preference changes.
/// </summary>
public sealed class LocalizationService : INotifyPropertyChanged
{
    public const string EnglishCultureName = "en-US";
    public const string SimplifiedChineseCultureName = "zh-CN";

    private const string ResourcePrefix = "NtfyDesktop.Localization.Strings.";

    private readonly Dictionary<string, string> _english;
    private readonly Dictionary<string, string> _simplifiedChinese;
    private readonly CultureInfo _systemUiCulture;
    private string _effectiveCultureName = EnglishCultureName;

    /// <summary>Process-wide service used by the app (and by XAML's <see cref="LocExtension"/>).</summary>
    public static LocalizationService Instance { get; } = new(CultureInfo.CurrentUICulture);

    /// <summary>Creates an isolated service; tests can supply the simulated Windows UI culture.</summary>
    public LocalizationService(CultureInfo systemUiCulture)
    {
        _systemUiCulture = systemUiCulture;
        _english = LoadStrings(EnglishCultureName);
        _simplifiedChinese = LoadStrings(SimplifiedChineseCultureName);
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    /// <summary>Raised after <see cref="Apply"/> changes the effective UI culture.</summary>
    public event EventHandler? LanguageChanged;

    public AppLanguage Preference { get; private set; } = AppLanguage.System;

    /// <summary>Incremented whenever translated values change; used by multi-bindings such as
    /// combo-box enum labels so they re-run their display converter live.</summary>
    public int Revision { get; private set; }

    public string EffectiveCultureName => _effectiveCultureName;

    public CultureInfo Culture => CultureInfo.GetCultureInfo(_effectiveCultureName);

    /// <summary>Picker entries, with the "follow system" label in the active UI language.</summary>
    public IReadOnlyList<LanguageOption> LanguageOptions =>
    [
        new(AppLanguage.System, Get("Language_System")),
        new(AppLanguage.English, "English"),
        new(AppLanguage.SimplifiedChinese, "简体中文"),
    ];

    /// <summary>Indexer used by XAML bindings (<c>{loc:Loc Key}</c>).</summary>
    public string this[string key] => Get(key);

    public string Get(string key)
    {
        if (string.IsNullOrEmpty(key)) return string.Empty;
        if (_effectiveCultureName == SimplifiedChineseCultureName
            && _simplifiedChinese.TryGetValue(key, out var chinese))
            return chinese;
        return _english.TryGetValue(key, out var english) ? english : key;
    }

    public string Format(string key, params object?[] args) =>
        string.Format(Culture, Get(key), args);

    /// <summary>
    /// Maps a preference to an available UI culture. "Follow system" supports Simplified
    /// Chinese variants (zh-CN, zh-SG, zh-Hans*, neutral zh); Traditional Chinese locales
    /// aren't translated and fall back to English rather than showing the wrong script.
    /// </summary>
    public static string ResolveCultureName(AppLanguage preference, CultureInfo systemUiCulture) =>
        preference switch
        {
            AppLanguage.English => EnglishCultureName,
            AppLanguage.SimplifiedChinese => SimplifiedChineseCultureName,
            _ => IsSimplifiedChinese(systemUiCulture)
                ? SimplifiedChineseCultureName
                : EnglishCultureName,
        };

    public static bool IsSimplifiedChinese(CultureInfo culture)
    {
        for (var current = culture; current is not null && current.Name.Length > 0; current = current.Parent)
        {
            var name = current.Name;
            if (name.Equals("zh-Hans", StringComparison.OrdinalIgnoreCase)
                || name.StartsWith("zh-Hans-", StringComparison.OrdinalIgnoreCase)
                || name.Equals("zh-CN", StringComparison.OrdinalIgnoreCase)
                || name.Equals("zh-SG", StringComparison.OrdinalIgnoreCase))
                return true;
            if (name.Equals("zh-Hant", StringComparison.OrdinalIgnoreCase)
                || name.StartsWith("zh-Hant-", StringComparison.OrdinalIgnoreCase)
                || name.Equals("zh-TW", StringComparison.OrdinalIgnoreCase)
                || name.Equals("zh-HK", StringComparison.OrdinalIgnoreCase)
                || name.Equals("zh-MO", StringComparison.OrdinalIgnoreCase))
                return false;
        }

        // Neutral "zh" has no script/region; Simplified is the .NET/Windows default.
        return culture.TwoLetterISOLanguageName.Equals("zh", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Applies a language preference immediately. Sets both UI and formatting cultures on the
    /// current thread and as defaults for thread-pool/background work created afterwards.
    /// </summary>
    public void Apply(AppLanguage preference)
    {
        var nextCultureName = ResolveCultureName(preference, _systemUiCulture);
        var cultureChanged = !string.Equals(_effectiveCultureName, nextCultureName, StringComparison.Ordinal);
        var preferenceChanged = Preference != preference;

        Preference = preference;
        _effectiveCultureName = nextCultureName;

        var culture = CultureInfo.GetCultureInfo(nextCultureName);
        CultureInfo.CurrentUICulture = culture;
        CultureInfo.CurrentCulture = culture;
        CultureInfo.DefaultThreadCurrentUICulture = culture;
        CultureInfo.DefaultThreadCurrentCulture = culture;

        if (!cultureChanged && !preferenceChanged) return;

        Revision++;
        // All indexer-bound strings may have changed.
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs("Item[]"));
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(LanguageOptions)));
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Revision)));
        if (cultureChanged) LanguageChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>All keys in the neutral (English) table; used by tests to check translation coverage.</summary>
    public IReadOnlyDictionary<string, string> EnglishStrings => _english;

    public IReadOnlyDictionary<string, string> SimplifiedChineseStrings => _simplifiedChinese;

    private static Dictionary<string, string> LoadStrings(string cultureName)
    {
        var assembly = typeof(LocalizationService).Assembly;
        using var stream = assembly.GetManifestResourceStream(ResourcePrefix + cultureName + ".json")
            ?? throw new InvalidOperationException(
                $"Missing embedded localization resource '{ResourcePrefix}{cultureName}.json'.");
        using var reader = new StreamReader(stream);
        return JsonSerializer.Deserialize<Dictionary<string, string>>(reader.ReadToEnd())
            ?? throw new InvalidOperationException($"The '{cultureName}' localization resource is empty.");
    }
}
