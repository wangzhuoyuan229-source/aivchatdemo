using ChatApp.Core.Models;
using ChatApp.Core.Services;

namespace ChatApp.AI.SemanticKernel;

/// <summary>
/// Validates names proposed by deterministic parsing or the scene model. Vector
/// similarity may discover candidates, but it is never accepted as identity proof.
/// </summary>
public sealed class GroundedRoleReferenceResolver : IRoleReferenceResolver
{
    private readonly IRoleService _roles;
    private readonly IKnowledgeService _knowledge;

    public GroundedRoleReferenceResolver(IRoleService roles, IKnowledgeService knowledge)
    {
        _roles = roles;
        _knowledge = knowledge;
    }

    public Task<RoleResolutionResult> ResolveAsync(
        Role mainRole,
        IReadOnlyList<string> names,
        SceneDecisionAuthor author,
        CancellationToken ct = default) => ResolveCoreAsync(mainRole, names, author, null, ct);

    public Task<RoleResolutionResult> ResolveInContextAsync(
        Role mainRole,
        IReadOnlyList<string> names,
        SceneDecisionAuthor author,
        string sourceText,
        CancellationToken ct = default) => ResolveCoreAsync(mainRole, names, author, sourceText, ct);

    private async Task<RoleResolutionResult> ResolveCoreAsync(
        Role mainRole,
        IReadOnlyList<string> names,
        SceneDecisionAuthor author,
        string? sourceText,
        CancellationToken ct)
    {
        var requested = names
            .Where(name => !string.IsNullOrWhiteSpace(name))
            .Select(name => name.Trim())
            .Where(name => name.Length is > 1 and <= 32)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
        if (requested.Count == 0)
            return new RoleResolutionResult(Array.Empty<GroundedSceneRole>(), Array.Empty<string>());

        var allRoles = await _roles.GetAllIncludingHiddenAsync(ct);
        var existingByName = allRoles
            .GroupBy(role => role.Name, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(group => group.Key, group => group.First(), StringComparer.OrdinalIgnoreCase);
        var mainGroupIds = await _roles.GetKnowledgeGroupIdsAsync(mainRole.Id, ct);
        if (author == SceneDecisionAuthor.User)
        {
            var namesToResolve = requested.Where(name => !existingByName.ContainsKey(name)).ToList();
            if (namesToResolve.Count > 0)
            {
                var nameResolution = await _knowledge.ResolveNamesAsync(
                    mainGroupIds,
                    sourceText ?? string.Join('\n', namesToResolve),
                    allRoles.Where(role => !role.IsHiddenSceneRole).Select(role => role.Name).ToList(),
                    ct);
                var canonicalByMention = nameResolution.Matches
                    .GroupBy(match => match.Mention, StringComparer.OrdinalIgnoreCase)
                    .ToDictionary(group => group.Key, group => group.First().CanonicalName, StringComparer.OrdinalIgnoreCase);
                requested = requested
                    .Select(name => !existingByName.ContainsKey(name) && canonicalByMention.TryGetValue(name, out var canonical)
                        ? canonical : name)
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .ToList();
            }
        }
        var exactEvidence = await _knowledge.FindExactRoleEvidenceAsync(mainGroupIds, requested, ct);
        var evidenceByName = exactEvidence.ToDictionary(
            item => item.Name,
            StringComparer.OrdinalIgnoreCase);

        var resolved = new List<GroundedSceneRole>();
        var unresolved = new List<string>();
        foreach (var name in requested)
        {
            if (existingByName.TryGetValue(name, out var existing))
            {
                if (existing.Id == mainRole.Id)
                    continue;

                if (author == SceneDecisionAuthor.User)
                {
                    resolved.Add(new GroundedSceneRole(
                        existing.Id,
                        existing.Name,
                        RoleReferenceEvidence.UserExplicitExistingRole,
                        Array.Empty<int>(),
                        RequiresMaterialization: false));
                    continue;
                }

                var roleGroups = await _roles.GetKnowledgeGroupIdsAsync(existing.Id, ct);
                if (roleGroups.Intersect(mainGroupIds).Any())
                {
                    resolved.Add(new GroundedSceneRole(
                        existing.Id,
                        existing.Name,
                        RoleReferenceEvidence.SharedKnowledgeGroup,
                        Array.Empty<int>(),
                        RequiresMaterialization: false));
                    continue;
                }

                if (evidenceByName.TryGetValue(name, out var existingEvidence))
                {
                    resolved.Add(new GroundedSceneRole(
                        existing.Id,
                        existing.Name,
                        existingEvidence.Evidence,
                        existingEvidence.DocumentIds,
                        RequiresMaterialization: false));
                    continue;
                }

                unresolved.Add(name);
                continue;
            }

            if (evidenceByName.TryGetValue(name, out var evidence))
            {
                resolved.Add(new GroundedSceneRole(
                    null,
                    name,
                    evidence.Evidence,
                    evidence.DocumentIds,
                    RequiresMaterialization: true));
            }
            else
            {
                unresolved.Add(name);
            }
        }

        return new RoleResolutionResult(resolved, unresolved);
    }

    public async Task<IReadOnlyList<PendingSceneRoleDraft>> PrepareMaterializationAsync(
        Role mainRole,
        IReadOnlyList<GroundedSceneRole> roles,
        SceneParticipantSource source,
        CancellationToken ct = default)
    {
        var pending = roles
            .Where(role => role.RequiresMaterialization && role.ExistingRoleId is null)
            .GroupBy(role => role.Name, StringComparer.OrdinalIgnoreCase)
            .Select(group => group.First())
            .ToList();
        if (pending.Count == 0) return Array.Empty<PendingSceneRoleDraft>();

        var groupIds = await _roles.GetKnowledgeGroupIdsAsync(mainRole.Id, ct);
        var drafts = new List<PendingSceneRoleDraft>(pending.Count);
        foreach (var role in pending)
        {
            var chunks = new List<KnowledgeChunk>();
            foreach (var documentId in role.EvidenceDocumentIds.Distinct())
                chunks.AddRange(await _knowledge.GetChunksAsync(documentId, ct));
            var background = string.Join(
                "\n\n",
                chunks.Select(chunk => chunk.Content)
                    .Where(content => !string.IsNullOrWhiteSpace(content))
                    .Distinct()
                    .Take(3));
            var avatar = string.Empty;
            try
            {
                var avatarCandidates = await _knowledge.FindRoleAvatarCandidatesAsync(
                    role.Name,
                    groupIds,
                    1,
                    ct);
                if (avatarCandidates.Count > 0)
                    avatar = await _knowledge.CreateRoleAvatarDataUriAsync(avatarCandidates[0].DocumentId, ct);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch
            {
                // Avatar enrichment is optional; identity and background evidence remain valid.
            }
            drafts.Add(new PendingSceneRoleDraft(
                role.Name,
                avatar,
                background.Length > 4000 ? background[..4000] : background,
                mainRole.UserPersona,
                role.EvidenceDocumentIds,
                groupIds,
                source));
        }
        return drafts;
    }
}
