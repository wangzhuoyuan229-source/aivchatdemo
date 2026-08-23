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
    private const string SharedScope = "memory:shared";
    private const string SourceRoleIdKey = "sourceRoleId";
    private const string SourceRoleNameKey = "sourceRoleName";
    private readonly IDbContextFactory<AppDbContext> _factory;
    private readonly IEmbeddingService _embedding;
    private readonly IVectorStore _vectors;
    private readonly IChatHistoryService _history;
    private readonly IConfigurationService _config;
    private readonly ILogger<MemoryService> _logger;

    /// <summary>Shared recall dedup so repeated similar questions skip embedding + search (3.3).</summary>
    private readonly ScopedQueryCache<IReadOnlyList<VectorSearchHit>> _recallCache = new();

    public MemoryService(
        IDbContextFactory<AppDbContext> factory,
        IEmbeddingService embedding,
        IVectorStore vectors,
        IChatHistoryService history,
        IConfigurationService config,
        ILogger<MemoryService> logger)
    {
        _factory = factory;
        _embedding = embedding;
        _vectors = vectors;
        _history = history;
        _config = config;
        _logger = logger;
    }

    public async Task<MemoryReplyContext> PrepareForReplyAsync(
        int conversationId,
        int roleId,
        string query,
        CancellationToken ct = default)
    {
        var settings = await _config.LoadAsync(ct);
        IReadOnlyList<VectorSearchHit> memories = Array.Empty<VectorSearchHit>();
        if (settings.EnableLongTermMemory)
        {
            try
            {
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
                memories = await RecallSharedAsync(query, ct);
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
        }

        var unsummarizedContext = await BuildUnsummarizedContextAsync(conversationId, roleId, ct);
        return new MemoryReplyContext(memories, unsummarizedContext);
    }

    public async Task RememberAsync(int sourceRoleId, int? conversationId, string content, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(content)) return;
        var vector = await _embedding.EmbedAsync(content, ct);
        var externalId = $"mem:{sourceRoleId}:{Guid.NewGuid():N}";
        await _vectors.UpsertAsync(new VectorRecord
        {
            Id = externalId,
            Scope = SharedScope,
            Content = content,
            Embedding = vector,
            Metadata = new Dictionary<string, string> { [SourceRoleIdKey] = sourceRoleId.ToString() }
        }, ct);

        await using var db = await _factory.CreateDbContextAsync(ct);
        db.MemoryEntries.Add(new MemoryEntry
        {
            RoleId = sourceRoleId,
            ConversationId = conversationId,
            Content = content,
            ExternalId = externalId
        });
        await db.SaveChangesAsync(ct);
        _recallCache.InvalidateScope(SharedScope);
    }

    public async Task ProcessConversationAsync(int conversationId, CancellationToken ct = default)
    {
        var settings = await _config.LoadAsync(ct);
        var conv = await _history.GetConversationAsync(conversationId, ct);
        if (conv is null) return;

        if (conv.Type == ConversationType.Private && conv.RoleId is null) return;
        var progressKey = $"memconv:{conversationId}";
        var lastId = await ReadProgressAsync(progressKey, ct);

        Kernel? summaryKernel = null;
        IChatCompletionService? summaryChat = null;
        if (!string.IsNullOrWhiteSpace(settings.ApiKey) && !string.IsNullOrWhiteSpace(settings.ChatModel))
        {
            try
            {
                summaryKernel = KernelFactory.Build(settings);
                summaryChat = summaryKernel.GetRequiredService<IChatCompletionService>();
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Memory summarizer is unavailable; using concise deterministic fallback.");
            }
        }

        var storedCount = await CompressOversizedAutomaticMemoriesAsync(
            conversationId, settings, summaryChat, summaryKernel, ct);

        var newer = await _history.GetMessagesAsync(conversationId, int.MaxValue, ct);
        var pending = newer.Where(m => m.Id > lastId).ToList();
        var batchSize = Math.Max(2, settings.MemoryBatchSize);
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

    public async Task<IReadOnlyList<VectorSearchHit>> RecallSharedAsync(string query, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(query)) return Array.Empty<VectorSearchHit>();
        var key = NormalizeQuery(query);
        if (_recallCache.TryGet(SharedScope, key, out var cached))
            return await AddSourceRoleMetadataAsync(cached, ct);

        var settings = await _config.LoadAsync(ct);
        var qv = await _embedding.EmbedAsync(query, ct);
        var hits = await _vectors.SearchAsync(
            qv,
            SharedScope,
            settings.MemoryTopK,
            minScore: 0,
            allowedIds: null,
            ct: ct);
        var enrichedHits = await AddSourceRoleMetadataAsync(hits, ct);
        _recallCache.Set(SharedScope, key, enrichedHits);
        return enrichedHits;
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
            var vector = await _embedding.EmbedAsync(normalized, ct);
            await _vectors.UpsertAsync(new VectorRecord
            {
                Id = entry.ExternalId,
                Scope = SharedScope,
                Content = normalized,
                Embedding = vector,
                Metadata = new Dictionary<string, string> { [SourceRoleIdKey] = entry.RoleId.ToString() }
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
        db.MemoryEntries.Remove(entry);
        await db.SaveChangesAsync(ct);
        _recallCache.InvalidateScope(SharedScope);
    }

    public async Task ClearAllAsync(CancellationToken ct = default)
    {
        await _vectors.DeleteByScopeAsync(SharedScope, ct);
        await using var db = await _factory.CreateDbContextAsync(ct);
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
        CancellationToken ct)
    {
        var conversation = await _history.GetConversationAsync(conversationId, ct);
        if (conversation is null) return string.Empty;
        var lastId = await ReadProgressAsync($"memconv:{conversationId}", ct);
        var pending = (await _history.GetMessagesAsync(conversationId, int.MaxValue, ct))
            .Where(message => message.Id > lastId && message.Author != MessageAuthor.System);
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

        var storedCount = 0;
        foreach (var sourceBatch in sourceBatches)
        {
            var transcript = FormatBatchForSummary(sourceBatch.Messages);
            if (transcript.Length == 0) continue;
            var fallback = BuildFallbackSummary(sourceBatch.Messages);
            var summaries = await SummarizeAsync(settings, summaryChat, summaryKernel, transcript, fallback, ct);
            storedCount += await UpsertAutomaticMemoriesAsync(
                sourceBatch.RoleId, conversationId, batch[0].Id.ToString(), summaries, ct);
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

            var vectors = await _embedding.EmbedBatchAsync(summaries, ct);
            var records = new List<VectorRecord>(summaries.Count);
            for (var index = 0; index < summaries.Count; index++)
            {
                var externalId = index == 0 ? entry.ExternalId : $"{entry.ExternalId}:summary:{index}";
                records.Add(CreateMemoryRecord(externalId, entry.RoleId, summaries[index], vectors[index]));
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
            records.Add(CreateMemoryRecord(externalId, sourceRoleId, summaries[index], vectors[index]));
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

    private static VectorRecord CreateMemoryRecord(string externalId, int sourceRoleId, string content, float[] vector) =>
        new()
        {
            Id = externalId,
            Scope = SharedScope,
            Content = content,
            Embedding = vector,
            Metadata = new Dictionary<string, string> { [SourceRoleIdKey] = sourceRoleId.ToString() }
        };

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
                KernelFactory.CreateChatExecutionSettings(settings, 0.1, maxTokens: 420),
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
