using System.Collections.Concurrent;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using NtfyDesktop.Domain;
using NtfyDesktop.Features.Topics;

namespace NtfyDesktop.Features.Connections;

// One multiplexed subscription for a set of topics that share a server and a transport.
// The server URL becomes `/<name1>,<name2>/ws` (or `/json`), names URI-escaped. Every
// message is routed by its `topic` field to all members configured under that name (topic
// names are not unique — a duplicate name delivers to each).
//
// Catch-up: the connection resumes with the OLDEST non-null `since` among its members, so
// no member can miss a gap covered by another. Per-topic cursors stay independent: each
// delivered topic's own cursor advances from the message it just inserted (INSERT-OR-IGNORE
// makes the overlap harmless).
//
// Status is shared (one socket): every transition fans out to all member topics. A
// topic-specific server error maps to that topic alone when the error body names it;
// otherwise the error is connection-level and lands on every member.
//
// getTransport picks the subscribe mechanism. WebSocket is the default; HttpStream holds a
// long-lived JSON stream over plain HTTP; Polling re-fetches at getPollIntervalSeconds.
public sealed class TopicConnection(
    Guid serverId,
    IReadOnlyList<TopicConnectionMember> members,
    Func<string> getServerUrl,
    Func<string?> getAuthHeader,
    Func<TopicTransport> getTransport,
    Func<int> getPollIntervalSeconds) : IAsyncDisposable
{
    private static readonly HttpClient _http = new() { Timeout = Timeout.InfiniteTimeSpan };
    private static readonly TimeSpan _pollRequestTimeout = TimeSpan.FromSeconds(30);

    // Per-attempt catch-up state, set just before each connect. _resumedSince is the
    // `since=` cursor we subscribed with (null = none, fresh live subscription);
    // _connectStartedUnix bounds "live" — messages older than it are server-replayed
    // backlog, not live publishes. See ProcessRawMessage.
    private string? _resumedSince;
    private long _connectStartedUnix;

    private CancellationTokenSource _cts = new();
    private Task _runTask = Task.CompletedTask;
    private volatile TopicConnectionStatus _status = TopicConnectionStatus.Disconnected;
    private readonly ConcurrentDictionary<Guid, string?> _topicErrors = new();

    // topic name → all member ids carrying it (duplicate names deliver to every one).
    private readonly Dictionary<string, Guid[]> _byName =
        members.GroupBy(m => m.TopicName, StringComparer.Ordinal)
               .ToDictionary(g => g.Key, g => g.Select(m => m.TopicId).ToArray(), StringComparer.Ordinal);

    public Guid ServerId => serverId;
    public IReadOnlyList<TopicConnectionMember> Members => members;
    public TopicConnectionStatus Status => _status;
    public string? LastError => members.Count == 0 ? null : GetLastError(members[0].TopicId);

    public event EventHandler<IncomingMessage>? MessageReceived;
    public event EventHandler<TopicConnectionStateChange>? StateChanged;

    private static readonly TimeSpan[] _backoffDelays =
    [
        TimeSpan.FromSeconds(1),
        TimeSpan.FromSeconds(2),
        TimeSpan.FromSeconds(5),
        TimeSpan.FromSeconds(10),
        TimeSpan.FromSeconds(30),
    ];

    public bool ContainsTopic(Guid topicId)
    {
        foreach (var m in members)
            if (m.TopicId == topicId) return true;
        return false;
    }

    public TopicConnectionStatus GetStatus(Guid topicId) => ContainsTopic(topicId) ? _status : TopicConnectionStatus.Disconnected;

    public string? GetLastError(Guid topicId) => _topicErrors.TryGetValue(topicId, out var error) ? error : null;

    public void Start() => _ = StartAsync();

    // Idempotent: a live run is left alone. After StopAsync the completed run allows a
    // fresh start with a new CTS.
    public Task StartAsync()
    {
        if (!_runTask.IsCompleted) return Task.CompletedTask;

        _cts = new();
        _runTask = RunAsync(_cts.Token);
        return Task.CompletedTask;
    }

    public async Task StopAsync()
    {
        await _cts.CancelAsync();
        try { await _runTask; } catch { /* cancelled */ }
    }

    public void ForceReconnect()
    {
        _cts.Cancel();
        _cts = new();
        _runTask = RunAsync(_cts.Token);
    }

    private bool SetState(TopicConnectionStatus status)
    {
        if (_status == status) return false;
        _status = status;
        PublishState();
        return true;
    }

    private void PublishState()
    {
        foreach (var member in members)
            StateChanged?.Invoke(this, new TopicConnectionStateChange(member.TopicId, _status, GetLastError(member.TopicId)));
    }

    private void ClearErrors()
    {
        foreach (var member in members)
            _topicErrors.TryRemove(member.TopicId, out _);
    }

    private void SetErrors(string? topicName, string message)
    {
        ClearErrors();
        if (topicName is not null && _byName.TryGetValue(topicName, out var ids))
        {
            foreach (var id in ids) _topicErrors[id] = message;
            return;
        }

        foreach (var member in members) _topicErrors[member.TopicId] = message;
    }

    // `since=` for this attempt: the oldest non-null member cursor. Null when every member
    // is cursorless (fresh live subscription, no backfill).
    private string? OldestSince()
    {
        string? oldest = null;
        var oldestValue = long.MaxValue;

        foreach (var member in members)
        {
            var since = member.GetSince();
            var value = long.TryParse(since, out var parsed) ? parsed : long.MaxValue;

            if (since is not null && value < oldestValue)
            {
                oldestValue = value;
                oldest = since;
            }
        }

        return oldest;
    }

    private async Task RunAsync(CancellationToken ct)
    {
        var backoffIndex = 0;

        while (!ct.IsCancellationRequested)
        {
            SetState(TopicConnectionStatus.Connecting);

            try
            {
                // Resume from the oldest acknowledged message across the member set
                // (re-read each attempt). Capture the attempt start just before
                // connecting: any replayed message timestamped before this instant is
                // backlog, not a live publish.
                _resumedSince = OldestSince();
                _connectStartedUnix = DateTimeOffset.UtcNow.ToUnixTimeSeconds();

                switch (getTransport())
                {
                    case TopicTransport.HttpStream:
                        await RunHttpStreamAsync(ct);
                        break;
                    case TopicTransport.Polling:
                        await RunPollingAsync(ct);
                        break;
                    default:
                        await RunWebSocketAsync(ct);
                        break;
                }
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                SetErrors((ex as SubscribeException)?.TopicName, ex.Message);
            }

            if (ct.IsCancellationRequested) break;

            // Errors changed even when the status was already Disconnected — publish.
            if (!SetState(TopicConnectionStatus.Disconnected))
                PublishState();

            var delay = _backoffDelays[Math.Min(backoffIndex, _backoffDelays.Length - 1)];
            backoffIndex++;

            try { await Task.Delay(delay, ct); }
            catch (OperationCanceledException) { break; }
        }

        if (!SetState(TopicConnectionStatus.Disconnected))
            PublishState();
    }

    private async Task RunWebSocketAsync(CancellationToken ct)
    {
        using var ws = new ClientWebSocket();

        var uri = BuildWebSocketUri(_resumedSince);
        var isSecure = uri.Scheme.Equals("wss", StringComparison.OrdinalIgnoreCase);
        var authHeader = getAuthHeader();

        // Refuse to attach credentials over cleartext (ws://) — covers both the
        // bearer token and HTTP Basic. The Settings page warns the user; the
        // connection itself still goes through unauthenticated, which is the safe
        // failure mode.
        if (!string.IsNullOrEmpty(authHeader) && isSecure)
            ws.Options.SetRequestHeader("Authorization", authHeader);

        await ws.ConnectAsync(uri, ct);

        ClearErrors();
        SetState(TopicConnectionStatus.Connected);

        await ReceiveLoopAsync(ws, ct);
    }

    // Long-lived JSON stream over plain HTTP: same NDJSON payload as the WebSocket,
    // just chunked by the server instead of framed. Ends (server/proxy closes) fall
    // through to the shared reconnect backoff.
    private async Task RunHttpStreamAsync(CancellationToken ct)
    {
        using var request = BuildHttpRequest(_resumedSince, poll: false);
        using var response = await _http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);
        await EnsureSuccessAsync(response, ct);

        ClearErrors();
        SetState(TopicConnectionStatus.Connected);

        await ReadJsonLinesAsync(response, ct);
    }

    // Repeated single-shot JSON requests. Every member cursor is re-read each iteration so
    // each poll picks up from the oldest acknowledged message across the set; the attempt's
    // start time still marks the live/backlog boundary. A failed poll throws → shared backoff.
    private async Task RunPollingAsync(CancellationToken ct)
    {
        var interval = TimeSpan.FromSeconds(Math.Clamp(
            getPollIntervalSeconds(),
            TopicSettings.MinPollIntervalSeconds,
            TopicSettings.MaxPollIntervalSeconds));

        while (!ct.IsCancellationRequested)
        {
            _resumedSince = OldestSince();

            using var request = BuildHttpRequest(_resumedSince, poll: true);
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(_pollRequestTimeout);

            using var response = await _http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token);
            await EnsureSuccessAsync(response, timeout.Token);

            ClearErrors();
            SetState(TopicConnectionStatus.Connected);

            await ReadJsonLinesAsync(response, timeout.Token);

            try { await Task.Delay(interval, ct); }
            catch (OperationCanceledException) { break; }
        }
    }

    private async Task ReadJsonLinesAsync(HttpResponseMessage response, CancellationToken ct)
    {
        await using var stream = await response.Content.ReadAsStreamAsync(ct);
        using var reader = new StreamReader(stream, Encoding.UTF8);

        while (!ct.IsCancellationRequested)
        {
            var line = await reader.ReadLineAsync(ct);
            if (line is null) break;
            if (line.Length == 0) continue;
            ProcessRawMessage(line);
        }
    }

    private async Task EnsureSuccessAsync(HttpResponseMessage response, CancellationToken ct)
    {
        if (response.IsSuccessStatusCode) return;

        // ntfy reports subscribe failures as {"code":...,"error":"...","topic":...};
        // surface the message instead of a bare status code, and keep the topic when
        // the server names one so the error only lands on that member.
        string? error = null;
        string? topic = null;
        try
        {
            var body = await response.Content.ReadAsStringAsync(ct);
            if (!string.IsNullOrWhiteSpace(body))
            {
                using var doc = JsonDocument.Parse(body);
                if (doc.RootElement.TryGetProperty("error", out var e))
                    error = e.GetString();
                if (doc.RootElement.TryGetProperty("topic", out var t))
                    topic = t.GetString();
            }
        }
        catch { /* non-JSON error body */ }

        throw new SubscribeException(
            error ?? $"HTTP {(int)response.StatusCode} {response.ReasonPhrase}",
            (HttpStatusCode)response.StatusCode,
            topic);
    }

    private async Task ReceiveLoopAsync(ClientWebSocket ws, CancellationToken ct)
    {
        var buffer = new byte[8192];
        var messageBuffer = new StringBuilder();

        while (ws.State == WebSocketState.Open && !ct.IsCancellationRequested)
        {
            var result = await ws.ReceiveAsync(new ArraySegment<byte>(buffer), ct);

            if (result.MessageType == WebSocketMessageType.Close)
                break;

            messageBuffer.Append(Encoding.UTF8.GetString(buffer, 0, result.Count));

            if (!result.EndOfMessage) continue;

            var json = messageBuffer.ToString();
            messageBuffer.Clear();
            ProcessRawMessage(json);
        }
    }

    private void ProcessRawMessage(string json)
    {
        try
        {
            var msg = JsonSerializer.Deserialize<NtfyMessage>(json);
            if (msg?.Event != "message") return;

            // Backlog only exists when we resumed with `since`; then anything
            // published before this connect attempt is replayed history, not live.
            // ntfy sends no live/replay delimiter over the connection, so we bound
            // it by time — same approach as the ntfy web client.
            var isBackfill = _resumedSince is not null && msg.Time < _connectStartedUnix;
            var incoming = new IncomingMessage(msg, isBackfill);

            // Route by topic name. A message with no topic falls back to every member
            // (single-topic safety); an unknown name is another server's business.
            if (string.IsNullOrEmpty(msg.Topic))
            {
                foreach (var member in members)
                    MessageReceived?.Invoke(this, incoming with { TopicId = member.TopicId });
            }
            else if (_byName.TryGetValue(msg.Topic, out var ids))
            {
                foreach (var id in ids)
                    MessageReceived?.Invoke(this, incoming with { TopicId = id });
            }
        }
        catch { /* malformed JSON — ignore */ }
    }

    private string TopicsPath =>
        string.Join(",", members.Select(m => Uri.EscapeDataString(m.TopicName)));

    private HttpRequestMessage BuildHttpRequest(string? since, bool poll)
    {
        var server = getServerUrl().TrimEnd('/');

        var query = poll ? "poll=1" : "";
        if (!string.IsNullOrEmpty(since))
            query += (query.Length == 0 ? "?" : "&") + "since=" + Uri.EscapeDataString(since);

        var uri = new Uri($"{server}/{TopicsPath}/json{(query.Length == 0 ? "" : "?" + query)}");
        var request = new HttpRequestMessage(HttpMethod.Get, uri);
        request.Headers.Accept.ParseAdd("application/x-ndjson");

        // Same cleartext rule as the WebSocket: no credentials over plain http.
        var authHeader = getAuthHeader();
        if (!string.IsNullOrEmpty(authHeader) && uri.Scheme.Equals(Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase))
            request.Headers.TryAddWithoutValidation("Authorization", authHeader);

        return request;
    }

    private Uri BuildWebSocketUri(string? since)
    {
        var server = getServerUrl().TrimEnd('/');

        var wsServer = server
            .Replace("https://", "wss://", StringComparison.OrdinalIgnoreCase)
            .Replace("http://", "ws://", StringComparison.OrdinalIgnoreCase);

        // With `since=<message-id>` ntfy replays cached messages after that id, then
        // streams live on the same socket. Omitted when no member has a cursor so a
        // brand-new subscription doesn't pull the server's whole cache.
        var query = string.IsNullOrEmpty(since) ? "" : $"?since={Uri.EscapeDataString(since)}";
        return new Uri($"{wsServer}/{TopicsPath}/ws{query}");
    }

    public async ValueTask DisposeAsync() => await StopAsync();

    private int ClampedPollSeconds() => Math.Clamp(
        getPollIntervalSeconds(),
        TopicSettings.MinPollIntervalSeconds,
        TopicSettings.MaxPollIntervalSeconds);

    // Whole-set identity: same server, transport, poll interval and the exact same topic
    // ids and names (as sets). Membership or subscription drift forces a rebuild.
    public bool MatchesTopicSettings(Guid serverId, TopicTransport transport, int pollIntervalSeconds, IReadOnlyCollection<TopicSettings> topics)
        => ServerId == serverId
           && getTransport() == transport
           && ClampedPollSeconds() == Math.Clamp(pollIntervalSeconds, TopicSettings.MinPollIntervalSeconds, TopicSettings.MaxPollIntervalSeconds)
           && topics.Select(t => t.Id).ToHashSet().SetEquals(members.Select(m => m.TopicId))
           && topics.Select(t => t.Name).ToHashSet(StringComparer.Ordinal).SetEquals(members.Select(m => m.TopicName));

    // Single-topic membership check: is this topic still carried with its identity intact?
    public bool MatchesTopicSettings(TopicSettings topic)
        => serverId == topic.ServerId
           && getTransport() == topic.Transport
           && ClampedPollSeconds() == Math.Clamp(topic.PollIntervalSeconds, TopicSettings.MinPollIntervalSeconds, TopicSettings.MaxPollIntervalSeconds)
           && members.Any(m => m.TopicId == topic.Id && m.TopicName == topic.Name);

    private sealed class SubscribeException(string message, HttpStatusCode status, string? topicName)
        : HttpRequestException(message, null, status)
    {
        public string? TopicName { get; } = topicName;
    }
}

// One topic carried by a multiplexed connection. GetSince reads that topic's own durable
// cursor; the connection always resumes from the oldest one across its members.
public sealed record TopicConnectionMember(Guid TopicId, string TopicName, Func<string?> GetSince);

// A per-topic status transition (shared connection state fanned out per member) with the
// error attributable to that member, if any.
public sealed record TopicConnectionStateChange(Guid TopicId, TopicConnectionStatus Status, string? LastError);

// A message received off a topic subscription. IsBackfill = replayed from the server's
// cache via `since=` (a missed message), as opposed to a live publish. TopicId is the
// configured topic the message was routed to.
public sealed record IncomingMessage(NtfyMessage Message, bool IsBackfill)
{
    public Guid TopicId { get; init; }
}
