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

    [Theory]
    [InlineData("接下来去检查设备。", true)]
    [InlineData("第二天，我们出发去训练。", true)]
    [InlineData("晚上一起用餐吧。", true)]
    [InlineData("该找医生过来会诊了。", true)]
    [InlineData("还记得我们昨天去的会议室吗？", false)]
    [InlineData("下次去会议室开会再说。", false)]
    [InlineData("会议室在二楼。", false)]
    [InlineData("难道现在就要去会议室开会吗？", false)]
    public void AutonomousSceneSignalsAreLowCostAndNegativeSafe(string userText, bool expected)
    {
        var transcript = "[用户] 今天的整理工作先到这里。";
        Assert.Equal(expected, SceneDirectorService.NeedsPrivateDirectorModel(
            transcript,
            userText,
            mentionedCandidateCount: 0,
            hasLocationTransition: false));
    }

    [Fact]
    public void KnowledgeEvidenceGateKeepsUnverifiedNamesOut()
    {
        var evidence = new[]
        {
            new KnowledgeHit { DocumentTitle = "凯尔希角色资料.txt", Content = "凯尔希负责医疗部事务。", DocumentId = 1 }
        };

        var names = SceneDirectorService.ParseAutomaticKnowledgeRoleNames(
            """{"enteringKnowledgeRoleNames":["凯尔希","阿米娅"]}""",
            evidence);

        Assert.Equal(new[] { "凯尔希" }, names);
    }

    [Fact]
    public void DecisionSourceFieldIsObservableAndPreservedByNormalization()
    {
        var normalized = SceneDirectorService.NormalizePrivateModelOpen(
            new SceneDecision(SceneAction.Open, new[] { 2 }, Array.Empty<int>(), new[] { 2 }, "办公室", "x", DecisionSource: "corrected-model"),
            "办公室",
            new HashSet<int> { 2 });

        Assert.NotNull(normalized);
        Assert.Equal("corrected-model", normalized!.DecisionSource);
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
