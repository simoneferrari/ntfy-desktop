using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using NtfyDesktop.Core.Localization;
using NtfyDesktop.Features.Rules.Model;

namespace NtfyDesktop.Features.Rules.Editor;

public sealed partial class PackViewModel : ObservableObject
{
    [ObservableProperty] private string _name = Loc.T(LocKeys.Rules.NewPack);
    [ObservableProperty] private bool _enabled = true;
    public ObservableCollection<RuleViewModel> Rules { get; } = [];

    public PackViewModel() =>
        Rules.CollectionChanged += (_, _) => OnPropertyChanged(nameof(RuleCountText));

    /// <summary>Rule count for the pack list, pluralised (it used to be a StringFormat "N rule(s)"
    /// in XAML, which can't express languages with more than two forms).</summary>
    public LocalizedText RuleCountText => LocalizedText.Of(LocKeys.Rules.RuleCount, Rules.Count);

    /// <summary>The file this pack was loaded from; null for a not-yet-saved pack.</summary>
    public string? FilePath { get; set; }

    public static PackViewModel FromEditable(EditablePack e)
    {
        var vm = new PackViewModel { Name = e.Pack.Name, Enabled = e.Pack.Enabled, FilePath = e.Path };
        foreach (var m in e.Pack.MatchRules) vm.Rules.Add(MatchRuleViewModel.FromModel(m));
        foreach (var c in e.Pack.CorrelateRules) vm.Rules.Add(CorrelateRuleViewModel.FromModel(c));
        foreach (var x in e.Pack.ExpectRules) vm.Rules.Add(ExpectRuleViewModel.FromModel(x));
        return vm;
    }

    public RulePack ToModel() => new(
        Name.Trim(),
        Rules.OfType<MatchRuleViewModel>().Select(r => r.ToModel()).ToList(),
        Rules.OfType<CorrelateRuleViewModel>().Select(r => r.ToModel()).ToList(),
        Rules.OfType<ExpectRuleViewModel>().Select(r => r.ToModel()).ToList()) { Enabled = Enabled };

    public string ToJson() => PackWriter.Write(ToModel());

    public bool TryValidate(out string error)
    {
        if (string.IsNullOrWhiteSpace(Name)) { error = Loc.T(LocKeys.Rules.Error.PackName); return false; }
        foreach (var r in Rules)
            if (!r.TryValidate(out error)) { error = Loc.T(LocKeys.Rules.Error.InRule, r.KindLabel.Resolve(), error); return false; }
        error = ""; return true;
    }
}
