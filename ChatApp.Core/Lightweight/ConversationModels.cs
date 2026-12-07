namespace ChatApp.Core.Lightweight;

public sealed class ChatConnection(string endpoint, string model, string apiKey)
{
    public string Endpoint { get; } = endpoint;
    public string Model { get; } = model;
    public string ApiKey { get; } = apiKey;
}

public sealed record Conversation(int Id, string Title, ConversationMode Mode = ConversationMode.Normal, int Revision = 0,
    DateTimeOffset? CreatedAt = null, ConversationTitleState TitleState = ConversationTitleState.Legacy, int ForgottenThrough = 0);
public enum ConversationTitleState { Legacy, Pending, Automatic, Manual, Failed }
public sealed record ConversationTitleDraft(int ConversationId, int Generation, int Attempts, string? UserText, string? ReplyText);
public sealed record StoredMessage(int Id, bool IsAssistant, string Content, bool Director = false, string Sources = "[]", bool Continuation = false, bool Pending = false, string? GenerationInput = null, bool Archived = false, int SelectedVersion = 0);
public sealed record ReplyVersion(int Number, string Content, bool Selected);
public sealed record ConversationSummary(int ThroughMessageId, string Text);
public sealed record MemoryFact(string Text, string[] Keywords, string Subject = "", string Attribute = "", int Evidence = 0, int? EvidenceVersion = null);
public sealed record LocalMemory(int Id, MemoryFact Fact, bool Current, bool Manual, bool Locked);
public sealed record MemoryChoice(int Id, int SourceConversationId, string SourceTitle, string Content, bool Selected);

public enum ConversationMode { Normal, Author }

public sealed record MemoryCandidate(int Id, int SourceConversationId, MemoryFact Fact, bool Manual = false);
public sealed record MemorySource(int Id, string Title, bool Selected);
public sealed record StoryProfile(string UserCharacter, string Setting);
public sealed record StoryCharacter(string Name, string Notes, bool BlockReturn, string SourceUrl = "");
public sealed record LoreArticle(string Title, string Url, string Extract);
