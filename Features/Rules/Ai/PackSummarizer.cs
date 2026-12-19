using NtfyDesktop.Domain;
using NtfyDesktop.Features.Rules.Model;
using NtfyDesktop.Localization;

namespace NtfyDesktop.Features.Rules.Ai;

/// <summary>Turns a parsed pack into human-readable lines for the review step.</summary>
public static class PackSummarizer
{
    public static IReadOnlyList<string> Summarize(RulePack pack)
    {
        var lines = new List<string>();

        foreach (var r in pack.MatchRules)
            lines.Add(IsEmpty(r.When)
                ? Strings.Get("Summary_SuppressEvery")
                : Strings.Format("Summary_SuppressWhere", Describe(r.When)));

        foreach (var r in pack.CorrelateRules)
        {
            var warn = SameMatcher(r.Open, r.Close)
                ? Strings.Get("Summary_PairWarning")
                : string.Empty;
            lines.Add(Strings.Format("Summary_Pair", warn, Describe(r.Open), Describe(r.Close),
                Strings.Get("Rule_KeyField_" + r.Key.From)));
        }

        foreach (var r in pack.ExpectRules)
            lines.Add(Strings.Format("Summary_Alert", r.OnAbsence.Title, Describe(r.When),
                (int)r.Every.TotalHours, (int)r.Grace.TotalMinutes,
                Strings.Get(r.OnRecovery is null ? "Summary_AlertNoRecovery" : "Summary_AlertRecovery")));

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
        if (m.Topic is not null) parts.Add(Strings.Format("Summary_DescTopic", m.Topic));
        if (m.MinPriority is { } p) parts.Add(Strings.Format("Summary_DescPriority", p.Label));
        if (m.TitleRegex is not null) parts.Add(Strings.Format("Summary_DescTitle", m.TitleRegex));
        if (m.BodyRegex is not null) parts.Add(Strings.Format("Summary_DescBody", m.BodyRegex));
        if (m.Tag is not null) parts.Add(Strings.Format("Summary_DescTag", m.Tag));
        return parts.Count == 0 ? Strings.Get("Summary_AnyMessage") : string.Join(Strings.Get("Summary_And"), parts);
    }
}
