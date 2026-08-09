using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using Microsoft.Extensions.DependencyInjection;
using NtfyDesktop.Core.Localization;
using NtfyDesktop.Features.History;
using NtfyDesktop.Features.Rules.Ai;
using NtfyDesktop.Features.Settings;

namespace NtfyDesktop.Features.Rules.Editor;

public partial class RulePackManagerWindow
{
    private readonly RulePackManagerViewModel _vm;

    public RulePackManagerWindow(RulePackManagerViewModel vm)
    {
        InitializeComponent();
        DataContext = _vm = vm;
    }

    private void OnNewBlank(object sender, RoutedEventArgs e) => _vm.NewBlankPack();

    private void OnNewWithAi(object sender, RoutedEventArgs e)
    {
        try
        {
            var vm = App.Services.GetRequiredService<DraftRulesViewModel>();
            var dialog = new DraftRulesDialog(vm, topicId: null) { Owner = this };
            dialog.ShowDialog();
            _vm.Reload(); // pick up an AI-saved pack
        }
        catch (System.Exception ex)
        {
            System.Windows.MessageBox.Show(Loc.T(LocKeys.App.Error.Unexpected, ex.Message));
        }
    }

    private void OnDeletePack(object sender, RoutedEventArgs e) => _vm.DeleteSelectedPack();

    private void OnAddRuleClicked(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement fe && Resources["AddRuleMenu"] is ContextMenu menu)
        {
            menu.PlacementTarget = fe;
            menu.Placement = PlacementMode.Bottom;
            menu.IsOpen = true;
        }
    }

    private void OnAddRuleMenu(object sender, RoutedEventArgs e)
    {
        if (sender is not MenuItem { Tag: string tag }) return;
        if (tag.StartsWith("template:")) _vm.AddTemplate(tag["template:".Length..]);
        else if (tag.StartsWith("blank:")) _vm.AddRule(tag["blank:".Length..]);
    }

    private void OnDeleteRule(object sender, RoutedEventArgs e) => _vm.DeleteSelectedRule();

    private void OnPickSample(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { DataContext: MatcherViewModel matcher, Tag: string field }) return;

        var history = App.Services.GetRequiredService<HistoryRepository>();
        var msgs = history.Query(topicId: ResolveTopicId(matcher.Topic), limit: 50, includeSuppressed: true);
        if (msgs.Count == 0)
        {
            System.Windows.MessageBox.Show(Loc.T(LocKeys.Rules.Picker.NoMessages));
            return;
        }

        var picker = new SampleMessagePickerWindow(msgs) { Owner = this };
        if (picker.ShowDialog() != true || picker.Picked is not { } m) return;

        if (field == "Body")
        {
            matcher.BodyMode = MatchMode.Contains;
            matcher.BodyRegex = m.Body ?? "";
        }
        else
        {
            matcher.TitleMode = MatchMode.Contains;
            matcher.TitleRegex = string.IsNullOrEmpty(m.Title) ? m.Topic : m.Title!;
        }
    }

    private static System.Guid? ResolveTopicId(string rawTopic)
    {
        if (string.IsNullOrEmpty(rawTopic)) return null;
        var settings = App.Services.GetRequiredService<AppSettings>();
        return settings.Topics.FirstOrDefault(t =>
            string.Equals(t.Name, rawTopic, System.StringComparison.OrdinalIgnoreCase))?.Id;
    }

    private void OnPreview(object sender, RoutedEventArgs e)
    {
        var report = _vm.Preview();
        if (report is null || _vm.SelectedPack is null) return;
        var scope = $"{_vm.SelectedScopeTopic?.Name ?? Loc.T(LocKeys.Nav.AllTopics)} · {_vm.SelectedScope?.Label ?? Loc.T(LocKeys.Rules.Scope.All)}";
        new RulePreviewWindow(report, _vm.SelectedPack.Name, scope) { Owner = this }.ShowDialog();
    }

    private async void OnApply(object sender, RoutedEventArgs e)
    {
        var preview = _vm.Preview();
        if (preview is null || _vm.SelectedPack is null) return;

        var hidden = preview.Results.Count(r => r.Hidden);
        var topic = _vm.SelectedScopeTopic?.Name ?? Loc.T(LocKeys.Nav.AllTopics);
        var confirm = new Wpf.Ui.Controls.MessageBox
        {
            Title = Loc.T(LocKeys.Rules.ApplyToHistory),
            Content = Loc.T(LocKeys.Rules.Apply.Confirm, preview.Results.Count,
                _vm.SelectedPack.Name, topic, _vm.SelectedScope?.Label ?? Loc.T(LocKeys.Rules.Scope.All), hidden),
            PrimaryButtonText = Loc.T(LocKeys.Common.Apply),
            CloseButtonText = Loc.T(LocKeys.Common.Cancel),
        };
        if (await confirm.ShowDialogAsync() != Wpf.Ui.Controls.MessageBoxResult.Primary) return;

        var outcome = _vm.Apply();
        if (outcome is { } o)
        {
            await new Wpf.Ui.Controls.MessageBox
            {
                Title = Loc.T(LocKeys.Rules.Apply.DoneTitle),
                Content = Loc.T(LocKeys.Rules.Apply.DoneBody, o.HiddenCount) +
                          (o.FoldedCount > 0 ? Loc.T(LocKeys.Rules.Apply.DoneFolded, o.FoldedCount) : string.Empty) +
                          Loc.T(LocKeys.Common.SentenceEnd),
                CloseButtonText = Loc.T(LocKeys.Common.Ok),
            }.ShowDialogAsync();
        }
    }

    // "Apply" footer button — save changes but keep the window open.
    private void OnApplyChanges(object sender, RoutedEventArgs e) => _vm.Save();

    // "Save" footer button — save changes and close.
    private void OnSave(object sender, RoutedEventArgs e)
    {
        if (_vm.Save()) Close();
    }

    private void OnCancel(object sender, RoutedEventArgs e) => Close();
}
