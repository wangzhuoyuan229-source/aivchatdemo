using ChatApp.AI.SemanticKernel;
using ChatApp.Core.Models;
using Microsoft.SemanticKernel.ChatCompletion;

namespace ChatApp.Tests;

public sealed partial class SceneEntryOrderingTests
{
    private static void AssertDeclinedSceneContinuation(string state)
    {
        Assert.Contains("本轮不重新建议、发出或征询刚取消的同一邀请、入退场或转场", state);
        Assert.Contains("继续当前角色本人能独立完成的准备", state);
        Assert.Contains("后续用户明确提出新的相关需求", state);
        Assert.Contains("不将取消虚构为他人来不了、拒绝参与或任何未知原因", state);
    }

    [Theory]
    [InlineData(ConversationOrigin.AutoScene, "嗯")]
    [InlineData(ConversationOrigin.AutoScene, "先说明本人能够完成的准备，暂时不核对编号。")]
    [InlineData(ConversationOrigin.Manual, "嗯")]
    [InlineData(ConversationOrigin.Manual, "先说明本人能够完成的准备，暂时不核对编号。")]
    public async Task EveryGroupDraftOverridesPerSpeakerLengthAndPreservesBoundedCompletion(
        ConversationOrigin origin, string userInput)
    {
        await using var fixture = await Fixture.CreateAsync();
        await using (var db = await fixture.Factory.CreateDbContextAsync())
        {
            var conversation = await db.Conversations.FindAsync(fixture.Scene.Id);
            conversation!.Origin = origin;
            await db.SaveChangesAsync();
        }
        var model = new QualityRetryChat(["accept"], [ConciseGroupProgress]);

        await fixture.CreateGroup(new EntryDirector(fixture.Guest, false), model)
            .SendAsync(fixture.Scene.Id, userInput);

        Assert.NotEmpty(model.GenerationRequests);
        Assert.All(model.GenerationRequests, request =>
        {
            var instruction = string.Join("\n", request.Where(message => message.Role == AuthorRole.System)
                .Select(message => message.Content));
            Assert.Contains("本轮群聊篇幅覆盖前文默认字数与段落目标", instruction);
            Assert.Contains(ShortReplyProgressionPolicy.GroupLengthInstruction, instruction);
            Assert.DoesNotContain("至少80", instruction);
            Assert.Contains("可以准确承接已保存消息里已经完成的有限答复", instruction);
            Assert.Contains("若角色设定明确限定本人全部任务是回答某个已知信息", instruction);
            Assert.Contains("且本轮触发条件已满足", instruction);
            Assert.Contains("不能由正确编号补出实物核验", instruction);
            Assert.Contains("“朝门口走去”不等于“已经走出”", instruction);
            Assert.DoesNotContain("不能替他总结成完成", instruction);
            var groupRules = instruction[instruction.IndexOf("[群聊规则]", StringComparison.Ordinal)..];
            Assert.Contains("最终可见正文逐段只用（当前角色动作）或“当前角色对白”", groupRules);
            Assert.Contains("对白必须由双引号完整包裹", groupRules);
        });
    }
}
