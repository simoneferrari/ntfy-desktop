using NtfyDesktop.Domain;

namespace NtfyDesktop.Features.Topics;

public class TopicSettings
{
    /// <summary>Stable synthetic identity. Used as the universal key across
    /// connections, pause state, history, feed and toast activation.</summary>
    public Guid Id { get; set; } = Guid.NewGuid();

    /// <summary>Which server this topic is subscribed on.</summary>
    public Guid ServerId { get; set; }

    /// <summary>The actual ntfy topic name (the subscription identifier).</summary>
    public string Name { get; set; } = string.Empty;

    /// <summary>Optional friendly label; falls back to <see cref="Name"/> for display.</summary>
    public string? DisplayName { get; set; }

    /// <summary>Optional user-defined group/folder for the nav rail. Null/blank =
    /// ungrouped (shown above the folders).</summary>
    public string? GroupName { get; set; }

    public bool Enabled { get; set; } = true;
    public bool IsPaused { get; set; }

    /// <summary>Auto-expiring mute deadline (UTC). Null = not snoozed.</summary>
    public DateTimeOffset? SnoozeUntilUtc { get; set; }

    /// <summary>Toast sound: null/empty = priority default, "lib:&lt;name&gt;" bundled,
    /// "custom:&lt;file&gt;" a copy under &lt;data&gt;/sounds.</summary>
    public string? Sound { get; set; }

    /// <summary>Toast icon (appLogoOverride): null/empty = app icon, "lib:&lt;name&gt;"
    /// bundled, "custom:&lt;file&gt;" a copy under &lt;data&gt;/icons.</summary>
    public string? Icon { get; set; }

    /// <summary>How to subscribe: WebSocket (default), HTTP JSON stream, or polling.</summary>
    public TopicTransport Transport { get; set; } = TopicTransport.WebSocket;

    /// <summary>Polling interval in seconds; only used when <see cref="Transport"/> is
    /// <see cref="TopicTransport.Polling"/>. Clamped when the connection starts.</summary>
    public int PollIntervalSeconds { get; set; } = TopicSettings.DefaultPollIntervalSeconds;

    public const int MinPollIntervalSeconds = 5;
    public const int MaxPollIntervalSeconds = 3600;
    public const int DefaultPollIntervalSeconds = 30;

    public Priority? MinPriority { get; set; }

    // null = inherit global; true/false = override global
    public bool? ActiveHoursEnabled { get; set; }
    public TimeOnly ActiveHoursStart { get; set; } = new(9, 0);
    public TimeOnly ActiveHoursEnd { get; set; } = new(18, 0);

    /// <summary>What to show in the UI: friendly name if set, otherwise the topic name.</summary>
    public string EffectiveDisplayName =>
        string.IsNullOrWhiteSpace(DisplayName) ? Name : DisplayName!;

    public TopicSettings Clone() => new()
    {
        Id = Id,
        ServerId = ServerId,
        Name = Name,
        DisplayName = DisplayName,
        GroupName = GroupName,
        Enabled = Enabled,
        IsPaused = IsPaused,
        Transport = Transport,
        PollIntervalSeconds = PollIntervalSeconds,
        MinPriority = MinPriority,
        ActiveHoursEnabled = ActiveHoursEnabled,
        ActiveHoursStart = ActiveHoursStart,
        ActiveHoursEnd = ActiveHoursEnd,
    };
}
