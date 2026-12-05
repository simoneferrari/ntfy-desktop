using System.Net;
using System.Net.Http;
using System.Text.Json;
using Microsoft.Extensions.Logging.Abstractions;
using NtfyDesktop.Domain;
using NtfyDesktop.Features.Compose;
using NtfyDesktop.Features.Settings;

namespace NtfyDesktop.Tests.Compose;

public class PublishClientTests
{
    private sealed class RecordingHandler : HttpMessageHandler
    {
        public Uri? RequestUri;
        public string? Authorization;
        public string? ContentType;
        public string? Body;
        public HttpStatusCode StatusCode = HttpStatusCode.OK;
        public string ResponseBody = "";
        public Exception? Throw;

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            RequestUri = request.RequestUri;
            Authorization = request.Headers.Authorization?.ToString();
            ContentType = request.Content?.Headers.ContentType?.ToString();
            Body = request.Content is null ? null : await request.Content.ReadAsStringAsync(ct);
            if (Throw is not null) throw Throw;

            return new HttpResponseMessage(StatusCode) { Content = new StringContent(ResponseBody) };
        }
    }

    private static PublishClient Client(RecordingHandler handler) =>
        new(new HttpClient(handler), NullLogger<PublishClient>.Instance);

    private static ServerConfig Server(string url = "https://ntfy.example", string? token = null)
    {
        var server = new ServerConfig { Url = url };
        if (token is not null) server.SetAccessToken(token);
        return server;
    }

    private static PublishRequest FullRequest() => new()
    {
        Topic = "alerts prod",
        Message = "body **text**",
        Title = "Deploy",
        Priority = Priority.High,
        Tags = ["warning", "rotating_light"],
        Click = "https://example.com/run",
        Markdown = true,
        Actions =
        [
            new PublishAction { Action = "view", Label = "Open", Url = "https://example.com" },
            new PublishAction { Action = "http", Label = "Ack", Url = "https://example.com/ack", Method = "get", Clear = true },
            new PublishAction { Action = "copy", Label = "Copy id", Url = "abc-123" },
        ],
    };

    [Fact]
    public async Task PublishAsync_SendsExpectedJson()
    {
        var handler = new RecordingHandler();
        var result = await Client(handler).PublishAsync(Server(), FullRequest());

        Assert.True(result.Success);
        Assert.Equal("https://ntfy.example/alerts%20prod", handler.RequestUri!.AbsoluteUri);
        Assert.Equal("application/json", handler.ContentType);

        using var doc = JsonDocument.Parse(handler.Body!);
        var root = doc.RootElement;
        Assert.Equal("alerts prod", root.GetProperty("topic").GetString());
        Assert.Equal("body **text**", root.GetProperty("message").GetString());
        Assert.Equal("Deploy", root.GetProperty("title").GetString());
        Assert.Equal(4, root.GetProperty("priority").GetInt32());
        Assert.Equal(["warning", "rotating_light"], root.GetProperty("tags").EnumerateArray().Select(t => t.GetString()));
        Assert.Equal("https://example.com/run", root.GetProperty("click").GetString());
        Assert.True(root.GetProperty("markdown").GetBoolean());

        var actions = root.GetProperty("actions").EnumerateArray().ToList();
        Assert.Equal(3, actions.Count);

        Assert.Equal("view", actions[0].GetProperty("action").GetString());
        Assert.Equal("Open", actions[0].GetProperty("label").GetString());
        Assert.Equal("https://example.com", actions[0].GetProperty("url").GetString());
        Assert.False(actions[0].TryGetProperty("method", out _));
        Assert.False(actions[0].TryGetProperty("clear", out _));

        Assert.Equal("http", actions[1].GetProperty("action").GetString());
        Assert.Equal("GET", actions[1].GetProperty("method").GetString());
        Assert.True(actions[1].GetProperty("clear").GetBoolean());

        Assert.Equal("copy", actions[2].GetProperty("action").GetString());
        Assert.Equal("abc-123", actions[2].GetProperty("url").GetString());
        Assert.False(actions[2].TryGetProperty("method", out _));
    }

    [Fact]
    public async Task PublishAsync_OmitsOptionalFields()
    {
        var handler = new RecordingHandler();
        var result = await Client(handler).PublishAsync(Server(), new PublishRequest
        {
            Topic = "alerts",
            Message = "hello",
        });

        Assert.True(result.Success);

        using var doc = JsonDocument.Parse(handler.Body!);
        var root = doc.RootElement;
        Assert.Equal("alerts", root.GetProperty("topic").GetString());
        Assert.Equal("hello", root.GetProperty("message").GetString());
        Assert.False(root.TryGetProperty("title", out _));
        Assert.False(root.TryGetProperty("priority", out _));
        Assert.False(root.TryGetProperty("tags", out _));
        Assert.False(root.TryGetProperty("click", out _));
        Assert.False(root.TryGetProperty("markdown", out _));
        Assert.False(root.TryGetProperty("actions", out _));
    }

    [Fact]
    public async Task PublishAsync_AddsAuthorizationHeader_OnHttps()
    {
        var handler = new RecordingHandler();
        await Client(handler).PublishAsync(Server(token: "secret"), new PublishRequest { Topic = "t" });

        Assert.Equal("Bearer secret", handler.Authorization);
    }

    [Fact]
    public async Task PublishAsync_OmitsAuthorizationHeader_OnCleartextHttp()
    {
        var handler = new RecordingHandler();
        await Client(handler).PublishAsync(Server("http://ntfy.local", "secret"), new PublishRequest { Topic = "t" });

        Assert.Null(handler.Authorization);
    }

    [Fact]
    public async Task PublishAsync_FailureStatus_ReturnsResult()
    {
        var handler = new RecordingHandler
        {
            StatusCode = HttpStatusCode.BadRequest,
            ResponseBody = "  invalid topic \n",
        };

        var result = await Client(handler).PublishAsync(Server(), new PublishRequest { Topic = "t" });

        Assert.False(result.Success);
        Assert.Equal(400, result.StatusCode);
        Assert.Equal("invalid topic", result.Body);
    }

    [Fact]
    public async Task PublishAsync_NetworkError_ReturnsResultInsteadOfThrowing()
    {
        var handler = new RecordingHandler { Throw = new HttpRequestException("connection refused") };

        var result = await Client(handler).PublishAsync(Server(), new PublishRequest { Topic = "t" });

        Assert.False(result.Success);
        Assert.Equal(0, result.StatusCode);
        Assert.Equal("connection refused", result.Body);
    }

    [Fact]
    public async Task PublishAsync_Success_ReturnsStatusAndTrimmedBody()
    {
        var handler = new RecordingHandler { ResponseBody = " {\"id\":\"x\"} \n" };

        var result = await Client(handler).PublishAsync(Server(), new PublishRequest { Topic = "t" });

        Assert.True(result.Success);
        Assert.Equal(200, result.StatusCode);
        Assert.Equal("{\"id\":\"x\"}", result.Body);
    }
}
