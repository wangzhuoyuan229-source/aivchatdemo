using System.Net;
using System.Text;
using System.Text.Json;
using ChatApp.AI.Lightweight;
using ChatApp.Core.Lightweight;
using Xunit;

namespace ChatApp.Tests;

public sealed class ChatTransportTests
{
    [Fact]
    public async Task Reply_summary_memory_probe_and_title_all_use_the_chat_endpoint()
    {
        using var handler = new RecordedChatHandler();
        using var client = new HttpClient(handler);
        using var model = new RemoteChatModel(new ChatConnection("https://example.org/v1", "test-model", "placeholder"), client);
        foreach (var purpose in Enum.GetValues<ChatPurpose>())
        {
            var result = await model.CompleteAsync(purpose,
                [new(ChatSpeaker.System, "轻量提示词"), new(ChatSpeaker.User, "测试消息")], CancellationToken.None);
            Assert.Equal("测试输出", result);
        }

        Assert.Equal(5, handler.Requests.Count);
        foreach (var (uri, json) in handler.Requests)
        {
            Assert.Equal("https://example.org/v1/chat/completions", uri);
            using var body = JsonDocument.Parse(json);
            Assert.Equal("test-model", body.RootElement.GetProperty("model").GetString());
            var entries = body.RootElement.GetProperty("messages").EnumerateArray().ToArray();
            Assert.Equal("system", entries[0].GetProperty("role").GetString());
            Assert.Equal("user", entries[1].GetProperty("role").GetString());
        }
    }

    [Fact]
    public async Task Title_transport_sends_only_once_even_when_the_server_is_retryable()
    {
        using var handler = new RecordedChatHandler { Status = HttpStatusCode.TooManyRequests };
        using var client = new HttpClient(handler);
        using var model = new RemoteChatModel(new("https://api.deepseek.com/v1", "deepseek-flash", "placeholder"), client);
        await Assert.ThrowsAnyAsync<Exception>(() => model.CompleteAsync(
            ChatPurpose.Title, [new(ChatSpeaker.User, "雨夜的码头")], CancellationToken.None));

        var (uri, json) = Assert.Single(handler.Requests);
        Assert.Equal("https://api.deepseek.com/v1/chat/completions", uri);
        using var document = JsonDocument.Parse(json);
        Assert.Equal("disabled", document.RootElement.GetProperty("thinking").GetProperty("type").GetString());
        Assert.Equal(64, document.RootElement.GetProperty("max_tokens").GetInt32());
    }

    [Theory]
    [InlineData(ChatPurpose.Reply, 3200)]
    [InlineData(ChatPurpose.Summary, 1200)]
    [InlineData(ChatPurpose.Memory, 1600)]
    public async Task Official_deepseek_uses_max_tokens_for_every_request(ChatPurpose purpose, int limit)
    {
        using var handler = new RecordedChatHandler();
        using var client = new HttpClient(handler);
        using var model = new RemoteChatModel(new("https://api.deepseek.com/v1", "deepseek-flash", "placeholder"), client);
        await model.CompleteAsync(purpose, [new(ChatSpeaker.User, "合成测试")], CancellationToken.None);
        using var body = JsonDocument.Parse(Assert.Single(handler.Requests).Item2);
        Assert.Equal(limit, body.RootElement.GetProperty("max_tokens").GetInt32());
        Assert.False(body.RootElement.TryGetProperty("max_completion_tokens", out _));
        if (purpose is ChatPurpose.Summary or ChatPurpose.Memory)
            Assert.Equal("disabled", body.RootElement.GetProperty("thinking").GetProperty("type").GetString());
    }

    [Fact]
    public void Transport_enforces_the_same_remote_endpoint_policy()
    {
        using var handler = new RecordedChatHandler();
        using var client = new HttpClient(handler);
        Assert.Throws<InvalidOperationException>(() =>
            new RemoteChatModel(new ChatConnection("https://127.0.0.1/v1", "test-model", "placeholder"), client));
        Assert.Empty(handler.Requests);
    }

    [Fact]
    public async Task Truncated_summary_is_rejected_before_it_can_advance_the_cursor()
    {
        using var handler = new RecordedChatHandler { FinishReason = "length" };
        using var client = new HttpClient(handler);
        using var model = new RemoteChatModel(new ChatConnection("https://example.org/v1", "test-model", "placeholder"), client);
        await Assert.ThrowsAsync<InvalidOperationException>(() => model.CompleteAsync(
            ChatPurpose.Summary, [new(ChatSpeaker.User, "压缩测试")], CancellationToken.None));
    }

    [Theory]
    [InlineData("stop", true)]
    [InlineData("length", false)]
    [InlineData(null, false)]
    public async Task Streaming_requires_an_explicit_successful_finish(string? finish, bool succeeds)
    {
        using var client = new HttpClient(new StreamHandler(finish));
        using var model = new RemoteChatModel(new("https://example.org/v1", "test-model", "placeholder"), client);
        var chunks = new List<string>();
        var work = model.StreamReplyAsync([new(ChatSpeaker.User, "继续")], chunks.Add, CancellationToken.None);
        if (succeeds)
            Assert.Equal("\"试读\"", await work);
        else
            await Assert.ThrowsAsync<InvalidOperationException>(() => work);
        Assert.Equal(["\"试", "读\""], chunks);
    }

    private sealed class StreamHandler(string? finish) : HttpMessageHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            using var body = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(ct));
            Assert.True(body.RootElement.GetProperty("stream").GetBoolean());
            string Frame(string content, string? reason = null) => "data: " + JsonSerializer.Serialize(new
            {
                id = "test",
                @object = "chat.completion.chunk",
                created = 1,
                model = "test-model",
                choices = new[] { new { index = 0, delta = new { content }, finish_reason = reason } }
            }) + "\n\n";
            var stream = Frame("“试") + Frame("读”");
            if (finish is not null)
                stream += Frame("", finish) + "data: [DONE]\n\n";
            var content = new StreamContent(new NonSeekableStream(Encoding.UTF8.GetBytes(stream)));
            content.Headers.ContentType = new("text/event-stream");
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = content };
        }
    }

    private sealed class NonSeekableStream(byte[] bytes) : MemoryStream(bytes)
    {
        public override bool CanSeek => false;
    }

    private sealed class RecordedChatHandler : HttpMessageHandler
    {
        public HttpStatusCode Status { get; init; } = HttpStatusCode.OK;
        public string FinishReason { get; init; } = "stop";
        public List<(string Path, string Body)> Requests { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Requests.Add((request.RequestUri!.AbsoluteUri, await request.Content!.ReadAsStringAsync(ct)));
            return new HttpResponseMessage(Status)
            {
                Content = new StringContent("""
                    {"id":"local-test","object":"chat.completion","created":0,"model":"test-model","choices":[{"index":0,"message":{"role":"assistant","content":"测试输出"},"finish_reason":"FINISH_REASON"}],"usage":{"prompt_tokens":20,"completion_tokens":4,"total_tokens":24}}
                    """.Replace("FINISH_REASON", FinishReason, StringComparison.Ordinal), Encoding.UTF8, "application/json")
            };
        }
    }
}
