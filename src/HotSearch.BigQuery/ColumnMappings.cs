using System.Text.Json;
using System.Text.RegularExpressions;
using HotSearch.Definitions;

namespace HotSearch.BigQuery;

/// <summary>One mapping of a search parameter to a column.</summary>
/// <param name="Resource">The resource type, such as Patient.</param>
/// <param name="Parameter">The code of the search parameter.</param>
/// <param name="Type">
/// The parameter type. Null for a parameter that is known already. A new parameter needs one of token, string, date,
/// number, quantity, reference or uri.
/// </param>
/// <param name="Column">
/// The column path in the resource's table, with dots between the fields, such as
/// <c>Extension_UKCore_EthnicCategory.value.codeableConcept</c>.
/// </param>
public sealed record ColumnMapping(string Resource, string Parameter, ParameterType? Type, string Column);

/// <summary>
/// Columns for search parameters, for data that does not follow Google's naming. A mapping wins over the column the
/// translator would choose.
/// </summary>
public sealed partial class ColumnMappings
{
    private ColumnMappings(IReadOnlyList<ColumnMapping> items) => Items = items;

    /// <summary>The mappings, in the order of the file.</summary>
    public IReadOnlyList<ColumnMapping> Items { get; }

    /// <summary>
    /// Reads a mapping file. It is JSON of the form <c>{"mappings": [ ... ]}</c>. Each item has the strings
    /// <c>resource</c>, <c>parameter</c> and <c>column</c>. It can have a <c>type</c>, which is one of token, string,
    /// date, number, quantity, reference or uri. Each dot-separated part of a column is a plain name of letters,
    /// digits and underscores that does not start with a digit.
    /// </summary>
    /// <param name="json">The text of the file.</param>
    /// <returns>The mappings.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="json"/> is null.</exception>
    /// <exception cref="ArgumentException">
    /// The text is not such a file. A message about an item starts <c>Mapping n:</c> with n from 1. A message never
    /// quotes the text.
    /// </exception>
    public static ColumnMappings Parse(string json)
    {
        ArgumentNullException.ThrowIfNull(json);
        try
        {
            using var document = JsonDocument.Parse(json);
            return Read(document.RootElement);
        }
        catch (JsonException)
        {
            throw new ArgumentException("The mappings are not valid JSON.", nameof(json));
        }
    }

    private static ColumnMappings Read(JsonElement root)
    {
        if (root.ValueKind != JsonValueKind.Object)
        {
            throw new ArgumentException("The mappings must be a JSON object with a mappings list.");
        }

        JsonElement list = default;
        var found = false;
        foreach (var property in root.EnumerateObject())
        {
            if (property.Name != "mappings" || found)
            {
                throw new ArgumentException("The mappings object has only a mappings list.");
            }

            list = property.Value;
            found = true;
        }

        if (!found || list.ValueKind != JsonValueKind.Array)
        {
            throw new ArgumentException("The mappings object must have a mappings list.");
        }

        var items = new List<ColumnMapping>();
        foreach (var element in list.EnumerateArray())
        {
            items.Add(ReadItem(element, items.Count + 1));
        }

        return new ColumnMappings(items.AsReadOnly());
    }

    private static ColumnMapping ReadItem(JsonElement element, int number)
    {
        if (element.ValueKind != JsonValueKind.Object)
        {
            throw Bad(number, "is not an object.");
        }

        string? resource = null;
        string? parameter = null;
        string? column = null;
        ParameterType? type = null;
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var property in element.EnumerateObject())
        {
            if (!seen.Add(property.Name))
            {
                throw Bad(number, "repeats a property.");
            }

            switch (property.Name)
            {
                case "resource":
                    resource = Text(property, number);
                    break;
                case "parameter":
                    parameter = Text(property, number);
                    break;
                case "column":
                    column = Text(property, number);
                    break;
                case "type":
                    type = TypeOf(Text(property, number), number);
                    break;
                default:
                    throw Bad(number, "has a property that is not resource, parameter, type or column.");
            }
        }

        if (string.IsNullOrWhiteSpace(resource))
        {
            throw Bad(number, "needs a resource.");
        }

        if (string.IsNullOrWhiteSpace(parameter))
        {
            throw Bad(number, "needs a parameter.");
        }

        if (string.IsNullOrWhiteSpace(column))
        {
            throw Bad(number, "needs a column.");
        }

        if (!column.Split('.').All(part => NamePattern().IsMatch(part)))
        {
            throw Bad(number, "has a column that is not a dotted path of plain names. Each name has letters, digits and underscores and does not start with a digit.");
        }

        return new ColumnMapping(resource, parameter, type, column);
    }

    private static string Text(JsonProperty property, int number) =>
        property.Value.ValueKind == JsonValueKind.String
            ? property.Value.GetString()!
            : throw Bad(number, $"has a {property.Name} that is not a string.");

    private static ParameterType TypeOf(string text, int number) => text switch
    {
        "token" => ParameterType.Token,
        "string" => ParameterType.String,
        "date" => ParameterType.Date,
        "number" => ParameterType.Number,
        "quantity" => ParameterType.Quantity,
        "reference" => ParameterType.Reference,
        "uri" => ParameterType.Uri,
        _ => throw Bad(number, "has a type that is not token, string, date, number, quantity, reference or uri."),
    };

    private static ArgumentException Bad(int number, string problem) =>
        new($"Mapping {number}: the mapping {problem}");

    [GeneratedRegex(@"\A[A-Za-z_][A-Za-z0-9_]*\z")]
    private static partial Regex NamePattern();
}
