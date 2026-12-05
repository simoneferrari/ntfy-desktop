using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using NtfyDesktop.Domain;
using NtfyDesktop.Features.Notifications;
using NtfyDesktop.Features.Settings;

namespace NtfyDesktop.Features.Topics;

// Backs the add/edit-topic dialog. Operates on a clone so the user can cancel cleanly.
public sealed partial class TopicEditorViewModel : ObservableObject
{
    // Preserved across edit so the topic keeps its stable identity.
    public Guid Id { get; private set; } = Guid.NewGuid();

    public IReadOnlyList<ServerConfig> AvailableServers { get; private set; } = Array.Empty<ServerConfig>();

    /// <summary>Existing group names, offered as suggestions in the editable group box.</summary>
    public IReadOnlyList<string> AvailableGroups { get; private set; } = Array.Empty<string>();

    [ObservableProperty] private ServerConfig? _selectedServer;
    [ObservableProperty] private string _name = string.Empty;
    [ObservableProperty] private string _displayName = string.Empty;
    [ObservableProperty] private string _selectedSound = "";
    [ObservableProperty] private string _selectedIcon = "";
    [ObservableProperty] private string _groupName = string.Empty;
    [ObservableProperty] private bool _enabled = true;
    [ObservableProperty] private bool _isPaused;
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsPolling))]
    private TopicTransport _transport = TopicTransport.WebSocket;
    [ObservableProperty] private double _pollIntervalSeconds = TopicSettings.DefaultPollIntervalSeconds;
    [ObservableProperty] private bool _hasMinPriority;
    [ObservableProperty] private Priority _minPriority = Priority.Min;
    [ObservableProperty] private bool _overrideActiveHours;
    [ObservableProperty] private bool _activeHoursEnabled;
    [ObservableProperty] private TimeOnly _activeHoursStart = new(9, 0);
    [ObservableProperty] private TimeOnly _activeHoursEnd   = new(18, 0);

    public bool IsPolling => Transport == TopicTransport.Polling;

    public ObservableCollection<MediaChoice> SoundChoices { get; } =
        new(TopicMedia.Sounds.Prepend(new MediaChoice("Default", "")));

    public ObservableCollection<MediaChoice> IconChoices { get; } =
        new(TopicMedia.Icons.Prepend(new MediaChoice("Default", "")));

    public static TopicEditorViewModel FromTopic(
        TopicSettings? source,
        IReadOnlyList<ServerConfig> servers,
        Guid defaultServerId,
        IReadOnlyList<string> groups)
    {
        if (source is null)
        {
            return new TopicEditorViewModel
            {
                AvailableServers = servers,
                AvailableGroups = groups,
                SelectedServer = servers.FirstOrDefault(s => s.Id == defaultServerId) ?? servers.FirstOrDefault(),
            };
        }

        var vm = new TopicEditorViewModel
        {
            Id = source.Id,
            AvailableServers = servers,
            AvailableGroups = groups,
            SelectedServer = servers.FirstOrDefault(s => s.Id == source.ServerId) ?? servers.FirstOrDefault(),
            Name = source.Name,
            DisplayName = source.DisplayName ?? string.Empty,
            SelectedSound = source.Sound ?? string.Empty,
            SelectedIcon = source.Icon ?? string.Empty,
            GroupName = source.GroupName ?? string.Empty,
            Enabled = source.Enabled,
            IsPaused = source.IsPaused,
            Transport = source.Transport,
            PollIntervalSeconds = Math.Clamp(
                source.PollIntervalSeconds,
                TopicSettings.MinPollIntervalSeconds,
                TopicSettings.MaxPollIntervalSeconds),
            HasMinPriority = source.MinPriority is not null,
            MinPriority = source.MinPriority ?? Priority.Min,
            OverrideActiveHours = source.ActiveHoursEnabled is not null,
            ActiveHoursEnabled = source.ActiveHoursEnabled ?? false,
            ActiveHoursStart = source.ActiveHoursStart,
            ActiveHoursEnd = source.ActiveHoursEnd,
        };

        // A custom file stored earlier isn't in the library list; surface it so the
        // combo shows the topic's real choice instead of blanking it.
        AddStoredChoice(vm.SoundChoices, vm.SelectedSound);
        AddStoredChoice(vm.IconChoices, vm.SelectedIcon);

        return vm;
    }

    private static void AddStoredChoice(ObservableCollection<MediaChoice> choices, string value)
    {
        if (string.IsNullOrEmpty(value) || choices.Any(c => c.Value == value)) return;
        choices.Add(new MediaChoice("Custom (current)", value));
    }

    public TopicSettings ToTopic() => new()
    {
        Id = Id,
        ServerId = SelectedServer?.Id ?? Guid.Empty,
        Name = Name.Trim(),
        DisplayName = string.IsNullOrWhiteSpace(DisplayName) ? null : DisplayName.Trim(),
        Sound = string.IsNullOrEmpty(SelectedSound) ? null : SelectedSound,
        Icon = string.IsNullOrEmpty(SelectedIcon) ? null : SelectedIcon,
        GroupName = string.IsNullOrWhiteSpace(GroupName) ? null : GroupName.Trim(),
        Enabled = Enabled,
        IsPaused = IsPaused,
        Transport = Transport,
        PollIntervalSeconds = (int)Math.Clamp(
            double.IsNaN(PollIntervalSeconds) ? TopicSettings.DefaultPollIntervalSeconds : PollIntervalSeconds,
            TopicSettings.MinPollIntervalSeconds,
            TopicSettings.MaxPollIntervalSeconds),
        MinPriority = HasMinPriority ? MinPriority : null,
        ActiveHoursEnabled = OverrideActiveHours ? ActiveHoursEnabled : null,
        ActiveHoursStart = ActiveHoursStart,
        ActiveHoursEnd = ActiveHoursEnd,
    };
}
