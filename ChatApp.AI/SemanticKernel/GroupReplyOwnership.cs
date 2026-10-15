using System.Text.RegularExpressions;
using ChatApp.Core.Models;

namespace ChatApp.AI.SemanticKernel;

/// <summary>
/// Rejects explicit speaker switches, rather than moving another role's text into
/// a message generated with the wrong knowledge and memory context.
/// </summary>
internal static partial class GroupReplyOwnership
{
    public static bool IsValid(string reply, Role speaker, IEnumerable<Role> members)
    {
        if (string.IsNullOrWhiteSpace(reply) || !reply.Any(char.IsLetterOrDigit)) return false;
        var ownName = Regex.Escape(speaker.Name.Trim());
        var withoutHeading = Regex.Replace(reply,
            @"^\s*(?:(?:\[|【)" + ownName + @"(?:\]|】)\s*[:：]?|(?:\*\*)?" + ownName + @"(?:\*\*)?\s*[:：])\s*",
            string.Empty, RegexOptions.CultureInvariant);
        if (!withoutHeading.Any(char.IsLetterOrDigit)) return false;

        // Names mentioned inside the current speaker's dialogue are legitimate:
        // "阿米娅，先核对记录" must not be mistaken for Amiya's own reply.
        var narration = QuotedText().Replace(reply, match => new string(' ', match.Length));
        var memberList = members.ToArray();
        var subjectNames = string.Join("|", memberList.Where(role => !string.IsNullOrWhiteSpace(role.Name))
            .Select(role => Regex.Escape(role.Name.Trim())).Append("我"));
        foreach (var member in memberList)
        {
            if (member.Id == speaker.Id || string.IsNullOrWhiteSpace(member.Name)) continue;
            var name = Regex.Escape(member.Name.Trim());
            var boundary = @"(?:^|[\r\n（(。！？.!?；;，,]|而|随后|接着|与此同时|此时|这时|另一边|然后|并且)\s*(?:[-*#]\s*)*";
            var subject = @"(?:(?:" + subjectNames + @")\s*(?:与|和|、|及)\s*)*" + name;
            if (Regex.IsMatch(narration, boundary + @"(?:(?:\[|【)" + name + @"(?:\]|】)|" + name + @"(?:\*\*)?\s*[:：])",
                    RegexOptions.CultureInvariant) ||
                Regex.IsMatch(narration, boundary + subject + @"\s*" + ActionPredicate,
                    RegexOptions.CultureInvariant))
                return false;

            // Parentheses are the role-play action surface, so a different named
            // subject is invalid even if the action verb is unfamiliar. Possessed
            // objects (阿米娅的日志) remain ordinary scene references.
            foreach (Match action in ParentheticalAction().Matches(narration))
                if (Regex.IsMatch(action.Value, boundary + subject + @"(?!\s*(?:的|身旁|身边|面前|背后|手里|手中))",
                        RegexOptions.CultureInvariant))
                    return false;
        }
        return true;
    }

    // Deliberately require a named subject at a narrative boundary plus an action
    // predicate. Merely looking toward somebody, referring to their papers, or
    // asking them a question must remain legal.
    private const string ActionPredicate =
        @"(?:(?:闻言|听罢|听后|随即|随后|于是|接着|立刻|轻轻|轻声|低声|缓缓|微微|默默|忽然|突然|先|也|又|仍|没有|并未|正|正在)\s*)*" +
        @"(?:说(?:道|着|了|：|:)|答(?:道|应)|回答(?!过|的)|回应(?!过|的)|接话|开口|问(?:道|了|：|:)|反问|补充(?:道|说)|打断|解释(?:道|说)|" +
        @"点(?:头|了)|摇(?:头|了)|抬(?:头|手|眼|起)|低(?:头|下)|转(?:身|头|过)|回头|看(?:向|着|了)|望向|" +
        @"走|离开|起身|坐(?:下|在)|站(?:起|在)|迈|抱(?:起|着)|拿(?:起|出)|取(?:出|来)|放(?:下|好)|收(?:起|好)|翻(?:开|到|动)|" +
        @"推(?:开|过)|递|伸(?:手|出)|握|吸(?:了|气)|叹(?:了|气)|笑(?:了|着|道)|皱眉|沉默|垂(?:下|眼)|眨眼|" +
        @"的(?:手|指尖|目光|视线|眉|眼神|声音|语气|脚步|耳朵|尾巴)(?![里中内上下]))";

    [GeneratedRegex("\"[^\"]*(?:\"|$)|“[^”]*(?:”|$)|「[^」]*(?:」|$)|『[^』]*(?:』|$)", RegexOptions.CultureInvariant)]
    private static partial Regex QuotedText();

    [GeneratedRegex(@"[（(][^）)]*[）)]", RegexOptions.CultureInvariant)]
    private static partial Regex ParentheticalAction();
}
