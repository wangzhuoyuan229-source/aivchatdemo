using ChatApp.Core.Models;
using ChatApp.Core.Settings;
using Microsoft.EntityFrameworkCore;

namespace ChatApp.Infrastructure.Data;

/// <summary>Simple key-value setting row for persisting <see cref="AiSettings"/> as JSON.</summary>
public class Setting
{
    public string Key { get; set; } = string.Empty;
    public string Value { get; set; } = string.Empty;
}

public class AppDbContext : DbContext
{
    public DbSet<Role> Roles => Set<Role>();
    public DbSet<Conversation> Conversations => Set<Conversation>();
    public DbSet<ConversationMember> ConversationMembers => Set<ConversationMember>();
    public DbSet<SceneSession> SceneSessions => Set<SceneSession>();
    public DbSet<SceneSessionParticipant> SceneSessionParticipants => Set<SceneSessionParticipant>();
    public DbSet<StorySession> StorySessions => Set<StorySession>();
    public DbSet<DialogueTurn> DialogueTurns => Set<DialogueTurn>();
    public DbSet<NarrativeTimelineEvent> NarrativeTimelineEvents => Set<NarrativeTimelineEvent>();
    public DbSet<Message> Messages => Set<Message>();
    public DbSet<MessageAttachment> MessageAttachments => Set<MessageAttachment>();
    public DbSet<MemoryEntry> MemoryEntries => Set<MemoryEntry>();
    public DbSet<MemoryCheckpoint> MemoryCheckpoints => Set<MemoryCheckpoint>();
    public DbSet<MemoryEntryParticipant> MemoryEntryParticipants => Set<MemoryEntryParticipant>();
    public DbSet<KnowledgeDocument> KnowledgeDocuments => Set<KnowledgeDocument>();
    public DbSet<KnowledgeChunk> KnowledgeChunks => Set<KnowledgeChunk>();
    public DbSet<KnowledgeGroup> KnowledgeGroups => Set<KnowledgeGroup>();
    public DbSet<RoleKnowledgeGroup> RoleKnowledgeGroups => Set<RoleKnowledgeGroup>();
    public DbSet<Setting> Settings => Set<Setting>();

    public AppDbContext(DbContextOptions<AppDbContext> options) : base(options) { }

    protected override void OnModelCreating(ModelBuilder b)
    {
        b.Entity<Setting>(e => e.HasKey(x => x.Key));

        b.Entity<Role>(e =>
        {
            e.Property(x => x.Avatar).HasDefaultValue("");
            e.Property(x => x.Description).HasDefaultValue("");
            e.Property(x => x.Background).HasDefaultValue("");
            e.Property(x => x.UserPersona).HasDefaultValue("");
            e.Property(x => x.Personality).HasDefaultValue("");
            e.Property(x => x.SpeakingStyle).HasDefaultValue("");
            e.Property(x => x.SystemPrompt).HasDefaultValue("");
            e.Property(x => x.DialogueExamples).HasDefaultValue("");
            e.Property(x => x.Greeting).HasDefaultValue("");
            e.Property(x => x.PromptTemplateVersion).HasDefaultValue(0);
            e.Property(x => x.IsHiddenSceneRole).HasDefaultValue(false);
            e.Property(x => x.SceneSourceDocumentIds).HasDefaultValue("");
            e.HasIndex(x => x.CreatedForSceneSessionId);
        });

        b.Entity<RoleKnowledgeGroup>(e =>
        {
            e.HasKey(x => new { x.RoleId, x.KnowledgeGroupId });
            e.HasIndex(x => x.RoleId);
            e.HasIndex(x => x.KnowledgeGroupId);
        });

        b.Entity<Message>(e =>
        {
            e.HasIndex(x => x.ConversationId);
            e.HasIndex(x => new { x.ConversationId, x.Id });
            e.Property(x => x.Content).IsRequired();
            e.Property(x => x.CitedDocumentIds).HasDefaultValue("");
            e.Property(x => x.SuggestedReplies).HasDefaultValue("");
            e.Property(x => x.SpeakerNameSnapshot).HasDefaultValue("");
            e.Property(x => x.SpeakerAvatarSnapshot).HasDefaultValue("");
            e.Property(x => x.SceneNameSnapshot).HasDefaultValue("");
            e.HasIndex(x => x.SceneSessionId);
            e.HasIndex(x => x.DialogueTurnId);
            e.HasMany(x => x.Attachments)
                .WithOne(x => x.Message)
                .HasForeignKey(x => x.MessageId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        b.Entity<MessageAttachment>(e =>
        {
            e.HasIndex(x => x.MessageId);
            e.Property(x => x.StorageKey).HasDefaultValue("");
            e.Property(x => x.MimeType).HasDefaultValue("");
            e.Property(x => x.FileName).HasDefaultValue("");
            e.Property(x => x.Title).HasDefaultValue("");
            e.Property(x => x.Caption).HasDefaultValue("");
        });

        b.Entity<Conversation>(e =>
        {
            e.HasIndex(x => x.RoleId);
            e.HasIndex(x => new { x.IsPinned, x.UpdatedAt });
            e.Property(x => x.Title).HasDefaultValue("");
            e.Property(x => x.Avatar).HasDefaultValue("");
            e.Property(x => x.IsPinned).HasDefaultValue(false);
            e.Property(x => x.Origin).HasDefaultValue(ConversationOrigin.Manual);
            e.Property(x => x.SceneLocation).HasDefaultValue("");
            e.Property(x => x.SceneName).HasDefaultValue("");
            e.HasIndex(x => x.ParentConversationId);
            e.HasIndex(x => x.SceneSessionId);
            e.HasIndex(x => x.StorySessionId);
        });

        b.Entity<ConversationMember>(e =>
        {
            e.HasIndex(x => x.ConversationId);
            e.HasIndex(x => x.RoleId);
            e.Property(x => x.JoinedAt).HasDefaultValueSql("CURRENT_TIMESTAMP");
            e.Property(x => x.Presence).HasDefaultValue(SceneParticipantPresence.Present);
            e.Property(x => x.EntrySource).HasDefaultValue(SceneParticipantSource.Manual);
        });

        b.Entity<SceneSession>(e =>
        {
            e.HasIndex(x => x.ParentConversationId);
            e.HasIndex(x => x.TransientConversationId);
            e.Property(x => x.Location).HasDefaultValue("");
            e.Property(x => x.SceneName).HasDefaultValue("");
            e.Property(x => x.DisplayTime).HasDefaultValue("");
            e.Property(x => x.CurrentTitle).HasDefaultValue("");
            e.Property(x => x.FinalTitleSnapshot).HasDefaultValue("");
            e.Property(x => x.Summary).HasDefaultValue("");
            e.Property(x => x.ClosureReason).HasDefaultValue("");
        });

        b.Entity<SceneSessionParticipant>(e =>
        {
            e.HasIndex(x => x.SceneSessionId);
            e.HasIndex(x => new { x.SceneSessionId, x.RoleId }).IsUnique();
            e.Property(x => x.RoleNameSnapshot).HasDefaultValue("");
            e.Property(x => x.RoleAvatarSnapshot).HasDefaultValue("");
        });

        b.Entity<StorySession>(e =>
        {
            e.HasIndex(x => x.ActiveSceneConversationId);
            e.HasIndex(x => x.ActiveSceneSessionId);
        });

        b.Entity<DialogueTurn>(e =>
        {
            e.HasIndex(x => new { x.StorySessionId, x.TurnIndex }).IsUnique();
            e.HasIndex(x => x.ConversationId);
            e.HasIndex(x => x.SceneSessionId);
            e.HasIndex(x => new { x.StorySessionId, x.MemoryScopeKind, x.MemoryScopeId, x.Status, x.TurnIndex });
            e.Property(x => x.SceneNameSnapshot).HasDefaultValue("");
            e.Property(x => x.LocationSnapshot).HasDefaultValue("");
        });

        b.Entity<NarrativeTimelineEvent>(e =>
        {
            e.HasIndex(x => x.StorySessionId);
            e.HasIndex(x => x.IdempotencyKey).IsUnique();
            e.Property(x => x.Reason).HasDefaultValue("");
            e.Property(x => x.IdempotencyKey).HasDefaultValue("");
        });

        b.Entity<MemoryEntry>(e =>
        {
            e.HasIndex(x => x.RoleId);
            e.HasIndex(x => x.StorySessionId);
            e.HasIndex(x => new { x.StorySessionId, x.ScopeKind, x.ScopeId, x.StartTurnIndex, x.EndTurnIndex }).IsUnique();
            e.Property(x => x.ExternalId).HasDefaultValue("");
            e.Property(x => x.SceneNameSnapshot).HasDefaultValue("");
            e.Property(x => x.ParticipantNamesSnapshot).HasDefaultValue("");
        });

        b.Entity<MemoryCheckpoint>(e =>
        {
            e.HasIndex(x => new { x.StorySessionId, x.ScopeKind, x.ScopeId }).IsUnique();
        });

        b.Entity<MemoryEntryParticipant>(e =>
        {
            e.HasIndex(x => x.MemoryEntryId);
            e.HasIndex(x => x.RoleId);
            e.HasIndex(x => new { x.MemoryEntryId, x.RoleId }).IsUnique();
        });

        b.Entity<KnowledgeDocument>(e =>
        {
            e.Property(x => x.Title).HasDefaultValue("");
            e.Property(x => x.FileName).HasDefaultValue("");
            e.Property(x => x.StorageKey).HasDefaultValue("");
            e.Property(x => x.MimeType).HasDefaultValue("");
            e.Property(x => x.SemanticDescription).HasDefaultValue("");
            e.Property(x => x.Tags).HasDefaultValue("");
            e.Property(x => x.DescriptionProvider).HasDefaultValue("");
            e.Property(x => x.DescriptionModel).HasDefaultValue("");
            e.Property(x => x.SourceRelativePath).HasDefaultValue("");
            e.HasIndex(x => x.GroupId);
        });

        b.Entity<KnowledgeChunk>(e =>
        {
            e.HasIndex(x => x.DocumentId);
            e.Property(x => x.ExternalId).HasDefaultValue("");
        });

        b.Entity<KnowledgeGroup>(e =>
        {
            e.Property(x => x.Name).IsRequired();
            e.HasIndex(x => x.Name).IsUnique();
        });
    }
}
