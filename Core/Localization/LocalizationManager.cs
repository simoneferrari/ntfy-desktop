using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Text.Json;
using System.Windows;

namespace NtfyDesktop.Core.Localization;

/// <summary>
/// Holds the active language and resolves keys to strings. Single instance because XAML has to
/// reach it without a DataContext (see <see cref="TrExtension"/>).
///
/// Strings live in flat JSON files, one per language, embedded in the assembly. A file with the
/// same name under <c>&lt;data folder&gt;\lang\</c> is layered on top, so a user can correct or
/// add a translation without a rebuild — and a file there whose code isn't shipped shows up as
/// an extra language in the picker. Same idea as the bundled-then-overridable providers.json.
///
/// Switching language is live: <see cref="Revision"/> changes, every <c>{loc:Tr}</c> binding
/// re-evaluates, and no restart is needed.
/// </summary>
public sealed class LocalizationManager : INotifyPropertyChanged
{
    /// <summary>Sub-folder of the app data folder scanned for user-supplied translations.</summary>
    public const string UserFolderName = "lang";

    /// <summary>Reserved keys carrying the file's own metadata rather than UI text.</summary>
    private const string MetaNativeName  = "_meta.nativeName";
    private const string MetaEnglishName = "_meta.englishName";
    private const string MetaRightToLeft = "_meta.rightToLeft";

    private static readonly string ResourcePrefix = "NtfyDesktop.Localization.";

    public static LocalizationManager Instance { get; } = new();

    // The base (English) set, kept separate so a translation missing a key falls back to
    // readable English rather than a raw key.
    private IReadOnlyDictionary<string, string> _base = new Dictionary<string, string>(StringComparer.Ordinal);
    private IReadOnlyDictionary<string, string> _strings = new Dictionary<string, string>(StringComparer.Ordinal);

    private string? _userFolder;
    private List<AppLanguage> _available = [.. AppLanguages.All];
    private bool _initialized;

    private LocalizationManager()
    {
        Language = AppLanguages.Base;
    }

    /// <summary>Every language the picker offers: the shipped set plus any user-supplied file.</summary>
    public IReadOnlyList<AppLanguage> Available => _available;

    /// <summary>The language currently displayed (never null — falls back to English).</summary>
    public AppLanguage Language { get; private set; }

    /// <summary>What the user picked: a language code, or <see cref="AppLanguages.Auto"/> for
    /// "follow Windows". Kept distinct from <see cref="Language"/> so "Auto" stays sticky when
    /// the system language later changes.</summary>
    public string Selection { get; private set; } = AppLanguages.Auto;

    public bool IsAutomatic => Selection.Length == 0;

    /// <summary>Layout direction for the active language — Arabic mirrors the whole UI.</summary>
    public FlowDirection FlowDirection =>
        Language.RightToLeft ? FlowDirection.RightToLeft : FlowDirection.LeftToRight;

    /// <summary>Bumped whenever the language changes. <see cref="TrExtension"/> binds to it, so
    /// raising it is what re-translates every string already on screen.</summary>
    public int Revision { get; private set; }

    /// <summary>Indexer form of <see cref="Get"/>, for binding directly from XAML.</summary>
    public string this[string key] => Get(key);

    public event PropertyChangedEventHandler? PropertyChanged;

    /// <summary>
    /// Raised after the language changed. Bound XAML re-translates itself through
    /// <see cref="Revision"/>; this is for the text that isn't a binding — strings a view model
    /// computed once, the tray menu, anything built in code. Subscribers are app-lifetime
    /// singletons, so there's no unsubscribe path (and nothing to leak).
    /// </summary>
    public event Action? LanguageChanged;

    /// <summary>
    /// Loads the string tables and applies the starting language. Call once, before any window
    /// is created, so the first frame is already translated.
    /// </summary>
    /// <param name="userFolder">App data folder; user translations are read from its
    /// <c>lang</c> sub-folder. Null skips user translations entirely.</param>
    /// <param name="preference">Saved language code, or <see cref="AppLanguages.Auto"/> to
    /// detect from Windows.</param>
    public void Initialize(string? userFolder, string? preference)
    {
        _initialized = true;
        // Before anything can overwrite it: Apply below sets the process UI culture, and after
        // that there is no way left to ask what Windows was actually set to.
        AppLanguages.CaptureSystemCulture();
        _userFolder = userFolder is null ? null : Path.Combine(userFolder, UserFolderName);
        _base = Load(AppLanguages.BaseCode) ?? new Dictionary<string, string>(StringComparer.Ordinal);
        _available = BuildAvailable();
        Apply(preference);
    }

    /// <summary>
    /// Loads the English table on first lookup when <see cref="Initialize"/> was never called.
    /// Keeps non-UI consumers — unit tests, and any code path that runs before startup gets to
    /// the language setting — returning real text instead of raw keys.
    /// </summary>
    private void EnsureInitialized()
    {
        if (_initialized) return;
        Initialize(userFolder: null, preference: AppLanguages.BaseCode);
    }

    /// <summary>
    /// Switches language. <paramref name="selection"/> is a code from <see cref="Available"/>,
    /// or <see cref="AppLanguages.Auto"/> to re-detect from Windows. Safe to call at any time —
    /// the UI updates in place.
    /// </summary>
    public void Apply(string? selection)
    {
        Selection = selection ?? AppLanguages.Auto;
        Language = AppLanguages.Resolve(Selection, _available);
        _strings = Load(Language.Code) ?? _base;

        // Framework-generated text (exception messages, some built-in dialogs) follows the UI
        // culture. Formatting culture is deliberately left alone: which language the app speaks
        // and how the user wants dates and numbers written are separate choices, and Windows
        // keeps them separate too.
        if (TryCulture(Language.Code) is { } culture)
        {
            CultureInfo.DefaultThreadCurrentUICulture = culture;
            CultureInfo.CurrentUICulture = culture;
        }

        Revision++;
        Raise(nameof(Selection));
        Raise(nameof(Language));
        Raise(nameof(IsAutomatic));
        Raise(nameof(FlowDirection));
        Raise(nameof(Revision));
        Raise("Item[]");   // refreshes every indexer binding

        ApplyFlowDirection();
        LanguageChanged?.Invoke();
    }

    /// <summary>The string for <paramref name="key"/>, falling back to English and finally to
    /// the key itself (a missing key should be obvious, never an empty label).</summary>
    public string Get(string key)
    {
        EnsureInitialized();
        if (_strings.TryGetValue(key, out var value)) return value;
        if (_base.TryGetValue(key, out var fallback)) return fallback;
        return key;
    }

    /// <summary>The English string for <paramref name="key"/>, ignoring the active language and
    /// any user override. For the rare caller that has to recover from a translation being
    /// unusable rather than merely wrong.</summary>
    public string GetBase(string key)
    {
        EnsureInitialized();
        return _base.TryGetValue(key, out var value) ? value : key;
    }

    /// <summary>
    /// The string for <paramref name="key"/> with its ICU placeholders filled from
    /// <paramref name="args"/>. Arguments are positional, so a message refers to them by index
    /// (<c>{0}</c>, or <c>{0, plural, …}</c> when the wording depends on a count).
    ///
    /// Numbers and dates are formatted with the *regional* culture, not the UI language: the
    /// app speaking English doesn't mean the user wants 1,234.5 instead of 1 234,5.
    /// </summary>
    public string Format(string key, params object?[] args)
    {
        var template = Get(key);
        return args.Length == 0 && !template.Contains('{')
            ? template
            : MessageFormat.Format(template, args, Language.Code, CultureInfo.CurrentCulture);
    }

    // ===== Loading =====

    /// <summary>
    /// Reads a language file: the embedded copy first, then the user's copy layered over it, so
    /// a partial user file only overrides the keys it actually defines.
    /// </summary>
    private Dictionary<string, string>? Load(string code)
    {
        var embedded = ReadEmbedded(code);
        var user = ReadUserFile(code);

        if (embedded is null && user is null) return null;

        var merged = embedded ?? new Dictionary<string, string>(StringComparer.Ordinal);
        if (user is not null)
            foreach (var (key, value) in user)
                merged[key] = value;

        return merged;
    }

    private static Dictionary<string, string>? ReadEmbedded(string code)
    {
        var assembly = Assembly.GetExecutingAssembly();
        using var stream = assembly.GetManifestResourceStream(ResourcePrefix + code + ".json");
        if (stream is null) return null;

        using var reader = new StreamReader(stream);
        return Parse(reader.ReadToEnd());
    }

    private Dictionary<string, string>? ReadUserFile(string code)
    {
        if (_userFolder is null) return null;

        var path = Path.Combine(_userFolder, code + ".json");
        if (!File.Exists(path)) return null;

        // A hand-edited file is expected to be broken sometimes; a bad one is ignored, never fatal.
        try { return Parse(File.ReadAllText(path)); }
        catch { return null; }
    }

    /// <summary>
    /// Parses a translation file. A value is either the string itself, or an object carrying
    /// <c>text</c> alongside a <c>context</c> note. Only the source file spells out contexts —
    /// they describe where a string appears so a translator can tell "Open" the verb from "Open"
    /// the adjective, and duplicating them into every translation would only invite drift. Both
    /// shapes are accepted everywhere so a file can carry notes if its translator wants them.
    /// </summary>
    private static Dictionary<string, string>? Parse(string json)
    {
        Dictionary<string, string> result = new(StringComparer.Ordinal);

        try
        {
            using var document = JsonDocument.Parse(json, new JsonDocumentOptions
            {
                CommentHandling = JsonCommentHandling.Skip,
                AllowTrailingCommas = true,
            });

            if (document.RootElement.ValueKind != JsonValueKind.Object) return null;

            foreach (var property in document.RootElement.EnumerateObject())
            {
                switch (property.Value.ValueKind)
                {
                    case JsonValueKind.String:
                        result[property.Name] = property.Value.GetString() ?? string.Empty;
                        break;

                    case JsonValueKind.Object
                        when property.Value.TryGetProperty("text", out var text)
                             && text.ValueKind == JsonValueKind.String:
                        result[property.Name] = text.GetString() ?? string.Empty;
                        break;
                }
            }
        }
        catch (JsonException)
        {
            return null;
        }

        return result;
    }

    /// <summary>
    /// The shipped catalogue plus any user file for a code we don't ship. An unknown file
    /// describes itself through its <c>_meta.*</c> keys, so a community translation can appear
    /// in the picker under its own name.
    /// </summary>
    private List<AppLanguage> BuildAvailable()
    {
        List<AppLanguage> languages = [.. AppLanguages.All];

        if (_userFolder is null || !Directory.Exists(_userFolder)) return languages;

        foreach (var path in Directory.EnumerateFiles(_userFolder, "*.json"))
        {
            var code = Path.GetFileNameWithoutExtension(path);
            if (code.Length == 0) continue;
            if (languages.Any(l => string.Equals(l.Code, code, StringComparison.OrdinalIgnoreCase))) continue;

            var strings = ReadUserFile(code);
            if (strings is null) continue;

            languages.Add(new AppLanguage(
                code,
                strings.GetValueOrDefault(MetaNativeName, code),
                strings.GetValueOrDefault(MetaEnglishName, code),
                // The unreviewed marker is this project warning about its own files. A file the
                // user put there themselves is not ours to label.
                Reviewed: true,
                RightToLeft: string.Equals(strings.GetValueOrDefault(MetaRightToLeft), "true", StringComparison.OrdinalIgnoreCase)));
        }

        return [.. languages.OrderBy(l => l.EnglishName, StringComparer.OrdinalIgnoreCase)];
    }

    // ===== Right-to-left =====

    /// <summary>
    /// Mirrors every open window for an RTL language. Windows created later pick it up through
    /// <see cref="AttachWindowHook"/>; this call covers the ones already on screen when the
    /// user switches language.
    /// </summary>
    private void ApplyFlowDirection()
    {
        if (Application.Current is not { } app) return;

        foreach (var window in app.Windows.OfType<Window>())
            window.FlowDirection = FlowDirection;
    }

    /// <summary>
    /// Makes every window adopt the language's direction as it loads. A class handler is used
    /// rather than touching each window: dialogs are constructed all over the app, and one that
    /// forgot the call would come up mirrored the wrong way.
    /// </summary>
    public static void AttachWindowHook() =>
        EventManager.RegisterClassHandler(typeof(Window), FrameworkElement.LoadedEvent,
            new RoutedEventHandler((sender, _) =>
            {
                if (sender is Window window) window.FlowDirection = Instance.FlowDirection;
            }));

    private static CultureInfo? TryCulture(string code)
    {
        // es-419 is a real BCP-47 tag but not always a known Windows culture; a language we
        // can't map just leaves the UI culture untouched.
        try { return CultureInfo.GetCultureInfo(code); }
        catch (CultureNotFoundException) { return null; }
    }

    private void Raise(string property) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(property));
}
