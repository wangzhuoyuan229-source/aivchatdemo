using CommunityToolkit.Mvvm.ComponentModel;
using ChatApp.Core.Models;
using System.Collections.ObjectModel;

namespace ChatApp.UI.ViewModels;

/// <summary>A knowledge citation tag rendered under an assistant reply.</summary>
public class ChatCitationViewModel
{
    public int DocumentId { get; init; }
    public string Title { get; init; } = string.Empty;
    public string DisplayText => $"📄 {(string.IsNullOrWhiteSpace(Title) ? $"文档 #{DocumentId}" : Title)}";
}

/// <summary>A single message bubble shown in the chat (display wrapper around a message).</summary>
public partial class ChatBubbleViewModel : ViewModelBase
{
    [ObservableProperty] private string _content = string.Empty;
    [ObservableProperty] private bool _isStreaming;
    [ObservableProperty] private bool _canRegenerate;
    [ObservableProperty] private bool _canEdit;
    [ObservableProperty] private bool _canRecall;
    [ObservableProperty] private string _suggestedRepliesText = string.Empty;

    public int Id { get; set; }
    public MessageAuthor Author { get; init; }
    public bool IsUser => Author == MessageAuthor.User;
    public bool IsAssistant => Author == MessageAuthor.Assistant;
    public string Avatar { get; init; } = "🤖";
    public string RoleName { get; init; } = string.Empty;
    /// <summary>True for bubbles in a group chat — shows the speaker name label.</summary>
    public bool IsGroupBubble { get; init; }
    public DateTime CreatedAt { get; init; } = DateTime.UtcNow;
    public string TimeText => CreatedAt.ToLocalTime().ToString("HH:mm");
    public string NarrativeTimeText { get; init; } = string.Empty;
    public string SceneName { get; init; } = string.Empty;
    public bool HasNarrativeContext => NarrativeTimeText.Length > 0 || SceneName.Length > 0;
    public string NarrativeContextText => string.Join(" · ", new[] { NarrativeTimeText, SceneName }
        .Where(value => !string.IsNullOrWhiteSpace(value)));

    public ObservableCollection<ChatAttachmentViewModel> Attachments { get; } = new();

    public ObservableCollection<ChatCitationViewModel> Citations { get; } = new();

    /// <summary>True when at least one citation tag exists (drives visibility in XAML).</summary>
    public bool HasCitations => Citations.Count > 0;
    public bool HasSuggestedReplies => SuggestedRepliesText.Length > 0;

    public ChatBubbleViewModel()
    {
        Citations.CollectionChanged += (_, _) => OnPropertyChanged(nameof(HasCitations));
    }

    public void SetAttachments(IEnumerable<MessageAttachment> attachments)
    {
        Attachments.Clear();
        foreach (var attachment in attachments.Where(a => a.Kind == MessageAttachmentKind.Image))
            Attachments.Add(new ChatAttachmentViewModel(attachment));
    }

    public void SetSuggestedReplies(Message message)
    {
        var options = message.GetSuggestedReplyList();
        SuggestedRepliesText = options.Count == 0
            ? string.Empty
            : "可参考：" + string.Join(" · ", options);
        OnPropertyChanged(nameof(HasSuggestedReplies));
    }
}
