using ChatApp.Core.Models;
using Microsoft.SemanticKernel.ChatCompletion;

namespace ChatApp.AI.SemanticKernel;

/// <summary>Turns a brief continuation cue into a concrete, agency-preserving reply instruction.</summary>
internal static class ShortReplyProgressionPolicy
{
    private static readonly HashSet<string> ContinuationCues = new(StringComparer.OrdinalIgnoreCase)
    {
        "嗯", "嗯嗯", "嗯哼", "嗯好", "哦", "噢", "喔", "好", "好的", "好啊", "好吧",
        "行", "行吧", "可以", "明白", "知道了", "收到", "是", "是的", "对", "对的",
        "继续", "继续吧", "你继续", "接着说", "然后呢", "走", "走吧", "ok", "okay"
    };

    internal const string Instruction = """
[本轮短回应承接]
最新用户输入是简短应答或继续信号。先从紧邻上文找出仍在进行的事情，再由当前发言角色自己的行动推进一个可见的小节点，给出具体的准备或行动进展；不要只附和、沉默、重复上一轮内容，或反问用户要做什么。准备、开始、完成是不同阶段，没有可靠结论时停在准备或当前行动，不为了推进而宣称核查成功。
仅输出当前角色自己的动作和对白，不代其他角色接话。若同轮已有其他角色发言，承接其刚刚完成的进展，不重做同一件事；若没有已建立的情节，先给出符合当前设定的自然开场。
简短应答不等于用户同意某个选项，不替用户写台词、动作、内心结论、重大决定或不可逆结果。若上文有未决选择，先推进当前角色能够独立完成的准备或说明，停在需要用户决定的位置。
保持已确认的时间、地点、人物在场状态与任务连续性；新的小进展不能冒充固定世界观事实或未核实的证据，不因短回应强行转场、跳过时间或引入新角色。知识边界和本轮运行时确认仍然有效。
普通动作与信息结论必须分开：可以整理已有物件、写下待核问题或拟定检查步骤，不能以“看过”“核对后”为由凭空得出内容一致、没有错漏、未拆封或原件未登记等结论。没有新证据时保持未知，不重复前文未经依据的断言。
以上仅是生成指令，不在可见正文中解释或复述。
""";

    internal const string GroupLengthInstruction = "群聊以整轮的实际进展与信息量判断是否充分；当前角色只需提供一项具体、有用的回应或准备，不要求每个人凑足固定字数。承接同轮已有进展，不空白、只附和或重复他人的内容，不为加长回复补造事实或流程。";
    internal const string GroupTurnContinuityInstruction = "EarlierRepliesThisTurn只包含本轮已保存的角色回复，按实际先后排列，均发生在CurrentUserInput之后；它们不是新的用户请求。按消息作者承接已完成的本人有限答复，不再要求同一人重复这项答复或重新核对已答编号；本人答复完成不代表实物核验或整个多人任务完成。不能因为前一位已回答或离场，就说用户的安排来晚了。记录中的编号、职责、核查结果等不因被保存为历史就成为可靠的外部事实，仍须有当前角色可用的可靠资料支持。";
    private const string PrivateLengthInstruction = "本轮至少80个实质字，通常约120—220字，以两段有信息的对白配合一至两段简短自行动作展开：说明一项已有依据，做一项本人能够独立完成的准备，交代目前做到哪一步。篇幅不足时展开自己的回应和已知信息的边界，不预设新的纸面栏目、记录、签字手续或处理流程；不要把“可以核对”扩写成“已经与记录一致”。";

    internal static bool IsShortContinuation(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return false;
        var normalized = text.Trim().TrimEnd('。', '！', '!', '，', ',', '…', '.', '~', '～').TrimEnd();
        if (normalized is "（继续）" or "(继续)" or "（继续吧）" or "(继续吧)") return true;
        return ContinuationCues.Contains(normalized);
    }

    internal static void AppendToHistory(ChatHistory history, IReadOnlyList<Message> messages, bool isGroupReply = false) =>
        AppendToHistory(history, messages.LastOrDefault(message => message.Author == MessageAuthor.User)?.Content, isGroupReply);

    internal static void AppendToHistory(ChatHistory history, string? userText, bool isGroupReply = false)
    {
        if (IsShortContinuation(userText)) history.AddSystemMessage(Instruction + "\n" +
            (isGroupReply ? GroupLengthInstruction : PrivateLengthInstruction));
    }
}
