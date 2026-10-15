using System.Collections.Concurrent;
using System.Net;
using System.Text;
using System.Text.Json;
using ChatApp.AI.SemanticKernel;
using ChatApp.Core.Models;
using ChatApp.Core.Settings;
using Microsoft.SemanticKernel;
using Microsoft.SemanticKernel.ChatCompletion;

namespace ChatApp.Tests;

public class ReplyQualityRecoveryTests
{
    private const string Candidate = "（看向你。）“目前只能确认已有资料。”";

    [Theory]
    [InlineData(null, "Accepted")]
    [InlineData("initial", "Unavailable")]
    [InlineData("ledger", "Unavailable")]
    [InlineData("candidate.coverage", "Unavailable")]
    public async Task NoRecoverySdkBaselineUsesProductionParsersAndSingleDispatch(string? fault, string expected)
    {
        using var handler = new RecoveryHandler(fault);
        using var client = new HttpClient(handler);
        var settings = new AiSettings { ApiKey = "test-placeholder" };
        var kernel = KernelFactory.Build(settings, chatHttpClient: client);
        var role = new Role { Id = 1, Name = "甲" };
        var result = await ReplyQualityGate.EvaluateAsync(Candidate, role, KnowledgeRetrievalResult.Disabled(),
            "", "请说明当前边界。", "", [role], settings, kernel.GetRequiredService<IChatCompletionService>(), kernel, CancellationToken.None);
        Assert.Equal(expected, result.Status.ToString());
        Assert.All(handler.Counts.Values, count => Assert.Equal(1, count));
        Assert.All(handler.WireChecks, passed => Assert.True(passed));
        SaveEvidence("none-" + (fault ?? "valid"), handler, result);
    }

    [Theory]
    [InlineData("initial")]
    [InlineData("ledger")]
    [InlineData("candidate.coverage")]
    public async Task OnceRecoversOnlyFailedLogicalItemThroughSdk(string fault)
    {
        using var handler = new RecoveryHandler(fault, 1);
        using var client = new HttpClient(handler);
        var settings = new AiSettings { ApiKey = "test-placeholder" };
        var kernel = KernelFactory.Build(settings, chatHttpClient: client);
        var role = new Role { Id = 1, Name = "甲" };
        var result = await ReplyQualityGate.EvaluateAsync(Candidate, role, KnowledgeRetrievalResult.Disabled(),
            "", "请说明当前边界。", "", [role], settings, kernel.GetRequiredService<IChatCompletionService>(), kernel,
            CancellationToken.None, recoveryMode: ReplyQualityRecoveryMode.Once);
        Assert.Equal(ReplyQualityStatus.Accepted, result.Status);
        Assert.True(result.RecoveryAttempted);
        Assert.Equal(2, handler.Counts[fault]);
        Assert.All(handler.Counts.Where(pair => pair.Key != fault), pair => Assert.Equal(1, pair.Value));
        Assert.Contains(result.ItemResults!, item => item.Attempt == 2 && item.Status == ReplyQualityStatus.Accepted);
        Assert.All(handler.WireChecks, passed => Assert.True(passed));
        SaveEvidence("once-" + fault, handler, result, ReplyQualityRecoveryMode.Once);
    }

    [Theory]
    [InlineData("initial")]
    [InlineData("ledger")]
    [InlineData("candidate.coverage")]
    public async Task FailedRecoveryNeverDispatchesAThirdAttempt(string fault)
    {
        using var handler = new RecoveryHandler(fault);
        using var client = new HttpClient(handler);
        var settings = new AiSettings { ApiKey = "test-placeholder" };
        var kernel = KernelFactory.Build(settings, chatHttpClient: client);
        var role = new Role { Id = 1, Name = "甲" };
        var result = await ReplyQualityGate.EvaluateAsync(Candidate, role, KnowledgeRetrievalResult.Disabled(),
            "", "请说明当前边界。", "", [role], settings, kernel.GetRequiredService<IChatCompletionService>(), kernel,
            CancellationToken.None, recoveryMode: ReplyQualityRecoveryMode.Once);
        Assert.Equal(ReplyQualityStatus.Unavailable, result.Status);
        Assert.True(result.RecoveryAttempted);
        Assert.Equal(2, handler.Counts[fault]);
        Assert.All(handler.Counts.Where(pair => pair.Key != fault), pair => Assert.Equal(1, pair.Value));
        Assert.Contains(result.RecoveryEvents!, item => item.Event == "RecoveryUnavailable");
    }

    [Theory]
    [InlineData(401)]
    [InlineData(403)]
    [InlineData(404)]
    [InlineData(402)]
    public async Task PermanentHttpErrorsNeverUseRecoveryCoupon(int status)
    {
        using var handler = new RecoveryHandler("candidate.coverage", httpStatus: status);
        using var client = new HttpClient(handler);
        var settings = new AiSettings { ApiKey = "test-placeholder" };
        var kernel = KernelFactory.Build(settings, chatHttpClient: client);
        var role = new Role { Id = 1, Name = "甲" };
        var result = await ReplyQualityGate.EvaluateAsync(Candidate, role, KnowledgeRetrievalResult.Disabled(),
            "", "请说明当前边界。", "", [role], settings, kernel.GetRequiredService<IChatCompletionService>(), kernel,
            CancellationToken.None, recoveryMode: ReplyQualityRecoveryMode.Once);
        Assert.Equal(ReplyQualityStatus.Unavailable, result.Status);
        Assert.False(result.RecoveryAttempted);
        Assert.Equal(1, handler.Counts["candidate.coverage"]);
        if (status == 402) Assert.Contains(result.RecoveryEvents!, item => item.Event == "PaymentRequiredStopped");
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ReadonlyAuditObserverCannotChangeAcceptedGateResult(bool throwFromObserver)
    {
        using var handler = new RecoveryHandler(null);
        using var client = new HttpClient(handler);
        var settings = new AiSettings { ApiKey = "test-placeholder" };
        var kernel = KernelFactory.Build(settings, chatHttpClient: client);
        var observer = new AuditObserver(kernel.GetRequiredService<IChatCompletionService>(), throwFromObserver);
        var role = new Role { Id = 1, Name = "甲" };
        var result = await ReplyQualityGate.EvaluateAsync(Candidate, role, KnowledgeRetrievalResult.Disabled(),
            "", "请说明当前边界。", "", [role], settings, observer, kernel,
            CancellationToken.None, recoveryMode: ReplyQualityRecoveryMode.Once);
        Assert.Equal(ReplyQualityStatus.Accepted, result.Status);
        Assert.NotNull(observer.Observation);
        Assert.Equal(result.AuditInvocationId, observer.Observation!.AuditInvocationId);
        Assert.Equal(result.CandidateSha256, observer.Observation.CandidateSha256);
        Assert.Equal(result.ItemResults, observer.Observation.Result.ItemResults);
        Assert.False(result.RecoveryAttempted);
    }

    [Fact]
    public async Task ValidEnvelopeWithMalformedFinalProtocolNeverRecovers()
    {
        using var handler = new RecoveryHandler(null, malformedFinal: true);
        using var client = new HttpClient(handler);
        var settings = new AiSettings { ApiKey = "test-placeholder" };
        var kernel = KernelFactory.Build(settings, chatHttpClient: client);
        var role = new Role { Id = 1, Name = "甲" };
        var result = await ReplyQualityGate.EvaluateAsync(Candidate, role, KnowledgeRetrievalResult.Disabled(),
            "", "请说明当前边界。", "", [role], settings, kernel.GetRequiredService<IChatCompletionService>(), kernel,
            CancellationToken.None, recoveryMode: ReplyQualityRecoveryMode.Once);
        Assert.Equal(ReplyQualityStatus.Unavailable, result.Status);
        Assert.Equal(ReplyQualityFailureKind.ProtocolOrEvidence, result.FailureKind);
        Assert.False(result.RecoveryAttempted);
        Assert.Contains(result.ItemResults!, item => item.FailureKind == ReplyQualityFailureKind.ProtocolOrEvidence && !item.CanRecover);
        Assert.All(handler.Counts.Values, count => Assert.Equal(1, count));
    }

    [Fact]
    public async Task SemanticRejectionSkipsParallelTransientRecovery()
    {
        using var handler = new RecoveryHandler("behavior.0", rejectCoverage: true);
        using var client = new HttpClient(handler);
        var settings = new AiSettings { ApiKey = "test-placeholder" };
        var kernel = KernelFactory.Build(settings, chatHttpClient: client);
        var role = new Role { Id = 1, Name = "甲" };
        var result = await ReplyQualityGate.EvaluateAsync(Candidate, role, KnowledgeRetrievalResult.Disabled(),
            "", "请说明当前边界。", "", [role], settings, kernel.GetRequiredService<IChatCompletionService>(), kernel,
            CancellationToken.None, recoveryMode: ReplyQualityRecoveryMode.Once);
        Assert.Equal(ReplyQualityStatus.SemanticReject, result.Status);
        Assert.False(result.RecoveryAttempted);
        Assert.Contains(result.ItemResults!, item => item.Status == ReplyQualityStatus.Unavailable);
        Assert.Contains(result.RecoveryEvents!, item => item.Event == "SkippedBecauseSemanticReject");
        Assert.All(handler.Counts.Values, count => Assert.Equal(1, count));
    }

    [Fact]
    public void LogicalFingerprintIncludesActualDerivedExecutionSettings()
    {
        var history = new ChatHistory("audit");
        history.AddUserMessage("same input");
        var settings = KernelFactory.CreateUtilityExecutionSettings(new AiSettings(), 0.1, maxTokens: 2048);
        var baseline = ReplyAuditFingerprint.Compute(history, settings);
        settings.Temperature = 0.2;
        Assert.NotEqual(baseline, ReplyAuditFingerprint.Compute(history, settings));
        settings.Temperature = 0.1; settings.MaxTokens = 1024;
        Assert.NotEqual(baseline, ReplyAuditFingerprint.Compute(history, settings));
        settings.MaxTokens = 2048; settings.ResponseFormat = "json_object";
        Assert.NotEqual(baseline, ReplyAuditFingerprint.Compute(history, settings));
        settings.ResponseFormat = null;
        settings.ExtensionData ??= new Dictionary<string, object>();
        settings.ExtensionData["enable_thinking"] = true;
        Assert.NotEqual(baseline, ReplyAuditFingerprint.Compute(history, settings));
        settings.ExtensionData["reasoning_effort"] = "high";
        Assert.NotEqual(baseline, ReplyAuditFingerprint.Compute(history, settings));
    }

    [Fact]
    public async Task FinalRecoveryHasOneRealThirtySecondWindowIncludingQueuedItems()
    {
        using var handler = new RecoveryHandler(null, blockFinalRecovery: true);
        using var client = new HttpClient(handler);
        var settings = new AiSettings { ApiKey = "test-placeholder" };
        var kernel = KernelFactory.Build(settings, chatHttpClient: client);
        var role = new Role { Id = 1, Name = "甲" };
        var watch = System.Diagnostics.Stopwatch.StartNew();
        var result = await ReplyQualityGate.EvaluateAsync(Candidate, role, KnowledgeRetrievalResult.Disabled(),
            "", "请说明当前边界。", "", [role], settings, kernel.GetRequiredService<IChatCompletionService>(), kernel,
            CancellationToken.None, recoveryMode: ReplyQualityRecoveryMode.Once);
        Assert.Equal(ReplyQualityStatus.Unavailable, result.Status);
        Assert.True(result.RecoveryAttempted);
        Assert.InRange(watch.Elapsed.TotalSeconds, 29, 35);
        Assert.Equal(4, handler.Counts.Where(pair => pair.Key is not ("initial" or "ledger") && pair.Value == 2).Count());
        Assert.Contains(result.ItemResults!, item => item.Attempt == 2 && !item.Timing.RequestStarted);
        Assert.All(handler.Counts.Values, count => Assert.InRange(count, 1, 2));
        SaveEvidence("once-real-thirty-seconds", handler, result, ReplyQualityRecoveryMode.Once);
    }

    [Fact]
    public async Task PaymentStopOverridesParallelSemanticRejection()
    {
        using var handler = new RecoveryHandler("behavior.0", httpStatus: 402, rejectCoverage: true);
        using var client = new HttpClient(handler);
        var settings = new AiSettings { ApiKey = "test-placeholder" };
        var kernel = KernelFactory.Build(settings, chatHttpClient: client);
        var role = new Role { Id = 1, Name = "甲" };
        var result = await ReplyQualityGate.EvaluateAsync(Candidate, role, KnowledgeRetrievalResult.Disabled(),
            "", "请说明当前边界。", "", [role], settings, kernel.GetRequiredService<IChatCompletionService>(), kernel,
            CancellationToken.None, recoveryMode: ReplyQualityRecoveryMode.Once);
        Assert.Equal(ReplyQualityStatus.Unavailable, result.Status);
        Assert.False(result.RecoveryAttempted);
        Assert.Contains(result.ItemResults!, item => item.Status == ReplyQualityStatus.SemanticReject);
        Assert.Contains(result.RecoveryEvents!, item => item.Event == "PaymentRequiredStopped");
        Assert.All(handler.Counts.Values, count => Assert.Equal(1, count));
    }

    [Fact]
    public void RecoveryIsAnExplicitGateModeAndHasTypedItemResults()
    {
        Assert.Contains(typeof(ReplyQualityGate).GetMethod("EvaluateAsync")!.GetParameters(), parameter => parameter.Name == "recoveryMode");
        Assert.NotNull(typeof(ReplyQualityResult).GetProperty("ItemResults"));
        Assert.NotNull(typeof(ReplyQualityResult).GetProperty("RecoveryAttempted"));
    }

    private static void SaveEvidence(string name, RecoveryHandler handler, ReplyQualityResult result, ReplyQualityRecoveryMode configuredMode = ReplyQualityRecoveryMode.None)
    {
        var directory = Environment.GetEnvironmentVariable("CHATAPP_RECOVERY_OFFLINE_ROOT");
        if (directory is null) return;
        Directory.CreateDirectory(directory);
        File.WriteAllText(Path.Combine(directory, name + ".json"), JsonSerializer.Serialize(new
        {
            Mode = configuredMode.ToString(), RecoveryAttempted = result.RecoveryAttempted, ItemResults = result.ItemResults, RecoveryEvents = result.RecoveryEvents, NetworkHttpRequests = 0, FakeTransportRequests = handler.Counts.Values.Sum(),
            Status = result.Status.ToString(), Requests = handler.Requests.ToArray(), Counts = handler.Counts
        }, new JsonSerializerOptions { WriteIndented = true }));
    }

    private sealed class AuditObserver(IChatCompletionService inner, bool fail) : IChatCompletionService, IReplyQualityAuditObserver
    {
        public ReplyQualityAuditObservation? Observation { get; private set; }
        public IReadOnlyDictionary<string, object?> Attributes => inner.Attributes;
        public void OnCompleted(ReplyQualityAuditObservation observation)
        {
            Observation = observation;
            if (fail) throw new InvalidOperationException("Synthetic diagnostic failure");
        }
        public Task<IReadOnlyList<ChatMessageContent>> GetChatMessageContentsAsync(ChatHistory history,
            PromptExecutionSettings? executionSettings = null, Kernel? kernel = null, CancellationToken cancellationToken = default)
            => inner.GetChatMessageContentsAsync(history, executionSettings, kernel, cancellationToken);
        public IAsyncEnumerable<StreamingChatMessageContent> GetStreamingChatMessageContentsAsync(ChatHistory history,
            PromptExecutionSettings? executionSettings = null, Kernel? kernel = null, CancellationToken cancellationToken = default)
            => inner.GetStreamingChatMessageContentsAsync(history, executionSettings, kernel, cancellationToken);
    }

    private sealed class RecoveryHandler(string? fault, int faultAttempts = int.MaxValue, int? httpStatus = null, bool rejectCoverage = false, bool blockFinalRecovery = false, bool malformedFinal = false) : HttpMessageHandler
    {
        private readonly TaskCompletionSource coverageReturned = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public ConcurrentDictionary<string, int> Counts { get; } = new();
        public ConcurrentQueue<bool> WireChecks { get; } = new();
        public ConcurrentQueue<object> Requests { get; } = new();
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            var body = await request.Content!.ReadAsStringAsync(ct);
            using var wire = JsonDocument.Parse(body);
            var root = wire.RootElement;
            var messages = root.GetProperty("messages");
            var system = messages[0].GetProperty("content").GetString()!;
            using var payload = JsonDocument.Parse(messages[messages.GetArrayLength() - 1].GetProperty("content").GetString()!);
            var data = payload.RootElement;
            var id = system.StartsWith("[回复质量审查]", StringComparison.Ordinal) ? "initial"
                : system.StartsWith("[事实蕴含复核]", StringComparison.Ordinal) ? "ledger"
                : data.GetProperty("ExpectedItemIds")[0].GetString()!;
            var attempt = Counts.AddOrUpdate(id, 1, (_, value) => value + 1);
            WireChecks.Enqueue(root.GetProperty("model").GetString() == AiSettings.DefaultChatModel && root.GetProperty("max_tokens").GetInt32() == 2048);
            var parameters = new
            {
                Model = root.GetProperty("model").GetString(), MaxTokens = root.GetProperty("max_tokens").GetInt32(),
                Temperature = root.TryGetProperty("temperature", out var temperature) ? temperature.GetDouble() : (double?)null,
                EnableThinking = root.TryGetProperty("enable_thinking", out var thinking) ? thinking.GetBoolean() : (bool?)null,
                ReasoningEffort = root.TryGetProperty("reasoning_effort", out var effort) ? effort.GetString() : null
            };
            WireChecks.Enqueue(parameters.Temperature == 0.1 && parameters.EnableThinking == (id == "candidate.coverage") &&
                parameters.ReasoningEffort == (id == "candidate.coverage" ? "high" : null));
            Requests.Enqueue(new { ItemId = id, Attempt = attempt, WireSha256 = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(Encoding.UTF8.GetBytes(body))), Parameters = parameters, FakeTransportRequest = true });
            if (blockFinalRecovery && id is not ("initial" or "ledger"))
            {
                if (attempt == 1) throw new HttpRequestException("Synthetic connection failure");
                await Task.Delay(Timeout.InfiniteTimeSpan, ct);
            }
            if (rejectCoverage && id == "behavior.0") await coverageReturned.Task.WaitAsync(ct);
            if (id == fault && attempt <= faultAttempts)
            {
                if (httpStatus is { } status) return new HttpResponseMessage((HttpStatusCode)status)
                { Content = new StringContent("{\"error\":{\"message\":\"Synthetic failure\",\"type\":\"synthetic\"}}", Encoding.UTF8, "application/json") };
                throw new HttpRequestException("Synthetic connection failure");
            }
            string content;
            if (id == "initial") content = "{\"facts\":[],\"violations\":[],\"valid\":true}";
            else if (id == "ledger") content = JsonSerializer.Serialize(new
            {
                factResults = Array.Empty<object>(), atoms = blockFinalRecovery ? Enumerable.Range(0, 5).Select(index => new
                {
                    subject = "甲", predicate = "在场", factIds = Array.Empty<string>(),
                    segmentIds = new[] { data.GetProperty("CandidateSegments")[0].GetProperty("id").GetString() },
                    evidence = new[] { new { sourceId = "runtime.presentRoles", quote = "当前现场的在场角色：甲。" } }
                }).Cast<object>().ToArray() : Array.Empty<object>(), unsupported = Array.Empty<string>(),
                segmentResults = data.GetProperty("CandidateSegments").EnumerateArray().Select(segment => new
                {
                    segmentId = segment.GetProperty("id").GetString(),
                    nonFactParts = new[] { new { quote = segment.GetProperty("text").GetString(), reason = "当前动作或明确认知边界" } }
                }).ToArray()
            });
            else content = JsonSerializer.Serialize(new { items = data.GetProperty("items").EnumerateArray().Select(item => BehaviorVerdictFixture.ForItem(item, !(rejectCoverage && id == "candidate.coverage"), "本项核验结果")).ToArray() });
            if (malformedFinal && id == "candidate.coverage") content = "not-json";
            if (id == "candidate.coverage") coverageReturned.TrySetResult();
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(JsonSerializer.Serialize(new
                {
                    id = "synthetic", @object = "chat.completion", created = 1, model = AiSettings.DefaultChatModel,
                    choices = new[] { new { index = 0, message = new { role = "assistant", content }, finish_reason = "stop" } }
                }), Encoding.UTF8, "application/json")
            };
        }
    }
}
