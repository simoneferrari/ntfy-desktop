using System.Buffers;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using NtfyDesktop.Domain;
using NtfyDesktop.Features.Settings;

namespace NtfyDesktop.Features.Compose;

/// <summary>
/// Publishes notifications to a configured ntfy server. The request is the same JSON
/// shape ntfy's own clients POST to <c>{server}/{topic}</c>.
///
/// Credentials follow the receiver's rule (see <c>Features/Connections</c>): the
/// <c>Authorization</c> header is only attached to <c>https</c> URLs, because a cleartext
/// <c>http</c> request would expose the token/password on the wire.
///
/// Server and network failures are returned as a failed <see cref="PublishResult"/>
/// (body = exception message, status 0) so the window can show them inline.
/// </summary>
public sealed class PublishClient
{
    // One shared client; publishing is occasional and a fresh socket per send buys nothing.
    private static readonly HttpClient _shared = new() { Timeout = TimeSpan.FromSeconds(30) };

    private readonly HttpClient _http;
    private readonly ILogger<PublishClient> _logger;

    public PublishClient(ILogger<PublishClient> logger) : this(_shared, logger)
    {
    }

    public PublishClient(HttpClient http, ILogger<PublishClient> logger)
    {
        _http = http;
        _logger = logger;
    }

    public async Task<PublishResult> PublishAsync(ServerConfig server, PublishRequest request, CancellationToken ct = default)
    {
        try
        {
            using var httpRequest = new HttpRequestMessage(HttpMethod.Post, BuildUri(server.Url, request.Topic));
            httpRequest.Content = new ByteArrayContent(BuildJson(request));
            httpRequest.Content.Headers.ContentType = new MediaTypeHeaderValue("application/json");

            if (IsHttps(server.Url) && server.GetAuthorizationHeader() is { } authorization)
                httpRequest.Headers.TryAddWithoutValidation("Authorization", authorization);

            using var response = await _http.SendAsync(httpRequest, ct);
            var body = (await response.Content.ReadAsStringAsync(ct)).Trim();

            if (response.IsSuccessStatusCode)
                return new PublishResult(true, (int)response.StatusCode, body);

            _logger.LogWarning("Publish to '{Topic}' failed: {Status} {Body}",
                request.Topic, (int)response.StatusCode, body);
            return new PublishResult(false, (int)response.StatusCode, body);
        }
        catch (OperationCanceledException)
        {
            return new PublishResult(false, 0, "The request timed out or was cancelled.");
        }
        catch (HttpRequestException ex)
        {
            _logger.LogWarning(ex, "Publish to '{Topic}' failed", request.Topic);
            return new PublishResult(false, 0, ex.Message);
        }
        catch (Exception ex) when (ex is UriFormatException or JsonException)
        {
            return new PublishResult(false, 0, ex.Message);
        }
    }

    private static Uri BuildUri(string serverUrl, string topic) =>
        new($"{serverUrl.Trim().TrimEnd('/')}/{Uri.EscapeDataString(topic.Trim())}", UriKind.Absolute);

    private static bool IsHttps(string? url) =>
        Uri.TryCreate(url, UriKind.Absolute, out var uri) && uri.Scheme == Uri.UriSchemeHttps;

    private static byte[] BuildJson(PublishRequest request)
    {
        var buffer = new ArrayBufferWriter<byte>();
        using var writer = new Utf8JsonWriter(buffer);

        writer.WriteStartObject();
        writer.WriteString("topic", request.Topic.Trim());

        if (!string.IsNullOrWhiteSpace(request.Message))
            writer.WriteString("message", request.Message);

        if (!string.IsNullOrWhiteSpace(request.Title))
            writer.WriteString("title", request.Title);

        if (request.Priority != Priority.Default)
            writer.WriteNumber("priority", (int)request.Priority);

        if (request.Tags.Count > 0)
        {
            writer.WriteStartArray("tags");
            foreach (var tag in request.Tags)
                writer.WriteStringValue(tag);
            writer.WriteEndArray();
        }

        if (!string.IsNullOrWhiteSpace(request.Click))
            writer.WriteString("click", request.Click);

        if (request.Markdown)
            writer.WriteBoolean("markdown", true);

        if (request.Actions.Count > 0)
        {
            writer.WriteStartArray("actions");
            foreach (var action in request.Actions)
            {
                writer.WriteStartObject();
                writer.WriteString("action", action.Action);

                if (!string.IsNullOrWhiteSpace(action.Label))
                    writer.WriteString("label", action.Label);

                if (!string.IsNullOrWhiteSpace(action.Url))
                    writer.WriteString("url", action.Url);

                if (string.Equals(action.Action, "http", StringComparison.OrdinalIgnoreCase)
                    && !string.IsNullOrWhiteSpace(action.Method))
                    writer.WriteString("method", action.Method.Trim().ToUpperInvariant());

                if (action.Clear)
                    writer.WriteBoolean("clear", true);

                writer.WriteEndObject();
            }
            writer.WriteEndArray();
        }

        writer.WriteEndObject();
        writer.Flush();

        return buffer.WrittenSpan.ToArray();
    }
}
