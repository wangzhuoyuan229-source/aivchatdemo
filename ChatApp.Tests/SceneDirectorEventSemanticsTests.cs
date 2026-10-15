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

public class SceneDirectorEventSemanticsTests
{
    [Theory]
    [InlineData("棕卡那边等华法琳本人到场再动，不碰。", false)]
    [InlineData("棕卡那项则要等华法琳本人到场，由她亲自核编号。", false)]
    [InlineData("等到华法琳回来，再继续讨论。", false)]
    [InlineData("等待华法琳走进办公室后再核对。", false)]
    [InlineData("待华法琳过来，然后华法琳说完我们再继续。", false)]
    [InlineData("阿米娅坐在桌旁等待华法琳到场。", false)]
    [InlineData("棕卡这项目前还缺华法琳本人到场。", false)]
    [InlineData("现场缺华法琳本人到场确认。", false)]
    [InlineData("目前仍缺少华法琳到场。", false)]
    [InlineData("眼下尚缺华法琳本人到场。", false)]
    [InlineData("目前只差华法琳本人到场。", false)]
    [InlineData("棕卡尚待华法琳本人到场后核对。", false)]
    [InlineData("华法琳还没有到场。", false)]
    [InlineData("棕卡目前还缺华法琳本人到场，华法琳来了才能核对。", false)]
    [InlineData("华法琳已经到场。", true)]
    [InlineData("华法琳到了，接下来等阿米娅核对完再继续。", true)]
    [InlineData("华法琳走进办公室等待阿米娅到场。", true)]
    [InlineData("等待结束，华法琳本人走进办公室。", true)]
    [InlineData("目前还缺华法琳本人到场。华法琳随后推门而入。", true)]
    [InlineData("刚才还缺华法琳到场，但现在华法琳已经走进办公室。", true)]
    [InlineData("之前还缺华法琳到场，但华法琳已经到场了。", true)]
    [InlineData("材料还缺一页，华法琳已经到场。", true)]
    public async Task WaitingForAParticipantIsAFutureConditionRatherThanObservedEntry(string text, bool enters)
    {
        await using var fixture = await Fixture.CreateAsync();
        var scene = await fixture.OpenSceneAsync();
        foreach (var author in new[] { SceneDecisionAuthor.User, SceneDecisionAuthor.Assistant })
        {
            var plan = await fixture.Director.PlanSceneAsync(scene, text, author);

            Assert.Equal(enters ? new[] { 20 } : Array.Empty<int>(), plan.EnteringRoles.Select(role => role.ExistingRoleId!.Value));
            Assert.Empty(plan.LeavingRoleIds);
            Assert.Equal(SceneRoutingAction.ContinueAutoScene, plan.Routing);
            Assert.Equal("办公室", plan.Location);
        }
    }

    [Theory]
    [InlineData("不要散会")]
    [InlineData("会议没有结束，大家还不能散会。")]
    [InlineData("上次会议结束后我们离开了。")]
    [InlineData("大家听到“散会”一词都笑了。")]
    [InlineData("如果会议结束，大家就各自离开。")]
    [InlineData("你先把底表理出来，散会前把电子版发我一份。")]
    [InlineData("散会与否由你决定，但既然要继续核对，账目就得逐项过。")]
    [InlineData("是否散会还没有决定。")]
    [InlineData("要不要散会？")]
    [InlineData("能否散会还得再看。")]
    [InlineData("准备散会，先把数字核对一下。")]
    [InlineData("我提到了散会这个词。")]
    [InlineData("会议应该已经结束。")]
    [InlineData("可能散会了。")]
    [InlineData("会议是否结束？")]
    [InlineData("明天结束临时场景，回到私聊。")]
    [InlineData("如果结束临时场景，我们就回到私聊。")]
    [InlineData("不要结束临时场景，继续当前讨论。")]
    [InlineData("临时场景没有结束，大家仍在场。")]
    [InlineData("昨天结束临时场景，回到私聊。")]
    [InlineData("我引用“结束临时场景，回到私聊”这句话。")]
    [InlineData("准备结束临时场景，先把分工说明白。")]
    [InlineData("结束临时场景后再回到私聊。")]
    [InlineData("是否结束临时场景？")]
    [InlineData("能否结束临时场景？")]
    [InlineData("先别结束临时场景。")]
    [InlineData("他说结束临时场景。")]
    [InlineData("等会结束临时场景，回到私聊。")]
    public async Task ActiveSceneDoesNotCloseForNonCurrentEvents(string text)
    {
        await using var fixture = await Fixture.CreateAsync();
        var scene = await fixture.OpenSceneAsync();

        var plan = await fixture.Director.PlanSceneAsync(scene, text);

        Assert.Equal(SceneRoutingAction.ContinueAutoScene, plan.Routing);
        Assert.Empty(plan.LeavingRoleIds);
        Assert.Equal("办公室", plan.Location);
    }

    [Theory]
    [InlineData("散会。")]
    [InlineData("结束会议。")]
    [InlineData("现在散会。")]
    [InlineData("我们散会吧。")]
    [InlineData("会议正式结束。")]
    [InlineData("会议到此结束。")]
    [InlineData("凯尔希宣布散会。")]
    [InlineData("我宣布散会。")]
    [InlineData("会议已经结束了。")]
    [InlineData("阿米娅和其他人各自离开了。")]
    [InlineData("这次讨论到此结束，结束临时场景，回到私聊。")]
    [InlineData("结束临时场景，回到私聊。")]
    [InlineData("现在结束本次临时场景，回到私聊。")]
    [InlineData("临时场景到此结束。")]
    public async Task CompletedClosureOrDirectUserInstructionCloses(string text)
    {
        await using var fixture = await Fixture.CreateAsync();
        var scene = await fixture.OpenSceneAsync();

        var plan = await fixture.Director.PlanSceneAsync(scene, text);

        Assert.Equal(SceneRoutingAction.CloseAutoScene, plan.Routing);
        Assert.Equal(new[] { 1 }, plan.LeavingRoleIds);
    }

    [Theory]
    [InlineData("会议正式结束。")]
    [InlineData("临时场景到此结束。")]
    public async Task CompletedAssistantClosureStillClosesTheActiveScene(string text)
    {
        await using var fixture = await Fixture.CreateAsync();
        var scene = await fixture.OpenSceneAsync();

        var plan = await fixture.Director.PlanSceneAsync(scene, text, SceneDecisionAuthor.Assistant);

        Assert.Equal(SceneRoutingAction.CloseAutoScene, plan.Routing);
        Assert.Equal(new[] { 1 }, plan.LeavingRoleIds);
    }

    [Theory]
    [InlineData("散会与否由你决定，但既然要继续核对，账目就得逐项过。")]
    [InlineData("可以散会了，之后再核对。")]
    [InlineData("准备散会，先把数字核对一下。")]
    [InlineData("你先把底表理出来，散会前把电子版发我一份。")]
    [InlineData("准备结束临时场景，先把分工说明白。")]
    [InlineData("可以结束临时场景了，之后回到私聊。")]
    public async Task AssistantDiscussionOrProposalDoesNotClose(string text)
    {
        await using var fixture = await Fixture.CreateAsync();
        var scene = await fixture.OpenSceneAsync();

        var plan = await fixture.Director.PlanSceneAsync(scene, text, SceneDecisionAuthor.Assistant);

        Assert.Equal(SceneRoutingAction.ContinueAutoScene, plan.Routing);
        Assert.Empty(plan.LeavingRoleIds);
    }

    [Theory]
    [InlineData("close")]
    [InlineData("continue")]
    public async Task ModelCannotCloseOrRemoveGuestsWithoutAnObservedClosureEvent(string action)
    {
        var model = new IncorrectCloseModel(action);
        await using var fixture = await Fixture.CreateAsync(model);
        var scene = await fixture.OpenSceneAsync();

        var plan = await fixture.Director.PlanSceneAsync(scene, "今天继续讨论行动安排。");

        Assert.True(model.Calls > 0);
        Assert.Equal(SceneRoutingAction.ContinueAutoScene, plan.Routing);
        Assert.Empty(plan.LeavingRoleIds);
        Assert.Empty(plan.EnteringRoles);
        Assert.Equal("办公室", plan.Location);
        Assert.Equal(scene.SceneName, plan.SceneName);
        Assert.Equal(SceneBoundaryKind.None, plan.Boundary);
    }

    [Theory]
    [InlineData("明天去找阿米娅")]
    [InlineData("不要叫上阿米娅")]
    [InlineData("阿米娅并没有出现")]
    [InlineData("只是回忆阿米娅走进会议室")]
    [InlineData("如果去医疗部开会，就叫上阿米娅")]
    [InlineData("旧便签写着“阿米娅走进会议室”。")]
    public async Task PrivatePlanDoesNotApplyNonCurrentEntryOrLocation(string text)
    {
        await using var fixture = await Fixture.CreateAsync();

        var plan = await fixture.Director.PlanPrivateAsync(fixture.Parent, fixture.MainRole, text);

        Assert.Equal(SceneRoutingAction.StayPrivate, plan.Routing);
        Assert.Equal(SceneBoundaryKind.None, plan.Boundary);
        Assert.Empty(plan.EnteringRoles);
        Assert.Equal("办公室", plan.Location);
    }

    [Theory]
    [InlineData("（阿米娅推门而入）")]
    [InlineData("她回想昨天的会议。此刻阿米娅推门而入。")]
    [InlineData("只是回忆华法琳走进会议室。现在阿米娅推门而入。")]
    public async Task PrivatePlanAcceptsActualEntryAndKeepsKnownLocation(string text)
    {
        await using var fixture = await Fixture.CreateAsync();

        var plan = await fixture.Director.PlanPrivateAsync(fixture.Parent, fixture.MainRole, text);

        Assert.Equal(SceneRoutingAction.OpenAutoScene, plan.Routing);
        Assert.Equal(new int?[] { 1 }, plan.EnteringRoles.Select(role => role.ExistingRoleId));
        Assert.Equal("办公室", plan.Location);
    }

    [Theory]
    [InlineData("华法琳说：“这份报告需要重新核对。”")]
    [InlineData("华法琳抬头说道：“先看这份报告。”")]
    [InlineData("华法琳说：“我们明天去找医生。”")]
    [InlineData("华法琳已经在桌边等候。")]
    [InlineData("华法琳站在会议桌旁。")]
    public async Task AssistantActualSpeechEstablishesGroundedPresence(string text)
    {
        await using var fixture = await Fixture.CreateAsync();

        var plan = await fixture.Director.PlanPrivateAsync(
            fixture.Parent, fixture.MainRole, text, SceneDecisionAuthor.Assistant);

        Assert.Equal(SceneRoutingAction.OpenAutoScene, plan.Routing);
        Assert.Equal(new int?[] { 20 }, plan.EnteringRoles.Select(role => role.ExistingRoleId));
        Assert.Equal("办公室", plan.Location);
    }

    [Theory]
    [InlineData("华法琳说过：“这份报告需要重新核对。”")]
    [InlineData("我们明天去找华法琳。")]
    [InlineData("接下来我打算去医疗部找华法琳。")]
    [InlineData("我们去医疗部找华法琳。")]
    [InlineData("让华法琳过来吧。")]
    [InlineData("上午的核对到这里收尾。午餐后再带你去会议室——阿米娅应该已经把行动地图整理好了。")]
    public async Task AssistantPlansAndReportedSpeechDoNotEstablishPresence(string text)
    {
        await using var fixture = await Fixture.CreateAsync();

        var plan = await fixture.Director.PlanPrivateAsync(
            fixture.Parent, fixture.MainRole, text, SceneDecisionAuthor.Assistant);

        Assert.Equal(SceneRoutingAction.StayPrivate, plan.Routing);
        Assert.Empty(plan.EnteringRoles);
        Assert.Equal("办公室", plan.Location);
    }

    [Theory]
    [InlineData("回到宿舍", "宿舍")]
    [InlineData("来到食堂", "食堂")]
    [InlineData("来到图书馆", "图书馆")]
    [InlineData("我们走进会议室，随后进入医疗部。", "医疗部")]
    [InlineData("她回想起昨日在会议室的事情。现在我们来到食堂。", "食堂")]
    [InlineData("来到医疗部，明天再去会议室。", "医疗部")]
    public async Task PrivateMovementUsesLastCurrentLocation(string text, string expected)
    {
        await using var fixture = await Fixture.CreateAsync();

        var plan = await fixture.Director.PlanPrivateAsync(fixture.Parent, fixture.MainRole, text);

        Assert.Equal(SceneRoutingAction.StayPrivate, plan.Routing);
        Assert.Equal(SceneBoundaryKind.ContinuousChange, plan.Boundary);
        Assert.Equal(expected, plan.Location);
    }

    [Fact]
    public async Task ActualMovementDoesNotBringAnUnrelatedMentionedRoleAlong()
    {
        await using var fixture = await Fixture.CreateAsync();

        var plan = await fixture.Director.PlanPrivateAsync(
            fixture.Parent, fixture.MainRole, "我们谈到阿米娅的工作。随后来到食堂。");

        Assert.Equal(SceneRoutingAction.StayPrivate, plan.Routing);
        Assert.Empty(plan.EnteringRoles);
        Assert.Equal("食堂", plan.Location);
    }

    [Fact]
    public async Task SceneMainRoleUsesParentIdentityDespiteLowerGuestId()
    {
        await using var fixture = await Fixture.CreateAsync();
        var scene = await fixture.OpenSceneAsync();

        var entering = await fixture.Director.PlanSceneAsync(
            scene, "华法琳走进来。", SceneDecisionAuthor.Assistant);
        var closing = await fixture.Director.PlanSceneAsync(scene, "会议结束，大家各自离开。");

        Assert.Equal(new int?[] { 20 }, entering.EnteringRoles.Select(role => role.ExistingRoleId));
        Assert.Equal(new[] { 1 }, closing.LeavingRoleIds);
        Assert.DoesNotContain(fixture.MainRole.Id, closing.LeavingRoleIds);
    }

    [Fact]
    public async Task MissingParentIdentityDoesNotFallBackToFirstMember()
    {
        await using var fixture = await Fixture.CreateAsync();
        var scene = await fixture.OpenSceneAsync();
        scene.ParentConversationId = null;

        await Assert.ThrowsAsync<InvalidOperationException>(
            () => fixture.Director.PlanSceneAsync(scene, "华法琳走进来。"));
    }

    [Fact]
    public async Task CurrentClosureAfterRecollectionStillCloses()
    {
        await using var fixture = await Fixture.CreateAsync();
        var scene = await fixture.OpenSceneAsync();

        var plan = await fixture.Director.PlanSceneAsync(
            scene, "她回想起上次开会的事情。现在会议结束，阿米娅离开了。");

        Assert.Equal(SceneRoutingAction.CloseAutoScene, plan.Routing);
        Assert.Equal(new[] { 1 }, plan.LeavingRoleIds);
    }

    [Fact]
    public async Task NewGuestWhoLeavesInTheSameTurnIsNotAdmitted()
    {
        await using var fixture = await Fixture.CreateAsync();

        var plan = await fixture.Director.PlanPrivateAsync(fixture.Parent, fixture.MainRole,
            "华法琳推门而入。华法琳随即转身离开了。", SceneDecisionAuthor.Assistant);

        Assert.Equal(SceneRoutingAction.StayPrivate, plan.Routing);
        Assert.Empty(plan.EnteringRoles);
    }

    [Fact]
    public async Task MixedGuestsKeepSeparateFinalPresence()
    {
        await using var fixture = await Fixture.CreateAsync();
        var scene = await fixture.OpenSceneAsync();

        var plan = await fixture.Director.PlanSceneAsync(scene,
            "华法琳推门而入。阿米娅随后离开了。", SceneDecisionAuthor.Assistant);

        Assert.Equal(SceneRoutingAction.ContinueAutoScene, plan.Routing);
        Assert.Equal(new int?[] { 20 }, plan.EnteringRoles.Select(role => role.ExistingRoleId));
        Assert.Equal(new[] { 1 }, plan.LeavingRoleIds);
    }

    [Fact]
    public async Task GuestWhoReturnsInTheSameTurnRemainsPresent()
    {
        await using var fixture = await Fixture.CreateAsync();
        var scene = await fixture.OpenSceneAsync();

        var plan = await fixture.Director.PlanSceneAsync(scene,
            "阿米娅转身离开了。阿米娅又推门而入。", SceneDecisionAuthor.Assistant);

        Assert.Equal(SceneRoutingAction.ContinueAutoScene, plan.Routing);
        Assert.Empty(plan.EnteringRoles);
        Assert.Empty(plan.LeavingRoleIds);
    }

    [Fact]
    public async Task LastGuestLeavingClosesTheScene()
    {
        await using var fixture = await Fixture.CreateAsync();
        var scene = await fixture.OpenSceneAsync();

        var plan = await fixture.Director.PlanSceneAsync(scene,
            "阿米娅起身离开了。", SceneDecisionAuthor.Assistant);

        Assert.Equal(SceneRoutingAction.CloseAutoScene, plan.Routing);
        Assert.Equal(new[] { 1 }, plan.LeavingRoleIds);
    }

    [Theory]
    [InlineData("（阿米娅整理好文件，随后她转过身，推门走了出去。）")]
    [InlineData("（阿米娅向你点了点头，转身退出了办公室。）")]
    [InlineData("（阿米娅起身，向凯尔希点头示意，走出办公室。）")]
    [InlineData("（阿米娅向凯尔希微微点头，随后走出办公室。）")]
    [InlineData("（阿米娅放下文件，转向凯尔希。）\n\n“我的部分到这里。”\n\n（说完，转身走出办公室。）")]
    [InlineData("（阿米娅放下文件，看向凯尔希。）\n\n“我的部分到这里。”\n\n（说完，转身走出办公室。）")]
    [InlineData("（阿米娅放下文件，抬眼望向凯尔希。）\n\n“我的部分到这里。”\n\n（说完，转身走出办公室。）")]
    [InlineData("（阿米娅把门带上，她的身影消失在走廊尽头。）")]
    [InlineData("（阿米娅收好文件，走出了房间，脚步声逐渐远去。）")]
    [InlineData("（阿米娅收好文件。）\n\n“博士，我先走了，回头再聊。”")]
    [InlineData("（阿米娅放下材料。）\n\n“我负责的部分到此完成，先走了。”")]
    [InlineData("（阿米娅放下材料。）\n\n“那就告退了。”")]
    [InlineData("（阿米娅放下材料。）\n\n“我的交接事务到此结束，先走一步。”")]
    [InlineData("（阿米娅放下材料。）\n\n“那我就先走一步。”")]
    [InlineData("（阿米娅走出办公室。）\n\n“博士，我先走了。”\n\n（她仍站在走廊里。）")]
    [InlineData("（阿米娅将青签放回桌面，站起身。）\n\n“我的核对完成了，我先回岗位。你们继续，有需要再叫我。”")]
    [InlineData("（阿米娅站起身。）\n\n“那我就先回自己的岗位了。”")]
    [InlineData("（阿米娅站起身。）\n\n“我先返回工作岗位。”")]
    [InlineData("（阿米娅站起身。）\n\n“我回岗位了。”")]
    [InlineData("（阿米娅站起身。）\n\n“我先回岗位。等核对结束后，再叫我。”")]
    [InlineData("（阿米娅起身，脚步平稳地跨出门外。）")]
    [InlineData("（阿米娅起身，从容地跨出了门槛。）")]
    [InlineData("（阿米娅站起身。）\n\n“先告辞了。”")]
    [InlineData("（阿米娅站起身。）\n\n“我先告辞了。”")]
    public async Task CompletedGuestDepartureUsesTheContinuingNarrativeSubject(string text)
    {
        await using var fixture = await Fixture.CreateAsync();
        var scene = await fixture.OpenSceneAsync();

        Assert.True(SceneDirectorService.ShouldAnalyzeAssistantSceneCue(text, scene.SceneLocation));
        var plan = await fixture.Director.PlanSceneAsync(scene, text, SceneDecisionAuthor.Assistant);

        Assert.Equal(SceneRoutingAction.CloseAutoScene, plan.Routing);
        Assert.Equal(new[] { 1 }, plan.LeavingRoleIds);
    }

    [Theory]
    [InlineData("跨出门外")]
    [InlineData("迈出了房门")]
    [InlineData("脚步平稳地跨出门外")]
    [InlineData("脚步轻快地迈出门外")]
    [InlineData("从容地跨出了门槛")]
    [InlineData("走了出去")]
    [InlineData("拉开门走了出去")]
    [InlineData("打开房门走了出去")]
    [InlineData("拉开了门走出去")]
    public async Task CompletedDoorCrossingSurvivesCueAttributionAndScenePlanning(string departure)
    {
        await using var fixture = await Fixture.CreateAsync();
        var scene = await fixture.OpenMultiGuestSceneAsync();
        var text = "（阿米娅起身走到桌边，目光落在青签与交接单上，确认编号后抬眸。）\n" +
            "“青签编号是青签-473，核对无误。”\n" +
            $"（她说完，朝凯尔希和华法琳点点头，转身向办公室门口走去，{departure}。）";

        Assert.True(SceneDirectorService.ShouldAnalyzeAssistantSceneCue(text, scene.SceneLocation));
        var attributed = SceneDirectorService.AttributeAssistantSceneCue(text, "阿米娅", ["阿米娅", "凯尔希", "华法琳"]);
        Assert.Contains($"阿米娅{departure}", attributed);
        var plan = await fixture.Director.PlanSceneAsync(scene, attributed, SceneDecisionAuthor.Assistant);

        Assert.Equal(SceneRoutingAction.ContinueAutoScene, plan.Routing);
        Assert.Equal(new[] { 1 }, plan.LeavingRoleIds);
        Assert.Empty(plan.EnteringRoles);
    }

    [Theory]
    [InlineData("（阿米娅起身，转身向办公室门口走去。）")]
    [InlineData("（阿米娅起身，脚步平稳地走向办公室门口。）")]
    [InlineData("（阿米娅将要跨出门外。）")]
    [InlineData("（阿米娅准备跨出门外。）")]
    [InlineData("（如果你同意，阿米娅就跨出门外。）")]
    [InlineData("（阿米娅没有跨出门外，仍在办公室内。）")]
    [InlineData("（阿米娅回想昨天跨出门外，脚步平稳地走远。）")]
    [InlineData("（阿米娅看着凯尔希跨出门外。）")]
    [InlineData("（阿米娅跨出门外，随后又回到桌旁坐下。）")]
    [InlineData("（阿米娅将要拉开门走出去。）")]
    [InlineData("（阿米娅没有拉开门走出去，仍留在屋内。）")]
    [InlineData("（阿米娅拉开门，站在门口。）")]
    [InlineData("（阿米娅拉开门走了出去，随后又回到桌旁坐下。）")]
    public async Task NonCurrentDoorCrossingOrAnActualReturnKeepsTheGuest(string text)
    {
        await using var fixture = await Fixture.CreateAsync();
        var scene = await fixture.OpenSceneAsync();
        var attributed = SceneDirectorService.AttributeAssistantSceneCue(text, "阿米娅", ["阿米娅", "凯尔希", "华法琳"]);

        var plan = await fixture.Director.PlanSceneAsync(scene, attributed, SceneDecisionAuthor.Assistant);

        Assert.Equal(SceneRoutingAction.ContinueAutoScene, plan.Routing);
        Assert.Empty(plan.LeavingRoleIds);
    }

    [Theory]
    [InlineData("（阿米娅准备离开办公室，先向你核对最后一个问题。）")]
    [InlineData("（阿米娅打算推门走出去，又停下来继续讨论。）")]
    [InlineData("（阿米娅没有走出去，她仍站在你身边。）")]
    [InlineData("（阿米娅回想上次告别，她的身影消失在走廊尽头。）")]
    [InlineData("（阿米娅看着凯尔希的身影消失在走廊尽头。）")]
    [InlineData("（阿米娅看着凯尔希点头示意，她走出办公室。）")]
    [InlineData("（阿米娅向凯尔希点头示意，凯尔希走出办公室。）")]
    [InlineData("（阿米娅看向凯尔希的背影，她走出办公室。）")]
    [InlineData("（阿米娅看着凯尔希走出办公室。）")]
    [InlineData("（阿米娅拿起文件。）\n\n“博士，如果我先走了，你会继续等吗？”")]
    [InlineData("（阿米娅拿起文件。）\n\n“她先走了。”")]
    [InlineData("（阿米娅拿起文件。）\n\n“等核对结束后再走了。”")]
    [InlineData("（阿米娅拿起文件。）\n\n“博士，我先走了？还是再核对一遍？”")]
    [InlineData("（阿米娅拿起文件。）\n\n“博士，等整理完之后我再离开。”")]
    [InlineData("（阿米娅拿起文件。）\n\n“我准备先走一步。”")]
    [InlineData("（阿米娅拿起文件。）\n\n“如果核对完成，我就先走一步。”")]
    [InlineData("（阿米娅拿起文件。）\n\n“等核对完成后，先走一步。”")]
    [InlineData("（阿米娅拿起文件。）\n\n“我不会先走一步。”")]
    [InlineData("（阿米娅拿起文件。）\n\n“我先走一步？”")]
    [InlineData("（阿米娅拿起文件。）\n\n“她先走一步。”")]
    [InlineData("（阿米娅回想上次曾说过：）\n\n“先走一步。”")]
    [InlineData("（阿米娅读到文件上写着：）\n\n“先走一步。”")]
    [InlineData("（阿米娅离开桌边，走到窗前，仍留在办公室里。）")]
    [InlineData("（阿米娅在办公室里走了两步，又在桌边站定。）")]
    [InlineData("（阿米娅退出了终端上的登录界面，接着继续讨论。）")]
    [InlineData("（阿米娅拿起文件。）\n\n“明天我先回岗位。”")]
    [InlineData("（阿米娅拿起文件。）\n\n“稍后，我先回岗位。”")]
    [InlineData("（阿米娅拿起文件。）\n\n“过一会儿，我先回岗位。”")]
    [InlineData("（阿米娅拿起文件。）\n\n“我打算先回岗位。”")]
    [InlineData("（阿米娅拿起文件。）\n\n“如果核对完成，我先回岗位。”")]
    [InlineData("（阿米娅拿起文件。）\n\n“等核对结束后，我先回岗位。”")]
    [InlineData("（阿米娅拿起文件。）\n\n“等你同意，我先回岗位。”")]
    [InlineData("（阿米娅拿起文件。）\n\n“我不会先回岗位。”")]
    [InlineData("（阿米娅拿起文件。）\n\n“她先回岗位。”")]
    [InlineData("（阿米娅拿起文件。）\n\n“我先回岗位？”")]
    [InlineData("（阿米娅回想上次曾说过：）\n\n“我先回岗位。”")]
    [InlineData("（阿米娅读到文件上写着：）\n\n“我先回岗位。”")]
    [InlineData("（阿米娅站起身。）\n\n“我先回岗位。”\n\n（她随后又回到桌旁坐下。）")]
    [InlineData("（阿米娅站起身。）\n\n“我先回岗位。”\n\n（她仍站在桌边，没有离开。）")]
    [InlineData("（阿米娅站起身。）\n\n“如果没有其他事，我先告辞了。”")]
    [InlineData("（阿米娅站起身。）\n\n“等你同意，我先告辞了。”")]
    [InlineData("（阿米娅站起身。）\n\n“我不会先告辞了。”")]
    [InlineData("（阿米娅回想上次曾说过：）\n\n“我先告辞了。”")]
    [InlineData("（阿米娅站起身。）\n\n“我先告辞了。”\n\n（她随后又回到桌旁坐下。）")]
    public async Task IntendedRecalledNegatedOrObservedDepartureKeepsTheGuest(string text)
    {
        await using var fixture = await Fixture.CreateAsync();
        var scene = await fixture.OpenSceneAsync();

        var plan = await fixture.Director.PlanSceneAsync(scene, text, SceneDecisionAuthor.Assistant);

        Assert.Equal(SceneRoutingAction.ContinueAutoScene, plan.Routing);
        Assert.Empty(plan.LeavingRoleIds);
    }

    [Theory]
    [InlineData("凯尔希推开食堂门，午间嘈杂的人声与餐具碰撞声涌出来。她走向取餐窗口，端了两份简餐，将其中一份放在你对面的桌面上。", "食堂")]
    [InlineData("凯尔希推开尽头镇会议室的门，在屋里坐下。", "尽头镇会议室")]
    [InlineData("凯尔希推开远处镇会议室的门，在屋里坐下。", "远处镇会议室")]
    [InlineData("走廊尽头，会议室门缝透出暖光。凯尔希推门而入，阿米娅正俯身在地图旁，用红笔在一条路线上来回比划。", "会议室")]
    [InlineData(@"（凯尔希带头走出办公室，走廊里灯光偏暗，脚步声在空荡的过道里显得清晰。食堂还剩最后一批热菜，她给自己和博士各打了一份，坐在靠窗的位置安静吃完，没有多说话。）

“时间够用，不必赶。”

（放下筷子，她看表确认了一下，随后起身把餐盘归拢到回收处，示意你跟上来。穿过两条走廊，会议室的门虚掩着，透出里面的灯光。）

（凯尔希推开门。阿米娅正站在长桌一侧，几页地图摊开在桌面上，边缘被马克杯和笔压住。她听到动静抬起头，朝你们轻轻点头。）

“阿米娅，地图整理好了吗？那就开始吧。博士，听一下各行动点的衔接，有需要你补充的地方。”

（凯尔希在阿米娅对面坐下，双手交叠放在桌上，目光从地图移到你身上。）", "会议室")]
    [InlineData(@"（凯尔希放下筷子，餐盘里的小菜已经吃完。食堂里人声渐稀，日光灯嗡嗡作响，窗外的天色铺开一层薄薄的海蓝。她端起餐盘起身，朝回收台走去，脚步平稳。）
“吃好了就动身。会议室在行政楼东头，阿米娅应该已经把任务地图钉在展示板上了。”
（她等你跟上来，推开食堂的玻璃门，夜风迎面拂过。两人并肩走过连廊，廊灯在身后一盏盏亮起。尽头会议室的门缝透出一线灯光，隐约能听见纸张翻动的声音。凯尔希抬手敲了两下门，推门而入。）
“阿米娅，我们把晚饭前的内容带过来了。地图先给我看看，关键节点还有没有没有对齐的地方。”", "会议室")]
    public async Task AssistantDoorMovementKeepsTheCurrentDestination(string text, string expected)
    {
        await using var fixture = await Fixture.CreateAsync();

        var plan = await fixture.Director.PlanPrivateAsync(
            fixture.Parent, fixture.MainRole, text, SceneDecisionAuthor.Assistant);

        Assert.Equal(expected, plan.Location);
    }

    [Theory]
    [InlineData("前方会议室的门虚掩着。阿米娅已经在里面了，走吧，进去听听她怎么规划这条路线。")]
    [InlineData("午餐后我们去会议室，华法琳已经把资料整理好了。")]
    [InlineData("会议室的门虚掩着。凯尔希推开门，华法琳站在长桌旁。博士和凯尔希还站在门外，没有进去。")]
    [InlineData("凯尔希推开会议室的门，停在门口等候，没有进去。")]
    public async Task DoorwayOrAnotherActorsCompletedWorkDoesNotMoveTheConversation(string text)
    {
        await using var fixture = await Fixture.CreateAsync();

        var plan = await fixture.Director.PlanPrivateAsync(
            fixture.Parent, fixture.MainRole, text, SceneDecisionAuthor.Assistant);

        Assert.Equal("办公室", plan.Location);
    }

    [Fact]
    public async Task CompletedMeetingInPrivateDoesNotReadmitAnEarlierSpeaker()
    {
        await using var fixture = await Fixture.CreateAsync();

        var plan = await fixture.Director.PlanPrivateAsync(fixture.Parent, fixture.MainRole,
            "华法琳点头，将表格收好放入文件夹。她说：“今天会议内容差不多了，先散会。”她拿起文件夹，微笑点了下头便离开。",
            SceneDecisionAuthor.Assistant);

        Assert.Equal(SceneRoutingAction.StayPrivate, plan.Routing);
        Assert.Empty(plan.EnteringRoles);
    }

    [Fact]
    public async Task AnExistingSpeakersMedicalReportDoesNotRenameTheMeeting()
    {
        await using var fixture = await Fixture.CreateAsync();
        var scene = await fixture.OpenSceneAsync();

        var plan = await fixture.Director.PlanSceneAsync(scene,
            "阿米娅站在长桌旁，说道：“医疗点的物资安排已经整理好。”", SceneDecisionAuthor.Assistant);

        Assert.Equal(scene.SceneName, plan.SceneName);
        Assert.Equal(SceneBoundaryKind.None, plan.Boundary);
    }

    public static IEnumerable<object[]> CurrentNarrativeReplayCases =>
        new[]
        {
            new object[] { @"（凯尔希见你放下餐具，微微颔首，随后端着餐盘走向回收处。餐具落入收集箱的声响混在食堂背景噪音里，她转身时食堂已经空了不少，光线从西侧窗户斜照进来，在地上拉出暖色的光斑。）

“走吧。阿米娅应该已经到了。”

（她沿走廊走到会议室门口，推开门。室内光线柔和，长桌上摊着一张标记详细的任务地图，红蓝两色的记号笔在路线上标出重点。阿米娅正低头核对一处坐标，闻声抬起头来。）

“凯尔希医生，博士。地图已经整理好了，下午的路线和物资点都做了标注，随时可以开始。”

（凯尔希走到桌边，目光扫过地图上标注的几条路线，随后示意你落座。）

“先把整体方案过一遍，有分歧的地方再逐项理清。”", "会议室", true, "食堂" },
            new object[] { @"（凯尔希在长桌一侧落座，手指点在地图上一条标红的路线。会议室里只有三人，空调风声低缓，桌面上的地图纸张微微卷边。）

“上次行动的后勤缺口主要集中在这条运输线上——补给点间距过大，中途没有备用落脚处。阿米娅已经标了新方案，把两个补给点前移，并增加了高处的观察位。”

（她抬眼看向你，指尖从路线起点缓慢移到终点，随后收回手。）

“整个方案的大框架就是这样。博士，你可以先看看地图上的标注，哪一段有疑问直接提——阿米娅的记录都在这里，可以逐项说明。”", "会议室", false, "食堂" },
            new object[] { @"（凯尔希没有再问，转身走出办公室，步伐平稳地沿着走廊前行。廊灯已经切换成傍晚的暖光，偶尔有干员从身边经过，简短打招呼后便各自忙碌去了。）

（食堂里人不多，打饭窗口飘出热汤的味道。凯尔希端了一份简餐，坐到靠窗的位置，动作利落地拆开筷子的纸封，没有多余的寒暄，只抬手指了一下对面的座位。）

“安静吃完。汇报需要思路清楚，这不是讨论医学伦理的场合，但保持体力同样属于工作纪律的一部分。”

（她吃得快而整洁，餐盘见底后放平餐具，看了一眼终端上的时间。）

“会议室在三楼东侧。阿米娅应该已经把地图铺开了，我们直接过去。”

（凯尔希站起身，等你把餐盘放上回收台，便同步朝楼梯方向走去——每一步都已落到今晚安排的下一个节点上。）", "食堂", false, "办公室" },
            new object[] { @"（凯尔希在页边写下“待补协议编号”的标注，把那张药品采购清单搁进活页夹，又抽出下一组表册。百叶窗透进的光线在桌面缓慢游走，影子比先前拉长了些许。）

“差额先按现有价格登记。协议编号我之后向供货方催补，不影响今天的核对结论。”

她没等你回应，继续翻完剩余几页。电脑屏幕上的表格被逐项勾对，最后一份文件合上时，凯尔希顺手关了显示器电源，桌面收得只剩文件夹和水杯。

“预算核对完成。按既定安排，今天的工作到此结束——去食堂，晚餐。”

凯尔希起身取下衣帽钩上的外套搭在手臂上，等你一起出门。走廊尽头那扇窗户正透进橙红色的夕照，墙上的照明灯已经亮着，这时辰确实已到傍晚。

食堂里饭菜的气味混着蒸汽涌出来，队伍不长不短。凯尔希领了一份意面、一小盘蔬菜和一杯咖啡，端到靠窗的位置坐下。她把咖啡喝了一口，才拿起叉子。

窗外的天光暗下去，玻璃上映出室内灯光。凯尔希低头卷起意面，声音平淡：“吃完之后去会议室。阿米娅应该已经把行动地图整理好了。”", "食堂", false, "办公室" },
            new object[] { @"（凯尔希放下叉子，餐盘里的意面已经见底。她端起咖啡又喝了一口，窗外的天色已经彻底暗下来，食堂里的灯光显出一种明亮的暖黄色。）

“走吧。”

她端着餐盘起身，把用过的餐具放到回收架上，再顺手整理了一下衣领。快步穿过食堂的门，走廊里的LED灯管明亮而均匀，照得地面一片冷白。

凯尔希在会议室门口停下，手指搭住门把，回头看了你一眼：“阿米娅在里面。汇报结束后，由你安排下一步行动。”

她推开门，会议室里铺开的地图被台灯照亮，阿米娅正俯身用笔在路线旁做标记。听到开门声，她抬起头，露出一个简短的笑容：“凯尔希医生，博士，地图已经整理好了，可以直接开始。”

墙上的挂钟指向晚上八点不到，灯光下，地图上的几处重点区域被红色记号笔清晰圈出。", "会议室", true, "食堂" },
            new object[] { @"（凯尔希在门边站定，目光扫过桌面上摊开的地图。台灯的暖光把红色标记照得格外清晰，阿米娅手里的笔还悬在一条路线的末端。）

“汇报开始。阿米娅，你先讲行动路线和重点区域。”

阿米娅应声抬起笔尖，在地图上点了两下：“主干道警戒和优先推进方向已经标好，三处重点区域用红圈标出，时间分配按每处预留了机动余地。路线顺序我做了调整，先处理外围，再进入内圈。”

她讲完，把笔搁在地图边缘，退后半步等你过目。会议室的空调低低地运转着，纸张边缘发出细微的响动。

凯尔希俯身确认了一遍红圈的位置，随后直起身，把目光从地图移向你：“医疗与物资部分我这边已经备齐，预算核对也已完成，预留份额足够覆盖行动中的基本消耗。路线与时间安排没有冲突。”

“好。行动方案通过，汇报结束。”她转向阿米娅，语气平静，“资料归档，明天按此执行。”

阿米娅点点头，把地图小心卷起收进筒里，夹起文件夹：“那我先走了，明天见。”

她的脚步声在走廊里逐渐远去，门被轻轻带上。凯尔希站在原地等了几秒，才侧头看你：“我们也回办公室。今天的结论需要整理归档，正好把药品采购的那处差额一并处理。”

走廊灯光白而均匀，窗外夜色已经沉下来，办公楼里只剩下零星房间还亮着。回到办公室，凯尔希打开台灯，把活页夹放在桌角，拉开椅子坐下，电脑屏幕重新亮起冷白的光。

“整理最多二十分钟。你如果有需要补充的内容，现在可以说。”", "办公室", false, "会议室" }
        };

    [Theory]
    [MemberData(nameof(CurrentNarrativeReplayCases))]
    public async Task CurrentNarrativeReplayUsesFinalLocationAndPresence(
        string text, string expectedLocation, bool expectedGuest, string initialLocation)
    {
        await using var fixture = await Fixture.CreateAsync(shareGuestKnowledge: true);
        fixture.Parent.SceneLocation = initialLocation;

        var plan = await fixture.Director.PlanPrivateAsync(
            fixture.Parent, fixture.MainRole, text, SceneDecisionAuthor.Assistant);

        Assert.Equal(expectedLocation, plan.Location);
        Assert.Equal(expectedGuest ? SceneRoutingAction.OpenAutoScene : SceneRoutingAction.StayPrivate, plan.Routing);
        Assert.Equal(expectedGuest ? new int?[] { 1 } : Array.Empty<int?>(),
            plan.EnteringRoles.Select(role => role.ExistingRoleId));
        if (expectedLocation != initialLocation)
            Assert.True(SceneDirectorService.ShouldAnalyzeAssistantSceneCue(text, initialLocation));
    }

    [Fact]
    public async Task AttributedDepartureClosesAnAlreadyActiveScene()
    {
        await using var fixture = await Fixture.CreateAsync(shareGuestKnowledge: true);
        var scene = await fixture.OpenSceneAsync();
        var text = (string)CurrentNarrativeReplayCases.Last()[0];

        var plan = await fixture.Director.PlanSceneAsync(scene, text, SceneDecisionAuthor.Assistant);

        Assert.Equal(SceneRoutingAction.CloseAutoScene, plan.Routing);
        Assert.Equal(new[] { 1 }, plan.LeavingRoleIds);
        Assert.Empty(plan.EnteringRoles);
        Assert.Equal("办公室", plan.Location);
    }

    [Theory]
    [InlineData("（华法琳低头核对资料，闻声抬起头来。）\n\n“凯尔希医生，资料已经整理好了。”", true)]
    [InlineData("（凯尔希低头核对华法琳送来的资料，随后抬头。）\n\n“资料已经整理好了。”", false)]
    [InlineData("（华法琳低头核对资料。）\n\n旧便签写着“我已经到场。”", false)]
    [InlineData("（华法琳明天在桌旁核对资料。）\n\n“这是未来安排。”", false)]
    [InlineData("（华法琳低头核对资料。）\n\n“我先走了。”\n\n（她仍站在原地等博士答复。）", true)]
    [InlineData("（华法琳翻开资料。）\n\n“我先走了。”\n\n（她转身离开了。）", false)]
    public async Task DirectSpeechAndPronounsUseOnlyAnUnambiguousCurrentNarratorSubject(string text, bool expectedGuest)
    {
        await using var fixture = await Fixture.CreateAsync();

        var plan = await fixture.Director.PlanPrivateAsync(
            fixture.Parent, fixture.MainRole, text, SceneDecisionAuthor.Assistant);

        Assert.Equal(expectedGuest ? SceneRoutingAction.OpenAutoScene : SceneRoutingAction.StayPrivate, plan.Routing);
        Assert.Equal(expectedGuest ? new int?[] { 20 } : Array.Empty<int?>(),
            plan.EnteringRoles.Select(role => role.ExistingRoleId));
    }

    [Theory]
    [InlineData("会议室门虚掩着。她推开门，室内光线柔和，长桌铺着地图，墙面贴着海报，椅子摆得整整齐齐。凯尔希走到桌边坐下。", "会议室")]
    [InlineData("食堂里人不多，凯尔希端了一份简餐，坐到靠窗的位置。", "食堂")]
    [InlineData("会议室里只有三人。凯尔希在长桌旁落座。", "会议室")]
    [InlineData("会议室门虚掩着。她推开门，看了一眼，仍站在门口，没有进去。", "办公室")]
    [InlineData("会议室门虚掩着。华法琳推开门，室内光线柔和。凯尔希仍在办公室核对文件。", "办公室")]
    [InlineData("旧便签写着“食堂里人不多，凯尔希在窗边坐下。”", "办公室")]
    [InlineData("明天食堂里会摆好餐具，我们到时再吃饭。", "办公室")]
    [InlineData("华法琳在食堂里核对资料，我们仍在办公室。", "办公室")]
    public async Task CurrentLocationEvidenceDoesNotDependOnDescriptionLength(string text, string expectedLocation)
    {
        await using var fixture = await Fixture.CreateAsync();

        var plan = await fixture.Director.PlanPrivateAsync(
            fixture.Parent, fixture.MainRole, text, SceneDecisionAuthor.Assistant);

        Assert.Equal(expectedLocation, plan.Location);
    }

    [Fact]
    public async Task AssistantSeeingSomeoneAfterDinnerDoesNotEstablishTheirPresence()
    {
        await using var fixture = await Fixture.CreateAsync(shareGuestKnowledge: true);
        var text = @"（凯尔希站在门边，指尖轻轻叩了一下门框，发出两下短促的声响。办公室的暖气片已经渐渐安静下来，走廊里的脚步声稀疏而清晰。她看向你时，目光平静，没有催促的意思，却也没有收回已经迈出的步子。）

“核对工作已经结束，今天的剩余安排不需要再坐在办公桌前。先去食堂把晚餐用了，之后到会议室见阿米娅。”

（她侧身让开门口位置，等你的目光落在她身上时，又补了一句。）

“如果你觉得还有遗漏，现在说出来还来得及。没有的话，就动身吧。”";

        var plan = await fixture.Director.PlanPrivateAsync(
            fixture.Parent, fixture.MainRole, text, SceneDecisionAuthor.Assistant);

        Assert.Equal(SceneRoutingAction.StayPrivate, plan.Routing);
        Assert.Empty(plan.EnteringRoles);
    }

    [Theory]
    [InlineData("见华法琳。")]
    [InlineData("找华法琳。")]
    [InlineData("到会议室见华法琳。")]
    public async Task UserInstructionsAndAssistantIntentHaveSeparateEntryContracts(string text)
    {
        await using var fixture = await Fixture.CreateAsync();

        var userPlan = await fixture.Director.PlanPrivateAsync(fixture.Parent, fixture.MainRole, text);
        var assistantPlan = await fixture.Director.PlanPrivateAsync(
            fixture.Parent, fixture.MainRole, text, SceneDecisionAuthor.Assistant);

        Assert.Equal(SceneRoutingAction.OpenAutoScene, userPlan.Routing);
        Assert.Equal(new int?[] { 20 }, userPlan.EnteringRoles.Select(role => role.ExistingRoleId));
        Assert.Equal(SceneRoutingAction.StayPrivate, assistantPlan.Routing);
        Assert.Empty(assistantPlan.EnteringRoles);
    }

    [Theory]
    [InlineData("凯尔希看向华法琳，听她说明来意。")]
    [InlineData("我们已经找到了华法琳，她正在门边等候。")]
    public async Task AssistantCurrentObservationStillEstablishesPresence(string text)
    {
        await using var fixture = await Fixture.CreateAsync();

        var plan = await fixture.Director.PlanPrivateAsync(
            fixture.Parent, fixture.MainRole, text, SceneDecisionAuthor.Assistant);

        Assert.Equal(SceneRoutingAction.OpenAutoScene, plan.Routing);
        Assert.Equal(new int?[] { 20 }, plan.EnteringRoles.Select(role => role.ExistingRoleId));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AModelCannotAdmitAnAssistantPlannedGuestWithoutCurrentPresence(bool activeScene)
    {
        var model = new IncorrectCloseModel("open");
        await using var fixture = await Fixture.CreateAsync(model);
        var text = "今天继续讨论行动安排，之后到会议室见华法琳。";

        var plan = activeScene
            ? await fixture.Director.PlanSceneAsync(await fixture.OpenSceneAsync(), text, SceneDecisionAuthor.Assistant)
            : await fixture.Director.PlanPrivateAsync(fixture.Parent, fixture.MainRole, text, SceneDecisionAuthor.Assistant);

        Assert.True(model.Calls > 0);
        Assert.Equal(activeScene ? SceneRoutingAction.ContinueAutoScene : SceneRoutingAction.StayPrivate, plan.Routing);
        Assert.Empty(plan.EnteringRoles);
    }

    [Fact]
    public async Task AmbientHallwaySoundDoesNotMoveTheCurrentOfficeConversation()
    {
        await using var fixture = await Fixture.CreateAsync();
        var text = @"（凯尔希站在办公桌前，没有急着收拾材料。日光从半开的百叶窗间落在预算书封面，照亮标题栏“第二季度医疗支出明细”几个字。走廊里传来一阵轻微的脚步声，又渐渐消失在远处。）

“两种方向。第一种，沿着维修单签收栏那行小数字追下去，把设备科的往来登记调出来；这是从源头核实这笔采购是否真实发生，缺点是要多跑一个科室，上午未必能一次拿全。”

（她把三份材料按原样摆平，指尖在桌面边缘轻敲两下。）

“第二种，先把两处疑点固化成一页摘要，附上现有证据的复印件，把维修档案与仓库台账的矛盾写清楚；这样即使拿不到签收原件，明天会议上也能用现有材料把问题提出来。”

（她抬眼看向你，等着你开口指定方向。）";

        var plan = await fixture.Director.PlanPrivateAsync(
            fixture.Parent, fixture.MainRole, text, SceneDecisionAuthor.Assistant);

        Assert.Equal("办公室", plan.Location);
        Assert.Equal(SceneBoundaryKind.None, plan.Boundary);
        Assert.Equal(SceneRoutingAction.StayPrivate, plan.Routing);
    }

    [Theory]
    [InlineData("凯尔希站在办公桌前。走廊里传来一阵轻微的脚步声。")]
    [InlineData("走廊里的人声传来，凯尔希仍在桌边核对资料。")]
    [InlineData("走廊里传出脚步声，凯尔希仍在办公室核对资料。")]
    [InlineData("透过玻璃望见会议室里的投影。凯尔希仍在办公室。")]
    public async Task PerceptionSourceDoesNotEstablishTheObserversLocation(string text)
    {
        await using var fixture = await Fixture.CreateAsync();

        var plan = await fixture.Director.PlanPrivateAsync(
            fixture.Parent, fixture.MainRole, text, SceneDecisionAuthor.Assistant);

        Assert.Equal("办公室", plan.Location);
        Assert.Equal(SceneBoundaryKind.None, plan.Boundary);
    }

    [Theory]
    [InlineData("（早会正式结束，阿米娅离开会议室，博士和凯尔希回办公室。）", SceneDecisionAuthor.User, "办公室")]
    [InlineData("会议正式结束。博士和凯尔希回到办公室。", SceneDecisionAuthor.User, "办公室")]
    [InlineData("会议正式结束。回办公室。", SceneDecisionAuthor.User, "办公室")]
    [InlineData("会议正式结束。凯尔希回到了办公室。", SceneDecisionAuthor.Assistant, "办公室")]
    [InlineData("会议正式结束。凯尔希已经回了办公室。", SceneDecisionAuthor.Assistant, "办公室")]
    [InlineData("会议正式结束。回办公室吧。", SceneDecisionAuthor.Assistant, "会议室")]
    [InlineData("会议正式结束，明天回办公室。", SceneDecisionAuthor.User, "会议室")]
    [InlineData("会议正式结束，我们没有回办公室。", SceneDecisionAuthor.User, "会议室")]
    public async Task ClosureCarriesTheFinalObservedOrUserRequestedDestination(
        string text, SceneDecisionAuthor author, string expectedLocation)
    {
        await using var fixture = await Fixture.CreateAsync();
        var scene = await fixture.OpenSceneAsync();
        scene.SceneLocation = "会议室";

        var plan = await fixture.Director.PlanSceneAsync(scene, text, author);

        Assert.Equal(SceneRoutingAction.CloseAutoScene, plan.Routing);
        Assert.Equal(expectedLocation, plan.Location);
        Assert.Equal(new[] { 1 }, plan.LeavingRoleIds);
        Assert.Empty(plan.EnteringRoles);
    }

    [Theory]
    [InlineData(@"（凯尔希将铅笔搁在表格边缘，直起身靠向椅背，目光仍然停在那一处标记上。窗外的车流声稀疏了一些，走廊里有人拖着脚步走过。）

“发货单号先不急。刚才我核了一遍，两版数据只差在日期这一处，金额完全一致——这说明不是采购环节出错，是交接登记偏晚了。”

（她伸手将两页纸叠起，翻回封面页签下名字，又把整叠文件理齐，放到桌角。）

“既然核对结果已经收口，我先把结论归档，上午的预算核对就算完成了。之后我要去趟会议室——阿米娅在那里整理任务地图。你若没有其他安排，可以跟我一起过去，正好把今天的行动路径对齐。”") ]
    [InlineData(@"（凯尔希在饮水机旁停住，指尖按住出水键，接满一杯温水。她端着杯子走回桌边，没有坐下，只是把水杯轻轻放在你桌角刚空出的位置旁，杯壁腾起一缕极淡的水汽。）

“上午的任务已经完成，不必在文件堆里再多耗时间。午餐后去会议室，与阿米娅汇合后开始行动汇报。”

（她走到门口，手搭在门把手上，侧过脸看一眼你桌上那杯水，语气平稳，没有催促的意思。走廊里的脚步声比刚才更频繁了些，隐约飘来食堂方向的气味。）

“十分钟后出发，够你整理桌面了。”") ]
    [InlineData(@"（凯尔希回到办公桌后，把刚才那份文件夹翻开，抽出压在最下面的几张预算表。走廊里脚步声渐远，阿米娅已经走远了。）

“下一项是医疗耗材的季度采购复核。之前批给前线小队的止血敷料和镇痛剂，实际消耗比预估超出约一成半。采购部重新提交了报价，但单价上浮了两个点。”

（她把表格推到你面前，指尖点在一列数字上，微蹙的眉头透出一点审视的意味。）

“我倾向压缩非紧急项目的储备量，把这部分额度挪到基础抗生素上。但这样一来，下季度的常规库存会紧一些。博士，这个账要你来定——是维持原预算，还是调整配比？”") ]
    public async Task BackgroundPeopleDoNotMoveTheCurrentFocalParticipants(string text)
    {
        await using var fixture = await Fixture.CreateAsync(shareGuestKnowledge: true);

        var plan = await fixture.Director.PlanPrivateAsync(
            fixture.Parent, fixture.MainRole, text, SceneDecisionAuthor.Assistant);

        Assert.Equal("办公室", plan.Location);
        Assert.Equal(SceneBoundaryKind.None, plan.Boundary);
        Assert.Equal(SceneRoutingAction.StayPrivate, plan.Routing);
    }

    [Theory]
    [InlineData("（食堂里人声鼎沸。凯尔希领了简餐，坐到你对面。）", "食堂")]
    [InlineData("（食堂里只有我们两人。）", "食堂")]
    [InlineData("（我们已经在食堂里坐下。）", "食堂")]
    [InlineData("（走廊里有人拖着脚步走过。）\n\n（凯尔希坐在办公室核对文件。）", "办公室")]
    [InlineData("（会议室里资料已经摊开，阿米娅正在核对地图。）\n\n（凯尔希在办公室处理预算。）", "办公室")]
    [InlineData("会议室里资料已经摊开，阿米娅正在核对地图。凯尔希仍在桌边处理预算。", "办公室")]
    [InlineData("（会议室里只有三名工作人员。）\n\n（凯尔希在办公室。）", "办公室")]
    [InlineData("凯尔希已经在会议室里核对地图。", "会议室")]
    [InlineData("阿米娅走进会议室整理地图。凯尔希仍在办公室核对预算。", "办公室")]
    [InlineData("阿米娅走进会议室整理地图。", "办公室")]
    [InlineData("凯尔希走进会议室整理地图。", "会议室")]
    [InlineData("报告写着“食堂里人不多，凯尔希在里面取餐。”凯尔希合上报告继续核对。", "办公室")]
    [InlineData("凯尔希读到“会议室里只有三人”这句话，然后继续检查办公室桌上的文件。", "办公室")]
    public async Task ANewSettingNeedsCurrentMainOrPlayerFocus(string text, string expectedLocation)
    {
        await using var fixture = await Fixture.CreateAsync(shareGuestKnowledge: true);

        var plan = await fixture.Director.PlanPrivateAsync(
            fixture.Parent, fixture.MainRole, text, SceneDecisionAuthor.Assistant);

        Assert.Equal(expectedLocation, plan.Location);
    }

    [Fact]
    public async Task DepartedGuestSpeakingFromTheWarehouseDoesNotRemainInTheMeeting()
    {
        await using var fixture = await Fixture.CreateAsync(shareGuestKnowledge: true);
        var scene = await fixture.OpenSceneAsync();
        scene.SceneLocation = "会议室";
        var text = @"（阿米娅抱着清单走出会议室，走廊里的脚步声渐渐远去。片刻后，她的声音从走廊尽头传来，清亮而稳定。）

“仓库的灯我开了——第一批物资在左手边货架，我先从常用消耗品开始点。”

（纸张翻动的声音断断续续传来，偶尔夹杂着笔尖在硬纸板上划过的沙沙声。过了一会儿，她提高了一点音量，像是在对远处说话，又像在自言自语。）

“急救包的数量和表上一致，但绷带的余量比预计少了半箱……我记下了，稍后单独标注。”

（脚步声从货架之间慢慢移向仓库深处，货箱被轻轻挪动的声音伴随着她低声核对的呢喃。过了一会儿，她再次开口，气息微微有些起伏，显然正弯腰查看底层的存货。）

“中央区域的备用电池也偏少……不过还没到影响行动的程度。博士，如果你桌上的记录里有最近的补充申请记录，可以帮我对照一下吗？我这边清单上有一个审批日期不太清楚。”";

        var plan = await fixture.Director.PlanSceneAsync(scene, text, SceneDecisionAuthor.Assistant);

        Assert.Equal(SceneRoutingAction.CloseAutoScene, plan.Routing);
        Assert.Equal("会议室", plan.Location);
        Assert.Equal(new[] { 1 }, plan.LeavingRoleIds);
        Assert.Empty(plan.EnteringRoles);
    }

    [Theory]
    [InlineData("阿米娅抱着清单走出会议室。她的声音从走廊尽头传来。阿米娅说道：“我先核对库存。”", true)]
    [InlineData("阿米娅拿着文件夹转身离开了。阿米娅在远处开口说明情况。", true)]
    [InlineData("阿米娅离开了。阿米娅说：“我已经看到了。”", true)]
    [InlineData("阿米娅已经走远了。阿米娅说：“我已经看到了。”", true)]
    [InlineData("阿米娅抱着清单走出会议室。阿米娅走进仓库，阿米娅说：“我在这里核对。”", true)]
    [InlineData("阿米娅抱着清单走出会议室。阿米娅随后推门而入。", false)]
    [InlineData("阿米娅抱着清单走出会议室。阿米娅随后重新走进会议室。", false)]
    [InlineData("阿米娅抱着清单目送凯尔希走出会议室。", false)]
    [InlineData("阿米娅抱着清单看着一位干员离开会议室。", false)]
    [InlineData("阿米娅没有抱着清单走出会议室。", false)]
    public async Task DepartureNeedsTheActingSubjectAndOnlyActualReturnRestoresPresence(string text, bool expectedDeparture)
    {
        await using var fixture = await Fixture.CreateAsync();
        var scene = await fixture.OpenSceneAsync();
        scene.SceneLocation = "会议室";

        var plan = await fixture.Director.PlanSceneAsync(scene, text, SceneDecisionAuthor.Assistant);

        Assert.Equal(expectedDeparture ? SceneRoutingAction.CloseAutoScene : SceneRoutingAction.ContinueAutoScene, plan.Routing);
        Assert.Equal(expectedDeparture ? new[] { 1 } : Array.Empty<int>(), plan.LeavingRoleIds);
        Assert.Empty(plan.EnteringRoles);
    }

    [Theory]
    [InlineData("（阿米娅走出会议室，随即又回到桌旁坐下。）继续刚才的分工，暂时不核对编号。", false)]
    [InlineData("阿米娅走出会议室，然后她又回到原位。", false)]
    [InlineData("阿米娅走出会议室，随后返回座位坐下。", false)]
    [InlineData("阿米娅走出会议室，随即重新走进会议室。", false)]
    [InlineData("阿米娅回到桌旁，随后转身走出会议室。", true)]
    [InlineData("阿米娅走出会议室，随后准备回到桌旁。", true)]
    [InlineData("阿米娅走出会议室，但没有回到桌旁。", true)]
    [InlineData("阿米娅走出会议室，凯尔希随后回到桌旁。", true)]
    [InlineData("阿米娅走出会议室，我回到桌旁。", true)]
    public async Task AReturnRestoresOnlyItsOwnActorsPresenceAndTheLastCompletedEventWins(string text, bool leaves)
    {
        await using var fixture = await Fixture.CreateAsync();
        var scene = await fixture.OpenSceneAsync();
        scene.SceneLocation = "会议室";

        var userPlan = await fixture.Director.PlanSceneAsync(scene, text, SceneDecisionAuthor.User);

        Assert.Equal(leaves ? new[] { 1 } : Array.Empty<int>(), userPlan.LeavingRoleIds);
        Assert.Equal(leaves ? SceneRoutingAction.CloseAutoScene : SceneRoutingAction.ContinueAutoScene, userPlan.Routing);
        Assert.Equal("会议室", userPlan.Location);
        if (!text.Contains("我回到"))
        {
            var assistantPlan = await fixture.Director.PlanSceneAsync(scene, text, SceneDecisionAuthor.Assistant);
            Assert.Equal(userPlan.LeavingRoleIds, assistantPlan.LeavingRoleIds);
            Assert.Equal(userPlan.Routing, assistantPlan.Routing);
        }
    }

    [Theory]
    [InlineData("凯尔希", SceneDecisionAuthor.User, false)]
    [InlineData("你", SceneDecisionAuthor.User, false)]
    [InlineData("凯尔希", SceneDecisionAuthor.Assistant, true)]
    [InlineData("你", SceneDecisionAuthor.Assistant, true)]
    public async Task FirstPersonAcknowledgementDoesNotCarryAnotherRolesSubjectForUserNarration(
        string recipient, SceneDecisionAuthor author, bool guestLeaves)
    {
        await using var fixture = await Fixture.CreateAsync();
        var scene = await fixture.OpenSceneAsync();
        var text = $"（阿米娅坐在桌边，我向{recipient}点头示意，走出办公室。）";

        var plan = await fixture.Director.PlanSceneAsync(scene, text, author);

        Assert.Equal(guestLeaves ? new[] { 1 } : Array.Empty<int>(), plan.LeavingRoleIds);
        Assert.Empty(plan.EnteringRoles);
    }

    [Theory]
    [InlineData("凯尔希", SceneDecisionAuthor.User, false)]
    [InlineData("你", SceneDecisionAuthor.User, false)]
    [InlineData("凯尔希", SceneDecisionAuthor.Assistant, true)]
    [InlineData("你", SceneDecisionAuthor.Assistant, true)]
    public async Task FirstPersonOrientationKeepsTheUserAndAssistantActorBoundaries(
        string recipient, SceneDecisionAuthor author, bool guestLeaves)
    {
        await using var fixture = await Fixture.CreateAsync();
        var scene = await fixture.OpenSceneAsync();
        var text = $"（阿米娅坐在桌边，我转向{recipient}，走出办公室。）";

        var plan = await fixture.Director.PlanSceneAsync(scene, text, author);

        Assert.Equal(guestLeaves ? new[] { 1 } : Array.Empty<int>(), plan.LeavingRoleIds);
        Assert.Empty(plan.EnteringRoles);
    }

    private sealed class Fixture : IAsyncDisposable
    {
        private readonly string path = Path.Combine(Path.GetTempPath(), $"chatapp-director-events-{Guid.NewGuid():N}.db");
        private Factory factory = null!;
        private ChatHistoryService history = null!;
        public SceneDirectorService Director { get; private set; } = null!;
        public Conversation Parent { get; private set; } = null!;
        public Role MainRole { get; private set; } = null!;

        public static async Task<Fixture> CreateAsync(IChatCompletionService? model = null, bool shareGuestKnowledge = false)
        {
            var fixture = new Fixture();
            try
            {
                fixture.factory = new Factory(fixture.path);
                await using (var db = await fixture.factory.CreateDbContextAsync())
                {
                    await db.Database.EnsureCreatedAsync();
                    db.Roles.AddRange(
                        new Role { Id = 1, Name = "阿米娅" },
                        new Role { Id = 10, Name = "凯尔希" },
                        new Role { Id = 20, Name = "华法琳" });
                    db.KnowledgeGroups.AddRange(
                        new KnowledgeGroup { Id = 1, Name = "客人资料" },
                        new KnowledgeGroup { Id = 10, Name = "主角资料" });
                    db.RoleKnowledgeGroups.AddRange(
                        new RoleKnowledgeGroup { RoleId = 1, KnowledgeGroupId = 1 },
                        new RoleKnowledgeGroup { RoleId = 10, KnowledgeGroupId = 10 },
                        new RoleKnowledgeGroup { RoleId = 20, KnowledgeGroupId = 10 });
                    if (shareGuestKnowledge)
                        db.RoleKnowledgeGroups.Add(new RoleKnowledgeGroup { RoleId = 1, KnowledgeGroupId = 10 });
                    await db.SaveChangesAsync();
                }
                fixture.history = new ChatHistoryService(fixture.factory, NullLogger<ChatHistoryService>.Instance);
                fixture.Parent = await fixture.history.CreateConversationAsync(10);
                fixture.Parent = await fixture.history.UpdatePrivateSceneAsync(
                    fixture.Parent.Id, "资料核对", "办公室");
                var roles = new RoleService(fixture.factory, NullLogger<RoleService>.Instance);
                fixture.MainRole = (await roles.GetAsync(10))!;
                var vectors = new SqliteVectorStore(
                    NullLogger<SqliteVectorStore>.Instance, $"Data Source={fixture.path};Pooling=False");
                var knowledge = new KnowledgeService(
                    fixture.factory, new ZeroEmbeddingService(), vectors, NullLogger<KnowledgeService>.Instance);
                fixture.Director = model is null
                    ? new SceneDirectorService(new EmptyConfiguration(), fixture.history, roles, knowledge,
                        NullLogger<SceneDirectorService>.Instance)
                    : new SceneDirectorService(new EmptyConfiguration(configured: true), fixture.history, roles, knowledge,
                        NullLogger<SceneDirectorService>.Instance, _ => (new Kernel(), model));
                return fixture;
            }
            catch
            {
                await fixture.DisposeAsync();
                throw;
            }
        }

        public Task<Conversation> OpenSceneAsync() => new SceneLifecycleService(factory).OpenAsync(
            new SceneOpenRequest(Parent.Id, MainRole.Id,
                new[] { (1, SceneParticipantSource.UserIntroduced) }, 0, "办公室", SceneName: "资料核对"));

        public Task<Conversation> OpenMultiGuestSceneAsync() => new SceneLifecycleService(factory).OpenAsync(
            new SceneOpenRequest(Parent.Id, MainRole.Id,
                new[] { (1, SceneParticipantSource.UserIntroduced), (20, SceneParticipantSource.UserIntroduced) },
                0, "办公室", SceneName: "资料核对"));

        public ValueTask DisposeAsync()
        {
            foreach (var suffix in new[] { "", "-wal", "-shm" })
                if (File.Exists(path + suffix)) File.Delete(path + suffix);
            return ValueTask.CompletedTask;
        }
    }

    private sealed class Factory(string path) : IDbContextFactory<AppDbContext>
    {
        public AppDbContext CreateDbContext() => new(new DbContextOptionsBuilder<AppDbContext>()
            .UseSqlite($"Data Source={path};Pooling=False").Options);
        public Task<AppDbContext> CreateDbContextAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(CreateDbContext());
    }

    private sealed class ZeroEmbeddingService : IEmbeddingService
    {
        public Task<float[]> EmbedAsync(string text, CancellationToken ct = default) =>
            Task.FromResult(new[] { 0.5f, 0.5f });
        public Task<IReadOnlyList<float[]>> EmbedBatchAsync(IReadOnlyList<string> texts, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<float[]>>(texts.Select(_ => new[] { 0.5f, 0.5f }).ToArray());
    }

    private sealed class EmptyConfiguration(bool configured = false) : IConfigurationService
    {
        public Task<AiSettings> LoadAsync(CancellationToken ct = default) => Task.FromResult(configured
            ? new AiSettings { ApiKey = "test-key", ChatModel = "test-model", EnableKnowledgeBase = false }
            : new AiSettings());
        public Task SaveAsync(AiSettings settings, CancellationToken ct = default) => Task.CompletedTask;
        public Task<bool> IsConfiguredAsync(CancellationToken ct = default) => Task.FromResult(false);
    }

    private sealed class IncorrectCloseModel(string action) : IChatCompletionService
    {
        public int Calls { get; private set; }
        public IReadOnlyDictionary<string, object?> Attributes { get; } = new Dictionary<string, object?>();

        public Task<IReadOnlyList<ChatMessageContent>> GetChatMessageContentsAsync(
            ChatHistory chatHistory, PromptExecutionSettings? executionSettings = null,
            Kernel? kernel = null, CancellationToken cancellationToken = default)
        {
            Calls++;
            var entering = action is "close" or "open" ? "20" : string.Empty;
            var enteringNames = action is "close" or "open" ? "\"华法琳\"" : string.Empty;
            var location = action == "close" ? "医疗部" : "办公室";
            var sceneName = action == "close" ? "错误的新场景" : "资料核对";
            return Task.FromResult<IReadOnlyList<ChatMessageContent>>(new[]
            {
                new ChatMessageContent(AuthorRole.Assistant,
                    $$"""{"action":"{{action}}","enteringRoleIds":[{{entering}}],"enteringRoleNames":[{{enteringNames}}],"leavingRoleIds":[1],"targetRoleIds":[],"location":"{{location}}","sceneName":"{{sceneName}}","reason":"错误判断"}""")
            });
        }

        public IAsyncEnumerable<StreamingChatMessageContent> GetStreamingChatMessageContentsAsync(
            ChatHistory chatHistory, PromptExecutionSettings? executionSettings = null,
            Kernel? kernel = null, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();
    }
}
