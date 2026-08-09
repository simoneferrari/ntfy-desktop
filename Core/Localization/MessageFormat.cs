using System.Globalization;
using System.Text;

namespace NtfyDesktop.Core.Localization;

/// <summary>
/// Formats an ICU MessageFormat string. This is a deliberate subset — simple arguments,
/// <c>plural</c> (with <c>offset:</c>), <c>selectordinal</c> and <c>select</c>, nested, with
/// <c>#</c> standing for the count — which is everything the UI actually needs.
///
/// It is hand-written rather than taken from a package because the full spec (date/time/number
/// skeletons, currency) is an order of magnitude more surface than this app uses, and a
/// dependency is a poor trade for one feature. The subset is the interoperable part: these
/// messages parse in any ICU implementation, so a translation platform reads them fine — which
/// only holds if the parts we do implement behave the way ICU says, so they are implemented
/// properly rather than approximately.
///
/// Arguments are positional to match the rest of the app, so a message names them by index:
/// <code>{0, plural, one {# message} other {# messages}}</code>
/// Named arguments parse too (they simply never resolve), so a message copied from elsewhere
/// degrades to its literal text rather than throwing.
/// </summary>
public static class MessageFormat
{
    /// <summary>
    /// Formats <paramref name="pattern"/> against <paramref name="args"/>. Never throws: a
    /// malformed pattern (a user-supplied translation can be anything) returns as much as could
    /// be formatted, because a wrong label beats a crashed window.
    /// </summary>
    public static string Format(string pattern, IReadOnlyList<object?> args, string languageCode, CultureInfo culture)
    {
        try
        {
            var output = new StringBuilder(pattern.Length + 16);
            var position = 0;
            AppendUntilBrace(pattern, ref position, output, args, languageCode, culture,
                closing: false, pluralValue: null, depth: 0);
            return output.ToString();
        }
        catch (FormatException)
        {
            return pattern;
        }
    }

    /// <summary>
    /// How deep one message may nest. Rendering a branch recurses, and a translation file is
    /// user-supplied, so without a ceiling a pattern of a few thousand nested groups overflows
    /// the stack — which is not an exception, it is the process dying with no dialog and no log.
    /// Real messages nest two or three deep.
    /// </summary>
    private const int MaxDepth = 32;

    /// <summary>
    /// Consumes literal text and <c>{…}</c> groups into <paramref name="output"/>. Stops at the
    /// end of the pattern, or — when <paramref name="closing"/> — at the <c>}</c> that closes the
    /// enclosing group, which is what lets plural branches contain further placeholders.
    /// </summary>
    private static void AppendUntilBrace(string pattern, ref int position, StringBuilder output,
        IReadOnlyList<object?> args, string languageCode, CultureInfo culture, bool closing,
        double? pluralValue, int depth)
    {
        if (depth > MaxDepth) throw new FormatException("Nested too deeply.");

        while (position < pattern.Length)
        {
            var c = pattern[position];

            if (c == '}' && closing) return;

            if (c == '\'')
            {
                // ICU quoting: '' is a literal apostrophe; '{' or '}' opens a quoted run that
                // ends at the next lone quote. Anywhere else the quote is just a character,
                // which matters for languages that use it as punctuation.
                position++;
                if (position < pattern.Length && pattern[position] == '\'') { output.Append('\''); position++; continue; }

                if (position < pattern.Length && (pattern[position] == '{' || pattern[position] == '}' || pattern[position] == '#'))
                {
                    while (position < pattern.Length && pattern[position] != '\'') output.Append(pattern[position++]);
                    position++; // closing quote
                    continue;
                }

                output.Append('\'');
                continue;
            }

            if (c == '#' && pluralValue is { } value)
            {
                output.Append(value.ToString(culture));
                position++;
                continue;
            }

            if (c != '{') { output.Append(c); position++; continue; }

            position++; // past '{'
            AppendArgument(pattern, ref position, output, args, languageCode, culture, depth);
        }

        if (closing) throw new FormatException("Unclosed group.");
    }

    private static void AppendArgument(string pattern, ref int position, StringBuilder output,
        IReadOnlyList<object?> args, string languageCode, CultureInfo culture, int depth)
    {
        var name = ReadUntil(pattern, ref position, ',', '}').Trim();

        if (Consume(pattern, ref position, '}'))
        {
            output.Append(FormatSimple(Resolve(name, args), culture));
            return;
        }

        Expect(pattern, ref position, ',');
        var kind = ReadUntil(pattern, ref position, ',', '}').Trim();

        switch (kind)
        {
            case "plural":
            case "selectordinal":
                Expect(pattern, ref position, ',');
                AppendPlural(pattern, ref position, output, args, languageCode, culture,
                    Resolve(name, args), ordinal: kind == "selectordinal", depth);
                return;

            case "select":
                Expect(pattern, ref position, ',');
                AppendSelect(pattern, ref position, output, args, languageCode, culture, Resolve(name, args), depth);
                return;

            default:
                // A type we don't implement (number, date, …). Emit the raw value rather than
                // failing the whole message.
                SkipToGroupEnd(pattern, ref position);
                output.Append(FormatSimple(Resolve(name, args), culture));
                return;
        }
    }

    private static void AppendPlural(string pattern, ref int position, StringBuilder output,
        IReadOnlyList<object?> args, string languageCode, CultureInfo culture, object? value,
        bool ordinal, int depth)
    {
        var count = ToNumber(value);
        var offset = ReadOffset(pattern, ref position);

        // ICU: the category and '#' see the count minus the offset, while an exact =N branch is
        // matched against the count as passed. "one of {0}" phrasing depends on both halves.
        var adjusted = count - offset;
        var category = adjusted is null ? PluralRules.Other
            : ordinal ? PluralRules.OrdinalCategory(languageCode, ToWhole(adjusted.Value))
            : PluralRules.Category(languageCode, ToWhole(adjusted.Value));

        var branches = ReadBranches(pattern, ref position);

        var chosen = count is not null
            && branches.TryGetValue("=" + ToWhole(count.Value).ToString(CultureInfo.InvariantCulture), out var exact)
            ? exact
            : branches.TryGetValue(category, out var byCategory) ? byCategory
            : branches.TryGetValue(PluralRules.Other, out var other) ? other
            : null;

        if (chosen is null) return;

        var branchPosition = 0;
        AppendUntilBrace(chosen, ref branchPosition, output, args, languageCode, culture,
            closing: false, pluralValue: adjusted, depth: depth + 1);
    }

    /// <summary>
    /// Reads an ICU <c>offset:N</c> prefix if the branch list opens with one. Without this the
    /// whole of <c>offset:1 =0 </c> is read as the first branch's key, which silently destroys
    /// that branch and leaves <c>#</c> un-offset.
    /// </summary>
    private static double ReadOffset(string pattern, ref int position)
    {
        SkipWhitespace(pattern, ref position);

        const string prefix = "offset:";
        if (string.CompareOrdinal(pattern, position, prefix, 0, prefix.Length) != 0) return 0;

        position += prefix.Length;
        var digits = ReadUntilWhitespaceOrBrace(pattern, ref position);
        return double.TryParse(digits, NumberStyles.Float, CultureInfo.InvariantCulture, out var value)
            ? value
            : throw new FormatException("Malformed plural offset.");
    }

    private static void AppendSelect(string pattern, ref int position, StringBuilder output,
        IReadOnlyList<object?> args, string languageCode, CultureInfo culture, object? value, int depth)
    {
        var branches = ReadBranches(pattern, ref position);
        var key = value?.ToString() ?? "other";

        var chosen = branches.TryGetValue(key, out var exact) ? exact
            : branches.TryGetValue("other", out var other) ? other
            : null;

        if (chosen is null) return;

        var branchPosition = 0;
        AppendUntilBrace(chosen, ref branchPosition, output, args, languageCode, culture,
            closing: false, pluralValue: null, depth: depth + 1);
    }

    /// <summary>Reads <c>key {text} key {text} …}</c> up to and including the closing brace of
    /// the argument, returning each branch's raw text for later formatting.</summary>
    private static Dictionary<string, string> ReadBranches(string pattern, ref int position)
    {
        var branches = new Dictionary<string, string>(StringComparer.Ordinal);

        while (true)
        {
            SkipWhitespace(pattern, ref position);
            if (position >= pattern.Length) throw new FormatException("Unterminated branch list.");
            if (pattern[position] == '}') { position++; return branches; }

            var key = ReadUntil(pattern, ref position, '{').Trim();
            Expect(pattern, ref position, '{');

            var start = position;
            var depth = 1;
            while (position < pattern.Length && depth > 0)
            {
                var c = pattern[position];
                if (c == '\'' && position + 1 < pattern.Length)
                {
                    // Skip a quoted run so braces inside it don't affect nesting.
                    position++;
                    if (pattern[position] == '\'') { position++; continue; }
                    if (pattern[position] is '{' or '}' or '#')
                    {
                        while (position < pattern.Length && pattern[position] != '\'') position++;
                        position++;
                        continue;
                    }
                    continue;
                }
                if (c == '{') depth++;
                else if (c == '}') depth--;
                position++;
            }
            if (depth != 0) throw new FormatException("Unclosed branch.");

            branches[key] = pattern[start..(position - 1)];
        }
    }

    private static void SkipToGroupEnd(string pattern, ref int position)
    {
        var depth = 1;
        while (position < pattern.Length && depth > 0)
        {
            if (pattern[position] == '{') depth++;
            else if (pattern[position] == '}') depth--;
            position++;
        }
    }

    private static object? Resolve(string name, IReadOnlyList<object?> args) =>
        int.TryParse(name, NumberStyles.None, CultureInfo.InvariantCulture, out var index)
        && index >= 0 && index < args.Count
            ? args[index]
            : null;

    private static string FormatSimple(object? value, CultureInfo culture) => value switch
    {
        null => string.Empty,
        IFormattable formattable => formattable.ToString(null, culture),
        _ => value.ToString() ?? string.Empty,
    };

    private static double? ToNumber(object? value) => value switch
    {
        null => null,
        int i => i,
        long l => l,
        double d => d,
        IConvertible convertible => TryConvert(convertible),
        _ => null,
    };

    private static double? TryConvert(IConvertible value)
    {
        try { return value.ToDouble(CultureInfo.InvariantCulture); }
        catch (Exception e) when (e is FormatException or InvalidCastException or OverflowException) { return null; }
    }

    /// <summary>A count as a whole number, saturating rather than wrapping. A cast alone would
    /// turn a value outside long's range into an arbitrary one, and plural rules would then be
    /// picked from a number nobody passed.</summary>
    private static long ToWhole(double value) =>
        double.IsNaN(value) ? 0
        : value >= long.MaxValue ? long.MaxValue
        : value <= long.MinValue ? long.MinValue
        : (long)value;

    private static string ReadUntilWhitespaceOrBrace(string pattern, ref int position)
    {
        var start = position;
        while (position < pattern.Length && !char.IsWhiteSpace(pattern[position])
               && pattern[position] is not '{' and not '}') position++;
        return pattern[start..position];
    }

    private static string ReadUntil(string pattern, ref int position, params char[] stops)
    {
        var start = position;
        while (position < pattern.Length && Array.IndexOf(stops, pattern[position]) < 0) position++;
        return pattern[start..position];
    }

    private static bool Consume(string pattern, ref int position, char expected)
    {
        if (position >= pattern.Length || pattern[position] != expected) return false;
        position++;
        return true;
    }

    private static void Expect(string pattern, ref int position, char expected)
    {
        if (!Consume(pattern, ref position, expected)) throw new FormatException($"Expected '{expected}'.");
    }

    private static void SkipWhitespace(string pattern, ref int position)
    {
        while (position < pattern.Length && char.IsWhiteSpace(pattern[position])) position++;
    }
}
