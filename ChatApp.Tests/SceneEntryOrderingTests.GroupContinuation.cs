using System.Text.Json;
using ChatApp.Core.Models;
using ChatApp.Core.Services;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.SemanticKernel.ChatCompletion;

namespace ChatApp.Tests;

public sealed partial class SceneEntryOrderingTests
{
    private const string ConciseGroupProgress = "（她转过身，认真看向你。）\n“我先把已经确认的部分说明清楚，再逐项列出仍需要确认的问题，不把准备当成已经完成。”";
    private const string ExpandedPrivateProgress = "（她转过身，认真看向你，稍作思索后开口。）\n“我先把已经确认的部分说明清楚，再逐项列出仍需要确认的问题，不把准备当成已经完成。目前没有依据的部分先保持未知，也不沿用之前未经证实的推测。接下来我会先说明现有信息能支持到哪一步，再把尚待确认的问题分开，这样我们可以继续眼前的话题。”";

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task BriefContinuationUsesTheActualGroupContextForGenerationReviewAndRepair(bool group, bool semanticRetry)
    {
        await using var fixture = await Fixture.CreateAsync();
        fixture.Main.SystemPrompt = "只有用户明确要求时才开始核对；否则先说明准备。";
        fixture.Guest.SystemPrompt = "用户明确点名核对时才完成；其他时候留场说明分工。";
        await fixture.Roles.UpdateAsync(fixture.Main);
        await fixture.Roles.UpdateAsync(fixture.Guest);
        if (!group) await fixture.Lifecycle.CloseAsync(fixture.Scene.Id, "", "fixture reset");
        var model = new QualityRetryChat(semanticRetry ? ["reject", "accept"] : ["accept", "accept"],
            group ? [ConciseGroupProgress, ConciseGroupProgress] : [ConciseGroupProgress, ExpandedPrivateProgress]);
        using var runtime = new RuntimeOverride(await fixture.Config.LoadAsync(), model);
        using var services = new ServiceCollection().AddSingleton<IStoryRuntimeService>(fixture.Runtime).BuildServiceProvider();
        var events = new List<GroupChatEvent>();

        if (group)
            await fixture.CreateGroup(new EntryDirector(fixture.Guest, false), model).SendAsync(
                fixture.Scene.Id, "嗯", new InlineProgress<GroupChatEvent>(events.Add));
        else
            await CreateQualityRetryPrivateChat(fixture, services).SendAsync(fixture.Parent.Id, "嗯");

        var saved = (await fixture.History.GetMessagesAsync(group ? fixture.Scene.Id : fixture.Parent.Id))
            .Where(message => message.Author == MessageAuthor.Assistant).ToArray();
        Assert.Equal(group ? 2 : 1, saved.Length);
        Assert.All(saved, message => Assert.Equal(group ? ConciseGroupProgress : ExpandedPrivateProgress, message.Content));
        Assert.Equal(group && semanticRetry ? 3 : 2, model.GenerationRequests.Count);
        Assert.Equal(group && semanticRetry ? 6 : 4, model.FinalReviewPayloads.Count);
        var finalItems = model.FinalReviewPayloads.Select(value =>
        {
            using var payload = JsonDocument.Parse(value);
            var root = payload.RootElement;
            var item = Assert.Single(root.GetProperty("items").EnumerateArray());
            Assert.Equal(1, root.GetProperty("ItemCount").GetInt32());
            Assert.Equal(item.GetProperty("Id").GetString(), Assert.Single(root.GetProperty("ExpectedItemIds").EnumerateArray()).GetString());
            return item.Clone();
        }).ToArray();
        var candidateChecks = finalItems.GroupBy(item => (
            Speaker: item.GetProperty("CurrentSpeaker").GetString(),
            Reply: item.GetProperty("CandidateReply").GetString())).ToArray();
        Assert.Equal(2, candidateChecks.Length);
        Assert.All(candidateChecks, items =>
        {
            var behaviors = items.Where(item => item.GetProperty("Kind").GetString() == "behavior").ToArray();
            Assert.InRange(behaviors.Length, 1, semanticRetry ? 2 : 1);
            var behavior = behaviors[0];
            Assert.Equal("嗯", behavior.GetProperty("CurrentUserInput").GetString());
            var coverages = items.Where(item => item.GetProperty("Kind").GetString() == "candidate_coverage").ToArray();
            Assert.Equal(behaviors.Length, coverages.Length);
            var coverage = coverages[0];
            Assert.Equal("嗯", coverage.GetProperty("CurrentUserInput").GetString());
            Assert.Equal(behavior.GetProperty("CandidateReply").GetString(), coverage.GetProperty("CandidateReply").GetString());
            Assert.Contains(coverage.GetProperty("CandidateReply").GetString(), new[] { ConciseGroupProgress, ExpandedPrivateProgress });
        });
        Assert.All(model.ReviewPayloads, payload =>
        {
            using var json = JsonDocument.Parse(payload);
            Assert.Equal(group, json.RootElement.GetProperty("IsGroupReply").GetBoolean());
        });
        Assert.All(model.GenerationRequests, request =>
        {
            var instructions = string.Join("\n", request.Where(message => message.Role == AuthorRole.System)
                .Select(message => message.Content));
            if (group)
            {
                Assert.DoesNotContain("至少80", instructions);
                Assert.Contains("整轮", instructions);
                if (!instructions.StartsWith("[回复修正]", StringComparison.Ordinal))
                {
                    using var payload = JsonDocument.Parse(request.Last().Content!);
                    var role = payload.RootElement.GetProperty("CurrentSpeaker").GetString() == fixture.Main.Name
                        ? fixture.Main : fixture.Guest;
                    Assert.Equal(role.SystemPrompt, payload.RootElement.GetProperty("CurrentSpeakerBehavior").GetString());
                    Assert.Equal("嗯", payload.RootElement.GetProperty("CurrentUserInput").GetString());
                }
            }
            else Assert.Contains("至少80", instructions);
        });
        if (semanticRetry)
            Assert.StartsWith("[回复修正]", model.GenerationRequests[1][0].Content);
        if (group) Assert.Equal(2, events.OfType<SpeakerFinished>().Count());
    }

    [Fact]
    public async Task GroupContinuationRetainsItsContextWhenAConfirmedTransitionDiscardsTheDraft()
    {
        await using var fixture = await Fixture.CreateAsync();
        const string draft = "（她转过身。）\n“可以换个地方继续讨论。”[[scene-change]]";
        var model = new QualityRetryChat(["accept"], [draft, ConciseGroupProgress]);
        var confirmations = 0;
        var events = new List<GroupChatEvent>();

        await fixture.CreateGroup(new QualityRetryTransitionDirector(), model).SendAsync(
            fixture.Scene.Id, "嗯", new InlineProgress<GroupChatEvent>(events.Add),
            confirmSceneOpenAsync: (_, _) =>
            {
                confirmations++;
                Assert.Empty(events.OfType<SpeakerStarted>());
                Assert.Single(model.GenerationRequests);
                return Task.FromResult(true);
            });

        Assert.Equal(1, confirmations);
        Assert.Equal(3, model.GenerationRequests.Count);
        Assert.StartsWith("[回复修正]", model.GenerationRequests[1][0].Content);
        Assert.DoesNotContain("至少80", model.GenerationRequests[1][0].Content);
        Assert.Contains("整轮", model.GenerationRequests[1][0].Content);
        for (var index = 0; index < model.GenerationRequests.Count; index++)
        {
            using var payload = JsonDocument.Parse(model.GenerationRequests[index].Last().Content!);
            var earlier = payload.RootElement.GetProperty("EarlierRepliesThisTurn").EnumerateArray().ToArray();
            if (index < 2) Assert.Empty(earlier);
            else Assert.Equal(ConciseGroupProgress, Assert.Single(earlier).GetProperty("Content").GetString());
            Assert.DoesNotContain("可以换个地方继续讨论", payload.RootElement.GetProperty("EarlierRepliesThisTurn").GetRawText());
        }
        Assert.All((await fixture.History.GetMessagesAsync(fixture.Scene.Id))
            .Where(message => message.Author == MessageAuthor.Assistant),
            message => Assert.Equal(ConciseGroupProgress, message.Content));
    }
}
