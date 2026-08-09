using System.Globalization;
using System.Reflection;
using System.Text.Json;
using NtfyDesktop.Core.Localization;

namespace NtfyDesktop.Tests.Localization;

/// <summary>
/// Guards the translation files against the ways they rot: a language listed in the picker with
/// no file behind it, a file that drifted out of sync with English, or a message whose ICU
/// pattern is malformed. None of these crash the app, they just quietly show English or a raw
/// key, which is exactly why they need a test rather than a reviewer's eye.
/// </summary>
public class TranslationFileTests
{
    private const string ResourcePrefix = "NtfyDesktop.Localization.";

    public static TheoryData<string> LanguageCodes()
    {
        var data = new TheoryData<string>();
        foreach (var language in AppLanguages.All) data.Add(language.Code);
        return data;
    }

    [Theory]
    [MemberData(nameof(LanguageCodes))]
    public void EveryListedLanguage_HasAFileThatParses(string code)
    {
        var json = ReadEmbedded(code);
        Assert.False(json is null, $"No embedded translation for '{code}', which is listed in AppLanguages.All.");
        Assert.NotEmpty(Parse(json!));
    }

    [Theory]
    [MemberData(nameof(LanguageCodes))]
    public void EveryLanguage_HasExactlyTheBaseKeySet(string code)
    {
        var baseKeys = Parse(ReadEmbedded(AppLanguages.BaseCode)!).Keys.ToHashSet(StringComparer.Ordinal);
        var keys = Parse(ReadEmbedded(code)!).Keys.ToHashSet(StringComparer.Ordinal);

        var missing = baseKeys.Except(keys).Order().ToList();
        var extra = keys.Except(baseKeys).Order().ToList();

        Assert.True(missing.Count == 0, $"'{code}' is missing: {string.Join(", ", missing)}");
        Assert.True(extra.Count == 0, $"'{code}' has keys English doesn't: {string.Join(", ", extra)}");
    }

    /// <summary>
    /// A malformed pattern comes back unchanged from the formatter, so a message that still
    /// contains its own braces after formatting either failed to parse or refers to an argument
    /// the call site never passes. Both are bugs in the file.
    /// </summary>
    [Theory]
    [MemberData(nameof(LanguageCodes))]
    public void EveryMessage_IsWellFormedIcu(string code)
    {
        var broken = new List<string>();

        foreach (var (key, text) in Parse(ReadEmbedded(code)!))
        {
            if (key.StartsWith('_') || !text.Contains('{')) continue;

            // Six arguments covers every call site; a count is always argument 0.
            object?[] args = [2, "a", "b", "c", "d", "e"];
            var formatted = MessageFormat.Format(text, args, code, CultureInfo.InvariantCulture);

            if (formatted.Contains('{') || formatted.Contains('}')) broken.Add($"{key} -> {formatted}");
        }

        Assert.True(broken.Count == 0, $"'{code}' has malformed messages:\n  {string.Join("\n  ", broken)}");
    }

    /// <summary>
    /// Every language a plural message is translated into has to spell out the forms that
    /// language actually uses. English needs two, Russian three, Japanese one -- getting this
    /// wrong is silent, the message just reads wrong for some counts.
    /// </summary>
    [Theory]
    [MemberData(nameof(LanguageCodes))]
    public void EveryPluralMessage_CoversTheFormsItsLanguageProduces(string code)
    {
        var produced = Enumerable.Range(0, 201)
            .Select(n => PluralRules.Category(code, n))
            .ToHashSet(StringComparer.Ordinal);

        var gaps = new List<string>();

        foreach (var (key, text) in Parse(ReadEmbedded(code)!))
        {
            if (!text.Contains(", plural,", StringComparison.Ordinal)) continue;
            if (text.Contains("other {", StringComparison.Ordinal)) continue; // "other" catches everything

            var missing = produced.Where(c => !text.Contains($"{c} {{", StringComparison.Ordinal)).ToList();
            if (missing.Count > 0) gaps.Add($"{key} is missing: {string.Join(", ", missing)}");
        }

        Assert.True(gaps.Count == 0, $"'{code}':\n  {string.Join("\n  ", gaps)}");
    }

    /// <summary>
    /// Every message that takes arguments carries a note in the source file saying what they are.
    /// "Save" needs no explanation; "{0} · {1}" cannot be translated correctly without one, and
    /// swapping the two is the kind of mistake that only shows up in a released build. The
    /// generator warns about this too -- this is the copy that fails CI.
    /// </summary>
    [Fact]
    public void EveryMessageWithArguments_IsDocumented()
    {
        using var document = JsonDocument.Parse(ReadEmbedded(AppLanguages.BaseCode)!);

        var undocumented = document.RootElement.EnumerateObject()
            .Where(p => !p.Name.StartsWith('_'))
            .Where(p => TextOf(p.Value).Contains('{'))
            .Where(p => p.Value.ValueKind != JsonValueKind.Object
                        || !p.Value.TryGetProperty("context", out var c)
                        || string.IsNullOrWhiteSpace(c.GetString()))
            .Select(p => p.Name)
            .Order()
            .ToList();

        Assert.True(undocumented.Count == 0,
            $"en.json is missing a context for:\n  {string.Join("\n  ", undocumented)}");
    }

    /// <summary>
    /// ICU has no equivalent of string.Format's "{0:g}" -- the colon and everything after it is
    /// read as part of the argument name, which then matches nothing and formats as empty. The
    /// value silently disappears from the message, so the call site has to format it first.
    /// </summary>
    [Theory]
    [MemberData(nameof(LanguageCodes))]
    public void NoMessage_UsesDotNetFormatSpecifiers(string code)
    {
        var offenders = Parse(ReadEmbedded(code)!)
            .Where(pair => System.Text.RegularExpressions.Regex.IsMatch(pair.Value, @"\{\s*\d+\s*:"))
            .Select(pair => $"{pair.Key} -> {pair.Value}")
            .Order()
            .ToList();

        Assert.True(offenders.Count == 0,
            $"'{code}' formats arguments the .NET way, which ICU drops:\n  {string.Join("\n  ", offenders)}");
    }

    /// <summary>
    /// A handful of keys are built from a value at runtime instead of a LocKeys constant, so the
    /// compiler cannot keep them alive. These are all of them.
    /// </summary>
    [Fact]
    public void KeysBuiltAtRuntime_AllExist()
    {
        var keys = Parse(ReadEmbedded(AppLanguages.BaseCode)!).Keys;

        // The kind chip in the rule editor (RuleViewModel.KindLabel).
        foreach (var kind in new[] { "Match", "Correlate", "Expect" })
            Assert.Contains($"Rules.Kind.{kind}", keys);

        // The "matched by the key from the ..." clause (PackSummarizer).
        foreach (var field in Enum.GetNames<Features.Rules.Model.KeyField>())
            Assert.Contains($"Rules.Summary.KeyFrom.{field}", keys);
    }

    public static TheoryData<Type> LocalizedEnums()
    {
        // Every Enum.<Type>.* group in the file, resolved back to the type it names. Going this
        // way round means a new enum member fails the test, which is the direction that breaks.
        var data = new TheoryData<Type>();
        var names = Parse(ReadEmbedded(AppLanguages.BaseCode)!).Keys
            .Where(k => k.StartsWith("Enum.", StringComparison.Ordinal))
            .Select(k => k.Split('.')[1])
            .Distinct(StringComparer.Ordinal);

        foreach (var name in names)
        {
            var type = typeof(AppLanguages).Assembly.GetTypes()
                .FirstOrDefault(t => t.IsEnum && t.Name == name);
            Assert.True(type is not null, $"en.json has Enum.{name}.* keys but no enum called {name}.");
            data.Add(type!);
        }

        return data;
    }

    /// <summary>Enum names are shown through Loc.Enum, which builds the key from the value —
    /// adding a member with no key shows the raw key in a combo box.</summary>
    [Theory]
    [MemberData(nameof(LocalizedEnums))]
    public void EveryLocalizedEnumMember_HasAKey(Type type)
    {
        var keys = Parse(ReadEmbedded(AppLanguages.BaseCode)!).Keys;

        foreach (var member in Enum.GetNames(type))
            Assert.Contains($"Enum.{type.Name}.{member}", keys);
    }

    private static string TextOf(JsonElement value) =>
        value.ValueKind switch
        {
            JsonValueKind.String => value.GetString() ?? "",
            JsonValueKind.Object when value.TryGetProperty("text", out var text) => text.GetString() ?? "",
            _ => "",
        };

    /// <summary>
    /// The generated key class is the whole point of keeping JSON honest: referencing a constant
    /// here means a renamed or deleted key stops compiling instead of surfacing as a raw key in
    /// the window. If the generator ever stops running, this file won't build.
    /// </summary>
    [Fact]
    public void GeneratedKeys_MatchTheSourceFile()
    {
        Assert.Equal("Nav.AllTopics", LocKeys.Nav.AllTopics);
        Assert.Equal("Settings.Language.Title", LocKeys.Settings.Language.Title);
        Assert.Equal("Rules.Apply.Confirm", LocKeys.Rules.Apply.Confirm);

        var keys = Parse(ReadEmbedded(AppLanguages.BaseCode)!);
        Assert.Contains(LocKeys.Nav.AllTopics, keys.Keys);
        Assert.Contains(LocKeys.Rules.Apply.Confirm, keys.Keys);
    }

    [Theory]
    // Exact and parent matches.
    [InlineData("ru-RU", "ru")]
    [InlineData("de-AT", "de")]
    // Chinese picks by script, not by the language tag.
    [InlineData("zh-Hans-CN", "zh-CN")]
    [InlineData("zh-TW", "zh-TW")]
    [InlineData("zh-HK", "zh-TW")]
    // A region we don't ship lands on a sibling variant rather than falling to English.
    [InlineData("pt-PT", "pt-BR")]
    [InlineData("es-MX", "es")]
    // Nothing close -- English.
    [InlineData("is-IS", "en")]
    public void For_ResolvesCultureToTheClosestShippedLanguage(string culture, string expected) =>
        Assert.Equal(expected, AppLanguages.For(new CultureInfo(culture)).Code);

    private static string? ReadEmbedded(string code)
    {
        var assembly = typeof(AppLanguages).GetTypeInfo().Assembly;
        using var stream = assembly.GetManifestResourceStream(ResourcePrefix + code + ".json");
        if (stream is null) return null;
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }

    /// <summary>Flattens a file to key -> text, accepting both the bare-string shape and the
    /// documented <c>{ text, context }</c> shape.</summary>
    private static Dictionary<string, string> Parse(string json)
    {
        using var document = JsonDocument.Parse(json);
        var result = new Dictionary<string, string>(StringComparer.Ordinal);

        foreach (var property in document.RootElement.EnumerateObject())
        {
            if (property.Value.ValueKind == JsonValueKind.String)
                result[property.Name] = property.Value.GetString() ?? "";
            else if (property.Value.ValueKind == JsonValueKind.Object
                     && property.Value.TryGetProperty("text", out var text))
                result[property.Name] = text.GetString() ?? "";
        }

        return result;
    }
}
