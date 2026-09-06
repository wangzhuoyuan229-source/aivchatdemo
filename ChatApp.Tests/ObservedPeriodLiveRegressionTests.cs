using ChatApp.Core.Models;
using ChatApp.Infrastructure.Repositories;

namespace ChatApp.Tests;

public sealed class ObservedPeriodLiveRegressionTests
{
    [Fact]
    public void ActualSunlightTransitionUsesItsCurrentDestination()
    {
        const string text = """
            （门锁轻轻落下，办公室重新变得安静。阿米娅方才翻动过的文件还摊在桌面上，阳光已从上午的斜照转为正午的直射。角落里饮水机发出短暂的滴水声。）

            “会议结束不等于这张桌子上的工作结束。刚才两处疑点都已有定论，具体落到纸面上还得各写一份说明。”

            （凯尔希从笔筒里抽出一支黑色签字笔，在报告页脚的空白处写下“待修订”三个字，笔尖划过纸张的沙沙声清晰可闻。）

            “我的建议是——打印纸科目挂错这条，写一份更正说明附在四月归档摘要后；一万七的差额则直接在附注中补一条引用来源。两份改动都不动总额，也不影响明天会议的主线内容。”

            （她写完，将笔搁在文件夹上方，抬眼看向你。桌面上的蓝色文件夹已叠成两摞，一摞是已核清的，另一摞还剩下三四本未拆封。）
            """;
        var result = StoryRuntimeService.InferTime(text, 0, NarrativePeriod.AM, 600);
        Assert.NotNull(result);
        Assert.Equal(NarrativePeriod.PM, result.Value.Period);
        Assert.Null(result.Value.MinuteOfDay);
    }

    [Fact]
    public void AfternoonEnvironmentDoesNotRequireASpecificMovementVerb()
    {
        const string text = """
            （办公室恢复了安静，只有窗式空调机体发出间歇性的低鸣。午后的阳光斜切过桌面，将摊开的预算表染上一层不刺眼的暖色。凯尔希拿起手边那支黑笔，在便签纸上写下两个编号，撕下后推到办公桌中央，笔尖点着其中一个。）

            “第一种选择：沿费用类别逐项复查——设备、耗材、人员培训三块分开对，把明细分栏与汇总表逐行对齐，找出所有口径不一致之处，形成一份完整修正清单。”

            （她的指尖滑向便签上的第二个编号，语气平稳。“第二种选择：只针对已发现的异常条目反查原始凭证，把打印纸采购与那笔备用条目追溯到审批、发票和归档记录，确认到底有没有实质性问题——这份工作更少，但只解决当前两个疑点，不保证其他条目没有同类遗漏。”）

            （她把笔放回桌面，双手拢在身前，目光从便签移向你。“两条路的目的地不同：全面核理会得到完整但较慢的结果，反查则是快而窄。选哪一种，看你想怎么看待这份预算。”“如果暂时不想做决定，也可以先处理手边已经标好页码的文件。”）
            """;
        var result = StoryRuntimeService.InferTime(text, 0, NarrativePeriod.AM, 600);
        Assert.NotNull(result);
        Assert.Equal(NarrativePeriod.PM, result.Value.Period);
        Assert.Null(result.Value.MinuteOfDay);
    }

    [Fact]
    public void ClockBeforeEightDoesNotClaimExactEight()
    {
        const string text = """
            （凯尔希放下叉子，餐盘里的意面已经见底。她端起咖啡又喝了一口，窗外的天色已经彻底暗下来，食堂里的灯光显出一种明亮的暖黄色。）

            “走吧。”

            她端着餐盘起身，把用过的餐具放到回收架上，再顺手整理了一下衣领。快步穿过食堂的门，走廊里的LED灯管明亮而均匀，照得地面一片冷白。

            凯尔希在会议室门口停下，手指搭住门把，回头看了你一眼：“阿米娅在里面。汇报结束后，由你安排下一步行动。”

            她推开门，会议室里铺开的地图被台灯照亮，阿米娅正俯身用笔在路线旁做标记。听到开门声，她抬起头，露出一个简短的笑容：“凯尔希医生，博士，地图已经整理好了，可以直接开始。”

            墙上的挂钟指向晚上八点不到，灯光下，地图上的几处重点区域被红色记号笔清晰圈出。
            """;
        Assert.Null(StoryRuntimeService.InferTime(text, 0, NarrativePeriod.PM, 1110));
        var coarse = StoryRuntimeService.InferTime(text, 0, NarrativePeriod.AM, 600);
        Assert.NotNull(coarse);
        Assert.Equal(NarrativePeriod.PM, coarse.Value.Period);
        Assert.Equal(1110, coarse.Value.MinuteOfDay);
        Assert.Contains("约定锚点", coarse.Value.Reason);
    }

    [Fact]
    public void ExplainedTransportScheduleDoesNotSetTheCurrentClock()
    {
        const string text = """
            （凯尔希推门走进会议室，手里夹着一份文件夹。她先扫了一眼桌上摊开的地图，视线停顿在阿米娅整理好的文件堆上，才在博士对面的位置坐下）

            "晨间广播还没结束，时间正好。医疗组的物资清单我已经核对完毕，绷带、止血凝胶和基础抗生素的存量够用三天。昨天临时调入的十二人巡逻队需要做一次基础体检——这件事由我负责，不占用行动时间。"

            （她翻开文件夹，手指停在第二页，目光从地图上那两处红圈移到阿米娅面前的文件上）

            "阿米娅整理的优先级顺序，我没有异议。物资运输路线上的岔口比较多，巡逻轮换方案的衔接点你们定，我只负责确认医疗点设置得是否够近。地图上东侧那个哨站，离最近的医疗点隔了两道山坡，担架搬运不方便。如果可能，把临时医疗箱加在运输清单里。"

            （凯尔希合上文件夹，指尖在桌沿轻叩一下，语气平缓地补了一句）

            "先请阿米娅把路线衔接的部分讲完，我再补充医疗相关的细节。你手边那份文件，第三页夹着一张物资分配表，和地图红圈是对应的。"

            （阿米娅微微点头，将手边文件翻到对应页码，指尖划过第三页的物资分配表，然后在地图上沿红线比划）

            "好的，凯尔希医生。物资运输那边的顺序是——上午八点先是第一车从仓库出发，沿东侧主干道到中转站，补给箱卸在那里，再由小队分批送往前哨点。这个方案的好处是，主干道路况较稳，可让巡逻队在中午前完成第一次轮换，既不耽误下午的训练，也留有应对临时调度的余地。"

            "至于外围巡逻的衔接点，"（指尖沿地图向上移动，停在岔路口标记处）"这边分叉较多，按原方案，两支巡逻队会在三号标示点交汇、互换区域。不过既然凯尔希医生提到东侧哨站的路程问题，我建议把临时医疗箱加在第一车的运输清单里，随补给箱一起放到三号标示点。"

            （阿米娅抬眼看向你，语气保持着汇报的平稳节奏，但语速略有加快）"这部分就是我整理的优先级顺序里，排在第一位的事项。如果博士同意，第一车出发前我会把物资清单同步给凯尔希医生。接下来是外围巡逻的人员分组安排——您是想听我继续把这部分讲完，还是先确认一下运输方案的调整？"
            """;
        Assert.Null(StoryRuntimeService.InferTime(text, 0, NarrativePeriod.AM, null));
    }

    [Fact]
    public void DinnerContextSurvivesTheCompleteSixTurnMealEpisode()
    {
        string[] replies =
        [
            """
            凯尔希将手中的预算表翻过一页，目光在几行数字上短暂停留，指尖点了点其中一处。

            （办公室里的空调低低地运转着，桌上摊着两份核对了一半的文件，旁边的笔筒里插着两支用旧的钢笔。）

            “上午的核对还剩最后一项。阿米娅那边的会议资料也已经准备好了，等这里收尾，我们直接过去就行。”

            她说着，把其中一张明细单推到桌子边缘，向你的方向略作示意。

            “这一栏的核算方式与前两个月不同，我标了说明，你看一眼有没有异议。没有的话，我就按这个口径封卷。”
            """,
            """
            凯尔希注意到你示意继续，便将那页明细单收回，在“核算口径调整”一栏写下简短的批注，随后把两份文件对齐叠好，放入标着“已核对”的文件夹。

            （她站起身，顺手拿起桌角的一杯水喝了一口，又放下，目光掠过墙上的挂钟。）

            “预算核对到这里就结束了。会议室那边，阿米娅应该已经把任务地图整理好了。”

            她将文件夹夹在臂下，走到办公室门口，拉开门，回头看了你一眼。

            “走吧，先吃晚饭，再过去开会。趁热。”
            """,
            """
            凯尔希在门口停了一步，侧过身看着你，神色平淡但语气里带着一点催促。

            “晚饭先简单解决，之后直接去会议室。阿米娅那边不用等我们太久。”

            她说完，率先走出办公室，走廊里的灯光亮得出奇，远处隐约传来食堂餐具碰撞的声响。她走了两步又放缓脚步，等你跟上。

            “刚才那份明细的备注我已经留好，今晚开会前不需要再回办公室取。你只管跟我走就行。”
            """,
            """
            凯尔希见你跟上，便放慢了脚步，走在走廊里。她一手夹着文件夹，另一只手轻轻按了一下胃部的位置，步子不快不慢，显然是习惯了在正点之外进食的节奏。

            （走廊尽头传来食堂门帘被掀开的声响，空气里飘着一股热汤和烤面包的味道，白炽灯的光落在光洁的地砖上，把两个人的影子拉得很长。）

            “坐下吃就行，不用点太多。开会前我不想把胃填得太满。”

            她推开食堂的门，挑了一张靠近角落的小桌坐下，把文件夹放在椅子旁边，朝柜台方向抬了抬下巴。

            “你先去点餐，我在这里看着东西。等你回来，我们简单吃完就去会议室。”
            """,
            """
            凯尔希把文件夹平放在桌面一侧，将餐巾纸取下对齐，抬眼看向你点餐的方向。食堂的灯光暖黄，后厨传来锅铲碰铁盘的声音，周围几张桌子的人正低声交谈。

            （她靠在椅背上，双手交叠放在桌沿，指尖有节奏地轻点两下，像是在等待间隙里走一遍今晚会议的流程。）

            “会议的重点是任务地图上的几个标注点，阿米娅会按她整理的结果逐项说明。你听的过程中如果有不确定的地方，直接提出来就行。”

            她见你端食物回来，稍微坐直了身子，把桌面让出一半。

            “吃完这顿，就直接过去。”
            """,
            """
            凯尔希见你落座，没有多言，将面前的一碗热汤慢慢搅了两圈，喝了一口，随即放下调羹。

            （食堂里人声渐稀，角落里只剩下碗碟碰撞和远处水龙头滴落的声音。她扫了一眼手表上的时间，又将目光落回你面前的食物上。）

            “吃得差不多了就动身。阿米娅那边不该等太久。”

            她将最后一口面包吃完，用餐巾轻拭手指，起身把托盘归拢好，站在桌边等你。她的公文夹已经合上，搭在右臂上。
            """,
        ];
        Assert.Equal(6, replies.Length);
        for (var index = 0; index < replies.Length; index++)
        {
            var preceding = replies.Take(index).Reverse().Take(4).ToArray();
            var inferred = StoryRuntimeService.InferTime(replies[index], 0, NarrativePeriod.AM, null, preceding);
            if (index < 5) Assert.True(inferred is null, $"Turn {index + 1} has not eaten: {inferred}");
            else
            {
                Assert.NotNull(inferred);
                Assert.Equal(NarrativePeriod.PM, inferred.Value.Period);
                Assert.Equal(1110, inferred.Value.MinuteOfDay);
            }
        }
    }

    [Fact]
    public void AfternoonAmbientAirSupportsOnlyACoarsePeriod()
    {
        const string text = """
            （凯尔希走到办公室门口，手指搭在门把上，短暂回望了你一眼。走廊的灯光斜斜落在门框边，把室内与过道分隔成两片明暗不同的区域。）

            “预算核对的收尾事项已经办完，现在食堂应该还有热菜供应。你不反对的话，就直接过去。”

            （她推开门，靠走廊一侧的通风窗送来一缕室外空气，带着午后渐暖的气息。她等在门边，没有走远，等你起身同行的意思明确后才会迈步。）
            """;
        var inferred = StoryRuntimeService.InferTime(text, 0, NarrativePeriod.AM, null);
        Assert.NotNull(inferred);
        Assert.Equal(NarrativePeriod.PM, inferred.Value.Period);
        Assert.Null(inferred.Value.MinuteOfDay);
    }

    [Fact]
    public void WorkCompletionDoesNotCompleteTheSubsequentMealPlan()
    {
        const string text = """
            （凯尔希站在门边，指尖轻轻叩了一下门框，发出两下短促的声响。办公室的暖气片已经渐渐安静下来，走廊里的脚步声稀疏而清晰。她看向你时，目光平静，没有催促的意思，却也没有收回已经迈出的步子。）

            “核对工作已经结束，今天的剩余安排不需要再坐在办公桌前。先去食堂把晚餐用了，之后到会议室见阿米娅。”

            （她侧身让开门口位置，等你的目光落在她身上时，又补了一句。）

            “如果你觉得还有遗漏，现在说出来还来得及。没有的话，就动身吧。”
            """;
        Assert.Null(StoryRuntimeService.InferTime(text, 0, NarrativePeriod.AM, null));
        Assert.Null(StoryRuntimeService.InferTime(text, 0, NarrativePeriod.PM, null));
    }

    [Fact]
    public void HistoricalMaintenanceNarrativeDoesNotAdvanceThreeDays()
    {
        const string text = """
            （阿米娅把抱着的行动文件放在桌角，从文件夹侧面抽出一张折叠的清单，展开后上面是几行手写记录。她坐下时衣料摩擦声很轻，目光先落在凯尔希指过的那一页。）

            “设备采购这边，我上周核对过医疗舱B区的维修记录。旧监护仪去年十月那次维修，其实没有真的更换主板——维修单上写着‘返厂检测’，三天后机器就送回了科室继续使用。”

            （她将那张手写清单推到桌面中央，指尖点向标注日期的那一行。挂钟的走针声在短暂停顿里变得更清晰。）

            “也就是说，去年十月并没有发生实际的配件更换。到这次采购申请重新报上同型号主板时，维修档案和申请单却拼出了‘已更换’的闭环。”

            （阿米娅抬头看向你，语气认真而平稳。）

            “如果把维修单原件的签收栏调出来，再用采购审批日期和退货单对一遍，这个漏洞应该就能落到具体经手人身上。凯尔希医生，仓库台账那边是不是已经有对应记录了？”

            （凯尔希把另一份台账复印件推到阿米娅那份清单旁边，三张纸在桌面拼成一列。她手指点在仓库退货记录那一栏，纸张边缘有反复翻折的痕迹。）

            “仓库台账这边，退货单上的经手人签名和维修单签收栏不是同一个笔迹。更巧的是，退货日期正好填在采购审批通过后的第二天。”

            （她端起咖啡杯，发现已经空了，放回桌角时杯底在玻璃台面上发出轻响。窗外走廊传来有人推车经过的轱辘声，又很快远去。）

            “两条线已经对上了：维修档案说‘已更换’，仓库台账说‘已退货’，而采购审批卡在两者之间。阿米娅提到的签收栏原件，是现在唯一没被补全的环节。”

            （凯尔希看向你，顺手把三份材料按时间顺序排列好，指尖轻叩桌面。）

            “上午剩余的时间足够调出签收档案。你决定——是现在就去档案室取原件，还是先把这两处疑点整理成一页摘要，留给明天会议用？”
            """;
        Assert.Null(StoryRuntimeService.InferTime(text, 0, NarrativePeriod.AM, 600));
    }

    [Theory]
    [InlineData("她讲起去年十月的维修过程。三天后机器送回了科室。")]
    [InlineData("她回顾上周的行动记录。三小时后队伍抵达目的地。")]
    [InlineData("订单写着上个月的交付日期。第二天机器完成安装。")]
    public void HistoricalContextContinuesUntilAnExplicitCurrentBoundary(string text)
    {
        Assert.Null(StoryRuntimeService.InferTime(text, 0, NarrativePeriod.AM, 600));
        Assert.Equal(870, StoryRuntimeService.InferTime(text + "现在时钟显示下午14:30。",
            0, NarrativePeriod.AM, 600)?.MinuteOfDay);
    }

    [Theory]
    [InlineData("核对工作结束。先去食堂把晚餐用了。")]
    [InlineData("工作结束，去把晚餐吃完。")]
    [InlineData("先去食堂吃完晚餐再开会。")]
    public void ProposedMealsDoNotBorrowCompletionFromOtherEvents(string text)
    {
        Assert.Null(StoryRuntimeService.InferTime(text, 0, NarrativePeriod.AM, 600));
    }

    [Fact]
    public void UnrelatedTaskEndsPendingMealContext()
    {
        const string current = "她将最后一口面包吃完。";
        string[] continuation = ["她在食堂坐下等点餐。", "先吃晚饭，再去开会。"];
        Assert.Equal(1110, StoryRuntimeService.InferTime(current, 0, NarrativePeriod.AM, null, continuation)?.MinuteOfDay);
        Assert.Null(StoryRuntimeService.InferTime(current, 0, NarrativePeriod.AM, null,
            ["现在回办公室重新核对预算。", .. continuation]));
    }

    [Fact]
    public void HabitAboutEatingOutsideRegularHoursIsNotActualEating()
    {
        string[] preceding = ["先吃晚饭，再去开会。"];
        Assert.Null(StoryRuntimeService.InferTime("显然是习惯了在正点之外进食的节奏。",
            0, NarrativePeriod.AM, null, preceding));
        Assert.Equal(1110, StoryRuntimeService.InferTime("她正进食。",
            0, NarrativePeriod.AM, null, preceding)?.MinuteOfDay);
        Assert.Equal(1110, StoryRuntimeService.InferTime("她正在进食。",
            0, NarrativePeriod.AM, null, preceding)?.MinuteOfDay);
    }

    [Fact]
    public void RelativeDateOfARecordedEventIsNotTheNextNarrativeDay()
    {
        Assert.Null(StoryRuntimeService.InferTime("退货日期正好填在采购审批通过后的第二天。", 0, NarrativePeriod.AM, 600));
        Assert.Equal(1, StoryRuntimeService.InferTime("第二天，机器送回科室。", 0, NarrativePeriod.AM, 600)?.DayIndex);
        Assert.Equal(1, StoryRuntimeService.InferTime("到了第二天，机器送回科室。", 0, NarrativePeriod.AM, 600)?.DayIndex);
    }

    [Theory]
    [InlineData("会议的顺序是，上午八点先讨论预算，再讨论物资。")]
    [InlineData("手术方案如下：下午两点开始麻醉，三点开始手术。")]
    [InlineData("课程时间表：上午十点开始数学课。")]
    public void PlanExplanationsAreNotCurrentObservations(string text)
    {
        Assert.Null(StoryRuntimeService.InferTime(text, 0, NarrativePeriod.AM, null));
        Assert.Equal(660, StoryRuntimeService.InferTime(text + "现在时钟显示上午十一点。", 0, NarrativePeriod.AM, null)?.MinuteOfDay);
    }

    [Theory]
    [InlineData("墙上的挂钟指向晚上八点不到。")]
    [InlineData("现在快到20:00了。")]
    [InlineData("挂钟显示晚上八点左右。")]
    public void ApproximateClockDoesNotOverwriteKnownMinutes(string text)
    {
        Assert.Null(StoryRuntimeService.InferTime(text, 0, NarrativePeriod.PM, 1110));
        Assert.Null(StoryRuntimeService.InferTime(text, 0, NarrativePeriod.PM, 1195));
    }

    [Theory]
    [InlineData("现在差五分到晚上八点。")]
    [InlineData("现在晚上八点差五分。")]
    [InlineData("现在差五分钟到八点。")]
    public void ClockWithAnExplicitMinuteDifferenceIsExactlyComputable(string text)
    {
        Assert.Equal(1195, StoryRuntimeService.InferTime(text, 0, NarrativePeriod.PM, 1110)?.MinuteOfDay);
        Assert.Null(StoryRuntimeService.InferTime(text, 0, NarrativePeriod.PM, 1195));
    }

    [Fact]
    public void ClockMinuteDifferenceNormalizesAcrossMidnight()
    {
        var result = StoryRuntimeService.InferTime("次日凌晨零点差十五分。", 0, NarrativePeriod.PM, 1110);
        Assert.NotNull(result);
        Assert.Equal(0, result.Value.DayIndex);
        Assert.Equal(NarrativePeriod.PM, result.Value.Period);
        Assert.Equal(1425, result.Value.MinuteOfDay);
    }

    [Theory]
    [InlineData("如果阳光已从上午的斜照转为正午的直射，我们再出发。")]
    [InlineData("她回忆午后的阳光斜切过桌面。")]
    [InlineData("画册写着“午后的阳光斜切过桌面”。")]
    [InlineData("下午的预算表已经放到桌面上。")]
    [InlineData("下午的任务安排已经写在报告上。")]
    public void PlannedHistoricalReferencedAndScheduledPeriodIsNotCurrent(string text)
    {
        Assert.Null(StoryRuntimeService.InferTime(text, 0, NarrativePeriod.AM, 600));
    }
}
