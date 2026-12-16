namespace HotSearch;

/// <summary>Where a search runs: one resource type, all types, or the resources of a compartment.</summary>
public abstract record SearchScope
{
    // Only the types of this library derive from it, so that the writers and the checks know every kind.
    private protected SearchScope()
    {
    }

    internal abstract void IsClosed();
}

/// <summary>A search on one resource type, such as <c>Patient?name=Smith</c>.</summary>
/// <param name="ResourceType">The resource type name.</param>
public sealed record TypeScope(string ResourceType) : SearchScope
{
    internal override void IsClosed()
    {
    }
}

/// <summary>A search on all types, which writes the types in <c>_type</c>.</summary>
/// <param name="Types">The types to search. When empty, no <c>_type</c> is written.</param>
public sealed record AllTypesScope(ValueList<string> Types) : SearchScope
{
    internal override void IsClosed()
    {
    }
}

/// <summary>A search in a compartment, such as <c>Patient/23/Procedure</c>.</summary>
/// <param name="Compartment">The compartment type, such as <c>Patient</c>.</param>
/// <param name="Id">The id of the compartment resource.</param>
/// <param name="ResourceType">The type to search, or null for all types in the compartment (written <c>*</c>).</param>
public sealed record CompartmentScope(string Compartment, string Id, string? ResourceType) : SearchScope
{
    internal override void IsClosed()
    {
    }
}
