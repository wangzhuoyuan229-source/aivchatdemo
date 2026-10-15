using System.Text.Json;
using ChatApp.Core.Models;

namespace ChatApp.Tests;

public sealed partial class SceneEntryOrderingTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task DepartedSpeakersKeepTheirSavedIdentityInNextTurnGenerationAndRepair(bool retry)
    {
        await using var fixture = await Fixture.CreateAsync();
        var remainingGuest = await fixture.Roles.CreateAsync(new Role { Name = "能天使" });
        await fixture.Lifecycle.AddParticipantAsync(fixture.Scene.Id, remainingGuest.Id,
            SceneParticipantSource.UserIntroduced);
        const string departure = "（阿米娅走出会议室。）\n“我的这项答复已经完成。”";
        var departedMessage = await fixture.History.AddMessageAsync(new Message
        {
            ConversationId = fixture.Scene.Id, RoleId = fixture.Guest.Id,
            Author = MessageAuthor.Assistant, SpeakerNameSnapshot = fixture.Guest.Name,
            Content = departure
        });
        const string priorName = "凯尔希旧称";
        const string earlierAnswer = "“我们随后继续讨论。”";
        var renamedMessage = await fixture.History.AddMessageAsync(new Message
        {
            ConversationId = fixture.Scene.Id, RoleId = fixture.Main.Id,
            Author = MessageAuthor.Assistant, SpeakerNameSnapshot = priorName,
            Content = earlierAnswer
        });
        const string legacyAnswer = "“先保留尚待确认的问题。”";
        await fixture.History.AddMessageAsync(new Message
        {
            ConversationId = fixture.Scene.Id, RoleId = fixture.Main.Id,
            Author = MessageAuthor.Assistant, Content = legacyAnswer
        });
        await fixture.Lifecycle.RemoveParticipantAsync(fixture.Scene.Id, fixture.Guest.Id);
        var model = new QualityRetryChat(retry ? ["reject", "accept"] : ["accept"],
            [ConciseGroupProgress, ConciseGroupProgress]);

        var result = await fixture.CreateGroup(new EntryDirector(fixture.Guest, false), model).SendAsync(
            fixture.Scene.Id, "请继续讨论我们仍待确认的问题。", mentionedRoleIds: [fixture.Main.Id]);

        Assert.Single(result.Messages);
        Assert.Equal(retry ? 2 : 1, model.GenerationRequests.Count);
        Assert.All(model.GenerationRequests, request =>
        {
            using var payload = JsonDocument.Parse(request.Last().Content!);
            var root = payload.RootElement;
            AssertHistoryAndCurrentMembers(root, "ConversationHistory");
            Assert.Empty(root.GetProperty("EarlierRepliesThisTurn").EnumerateArray());
        });
        if (retry) Assert.StartsWith("[回复修正]", model.GenerationRequests[1][0].Content);
        Assert.All(model.ReviewPayloads, content =>
        {
            using var payload = JsonDocument.Parse(content);
            var root = payload.RootElement;
            AssertHistoryAndCurrentMembers(root, "ConversationHistoryOnly");
            var utterances = root.GetProperty("ConversationUtterances").EnumerateArray().ToArray();
            Assert.Equal(fixture.Guest.Name, Assert.Single(utterances,
                item => item.GetProperty("MessageId").GetInt32() == departedMessage.Id)
                .GetProperty("SpeakerName").GetString());
            Assert.Equal(priorName, Assert.Single(utterances,
                item => item.GetProperty("MessageId").GetInt32() == renamedMessage.Id)
                .GetProperty("SpeakerName").GetString());
        });
        var members = await fixture.History.GetMembersAsync(fixture.Scene.Id);
        Assert.DoesNotContain(members, member => member.RoleId == fixture.Guest.Id);
        Assert.Equal(new[] { fixture.Main.Id, remainingGuest.Id }.Order(), members.Select(member => member.RoleId).Order());

        void AssertHistoryAndCurrentMembers(JsonElement root, string historyProperty)
        {
            var history = root.GetProperty(historyProperty).GetString();
            Assert.Contains($"[{fixture.Guest.Name}] {departure}", history);
            Assert.DoesNotContain($"[AI] {departure}", history);
            Assert.Contains($"[{priorName}] {earlierAnswer}", history);
            Assert.Contains($"[{fixture.Main.Name}] {legacyAnswer}", history);
            var participants = root.GetProperty("Participants").EnumerateArray().Select(item => item.GetString()).ToArray();
            Assert.DoesNotContain(fixture.Guest.Name, participants);
            Assert.Equal(new[] { fixture.Main.Name, remainingGuest.Name }.Order(), participants.Order());
        }
    }
}
