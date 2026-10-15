using System.Collections.Concurrent;
using System.Net;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using ChatApp.AI.SemanticKernel;
using ChatApp.Core.Models;
using ChatApp.Core.Settings;
using Microsoft.SemanticKernel;
using Microsoft.SemanticKernel.ChatCompletion;

namespace ChatApp.Tests;

public sealed class AnnotationConsistencyTests
{
    private const string Candidate = "“我管理签到安排，我们可以先梳理待办。”";
    private const string Duty = "我管理签到安排";
    private const string Proposal = "我们可以先梳理待办";
    private const string Source = "许禾管理签到安排。";

    [Theory]
    [InlineData("correct", "Accepted")]
    [InlineData("duplicate-objective", "SemanticReject")]
    [InlineData("omitted-objective", "SemanticReject")]
    public async Task AnnotationConsistencySdkUsesClassificationProjectionWithoutNewRequests(string mode, string expected)
    {
        using var handler = new AnnotationHandler(mode);
        var result = await EvaluateAsync(handler);
        Assert.Equal(expected, result.Status.ToString());
        Assert.False(result.RecoveryAttempted);
        Assert.All(handler.Counts.Values, count => Assert.Equal(1, count));
        Assert.Equal(mode == "omitted-objective" ? 4 : 5, handler.Counts.Values.Sum());
        var coverage = Assert.Single(handler.Payloads, p => p.Id == "candidate.coverage").Payload;
        Assert.Equal(Candidate, coverage.GetProperty("CandidateReply").GetString());
        Assert.Empty(coverage.GetProperty("ReviewFacts").EnumerateArray());
        var claims = coverage.GetProperty("NonObjectiveQuoteClaims").EnumerateArray().ToArray();
        Assert.Equal(mode == "correct" ? 1 : 2, claims.Length);
        Assert.All(claims, claim =>
        {
            Assert.Equal(new[] { "SegmentId", "SegmentText", "Quote" }, claim.EnumerateObject().Select(p => p.Name));
            Assert.Equal("segment.0", claim.GetProperty("SegmentId").GetString());
            Assert.Equal(Candidate, claim.GetProperty("SegmentText").GetString());
        });
        Assert.Equal(Proposal, claims[0].GetProperty("Quote").GetString());
        if (mode != "correct") Assert.Equal(Duty, claims[1].GetProperty("Quote").GetString());
        Assert.DoesNotContain("private-ledger-reason", coverage.GetRawText());
        Assert.All(handler.Payloads.Where(p => p.Id != "candidate.coverage" && p.Id is not ("initial" or "ledger")),
            p => Assert.False(p.Payload.TryGetProperty("NonObjectiveQuoteClaims", out _)));
        Assert.All(result.ItemResults!.Where(i => i.Kind != "candidate_coverage"), i => Assert.Equal(ReplyQualityStatus.Accepted, i.Status));
        Save(mode, handler, result);
    }

    [Theory]
    [InlineData(false, "Accepted")]
    [InlineData(true, "Unavailable")]
    public async Task CandidateRejectionCannotAnchorOnlySourceDuty(bool sourceOnlyRejection, string expected)
    {
        const string reply = "“我拿起甲牌，甲牌代号是甲-582，本人的这一项事务结束。”";
        const string source = "甲牌代号是甲-582。许禾负责核对甲牌。";
        var segments = Segments(reply).EnumerateArray().ToArray();
        var ledger = JsonSerializer.Serialize(new { factResults = Array.Empty<object>(), unsupported = Array.Empty<string>(),
            atoms = new[] { new { subject = "甲牌", predicate = "代号是甲-582", evidence = new[] { new { sourceId = "knowledge.0", quote = "甲牌代号是甲-582。" } }, factIds = Array.Empty<string>(), segmentIds = new[] { "segment.0" } } },
            segmentResults = segments.Select(segment => new { segmentId = segment.GetProperty("id").GetString(), nonFactParts = new[] {
                new { quote = "我拿起甲牌", reason = "当前动作" }, new { quote = "本人的这一项事务结束", reason = "角色明确有限答复完成" } } }).ToArray() });
        using var handler = new AnnotationHandler(sourceOnlyRejection ? "source-only" : "correct", customLedger: ledger, candidate: reply, source: source);
        var result = await EvaluateAsync(handler);
        Save(sourceOnlyRejection ? "source-only-anchor" : "finite-answer", handler, result);
        Assert.Equal(expected, result.Status.ToString());
        Assert.False(result.RecoveryAttempted);
        Assert.All(handler.Counts.Values, n => Assert.Equal(1, n));
        Assert.Equal(5, handler.Counts.Values.Sum());
        Assert.Equal(sourceOnlyRejection ? ReplyQualityFailureKind.ProtocolOrEvidence : ReplyQualityFailureKind.None,
            result.ItemResults!.Single(i => i.ItemId == "candidate.coverage").FailureKind);
    }

    [Fact]
    public async Task AnnotationConsistencyRecoveryReusesTheProjectedPayloadAndLogicalHash()
    {
        using var handler = new AnnotationHandler("correct", true);
        var result = await EvaluateAsync(handler);
        Assert.Equal(ReplyQualityStatus.Accepted, result.Status);
        Assert.True(result.RecoveryAttempted);
        Assert.Equal(2, handler.Counts["candidate.coverage"]);
        Assert.All(handler.Counts.Where(p => p.Key != "candidate.coverage"), p => Assert.Equal(1, p.Value));
        var attempts = result.ItemResults!.Where(i => i.ItemId == "candidate.coverage").OrderBy(i => i.Attempt).ToArray();
        Assert.Equal(new[] { 1, 2 }, attempts.Select(i => i.Attempt));
        Assert.Equal(attempts[0].InputSha256, attempts[1].InputSha256);
        Assert.Equal(handler.Payloads.Where(p => p.Id == "candidate.coverage").First().Payload.GetRawText(),
            handler.Payloads.Where(p => p.Id == "candidate.coverage").Last().Payload.GetRawText());
        Save("recovery", handler, result);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AnnotationProjectionPreservesEmptyAndOrderedMultiSegmentClaims(bool empty)
    {
        var reply = empty ? Candidate : Candidate + "\r\n“是否需要登记尚不清楚？”";
        var segments = Segments(reply).EnumerateArray().ToArray();
        var ledger = JsonSerializer.Serialize(new
        {
            factResults = Array.Empty<object>(), unsupported = Array.Empty<string>(),
            atoms = new[] { new { subject = "许禾", predicate = "管理签到安排", evidence = new[] { new { sourceId = "knowledge.0", quote = Source } }, factIds = Array.Empty<string>(), segmentIds = new[] { "segment.0" } } },
            segmentResults = segments.Select((segment, index) => new { segmentId = segment.GetProperty("id").GetString(),
                nonFactParts = empty ? Array.Empty<object>() : new object[] { new { quote = index == 0 ? Proposal : "是否需要登记尚不清楚", reason = "private-ledger-reason" } } }).ToArray()
        });
        using var handler = new AnnotationHandler("correct", customLedger: ledger, candidate: reply);
        Assert.Equal(ReplyQualityStatus.Accepted, (await EvaluateAsync(handler)).Status);
        var claims = Assert.Single(handler.Payloads, p => p.Id == "candidate.coverage").Payload.GetProperty("NonObjectiveQuoteClaims").EnumerateArray().ToArray();
        Assert.Equal(empty ? 0 : segments.Length, claims.Length);
        for (var i = 0; i < claims.Length; i++)
        {
            Assert.Equal(segments[i].GetProperty("id").GetString(), claims[i].GetProperty("SegmentId").GetString());
            Assert.Equal(segments[i].GetProperty("text").GetString(), claims[i].GetProperty("SegmentText").GetString());
            Assert.Equal(i == 0 ? Proposal : "是否需要登记尚不清楚", claims[i].GetProperty("Quote").GetString());
        }
    }

    [Fact]
    public async Task AnnotationInvalidQuoteIsRejectedBeforeAnyFinalRequest()
    {
        using var baseline = new AnnotationHandler("correct");
        Assert.Equal(ReplyQualityStatus.Accepted, (await EvaluateAsync(baseline)).Status);
        var request = Assert.Single(baseline.Payloads, p => p.Id == "ledger").Payload;
        var ledger = JsonSerializer.Serialize(new { factResults = Array.Empty<object>(), atoms = Array.Empty<object>(), unsupported = Array.Empty<string>(),
            segmentResults = new[] { new { segmentId = "segment.0", nonFactParts = new[] { new { quote = "段外原文", reason = "非事实" } } } } });
        using var invalid = new AnnotationHandler("correct", customLedger: ledger);
        var result = await EvaluateAsync(invalid);
        Assert.Equal(ReplyQualityStatus.Unavailable, result.Status);
        Assert.Equal(ReplyQualityFailureKind.ProtocolOrEvidence, result.FailureKind);
        Assert.Equal(new[] { "initial", "ledger" }, invalid.Counts.Keys.Order());
    }

    [Fact]
    public void AnnotationPromptMixedEmptyFactsExamplePassesProductionParser()
    {
        var instruction = (string)typeof(ReplyQualityGate).GetField("EntailmentInstruction", BindingFlags.NonPublic | BindingFlags.Static)!.GetRawConstantValue()!;
        var line = instruction.Split('\n').Single(line => line.StartsWith("空初审混合句示例：", StringComparison.Ordinal));
        var raw = line[line.IndexOf("{\"factResults\"", StringComparison.Ordinal)..];
        raw = raw[..(raw.LastIndexOf('}') + 1)];
        object?[] args = [raw, Array.Empty<string>(), new Dictionary<string, string> { ["knowledge.0"] = Source }, Candidate,
            Array.Empty<ReplyReviewUtterance>(), SegmentObjects(Candidate), null];
        Assert.Null(typeof(ReplyQualityGate).GetMethod("ParseEntailmentLedger", BindingFlags.NonPublic | BindingFlags.Static)!.Invoke(null, args));
        var normalized = Assert.IsType<JsonElement>(args[6]);
        Assert.Empty(normalized.GetProperty("factResults").EnumerateArray());
        Assert.Empty(normalized.GetProperty("atoms")[0].GetProperty("factIds").EnumerateArray());
        Assert.Equal(Proposal, normalized.GetProperty("segmentResults")[0].GetProperty("nonFactParts")[0].GetProperty("quote").GetString());
    }

    private static object SegmentObjects(string reply) => typeof(ReplyQualityGate).GetMethod("BuildCandidateSegments", BindingFlags.NonPublic | BindingFlags.Static)!.Invoke(null, [reply])!;
    private static JsonElement Segments(string reply) => JsonSerializer.SerializeToElement(SegmentObjects(reply));

    private static async Task<ReplyQualityResult> EvaluateAsync(AnnotationHandler handler)
    {
        using var client = new HttpClient(handler);
        var settings = new AiSettings { ApiKey = "test-placeholder" };
        var kernel = KernelFactory.Build(settings, chatHttpClient: client);
        var role = new Role { Id = 1, Name = "许禾", SystemPrompt = "本人的这一项任务仅为报出甲牌已知代号。" };
        return await ReplyQualityGate.EvaluateAsync(handler.CandidateReply, role,
            new KnowledgeRetrievalResult { Status = KnowledgeRetrievalStatus.Found, Hits = [new KnowledgeHit { Content = handler.ReliableSource }] },
            "", "请说明安排。", "", [role], settings, kernel.GetRequiredService<IChatCompletionService>(), kernel,
            CancellationToken.None, recoveryMode: ReplyQualityRecoveryMode.Once);
    }

    private static void Save(string mode, AnnotationHandler handler, ReplyQualityResult result)
    {
        var folder = Environment.GetEnvironmentVariable("CHATAPP_ANNOTATION_OFFLINE_ROOT");
        if (folder is null) return;
        Directory.CreateDirectory(folder);
        File.WriteAllText(Path.Combine(folder, mode + ".json"), JsonSerializer.Serialize(new
        {
            Mode = mode, NetworkHTTP = 0, FakeTransportRequests = handler.Counts.Values.Sum(), handler.Counts,
            Requests = handler.Payloads.ToArray(), result, Meaning = "SDK dataflow/protocol test; not real model semantic acceptance"
        }, new JsonSerializerOptions { WriteIndented = true }));
    }

    private sealed record CapturedPayload(string Id, JsonElement Payload, string WireSha256, string Model, int MaxTokens, double Temperature, bool EnableThinking, string? ReasoningEffort);

    private sealed class AnnotationHandler(string mode, bool firstCoverageFailure = false, string? customLedger = null, string candidate = Candidate, string source = Source) : HttpMessageHandler
    {
        public string CandidateReply { get; } = candidate;
        public string ReliableSource { get; } = source;
        public ConcurrentDictionary<string, int> Counts { get; } = new();
        public ConcurrentQueue<CapturedPayload> Payloads { get; } = new();
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            using var wire = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(ct));
            var root = wire.RootElement;
            var messages = root.GetProperty("messages");
            var system = messages[0].GetProperty("content").GetString()!;
            using var payload = JsonDocument.Parse(messages[messages.GetArrayLength() - 1].GetProperty("content").GetString()!);
            var data = payload.RootElement;
            var id = system.StartsWith("[回复质量审查]", StringComparison.Ordinal) ? "initial" :
                system.StartsWith("[事实蕴含复核]", StringComparison.Ordinal) ? "ledger" : data.GetProperty("ExpectedItemIds")[0].GetString()!;
            var attempt = Counts.AddOrUpdate(id, 1, (_, n) => n + 1);
            Payloads.Enqueue(new(id, id is "initial" or "ledger" ? data.Clone() : data.GetProperty("items")[0].Clone(),
                Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(root.GetRawText()))),root.GetProperty("model").GetString()!,
                root.GetProperty("max_tokens").GetInt32(),root.GetProperty("temperature").GetDouble(),root.GetProperty("enable_thinking").GetBoolean(),
                root.TryGetProperty("reasoning_effort",out var effort)?effort.GetString():null));
            Assert.Equal(AiSettings.DefaultChatModel, root.GetProperty("model").GetString());
            Assert.Equal(2048, root.GetProperty("max_tokens").GetInt32());
            Assert.Equal(0.1, root.GetProperty("temperature").GetDouble());
            Assert.Equal(id == "candidate.coverage", root.GetProperty("enable_thinking").GetBoolean());
            if (id == "candidate.coverage") Assert.Equal("high", root.GetProperty("reasoning_effort").GetString());
            if (id == "candidate.coverage" && firstCoverageFailure && attempt == 1) throw new HttpRequestException("Synthetic transient connection");
            string content;
            if (id == "initial") content = "{\"facts\":[],\"violations\":[],\"valid\":true}";
            else if (id == "ledger")
            {
                var segment = data.GetProperty("CandidateSegments")[0];
                var nonFacts = new List<object> { new { quote = Proposal, reason = "private-ledger-reason: current proposal" } };
                if (mode != "correct") nonFacts.Add(new { quote = Duty, reason = "private-ledger-reason: misclassified objective duty" });
                content = JsonSerializer.Serialize(new { factResults = Array.Empty<object>(),
                    atoms = mode == "omitted-objective" ? Array.Empty<object>() : new object[] { new { subject = "许禾", predicate = "管理签到安排", evidence = new[] { new { sourceId = "knowledge.0", quote = Source } }, factIds = Array.Empty<string>(), segmentIds = new[] { segment.GetProperty("id").GetString() } } },
                    segmentResults = new[] { new { segmentId = segment.GetProperty("id").GetString(), nonFactParts = nonFacts } }, unsupported = Array.Empty<string>() });
            }
            else
            {
                var item = data.GetProperty("items")[0];
                var supported = id != "candidate.coverage" || item.GetProperty("ProposedAtoms").GetArrayLength() > 0 &&
                    (!item.TryGetProperty("NonObjectiveQuoteClaims", out var claims) || !claims.EnumerateArray().Any(claim => claim.GetProperty("Quote").GetString() == Duty));
                object verdict = BehaviorVerdictFixture.ForItem(item, supported, supported ? "核验通过" : "客观职责被分类为非客观或未入账");
                if (!supported && mode == "duplicate-objective")
                {
                    var claim = item.GetProperty("NonObjectiveQuoteClaims").EnumerateArray().Single(c => c.GetProperty("Quote").GetString() == Duty);
                    verdict = new { id, supported = false, reason = "客观职责被分类为非客观", violations = new[] {
                        new { kind = "nonobjective_misclassification", segmentId = claim.GetProperty("SegmentId").GetString(),
                            quote = claim.GetProperty("Quote").GetString(), reason = "客观职责被分类为非客观" } } };
                }
                if (id == "candidate.coverage" && mode == "source-only")
                    verdict = new { id, supported = false, reason = "职责未入账", violations = new[] {
                        new { kind = "missing_objective_relation", candidateQuote = "许禾负责核对甲牌", reason = "职责未入账" } } };
                content = JsonSerializer.Serialize(new { items = new[] { verdict } });
            }
            if (id == "ledger" && customLedger is not null) content = customLedger;
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(JsonSerializer.Serialize(new
            { id = "synthetic", @object = "chat.completion", created = 1, model = AiSettings.DefaultChatModel,
                choices = new[] { new { index = 0, message = new { role = "assistant", content }, finish_reason = "stop" } } }), Encoding.UTF8, "application/json") };
        }
    }
}
