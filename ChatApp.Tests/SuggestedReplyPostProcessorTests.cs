using ChatApp.AI.SemanticKernel;
using ChatApp.Core.Settings;
using Microsoft.Extensions.Logging;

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
        var markerLogger = new CapturingLogger();
        await SuggestedReplyPostProcessor.EnsureAsync(
            "你想选哪个？",
            new[] { "先查日志", "先重启服务" },
            new AiSettings(),
            CancellationToken.None,
            markerLogger);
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
