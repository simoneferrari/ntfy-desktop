using NtfyDesktop.Core.Messaging;
using NtfyDesktop.Features.Notifications.Events;
using NtfyDesktop.Features.Settings;

namespace NtfyDesktop.Features.Notifications;

// Owns the notification-mute read/write surface: manual pause and timed snooze,
// globally and per topic. Writes through to AppSettings/TopicSettings and keeps one
// expiry timer armed for the earliest snooze deadline (re-armed on construction so a
// restart cannot strand a snooze). Sockets stay open while muted; messages still
// arrive and are persisted, only the toast is suppressed (see ShowToastNotification).
//
// Changes are broadcast on the bus: NotificationsStatusChanged (global) and
// TopicNotificationsStatusChanged (per topic). Fire-and-forget — consumers are UI
// surfaces that re-read / update targeted state.
public sealed class NotificationGate : IDisposable
{
    private readonly AppSettings _settings;
    private readonly FocusAssistService _focus;
    private readonly Timer _expiry;
    private readonly object _saveLock = new();

    public NotificationGate(AppSettings settings, FocusAssistService focus)
    {
        _settings = settings;
        _focus = focus;
        _expiry = new Timer(_ => ExpireDue());
        ExpireDue();
    }

    public NotificationStatus GlobalStatus =>
        _settings.IsPaused ? NotificationStatus.Paused
        : IsGloballySnoozed ? NotificationStatus.Snoozed
        : NotificationStatus.Active;

    public bool IsGloballyPaused => _settings.IsPaused;
    public bool IsGloballySnoozed => Future(_settings.GlobalSnoozeUntilUtc) is not null;
    public DateTimeOffset? GlobalSnoozeUntil => Future(_settings.GlobalSnoozeUntilUtc);

    // Any global mute that should drive the banner/button chrome.
    public bool IsGloballyMuted => IsGloballyPaused || IsGloballySnoozed;

    // Focus Assist is honoured only when the user opted in; toasts stay visible in
    // the Action Center but are delivered silently.
    public bool IsFocusAssistActive => _settings.HonorFocusAssist && _focus.IsActive;

    public bool AreToastsSilenced => IsFocusAssistActive;

    // Effective toast suppression: global or topic, pause or snooze.
    public bool IsTopicPaused(Guid topicId) => IsGloballyMuted || IsTopicSpecificallySnoozed(topicId);

    public DateTimeOffset? TopicSnoozeUntil(Guid topicId) =>
        Future(_settings.GetTopicById(topicId)?.SnoozeUntilUtc);

    // Explicit flags only (ignore global state) — used for UI labels.
    public bool IsTopicSpecificallyPaused(Guid topicId) =>
        _settings.GetTopicById(topicId)?.IsPaused ?? false;

    public bool IsTopicSpecificallySnoozed(Guid topicId) =>
        Future(_settings.GetTopicById(topicId)?.SnoozeUntilUtc) is not null;

    private static DateTimeOffset? Future(DateTimeOffset? until)
    {
        var now = DateTimeOffset.UtcNow;
        return until is { } value && value > now ? value : null;
    }

    /// <summary>Next local 09:00 — the "until tomorrow" preset.</summary>
    public static DateTimeOffset UntilTomorrow() =>
        new DateTimeOffset(DateTime.Today.AddDays(1).AddHours(9)).ToUniversalTime();

    public static string FormatUntil(DateTimeOffset? until)
    {
        if (until is not { } value) return string.Empty;
        var local = value.ToLocalTime();
        return local.Date == DateTime.Today ? local.ToString("HH:mm") : $"tomorrow {local:HH:mm}";
    }

    // ===== global =====

    public void PauseAll()
    {
        if (_settings.IsPaused) return;
        _settings.IsPaused = true;
        SaveAndPublishGlobal();
    }

    public void SnoozeAll(DateTimeOffset until)
    {
        if (until <= DateTimeOffset.UtcNow) { UnsnoozeAll(); return; }
        if (_settings.GlobalSnoozeUntilUtc == until) return;
        _settings.GlobalSnoozeUntilUtc = until;
        SaveAndPublishGlobal();
    }

    public void UnsnoozeAll()
    {
        if (_settings.GlobalSnoozeUntilUtc is null) return;
        _settings.GlobalSnoozeUntilUtc = null;
        SaveAndPublishGlobal();
    }

    // Resume clears both the manual pause and any snooze.
    public void ResumeAll()
    {
        if (!_settings.IsPaused && _settings.GlobalSnoozeUntilUtc is null) return;
        _settings.IsPaused = false;
        _settings.GlobalSnoozeUntilUtc = null;
        SaveAndPublishGlobal();
    }

    public void TogglePause()
    {
        if (IsGloballyMuted) ResumeAll();
        else                 PauseAll();
    }

    // ===== per topic =====

    public void PauseTopic(Guid topicId)
    {
        var topic = _settings.GetTopicById(topicId);
        if (topic is null || topic.IsPaused) return;
        topic.IsPaused = true;
        SaveAndPublishTopic(topicId, true);
    }

    public void SnoozeTopic(Guid topicId, DateTimeOffset until)
    {
        var topic = _settings.GetTopicById(topicId);
        if (topic is null) return;
        if (until <= DateTimeOffset.UtcNow) { UnsnoozeTopic(topicId); return; }
        if (topic.SnoozeUntilUtc == until) return;
        topic.SnoozeUntilUtc = until;
        SaveAndPublishTopic(topicId, true);
    }

    public void UnsnoozeTopic(Guid topicId)
    {
        var topic = _settings.GetTopicById(topicId);
        if (topic?.SnoozeUntilUtc is null) return;
        topic.SnoozeUntilUtc = null;
        SaveAndPublishTopic(topicId, IsTopicSpecificallyPaused(topicId));
    }

    public void ResumeTopic(Guid topicId)
    {
        var topic = _settings.GetTopicById(topicId);
        if (topic is null) return;
        if (!topic.IsPaused && topic.SnoozeUntilUtc is null) return;
        topic.IsPaused = false;
        topic.SnoozeUntilUtc = null;
        SaveAndPublishTopic(topicId, false);
    }

    private void SaveAndPublishGlobal()
    {
        lock (_saveLock) { _settings.Save(); Rearm(); }
        new NotificationsStatusChanged().PublishAsync();
    }

    private void SaveAndPublishTopic(Guid topicId, bool muted)
    {
        lock (_saveLock) { _settings.Save(); Rearm(); }
        new TopicNotificationsStatusChanged(topicId, muted).PublishAsync();
    }

    // Lifts every snooze whose deadline passed. Runs on the timer thread; bus
    // subscriptions marshal to the UI thread where they need to.
    private void ExpireDue()
    {
        var now = DateTimeOffset.UtcNow;
        var globalCleared = false;
        var clearedTopics = new List<Guid>();

        lock (_saveLock)
        {
            if (_settings.GlobalSnoozeUntilUtc is { } global && global <= now)
            {
                _settings.GlobalSnoozeUntilUtc = null;
                globalCleared = true;
            }

            foreach (var topic in _settings.Topics)
            {
                if (topic.SnoozeUntilUtc is not { } until || until > now) continue;
                topic.SnoozeUntilUtc = null;
                clearedTopics.Add(topic.Id);
            }

            if (globalCleared || clearedTopics.Count > 0) _settings.Save();
            Rearm();
        }

        if (globalCleared) new NotificationsStatusChanged().PublishAsync();
        foreach (var id in clearedTopics)
            new TopicNotificationsStatusChanged(id, IsTopicSpecificallyPaused(id)).PublishAsync();
    }

    private void Rearm()
    {
        var now = DateTimeOffset.UtcNow;
        DateTimeOffset? next = Future(_settings.GlobalSnoozeUntilUtc);
        foreach (var topic in _settings.Topics)
            if (Future(topic.SnoozeUntilUtc) is { } until && (next is null || until < next))
                next = until;

        var due = next is null ? Timeout.InfiniteTimeSpan : next.Value - now;
        // Timers cap out around 49 days; re-check daily so far deadlines stay valid.
        if (due > TimeSpan.FromDays(1)) due = TimeSpan.FromDays(1);
        _expiry.Change(due + TimeSpan.FromMilliseconds(250), Timeout.InfiniteTimeSpan);
    }

    public void Dispose() => _expiry.Dispose();
}
