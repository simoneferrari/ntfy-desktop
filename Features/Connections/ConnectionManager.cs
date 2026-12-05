using System.Collections.Concurrent;
using System.Diagnostics.CodeAnalysis;
using Microsoft.Win32;
using NtfyDesktop.Core.Messaging;
using NtfyDesktop.Domain;
using NtfyDesktop.Features.Connections.Events;
using NtfyDesktop.Features.History;
using NtfyDesktop.Features.Rules;
using NtfyDesktop.Features.Settings;
using NtfyDesktop.Features.Topics;

namespace NtfyDesktop.Features.Connections;

// Owns one multiplexed subscription per (server, transport). Every enabled topic on that
// server of that transport shares the socket/stream; messages route by topic name. Pure
// connection concerns only — pause (whether toasts are delivered) lives in
// Features.Notifications.NotificationGate. Consumers that need both axes compose them at
// the call site.
//
// Keyed by (ServerId, Transport), never by topic name: names are not unique across (or
// within) servers, and each server resolves its own URL + token.
//
// Concurrency: every mutation of _connections runs under _gate. The lock is taken ONCE at
// the public-operation boundary; the *Internal helpers assume the gate is already held and
// never take it themselves (so composites don't deadlock on the non-reentrant semaphore).
// Internal helpers also raise no events — the public method publishes once, after releasing
// the gate, so bus handlers never run while we hold the lock.
public sealed class ConnectionManager : IAsyncDisposable
{
    private readonly AppSettings _settings;
    private readonly HistoryRepository _history;
    private readonly RuleEngine _rules;
    private readonly ConcurrentDictionary<ConnectionKey, TopicConnection> _connections = new();
    private readonly SemaphoreSlim _gate = new(1, 1);

    private readonly record struct ConnectionKey(Guid ServerId, TopicTransport Transport);

    public ConnectionManager(AppSettings settings, HistoryRepository history, RuleEngine rules)
    {
        _settings = settings;
        _history = history;
        _rules = rules;

        SystemEvents.PowerModeChanged += OnPowerModeChanged;
    }

    // ===== Queries (lock-free reads off the ConcurrentDictionary) =====

    public ConnectionStatus GetConnectionStatus()
    {
        // No live subscriptions — either zero topics configured, or the user explicitly
        // tore everything down. Either way: nothing is connected.
        if (_connections.IsEmpty)
            return ConnectionStatus.Disconnected;

        return _connections.Values.All(c => c.Status == TopicConnectionStatus.Connected)
            ? ConnectionStatus.Connected
            : ConnectionStatus.Degraded;
    }

    public TopicConnectionStatus GetTopicConnectionStatus(Guid topicId)
        => GetTopicConnection(topicId, out var conn) ? conn.GetStatus(topicId) : TopicConnectionStatus.Disconnected;

    // Contract-named alias for the per-topic status query.
    public TopicConnectionStatus GetStatus(Guid topicId) => GetTopicConnectionStatus(topicId);

    /// <summary>
    /// Per-topic connection snapshot. Sourced from configured topics so the UI
    /// can show topics that haven't connected yet; the live connection is looked
    /// up by TopicId where available. Pause is a separate axis — query
    /// NotificationGate at the call site.
    /// </summary>
    public IReadOnlyList<TopicConnectionState> GetTopicStates() =>
        _settings.Topics
            .Select(topic =>
            {
                var conn = FindConnection(topic.Id);
                return new TopicConnectionState(
                    topic.Id,
                    topic.Name,
                    topic.EffectiveDisplayName,
                    _settings.GetServer(topic.ServerId)?.DisplayLabel ?? string.Empty,
                    topic.Transport,
                    conn?.GetStatus(topic.Id) ?? TopicConnectionStatus.Disconnected,
                    conn?.GetLastError(topic.Id));
            })
            .ToList();

    public bool GetTopicConnection(Guid topicId, [NotNullWhen(true)] out TopicConnection? conn)
    {
        conn = FindConnection(topicId);
        return conn is not null;
    }

    public bool TopicHasConnection(Guid topicId) => FindConnection(topicId) is not null;

    // The live connection carrying this topic, wherever it sits. Null when the topic has
    // no subscription (disabled, deleted, or not applied yet).
    private TopicConnection? FindConnection(Guid topicId)
    {
        foreach (var (_, conn) in _connections)
            if (conn.ContainsTopic(topicId)) return conn;
        return null;
    }

    private ConnectionKey? FindKey(Guid topicId)
    {
        foreach (var (key, conn) in _connections)
            if (conn.ContainsTopic(topicId)) return key;
        return null;
    }

    // ===== Public mutations (gate once, then publish once) =====

    /// <summary>
    /// Idempotent: brings the live connection set in line with the configured
    /// enabled topics. Removes connections for topics that disappeared / became
    /// disabled, rebuilds ones whose subscription identity drifted, and adds
    /// newly-enabled topics; untouched connections keep running.
    /// </summary>
    public async Task ApplySettingsAsync()
    {
        await _gate.WaitAsync();
        try { await ApplyInternalAsync(); }
        finally { _gate.Release(); }

        await PublishConnectionStatusChangedAsync();
    }

    // Full teardown + fresh start. Called when a server's URL or token changed
    // (existing subscriptions need to reauthenticate) and from the user-facing
    // "Reconnect all" action.
    public async Task RestartAllAsync()
    {
        await _gate.WaitAsync();
        try
        {
            await ClearAllInternalAsync();
            await ApplyInternalAsync();
        }
        finally { _gate.Release(); }

        await PublishConnectionStatusChangedAsync();
    }

    // Tears down and re-applies connections for every topic on a server. Use after
    // a server's URL or token changed, without disturbing other servers' subscriptions.
    public async Task RebuildServerAsync(Guid serverId)
    {
        await _gate.WaitAsync();
        try
        {
            foreach (var key in _connections.Keys.Where(k => k.ServerId == serverId).ToList())
                await RemoveConnectionInternalAsync(key);
            await ApplyInternalAsync();
        }
        finally { _gate.Release(); }

        await PublishConnectionStatusChangedAsync();
    }

    // Hard-reset: tears down every subscription. The connections stay
    // down until ApplySettingsAsync() (or "Reconnect all" in the UI) brings them
    // back. Settings are not touched, so an app restart resumes normal subscription.
    public async Task DisconnectAllAsync()
    {
        await _gate.WaitAsync();
        try { await ClearAllInternalAsync(); }
        finally { _gate.Release(); }

        await PublishConnectionStatusChangedAsync();
    }

    // Add (or re-add) a topic's subscription by reconciling against current settings.
    // Idempotent: a topic already carried by a live connection is left alone.
    public async Task AddTopicConnectionAsync(TopicSettings topic)
    {
        await _gate.WaitAsync();
        try { await ApplyInternalAsync(); }
        finally { _gate.Release(); }

        await PublishConnectionStatusChangedAsync();
    }

    // Drop the topic from its connection, then reconcile so remaining members stay live.
    public async Task RemoveTopicConnectionAsync(Guid topicId)
    {
        bool removed;
        await _gate.WaitAsync();
        try
        {
            removed = FindKey(topicId) is { } key && await RemoveConnectionInternalAsync(key);
            if (removed) await ApplyInternalAsync();
        }
        finally { _gate.Release(); }

        if (removed) await PublishConnectionStatusChangedAsync();
    }

    // Tears down and re-applies the connection carrying a single topic. Use after an edit
    // that changes its subscription identity (topic name, server, transport or poll
    // interval), so it re-resolves instead of keeping stale capture.
    public async Task RebuildTopicConnectionAsync(Guid topicId)
    {
        bool rebuilt = false;
        await _gate.WaitAsync();
        try
        {
            if (FindKey(topicId) is { } key)
            {
                await RemoveConnectionInternalAsync(key);
                await ApplyInternalAsync();
                rebuilt = true;
            }
        }
        finally { _gate.Release(); }

        if (rebuilt) await PublishConnectionStatusChangedAsync();
    }

    // ReconnectTopic / ReconnectAll only flip the carrying connection's CTS; they don't
    // mutate _connections, so they need no gate. Iterating .Values is a safe snapshot.
    public void ReconnectTopic(Guid topicId) => FindConnection(topicId)?.ForceReconnect();

    public void ReconnectAll()
    {
        foreach (var conn in _connections.Values)
            conn.ForceReconnect();
    }

    // ===== Internal primitives (gate held by caller; raise no events) =====

    // Reconcile the live set to the enabled topics, grouped per (server, transport).
    // Caller holds _gate.
    private async Task ApplyInternalAsync()
    {
        var desired = _settings.Topics
            .Where(t => t.Enabled && _settings.GetServer(t.ServerId) is not null)
            .GroupBy(t => new ConnectionKey(t.ServerId, t.Transport))
            .ToDictionary(g => g.Key, g => (IReadOnlyList<TopicSettings>)g.ToList());

        // Existing connections whose membership or subscription identity drifted → rebuild.
        foreach (var (key, conn) in _connections.ToList())
        {
            if (!desired.TryGetValue(key, out var topics) || !conn.MatchesTopicSettings(key.ServerId, key.Transport, MinPollSeconds(topics), topics))
                await RemoveConnectionInternalAsync(key);
        }

        // Add connections for newly-enabled groups; existing ones keep running.
        foreach (var (key, topics) in desired)
            if (!_connections.ContainsKey(key))
                AddConnectionInternal(key, topics);
    }

    private static int MinPollSeconds(IReadOnlyList<TopicSettings> topics)
        => topics.Min(t => t.PollIntervalSeconds);

    private async Task ClearAllInternalAsync()
    {
        foreach (var key in _connections.Keys.ToList())
            await RemoveConnectionInternalAsync(key);
    }

    private void AddConnectionInternal(ConnectionKey key, IReadOnlyList<TopicSettings> topics)
    {
        var server = _settings.GetServer(key.ServerId);
        if (server is null) return; // orphaned topic (server removed) — skip silently

        // Prime a baseline per topic so it is never cursorless on a future reconnect
        // (which would skip catch-up). No-ops if it already has a cursor — never rewinds.
        var now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        foreach (var topic in topics)
            _history.EnsureCursor(topic.Id, now);

        var members = topics
            .Select(topic => new TopicConnectionMember(topic.Id, topic.Name, () => _history.GetSinceValue(topic.Id)))
            .ToList();

        var conn = new TopicConnection(
            key.ServerId,
            members,
            () => server.Url,
            server.GetAuthorizationHeader,
            () => key.Transport,
            () => MinPollSeconds(topics));

        conn.MessageReceived += OnMessageReceived;
        conn.StateChanged += OnTopicConnectionStatusChanged;

        _connections[key] = conn;

        conn.Start(); // synchronously transitions to Connecting → fires the granular event
    }

    private async Task<bool> RemoveConnectionInternalAsync(ConnectionKey key)
    {
        if (!_connections.TryRemove(key, out var conn)) return false;

        // Detach MessageReceived first so a message in flight during shutdown isn't
        // inserted, but keep StateChanged attached across StopAsync so the subscription's
        // final transition to Disconnected reaches consumers (resets the pip).
        conn.MessageReceived -= OnMessageReceived;
        await conn.StopAsync();
        conn.StateChanged -= OnTopicConnectionStatusChanged;
        await conn.DisposeAsync();

        return true;
    }

    // ===== Socket callbacks (off the gate) =====

    private static void OnTopicConnectionStatusChanged(object? sender, TopicConnectionStateChange change)
    {
        _ = new ConnectionStatusChanged().PublishAsync();
        _ = new TopicConnectionStatusChanged(change.TopicId, change.Status, change.LastError).PublishAsync();
    }

    private void OnMessageReceived(object? sender, IncomingMessage incoming)
    {
        if (sender is not TopicConnection conn) return;

        var topicId = incoming.TopicId;
        var topic = _settings.GetTopicById(topicId);
        var serverId = topic?.ServerId ?? conn.ServerId;

        // Deterministic rule engine decides suppression + correlation. Pure read here;
        // incident-store writes are applied below only for genuinely-new messages.
        var verdict = _rules.Evaluate(incoming.Message);

        // Insert is INSERT-OR-IGNORE and reports novelty. A `since=<time>` catch-up is
        // inclusive of its boundary, so it re-delivers messages we already have — those
        // aren't new and must not reach the toast/summary path (the only consumer of
        // NtfyMessageReceived), or every reconnect would show a phantom "while you were
        // away" summary for the re-sent boundary message.
        var isNew = _history.Insert(incoming.Message, topicId, serverId, verdict.HideFromFeed);
        if (!isNew) return;

        // Apply incident side-effects (open/resolve) once, for the new message only.
        _rules.ApplyIncidentSideEffects(verdict);

        // A resolution folds its problem out of the feed: retroactively hide that row.
        if (verdict.DismissMessageId is { } dismissId)
            _history.SuppressMessage(dismissId);

        new NtfyMessageReceived(incoming.Message, topicId, incoming.IsBackfill, verdict.SuppressToast)
            .PublishAsync();
    }

    // Resume the connections regardless of notification-pause state — subscriptions
    // and pause are independent now. Toast suppression happens downstream in
    // ShowToastNotification via NotificationGate.
    private void OnPowerModeChanged(object? sender, PowerModeChangedEventArgs e)
    {
        if (e.Mode == PowerModes.Resume)
            ReconnectAll();
    }

    private static Task PublishConnectionStatusChangedAsync() => new ConnectionStatusChanged().PublishAsync();

    public async ValueTask DisposeAsync()
    {
        SystemEvents.PowerModeChanged -= OnPowerModeChanged;

        foreach (var key in _connections.Keys.ToList())
        {
            if (_connections.TryRemove(key, out var conn))
                await conn.DisposeAsync();
        }
    }
}
