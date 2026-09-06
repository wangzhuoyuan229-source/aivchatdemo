using ChatApp.AI.SemanticKernel;
using ChatApp.Core.Models;
using ChatApp.Core.Settings;

namespace ChatApp.Tests;

public class GroupChatSpeakerSelectionTests
{
    [Fact]
    public void AutoSceneWithDirectorTargetRolesSkipsSecondSpeakerDirectorCall()
    {
        var sceneDecision = new SceneDecision(
            SceneAction.Continue,
            Array.Empty<int>(),
            Array.Empty<int>(),
            [2],
            "会议室",
            "目标已明确");

        Assert.False(GroupChatOrchestrator.ShouldCallSpeakerDirector(
            ConversationOrigin.AutoScene, GroupChatMode.Hybrid, sceneDecision));
    }

    [Fact]
    public void AutoSceneWithoutTargetRolesKeepsSpeakerDirectorCall()
    {
        var sceneDecision = new SceneDecision(
            SceneAction.Continue,
            Array.Empty<int>(),
            Array.Empty<int>(),
            Array.Empty<int>(),
            "会议室",
            "继续场景");

        Assert.True(GroupChatOrchestrator.ShouldCallSpeakerDirector(
            ConversationOrigin.AutoScene, GroupChatMode.Hybrid, sceneDecision));
    }

    [Fact]
    public void ManualHybridAlwaysKeepsSpeakerDirectorCall()
    {
        Assert.True(GroupChatOrchestrator.ShouldCallSpeakerDirector(
            ConversationOrigin.Manual, GroupChatMode.Hybrid, null));
    }

    [Fact]
    public void RoundRobinNeverCallsSpeakerDirector()
    {
        Assert.False(GroupChatOrchestrator.ShouldCallSpeakerDirector(
            ConversationOrigin.Manual, GroupChatMode.RoundRobin, null));
    }

    [Fact]
    public void HybridSelectionFillsMissingSpeakerForTwoMemberGroup()
    {
        var roles = CreateRoles(1, 2);
        var members = CreateMembers(1, 2);

        var selected = GroupChatOrchestrator.CompleteHybridSelection(
            new[] { 2 }, members, roles, requestedCount: 2);

        Assert.Equal(new[] { 2, 1 }, selected);
    }

    [Fact]
    public void HybridSelectionUsesRequestedCountAndRemovesInvalidDuplicates()
    {
        var roles = CreateRoles(1, 2, 3);
        var members = CreateMembers(1, 2, 3);

        var selected = GroupChatOrchestrator.CompleteHybridSelection(
            new[] { 3, 3, 99 }, members, roles, requestedCount: 3);

        Assert.Equal(new[] { 3, 1, 2 }, selected);
    }

    [Fact]
    public void HybridSelectionNeverRequestsMoreThanAvailableMembers()
    {
        var roles = CreateRoles(1, 2);
        var members = CreateMembers(1, 2);

        var selected = GroupChatOrchestrator.CompleteHybridSelection(
            Array.Empty<int>(), members, roles, requestedCount: 20);

        Assert.Equal(new[] { 1, 2 }, selected);
    }

    [Fact]
    public void AutoSceneExplicitAddressesOverrideConfiguredSpeakerCap()
    {
        Assert.Equal(3, GroupChatOrchestrator.ResolveRequestedSpeakerCount(
            ConversationOrigin.AutoScene,
            configuredCount: 1,
            explicitlyAddressedCount: 3,
            availableCount: 4));
        Assert.Equal(1, GroupChatOrchestrator.ResolveRequestedSpeakerCount(
            ConversationOrigin.Manual,
            configuredCount: 1,
            explicitlyAddressedCount: 3,
            availableCount: 4));
    }

    private static Dictionary<int, Role> CreateRoles(params int[] ids) =>
        ids.ToDictionary(id => id, id => new Role { Id = id, Name = $"角色{id}" });

    private static List<ConversationMember> CreateMembers(params int[] ids) =>
        ids.Select((id, index) => new ConversationMember
        {
            RoleId = id,
            DisplayOrder = index
        }).ToList();
}
