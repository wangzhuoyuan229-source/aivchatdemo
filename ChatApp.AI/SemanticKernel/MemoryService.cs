using System.Collections.Concurrent;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using ChatApp.AI.Caching;
using ChatApp.Core.Models;
using ChatApp.Core.Services;
using ChatApp.Core.Settings;
using ChatApp.Infrastructure.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.SemanticKernel;
using Microsoft.SemanticKernel.ChatCompletion;

namespace ChatApp.AI.SemanticKernel;

/// <summary>Long-term memory: batches conversation history, embeds fragments and recalls them (F4).</summary>
public class MemoryService : IMemoryService
{
    private const int CompleteTurnsPerMemory = 3;
    private const string SharedScope = "memory:shared";
    private const string SourceRoleIdKey = "sourceRoleId";
    private const string SourceRoleNameKey = "sourceRoleName";
    private readonly IDbContextFactory<AppDbContext> _factory;
    private readonly IEmbeddingService _embedding;
    private readonly IVectorStore _vectors;
    private readonly IChatHistoryService _history;
    private readonly IConfigurationService _config;
    private readonly IEmbeddingIndexMaintenanceService? _maintenance;
    private readonly ILogger<MemoryService> _logger;
    private readonly ConcurrentDictionary<string, SemaphoreSlim> _processingGates = new(StringComparer.Ordinal);

    /// <summary>Shared recall dedup so repeated similar questions skip embedding + search (3.3).</summary>
    private readonly ScopedQueryCache<IReadOnlyList<VectorSearchHit>> _recallCache = new();

    public MemoryService(
        IDbContextFactory<AppDbContext> factory,
        IEmbeddingService embedding,
        IVectorStore vectors,
        IChatHistoryService history,
        IConfigurationService config,
        ILogger<MemoryService> logger,
        IEmbeddingIndexMaintenanceService? maintenance = null)
    {
        _factory = factory;
        _embedding = embedding;
        _vectors = vectors;
        _history = history;
        _config = config;
        _maintenance = maintenance;
        _logger = logger;
    }

    public Task<MemoryReplyContext> PrepareForReplyAsync(
        int conversationId,
        int roleId,
        string query,
        CancellationToken ct = default) =>
        PrepareForReplyAsync(conversationId, roleId, query, null, ct);

    public async Task<MemoryReplyContext> PrepareForReplyAsync(
        int conversationId,
        int roleId,
        string query,
        IReadOnlySet<int>? recentWindowMessageIds,
        CancellationToken ct = default)
    {
        var settings = await _config.LoadAsync(ct);
        IReadOnlyList<VectorSearchHit> memories = Array.Empty<VectorSearchHit>();
        try
        {
            if (settings.EnableLongTermMemory || await ConversationUsesTrackedTurnsAsync(conversationId, ct))
                await ProcessConversationAsync(conversationId, ct);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex,
                "Memory extraction failed before role {RoleId} reply; retaining unsummarized context.",
                roleId);
        }

        try
        {
            memories = await RecallVisibleAsync(query, roleId, settings.MemoryTopK, ct);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex,
                "Memory recall failed before role {RoleId} reply; retaining unsummarized context.",
                roleId);
        }

        var unsummarizedContext = await BuildUnsummarizedContextAsync(
            conversationId, roleId, recentWindowMessageIds, ct);
        return new MemoryReplyContext(memories, unsummarizedContext);
    }

    public Task<string> GetUnsummarizedContextAsync(
        int conversationId,
        int roleId,
        CancellationToken ct = default) =>
        BuildUnsummarizedContextAsync(conversationId, roleId, null, ct);

    private async Task<bool> ConversationUsesTrackedTurnsAsync(int conversationId, CancellationToken ct)
    {
        var conversation = await _history.GetConversationAsync(conversationId, ct);
        return conversation is not null && await HasTrackedTurnsAsync(conversation, ct);
    }

    public async Task RememberAsync(int sourceRoleId, int? conversationId, string content, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(content)) return;
        var externalId = $"mem:{sourceRoleId}:{Guid.NewGuid():N}";
        await using var db = await _factory.CreateDbContextAsync(ct);
        var entry = new MemoryEntry
        {
            RoleId = sourceRoleId,
            ConversationId = conversationId,
            ScopeKind = MemoryScopeKind.PrivateRole,
            ScopeId = sourceRoleId,
            Content = content,
            ExternalId = externalId,
            IndexStatus = MemoryIndexStatus.Pending
        };
        db.MemoryEntries.Add(entry);
        await db.SaveChangesAsync(ct);
        db.MemoryEntryParticipants.Add(new MemoryEntryParticipant
        {
            MemoryEntryId = entry.Id,
            RoleId = sourceRoleId
        });
        await db.SaveChangesAsync(ct);

        await TryIndexPersistedMemoryAsync(entry.Id, ct);
        _recallCache.InvalidateScope(SharedScope);
    }

    public async Task InvalidateFromTurnAsync(int dialogueTurnId, CancellationToken ct = default)
    {
        await using var db = await _factory.CreateDbContextAsync(ct);
        var turn = await db.DialogueTurns.AsNoTracking()
            .FirstOrDefaultAsync(item => item.Id == dialogueTurnId, ct);
        if (turn is null) return;

        var entries = await db.MemoryEntries
            .Where(entry => entry.StorySessionId == turn.StorySessionId &&
                            entry.ScopeKind == turn.MemoryScopeKind &&
                            entry.ScopeId == turn.MemoryScopeId &&
                            entry.EndTurnIndex.HasValue &&
                            entry.EndTurnIndex.Value >= turn.TurnIndex)
            .ToListAsync(ct);
        var memoryIds = entries.Select(entry => entry.Id).ToList();
        var vectorIds = entries.Select(entry => entry.ExternalId)
            .Where(id => !string.IsNullOrWhiteSpace(id))
            .Distinct(StringComparer.Ordinal)
            .ToList();

        if (memoryIds.Count > 0)
        {
            db.MemoryEntryParticipants.RemoveRange(db.MemoryEntryParticipants
                .Where(binding => memoryIds.Contains(binding.MemoryEntryId)));
            db.MemoryEntries.RemoveRange(entries);
        }

        var checkpoint = await db.MemoryCheckpoints.FirstOrDefaultAsync(item =>
            item.StorySessionId == turn.StorySessionId &&
            item.ScopeKind == turn.MemoryScopeKind &&
            item.ScopeId == turn.MemoryScopeId, ct);
        if (checkpoint is not null && checkpoint.LastSummarizedTurnIndex >= turn.TurnIndex)
        {
            var previousEnd = await db.MemoryEntries.AsNoTracking()
                .Where(entry => entry.StorySessionId == turn.StorySessionId &&
                                entry.ScopeKind == turn.MemoryScopeKind &&
                                entry.ScopeId == turn.MemoryScopeId &&
                                entry.EndTurnIndex.HasValue &&
                                entry.EndTurnIndex.Value < turn.TurnIndex)
                .MaxAsync(entry => (int?)entry.EndTurnIndex, ct);
            checkpoint.LastSummarizedTurnIndex = previousEnd ?? -1;
        }

        await db.SaveChangesAsync(ct);
        foreach (var vectorId in vectorIds)
        {
            try
            {
                await _vectors.DeleteAsync(vectorId, ct);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Failed to delete invalidated memory vector {VectorId}.", vectorId);
            }
        }
        _recallCache.InvalidateScope(SharedScope);
    }

    public async Task ProcessConversationAsync(int conversationId, CancellationToken ct = default)
    {
        var conv = await _history.GetConversationAsync(conversationId, ct);
        if (conv is null) return;

        if (conv.Type == ConversationType.Private && conv.RoleId is null) return;
        var gateKey = BuildProcessingGateKey(conv);
        var gate = _processingGates.GetOrAdd(gateKey, static _ => new SemaphoreSlim(1, 1));
        await gate.WaitAsync(ct);
        try
        {
            await ProcessConversationCoreAsync(conv, ct);
        }
        finally
        {
            gate.Release();
        }
    }

    private async Task ProcessConversationCoreAsync(Conversation conv, CancellationToken ct)
    {
        var conversationId = conv.Id;
        var settings = await _config.LoadAsync(ct);
        var progressKey = $"memconv:{conversationId}";
        var batchSize = Math.Max(2, settings.MemoryBatchSize);

        var hasTrackedTurns = await HasTrackedTurnsAsync(conv, ct);
        var hasDueTrackedBatch = hasTrackedTurns && await HasCompletedTrackedBatchAsync(conv, ct);

        IReadOnlyList<Message>? legacyPending = null;
        if (!hasTrackedTurns)
        {
            var lastId = await ReadProgressAsync(progressKey, ct);
            var newer = await _history.GetMessagesAsync(conversationId, int.MaxValue, ct);
            legacyPending = newer.Where(m => m.Id > lastId).ToList();
        }

        var hasDueLegacyBatch = legacyPending is not null && legacyPending.Count >= batchSize;
        var hasOversizedMemories = await HasOversizedAutomaticMemoriesAsync(conversationId, ct);
        if (!hasDueTrackedBatch && !hasDueLegacyBatch && !hasOversizedMemories)
            return;

        Kernel? summaryKernel = null;
        IChatCompletionService? summaryChat = null;
        if (!string.IsNullOrWhiteSpace(settings.ApiKey) && !string.IsNullOrWhiteSpace(settings.ChatModel))
        {
            try
            {
                (summaryKernel, summaryChat) = ChatKernelProvider.Shared.GetRuntime(settings);
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Memory summarizer is unavailable; using concise deterministic fallback.");
            }
        }

        var storedCount = hasOversizedMemories
            ? await CompressOversizedAutomaticMemoriesAsync(
                conversationId, settings, summaryChat, summaryKernel, ct)
            : 0;

        if (hasTrackedTurns)
        {
            storedCount += await ProcessCompletedTurnsAsync(
                conv, settings, summaryChat, summaryKernel, ct);
            if (storedCount > 0)
            {
                _recallCache.InvalidateScope(SharedScope);
                _logger.LogInformation("Stored or indexed {Count} three-turn memories for conversation {Id}.",
                    storedCount, conversationId);
            }
            return;
        }

        var pending = legacyPending!.ToList();
        while (pending.Count >= batchSize)
        {
            var batch = pending.Take(batchSize).ToList();
            storedCount += await ProcessBatchAsync(
                conv, conversationId, batch, settings, summaryChat, summaryKernel, ct);

            // Advance after every successfully processed complete batch, including a
            // group batch with no assistant speaker, so a permanently empty batch
            // cannot block all later memories.
            await WriteProgressAsync(progressKey, batch[^1].Id, ct);
            pending.RemoveRange(0, batch.Count);
        }

        if (storedCount > 0)
        {
            _recallCache.InvalidateScope(SharedScope);
            _logger.LogInformation("Stored or compressed {Count} concise memories for conversation {Id}.",
                storedCount, conversationId);
        }
    }

    private static string BuildProcessingGateKey(Conversation conversation)
    {
        if (conversation.StorySessionId is not int storySessionId)
            return $"legacy:{conversation.Id}";
        var (scopeKind, scopeId) = ResolveMemoryScope(conversation);
        return $"story:{storySessionId}:{(int)scopeKind}:{scopeId}";
    }

    private async Task<bool> HasCompletedTrackedBatchAsync(
        Conversation conversation,
        CancellationToken ct)
    {
        if (conversation.StorySessionId is not int storySessionId) return false;
        var (scopeKind, scopeId) = ResolveMemoryScope(conversation);
        await using var db = await _factory.CreateDbContextAsync(ct);
        var checkpoint = await db.MemoryCheckpoints.AsNoTracking().FirstOrDefaultAsync(item =>
            item.StorySessionId == storySessionId && item.ScopeKind == scopeKind && item.ScopeId == scopeId, ct);
        var lastTurnIndex = checkpoint?.LastSummarizedTurnIndex ?? -1;
        return await db.DialogueTurns.CountAsync(turn =>
            turn.StorySessionId == storySessionId &&
            turn.MemoryScopeKind == scopeKind &&
            turn.MemoryScopeId == scopeId &&
            turn.Status == DialogueTurnStatus.Completed &&
            turn.TurnIndex > lastTurnIndex, ct) >= CompleteTurnsPerMemory;
    }

    private async Task<bool> HasOversizedAutomaticMemoriesAsync(
        int conversationId,
        CancellationToken ct)
    {
        await using var db = await _factory.CreateDbContextAsync(ct);
        return (await db.MemoryEntries.AsNoTracking()
                .Where(entry => entry.ConversationId == conversationId)
                .Select(entry => entry.Content)
                .ToListAsync(ct))
            .Any(content => content.Length > 50);
    }

    public async Task<IReadOnlyList<VectorSearchHit>> RecallSharedAsync(string query, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(query)) return Array.Empty<VectorSearchHit>();
        if (await IsReindexPendingAsync(ct))
        {
            _logger.LogInformation("Shared memory recall deferred while the embedding index is rebuilding.");
            return Array.Empty<VectorSearchHit>();
        }

        var settings = await _config.LoadAsync(ct);
        var profile = EmbeddingProfile.CreateFingerprint(settings);
        var key = $"{profile}|{NormalizeQuery(query)}";
        if (_recallCache.TryGet(SharedScope, key, out var cached))
            return await AddSourceRoleMetadataAsync(cached, ct);

        var qv = await _embedding.EmbedQueryAsync(query, ct);
        var hits = await _vectors.SearchAsync(
            qv,
            SharedScope,
            settings.MemoryTopK,
            minScore: 0,
            allowedIds: null,
            requiredProfile: EmbeddingProfile.CreateFingerprint(settings),
            ct: ct);
        var enrichedHits = await AddSourceRoleMetadataAsync(hits, ct);
        _recallCache.Set(SharedScope, key, enrichedHits);
        return enrichedHits;
    }

    private async Task<IReadOnlyList<VectorSearchHit>> RecallVisibleAsync(
        string query,
        int roleId,
        int topK,
        CancellationToken ct)
    {
        if (await IsReindexPendingAsync(ct))
        {
            _logger.LogInformation("Visible memory recall deferred while the embedding index is rebuilding.");
            return Array.Empty<VectorSearchHit>();
        }

        var settings = await _config.LoadAsync(ct);
        var requiredProfile = EmbeddingProfile.CreateFingerprint(settings);
        await using var db = await _factory.CreateDbContextAsync(ct);
        var participantMemoryIds = db.MemoryEntryParticipants
            .Where(binding => binding.RoleId == roleId)
            .Select(binding => binding.MemoryEntryId);
        var eligible = await db.MemoryEntries.AsNoTracking()
            .Where(entry => entry.RoleId == roleId || participantMemoryIds.Contains(entry.Id))
            .OrderByDescending(entry => entry.Id)
            .Take(Math.Max(20, topK * 4))
            .ToListAsync(ct);
        if (eligible.Count == 0) return Array.Empty<VectorSearchHit>();

        var limit = Math.Clamp(topK, 1, 50);
        var indexedIds = eligible
            .Where(entry => !string.IsNullOrWhiteSpace(entry.ExternalId))
            .Select(entry => entry.ExternalId)
            .ToHashSet(StringComparer.Ordinal);
        var hits = new List<VectorSearchHit>();
        if (!string.IsNullOrWhiteSpace(query) && indexedIds.Count > 0)
        {
            try
            {
                var qv = await _embedding.EmbedQueryAsync(query, ct);
                hits.AddRange(await _vectors.SearchAsync(
                    qv,
                    SharedScope,
                    limit,
                    minScore: 0,
                    allowedIds: indexedIds,
                    requiredProfile: requiredProfile,
                    ct: ct));
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Vector memory recall failed; using persisted recent memories.");
            }
        }

        var byExternalId = eligible
            .Where(entry => !string.IsNullOrWhiteSpace(entry.ExternalId))
            .ToDictionary(entry => entry.ExternalId, StringComparer.Ordinal);
        var selectedIds = hits.Select(hit => hit.Record.Id).ToHashSet(StringComparer.Ordinal);
        foreach (var entry in eligible)
        {
            if (hits.Count >= limit) break;
            if (!string.IsNullOrWhiteSpace(entry.ExternalId) && selectedIds.Contains(entry.ExternalId)) continue;
            var roleName = await db.Roles.AsNoTracking()
                .Where(role => role.Id == entry.RoleId)
                .Select(role => role.Name)
                .FirstOrDefaultAsync(ct) ?? entry.ParticipantNamesSnapshot;
            hits.Add(new VectorSearchHit
            {
                Score = 0,
                Record = new VectorRecord
                {
                    Id = string.IsNullOrWhiteSpace(entry.ExternalId) ? $"db-memory:{entry.Id}" : entry.ExternalId,
                    Scope = SharedScope,
                    Content = entry.Content,
                    Metadata = new Dictionary<string, string>
                    {
                        [SourceRoleIdKey] = entry.RoleId.ToString(),
                        [SourceRoleNameKey] = string.IsNullOrWhiteSpace(roleName) ? $"角色 #{entry.RoleId}" : roleName
                    }
                }
            });
        }
        return await AddSourceRoleMetadataBestEffortAsync(hits.Take(limit).ToList(), byExternalId, ct);
    }

    private async Task<IReadOnlyList<VectorSearchHit>> AddSourceRoleMetadataBestEffortAsync(
        IReadOnlyList<VectorSearchHit> hits,
        IReadOnlyDictionary<string, MemoryEntry> entries,
        CancellationToken ct)
    {
        var roleIds = entries.Values.Select(entry => entry.RoleId).Distinct().ToList();
        await using var db = await _factory.CreateDbContextAsync(ct);
        var roleNames = await db.Roles.AsNoTracking()
            .Where(role => roleIds.Contains(role.Id))
            .ToDictionaryAsync(role => role.Id, role => role.Name, ct);
        foreach (var hit in hits)
        {
            if (!entries.TryGetValue(hit.Record.Id, out var entry)) continue;
            hit.Record.Metadata[SourceRoleIdKey] = entry.RoleId.ToString();
            hit.Record.Metadata[SourceRoleNameKey] = roleNames.GetValueOrDefault(
                entry.RoleId,
                string.IsNullOrWhiteSpace(entry.ParticipantNamesSnapshot)
                    ? $"角色 #{entry.RoleId}"
                    : entry.ParticipantNamesSnapshot);
        }
        return hits;
    }

    private async Task<IReadOnlyList<VectorSearchHit>> AddSourceRoleMetadataAsync(
        IReadOnlyList<VectorSearchHit> hits,
        CancellationToken ct)
    {
        var externalIds = hits.Select(hit => hit.Record.Id).Distinct(StringComparer.Ordinal).ToList();
        if (externalIds.Count == 0) return Array.Empty<VectorSearchHit>();

        await using var db = await _factory.CreateDbContextAsync(ct);
        var entries = await db.MemoryEntries.AsNoTracking()
            .Where(entry => externalIds.Contains(entry.ExternalId))
            .ToListAsync(ct);
        var roleIds = entries.Select(entry => entry.RoleId).Distinct().ToList();
        var roleNames = await db.Roles.AsNoTracking()
            .Where(role => roleIds.Contains(role.Id))
            .ToDictionaryAsync(role => role.Id, role => role.Name, ct);
        var entriesByExternalId = entries.ToDictionary(entry => entry.ExternalId, StringComparer.Ordinal);

        var result = new List<VectorSearchHit>(hits.Count);
        foreach (var hit in hits)
        {
            if (!entriesByExternalId.TryGetValue(hit.Record.Id, out var entry)) continue;
            hit.Record.Metadata[SourceRoleIdKey] = entry.RoleId.ToString();
            hit.Record.Metadata[SourceRoleNameKey] = roleNames.GetValueOrDefault(entry.RoleId, $"角色 #{entry.RoleId}");
            result.Add(hit);
        }
        return result;
    }

    /// <summary>Lowercases and collapses whitespace so similar phrasings share a cache key.</summary>
    private static string NormalizeQuery(string query) =>
        string.Join(" ", query.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)).ToLowerInvariant();

    public async Task<IReadOnlyList<MemoryEntry>> ListAllAsync(CancellationToken ct = default)
    {
        await using var db = await _factory.CreateDbContextAsync(ct);
        return await db.MemoryEntries.AsNoTracking().OrderByDescending(m => m.Id).ToListAsync(ct);
    }

    public async Task UpdateAsync(int memoryId, string content, CancellationToken ct = default)
    {
        var normalized = content.Trim();
        if (normalized.Length == 0) throw new InvalidOperationException("记忆内容不能为空。");
        await using var db = await _factory.CreateDbContextAsync(ct);
        var entry = await db.MemoryEntries.FirstOrDefaultAsync(m => m.Id == memoryId, ct)
            ?? throw new InvalidOperationException("记忆条目不存在。");
        entry.Content = normalized;
        await db.SaveChangesAsync(ct);

        // Re-embed under the same vector key so recall reflects the edit immediately.
        try
        {
            var settings = await _config.LoadAsync(ct);
            var vector = await _embedding.EmbedAsync(normalized, ct);
            await _vectors.UpsertAsync(new VectorRecord
            {
                Id = entry.ExternalId,
                Scope = SharedScope,
                Content = normalized,
                Embedding = vector,
                Metadata = new Dictionary<string, string>
                {
                    [SourceRoleIdKey] = entry.RoleId.ToString(),
                    [EmbeddingProfile.MetadataKey] = EmbeddingProfile.CreateFingerprint(settings)
                }
            }, ct);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Re-embedding edited memory {Id} failed; content update kept.", memoryId);
        }
        _recallCache.InvalidateScope(SharedScope);
    }

    public async Task ForgetAsync(int memoryId, CancellationToken ct = default)
    {
        await using var db = await _factory.CreateDbContextAsync(ct);
        var entry = await db.MemoryEntries.FirstOrDefaultAsync(m => m.Id == memoryId, ct);
        if (entry is null) return;
        if (!string.IsNullOrEmpty(entry.ExternalId))
            await _vectors.DeleteAsync(entry.ExternalId, ct);
        db.MemoryEntryParticipants.RemoveRange(
            db.MemoryEntryParticipants.Where(binding => binding.MemoryEntryId == entry.Id));
        db.MemoryEntries.Remove(entry);
        await db.SaveChangesAsync(ct);
        _recallCache.InvalidateScope(SharedScope);
    }

    public async Task ClearAllAsync(CancellationToken ct = default)
    {
        await _vectors.DeleteByScopeAsync(SharedScope, ct);
        await using var db = await _factory.CreateDbContextAsync(ct);
        db.MemoryEntryParticipants.RemoveRange(db.MemoryEntryParticipants);
        db.MemoryCheckpoints.RemoveRange(db.MemoryCheckpoints);
        db.MemoryEntries.RemoveRange(db.MemoryEntries);
        await db.SaveChangesAsync(ct);
        _recallCache.InvalidateScope(SharedScope);
    }

    private async Task<int> ReadProgressAsync(string key, CancellationToken ct)
    {
        await using var db = await _factory.CreateDbContextAsync(ct);
        var row = await db.Settings.AsNoTracking().FirstOrDefaultAsync(s => s.Key == key, ct);
        return row is not null && int.TryParse(row.Value, out var v) ? v : 0;
    }

    private async Task WriteProgressAsync(string key, int value, CancellationToken ct)
    {
        await using var db = await _factory.CreateDbContextAsync(ct);
        var row = await db.Settings.FirstOrDefaultAsync(s => s.Key == key, ct);
        if (row is null)
            db.Settings.Add(new Setting { Key = key, Value = value.ToString() });
        else
            row.Value = value.ToString();
        await db.SaveChangesAsync(ct);
    }

    private async Task<string> BuildUnsummarizedContextAsync(
        int conversationId,
        int roleId,
        IReadOnlySet<int>? recentWindowMessageIds,
        CancellationToken ct)
    {
        var conversation = await _history.GetConversationAsync(conversationId, ct);
        if (conversation is null) return string.Empty;
        if (conversation.StorySessionId is int storySessionId)
        {
            var tracked = await BuildTrackedUnsummarizedContextAsync(
                conversation, storySessionId, roleId, recentWindowMessageIds, ct);
            if (tracked.HasTrackedTurns) return tracked.Context;
        }
        var lastId = await ReadProgressAsync($"memconv:{conversationId}", ct);
        var pending = (await _history.GetMessagesAsync(conversationId, int.MaxValue, ct))
            .Where(message => message.Id > lastId && message.Author != MessageAuthor.System)
            .Where(message => recentWindowMessageIds is null ||
                              !recentWindowMessageIds.Contains(message.Id));
        if (conversation.Type == ConversationType.Group)
        {
            pending = pending.Where(message =>
                message.Author == MessageAuthor.User || message.RoleId == roleId);
        }

        await using var db = await _factory.CreateDbContextAsync(ct);
        var roleName = await db.Roles.AsNoTracking()
            .Where(role => role.Id == roleId)
            .Select(role => role.Name)
            .FirstOrDefaultAsync(ct) ?? $"角色 #{roleId}";
        return FormatUnsummarizedContext(pending.ToList(), roleName);
    }

    private async Task<(bool HasTrackedTurns, string Context)> BuildTrackedUnsummarizedContextAsync(
        Conversation conversation,
        int storySessionId,
        int roleId,
        IReadOnlySet<int>? recentWindowMessageIds,
        CancellationToken ct)
    {
        var (scopeKind, scopeId) = ResolveMemoryScope(conversation);
        await using var db = await _factory.CreateDbContextAsync(ct);
        var hasTrackedTurns = await db.DialogueTurns.AnyAsync(turn =>
            turn.StorySessionId == storySessionId &&
            turn.MemoryScopeKind == scopeKind &&
            turn.MemoryScopeId == scopeId,
            ct);
        if (!hasTrackedTurns) return (false, string.Empty);
        var checkpoint = await db.MemoryCheckpoints.AsNoTracking().FirstOrDefaultAsync(item =>
            item.StorySessionId == storySessionId && item.ScopeKind == scopeKind && item.ScopeId == scopeId, ct);
        var lastTurnIndex = checkpoint?.LastSummarizedTurnIndex ?? -1;
        var turnIds = await db.DialogueTurns.AsNoTracking()
            .Where(turn => turn.StorySessionId == storySessionId &&
                           turn.MemoryScopeKind == scopeKind &&
                           turn.MemoryScopeId == scopeId &&
                           turn.Status != DialogueTurnStatus.Abandoned &&
                           turn.TurnIndex > lastTurnIndex)
            .OrderBy(turn => turn.TurnIndex)
            .Select(turn => turn.Id)
            .ToListAsync(ct);
        var messages = turnIds.Count == 0
            ? new List<Message>()
            : await db.Messages.AsNoTracking()
                .Where(message => message.DialogueTurnId.HasValue && turnIds.Contains(message.DialogueTurnId.Value) &&
                                  message.Author != MessageAuthor.System)
                .OrderBy(message => message.Id)
                .ToListAsync(ct);
        if (conversation.Type == ConversationType.Group)
            messages = messages.Where(message => message.Author == MessageAuthor.User || message.RoleId == roleId).ToList();
        if (recentWindowMessageIds is not null)
            messages = messages.Where(message => !recentWindowMessageIds.Contains(message.Id)).ToList();
        var roleName = await db.Roles.AsNoTracking()
            .Where(role => role.Id == roleId)
            .Select(role => role.Name)
            .FirstOrDefaultAsync(ct) ?? $"角色 #{roleId}";
        return (true, FormatUnsummarizedContext(messages, roleName));
    }

    internal static string FormatUnsummarizedContext(
        IReadOnlyList<Message> messages,
        string roleName,
        int charBudget = 16000)
    {
        if (messages.Count == 0 || charBudget <= 0) return string.Empty;
        var lines = messages.Select(message =>
        {
            var content = message.Content.Trim();
            if (content.Length > 500) content = content[..500];
            var speaker = message.Author == MessageAuthor.User ? "用户" : roleName;
            return $"[{speaker}] {content}";
        }).Where(line => !line.EndsWith("] ", StringComparison.Ordinal)).ToList();

        var selected = new List<string>();
        var length = 0;
        for (var index = lines.Count - 1; index >= 0; index--)
        {
            var addedLength = lines[index].Length + (selected.Count == 0 ? 0 : 1);
            if (length + addedLength > charBudget) break;
            selected.Add(lines[index]);
            length += addedLength;
        }
        selected.Reverse();
        if (selected.Count == 0) return string.Empty;
        var context = string.Join('\n', selected);
        return selected.Count == lines.Count
            ? context
            : $"（较早的{lines.Count - selected.Count}条未总结消息因上下文长度限制未展开）\n{context}";
    }

    private async Task<bool> HasTrackedTurnsAsync(Conversation conversation, CancellationToken ct)
    {
        if (conversation.StorySessionId is not int storySessionId) return false;
        var (scopeKind, scopeId) = ResolveMemoryScope(conversation);
        await using var db = await _factory.CreateDbContextAsync(ct);
        return await db.DialogueTurns.AnyAsync(turn =>
            turn.StorySessionId == storySessionId &&
            turn.MemoryScopeKind == scopeKind &&
            turn.MemoryScopeId == scopeId,
            ct);
    }

    private async Task<int> ProcessCompletedTurnsAsync(
        Conversation conversation,
        AiSettings settings,
        IChatCompletionService? summaryChat,
        Kernel? summaryKernel,
        CancellationToken ct)
    {
        if (conversation.StorySessionId is not int storySessionId) return 0;
        var (scopeKind, scopeId) = ResolveMemoryScope(conversation);
        var stored = 0;
        while (true)
        {
            await using var db = await _factory.CreateDbContextAsync(ct);
            var checkpoint = await db.MemoryCheckpoints.FirstOrDefaultAsync(item =>
                item.StorySessionId == storySessionId && item.ScopeKind == scopeKind && item.ScopeId == scopeId, ct);
            if (checkpoint is null)
            {
                checkpoint = new MemoryCheckpoint
                {
                    StorySessionId = storySessionId,
                    ScopeKind = scopeKind,
                    ScopeId = scopeId
                };
                db.MemoryCheckpoints.Add(checkpoint);
                await db.SaveChangesAsync(ct);
            }

            var turns = await db.DialogueTurns.AsNoTracking()
                .Where(turn => turn.StorySessionId == storySessionId &&
                               turn.MemoryScopeKind == scopeKind &&
                               turn.MemoryScopeId == scopeId &&
                               turn.Status == DialogueTurnStatus.Completed &&
                               turn.TurnIndex > checkpoint.LastSummarizedTurnIndex)
                .OrderBy(turn => turn.TurnIndex)
                .Take(CompleteTurnsPerMemory)
                .ToListAsync(ct);
            if (turns.Count < CompleteTurnsPerMemory) break;
            stored += await PersistThreeTurnMemoryAsync(
                conversation,
                checkpoint,
                turns,
                settings,
                summaryChat,
                summaryKernel,
                ct);
        }
        return stored;
    }

    private async Task<int> PersistThreeTurnMemoryAsync(
        Conversation conversation,
        MemoryCheckpoint checkpoint,
        IReadOnlyList<DialogueTurn> turns,
        AiSettings settings,
        IChatCompletionService? summaryChat,
        Kernel? summaryKernel,
        CancellationToken ct)
    {
        await using var db = await _factory.CreateDbContextAsync(ct);
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var start = turns[0];
        var end = turns[^1];
        var existing = await db.MemoryEntries.FirstOrDefaultAsync(entry =>
            entry.StorySessionId == start.StorySessionId &&
            entry.ScopeKind == start.MemoryScopeKind &&
            entry.ScopeId == start.MemoryScopeId &&
            entry.StartTurnIndex == start.TurnIndex &&
            entry.EndTurnIndex == end.TurnIndex,
            ct);

        var turnIds = turns.Select(turn => turn.Id).ToList();
        var messages = await db.Messages.AsNoTracking()
            .Where(message => message.DialogueTurnId.HasValue && turnIds.Contains(message.DialogueTurnId.Value) &&
                              message.Author != MessageAuthor.System)
            .OrderBy(message => message.Id)
            .ToListAsync(ct);
        var participantIds = await ResolveMemoryParticipantsAsync(db, conversation, turns, messages, ct);
        var roleNames = await db.Roles.AsNoTracking()
            .Where(role => participantIds.Contains(role.Id))
            .ToDictionaryAsync(role => role.Id, role => role.Name, ct);
        var snapshotNames = participantIds
            .Select(roleId => roleNames.GetValueOrDefault(roleId) ?? messages
                .Where(message => message.RoleId == roleId)
                .Select(message => message.SpeakerNameSnapshot)
                .FirstOrDefault(name => !string.IsNullOrWhiteSpace(name)) ?? $"角色 #{roleId}")
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

        var transcript = FormatBatchForSummary(messages);
        var fallback = BuildFallbackSummary(messages);
        var eventSummary = await SummarizeThreeTurnEventAsync(
            settings,
            summaryChat,
            summaryKernel,
            transcript,
            fallback,
            ct);
        var content = BuildStructuredThreeTurnMemory(turns, snapshotNames, eventSummary);
        var sourceRoleId = await ResolveMemorySourceRoleIdAsync(db, conversation, participantIds, ct);
        var externalId = $"mem:story:{start.StorySessionId}:{(int)start.MemoryScopeKind}:{start.MemoryScopeId}:{start.TurnIndex}:{end.TurnIndex}";

        if (existing is null)
        {
            existing = new MemoryEntry
            {
                RoleId = sourceRoleId,
                ConversationId = conversation.Id,
                StorySessionId = start.StorySessionId,
                ScopeKind = start.MemoryScopeKind,
                ScopeId = start.MemoryScopeId,
                StartTurnIndex = start.TurnIndex,
                EndTurnIndex = end.TurnIndex,
                NarrativeDayIndex = end.DayIndex,
                NarrativePeriod = end.Period,
                NarrativeMinuteOfDay = end.MinuteOfDay,
                SceneNameSnapshot = CompactSceneNames(turns),
                ParticipantNamesSnapshot = string.Join("、", snapshotNames),
                Content = content,
                ExternalId = externalId,
                IndexStatus = MemoryIndexStatus.Pending
            };
            db.MemoryEntries.Add(existing);
            await db.SaveChangesAsync(ct);
            foreach (var roleId in participantIds)
                db.MemoryEntryParticipants.Add(new MemoryEntryParticipant
                {
                    MemoryEntryId = existing.Id,
                    RoleId = roleId
                });
        }
        else
        {
            existing.Content = content;
            existing.ParticipantNamesSnapshot = string.Join("、", snapshotNames);
        }

        var persistedCheckpoint = await db.MemoryCheckpoints.FirstAsync(item => item.Id == checkpoint.Id, ct);
        persistedCheckpoint.LastSummarizedTurnIndex = end.TurnIndex;
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);

        await TryIndexPersistedMemoryAsync(existing.Id, ct);
        return 1;
    }

    private async Task TryIndexPersistedMemoryAsync(int memoryId, CancellationToken ct)
    {
        await using var readDb = await _factory.CreateDbContextAsync(ct);
        var entry = await readDb.MemoryEntries.AsNoTracking().FirstAsync(item => item.Id == memoryId, ct);
        try
        {
            var settings = await _config.LoadAsync(ct);
            var profile = EmbeddingProfile.CreateFingerprint(settings);
            var vector = await _embedding.EmbedAsync(entry.Content, ct);
            await _vectors.UpsertAsync(CreateMemoryRecord(entry.ExternalId, entry.RoleId, entry.Content, vector, profile), ct);
            await using var updateDb = await _factory.CreateDbContextAsync(ct);
            var tracked = await updateDb.MemoryEntries.FirstAsync(item => item.Id == memoryId, ct);
            tracked.IndexStatus = MemoryIndexStatus.Indexed;
            await updateDb.SaveChangesAsync(ct);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Memory {MemoryId} was persisted but could not be indexed.", memoryId);
            await using var updateDb = await _factory.CreateDbContextAsync(CancellationToken.None);
            var tracked = await updateDb.MemoryEntries.FirstOrDefaultAsync(item => item.Id == memoryId);
            if (tracked is not null)
            {
                tracked.IndexStatus = MemoryIndexStatus.Failed;
                await updateDb.SaveChangesAsync();
            }
        }
    }

    private static async Task<List<int>> ResolveMemoryParticipantsAsync(
        AppDbContext db,
        Conversation conversation,
        IReadOnlyList<DialogueTurn> turns,
        IReadOnlyList<Message> messages,
        CancellationToken ct)
    {
        var result = messages
            .Where(message => message.Author == MessageAuthor.Assistant && message.RoleId > 0)
            .Select(message => message.RoleId)
            .Distinct()
            .ToList();
        if (turns[0].MemoryScopeKind == MemoryScopeKind.PrivateRole && turns[0].MemoryScopeId > 0)
            result.Add(turns[0].MemoryScopeId);
        else if (turns[0].MemoryScopeKind == MemoryScopeKind.Scene)
            result.AddRange(await db.SceneSessionParticipants.AsNoTracking()
                .Where(item => item.SceneSessionId == turns[0].MemoryScopeId)
                .Select(item => item.RoleId)
                .ToListAsync(ct));
        else if (turns[0].MemoryScopeKind == MemoryScopeKind.GroupConversation)
            result.AddRange(await db.ConversationMembers.AsNoTracking()
                .Where(item => item.ConversationId == conversation.Id)
                .Select(item => item.RoleId)
                .ToListAsync(ct));
        return result.Where(id => id > 0).Distinct().ToList();
    }

    private static async Task<int> ResolveMemorySourceRoleIdAsync(
        AppDbContext db,
        Conversation conversation,
        IReadOnlyList<int> participantIds,
        CancellationToken ct)
    {
        if (conversation.Type == ConversationType.Private && conversation.RoleId is int roleId) return roleId;
        if (conversation.SceneSessionId is int sceneId)
        {
            var mainRoleId = await db.SceneSessions.AsNoTracking()
                .Where(item => item.Id == sceneId)
                .Select(item => item.MainRoleId)
                .FirstOrDefaultAsync(ct);
            if (mainRoleId > 0) return mainRoleId;
        }
        return participantIds.FirstOrDefault();
    }

    internal static string BuildStructuredThreeTurnMemory(
        IReadOnlyList<DialogueTurn> turns,
        IReadOnlyList<string> participantNames,
        string eventSummary)
    {
        if (turns.Count == 0) return string.Empty;
        var first = turns[0];
        var last = turns[^1];
        var firstTime = $"Day{first.DayIndex} {first.Period}";
        var lastTime = $"Day{last.DayIndex} {last.Period}";
        var time = firstTime == lastTime ? firstTime : $"{firstTime}→{lastTime}";
        var scene = CompactSceneNames(turns);
        if (scene.Length > 10) scene = scene[..9] + "…";
        var names = participantNames.Where(name => !string.IsNullOrWhiteSpace(name)).Distinct().ToList();
        var roles = names.Count switch
        {
            0 => "未知角色",
            1 => names[0],
            2 when names.Sum(name => name.Length) <= 10 => string.Join("、", names),
            _ => $"{names[0]}等{names.Count}人"
        };
        if (roles.Length > 12) roles = roles[..11] + "…";
        var prefix = $"{time}｜{scene}｜{roles}";
        var cleanEvent = CleanFallbackText(eventSummary);
        if (cleanEvent.Length == 0) cleanEvent = "继续推进剧情";
        var remaining = 50 - prefix.Length - 1;
        if (remaining <= 0) return NormalizeAutomaticMemory(prefix);
        if (cleanEvent.Length > remaining)
            cleanEvent = remaining == 1 ? "…" : cleanEvent[..(remaining - 1)].TrimEnd('，', '、', '；', '：', ' ') + "…";
        return NormalizeAutomaticMemory($"{prefix}：{cleanEvent}");
    }

    private static string CompactSceneNames(IReadOnlyList<DialogueTurn> turns)
    {
        var names = turns.Select(turn => string.IsNullOrWhiteSpace(turn.SceneNameSnapshot) ? "当前场景" : turn.SceneNameSnapshot.Trim())
            .Distinct(StringComparer.Ordinal)
            .ToList();
        return string.Join("→", names);
    }

    private static (MemoryScopeKind Kind, int Id) ResolveMemoryScope(Conversation conversation) =>
        conversation.Origin == ConversationOrigin.AutoScene && conversation.SceneSessionId is int sceneId
            ? (MemoryScopeKind.Scene, sceneId)
            : conversation.Type == ConversationType.Group
                ? (MemoryScopeKind.GroupConversation, conversation.Id)
                : (MemoryScopeKind.PrivateRole, conversation.RoleId ?? 0);

    private async Task<int> ProcessBatchAsync(
        Conversation conversation,
        int conversationId,
        IReadOnlyList<Message> batch,
        AiSettings settings,
        IChatCompletionService? summaryChat,
        Kernel? summaryKernel,
        CancellationToken ct)
    {
        var sourceBatches = conversation.Type == ConversationType.Private
            ? new[] { (RoleId: conversation.RoleId!.Value, Messages: batch) }
            : batch
                .Where(message => message.Author == MessageAuthor.Assistant && message.RoleId > 0)
                .Select(message => message.RoleId)
                .Distinct()
                .Select(roleId => (
                    RoleId: roleId,
                    Messages: (IReadOnlyList<Message>)batch
                        .Where(message => message.Author == MessageAuthor.User || message.RoleId == roleId)
                        .ToList()))
                .ToArray();

        var profile = EmbeddingProfile.CreateFingerprint(settings);
        var storedCount = 0;
        foreach (var sourceBatch in sourceBatches)
        {
            var transcript = FormatBatchForSummary(sourceBatch.Messages);
            if (transcript.Length == 0) continue;
            var fallback = BuildFallbackSummary(sourceBatch.Messages);
            var summaries = await SummarizeAsync(settings, summaryChat, summaryKernel, transcript, fallback, ct);
            storedCount += await UpsertAutomaticMemoriesAsync(
                sourceBatch.RoleId, conversationId, batch[0].Id.ToString(), summaries, profile, ct);
        }
        return storedCount;
    }

    private async Task<int> CompressOversizedAutomaticMemoriesAsync(
        int conversationId,
        AiSettings settings,
        IChatCompletionService? summaryChat,
        Kernel? summaryKernel,
        CancellationToken ct)
    {
        await using var db = await _factory.CreateDbContextAsync(ct);
        var oversized = (await db.MemoryEntries
                .Where(entry => entry.ConversationId == conversationId)
                .ToListAsync(ct))
            .Where(entry => entry.Content.Length > 50)
            .ToList();
        if (oversized.Count == 0) return 0;

        var changed = 0;
        foreach (var entry in oversized)
        {
            var fallback = BuildFallbackSummary(entry.Content);
            var summaries = await SummarizeAsync(
                settings, summaryChat, summaryKernel, entry.Content, fallback, ct);
            if (summaries.Count == 0) continue;

            var profile = EmbeddingProfile.CreateFingerprint(settings);
            var vectors = await _embedding.EmbedBatchAsync(summaries, ct);
            var records = new List<VectorRecord>(summaries.Count);
            for (var index = 0; index < summaries.Count; index++)
            {
                var externalId = index == 0 ? entry.ExternalId : $"{entry.ExternalId}:summary:{index}";
                records.Add(CreateMemoryRecord(externalId, entry.RoleId, summaries[index], vectors[index], profile));
                if (index == 0)
                {
                    entry.Content = summaries[index];
                }
                else if (!await db.MemoryEntries.AnyAsync(memory => memory.ExternalId == externalId, ct))
                {
                    db.MemoryEntries.Add(new MemoryEntry
                    {
                        RoleId = entry.RoleId,
                        ConversationId = conversationId,
                        Content = summaries[index],
                        ExternalId = externalId
                    });
                }
            }
            await _vectors.UpsertBatchAsync(records, ct);
            changed += summaries.Count;
        }
        await db.SaveChangesAsync(ct);
        return changed;
    }

    private async Task<int> UpsertAutomaticMemoriesAsync(
        int sourceRoleId,
        int conversationId,
        string batchKey,
        IReadOnlyList<string> summaries,
        string profile,
        CancellationToken ct)
    {
        if (summaries.Count == 0) return 0;
        var vectors = await _embedding.EmbedBatchAsync(summaries, ct);
        var records = new List<VectorRecord>(summaries.Count);
        var externalIds = new List<string>(summaries.Count);
        for (var index = 0; index < summaries.Count; index++)
        {
            var externalId = $"mem:{sourceRoleId}:{conversationId}:{batchKey}:{index}";
            externalIds.Add(externalId);
            records.Add(CreateMemoryRecord(externalId, sourceRoleId, summaries[index], vectors[index], profile));
        }
        await _vectors.UpsertBatchAsync(records, ct);

        await using var db = await _factory.CreateDbContextAsync(ct);
        var existing = await db.MemoryEntries
            .Where(entry => externalIds.Contains(entry.ExternalId))
            .ToDictionaryAsync(entry => entry.ExternalId, StringComparer.Ordinal, ct);
        for (var index = 0; index < summaries.Count; index++)
        {
            if (existing.TryGetValue(externalIds[index], out var entry))
            {
                entry.Content = summaries[index];
                continue;
            }
            db.MemoryEntries.Add(new MemoryEntry
            {
                RoleId = sourceRoleId,
                ConversationId = conversationId,
                Content = summaries[index],
                ExternalId = externalIds[index]
            });
        }
        await db.SaveChangesAsync(ct);
        return summaries.Count;
    }

    private static VectorRecord CreateMemoryRecord(
        string externalId,
        int sourceRoleId,
        string content,
        float[] vector,
        string profile) =>
        new()
        {
            Id = externalId,
            Scope = SharedScope,
            Content = content,
            Embedding = vector,
            Metadata = new Dictionary<string, string>
            {
                [SourceRoleIdKey] = sourceRoleId.ToString(),
                [EmbeddingProfile.MetadataKey] = profile
            }
        };

    private async Task<bool> IsReindexPendingAsync(CancellationToken ct)
    {
        if (_maintenance is null) return false;
        var state = await _maintenance.GetStateAsync(ct);
        return state is { Completed: false };
    }

    private async Task<IReadOnlyList<string>> SummarizeAsync(
        AiSettings settings,
        IChatCompletionService? summaryChat,
        Kernel? summaryKernel,
        string transcript,
        string fallback,
        CancellationToken ct)
    {
        if (summaryChat is null || summaryKernel is null)
            return [NormalizeAutomaticMemory(fallback)];

        try
        {
            var history = new ChatHistory(
                "你是角色扮演长期记忆整理器。阅读并理解对话，按连续剧情或场景分段；每段只保留参与者、关键事件、结果、承诺或待办。" +
                "每条不超过50个中文字符，不逐句复述，不保留普通动作和气氛，不补充原文没有的信息。只输出JSON字符串数组，最多8条。");
            history.AddUserMessage($"请整理以下对话：\n{transcript}");
            var result = await summaryChat.GetChatMessageContentAsync(
                history,
                KernelFactory.CreateUtilityExecutionSettings(settings, 0.1, maxTokens: 420),
                summaryKernel,
                ct);
            var parsed = ParseMemorySummaries(result.Content);
            if (parsed.Count > 0) return parsed;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Memory summary generation failed; using concise fallback.");
        }
        return [NormalizeAutomaticMemory(fallback)];
    }

    private async Task<string> SummarizeThreeTurnEventAsync(
        AiSettings settings,
        IChatCompletionService? summaryChat,
        Kernel? summaryKernel,
        string transcript,
        string fallback,
        CancellationToken ct)
    {
        if (summaryChat is null || summaryKernel is null)
            return NormalizeAutomaticMemory(fallback);

        try
        {
            var history = new ChatHistory(
                "你是角色扮演三轮记忆整理器。必须综合全部三轮，只保留会影响后续的角色、专名、地点、结果、承诺和待办。" +
                "不要只概括第一轮；用尽量短的并列短语覆盖不同关键事件。事件摘要不超过28个中文字符。" +
                "只输出仅含一个字符串的JSON数组，不写Markdown或解释。不要补充原文没有的信息。");
            history.AddUserMessage($"请把以下完整三轮合并为一条事件摘要：\n{transcript}");
            var result = await summaryChat.GetChatMessageContentAsync(
                history,
                KernelFactory.CreateUtilityExecutionSettings(settings, 0.1, maxTokens: 160),
                summaryKernel,
                ct);
            var parsed = ParseMemorySummaries(result.Content);
            if (parsed.Count > 0) return parsed[0];
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Three-turn memory summarization failed; using concise fallback.");
        }
        return NormalizeAutomaticMemory(fallback);
    }

    internal static IReadOnlyList<string> ParseMemorySummaries(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return Array.Empty<string>();
        var values = new List<string>();
        var start = raw.IndexOf('[');
        var end = raw.LastIndexOf(']');
        if (start >= 0 && end > start)
        {
            try
            {
                using var json = JsonDocument.Parse(raw[start..(end + 1)]);
                if (json.RootElement.ValueKind == JsonValueKind.Array)
                {
                    values.AddRange(json.RootElement.EnumerateArray()
                        .Where(item => item.ValueKind == JsonValueKind.String)
                        .Select(item => item.GetString() ?? string.Empty));
                }
            }
            catch (JsonException)
            {
                // Some providers occasionally return bullet text around malformed JSON.
            }
        }
        if (values.Count == 0)
            values.AddRange(raw.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries));

        return values
            .Select(NormalizeAutomaticMemory)
            .Where(value => value.Length > 0)
            .Distinct(StringComparer.Ordinal)
            .Take(8)
            .ToList();
    }

    internal static string NormalizeAutomaticMemory(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return string.Empty;
        var normalized = Regex.Replace(value, @"\[\[suggested-reply:[^\]]+\]\]", string.Empty);
        normalized = string.Join(" ", normalized.Split((char[]?)null,
            StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));
        normalized = Regex.Replace(normalized,
            @"^(?:[-*•\d.、\s]+)?(?:场景摘要|对话摘要|摘要|记忆)\s*[：:]\s*", string.Empty);
        normalized = normalized.Trim('"', '\'', '“', '”', '[', ']', ' ');
        if (normalized.Length <= 50) return normalized;
        return normalized[..49].TrimEnd('，', '、', '；', '：', ' ') + "…";
    }

    private static string FormatBatchForSummary(IReadOnlyList<Message> batch)
    {
        var sb = new StringBuilder();
        foreach (var message in batch.Where(message => message.Author != MessageAuthor.System))
        {
            var content = message.Content.Trim();
            if (content.Length == 0) continue;
            if (content.Length > 500) content = content[..500];
            var line = $"{(message.Author == MessageAuthor.User ? "用户" : "角色")}：{content}\n";
            if (sb.Length + line.Length > 16000) break;
            sb.Append(line);
        }
        return sb.ToString().Trim();
    }

    private static string BuildFallbackSummary(IReadOnlyList<Message> messages)
    {
        var contents = messages
            .Where(message => message.Author != MessageAuthor.System)
            .Select(message => CleanFallbackText(message.Content))
            .Where(content => content.Length > 0)
            .TakeLast(2);
        return NormalizeAutomaticMemory(string.Join("；", contents));
    }

    private static string BuildFallbackSummary(string text)
    {
        var pieces = Regex.Split(text, @"(?:\r?\n)+|(?<=[。！？])")
            .Select(CleanFallbackText)
            .Where(piece => piece.Length > 0)
            .TakeLast(2);
        return NormalizeAutomaticMemory(string.Join("；", pieces));
    }

    private static string CleanFallbackText(string text)
    {
        var normalized = Regex.Replace(text, @"\[\[suggested-reply:[^\]]+\]\]", string.Empty);
        normalized = Regex.Replace(normalized, @"^(?:用户|AI|角色)\s*[：:]\s*", string.Empty);
        normalized = string.Join(" ", normalized.Split((char[]?)null,
            StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));
        return normalized.Trim();
    }
}
