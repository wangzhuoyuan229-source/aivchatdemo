using System.Text.Json;
using System.Text.RegularExpressions;
using ChatApp.Core.Models;
using ChatApp.Core.Services;
using Microsoft.Extensions.Logging;
using Microsoft.SemanticKernel;
using Microsoft.SemanticKernel.ChatCompletion;

namespace ChatApp.AI.SemanticKernel;

/// <summary>Pre-generation scene router. It never emits user-visible prose.</summary>
public sealed class SceneDirectorService : ISceneDirectorService
{
    private readonly IConfigurationService _configuration;
    private readonly IChatHistoryService _history;
    private readonly IRoleService _roles;
    private readonly IKnowledgeService _knowledge;
    private readonly ILogger<SceneDirectorService> _logger;

    public SceneDirectorService(IConfigurationService configuration, IChatHistoryService history,
        IRoleService roles, IKnowledgeService knowledge, ILogger<SceneDirectorService> logger)
    {
        _configuration = configuration;
        _history = history;
        _roles = roles;
        _knowledge = knowledge;
        _logger = logger;
    }

    public async Task<SceneDecision> AnalyzePrivateAsync(
        Conversation conversation, Role mainRole, string userText, CancellationToken ct = default)
    {
        var allRoles = await _roles.GetAllIncludingHiddenAsync(ct);
        var guests = allRoles.Where(r => r.Id != mainRole.Id).ToList();
        var explicitIds = guests.Where(r => ContainsRoleName(userText, r.Name)).Select(r => r.Id).ToList();

        if (explicitIds.Count == 0)
        {
            var hidden = await TryCreateKnowledgeRoleAsync(mainRole, userText, ct);
            if (hidden is not null)
            {
                guests.Add(hidden);
                explicitIds.Add(hidden.Id);
            }
        }

        var modelDecision = await AnalyzeWithModelAsync(conversation, mainRole, guests, userText, false, ct);
        if (modelDecision is not null)
        {
            var entering = modelDecision.EnteringRoleIds.Where(id => guests.Any(r => r.Id == id)).Distinct().ToList();
            if (entering.Count > 0 && modelDecision.Action == SceneAction.Open)
                return modelDecision with { EnteringRoleIds = entering };
        }

        // Safe fallback only for an explicit arrival/interaction cue. A bare mention does not create a group.
        if (explicitIds.Count > 0 && Regex.IsMatch(userText,
                @"(走进|进来|过来|到了|来到|叫来|喊来|带上|一起|加入|看向|望向|问向|对着|去找|找到了)"))
        {
            return new SceneDecision(SceneAction.Open, explicitIds, Array.Empty<int>(), explicitIds,
                InferLocation(userText), "用户明确引入角色");
        }
        return None();
    }

    public async Task<SceneDecision> AnalyzeSceneAsync(Conversation conversation, string userText, CancellationToken ct = default)
    {
        var members = await _history.GetMembersAsync(conversation.Id, ct);
        var allRoles = await _roles.GetAllIncludingHiddenAsync(ct);
        var present = allRoles.Where(r => members.Any(m => m.RoleId == r.Id)).ToList();
        var mainRoleId = present.FirstOrDefault()?.Id ?? 0;
        var mainRole = allRoles.FirstOrDefault(r => r.Id == mainRoleId) ?? present.First();
        var targets = present.Where(r => ContainsRoleName(userText, r.Name)).Select(r => r.Id).ToList();
        // Explicit user-authored closure is authoritative and must not be overridden by a probabilistic director.
        if (IsExplicitSceneClosure(userText))
            return new SceneDecision(SceneAction.Close, Array.Empty<int>(), present.Skip(1).Select(r => r.Id).ToList(), targets,
                conversation.SceneLocation, "用户明确结束多角色场景");

        var decision = await AnalyzeWithModelAsync(conversation, mainRole, allRoles, userText, true, ct);
        if (decision is not null && decision.Action != SceneAction.None) return decision;

        var entering = allRoles.Where(r => members.All(m => m.RoleId != r.Id) && ContainsRoleName(userText, r.Name))
            .Select(r => r.Id).ToList();
        if (entering.Count > 0 && Regex.IsMatch(userText, @"(走进|进来|过来|到了|来到|叫来|喊来|带上|一起|加入|看向|望向|问向|对着|去找|找到了)"))
            return new SceneDecision(SceneAction.Continue, entering, Array.Empty<int>(), entering,
                InferLocation(userText, conversation.SceneLocation), "用户在当前场景引入新角色");
        return new SceneDecision(SceneAction.Continue, Array.Empty<int>(), Array.Empty<int>(), targets,
            InferLocation(userText, conversation.SceneLocation), "继续当前场景");
    }

    private async Task<SceneDecision?> AnalyzeWithModelAsync(Conversation conversation, Role mainRole,
        IReadOnlyList<Role> candidates, string userText, bool activeScene, CancellationToken ct)
    {
        try
        {
            var settings = await _configuration.LoadAsync(ct);
            if (string.IsNullOrWhiteSpace(settings.ApiKey) || string.IsNullOrWhiteSpace(settings.ChatModel)) return null;
            var recent = await _history.GetMessagesAsync(conversation.Id, 16, ct);
            var transcript = string.Join("\n", recent.Select(m =>
                $"[{(m.Author == MessageAuthor.User ? "用户" : m.SpeakerNameSnapshot.Length > 0 ? m.SpeakerNameSnapshot : "角色")}] {m.Content}"));
            var roleLines = string.Join("\n", candidates.Select(r => $"{r.Id}:{r.Name}（{r.Description}）"));
            var system = "你是角色扮演场景调度器，只输出一个JSON对象，不写剧情。" +
                "只有角色在当前时空中实际出现并能参与对话时才进入；仅提到、回忆、计划以后去找，不算入镜。" +
                "用户括号内的动作、注视、点名决定targetRoleIds并优先发言。" +
                "可在工作、会议、医疗、用餐、休息等合理节点自主引入角色，但必须服务剧情且不能频繁。" +
                "activeScene=false时action只能none/open；true时可continue/close。其他角色全部离场、明确散会或时间地点硬切换才close。" +
                "JSON字段：action, enteringRoleIds, leavingRoleIds, targetRoleIds, location, reason, summary。角色ID只能取候选列表。";
            var prompt = $"activeScene={activeScene.ToString().ToLowerInvariant()}\n主角色={mainRole.Id}:{mainRole.Name}\n候选角色：\n{roleLines}\n" +
                $"当前地点={conversation.SceneLocation}\n最近记录：\n{transcript}\n最新用户输入：{userText}";
            var kernel = KernelFactory.Build(settings);
            var chat = kernel.GetRequiredService<IChatCompletionService>();
            var history = new ChatHistory(system);
            history.AddUserMessage(prompt);
            var result = await chat.GetChatMessageContentAsync(history,
                KernelFactory.CreateChatExecutionSettings(settings, 0.1), kernel, ct);
            return ParseDecision(result.Content, activeScene);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Scene director failed; using deterministic fallback.");
            return null;
        }
    }

    internal static SceneDecision? ParseDecision(string? raw, bool activeScene)
    {
        if (string.IsNullOrWhiteSpace(raw)) return null;
        var start = raw.IndexOf('{');
        var end = raw.LastIndexOf('}');
        if (start < 0 || end <= start) return null;
        try
        {
            using var json = JsonDocument.Parse(raw[start..(end + 1)]);
            var root = json.RootElement;
            var actionText = root.TryGetProperty("action", out var actionElement) ? actionElement.GetString() : null;
            var action = actionText?.ToLowerInvariant() switch
            {
                "open" or "enter" or "start" => SceneAction.Open,
                "continue" or "stay" or "keep" => SceneAction.Continue,
                "close" or "exit" or "end" => SceneAction.Close,
                _ => SceneAction.None
            };
            if (!activeScene && action is SceneAction.Continue or SceneAction.Close) action = SceneAction.None;
            return new SceneDecision(action, ReadIds(root, "enteringRoleIds"), ReadIds(root, "leavingRoleIds"),
                ReadIds(root, "targetRoleIds"), ReadText(root, "location"), ReadText(root, "reason"), ReadText(root, "summary"));
        }
        catch (JsonException) { return null; }
    }

    private async Task<Role?> TryCreateKnowledgeRoleAsync(Role mainRole, string userText, CancellationToken ct)
    {
        var match = Regex.Match(userText, @"(?:找|叫|喊|看向|望向|问|带上|和|与|让)(?<name>[\p{L}·]{2,8})");
        if (!match.Success) return null;
        var name = match.Groups["name"].Value.TrimEnd('来', '去');
        if (name.Length < 2) return null;
        var groupIds = await _roles.GetKnowledgeGroupIdsAsync(mainRole.Id, ct);
        if (groupIds.Count == 0) return null;
        var matchedChunks = new List<(int DocumentId, string Content)>();
        foreach (var groupId in groupIds)
        {
            foreach (var document in await _knowledge.ListDocumentsByGroupAsync(groupId, ct))
            {
                foreach (var chunk in await _knowledge.GetChunksAsync(document.Id, ct))
                {
                    if (chunk.Content.Contains(name, StringComparison.Ordinal))
                        matchedChunks.Add((document.Id, chunk.Content));
                    if (matchedChunks.Count >= 3) break;
                }
                if (matchedChunks.Count >= 3) break;
            }
            if (matchedChunks.Count >= 3) break;
        }
        if (matchedChunks.Count == 0) return null;

        var role = await _roles.CreateAsync(new Role
        {
            Name = name,
            Description = "由当前角色知识库建立的临时场景角色",
            Background = string.Join("\n\n", matchedChunks.Select(x => x.Content).Distinct()).Length > 4000
                ? string.Join("\n\n", matchedChunks.Select(x => x.Content).Distinct())[..4000]
                : string.Join("\n\n", matchedChunks.Select(x => x.Content).Distinct()),
            UserPersona = mainRole.UserPersona,
            IsHiddenSceneRole = true,
            SceneSourceDocumentIds = MessageCitations.Format(matchedChunks.Select(x => x.DocumentId)),
            PromptTemplateVersion = Role.CurrentPromptTemplateVersion
        }, ct);
        await _roles.SetKnowledgeGroupIdsAsync(role.Id, groupIds, ct);
        return role;
    }

    private static IReadOnlyList<int> ReadIds(JsonElement root, string name) =>
        root.TryGetProperty(name, out var element) && element.ValueKind == JsonValueKind.Array
            ? element.EnumerateArray().Where(x => x.TryGetInt32(out _)).Select(x => x.GetInt32()).Where(x => x > 0).Distinct().ToList()
            : Array.Empty<int>();
    private static string ReadText(JsonElement root, string name) =>
        root.TryGetProperty(name, out var element) && element.ValueKind == JsonValueKind.String ? element.GetString()?.Trim() ?? "" : "";
    private static bool ContainsRoleName(string text, string roleName) =>
        roleName.Length > 0 && text.Contains(roleName, StringComparison.OrdinalIgnoreCase);
    internal static bool IsExplicitSceneClosure(string text) =>
        Regex.IsMatch(text, @"(都离开|散会|会议结束|各自离开|回到.*独处|只剩.*(?:我|我们|两人)|其他人都走)");
    private static string InferLocation(string text, string fallback = "当前场景")
    {
        var match = Regex.Match(text, @"(?:去|到|在|进入|来到)(?<place>[\p{L}]{2,12}(?:室|厅|区|部|办公室|食堂|宿舍|甲板|医疗部|实验室))");
        return match.Success ? match.Groups["place"].Value : fallback;
    }
    private static SceneDecision None() => new(SceneAction.None, Array.Empty<int>(), Array.Empty<int>(), Array.Empty<int>(), "", "无入镜事件");
}
