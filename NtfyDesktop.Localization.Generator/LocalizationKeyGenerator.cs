using System.Collections.Immutable;
using System.Text;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Text;

namespace NtfyDesktop.Localization.Generator;

/// <summary>
/// Turns <c>Core/Localization/Strings/en.json</c> into a class of key constants, so a call site
/// says <c>LocKeys.Feed.Empty.Title</c> and a typo is a compile error rather than a raw key
/// showing up in the window. This is what the JSON files give up by not being .resx, and this
/// gives it back.
///
/// It also fails the build when a translation drifts from the source file, which is the other
/// thing .resx tooling would have caught. That check lives here rather than in a test because a
/// missing key silently falls back to English at runtime -- nobody would notice for months.
/// </summary>
[Generator]
public sealed class LocalizationKeyGenerator : IIncrementalGenerator
{
    private const string SourceFileName = "en.json";

    private static readonly DiagnosticDescriptor UnreadableFile = new(
        "NTFYLOC001", "Translation file cannot be read",
        "'{0}' is not valid JSON: {1}", "Localization", DiagnosticSeverity.Error, true);

    private static readonly DiagnosticDescriptor MissingSourceFile = new(
        "NTFYLOC002", "Source translation file is missing",
        $"'{SourceFileName}' was not found among AdditionalFiles, so no key constants were generated",
        "Localization", DiagnosticSeverity.Error, true);

    private static readonly DiagnosticDescriptor KeySetMismatch = new(
        "NTFYLOC003", "Translation is out of step with the source file",
        $"'{{0}}' {{1}} compared with {SourceFileName}: {{2}}",
        "Localization", DiagnosticSeverity.Error, true);

    // Only messages that take arguments are required to carry a note. A translator can read
    // "Save" and know what it is; nobody can read "{0} · {1}" and know what the two are, and
    // getting them the wrong way round is a bug you only see in the released build. Demanding a
    // note on every string instead would just produce "the Save button" 300 times over.
    private static readonly DiagnosticDescriptor MissingContext = new(
        "NTFYLOC004", "Message with arguments has no context note",
        $"'{{0}}' in {SourceFileName} takes arguments but has no \"context\" saying what they are",
        "Localization", DiagnosticSeverity.Warning, true);

    public void Initialize(IncrementalGeneratorInitializationContext context)
    {
        var files = context.AdditionalTextsProvider
            .Where(static file => file.Path.Replace('\\', '/').Contains("/Localization/Strings/")
                                  && file.Path.EndsWith(".json", StringComparison.OrdinalIgnoreCase))
            .Select(static (file, token) => (Name: Path.GetFileName(file.Path),
                                             Path: file.Path,
                                             Text: file.GetText(token)?.ToString() ?? ""))
            .Collect();

        context.RegisterSourceOutput(files, Emit);
    }

    private static void Emit(SourceProductionContext context,
        ImmutableArray<(string Name, string Path, string Text)> files)
    {
        var tables = new Dictionary<string, List<KeyValuePair<string, Entry>>>(StringComparer.OrdinalIgnoreCase);

        foreach (var file in files)
        {
            var entries = StringTable.Read(file.Text, out var error);
            if (entries is null)
            {
                context.ReportDiagnostic(Diagnostic.Create(UnreadableFile, At(file.Path), file.Name, error));
                continue;
            }
            tables[file.Name] = entries;
        }

        if (!tables.TryGetValue(SourceFileName, out var source))
        {
            if (files.Length > 0) context.ReportDiagnostic(Diagnostic.Create(MissingSourceFile, Location.None));
            return;
        }

        // Metadata about the file itself, not UI text — no constant, no comparison.
        bool IsMeta(string key) => key.StartsWith("_", StringComparison.Ordinal);

        var sourceKeys = new HashSet<string>(StringComparer.Ordinal);
        foreach (var entry in source)
        {
            if (IsMeta(entry.Key)) continue;
            sourceKeys.Add(entry.Key);
            if (entry.Value.Text.IndexOf('{') >= 0 && string.IsNullOrWhiteSpace(entry.Value.Context))
                context.ReportDiagnostic(Diagnostic.Create(MissingContext, At(FindPath(files, SourceFileName)), entry.Key));
        }

        foreach (var file in files)
        {
            if (string.Equals(file.Name, SourceFileName, StringComparison.OrdinalIgnoreCase)) continue;
            if (!tables.TryGetValue(file.Name, out var table)) continue;

            var keys = new HashSet<string>(StringComparer.Ordinal);
            foreach (var entry in table)
                if (!IsMeta(entry.Key))
                    keys.Add(entry.Key);

            Report(context, file, "is missing", sourceKeys.Except(keys));
            Report(context, file, "has keys that do not exist", keys.Except(sourceKeys));
        }

        context.AddSource("LocKeys.g.cs", SourceText.From(Render(source, IsMeta), Encoding.UTF8));
    }

    private static void Report(SourceProductionContext context,
        (string Name, string Path, string Text) file, string problem, IEnumerable<string> keys)
    {
        var list = keys.OrderBy(k => k, StringComparer.Ordinal).ToList();
        if (list.Count == 0) return;

        context.ReportDiagnostic(Diagnostic.Create(
            KeySetMismatch, At(file.Path), file.Name, problem, string.Join(", ", list)));
    }

    private static string FindPath(ImmutableArray<(string Name, string Path, string Text)> files, string name)
    {
        foreach (var file in files)
            if (string.Equals(file.Name, name, StringComparison.OrdinalIgnoreCase))
                return file.Path;
        return "";
    }

    /// <summary>Points a diagnostic at the offending file. Analyzers have no syntax node to
    /// anchor to here, and a file with no position still shows up correctly in the build log.</summary>
    private static Location At(string path) =>
        string.IsNullOrEmpty(path)
            ? Location.None
            : Location.Create(path, new TextSpan(0, 0), new LinePositionSpan());

    // ===== Rendering =====

    private sealed class Node
    {
        public SortedDictionary<string, Node> Children { get; } = new(StringComparer.Ordinal);
        public string? Key { get; set; }
        public string? Context { get; set; }
    }

    private static string Render(List<KeyValuePair<string, Entry>> source, Func<string, bool> isMeta)
    {
        var root = new Node();

        foreach (var entry in source)
        {
            if (isMeta(entry.Key)) continue;

            var node = root;
            foreach (var segment in entry.Key.Split('.'))
            {
                if (!node.Children.TryGetValue(segment, out var child))
                    node.Children[segment] = child = new Node();
                node = child;
            }

            node.Key = entry.Key;
            node.Context = entry.Value.Context;
        }

        var builder = new StringBuilder();
        builder.AppendLine("// <auto-generated/> Produced from Core/Localization/Strings/en.json.");
        builder.AppendLine("#nullable enable");
        builder.AppendLine();
        builder.AppendLine("namespace NtfyDesktop.Core.Localization;");
        builder.AppendLine();
        builder.AppendLine("/// <summary>Every translation key, so a typo fails the build instead of the window.</summary>");
        builder.AppendLine("public static class LocKeys");
        builder.AppendLine("{");
        RenderChildren(builder, root, 1);
        builder.AppendLine("}");
        return builder.ToString();
    }

    private static void RenderChildren(StringBuilder builder, Node node, int depth)
    {
        var indent = new string(' ', depth * 4);

        foreach (var pair in node.Children)
        {
            var child = pair.Value;

            if (child.Key is not null)
            {
                if (!string.IsNullOrWhiteSpace(child.Context))
                {
                    builder.Append(indent).Append("/// <summary>").Append(Escape(child.Context!)).AppendLine("</summary>");
                }
                builder.Append(indent).Append("public ").Append(Hiding(pair.Key)).Append("const string ").Append(pair.Key)
                       .Append(" = \"").Append(child.Key).AppendLine("\";");
            }

            if (child.Children.Count == 0) continue;

            builder.Append(indent).Append("public ").Append(Hiding(pair.Key)).Append("static class ").AppendLine(pair.Key);
            builder.Append(indent).AppendLine("{");
            RenderChildren(builder, child, depth + 1);
            builder.Append(indent).AppendLine("}");
        }
    }

    // A key segment may spell an inherited object member (Enum.MatchMode.Equals does) —
    // legal, but CS0108 unless the hiding is declared.
    private static string Hiding(string name) =>
        name is "Equals" or "GetHashCode" or "GetType" or "ToString" or "ReferenceEquals"
            ? "new " : string.Empty;

    private static string Escape(string text) =>
        text.Replace("&", "&amp;").Replace("<", "&lt;").Replace(">", "&gt;");
}
