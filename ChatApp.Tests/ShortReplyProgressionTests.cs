using ChatApp.AI.SemanticKernel;
using ChatApp.Core.Models;
using Microsoft.SemanticKernel.ChatCompletion;

namespace ChatApp.Tests;

public class ShortReplyProgressionTests
{
    [Theory]
    [InlineData("嗯")]
    [InlineData("好")]
    [InlineData(" 嗯嗯…… ")]
    [InlineData("好的！")]
    [InlineData("（继续）")]
    [InlineData("继续吧。")]
    [InlineData("OK")]
    public void BriefContinuationAddsConcreteInstructionAfterTranscript(string input)
    {
        var history = new ChatHistory("角色与知识边界");
        history.AddAssistantMessage("（凯尔希把待核对的记录放在桌面上。）");
        history.AddUserMessage(input);

        ShortReplyProgressionPolicy.AppendToHistory(history, input);

        Assert.Equal(4, history.Count);
        Assert.Equal(AuthorRole.System, history[^1].Role);
        Assert.Contains("给出具体的准备或行动进展", history[^1].Content);
        Assert.Contains("准备、开始、完成是不同阶段", history[^1].Content);
        Assert.Contains("当前发言角色自己的行动", history[^1].Content);
        Assert.Contains("不代其他角色接话", history[^1].Content);
        Assert.Contains("不等于用户同意某个选项", history[^1].Content);
        Assert.Contains("知识边界和本轮运行时确认仍然有效", history[^1].Content);
        Assert.Contains("至少80个实质字", history[^1].Content);
        Assert.Contains("不预设新的纸面栏目", history[^1].Content);
        Assert.Equal(input, history[^2].Content);
    }

    [Theory]
    [InlineData("")]
    [InlineData("不好")]
    [InlineData("好，但先别动")]
    [InlineData("嗯，那个记录是谁写的？")]
    [InlineData("嗯？")]
    [InlineData("好坏不明")]
    [InlineData("为什么")]
    [InlineData("（停下）")]
    public void OtherIntentDoesNotReceiveContinuationInstruction(string input)
    {
        var history = new ChatHistory("角色与知识边界");
        history.AddUserMessage(input);

        ShortReplyProgressionPolicy.AppendToHistory(history, input);

        Assert.Equal(2, history.Count);
        Assert.Equal(input, history[^1].Content);
    }

    [Fact]
    public void OnlyLatestUserTurnControlsContinuationDespiteLaterSpeakerMessages()
    {
        var history = new ChatHistory("角色与知识边界");
        List<Message> window =
        [
            new() { Author = MessageAuthor.User, Content = "嗯" },
            new() { Author = MessageAuthor.Assistant, Content = "先暂停检查。" },
            new() { Author = MessageAuthor.User, Content = "等一下" },
            new() { Author = MessageAuthor.Assistant, Content = "好" }
        ];

        ShortReplyProgressionPolicy.AppendToHistory(history, window);
        Assert.Single(history);

        window.Add(new Message { Author = MessageAuthor.User, Content = "继续" });
        window.Add(new Message { Author = MessageAuthor.Assistant, Content = "（阿米娅翻开记录。）" });
        ShortReplyProgressionPolicy.AppendToHistory(history, window);
        Assert.Equal(2, history.Count);
        Assert.Contains("不重做同一件事", history[^1].Content);
    }

    [Theory]
    [InlineData("为什么")]
    [InlineData("不行")]
    [InlineData("等一下")]
    [InlineData("我选谁")]
    [InlineData("嗯？")]
    public void ShortQuestionsAndRefusalsDoNotReduceThinking(string input)
    {
        Assert.False(ChatOrchestrator.ShouldAutoReduceThinking(
            [new Message { Author = MessageAuthor.User, Content = input }],
            KnowledgeRetrievalStatus.NoRelevantMatch));
    }

    [Fact]
    public void StartupPromptKeepsVagueAcknowledgementSeparateFromUserAuthorization()
    {
        var prompt = RolePlayPromptTemplate.Build(new Role { Name = "测试角色" });

        Assert.Contains("不等于用户选择了某个选项", prompt);
        Assert.Contains("当前角色自己的行动", prompt);
        Assert.DoesNotContain("总是大胆推进剧情", prompt);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(Role.CurrentPromptTemplateVersion)]
    public void EveryPromptKeepsProactiveActionsOwnedByItsCurrentSpeaker(int templateVersion)
    {
        var prompt = ChatOrchestrator.BuildSystemPrompt(
            new Role { Name = "凯尔希", PromptTemplateVersion = templateVersion },
            Array.Empty<VectorSearchHit>(), KnowledgeRetrievalResult.Disabled());

        Assert.Contains("每条回复只输出当前角色自己的动作和对白", prompt);
        Assert.Contains("不代其他角色发言或完成独立动作", prompt);
        Assert.DoesNotContain("允许已在场的其他角色依次作出简短反应", prompt);
    }
}
