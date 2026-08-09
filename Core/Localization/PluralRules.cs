namespace NtfyDesktop.Core.Localization;

/// <summary>
/// Picks the CLDR plural category for a count, so a translation can carry one form per
/// category instead of English's assumed two.
///
/// Only integer counts reach us (message counts, rule counts, elapsed minutes), so the rules
/// are the integer branch of CLDR's cardinal rules — the fractional cases (which is where the
/// full spec gets hairy) can't occur. Categories used in the translation files are exactly the
/// CLDR names: <c>zero</c>, <c>one</c>, <c>two</c>, <c>few</c>, <c>many</c>, <c>other</c>.
/// A file only supplies the categories its language actually uses; <c>other</c> is required.
/// </summary>
public static class PluralRules
{
    public const string Zero  = "zero";
    public const string One   = "one";
    public const string Two   = "two";
    public const string Few   = "few";
    public const string Many  = "many";
    public const string Other = "other";

    /// <summary>
    /// The plural category for <paramref name="count"/> in <paramref name="languageCode"/>.
    /// Unknown languages get the English two-form rule, which is the safest default: a
    /// translation that only defines <c>other</c> still resolves (see the lookup fallback).
    /// </summary>
    public static string Category(string languageCode, long count)
    {
        var n = Magnitude(count);
        var lang = BaseLanguage(languageCode);

        return lang switch
        {
            // No grammatical plural at all — one form covers every count.
            "ja" or "ko" or "zh" or "th" or "vi" or "id" or "ms" => Other,

            // East Slavic: 1, 21, 31… / 2–4, 22–24… / the rest (incl. 11–14).
            "ru" or "uk" => n % 10 == 1 && n % 100 != 11 ? One
                          : n % 10 is >= 2 and <= 4 && n % 100 is < 12 or > 14 ? Few
                          : Many,

            // Czech and Slovak split 2–4 off as its own form; anything larger is "many".
            "cs" or "sk" => n == 1 ? One
                          : n is >= 2 and <= 4 ? Few
                          : Many,

            // Polish: like the East Slavic rule but 1 is strictly 1 (21 is "many", not "one").
            "pl" => n == 1 ? One
                  : n % 10 is >= 2 and <= 4 && n % 100 is < 12 or > 14 ? Few
                  : Many,

            // Romanian: 0 and 1–19 (mod 100) take the "few" form, which carries "de".
            "ro" => n == 1 ? One
                  : n == 0 || n % 100 is >= 1 and <= 19 ? Few
                  : Other,

            // Arabic uses all six categories.
            "ar" => n == 0 ? Zero
                  : n == 1 ? One
                  : n == 2 ? Two
                  : n % 100 is >= 3 and <= 10 ? Few
                  : n % 100 is >= 11 and <= 99 ? Many
                  : Other,

            // French and Brazilian Portuguese treat 0 as singular.
            "fr" => n <= 1 ? One : Other,
            "pt" => IsBrazilian(languageCode) && n <= 1 ? One : n == 1 ? One : Other,

            _ => n == 1 ? One : Other,
        };
    }

    /// <summary>
    /// The CLDR <em>ordinal</em> category for <paramref name="count"/> — what a
    /// <c>selectordinal</c> message selects on. These are a different table from the cardinal
    /// rules above, not a variation on them: English cardinal has two forms (1 / everything
    /// else) while English ordinal has four (1st, 2nd, 3rd, 4th), so reusing the cardinal rule
    /// would render "2th".
    ///
    /// Most languages have no ordinal distinction at all and take <c>other</c> throughout, which
    /// is also the default for a language not listed here.
    /// </summary>
    public static string OrdinalCategory(string languageCode, long count)
    {
        var n = Magnitude(count);

        return BaseLanguage(languageCode) switch
        {
            // 1st, 21st, 31st… / 2nd, 22nd… / 3rd, 23rd… / 4th, and the teens throughout.
            "en" => n % 10 == 1 && n % 100 != 11 ? One
                  : n % 10 == 2 && n % 100 != 12 ? Two
                  : n % 10 == 3 && n % 100 != 13 ? Few
                  : Other,

            // Italian singles out the ordinals that take "-esimo" irregularly.
            "it" => n is 8 or 11 or 80 or 800 ? Many : Other,

            // Ukrainian: третій and its multiples take their own form.
            "uk" => n % 10 == 3 && n % 100 != 13 ? Few : Other,

            // French distinguishes premier from the rest.
            "fr" => n == 1 ? One : Other,

            _ => Other,
        };
    }

    /// <summary>Categories to try, in order, for a count — the exact one first, then the
    /// universal <c>other</c>. Lets a translator supply only the forms their language needs.</summary>
    public static IEnumerable<string> CategoryChain(string languageCode, long count)
    {
        var category = Category(languageCode, count);
        yield return category;
        if (category != Other) yield return Other;
    }

    /// <summary>
    /// The count's distance from zero. Unsigned because <see cref="Math.Abs(long)"/> throws on
    /// <see cref="long.MinValue"/>, and a formatter that throws on one input value is a formatter
    /// that crashes a window (see <see cref="MessageFormat"/>, which promises never to throw).
    /// </summary>
    private static ulong Magnitude(long count) =>
        count < 0 ? unchecked((ulong)-(count + 1)) + 1 : (ulong)count;

    private static string BaseLanguage(string code)
    {
        var dash = code.IndexOf('-');
        return (dash < 0 ? code : code[..dash]).ToLowerInvariant();
    }

    private static bool IsBrazilian(string code) =>
        code.EndsWith("-BR", StringComparison.OrdinalIgnoreCase);
}
