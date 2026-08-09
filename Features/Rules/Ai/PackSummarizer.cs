using NtfyDesktop.Core.Localization;
using NtfyDesktop.Features.Rules.Model;

namespace NtfyDesktop.Features.Rules.Ai;

/// <summary>Turns a parsed pack into human-readable lines for the review step.</summary>
public static class PackSummarizer
{
    public static IReadOnlyList<string> Summarize(RulePack pack)
    {
        var lines = new List<string>();

        foreach (var r in pack.MatchRules)
            lines.Add(IsEmpty(r.When)
                ? Loc.T(LocKeys.Rules.Summary.SuppressEverything)
                : Loc.T(LocKeys.Rules.Summary.Suppress, Describe(r.When)));

        foreach (var r in pack.CorrelateRules)
        {
            var warn = SameMatcher(r.Open, r.Close)
                ? Loc.T(LocKeys.Rules.Summary.PairWarning)
                : string.Empty;
            lines.Add(Loc.T(LocKeys.Rules.Summary.Pair,
                warn, Describe(r.Open), Describe(r.Close), Loc.T($"Rules.Summary.KeyFrom.{r.Key.From}")));
        }

        foreach (var r in pack.ExpectRules)
            lines.Add(Loc.T(LocKeys.Rules.Summary.Expect,
                r.OnAbsence.Title, Describe(r.When), (int)r.Every.TotalHours, (int)r.Grace.TotalMinutes,
                Loc.T(r.OnRecovery is null ? LocKeys.Rules.Summary.ExpectEnd : LocKeys.Rules.Summary.ExpectEndRecovery)));

        return lines;
    }

    private static bool IsEmpty(Matcher m) =>
        m.Topic is null && m.MinPriority is null && m.TitleRegex is null &&
        m.BodyRegex is null && m.Tag is null;

    // Field-wise comparison (avoids relying on record equality, since Matcher caches
    // compiled regexes in mutable fields).
    private static bool SameMatcher(Matcher a, Matcher b) =>
        a.Topic == b.Topic && a.MinPriority == b.MinPriority && a.TitleRegex == b.TitleRegex &&
        a.BodyRegex == b.BodyRegex && a.Tag == b.Tag;

    private static string Describe(Matcher m)
    {
        var parts = new List<string>();
        if (m.Topic is not null) parts.Add(Loc.T(LocKeys.Rules.Summary.Desc.Topic, m.Topic));
        if (m.MinPriority is { } p) parts.Add(Loc.T(LocKeys.Rules.Summary.Desc.Priority, Loc.Enum(p)));
        if (m.TitleRegex is not null) parts.Add(Loc.T(LocKeys.Rules.Summary.Desc.Title, m.TitleRegex));
        if (m.BodyRegex is not null) parts.Add(Loc.T(LocKeys.Rules.Summary.Desc.Body, m.BodyRegex));
        if (m.Tag is not null) parts.Add(Loc.T(LocKeys.Rules.Summary.Desc.Tag, m.Tag));
        return parts.Count == 0
            ? Loc.T(LocKeys.Rules.Summary.Desc.Any)
            : string.Join(Loc.T(LocKeys.Rules.Summary.Desc.And), parts);
    }
}
