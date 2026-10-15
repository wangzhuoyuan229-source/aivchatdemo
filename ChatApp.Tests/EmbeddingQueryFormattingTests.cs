using System.Reflection;
using ChatApp.AI.SemanticKernel;
using ChatApp.Core.Services;
using ChatApp.Core.Settings;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.SemanticKernel;

namespace ChatApp.Tests;

public sealed class EmbeddingQueryFormattingTests
{
    private const string Instruction =
        "Instruct: Given a search query, retrieve relevant passages that answer the query\nQuery: ";

    [Theory]
    [InlineData("Qwen/Qwen3-Embedding-0.6B")]
    [InlineData("Qwen/Qwen3-Embedding-4B")]
    [InlineData("Qwen3-Embedding-8B")]
    [InlineData("Pro/Qwen/Qwen3-Embedding-4B")]
    public async Task QwenQueriesUseInstructionsButDocumentInputsAndTheirCacheRemainSeparate(string model)
    {
        var generator = new RecordingGenerator();
        var service = CreateService(model, generator);
        const string text = "维护器材由谁保管？";

        var document = await service.EmbedAsync(text);
        var query = await service.EmbedQueryAsync(text);
        var cachedQuery = await service.EmbedQueryAsync(text);
        var cachedDocument = await service.EmbedAsync(text);
        await service.EmbedBatchAsync(["资料正文甲", "资料正文乙"]);

        Assert.Equal(new[] { text, Instruction + text, "资料正文甲", "资料正文乙" }, generator.Inputs);
        Assert.NotEqual(document, query);
        Assert.Equal(query, cachedQuery);
        Assert.Equal(document, cachedDocument);
    }

    [Theory]
    [InlineData("BAAI/bge-m3")]
    [InlineData("text-embedding-3-small")]
    [InlineData("Qwen/text-embedding-v4")]
    public async Task OtherModelsKeepTheOriginalQueryAndShareTheExistingTextCache(string model)
    {
        var generator = new RecordingGenerator();
        var service = CreateService(model, generator);
        const string text = "  已确认的任务进度  ";

        var query = await service.EmbedQueryAsync(text);
        var document = await service.EmbedAsync(text);

        Assert.Equal(new[] { text }, generator.Inputs);
        Assert.Equal(query, document);
    }

    [Fact]
    public async Task QueryCancellationReachesTheGeneratorAndDoesNotRetry()
    {
        var generator = new RecordingGenerator(waitForCancellation: true);
        var service = CreateService("Qwen/Qwen3-Embedding-4B", generator);
        using var cts = new CancellationTokenSource();

        var pending = service.EmbedQueryAsync("查询", cts.Token);
        await generator.Started.Task.WaitAsync(TimeSpan.FromSeconds(5));
        cts.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => pending);
        await generator.Canceled.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Single(generator.Inputs);
        Assert.True(generator.LastToken.IsCancellationRequested);
    }

    [Fact]
    public async Task ExistingImplementationsReceiveOriginalQueryAndCancellationTokenThroughDefaultMethod()
    {
        var legacy = new LegacyEmbedding();
        IEmbeddingService service = legacy;
        using var cts = new CancellationTokenSource();

        Assert.Equal(new[] { 1f }, await service.EmbedQueryAsync("旧实现查询", cts.Token));

        Assert.Equal("旧实现查询", legacy.LastText);
        Assert.Equal(cts.Token, legacy.LastToken);
    }

    private static OpenAIEmbeddingService CreateService(string model, RecordingGenerator generator)
    {
        var settings = new AiSettings { ApiKey = "test-key", ChatModel = "test-chat", EmbeddingModel = model };
        var service = new OpenAIEmbeddingService(new FixedConfiguration(settings),
            NullLogger<OpenAIEmbeddingService>.Instance);
        // Exercise the production batching/cache path without making a network
        // request. Each test owns its instance; no shared runtime is modified.
        var type = typeof(OpenAIEmbeddingService);
        var flags = BindingFlags.NonPublic | BindingFlags.Instance;
        type.GetField("_cachedKernel", flags)!.SetValue(service, new Kernel());
        type.GetField("_cachedService", flags)!.SetValue(service, generator);
        var signature = type.GetMethod("BuildRuntimeSignature", BindingFlags.NonPublic | BindingFlags.Static)!
            .Invoke(null, [settings]);
        type.GetField("_runtimeSignature", flags)!.SetValue(service, signature);
        return service;
    }

    private sealed class RecordingGenerator(bool waitForCancellation = false) : IEmbeddingGenerator<string, Embedding<float>>
    {
        public List<string> Inputs { get; } = [];
        public CancellationToken LastToken { get; private set; }
        public TaskCompletionSource Started { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource Canceled { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public async Task<GeneratedEmbeddings<Embedding<float>>> GenerateAsync(IEnumerable<string> values,
            EmbeddingGenerationOptions? options = null, CancellationToken cancellationToken = default)
        {
            var batch = values.ToList();
            Inputs.AddRange(batch);
            LastToken = cancellationToken;
            Started.TrySetResult();
            if (waitForCancellation)
            {
                try { await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken); }
                catch (OperationCanceledException) { Canceled.TrySetResult(); throw; }
            }
            return new GeneratedEmbeddings<Embedding<float>>(batch.Select(_ =>
                new Embedding<float>(new[] { (float)Inputs.Count, 1f })));
        }
        public object? GetService(Type serviceType, object? serviceKey = null) =>
            serviceKey is null && serviceType.IsInstanceOfType(this) ? this : null;
        public void Dispose() { }
    }

    private sealed class FixedConfiguration(AiSettings settings) : IConfigurationService
    {
        public Task<AiSettings> LoadAsync(CancellationToken ct = default)
        {
            ct.ThrowIfCancellationRequested();
            return Task.FromResult(settings);
        }
        public Task SaveAsync(AiSettings settings, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<bool> IsConfiguredAsync(CancellationToken ct = default) => Task.FromResult(true);
    }

    private sealed class LegacyEmbedding : IEmbeddingService
    {
        public string? LastText { get; private set; }
        public CancellationToken LastToken { get; private set; }
        public Task<float[]> EmbedAsync(string text, CancellationToken ct = default)
        {
            LastText = text;
            LastToken = ct;
            return Task.FromResult(new[] { 1f });
        }
        public Task<IReadOnlyList<float[]>> EmbedBatchAsync(IReadOnlyList<string> texts, CancellationToken ct = default) =>
            throw new NotSupportedException();
    }
}
