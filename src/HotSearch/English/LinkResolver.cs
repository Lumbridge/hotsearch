using System.Collections.Concurrent;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.RegularExpressions;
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
internal sealed record LinkChoice(ParameterDefinition Parameter, bool Reverse, IReadOnlyList<ParameterDefinition> LeftOut);

/// <summary>
/// Decides which search parameter links two resource types. One item is a clear link, several are ambiguous, and none
/// is no link. Results do not change for the same definitions, and the methods are safe to call from many threads.
/// </summary>
internal static partial class LinkResolver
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
    /// The element an expression reads. Only type filters are removed: <c>.where(resolve() is T)</c>, a cast to Reference
    /// and outer brackets. Any other <c>where(...)</c> and a cast to another type stay, because they read another
    /// element. The parts of a union are sorted.
    /// </summary>
    internal static string ElementOf(string expression)
    {
        var text = StripAs(StripTypeFilters(expression));
        var parts = SplitUnion(text);
        parts.Sort(StringComparer.Ordinal);
        return string.Join(" | ", parts);
    }

    /// <summary>The types that a reference parameter of any of the types can refer to, by the link rules, in ordinal order.</summary>
    internal static IReadOnlyList<string> Targets(FhirDefinitions definitions, IReadOnlyList<string> types, string code) =>
        types.Count == 1 && definitions.Find(types[0], code) is not null
            ? Caches.GetValue(definitions, static _ => new Cache()).Targets.GetOrAdd((types[0], code), static (k, d) => FindTargets(d, [k.Type], k.Code), definitions)
            : FindTargets(definitions, types, code);

    private static string[] FindTargets(FhirDefinitions definitions, IReadOnlyList<string> types, string code) =>
    [
        .. types
            .Where(t => definitions.Find(t, code) is { Type: ParameterType.Reference })
            .SelectMany(t => definitions.Find(t, code)!.Targets
                .Where(to => AllLinks(definitions, t, to).Any(l => !l.Reverse && l.Parameter.Code == code)))
            .Distinct(StringComparer.Ordinal)
            .Order(StringComparer.Ordinal),
    ];

    private static bool IsKnown(FhirDefinitions d, string fromType, string toType) =>
        d.ParametersFor(fromType).Count > 0 && d.ParametersFor(toType).Count > 0;

    private static LinkChoice[] FindAll(FhirDefinitions d, string fromType, string toType) =>
    [
        .. LinksOf(d, fromType, toType).Select(p => new LinkChoice(p, false, [])),
        .. LinksOf(d, toType, fromType).Select(p => new LinkChoice(p, true, [])),
    ];

    private static LinkChoice[] Compute(FhirDefinitions d, string fromType, string toType)
    {
        var forward = LinksOf(d, fromType, toType);
        var reverse = LinksOf(d, toType, fromType);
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

    private static readonly Comparer<ParameterDefinition> ByCode = Comparer<ParameterDefinition>.Create((a, b) =>
    {
        var byCode = string.CompareOrdinal(a.Code, b.Code);
        return byCode != 0 ? byCode : string.CompareOrdinal(a.Resource, b.Resource);
    });

    // The reference parameters of one type that can refer to the other. A parameter filtered with resolve() is T links
    // only to the types it names, whatever its targets say.
    private static ParameterDefinition[] LinksOf(FhirDefinitions d, string fromType, string toType) =>
    [
        .. d.ParametersFor(fromType).Where(p => p.Type == ParameterType.Reference && (ReferredTypes(p) is { } named ? named.Contains(toType) : p.Targets.Contains(toType))),
    ];

    // The types that the expression names with resolve() is T, or null when a part of it has no such filter (so that the
    // targets decide). Parts of a union that are not filtered link to all targets, so they make this null as well.
    internal static HashSet<string>? ReferredTypes(ParameterDefinition parameter)
    {
        var expression = parameter.Expression;
        if (expression is null || !expression.Contains("resolve()", StringComparison.Ordinal))
        {
            return null;
        }

        var result = new HashSet<string>(StringComparer.Ordinal);
        foreach (var part in SplitUnion(StripAs(expression)))
        {
            HashSet<string>? types = null;
            foreach (var (_, _, body) in Wheres(part))
            {
                if (TypeFilter(body) is { } names)
                {
                    types = types is null ? [.. names] : [.. types.Intersect(names)];
                }
            }

            if (types is null)
            {
                // No filter on this part: it reaches every target.
                result.UnionWith(parameter.Targets);
            }
            else
            {
                result.UnionWith(types);
            }
        }

        return result;
    }

    // The type names of "resolve() is A or resolve() is B", or null when the text is anything else.
    private static string[]? TypeFilter(string body)
    {
        var names = new List<string>();
        foreach (var piece in body.Split(" or ", StringSplitOptions.TrimEntries))
        {
            var words = piece.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (words is not ["resolve()", "is", var name] || name.Length == 0 || !name.All(char.IsLetterOrDigit))
            {
                return null;
            }

            names.Add(name);
        }

        return names.Count > 0 ? [.. names] : null;
    }

    private static List<string> SplitUnion(string text)
    {
        text = Unbracket(text);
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

        return parts;
    }

    // The .where(...) calls of a text: where it starts, where it ends and what is inside. Nested brackets and quoted text
    // are read, so that a ")" in a string does not end the call.
    private static List<(int Start, int End, string Body)> Wheres(string text)
    {
        const string Start = ".where(";
        var found = new List<(int, int, string)>();
        var i = 0;
        while (i < text.Length)
        {
            if (string.CompareOrdinal(text, i, Start, 0, Start.Length) != 0)
            {
                i++;
                continue;
            }

            var begin = i;
            var depth = 1;
            i += Start.Length;
            var bodyStart = i;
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

            found.Add((begin, i, text[bodyStart..Math.Max(bodyStart, i - 1)]));
        }

        return found;
    }

    // Removes the .where(resolve() is T) calls and keeps every other call.
    private static string StripTypeFilters(string text)
    {
        var result = new StringBuilder();
        var position = 0;
        foreach (var (start, end, body) in Wheres(text))
        {
            if (TypeFilter(body) is not null)
            {
                result.Append(text, position, start - position);
                position = end;
            }
        }

        return result.Append(text, position, text.Length - position).ToString();
    }

    // Removes a cast to Reference: .as(Reference), .ofType(Reference) and "as Reference". A cast to another type, such
    // as uri or canonical, reads another element and stays.
    private static string StripAs(string text) => ReferenceCast().Replace(text, "");

    [GeneratedRegex(@"\.(?:as|ofType)\(\s*Reference\s*\)|\s+as\s+Reference\b")]
    private static partial Regex ReferenceCast();

    // Removes brackets that wrap the whole text, but not those of "(A) | (B)".
    private static string Unbracket(string text)
    {
        text = text.Trim();
        while (text.Length >= 2 && text[0] == '(' && text[^1] == ')' && Wraps(text))
        {
            text = text[1..^1].Trim();
        }

        return text;
    }

    private static bool Wraps(string text)
    {
        var depth = 0;
        for (var i = 0; i < text.Length - 1; i++)
        {
            depth += text[i] == '(' ? 1 : text[i] == ')' ? -1 : 0;
            if (depth == 0)
            {
                return false;
            }
        }

        return true;
    }

    private sealed class Cache
    {
        public ConcurrentDictionary<(string From, string To), LinkChoice[]> All { get; } = new();

        public ConcurrentDictionary<(string From, string To), LinkChoice[]> Resolved { get; } = new();

        public ConcurrentDictionary<(string Type, string Code), string[]> Targets { get; } = new();
    }
}
