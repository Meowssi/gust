using System.Net;
using System.Text;
using System.Text.Json;
using Gust.Ai;

namespace Gust.Ai.Tests;

/// <summary>The real client against a fake web server inside the test: nothing leaves the machine.</summary>
public sealed class ClaudeCaseClientTests
{
    private const string Key = "test-key-not-real-1234567890";

    private sealed class FakeServer(Func<HttpResponseMessage> respond) : HttpMessageHandler
    {
        public List<(Uri Url, string Headers, string Body)> Requests { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancel)
        {
            var headers = string.Join("\n", request.Headers.Select(h => h.Key.ToLowerInvariant() + ": " + string.Join(",", h.Value)));
            var body = request.Content is null ? "" : await request.Content.ReadAsStringAsync(cancel);
            Requests.Add((request.RequestUri!, headers, body));
            return respond();
        }
    }

    private static HttpResponseMessage Stream(string stopReason, params string[] textParts)
    {
        var sse = new StringBuilder();
        void Event(string name, object data) => sse.Append("event: ").Append(name).Append("\ndata: ")
            .Append(JsonSerializer.Serialize(data)).Append("\n\n");

        Event("message_start", new
        {
            type = "message_start",
            message = new
            {
                id = "msg_test", type = "message", role = "assistant", model = ClaudeCaseClient.ModelId, content = Array.Empty<object>(),
                stop_reason = (string?)null, stop_sequence = (string?)null, usage = new { input_tokens = 1, output_tokens = 1 },
            },
        });
        Event("content_block_start", new { type = "content_block_start", index = 0, content_block = new { type = "text", text = "" } });
        foreach (var part in textParts)
            Event("content_block_delta", new { type = "content_block_delta", index = 0, delta = new { type = "text_delta", text = part } });
        Event("content_block_stop", new { type = "content_block_stop", index = 0 });
        Event("message_delta", new
        {
            type = "message_delta",
            delta = new { stop_reason = stopReason, stop_sequence = (string?)null },
            usage = new { output_tokens = 2 },
        });
        Event("message_stop", new { type = "message_stop" });
        return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(sse.ToString(), Encoding.UTF8, "text/event-stream") };
    }

    private static HttpResponseMessage Refuse(HttpStatusCode status, string message) => new(status)
    {
        Content = new StringContent(
            JsonSerializer.Serialize(new { type = "error", error = new { type = "x", message } }), Encoding.UTF8, "application/json"),
    };

    private static (ClaudeCaseClient Client, FakeServer Server) Make(Func<HttpResponseMessage> respond)
    {
        var server = new FakeServer(respond);
        return (new ClaudeCaseClient(Key, server), server);
    }

    [Fact]
    public async Task Sends_One_Request_To_The_Fixed_Address_And_Joins_The_Streamed_Text()
    {
        var (client, server) = Make(() => Stream("end_turn", "{\"a\":", "1}"));
        Assert.Equal("{\"a\":1}", await client.AskAsync("SYSTEM-TEXT", "USER-TEXT", default));

        var (url, headers, body) = Assert.Single(server.Requests);
        Assert.Equal("https://api.anthropic.com/v1/messages", url.GetLeftPart(UriPartial.Path));
        Assert.Contains("authorization: Bearer " + Key, headers);
        Assert.DoesNotContain("x-stainless", headers); // nothing about this PC
        Assert.Contains("server-side-fallback-2026-07-01", headers);
        Assert.DoesNotContain(Key, body);

        using var json = JsonDocument.Parse(body);
        var root = json.RootElement;
        Assert.Equal(ClaudeCaseClient.ModelId, root.GetProperty("model").GetString());
        Assert.Equal(ClaudeCaseClient.MaxTokens, root.GetProperty("max_tokens").GetInt32());
        Assert.True(root.GetProperty("stream").GetBoolean());
        Assert.Equal("default", root.GetProperty("fallbacks").GetString());
        Assert.Equal("high", root.GetProperty("output_config").GetProperty("effort").GetString());
        Assert.Equal("json_schema", root.GetProperty("output_config").GetProperty("format").GetProperty("type").GetString());
        Assert.Equal("SYSTEM-TEXT", root.GetProperty("system").GetString());
        var message = Assert.Single(root.GetProperty("messages").EnumerateArray().ToList());
        Assert.Equal("user", message.GetProperty("role").GetString());
        Assert.Equal("USER-TEXT", message.GetProperty("content").GetString());
        // Nothing else goes out: no tools, no thinking settings, no metadata about the user or the machine.
        Assert.Equal(
            ["fallbacks", "max_tokens", "messages", "model", "output_config", "stream", "system"],
            root.EnumerateObject().Select(p => p.Name).Order().ToList());
        Assert.DoesNotContain(Environment.MachineName, headers + body, StringComparison.OrdinalIgnoreCase);
    }

    [Theory]
    [InlineData("refusal", "would not answer")]
    [InlineData("max_tokens", "cut off")]
    public async Task An_Unfinished_Answer_Is_An_Error(string stopReason, string words)
    {
        var (client, _) = Make(() => Stream(stopReason, "{"));
        var ex = await Assert.ThrowsAsync<CaseModelException>(() => client.AskAsync("s", "u", default));
        Assert.Contains(words, ex.Message);
    }

    [Theory]
    [InlineData(HttpStatusCode.Unauthorized, "did not accept that API key")]
    [InlineData(HttpStatusCode.NotFound, "no access to the model")]
    [InlineData(HttpStatusCode.BadRequest, "refused the request")]
    public async Task Errors_Never_Show_Or_Log_The_Key(HttpStatusCode status, string words)
    {
        var (client, _) = Make(() => Refuse(status, "bad thing near " + Key));
        var ex = await Assert.ThrowsAsync<CaseModelException>(() => client.AskAsync("s", "u", default));
        Assert.Contains(words, ex.Message);
        Assert.DoesNotContain(Key, ex.Message);
        Assert.DoesNotContain(Key, ex.LogText);
        Assert.DoesNotContain("bad thing", ex.LogText);
        Assert.Contains(((int)status).ToString(), ex.LogText);
    }

    [Fact]
    public async Task No_Network_Is_Explained()
    {
        var (client, _) = Make(() => throw new HttpRequestException("no route"));
        var ex = await Assert.ThrowsAsync<CaseModelException>(() => client.AskAsync("s", "u", default));
        Assert.Contains("Could not reach Anthropic", ex.Message);
    }

    [Fact]
    public async Task Environment_Variables_Cannot_Move_The_Call_Or_Add_A_Credential()
    {
        const string Url = "ANTHROPIC_BASE_URL", Token = "ANTHROPIC_AUTH_TOKEN";
        var (oldUrl, oldToken) = (Environment.GetEnvironmentVariable(Url), Environment.GetEnvironmentVariable(Token));
        try
        {
            Environment.SetEnvironmentVariable(Url, "http://127.0.0.1:1");
            Environment.SetEnvironmentVariable(Token, "other-token-from-the-environment");
            var (client, server) = Make(() => Stream("end_turn", "{}"));
            await client.AskAsync("s", "u", default);
            var (url, headers, _) = Assert.Single(server.Requests);
            Assert.Equal("api.anthropic.com", url.Host);
            Assert.DoesNotContain("other-token", headers);
        }
        finally
        {
            Environment.SetEnvironmentVariable(Url, oldUrl);
            Environment.SetEnvironmentVariable(Token, oldToken);
        }
    }
}
