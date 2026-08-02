using System.Reflection;
using System.Text.Json;
using NtfyDesktop.Core.Localization;

namespace NtfyDesktop.Tests.Localization;

/// <summary>
/// Guards the translation files against the ways they rot: a language listed in the picker
/// with no file behind it, a file that drifted out of sync with English, or a plural entry
/// whose forms the engine can't use. These are the failures a reviewer can't catch by eye —
/// the app doesn't crash on them, it just quietly shows English (or a raw key).
/// </summary>
public class TranslationFileTests
{
    private const string ResourcePrefix = "NtfyDesktop.Localization.";

    private static readonly HashSet<string> PluralCategories =
        ["zero", "one", "two", "few", "many", "other"];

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
        Assert.False(json is null, $"No embedded translation for '{code}' — it is listed in AppLanguages.All.");

        var entries = Parse(json!);
        Assert.NotEmpty(entries);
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

    [Theory]
    [MemberData(nameof(LanguageCodes))]
    public void EveryPluralEntry_CoversTheFormsItsLanguageProduces(string code)
    {
        foreach (var (key, value) in Parse(ReadEmbedded(code)!))
        {
            if (value.ValueKind != JsonValueKind.Object) continue;

            var forms = value.EnumerateObject().Select(p => p.Name).ToHashSet(StringComparer.Ordinal);

            var unknown = forms.Except(PluralCategories).ToList();
            Assert.True(unknown.Count == 0, $"'{code}' / '{key}': not CLDR plural categories: {string.Join(", ", unknown)}");

            // A count with no matching form falls back to "other" (see LocalizationManager),
            // so a file is complete when it either spells every category its rule can produce
            // or supplies "other" as the catch-all.
            var produced = Enumerable.Range(0, 201).Select(n => PluralRules.Category(code, n)).ToHashSet(StringComparer.Ordinal);
            Assert.True(forms.IsSupersetOf(produced) || forms.Contains(PluralRules.Other),
                $"'{code}' / '{key}': has [{string.Join(", ", forms.Order())}] but the rule produces " +
                $"[{string.Join(", ", produced.Order())}] and there is no \"other\" to fall back on.");
        }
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
    // Nothing close — English.
    [InlineData("is-IS", "en")]
    public void For_ResolvesCultureToTheClosestShippedLanguage(string culture, string expected) =>
        Assert.Equal(expected, AppLanguages.For(new System.Globalization.CultureInfo(culture)).Code);

    private static string? ReadEmbedded(string code)
    {
        var assembly = typeof(AppLanguages).GetTypeInfo().Assembly;
        using var stream = assembly.GetManifestResourceStream(ResourcePrefix + code + ".json");
        if (stream is null) return null;
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }

    private static Dictionary<string, JsonElement> Parse(string json)
    {
        using var document = JsonDocument.Parse(json);
        return document.RootElement.EnumerateObject().ToDictionary(p => p.Name, p => p.Value.Clone(), StringComparer.Ordinal);
    }
}
