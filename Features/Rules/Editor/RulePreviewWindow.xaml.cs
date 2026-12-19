using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Media;
using NtfyDesktop.Localization;

namespace NtfyDesktop.Features.Rules.Editor;

public partial class RulePreviewWindow
{
    private sealed record PreviewRow(string Effect, Brush AccentBrush, string Title, string Detail);

    public RulePreviewWindow(SimReport report, string packName, string scopeLabel)
    {
        InitializeComponent();

        var rows = BuildRows(report);
        RowList.ItemsSource = rows;

        var hidden = report.Results.Count(r => r.Hidden);
        var folded = report.Results.Count(r => r.DismissMessageId is not null);
        HeaderText.Text = rows.Count == 0
            ? Strings.Format("Preview_NoChange", packName)
            : Strings.Format("Preview_Affected", packName, rows.Count, hidden,
                folded > 0 ? Strings.Format("Preview_FoldedSuffix", folded) : "",
                report.Absences.Count > 0 ? Strings.Format("Preview_GapSuffix", report.Absences.Count) : "");
        ScopeText.Text = Strings.Format("Preview_TestedAgainst", report.Results.Count, scopeLabel);

        EmptyText.Visibility = rows.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        RowList.Visibility = rows.Count == 0 ? Visibility.Collapsed : Visibility.Visible;

        if (report.Absences.Count > 0)
        {
            AbsencePanel.Visibility = Visibility.Visible;
            AbsenceList.ItemsSource = report.Absences
                .Select(a => Strings.Format("Preview_AbsenceGap", a.RuleTitle, Humanize(a.Gap), a.Start, a.End))
                .ToList();
        }
    }

    private List<PreviewRow> BuildRows(SimReport report)
    {
        var rows = new List<PreviewRow>();
        foreach (var r in report.Results)
        {
            string? effect = null;
            Brush brush = Resolve("SystemFillColorNeutralBrush", Brushes.Gray);

            if (r.DismissMessageId is not null)
            {
                effect = Strings.Get("Preview_Effect_Folded");
                brush = Resolve("SystemFillColorCautionBrush", Brushes.DarkOrange);
            }
            else if (r.Hidden)
            {
                effect = Strings.Get("Preview_Effect_Hidden");
                brush = Resolve("SystemFillColorCautionBrush", Brushes.DarkOrange);
            }
            else if (r.OpensIncident)
            {
                effect = Strings.Get("Preview_Effect_OpensIncident");
                brush = Resolve("AccentFillColorDefaultBrush", Brushes.SteelBlue);
            }
            else if (r.Tags.Count > 0)
            {
                effect = Strings.Format("Preview_Effect_Tagged", string.Join(", ", r.Tags));
                brush = Resolve("SystemFillColorSuccessBrush", Brushes.SeaGreen);
            }

            if (effect is null) continue; // unaffected
            rows.Add(new PreviewRow(effect, brush, r.Message.DisplayTitle, r.Message.Topic));
        }
        return rows;
    }

    private static Brush Resolve(string key, Brush fallback) =>
        Application.Current.TryFindResource(key) as Brush ?? fallback;

    private static string Humanize(System.TimeSpan t) =>
        t.TotalDays >= 1
            ? Strings.Format("Duration_DaysShort", $"{t.TotalDays:0.#}")
            : t.TotalHours >= 1
                ? Strings.Format("Duration_HoursShort", $"{t.TotalHours:0.#}")
                : Strings.Format("Duration_MinutesShort", $"{t.TotalMinutes:0}");

    private void OnClose(object sender, RoutedEventArgs e) => Close();
}
