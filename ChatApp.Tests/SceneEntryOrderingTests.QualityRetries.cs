using System.Runtime.CompilerServices;
using System.Text.Json;
using ChatApp.AI.SemanticKernel;
using ChatApp.Core.Models;
using ChatApp.Core.Services;
using ChatApp.Core.Settings;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.SemanticKernel;
using Microsoft.SemanticKernel.ChatCompletion;

namespace ChatApp.Tests;

public sealed partial class SceneEntryOrderingTests
{
    private const string InitialQualityDraft = "（她稍作思索。）\n“我会先说明已经掌握的信息，尚不明确的部分暂时保留。”";
    private const string RevisedQualityDraft = "（她重新理清思路。）\n“接下来我会逐项说明能确认的内容，不把尚待核对的部分当成结论。”";

    public static IEnumerable<object[]> QualityRetryCases()
    {
        foreach (var path in new[] { "private", "group", "greeting" })
        foreach (var first in new[] { "unavailable", "timeout", "ledger-unavailable", "protocol-unavailable", "reject" })
        foreach (var second in new[] { "accept", "unavailable", "reject" })
            yield return [path, first, second];
    }

    [Theory]
    [MemberData(nameof(QualityRetryCases))]
    public async Task QualityRetryKeepsUnavailableDraftsAndRegeneratesOnlySemanticRejections(
        string path, string first, string second)
    {
        await using var fixture = await Fixture.CreateAsync();
        if (path != "group") await fixture.Lifecycle.CloseAsync(fixture.Scene.Id, "", "fixture reset");
        var model = new QualityRetryChat(first == "protocol-unavailable" ? ["malformed", "malformed", second] : [first, second],
            [InitialQualityDraft, RevisedQualityDraft]);
        using var runtime = new RuntimeOverride(await fixture.Config.LoadAsync(), model);
        using var services = new ServiceCollection().AddSingleton<IStoryRuntimeService>(fixture.Runtime).BuildServiceProvider();
        var chat = CreateQualityRetryPrivateChat(fixture, services);
        var visible = new List<string>();
        var groupEvents = new List<GroupChatEvent>();
        var conversationId = path == "group" ? fixture.Scene.Id : fixture.Parent.Id;
        model.BeforeFirstReview = async () =>
        {
            Assert.Empty(visible);
            Assert.Empty(groupEvents.OfType<SpeakerStarted>());
            Assert.DoesNotContain(await fixture.History.GetMessagesAsync(conversationId),
                message => message.Author == MessageAuthor.Assistant);
        };

        async Task InvokeAsync()
        {
            if (path == "group")
                await fixture.CreateGroup(new EntryDirector(fixture.Guest, false), model).SendAsync(
                    fixture.Scene.Id, "请说明目前能够确认的内容。", new InlineProgress<GroupChatEvent>(groupEvents.Add));
            else if (path == "greeting")
                await chat.GreetAsync(fixture.Parent.Id, new InlineProgress<string>(visible.Add));
            else
                await chat.SendAsync(fixture.Parent.Id, "请说明目前能够确认的内容。", new InlineProgress<string>(visible.Add));
        }

        var succeeds = first != "protocol-unavailable" && second == "accept";
        if (succeeds) await InvokeAsync();
        else await Assert.ThrowsAsync<InvalidOperationException>(InvokeAsync);

        var nextSpeaker = succeeds && path == "group" ? 1 : 0;
        var reviewCount = first == "ledger-unavailable" ? 1 : 2;
        Assert.Equal((first == "reject" ? 2 : 1) + nextSpeaker, model.GenerationRequests.Count);
        Assert.Equal(reviewCount + nextSpeaker, model.ReviewPayloads.Count);
        Assert.Equal((first == "ledger-unavailable" ? 2 : first == "reject" && second != "unavailable" ? 2 : first == "protocol-unavailable" ? 0 : first is "unavailable" or "timeout" && second == "unavailable" ? 0 : 1) + nextSpeaker,
            model.LedgerPayloads.Count);
        using var firstPayload = JsonDocument.Parse(model.ReviewPayloads[0]);
        Assert.Equal(InitialQualityDraft, firstPayload.RootElement.GetProperty("CandidateReply").GetString());
        var expected = first == "reject" ? RevisedQualityDraft : InitialQualityDraft;
        if (first == "reject")
        {
            using var secondPayload = JsonDocument.Parse(model.ReviewPayloads[1]);
            Assert.Equal(expected, secondPayload.RootElement.GetProperty("CandidateReply").GetString());
            Assert.Contains("待修正的问题", string.Join("\n", model.GenerationRequests[1].Select(message => message.Content)));
        }
        else Assert.All(model.ReviewPayloads.Take(reviewCount), payload => Assert.Equal(model.ReviewPayloads[0], payload));
        if (first == "ledger-unavailable") Assert.Equal(model.LedgerPayloads[0], model.LedgerPayloads[1]);
        var saved = (await fixture.History.GetMessagesAsync(conversationId))
            .Where(message => message.Author == MessageAuthor.Assistant).ToList();
        if (succeeds)
        {
            Assert.Equal(1 + nextSpeaker, saved.Count);
            Assert.Equal(expected, saved[0].Content);
            Assert.Equal(1 + nextSpeaker, path == "group" ? groupEvents.OfType<SpeakerStarted>().Count() : visible.Count);
        }
        else
        {
            Assert.Empty(saved);
            Assert.Empty(visible);
            Assert.Empty(groupEvents.OfType<SpeakerStarted>());
        }
    }

    [Theory]
    [InlineData("accept", "Accepted")]
    [InlineData("reject", "SemanticReject")]
    [InlineData("reject-unavailable-text", "SemanticReject")]
    [InlineData("unavailable", "Unavailable")]
    public async Task TypedQualityStatusDistinguishesOperationalFailureFromModelViolationText(string outcome, string expected)
    {
        var role = new Role { Id = 1, Name = "凯尔希" };
        var model = new QualityRetryChat([outcome], [InitialQualityDraft]);

        var result = await ReplyQualityGate.EvaluateAsync(InitialQualityDraft, role, KnowledgeRetrievalResult.Disabled(),
            "", "请说明目前能够确认的内容。", "", [role], new AiSettings(), model, new Kernel(), CancellationToken.None);

        Assert.Equal(expected, result.Status.ToString());
        Assert.Equal(expected == "Accepted", result.Reason is null);
        Assert.Single(model.ReviewPayloads);
    }

    [Theory]
    [InlineData("private", 1)]
    [InlineData("private", 2)]
    [InlineData("group", 1)]
    [InlineData("group", 2)]
    [InlineData("greeting", 1)]
    [InlineData("greeting", 2)]
    public async Task CancellationWhileRecheckingACandidateDoesNotGenerateOrPublishAnotherReply(string path, int cancelAt)
    {
        await using var fixture = await Fixture.CreateAsync();
        if (path != "group") await fixture.Lifecycle.CloseAsync(fixture.Scene.Id, "", "fixture reset");
        using var cts = new CancellationTokenSource();
        var model = new QualityRetryChat(["unavailable", "accept"], [InitialQualityDraft, RevisedQualityDraft])
        {
            OnReview = index => { if (index == cancelAt) cts.Cancel(); }
        };
        using var runtime = new RuntimeOverride(await fixture.Config.LoadAsync(), model);
        using var services = new ServiceCollection().AddSingleton<IStoryRuntimeService>(fixture.Runtime).BuildServiceProvider();
        var chat = CreateQualityRetryPrivateChat(fixture, services);
        var visible = new List<string>();
        var groupEvents = new List<GroupChatEvent>();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(async () =>
        {
            if (path == "group")
                await fixture.CreateGroup(new EntryDirector(fixture.Guest, false), model).SendAsync(fixture.Scene.Id,
                    "请说明目前能够确认的内容。", new InlineProgress<GroupChatEvent>(groupEvents.Add), ct: cts.Token);
            else if (path == "greeting")
                await chat.GreetAsync(fixture.Parent.Id, new InlineProgress<string>(visible.Add), cts.Token);
            else
                await chat.SendAsync(fixture.Parent.Id, "请说明目前能够确认的内容。", new InlineProgress<string>(visible.Add), cts.Token);
        });

        Assert.Single(model.GenerationRequests);
        Assert.Equal(cancelAt, model.ReviewPayloads.Count);
        Assert.Empty(visible);
        Assert.Empty(groupEvents.OfType<SpeakerStarted>());
        Assert.DoesNotContain(await fixture.History.GetMessagesAsync(path == "group" ? fixture.Scene.Id : fixture.Parent.Id),
            message => message.Author == MessageAuthor.Assistant);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task ASceneDecisionAfterAnUnavailableReviewDiscardsTheBufferedDraft(bool group, bool accept)
    {
        await using var fixture = await Fixture.CreateAsync();
        if (!group) await fixture.Lifecycle.CloseAsync(fixture.Scene.Id, "", "fixture reset");
        const string draft = "（她停下手里的动作。）\n“可以换个地方继续讨论。”[[scene-change]]";
        var model = new QualityRetryChat(["unavailable", "accept"], [draft, RevisedQualityDraft]);
        using var runtime = new RuntimeOverride(await fixture.Config.LoadAsync(), model);
        var director = new QualityRetryTransitionDirector();
        using var services = new ServiceCollection().AddSingleton<IStoryRuntimeService>(fixture.Runtime)
            .AddSingleton<ISceneDirectorService>(director).AddSingleton<ISceneLifecycleService>(fixture.Lifecycle)
            .BuildServiceProvider();
        var visible = new List<string>();
        var groupEvents = new List<GroupChatEvent>();
        var confirmations = 0;
        Task<bool> ConfirmAsync(SceneOpenProposal _, CancellationToken ct)
        {
            confirmations++;
            Assert.Equal(2, model.ReviewPayloads.Count);
            Assert.Single(model.GenerationRequests);
            Assert.Empty(visible);
            Assert.Empty(groupEvents.OfType<SpeakerStarted>());
            return Task.FromResult(accept);
        }

        if (group)
            await fixture.CreateGroup(director, model).SendAsync(fixture.Scene.Id, "请继续说明当前问题。",
                new InlineProgress<GroupChatEvent>(groupEvents.Add), confirmSceneOpenAsync: ConfirmAsync);
        else
            await CreateQualityRetryPrivateChat(fixture, services).SendAsync(fixture.Parent.Id, "请继续说明当前问题。",
                new InlineProgress<string>(visible.Add), confirmSceneOpenAsync: ConfirmAsync);

        Assert.Equal(1, confirmations);
        Assert.Equal(group ? 3 : 2, model.GenerationRequests.Count);
        Assert.Equal(model.ReviewPayloads[0], model.ReviewPayloads[1]);
        using var afterConfirmation = JsonDocument.Parse(model.ReviewPayloads[2]);
        Assert.Equal(RevisedQualityDraft, afterConfirmation.RootElement.GetProperty("CandidateReply").GetString());
        var confirmedState = afterConfirmation.RootElement.GetProperty("ConfirmedNarrativeState").GetString()!;
        if (accept) Assert.Contains("休息室", confirmedState);
        else
        {
            AssertDeclinedSceneContinuation(confirmedState);
            Assert.All(model.GenerationRequests.Skip(1), request =>
            {
                using var payload = JsonDocument.Parse(request.Last().Content!);
                AssertDeclinedSceneContinuation(payload.RootElement.GetProperty("ConfirmedNarrativeState").GetString()!);
            });
        }
        Assert.All((await fixture.History.GetMessagesAsync(group ? fixture.Scene.Id : fixture.Parent.Id))
            .Where(message => message.Author == MessageAuthor.Assistant), message => Assert.Equal(RevisedQualityDraft, message.Content));
    }

    private static ChatOrchestrator CreateQualityRetryPrivateChat(Fixture fixture, IServiceProvider services) =>
        new(fixture.Config, fixture.History, fixture.Roles, new NoMemory(), fixture.Knowledge,
            services, NullLogger<ChatOrchestrator>.Instance);

    private sealed class QualityRetryChat(IReadOnlyList<string> outcomes, IReadOnlyList<string> replies) : IChatCompletionService
    {
        public List<ChatHistory> GenerationRequests { get; } = [];
        public List<string> ReviewPayloads { get; } = [];
        public List<string> LedgerPayloads { get; } = [];
        public List<string> FinalReviewPayloads { get; } = [];
        public Func<Task>? BeforeFirstReview { get; set; }
        public Action<int>? OnReview { get; init; }
        private string? latestOutcome;
        public IReadOnlyDictionary<string, object?> Attributes { get; } = new Dictionary<string, object?>();

        public async Task<IReadOnlyList<ChatMessageContent>> GetChatMessageContentsAsync(ChatHistory h,
            PromptExecutionSettings? s = null, Kernel? k = null, CancellationToken cancellationToken = default)
        {
            if (h[0].Content?.StartsWith("[回复质量审查]", StringComparison.Ordinal) == true)
            {
                ReviewPayloads.Add(h.Last().Content!);
                if (ReviewPayloads.Count == 1 && BeforeFirstReview is not null) await BeforeFirstReview();
                OnReview?.Invoke(ReviewPayloads.Count);
                cancellationToken.ThrowIfCancellationRequested();
                var outcome = ReviewPayloads.Count <= outcomes.Count ? outcomes[ReviewPayloads.Count - 1] : "accept";
                latestOutcome = outcome;
                if (outcome == "unavailable") throw new HttpRequestException("synthetic provider failure");
                if (outcome == "timeout") throw new OperationCanceledException("synthetic internal timeout");
                if (outcome == "malformed") return [new(AuthorRole.Assistant, "not-json")];
                return [new(AuthorRole.Assistant, "{\"facts\":[],\"violations\":[],\"valid\":true}")];
            }
            if (h[0].Content?.StartsWith("[事实蕴含复核]", StringComparison.Ordinal) == true)
            {
                LedgerPayloads.Add(h.Last().Content!);
                if (outcomes[0] == "ledger-unavailable")
                {
                    latestOutcome = LedgerPayloads.Count == 1 ? "ledger-unavailable" : outcomes.Count > 1 ? outcomes[1] : "accept";
                    if (latestOutcome is "ledger-unavailable" or "unavailable") throw new HttpRequestException("synthetic ledger failure");
                }
                return [new(AuthorRole.Assistant, SegmentLedgerFixture.NonFacts(h))];
            }
            if (h[0].Content?.StartsWith("你是行为规则核验器", StringComparison.Ordinal) == true)
            {
                FinalReviewPayloads.Add(h.Last().Content!);
                if (latestOutcome is "reject" or "reject-unavailable-text")
                {
                    using var payload = JsonDocument.Parse(h.Last().Content!);
                    var item = payload.RootElement.GetProperty("items")[0];
                    var rule = item.GetProperty("RuleSources").EnumerateArray().Single(source => source.GetProperty("Id").GetString() == "runtime.reply-quality");
                    var reason = latestOutcome == "reject" ? "待修正的问题" : "质量审核暂时不可用，当前回复尚未通过核验，请重新生成。";
                    return [new(AuthorRole.Assistant, JsonSerializer.Serialize(new { items = new[] { new {
                        id = "behavior.0", supported = false, reason, violations = new[] { new {
                            sourceId = "runtime.reply-quality", ruleQuote = rule.GetProperty("Content").GetString(),
                            conditionQuote = "", conditionStatus = "none", candidateQuote = "",
                            missingRequiredAction = true, reason } } } } }))];
                }
                return [new(AuthorRole.Assistant, BehaviorVerdictFixture.Accept(h))];
            }
            if (h[0].Content?.StartsWith("你是封闭证据蕴含核验器", StringComparison.Ordinal) == true ||
                h[0].Content?.StartsWith("你是单项事实覆盖核验器", StringComparison.Ordinal) == true ||
                h[0].Content?.StartsWith("你是候选全文覆盖核验器", StringComparison.Ordinal) == true)
            {
                FinalReviewPayloads.Add(h.Last().Content!);
                using var payload = System.Text.Json.JsonDocument.Parse(h.Last().Content!);
                return [new(AuthorRole.Assistant, System.Text.Json.JsonSerializer.Serialize(new
                {
                    items = payload.RootElement.GetProperty("items").EnumerateArray().Select(item => BehaviorVerdictFixture.ForItem(item, true, "满足当前角色条件。")).ToArray()
                }))];
            }
            throw new InvalidOperationException("Unexpected model utility request.");
        }

        public async IAsyncEnumerable<StreamingChatMessageContent> GetStreamingChatMessageContentsAsync(ChatHistory h,
            PromptExecutionSettings? s = null, Kernel? k = null,
            [EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            GenerationRequests.Add(new ChatHistory(h));
            await Task.Yield();
            cancellationToken.ThrowIfCancellationRequested();
            yield return new(AuthorRole.Assistant, replies[Math.Min(GenerationRequests.Count - 1, replies.Count - 1)]);
        }
    }

    private sealed class QualityRetryTransitionDirector : ISceneDirectorService
    {
        private static SceneTurnPlan Plan(Conversation conversation, string text, SceneDecisionAuthor author) =>
            new(conversation.Type == ConversationType.Private ? SceneRoutingAction.StayPrivate : SceneRoutingAction.ContinueAutoScene,
                author == SceneDecisionAuthor.Assistant && text.Contains("换个地方") ? SceneBoundaryKind.ContinuousChange : SceneBoundaryKind.None,
                author == SceneDecisionAuthor.Assistant && text.Contains("换个地方") ? "休息室" : conversation.SceneLocation,
                conversation.SceneName, [], [], [], [], "", "test");
        public Task<SceneTurnPlan> PlanPrivateAsync(Conversation c, Role r, string t,
            SceneDecisionAuthor author = SceneDecisionAuthor.User, CancellationToken ct = default) => Task.FromResult(Plan(c, t, author));
        public Task<SceneTurnPlan> PlanSceneAsync(Conversation c, string t,
            SceneDecisionAuthor author = SceneDecisionAuthor.User, CancellationToken ct = default) => Task.FromResult(Plan(c, t, author));
        public Task<SceneDecision> AnalyzePrivateAsync(Conversation c, Role r, string t, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<SceneDecision> AnalyzeSceneAsync(Conversation c, string t, CancellationToken ct = default) => throw new NotSupportedException();
    }
}
