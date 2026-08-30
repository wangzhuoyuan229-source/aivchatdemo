using ChatApp.AI.SemanticKernel;
using ChatApp.Core.Models;

namespace ChatApp.Tests;

public class SceneDirectorFastPathTests
{
    [Fact]
    public void OrdinaryPrivateMessageDoesNotNeedDirectorModel()
    {
        Assert.False(SceneDirectorService.NeedsPrivateDirectorModel(
            transcript: "[用户] 今天天气不错\n[凯尔希] 是的，适合整理资料。",
            userText: "我们继续整理资料。",
            mentionedCandidateCount: 0,
            hasLocationTransition: false));
    }

    [Fact]
    public void LocationTransitionAlwaysNeedsDirectorModel()
    {
        Assert.True(SceneDirectorService.NeedsPrivateDirectorModel(
            transcript: "[用户] 先休息一下。",
            userText: "去休息室。",
            mentionedCandidateCount: 0,
            hasLocationTransition: true));
    }

    [Fact]
    public void MentionedRoleWithEntryCueNeedsDirectorModel()
    {
        Assert.True(SceneDirectorService.NeedsPrivateDirectorModel(
            transcript: "[用户] 现在只有我们两个。",
            userText: "阿米娅走进来。",
            mentionedCandidateCount: 1,
            hasLocationTransition: false));
    }

    [Fact]
    public void BroaderSoftEntryCuesAreAcceptedForConfirmation()
    {
        Assert.True(SceneDirectorService.HasEntryInteractionCue("我想找阿米娅谈一下。"));
        Assert.True(SceneDirectorService.HasEntryInteractionCue("晚上跟阿米娅一起吃饭。"));
        Assert.True(SceneDirectorService.HasEntryInteractionCue("让阿米娅过来吧。"));
        Assert.False(SceneDirectorService.HasEntryInteractionCue("阿米娅昨天说过这件事。"));
    }

    [Fact]
    public void BareRoleMentionDoesNotNeedDirectorModel()
    {
        Assert.False(SceneDirectorService.NeedsPrivateDirectorModel(
            transcript: "[用户] 今天只处理文件。",
            userText: "我想起阿米娅昨天说的话。",
            mentionedCandidateCount: 1,
            hasLocationTransition: false));
    }

    [Fact]
    public void KnowledgeBasedMeetingNodeNeedsDirectorModel()
    {
        Assert.True(SceneDirectorService.NeedsPrivateDirectorModel(
            transcript: "[用户] 明早需要碰一下行动安排。",
            userText: "走吧，去开早会。",
            mentionedCandidateCount: 0,
            hasLocationTransition: false));
    }

    [Fact]
    public void ParseDecisionInfersOpenWhenActionIsProseButEnteringRolesExist()
    {
        var raw = """
        {
          "action": "凯尔希抬头看向阿米娅，等待她说明来意",
          "enteringRoleIds": [2],
          "leavingRoleIds": [],
          "targetRoleIds": [2],
          "location": "会议室",
          "reason": "阿米娅走进会议室",
          "summary": ""
        }
        """;

        var decision = SceneDirectorService.ParseDecision(raw, activeScene: false);

        Assert.NotNull(decision);
        Assert.Equal(SceneAction.Open, decision!.Action);
        Assert.Equal(new[] { 2 }, decision.EnteringRoleIds);
        Assert.Equal(new[] { 2 }, decision.TargetRoleIds);
    }
}
