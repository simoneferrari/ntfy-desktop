using System.Collections.ObjectModel;
using System.Text;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using NtfyDesktop.Domain;
using NtfyDesktop.Features.Settings;

namespace NtfyDesktop.Features.Compose;

/// <summary>
/// Backs the compose window. Validates the form inline and hands a fully built
/// <see cref="PublishRequest"/> to <see cref="PublishClient"/>; it never shows dialogs.
/// </summary>
public sealed partial class ComposeViewModel : ObservableObject
{
    private const int MaxActions = 3;

    private readonly AppSettings _settings;
    private readonly PublishClient _client;

    public IReadOnlyList<ServerConfig> AvailableServers => _settings.Servers;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(TopicSuggestions))]
    [NotifyPropertyChangedFor(nameof(IsCleartextServer))]
    private ServerConfig? _selectedServer;

    [ObservableProperty] private string _topic = string.Empty;
    [ObservableProperty] private string _title = string.Empty;
    [ObservableProperty] private string _body = string.Empty;
    [ObservableProperty] private bool _sendAsMarkdown;
    [ObservableProperty] private Priority _priority = Priority.Default;
    [ObservableProperty] private string _tagsText = string.Empty;
    [ObservableProperty] private string _clickUrl = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanSend))]
    private bool _isSending;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasStatus))]
    private string _statusText = string.Empty;

    [ObservableProperty] private bool _isError;

    public ObservableCollection<ComposeActionViewModel> Actions { get; } = new();

    public ComposeViewModel(AppSettings settings, PublishClient client)
    {
        _settings = settings;
        _client = client;

        SelectedServer = settings.GetServer(settings.DefaultServerId) ?? settings.Servers.FirstOrDefault();

        Actions.CollectionChanged += (_, _) =>
        {
            OnPropertyChanged(nameof(CanAddAction));
            SendCommand.NotifyCanExecuteChanged();
        };
    }

    public IReadOnlyList<string> TopicSuggestions => SelectedServer is { } server
        ? _settings.Topics
            .Where(t => t.ServerId == server.Id)
            .Select(t => t.Name)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(n => n, StringComparer.CurrentCultureIgnoreCase)
            .ToList()
        : [];

    public bool IsCleartextServer =>
        SelectedServer is { } server
        && Uri.TryCreate(server.Url, UriKind.Absolute, out var uri)
        && uri.Scheme == Uri.UriSchemeHttp;

    public bool HasStatus => !string.IsNullOrWhiteSpace(StatusText);

    public bool CanAddAction => Actions.Count < MaxActions;

    public bool CanSend => !IsSending;

    public string? PreviewTags
    {
        get
        {
            var (emojis, labels) = EmojiTags.Format(ParseTags());
            var line = (emojis + " " + string.Join(" ", labels)).Trim();
            return line.Length == 0 ? null : line;
        }
    }

    public string? PreviewTitle => string.IsNullOrWhiteSpace(Title) ? null : Title;

    public string PreviewBody => Body;

    public string? PreviewClickUrl => string.IsNullOrWhiteSpace(ClickUrl) ? null : ClickUrl;

    partial void OnTagsTextChanged(string value) => OnPropertyChanged(nameof(PreviewTags));

    partial void OnTitleChanged(string value) => OnPropertyChanged(nameof(PreviewTitle));

    partial void OnBodyChanged(string value) => OnPropertyChanged(nameof(PreviewBody));

    partial void OnClickUrlChanged(string value) => OnPropertyChanged(nameof(PreviewClickUrl));

    partial void OnIsSendingChanged(bool value) => SendCommand.NotifyCanExecuteChanged();

    [RelayCommand]
    private void AddAction()
    {
        if (!CanAddAction) return;
        Actions.Add(new ComposeActionViewModel());
    }

    [RelayCommand]
    private void RemoveAction(ComposeActionViewModel action) => Actions.Remove(action);

    [RelayCommand(CanExecute = nameof(CanSend))]
    private async Task SendAsync()
    {
        if (!TryBuild(out var request, out var error))
        {
            SetStatus(error, isError: true);
            return;
        }

        IsSending = true;
        try
        {
            var result = await _client.PublishAsync(SelectedServer!, request);
            SetStatus(
                result.Success
                    ? $"Sent ({(int)result.StatusCode})."
                    : $"Failed ({(int)result.StatusCode}). {result.Body}",
                isError: !result.Success);
        }
        finally
        {
            IsSending = false;
        }
    }

    private bool TryBuild(out PublishRequest request, out string error)
    {
        request = null!;
        error = string.Empty;

        if (SelectedServer is not { } server)
        {
            error = "Select a server.";
            return false;
        }

        if (!SafeUrl.IsAllowed(server.Url))
        {
            error = "The selected server has no valid http(s) URL.";
            return false;
        }

        var topic = Topic.Trim();
        if (topic.Length == 0)
        {
            error = "Topic is required.";
            return false;
        }

        var click = ClickUrl.Trim();
        if (click.Length > 0 && !SafeUrl.IsAllowed(click))
        {
            error = "The click URL must be an absolute http(s) URL.";
            return false;
        }

        if (Actions.Count > MaxActions)
        {
            error = $"At most {MaxActions} actions are allowed.";
            return false;
        }

        var actions = new List<PublishAction>();
        foreach (var action in Actions)
        {
            var label = action.Label.Trim();
            var url = action.Url.Trim();
            if (label.Length == 0 && url.Length == 0) continue;

            var kind = action.Kind.ToLowerInvariant();
            if (kind is "view" or "http")
            {
                if (!SafeUrl.IsAllowed(url))
                {
                    error = $"Action “{label}” needs an absolute http(s) URL.";
                    return false;
                }
            }
            else if (kind == "copy")
            {
                if (url.Length == 0)
                {
                    error = $"Action “{label}” needs text to copy.";
                    return false;
                }
            }
            else
            {
                error = $"Unknown action type “{action.Kind}”.";
                return false;
            }

            actions.Add(new PublishAction
            {
                Action = kind,
                Label = label.Length == 0 ? null : label,
                Url = url,
                Method = kind == "http" ? "POST" : null,
                Clear = action.Clear,
            });
        }

        request = new PublishRequest
        {
            Topic = topic,
            Message = string.IsNullOrWhiteSpace(Body) ? null : Body,
            Title = string.IsNullOrWhiteSpace(Title) ? null : Title.Trim(),
            Priority = Priority,
            Tags = ParseTags(),
            Click = click.Length == 0 ? null : click,
            Markdown = SendAsMarkdown,
            Actions = actions,
        };
        return true;
    }

    private List<string> ParseTags()
    {
        var tags = new List<string>();
        foreach (var raw in TagsText.Split([' ', ',', '\t', '\r', '\n'], StringSplitOptions.RemoveEmptyEntries))
        {
            var tag = raw.Trim();
            if (tag.Length > 0) tags.Add(tag);
        }
        return tags;
    }

    private void SetStatus(string message, bool isError)
    {
        IsError = isError;
        StatusText = message;
    }
}
