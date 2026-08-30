using ChatApp.AI.SemanticKernel;
using ChatApp.Core.Services;
using ChatApp.Core.Settings;
using ChatApp.Infrastructure.Data;
using ChatApp.Infrastructure.Repositories;
using ChatApp.Infrastructure.VectorStore;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace ChatApp.Tests;

public class MemoryWorkPlanningTests
{
    [Fact]
    public async Task NoDueBatchSkipsSummaryKernelConstruction()
    {
        var path = Path.Combine(Path.GetTempPath(), $"chatapp-memory-plan-{Guid.NewGuid():N}.db");
        try
        {
            var factory = new TestDbContextFactory(path);
            await using (var db = await factory.CreateDbContextAsync())
                await db.Database.EnsureCreatedAsync();

            // Invalid endpoint makes any attempt to build the chat runtime throw.
            var settings = new AiSettings
            {
                ApiBaseUrl = "http://127.0.0.1/v1",
                ApiKey = $"test-key-{Guid.NewGuid():N}",
                ChatModel = $"test-model-{Guid.NewGuid():N}",
                EnableLongTermMemory = false
            };
            var config = new FixedConfigurationService(settings);
            var vectors = new SqliteVectorStore(
                new RecordingLogger<SqliteVectorStore>(),
                $"Data Source={path};Pooling=False");
            var history = new ChatHistoryService(factory, new RecordingLogger<ChatHistoryService>());
            var memoryLogger = new RecordingLogger<MemoryService>();
            var memory = new MemoryService(
                factory,
                new ZeroEmbeddingService(),
                vectors,
                history,
                config,
                memoryLogger);

            var conversation = await history.CreateConversationAsync(1, "无批次对话");

            await memory.ProcessConversationAsync(conversation.Id);

            Assert.DoesNotContain(
                memoryLogger.Entries,
                entry => entry.Message.Contains("Memory summarizer is unavailable", StringComparison.Ordinal));
        }
        finally
        {
            if (File.Exists(path)) File.Delete(path);
        }
    }

    private sealed class FixedConfigurationService(AiSettings settings) : IConfigurationService
    {
        public Task<AiSettings> LoadAsync(CancellationToken ct = default) => Task.FromResult(settings);
        public Task SaveAsync(AiSettings value, CancellationToken ct = default) => Task.CompletedTask;
        public Task<bool> IsConfiguredAsync(CancellationToken ct = default) => Task.FromResult(true);
    }

    private sealed class ZeroEmbeddingService : IEmbeddingService
    {
        public Task<float[]> EmbedAsync(string text, CancellationToken ct = default) =>
            Task.FromResult(new[] { 0.5f, 0.5f });

        public Task<IReadOnlyList<float[]>> EmbedBatchAsync(IReadOnlyList<string> texts, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<float[]>>(texts.Select(_ => new[] { 0.5f, 0.5f }).ToArray());
    }

    private sealed record LogEntry(LogLevel Level, string Message);

    private sealed class RecordingLogger<T> : ILogger<T>
    {
        public List<LogEntry> Entries { get; } = new();

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => true;
        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) =>
            Entries.Add(new LogEntry(logLevel, formatter(state, exception)));
    }

    private sealed class TestDbContextFactory(string path) : IDbContextFactory<AppDbContext>
    {
        private readonly DbContextOptions<AppDbContext> _options =
            new DbContextOptionsBuilder<AppDbContext>()
                .UseSqlite($"Data Source={path};Pooling=False")
                .Options;

        public AppDbContext CreateDbContext() => new(_options);
        public Task<AppDbContext> CreateDbContextAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(CreateDbContext());
    }
}
