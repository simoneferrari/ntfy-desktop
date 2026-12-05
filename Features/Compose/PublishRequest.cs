using NtfyDesktop.Domain;

namespace NtfyDesktop.Features.Compose;

/// <summary>
/// A notification to publish to an ntfy topic. Optional fields left blank are omitted
/// from the request body (see <see cref="PublishClient"/>), so the server applies its
/// own defaults rather than receiving empty strings.
/// </summary>
public sealed record PublishRequest
{
    public required string Topic { get; init; }

    public string? Message { get; init; }

    public string? Title { get; init; }

    public Priority Priority { get; init; } = Priority.Default;

    public IReadOnlyList<string> Tags { get; init; } = [];

    public string? Click { get; init; }

    public bool Markdown { get; init; }

    public IReadOnlyList<PublishAction> Actions { get; init; } = [];
}

/// <summary>
/// One user action button attached to a published message. Mirrors the wire shape of
/// an element in ntfy's top-level <c>actions</c> array; the server refuses more than three.
/// </summary>
public sealed record PublishAction
{
    /// <summary>Action type: <c>view</c>, <c>http</c>, or <c>copy</c>.</summary>
    public required string Action { get; init; }

    public string? Label { get; init; }

    /// <summary>Target URL for <c>view</c>/<c>http</c>, or the text carried by a <c>copy</c> action.</summary>
    public string? Url { get; init; }

    /// <summary>HTTP method for an <c>http</c> action; omitted (POST) when blank.</summary>
    public string? Method { get; init; }

    public bool Clear { get; init; }
}
