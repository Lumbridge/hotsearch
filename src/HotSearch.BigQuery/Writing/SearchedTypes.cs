using HotSearch.Definitions;

namespace HotSearch.BigQuery.Writing;

/// <summary>How a parameter of one type treats the type of a column path.</summary>
internal enum TypeSearch
{
    /// <summary>FHIR searches the type and the SQL writer does too.</summary>
    Sql,

    /// <summary>FHIR searches the type and SQL cannot, such as a Timing for a date.</summary>
    FhirOnly,

    /// <summary>FHIR does not search the type for this parameter type, such as a string for a date.</summary>
    Not,
}

/// <summary>
/// The one place that says which types of a choice a parameter type searches (R229). The writers keep the types that they
/// write. <c>:missing</c> and the left-out warning read this class. A path of a type that FHIR does not search is
/// dropped with no message. Only a type that FHIR searches and SQL cannot gets a warning. <c>:missing</c> counts a
/// path of either of the two searched kinds and never the third.
/// </summary>
internal static class SearchedTypes
{
    /// <summary>The kind of search that a parameter of <paramref name="parameter"/> makes of a path of <paramref name="type"/>.</summary>
    public static TypeSearch Of(ParameterType parameter, string type) => parameter switch
    {
        ParameterType.Date => DateSql.Searches(type) ? TypeSearch.Sql : type == "Timing" ? TypeSearch.FhirOnly : TypeSearch.Not,
        ParameterType.Token => Kind(TokenSql.Searches(type)),
        ParameterType.String => Kind(StringSql.Searches(type)),
        ParameterType.Uri => Kind(UriSql.Searches(type)),
        ParameterType.Number or ParameterType.Quantity => Kind(NumberSql.Searches(type)),
        ParameterType.Reference => Kind(ReferenceSql.Searches(type)),

        // A composite and a special parameter have no type rule of their own. Each path counts.
        _ => TypeSearch.Sql,
    };

    private static TypeSearch Kind(bool searched) => searched ? TypeSearch.Sql : TypeSearch.Not;
}
