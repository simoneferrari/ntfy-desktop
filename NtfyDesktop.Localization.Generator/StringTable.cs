using System.Text;

namespace NtfyDesktop.Localization.Generator;

/// <summary>One entry of a translation file: the message, plus the note that says where it
/// appears (source file only).</summary>
internal readonly struct Entry
{
    public Entry(string text, string? context)
    {
        Text = text;
        Context = context;
    }

    public string Text { get; }
    public string? Context { get; }
}

/// <summary>
/// Reads a translation file into key order. This is a deliberately small reader for the exact
/// shape these files have — an object whose values are either a string or
/// <c>{ "text": …, "context": … }</c> — rather than a JSON library, because an analyzer cannot
/// take a package dependency without shipping it alongside.
/// </summary>
internal static class StringTable
{
    /// <summary>Parses <paramref name="json"/>, or returns null with <paramref name="error"/>
    /// describing what it choked on.</summary>
    public static List<KeyValuePair<string, Entry>>? Read(string json, out string? error)
    {
        error = null;
        var entries = new List<KeyValuePair<string, Entry>>();
        var i = 0;

        try
        {
            SkipWhitespace(json, ref i);
            Expect(json, ref i, '{');

            SkipWhitespace(json, ref i);
            if (Peek(json, i) == '}') return entries;

            while (true)
            {
                SkipWhitespace(json, ref i);
                var key = ReadString(json, ref i);
                SkipWhitespace(json, ref i);
                Expect(json, ref i, ':');
                SkipWhitespace(json, ref i);

                entries.Add(new KeyValuePair<string, Entry>(key, ReadValue(json, ref i)));

                SkipWhitespace(json, ref i);
                var next = Read(json, ref i);
                if (next == ',') continue;
                if (next == '}') return entries;
                throw new FormatException($"Expected ',' or '}}' at offset {i}.");
            }
        }
        catch (Exception e)
        {
            error = e.Message;
            return null;
        }
    }

    private static Entry ReadValue(string json, ref int i)
    {
        if (Peek(json, i) == '"') return new Entry(ReadString(json, ref i), null);

        // { "text": "…", "context": "…" } — any other member is ignored so the format can grow.
        Expect(json, ref i, '{');
        string? text = null, context = null;

        SkipWhitespace(json, ref i);
        if (Peek(json, i) == '}') { i++; return new Entry(text ?? "", context); }

        while (true)
        {
            SkipWhitespace(json, ref i);
            var name = ReadString(json, ref i);
            SkipWhitespace(json, ref i);
            Expect(json, ref i, ':');
            SkipWhitespace(json, ref i);

            var value = Peek(json, i) == '"' ? ReadString(json, ref i) : SkipUnknown(json, ref i);
            if (name == "text") text = value;
            else if (name == "context") context = value;

            SkipWhitespace(json, ref i);
            var next = Read(json, ref i);
            if (next == ',') continue;
            if (next == '}') return new Entry(text ?? "", context);
            throw new FormatException($"Expected ',' or '}}' at offset {i}.");
        }
    }

    /// <summary>Steps over a value this reader has no use for, keeping nesting balanced.</summary>
    private static string SkipUnknown(string json, ref int i)
    {
        var depth = 0;
        var start = i;
        while (i < json.Length)
        {
            var c = json[i];
            if (c == '{' || c == '[') depth++;
            else if (c == '}' || c == ']')
            {
                if (depth == 0) break;
                depth--;
            }
            else if (c == ',' && depth == 0) break;
            i++;
        }
        return json.Substring(start, i - start).Trim();
    }

    private static string ReadString(string json, ref int i)
    {
        Expect(json, ref i, '"');
        var builder = new StringBuilder();

        while (true)
        {
            if (i >= json.Length) throw new FormatException("Unterminated string.");
            var c = json[i++];

            if (c == '"') return builder.ToString();

            if (c != '\\') { builder.Append(c); continue; }

            var escape = json[i++];
            switch (escape)
            {
                case '"': builder.Append('"'); break;
                case '\\': builder.Append('\\'); break;
                case '/': builder.Append('/'); break;
                case 'b': builder.Append('\b'); break;
                case 'f': builder.Append('\f'); break;
                case 'n': builder.Append('\n'); break;
                case 'r': builder.Append('\r'); break;
                case 't': builder.Append('\t'); break;
                case 'u':
                    builder.Append((char)Convert.ToInt32(json.Substring(i, 4), 16));
                    i += 4;
                    break;
                default: throw new FormatException($"Bad escape '\\{escape}'.");
            }
        }
    }

    private static char Peek(string json, int i) => i < json.Length ? json[i] : '\0';

    private static char Read(string json, ref int i) =>
        i < json.Length ? json[i++] : throw new FormatException("Unexpected end of file.");

    private static void Expect(string json, ref int i, char expected)
    {
        if (i >= json.Length || json[i] != expected)
            throw new FormatException($"Expected '{expected}' at offset {i}.");
        i++;
    }

    private static void SkipWhitespace(string json, ref int i)
    {
        while (i < json.Length && char.IsWhiteSpace(json[i])) i++;
    }
}
