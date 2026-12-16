namespace HotSearch.English;

/// <summary>How the parts of a <see cref="Condition"/> are joined.</summary>
internal enum ConditionKind
{
    /// <summary>One criterion.</summary>
    One,

    /// <summary>Every part must match.</summary>
    All,

    /// <summary>Any part can match.</summary>
    Any,
}

/// <summary>
/// The conditions of one reading of a text with <c>or</c>, as a tree. A part never has the kind of the node around it, and
/// a node has two parts or more, so equal readings have equal trees. Does not change.
/// </summary>
internal sealed class Condition
{
    /// <summary>The most levels. Methods that walk a tree can call themselves, because of this limit.</summary>
    public const int MaxDepth = 80;

    private Condition(ConditionKind kind, ParsedCriterion? criterion, IReadOnlyList<Condition> parts)
    {
        Kind = kind;
        Criterion = criterion;
        Parts = parts;
        Depth = parts.Count == 0 ? 1 : 1 + parts.Max(p => p.Depth);
        if (Depth > MaxDepth)
        {
            throw new TooComplexException();
        }
    }

    /// <summary>How the parts are joined.</summary>
    public ConditionKind Kind { get; }

    /// <summary>The criterion of a node with no parts, else null.</summary>
    public ParsedCriterion? Criterion { get; }

    /// <summary>The parts, in the order of the text.</summary>
    public IReadOnlyList<Condition> Parts { get; }

    /// <summary>The number of levels, with this one.</summary>
    public int Depth { get; }

    /// <summary>One criterion.</summary>
    public static Condition One(ParsedCriterion criterion) => new(ConditionKind.One, criterion, []);

    /// <summary>The conditions joined, at least one: those of the same kind become parts of the new one.</summary>
    /// <exception cref="TooComplexException">The tree has more than <see cref="MaxDepth"/> levels.</exception>
    public static Condition Join(ConditionKind kind, IEnumerable<Condition> conditions)
    {
        var parts = new List<Condition>();
        foreach (var condition in conditions)
        {
            if (condition.Kind == kind)
            {
                parts.AddRange(condition.Parts);
            }
            else
            {
                parts.Add(condition);
            }
        }

        return parts.Count == 1 ? parts[0] : new Condition(kind, null, parts);
    }

    /// <summary>The same conditions, with each one that can match written once: not again for the same record.</summary>
    public Condition Once()
    {
        if (Kind == ConditionKind.One)
        {
            return this;
        }

        var said = new HashSet<(Noun, Criterion)>();
        return Join(Kind, Parts.Select(p => p.Once()).Where(p => Kind == ConditionKind.All || p.Criterion is not { } c || said.Add((c.Noun, c.Criterion))));
    }

    /// <summary>The criteria, in the order of the text.</summary>
    public IEnumerable<ParsedCriterion> Criteria()
    {
        var pending = new Stack<Condition>();
        pending.Push(this);
        while (pending.Count > 0)
        {
            var next = pending.Pop();
            if (next.Criterion is { } criterion)
            {
                yield return criterion;
            }

            for (var i = next.Parts.Count - 1; i >= 0; i--)
            {
                pending.Push(next.Parts[i]);
            }
        }
    }

    /// <summary>
    /// The criteria in groups: for each node, those that must match together with it, its own and those of the nodes around
    /// it that join with <c>and</c>.
    /// </summary>
    /// <param name="around">True to add the criteria of the nodes around, false for only its own.</param>
    public List<IReadOnlyList<ParsedCriterion>> Groups(bool around)
    {
        var groups = new List<IReadOnlyList<ParsedCriterion>>();
        var pending = new Stack<(Condition Condition, IReadOnlyList<ParsedCriterion> Around)>();
        pending.Push((this, []));
        while (pending.Count > 0)
        {
            var (next, outer) = pending.Pop();
            if (next.Kind == ConditionKind.One)
            {
                groups.Add([.. outer, next.Criterion!]);
                continue;
            }

            var inside = outer;
            if (next.Kind == ConditionKind.All && next.Parts.Where(p => p.Kind == ConditionKind.One).Select(p => p.Criterion!).ToList() is { Count: > 0 } own)
            {
                groups.Add([.. outer, .. own]);
                inside = around ? groups[^1] : [];
            }

            for (var i = next.Parts.Count - 1; i >= 0; i--)
            {
                if (next.Kind == ConditionKind.Any || next.Parts[i].Kind != ConditionKind.One)
                {
                    pending.Push((next.Parts[i], inside));
                }
            }
        }

        return groups;
    }
}
