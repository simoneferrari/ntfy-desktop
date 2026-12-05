using CommunityToolkit.Mvvm.ComponentModel;

namespace NtfyDesktop.Features.Compose;

/// <summary>
/// One editable action row in the compose window. <see cref="Kind"/> is the ntfy action
/// type; the URL box carries the target for <c>view</c>/<c>http</c> and the copied text
/// for <c>copy</c>.
/// </summary>
public sealed partial class ComposeActionViewModel : ObservableObject
{
    public IReadOnlyList<string> Kinds { get; } = ["view", "http", "copy"];

    [ObservableProperty] private string _kind = "view";
    [ObservableProperty] private string _label = string.Empty;
    [ObservableProperty] private string _url = string.Empty;
    [ObservableProperty] private bool _clear;

    public string UrlCaption => Kind == "copy" ? "Text to copy" : "URL";

    partial void OnKindChanged(string value) => OnPropertyChanged(nameof(UrlCaption));
}
