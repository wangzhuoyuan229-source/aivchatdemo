using System.Text;
using System.Text.RegularExpressions;
using ChatApp.Core.Models;
using TinyPinyin;

namespace ChatApp.AI.SemanticKernel;

internal sealed record KnowledgeNameCandidate(string Name, IReadOnlyList<string> Aliases);

internal static class KnowledgeNameMatcher
{
    public static KnowledgeNameResolution Resolve(string text, IEnumerable<KnowledgeNameCandidate> candidates)
    {
        if (string.IsNullOrWhiteSpace(text))
            return new KnowledgeNameResolution { Text = text };

        var proposed = new List<MentionMatch>();
        var textPinyin = text.Select(c => IsHan(c) ? PinyinHelper.GetPinyin(c) : null).ToArray();
        var excludedNames = Regex.Matches(text, "(?:不是|并非|不叫|而非)\\s*[“\"‘']?\\s*([\\p{L}\\p{Nd}_]+)")
            .Select(match => match.Groups[1].Value)
            .ToArray();
        foreach (var candidate in candidates)
        {
            var canonical = candidate.Name.Trim();
            if (canonical.Length == 0)
                continue;
            var explicitlyExcluded = excludedNames.Any(name => name.StartsWith(canonical, StringComparison.OrdinalIgnoreCase));

            foreach (var name in candidate.Aliases.Prepend(canonical)
                         .Where(name => !string.IsNullOrWhiteSpace(name))
                         .Select(name => name.Trim())
                         .Distinct(StringComparer.OrdinalIgnoreCase))
            {
                var exactRank = string.Equals(name, canonical, StringComparison.OrdinalIgnoreCase) ? 0 : 1;
                if (explicitlyExcluded && exactRank != 0)
                    continue;
                for (var start = text.IndexOf(name, StringComparison.OrdinalIgnoreCase);
                     start >= 0;
                     start = text.IndexOf(name, start + 1, StringComparison.OrdinalIgnoreCase))
                {
                    if (HasWordBoundaries(text, start, name))
                        proposed.Add(new MentionMatch(start, name.Length, exactRank, canonical));
                }

                // Short names and Latin words need explicit evidence, not approximate identity guesses.
                if (explicitlyExcluded || name.Length < 3 || name.Length > text.Length || !name.All(IsHan))
                    continue;

                var namePinyin = name.Select(PinyinHelper.GetPinyin).ToArray();
                for (var start = 0; start <= text.Length - name.Length; start++)
                {
                    var samePinyin = true;
                    for (var offset = 0; offset < name.Length; offset++)
                    {
                        if (textPinyin[start + offset] != namePinyin[offset])
                        {
                            samePinyin = false;
                            break;
                        }
                    }
                    if (samePinyin && !text.AsSpan(start, name.Length).SequenceEqual(name.AsSpan()))
                        proposed.Add(new MentionMatch(start, name.Length, 2, canonical));
                }
            }
        }

        var occupied = new bool[text.Length];
        var accepted = new List<(int Start, int Length, string Name)>();
        var ambiguities = new List<(int Start, KnowledgeNameAmbiguity Ambiguity)>();
        foreach (var span in proposed.GroupBy(match => (match.Start, match.Length))
                     .OrderBy(group => group.Min(match => match.Rank))
                     .ThenByDescending(group => group.Key.Length)
                     .ThenBy(group => group.Key.Start))
        {
            var (start, length) = span.Key;
            if (occupied.AsSpan(start, length).Contains(true))
                continue;

            var bestRank = span.Min(match => match.Rank);
            var names = span.Where(match => match.Rank == bestRank)
                .Select(match => match.Name)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .OrderBy(name => name, StringComparer.Ordinal)
                .ToArray();
            occupied.AsSpan(start, length).Fill(true);
            if (names.Length > 1)
                ambiguities.Add((start, new KnowledgeNameAmbiguity(text.Substring(start, length), names)));
            else
                accepted.Add((start, length, names[0]));
        }

        var result = new StringBuilder(text.Length);
        var matches = new List<KnowledgeNameMatch>();
        var position = 0;
        foreach (var (start, length, name) in accepted.OrderBy(match => match.Start))
        {
            result.Append(text, position, start - position);
            result.Append(name);
            var mention = text.Substring(start, length);
            if (!string.Equals(mention, name, StringComparison.Ordinal))
                matches.Add(new KnowledgeNameMatch(mention, name));
            position = start + length;
        }
        result.Append(text, position, text.Length - position);
        return new KnowledgeNameResolution
        {
            Text = result.ToString(),
            Matches = matches,
            Ambiguities = ambiguities.OrderBy(item => item.Start).Select(item => item.Ambiguity).ToArray()
        };
    }

    private static bool HasWordBoundaries(string text, int start, string name) =>
        (!IsAsciiWord(name[0]) || start == 0 || !IsAsciiWord(text[start - 1])) &&
        (!IsAsciiWord(name[^1]) || start + name.Length == text.Length || !IsAsciiWord(text[start + name.Length]));

    private static bool IsAsciiWord(char value) => char.IsAsciiLetterOrDigit(value) || value == '_';

    private static bool IsHan(char value) => value is >= '\u3400' and <= '\u9fff';

    private sealed record MentionMatch(int Start, int Length, int Rank, string Name);
}
