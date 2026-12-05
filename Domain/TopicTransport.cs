namespace NtfyDesktop.Domain;

// How a topic is subscribed from the server. WebSocket is the default (one persistent
// socket); HttpStream is a long-lived JSON stream over plain HTTP; Polling re-fetches
// at a fixed interval. All three use the same ntfy subscribe endpoints and `since=`
// catch-up semantics.
public enum TopicTransport
{
    WebSocket,
    HttpStream,
    Polling,
}
