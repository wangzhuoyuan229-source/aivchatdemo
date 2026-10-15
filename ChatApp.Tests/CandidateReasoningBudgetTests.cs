using System.Net;
using System.Reflection;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Collections.Concurrent;
using System.ClientModel.Primitives;
using ChatApp.AI.SemanticKernel;
using ChatApp.Core.Models;
using ChatApp.Core.Settings;
using Microsoft.SemanticKernel;
using Microsoft.SemanticKernel.ChatCompletion;
using Microsoft.SemanticKernel.Connectors.OpenAI;

namespace ChatApp.Tests;

public class CandidateReasoningBudgetTests
{
    private const string Key = "chatapp_internal_candidate_budget";
    private static OpenAIPromptExecutionSettings CandidateSettings(AiSettings settings, string kind = "candidate_coverage") =>
        (OpenAIPromptExecutionSettings)typeof(ReplyQualityGate).GetMethod("CreateEvidencePairExecutionSettings", BindingFlags.NonPublic | BindingFlags.Static)!.Invoke(null, [settings, kind])!;

    [Fact]
    public async Task CandidateBudgetReachesSdkWireAndInternalMarkerDoesNot()
    {
        var settings = new AiSettings { ApiKey = "test-placeholder" };
        using var handler = new CaptureHandler();
        using var client = new HttpClient(handler);
        var kernel = KernelFactory.Build(settings, chatHttpClient: client);
        var history = new ChatHistory(); history.AddUserMessage("独立候选核验");
        await kernel.GetRequiredService<IChatCompletionService>().GetChatMessageContentAsync(history, CandidateSettings(settings), kernel);
        using var body = JsonDocument.Parse(handler.Bodies.Single());
        Assert.Equal(2048, body.RootElement.GetProperty("thinking_budget").GetInt32());
        Assert.Equal("high", body.RootElement.GetProperty("reasoning_effort").GetString());
        Assert.Equal(2048, body.RootElement.GetProperty("max_tokens").GetInt32());
        Assert.True(body.RootElement.GetProperty("enable_thinking").GetBoolean());
        Assert.Equal("json_schema", body.RootElement.GetProperty("response_format").GetProperty("type").GetString());
        Assert.True(body.RootElement.GetProperty("response_format").GetProperty("json_schema").GetProperty("strict").GetBoolean());
        Assert.False(body.RootElement.TryGetProperty("metadata", out _));
        Assert.DoesNotContain(Key, handler.Bodies.Single());
    }

    [Theory]
    [InlineData("evidence")]
    [InlineData("coverage")]
    [InlineData("utterance")]
    [InlineData("current_action")]
    [InlineData("behavior")]
    public async Task OtherAuditKindsDoNotReceiveCandidateBudget(string kind)
    {
        var settings = new AiSettings { ApiKey = "test-placeholder" };
        using var handler = new CaptureHandler(); using var client = new HttpClient(handler);
        var kernel = KernelFactory.Build(settings, chatHttpClient: client);
        var history = new ChatHistory(); history.AddUserMessage("普通核验");
        await kernel.GetRequiredService<IChatCompletionService>().GetChatMessageContentAsync(history, CandidateSettings(settings, kind), kernel);
        using var body = JsonDocument.Parse(handler.Bodies.Single());
        Assert.False(body.RootElement.TryGetProperty("thinking_budget", out _));
        Assert.False(body.RootElement.GetProperty("enable_thinking").GetBoolean());
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task OrdinaryUserThinkingModesDoNotReceiveCandidateBudget(bool high)
    {
        var settings = new AiSettings { ApiKey = "test-placeholder" };
        using var handler = new CaptureHandler(); using var client = new HttpClient(handler);
        var kernel = KernelFactory.Build(settings, chatHttpClient: client);
        var history = new ChatHistory(); history.AddUserMessage("普通用户请求");
        var execution = high ? KernelFactory.CreateChatExecutionSettings(settings, 0.1, 2048) : KernelFactory.CreateUtilityExecutionSettings(settings, 0.1, 2048);
        await kernel.GetRequiredService<IChatCompletionService>().GetChatMessageContentAsync(history, execution, kernel);
        using var body = JsonDocument.Parse(handler.Bodies.Single());
        Assert.False(body.RootElement.TryGetProperty("thinking_budget", out _));
    }

    [Theory]
    [InlineData("https://api.deepseek.com/v1", "deepseek-flash")]
    [InlineData("https://api.siliconflow.cn/v1", "Qwen/Qwen3-32B")]
    public void OtherProviderCandidatesDoNotReceiveInternalMarker(string endpoint, string model)
    {
        var execution = CandidateSettings(new AiSettings { ApiBaseUrl = endpoint, ChatModel = model });
        Assert.False(execution.Metadata?.ContainsKey(Key) == true);
    }

    [Fact]
    public async Task NonreservedMetadataIsPreservedWhileCandidateMarkerIsConsumed()
    {
        var settings = new AiSettings { ApiKey = "test-placeholder" };
        using var handler = new CaptureHandler(); using var client = new HttpClient(handler);
        var kernel = KernelFactory.Build(settings, chatHttpClient: client);
        var execution = CandidateSettings(settings); execution.Metadata ??= new Dictionary<string, string>(); execution.Metadata["trace_tag"] = "synthetic";
        var history = new ChatHistory(); history.AddUserMessage("候选核验");
        await kernel.GetRequiredService<IChatCompletionService>().GetChatMessageContentAsync(history, execution, kernel);
        using var body = JsonDocument.Parse(handler.Bodies.Single());
        Assert.Equal("synthetic", body.RootElement.GetProperty("metadata").GetProperty("trace_tag").GetString());
        Assert.False(body.RootElement.GetProperty("metadata").TryGetProperty(Key, out _));
    }

    [Theory]
    [InlineData("4096", true)]
    [InlineData("2048 ", true)]
    [InlineData("2048", false)]
    public async Task InvalidReservedMarkerNeverReachesTransport(string value, bool high)
    {
        var settings = new AiSettings { ApiKey = "test-placeholder" };
        using var handler = new CaptureHandler(); using var client = new HttpClient(handler);
        var kernel = KernelFactory.Build(settings, chatHttpClient: client);
        var execution = high ? KernelFactory.CreateChatExecutionSettings(settings, 0.1, 2048) : KernelFactory.CreateUtilityExecutionSettings(settings, 0.1, 2048);
        execution.Metadata = new Dictionary<string, string> { [Key] = value };
        var history = new ChatHistory(); history.AddUserMessage("非法内部标记");
        await Assert.ThrowsAnyAsync<Exception>(() => kernel.GetRequiredService<IChatCompletionService>().GetChatMessageContentAsync(history, execution, kernel));
        Assert.Empty(handler.Bodies);
    }

    [Fact]
    public void MarkerAndValueAreIncludedInExistingLogicalFingerprint()
    {
        var settings = new AiSettings(); var execution = CandidateSettings(settings);
        Assert.NotNull(execution.Metadata);
        Assert.Equal("2048", execution.Metadata[Key]);
        var history = new ChatHistory(); history.AddUserMessage("同一请求");
        var marked = ReplyAuditFingerprint.Compute(history, execution);
        execution.Metadata ??= new Dictionary<string, string>(); execution.Metadata.Remove(Key);
        var unmarked = ReplyAuditFingerprint.Compute(history, execution);
        execution.Metadata[Key] = "4096";
        Assert.NotEqual(marked, unmarked);
        Assert.NotEqual(marked, ReplyAuditFingerprint.Compute(history, execution));
    }

    [Fact]
    public async Task CandidateSdkBodyDiffersFromUnmarkedHighOnlyByBudget()
    {
        var settings = new AiSettings { ApiKey = "test-placeholder" };
        using var handler = new CaptureHandler(); using var client = new HttpClient(handler);
        var kernel = KernelFactory.Build(settings, chatHttpClient: client); var history = new ChatHistory(); history.AddUserMessage("同一请求");
        var baseline = KernelFactory.CreateChatExecutionSettings(settings, 0.1, 2048, thinkingEffortOverride: ChatThinkingEffort.High); baseline.ResponseFormat = CandidateSettings(settings).ResponseFormat;
        await kernel.GetRequiredService<IChatCompletionService>().GetChatMessageContentAsync(history, baseline, kernel);
        await kernel.GetRequiredService<IChatCompletionService>().GetChatMessageContentAsync(history, CandidateSettings(settings), kernel);
        var changed = JsonNode.Parse(handler.Bodies[1])!.AsObject(); Assert.Equal(2048, changed["thinking_budget"]!.GetValue<int>()); changed.Remove("thinking_budget");
        Assert.True(JsonNode.DeepEquals(JsonNode.Parse(handler.Bodies[0]), changed));
    }

    [Theory]
    [InlineData("2048")]
    [InlineData("null")]
    [InlineData("{}")]
    [InlineData("true")]
    public void InvalidReservedJsonTypesFailBeforePolicyTransport(string markerJson)
    {
        using var message = ClientPipeline.Create(new ClientPipelineOptions()).CreateMessage();
        using var buffer = new MemoryStream(Encoding.UTF8.GetBytes("{\"reasoning_effort\":\"high\",\"metadata\":{\"" + Key + "\":" + markerJson + "}}"));
        var error = Assert.Throws<TargetInvocationException>(() => typeof(SiliconFlowChatRequestPolicy).GetMethod("Apply", BindingFlags.NonPublic | BindingFlags.Static)!.Invoke(null, [message, buffer]));
        Assert.IsType<InvalidOperationException>(error.InnerException);
        Assert.Null(message.Request.Content);
    }

    [Fact]
    public async Task NativeSdkRecoveryKeepsSameBudgetWireAndLogicalFingerprint()
    {
        var handlerType = typeof(ReplyQualityRecoveryTests).GetNestedType("RecoveryHandler", BindingFlags.NonPublic)!;
        using var inner = (HttpMessageHandler)Activator.CreateInstance(handlerType, ["candidate.coverage", 1, null, false, false, false])!;
        using var handler = new GateCaptureHandler { InnerHandler = inner }; using var client = new HttpClient(handler);
        var settings = new AiSettings { ApiKey = "test-placeholder" }; var kernel = KernelFactory.Build(settings, chatHttpClient: client); var role = new Role { Id = 1, Name = "甲" };
        var result = await ReplyQualityGate.EvaluateAsync("（看向你。）“目前只能确认已有资料。”", role, KnowledgeRetrievalResult.Disabled(), "", "请说明当前边界。", "", [role], settings, kernel.GetRequiredService<IChatCompletionService>(), kernel, CancellationToken.None, recoveryMode: ReplyQualityRecoveryMode.Once);
        Assert.Equal(ReplyQualityStatus.Accepted, result.Status); Assert.True(result.RecoveryAttempted);
        var attempts = result.ItemResults!.Where(item => item.Kind == "candidate_coverage").ToArray(); Assert.Equal(2, attempts.Length); Assert.Equal(attempts[0].InputSha256, attempts[1].InputSha256);
        var candidateBodies = handler.Bodies.Where(body => JsonNode.Parse(body)!["thinking_budget"] is not null).ToArray(); Assert.Equal(2, candidateBodies.Length); Assert.Equal(candidateBodies[0], candidateBodies[1]); Assert.Equal(5, handler.Bodies.Count);
        Assert.All(candidateBodies, body => { Assert.Equal(2048, JsonNode.Parse(body)!["thinking_budget"]!.GetValue<int>()); Assert.DoesNotContain(Key, body); });
        Assert.All(handler.Bodies.Except(candidateBodies), body => Assert.Null(JsonNode.Parse(body)!["thinking_budget"]));
    }

    private sealed class GateCaptureHandler : DelegatingHandler
    {
        public ConcurrentQueue<string> Bodies { get; } = new();
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Bodies.Enqueue(await request.Content!.ReadAsStringAsync(ct));
            return await base.SendAsync(request, ct);
        }
    }

    private sealed class CaptureHandler : HttpMessageHandler
    {
        public List<string> Bodies { get; } = [];
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Bodies.Add(await request.Content!.ReadAsStringAsync(ct));
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("{\"id\":\"fake\",\"object\":\"chat.completion\",\"created\":1,\"model\":\"fake\",\"choices\":[{\"index\":0,\"message\":{\"role\":\"assistant\",\"content\":\"完成\"},\"finish_reason\":\"stop\"}]}", Encoding.UTF8, "application/json") };
        }
    }
}
