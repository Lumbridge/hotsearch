namespace HotSearch;

/// <summary>One step on the path of a search parameter: a chain or a reverse chain.</summary>
public abstract record PathStep
{
    // Only the types of this library derive from it, so that the writers and the checks know every kind.
    private protected PathStep()
    {
    }

    internal abstract void IsClosed();
}

/// <summary>A forward chain, such as <c>subject:Patient.</c>.</summary>
/// <param name="Code">The reference parameter.</param>
/// <param name="TargetType">The resource type that follows the reference, or null.</param>
public sealed record ChainStep(string Code, string? TargetType) : PathStep
{
    internal override void IsClosed()
    {
    }
}

/// <summary>A reverse chain, such as <c>_has:Observation:patient:</c>.</summary>
/// <param name="SourceType">The resource type that refers to the searched type.</param>
/// <param name="ReferenceCode">The reference parameter on that type.</param>
public sealed record HasStep(string SourceType, string ReferenceCode) : PathStep
{
    internal override void IsClosed()
    {
    }
}

/// <summary>One condition of a search: a parameter and its values.</summary>
public abstract record Criterion
{
    // Only the types of this library derive from it, so that the writers and the checks know every kind.
    private protected Criterion()
    {
    }

    internal abstract void IsClosed();
}

/// <summary>A search parameter with its path, modifier and values. The values are alternatives (OR).</summary>
/// <param name="Steps">The chains and reverse chains before the parameter.</param>
/// <param name="Code">The parameter code.</param>
/// <param name="Modifier">The modifier, or null.</param>
/// <param name="Values">The values, joined with a comma in the query.</param>
public sealed record ParameterCriterion(
    ValueList<PathStep> Steps, string Code, Modifier? Modifier, ValueList<SearchValue> Values) : Criterion
{
    internal override void IsClosed()
    {
    }
}

/// <summary>A parameter that the library writes as it is, with no escaping of the value.</summary>
/// <param name="Name">The parameter name.</param>
/// <param name="Value">The value.</param>
public sealed record RawCriterion(string Name, string Value) : Criterion
{
    internal override void IsClosed()
    {
    }
}
