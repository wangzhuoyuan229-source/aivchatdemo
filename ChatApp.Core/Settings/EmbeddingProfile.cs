using System.Security.Cryptography;
using System.Text;

namespace ChatApp.Core.Settings;

public static class EmbeddingProfile
{
    public const string ReindexStateKey = "embedding-reindex-state";

    public static string CreateFingerprint(AiSettings settings)
    {
        var endpoint = (settings.ResolveEmbeddingApiBaseUrl() ?? string.Empty)
            .Trim().TrimEnd('/').ToLowerInvariant();
        var model = (settings.EmbeddingModel ?? string.Empty).Trim();
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes($"{endpoint}\n{model}"));
        return Convert.ToHexString(hash);
    }
}

public sealed class EmbeddingReindexState
{
    public string Profile { get; set; } = string.Empty;
    public int KnowledgeCursor { get; set; }
    public int MemoryCursor { get; set; }
    public bool KnowledgeCompleted { get; set; }
    public bool MemoryCompleted { get; set; }
    public bool Completed { get; set; }
}
