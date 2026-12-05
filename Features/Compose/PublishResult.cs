namespace NtfyDesktop.Features.Compose;

/// <summary>
/// Outcome of a publish attempt. <see cref="StatusCode"/> is the HTTP status, or 0 when
/// the request never produced one (bad URL, network failure, timeout). <see cref="Body"/>
/// is the trimmed response body or the exception message, ready to show inline.
/// </summary>
public sealed record PublishResult(bool Success, int StatusCode, string Body);
