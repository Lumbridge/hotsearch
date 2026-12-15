using System.Diagnostics.CodeAnalysis;

namespace HotSearch.Definitions;

/// <summary>The type of a search parameter.</summary>
public enum ParameterType
{
    /// <summary>A number.</summary>
    Number,

    /// <summary>A date or a date and time.</summary>
    Date,

    /// <summary>A string.</summary>
    [SuppressMessage("Naming", "CA1720:Identifier contains type name", Justification = "The FHIR name of the parameter type.")]
    String,

    /// <summary>A code, with or without a system.</summary>
    Token,

    /// <summary>A reference to another resource.</summary>
    Reference,

    /// <summary>A combination of other parameters.</summary>
    Composite,

    /// <summary>A quantity, with or without a unit.</summary>
    Quantity,

    /// <summary>A URI.</summary>
    Uri,

    /// <summary>A parameter with special rules.</summary>
    Special,
}

/// <summary>One part of a composite parameter.</summary>
/// <param name="Code">The code of the parameter that this part uses.</param>
/// <param name="Expression">The expression of this part, relative to the composite's expression.</param>
public sealed record CompositeComponent(string Code, string Expression);

/// <summary>A search parameter of one resource type.</summary>
/// <param name="Resource">
/// The resource type. For a common parameter, the abstract type that defines it, such as Resource or DomainResource.
/// </param>
/// <param name="Code">The name used in a query, such as birthdate.</param>
/// <param name="Type">The parameter type.</param>
/// <param name="Description">The official description for this resource type.</param>
/// <param name="Expression">The parts of the official expression that apply to this resource type, or null.</param>
/// <param name="Repeats">True when the element can have more than one value, or when this is not known.</param>
/// <param name="AnyTarget">True when a reference parameter can refer to almost every resource type.</param>
/// <param name="ElementTypes">The data types of the element, such as Identifier or boolean.</param>
/// <param name="Codes">The only codes allowed, when the element has a required binding; else empty.</param>
/// <param name="Targets">The resource types that a reference parameter can refer to.</param>
/// <param name="Components">The parts of a composite parameter, in order.</param>
public sealed record ParameterDefinition(string Resource, string Code, ParameterType Type, string Description,
    string? Expression, bool Repeats, bool AnyTarget, IReadOnlyList<string> ElementTypes, IReadOnlyList<string> Codes,
    IReadOnlyList<string> Targets, IReadOnlyList<CompositeComponent> Components);
