using ChatApp.AI.SemanticKernel;
using ChatApp.Core.Settings;

namespace ChatApp.Tests;

public class SuggestedReplyPostProcessorTests
{
    [Fact]
    public async Task ModelMarkersAlwaysWin()
    {
        var options = await SuggestedReplyPostProcessor.EnsureAsync(
            "你想选哪个？",
            new[] { "先查日志", "先重启服务" },
            new AiSettings(),
            CancellationToken.None);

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

    [Fact]
    public void NumberedOptionsAreExtracted()
    {
        var options = SuggestedReplyPostProcessor.ExtractDeterministicOptions(
            "你可以选择：\n1. 先检查日志\n2. 先重启服务");

        Assert.Contains("检查日志", options);
        Assert.Contains("重启服务", options);
    }
}
