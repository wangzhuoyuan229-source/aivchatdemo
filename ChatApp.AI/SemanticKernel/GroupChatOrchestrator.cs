using System.Globalization;
using System.Text;
using ChatApp.AI.Caching;
using ChatApp.AI.Diagnostics;
using ChatApp.Core.Models;
using ChatApp.Core.Services;
using ChatApp.Core.Settings;
using Microsoft.Extensions.Logging;
using Microsoft.SemanticKernel;
using Microsoft.SemanticKernel.ChatCompletion;
using Microsoft.SemanticKernel.Connectors.OpenAI;

namespace ChatApp.AI.SemanticKernel;

/// <summary>
/// Director for group chats. Persists the user message, picks speakers (round-robin
/// or hybrid director-LLM selection), assembles each speaker's context (its own
/// persona + shared long-term memory + role-scoped knowledge + a group transcript),
/// streams its reply, persists it, and appends it to the transcript so later
/// speakers can react to it.
/// </summary>
public class GroupChatOrchestrator : IGroupChatService
{
    private readonly IConfigurationService _config;
    private readonly IChatHistoryService _history;
    private readonly IRoleService _roles;
    private readonly IMemoryService _memory;
    private readonly IKnowledgeService _knowledge;
    private readonly ISceneDirectorService _sceneDirector;
    private readonly ISceneLifecycleService _sceneLifecycle;
    private readonly ILogger<GroupChatOrchestrator> _logger;
    private readonly IStoryRuntimeService? _storyRuntime;
    private readonly IRoleReferenceResolver? _roleResolver;
    private readonly Func<AiSettings, (Kernel Kernel, IChatCompletionService Chat)>? _runtimeFactory;

    /// <summary>Per-conversation+role knowledge recall dedup (3.3).</summary>
    private readonly ScopedQueryCache<KnowledgeRetrievalResult> _knowledgeCache = new();

    public GroupChatOrchestrator(
        IConfigurationService config,
        IChatHistoryService history,
        IRoleService roles,
        IMemoryService memory,
        IKnowledgeService knowledge,
        ISceneDirectorService sceneDirector,
        ISceneLifecycleService sceneLifecycle,
        ILogger<GroupChatOrchestrator> logger,
        IStoryRuntimeService? storyRuntime = null,
        IRoleReferenceResolver? roleResolver = null)
    {
        _config = config;
        _history = history;
        _roles = roles;
        _memory = memory;
        _knowledge = knowledge;
        _sceneDirector = sceneDirector;
        _sceneLifecycle = sceneLifecycle;
        _logger = logger;
        _storyRuntime = storyRuntime;
        _roleResolver = roleResolver;
    }

    internal GroupChatOrchestrator(
        IConfigurationService config,
        IChatHistoryService history,
        IRoleService roles,
        IMemoryService memory,
        IKnowledgeService knowledge,
        ISceneDirectorService sceneDirector,
        ISceneLifecycleService sceneLifecycle,
        ILogger<GroupChatOrchestrator> logger,
        Func<AiSettings, (Kernel Kernel, IChatCompletionService Chat)> runtimeFactory,
        IStoryRuntimeService? storyRuntime = null,
        IRoleReferenceResolver? roleResolver = null)
        : this(config, history, roles, memory, knowledge, sceneDirector, sceneLifecycle,
            logger, storyRuntime, roleResolver)
    {
        _runtimeFactory = runtimeFactory;
    }

    private async Task<(Conversation Conversation, ConversationPresentationSnapshot Presentation)?> TryApplyValidatedScenePlanAsync(
        Conversation currentConversation,
        SceneTurnPlan plan,
        Func<SceneOpenProposal, CancellationToken, Task<bool>>? confirmSceneOpenAsync,
        CancellationToken ct,
        bool sourceIsAssistant = false)
    {
        var requiresConfirmation = plan.EnteringRoles.Count > 0 ||
            SceneDirectorService.IsLocationChange(plan.Location, currentConversation.SceneLocation) ||
            sourceIsAssistant && plan.LeavingRoleIds.Count > 0;
        if (requiresConfirmation)
        {
            var leavingNames = new List<string>();
            foreach (var roleId in plan.LeavingRoleIds)
                if (await _roles.GetAsync(roleId, ct) is { } leavingRole)
                    leavingNames.Add(leavingRole.Name);
            var proposal = ChatOrchestrator.BuildSceneOpenProposal(
                plan.EnteringRoles.Select(role => role.Name).ToList(),
                plan.Location,
                plan.SceneName,
                initial: false,
                leavingRoleNames: leavingNames);
            if (confirmSceneOpenAsync is null || !await confirmSceneOpenAsync(proposal, ct))
                return null;
        }

        var source = sourceIsAssistant
            ? SceneParticipantSource.AiIntroduced
            : SceneParticipantSource.UserIntroduced;
        var existingGuests = plan.EnteringRoles
            .Where(role => role.ExistingRoleId.HasValue)
            .Select(role => (role.ExistingRoleId!.Value, source))
            .ToList();
        IReadOnlyList<PendingSceneRoleDraft> drafts = Array.Empty<PendingSceneRoleDraft>();
        if (plan.EnteringRoles.Any(role => role.RequiresMaterialization))
        {
            if (_roleResolver is null)
                throw new InvalidOperationException("缺少角色身份解析服务，无法安全创建临时角色。");
            var mainRoleId = await SceneConversationIdentity.ResolveMainRoleIdAsync(_history, currentConversation, ct);
            var mainRole = mainRoleId.HasValue ? await _roles.GetAsync(mainRoleId.Value, ct) : null;
            if (mainRole is null)
                throw new InvalidOperationException("当前场景缺少主角色。");
            drafts = await _roleResolver.PrepareMaterializationAsync(
                mainRole,
                plan.EnteringRoles,
                source,
                ct);
        }
        var conversation = await _sceneLifecycle.TransitionAsync(new SceneTransitionRequest(
            currentConversation.Id,
            existingGuests,
            plan.LeavingRoleIds,
            plan.Location,
            plan.SceneName,
            plan.Reason,
            drafts), ct);
        var presentation = await _sceneLifecycle.GetPresentationAsync(conversation.Id, ct);
        return (conversation, presentation);
    }

    /// <summary>
    /// Sends a group-chat turn. Location and membership transitions call
    /// <paramref name="confirmSceneOpenAsync"/> before
    /// <see cref="ISceneLifecycleService.TransitionAsync"/>; UI callers must pass a
    /// user-facing confirmation dialog. A null callback rejects the proposal.
    /// Presentation-only scene-name updates do not require another dialog.
    /// </summary>
    public async Task<GroupChatTurnResult> SendAsync(
        int conversationId,
        string userText,
        IProgress<GroupChatEvent>? progress = null,
        CancellationToken ct = default,
        IReadOnlyList<int>? mentionedRoleIds = null,
        bool persistUserMessage = true,
        Func<SceneOpenProposal, CancellationToken, Task<bool>>? confirmSceneOpenAsync = null,
        Func<NarrativeTimeAdvanceProposal, CancellationToken, Task<bool>>? confirmTimeAdvanceAsync = null)
    {
        if (string.IsNullOrWhiteSpace(userText))
            throw new ArgumentException("消息不能为空。", nameof(userText));

        var telemetry = new ChatTurnTelemetry { Scope = "group" };
        var turnStarted = ChatTurnTelemetry.StartTimestamp();

        var settings = await _config.LoadAsync(ct);
        if (string.IsNullOrWhiteSpace(settings.ApiKey) || string.IsNullOrWhiteSpace(settings.ChatModel))
            throw new InvalidOperationException("尚未配置 API Key 或聊天模型，请先打开设置。");

        var conv = await _history.GetConversationAsync(conversationId, ct)
            ?? throw new InvalidOperationException("会话不存在。");
        if (conv.Type != ConversationType.Group)
            throw new InvalidOperationException("该会话不是群聊。");

        DialogueTurn? dialogueTurn = null;
        StoryRuntimeSnapshot? storySnapshot = null;
        var assistantSceneCues = new List<string>();
        var suppressAssistantSceneProposal = false;
        var timeAdvanceDeclined = false;
        try
        {
            SceneDecision? sceneDecision = null;
            ConversationPresentationSnapshot? presentation = null;
            if (_storyRuntime is not null)
            {
                var initialSnapshot = await _storyRuntime.GetForConversationAsync(conversationId, ct);
                dialogueTurn = persistUserMessage
                    ? await _storyRuntime.StartTurnAsync(conversationId, ct)
                    : await _storyRuntime.AttachOpenTurnAsync(initialSnapshot.StorySessionId, conversationId, ct);
                storySnapshot = initialSnapshot;
            }

            if (persistUserMessage)
            {
                var userMessage = await _history.AddMessageAsync(new Message
                {
                    ConversationId = conversationId,
                    RoleId = 0,
                    Author = MessageAuthor.User,
                    Content = userText,
                    SceneSessionId = conv.SceneSessionId,
                    DialogueTurnId = dialogueTurn?.Id,
                    NarrativeDayIndex = storySnapshot?.DayIndex,
                    NarrativePeriod = storySnapshot?.Period,
                    NarrativeMinuteOfDay = storySnapshot?.MinuteOfDay,
                    SceneNameSnapshot = dialogueTurn?.SceneNameSnapshot ?? conv.SceneName,
                    TokenEstimate = EstimateTokens(userText, settings)
                }, ct);
                if (_storyRuntime is not null && dialogueTurn is not null)
                    await _storyRuntime.AttachUserMessageAsync(dialogueTurn.Id, userMessage.Id, ct);
            }

            // Confirm the clock before membership changes capture their Join/Left
            // snapshots. A rejected time proposal leaves those events at the old time.
            if (_storyRuntime is not null && dialogueTurn is not null)
            {
                var timeProposal = await _storyRuntime.PreviewTimeCueAsync(
                    dialogueTurn.Id, userText, NarrativeTimeAdvanceSource.User, ct);
                if (timeProposal is not null && confirmTimeAdvanceAsync is not null &&
                    await confirmTimeAdvanceAsync(timeProposal, ct))
                {
                    storySnapshot = await _storyRuntime.ApplyTimeCueAsync(dialogueTurn.Id, userText, ct);
                }
                else if (timeProposal is not null)
                {
                    timeAdvanceDeclined = true;
                }
            }
            conv = await _history.GetConversationAsync(conversationId, ct) ?? conv;

            if (conv.Origin == ConversationOrigin.AutoScene)
            {
                var sceneDirectorStarted = ChatTurnTelemetry.StartTimestamp();
                var scenePlan = await _sceneDirector.PlanSceneAsync(
                    conv,
                    userText,
                    SceneDecisionAuthor.User,
                    ct);
                telemetry.SceneDirectorMs = ChatTurnTelemetry.ElapsedMs(sceneDirectorStarted);
                sceneDecision = new SceneDecision(
                    scenePlan.Routing == SceneRoutingAction.CloseAutoScene ? SceneAction.Close : SceneAction.Continue,
                    scenePlan.EnteringRoles.Where(role => role.ExistingRoleId.HasValue)
                        .Select(role => role.ExistingRoleId!.Value).ToList(),
                    scenePlan.LeavingRoleIds,
                    scenePlan.AddressedRoles.Where(role => role.ExistingRoleId.HasValue)
                        .Select(role => role.ExistingRoleId!.Value).ToList(),
                    scenePlan.Location,
                    scenePlan.Reason,
                    SceneName: scenePlan.SceneName,
                    DecisionSource: scenePlan.DecisionSource);
                var shouldMutateScene = scenePlan.Routing == SceneRoutingAction.ContinueAutoScene &&
                    (scenePlan.EnteringRoles.Count > 0 ||
                     scenePlan.LeavingRoleIds.Count > 0 ||
                     scenePlan.Boundary == SceneBoundaryKind.ContinuousChange);
                if (shouldMutateScene)
                {
                    var transitioned = await TryApplyValidatedScenePlanAsync(
                        conv,
                        scenePlan,
                        confirmSceneOpenAsync,
                        ct);
                    if (transitioned is not null)
                    {
                        conv = transitioned.Value.Conversation;
                        presentation = transitioned.Value.Presentation;
                        if (_storyRuntime is not null && dialogueTurn is not null)
                        {
                            dialogueTurn = await _storyRuntime.AttachOpenTurnAsync(
                                dialogueTurn.StorySessionId, conversationId, ct);
                            if (dialogueTurn.UserMessageId is int userMessageId)
                                await _storyRuntime.AttachUserMessageAsync(dialogueTurn.Id, userMessageId, ct);
                        }
                        sceneDecision = sceneDecision with
                        {
                            EnteringRoleIds = Array.Empty<int>(),
                            LeavingRoleIds = Array.Empty<int>(),
                            TargetRoleIds = scenePlan.AddressedRoles
                                .SelectMany(role => presentation.Participants
                                    .Where(participant => participant.Name.Equals(
                                        role.Name,
                                        StringComparison.OrdinalIgnoreCase))
                                    .Select(participant => participant.RoleId))
                                .Distinct()
                                .ToList()
                        };
                    }
                    else
                    {
                        suppressAssistantSceneProposal = true;
                        sceneDecision = sceneDecision with
                        {
                            Action = SceneAction.Continue,
                            EnteringRoleIds = Array.Empty<int>(),
                            LeavingRoleIds = Array.Empty<int>(),
                            TargetRoleIds = Array.Empty<int>(),
                            Location = conv.SceneLocation,
                            SceneName = conv.SceneName
                        };
                    }
                }
                else
                {
                    presentation = await _sceneLifecycle.GetPresentationAsync(conversationId, ct);
                }
                mentionedRoleIds = (mentionedRoleIds ?? Array.Empty<int>())
                    .Concat(sceneDecision.TargetRoleIds).Distinct().ToList();
                if (presentation is not null)
                    progress?.Report(new ScenePresentationChanged(presentation));
            }

        var members = await _history.GetMembersAsync(conversationId, ct);
        if (conv.Origin == ConversationOrigin.AutoScene && sceneDecision?.Action == SceneAction.Close)
            members = members.Where(member => !sceneDecision.LeavingRoleIds.Contains(member.RoleId)).ToList();
        if (members.Count == 0)
            throw new InvalidOperationException("群聊没有成员。");

        // Resolve member roles.
        var rolesById = new Dictionary<int, Role>();
        foreach (var m in members)
        {
            if (!rolesById.ContainsKey(m.RoleId))
            {
                var r = await _roles.GetAsync(m.RoleId, ct);
                if (r is not null) rolesById[m.RoleId] = r;
            }
        }
        if (rolesById.Count == 0)
            throw new InvalidOperationException("群聊成员角色均不存在。");

        // 2. Build the group transcript (recent window, including the user message just added).
        var window = await _history.GetMessagesAsync(conversationId, settings.ContextWindowSize, ct);
        var transcript = FormatTranscript(window, rolesById);
        var retrievalQuery = ChatOrchestrator.BuildRetrievalQuery(window);
        var recentWindowMessageIds = window.Select(message => message.Id).ToHashSet();

        // 3. Pick speakers. Auto scenes may reuse the scene director's target roles
        // instead of making a second director-model round trip; every other director
        // selection path is preserved.
        var useDirectorSelection = conv.Origin == ConversationOrigin.AutoScene || settings.GroupChat.Mode == GroupChatMode.Hybrid;
        var shouldCallSpeakerDirector = sceneDecision?.Action != SceneAction.Close && ShouldCallSpeakerDirector(
            conv.Origin, settings.GroupChat.Mode, sceneDecision);
        var speakerIds = shouldCallSpeakerDirector
            ? await ChatTurnTelemetry.MeasureAsync(
                () => PickSpeakersHybridAsync(settings, rolesById, members, userText, transcript, ct),
                ms => telemetry.SpeakerDirectorMs = ms)
            : members.Select(m => m.RoleId).ToList();

        // Hybrid uses MaxSpeakersPerTurn as the requested number of speakers. The
        // director may return fewer names, so fill the remainder in display order.
        // This guarantees that a two-member group produces two replies by default.
        if (settings.GroupChat.Mode == GroupChatMode.Hybrid && conv.Origin != ConversationOrigin.AutoScene)
        {
            speakerIds = CompleteHybridSelection(
                speakerIds, members, rolesById, settings.GroupChat.MaxSpeakersPerTurn);
        }

        // @ mentions have highest priority
        if (mentionedRoleIds != null && mentionedRoleIds.Count > 0)
        {
            var validMentioned = mentionedRoleIds.Where(rolesById.ContainsKey).Distinct().ToList();
            if (validMentioned.Count > 0)
            {
                if (useDirectorSelection)
                {
                    var targetCount = ResolveRequestedSpeakerCount(
                        conv.Origin,
                        settings.GroupChat.MaxSpeakersPerTurn,
                        validMentioned.Count,
                        rolesById.Count);
                    var combined = validMentioned.Concat(speakerIds).Distinct().ToList();
                    speakerIds = conv.Origin == ConversationOrigin.AutoScene
                        ? combined.Where(rolesById.ContainsKey).Take(targetCount).ToList()
                        : CompleteHybridSelection(combined, members, rolesById, targetCount);
                    var ordered = validMentioned.Where(rolesById.ContainsKey).ToList();
                    foreach (var id in speakerIds)
                        if (!ordered.Contains(id)) ordered.Add(id);
                    speakerIds = ordered.Take(targetCount).ToList();
                }
                else
                {
                    var ordered = validMentioned.Where(rolesById.ContainsKey).ToList();
                    foreach (var id in speakerIds)
                        if (!ordered.Contains(id)) ordered.Add(id);
                    speakerIds = ordered;
                }
            }
        }

        _logger.LogInformation(
            "Group-chat turn selected {Count} speaker(s): {Speakers}.",
            speakerIds.Count,
            string.Join("、", speakerIds.Select(id => rolesById[id].Name)));

        // 4. Each speaker takes a turn, seeing the latest transcript (which grows as they speak).
        var results = new List<Message>();
        var (kernel, chat) = _runtimeFactory?.Invoke(settings) ?? ChatKernelProvider.Shared.GetRuntime(settings);
        var execSettings = KernelFactory.CreateChatExecutionSettings(
            settings,
            settings.ChatTemperature,
            topP: 1.0);

        var streamStarted = ChatTurnTelemetry.StartTimestamp();
        var streamEverStarted = false;
        foreach (var roleId in speakerIds)
        {
            if (!rolesById.TryGetValue(roleId, out var role)) continue;
            ct.ThrowIfCancellationRequested();

            // Memory and role-scoped knowledge are independent retrievals.
            var memoryTask = ChatTurnTelemetry.MeasureAsync(
                () => PrepareMemoryContextBestEffortAsync(
                    conversationId, role.Id, retrievalQuery, ct, recentWindowMessageIds),
                ms => telemetry.MemoryPrepareMs += ms);
            var knowledgeTask = ChatTurnTelemetry.MeasureAsync(
                () => RetrieveKnowledgeBestEffortAsync(
                    conversationId, role.Id, retrievalQuery, settings, ct),
                ms => telemetry.KnowledgeRetrieveMs += ms);
            await Task.WhenAll(memoryTask, knowledgeTask);
            var memoryContext = await memoryTask;
            var knowledgeResult = await knowledgeTask;

            _logger.LogInformation(
                "Group-chat role {RoleId} knowledge status {Status}; context chunks {Count}, image candidates {ImageCount}.",
                role.Id, knowledgeResult.Status, knowledgeResult.Hits.Count, knowledgeResult.ImageHits.Count);

            var contextBuildStarted = ChatTurnTelemetry.StartTimestamp();
            var timeAdvanceCommitted = _storyRuntime is not null && dialogueTurn is not null &&
                await _storyRuntime.HasTimeAdvanceAsync(dialogueTurn.Id, ct);
            var narrativeConversation = sceneDecision?.Action == SceneAction.Close
                ? new Conversation { SceneLocation = sceneDecision.Location, SceneName = "私聊" }
                : conv;
            var narrativeContext = ChatOrchestrator.BuildNarrativeContext(
                storySnapshot, dialogueTurn, rolesById.Values.Select(item => item.Name),
                narrativeConversation, timeAdvanceCommitted, timeAdvanceDeclined);
            if (sceneDecision?.Action == SceneAction.Close)
                narrativeContext += "\n本轮会议已经结束，当前为剩余角色在上述地点的收尾交流，" +
                    "不再延续会议或复述尚未抵达的返程。";
            var systemPrompt = ChatOrchestrator.BuildSystemPrompt(
                    role,
                    memoryContext.LongTermMemories,
                    knowledgeResult,
                    knowledgeResult.ImageHits,
                    memoryContext.UnsummarizedContext,
                    narrativeContext,
                    settings.ResponseStyle)
                + BuildGroupRules(role, rolesById, settings.GroupChat, conv.Origin == ConversationOrigin.AutoScene);
            var skHistory = new ChatHistory(systemPrompt);
            skHistory.AddUserMessage(transcript + $"\n\n请以 {role.Name} 的身份发言。");
            ChatOrchestrator.AppendNarrativeConfirmation(
                skHistory, narrativeContext, timeAdvanceDeclined, suppressAssistantSceneProposal);
            telemetry.ContextBuildMs += ChatTurnTelemetry.ElapsedMs(contextBuildStarted);
            telemetry.PromptChars += systemPrompt.Length +
                skHistory.Sum(message => message.Content?.Length ?? 0);

            progress?.Report(new SpeakerStarted(role.Id));

            if (!streamEverStarted)
            {
                streamStarted = ChatTurnTelemetry.StartTimestamp();
                streamEverStarted = true;
            }
            var sb = new StringBuilder();
            var visibleStream = new KnowledgeImageSelection.StreamFilter();
            await foreach (var chunk in chat.GetStreamingChatMessageContentsAsync(skHistory, execSettings, kernel, ct))
            {
                if (telemetry.HttpFirstTokenMs == 0)
                    telemetry.HttpFirstTokenMs = ChatTurnTelemetry.ElapsedMs(streamStarted);
                var delta = chunk.Content;
                if (string.IsNullOrEmpty(delta)) continue;
                sb.Append(delta);
                var visible = visibleStream.Push(delta);
                if (visible.Length > 0) progress?.Report(new SpeakerDelta(role.Id, visible));
            }
            telemetry.ResponseChars += sb.Length;
            var visibleTail = visibleStream.Complete();
            if (visibleTail.Length > 0) progress?.Report(new SpeakerDelta(role.Id, visibleTail));

            var selection = KnowledgeImageSelection.Parse(sb.ToString(), knowledgeResult.ImageHits);
            var reply = selection.Text;
            if (string.IsNullOrWhiteSpace(reply))
                reply = $"（{role.Name} 沉默了一会儿，没有说话。）";
            var suggestedReplies = await SuggestedReplyPostProcessor.EnsureAsync(
                reply, selection.SuggestedReplies, settings, ct, _logger,
                context: new SuggestedReplyContext(role.UserPersona, userText));

            var attachments = await _knowledge.CreateMessageAttachmentSnapshotsAsync(selection.DocumentIds, ct);

            var citedIds = knowledgeResult.Status == KnowledgeRetrievalStatus.Found
                ? knowledgeResult.Hits.Select(h => h.DocumentId).Distinct().ToList()
                : new List<int>();

            var msg = await _history.AddMessageAsync(new Message
            {
                ConversationId = conversationId,
                RoleId = role.Id,
                Author = MessageAuthor.Assistant,
                Content = reply,
                CitedDocumentIds = MessageCitations.Format(citedIds),
                SuggestedReplies = MessageSuggestions.Format(suggestedReplies),
                SpeakerNameSnapshot = role.Name,
                SpeakerAvatarSnapshot = role.Avatar,
                SceneSessionId = conv.SceneSessionId,
                DialogueTurnId = dialogueTurn?.Id,
                NarrativeDayIndex = storySnapshot?.DayIndex,
                NarrativePeriod = storySnapshot?.Period,
                NarrativeMinuteOfDay = storySnapshot?.MinuteOfDay,
                SceneNameSnapshot = string.IsNullOrWhiteSpace(conv.SceneName)
                    ? dialogueTurn?.SceneNameSnapshot ?? "当前场景"
                    : conv.SceneName,
                TokenEstimate = EstimateTokens(reply, settings),
                Attachments = attachments.ToList()
            }, ct);

            if (!timeAdvanceDeclined && _storyRuntime is not null && dialogueTurn is not null)
            {
                var timeProposal = await _storyRuntime.PreviewTimeCueAsync(
                    dialogueTurn.Id, reply, NarrativeTimeAdvanceSource.Assistant, ct);
                if (timeProposal is not null && confirmTimeAdvanceAsync is not null &&
                    await confirmTimeAdvanceAsync(timeProposal, ct))
                {
                    storySnapshot = await _storyRuntime.ApplyAssistantTimeCueAsync(
                        dialogueTurn.Id, msg.Id, reply, ct);
                    msg.NarrativeDayIndex = storySnapshot.DayIndex;
                    msg.NarrativePeriod = storySnapshot.Period;
                    msg.NarrativeMinuteOfDay = storySnapshot.MinuteOfDay;
                }
                else if (timeProposal is not null)
                {
                    timeAdvanceDeclined = true;
                }
            }
            if (selection.SceneChangeRequested ||
                SceneDirectorService.ShouldAnalyzeAssistantSceneCue(reply, conv.SceneLocation))
                assistantSceneCues.Add(reply);

            progress?.Report(new SpeakerFinished(role.Id, msg));
            results.Add(msg);

            // Append so the next speaker can react.
            transcript += $"\n[{role.Name}] {ChatOrchestrator.FormatMessageForContext(msg)}";
        }
        telemetry.SpeakerCount = speakerIds.Count;
        if (streamEverStarted)
            telemetry.StreamTotalMs = ChatTurnTelemetry.ElapsedMs(streamStarted);

        if (assistantSceneCues.Count > 0 && !suppressAssistantSceneProposal &&
            sceneDecision?.Action != SceneAction.Close &&
            conv.Origin == ConversationOrigin.AutoScene &&
            confirmSceneOpenAsync is not null)
        {
            var assistantPlan = await _sceneDirector.PlanSceneAsync(
                conv,
                string.Join("\n", assistantSceneCues),
                SceneDecisionAuthor.Assistant,
                ct);
            var shouldTransition = assistantPlan.Routing == SceneRoutingAction.ContinueAutoScene &&
                (assistantPlan.EnteringRoles.Count > 0 ||
                 assistantPlan.LeavingRoleIds.Count > 0 ||
                 assistantPlan.Boundary == SceneBoundaryKind.ContinuousChange);
            if (assistantPlan.Routing == SceneRoutingAction.CloseAutoScene)
            {
                var destination = SceneDirectorService.IsLocationChange(assistantPlan.Location, conv.SceneLocation)
                    ? assistantPlan.Location
                    : conv.SceneLocation;
                var proposal = new SceneOpenProposal(
                    "结束临时场景？",
                    "角色的回复表示当前场景已经结束。是否结束临时场景并返回原私聊？",
                    Array.Empty<string>(), destination, conv.SceneName);
                if (await confirmSceneOpenAsync(proposal, ct))
                {
                    sceneDecision = new SceneDecision(SceneAction.Close, [], [], [],
                        destination, assistantPlan.Reason,
                        SceneName: conv.SceneName, DecisionSource: assistantPlan.DecisionSource);
                }
            }
            else if (shouldTransition)
            {
                var transitioned = await TryApplyValidatedScenePlanAsync(
                    conv,
                    assistantPlan,
                    confirmSceneOpenAsync,
                    ct,
                    sourceIsAssistant: true);
                if (transitioned is not null)
                {
                    conv = transitioned.Value.Conversation;
                    presentation = transitioned.Value.Presentation;
                }
            }
        }

        if (_storyRuntime is not null && dialogueTurn is not null)
            await _storyRuntime.CompleteTurnAsync(dialogueTurn.Id, ct);

        try
        {
            await _memory.ProcessConversationAsync(conversationId, ct);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Shared memory extraction failed for group conversation {Id}.", conversationId);
        }

        progress?.Report(new TurnFinished());
        if (conv.Origin == ConversationOrigin.AutoScene && sceneDecision?.Action == SceneAction.Close)
        {
            var rawSummary = string.IsNullOrWhiteSpace(sceneDecision.Summary)
                ? BuildSceneSummary(window.Concat(results).ToList(), rolesById)
                : sceneDecision.Summary;
            var summary = MemoryService.NormalizeAutomaticMemory(rawSummary);
            var closed = await _sceneLifecycle.CloseAsync(conversationId, summary, sceneDecision.Reason, ct,
                destinationLocation: sceneDecision.Location);
            if (settings.EnableLongTermMemory)
                await IndexSceneSummaryAsync(conv, closed.ParentConversationId, summary, ct);
            return new GroupChatTurnResult(results, closed.ParentConversationId, SceneClosed: true);
        }
        if (conv.Origin == ConversationOrigin.AutoScene)
            presentation = await _sceneLifecycle.GetPresentationAsync(conversationId, ct);
        return new GroupChatTurnResult(results, Presentation: presentation);
        }
        catch
        {
            if (_storyRuntime is not null && dialogueTurn is not null)
                await _storyRuntime.AbandonTurnAsync(dialogueTurn.Id, CancellationToken.None);
            throw;
        }
        finally
        {
            telemetry.TurnTotalMs = ChatTurnTelemetry.ElapsedMs(turnStarted);
            telemetry.Log(_logger);
        }
    }

    private async Task<MemoryReplyContext> PrepareMemoryContextBestEffortAsync(
        int conversationId,
        int roleId,
        string retrievalQuery,
        CancellationToken ct,
        IReadOnlySet<int>? recentWindowMessageIds = null)
    {
        try
        {
            return await _memory.PrepareForReplyAsync(
                conversationId, roleId, retrievalQuery, recentWindowMessageIds, ct);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex,
                "Reply memory preparation failed for role {RoleId}; using regular group transcript.",
                roleId);
            try
            {
                var pending = await _memory.GetUnsummarizedContextAsync(conversationId, roleId, ct);
                return new MemoryReplyContext(Array.Empty<VectorSearchHit>(), pending);
            }
            catch (Exception fallbackEx)
            {
                _logger.LogWarning(fallbackEx, "Pending group context fallback failed for role {RoleId}.", roleId);
                return new MemoryReplyContext(Array.Empty<VectorSearchHit>(), string.Empty);
            }
        }
    }

    private async Task<KnowledgeRetrievalResult> RetrieveKnowledgeBestEffortAsync(
        int conversationId,
        int roleId,
        string retrievalQuery,
        AiSettings settings,
        CancellationToken ct)
    {
        if (!settings.EnableKnowledgeBase)
            return KnowledgeRetrievalResult.Disabled("知识库功能已关闭");

        try
        {
            var groupIds = await _roles.GetKnowledgeGroupIdsAsync(roleId, ct);
            var scope = $"conv:{conversationId}:{roleId}";
            var normalizedQuery = string.Join(
                " ",
                retrievalQuery.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries))
                .ToLowerInvariant();
            var profile = EmbeddingProfile.CreateFingerprint(settings);
            var key = $"{profile}|{normalizedQuery}|{string.Join(",", groupIds.OrderBy(g => g))}";
            if (_knowledgeCache.TryGet(scope, key, out var cached))
                return cached;

            var result = await _knowledge.RetrieveAsync(
                ChatOrchestrator.BuildKnowledgeRequest(settings, retrievalQuery, groupIds), ct);
            if (result.Status != KnowledgeRetrievalStatus.Indexing)
                _knowledgeCache.Set(scope, key, result);
            return result;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Knowledge retrieval failed for group-chat role {RoleId}.", roleId);
            return KnowledgeRetrievalResult.Unavailable("知识检索暂时不可用");
        }
    }

    /// <summary>
    /// Hybrid speaker selection: one non-streaming director LLM call picks the requested
    /// number of speakers by name. Missing selections are filled in display order later.
    /// </summary>
    private async Task<List<int>> PickSpeakersHybridAsync(
        AiSettings settings,
        IReadOnlyDictionary<int, Role> rolesById,
        IReadOnlyList<ConversationMember> members,
        string userText,
        string transcript,
        CancellationToken ct)
    {
        var max = Math.Max(1, settings.GroupChat.MaxSpeakersPerTurn);
        var roleList = members
            .Select(m => rolesById.TryGetValue(m.RoleId, out var r) ? r : null)
            .Where(r => r is not null)
            .Select(r => r!)
            .ToList();

        try
        {
            var directorSystem = BuildDirectorSystem(roleList);
            var directorHistory = new ChatHistory(directorSystem);
            directorHistory.AddUserMessage(
                $"用户说：「{userText}」\n\n" +
                $"最近群聊记录：\n{transcript}\n\n" +
                $"请选出最适合回复的 {Math.Min(max, roleList.Count)} 个角色，按发言顺序输出角色名，用逗号分隔。" +
                "必须给足人数，只输出名字，不要解释。");

            var (kernel, chat) = _runtimeFactory?.Invoke(settings) ?? ChatKernelProvider.Shared.GetRuntime(settings);
            var result = await chat.GetChatMessageContentAsync(
                directorHistory,
                KernelFactory.CreateUtilityExecutionSettings(settings, temperature: 0.2, maxTokens: 200),
                kernel, ct);

            var picked = ParseDirectorNames(result.Content ?? string.Empty, rolesById);
            if (picked.Count > 0)
                return picked;
            _logger.LogWarning("Director returned no matching names; falling back to first {N} members.", max);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Director selection failed; falling back to first {N} members.", max);
        }

        return roleList.Take(max).Select(r => r.Id).ToList();
    }

    /// <summary>
    /// Determines whether a separate speaker-director model call is required. The
    /// call is skipped only when the active scene director already produced explicit
    /// target roles; manual Hybrid and target-less auto scenes keep the model path.
    /// </summary>
    /// <summary>
    /// Single confirmation gate for active-scene transitions. A false result never
    /// calls <see cref="ISceneLifecycleService.TransitionAsync"/> and removes
    /// unbound temporary roles created for the rejected proposal.
    /// </summary>
    internal async Task<(Conversation Conversation, SceneDecision Decision)?> TryTransitionSceneAsync(
        Conversation currentConversation,
        string userText,
        SceneDecision sceneDecision,
        bool hasLocationTransition,
        string transitionLocation,
        Func<SceneOpenProposal, CancellationToken, Task<bool>>? confirmSceneOpenAsync,
        CancellationToken ct,
        bool sourceIsAssistant = false)
    {
        var enteringGuests = new List<(int RoleId, SceneParticipantSource Source)>();
        var enteringNames = new List<string>();
        foreach (var roleId in sceneDecision.EnteringRoleIds.Distinct())
        {
            var enteringRole = await _roles.GetAsync(roleId, ct);
            if (enteringRole is null)
            {
                _logger.LogWarning("Scene director proposed missing role {RoleId}; skipping it.", roleId);
                continue;
            }

            enteringNames.Add(enteringRole.Name);
            enteringGuests.Add((enteringRole.Id, !sourceIsAssistant &&
                userText.Contains(enteringRole.Name, StringComparison.OrdinalIgnoreCase)
                ? SceneParticipantSource.UserIntroduced
                : SceneParticipantSource.AiIntroduced));
        }

        var nextLocation = hasLocationTransition
            ? transitionLocation
            : string.IsNullOrWhiteSpace(sceneDecision.Location)
                ? currentConversation.SceneLocation
                : sceneDecision.Location;
        var nextSceneName = hasLocationTransition
            ? SceneDirectorService.InferSceneName(userText, nextLocation)
            : string.IsNullOrWhiteSpace(sceneDecision.SceneName)
                ? currentConversation.SceneName
                : sceneDecision.SceneName;
        var proposal = ChatOrchestrator.BuildSceneOpenProposal(
            enteringNames, nextLocation, nextSceneName, initial: false);
        var confirmed = confirmSceneOpenAsync is not null &&
            await confirmSceneOpenAsync(proposal, ct);
        if (!confirmed)
        {
            await DeleteUnboundTemporaryRolesAsync(sceneDecision.EnteringRoleIds);
            _logger.LogInformation(
                "User rejected automatic scene transition source={Source}, enteringCount={EnteringCount}; staying in the current scene.",
                sceneDecision.DecisionSource,
                sceneDecision.EnteringRoleIds.Count);
            return null;
        }

        var leavingRoleIds = hasLocationTransition
            ? sceneDecision.LeavingRoleIds.Except(sceneDecision.TargetRoleIds).ToList()
            : sceneDecision.LeavingRoleIds;
        var transitioned = await _sceneLifecycle.TransitionAsync(new SceneTransitionRequest(
            currentConversation.Id,
            enteringGuests,
            leavingRoleIds,
            nextLocation,
            nextSceneName,
            sceneDecision.EnteringRoleIds.Count > 0 && hasLocationTransition
                ? "新角色加入并转换地点"
                : hasLocationTransition
                    ? "对话转换到新地点"
                    : "新角色加入当前剧情"), ct);
        var normalized = sceneDecision with
        {
            Action = SceneAction.Continue,
            EnteringRoleIds = Array.Empty<int>(),
            LeavingRoleIds = Array.Empty<int>(),
            Location = nextLocation,
            SceneName = nextSceneName
        };
        return (transitioned, normalized);
    }

    private async Task DeleteUnboundTemporaryRolesAsync(IReadOnlyList<int> roleIds)
    {
        foreach (var roleId in roleIds)
        {
            try
            {
                var role = await _roles.GetAsync(roleId, CancellationToken.None);
                if (role is { IsHiddenSceneRole: true, CreatedForSceneSessionId: null })
                    await _roles.DeleteAsync(roleId, CancellationToken.None);
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Failed to remove unbound temporary role {RoleId}.", roleId);
            }
        }
    }

    internal static bool ShouldCallSpeakerDirector(
        ConversationOrigin origin,
        GroupChatMode mode,
        SceneDecision? sceneDecision)
    {
        if (origin == ConversationOrigin.AutoScene &&
            sceneDecision is { TargetRoleIds.Count: > 0 })
            return false;

        return origin == ConversationOrigin.AutoScene || mode == GroupChatMode.Hybrid;
    }

    internal static int ResolveRequestedSpeakerCount(
        ConversationOrigin origin,
        int configuredCount,
        int explicitlyAddressedCount,
        int availableCount)
    {
        if (availableCount <= 0) return 0;
        var requested = origin == ConversationOrigin.AutoScene
            ? Math.Max(configuredCount, explicitlyAddressedCount)
            : configuredCount;
        return Math.Clamp(requested, 1, availableCount);
    }

    /// <summary>
    /// Produces exactly the requested number of valid, distinct Hybrid speakers when
    /// enough group members exist. Director choices keep their order; missing choices
    /// are filled from the conversation's display order.
    /// </summary>
    internal static List<int> CompleteHybridSelection(
        IEnumerable<int> selected,
        IReadOnlyList<ConversationMember> members,
        IReadOnlyDictionary<int, Role> rolesById,
        int requestedCount)
    {
        if (rolesById.Count == 0) return new List<int>();

        var targetCount = Math.Clamp(requestedCount, 1, rolesById.Count);
        var result = selected
            .Where(rolesById.ContainsKey)
            .Distinct()
            .Take(targetCount)
            .ToList();

        foreach (var member in members.OrderBy(m => m.DisplayOrder))
        {
            if (result.Count >= targetCount) break;
            if (rolesById.ContainsKey(member.RoleId) && !result.Contains(member.RoleId))
                result.Add(member.RoleId);
        }

        return result;
    }

    private static string BuildDirectorSystem(IReadOnlyList<Role> roles)
    {
        var sb = new StringBuilder();
        sb.Append("你是群聊调度员。根据用户消息和群聊记录，选出最适合回复的角色。被直接 @ 的角色必选。\n\n");
        sb.Append("群内成员：\n");
        for (int i = 0; i < roles.Count; i++)
        {
            var r = roles[i];
            sb.Append(CultureInfo.InvariantCulture, $"{i + 1}. {r.Name}");
            if (!string.IsNullOrWhiteSpace(r.Description))
                sb.Append("（").Append(r.Description).Append('）');
            sb.Append('\n');
        }
        return sb.ToString();
    }

    /// <summary>Parses the director's comma-separated name list into role ids.</summary>
    private static List<int> ParseDirectorNames(string raw, IReadOnlyDictionary<int, Role> rolesById)
    {
        var result = new List<int>();
        if (string.IsNullOrWhiteSpace(raw)) return result;

        var parts = raw.Split(new[] { '，', ',', '、', ';', '；', '\n', '\r' },
            StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        foreach (var part in parts)
        {
            // Strip leading numbering like "1." "2、" "(3)"
            var name = part.Trim();
            name = System.Text.RegularExpressions.Regex.Replace(name, @"^[\(\[]?\d+[\.\)、\]]?\s*", "");
            if (string.IsNullOrWhiteSpace(name)) continue;

            // Exact match first, then contains (for "林溪" inside "心理咨询师林溪").
            var exact = rolesById.Values.FirstOrDefault(r => string.Equals(r.Name, name, StringComparison.OrdinalIgnoreCase));
            if (exact is not null)
            {
                if (!result.Contains(exact.Id)) result.Add(exact.Id);
                continue;
            }
            var contains = rolesById.Values.FirstOrDefault(r => r.Name.Contains(name, StringComparison.OrdinalIgnoreCase)
                || name.Contains(r.Name, StringComparison.OrdinalIgnoreCase));
            if (contains is not null && !result.Contains(contains.Id))
                result.Add(contains.Id);
        }
        return result;
    }

    /// <summary>Renders the group message window as a labeled transcript.</summary>
    private static string FormatTranscript(IReadOnlyList<Message> messages, IReadOnlyDictionary<int, Role> rolesById)
    {
        var sb = new StringBuilder();
        foreach (var m in messages)
        {
            if (m.Author == MessageAuthor.System) continue;
            if (m.Author == MessageAuthor.User)
                sb.Append("[用户] ").Append(ChatOrchestrator.FormatMessageForContext(m)).Append('\n');
            else
                sb.Append('[')
                  .Append(rolesById.TryGetValue(m.RoleId, out var r) ? r.Name : "AI")
                  .Append("] ")
                  .Append(ChatOrchestrator.FormatMessageForContext(m))
                  .Append('\n');
        }
        return sb.ToString().TrimEnd('\n');
    }

    /// <summary>Group-chat rules appended to each speaker's system prompt.</summary>
    private static string BuildGroupRules(Role role, IReadOnlyDictionary<int, Role> rolesById, GroupChatSettings g, bool autoScene = false)
    {
        var sb = new StringBuilder();
        sb.Append("\n\n[群聊规则]\n");
        sb.Append("你正在一个群聊中。群内成员：");
        sb.Append(string.Join("、", rolesById.Values.Select(r => r.Name))).Append("。\n");
        sb.Append("下面是群聊记录，每行以 `[说话者名]` 开头；其中标注为 `")
          .Append(role.Name).Append("` 的是你本人之前说过的话。\n");
        sb.Append("请始终以 ").Append(role.Name).Append(" 的身份回复，不要跳出角色，不要透露你是AI模型。\n");
        if (autoScene)
        {
            sb.Append("这是从主角色私聊自然展开的临时多角色场景。始终把叙事镜头聚焦在用户扮演的角色：根据用户文字、尤其括号内动作，合理补全用户角色可观察到的动作、姿态、反应与处境，但不要替用户决定关键选择、台词、内心结论或不可逆行动。\n");
            sb.Append("导演新引入的角色应像本来就在执行当前职责一样自然出现：先用其所在位置、手头资料、正在进行的工作或对用户的直接回应承接剧情，不要输出“加入群聊”“角色登场”等系统式说明，也不要停下来介绍功能。\n");
            sb.Append("保持每位角色独立的知识、立场和说话习惯；可互相回应、打断、暂时沉默，不按固定轮次点名报幕。适量加入有功能的环境与动作描写，并让工作节点（文件、会议、检查、医疗等）和吃饭、睡眠、休息等生活节点自然交织。\n");
            sb.Append("一次可说多句话并推进一至两个具体事件。需要用户决定时，以环境变化、可用时间或资源、明确下一步线索来开放式引导；参考选项只通过文末 [[suggested-reply:方向]] 标记提供，不要让选项替用户作决定。\n");
        }
        if (g.RespondToOtherAgents)
            sb.Append("你可以回应用户，也可以回应或反驳其他角色，不必附和别人，可提出不同观点。单次发言通常使用 3—7 句话，可分成 3—5 个短段，并穿插一至两处有作用的动作或环境反馈；不要只说一句便停下。\n");
        else
            sb.Append("请主要回应用户。单次发言通常使用 3—7 句话，可分成 3—5 个短段，并穿插一至两处有作用的动作或环境反馈；不要只说一句便停下。\n");
        return sb.ToString();
    }

    private static int EstimateTokens(string text, AiSettings settings)
        => Math.Max(1, (int)(text.Length / Math.Max(0.1, settings.CharsPerToken)));

    internal static string BuildSceneSummary(IReadOnlyList<Message> messages, IReadOnlyDictionary<int, Role> rolesById)
    {
        var meaningful = messages.Where(m => m.Author != MessageAuthor.System).TakeLast(2).Select(m =>
        {
            var speaker = m.Author == MessageAuthor.User ? "用户" :
                rolesById.TryGetValue(m.RoleId, out var role) ? role.Name : m.SpeakerNameSnapshot;
            var content = m.Content.Replace('\n', ' ').Trim();
            if (content.Length > 18) content = content[..18] + "…";
            return $"{speaker}：{content}";
        });
        return MemoryService.NormalizeAutomaticMemory(string.Join("；", meaningful));
    }

    private async Task IndexSceneSummaryAsync(
        Conversation scene,
        int parentConversationId,
        string summary,
        CancellationToken ct)
    {
        try
        {
            var mainRoleId = scene.ParentConversationId is int parentId
                ? (await _history.GetConversationAsync(parentId, ct))?.RoleId
                : null;
            if (mainRoleId is int sourceRoleId)
                await _memory.RememberAsync(sourceRoleId, parentConversationId, summary, ct);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Scene summary was persisted, but vector memory indexing failed for scene {Id}.", scene.SceneSessionId);
        }
    }
}
