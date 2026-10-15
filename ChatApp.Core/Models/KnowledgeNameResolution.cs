namespace ChatApp.Core.Models;

public sealed record KnowledgeNameMatch(string Mention, string CanonicalName);

public sealed record KnowledgeNameAmbiguity(string Mention, IReadOnlyList<string> Candidates);

/// <summary>Interprets a mention without changing the original user message or source documents.</summary>
public sealed class KnowledgeNameResolution
{
    public string Text { get; init; } = string.Empty;

    public IReadOnlyList<KnowledgeNameMatch> Matches { get; init; } = Array.Empty<KnowledgeNameMatch>();

    public IReadOnlyList<KnowledgeNameAmbiguity> Ambiguities { get; init; } = Array.Empty<KnowledgeNameAmbiguity>();
}
