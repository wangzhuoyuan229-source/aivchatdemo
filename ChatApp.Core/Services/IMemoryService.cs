using ChatApp.Core.Models;

namespace ChatApp.Core.Services;

public sealed record MemoryReplyContext(
    IReadOnlyList<VectorSearchHit> LongTermMemories,
    string UnsummarizedContext);

/// <summary>
/// Long-term memory: derives memory fragments from conversation history,
/// embeds them and recalls the most relevant ones via the vector store (F4).
/// </summary>
public interface IMemoryService
{
    /// <summary>
    /// Before a role replies, processes every complete memory batch, recalls shared
    /// long-term memories and returns that role's still-unsummarized conversation context.
    /// </summary>
    Task<MemoryReplyContext> PrepareForReplyAsync(
        int conversationId,
        int roleId,
        string query,
        CancellationToken ct = default);

    /// <summary>
    /// Same as <see cref="PrepareForReplyAsync(int,int,string,CancellationToken)"/>,
    /// except messages already present in the caller's recent chat window can be
    /// excluded from the unsummarized context to avoid duplicated prompt content.
    /// </summary>
    Task<MemoryReplyContext> PrepareForReplyAsync(
        int conversationId,
        int roleId,
        string query,
        IReadOnlySet<int>? recentWindowMessageIds,
        CancellationToken ct = default) =>
        PrepareForReplyAsync(conversationId, roleId, query, ct);

    /// <summary>Returns pending role-scoped context without invoking embedding or a remote model.</summary>
    Task<string> GetUnsummarizedContextAsync(
        int conversationId,
        int roleId,
        CancellationToken ct = default) => Task.FromResult(string.Empty);

    /// <summary>Persists a shared memory and records which role triggered it.</summary>
    Task RememberAsync(int sourceRoleId, int? conversationId, string content, CancellationToken ct = default);

    /// <summary>Processes the latest messages of a conversation, embedding new memories if the batch threshold is reached.</summary>
    Task ProcessConversationAsync(int conversationId, CancellationToken ct = default);

    /// <summary>Invalidates every derived memory whose summarized range contains or follows this turn.</summary>
    Task InvalidateFromTurnAsync(int dialogueTurnId, CancellationToken ct = default) => Task.CompletedTask;

    /// <summary>Recalls the Top-K most relevant fragments from the shared memory pool.</summary>
    Task<IReadOnlyList<VectorSearchHit>> RecallSharedAsync(string query, CancellationToken ct = default);

    Task<IReadOnlyList<MemoryEntry>> ListAllAsync(CancellationToken ct = default);

    /// <summary>Updates a memory fragment's content and re-embeds its vector.</summary>
    Task UpdateAsync(int memoryId, string content, CancellationToken ct = default);

    Task ForgetAsync(int memoryId, CancellationToken ct = default);

    Task ClearAllAsync(CancellationToken ct = default);
}
