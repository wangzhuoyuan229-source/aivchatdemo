using System.Text.RegularExpressions;

namespace ChatApp.Core.Models;

/// <summary>Separates current narrative clauses from plans, recalled events and quoted references.</summary>
public static class NarrativeEventText
{
    private const string HistoricalPattern =
        @"回忆|回想|想起|还记得|记得|曾经|说过|曾说|昨天|昨日|昨晚|昨夜|前天|去年|前年|上次|当年|当时|(?:上|前)(?:一)?(?:周|个月|月|季度|年度)";
    private static readonly Regex Historical = new(HistoricalPattern);
    private static readonly Regex NonCurrent = new(
        @"如果|假如|假设|要是|倘若|万一|或许|也许|可能|" +
        HistoricalPattern + "|" +
        @"明天|明日|明早|明晚|下次|改天|(?<!天|时|钟)以后|将来|下周|打算|计划|将要|即将|" +
        @"准备(?:去|到|找|叫|出发|睡|开会|用餐)|安排在|(?<!肯|确|一|固|锁)定在|预计|预定|预估|需要|届时|还有.{0,12}待|" +
        @"(?:方案|流程|顺序|安排|时间表)(?:是|为|如下|[：:])|" +
        @"(?:午餐|午饭|晚餐|晚饭|早餐|早饭|吃饭|用餐|饭)后(?:再|才|还有|直接(?:去(?!了)|到(?!了)|带))|" +
        @"吃完(?:饭)?(?:后)?(?:再|直接(?:去(?!了)|到(?!了)|带))|" +
        @"等(?:到)?(?:下午|晚上|午后|明天)|(?:下午|晚上|午后).{0,12}(?:之前|时再|就能|才会)|不曾|未曾");

    private static readonly Regex Negation = new(@"没有|并未|尚未|还没|不要|不能|不会|(?<!分|告|区|差)别(?!处)");

    private static readonly Regex Conditional = new(@"如果|假如|假设|要是|倘若|万一");
    private static readonly Regex WaitingCondition = new(
        @"(?:等(?!到了|待了|候了|了)(?:待|候)?|(?<!接|招)待|缺(?:少)?|欠缺|(?:还|仍|尚|只)差)(?!了)[^。！？!?，,；;（）()\r\n]{0,32}" +
        @"(?:到场|入场|抵达|到达|进来|走进|进入|来到|回来|回到|过来|离开|返回|来了|到了)");
    private static readonly Regex CurrentBoundary = new(@"现在|此刻|眼下|这时|但|然而|不过");
    private static readonly Regex QuotedReference = new(
        @"回忆|回想|想起|记得|引用|读到|写着|写道|听到|提到|提及|这句话|这段话|一词|字样|台词|例句");

    public static IReadOnlyList<string> GetCurrentClauses(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return Array.Empty<string>();
        var result = new List<string>();
        // Ordinary character speech remains usable. Only quoted text explicitly
        // presented as a reference is removed, before its punctuation is split.
        var value = Regex.Replace(text, "[“「『\"](?<quoted>[^”」』\"]*)[”」』\"]", match =>
        {
            var prefix = text[..match.Index];
            var lastBoundary = prefix.LastIndexOfAny(['。', '！', '？', '\n', '，', ',']);
            prefix = prefix[(lastBoundary + 1)..];
            var suffix = text[(match.Index + match.Length)..];
            var nextBoundary = suffix.IndexOfAny(['。', '！', '？', '\n', '，', ',']);
            if (nextBoundary >= 0) suffix = suffix[..nextBoundary];
            return QuotedReference.IsMatch(prefix) || QuotedReference.IsMatch(suffix)
                ? string.Empty
                : match.Value;
        });

        // Historical explanation can span several sentences in a paragraph.
        // A new narrative paragraph or explicit "now" restores the live scene.
        foreach (var paragraph in Regex.Split(value, @"\r?\n[ \t]*\r?\n"))
        {
            var historicalScope = false;
            foreach (var sentence in Regex.Split(paragraph, @"[。！？!?；;\r\n]+"))
            {
                var sentenceStart = result.Count;
                var nonCurrentScope = historicalScope;
                var conditionalScope = false;
                foreach (var part in Regex.Split(sentence, @"[，,（）()]+"))
                {
                    var clause = part.Trim(' ', '\t', '“', '”', '「', '」', '『', '』', '"');
                    if (clause.Length == 0) continue;
                    var resumesCurrent = Regex.IsMatch(clause, @"现在|此刻|眼下");
                    if (resumesCurrent) historicalScope = false;
                    else historicalScope |= Historical.IsMatch(clause);
                    var reset = CurrentBoundary.Match(clause);
                    var followsCurrentAction = !conditionalScope && Regex.IsMatch(clause, @"^(?:随后|然后)");
                    if (!historicalScope && (reset.Success || followsCurrentAction))
                    {
                        nonCurrentScope = false;
                        conditionalScope = false;
                    }

                    var observed = reset.Success &&
                        (resumesCurrent || !Historical.IsMatch(clause[..reset.Index])) &&
                        (NonCurrent.IsMatch(clause[..reset.Index]) || Negation.IsMatch(clause[..reset.Index]))
                        ? clause[reset.Index..] : clause;
                    var waitingCondition = WaitingCondition.Match(observed);
                    var scopedNonCurrent = NonCurrent.IsMatch(observed) || waitingCondition.Success;
                    historicalScope |= Historical.IsMatch(observed);
                    nonCurrentScope |= historicalScope;
                    if (scopedNonCurrent || Negation.IsMatch(observed))
                    {
                        // "A entered and waits for B to arrive" establishes A,
                        // while B's arrival and its following dependent actions
                        // remain future. Keep only the completed leading clause.
                        if (waitingCondition.Success && !nonCurrentScope)
                        {
                            var currentPrefix = observed[..waitingCondition.Index].Trim();
                            if (currentPrefix.Length > 0 && !NonCurrent.IsMatch(currentPrefix) &&
                                !Negation.IsMatch(currentPrefix)) result.Add(currentPrefix);
                        }
                        if (result.Count > sentenceStart && Regex.IsMatch(result[^1],
                                @"^(?:半|[\d零〇一二两三四五六七八九十百千]+)\s*(?:小时|分钟|天)(?:后|以后)$"))
                            result.RemoveAt(result.Count - 1);
                        // A negation scopes its own clause. Plans and recollections can
                        // govern following clauses until a current-action boundary.
                        nonCurrentScope |= scopedNonCurrent;
                        conditionalScope |= Conditional.IsMatch(observed) || waitingCondition.Success;
                        continue;
                    }
                    if (!nonCurrentScope) result.Add(observed);
                }
            }
        }
        return result;
    }
}
