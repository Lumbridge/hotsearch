using HotSearch.Query;

namespace HotSearch;

/// <summary>An operator of a <c>_filter</c> test, from the table of the <c>_filter</c> page.</summary>
public enum FilterOperator
{
    /// <summary><c>eq</c>, an item in the set has an equal value.</summary>
    Eq,

    /// <summary><c>ne</c>, an item in the set has an unequal value.</summary>
    Ne,

    /// <summary><c>co</c>, an item in the set contains the value.</summary>
    Co,

    /// <summary><c>sw</c>, an item in the set starts with the value.</summary>
    Sw,

    /// <summary><c>ew</c>, an item in the set ends with the value.</summary>
    Ew,

    /// <summary><c>gt</c>, a value in the set is greater than the value.</summary>
    Gt,

    /// <summary><c>lt</c>, a value in the set is less than the value.</summary>
    Lt,

    /// <summary><c>ge</c>, a value in the set is greater than or equal to the value.</summary>
    Ge,

    /// <summary><c>le</c>, a value in the set is less than or equal to the value.</summary>
    Le,

    /// <summary><c>ap</c>, a value in the set is approximately the value.</summary>
    Ap,

    /// <summary><c>sa</c>, the value starts after the given value.</summary>
    Sa,

    /// <summary><c>eb</c>, the value ends before the given value.</summary>
    Eb,

    /// <summary><c>pr</c>, the set is empty or not: the value is <c>false</c> or <c>true</c>.</summary>
    Pr,

    /// <summary><c>po</c>, a date period in the set overlaps the period of the value.</summary>
    Po,

    /// <summary><c>ss</c>, the value subsumes a concept in the set.</summary>
    Ss,

    /// <summary><c>sb</c>, the value is subsumed by a concept in the set.</summary>
    Sb,

    /// <summary><c>in</c>, a concept in the set is in the value set named by the value.</summary>
    In,

    /// <summary><c>ni</c>, no concept in the set is in the value set named by the value.</summary>
    Ni,

    /// <summary><c>re</c>, a reference in the set points to the URL of the value.</summary>
    Re,
}

/// <summary>
/// A <c>_filter</c> expression. <see cref="FilterAnd"/> and <see cref="FilterOr"/> have one precedence and read left
/// to right, so <c>a and b or c</c> is <c>FilterOr(FilterAnd(a, b), c)</c>. Equality, hash codes and
/// <see cref="ToString"/> do not use the call stack, for chains or for filters in brackets, so a tree of any depth is
/// safe.
/// </summary>
public abstract record FilterExpression
{
    /// <summary>The expression in <c>_filter</c> syntax, as the query writes it.</summary>
    public sealed override string ToString() => FilterWriter.Write(this);
}

/// <summary>A test: <c>path operator value</c>, such as <c>name co "pet"</c>.</summary>
/// <param name="Path">
/// The steps of the path, at least one: <c>subject.name</c> is two steps. A step can have a filter in brackets, as in
/// <c>related[type eq has-component].target</c>; the last step cannot.
/// </param>
/// <param name="Operator">The operator.</param>
/// <param name="Value">The value, with no quotes and no JSON escapes.</param>
/// <param name="Quoted">
/// True when the value is written as a JSON string in quotes, false when it is a token. A value that cannot be a token,
/// such as one with a space, is written in quotes even when this is false.
/// </param>
public sealed record FilterTest(ValueList<FilterPathStep> Path, FilterOperator Operator, string Value, bool Quoted) : FilterExpression
{
    /// <inheritdoc/>
    public bool Equals(FilterTest? other) => FilterEquality.AreEqual(this, other);

    /// <inheritdoc/>
    public override int GetHashCode() => FilterEquality.Hash(this);
}

/// <summary>One step of the path of a <see cref="FilterTest"/>.</summary>
/// <param name="Code">The search parameter, or a name of the filter-only parameters of the <c>_filter</c> page.</param>
/// <param name="Where">The filter in brackets after the name, or null.</param>
public sealed record FilterPathStep(string Code, FilterExpression? Where)
{
    /// <inheritdoc/>
    public bool Equals(FilterPathStep? other) =>
        other is not null && Code == other.Code && FilterEquality.AreEqual(Where, other.Where);

    /// <inheritdoc/>
    public override int GetHashCode() => HashCode.Combine(Code, Where is null ? 0 : FilterEquality.Hash(Where));
}

/// <summary>Both expressions are true: <c>left and right</c>.</summary>
/// <param name="Left">The left expression.</param>
/// <param name="Right">The right expression.</param>
public sealed record FilterAnd(FilterExpression Left, FilterExpression Right) : FilterExpression
{
    /// <inheritdoc/>
    public bool Equals(FilterAnd? other) => FilterEquality.AreEqual(this, other);

    /// <inheritdoc/>
    public override int GetHashCode() => FilterEquality.Hash(this);
}

/// <summary>Either expression is true: <c>left or right</c>.</summary>
/// <param name="Left">The left expression.</param>
/// <param name="Right">The right expression.</param>
public sealed record FilterOr(FilterExpression Left, FilterExpression Right) : FilterExpression
{
    /// <inheritdoc/>
    public bool Equals(FilterOr? other) => FilterEquality.AreEqual(this, other);

    /// <inheritdoc/>
    public override int GetHashCode() => FilterEquality.Hash(this);
}

/// <summary>The expression is false: <c>not (inner)</c>.</summary>
/// <param name="Inner">The expression in the brackets.</param>
public sealed record FilterNot(FilterExpression Inner) : FilterExpression
{
    /// <inheritdoc/>
    public bool Equals(FilterNot? other) => FilterEquality.AreEqual(this, other);

    /// <inheritdoc/>
    public override int GetHashCode() => FilterEquality.Hash(this);
}

/// <summary>A <c>_filter</c> parameter.</summary>
/// <param name="Expression">The filter.</param>
public sealed record FilterCriterion(FilterExpression Expression) : Criterion
{
    internal override void IsClosed()
    {
    }
}

/// <summary>Equality and hash codes of filter expressions, with a stack of their own in place of the call stack.</summary>
internal static class FilterEquality
{
    public static bool AreEqual(FilterExpression? a, FilterExpression? b)
    {
        var pending = new Stack<(FilterExpression? A, FilterExpression? B)>();
        pending.Push((a, b));
        while (pending.Count > 0)
        {
            var (x, y) = pending.Pop();
            if (ReferenceEquals(x, y))
            {
                continue;
            }

            switch (x, y)
            {
                case (FilterAnd l, FilterAnd r):
                    pending.Push((l.Right, r.Right));
                    pending.Push((l.Left, r.Left));
                    break;
                case (FilterOr l, FilterOr r):
                    pending.Push((l.Right, r.Right));
                    pending.Push((l.Left, r.Left));
                    break;
                case (FilterNot l, FilterNot r):
                    pending.Push((l.Inner, r.Inner));
                    break;
                case (FilterTest l, FilterTest r):
                    if (l.Operator != r.Operator || l.Quoted != r.Quoted || l.Value != r.Value
                        || !ReferenceEquals(l.Path, r.Path) && (l.Path is null || r.Path is null || l.Path.Count != r.Path.Count))
                    {
                        return false;
                    }

                    if (ReferenceEquals(l.Path, r.Path))
                    {
                        break;
                    }

                    for (var i = 0; i < l.Path.Count; i++)
                    {
                        if (l.Path[i] is not { } ls || r.Path[i] is not { } rs)
                        {
                            if (!ReferenceEquals(l.Path[i], r.Path[i]))
                            {
                                return false;
                            }

                            continue;
                        }

                        if (ls.Code != rs.Code)
                        {
                            return false;
                        }

                        pending.Push((ls.Where, rs.Where));
                    }

                    break;
                case (null, _) or (_, null):
                    return false;
                default:
                    if (!x.Equals(y))
                    {
                        return false;
                    }

                    break;
            }
        }

        return true;
    }

    public static int Hash(FilterExpression expression)
    {
        var hash = new HashCode();
        var pending = new Stack<FilterExpression>();
        pending.Push(expression);
        while (pending.Count > 0)
        {
            switch (pending.Pop())
            {
                case FilterAnd and:
                    hash.Add(1);
                    pending.Push(and.Right);
                    pending.Push(and.Left);
                    break;
                case FilterOr or:
                    hash.Add(2);
                    pending.Push(or.Right);
                    pending.Push(or.Left);
                    break;
                case FilterNot not:
                    hash.Add(3);
                    pending.Push(not.Inner);
                    break;
                case FilterTest test:
                    hash.Add(4);
                    hash.Add(test.Operator);
                    hash.Add(test.Value);
                    hash.Add(test.Quoted);
                    foreach (var step in test.Path ?? [])
                    {
                        hash.Add(step?.Code);
                        if (step?.Where is { } where)
                        {
                            pending.Push(where);
                        }
                    }

                    break;
                case { } other:
                    hash.Add(other.GetHashCode());
                    break;
            }
        }

        return hash.ToHashCode();
    }
}
