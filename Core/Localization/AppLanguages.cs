using System.Globalization;

namespace NtfyDesktop.Core.Localization;

/// <summary>
/// A UI language the app can display. <see cref="Code"/> is a BCP-47 tag and doubles as the
/// name of the translation file (<c>Core/Localization/Strings/&lt;code&gt;.json</c>), so adding
/// a language is: drop in the file, add a row to <see cref="AppLanguages.All"/>.
/// </summary>
/// <param name="Code">BCP-47 tag — also the translation file name (e.g. <c>pt-BR</c>).</param>
/// <param name="NativeName">Endonym, shown in the picker (a user looking for their language
/// recognises it faster than the English name).</param>
/// <param name="EnglishName">English name, for docs and the picker's secondary label.</param>
/// <param name="Reviewed">A speaker of the language has read the file through. False means it
/// was produced with machine help and nobody has checked it — the picker says so, because a
/// user is better placed to judge a rough translation than to be surprised by one.</param>
/// <param name="RightToLeft">Script direction — flips <see cref="System.Windows.FlowDirection"/>.</param>
public sealed record AppLanguage(
    string Code,
    string NativeName,
    string EnglishName,
    bool Reviewed = false,
    bool RightToLeft = false);

/// <summary>
/// The catalogue of shipped languages and the "which one do we start in?" resolution.
///
/// The set is the tier desktop software is conventionally localised to — FIGS (French,
/// Italian, German, Spanish) plus CJK, Brazilian Portuguese and the larger European
/// languages. It is deliberately a short, curated list rather than "every language we
/// could produce": each entry is a file someone has to keep in step with
/// <see cref="BaseCode"/>, so breadth is a maintenance cost, not a free win. Adding one is
/// a JSON file plus a row here.
/// </summary>
public static class AppLanguages
{
    /// <summary><see cref="Settings.AppSettings.Language"/>'s value for "follow Windows".
    /// Empty rather than a sentinel string so a fresh settings.json auto-detects.</summary>
    public const string Auto = "";

    /// <summary>The base language. Its file is the key set every other file is checked against,
    /// and the fallback for any key a translation is missing.</summary>
    public const string BaseCode = "en";

    public static IReadOnlyList<AppLanguage> All { get; } =
    [
        new("cs",    "Čeština",              "Czech"),
        new("de",    "Deutsch",              "German"),
        new("en",    "English",              "English",              Reviewed: true),
        new("es",    "Español",              "Spanish"),
        new("fr",    "Français",             "French"),
        new("it",    "Italiano",             "Italian"),
        new("ja",    "日本語",                "Japanese"),
        new("ko",    "한국어",                 "Korean"),
        new("nl",    "Nederlands",           "Dutch"),
        new("pl",    "Polski",               "Polish"),
        new("pt-BR", "Português (Brasil)",   "Portuguese (Brazil)"),
        new("ru",    "Русский",              "Russian",              Reviewed: true),
        new("tr",    "Türkçe",               "Turkish"),
        new("uk",    "Українська",           "Ukrainian",            Reviewed: true),
        new("zh-CN", "简体中文",               "Chinese (Simplified)"),
        new("zh-TW", "繁體中文",               "Chinese (Traditional)"),
    ];

    public static AppLanguage Base { get; } = Find(BaseCode)!;

    public static AppLanguage? Find(string? code) =>
        string.IsNullOrEmpty(code)
            ? null
            : All.FirstOrDefault(l => string.Equals(l.Code, code, StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// Resolves the language to start in. A non-empty <paramref name="preference"/> (the user's
    /// explicit pick) wins; otherwise we auto-detect from Windows' UI language — this is what
    /// makes a fresh install come up already translated, with no first-run prompt.
    /// </summary>
    public static AppLanguage Resolve(string? preference, IReadOnlyList<AppLanguage>? available = null)
    {
        var pool = available ?? All;

        if (!string.IsNullOrEmpty(preference))
        {
            var picked = pool.FirstOrDefault(l => string.Equals(l.Code, preference, StringComparison.OrdinalIgnoreCase));
            if (picked is not null) return picked;
            // A saved language that no longer exists (file removed, code renamed) falls
            // through to auto-detection rather than leaving the app untranslated.
        }

        return Detect(pool);
    }

    /// <summary>
    /// The process UI culture as it was before we touched it, which is the one Windows chose.
    /// <see cref="LocalizationManager.Apply"/> overwrites <see cref="CultureInfo.CurrentUICulture"/>
    /// with whatever language is now in use, so reading it later reports our own choice back to
    /// us: "same as Windows" would never move off the current language and would name the wrong
    /// one in the picker. Captured once, before the first apply.
    /// </summary>
    private static CultureInfo? _systemUiCulture;

    /// <summary>Records the OS display language. Called by <see cref="LocalizationManager.Initialize"/>
    /// before it applies anything; later calls are ignored so a second one can't capture a
    /// culture we set ourselves.</summary>
    public static void CaptureSystemCulture() => _systemUiCulture ??= CultureInfo.CurrentUICulture;

    /// <summary>
    /// Best match for the Windows UI language. The captured display language is tried first;
    /// InstalledUICulture is the Windows install language and only a backstop (the two differ
    /// when a user has added a display language on top of a differently-localised Windows).
    /// </summary>
    public static AppLanguage Detect(IReadOnlyList<AppLanguage>? available = null)
    {
        var pool = available ?? All;

        foreach (var culture in new[] { _systemUiCulture ?? CultureInfo.CurrentUICulture, CultureInfo.InstalledUICulture })
        {
            if (culture is null) continue;
            if (Match(culture, pool) is { } hit) return hit;
        }

        return Fallback(pool);
    }

    /// <summary>The closest shipped language for a specific culture, English if nothing is
    /// close. <see cref="Detect"/> is this applied to the current Windows UI language.</summary>
    public static AppLanguage For(CultureInfo culture, IReadOnlyList<AppLanguage>? available = null)
    {
        var pool = available ?? All;
        return Match(culture, pool) ?? Fallback(pool);
    }

    private static AppLanguage Fallback(IReadOnlyList<AppLanguage> pool) =>
        pool.FirstOrDefault(l => l.Code == BaseCode) ?? pool[0];

    private static AppLanguage? Match(CultureInfo culture, IReadOnlyList<AppLanguage> pool)
    {
        foreach (var candidate in Candidates(culture))
        {
            var hit = pool.FirstOrDefault(l => string.Equals(l.Code, candidate, StringComparison.OrdinalIgnoreCase));
            if (hit is not null) return hit;
        }

        // Last resort: any shipped variant of the same language. This is what makes a
        // pt-PT system land on pt-BR and an es-MX system on es, rather than falling all the
        // way back to English just because we don't ship that exact region.
        var two = culture.TwoLetterISOLanguageName;
        return string.IsNullOrEmpty(two)
            ? null
            : pool.FirstOrDefault(l => string.Equals(PrimarySubtag(l.Code), two, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>
    /// Codes to try for a culture, most specific first: the full tag, then the parent chain
    /// (pt-BR → pt), then the bare two-letter code. Chinese is special-cased because it splits
    /// by script rather than by the language tag — zh alone doesn't say which one to use.
    /// </summary>
    private static IEnumerable<string> Candidates(CultureInfo culture)
    {
        var name = culture.Name;                        // e.g. "pt-BR", "zh-Hans-CN", "" (invariant)
        var two = culture.TwoLetterISOLanguageName;     // e.g. "pt", "zh"

        if (!string.IsNullOrEmpty(name)) yield return name;

        if (string.Equals(two, "zh", StringComparison.OrdinalIgnoreCase))
        {
            // Traditional is used in TW/HK/MO, Simplified everywhere else.
            var traditional = name.Contains("Hant", StringComparison.OrdinalIgnoreCase)
                              || Region(name) is "TW" or "HK" or "MO";
            yield return traditional ? "zh-TW" : "zh-CN";
            yield break;
        }

        var parent = culture.Parent;
        while (parent is not null && !string.IsNullOrEmpty(parent.Name))
        {
            yield return parent.Name;
            parent = parent.Parent;
        }

        if (!string.IsNullOrEmpty(two)) yield return two;
    }

    /// <summary>The language part of a code ("pt-BR" → "pt").</summary>
    private static string PrimarySubtag(string code)
    {
        var dash = code.IndexOf('-');
        return dash < 0 ? code : code[..dash];
    }

    /// <summary>The region subtag of a culture name ("pt-BR" → "BR"), or null when it has none.</summary>
    private static string? Region(string cultureName)
    {
        var parts = cultureName.Split('-');
        // Region is the last subtag when it looks like one (2 letters or 3 digits, e.g. es-419).
        var last = parts.Length > 1 ? parts[^1] : null;
        return last is { Length: 2 or 3 } ? last.ToUpperInvariant() : null;
    }
}
