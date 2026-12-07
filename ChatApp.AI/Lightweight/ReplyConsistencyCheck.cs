using System.Text.RegularExpressions;

namespace ChatApp.AI.Lightweight;

internal static partial class ReplyConsistencyCheck
{
    public sealed record Confidentiality(string Character, string Secret);

    public static IReadOnlyList<Confidentiality> ReadConfidentiality(IEnumerable<string> userInputs)
    {
        var active = new HashSet<Confidentiality>();
        foreach (var input in userInputs)
        {
            foreach (Match match in ConfidentialityInstruction().Matches(input))
            {
                var agreement = new Confidentiality(match.Groups["character"].Value.Trim(), match.Groups["secret"].Value);
                if (match.Groups["action"].Value is "可以" or "允许")
                    active.Remove(agreement);
                else
                    active.Add(agreement);
            }
        }
        return active.ToArray();
    }

    public static bool HasExplicitConstraint(string direction) =>
        HoldLetter().IsMatch(direction) || KeepLetterSealed().IsMatch(direction);

    public static string? FindConflict(string direction, string reply, IReadOnlyList<Confidentiality>? confidentiality = null)
    {
        var protectTransfer = HoldLetter().IsMatch(direction);
        var protectOpening = KeepLetterSealed().IsMatch(direction);
        foreach (Match narration in Narration().Matches(reply))
        {
            foreach (var sentence in narration.Value.Split('。', '！', '？', '；', '，', '、'))
            {
                if (Hypothetical().IsMatch(sentence))
                    continue;
                if (confidentiality is not null && confidentiality.Any(rule =>
                    sentence.Contains(rule.Secret, StringComparison.Ordinal) &&
                    (sentence.Contains("对" + rule.Character + "说", StringComparison.Ordinal) ||
                     sentence.Contains("告诉" + rule.Character, StringComparison.Ordinal) ||
                     sentence.Contains(rule.Character + "听见", StringComparison.Ordinal) ||
                     sentence.Contains(rule.Character + "听到", StringComparison.Ordinal))))
                    return "预览让角色获知了用户明确要求向其保密的内容。";
                if (protectTransfer && UserTransfersLetter().IsMatch(sentence))
                    return "本轮要求由用户决定何时交信，但预览已代用户交信。";
                if (protectOpening && LetterOpens().IsMatch(sentence))
                    return "本轮要求保留封信，但预览已打开信件。";
            }
        }
        return null;
    }

    [GeneratedRegex("""(?<action>不要|不得|不能|不许|禁止|不可以|可以|允许)\s*告诉\s*(?<character>[^「，。！？；\r\n]{1,20})[「『](?<secret>[^」』\r\n]{1,100})[」』]""")]
    private static partial Regex ConfidentialityInstruction();

    [GeneratedRegex(@"(?:不要|不得|不能|不许|尚未决定|没决定|决定是否|决定要不要)[^，。！？；\r\n]{0,20}(?:交信|(?:交出|交给|递出|递交|递给)[^，。！？；\r\n]{0,8}(?:信封|信件|信)|(?:信封|信件|信)[^，。！？；\r\n]{0,8}(?:交出|交给|递出|递交|递给))")]
    private static partial Regex HoldLetter();

    [GeneratedRegex(@"(?:不要|不得|不能|不许|之前)[^，。！？；\r\n]{0,16}(?:拆信|启封|(?:拆开|打开)[^，。！？；\r\n]{0,6}(?:信件|信封|信)|(?:信件|信封|信)[^，。！？；\r\n]{0,6}(?:拆开|打开))|(?:信封|封信)[^。！？\r\n]{0,8}(?:保持完整|保持原封|必须原封)")]
    private static partial Regex KeepLetterSealed();

    [GeneratedRegex(@"（[^）]*）")]
    private static partial Regex Narration();

    [GeneratedRegex(@"如果|倘若|假如|并未|没有|尚未|差点|想要|打算|试图|准备|等你")]
    private static partial Regex Hypothetical();

    [GeneratedRegex(@"你(?:随即|随后|终于|便|已|已经|把|将){0,3}(?:(?:信封|信件|信)[^，。！？]{0,12}(?:交给|递给|交出|递出|递到)|(?:交出|交给|递出|递交)了?(?:那封|这封|手中的)?(?:信封|信件|信))")]
    private static partial Regex UserTransfersLetter();

    [GeneratedRegex(@"(?:拆开|拆掉|撕开|打开)了?(?:那封|这封|手中的)?(?:信封|信件|封好的信)|(?:信封|信件)被(?:拆开|撕开|打开)")]
    private static partial Regex LetterOpens();
}
