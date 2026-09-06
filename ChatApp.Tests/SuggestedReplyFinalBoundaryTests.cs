using ChatApp.AI.SemanticKernel;
using ChatApp.Core.Settings;

namespace ChatApp.Tests;

public sealed class SuggestedReplyFinalBoundaryTests
{
    [Theory]
    [InlineData("（她回忆起昨晚等待你或阿米娅的最后确认。）")]
    [InlineData("她不再等待你或阿米娅的最后确认。")]
    public async Task HistoricalOrCancelledJointConfirmationIgnoresHiddenCandidates(string reply)
    {
        var options = await SuggestedReplyPostProcessor.EnsureAsync(
            reply,
            ["核实当前安排", "补充调整意见"],
            new AiSettings(),
            CancellationToken.None,
            allowModelFallback: false,
            context: new SuggestedReplyContext("博士", "继续当前事务。"));

        Assert.Empty(options);
    }

    [Theory]
    [InlineData("查签字记录")]
    [InlineData("比对签核记录")]
    public async Task ReviewingSignatureRecordsDoesNotApproveThePendingFinancialRequest(string review)
    {
        var options = await SuggestedReplyPostProcessor.EnsureAsync(
            "这份采购预算需要你签字。你想怎样核对这笔申请？",
            [review, "检查申请依据"],
            new AiSettings(),
            CancellationToken.None,
            allowModelFallback: false,
            context: new SuggestedReplyContext("博士", "先核对这份申请。"));

        Assert.Equal(new[] { review, "检查申请依据" }, options);
    }
}
