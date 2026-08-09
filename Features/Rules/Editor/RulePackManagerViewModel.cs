using System.Collections.ObjectModel;
using System.Windows.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using NtfyDesktop.Core.Localization;
using NtfyDesktop.Features.Rules.Model;

namespace NtfyDesktop.Features.Rules.Editor;

public sealed partial class RulePackManagerViewModel : ObservableObject
{
    private readonly PackStore _store;
    private readonly RulePackHistoryService _history;
    private readonly Func<IReadOnlyList<TopicInfo>> _topics;
    private readonly DispatcherTimer _statusTimer;

    public RulePackManagerViewModel(
        PackStore store, RulePackHistoryService historyService,
        Func<IReadOnlyList<TopicInfo>> topics)
    {
        _store = store;
        _history = historyService;
        _topics = topics;
        SelectedScope = ScopeChoices[0];

        _statusTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
        _statusTimer.Tick += (_, _) => { StatusText = ""; _statusTimer.Stop(); };

        Reload();
    }

    /// <summary>Shows a transient status message that clears itself after a couple of seconds.</summary>
    private void FlashStatus(string message)
    {
        StatusText = message;
        _statusTimer.Stop();
        _statusTimer.Start();
    }

    private int ScopeLimit => SelectedScope?.Limit ?? int.MaxValue;

    public ObservableCollection<PackViewModel> Packs { get; } = [];

    [ObservableProperty] private PackViewModel? _selectedPack;
    [ObservableProperty] private RuleViewModel? _selectedRule;
    [ObservableProperty] private string _errorText = "";
    [ObservableProperty] private string _statusText = "";

    /// <summary>How much history preview/apply cover. "All" (the default) makes the preview
    /// count exactly match what Apply commits.</summary>
    public IReadOnlyList<ScopeChoice> ScopeChoices { get; } =
    [
        new(Loc.T(LocKeys.Rules.Scope.All), int.MaxValue),
        new(Loc.T(LocKeys.Rules.Scope.Last, 1000), 1000),
        new(Loc.T(LocKeys.Rules.Scope.Last, 200), 200),
        new(Loc.T(LocKeys.Rules.Scope.Last, 50), 50),
    ];
    [ObservableProperty] private ScopeChoice? _selectedScope;

    public ObservableCollection<TopicScope> Topics { get; } = [];
    [ObservableProperty] private TopicScope? _selectedScopeTopic;

    /// <summary>Topic choices for matcher dropdowns (raw ntfy name + a grouped label).</summary>
    public ObservableCollection<TopicOption> TopicOptions { get; } = [];

    public void Reload()
    {
        Packs.Clear();
        foreach (var e in _store.GetEditablePacks()) Packs.Add(PackViewModel.FromEditable(e));
        SelectedPack = Packs.FirstOrDefault();

        Topics.Clear();
        Topics.Add(new TopicScope(null, Loc.T(LocKeys.Nav.AllTopics)));
        TopicOptions.Clear();
        TopicOptions.Add(new TopicOption("", Loc.T(LocKeys.Rules.AnyTopic)));
        foreach (var t in _topics())
        {
            Topics.Add(new TopicScope(t.Id, t.Display));
            var label = string.IsNullOrWhiteSpace(t.Group) ? t.Display : $"{t.Group} / {t.Display}";
            TopicOptions.Add(new TopicOption(t.Name, label));
        }
        SelectedScopeTopic = Topics[0];
    }

    public void NewBlankPack()
    {
        var pack = new PackViewModel { Name = Loc.T(LocKeys.Rules.NewPack), FilePath = null };
        Packs.Add(pack);
        SelectedPack = pack;
    }

    public void DeleteSelectedPack()
    {
        if (SelectedPack is not { } p) return;
        if (p.FilePath is { } path) _store.Delete(path);
        Packs.Remove(p);
        SelectedPack = Packs.FirstOrDefault();
    }

    public void AddRule(string kind)
    {
        if (SelectedPack is not { } p) return;
        RuleViewModel rule = kind switch
        {
            "Correlate" => new CorrelateRuleViewModel { Id = RuleId.NewId() },
            "Expect" => new ExpectRuleViewModel { Id = RuleId.NewId() },
            _ => new MatchRuleViewModel { Id = RuleId.NewId() },
        };
        p.Rules.Add(rule);
        SelectedRule = rule;
    }

    /// <summary>Adds a pre-filled rule from a starter template (see <see cref="RuleTemplates"/>).</summary>
    public void AddTemplate(string key)
    {
        if (SelectedPack is not { } p) return;
        var rule = RuleTemplates.Create(key);
        p.Rules.Add(rule);
        SelectedRule = rule;
    }

    public void DeleteSelectedRule()
    {
        if (SelectedPack is { } p && SelectedRule is { } r) { p.Rules.Remove(r); SelectedRule = null; }
    }

    public bool Save()
    {
        foreach (var p in Packs)
            if (!p.TryValidate(out var err)) { ErrorText = Loc.T(LocKeys.Rules.Error.InPack, p.Name, err); StatusText = ""; return false; }

        foreach (var p in Packs)
        {
            var json = p.ToJson();
            if (p.FilePath is { } path) _store.Overwrite(path, json);
            else p.FilePath = _store.Save(p.Name, json);
        }
        ErrorText = "";
        FlashStatus(Loc.T(LocKeys.Rules.Saved, Packs.Count));
        return true;
    }

    public SimReport? Preview()
    {
        if (SelectedPack is not { } p) return null;
        if (!p.TryValidate(out var err)) { ErrorText = err; return null; }
        ErrorText = "";
        return _history.Preview(p.ToModel(), SelectedScopeTopic?.Id, ScopeLimit);
    }

    public ApplyOutcome? Apply()
    {
        if (SelectedPack is not { } p) return null;
        if (!p.TryValidate(out var err)) { ErrorText = err; return null; }
        ErrorText = "";
        return _history.Apply(p.ToModel(), SelectedScopeTopic?.Id, ScopeLimit);
    }
}

/// <summary>Topic data the manager needs: stable id, raw ntfy name, friendly display, and group.</summary>
public sealed record TopicInfo(Guid Id, string Name, string Display, string? Group);

/// <summary>A preview-scope choice (null id = all topics).</summary>
public sealed record TopicScope(Guid? Id, string Name);

/// <summary>A matcher topic choice: the raw ntfy name (empty = any) with a grouped label.</summary>
public sealed record TopicOption(string Name, string Label);

/// <summary>How much history preview/apply cover (label + a Query row limit).</summary>
public sealed record ScopeChoice(string Label, int Limit);
