using NtfyDesktop.Domain;

namespace NtfyDesktop.Features.Connections;

// A snapshot of one topic's live subscription state. A single multiplexed
// TopicConnection carries every topic on a (server, transport) pair; this row is the
// per-topic view of it. Pure connection concerns: pause is a separate axis owned by
// Features.Notifications.NotificationGate and composed at the call site (Shell read
// models, Connections page rows).
//
// TopicId is the stable key; TopicName is the ntfy subscription; DisplayName is
// what the UI shows (friendly name, falling back to the topic name).
public sealed record TopicConnectionState(
    Guid TopicId,
    string TopicName,
    string DisplayName,
    string ServerName,
    TopicTransport Transport,
    TopicConnectionStatus Status,
    string? LastError);
