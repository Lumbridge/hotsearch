namespace HotSearch.DataGen;

/// <summary>A place on a path: the definition that holds the next step, and the element and type reached.</summary>
internal sealed record PathPosition(StructureInfo? Structure, string ContextPath, ElementInfo? Element, ElementType? Type,
    IReadOnlyList<string> Targets);

/// <summary>What one part of a search expression points at. When <see cref="Resolved"/> is false, nothing else is known.</summary>
internal sealed record PathResult(bool Resolved, bool Repeats, IReadOnlyList<PathPosition> Ends)
{
    public static readonly PathResult Unresolved = new(false, true, []);
}

/// <summary>
/// the "as" operator, first() and indexers, and a test of whether an element exists, which is a boolean. Anything else
/// leaves the path unresolved.
/// </summary>
internal sealed class PathResolver(StructureIndex structures)
{
    // The result of a test such as exists(): one value, true or false.
    private static readonly PathResult BooleanTest = new(true, false, [new PathPosition(null, string.Empty, null, new ElementType("boolean", []), [])]);

    /// <summary>The first name of an expression part, after any opening brackets.</summary>
    public static string RootName(string part)
    {
        var s = part.TrimStart('(', ' ');
        var end = 0;
        while (end < s.Length && (char.IsLetterOrDigit(s[end]) || s[end] == '_'))
        {
            end++;
        }

        return s[..end];
    }

    /// <summary>Splits an expression at '|' outside brackets and quotes.</summary>
    public static IReadOnlyList<string> SplitUnion(string expression)
    {
        var parts = new List<string>();
        var depth = 0;
        var quoted = false;
        var start = 0;
        for (var i = 0; i < expression.Length; i++)
        {
            var c = expression[i];
            if (c == '\'')
            {
                quoted = !quoted;
            }
            else if (!quoted && c is '(' or '[')
            {
                depth++;
            }
            else if (!quoted && c is ')' or ']')
            {
                depth--;
            }
            else if (!quoted && depth == 0 && c == '|')
            {
                parts.Add(expression[start..i].Trim());
                start = i + 1;
            }
        }

        parts.Add(expression[start..].Trim());
        return parts;
    }

    public PathResult Resolve(string part)
    {
        var s = StripOuterBrackets(part.Trim());
        if (IsExistsTest(s))
        {
            return BooleanTest;
        }

        var position = 0;
        List<PathPosition> positions;
        var repeats = false;
        if (s.StartsWith('('))
        {
            // A bracketed group followed by more steps, such as (Observation.value as CodeableConcept).text.
            var group = ReadBracketed(s, ref position);
            var inner = group is null ? PathResult.Unresolved : Resolve(group);
            if (!inner.Resolved || inner.Ends.Count == 0)
            {
                return PathResult.Unresolved;
            }

            positions = [.. inner.Ends];
            repeats = inner.Repeats;
        }
        else
        {
            var structure = structures.Get(ReadName(s, ref position));
            if (structure is not { IsResource: true })
            {
                return PathResult.Unresolved;
            }

            positions = [new PathPosition(structure, structure.Type, null, null, [])];
        }

        while (true)
        {
            SkipSpaces(s, ref position);
            if (position == s.Length)
            {
                break;
            }

            if (s[position] == '[')
            {
                // An indexer picks one item from the whole collection.
                var close = s.IndexOf(']', position);
                if (close < 0)
                {
                    return PathResult.Unresolved;
                }

                position = close + 1;
                repeats = false;
            }
            else if (s[position] == '.')
            {
                position++;
                var name = ReadName(s, ref position);
                if (position < s.Length && s[position] == '(')
                {
                    var argument = ReadBracketed(s, ref position);
                    if (argument is null)
                    {
                        return PathResult.Unresolved;
                    }

                    switch (name)
                    {
                        case "where":
                            break;
                        case "as" or "ofType":
                            positions = OfType(positions, argument.Trim());
                            break;
                        case "first":
                            repeats = false;
                            break;
                        default:
                            return PathResult.Unresolved;
                    }
                }
                else
                {
                    var next = Member(positions, name);
                    if (next is null)
                    {
                        return PathResult.Unresolved;
                    }

                    repeats |= next.Value.Repeats;
                    positions = next.Value.Positions;
                }
            }
            else if (s.AsSpan(position).StartsWith("as ", StringComparison.Ordinal))
            {
                position += 3;
                SkipSpaces(s, ref position);
                positions = OfType(positions, ReadName(s, ref position));
            }
            else
            {
                return PathResult.Unresolved;
            }

            if (positions.Count == 0)
            {
                return PathResult.Unresolved;
            }
        }

        // An expression that is only the resource, as on a composite such as Observation code-value-quantity.
        if (positions is [{ Element: null }])
        {
            return new PathResult(true, false, []);
        }

        return new PathResult(true, repeats, positions);
    }

    /// <summary>
    /// True for an expression that is a test of whether an element exists, such as <c>Patient.deceased.exists()</c> or
    /// <c>Patient.deceased.exists() and Patient.deceased != false</c>: its value is true or false. An exists() inside
    /// brackets, as in <c>where(extension('...').exists())</c>, only filters, so it does not count.
    /// </summary>
    public static bool IsExistsTest(string expression)
    {
        var operands = new List<string>();
        var depth = 0;
        var quoted = false;
        var start = 0;
        for (var i = 0; i < expression.Length; i++)
        {
            var c = expression[i];
            if (c == '\'')
            {
                quoted = !quoted;
            }
            else if (!quoted && c is '(' or '[')
            {
                depth++;
            }
            else if (!quoted && c is ')' or ']')
            {
                depth--;
            }
            else if (!quoted && depth == 0 && c == ' ')
            {
                foreach (var word in (string[])["and ", "or "])
                {
                    if (string.CompareOrdinal(expression, i + 1, word, 0, word.Length) == 0)
                    {
                        operands.Add(expression[start..i]);
                        start = i + 1 + word.Length;
                        i = start - 1;
                        break;
                    }
                }
            }
        }

        operands.Add(expression[start..]);
        return operands.Any(o => StripOuterBrackets(o.Trim()).EndsWith(".exists()", StringComparison.Ordinal));
    }

    private (bool Repeats, List<PathPosition> Positions)? Member(List<PathPosition> positions, string name)
    {
        var repeats = false;
        var next = new List<PathPosition>();
        foreach (var at in positions)
        {
            if (at.Structure is null)
            {
                return null;
            }

            var path = at.ContextPath + "." + name;
            if (!at.Structure.Elements.TryGetValue(path, out var element)
                && !at.Structure.Elements.TryGetValue(path + "[x]", out element))
            {
                return null;
            }

            repeats |= element.Repeats;
            if (element.ContentReference is not null)
            {
                // The element reuses the definition of another element, such as Questionnaire.item.item.
                if (!at.Structure.Elements.TryGetValue(element.ContentReference, out var target))
                {
                    return null;
                }

                next.AddRange(target.Types.Select(t =>
                    new PathPosition(at.Structure, element.ContentReference, element, t, at.Targets)));
                continue;
            }

            foreach (var type in element.Types)
            {
                var targets = type.Targets.Count > 0 ? type.Targets : at.Targets;
                if (type.Code is "BackboneElement" or "Element")
                {
                    next.Add(new PathPosition(at.Structure, element.Path, element, type, targets));
                }
                else
                {
                    var typeStructure = structures.Get(type.Code);
                    next.Add(new PathPosition(typeStructure, typeStructure?.Type ?? type.Code, element, type, targets));
                }
            }
        }

        return (repeats, next);
    }

    /// <summary>
    /// Keeps the positions of the type. STU3 writes primitive types with a capital, as in as(DateTime), so case is
    /// ignored. A contained resource, such as Bundle.entry.resource, becomes the named resource type.
    /// </summary>
    private List<PathPosition> OfType(List<PathPosition> positions, string type)
    {
        var kept = positions.Where(p => string.Equals(p.Type?.Code, type, StringComparison.OrdinalIgnoreCase)).ToList();
        if (kept.Count > 0 || structures.Get(type) is not { IsResource: true } resource)
        {
            return kept;
        }

        return positions
            .Where(p => p.Type is not null && structures.Get(p.Type.Code) is { IsResource: true, IsAbstract: true }
                && structures.DerivesFrom(type, p.Type.Code))
            .Select(p => p with { Structure = resource, ContextPath = resource.Type, Type = new ElementType(type, []) })
            .ToList();
    }

    private static string StripOuterBrackets(string s)
    {
        while (s.Length > 1 && s[0] == '(')
        {
            var position = 0;
            if (ReadBracketed(s, ref position) is null || position != s.Length)
            {
                break;
            }

            s = s[1..^1].Trim();
        }

        return s;
    }

    private static string? ReadBracketed(string s, ref int position)
    {
        var depth = 0;
        var quoted = false;
        for (var i = position; i < s.Length; i++)
        {
            var c = s[i];
            if (c == '\'')
            {
                quoted = !quoted;
            }
            else if (!quoted && c == '(')
            {
                depth++;
            }
            else if (!quoted && c == ')' && --depth == 0)
            {
                var inner = s[(position + 1)..i];
                position = i + 1;
                return inner;
            }
        }

        return null;
    }

    private static string ReadName(string s, ref int position)
    {
        var start = position;
        while (position < s.Length && (char.IsLetterOrDigit(s[position]) || s[position] == '_'))
        {
            position++;
        }

        return s[start..position];
    }

    private static void SkipSpaces(string s, ref int position)
    {
        while (position < s.Length && s[position] == ' ')
        {
            position++;
        }
    }
}
