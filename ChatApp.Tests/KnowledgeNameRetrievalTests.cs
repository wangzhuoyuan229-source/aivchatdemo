using ChatApp.AI.SemanticKernel;
using ChatApp.Core.Models;
using ChatApp.Core.Services;
using ChatApp.Infrastructure.Data;
using ChatApp.Infrastructure.VectorStore;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;

namespace ChatApp.Tests;

public class KnowledgeNameRetrievalTests
{
    [Theory]
    [InlineData("罗格斯负责什么？", "逻各斯负责什么？")]
    [InlineData("洛格斯负责什么？", "逻各斯负责什么？")]
    [InlineData("Logos负责什么？", "逻各斯负责什么？")]
    public async Task RetrievalNormalizesBoundNamesBeforeEmbeddingAndRetainsCanonicalSources(string input, string expected)
    {
        using var fixture = await Fixture.CreateAsync();
        var request = new KnowledgeRetrievalRequest { Query = input, AllowedGroupIds = [1] };

        var result = await fixture.Knowledge.RetrieveAsync(request);

        Assert.Equal(input, request.Query);
        Assert.Equal(expected, fixture.Embedding.LastQuery);
        Assert.Equal(KnowledgeRetrievalStatus.Found, result.Status);
        Assert.Equal("逻各斯", Assert.Single(result.NameResolution.Matches).CanonicalName);
        Assert.All(result.Hits, hit => Assert.Equal(1, hit.DocumentId));
        Assert.Equal("逻各斯档案", Assert.Single(result.Hits).DocumentTitle);
        Assert.DoesNotContain("foreign", fixture.Vectors.LastAllowedIds!);
    }

    [Fact]
    public async Task AmbiguousHomophonesRequireClarificationBeforeEmbedding()
    {
        using var fixture = await Fixture.CreateAsync();
        await using (var db = fixture.Factory.CreateDbContext())
        {
            db.KnowledgeDocuments.Add(new KnowledgeDocument { Id = 3, GroupId = 1, Title = "洛格斯", FileName = "洛格斯.md" });
            db.KnowledgeChunks.Add(new KnowledgeChunk { DocumentId = 3, ExternalId = "ambiguous", Content = "另一个独立人物。" });
            await db.SaveChangesAsync();
        }

        var result = await fixture.Knowledge.RetrieveAsync(new KnowledgeRetrievalRequest { Query = "罗格斯是谁？", AllowedGroupIds = [1] });

        Assert.Equal(KnowledgeRetrievalStatus.NoRelevantMatch, result.Status);
        Assert.Null(fixture.Embedding.LastQuery);
        Assert.Empty(result.Hits);
        var ambiguity = Assert.Single(result.NameResolution.Ambiguities);
        Assert.Contains("逻各斯", ambiguity.Candidates);
        Assert.Contains("洛格斯", ambiguity.Candidates);
        var prompt = ChatOrchestrator.BuildSystemPrompt(new Role { Name = "凯尔希" }, [], result);
        Assert.Contains("确认前不要替其选择或混用资料", prompt);
    }

    [Fact]
    public async Task ExactBoundNameWinsEvenWithHomophoneAndOtherGroupsNeverSupplyAliases()
    {
        using var fixture = await Fixture.CreateAsync();

        var exact = await fixture.Knowledge.ResolveNamesAsync([1, 2], "罗格斯是谁？");
        var unbound = await fixture.Knowledge.ResolveNamesAsync([], "罗格斯是谁？");
        var declaredAlias = await fixture.Knowledge.ResolveNamesAsync([1], "Logos是谁？");

        Assert.Equal("罗格斯是谁？", exact.Text);
        Assert.Empty(exact.Matches);
        Assert.Empty(exact.Ambiguities);
        Assert.Equal("罗格斯是谁？", unbound.Text);
        Assert.Empty(unbound.Matches);
        Assert.Equal("逻各斯是谁？", declaredAlias.Text);
    }

    [Fact]
    public async Task NameCorrectionDoesNotLowerRetrievalThresholdOrMakeModelNamesIdentityEvidence()
    {
        using var fixture = await Fixture.CreateAsync();
        fixture.Vectors.MatchScore = 0.2;

        var result = await fixture.Knowledge.RetrieveAsync(new KnowledgeRetrievalRequest
        {
            Query = "罗格斯负责什么？", AllowedGroupIds = [1], MinScore = 0.8
        });
        var evidence = await fixture.Knowledge.FindExactRoleEvidenceAsync([1], ["罗格斯"]);

        Assert.Equal("逻各斯负责什么？", fixture.Embedding.LastQuery);
        Assert.Equal(KnowledgeRetrievalStatus.NoRelevantMatch, result.Status);
        Assert.Single(result.NameResolution.Matches);
        Assert.Empty(result.Hits);
        Assert.Empty(evidence);
    }

    [Fact]
    public async Task GeneralTermsUseBoundDocumentNamesAndExplicitAliases()
    {
        using var fixture = await Fixture.CreateAsync();
        await using (var db = fixture.Factory.CreateDbContext())
        {
            db.KnowledgeDocuments.Add(new KnowledgeDocument { Id = 3, GroupId = 1, Title = "源石技艺", FileName = "源石技艺.md" });
            db.KnowledgeChunks.Add(new KnowledgeChunk { DocumentId = 3, ExternalId = "term", Content = "别称：源石术\n这是一种设定内的技术。" });
            await db.SaveChangesAsync();
        }

        Assert.Equal("源石技艺是什么？", (await fixture.Knowledge.ResolveNamesAsync([1], "原石技艺是什么？")).Text);
        Assert.Equal("源石技艺是什么？", (await fixture.Knowledge.ResolveNamesAsync([1], "源石术是什么？")).Text);
    }

    [Fact]
    public async Task ExplicitClarificationDoesNotReopenHistoricalNameAmbiguity()
    {
        using var fixture = await Fixture.CreateAsync();
        await using (var db = fixture.Factory.CreateDbContext())
        {
            db.KnowledgeDocuments.Add(new KnowledgeDocument { Id = 3, GroupId = 1, Title = "洛格斯", FileName = "洛格斯.md" });
            db.KnowledgeChunks.Add(new KnowledgeChunk { DocumentId = 3, ExternalId = "other", Content = "另一位测试人物。" });
            await db.SaveChangesAsync();
        }
        var query = "用户：罗格斯负责什么？\n角色：逻各斯还是洛格斯？\n用户：我指的是逻各斯。";
        var request = ChatOrchestrator.BuildKnowledgeRequest(new(), query, [1], "我指的是逻各斯。");

        var result = await fixture.Knowledge.RetrieveAsync(request);

        Assert.Equal("我指的是逻各斯。", request.CurrentUserText);
        Assert.Equal(KnowledgeRetrievalStatus.Found, result.Status);
        Assert.Empty(result.NameResolution.Ambiguities);
        Assert.NotNull(fixture.Embedding.LastQuery);
        Assert.NotEmpty(result.Hits);
    }

    [Fact]
    public async Task RetrievalProtectsExistingExactRoleWithoutUsingItsUnboundDocuments()
    {
        using var fixture = await Fixture.CreateAsync();
        await using (var db = fixture.Factory.CreateDbContext())
        {
            db.Roles.Add(new Role { Name = "罗格斯" });
            await db.SaveChangesAsync();
        }

        var result = await fixture.Knowledge.RetrieveAsync(new KnowledgeRetrievalRequest
        {
            Query = "罗格斯是谁？", AllowedGroupIds = [1]
        });

        Assert.Equal("罗格斯是谁？", fixture.Embedding.LastQuery);
        Assert.Empty(result.NameResolution.Matches);
        Assert.DoesNotContain(result.Hits, hit => hit.DocumentId == 2);
    }

    private sealed class Fixture : IDisposable
    {
        private readonly string path = Path.Combine(Path.GetTempPath(), $"chatapp-name-tests-{Guid.NewGuid():N}.db");
        public Factory Factory { get; }
        public Embedding Embedding { get; } = new();
        public Vectors Vectors { get; } = new();
        public KnowledgeService Knowledge { get; }

        private Fixture()
        {
            Factory = new Factory(path);
            Knowledge = new KnowledgeService(Factory, Embedding, Vectors, NullLogger<KnowledgeService>.Instance);
        }

        public static async Task<Fixture> CreateAsync()
        {
            var fixture = new Fixture();
            await using var db = fixture.Factory.CreateDbContext();
            await db.Database.EnsureCreatedAsync();
            db.KnowledgeGroups.AddRange(new KnowledgeGroup { Id = 1, Name = "绑定组" }, new KnowledgeGroup { Id = 2, Name = "其他组" });
            db.KnowledgeDocuments.AddRange(
                new KnowledgeDocument { Id = 1, GroupId = 1, Title = "逻各斯档案", FileName = "逻各斯.md" },
                new KnowledgeDocument { Id = 2, GroupId = 2, Title = "罗格斯", FileName = "罗格斯.md" });
            db.KnowledgeChunks.AddRange(
                new KnowledgeChunk { DocumentId = 1, ExternalId = "bound", Content = "【别名】Logos\n逻各斯负责情报加密。" },
                new KnowledgeChunk { DocumentId = 2, ExternalId = "foreign", Content = "其他组的独立人物。" });
            await db.SaveChangesAsync();
            return fixture;
        }

        public void Dispose()
        {
            foreach (var suffix in new[] { "", "-wal", "-shm" })
                if (File.Exists(path + suffix)) File.Delete(path + suffix);
        }
    }

    private sealed class Factory(string path) : IDbContextFactory<AppDbContext>
    {
        public AppDbContext CreateDbContext() => new(new DbContextOptionsBuilder<AppDbContext>()
            .UseSqlite($"Data Source={path};Pooling=False").Options);
        public Task<AppDbContext> CreateDbContextAsync(CancellationToken ct = default) => Task.FromResult(CreateDbContext());
    }

    private sealed class Embedding : IEmbeddingService
    {
        public string? LastQuery { get; private set; }
        public Task<float[]> EmbedAsync(string text, CancellationToken ct = default)
        {
            LastQuery = text;
            return Task.FromResult(new[] { 1f, 0f });
        }
        public Task<IReadOnlyList<float[]>> EmbedBatchAsync(IReadOnlyList<string> texts, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<float[]>>(texts.Select(_ => new[] { 1f, 0f }).ToList());
    }

    private sealed class Vectors : IVectorStore
    {
        public IReadOnlySet<string>? LastAllowedIds { get; private set; }
        public double MatchScore { get; set; } = 1;
        public Task<IReadOnlyList<VectorSearchHit>> SearchAsync(float[] queryVector, string scope, int topK,
            double minScore = 0, IReadOnlySet<string>? allowedIds = null, string? requiredProfile = null, CancellationToken ct = default)
        {
            LastAllowedIds = allowedIds;
            var records = new[] { "bound", "foreign" }.Select(id => new VectorRecord
            {
                Id = id, Scope = "knowledge", Content = id,
                Embedding = [(float)MatchScore, (float)Math.Sqrt(1 - MatchScore * MatchScore)]
            });
            return Task.FromResult(SqliteVectorStore.Rank(records, queryVector, topK, minScore, allowedIds, requiredProfile));
        }
        public Task UpsertAsync(VectorRecord record, CancellationToken ct = default) => Task.CompletedTask;
        public Task UpsertBatchAsync(IEnumerable<VectorRecord> records, CancellationToken ct = default) => Task.CompletedTask;
        public Task DeleteAsync(string id, CancellationToken ct = default) => Task.CompletedTask;
        public Task DeleteByScopeAsync(string scope, CancellationToken ct = default) => Task.CompletedTask;
    }
}
