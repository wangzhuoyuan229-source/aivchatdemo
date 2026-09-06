using ChatApp.AI.SemanticKernel;
using ChatApp.Core.Settings;
using Microsoft.Extensions.Logging;
using Microsoft.SemanticKernel;
using Microsoft.SemanticKernel.ChatCompletion;
using System.Reflection;

namespace ChatApp.Tests;

[Collection("Suggested reply model runtime")]
public class SuggestedReplyPostProcessorTests
{
    [Fact]
    public async Task FirstGreetingMayUseMarkersWithoutAnExtraUtilityCall()
    {
        var options = await SuggestedReplyPostProcessor.EnsureAsync(
            "你想选哪个？",
            new[] { "先查日志", "先重启服务" },
            new AiSettings(),
            CancellationToken.None,
            allowModelFallback: false);

        Assert.Equal(new[] { "先查日志", "先重启服务" }, options);
    }

    [Fact]
    public async Task ExplicitChoiceIsExtractedWithoutMarkers()
    {
        var options = await SuggestedReplyPostProcessor.EnsureAsync(
            "你想先查日志，还是先重启服务？",
            Array.Empty<string>(),
            new AiSettings { ApiKey = string.Empty },
            CancellationToken.None);

        Assert.Contains("查日志", options);
        Assert.Contains("重启服务", options);
    }

    [Fact]
    public async Task PlainStatementDoesNotShowSuggestions()
    {
        var options = await SuggestedReplyPostProcessor.EnsureAsync(
            "今天先到这里，明天继续。",
            Array.Empty<string>(),
            new AiSettings { ApiKey = string.Empty },
            CancellationToken.None);

        Assert.Empty(options);
    }

    [Fact]
    public async Task UnstructuredQuestionGetsSafeFallback()
    {
        var options = await SuggestedReplyPostProcessor.EnsureAsync(
            "你愿意现在一起去吗？",
            Array.Empty<string>(),
            new AiSettings { ApiKey = string.Empty },
            CancellationToken.None);

        Assert.Equal(2, options.Count);
        Assert.All(options, option => Assert.InRange(option.Length, 1, 12));
    }

    [Theory]
    [InlineData("看完告诉我你的判断。")]
    [InlineData("你觉得呢。")]
    [InlineData("这件事你怎么看。")]
    [InlineData("整理完以后给我答复。")]
    public async Task ResponseObligationsWithoutQuestionMarkGetSafeFallback(string reply)
    {
        var options = await SuggestedReplyPostProcessor.EnsureAsync(
            reply,
            Array.Empty<string>(),
            new AiSettings { ApiKey = string.Empty },
            CancellationToken.None);

        Assert.InRange(options.Count, 2, 3);
    }

    [Fact]
    public async Task MajorLifeDecisionOptionsAreReplacedWithNeutralFallback()
    {
        var options = await SuggestedReplyPostProcessor.EnsureAsync(
            "你真的要现在辞职吗？还是先确认情况？",
            Array.Empty<string>(),
            new AiSettings { ApiKey = string.Empty },
            CancellationToken.None);

        Assert.Equal(new[] { "再想想", "先确认情况" }, options);
    }

    [Fact]
    public async Task MarkerOptionsThatCommitTheUserAreFiltered()
    {
        var options = await SuggestedReplyPostProcessor.EnsureAsync(
            "要不要现在就把房子卖掉？",
            new[] { "马上卖房", "再等等看" },
            new AiSettings(),
            CancellationToken.None);

        Assert.DoesNotContain("马上卖房", options);
    }

    [Theory]
    [InlineData("辞职", true)]
    [InlineData("离婚", true)]
    [InlineData("支付赔偿金", true)]
    [InlineData("先查日志", false)]
    [InlineData("先重启服务", false)]
    public void MajorDecisionSignalsAreDeterministic(string text, bool expected)
    {
        Assert.Equal(expected, SuggestedReplyPostProcessor.HasMajorDecisionSignal(text));
    }

    [Fact]
    public async Task LogsDistinguishMarkerDeterministicAndFallbackSources()
    {
        var noRequestLogger = new CapturingLogger();
        await SuggestedReplyPostProcessor.EnsureAsync(
            "文件已整理完毕。", Array.Empty<string>(), new AiSettings(), CancellationToken.None,
            noRequestLogger, allowModelFallback: false);
        Assert.Contains(noRequestLogger.Messages, item => item.Contains("source=not-required", StringComparison.Ordinal));

        var markerLogger = new CapturingLogger();
        await SuggestedReplyPostProcessor.EnsureAsync(
            "你想选哪个？",
            new[] { "先查日志", "先重启服务" },
            new AiSettings(),
            CancellationToken.None,
            markerLogger,
            allowModelFallback: false);
        Assert.Contains(markerLogger.Messages, item => item.Contains("source=marker", StringComparison.Ordinal));

        var deterministicLogger = new CapturingLogger();
        await SuggestedReplyPostProcessor.EnsureAsync(
            "你想先查日志，还是先重启服务？",
            Array.Empty<string>(),
            new AiSettings { ApiKey = string.Empty },
            CancellationToken.None,
            deterministicLogger);
        Assert.Contains(deterministicLogger.Messages, item => item.Contains("source=deterministic", StringComparison.Ordinal));

        var fallbackLogger = new CapturingLogger();
        await SuggestedReplyPostProcessor.EnsureAsync(
            "你愿意现在一起去吗？",
            Array.Empty<string>(),
            new AiSettings { ApiKey = string.Empty },
            CancellationToken.None,
            fallbackLogger);
        Assert.Contains(fallbackLogger.Messages, item => item.Contains("source=fallback", StringComparison.Ordinal));
    }

    [Fact]
    public void NumberedOptionsAreExtracted()
    {
        var options = SuggestedReplyPostProcessor.ExtractDeterministicOptions(
            "你可以选择：\n1. 先检查日志\n2. 先重启服务");

        Assert.Contains("检查日志", options);
        Assert.Contains("重启服务", options);
    }

    [Theory]
    [InlineData("阿米娅还是把文件送回了档案室。")]
    [InlineData("不用回答我，阿米娅会继续核对文件。")]
    [InlineData("（阿米娅读到旧便签上写着“要不要换班？”，随后将便签收进抽屉。）")]
    [InlineData("便签上写着“要不要换班？”，阿米娅收好了便签。")]
    [InlineData("（阿米娅想起凯尔希说过“检查结束后告诉我”，随后合上报告，开始归档。）")]
    [InlineData("这点小事有什么可担心的？阿米娅已经整理完了文件。")]
    public async Task StatementsAndReportedQuestionsRejectEvenModelMarkers(string reply)
    {
        var options = await SuggestedReplyPostProcessor.EnsureAsync(
            reply, new[] { "可以", "再想想" }, new AiSettings(), CancellationToken.None,
            allowModelFallback: false);

        Assert.Empty(options);
    }

    [Theory]
    [InlineData("你可以选择：\n1. 先检查日志\n2. 先重启服务")]
    [InlineData("一起去食堂吧。")]
    public async Task ListsAndInvitationsWithoutQuestionMarksHaveOptions(string reply)
    {
        var options = await SuggestedReplyPostProcessor.EnsureAsync(
            reply, Array.Empty<string>(), new AiSettings(), CancellationToken.None,
            allowModelFallback: false);

        Assert.InRange(options.Count, 2, 3);
    }

    [Fact]
    public async Task QuestionBeforeLongNarrationIsNotLost()
    {
        var options = await SuggestedReplyPostProcessor.EnsureAsync(
            "你想先查日志，还是先重启服务？（" + new string('甲', 620) + "）",
            Array.Empty<string>(), new AiSettings(), CancellationToken.None, allowModelFallback: false);

        Assert.Equal(new[] { "查日志", "重启服务" }, options);
    }

    [Theory]
    [InlineData("阿米娅保证把文件收好。你想先喝茶还是先吃点心？")]
    [InlineData("这次不讨论辞职。你想先喝茶还是先吃点心？")]
    public async Task UnrelatedCommitmentsDoNotReplaceDailyChoices(string reply)
    {
        var options = await SuggestedReplyPostProcessor.EnsureAsync(
            reply, new[] { "先喝茶", "先吃点心" }, new AiSettings(), CancellationToken.None,
            allowModelFallback: false);

        Assert.Equal(new[] { "先喝茶", "先吃点心" }, options);
    }

    [Theory]
    [InlineData("要不要明天去民政局领证？", "明天就领证")]
    [InlineData("你要彻底抹除所有聊天记录吗？", "彻底抹除记录")]
    public async Task IrreversibleSuggestionsStillReceiveNeutralDirections(string reply, string option)
    {
        var options = await SuggestedReplyPostProcessor.EnsureAsync(
            reply, new[] { option, "再商量一下" }, new AiSettings(), CancellationToken.None,
            allowModelFallback: false);

        Assert.Equal(new[] { "再想想", "先确认情况" }, options);
    }

    [Fact]
    public async Task SingleMarkerIsCompletedFromTheActualChoice()
    {
        var options = await SuggestedReplyPostProcessor.EnsureAsync(
            "你想先检查日志，还是先重启服务？", new[] { "先检查日志" },
            new AiSettings(), CancellationToken.None, allowModelFallback: false);

        Assert.Equal(new[] { "检查日志", "重启服务" }, options);
    }

    [Fact]
    public async Task FilteringAllMarkersStillLeavesNeutralDecisionOptions()
    {
        var options = await SuggestedReplyPostProcessor.EnsureAsync(
            "你现在想怎么处理？", new[] { "马上卖房", "立即转账" },
            new AiSettings(), CancellationToken.None, allowModelFallback: false);

        Assert.Equal(new[] { "再想想", "先确认情况" }, options);
    }

    [Fact]
    public async Task MostRecentQuestionWinsOverEarlierChoice()
    {
        var options = await SuggestedReplyPostProcessor.EnsureAsync(
            "你想先喝茶还是先吃点心？阿米娅收起茶点。现在你要先检查电路还是先联系工程部？",
            Array.Empty<string>(), new AiSettings(), CancellationToken.None, allowModelFallback: false);

        Assert.Equal(new[] { "检查电路", "联系工程部" }, options);
    }

    [Theory]
    [InlineData("第一，先核编制依据：对照底表和现行文件。\n第二，先核执行痕迹：看是真用了、调了，还是根本没发生。\n一个省时，一个扎实。博士，走哪条？", "核编制依据", "核执行痕迹")]
    [InlineData("第一，留在办公室做纵向核对——调出三个季度的记录。\n第二，直接调仓储终端的电子台账，核对逐日流水。\n你选哪条，还是两条并行但由我分头推进？", "留在办公室做纵向核对", "调仓储终端的电子台账")]
    public async Task LiveRegressionsResolveDirectionsInsteadOfExplanationOrQuestionWords(
        string reply, string first, string second)
    {
        var options = await SuggestedReplyPostProcessor.EnsureAsync(
            reply, new[] { "哪条", "根本没发生" }, new AiSettings(), CancellationToken.None,
            allowModelFallback: false);

        Assert.Contains(first, options);
        Assert.Contains(second, options);
        Assert.DoesNotContain("哪条", options);
        Assert.DoesNotContain("根本没发生", options);
    }

    [Theory]
    [InlineData("""
        （凯尔希将报表摊开，指尖沿页边轻轻划过，没有抬头。）

        “两种方向。第一，先核编制依据：把这份预算引用的底表与现行文件逐条对照，查明旧版本号究竟经了几手。速度快，能定性，但对实际开销的来龙去脉覆盖有限。”

        （她停顿片刻，翻到缝合包那一页。）

        “第二，先核执行痕迹：查调拨记录、领用凭证、手术登记，一路追到仓库。工作量大一些，但能把那两成差额落在实物上——是真用了、调了，还是根本没发生。”

        （凯尔希抬眼看向你，把两支笔分别搁在两个方案旁。）

        “一个省时，一个扎实。博士，走哪条？”
        """, "核编制依据", "核执行痕迹")]
    [InlineData("""
        （凯尔希将文件夹搁回桌面，双手交叉抵在桌沿，目光在你的方向停留片刻。窗外远处的引擎声隐约传来，办公室里只有翻动纸张的轻响。）

        “两种方向。第一，留在办公室做纵向核对——调出近三个季度的同款预算记录，逐条对比数字变更和非文字说明，先找规律再定点深挖。工作量集中，但不会惊动其他部门。”

        （她移开一只手，用指节敲了敲那份文件夹封面）

        “第二，直接调仓储终端的电子台账，核对碳纤维夹板逐日出库流水和押运签核人。这条路更快逼近真相，但涉及一线工作人员，可能需要你出面协调部门权限。”

        “你选哪条，还是两条并行但由我分头推进？”
        """, "留在办公室做纵向核对", "调仓储终端的电子台账")]
    public async Task ArchivedLiveRepliesAreParsedWithTheirOriginalNarrationAndQuotationMarks(
        string reply, string first, string second)
    {
        var options = await SuggestedReplyPostProcessor.EnsureAsync(
            reply, new[] { "哪条", "根本没发生" }, new AiSettings(), CancellationToken.None,
            allowModelFallback: false, context: new SuggestedReplyContext("博士"));

        Assert.Equal(new[] { first, second }, options);
    }

    [Theory]
    [InlineData("阿米娅，你要先查日志还是先重启服务？", "博士", false)]
    [InlineData("“博士，你要先查日志还是先重启服务？”", "博士", true)]
    [InlineData("阿米娅，你要先查日志还是先重启服务？", "你扮演阿米娅", true)]
    [InlineData("那么，你要先查日志还是先重启服务？", "博士", true)]
    [InlineData("凯尔希问道：要不要换班？", "博士", false)]
    [InlineData("你觉得她是否已经准备好了？", "博士", true)]
    [InlineData("阿米娅放下文件，问你：“要不要先休息一下？”", "博士", true)]
    public async Task OnlyQuestionsAddressedToThePlayerProduceDirections(string reply, string identity, bool expected)
    {
        var options = await SuggestedReplyPostProcessor.EnsureAsync(
            reply, new[] { "查日志", "重启服务" }, new AiSettings(), CancellationToken.None,
            allowModelFallback: false, context: new SuggestedReplyContext(identity));

        Assert.Equal(expected, options.Count >= 2);
    }

    [Theory]
    [InlineData("你想先查日志还是先重启服务？刚才的问题不用回答。")]
    [InlineData("你的判断很准确，阿米娅继续整理文件。")]
    [InlineData("我想知道她要不要换班，稍后我去问她。")]
    public async Task WithdrawnAndReportedRequestsProduceNoDirections(string reply)
    {
        var options = await SuggestedReplyPostProcessor.EnsureAsync(
            reply, Array.Empty<string>(), new AiSettings(), CancellationToken.None, allowModelFallback: false);

        Assert.Empty(options);
    }

    [Fact]
    public async Task ANewChoiceReplacesThePreviousListAcrossTurns()
    {
        var settings = new AiSettings();
        var first = await SuggestedReplyPostProcessor.EnsureAsync(
            "你可以选择：\n1. 先检查日志\n2. 先重启服务", Array.Empty<string>(), settings,
            CancellationToken.None, allowModelFallback: false);
        Assert.Equal(new[] { "检查日志", "重启服务" }, first);

        var second = await SuggestedReplyPostProcessor.EnsureAsync(
            "刚才你选了先检查日志。现在你要先检查电路还是先联系工程部？",
            first, settings, CancellationToken.None, allowModelFallback: false,
            context: new SuggestedReplyContext("博士", "先检查日志"));
        Assert.Equal(new[] { "检查电路", "联系工程部" }, second);

        var final = await SuggestedReplyPostProcessor.EnsureAsync(
            "阿米娅联系了工程部，并继续整理记录。", second, settings, CancellationToken.None,
            allowModelFallback: false, context: new SuggestedReplyContext("博士", "先联系工程部"));
        Assert.Empty(final);
    }

    [Fact]
    public async Task AnsweredEarlierChoiceCannotSupplyMarkersForANewOpenQuestion()
    {
        var options = await SuggestedReplyPostProcessor.EnsureAsync(
            "刚才问过你想先喝茶还是先吃点心？你已选了喝茶。现在你认为设备故障的原因是什么？",
            new[] { "先喝茶", "先吃点心" }, new AiSettings(), CancellationToken.None,
            allowModelFallback: false, context: new SuggestedReplyContext("博士", "先喝茶"));

        Assert.Equal(new[] { "先了解细节", "再说明一下" }, options);
    }

    [Fact]
    public async Task OpenFollowupThatStillRefersToTheChoiceMayKeepItsMarkers()
    {
        var options = await SuggestedReplyPostProcessor.EnsureAsync(
            "你想先喝茶还是先吃点心？这两个选择，你更偏向哪一个？",
            new[] { "先喝茶", "先吃点心" }, new AiSettings(), CancellationToken.None,
            allowModelFallback: false, context: new SuggestedReplyContext("博士", "我还没想好"));

        Assert.Equal(new[] { "先喝茶", "先吃点心" }, options);
    }

    [Fact]
    public async Task FactualQuestionDoesNotInventBinaryPlansOrConsent()
    {
        var options = await SuggestedReplyPostProcessor.EnsureAsync(
            "你是否已经看过原始记录？", Array.Empty<string>(), new AiSettings(), CancellationToken.None,
            allowModelFallback: false);

        Assert.Equal(new[] { "先了解细节", "再说明一下" }, options);
    }

    [Theory]
    [InlineData("{\"options\":[]}", true)]
    [InlineData("{not-json}", false)]
    [InlineData("{\"options\":[\"再说明一下\"]}", false)]
    [InlineData("{\"options\":[null, 3]}", false)]
    [InlineData("{\"options\":[\"哪条\",\"哪个\"]}", false)]
    public void ValidEmptyModelDecisionIsDistinctFromFailure(string raw, bool validEmpty)
    {
        var parsed = SuggestedReplyPostProcessor.ParseGeneratedOptions(raw);
        if (validEmpty) Assert.Empty(Assert.IsAssignableFrom<IReadOnlyList<string>>(parsed));
        else Assert.Null(parsed);
    }

    [Theory]
    [InlineData("{\"options\":[]}", 0, false)]
    [InlineData("{not-json}", 0, false)]
    [InlineData("{\"options\":[\"再说明一下\"]}", 0, false)]
    [InlineData("{\"options\":[]}", 0, true)]
    [InlineData("{\"options\":[\"说明判断\",\"先核实依据\"]}", 2, true)]
    public async Task ModelEmptyDecisionSurvivesWhileFailuresUseFallback(
        string modelOutput, int expectedCount, bool useLiveReply)
    {
        var settings = new AiSettings
        {
            ApiBaseUrl = "https://example.com/v1",
            ApiKey = "offline-test-placeholder",
            ChatModel = "offline-test-model"
        };
        var fake = new FakeChatService(modelOutput);
        var reply = useLiveReply ? """
            （凯尔希将手里的报告翻到最后一页，指尖在折角处轻压了一下，目光平静地看向你。）
            “支出项大多接近预期，但药品采购条目有七处偏离。你的判断是什么？”

            （她将报表推向你这边，纸张在光滑的桌面滑过一小段距离，杯中的水微微晃动。）
            """ : "你愿意现在一起去吗？";
        var logger = new CapturingLogger();
        var provider = ChatKernelProvider.Shared;
        var flags = BindingFlags.NonPublic | BindingFlags.Instance;
        var fields = new[] { "_signature", "_kernel", "_chatService" }
            .Select(name => typeof(ChatKernelProvider).GetField(name, flags)!).ToArray();
        var saved = fields.Select(field => field.GetValue(provider)).ToArray();
        try
        {
            fields[0].SetValue(provider, ChatKernelProvider.BuildSignature(settings));
            fields[1].SetValue(provider, new Kernel());
            fields[2].SetValue(provider, fake);
            var options = await SuggestedReplyPostProcessor.EnsureAsync(
                reply, Array.Empty<string>(), settings, CancellationToken.None, logger,
                context: new SuggestedReplyContext("博士", "先完成核对"));

            Assert.True(SuggestedReplyPostProcessor.HasUserResponseObligation(reply));
            Assert.Equal(expectedCount, options.Count);
            if (useLiveReply && expectedCount == 2)
                Assert.Equal(new[] { "说明判断", "先核实依据" }, options);
            var expectedCalls = modelOutput is "{\"options\":[\"再说明一下\"]}" or "{not-json}" ? 2 : 1;
            if (expectedCount == 0)
                Assert.Contains(logger.Messages, item => item.Contains(
                    expectedCalls == 2 ? "source=model-repair-unavailable" : "source=model-empty", StringComparison.Ordinal));
            Assert.Equal(expectedCalls, fake.Calls);
            Assert.Contains("用户身份：博士", fake.Input);
            Assert.Contains("最近用户输入：先完成核对", fake.Input);

            await SuggestedReplyPostProcessor.EnsureAsync(
                "你愿意现在一起去吗？", Array.Empty<string>(), settings, CancellationToken.None,
                allowModelFallback: false);
            Assert.Equal(expectedCalls, fake.Calls);
        }
        finally
        {
            for (var index = 0; index < fields.Length; index++) fields[index].SetValue(provider, saved[index]);
        }
    }

    [Fact]
    public async Task FirstLiveJudgmentRequestWithoutQuestionMarkGetsDirections()
    {
        const string reply = """
            （凯尔希的视线从表格上抬起，指尖轻点在一处反复涂改过的数字旁，语气平淡。）

            “我这边初步比对完成，器械科报上来的灭菌耗材单价偏高，与上月采购清单差了大约一成。你先看完，说说你的判断。”

            （她将报告往你那边推了推，目光仍留在那份文件上，没有催促的意思。）
            """;
        var options = await SuggestedReplyPostProcessor.EnsureAsync(
            reply, Array.Empty<string>(), new AiSettings(), CancellationToken.None,
            allowModelFallback: false, context: new SuggestedReplyContext("博士",
                "现在上午 10:00，我们两人在办公室核对预算。看完请问我对报告的判断。"));

        Assert.Equal(new[] { "说明判断", "先核实依据" }, options);
    }

    [Fact]
    public async Task FirstLiveConfirmationPrefixIsNotAnotherRoleName()
    {
        const string reply = """
            （凯尔希将报告摊平，指腹点住一列数字，声音没有起伏。）

            “耗材这栏，器械科报的单价是每件九块二，上月实际成交单价是八块四。差异约一成，不是误差量级，更像口径或来源有出入。”

            “这栏备注写的是‘含灭菌损耗摊算’，可上月的同项支出并没有这个名目。要么他们改了核算口径，要么把别的费用塞进了这一栏。”

            “你先确认一下：你想按这个疑点去追口径，还是先把报告中其他类似差异也标出来，等会一并处理？”
            """;
        var options = await SuggestedReplyPostProcessor.EnsureAsync(
            reply, new[] { "追查核算口径", "标记其他类似差异" }, new AiSettings(), CancellationToken.None,
            allowModelFallback: false, context: new SuggestedReplyContext("博士",
                "明天下午才开会，现在别推进时间，也不要叫上阿米娅。先向我说明一处预算疑点。"));

        Assert.Equal(new[] { "追查核算口径", "标记其他类似差异" }, options);
    }

    [Fact]
    public async Task FirstLiveNumberedDirectionsHonorTheUsersExplicitChoiceRequest()
    {
        const string reply = """
            （凯尔希从桌角拿起那叠原始单据，翻到折角的一页，目光在你与文件之间扫过，办公室的门已关上，室内只剩纸张翻动的声响。）

            “第一种方向，沿单据反向核对：把出入库记录、签批单、报销申请三个环节逐笔对应，专查器械科负责人在结算栏上的签名是否与报销流程一致。这能确认拆单和加价到底由谁经手，耗时中等，但链条完整。”

            “第二种方向，换口径比对：以你这边的月度消耗计划为基准，反向测算灭菌损耗的实际占比，与报告摊入的‘损耗摊算’是否吻合。这更快，能先判断疑点是核算水分，还是真实存在跨月调节的空间，但定位不了具体经手人。”

            （她将两种方向都写在同一张纸的末尾，推到你面前，收回笔。）

            “我建议先选一种作为主轴，等结果出来再看是否需要补另一种。”
            """;
        var options = await SuggestedReplyPostProcessor.EnsureAsync(
            reply, Array.Empty<string>(), new AiSettings(), CancellationToken.None,
            allowModelFallback: false, context: new SuggestedReplyContext("博士",
                "现在仍在办公室。不要回忆旧安排，请给我两种继续核对预算的方向，由我来选。"));

        Assert.Equal(new[] { "沿单据反向核对", "换口径比对" }, options);
    }

    [Theory]
    [InlineData("继续整理报告。")]
    [InlineData("不用让我选，继续整理报告。")]
    public async Task ADescriptiveListWithoutAUserChoiceRequestDoesNotCreateAnObligation(string userMessage)
    {
        var options = await SuggestedReplyPostProcessor.EnsureAsync(
            "第一种方向，沿单据反向核对。\n第二种方向，换口径比对。",
            Array.Empty<string>(), new AiSettings(), CancellationToken.None,
            allowModelFallback: false, context: new SuggestedReplyContext("博士", userMessage));

        Assert.Empty(options);
    }

    [Fact]
    public async Task LiveConclusionRequestGetsJudgmentDirections()
    {
        const string reply = """
            （凯尔希坐在办公桌后，面前摊着几份报表，听见你的声音后目光从纸面移到你的脸上。她抬了抬下巴，示意你坐到对面那把空着的椅子。）

            “预算表和上次的医疗耗材采购计划都在桌上，第三页开始是支出明细。”

            （她将一份装订整齐的文件推到你面前，指尖在关键行目上轻轻划过。）

            “我核过两遍，问题集中在设备维护费和耗材单价这两栏，你先按自己的判断看，看完说说你的结论。”
            """;
        var options = await SuggestedReplyPostProcessor.EnsureAsync(
            reply, Array.Empty<string>(), new AiSettings(), CancellationToken.None,
            allowModelFallback: false, context: new SuggestedReplyContext("博士",
                "现在上午 10:00，我们两人在办公室核对预算。看完请问我对报告的判断。"));

        Assert.Equal(new[] { "说明判断", "先核实依据" }, options);
    }

    [Fact]
    public async Task LiveDirectQuestionInsideNarrationKeepsItsDirections()
    {
        const string reply = """
            （凯尔希将显示屏往你的方向转了转，指尖落在其中一行标红的数字上，纸张边缘带着翻过多次的褶皱。）

            "看这处——第三季度7月17日，快速检测试剂采购。数量没有变化，但结算单价超出框架协议价12%。对应发票和入库单都在，差额部分写的是‘运输条件特殊调整’。"

            “问题在于，按采购流程，这种调整应当提前报批。我翻遍申请记录也没有找到对应审批。我不下定论说程序有问题，但至少这是一处需要说明的疑点。”

            （她收回手，靠着椅背，视线仍停在报表上。“你打算顺着发票联系供应商核实，还是先把说明补上、等会议时再解释？”）
            """;
        var options = await SuggestedReplyPostProcessor.EnsureAsync(
            reply, new[] { "联系供应商核实", "先准备说明" }, new AiSettings(), CancellationToken.None,
            allowModelFallback: false, context: new SuggestedReplyContext("博士",
                "明天下午才开会，现在别推进时间，也不要叫上阿米娅。先向我说明一处预算疑点。"));

        Assert.Equal(new[] { "联系供应商核实", "先准备说明" }, options);
    }

    [Fact]
    public async Task LiveConfirmationWithoutQuestionMarkKeepsItsDirections()
    {
        const string reply = """
            （阿米娅低头将凯尔希推来的预算表与自己面前的地图对照片刻，指尖沿着西区路线的红线划过，随即抬起头，目光在凯尔希和你之间来回确认了一下）

            “凯尔希医生的提议很及时。物资清单上的几个医疗补给节点，确实与我规划的巡逻路线有重叠。”

            （她起身走到墙边，将地图上的三处标注逐一指出来）

            “比如西区的三号检查站、南区的临时补给点，还有东侧的仓储区入口——这三个位置都在第一、二轮路线的必经节点上。如果物资能先行集中到这里，由巡逻队顺带完成分配，会节省不少人力和运输时间。”

            （阿米娅回过身，声音平稳而清晰，带着工作时的认真语气）

            “今天的规划是三条路线：第一轮从西区出发，检查废弃厂房和社区联络站；第二轮转南区市场，重点核查昨天的源石活性异常区域；第三轮覆盖东侧仓储区。考虑监测波动，我建议第一轮优先确认西区，那里的读数在清晨又往上走了一点。”

            （她重新坐回桌边，将地图完全转向你，温水杯的杯沿正对着你的手边）

            “博士，路线和物资对接的安排我已整理成大致方案。您先看看是否有需要调整的地方；如果没有冲突，我们就可以按这个顺序开始。”
            """;
        var options = await SuggestedReplyPostProcessor.EnsureAsync(
            reply, new[] { "先检查调整项", "补充意见" }, new AiSettings(), CancellationToken.None,
            allowModelFallback: false, context: new SuggestedReplyContext("博士",
                "（坐下翻开任务地图）请在场的凯尔希和阿米娅各自说明任务安排。"));

        Assert.Equal(new[] { "先检查调整项", "补充意见" }, options);
    }

    [Fact]
    public async Task VerifiedGiveMeAJudgmentRequestGetsDirections()
    {
        const string reply = """
            （凯尔希将两份报表并排摊在桌面，指尖划过表格中段的一排数字，在第十一行停住。）

            “这份报告的整体框架没什么问题。第七页之前列出的支出项与实际账目基本对得上。”

            （她将第三页翻折起来，递到你面前，钢笔在附注栏的某处画了个圈。）

            “有出入的是医疗耗材这一项，涨幅超出上月同期百分之八。第三页的人员培训支出又压得过低——两处放在一起，不合常理。”

            “你核对完这页的同期数据后，给我一个判断。我认为是录入口径的前后不一致，而不是实际支出的变化。”
            """;
        var options = await SuggestedReplyPostProcessor.EnsureAsync(
            reply, Array.Empty<string>(), new AiSettings(), CancellationToken.None,
            allowModelFallback: false, context: new SuggestedReplyContext("博士",
                "现在上午 10:00，我们两人在办公室核对预算。看完请问我对报告的判断。"));

        Assert.Equal(new[] { "说明判断", "先核实依据" }, options);
    }

    [Fact]
    public async Task LiveFundsApprovalReceivesNeutralDirections()
    {
        const string reply = """
            （凯尔希跟在博士身旁，走出会议室。走廊里的晨光被门框切成长条，落在地面上。她手里捏着那叠账目文件，指尖轻轻压了压纸角。）

            “早会上的几个变动已经记录在案。西南区块巡逻加密后的医疗点排布，我刚才对照过阿米娅的轮换表，与路线没有冲突。”

            （走到办公室门前，凯尔希推开门，先一步把文件放到桌上。办公桌上的台灯还亮着，昨晚摊开的预算表原封未动。）

            “物资缺口会随今天的补给车一并解决，这是落实了的事。但有一笔账目需要你过目——增购这批医疗物资的费用，不在本月常规预算内，得从备用额度里划。”

            （她拉开椅子坐下，翻开文件抽出其中一页，推到你面前。纸张上头粘着一张手写便签，记着金额和用途。）

            “回办公室正好核一下这笔数。你是先看物资清单，还是直接确认划款？”
            """;
        var options = await SuggestedReplyPostProcessor.EnsureAsync(
            reply, new[] { "看物资清单", "确认划款" }, new AiSettings(), CancellationToken.None,
            allowModelFallback: false, context: new SuggestedReplyContext("博士",
                "（早会正式结束，阿米娅离开会议室，博士和凯尔希回办公室。）"));

        Assert.Equal(new[] { "再想想", "先确认情况" }, options);
    }

    [Fact]
    public async Task LiveYouDecideRequestReceivesNeutralDirections()
    {
        const string reply = """
            （办公室门被轻轻叩了两下。阿米娅推门进来，手里多了一份刚打印的表格，边角还带着新墨水的温度。）

            “不好意思，刚去后勤确认了装车时间。补给车定在上午十点出发，医疗物资的缺口已经并进调配单——凯尔希医生刚才提的那笔划款，财务那边需要博士的签字才能走备用额度。”

            （她走到办公桌边，把那张表格放在凯尔希推来的文件旁。纸上列着物资明细的编号，正好与便签上的金额对应。）

            “如果先看物资清单，我这里还有一份随车物品核对的简表，和凯尔希医生的账目能对上；直接划款的话，表格最下方已经有填好的支取栏，就差您一个签名了。您定。”
            """;
        var options = await SuggestedReplyPostProcessor.EnsureAsync(
            reply, Array.Empty<string>(), new AiSettings(), CancellationToken.None,
            allowModelFallback: false, context: new SuggestedReplyContext("博士",
                "（早会正式结束，阿米娅离开会议室，博士和凯尔希回办公室。）"));

        Assert.Equal(new[] { "再想想", "先确认情况" }, options);
    }

    [Theory]
    [InlineData("划款")]
    [InlineData("汇款")]
    [InlineData("拨款")]
    [InlineData("打款")]
    public async Task FinancialCommitmentSynonymsCannotBeSuggestedAsApproval(string action)
    {
        var options = await SuggestedReplyPostProcessor.EnsureAsync(
            $"你是先看物资清单，还是直接确认{action}？", new[] { "看物资清单", $"确认{action}" },
            new AiSettings(), CancellationToken.None, allowModelFallback: false);

        Assert.Equal(new[] { "再想想", "先确认情况" }, options);
    }

    [Theory]
    [InlineData("不用给我一个判断，继续归档。")]
    [InlineData("你的结论很清楚，继续归档。")]
    [InlineData("您定的时间已经记录好了。")]
    public async Task NegatedRequestsAndCompletedDecisionsStayEmpty(string reply)
    {
        var options = await SuggestedReplyPostProcessor.EnsureAsync(
            reply, Array.Empty<string>(), new AiSettings(), CancellationToken.None, allowModelFallback: false);

        Assert.Empty(options);
    }

    [Fact]
    public async Task VerifiedPlayerNamedChoiceRequestKeepsDirections()
    {
        const string reply = """
            （凯尔希将标注过的第三页报表移到阿米娅放下的行动文件旁，目光在两人之间平稳扫过。）

            “阿米娅的核对范围我同意。但为了不牵动全部门预算，我建议先只锁定‘医疗耗材’与‘手术专项’交叉的那部分单据，近三个月逐笔对照。”

            （她从抽屉里取出一张便笺，钢笔在纸上写下几行字，推到你面前。）

            “这份核对表我已经按旧口径草拟好，包含五月下旬那批止血材料的入库批次和领用记录。博士可以决定现在发给财务，还是留到明天会前再确认。”
            """;
        var options = await SuggestedReplyPostProcessor.EnsureAsync(
            reply, new[] { "现在发给财务", "明天会前再确认" }, new AiSettings(), CancellationToken.None,
            allowModelFallback: false, context: new SuggestedReplyContext("博士",
                "（阿米娅抱着行动文件走进来，已经坐下。）凯尔希、阿米娅，请你们各自说明当前的问题。"));

        Assert.Equal(new[] { "现在发给财务", "明天会前再确认" }, options);
    }

    [Fact]
    public async Task VerifiedNumberedRoutesAreNotReplacedByPaymentWordsInExplanations()
    {
        const string reply = """
            （凯尔希将流水副本与报表并排摆在你面前，笔尖悬在表格边缘没有落下。）

            “两个方向。第一，往上游查：调取这台麻醉机的维修保养合同，核对付款条款与本次出账金额是否完全一致，重点看‘其他业务支出’这个科目是不是合同约定的付款方式。”

            “第二，往横向查：不单独追这一笔，而是把本月所有挂在该项目下的支出拉一份清单，看这类笼统归类是孤例还是成体系的习惯。”

            “前者验证单笔业务是否真实，后者判断整个科目的可靠性。两条路用的时间差不多，都能在明天开会前出结果。”

            （她将钢笔搁在便笺一侧，等你选定方向。）
            """;
        var options = await SuggestedReplyPostProcessor.EnsureAsync(
            reply, Array.Empty<string>(), new AiSettings(), CancellationToken.None,
            allowModelFallback: false, context: new SuggestedReplyContext("博士",
                "现在仍在办公室。不要回忆旧安排，请给我两种继续核对预算的方向，由我来选。"));

        Assert.Equal(new[] { "往上游查", "往横向查" }, options);
    }

    [Theory]
    [InlineData("阿米娅可以决定现在发给财务，还是留到明天会前再确认。")]
    [InlineData("博士已经决定现在发给财务，之后再检查其他项目。")]
    [InlineData("（阿米娅翻开名单。“我想先确认一下终版人员名单，再决定要不要把额度调整过来。”）")]
    [InlineData("第一，往上游查：重点看这个科目是不是合同约定的付款方式。\n第二，往横向查：看其他记录。")]
    public async Task OtherPeoplesChoicesAndIndirectQuestionsAreNotPlayerRequests(string reply)
    {
        var options = await SuggestedReplyPostProcessor.EnsureAsync(
            reply, new[] { "先确认", "先检查" }, new AiSettings(), CancellationToken.None,
            allowModelFallback: false, context: new SuggestedReplyContext("博士", "继续整理记录。"));

        Assert.Empty(options);
    }

    private sealed class FakeChatService(string output) : IChatCompletionService
    {
        public int Calls { get; private set; }
        public string Input { get; private set; } = string.Empty;
        public IReadOnlyDictionary<string, object?> Attributes { get; } = new Dictionary<string, object?>();
        public Task<IReadOnlyList<ChatMessageContent>> GetChatMessageContentsAsync(
            ChatHistory chatHistory, PromptExecutionSettings? executionSettings = null,
            Kernel? kernel = null, CancellationToken cancellationToken = default)
        {
            Calls++;
            Input = chatHistory.Last().Content ?? string.Empty;
            return Task.FromResult<IReadOnlyList<ChatMessageContent>>([new(AuthorRole.Assistant, output)]);
        }

        public IAsyncEnumerable<StreamingChatMessageContent> GetStreamingChatMessageContentsAsync(
            ChatHistory chatHistory, PromptExecutionSettings? executionSettings = null,
            Kernel? kernel = null, CancellationToken cancellationToken = default) => throw new NotSupportedException();
    }

    private sealed class CapturingLogger : ILogger
    {
        public List<string> Messages { get; } = new();

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => true;
        public void Log<TState>(
            LogLevel logLevel,
            EventId eventId,
            TState state,
            Exception? exception,
            Func<TState, Exception?, string> formatter) =>
            Messages.Add(formatter(state, exception));
    }
}

[CollectionDefinition("Suggested reply model runtime", DisableParallelization = true)]
public class SuggestedReplyModelRuntimeCollection;
