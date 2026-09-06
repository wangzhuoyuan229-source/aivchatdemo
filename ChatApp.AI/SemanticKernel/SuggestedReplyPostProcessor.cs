using System.Text.Json;
using System.Text.RegularExpressions;
using ChatApp.Core.Settings;
using Microsoft.Extensions.Logging;
using Microsoft.SemanticKernel;
using Microsoft.SemanticKernel.ChatCompletion;

namespace ChatApp.AI.SemanticKernel;

internal sealed record SuggestedReplyContext(string PlayerIdentity = "", string LastUserMessage = "");

/// <summary>
/// Deterministic post-processor that makes suggested replies available even when the
/// role-play model omitted its hidden markers. It never modifies visible prose.
/// </summary>
internal static partial class SuggestedReplyPostProcessor
{
    private const int MaxOptionLength = 12;
    private const int MaxFallbackTokens = 120;

    public static async Task<IReadOnlyList<string>> EnsureAsync(
        string visibleReply,
        IReadOnlyList<string> markerOptions,
        AiSettings settings,
        CancellationToken ct,
        ILogger? logger = null,
        bool allowModelFallback = true,
        SuggestedReplyContext? context = null)
    {
        async Task<(IReadOnlyList<string>? Options, bool Repaired)> GenerateAsync(
            string responseScope, IReadOnlyList<string>? candidates = null)
        {
            var first = await TryGenerateWithModelAsync(visibleReply, responseScope, settings, ct, context,
                markerCandidates: candidates);
            var repairProtocol = first.ProtocolInvalid;
            if (!repairProtocol && !(first.Options is { Count: 0 } && HasDecisionAlternatives(responseScope, visibleReply, context)))
                return (first.Options, false);
            // Both protocol and semantic correction share this single second call.
            // Never recursively repair its result.
            var corrected = await TryGenerateWithModelAsync(visibleReply, responseScope, settings, ct, context,
                confirmedDecision: !repairProtocol, repairProtocol: repairProtocol);
            return (corrected.Options, true);
        }

        var scope = FindResponseScope(visibleReply, context);
        if (scope.Length == 0)
        {
            var candidate = allowModelFallback
                ? FindPossibleResponseScope(visibleReply, context)
                : string.Empty;
            if (candidate.Length > 0)
            {
                var (classified, repaired) = await GenerateAsync(candidate);
                if (classified is { Count: >= 2 })
                    return ReturnOptions(classified, candidate, repaired ? "semantic-model-repaired" : "semantic-model", logger, visibleReply);
                logger?.LogInformation("Suggested replies source={Source}, count=0.",
                    classified is null ? "semantic-unavailable" : "semantic-model-empty");
                return Array.Empty<string>();
            }
            logger?.LogInformation("Suggested replies source=not-required, count=0.");
            return Array.Empty<string>();
        }

        var deterministic = ExtractDeterministicOptions(scope);
        if (Regex.IsMatch(scope, @"等(?:着|待)?(?:你|您)(?:或|与|和)[\p{L}·]{2,8}(?:的)?(?:(?:最后|最终)(?:的)?)?确认"))
            deterministic = new[] { "核实当前安排", "补充调整意见" };
        if (deterministic.Count < 2)
            deterministic = ExtractGroundedRequestOptions(scope, context);
        var normalized = NormalizeOptions(markerOptions, stripLeadingVerb: false);
        var reviewMarkers = false;
        if (normalized.Count >= 2 &&
            !(normalized.Any(IsMajorDecisionOption) && HasOnlyReviewAlternatives(scope)) &&
            !MarkersRepeatAnsweredQuestion(visibleReply, scope, normalized, context) &&
            (deterministic.Count < 2 || normalized.All(option => deterministic.Any(candidate =>
                CleanOption(option).Equals(candidate, StringComparison.Ordinal)))))
        {
            if (deterministic.Count >= 2 || !allowModelFallback)
                return ReturnOptions(normalized, scope, "marker", logger, visibleReply);
            // Open questions lack a deterministic option contract. A hidden marker
            // can still refer to an earlier topic, so validate it using the same
            // extraction call used when markers are absent.
            reviewMarkers = true;
        }

        if (deterministic.Count >= 2)
            return ReturnOptions(deterministic, scope, "deterministic", logger, visibleReply);

        var (generated, wasRepaired) = allowModelFallback
            ? await GenerateAsync(scope, reviewMarkers ? normalized : null)
            : (null, false);
        if (wasRepaired)
        {
            if (generated is { Count: >= 2 })
                return ReturnOptions(generated, scope, "model-repaired", logger, visibleReply);
            logger?.LogInformation("Suggested replies source={Source}, count=0.",
                generated is null ? "model-repair-unavailable" : "model-repair-empty");
            return Array.Empty<string>();
        }
        // An explicit empty array is a successful decision that no response is needed.
        if (generated is { Count: 0 })
        {
            logger?.LogInformation("Suggested replies source={Source}, count=0.",
                reviewMarkers ? "marker-model-empty" : "model-empty");
            return Array.Empty<string>();
        }
        return generated is { Count: >= 2 }
            ? ReturnOptions(generated, scope, reviewMarkers ? "marker-model" : "model", logger, visibleReply)
            : ReturnOptions(BuildSafeFallback(scope), scope, reviewMarkers ? "marker-fallback" : "fallback", logger, visibleReply);
    }

    private static IReadOnlyList<string> ReturnOptions(
        IReadOnlyList<string> options,
        string visibleReply,
        string source,
        ILogger? logger,
        string replyContext)
    {
        var majorDecision = HasMajorDecisionSignal(visibleReply) || options.Any(IsMajorDecisionOption) ||
            HasFinancialApprovalContext(replyContext, options);
        var safe = majorDecision
            ? NeutralDecisionFallback()
            : options
                .Distinct(StringComparer.Ordinal)
                .Take(3)
                .ToList();
        logger?.LogInformation(
            "Suggested replies source={Source}, count={Count}, majorDecisionFiltered={MajorDecisionFiltered}.",
            source,
            safe.Count,
            majorDecision);
        return safe;
    }

    private static IReadOnlyList<string> NeutralDecisionFallback() => new[] { "再想想", "先确认情况" };

    private static bool HasFinancialApprovalContext(string reply, IReadOnlyList<string> options)
    {
        if (!options.Any(option =>
                Regex.Matches(option, @"签字|签名|签署|签批|签核|签(?!收|到)|批准|核准|授权|(?:处理|办理|完成)[^，。；;]{0,6}(?:采购单|报销单|预算申请)")
                    .Cast<Match>().Any(action => !Regex.IsMatch(option[..action.Index],
                        @"(?:核对|核实|检查|查|了解|比对|对比|复核|已经|曾经|已)[^，。；;后]{0,12}$"))))
            return false;
        // The last response scope can omit what is being signed. Consult the visible
        // context only for an active financial approval, not a past payment mention.
        return Regex.IsMatch(GetSpokenReply(reply),
            @"(?:金额|报销|预拨|财务|款项|支出|预算|采购)[^。！？?!\n]{0,70}(?:需要|等|待|请|由|缺)[^。！？?!\n]{0,12}(?:签字|签名|签署|签批|签核|签(?!收|到)|批准|核准)|(?:需要|请)(?:你|您)[^。！？?!\n]{0,12}(?:签字|签名|签署|签批|签核)[^。！？?!\n]{0,30}(?:财务|报销|预拨|款项|支出)");
    }

    internal static bool HasMajorDecisionSignal(string reply)
    {
        if (string.IsNullOrWhiteSpace(reply)) return false;
        var actions = Regex.Replace(reply,
            @"(?:付款|支付|转账|汇款|划款|拨款|打款|贷款|投资|抵押)(?:凭证|记录|流水|回执|单据|明细)",
            reference => Regex.IsMatch(reply[..reference.Index],
                @"(?:签字|签署|签批|签核|批准|核准|执行)[^，,。；;！？?!\n]{0,8}$")
                ? reference.Value
                : string.Empty);
        // Physical grouping and "现在一起" are not relationship commitments.
        actions = Regex.Replace(actions, @"(?:放|摆|叠|排|合并|整理)在一起|现在一起", string.Empty);
        return MajorDecisionRegex().IsMatch(actions);
    }

    internal static bool IsMajorDecisionOption(string option)
    {
        if (string.IsNullOrWhiteSpace(option)) return false;
        return HasMajorDecisionSignal(option);
    }

    private static bool HasOnlyReviewAlternatives(string scope)
    {
        var alternatives = Regex.Split(scope, @"还是|或者");
        return alternatives.Length == 2 && alternatives.All(alternative =>
            !HasMajorDecisionSignal(alternative) &&
            Regex.IsMatch(alternative, @"查|核对|核实|比对|检查|复核|留档|整理|讨论|提出"));
    }

    internal static bool HasUserQuestion(string reply)
        => HasUserResponseObligation(reply);

    internal static bool HasUserResponseObligation(string reply)
        => FindResponseScope(reply, null).Length > 0;

    private static string FindResponseScope(string reply, SuggestedReplyContext? context)
    {
        if (string.IsNullOrWhiteSpace(reply)) return string.Empty;
        // Some models put direct dialogue inside narration parentheses. Keep that
        // dialogue, while excluding quoted records and remembered requests first.
        var spoken = GetSpokenReply(reply, context);
        var listed = ExtractNumberedOptions(spoken);
        var clauses = Regex.Matches(spoken, @"[^。！？?!\n]+[。！？?!]?")
            .Cast<Match>().ToList();
        Match? latest = null;
        var lastWithdrawal = -1;
        foreach (var clause in clauses)
        {
            var text = clause.Value.Trim(' ', '“', '”', '"', '「', '」');
            if (WithdrawnRequestRegex().IsMatch(text))
            {
                latest = null;
                lastWithdrawal = clause.Index;
                continue;
            }
            if (RhetoricalQuestionRegex().IsMatch(text) || IsAddressedToAnotherRole(text, context) ||
                IsDeferredRequest(text) || IsInactiveRequest(text))
                continue;
            if (text.Contains('？') || text.Contains('?') ||
                (QuestionMarkerRegex().IsMatch(text) && !IndirectQuestionRegex().IsMatch(text)) ||
                ResponseRequestRegex().IsMatch(text) || NarratedResponseRegex().IsMatch(text) ||
                IsInformationRequest(text) || IsDirectPlayerRequest(text) || IsCurrentTimingChoice(text) || InvitationRegex().IsMatch(text) ||
                ExtractGroundedRequestOptions(text, context).Count >= 2 ||
                Regex.IsMatch(text, @"你(?:可以)?(?:选择|来选)") || IsPlayerChoiceRequest(text, context))
                latest = clause;
        }
        if (listed.Count >= 2 && UserRequestedDirections(context) &&
            NumberedOptionRegex().Matches(spoken).Cast<Match>().Last().Index > lastWithdrawal)
            return string.Join('\n', listed.Select((option, index) => $"{index + 1}. {option}"));
        IReadOnlyList<string> explained = lastWithdrawal < 0 ? ExtractExplainedRequestOptions(spoken, context) : [];
        if (explained.Count >= 2)
            return string.Join('\n', explained.Select((option, index) => $"{index + 1}. {option}"));
        if (latest is null) return string.Empty;
        var latestIndex = clauses.IndexOf(latest);
        if (latestIndex > 0 && Regex.IsMatch(latest.Value.Trim(' ', '“', '”', '"'), @"^(?:还是|或者|或是)"))
        {
            var previous = clauses[latestIndex - 1].Value;
            if ((previous.Contains('？') || previous.Contains('?')) &&
                !IsAddressedToAnotherRole(previous, context))
                return previous + latest.Value;
        }
        if (ExtractDeterministicOptions(latest.Value).Count >= 2) return latest.Value;
        if (HasDecisionAlternatives(latest.Value, reply, context))
        {
            var conditional = Regex.Matches(spoken[..latest.Index], @"[^。！？?!\n]+[。！？?!]?")
                .Cast<Match>().Select(clause => clause.Value.Trim().Trim('“', '”', '"', '「', '」'))
                .Where(clause => !IsInactiveRequest(clause) &&
                                 !IsAddressedToAnotherRole(clause, context))
                .Select(clause => Regex.Match(clause,
                    @"(?:^|——)(?:你|您)(?:如果|若)(?:准备|打算|想要|想)?(?<a>[^，,；;。！？?!]{1,12})[，,][^；;。！？?!]{1,80}[；;](?:你|您)?(?:还想|想要|想|准备|打算)(?<b>[^，,；;。！？?!]{1,12})[，,]"))
                .LastOrDefault(match => match.Success);
            if (conditional is not null)
            {
                var options = NormalizeOptions(new[] { conditional.Groups["a"].Value, conditional.Groups["b"].Value }
                    .Select(option => ToPlayerPerspective(Regex.Replace(option, @"什么$", string.Empty))));
                if (options.Count == 2) return $"1. {options[0]}\n2. {options[1]}";
            }
        }
        if (NarratedResponseRegex().IsMatch(latest.Value))
        {
            var comparison = Regex.Matches(spoken[..latest.Index],
                @"(?:^|[。！？?!\n])\s*[“""「]?(?:调|查|核对)(?<a>[\p{L}]{2,8}(?:记录|台账|凭证|明细))[，,][^；;\n]{1,80}[；;](?<b>[\p{L}]{2,8}(?:记录|台账|凭证|明细))(?:则|能|可以|适合)").LastOrDefault();
            if (comparison is not null)
                return $"1. 查{comparison.Groups["a"].Value}\n2. 查{comparison.Groups["b"].Value}";
        }

        // A list belongs to the nearest request only. Extract its headings, never the
        // alternatives inside an explanation of a heading.
        var before = spoken[..latest.Index];
        var after = spoken[(latest.Index + latest.Length)..];
        var numberedBefore = ExtractNumberedOptions(before);
        if (numberedBefore.Count >= 2 && Regex.IsMatch(latest.Value, @"哪|选|并行|决定|方案"))
            return string.Join('\n', numberedBefore.Select((option, index) => $"{index + 1}. {option}")) +
                   "\n" + latest.Value;
        if (Regex.IsMatch(latest.Value, @"你(?:可以)?(?:选择|来选)") && ExtractNumberedOptions(after).Count >= 2)
            return latest.Value + "\n" + after;
        return latest.Value;
    }

    private static string GetSpokenReply(string reply, SuggestedReplyContext? context = null)
    {
        var spoken = ReportedQuotationRegex().Replace(reply, string.Empty);
        spoken = Regex.Replace(spoken, @"[（(][^（）()]*(?:[）)]|$)", narration =>
            string.Join('\n', Regex.Matches(narration.Value, "[“「\"][^”」\"]*[”」\"]")
                .Cast<Match>().Select(dialogue => dialogue.Value)
                .Concat(NarratedResponseRegex().Matches(narration.Value).Cast<Match>()
                    .Where(request => !Regex.IsMatch(narration.Value[..request.Index],
                        @"(?:没有|并未|不再|未|不用|无需|曾经|上次|当时|回忆|想起|昨晚|昨天|之前)[^，,。！？?!]{0,12}$"))
                    .Select(request => request.Value))));
        if (string.IsNullOrWhiteSpace(context?.PlayerIdentity)) return spoken;
        var paragraph = -2;
        var addressedElsewhere = false;
        return Regex.Replace(spoken, @"[^。！？?!\n]+[。！？?!]?", clause =>
        {
            var currentParagraph = spoken.LastIndexOf("\n\n", clause.Index, StringComparison.Ordinal);
            if (currentParagraph != paragraph) addressedElsewhere = false;
            paragraph = currentParagraph;
            var text = clause.Value.Trim(' ', '“', '”', '"', '「', '」');
            if (HasOtherAddressee(text, context)) addressedElsewhere = true;
            var address = Regex.Match(text, @"(?:^|[，,：:])(?<name>[\p{L}·]{2,8})[，,：:]");
            if (address.Success && context.PlayerIdentity.Contains(address.Groups["name"].Value, StringComparison.Ordinal))
                addressedElsewhere = false;
            if (addressedElsewhere) return new string(' ', clause.Length);
            var current = Regex.Match(clause.Value,
                @"[，,；;](?:但|不过|而)?(?:现在|此刻)(?<request>(?:请)?(?:你|您|说说|谈谈|把|将|告诉我|回答)[^。！？?!\n]*[。！？?!]?)");
            return current.Success ? current.Groups["request"].Value : clause.Value;
        });
    }

    private static bool IsInformationRequest(string text) =>
        Regex.IsMatch(text, @"给我(?!们|了|过)") &&
        Regex.IsMatch(text, @"^(?:(?:你|您)(?!的)|(?:请|麻烦|劳驾)?(?:先|现在)?(?:把|将))") &&
        !Regex.IsMatch(text, @"(?:已经|刚才|先前|曾经|之前|上次|当时)[^。！？?!\n]{0,40}给我");

    private static bool IsDirectPlayerRequest(string text) => Regex.IsMatch(text,
        @"^(?:我)?(?:需要|请|想请)(?:你|您)(?:先|现在)?(?:确认|核实|判断|说明|回答)(?!的|过|了)");

    private static bool IsCurrentTimingChoice(string text) => Regex.IsMatch(text,
        @"(?:^|[，,:：])(?:要|是|先)?(?:现在|此刻)[^。！？?!\n]{1,30}(?:还是|或者)");

    private static bool HasDecisionAlternatives(string scope, string reply, SuggestedReplyContext? context)
    {
        if (!Regex.IsMatch(scope, @"(?:你|您)(?:来)?(?:定|决定|定夺)[。！？?!]|等(?:着|待)?(?:你|您)(?:拿出|给出|做出|作出)?(?:决定|选择)"))
            return false;
        var spoken = GetSpokenReply(reply, context);
        return ExtractDeterministicOptions(spoken).Count >= 2 ||
            Regex.IsMatch(spoken, @"(?:你|您)(?:如果|若)[^。！？?!\n]+[；;][^。！？?!\n]+") ||
            Regex.IsMatch(spoken, @"(?:如果|若)(?:你|您)还(?:有|想)[^。！？?!\n]{0,12}(?:别|其他)") &&
            Regex.IsMatch(spoken, @"(?:现在|先)[^。！？?!\n]{0,40}(?:回去|返回|核对|检查|整理)");
    }

    private static IReadOnlyList<string> ExtractExplainedRequestOptions(string spoken, SuggestedReplyContext? context)
    {
        if (!UserRequestedDirections(context)) return [];
        var requested = Regex.Match(context!.LastUserMessage,
            @"请给我(?<a>[^。！？?!\n]{1,20}?)(?:或者|还是|或)(?<b>[^。！？?!\n]{1,20}?)[两三23](?:种|个|条)方向");
        if (!requested.Success) return [];
        var options = new[] { CleanOption(requested.Groups["a"].Value), CleanOption(requested.Groups["b"].Value) };
        if (options.Any(option => option.Length > MaxOptionLength || Regex.IsMatch(option, @"你|您|我|他|她")))
            return [];
        // Both requested routes must be independently explained as paragraph subjects.
        // This handles an explicit two-route request without overriding a model's [].
        var labels = Regex.Matches(spoken,
                @"(?m)^\s*[“""「]?(?<label>[\p{L}]{2,12}?)(?:是|胜在|侧重|适合|更|能|可以)(?<description>[^，,。！？?!\n]*)")
            .Cast<Match>()
            .Where(match => !Regex.IsMatch(match.Groups["description"].Value, @"不能|无法|不可|不应|不再|作废|撤回"))
            .Select(match => match.Groups["label"].Value).Distinct(StringComparer.Ordinal).ToList();
        return options.All(option => labels.Any(label => option.Contains(label, StringComparison.Ordinal))) &&
               labels.Count(label => options.Any(option => option.Contains(label, StringComparison.Ordinal))) >= 2
            ? options
            : [];
    }

    private static string FindPossibleResponseScope(string reply, SuggestedReplyContext? context)
    {
        if (string.IsNullOrWhiteSpace(reply)) return string.Empty;
        var spoken = GetSpokenReply(reply, context);
        if (string.IsNullOrWhiteSpace(spoken)) return string.Empty;
        var clauses = Regex.Matches(spoken, @"[^。！？?!\n]+[。！？?!]?");
        foreach (var clause in clauses.Cast<Match>().Reverse())
        {
            var text = clause.Value.Trim(' ', '“', '”', '"', '「', '」');
            if (WithdrawnRequestRegex().IsMatch(text)) return string.Empty;
            if (IsAddressedToAnotherRole(text, context) || IsDeferredRequest(text) || IsInactiveRequest(text) ||
                Regex.IsMatch(text, @"^(?:你的|您的)(?:判断|意见|看法|结论)(?:很|非常|已经|是|正确|准确)|^(?:你|您)(?:已经|刚才|先前|曾经)|(?:需要|请)(?:你|您)(?:确认|核实|判断|说明)的[^。！？?!\n]{0,20}(?:已经|已|归档|完成)"))
                continue;

            var namedRequest = Regex.Match(text,
                @"(?:请|需要|想听(?:听|一下)?|听听|希望)(?<name>[\p{L}·]{2,8}?)(?:的)?(?:判断|意见|看法|决定|确认|选择)");
            var mentionsPlayer = text.Contains('你') || text.Contains('您') ||
                (!string.IsNullOrWhiteSpace(context?.PlayerIdentity) &&
                 (text.Contains(context.PlayerIdentity, StringComparison.Ordinal) ||
                  namedRequest.Success && context.PlayerIdentity.Contains(namedRequest.Groups["name"].Value, StringComparison.Ordinal)));
            var requestCue = Regex.IsMatch(text, @"请|需要|希望|想听|听听|说说|谈谈|判断|意见|方向|确认|决定|定夺|定(?:顺序|方向|主次|先后)|选择|倾向|偏向");
            var imperative = Regex.IsMatch(text, @"^(?:请|先|现在|接下来)?(?:说说|谈谈|判断|确认(?!过|完|了)|选(?:择|一|个|哪)|定(?:顺序|方向|主次|先后)|拿(?:个|一个)(?:方向|主意))");
            if (requestCue && mentionsPlayer || imperative)
                return clause.Value;
        }
        // An explicit request for directions also permits semantic classification of
        // unnumbered or conditional alternatives; it does not force nonempty options.
        if (UserRequestedDirections(context)) return spoken;
        return string.Empty;
    }

    private static IReadOnlyList<string> ExtractGroundedRequestOptions(string scope, SuggestedReplyContext? context)
    {
        var text = scope.Trim().Trim('“', '”', '"', '「', '」');
        var address = Regex.Match(text, @"^(?<name>[\p{L}·]{2,8})[，,:：]");
        if (address.Success && context?.PlayerIdentity.Contains(address.Groups["name"].Value, StringComparison.Ordinal) == true)
            text = text[address.Length..].Trim();
        if (IsInformationRequest(text))
        {
            var information = Regex.Match(text,
                @"(?:把|将)(?<topic>[^，,。！？?!\n]{0,30}(?:日期和金额|日期|金额|单号|编号|信息|内容|记录|材料|附件|页码|结果))[\p{L}]{1,6}给我");
            var topic = information.Success ? ShortResponseTopic(information.Groups["topic"].Value) : string.Empty;
            if (topic.Length > 0)
                return new[] { "说明" + topic, "先核实" + topic };
        }
        var document = Regex.Match(text,
            @"^(?:我)?(?:需要|请|想请)(?:你|您)(?:现在|先)?(?:调出|调取|提供|出示|找出)(?!的|过|了)(?<topic>[^，,。！？?!\n]{1,40}?)(?=对比|比对|核对|给我|供我|让我|[，,。！？?!]|$)");
        if (document.Success)
        {
            var topic = ShortResponseTopic(document.Groups["topic"].Value);
            if (Regex.IsMatch(topic, @"(?:记录|资料|文件|凭证|清单|报告|台账|明细|附件)$"))
                return new[] { "核实" + topic, "说明资料获取情况" };
        }

        // An open opinion has no supplied plan to choose. Reuse only its explicit
        // short subject, so generation cannot turn it into a new resource or tactic.
        var opinion = Regex.Match(text,
            @"^(?<topic>[\p{L}]{2,20})[，,:：](?:你|您)(?:(?:和|与)[\p{L}·]{2,12})?(?:有(?:什么|何)(?:想法|看法|意见)|怎么看)[？?。]?$|^(?:你|您)(?:对于|对)(?<topic>[\p{L}]{2,20})(?:有(?:什么|何)(?:想法|看法|意见)|怎么看)[？?。]?$|^(?:你|您)(?:怎么看|如何看待)(?<topic>[\p{L}]{2,20})[？?。]?$|^(?:请)?(?:说说|谈谈|想听|听听)(?:你|您)(?:对于|对)(?<topic>[\p{L}]{2,20})的(?:想法|看法|意见)[？?。]?$");
        if (!opinion.Success) return [];
        var subject = ShortResponseTopic(opinion.Groups["topic"].Value);
        return subject.Length > 0
            ? new[] { "说明" + subject + "看法", "先核实" + subject + "依据" }
            : [];
    }

    private static string ShortResponseTopic(string text)
    {
        var topic = text[(text.LastIndexOf('的') + 1)..];
        topic = Regex.Replace(topic,
            @"^(?:对于|关于|对)|^(?:这|那)(?:[一两三四五六七八九十0-9]+)?(?:个|处|份|项|张|些|种)?", string.Empty);
        return Regex.IsMatch(topic, @"^[\p{L}]{2,6}$") &&
               !Regex.IsMatch(topic, @"^(?:件事|事情|什么|这个|那个|其他)$")
            ? topic
            : string.Empty;
    }

    private static bool UserRequestedDirections(SuggestedReplyContext? context) =>
        context is not null &&
        Regex.IsMatch(context.LastUserMessage, @"由我(?:来)?选|让我(?:来)?选|请给我[^。！？?!\n]{0,60}[两三23](?:种|个|条)(?:方向|方案|选择)?") &&
        !Regex.IsMatch(context.LastUserMessage, @"(?:不用|不必|无需)(?:让)?我(?:来)?选|不要(?:让我选|给我[^。！？?!\n]{0,60}[两三23](?:种|个|条))");

    private static bool IsDeferredRequest(string text)
    {
        // Deciding now about a future action still needs a response. A signature or
        // discussion explicitly deferred until missing material arrives does not.
        if (Regex.IsMatch(text, @"[？?]|(?:现在|此刻)[^。！？?!\n]{0,12}(?:决定|确认|选|回答|答复)"))
            return false;
        // A later scene/stage and an explicit "then" place the request there.
        if (Regex.IsMatch(text,
                @"(?:进去|进入|到达|抵达|回到|到|开始|结束|完成)[^，,。！？?!\n]{0,16}(?:之后|以后|后)[^。！？?!\n]{0,100}(?:到时|届时)"))
            return true;
        return Regex.IsMatch(text,
            @"(?:如果|若)[^。！？?!\n]{0,40}(?:完毕|完成后|结束后|到齐)|(?:等|待)[^。！？?!\n]{0,30}(?:之后|以后|结束|看完|核对完|回到|回来)|(?:你|您)(?:看过|看完|核对完)[^。！？?!\n]{0,8}(?:再|之后|以后)|(?:你|您)[^。！？?!\n]{1,12}完[^。！？?!\n]{0,30}(?:回来|返回|稍后|之后|随后|等会)(?:我|我们|他|她)(?:会|再|来)");
    }

    private static bool IsInactiveRequest(string text) => Regex.IsMatch(text,
        @"(?:没有|并未|不再|不用|无需|曾经|上次|当时|回忆|回想|想起|记起|昨晚|昨天|之前)[^，,。！？?!]{0,12}等(?:待|着)?(?:你|您)|^(?:昨天|昨晚|之前|上次|当时|曾经|过去)[^，,。！？?!]{0,12}(?:问过|问|让|请|说过)(?:你|您)|^(?:我|我们|他|她)(?:曾经|之前|上次|当时)?(?:问过|询问过|说过|让过|请过)(?:你|您)|^(?:我)?(?:不想|不愿|不需要)(?:再)?(?:听|知道)(?:你|您)|^(?:你|您)(?:不用|无需|不必|不要)(?:再)?(?:把|将|提供|报告|回答|说明)|(?:不需要|不用|无需|不必)(?:你|您)(?:调出|调取|提供|出示|找出)|(?:需要|请)(?:你|您)(?:调出|调取|提供|出示|找出)(?:过|了|的)");

    private static bool IsAddressedToAnotherRole(string text, SuggestedReplyContext? context)
    {
        if (Regex.IsMatch(text, @"(?:询问|问道|问起|问过)[：:]|(?:我|他|她|他们|她们)(?:想知道|在考虑)|(?:稍后|等下)我去问(?:他|她)"))
            return true;
        return HasOtherAddressee(text, context);
    }

    private static bool HasOtherAddressee(string text, SuggestedReplyContext? context)
    {
        if (string.IsNullOrWhiteSpace(context?.PlayerIdentity)) return false;
        var address = Regex.Match(text, @"^(?!你|您|我|咱们)(?<name>[\p{L}·]{2,8})[，,:：]\s*(?:请|麻烦|劳驾)?(?:我们|你|您|把|将|说说|谈谈|听听|如果|若|要不要|想不想|愿不愿意|告诉我|跟我说|回答我|走哪|选哪)");
        if (!address.Success) return false;
        var name = address.Groups["name"].Value;
        return !context.PlayerIdentity.Contains(name, StringComparison.Ordinal) &&
               !Regex.IsMatch(name, @"^(?:现在|那么|所以|总之|总的来说|当然|接下来|这件事|对了|另外|不过|别着急)$|^(?:现在|当前|此刻|接下来)(?:是|为)|(?:选择|问题|情况|完成|之前|之后)$");
    }

    private static bool IsPlayerChoiceRequest(string text, SuggestedReplyContext? context)
    {
        if (string.IsNullOrWhiteSpace(context?.PlayerIdentity) || !Regex.IsMatch(text, @"还是|或者|二选一"))
            return false;
        var subject = Regex.Match(text, @"^(?<name>[\p{L}·]{2,8}?)(?:可以|来)?(?:决定|选择)");
        return subject.Success && context.PlayerIdentity.Contains(subject.Groups["name"].Value, StringComparison.Ordinal);
    }

    private static bool MarkersRepeatAnsweredQuestion(
        string reply, string scope, IReadOnlyList<string> markers, SuggestedReplyContext? context)
    {
        if (string.IsNullOrWhiteSpace(context?.LastUserMessage) ||
            Regex.IsMatch(scope, @"哪(?:个|条|种|一个)|这(?:两|些|个)|刚才|再选|重新"))
            return false;
        var options = markers.Select(CleanOption).ToList();
        if (!options.Any(option => context.LastUserMessage.Contains(option, StringComparison.Ordinal)) ||
            options.Any(option => scope.Contains(option, StringComparison.Ordinal)))
            return false;
        var scopeStart = reply.LastIndexOf(scope, StringComparison.Ordinal);
        return Regex.Matches(reply, @"[^。！？?\n]+[？?]").Cast<Match>()
            .Where(question => question.Index < scopeStart)
            .Any(question =>
            {
                var previous = ExtractDeterministicOptions(question.Value);
                return options.All(option => previous.Contains(option, StringComparer.Ordinal));
            });
    }

    internal static IReadOnlyList<string> ExtractDeterministicOptions(string reply)
    {
        if (string.IsNullOrWhiteSpace(reply)) return Array.Empty<string>();
        var compact = Regex.Replace(reply, @"\s+", "");
        var options = new List<string>();

        AddIfUseful(options, ExtractNumberedOptions(reply));
        if (options.Count >= 2) return NormalizeOptions(options);
        var timing = Regex.Match(compact,
            @"(?:^|[，,:：“""])(?:要|是)?(?<a>(?:现在|此刻)[^，,。！？?!；;]{1,12})[，,]?(?:还是|或者)(?<b>(?:等|待)[^。！？?!；;”“""]{1,12})");
        if (timing.Success)
            return NormalizeOptions(new[] { timing.Groups["a"].Value, timing.Groups["b"].Value }, stripLeadingVerb: false);
        AddIfUseful(options, ExtractAlternativePair(compact, AlternativePairRegex()));
        AddIfUseful(options, ExtractAlternativePair(compact, EitherOrRegex()));
        AddIfUseful(options, ExtractAlternativePair(compact, TwoPathsRegex()));

        return NormalizeOptions(options);
    }

    private static IReadOnlyList<string> ExtractAlternativePair(string text, Regex regex)
    {
        var match = regex.Matches(text).LastOrDefault();
        if (match is null) return Array.Empty<string>();
        return new[]
        {
            ToPlayerPerspective(CleanOption(match.Groups["a"].Value)),
            ToPlayerPerspective(CleanOption(match.Groups["b"].Value))
        };
    }

    private static IReadOnlyList<string> ExtractNumberedOptions(string reply)
    {
        var matches = NumberedOptionRegex().Matches(reply).Cast<Match>().ToList();
        var start = matches.FindLastIndex(match => match.Groups["number"].Value is "1" or "一" or "第一");
        var options = matches.Skip(Math.Max(0, start))
            .Select(match => ToPlayerPerspective(CleanOption(Regex.Split(match.Groups["option"].Value, @"[：:，,。；;]|——|--")[0])))
            .Where(option => option.Length > 0)
            .Distinct(StringComparer.Ordinal)
            .Take(3)
            .ToList();
        return options.Count >= 2 ? options : Array.Empty<string>();
    }

    private static IReadOnlyList<string> BuildSafeFallback(string reply)
    {
        if (Regex.IsMatch(reply, @"(?:你|您)(?:来)?(?:决定|定夺|定)[。！？?]"))
            return NeutralDecisionFallback();
        if (Regex.IsMatch(reply, @"(?:(?:说说|谈谈|听听)(?:你|您)的|给我(?:一[个份些]|你的|您的)?)(?:判断|看法|意见|结论)"))
            return new[] { "说明判断", "先核实依据" };
        if (IsDirectPlayerRequest(reply.Trim(' ', '“', '”', '"')))
            return new[] { "说明判断", "先核实依据" };
        if (IsInformationRequest(reply.Trim(' ', '“', '”', '"')))
            return new[] { "补充相关信息", "先核实资料" };
        if (InvitationRegex().IsMatch(reply))
            return new[] { "接受邀请", "稍后再说" };
        if (Regex.IsMatch(reply, @"要不要|想不想|可以吗|行吗|好吗|愿不愿意"))
            return new[] { "可以", "再想想" };
        return new[] { "先了解细节", "再说明一下" };
    }

    private static async Task<(IReadOnlyList<string>? Options, bool ProtocolInvalid)> TryGenerateWithModelAsync(
        string reply,
        string scope,
        AiSettings settings,
        CancellationToken ct,
        SuggestedReplyContext? context,
        bool confirmedDecision = false,
        bool repairProtocol = false,
        IReadOnlyList<string>? markerCandidates = null)
    {
        if (string.IsNullOrWhiteSpace(settings.ApiKey) || string.IsNullOrWhiteSpace(settings.ChatModel))
            return (null, false);
        try
        {
            var (kernel, chat) = ChatKernelProvider.Shared.GetRuntime(settings);
            var history = new ChatHistory(
                (repairProtocol
                    ? "上一轮输出不符合JSON对象和options数组的协议，或违反需要回应时必须恰好输出2项的协议。请重新提取为指定JSON；只有一条已知行动时，第二项可为核实当前依据、说明缺失情况或暂缓回应，不得编造另一条具体方案。"
                    : confirmedDecision
                    ? "上一轮将此例判为空，但当前正文明确等待玩家决定，并给出了具体可选行动。请依据全文重新提取这两条方向，不再把它当普通陈述；若实际没有两条可用方向才保留空数组。"
                    : string.Empty) +
                "你是参考回复提取器。结合用户身份和最近输入，判断当前仍待回答的问题是否真的需要用户回答、选择或确认。" +
                "待判断范围可能只是涉及判断、确认或计划的陈述，不代表一定需要回应；必须确认请求确实指向当前玩家。" +
                "忽略已回答、已撤销的问题、引用旧问题和向其他角色提问；只提取当前问题的行动方向，不提取解释中的举例或疑问词。" +
                "如果给出已有隐藏候选，必须逐项核对是否回应当前问题；删除旧话题、角色自作安排和无依据的新行动，必要时重新提取。" +
                "明确等资料齐备、看完或回到某处之后才签字、讨论、决定的未来条件任务，当前不需要回应；但现在要求选择未来行动时仍需方向。" +
                "用户本轮明确要求给出两种方向，且正文已解释这两条可用路径时，角色推荐其中一条或给出条件式建议仍保留玩家选择；明确动作描写等待玩家作决定也属于回应义务。" +
                "明确需要玩家回答时，即使不知道答案，也应给出表达判断、补充情况或核实依据等方向，不能因答案未知判为无需回应。" +
                "开放问题没有给出具体答案或方案时，只给表达对当前对象的判断、核实已知信息等回应方向。不得新造设备、资源、战术或替玩家制定方案；例如询问侦察想法时可给说明侦察判断、先核实现场风险，不能自创无人机、监控设备或观察哨。" +
                "需要回应时必须恰好输出2项；有两条已知路径时必须各覆盖一条，不要把同一路径的补充或否定写成两项。仅输出JSON对象，唯一字段options为字符串数组；数组元素必须是具体回应方向，不得输出编号或占位词，每个方向不超过12个汉字。" +
                "不能替用户做重大决定；不需要回应时options为空数组。");
            history.AddUserMessage($"用户身份：{context?.PlayerIdentity}\n最近用户输入：{context?.LastUserMessage}\n角色回复：\n{reply}\n待判断的回应范围：\n{scope}");
            if (markerCandidates is not null)
                history.Last().Content += $"\n已有隐藏候选（须校验）：{JsonSerializer.Serialize(markerCandidates)}";
            using var attemptCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            attemptCts.CancelAfter(TimeSpan.FromSeconds(15));
            var executionSettings = KernelFactory.CreateUtilityExecutionSettings(settings, 0.1, maxTokens: MaxFallbackTokens);
            if (KernelFactory.UsesSiliconFlowDeepSeekV4Flash(settings))
                executionSettings.ResponseFormat = "json_object";
            var result = await chat.GetChatMessageContentAsync(
                history,
                executionSettings,
                kernel,
                attemptCts.Token);
            var parsed = ParseGeneratedOptions(result.Content);
            if (parsed is { Count: 3 }) return (null, true);
            return (parsed, parsed is null);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            return (null, false);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch
        {
            return (null, false);
        }
    }

    internal static IReadOnlyList<string>? ParseGeneratedOptions(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return null;
        var start = raw.IndexOf('{');
        var end = raw.LastIndexOf('}');
        if (start < 0 || end <= start) return null;
        try
        {
            using var json = JsonDocument.Parse(raw[start..(end + 1)]);
            if (json.RootElement.ValueKind != JsonValueKind.Object ||
                !json.RootElement.TryGetProperty("options", out var options) ||
                options.ValueKind != JsonValueKind.Array)
                return null;
            if (options.GetArrayLength() == 0) return Array.Empty<string>();
            if (options.EnumerateArray().Any(item => item.ValueKind != JsonValueKind.String)) return null;
            var normalized = NormalizeOptions(
                options.EnumerateArray()
                    .Where(item => item.ValueKind == JsonValueKind.String)
                    .Select(item => item.GetString()),
                stripLeadingVerb: false);
            return normalized.Count >= 2 ? normalized : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static IReadOnlyList<string> NormalizeOptions(
        IEnumerable<string?> options,
        bool stripLeadingVerb = true) =>
        options.Where(option => !string.IsNullOrWhiteSpace(option))
            .Select(option => stripLeadingVerb ? CleanOption(option) : CleanOptionPreserving(option))
            .Where(option => option.Length is > 0 and <= MaxOptionLength)
            .Where(option => !Regex.IsMatch(option, @"[?？]|^(?:哪(?:条|个|种|边)|什么|怎么|为何|谁)$"))
            .Distinct(StringComparer.Ordinal)
            .Take(3)
            .ToList();

    private static string CleanOption(string? value)
    {
        var option = CleanOptionPreserving(value);
        option = Regex.Replace(
            option,
            @"^(?:(?:先|要|想|选|走|是|去|可以|应该|不如|要么|直接|现在))+(?=.)",
            string.Empty);
        return option.Trim();
    }

    // Extracted prose is spoken by the role; marker/model directions already use
    // the player's perspective and do not go through this conversion.
    private static string ToPlayerPerspective(string option) =>
        Regex.Replace(option, @"^(?<verb>让|请|听|等|由)我", "${verb}你");

    private static string CleanOptionPreserving(string? value)
    {
        var option = Regex.Replace(
            value ?? string.Empty,
            @"^[\s，。、“”""'（）()·\-–—:：]+|[\s，。、“”""'（）()·\-–—]+$",
            string.Empty);
        option = option.Trim('「', '」', '『', '』', '“', '”', '"', '\'');
        return option.Trim();
    }

    private static void AddIfUseful(List<string> target, IReadOnlyList<string> candidates)
    {
        var cleaned = NormalizeOptions(candidates);
        if (cleaned.Count < 2) return;
        foreach (var option in cleaned)
            if (!target.Contains(option, StringComparer.Ordinal))
                target.Add(option);
        if (target.Count > 3) target.RemoveRange(3, target.Count - 3);
    }

    [GeneratedRegex(@"(?:是不是|要不要|想不想|可以吗|行吗|好吗|愿不愿意|你(?:是否|决定|来选)|选哪个|先做哪个|怎么办|怎么选)")]
    private static partial Regex QuestionMarkerRegex();

    [GeneratedRegex(@"(?:核对|确认|看|判断|检查|知道|决定)[^。！？?\n]{0,30}(?:是不是|是否|要不要)")]
    private static partial Regex IndirectQuestionRegex();

    [GeneratedRegex(@"(?:告诉我|跟我说|回答我|回复我|给我(?:一[个份些]|你的|您的)?(?:判断|结论|看法|意见|答复)|说说看|谈谈看|(?:说说|谈谈|听听)(?:你|您)的(?:判断|看法|意见|结论)|(?:你|您)(?:先)?(?:看看|确认)(?:一下)?是否|你怎么看|你觉得呢|由你决定|(?:你|您)(?:来)?(?:决定|定夺|定)[。！？?]|等(?:着|待)?(?:你|您)(?:拿出|给出|做出|作出)?(?:决定|选择|答复|回应|回答|结论|判断|确认)|等你回复)")]
    private static partial Regex ResponseRequestRegex();

    [GeneratedRegex(@"等(?:着|待)?(?:你|您)(?:(?:或|与|和)[\p{L}·]{2,8})?(?:的)?(?:(?:最后|最终)(?:的)?)?(?:拿出|给出|做出|作出)?(?:决定|选择|答复|回应|回答|结论|判断|确认)")]
    private static partial Regex NarratedResponseRegex();

    [GeneratedRegex(@"(?:不用|无需|不必|不要|别|不需要)(?:再|现在|马上)?(?:回答|回复|答复|告诉我|给我|做出?选择)|(?:这个|刚才的|前面的问题)(?:问题)?(?:作废|撤回|不用回答)")]
    private static partial Regex WithdrawnRequestRegex();

    [GeneratedRegex(@"(?:有什么可(?:担心|犹豫|怀疑)|难道|岂(?:不|能)|谁会不知道|还用(?:说|问))")]
    private static partial Regex RhetoricalQuestionRegex();

    [GeneratedRegex(@"(?:一起|我们|咱们)[^。！？?\n]{0,30}吧[。！!\s]*$")]
    private static partial Regex InvitationRegex();

    [GeneratedRegex("(?:(?:便签|纸条|记录|笔记|报告|日记|信上|文件)[^。！？?\\n“「\"]{0,30}(?:写着|写了|记着|记载|内容是|提到)|(?:曾经|之前|上次|刚才|回忆|想起|记得)[^。！？?\\n“「\"]{0,30}(?:问过|说过|提到|的问题|问的是))[^。！？?\\n“「\"]{0,10}[“「\"][^”」\"]*[”」\"]")]
    private static partial Regex ReportedQuotationRegex();

    [GeneratedRegex(@"(?:是|选|走|先|要|想)\s*(?<a>[^还是?？。！\n]{1,16})\s*(?:还是|或者|或)\s*(?<b>[^?？。！\n]{1,16})")]
    private static partial Regex AlternativePairRegex();

    [GeneratedRegex(@"要么\s*(?<a>[^，。？?！\n]{1,16})\s*，?\s*要么\s*(?<b>[^，。？?！\n]{1,16})")]
    private static partial Regex EitherOrRegex();

    [GeneratedRegex(@"一条\s*(?:路|方案|选择)?\s*[是就]?\s*(?<a>[^，。？?！\n]{1,16}).{0,8}另一条\s*(?:路|方案|选择)?\s*[是就]?\s*(?<b>[^，。？?！\n]{1,16})")]
    private static partial Regex TwoPathsRegex();

    [GeneratedRegex(@"(?:^|\n|[。！？!?])\s*[“""「]?(?:方向)?(?<number>[1-3]|第[一二三]|[一二三])(?:种(?:方向|方案|选择)?|条(?:方向|路线)?)?[，,、.．：:)]\s*(?<option>[^\n]+)")]
    private static partial Regex NumberedOptionRegex();

    [GeneratedRegex(@"(?:辞职|离职|退学|离婚|分手|绝交|解散|注销|永久删除|彻底抹除|删号|求婚|结婚|订婚|领证|表白|告白|在一起|承诺|保证|答应|发誓|签约|签合同|付款|支付|转账|汇款|划款|拨款|打款|借钱|贷款|投资|抵押|卖房|买房|卖车|自尽|轻生|安乐死|想死|去死|生死|杀了他|杀了她)")]
    private static partial Regex MajorDecisionRegex();
}
