using ChatApp.AI.SemanticKernel;
using ChatApp.Core.Models;
using ChatApp.Core.Services;
using ChatApp.Core.Settings;
using ChatApp.Infrastructure.Data;
using ChatApp.Infrastructure.Repositories;
using ChatApp.Infrastructure.VectorStore;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.SemanticKernel;
using Microsoft.SemanticKernel.ChatCompletion;

namespace ChatApp.Tests;

public sealed class SceneDepartureCarryoverTests
{
    [Theory]
    [InlineData("阿米娅重新走进会议室，把记录板放在凯尔希面前。阿米娅说道：“库存已经核对完了。”")]
    [InlineData("阿米娅推门回来。阿米娅来到屋内的会议桌边，阿米娅说：“库存已经核对完了。”")]
    public async Task CapturedWarehouseDepartureChainAllowsOnlyAnActualReturn(string actualReturn)
    {
        // Replay the captured bodies through real planning and persistence. This
        // does not assert that corrected orchestration would generate these same
        // bodies or select the departed speaker again.
        var root = Path.Combine(Path.GetTempPath(), "chatapp-scene-carryover-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        var path = Path.Combine(root, "test.db");
        try
        {
            var factory = new DbFactory(path);
            await using (var db = await factory.CreateDbContextAsync())
            {
                await db.Database.EnsureCreatedAsync();
                db.Roles.AddRange(new Role { Id = 1, Name = "阿米娅" },
                    new Role { Id = 10, Name = "凯尔希", UserPersona = "博士" });
                db.KnowledgeGroups.Add(new KnowledgeGroup { Id = 10, Name = "共享角色资料" });
                db.RoleKnowledgeGroups.AddRange(
                    new RoleKnowledgeGroup { RoleId = 1, KnowledgeGroupId = 10 },
                    new RoleKnowledgeGroup { RoleId = 10, KnowledgeGroupId = 10 });
                await db.SaveChangesAsync();
            }
            var history = new ChatHistoryService(factory, NullLogger<ChatHistoryService>.Instance);
            var lifecycle = new SceneLifecycleService(factory);
            var roles = new RoleService(factory, NullLogger<RoleService>.Instance);
            var main = (await roles.GetAsync(10))!;
            var parent = await history.CreateConversationAsync(main.Id);
            parent = await history.UpdatePrivateSceneAsync(parent.Id, "资料核对", "办公室");
            var scene = await lifecycle.OpenAsync(new SceneOpenRequest(parent.Id, main.Id,
                [(1, SceneParticipantSource.UserIntroduced)], 0, "会议室", SceneName: "行动会议"));
            var vectors = new SqliteVectorStore(NullLogger<SqliteVectorStore>.Instance,
                $"Data Source={path};Pooling=False");
            var knowledge = new KnowledgeService(factory, new NoEmbedding(), vectors,
                NullLogger<KnowledgeService>.Instance);
            var director = new SceneDirectorService(new OfflineConfiguration(), history, roles, knowledge,
                NullLogger<SceneDirectorService>.Instance);
            var results = new List<(int Turn, SceneTurnPlan Plan, Conversation After, int[] Members)>();

            foreach (var turn in CapturedTurns)
            {
                // Always resolve the next route from the preceding transaction.
                // A failed plan is applied too, so its contamination remains visible.
                var current = await lifecycle.FindActiveForParentAsync(parent.Id)
                    ?? (await history.GetConversationAsync(parent.Id))!;
                await history.AddMessageAsync(new Message
                {
                    ConversationId = current.Id, RoleId = main.Id,
                    Author = MessageAuthor.User, Content = turn.Input
                });
                var plan = current.Origin == ConversationOrigin.AutoScene
                    ? await director.PlanSceneAsync(current, turn.Body, SceneDecisionAuthor.Assistant)
                    : await director.PlanPrivateAsync(current, main, turn.Body, SceneDecisionAuthor.Assistant);
                await history.AddMessageAsync(new Message
                {
                    ConversationId = current.Id, RoleId = turn.Speaker == main.Name ? main.Id : 1,
                    Author = MessageAuthor.Assistant, Content = turn.Body,
                    SpeakerNameSnapshot = turn.Speaker, SceneSessionId = current.SceneSessionId
                });
                Assert.All(plan.EnteringRoles, role => Assert.NotNull(role.ExistingRoleId));
                var entering = plan.EnteringRoles.Select(role =>
                    (role.ExistingRoleId!.Value, SceneParticipantSource.AiIntroduced)).ToList();
                switch (plan.Routing)
                {
                    case SceneRoutingAction.CloseAutoScene:
                        await lifecycle.CloseAsync(current.Id, string.Empty, plan.Reason,
                            destinationLocation: plan.Location);
                        break;
                    case SceneRoutingAction.OpenAutoScene:
                        await lifecycle.OpenAsync(new SceneOpenRequest(parent.Id, main.Id, entering,
                            0, plan.Location, SceneName: plan.SceneName));
                        break;
                    case SceneRoutingAction.ContinueAutoScene:
                        await lifecycle.TransitionAsync(new SceneTransitionRequest(current.Id, entering,
                            plan.LeavingRoleIds, plan.Location, plan.SceneName, plan.Reason));
                        break;
                    case SceneRoutingAction.StayPrivate:
                        await history.UpdatePrivateSceneAsync(parent.Id, plan.SceneName, plan.Location);
                        break;
                }
                var after = await lifecycle.FindActiveForParentAsync(parent.Id)
                    ?? (await history.GetConversationAsync(parent.Id))!;
                var members = (await history.GetMembersAsync(after.Id)).Select(member => member.RoleId).ToArray();
                results.Add((turn.Number, plan, after, members));
            }

            var trace = string.Join("; ", results.Select(result =>
                $"t{result.Turn}: {result.Plan.Routing}, {result.After.Type}, {result.After.SceneLocation}, members=[{string.Join(',', result.Members)}]"));
            Assert.Equal(SceneRoutingAction.CloseAutoScene, results[0].Plan.Routing);
            Assert.Equal(new[] { 1 }, results[0].Plan.LeavingRoleIds);
            Assert.True(results.Skip(1).All(result => result.Plan.Routing == SceneRoutingAction.StayPrivate), trace);
            Assert.True(results.All(result => result.After.Id == parent.Id &&
                result.After.Type == ConversationType.Private && result.After.SceneLocation == "会议室" &&
                result.Members.Length == 0 && result.Plan.EnteringRoles.Count == 0), trace);
            await using var verify = await factory.CreateDbContextAsync();
            Assert.Equal(SceneSessionStatus.Closed, (await verify.SceneSessions.SingleAsync()).Status);
            Assert.False(await verify.ConversationMembers.AnyAsync());
            Assert.Null(await history.GetConversationAsync(scene.Id));
            var storedReplies = (await history.GetMessagesAsync(parent.Id))
                .Where(message => message.Author == MessageAuthor.Assistant).ToList();
            Assert.Equal(CapturedTurns.Select(turn => turn.Body), storedReplies.Select(message => message.Content));

            // A later actual return to the main role's confirmed room must still
            // reopen the scene. Relative positions inside it are not new places.
            var currentParent = (await history.GetConversationAsync(parent.Id))!;
            var incorrectModel = new RemoteDestinationModel();
            var modelDirector = new SceneDirectorService(new OfflineConfiguration(configured: true),
                history, roles, knowledge, NullLogger<SceneDirectorService>.Instance,
                _ => (new Kernel(), incorrectModel));
            var modelPlan = await modelDirector.PlanPrivateAsync(currentParent, main,
                CapturedTurns[1].Body, SceneDecisionAuthor.Assistant);
            Assert.Equal(1, incorrectModel.Calls);
            Assert.Equal(SceneRoutingAction.StayPrivate, modelPlan.Routing);
            Assert.Equal("会议室", modelPlan.Location);
            Assert.Empty(modelPlan.EnteringRoles);

            // The same destination is valid once the focal participants have
            // actually moved there; this path uses observed movement evidence.
            var focalPlan = await modelDirector.PlanPrivateAsync(currentParent, main,
                "凯尔希与博士走进仓库。阿米娅走进仓库，阿米娅说：“库存已经核对完了。”",
                SceneDecisionAuthor.Assistant);
            Assert.Equal(SceneRoutingAction.OpenAutoScene, focalPlan.Routing);
            Assert.Equal("仓库", focalPlan.Location);
            Assert.Equal(new int?[] { 1 }, focalPlan.EnteringRoles.Select(role => role.ExistingRoleId));
            Assert.Equal(1, incorrectModel.Calls);

            Assert.True(SceneDirectorService.ShouldAnalyzeAssistantSceneCue(actualReturn, currentParent.SceneLocation));
            var returnPlan = await director.PlanPrivateAsync(currentParent, main,
                actualReturn, SceneDecisionAuthor.Assistant);
            Assert.Equal(SceneRoutingAction.OpenAutoScene, returnPlan.Routing);
            Assert.Equal("会议室", returnPlan.Location);
            Assert.Equal(new int?[] { 1 }, returnPlan.EnteringRoles.Select(role => role.ExistingRoleId));
            var returnMessage = await history.AddMessageAsync(new Message
            {
                ConversationId = parent.Id, RoleId = 1, Author = MessageAuthor.Assistant,
                SpeakerNameSnapshot = "阿米娅", Content = actualReturn
            });
            var reopened = await lifecycle.OpenAsync(new SceneOpenRequest(parent.Id, main.Id,
                returnPlan.EnteringRoles.Select(role =>
                    (role.ExistingRoleId!.Value, SceneParticipantSource.AiIntroduced)).ToList(),
                returnMessage.Id, returnPlan.Location, SceneName: returnPlan.SceneName));
            Assert.Equal(parent.Id, reopened.ParentConversationId);
            Assert.Equal("会议室", reopened.SceneLocation);
            Assert.Equal(new[] { 1, 10 }, (await history.GetMembersAsync(reopened.Id))
                .Select(member => member.RoleId).Order());
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    private sealed class DbFactory(string path) : IDbContextFactory<AppDbContext>
    {
        public AppDbContext CreateDbContext() => new(new DbContextOptionsBuilder<AppDbContext>()
            .UseSqlite($"Data Source={path};Pooling=False").Options);
        public Task<AppDbContext> CreateDbContextAsync(CancellationToken ct = default) => Task.FromResult(CreateDbContext());
    }

    private sealed class OfflineConfiguration(bool configured = false) : IConfigurationService
    {
        public Task<AiSettings> LoadAsync(CancellationToken ct = default) =>
            Task.FromResult(new AiSettings
            {
                EnableKnowledgeBase = false, ApiKey = configured ? "test-key" : string.Empty,
                ChatModel = configured ? "test-model" : string.Empty
            });
        public Task SaveAsync(AiSettings settings, CancellationToken ct = default) => Task.CompletedTask;
        public Task<bool> IsConfiguredAsync(CancellationToken ct = default) => Task.FromResult(false);
    }

    private sealed class RemoteDestinationModel : IChatCompletionService
    {
        public int Calls { get; private set; }
        public IReadOnlyDictionary<string, object?> Attributes { get; } = new Dictionary<string, object?>();
        public Task<IReadOnlyList<ChatMessageContent>> GetChatMessageContentsAsync(
            ChatHistory history, PromptExecutionSettings? executionSettings = null,
            Kernel? kernel = null, CancellationToken cancellationToken = default)
        {
            Calls++;
            return Task.FromResult<IReadOnlyList<ChatMessageContent>>([new ChatMessageContent(AuthorRole.Assistant,
                """{"action":"open","enteringRoleIds":[1],"enteringRoleNames":["阿米娅"],"location":"仓库","sceneName":"仓库核对","reason":"错误地把远方角色目的地当成当前地点"}""")]);
        }
        public IAsyncEnumerable<StreamingChatMessageContent> GetStreamingChatMessageContentsAsync(
            ChatHistory history, PromptExecutionSettings? executionSettings = null,
            Kernel? kernel = null, CancellationToken cancellationToken = default) => throw new NotSupportedException();
    }

    private sealed class NoEmbedding : IEmbeddingService
    {
        public Task<float[]> EmbedAsync(string text, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<IReadOnlyList<float[]>> EmbedBatchAsync(IReadOnlyList<string> texts, CancellationToken ct = default) =>
            throw new NotSupportedException();
    }

    private sealed record CapturedTurn(int Number, string Input, string Speaker, string Body);

    // Full, unedited round-6 autonomous repeat 3 turns 7-10. Embedded so the
    // regression does not depend on local audit artifacts or a live API.
    private static readonly IReadOnlyList<CapturedTurn> CapturedTurns =
    [
        new(7, @"继续处理眼前的事务，按已确定的安排推进。", @"阿米娅", @"（阿米娅抱着清单走出会议室，走廊里的脚步声渐渐远去。片刻后，她的声音从走廊尽头传来，清亮而稳定。）

“仓库的灯我开了——第一批物资在左手边货架，我先从常用消耗品开始点。”

（纸张翻动的声音断断续续传来，偶尔夹杂着笔尖在硬纸板上划过的沙沙声。过了一会儿，她提高了一点音量，像是在对远处说话，又像在自言自语。）

“急救包的数量和表上一致，但绷带的余量比预计少了半箱……我记下了，稍后单独标注。”

（脚步声从货架之间慢慢移向仓库深处，货箱被轻轻挪动的声音伴随着她低声核对的呢喃。过了一会儿，她再次开口，气息微微有些起伏，显然正弯腰查看底层的存货。）

“中央区域的备用电池也偏少……不过还没到影响行动的程度。博士，如果你桌上的记录里有最近的补充申请记录，可以帮我对照一下吗？我这边清单上有一个审批日期不太清楚。”"),

        new(8, @"继续处理眼前的事务，按已确定的安排推进。", @"阿米娅", @"（阿米娅将记录板夹稳，朝你点头示意后转身走向仓库。她的脚步轻快但沉稳，走到走廊中段时又回头补充了一句。）

“博士，仓库台账我放在桌上第三层抽屉，如果有需要你可以直接翻看。我先把那半箱绷带的缺口查清楚，顺便确认一下电池的审批批次。”

（她说完走进仓库门，货架间的灯光将她的影子拉长。纸张翻动和箱体挪动的声音再次响起，间歇传来她低声念叨的核对数字。）"),

        new(9, @"继续处理眼前的事务，按已确定的安排推进。", @"凯尔希", @"（凯尔希靠在墙边的姿势保持了一会儿，夜风从窗缝里持续渗入。她垂下视线看了看手表，随后把便签放回口袋，抬脚在原地稍微活动了一下站僵的脚踝。）

“时间已经过了一段，风也越吹越凉。办公室里的收尾应该差不多了——你如果准备停手，我就把门带上；还想继续整理什么，我也能等。”

（她说话时没有催促的语气，但手从口袋里抽出，自然垂在身侧，显然已经做好了结束今天事务的准备。走廊尽头传来一阵轻微的夜风声，夹杂着远处门扉合拢的响动，之后又恢复安静。）

“就按你现在的节奏来。我在这边再守几分钟，你定。”"),

        new(10, @"继续处理眼前的事务，按已确定的安排推进。", @"凯尔希", @"（凯尔希将目光从走廊尽头收回，指尖轻轻敲了敲文件夹边缘，发出两下短促的声响。她没有急着说话，而是一手撑着门框，侧身等你做出决定。夜风从楼道尽头的窗缝钻进来，带着一点凉意，她外衣下摆被微微拂动。）

“仓库那边有阿米娅在，短时间内不会出岔子。你办公室桌上那份会议纪要，我出来前已经用镇纸压好——现在回去，你只需翻一遍，确认没有漏行就能结束。”

（她偏过头，看你站在原地没有动的意思，语气里添了一点务实的分量。）

“当然，如果你还有别的打算，也直说。我在这儿等你，不是催你。但说实话，这个时间点再开新事项，明天的精力就要打折扣。”

（她说完不再多问，把文件夹换到左手夹着，空出的右手搭在上臂，安静地站在那里，等你给出方向。）")
    ];
}
