using ChatApp.Core.Models;
using ChatApp.Infrastructure.Data;
using ChatApp.Infrastructure.Repositories;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;

namespace ChatApp.Tests;

public sealed class NarrativeTimeRegressionTests
{
    [Theory]
    [InlineData("明天下午才开会，现在别推进时间。")]
    [InlineData("昨天下午开会。")]
    [InlineData("如果下午开会，就带上文件。")]
    [InlineData("会议安排在下午。")]
    [InlineData("不要等到下午。")]
    [InlineData("还没到下午。")]
    [InlineData("晨光照在桌上，等下午核对入库单，按上午的进度可以完成。")]
    [InlineData("如果把矿区设为第一优先，上午去矿区，下午返回，夜间再安排侦察。")]
    [InlineData("走廊在清晨格外安静。除了下午的路线复核，医疗部上午还有预算待签。")]
    [InlineData("便签写着“现在下午 14:30”，她把便签放回抽屉。")]
    [InlineData("大家听到“晚餐结束”一词都笑了。")]
    [InlineData("她合眼睡着了。")]
    [InlineData("她准备睡十分钟。")]
    [InlineData("三小时后需要开会。")]
    [InlineData("三小时后，我们需要开会。")]
    [InlineData("下午返回时再核对预算。")]
    [InlineData("阿米娅点了点头，又提出了三点建议。")]
    [InlineData("现在先解决更重要的问题——午餐。")]
    [InlineData("午餐后再带你去会议室——阿米娅应该已经把行动地图整理好了。")]
    [InlineData("用餐后直接去会议室。")]
    [InlineData("吃完直接去会议室。")]
    [InlineData("饭后还有和阿米娅的碰头。")]
    [InlineData("我建议第一轮优先确认西区，那里的读数在清晨又往上走了一点。")]
    [InlineData("西区巡逻队预计在十五分钟后集合。我已经把清晨读取的源石活性数据同步到队长的行动终端，出发前还会再确认一次装备。")]
    [InlineData("补给车定在上午十点出发。")]
    [InlineData("复核排定在下午两点半。")]
    [InlineData("如果指针刚过十一点，我们再出发。")]
    [InlineData("她计划把手表指向下午三点。")]
    [InlineData("说明书写着“指针刚过十一点”，她合上说明书。")]
    [InlineData("昨天午间的食堂已有不少人排着队。")]
    [InlineData("如果午间的食堂已有不少人排着队，我们就去面包房。")]
    [InlineData("告示写着“午间的食堂已有不少人排着队”。")]
    [InlineData("我已经吃好了。保管员中午不休息。")]
    public void NonCurrentEventsDoNotAdvanceTime(string text)
    {
        Assert.Null(StoryRuntimeService.InferTime(text, 0, NarrativePeriod.AM, 600));
    }

    [Fact]
    public void LivePlannedMealReplyDoesNotAdvanceClock()
    {
        const string text = """
            （凯尔希将文件夹归位，拿起搭在椅背的外套，侧身看向你。走廊里传来远处办公室关门的声音，日光已偏向正午。）
            "预算那处差异不用你操心，我会找财务跟进。现在先解决更重要的问题——午餐。"
            （她先一步走出办公室，在门边稍停，等你跟上。走廊里消毒水的气味淡了许多，午间人流正往食堂方向汇集。）
            "吃完直接去会议室。阿米娅应该已经把行动地图铺开了，她做事一向比我们准时。"
            """;
        Assert.Null(StoryRuntimeService.InferTime(text, 0, NarrativePeriod.AM, null));
    }

    [Fact]
    public void LiveOverNoonReplyAdvancesPeriodWithoutInventingMinutes()
    {
        const string text = """
            （凯尔希将核对完成的单据按编号顺序叠好，用回形针夹住边缘，放进桌角的文件托盘里。走廊里传来远处自动门开合的轻响，日光灯的白光落在桌面上，整间办公室安静得只剩空调出风口的低鸣。）
            "上午的工作到此为止。这两处差异我会在下午会议前告知阿米娅，让行动地图标注供应商区域的时候避开这个歧义点。"
            （她拿起自己那杯水喝了一口，随即瞥了眼墙上的挂钟，示意时间已经过午。又看向你，语气平淡却带着确定的安排。她没问你要不要现在吃饭，只是将文件收好，把桌面留出一片空白。）
            "收拾一下桌面。按计划先去食堂，用餐后直接去会议室。"
            """;
        var result = StoryRuntimeService.InferTime(text, 0, NarrativePeriod.AM, null);
        Assert.NotNull(result);
        Assert.Equal(NarrativePeriod.PM, result.Value.Period);
        Assert.Null(result.Value.MinuteOfDay);
    }

    [Fact]
    public void LiveQuantityAndSchedulesDoNotInventMorningTimes()
    {
        const string quantity = """
            （阿米娅低头将凯尔希推来的预算表与自己面前的地图对照片刻，指尖沿着西区路线的红线划过，随即抬起头，目光在凯尔希和你之间来回确认了一下）
            “凯尔希医生的提议很及时。物资清单上的几个医疗补给节点，确实与我规划的巡逻路线有重叠。”
            （她起身走到墙边，将地图上的三处标注逐一指出来）
            “比如西区的三号检查站、南区的临时补给点，还有东侧的仓储区入口——这三个位置都在第一、二轮路线的必经节点上。如果物资能先行集中到这里，由巡逻队顺带完成分配，会节省不少人力和运输时间。”
            （阿米娅回过身，声音平稳而清晰，带着工作时的认真语气）
            “今天的规划是三条路线：第一轮从西区出发，检查废弃厂房和社区联络站；第二轮转南区市场，重点核查昨天的源石活性异常区域；第三轮覆盖东侧仓储区。考虑监测波动，我建议第一轮优先确认西区，那里的读数在清晨又往上走了一点。”
            （她重新坐回桌边，将地图完全转向你，温水杯的杯沿正对着你的手边）
            “博士，路线和物资对接的安排我已整理成大致方案。您先看看是否有需要调整的地方；如果没有冲突，我们就可以按这个顺序开始。”
            """;
        const string schedule = """
            （阿米娅刚走出会议室不远，听到身后凯尔希提起物资清单的事，脚步略微顿了一下。她回头看了一眼办公室方向，随后轻轻叩了叩走廊拐角处通讯终端，调出今天的巡逻队出发记录）
            “博士，西区巡逻队预计在十五分钟后集合。我已经把清晨读取的源石活性数据同步到队长的行动终端，出发前还会再确认一次装备。”
            （她站在走廊窗边，晨光落在肩膀上。她低头看了看通讯终端上的时间，又抬眼望向你，带着一点等待确认的认真神情）
            “第二轮的南区路线，补给点那两台检测仪我会让巡逻队交接时留意磨损情况，不再记入常规耗材。”
            “如果九点前您和凯尔希医生确认完签核栏，我会正好在出发前把第一轮队伍送出去，顺路把调度单带回来。”
            """;
        const string departure = """
            （办公室门被轻轻叩了两下。阿米娅推门进来，手里多了一份刚打印的表格，边角还带着新墨水的温度。）
            “不好意思，刚去后勤确认了装车时间。补给车定在上午十点出发，医疗物资的缺口已经并进调配单——凯尔希医生刚才提的那笔划款，财务那边需要博士的签字才能走备用额度。”
            （她走到办公桌边，把那张表格放在凯尔希推来的文件旁。纸上列着物资明细的编号，正好与便签上的金额对应。）
            “如果先看物资清单，我这里还有一份随车物品核对的简表，和凯尔希医生的账目能对上；直接划款的话，表格最下方已经有填好的支取栏，就差您一个签名了。您定。”
            """;
        Assert.Null(StoryRuntimeService.InferTime(quantity, 0, NarrativePeriod.AM, null));
        Assert.Null(StoryRuntimeService.InferTime(schedule, 0, NarrativePeriod.AM, 60));
        Assert.Null(StoryRuntimeService.InferTime(departure, 0, NarrativePeriod.AM, null));
    }

    [Fact]
    public void LiveClockAndObservedMiddayHaveDifferentTimePrecision()
    {
        const string clock = """
            （凯尔希扫过最后两页数字，在总表角落签下名字缩写，将整叠文件压实放入“已核”的筐内。她抬手看了眼表，指针刚过十一点。）
            “核对完毕。剩下的事下午再说，现在去食堂把午饭解决掉——你早上没吃多少，这点我记得很清楚。”
            （凯尔希站起身，把长外套搭到臂弯间，空出一只手指向门口。）
            “楼下那家备餐面包房也开着，想换换口味就顺路带一份。我在门口等你，你锁门就行。”
            """;
        const string midday = """
            （凯尔希将文件夹放进抽屉，锁好，顺手把桌上的笔收进笔筒。她推开椅子站起身，把外套披上肩膀，回头看了一眼确认你已跟上。办公室门在她身后轻轻合拢，走廊里传来鞋跟落在地砖上的声响。）
            “下午的库房单据，如果那边交接的人没换，应该很快能办完。剩下的时间可以把七月那批设备的折旧表重新过一遍，下周一要交。”
            （她推开食堂门，饭菜的热气夹着番茄和牛肉的味道扑面而来。午间的食堂已有不少人排着队，打饭窗口传出餐盘和铁勺碰撞的叮当声。她朝靠窗的空位扬了扬下巴，示意你坐下，目光在前方的菜单牌上扫过。）
            “今天有焖牛肉和卷心菜汤，配一份黑麦面包。博士先找个位置，我去拿餐。”
            """;
        var exact = StoryRuntimeService.InferTime(clock, 0, NarrativePeriod.AM, null);
        Assert.NotNull(exact);
        Assert.Equal(660, exact.Value.MinuteOfDay);
        var coarse = StoryRuntimeService.InferTime(midday, 0, NarrativePeriod.AM, null);
        Assert.NotNull(coarse);
        Assert.Equal(NarrativePeriod.PM, coarse.Value.Period);
        Assert.Null(coarse.Value.MinuteOfDay);
    }

    [Theory]
    [InlineData("她回想起上午的检查，此刻夜幕降临。", 0, NarrativePeriod.AM, 600, 0, NarrativePeriod.PM, 1110)]
    [InlineData("她打算明天收工，随后窗外夜幕降临。", 0, NarrativePeriod.AM, 600, 0, NarrativePeriod.PM, 1110)]
    [InlineData("晚餐还没结束。但现在已经 20:15。", 0, NarrativePeriod.PM, 1110, 0, NarrativePeriod.PM, 1215)]
    [InlineData("午饭结束。现在两点半刚过，阿米娅已经在会议室。", 0, NarrativePeriod.PM, null, 0, NarrativePeriod.PM, 870)]
    [InlineData("午饭结束。现在两点半刚过，阿米娅已经在会议室。", 0, NarrativePeriod.AM, 600, 0, NarrativePeriod.PM, 870)]
    [InlineData("她睡了整整一夜。现在八点半，窗外晨光明亮。", 0, NarrativePeriod.PM, 1260, 1, NarrativePeriod.AM, 510)]
    [InlineData("现在是下午三点半。", 0, NarrativePeriod.AM, 600, 0, NarrativePeriod.PM, 930)]
    [InlineData("现在 PM 3:30。", 0, NarrativePeriod.AM, 600, 0, NarrativePeriod.PM, 930)]
    [InlineData("三小时后，我们抵达目的地。", 0, NarrativePeriod.PM, 1260, 1, NarrativePeriod.AM, 0)]
    [InlineData("3小时后醒来。", 0, NarrativePeriod.PM, 1260, 1, NarrativePeriod.AM, 0)]
    [InlineData("她闭眼睡着了十分钟，然后醒来。", 0, NarrativePeriod.AM, 600, 0, NarrativePeriod.AM, 610)]
    [InlineData("半小时后，文件核对完成。", 0, NarrativePeriod.AM, 600, 0, NarrativePeriod.AM, 630)]
    [InlineData("过了二十分钟，她合上文件。", 0, NarrativePeriod.AM, 600, 0, NarrativePeriod.AM, 620)]
    [InlineData("三小时以后，我们抵达目的地。", 0, NarrativePeriod.PM, 1260, 1, NarrativePeriod.AM, 0)]
    [InlineData("三天后，来到医疗部。", 0, NarrativePeriod.AM, 600, 3, NarrativePeriod.AM, 600)]
    [InlineData("她熄灯睡下，直到天亮。", 0, NarrativePeriod.PM, 1260, 1, NarrativePeriod.AM, 480)]
    [InlineData("她睡了整整一夜，醒来已是清晨。", 0, NarrativePeriod.PM, 1260, 1, NarrativePeriod.AM, 480)]
    [InlineData("“现在已经是下午 14:30。”她指了指时钟。", 0, NarrativePeriod.AM, 600, 0, NarrativePeriod.PM, 870)]
    [InlineData("她拿起自己那杯水喝了一口，随即瞥了眼墙上的挂钟，示意时间已经过午。", 0, NarrativePeriod.AM, 600, 0, NarrativePeriod.PM, null)]
    [InlineData("时过正午，我们继续核对文件。", 0, NarrativePeriod.AM, 600, 0, NarrativePeriod.PM, null)]
    [InlineData("午餐已经解决了，两人收好餐盘。", 0, NarrativePeriod.AM, 600, 0, NarrativePeriod.PM, 720)]
    public void CurrentEventsUseExactTimesDurationsAndScopedLandmarks(
        string text, int day, NarrativePeriod period, int? minute,
        int expectedDay, NarrativePeriod expectedPeriod, int? expectedMinute)
    {
        var actual = StoryRuntimeService.InferTime(text, day, period, minute);
        Assert.NotNull(actual);
        Assert.Equal(expectedDay, actual.Value.DayIndex);
        Assert.Equal(expectedPeriod, actual.Value.Period);
        Assert.Equal(expectedMinute, actual.Value.MinuteOfDay);
    }

    [Theory]
    [InlineData("文件柜把手在夕照里泛着冷光。", 1110)]
    [InlineData("走廊里传来晚间巡查人员经过的脚步声。", 1110)]
    [InlineData("她推开门，夜风迎面拂过。", 1110)]
    [InlineData("现在到了傍晚。", 1110)]
    [InlineData("晚餐时段刚过半，她端着餐盘坐下。", 1110)]
    [InlineData("午间阳光已经移过桌角。", null)]
    [InlineData("下午的核对结束。", null)]
    public void CurrentPeriodEvidenceAdvancesWithAppropriatePrecision(string text, int? expectedMinute)
    {
        var result = StoryRuntimeService.InferTime(text, 0, NarrativePeriod.AM, 600);
        Assert.NotNull(result);
        Assert.Equal(NarrativePeriod.PM, result.Value.Period);
        Assert.Equal(expectedMinute, result.Value.MinuteOfDay);
        if (expectedMinute.HasValue) Assert.Contains("约定锚点", result.Value.Reason);
    }

    [Theory]
    [InlineData("如果夕照在把手上泛着冷光，我们就关灯。")]
    [InlineData("她回想起夜风迎面拂过的那次出行。")]
    [InlineData("说明书写着“午间阳光已经移过桌角”。")]
    [InlineData("告示写着“晚间巡查人员经过走廊”。")]
    [InlineData("食堂每天晚餐结束后清洁餐盘。")]
    [InlineData("食堂的晚餐结束时间是 19:00。")]
    [InlineData("保管员中午不休息，她已经吃好了。")]
    [InlineData("她安静吃完，放下筷子。")]
    public void PlansReferencesBusinessFactsAndUnspecifiedMealsDoNotInventTime(string text)
    {
        Assert.Null(StoryRuntimeService.InferTime(text, 0, NarrativePeriod.AM, 600));
    }

    [Fact]
    public void ObservedEveningAdvancesAnExistingAfternoonButNeverOverridesAnExactClock()
    {
        Assert.Equal(1110, StoryRuntimeService.InferTime("夜风迎面拂过。", 0, NarrativePeriod.PM, 720)?.MinuteOfDay);
        Assert.Null(StoryRuntimeService.InferTime("夜风迎面拂过。", 0, NarrativePeriod.PM, 1200));
        Assert.Null(StoryRuntimeService.InferTime("午间阳光已经移过桌角。", 0, NarrativePeriod.PM, 750));
        Assert.Equal(1085, StoryRuntimeService.InferTime("现在 18:05，夜风迎面拂过。", 0, NarrativePeriod.PM, 720)?.MinuteOfDay);
    }

    [Theory]
    [InlineData("明天先去吃晚饭。")]
    [InlineData("如果先吃晚饭，之后再开会。")]
    [InlineData("说明书写着“先去吃晚饭”。")]
    [InlineData("食堂晚饭后会关闭。")]
    public void RecentMealReferenceMustDescribeAnImminentPlan(string preceding)
    {
        Assert.Null(StoryRuntimeService.InferTime("她安静吃完，放下筷子。", 0, NarrativePeriod.AM, 600, [preceding]));
    }

    [Fact]
    public void PreviousDinnerDoesNotBecomeDinnerAfterAnExplicitNewDay()
    {
        var next = StoryRuntimeService.InferTime("次日，她安静吃完，放下筷子。",
            0, NarrativePeriod.PM, 1110, ["先去食堂。晚饭后见阿米娅。"]);
        Assert.NotNull(next);
        Assert.Equal(1, next.Value.DayIndex);
        Assert.Equal(NarrativePeriod.AM, next.Value.Period);
        Assert.Null(next.Value.MinuteOfDay);
    }

    [Theory]
    [InlineData(true, false, false, true)]
    [InlineData(false, false, false, false)]
    [InlineData(true, true, false, false)]
    [InlineData(true, false, true, false)]
    public async Task MealReferenceIsIsolatedToContinuousCompletedTurnsOfTheSameConversationAndDay(
        bool sameConversation, bool gap, bool changedDay, bool shouldAdvance)
    {
        var path = Path.Combine(Path.GetTempPath(), $"meal-context-{Guid.NewGuid():N}.db");
        try
        {
            var factory = new Factory(path);
            await using (var db = factory.CreateDbContext())
            {
                await db.Database.EnsureCreatedAsync();
                db.Roles.AddRange(new Role { Id = 1, Name = "凯尔希" }, new Role { Id = 2, Name = "阿米娅" });
                await db.SaveChangesAsync();
            }
            var history = new ChatHistoryService(factory, NullLogger<ChatHistoryService>.Instance);
            var first = await history.CreateConversationAsync(1, "已有用餐安排的私聊");
            var other = await history.CreateConversationAsync(2, "不同角色的私聊");
            Assert.Equal(first.StorySessionId, other.StorySessionId);
            var runtime = new StoryRuntimeService(factory);
            var previous = await runtime.StartTurnAsync(first.Id);
            await history.AddMessageAsync(new Message
            {
                ConversationId = first.Id, RoleId = 1, Author = MessageAuthor.Assistant,
                DialogueTurnId = previous.Id, Content = "先去食堂。晚饭后见阿米娅。"
            });
            await runtime.CompleteTurnAsync(previous.Id);
            if (gap)
            {
                var intervening = await runtime.StartTurnAsync(first.Id);
                await runtime.CompleteTurnAsync(intervening.Id);
            }
            if (changedDay)
            {
                await using var db = factory.CreateDbContext();
                var story = await db.StorySessions.SingleAsync();
                story.DayIndex++;
                await db.SaveChangesAsync();
            }
            var current = await runtime.StartTurnAsync(sameConversation ? first.Id : other.Id);
            const string text = "她安静吃完，放下筷子。";
            var proposal = await runtime.PreviewTimeCueAsync(current.Id, text, NarrativeTimeAdvanceSource.Assistant);
            Assert.Equal(shouldAdvance, proposal is not null);
            if (proposal is not null)
            {
                Assert.Equal(NarrativeTimeAdvanceSource.Assistant, proposal.Source);
                Assert.Contains("餐别", proposal.Reason);
                Assert.DoesNotContain("用户", proposal.Reason);
            }
            var applied = await runtime.ApplyAssistantTimeCueAsync(current.Id, 0, text);
            Assert.Equal(shouldAdvance ? NarrativePeriod.PM : NarrativePeriod.AM, applied.Period);
            Assert.Equal(shouldAdvance ? 1110 : (int?)null, applied.MinuteOfDay);
        }
        finally
        {
            foreach (var suffix in new[] { "", "-shm", "-wal" })
                if (File.Exists(path + suffix)) File.Delete(path + suffix);
        }
    }

    [Theory]
    [InlineData(2, false, true)]
    [InlineData(2, true, false)]
    [InlineData(5, false, false)]
    public async Task MealEpisodeLookbackIsContinuousAndBounded(int mealSteps, bool interrupted, bool shouldAdvance)
    {
        var path = Path.Combine(Path.GetTempPath(), $"meal-episode-{Guid.NewGuid():N}.db");
        try
        {
            var factory = new Factory(path);
            await using (var db = factory.CreateDbContext())
            {
                await db.Database.EnsureCreatedAsync();
                db.Roles.Add(new Role { Id = 1, Name = "凯尔希" });
                await db.SaveChangesAsync();
            }
            var history = new ChatHistoryService(factory, NullLogger<ChatHistoryService>.Instance);
            var conversation = await history.CreateConversationAsync(1, "连续用餐活动");
            var runtime = new StoryRuntimeService(factory);
            var texts = new List<string> { "先吃晚饭，之后开会。" };
            if (interrupted) texts.Add("现在回办公室重新核对预算。");
            texts.AddRange(Enumerable.Repeat("她在食堂坐下等点餐。", mealSteps));
            foreach (var text in texts)
            {
                var previous = await runtime.StartTurnAsync(conversation.Id);
                await history.AddMessageAsync(new Message
                {
                    ConversationId = conversation.Id, RoleId = 1, Author = MessageAuthor.Assistant,
                    DialogueTurnId = previous.Id, Content = text
                });
                await runtime.CompleteTurnAsync(previous.Id);
            }
            var current = await runtime.StartTurnAsync(conversation.Id);
            var proposal = await runtime.PreviewTimeCueAsync(current.Id, "她将最后一口面包吃完。",
                NarrativeTimeAdvanceSource.Assistant);
            Assert.Equal(shouldAdvance, proposal is not null);
            if (proposal is not null) Assert.Equal(1110, proposal.ToMinuteOfDay);
        }
        finally
        {
            foreach (var suffix in new[] { "", "-shm", "-wal" })
                if (File.Exists(path + suffix)) File.Delete(path + suffix);
        }
    }

    [Fact]
    public async Task CoarseTimeCannotEraseMinuteOrPermitBackwardPersistedTurn()
    {
        var path = Path.Combine(Path.GetTempPath(), $"narrative-time-{Guid.NewGuid():N}.db");
        try
        {
            var factory = new Factory(path);
            await using (var db = factory.CreateDbContext())
            {
                await db.Database.EnsureCreatedAsync();
                db.Roles.Add(new Role { Id = 1, Name = "凯尔希" });
                await db.SaveChangesAsync();
            }
            var history = new ChatHistoryService(factory, NullLogger<ChatHistoryService>.Instance);
            var conversation = await history.CreateConversationAsync(1, "时间单调性");
            var runtime = new StoryRuntimeService(factory);
            foreach (var text in new[] { "现在上午 10:00", "上午继续整理", "现在 09:00" })
            {
                var turn = await runtime.StartTurnAsync(conversation.Id);
                Assert.False(await runtime.HasTimeAdvanceAsync(turn.Id));
                var proposal = await runtime.PreviewTimeCueAsync(turn.Id, text, NarrativeTimeAdvanceSource.User);
                if (text != "现在上午 10:00") Assert.Null(proposal);
                // Apply is also a safety boundary, even if a caller bypasses Preview.
                var actual = await runtime.ApplyTimeCueAsync(turn.Id, text);
                Assert.Equal(600, actual.MinuteOfDay);
                Assert.Equal(text == "现在上午 10:00", await runtime.HasTimeAdvanceAsync(turn.Id));
                if (text == "现在上午 10:00")
                {
                    Assert.Null(await runtime.PreviewTimeCueAsync(turn.Id, "三小时后醒来", NarrativeTimeAdvanceSource.Assistant));
                    Assert.Equal(600, (await runtime.ApplyAssistantTimeCueAsync(turn.Id, 0, "三小时后醒来")).MinuteOfDay);
                }
                await runtime.CompleteTurnAsync(turn.Id);
            }
            await using var verify = factory.CreateDbContext();
            Assert.Single(await verify.NarrativeTimelineEvents.ToListAsync());
            Assert.All(await verify.DialogueTurns.ToListAsync(), turn => Assert.Equal(600, turn.MinuteOfDay));
        }
        finally
        {
            foreach (var suffix in new[] { "", "-shm", "-wal" })
                if (File.Exists(path + suffix)) File.Delete(path + suffix);
        }
    }

    [Theory]
    [InlineData("会议没有结束，阿米娅推门而入。", "阿米娅推门而入")]
    [InlineData("如果今天散会，华法琳就会离开。现在阿米娅推门而入。", "现在阿米娅推门而入")]
    [InlineData("只是回忆华法琳走进会议室。现在阿米娅推门而入。", "现在阿米娅推门而入")]
    [InlineData("阿米娅和华法琳分别回答。", "阿米娅和华法琳分别回答")]
    [InlineData("阿米娅现在推门而入。", "阿米娅现在推门而入")]
    [InlineData("用餐后我们来到会议室。", "用餐后我们来到会议室")]
    [InlineData("吃完直接去了会议室。", "吃完直接去了会议室")]
    [InlineData("阿米娅肯定在会议室。", "阿米娅肯定在会议室")]
    [InlineData("阿米娅确定在会议室。", "阿米娅确定在会议室")]
    [InlineData("阿米娅一定在会议室。", "阿米娅一定在会议室")]
    public void NonCurrentScopeKeepsIndependentCurrentEvents(string text, string expected)
    {
        Assert.Equal([expected], NarrativeEventText.GetCurrentClauses(text));
    }

    private sealed class Factory(string path) : IDbContextFactory<AppDbContext>
    {
        public AppDbContext CreateDbContext() => new(new DbContextOptionsBuilder<AppDbContext>()
            .UseSqlite($"Data Source={path};Pooling=False").Options);

        public Task<AppDbContext> CreateDbContextAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(CreateDbContext());
    }
}
