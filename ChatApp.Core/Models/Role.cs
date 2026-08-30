namespace ChatApp.Core.Models;

/// <summary>
/// An AI character with persona, speaking style and background.
/// </summary>
public class Role
{
    public const int CurrentPromptTemplateVersion = 1;

    public int Id { get; set; }

    public string Name { get; set; } = string.Empty;

    /// <summary>Avatar: an emoji glyph, a base64 data URI, or a local file path.</summary>
    public string Avatar { get; set; } = string.Empty;

    /// <summary>Free-form description shown in the role list.</summary>
    public string Description { get; set; } = string.Empty;

    /// <summary>Background / world setting injected into the system prompt.</summary>
    public string Background { get; set; } = string.Empty;

    /// <summary>The identity or relationship the human user plays opposite this AI role.</summary>
    public string UserPersona { get; set; } = string.Empty;

    /// <summary>Personality traits injected into the system prompt.</summary>
    public string Personality { get; set; } = string.Empty;

    /// <summary>Speaking style description injected into the system prompt.</summary>
    public string SpeakingStyle { get; set; } = string.Empty;

    /// <summary>Full assembled system prompt. When empty, it is built from the fields above.</summary>
    public string SystemPrompt { get; set; } = string.Empty;

    /// <summary>
    /// Authored multi-turn dialogue examples used only to demonstrate the role's
    /// conversational style. They are never treated as a source of world facts.
    /// </summary>
    public string DialogueExamples { get; set; } = string.Empty;

    /// <summary>Greeting message sent when a conversation starts.</summary>
    public string Greeting { get; set; } = string.Empty;

    /// <summary>
    /// Version of the immutable role-play startup template used for this role.
    /// Zero preserves the legacy prompt behavior for roles created before v1.3.7.
    /// </summary>
    public int PromptTemplateVersion { get; set; }

    /// <summary>P2: affinity score (0-100), default 50.</summary>
    public int Affinity { get; set; } = 50;

    /// <summary>True for factory-seeded roles, false for user-created roles.</summary>
    public bool IsPreset { get; set; } = true;

    /// <summary>Knowledge-grounded scene roles are persisted for history/memory but hidden from the role library.</summary>
    public bool IsHiddenSceneRole { get; set; }

    public string SceneSourceDocumentIds { get; set; } = string.Empty;

    public int? CreatedForSceneSessionId { get; set; }

    /// <summary>UI-only count populated by the role list; not persisted by EF Core.</summary>
    [System.ComponentModel.DataAnnotations.Schema.NotMapped]
    public int KnowledgeGroupCount { get; set; }

    [System.ComponentModel.DataAnnotations.Schema.NotMapped]
    public bool HasNoKnowledgeGroups => KnowledgeGroupCount == 0;

    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
}
