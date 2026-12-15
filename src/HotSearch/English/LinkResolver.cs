using System.Collections.Concurrent;
using System.Runtime.CompilerServices;
using System.Text;
using HotSearch.Definitions;

namespace HotSearch.English;

/// <summary>A reference parameter that links two resource types, in one direction.</summary>
/// <param name="Parameter">The parameter.</param>
/// <param name="Reverse">
/// False when the parameter is on the first type and can refer to the second. True when it is on the second type and
/// can refer to the first.
/// </param>
/// <param name="LeftOut">
/// The links that were not chosen and do not read the same element as this one, so that a note can name them. A left-out
/// parameter can be on either type: when one direction has a choice and the other has only any-target links, the
/// dropped parameters of the other direction are in the <c>LeftOut</c> of the choice.
/// </param>
public sealed record LinkChoice(ParameterDefinition Parameter, bool Reverse, IReadOnlyList<ParameterDefinition> LeftOut);

/// <summary>
/// Decides which search parameter links two resource types. One item is a clear link, several are ambiguous, and none
/// is no link. Results do not change for the same definitions, and the methods are safe to call from many threads.
/// </summary>
public static class LinkResolver
{
    // One entry for each definitions instance. The table does not keep the definitions alive.
    private static readonly ConditionalWeakTable<FhirDefinitions, Cache> Caches = [];

    /// <summary>
    /// The links from <paramref name="fromType"/> to <paramref name="toType"/>, with the rules of the design applied
    /// to each direction. Forward: the parameter is on <paramref name="fromType"/> and can refer to
    /// <paramref name="toType"/>. Reverse: it is on <paramref name="toType"/> and can refer to
    /// <paramref name="fromType"/>. The forward choices come first, each direction in ordinal order of code.
    /// </summary>
    /// <remarks>
    /// Any-target parameters are dropped when either direction has another link. Then, in each direction, a parameter
    /// named after the type it refers to wins, then the only candidate, then candidates that read the same element count
    /// as one, and of those the one with the fewest targets, then the first code, is taken.
    /// </remarks>
    /// <returns>An empty list for an unknown type or when the types are not linked.</returns>
    public static IReadOnlyList<LinkChoice> Resolve(FhirDefinitions definitions, string fromType, string toType)
    {
        ArgumentNullException.ThrowIfNull(definitions);
        ArgumentNullException.ThrowIfNull(fromType);
        ArgumentNullException.ThrowIfNull(toType);
        return IsKnown(definitions, fromType, toType)
            ? Caches.GetValue(definitions, static _ => new Cache()).Resolved.GetOrAdd((fromType, toType), static (k, d) => Compute(d, k.From, k.To), definitions)
            : [];
    }

    /// <summary>
    /// Every reference parameter that links the two types, in both directions and any-target ones included, forward
    /// first and then by ordinal code. <see cref="LinkChoice.LeftOut"/> is empty. This is the list that <c>via</c> names.
    /// </summary>
    /// <returns>An empty list for an unknown type or when the types are not linked.</returns>
    public static IReadOnlyList<LinkChoice> AllLinks(FhirDefinitions definitions, string fromType, string toType)
    {
        ArgumentNullException.ThrowIfNull(definitions);
        ArgumentNullException.ThrowIfNull(fromType);
        ArgumentNullException.ThrowIfNull(toType);
        return IsKnown(definitions, fromType, toType)
            ? Caches.GetValue(definitions, static _ => new Cache()).All.GetOrAdd((fromType, toType), static (k, d) => FindAll(d, k.From, k.To), definitions)
            : [];
    }

    /// <summary>
    /// The element an expression reads: <c>.where(...)</c>, <c>.as(...)</c>, <c>.ofType(...)</c>, <c>as X</c> and outer
    /// brackets are removed, and the parts of a union are sorted.
    /// </summary>
    internal static string ElementOf(string expression)
    {
        var text = StripAs(StripWhere(expression));
        var parts = new List<string>();
        var depth = 0;
        var start = 0;
        for (var i = 0; i <= text.Length; i++)
        {
            if (i < text.Length && text[i] == '(')
            {
                depth++;
            }
            else if (i < text.Length && text[i] == ')')
            {
                depth--;
            }
            else if (i == text.Length || (text[i] == '|' && depth == 0))
            {
                parts.Add(Unbracket(text[start..i]));
                start = i + 1;
            }
        }

        parts.Sort(StringComparer.Ordinal);
        return string.Join(" | ", parts);
    }

    private static bool IsKnown(FhirDefinitions d, string fromType, string toType) =>
        d.ParametersFor(fromType).Count > 0 && d.ParametersFor(toType).Count > 0;

    private static LinkChoice[] FindAll(FhirDefinitions d, string fromType, string toType) =>
    [
        .. d.Links(fromType, toType).Select(p => new LinkChoice(p, false, [])),
        .. d.Links(toType, fromType).Select(p => new LinkChoice(p, true, [])),
    ];

    private static LinkChoice[] Compute(FhirDefinitions d, string fromType, string toType)
    {
        var forward = d.Links(fromType, toType);
        var reverse = d.Links(toType, fromType);
        var dropAnyTarget = forward.Concat(reverse).Any(p => !p.AnyTarget);
        var forwardResult = Choose(forward, toType, dropAnyTarget);
        var reverseResult = Choose(reverse, fromType, dropAnyTarget);

        // The other direction has no choice, but the note still names what it left out.
        var result = new List<LinkChoice>();
        result.AddRange(Finish(forwardResult, false, reverseResult.Choices.Count == 0 ? reverseResult.Dropped : []));
        result.AddRange(Finish(reverseResult, true, forwardResult.Choices.Count == 0 ? forwardResult.Dropped : []));
        return [.. result];
    }

    private static List<LinkChoice> Finish((List<ParameterDefinition> Choices, List<ParameterDefinition> Candidates, List<ParameterDefinition> Dropped) direction, bool reverse, List<ParameterDefinition> other)
    {
        // A parameter is left out when it is not a choice and does not read the same element as one.
        var elements = direction.Choices.Select(ElementOfParameter).OfType<string>().ToHashSet(StringComparer.Ordinal);
        var left = direction.Candidates.Concat(direction.Dropped)
            .Where(p => !direction.Choices.Contains(p) && (ElementOfParameter(p) is not { } e || !elements.Contains(e)))
            .Order(ByCode)
            .Concat(other.Order(ByCode))
            .ToArray();
        return [.. direction.Choices.Select(choice => new LinkChoice(choice, reverse, left))];
    }

    // The choices of one direction, every candidate that was in play, and the any-target parameters that were dropped.
    private static (List<ParameterDefinition> Choices, List<ParameterDefinition> Candidates, List<ParameterDefinition> Dropped) Choose(
        IReadOnlyList<ParameterDefinition> links, string target, bool dropAnyTarget)
    {
        var dropped = dropAnyTarget ? links.Where(p => p.AnyTarget).ToList() : [];
        var candidates = dropAnyTarget ? links.Where(p => !p.AnyTarget).ToList() : [.. links];
        var named = candidates.Where(p => IsNamedAfter(p, target)).ToList();
        var pool = named.Count > 0 ? named : candidates;

        // Parameters that read the same element count as one: the fewest targets, then the first code.
        var choices = pool
            .GroupBy(p => ElementOfParameter(p) ?? $"\0{p.Code}", StringComparer.Ordinal)
            .Select(g => g.OrderBy(p => p.Targets.Count).ThenBy(p => p.Code, StringComparer.Ordinal).First())
            .Order(ByCode)
            .ToList();
        return (choices, candidates, dropped);
    }

    private static bool IsNamedAfter(ParameterDefinition parameter, string type) =>
        string.Equals(parameter.Code.Replace("-", "", StringComparison.Ordinal), type, StringComparison.OrdinalIgnoreCase);

    private static string? ElementOfParameter(ParameterDefinition parameter) =>
        string.IsNullOrWhiteSpace(parameter.Expression) ? null : ElementOf(parameter.Expression);

    private static bool SameElement(string? a, string? b) => a is not null && string.Equals(a, b, StringComparison.Ordinal);

    private static readonly Comparer<ParameterDefinition> ByCode = Comparer<ParameterDefinition>.Create((a, b) =>
    {
        var byCode = string.CompareOrdinal(a.Code, b.Code);
        return byCode != 0 ? byCode : string.CompareOrdinal(a.Resource, b.Resource);
    });

    // Removes .where(...), reading nested brackets and quoted text, so that ")" in a string does not end it.
    private static string StripWhere(string text)
    {
        const string Start = ".where(";
        var result = new StringBuilder();
        var i = 0;
        while (i < text.Length)
        {
            if (string.CompareOrdinal(text, i, Start, 0, Start.Length) != 0)
            {
                result.Append(text[i++]);
                continue;
            }

            var depth = 1;
            i += Start.Length;
            while (i < text.Length && depth > 0)
            {
                var c = text[i++];
                if (c == '(')
                {
                    depth++;
                }
                else if (c == ')')
                {
                    depth--;
                }
                else if (c is '\'' or '"')
                {
                    while (i < text.Length && text[i] != c)
                    {
                        i += text[i] == '\\' ? 2 : 1;
                    }

                    i++;
                }
            }
        }

        return result.ToString();
    }

    // Removes .as(X), .ofType(X) and "as X".
    private static string StripAs(string text)
    {
        var result = new StringBuilder();
        var i = 0;
        while (i < text.Length)
        {
            var skip = 0;
            if (text[i] == '.')
            {
                skip = Call(text, i + 1, "as(") + Call(text, i + 1, "ofType(");
                if (skip > 0)
                {
                    skip++;
                }
            }
            else if (char.IsWhiteSpace(text[i]) && string.CompareOrdinal(text, i + 1, "as ", 0, 3) == 0)
            {
                var end = i + 4;
                while (end < text.Length && char.IsWhiteSpace(text[end]))
                {
                    end++;
                }

                var wordStart = end;
                while (end < text.Length && (char.IsLetterOrDigit(text[end]) || text[end] == '.'))
                {
                    end++;
                }

                skip = end > wordStart ? end - i : 0;
            }

            if (skip > 0)
            {
                i += skip;
            }
            else
            {
                result.Append(text[i++]);
            }
        }

        return result.ToString();
    }

    // The length of "name(...)" at the position, or 0.
    private static int Call(string text, int at, string name)
    {
        if (string.CompareOrdinal(text, at, name, 0, name.Length) != 0)
        {
            return 0;
        }

        var close = text.IndexOf(')', at + name.Length);
        return close < 0 ? 0 : close - at + 1;
    }

    private static string Unbracket(string text)
    {
        text = text.Trim();
        while (text.Length >= 2 && text[0] == '(' && text[^1] == ')')
        {
            text = text[1..^1].Trim();
        }

        return text;
    }

    private sealed class Cache
    {
        public ConcurrentDictionary<(string From, string To), LinkChoice[]> All { get; } = new();

        public ConcurrentDictionary<(string From, string To), LinkChoice[]> Resolved { get; } = new();
    }
}
