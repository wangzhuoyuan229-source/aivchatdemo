using System.Reflection;
using System.Text.Json;
using ChatApp.AI.SemanticKernel;
using ChatApp.Core.Settings;
using Microsoft.Extensions.Logging;
using Microsoft.SemanticKernel;
using Microsoft.SemanticKernel.ChatCompletion;
using Microsoft.SemanticKernel.Connectors.OpenAI;

namespace ChatApp.Tests;

[Collection("Suggested reply model runtime")]
public class SuggestedReplySemanticCandidateTests
{
    [Fact]
    public async Task CurrentVerificationAndTimingChoiceDoNotDependOnUtilityEmptyClassification()
    {
        var result = await EvaluateAsync(RoundSixCurrentVerificationTimingReply, "{\"options\":[]}");
        Assert.Equal(new[] { "现在查", "等月末盘点一起核" }, result.Options);
        Assert.Equal(0, result.Calls);
    }

    [Theory]
    [InlineData("我需要你确认一下：这张单子的笔迹，和领用人是否一致。")]
    [InlineData("请您现在核实：这份记录的日期，是否与原件一致。")]
    public async Task DirectPlayerVerificationRequestsCanSpanPunctuation(string reply)
    {
        var result = await EvaluateAsync(reply, "{\"options\":[\"说明核实结果\",\"先核对原始记录\"]}");
        Assert.Equal(new[] { "说明核实结果", "先核对原始记录" }, result.Options);
        Assert.Equal(1, result.Calls);
        Assert.Contains(result.Logs, log => log.Contains("source=model,"));
    }

    [Theory]
    [InlineData(RoundSixDeferredRemarkReply)]
    [InlineData("你整理完记录后放回柜里，稍后我来确认。")]
    [InlineData("您填完表格放好，返回我再核对。")]
    [InlineData("我需要阿米娅确认一下：签字是否一致。")]
    [InlineData("我需要你确认的记录已经归档。")]
    [InlineData("等你看完资料之后，我需要你确认一下签字。")]
    [InlineData("阿米娅要现在查，还是等月末盘点一起核。")]
    public async Task DeferredWorkAndNonPlayerVerificationAreNotImmediateObligations(string reply)
    {
        var result = await EvaluateAsync(reply, "{\"options\":[]}");
        Assert.Empty(result.Options);
        Assert.Equal(0, result.Calls);
    }

    [Theory]
    [InlineData(RoundSixFutureMeetingReply)]
    [InlineData("我们进去后，先确认地图，你若有路线意见，到时直接提。")]
    [InlineData("进入下一阶段后，先核对资料，你有补充意见，届时再说明。")]
    [InlineData("到会议室以后，我们再确认清单，你的调整意见到时提出。")]
    public async Task LaterStageTasksDoNotRequestDirectionsBeforeThatStage(string reply)
    {
        var result = await EvaluateAsync(reply,
            "{\"options\":[\"确认物资节点标注\",\"核对接应线更新\",\"按原方案定序\"]}",
            lastUserMessage: "继续处理眼前的事务，按已确定的安排推进。");
        Assert.Empty(result.Options);
        Assert.Equal(0, result.Calls);
        Assert.Contains(result.Logs, log => log.Contains("source=not-required,"));
    }

    [Fact]
    public async Task ChoosingNowAboutALaterStageStillKeepsTheActualAlternatives()
    {
        var result = await EvaluateAsync(
            "请你现在决定并告诉我：我们进去后，到时是核对名单还是调出凭证。",
            "{\"options\":[]}");
        Assert.Equal(new[] { "核对名单", "调出凭证" }, result.Options);
        Assert.Equal(0, result.Calls);
    }

    [Fact]
    public async Task ExplicitUserDirectionRequestCanStillConsiderTheLaterStage()
    {
        var result = await EvaluateAsync(RoundSixFutureMeetingReply,
            "{\"options\":[\"核对物资节点\",\"检查接应线\"]}",
            lastUserMessage: "请给我先核对物资节点或先检查接应线两种方向，现在由我来选。");
        Assert.Equal(new[] { "核对物资节点", "检查接应线" }, result.Options);
        Assert.Equal(1, result.Calls);
    }

    [Theory]
    [InlineData(false, null)]
    [InlineData(true, "json_object")]
    public async Task JsonModeOnlyAppliesToTheKnownSiliconFlowDefaultModel(bool useJsonProvider, string? expected)
    {
        var result = await EvaluateAsync(UnresolvedInformationRequestReply,
            "{\"options\":[\"报告日期金额\",\"核实附件内容\"]}", useJsonProvider: useJsonProvider);
        Assert.Equal(expected, result.ResponseFormat);
        Assert.Null(KernelFactory.CreateUtilityExecutionSettings(new AiSettings
        {
            ApiBaseUrl = "https://api.siliconflow.cn/v1", ChatModel = AiSettings.DefaultChatModel
        }, 0.1).ResponseFormat);
    }

    [Fact]
    public async Task OtherModelsAtSiliconFlowKeepTheirExistingUtilityFormat()
    {
        var result = await EvaluateAsync(UnresolvedInformationRequestReply,
            "{\"options\":[\"报告日期金额\",\"核实附件内容\"]}",
            useJsonProvider: true, modelOverride: "another-provider-model");
        Assert.Null(result.ResponseFormat);
    }

    [Fact]
    public async Task UtilityPromptRequiresConcreteDirectionsWithoutPlaceholderExamples()
    {
        var result = await EvaluateAsync(UnresolvedInformationRequestReply, "{\"options\":[]}");
        Assert.Empty(result.Options);
        Assert.Equal(1, result.Calls);
        Assert.Contains("唯一字段options为字符串数组", result.SystemInput);
        Assert.Contains("不得输出编号或占位词", result.SystemInput);
        Assert.Contains("不需要回应时options为空数组", result.SystemInput);
        Assert.DoesNotContain("{\"options\":", result.SystemInput);
    }

    [Fact]
    public async Task ActualAuxiliaryThirdDirectionDoesNotAddAnUnrelatedTomorrowTopic()
    {
        var result = await EvaluateAsync(RoundSixReturnOrOtherPlanReply,
            "{\"options\":[\"确认回办公室看纪要\",\"说明另有事务安排\",\"询问明日事项优先级\"]}",
            retryOutput: "{\"options\":[\"确认回办公室看纪要\",\"说明另有事务安排\"]}");
        Assert.Equal(new[] { "确认回办公室看纪要", "说明另有事务安排" }, result.Options);
        Assert.Equal(2, result.Calls);
        Assert.Contains(RoundSixReturnOrOtherPlanReply, result.Input);
        Assert.Contains("需要回应时必须恰好输出2项", result.SystemInput);
    }

    [Fact]
    public async Task ConditionalPlayerChoicesDoNotInheritTheRolesWaitingAction()
    {
        var result = await EvaluateAsync(RoundSixStopOrContinueReply, "{\"options\":[]}",
            retryOutput: "{\"options\":[\"停手并请凯尔希关门\",\"继续整理并继续等待\"]}");
        Assert.Equal(new[] { "停手", "继续整理" }, result.Options);
        Assert.Equal(0, result.Calls);
    }

    [Fact]
    public async Task WaitingThatBelongsToThePlayerRemainsAnActualChoice()
    {
        var result = await EvaluateAsync(
            "你如果想等我回来，我就去取文件；还想先看材料，我也可以留下。你定。",
            "{\"options\":[]}");
        Assert.Equal(new[] { "等你回来", "看材料" }, result.Options);
        Assert.Equal(0, result.Calls);
    }

    [Theory]
    [InlineData("你如果准备停手，我就把门带上；还想继续整理什么，我也能等。", 0)]
    [InlineData("我如果准备停手，就把门带上；还想继续整理，就再等一会。", 0)]
    [InlineData("我如果准备停手，就把门带上；还想继续整理，就再等一会。你定。", 1)]
    public async Task ConditionalDescriptionsAndTheRolesOwnConditionsDoNotForcePlayerChoices(string reply, int calls)
    {
        var result = await EvaluateAsync(reply, "{\"options\":[]}");
        Assert.Empty(result.Options);
        Assert.Equal(calls, result.Calls);
    }

    [Fact]
    public async Task AuxiliaryResultsUseTwoDirectionsWhileThePublicProtocolStillAcceptsThree()
    {
        const string raw = "{\"options\":[\"说明判断\",\"核实依据\",\"询问其他话题\"]}";
        var result = await EvaluateAsync("你先说说，对报告整体判断如何。", raw,
            retryOutput: "{\"options\":[\"说明判断\",\"核实依据\"]}");
        Assert.Equal(new[] { "说明判断", "核实依据" }, result.Options);
        Assert.Equal(2, result.Calls);
        Assert.Equal(new[] { "说明判断", "核实依据", "询问其他话题" },
            SuggestedReplyPostProcessor.ParseGeneratedOptions(raw));
    }

    [Fact]
    public async Task ASecondAuxiliaryCountFailureStopsAfterTheOneCorrection()
    {
        var result = await EvaluateAsync(UnresolvedInformationRequestReply, "invalid",
            retryOutput: "{\"options\":[\"说明核实结果\",\"先检查原件\",\"再问其他话题\"]}");
        Assert.Empty(result.Options);
        Assert.Equal(2, result.Calls);
        Assert.Contains(result.Logs, log => log.Contains("source=model-repair-unavailable,"));
    }

    [Fact]
    public async Task AuxiliaryCountCorrectionKeepsTheOtherPathInsteadOfBlindlyTakingTwoItems()
    {
        var result = await EvaluateAsync(RoundSixReturnOrOtherPlanReply,
            "{\"options\":[\"确认回去核对纪要\",\"说明暂无其他安排\",\"若另有计划则直说\"]}",
            retryOutput: "{\"options\":[\"确认回去核对纪要\",\"说明其他打算\"]}");
        Assert.Equal(new[] { "确认回去核对纪要", "说明其他打算" }, result.Options);
        Assert.Equal(2, result.Calls);
        Assert.Contains("有两条已知路径时必须各覆盖一条", result.SystemInput);
    }

    [Theory]
    [InlineData(UnresolvedInformationRequestReply, "model-repair-unavailable")]
    [InlineData("你先说说，对报告整体判断如何。", "semantic-unavailable")]
    public async Task ThreeItemsTwiceCannotCreateAThirdUtilityCall(string reply, string source)
    {
        var result = await EvaluateAsync(reply,
            "{\"options\":[\"说明判断\",\"核实依据\",\"再讨论问题\"]}");
        Assert.Empty(result.Options);
        Assert.Equal(2, result.Calls);
        Assert.Contains(result.Logs, log => log.Contains("source=" + source + ","));
    }

    [Fact]
    public async Task ThreeActualNumberedChoicesRemainAvailable()
    {
        var result = await EvaluateAsync("你可以选择：\n1. 核对名单\n2. 查阅凭证\n3. 检查台账",
            "{\"options\":[]}", allowModelFallback: false);
        Assert.Equal(new[] { "核对名单", "查阅凭证", "检查台账" }, result.Options);
        Assert.Equal(0, result.Calls);
    }

    [Fact]
    public async Task ThreeOriginalMarkerChoicesRemainAvailable()
    {
        var result = await EvaluateAsync("这件事你定。", "{\"options\":[]}",
            ["核对名单", "查阅凭证", "检查台账"], allowModelFallback: false);
        Assert.Equal(new[] { "核对名单", "查阅凭证", "检查台账" }, result.Options);
        Assert.Equal(0, result.Calls);
    }

    [Theory]
    [InlineData("需要玩家念出附件的发货单号。")]
    [InlineData("{\"需要回应\":true,\"行动方向\":\"核对附件\"}")]
    [InlineData("[\"念出发货单号\"]")]
    public async Task ReceivedButInvalidProtocolsUseTheSameSingleCorrectionBudget(string raw)
    {
        var result = await EvaluateAsync(UnresolvedInformationRequestReply, raw,
            retryOutput: "{\"options\":[\"念出发货单号\",\"说明无法获取\"]}");
        Assert.Equal(new[] { "念出发货单号", "说明无法获取" }, result.Options);
        Assert.Equal(2, result.Calls);
    }

    [Theory]
    [InlineData(UnresolvedInformationRequestReply, "fallback")]
    [InlineData("你先说说，对报告整体判断如何。", "semantic-unavailable")]
    public async Task NetworkFailureDoesNotConsumeAProtocolCorrection(string reply, string source)
    {
        var result = await EvaluateAsync(reply, "", networkFailure: true);
        Assert.Equal(1, result.Calls);
        Assert.Contains(result.Logs, log => log.Contains("source=" + source + ","));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task RoundSixOpenQuestionUsesItsActualTopicWithoutInventingATactic(bool allowModelFallback)
    {
        var result = await EvaluateAsync(RoundSixStaleMarkerReply,
            "{\"options\":[\"同意绕行并安排抵近侦察\",\"先让远程支援组观察再决定\"]}",
            ["先讨论载具延后的影响", "让医疗组提前出发"], allowModelFallback);
        Assert.Equal(new[] { "说明侦察方式看法", "先核实侦察方式依据" }, result.Options);
        Assert.Equal(0, result.Calls);
        Assert.Contains(result.Logs, log => log.Contains("source=deterministic,"));
    }

    [Theory]
    [InlineData("你对预算报告有什么看法？", "预算报告")]
    [InlineData("博士，这份部署方案，您有什么意见？", "部署方案")]
    [InlineData("你如何看待路线安排？", "路线安排")]
    [InlineData("请说说你对预算报告的看法。", "预算报告")]
    public async Task OpenOpinionsReuseOnlyTheExplicitShortTopic(string reply, string topic)
    {
        var result = await EvaluateAsync(reply, "{\"options\":[\"派人执行\",\"启用新设备\"]}");
        Assert.Equal(new[] { "说明" + topic + "看法", "先核实" + topic + "依据" }, result.Options);
        Assert.Equal(0, result.Calls);
    }

    [Theory]
    [InlineData("昨天我问过你对预算报告有什么看法。")]
    [InlineData("我不想听你对预算报告的看法。")]
    [InlineData("阿米娅，请说说你对预算报告的看法。")]
    public async Task OpenOpinionTemplatesDoNotExtractARequestFromInactiveOrOtherSpeakerClauses(string reply)
    {
        var result = await EvaluateAsync(reply, "{\"options\":[\"不应显示\",\"不应调用\"]}",
            allowModelFallback: false);
        Assert.Empty(result.Options);
        Assert.Equal(0, result.Calls);
    }

    [Theory]
    [InlineData("昨天我问过，但现在请说说你对预算报告的看法。")]
    [InlineData("阿米娅先整理资料。博士，你对预算报告有什么看法？")]
    public async Task AnExplicitCurrentPlayerRequestResetsTheEarlierContext(string reply)
    {
        var result = await EvaluateAsync(reply, "{\"options\":[]}");
        Assert.Equal(new[] { "说明预算报告看法", "先核实预算报告依据" }, result.Options);
        Assert.Equal(0, result.Calls);
    }

    [Theory]
    [InlineData(RoundSixReportInformationReply, "日期和金额")]
    [InlineData(RoundSixReadInformationReply, "发货单号")]
    public async Task InformationImperativesKeepOnlyTheRequestedObject(string reply, string topic)
    {
        var result = await EvaluateAsync(reply,
            "{\"options\":[\"提供当前信息\",\"核实附件\",\"暂缓回应先核对其他数据\"]}");
        Assert.Equal(new[] { "说明" + topic, "先核实" + topic }, result.Options);
        Assert.Equal(0, result.Calls);
    }

    [Theory]
    [InlineData("阿米娅，请把附件第二页的发货单号念给我。")]
    [InlineData("昨天我让你把日期和金额报给我。")]
    [InlineData("你不用把日期和金额报给我。")]
    [InlineData("等你看完附件之后，再把日期和金额报给我。")]
    public async Task InactiveAndThirdPartyInformationImperativesStayEmpty(string reply)
    {
        var result = await EvaluateAsync(reply, "{\"options\":[\"不应显示\",\"不应调用\"]}");
        Assert.Empty(result.Options);
        Assert.Equal(0, result.Calls);
    }

    [Fact]
    public async Task ChineseDirectionLabelsPreserveTheCompleteRequestedHeadings()
    {
        var result = await EvaluateAsync(RoundSixLabeledDirectionsReply,
            "{\"options\":[\"方向一\",\"方向二\"]}",
            lastUserMessage: "现在仍在办公室。不要回忆旧安排，请给我两种继续核对预算的方向，由我来选。");
        Assert.Equal(new[] { "核对收入侧的科目归属", "核对支出侧的耗材数量" }, result.Options);
        Assert.Equal(0, result.Calls);
    }

    [Fact]
    public async Task DescriptiveDirectionLabelsWithoutARequestDoNotForceAChoice()
    {
        var result = await EvaluateAsync("方向一，核对收入科目。方向二，核对支出耗材。",
            "{\"options\":[\"不应显示\",\"不应调用\"]}");
        Assert.Empty(result.Options);
        Assert.Equal(0, result.Calls);
    }

    [Fact]
    public async Task ActualAlternativeChoicesRemainAheadOfOpenOpinionTemplates()
    {
        var result = await EvaluateAsync("1. 先查原始凭证\n2. 先查汇总表\n博士，这两种方案，你有什么看法？",
            "{\"options\":[]}");
        Assert.Equal(new[] { "查原始凭证", "查汇总表" }, result.Options);
        Assert.Equal(0, result.Calls);
    }

    [Theory]
    [InlineData("你对这件事有什么看法？")]
    [InlineData("你对预算医疗耗材年度支出详细审阅方法有什么看法？")]
    public async Task MissingOrLongOpinionTopicsKeepTheFiniteSemanticPath(string reply)
    {
        var result = await EvaluateAsync(reply, "{\"options\":[]}");
        Assert.Empty(result.Options);
        Assert.Equal(1, result.Calls);
        Assert.Contains(result.Logs, log => log.Contains("source=model-empty,"));
    }

    [Theory]
    [InlineData("{\"options\":[]}", "marker-model-empty")]
    [InlineData("invalid", "model-repair-unavailable")]
    public async Task UnverifiedOpenQuestionMarkersCannotSurviveAnEmptyOrFailedModelResult(string output, string source)
    {
        var result = await EvaluateAsync("博士，你还有什么想法？", output,
            ["先讨论载具延后的影响", "让医疗组提前出发"]);
        Assert.DoesNotContain("先讨论载具延后的影响", result.Options);
        Assert.DoesNotContain("让医疗组提前出发", result.Options);
        Assert.Equal(output == "invalid" ? 2 : 1, result.Calls);
        Assert.Contains(result.Logs, log => log.Contains("source=" + source + ","));
        if (source == "marker-model-empty") Assert.Empty(result.Options);
    }

    [Theory]
    [InlineData("核实签字记录")]
    [InlineData("查签字记录")]
    [InlineData("对比签核记录")]
    public async Task BudgetContextDoesNotBlockCheckingASignatureRecord(string review)
    {
        var result = await EvaluateAsync(RoundSixBudgetSignatureReply,
            JsonSerializer.Serialize(new { options = new[] { review, "检查申请依据" } }));
        Assert.Equal(new[] { review, "检查申请依据" }, result.Options);
    }

    [Theory]
    [InlineData("把附件中的日期转述给我。", "日期")]
    [InlineData("请将第三页的编号复述给我。", "编号")]
    [InlineData("你方便的话，把文件末页的信息传给我。", "信息")]
    public async Task InformationImperativesAreNotLimitedToTwoReportingVerbs(string reply, string topic)
    {
        var result = await EvaluateAsync(reply, "{\"options\":[\"提供相关信息\",\"先核实附件\"]}");
        Assert.Equal(new[] { "说明" + topic, "先核实" + topic }, result.Options);
        Assert.Equal(0, result.Calls);
        Assert.Single(result.Logs);
    }

    [Theory]
    [InlineData("阿米娅把附件中的日期报给我，然后回去整理资料。")]
    [InlineData("你已经把附件中的日期报给我了。")]
    [InlineData("你的报告给我很大帮助。")]
    [InlineData("等你看完附件之后，再把日期报给我。")]
    public async Task InformationNarrationAndDeferredWorkDoNotBecomeImmediateRequests(string reply)
    {
        var result = await EvaluateAsync(reply, "{\"options\":[\"提供相关信息\",\"先核实附件\"]}");
        Assert.Empty(result.Options);
        Assert.Equal(0, result.Calls);
    }

    [Fact]
    public async Task RoundSixRecipientPersistsAcrossSentencesInTheSameSpeechParagraph()
    {
        var result = await EvaluateAsync(RoundSixOtherRecipientReply,
            "{\"options\":[\"确认接应线状态\",\"查看地图标记\"]}", ["确认接应线状态", "查看地图标记"]);
        Assert.Empty(result.Options);
        Assert.Equal(0, result.Calls);
    }

    [Theory]
    [InlineData("阿米娅，我们来了。地图画好了？博士，你要先核对路线还是先看清单？", "核对路线", "看清单")]
    [InlineData("我想知道之前发生了什么。你要先核对路线还是先看清单？", "核对路线", "看清单")]
    public async Task ExplicitPlayerAddressOrPrivateThoughtDoesNotMaskThePlayersQuestion(string reply, string first, string second)
    {
        var result = await EvaluateAsync(reply, "{\"options\":[]}");
        Assert.Equal(new[] { first, second }, result.Options);
        Assert.Equal(0, result.Calls);
    }

    [Fact]
    public async Task RoundSixJointNarratedConfirmationRetainsAPlayerObligation()
    {
        var result = await EvaluateAsync(RoundSixJointConfirmationReply, "{\"options\":[]}");
        Assert.Equal(new[] { "核实当前安排", "补充调整意见" }, result.Options);
        Assert.Equal(0, result.Calls);
        Assert.Contains(result.Logs, log => log.Contains("source=deterministic,"));
    }

    [Theory]
    [InlineData("（她现在等待你或阿米娅的确认。）")]
    [InlineData("（她等待你与凯尔希的最终确认。）")]
    [InlineData("（她等着你和凯尔希最终的确认。）")]
    public async Task CurrentJointConfirmationHasGroundedLocalDirections(string reply)
    {
        var result = await EvaluateAsync(reply, "{\"options\":[]}");
        Assert.Equal(new[] { "核实当前安排", "补充调整意见" }, result.Options);
        Assert.Equal(0, result.Calls);
    }

    [Theory]
    [InlineData("（她回忆起昨晚等待你或阿米娅的最后确认。）")]
    [InlineData("（她想起曾经等待你和凯尔希确认时的事情。）")]
    [InlineData("（她并未等待你和凯尔希的确认。）")]
    [InlineData("（她等待你和凯尔希回来之后再确认。）")]
    [InlineData("（她等待阿米娅与凯尔希的最终确认。）")]
    [InlineData("她不再等待你与凯尔希的最终确认。")]
    [InlineData("（她等待你和凯尔希最终确认。）刚才的问题不用回答。")]
    public async Task HistoricalDeferredNegatedAndThirdPartyConfirmationDoesNotForceDirections(string reply)
    {
        var result = await EvaluateAsync(reply, "{\"options\":[\"核实当前安排\",\"补充调整意见\"]}");
        Assert.Empty(result.Options);
        Assert.Equal(0, result.Calls);
    }

    [Fact]
    public async Task SingleOptionProtocolFailureHasOneGroundedCorrection()
    {
        var result = await EvaluateAsync(UnresolvedInformationRequestReply,
            "{\"options\":[\"念出发货单号\"]}",
            retryOutput: "{\"options\":[\"念出发货单号\",\"说明不便提供\"]}");
        Assert.Equal(new[] { "念出发货单号", "说明不便提供" }, result.Options);
        Assert.Equal(2, result.Calls);
        Assert.Contains(result.Logs, log => log.Contains("source=model-repaired,"));
        Assert.Contains("违反需要回应时必须恰好输出2项", result.SystemInput);
    }

    [Fact]
    public async Task WeakRequestStillUsesOneCorrectionForASingleOptionProtocolFailure()
    {
        var result = await EvaluateAsync("你先说说，对签核记录整体判断如何。",
            "{\"options\":[\"调出签核记录对比笔迹\"]}",
            retryOutput: "{\"options\":[\"调出签核记录\",\"对比签字笔迹\"]}");
        Assert.Equal(new[] { "调出签核记录", "对比签字笔迹" }, result.Options);
        Assert.Equal(2, result.Calls);
        Assert.Contains(result.Logs, log => log.Contains("source=semantic-model-repaired,"));
    }

    [Fact]
    public async Task CurrentSignatureRecordRequestUsesGroundedInformationDirectionsWithoutAUtilityCall()
    {
        var result = await EvaluateAsync(RoundSixSignatureRecordRequestReply, "", networkFailure: true);
        Assert.Equal(new[] { "核实签核记录", "说明资料获取情况" }, result.Options);
        Assert.Equal(0, result.Calls);
        Assert.Contains(result.Logs, log => log.Contains("source=deterministic,"));
    }

    [Theory]
    [InlineData("请你调取这份签字记录对比一下。", "签字记录")]
    [InlineData("我需要您提供原始凭证给我。", "原始凭证")]
    [InlineData("预算申请还等着你签字。请你出示签核记录给我。", "签核记录")]
    public async Task CurrentDocumentRequestsReferToTheRequestedEvidence(string reply, string topic)
    {
        var result = await EvaluateAsync(reply, "{\"options\":[]}");
        Assert.Equal(new[] { "核实" + topic, "说明资料获取情况" }, result.Options);
        Assert.Equal(0, result.Calls);
        Assert.Contains(result.Logs, log => log.Contains("majorDecisionFiltered=False"));
    }

    [Theory]
    [InlineData("我不需要你调出签核记录对比一下。")]
    [InlineData("我需要阿米娅调出签核记录对比一下。")]
    [InlineData("我需要你调出过的签核记录。")]
    [InlineData("她曾经说过：“我需要你调出签核记录对比一下。”")]
    [InlineData("等材料到齐之后，我需要你调出签核记录对比一下。")]
    [InlineData("阿米娅，你对预算报告有什么看法？")]
    [InlineData("等会议结束之后，说说你对预算报告的看法。")]
    public async Task GroundedRequestTemplatesExcludeInactiveAndOtherPlayerRequests(string reply)
    {
        var result = await EvaluateAsync(reply, "{\"options\":[]}");
        Assert.Empty(result.Options);
        Assert.Equal(0, result.Calls);
    }

    [Theory]
    [InlineData("{\"options\":[\"继续整理事务\"]}", "{\"options\":[]}")]
    [InlineData("{\"options\":[]}", "{\"options\":[\"继续整理事务\"]}")]
    [InlineData("{\"options\":[\"继续整理事务\"]}", "{\"options\":[\"继续整理事务\"]}")]
    public async Task ProtocolAndSemanticCorrectionShareOneTotalSecondCall(string first, string second)
    {
        var result = await EvaluateAsync(RoundSixReturnOrOtherPlanReply, first, retryOutput: second);
        Assert.Empty(result.Options);
        Assert.Equal(2, result.Calls);
    }

    [Theory]
    [InlineData("留下签采购单")]
    [InlineData("先留下处理采购单")]
    [InlineData("查完后签采购单")]
    public async Task CurrentProcurementSigningContextProtectsTheActualCandidateAction(string action)
    {
        var result = await EvaluateAsync(RoundFiveProcurementSignatureReply,
            JsonSerializer.Serialize(new { options = new[] { "去医务室", action } }));
        Assert.Equal(new[] { "再想想", "先确认情况" }, result.Options);
    }

    [Theory]
    [InlineData("这份采购单昨天已经签好了。你要先检查签字记录还是先核对申请依据？")]
    [InlineData("采购单由阿米娅签署。博士，你要先查签字记录还是先看申请依据？")]
    public async Task HistoricalAndThirdPartySignaturesDoNotBlockReviewDirections(string reply)
    {
        var result = await EvaluateAsync(reply, "{\"options\":[]}", allowModelFallback: false);
        Assert.Equal(2, result.Options.Count);
        Assert.DoesNotContain("再想想", result.Options);
        Assert.Contains(result.Options, option => option.Contains("签字记录", StringComparison.Ordinal));
        Assert.Contains(result.Options, option => option.Contains("申请依据", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData(RoundSixReturnOrOtherPlanReply, "回办公室核对纪要", "说明其他打算")]
    public async Task RoundSixConcreteDecisionAlternativesPermitOneCorrectionOfAnEmptyResult(string reply, string first, string second)
    {
        var result = await EvaluateAsync(reply, "{\"options\":[]}",
            retryOutput: JsonSerializer.Serialize(new { options = new[] { first, second } }));
        Assert.Equal(new[] { first, second }, result.Options);
        Assert.Equal(2, result.Calls);
        Assert.Contains(reply, result.Input);
        Assert.Contains(result.Logs, log => log.Contains("source=model-repaired,"));
    }

    [Theory]
    [InlineData("{\"options\":[]}", "model-repair-empty")]
    [InlineData("invalid", "model-repair-unavailable")]
    public async Task DecisionCorrectionIsBoundedAndItsFailureIsVisible(string retryOutput, string source)
    {
        var result = await EvaluateAsync(RoundSixReturnOrOtherPlanReply, "{\"options\":[]}", retryOutput: retryOutput);
        Assert.Empty(result.Options);
        Assert.Equal(2, result.Calls);
        Assert.Contains(result.Logs, log => log.Contains("source=" + source + ","));
    }

    [Fact]
    public async Task EmptyDecisionWithoutConcreteAlternativesIsNotRetried()
    {
        var result = await EvaluateAsync("这件事你定。", "{\"options\":[]}");
        Assert.Empty(result.Options);
        Assert.Equal(1, result.Calls);
        Assert.Contains(result.Logs, log => log.Contains("source=model-empty,"));
    }

    [Fact]
    public async Task GreetingWithConcreteDecisionDoesNotAddAUtilityCall()
    {
        var result = await EvaluateAsync(RoundSixStopOrContinueReply, "{\"options\":[]}",
            ["结束整理关门", "继续整理一会"], allowModelFallback: false);
        Assert.Equal(new[] { "停手", "继续整理" }, result.Options);
        Assert.Equal(0, result.Calls);
    }

    [Theory]
    [InlineData("确认签字")]
    [InlineData("同意签字")]
    public async Task RoundSixCurrentBudgetApprovalSignatureIsProtected(string approval)
    {
        var result = await EvaluateAsync(RoundSixBudgetSignatureReply,
            JsonSerializer.Serialize(new { options = new[] { approval, "暂缓处理" } }));
        Assert.Equal(new[] { "再想想", "先确认情况" }, result.Options);
        Assert.Contains(result.Logs, log => log.Contains("majorDecisionFiltered=True"));
    }

    public static IEnumerable<object[]> LiveRequests()
    {
        yield return new object[]
        {
            """
            （凯尔希将摊在桌上的季度报告翻到汇总页，指尖沿着数字栏自上而下缓慢移动，随即停在某一处，抬眼看向你。）

            “四月至六月的医疗耗材支出总额，比预算口径高出12.4个百分点，感染科的单项超支率接近29%。这不是一个能用物价波动解释的偏差。”

            （她向你的方向推过一张手写的计算表，表脚用蓝色钢笔标了三处异常索引。）

            “仓库领用记录和病案医嘱之间存在若干不一致，集中在两种抗菌药物和一次性穿刺耗材上。你先说说，对这份报告整体判断如何，我们再决定是复核录入，还是直接追溯领用流程。”
            """,
            new[] { "说明整体判断", "先核实数据" }
        };
        yield return new object[]
        {
            """
            （凯尔希没有立刻接话，她将阿米娅推来的文件夹与手边那张手写计算表并排放好，视线在两份来源不同的记录之间来回对照了一次。）

            “模式一致。你那边是‘临时补充’高于整月常态，我这边的‘备存’以退库名义冲销——两个部门、两套流程，都在月末做了同一种数字腾挪。”

            （她用指节轻敲了一下计算表第三处标蓝的位置，语气没有加重，但语速更慢了。）

            “博士，现在摆在面前的两条线索指向同一类管理环节：申请与核销之间的确认权。我的初步判断是先查六月中旬的行动物资审批链，再看它是否与感染科耗材出库存在同一签字节点。”

            （凯尔希将那两份文件合拢，推到桌子中间，留给博士一个清晰的选择空间。）

            “确认追查范围之前，不必惊动相关科室。请你拿个方向。”
            """,
            new[] { "先核实审批链", "先核实领用流程" }
        };
        yield return new object[]
        {
            """
            （凯尔希翻开预算表附带的明细页，翻到其中一角，指尖沿着表格里的一行数字划过。）

            “这一项，预防性维护外包。合同写的是季度巡检，但上季度记录里多出四笔‘紧急响应’服务，单价是巡检的三倍。”

            （她将那排小字单独圈出来，靠回椅背，等着你的反应。）

            “这几笔服务对应的设备都还没到保修期内，先判断你是否认为这属于预支资源，还是供应商在补塞附加费。”
            """,
            new[] { "说明初步判断", "先核实服务依据" }
        };
        yield return new object[]
        {
            """
            （阿米娅将笔搁在地图边缘，目光从凯尔希转到博士身上，抬手示意地图中央标注的几处据点。）

            "博士，凯尔希医生。地图上标注的是本次行动的三条主要推进路线——东侧路线已经按计划越过两处检查点，西线物资补给站也已完成标记。"

            （她在西南方向一个圆点上轻敲两下，那里画着一枚未完成的箭头，旁边还用铅笔写着人数估算。）

            "剩下的主要缺口在西南方向的汇合点。按目前的资源调度，干员部署需要再确认一次梯队名单，另外有一批应急作战物资的库存数偏低，我想听一下博士的意见再提交清单。"

            （阿米娅的目光转向你，安静地在桌边等你的回应。窗外传来走廊里偶有的脚步声，显得会议室内格外安静。）
            """,
            new[] { "补充资源意见", "先核实库存" }
        };
        yield return new object[]
        {
            """
            （凯尔希低头翻过最后一页预算明细，指尖压住纸角停顿片刻，窗外阳光正好移到桌边第三格抽屉的位置。笔尖划过纸面的沙沙声短暂停下。）
            “三号医疗室的耗材结余和上季度报告对上了，没问题。需要你确认的是影像科的那笔外送检测费——预算表里列的比实际结算多出一截。”
            （她把那张报表抽出来，转过纸面递到你面前，指着数字下方一行手写备注。）
            “多出的差额还在待核状态，要么是他们漏报冲销，要么就是重复列支。你在这行边上签个意见，我下午汇总的时候好一并处理。”
            """,
            new[] { "说明核对意见", "先核实差额" }
        };
        yield return new object[]
        {
            """
            （凯尔希将报表与便签重新摊平，笔尖在纸沿轻点一下，没有抬头。）

            “两条方向：其一，按待办清单逐项追凭证。先核对驻场维护那三天的派工单，再比对冷链箱的出入库记录、外包劳务的样本量与合同附件，每一项落到单据后单独销项。”

            （她顿了顿，笔尖移到报表左侧的汇总栏上，语气压低一点。）

            “其二，先做整体框架复核。这版预算与上月相比，除这三处外其余科目结构是否一致、计提口径与方法有没有变动。找出框架层面的潜在偏差后，再回头套三处差额，判断它们属于记账问题还是编报口径问题。”

            “第一种直接补漏，第二种能看出全貌。选一条，我就把对应的核查表列出来。”
            """,
            new[] { "按清单追凭证", "先复核整体框架" }
        };
        yield return new object[]
        {
            """
            （凯尔希将手中摊开的预算报告翻过一页，指尖在几处数字上轻轻点过）
            “这份报告整体结构清晰，但第四季度研发支出比上季度增长约15%，而对应的产出数据没有同步增长。我需要你说明这部分投入的流向。”

            （她抬眼看向你，语气平静，把报告推到你面前）
            “其中一笔设备采购金额与年初的固定资产清单不一致。你先核对一下是否有漏记项，我们再继续谈其他两个项目的预算节余情况。”
            """,
            new[] { "说明投入流向", "核实设备漏记" }
        };
    }

    [Theory]
    [MemberData(nameof(LiveRequests))]
    public async Task LiveRequestCandidatesReachSemanticClassification(string reply, string[] directions)
    {
        var result = await EvaluateAsync(reply, JsonSerializer.Serialize(new { options = directions }));

        Assert.Equal(directions, result.Options);
        Assert.Equal(1, result.Calls);
        Assert.Contains(result.Logs, entry => entry.Contains("source=semantic-model,", StringComparison.Ordinal) ||
            entry.Contains("source=model,", StringComparison.Ordinal));
        Assert.Contains(reply, result.Input);
    }

    [Theory]
    [InlineData("{\"options\":[]}", "semantic-model-empty", 1)]
    [InlineData("{not-json}", "semantic-unavailable", 2)]
    [InlineData("{\"options\":[\"只有一项\"]}", "semantic-unavailable", 2)]
    public async Task CandidateEmptyOrFailedClassificationNeverForcesFallback(string output, string source, int expectedCalls)
    {
        var result = await EvaluateAsync("你先说说，对报告整体判断如何。", output);

        Assert.Empty(result.Options);
        Assert.Equal(expectedCalls, result.Calls);
        Assert.Contains(result.Logs, entry => entry.Contains("source=" + source, StringComparison.Ordinal));
    }

    [Fact]
    public async Task SemanticClassifierCanRejectAnOpinionStatementOrErroneousMarkers()
    {
        var statement = await EvaluateAsync("你对账目的判断很重要，先把文件放好。", "{\"options\":[]}");
        var badMarkers = await EvaluateAsync("文件整理完毕。", "{\"options\":[]}", ["继续核查", "先休息"]);

        Assert.Empty(statement.Options);
        Assert.Equal(1, statement.Calls);
        Assert.Empty(badMarkers.Options);
        Assert.Equal(0, badMarkers.Calls);
    }

    [Fact]
    public async Task FullStatementDoesNotGainAnObligationFromErroneousMarkers()
    {
        var result = await EvaluateAsync(RoundSixOrdinaryStatementReply,
            "{\"options\":[\"先翻目录\",\"核对审批记录\"]}", ["先翻目录", "核对审批记录"],
            lastUserMessage: "会议没有结束，大家还不能散会。请继续核对同一份预算。");
        Assert.Empty(result.Options);
        Assert.Equal(0, result.Calls);
        Assert.Contains(result.Logs, log => log.Contains("source=not-required,"));
    }

    [Theory]
    [InlineData("文件已经整理完毕。")]
    [InlineData("我的判断是先查执行记录，明天再确认来源。")]
    [InlineData("你的判断很准确，文件已经归档。")]
    [InlineData("你已经确认了记录，现在继续归档。")]
    [InlineData("你先说说，对报告整体判断如何。刚才的问题不用回答。")]
    public async Task PlainStatementsAndWithdrawnRequestsDoNotCallTheClassifier(string reply)
    {
        var result = await EvaluateAsync(reply, "{\"options\":[\"不应调用\",\"不应出现\"]}");

        Assert.Empty(result.Options);
        Assert.Equal(0, result.Calls);
    }

    [Fact]
    public async Task FirstGreetingStillAvoidsASecondModelCallForWeakRequests()
    {
        var result = await EvaluateAsync("请你拿个方向。", "{\"options\":[\"说明判断\",\"先核实依据\"]}", allowModelFallback: false);

        Assert.Empty(result.Options);
        Assert.Equal(0, result.Calls);
    }

    [Fact]
    public async Task SemanticDirectionsStillPassFinancialCommitmentProtection()
    {
        var result = await EvaluateAsync("请你拿个方向。", "{\"options\":[\"确认划款\",\"先核对清单\"]}");

        Assert.Equal(new[] { "再想想", "先确认情况" }, result.Options);
        Assert.Equal(1, result.Calls);
    }

    [Fact]
    public async Task RoundFourOptionalPauseKeepsTheTwoRequestedPathsAvailable()
    {
        var directions = new[] { "按费用类别逐项复查", "反查异常条目凭证" };
        var result = await EvaluateAsync(RoundFourOptionalPauseReply,
            JsonSerializer.Serialize(new { options = directions }),
            lastUserMessage: "现在仍在办公室。不要回忆旧安排，请给我两种继续核对预算的方向，由我来选。");

        Assert.Equal(directions, result.Options);
        Assert.Equal(1, result.Calls);
        Assert.Contains(RoundFourOptionalPauseReply, result.Input);
    }

    [Theory]
    [InlineData(RoundFourOrderReply)]
    [InlineData(RoundFourImplicitPathsReply)]
    public async Task RoundFourUnnumberedAndConditionalPathsReachSemanticClassification(string reply)
    {
        var directions = new[] { "先查原始凭证", "先对汇总表" };
        var result = await EvaluateAsync(reply, JsonSerializer.Serialize(new { options = directions }),
            lastUserMessage: "按照已确认的时间、地点和在场角色继续核对；请给我先检查原始凭证或先比对汇总表两种方向。");

        Assert.Equal(directions, result.Options);
        Assert.Equal(1, result.Calls);
        Assert.Contains(result.Logs, entry => entry.Contains("source=semantic-model,", StringComparison.Ordinal));
        Assert.Contains(reply, result.Input);
    }

    [Theory]
    [InlineData("你来定顺序，材料都放在这里。")]
    [InlineData("你定先后，我来配合。")]
    public async Task OrderingRequestsReachClassificationWithoutExplicitChoiceHistory(string reply)
    {
        var directions = new[] { "先查原始凭证", "先对汇总表" };
        var result = await EvaluateAsync(reply, JsonSerializer.Serialize(new { options = directions }));

        Assert.Equal(directions, result.Options);
        Assert.Equal(1, result.Calls);
    }

    [Theory]
    [InlineData("文件已经归档，今天没有剩余核查事项。", "{\"options\":[]}", 1)]
    [InlineData("刚才的问题不用回答。", "{\"options\":[]}", 0)]
    [InlineData("第一种选择：查凭证。\n第二种选择：对汇总表。\n刚才的问题不用回答。", "{\"options\":[]}", 0)]
    [InlineData("没有可用资料，无法判断两条核查路径。", "{not-json}", 2)]
    public async Task ExplicitDirectionHistoryDoesNotForceOptionsAfterRejectionOrWithdrawal(
        string reply, string output, int calls)
    {
        var result = await EvaluateAsync(reply, output,
            lastUserMessage: "请给我先查凭证或先看汇总表两种方向。");

        Assert.Empty(result.Options);
        Assert.Equal(calls, result.Calls);
    }

    [Fact]
    public async Task RoundFourFinancialSignatureKeepsItsApprovalContextOutsideTheLastScope()
    {
        var result = await EvaluateAsync(RoundFourFinancialApprovalReply,
            "{\"options\":[\"认可修正并签字\",\"先核对原始单据\"]}");

        Assert.Equal(new[] { "再想想", "先确认情况" }, result.Options);
        Assert.Contains(result.Logs, entry => entry.Contains("majorDecisionFiltered=True", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("这份报销需要你签字后交财务。请你拿个方向。", "{\"options\":[\"先核对原始单据\",\"查看签字流程\"]}", "先核对原始单据", "查看签字流程")]
    [InlineData("上周的报销单已经签字归档。现在是体检名单，请你拿个方向。", "{\"options\":[\"签字确认体检名单\",\"先核实名单\"]}", "签字确认体检名单", "先核实名单")]
    [InlineData("体检名单需要你签字存档。请你拿个方向。", "{\"options\":[\"签字确认体检名单\",\"先核实名单\"]}", "签字确认体检名单", "先核实名单")]
    public async Task NoncommittingReviewAndNonfinancialSignaturesKeepTheirDirections(
        string reply, string output, string first, string second)
    {
        var result = await EvaluateAsync(reply, output);

        Assert.Equal(new[] { first, second }, result.Options);
    }

    [Theory]
    [InlineData(RoundFourDelegateReply, "让你先把对照折算出表", "催调度处调装卸记录")]
    [InlineData(RoundFourListeningReply, "听你继续把这部分讲完", "确认一下运输方案的调整")]
    public async Task RoundFourExtractedDirectionsKeepTheRoleAsTheActor(
        string reply, string first, string second)
    {
        var result = await EvaluateAsync(reply, "{\"options\":[]}", allowModelFallback: false);

        Assert.Equal(new[] { first, second }, result.Options);
        Assert.Equal(0, result.Calls);
    }

    [Fact]
    public async Task MarkerWithTheSameSpeakerReversalDoesNotOverrideCorrectedExtraction()
    {
        var result = await EvaluateAsync("你想让我整理报告还是先核对数据？", "{\"options\":[]}",
            ["让我整理报告", "先核对数据"]);

        Assert.Equal(new[] { "让你整理报告", "核对数据" }, result.Options);
        Assert.Equal(0, result.Calls);
    }

    [Fact]
    public async Task ModelDirectionsPreserveThePlayersOwnFirstPersonIntent()
    {
        var result = await EvaluateAsync("请你拿个方向。",
            "{\"options\":[\"我先核对资料\",\"请你说明重点\"]}");

        Assert.Equal(new[] { "我先核对资料", "请你说明重点" }, result.Options);
    }

    [Theory]
    [InlineData(RoundFourDeferredReply)]
    [InlineData("等材料到齐之后，再请你给我判断。")]
    [InlineData("如果名单下午更新完毕，需要你签字存档。")]
    public async Task FutureConditionalRequestsDoNotCreateCurrentDirections(string reply)
    {
        var result = await EvaluateAsync(reply,
            "{\"options\":[\"确认待签存档\",\"询问巡逻表细节\"]}");

        Assert.Empty(result.Options);
        Assert.Equal(0, result.Calls);
        Assert.Contains(result.Logs, entry => entry.Contains("source=not-required,", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("请你现在决定，明天下午是先核对名单还是先调出凭证？")]
    [InlineData("如果名单下午更新完毕，需要你签字存档。你现在想先核对名单还是先调出凭证？")]
    public async Task ChoosingNowAboutFutureWorkStillReturnsCurrentDirections(string reply)
    {
        var result = await EvaluateAsync(reply, "{\"options\":[]}", allowModelFallback: false);

        Assert.Equal(new[] { "核对名单", "调出凭证" }, result.Options);
        Assert.Equal(0, result.Calls);
    }

    [Fact]
    public async Task RoundFiveRequestedAndSeparatelyExplainedPathsDoNotDependOnUtilityClassification()
    {
        var result = await EvaluateAsync(RoundFiveExplainedPathsReply, "{\"options\":[]}",
            lastUserMessage: "按照已确认的时间、地点和在场角色继续核对；请给我先检查原始凭证或先比对汇总表两种方向。");

        Assert.Equal(new[] { "检查原始凭证", "比对汇总表" }, result.Options);
        Assert.Equal(0, result.Calls);
        Assert.Contains(result.Logs, entry => entry.Contains("source=deterministic,", StringComparison.Ordinal));
    }

    [Fact]
    public async Task RoundFiveExplicitNarratedWaitingPreservesThePlayersDecision()
    {
        var result = await EvaluateAsync(RoundFiveNarratedDecisionReply,
            "{\"options\":[\"查签收记录\",\"查后勤台账\",\"确认已定安排\"]}");

        Assert.Equal(new[] { "查仓管签收记录", "查后勤台账" }, result.Options);
        Assert.Equal(0, result.Calls);
    }

    [Fact]
    public async Task ComparingDocumentSourcesWithoutWaitingForThePlayerDoesNotForceDirections()
    {
        var result = await EvaluateAsync(
            "调仓管签收记录，最快能确认货物实际流向；后勤台账则能看清归类口径是否一贯如此。",
            "{\"options\":[\"查签收记录\",\"查后勤台账\"]}");
        Assert.Empty(result.Options);
        Assert.Equal(0, result.Calls);
    }

    [Theory]
    [InlineData("不要查仓管签收记录，最快能确认货物流向；后勤台账则能看清归类口径。（她等着你拿出决定。）")]
    [InlineData("昨天查仓管签收记录，最快能确认货物流向；后勤台账则能看清归类口径。（她等着你拿出决定。）")]
    public async Task InactiveComparisonsCannotSupplyTheCurrentDecisionOptions(string reply)
    {
        var result = await EvaluateAsync(reply, "{\"options\":[]}");
        Assert.Empty(result.Options);
        Assert.Equal(1, result.Calls);
        Assert.Contains(result.Logs, log => log.Contains("source=model-empty,"));
    }

    [Theory]
    [InlineData("（她抬头看着你，停顿片刻。）")]
    [InlineData("（她等你看完文件，才继续翻页。）")]
    [InlineData("（她没有等你答复，直接转身离开。）")]
    [InlineData("（她曾经等你做出决定，随后独自离开。）")]
    [InlineData("（她等着你拿出决定。）刚才的问题不用回答。")]
    public async Task ObservingPausingAndInactiveNarratedRequestsStayEmpty(string reply)
    {
        var result = await EvaluateAsync(reply,
            "{\"options\":[\"不应调用\",\"不应出现\"]}");

        Assert.Empty(result.Options);
        Assert.Equal(0, result.Calls);
    }

    [Fact]
    public async Task ExplainingRoutesWithoutAPlayerRequestDoesNotForceDirections()
    {
        var result = await EvaluateAsync("原始凭证是最底层事实。汇总表胜在快。",
            "{\"options\":[\"不应调用\",\"不应出现\"]}");

        Assert.Empty(result.Options);
        Assert.Equal(0, result.Calls);
    }

    [Theory]
    [InlineData("原始凭证是无法查到的。汇总表是不可使用的。", 1)]
    [InlineData("原始凭证是最底层事实。\n汇总表胜在快。\n刚才的问题不用回答。", 0)]
    public async Task UnavailableOrWithdrawnExplainedPathsKeepLegitimateEmptySemantics(string reply, int calls)
    {
        var result = await EvaluateAsync(reply, "{\"options\":[]}",
            lastUserMessage: "请给我先检查原始凭证或先比对汇总表两种方向。");

        Assert.Empty(result.Options);
        Assert.Equal(calls, result.Calls);
    }

    [Fact]
    public async Task RoundFivePaymentDocumentReviewIsNotACommitmentToPay()
    {
        var result = await EvaluateAsync(RoundFivePaymentDocumentReply, "{\"options\":[]}",
            allowModelFallback: false);

        Assert.Equal(new[] { "从付款凭证入手", "看六月的现场巡检记录" }, result.Options);
        Assert.Equal(0, result.Calls);
        Assert.Contains(result.Logs, entry => entry.Contains("majorDecisionFiltered=False", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("先查付款凭证", false)]
    [InlineData("核实转账记录", false)]
    [InlineData("比对投资流水", false)]
    [InlineData("核对付款凭证后立即付款", true)]
    [InlineData("签署付款凭证", true)]
    [InlineData("批准付款", true)]
    public void FinancialProtectionFollowsTheActualAction(string direction, bool expected)
    {
        Assert.Equal(expected, SuggestedReplyPostProcessor.IsMajorDecisionOption(direction));
    }

    [Theory]
    [InlineData("把两份申请单放在一起，先查身份还是留到会议提出？", false)]
    [InlineData("将材料叠在一起，继续核对。", false)]
    [InlineData("你愿意现在一起核对资料吗？", false)]
    [InlineData("你愿意和我在一起吗？", true)]
    [InlineData("把付款凭证放在一起，然后立即付款。", true)]
    public void GroupingDocumentsIsNotARelationshipCommitment(string reply, bool expected)
    {
        Assert.Equal(expected, SuggestedReplyPostProcessor.HasMajorDecisionSignal(reply));
    }

    [Fact]
    public async Task RoundFiveIdentityReviewCanRebuildDirectionsWhenMarkersInventACommitment()
    {
        var directions = new[] { "先查第三人身份", "留到下次会议提出" };
        var result = await EvaluateAsync(RoundFiveIdentityReviewReply,
            JsonSerializer.Serialize(new { options = directions }),
            ["承诺查清身份", "下次会议提出"]);

        Assert.Equal(directions, result.Options);
        Assert.Equal(1, result.Calls);
        Assert.Contains(result.Logs, entry => entry.Contains("source=model,", StringComparison.Ordinal));
    }

    [Fact]
    public async Task AnActualPaymentAlternativeStillRequiresNeutralDirections()
    {
        var result = await EvaluateAsync("你想先查付款凭证，还是现在付款？", "{\"options\":[]}",
            ["先查付款凭证", "现在付款"]);

        Assert.Equal(new[] { "再想想", "先确认情况" }, result.Options);
        Assert.Equal(0, result.Calls);
    }

    [Fact]
    public async Task RoundFiveProcurementSignatureProtectsTheAbbreviatedSigningRequest()
    {
        var result = await EvaluateAsync(RoundFiveProcurementSignatureReply,
            "{\"options\":[\"去医务室\",\"先签字\"]}");

        Assert.Equal(new[] { "再想想", "先确认情况" }, result.Options);
        Assert.Equal(1, result.Calls);
        Assert.Contains(result.Logs, entry => entry.Contains("majorDecisionFiltered=True", StringComparison.Ordinal));
    }

    private const string RoundFourOptionalPauseReply = """
        （办公室恢复了安静，只有窗式空调机体发出间歇性的低鸣。午后的阳光斜切过桌面，将摊开的预算表染上一层不刺眼的暖色。凯尔希拿起手边那支黑笔，在便签纸上写下两个编号，撕下后推到办公桌中央，笔尖点着其中一个。）

        “第一种选择：沿费用类别逐项复查——设备、耗材、人员培训三块分开对，把明细分栏与汇总表逐行对齐，找出所有口径不一致之处，形成一份完整修正清单。”

        （她的指尖滑向便签上的第二个编号，语气平稳。“第二种选择：只针对已发现的异常条目反查原始凭证，把打印纸采购与那笔备用条目追溯到审批、发票和归档记录，确认到底有没有实质性问题——这份工作更少，但只解决当前两个疑点，不保证其他条目没有同类遗漏。”）

        （她把笔放回桌面，双手拢在身前，目光从便签移向你。“两条路的目的地不同：全面核理会得到完整但较慢的结果，反查则是快而窄。选哪一种，看你想怎么看待这份预算。”“如果暂时不想做决定，也可以先处理手边已经标好页码的文件。”）
        """;

    private const string RoundFourOrderReply = """
        （凯尔希的指尖在桌沿轻叩两下，目光在阿米娅和你之间短暂停留，随即从抽屉里取出一本浅灰色的装订册和几份零散的原始单据。）

        "两个方向都可行，但侧重不同。"
        （她把浅灰色装订册推到桌面中央，又用笔尖点了点那几份零散单据的左上角——上面留有供应商的红色印章与手写金额。）
        "如果先检查原始凭证，可以最快确认每一笔支出是否真实发生、金额是否吻合；如果先比对汇总表，则能先看清整体偏差集中在哪几项，再回头缩小核查范围。"

        （阿米娅站在一旁，将文件抱在胸前，安静地等了一会儿，随后轻声补充一句。）
        "我刚才带来的两本文件里恰好有一份收支汇总的底稿，是财务上周整理的，还没核对过。如果按汇总表来比对，可以从这份底稿入手。"

        （凯尔希将两支钢笔并排放在文件旁，抬眼看向你，语气平淡而明确。）
        "你来定顺序。若先查凭证，我现在把手头五笔的原始单据分给你；若先对汇总表，则用阿米娅带来的底稿做对照。两种路径最终都要汇总核实，只是起点不同。"
        """;

    private const string RoundFourImplicitPathsReply = """
        （凯尔希将两处数据之间的关联在脑海中快速过了一遍，手指轻叩桌面，发出有节奏的声响。）

        “两条路径都有实际意义。若直接查阅急救科申领单对应的原始出库凭证，可以确认这批药品是否确实从仓库发出，还是账面虚构；若先汇总科室申领总数与采购入库总额做交叉比对，则能判定差额是否存在于更高层级的调拨环节。”

        （她将两叠材料分别置于桌面左右，左为原始凭证，右为月度汇总表。“我的建议是先用汇总表锁定差异范围，再用原始凭证验证具体来源。但如果你更倾向于直接查证源头，我也可以先调出仓库台账。”）
        """;

    private const string RoundFourFinancialApprovalReply = """
        凯尔希将文件夹放在办公桌一角，从桌面上抽出另一叠已经翻过几遍的文件。台灯光线落在纸面上，表格栏里的数字带着反复红笔修改过的痕迹。

        “下一项是上次外勤的器械损耗报销单，以及本月诊所药物支出的预拨申请。两笔金额都超过一般审批线，需要你签字确认后才能交给财务科。”

        她翻开其中一页，指了指用红色框线圈住的一栏。

        “这里的器械损耗数目与归还清单不一致，少记录了两次便携式监护仪的返修费用。我建议按实际维修单据重新列入，差额约九百龙门币；如果你认可，我直接在备注栏写明修正理由，你再签字。”

        凯尔希将笔搁在文件上，抬眼看向你。

        “或者你先翻一遍原始单据，确认返修次数后我再提财务。你的判断方式决定这两份文件今天上午就能走完，还是要拖到下午。我倾向于前者。”
        """;

    private const string RoundFourDelegateReply = """
        （凯尔希将桌面上的单据收拢成一叠，抽出需要保留的几页，其余暂时夹入文件夹。目送阿米娅离开后，她转向博士。）

        "会议已经结束，阿米娅那边暂时按下不动。当前我们手头能立刻确认的，是她带来的总目与主表数量一致，至少货物批次上没有缺口。"

        （她将那两张问题单据重新摊开，指尖轻点运输费一栏，语气不急不缓。）

        "剩下的差异归结两处：一是单价口径，需要财务提供折算对照；二是缺签名装卸杂支，需要调当天的装卸记录来补齐留痕。两件事都是今天内该收口的。"

        （凯尔希抬眼望着你，将单据向你的方向推去一段距离，示意最终由你拿主意。）

        "我手头还有一份旧年度的同类预算可作对照。你想让我先把对照折算出表，还是先去催调度处调装卸记录？"
        """;

    private const string RoundFourListeningReply = """
        （阿米娅微微点头，将手边文件翻到对应页码，指尖划过第三页的物资分配表，然后在地图上沿红线比划）

        "好的，凯尔希医生。物资运输那边的顺序是——上午八点先是第一车从仓库出发，沿东侧主干道到中转站，补给箱卸在那里，再由小队分批送往前哨点。这个方案的好处是，主干道路况较稳，可让巡逻队在中午前完成第一次轮换，既不耽误下午的训练，也留有应对临时调度的余地。"

        "至于外围巡逻的衔接点，"（指尖沿地图向上移动，停在岔路口标记处）"这边分叉较多，按原方案，两支巡逻队会在三号标示点交汇、互换区域。不过既然凯尔希医生提到东侧哨站的路程问题，我建议把临时医疗箱加在第一车的运输清单里，随补给箱一起放到三号标示点。"

        （阿米娅抬眼看向你，语气保持着汇报的平稳节奏，但语速略有加快）"这部分就是我整理的优先级顺序里，排在第一位的事项。如果博士同意，第一车出发前我会把物资清单同步给凯尔希医生。接下来是外围巡逻的人员分组安排——您是想听我继续把这部分讲完，还是先确认一下运输方案的调整？"
        """;

    private const string RoundFourDeferredReply = """
        （凯尔希收起桌上的表格，将文件夹合拢夹在臂下。她朝门口走了两步，又侧过身，确认阿米娅的身影已经从走廊拐角消失。）

        “补给调整的事，我会在午前联系后勤确认批次结转。南线的巡逻表如果下午更新完毕，需要你签字存档。”

        （她推开门，走廊里的灯光比会议室稍亮一些，远处传来终端机运作的低鸣。她放慢脚步，与你并肩走过一段安静的走廊，声音平稳地压低了半个调。）

        “对了，上周的预算消耗记录里有一笔医疗耗材支出比预期高出两成。等回到办公室，我会把明细调出来，你看过之后我们再决定要不要调整下个月的采购计划。”
        """;

    private const string RoundFiveExplainedPathsReply = """
        （凯尔希指尖按住两份文件，将它们轻轻分开在桌面上，左边是装订成册的原始凭证，右边是电脑屏幕上展开的汇总表。她目光在你脸上停了一瞬，像是在确认你倾向哪条路径。）

        “原始凭证是最底层事实，先查它能直接锁定差额来源，不用被汇总表的合并数字干扰。好处是费时，每张票据都要翻。”

        “汇总表胜在快，先看整体偏离，再反向追踪异常项。问题是，它本身可能就是错的那一层。”

        （她把原始凭证往你面前推近两厘米。）

        “我的建议是先查凭证。你如果有别的工作要赶，就先从汇总表下手。”
        """;

    private const string RoundFiveNarratedDecisionReply = """
        （凯尔希把便条纸收回自己面前，指尖在“后勤支援”四个字上点了两下，没有立刻回答你的选择。）

        “两条路都通向同一个结果，只是耗时不同。调仓管签收记录，最快能确认货物实际流向；后勤台账则能看清归类口径是否一贯如此。”

        （她直起身，从桌面拿起内线电话，又放下，转而拉开抽屉取出一串钥匙，在指尖轻轻转了一圈。）

        “我倾向先查签收人。如果签字的是医疗部的仓管，那就是内部交接没留痕，补个说明就能平账；如果是后勤的人签的，那就不是我们单方面能定的问题了。”

        （她看向你，神色如常，等着你拿出决定。窗外走廊里传来推车经过的轱辘声，渐渐远去。）
        """;

    private const string RoundFivePaymentDocumentReply = """
        （阿米娅坐在办公桌前，把行动文件的封面合拢，顺手翻到预算表的折角页面，目光在凯尔希指过的那行数字上停了一下。）

        "凯尔希医生指的这笔场地维护费，我在核对时也注意到了。金额和空气过滤系统维保合同高度吻合，但预算注释里既没写明合同编号，也没标注付款批次。"

        （她把文件往桌子中间推了推，指尖点着六月份那行支出的下沿。）"如果这笔款项对应的是季度性维保，它被归进'常规运营'确实不合理——维保合同通常走专项预算，就算要合并科目，也应该有归档说明。"

        "我这边可以先调出六月的合同付款凭证，再对照采购系统的入库时间。如果当月的设备巡检记录也在，就能判断是归类口径的问题，还是入账时点被人为调整过。"

        （她抬眼看向你，语气认真。）"博士，您希望先从付款凭证入手，还是直接看六月的现场巡检记录？"
        """;

    private const string RoundFiveIdentityReviewReply = """
        （凯尔希翻开下一份装订材料，纸页间夹着一张手写的追加说明，边缘有折角）

        “下一项，第四季度的差旅支出。立项时批的是两人赴外地的调研行程，但报销清单里出现了第三名人员的名字。”

        （她用笔尖点住表格中部一行，墨迹在灯光下微微泛着反光）

        “这人的职位写的是‘外聘顾问’，没有附劳务协议，也没有对应的工作产出记录。多出来的这笔交通和住宿费用，恰好和上次那笔3.6万在同一时间段。”

        “两个疑点如果都指向同一个承办方，就不是巧合了。”凯尔希将追加说明与之前的申请单放在一起，推到桌面中间，“博士，你是想先把第三人的身份查实，还是把这两条并列留到下次会议一起提出？”
        """;

    private const string RoundFiveProcurementSignatureReply = """
        （凯尔希脚步略缓，等着你跟上，示意走廊尽头右转的岔路。她没有回头，语气平淡却留有余地。）

        “医务室那边陈医生刚接手早班，如果你有例行检查或药品核对的事，现在过去正好不排队。采购单我可以先压在手里，等你回来签。”

        （墙上的灯管发出一阵轻微的电流声，随后恢复稳定。她停住脚步，侧过身等你决定。）

        “两件事都不算紧急，但不能拖过今天中午。你选哪边？”
        """;

    private const string UnresolvedInformationRequestReply = "请你核实一下附件第二页的发货单号。";

    private const string RoundSixReportInformationReply = """
        （凯尔希将两份表格并排放好，指尖顺着数据逐行滑下，在第三处差额上轻轻点了两下。）

        “上月的耗材支出多出来这一笔，审批栏里却查不到对应的签字。今天上午把这个问题钉死，下午的汇报就不会被动。”

        （她端起桌角的陶瓷杯啜了一口水，又将视线落回表格上，稍微放低声音。）

        “你先看手头那份附件的最后一页，把日期和金额报给我，我在这里把两份账对齐。你那边数字对得上，我们就直接写复核结论。”
        """;

    private const string RoundSixReadInformationReply = """
        （凯尔希把两份表格对齐摊开，从笔筒里抽出一支铅笔，将第二页的几处数字轻轻圈了起来。暖气片发出细小的咔嗒声，办公室里只有纸页翻动的声响。）

        “从这份附件看，你手里那版的入库日期和库房登记差了一天。金额倒是碰得上，日期对不上，照样会被财务打回来。”

        （她写完几个字，把其中一页转过来朝着你，铅笔尖点在备注栏上。）

        “我建议现在把日期差这处标注清楚，再补一句库房交接说明。你那边方便的话，把附件第二页的发货单号念给我。”
        """;

    private const string RoundSixOtherRecipientReply = """
        （凯尔希走到会议室门前停步，感应门向两侧滑开。室内灯光明亮，长桌尽头摊开着一张标注复杂的地图，阿米娅正弯腰用红笔圈出标记，听到开门声直起身来。）

        （她未立刻进门，站在门边等你先行，指尖轻托着那叠归档文件，目光扫过地图上几条勾出的路线，点了点头才开口。会议室里纸张与马克笔的气味混着安静的氛围，只有角落里设备运转的微弱嗡鸣。）

        “阿米娅，我们来了。地图上这几条接应线已经画好了？先把最外侧路线的物资节点标出来，我们好确定部署顺序。”
        """;

    private const string RoundSixJointConfirmationReply = """
        （阿米娅将记录板抱在胸前，环视了一圈摊开的会议材料，轻轻点了点头，把最终版本的路线图推到桌中央。）

        “那么会议结论我记录下来：东侧路线按现有补给点衔接推进，西侧医疗支援配置由凯尔希医生会后提交最终名单，中心区域保持机动待命。行动时间窗口维持上午既定安排。”

        （她翻开记录册写下几行字，又从文件夹里取出一张新的物资清单，在桌面按实落地放好，笔尖停在第一项核对栏前。）

        “我现在去仓库清点物资余量。博士如果不急着回办公室，可以在这里翻阅整体调度记录初稿；等我回来就能把物资数据填入预算对照表，下午的会议材料就齐了。”

        （阿米娅起身，将清单和记录板一并抱在怀里，兔耳朝门口方向微微一转，露出一个稳重的微笑，等待你或凯尔希的最后确认。）
        """;

    private const string RoundSixStopOrContinueReply = """
        （凯尔希靠在墙边的姿势保持了一会儿，夜风从窗缝里持续渗入。她垂下视线看了看手表，随后把便签放回口袋，抬脚在原地稍微活动了一下站僵的脚踝。）

        “时间已经过了一段，风也越吹越凉。办公室里的收尾应该差不多了——你如果准备停手，我就把门带上；还想继续整理什么，我也能等。”

        （她说话时没有催促的语气，但手从口袋里抽出，自然垂在身侧，显然已经做好了结束今天事务的准备。走廊尽头传来一阵轻微的夜风声，夹杂着远处门扉合拢的响动，之后又恢复安静。）

        “就按你现在的节奏来。我在这边再守几分钟，你定。”
        """;

    private const string RoundSixReturnOrOtherPlanReply = """
        （凯尔希将目光从走廊尽头收回，指尖轻轻敲了敲文件夹边缘，发出两下短促的声响。她没有急着说话，而是一手撑着门框，侧身等你做出决定。夜风从楼道尽头的窗缝钻进来，带着一点凉意，她外衣下摆被微微拂动。）

        “仓库那边有阿米娅在，短时间内不会出岔子。你办公室桌上那份会议纪要，我出来前已经用镇纸压好——现在回去，你只需翻一遍，确认没有漏行就能结束。”

        （她偏过头，看你站在原地没有动的意思，语气里添了一点务实的分量。）

        “当然，如果你还有别的打算，也直说。我在这儿等你，不是催你。但说实话，这个时间点再开新事项，明天的精力就要打折扣。”

        （她说完不再多问，把文件夹换到左手夹着，空出的右手搭在上臂，安静地站在那里，等你给出方向。）
        """;

    private const string RoundSixBudgetSignatureReply = """
        （凯尔希把那叠预算表翻到第三页，指尖停在“北部城区行动——后勤耗材”一栏。她顺手拿起笔，在数字旁做了个轻浅的折角标记。）

        “下一项待处理的是这批医疗耗材的追加申请。上周行动后，急救包里消耗的绷带和消毒剂还没补齐，仓库报上来的清单在预算内，但缺一项签字。”

        （她把那页纸转过来推到你面前，笔帽已经打开，笔杆搁在纸边。）

        “申请人签字栏是空的。你确认后我先盖章，再录入系统——补齐后这批耗材明天就能随装备一起出库。”

        （空调送风声低低地响着，桌面台灯的光照在表格上。凯尔希坐回椅背，等你处理这份签字。）
        """;

    private const string RoundSixStaleMarkerReply = """
        （凯尔希推门进来时，手里的咖啡杯还冒着热气。她扫了一眼桌上摊开的地图，在阿米娅对面的位置坐下。）

        "博士既然到了，就先把路线确认完。补给载具晚四十分钟不全是坏事——至少能让小队把装备重新清点一遍，上次的药品箱漏了两支止血凝胶。"

        （她翻开自己带来的文件夹，抽出两张表格推到桌子中央。）

        "医疗组这边按原计划随行三人，但我会在行动前完成随行人员的快速体检。博士，你昨晚的睡眠时间不足六小时，出发前到医疗部一趟，我不希望因为带队者的体力问题影响任务判断。"

        [阿米娅] （阿米娅微微点头，将地图往中间轻推了一下，指尖沿着一条标蓝的路线划过。）

        "凯尔希医生说得对。路线我建议走东侧公路绕开早高峰，虽然多出大约二十分钟车程，但能避开西段新出现的施工路段。小队分工方面，近战组负责前出警戒，远程支援居中，医疗组跟后勤车辆走。"

        （她抬眼看向你，又看了看凯尔希，语气认真了一些。）

        "两处巡逻盲区——一处是废弃厂区东墙，视野开阔但遮蔽物少；另一处在河道桥下，需要派人提前抵近观察。博士，这两处的侦察方式，您和凯尔希医生有什么想法？"
        """;

    private const string RoundSixSignatureRecordRequestReply = """
        （凯尔希把纸质预算表往你面前推了推，平板电脑搁在桌角，屏幕仍停留在设备台账页面。窗外能听见远处工地的低响，室内只有空调风声和纸张偶尔翻动的声音。）

        “经办人一栏写的是后勤组的崔维斯，审批签字是设备科负责人。但这台报废设备三个月前走完手续时，经手人也是同一个名字。”

        （她微微眯起眼，语气平淡，没有下结论。）

        “同一个人既申报报废，又申报维护费，这不是普通笔误能解释的。我需要你调出这两个时间点的签核记录对比一下，如果签字笔迹一致，问题就清晰了。”
        """;

    private const string RoundSixCurrentVerificationTimingReply = """
        （凯尔希将一份报表推到桌面中央，指尖在某个数字上轻轻点了一下）

        “先看医疗耗材这一列。六月的‘外科缝合线’入库数量比五月多了四百三十盒，但同期手术台次只增加了十二例。这个增量没有对应的临床原因。”

        （她翻开下一页，抽出夹在里面的领用单存根，对照着念出声）

        “六月三号、十三号、二十三号各有一批领用，数量均超出月均水平。仓库那边显示签字齐全，但使用科室没有提交任何术后余料说明。”

        “我需要你确认一下：这三张单子的签字笔迹，和你印象里的领用人是否一致。另外，如果这批耗材实际只有一部分进了手术室，余下的去向，要现在查，还是等月末盘点一起核。”
        """;

    private const string RoundSixDeferredRemarkReply = """
        （凯尔希拿起文件夹走到门边，指尖抵住门框边缘，回头看了一眼室内。空调低频运转的声音依旧平稳，桌面所有文件已归位，只剩博士面前那份空白备注的表单尚未填上颜色。）

        “行政归档大约一刻钟。你填完备注就放在原位，回来我会一并确认。”

        （她说完没有等回应，轻轻带上办公室的门。脚步声在走廊里逐渐变轻，消失于尽头的拐角处。房间里恢复安静，墙壁上的挂钟指针缓缓移动，窗外偶尔传来几声鸟鸣。）
        """;

    private const string RoundSixFutureMeetingReply = """
        （凯尔希与你会合后沿走廊向会议室走去。你手边就是那叠刚归档的核对文件，纸页边缘还留有她铅笔标注的痕迹。走廊里灯光明亮，终端机屏幕的蓝光在瓷砖地面上拖出细长的倒影，远处隐约传来打印机的嗡鸣。）

        “预算核对已收口，归档版备注齐全，财务那边可以直接复核了。接下来只剩阿米娅那边的任务地图。”

        （她在距会议室门几步处放慢脚步，侧过头看向你，语气平稳而简洁。）

        “她按原定计划提前来整理地图。我们进去后，先确认物资节点和接应线的标注是否更新完，再定部署顺序——你若有需要补充的路线意见，到时直接提。”

        （话音落下，她已抬手推开会议室门。室内光亮倾泻而出，长桌尽头的白板上钉着一张大幅标注地图，阿米娅正俯身核对桌面上摊开的文件，听到开门声抬起头来。）
        """;

    private const string RoundSixOrdinaryStatementReply = """
        （凯尔希将两份单据目录并排摆好，笔尖在维护费三行记录与补货明细之间轻轻划了一道弧线，日光灯的光线沿纸面折痕投下细长的阴影。）

        “把两边并列来看，需要核实的关键点一共有三个。第一，维护费的三次报价中，后两次是否配有对应的设备检修单；第二，临时补货的审批人，与维护费报价的经办人是否存在重合；第三，也是最直接的——两笔支出的时间窗是否落在同一批采购批次内。”

        （她将笔放平，指尖压住目录上标注的页码，语气平缓而清晰）

        “下一环节建议从单据目录入手：先翻开折角的两节，把审批签章和入库记录的时间序列逐行对应起来。证据齐了再回头看这笔维护费是否有真实依据。”
        """;

    private const string RoundSixLabeledDirectionsReply = """
        （凯尔希将报表摊平，指尖从总表第一行沿到第四行，再收回，停在桌面边沿。）

        “方向一，核对收入侧的科目归属——把上季度全部计费项与预算科目逐笔比对，重点查‘常规检查’与‘感染筛查’的归类是否一致。这能确认科目混用的范围，但耗时较长。”

        （她移开指尖，换成第二页的采购明细，用笔尖点住耗材差额那行。）

        “方向二，核对支出侧的耗材数量——从库房台账倒查领用记录，只追这一项。范围小，半天内能出结论，适合作为预算讨论的单一论据。”

        （她将两份文件并列放在你面前，等待你的选择。）
        """;

    private static async Task<(IReadOnlyList<string> Options, int Calls, string Input, List<string> Logs, string SystemInput, string? ResponseFormat)> EvaluateAsync(
        string reply, string modelOutput, string[]? markers = null, bool allowModelFallback = true,
        string lastUserMessage = "继续处理当前事务。", string? retryOutput = null,
        bool useJsonProvider = false, bool networkFailure = false, string? modelOverride = null)
    {
        var settings = new AiSettings
        {
            ApiBaseUrl = "https://example.com/v1",
            ApiKey = "offline-test-placeholder",
            ChatModel = "offline-test-model"
        };
        if (useJsonProvider)
        {
            settings.ApiBaseUrl = "https://api.siliconflow.cn/v1";
            settings.ChatModel = AiSettings.DefaultChatModel;
        }
        if (modelOverride is not null) settings.ChatModel = modelOverride;
        var fake = new FakeChat(modelOutput, retryOutput, networkFailure);
        var logger = new CapturingLogger();
        var provider = ChatKernelProvider.Shared;
        var fields = new[] { "_signature", "_kernel", "_chatService" }
            .Select(name => typeof(ChatKernelProvider).GetField(name, BindingFlags.NonPublic | BindingFlags.Instance)!).ToArray();
        var saved = fields.Select(field => field.GetValue(provider)).ToArray();
        try
        {
            fields[0].SetValue(provider, ChatKernelProvider.BuildSignature(settings));
            fields[1].SetValue(provider, new Kernel());
            fields[2].SetValue(provider, fake);
            var options = await SuggestedReplyPostProcessor.EnsureAsync(
                reply, markers ?? [], settings, CancellationToken.None, logger, allowModelFallback,
                new SuggestedReplyContext("博士", lastUserMessage));
            return (options, fake.Calls, fake.Input, logger.Messages, fake.SystemInput, fake.ResponseFormat);
        }
        finally
        {
            for (var index = 0; index < fields.Length; index++) fields[index].SetValue(provider, saved[index]);
        }
    }

    private sealed class FakeChat(string output, string? retryOutput, bool networkFailure) : IChatCompletionService
    {
        public int Calls { get; private set; }
        public string Input { get; private set; } = string.Empty;
        public string SystemInput { get; private set; } = string.Empty;
        public string? ResponseFormat { get; private set; }
        public IReadOnlyDictionary<string, object?> Attributes { get; } = new Dictionary<string, object?>();
        public Task<IReadOnlyList<ChatMessageContent>> GetChatMessageContentsAsync(
            ChatHistory chatHistory, PromptExecutionSettings? executionSettings = null,
            Kernel? kernel = null, CancellationToken cancellationToken = default)
        {
            Calls++;
            Input = chatHistory.Last().Content ?? string.Empty;
            SystemInput = chatHistory.First().Content ?? string.Empty;
            ResponseFormat = (executionSettings as OpenAIPromptExecutionSettings)?.ResponseFormat?.ToString();
            if (networkFailure) throw new HttpRequestException("Simulated offline transport failure.");
            return Task.FromResult<IReadOnlyList<ChatMessageContent>>(
                [new(AuthorRole.Assistant, Calls > 1 ? retryOutput ?? output : output)]);
        }
        public IAsyncEnumerable<StreamingChatMessageContent> GetStreamingChatMessageContentsAsync(
            ChatHistory chatHistory, PromptExecutionSettings? executionSettings = null,
            Kernel? kernel = null, CancellationToken cancellationToken = default) => throw new NotSupportedException();
    }

    private sealed class CapturingLogger : ILogger
    {
        public List<string> Messages { get; } = [];
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => true;
        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception,
            Func<TState, Exception?, string> formatter) => Messages.Add(formatter(state, exception));
    }
}
