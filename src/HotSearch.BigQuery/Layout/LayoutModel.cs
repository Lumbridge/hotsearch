namespace HotSearch.BigQuery;

/// <summary>A condition on the field of a step: its child at <paramref name="Path"/> equals the value.</summary>
/// <param name="Path">The child's name, such as system.</param>
/// <param name="EqualsValue">
/// The value from the expression, such as phone. It comes from the layout, never from a request.
/// </param>
internal sealed record StepCondition(string Path, string EqualsValue);

/// <summary>One field on a column path, such as subject or value.</summary>
/// <param name="Name">The column or struct field name.</param>
/// <param name="Repeats">True when the field is an array.</param>
/// <param name="Where">A condition that each value of the field must meet. Null when there is none.</param>
internal sealed record ColumnStep(string Name, bool Repeats, StepCondition? Where);

/// <summary>The columns of one part of a parameter's expression.</summary>
/// <param name="Steps">The fields from the table row to the value. Empty when the part is the resource itself.</param>
/// <param name="Type">The FHIR type of the value, such as Reference, Quantity or dateTime.</param>
/// <param name="Targets">
/// For a Reference, the types whose typed id fields the path can use, such as Patient for subject.patientId. Empty for
/// a Reference to any type. That has only resourceId. Empty for any other type too.
/// </param>
internal sealed record ColumnPath(ValueList<ColumnStep> Steps, string Type, ValueList<string> Targets);

/// <summary>
/// The columns of a search parameter. Either <paramref name="Paths"/> or <paramref name="Unresolved"/> is set.
/// </summary>
/// <param name="Paths">One path for each part of the expression and each type of a choice.</param>
/// <param name="Unresolved">The part of the expression that has no columns.</param>
internal sealed record ParameterColumns(IReadOnlyList<ColumnPath>? Paths, string? Unresolved)
{
    /// <summary>
    /// For a composite parameter, the columns of its components below each of its paths: one list for each path in
    /// <see cref="Paths"/>, in the same order. Each list has one entry for each component, in the order of the
    /// definition. Empty for any other parameter.
    /// </summary>
    public IReadOnlyList<IReadOnlyList<ComponentColumns>> Components { get; init; } = [];
}

/// <summary>
/// The columns of one component of a composite parameter, below the element at the end of one of the composite's
/// paths. Either <paramref name="Paths"/> or <paramref name="Unresolved"/> is set.
/// </summary>
/// <param name="Code">The code of the parameter that the component uses, such as component-code.</param>
/// <param name="Paths">
/// The paths from the composite's element to the component's value, such as value.quantity below
/// Observation.component. One for each part of the component's expression and each type of a choice.
/// </param>
/// <param name="Unresolved">The part of the component's expression that has no columns below the element.</param>
internal sealed record ComponentColumns(string Code, IReadOnlyList<ColumnPath>? Paths, string? Unresolved);

/// <summary>A column or struct field of a table.</summary>
/// <param name="BigQueryType">
/// The type as INFORMATION_SCHEMA writes it, such as STRING or ARRAY&lt;STRUCT&lt;...&gt;&gt;.
/// </param>
/// <param name="FhirType">
/// The FHIR type, such as date or HumanName. Null for a backbone element, a choice struct and the fields that only
/// Google adds, such as typed ids and commitTimestamp.
/// </param>
/// <param name="Repeats">True when the field is an array.</param>
internal sealed record FieldShape(string BigQueryType, string? FhirType, bool Repeats);
