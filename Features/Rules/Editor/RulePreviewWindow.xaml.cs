using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Media;
using NtfyDesktop.Core.Localization;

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
        // Built from parts so each clause can be pluralised on its own count.
        HeaderText.Text = rows.Count == 0
            ? Loc.T(LocKeys.Rules.Preview.NoChange, packName)
            : Loc.T(LocKeys.Rules.Preview.Affected, rows.Count, packName, hidden) +
              (folded > 0 ? Loc.T(LocKeys.Rules.Preview.Folded, folded) : string.Empty) +
              (report.Absences.Count > 0 ? Loc.T(LocKeys.Rules.Preview.Absences, report.Absences.Count) : string.Empty) +
              Loc.T(LocKeys.Common.SentenceEnd);
        ScopeText.Text = Loc.T(LocKeys.Rules.Preview.Scope, report.Results.Count, scopeLabel);

        EmptyText.Visibility = rows.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        RowList.Visibility = rows.Count == 0 ? Visibility.Collapsed : Visibility.Visible;

        if (report.Absences.Count > 0)
        {
            AbsencePanel.Visibility = Visibility.Visible;
            AbsenceList.ItemsSource = report.Absences
                // The message interpolates what it is handed, so the timestamps are formatted
                // here: "g" (short date + short time) in the regional culture, not the UI language.
                .Select(a => Loc.T(LocKeys.Rules.Preview.GapLine, a.RuleTitle, Humanize(a.Gap),
                    a.Start.LocalDateTime.ToString("g", CultureInfo.CurrentCulture),
                    a.End.LocalDateTime.ToString("g", CultureInfo.CurrentCulture)))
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
                effect = Loc.T(LocKeys.Rules.Effect.Folds);
                brush = Resolve("SystemFillColorCautionBrush", Brushes.DarkOrange);
            }
            else if (r.Hidden)
            {
                effect = Loc.T(LocKeys.Rules.Effect.Hidden);
                brush = Resolve("SystemFillColorCautionBrush", Brushes.DarkOrange);
            }
            else if (r.OpensIncident)
            {
                effect = Loc.T(LocKeys.Rules.Effect.OpensIncident);
                brush = Resolve("AccentFillColorDefaultBrush", Brushes.SteelBlue);
            }
            else if (r.Tags.Count > 0)
            {
                effect = Loc.T(LocKeys.Rules.Effect.Tagged, string.Join(Loc.T(LocKeys.Common.ListSeparator), r.Tags));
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
        t.TotalDays >= 1    ? Loc.T(LocKeys.Unit.DaysShort,    $"{t.TotalDays:0.#}")
        : t.TotalHours >= 1 ? Loc.T(LocKeys.Unit.HoursShort,   $"{t.TotalHours:0.#}")
        :                     Loc.T(LocKeys.Unit.MinutesShort, $"{t.TotalMinutes:0}");

    private void OnClose(object sender, RoutedEventArgs e) => Close();
}
