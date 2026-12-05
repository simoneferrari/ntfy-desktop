using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using System.Text;
using NtfyDesktop.Domain;
using NtfyDesktop.Features.Connections;
using NtfyDesktop.Features.Topics;

namespace NtfyDesktop.Tests.Connections;

public sealed class TopicConnectionTransportTests
{
    private static int GetFreePort()
    {
        var probe = new TcpListener(IPAddress.Loopback, 0);
        probe.Start();
        var port = ((IPEndPoint)probe.LocalEndpoint).Port;
        probe.Stop();
        return port;
    }

    private static string MessageJson(string id, string text, long time, string topic = "topic") =>
        $$"""{"id":"{{id}}","time":{{time}},"event":"message","topic":"{{topic}}","message":"{{text}}"}""";

    private static async Task WaitUntilAsync(Func<bool> condition, TimeSpan timeout)
    {
        var deadline = DateTime.UtcNow + timeout;
        while (!condition())
        {
            if (DateTime.UtcNow > deadline) throw new TimeoutException();
            await Task.Delay(20);
        }
    }

    [Fact]
    public async Task HttpStream_JoinsTopicsAndResumesFromOldestCursor()
    {
        var port = GetFreePort();
        using var listener = new HttpListener();
        listener.Prefixes.Add($"http://localhost:{port}/");
        listener.Start();

        string? seenPath = null;
        string? seenQuery = null;
        string? seenAuth = null;
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var served = Task.Run(async () =>
        {
            var ctx = await listener.GetContextAsync();
            seenPath = ctx.Request.Url?.AbsolutePath;
            seenQuery = ctx.Request.Url?.Query;
            seenAuth = ctx.Request.Headers["Authorization"];
            ctx.Response.SendChunked = true;
            var bytes = Encoding.UTF8.GetBytes(
                MessageJson("m1", "hello", DateTimeOffset.UtcNow.ToUnixTimeSeconds(), "alpha") + "\n");
            await ctx.Response.OutputStream.WriteAsync(bytes);
            await ctx.Response.OutputStream.FlushAsync();
            await release.Task;
            ctx.Response.Close();
        });

        var alpha = Guid.NewGuid();
        var beta = Guid.NewGuid();
        await using var conn = new TopicConnection(
            Guid.NewGuid(),
            [
                new TopicConnectionMember(alpha, "alpha", () => "300"),
                new TopicConnectionMember(beta, "beta", () => "100"),
            ],
            () => $"http://localhost:{port}",
            () => "Bearer secret",
            () => TopicTransport.HttpStream,
            () => 5);

        var received = new TaskCompletionSource<IncomingMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
        conn.MessageReceived += (_, m) => received.TrySetResult(m);
        conn.Start();

        var msg = await received.Task.WaitAsync(TimeSpan.FromSeconds(10));

        Assert.Equal("m1", msg.Message.Id);
        Assert.Equal("hello", msg.Message.Message);
        Assert.Equal(alpha, msg.TopicId);
        Assert.False(msg.IsBackfill);
        Assert.Equal("/alpha,beta/json", seenPath);
        Assert.Contains("since=100", seenQuery);
        Assert.Equal(TopicConnectionStatus.Connected, conn.Status);
        Assert.Null(seenAuth);

        release.TrySetResult();
        await conn.StopAsync();
        await served;
    }

    [Fact]
    public async Task Routing_DeliversToEveryDuplicateNameAndDropsUnknownTopics()
    {
        var port = GetFreePort();
        using var listener = new HttpListener();
        listener.Prefixes.Add($"http://localhost:{port}/");
        listener.Start();

        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var served = Task.Run(async () =>
        {
            var ctx = await listener.GetContextAsync();
            ctx.Response.SendChunked = true;
            var now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
            var bytes = Encoding.UTF8.GetBytes(
                MessageJson("1", "a", now, "dup") + "\n" +
                MessageJson("2", "b", now, "unconfigured") + "\n" +
                MessageJson("3", "c", now, "dup") + "\n");
            await ctx.Response.OutputStream.WriteAsync(bytes);
            await ctx.Response.OutputStream.FlushAsync();
            await release.Task;
            ctx.Response.Close();
        });

        var dup1 = Guid.NewGuid();
        var dup2 = Guid.NewGuid();
        var other = Guid.NewGuid();
        await using var conn = new TopicConnection(
            Guid.NewGuid(),
            [
                new TopicConnectionMember(dup1, "dup", () => null),
                new TopicConnectionMember(dup2, "dup", () => null),
                new TopicConnectionMember(other, "other", () => null),
            ],
            () => $"http://localhost:{port}",
            () => null,
            () => TopicTransport.HttpStream,
            () => 5);

        var counts = new ConcurrentDictionary<Guid, int>();
        conn.MessageReceived += (_, m) => counts.AddOrUpdate(m.TopicId, 1, (_, n) => n + 1);
        conn.Start();

        // dup1 + dup2 receive both "dup" messages (4 deliveries); the unknown topic is dropped.
        await WaitUntilAsync(() => counts.Values.Sum() >= 4, TimeSpan.FromSeconds(10));

        Assert.Equal(2, counts[dup1]);
        Assert.Equal(2, counts[dup2]);
        Assert.False(counts.ContainsKey(other));

        release.TrySetResult();
        await conn.StopAsync();
        await served;
    }

    [Fact]
    public async Task Polling_UsesPollEndpointAndReReadsOldestCursorEachIteration()
    {
        var port = GetFreePort();
        using var listener = new HttpListener();
        listener.Prefixes.Add($"http://localhost:{port}/");
        listener.Start();

        var queries = new List<string?>();
        string? cursorAlpha = "100";
        string? cursorBeta = "50";
        var served = Task.Run(async () =>
        {
            for (var i = 0; i < 2; i++)
            {
                var ctx = await listener.GetContextAsync();
                queries.Add(ctx.Request.Url?.Query);
                if (i == 0)
                {
                    cursorAlpha = "70";
                    cursorBeta = "60";
                }

                var bytes = Encoding.UTF8.GetBytes(
                    MessageJson("m2", "polled", 50, "alpha") + "\n");
                ctx.Response.ContentLength64 = bytes.Length;
                await ctx.Response.OutputStream.WriteAsync(bytes);
                ctx.Response.Close();
            }
        });

        await using var conn = new TopicConnection(
            Guid.NewGuid(),
            [
                new TopicConnectionMember(Guid.NewGuid(), "alpha", () => cursorAlpha),
                new TopicConnectionMember(Guid.NewGuid(), "beta", () => cursorBeta),
            ],
            () => $"http://localhost:{port}",
            () => null,
            () => TopicTransport.Polling,
            () => 5);

        var received = 0;
        var twoPolls = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        conn.MessageReceived += (_, _) => { if (Interlocked.Increment(ref received) >= 2) twoPolls.TrySetResult(); };
        conn.Start();

        await twoPolls.Task.WaitAsync(TimeSpan.FromSeconds(20));

        Assert.Equal(2, queries.Count);
        Assert.Contains("poll=1", queries[0]);
        Assert.Contains("since=50", queries[0]);
        Assert.Contains("since=60", queries[1]);

        await conn.StopAsync();
        await served;
    }

    [Fact]
    public async Task TopicSpecificServerError_LandsOnThatTopicOnly()
    {
        var port = GetFreePort();
        using var listener = new HttpListener();
        listener.Prefixes.Add($"http://localhost:{port}/");
        listener.Start();

        var served = Task.Run(async () =>
        {
            while (true)
            {
                HttpListenerContext ctx;
                try { ctx = await listener.GetContextAsync(); }
                catch { return; }

                ctx.Response.StatusCode = 403;
                var bytes = Encoding.UTF8.GetBytes("""{"code":40301,"error":"denied","topic":"beta"}""");
                ctx.Response.ContentLength64 = bytes.Length;
                await ctx.Response.OutputStream.WriteAsync(bytes);
                ctx.Response.Close();
            }
        });

        var alpha = Guid.NewGuid();
        var beta = Guid.NewGuid();
        await using var conn = new TopicConnection(
            Guid.NewGuid(),
            [
                new TopicConnectionMember(alpha, "alpha", () => null),
                new TopicConnectionMember(beta, "beta", () => null),
            ],
            () => $"http://localhost:{port}",
            () => null,
            () => TopicTransport.Polling,
            () => 5);

        conn.Start();

        await WaitUntilAsync(() => conn.GetLastError(beta) is not null, TimeSpan.FromSeconds(10));

        Assert.Equal("denied", conn.GetLastError(beta));
        Assert.Null(conn.GetLastError(alpha));

        await conn.StopAsync();
        await conn.StopAsync(); // idempotent
        listener.Stop();
        await served;
    }

    [Fact]
    public void MatchesTopicSettings_ComparesTheWholeSet()
    {
        var serverId = Guid.NewGuid();
        var alpha = new TopicSettings { Id = Guid.NewGuid(), ServerId = serverId, Name = "alpha", Transport = TopicTransport.Polling, PollIntervalSeconds = 30 };
        var beta = new TopicSettings { Id = Guid.NewGuid(), ServerId = serverId, Name = "beta", Transport = TopicTransport.Polling, PollIntervalSeconds = 30 };

        var conn = new TopicConnection(
            serverId,
            [
                new TopicConnectionMember(alpha.Id, alpha.Name, () => null),
                new TopicConnectionMember(beta.Id, beta.Name, () => null),
            ],
            () => "http://localhost",
            () => null,
            () => TopicTransport.Polling,
            () => 30);

        Assert.True(conn.MatchesTopicSettings(serverId, TopicTransport.Polling, 30, [alpha, beta]));
        Assert.True(conn.MatchesTopicSettings(alpha));
        Assert.True(conn.MatchesTopicSettings(beta));

        Assert.False(conn.MatchesTopicSettings(Guid.NewGuid(), TopicTransport.Polling, 30, [alpha, beta]));
        Assert.False(conn.MatchesTopicSettings(serverId, TopicTransport.WebSocket, 30, [alpha, beta]));
        Assert.False(conn.MatchesTopicSettings(serverId, TopicTransport.Polling, 60, [alpha, beta]));
        Assert.False(conn.MatchesTopicSettings(serverId, TopicTransport.Polling, 30, [alpha]));

        var renamed = new TopicSettings { Id = beta.Id, ServerId = serverId, Name = "renamed", Transport = TopicTransport.Polling, PollIntervalSeconds = 30 };
        Assert.False(conn.MatchesTopicSettings(renamed));
    }
}
