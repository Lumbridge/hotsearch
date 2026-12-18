using System.Text.RegularExpressions;
using HotSearch.BigQuery.Sql;
using HotSearch.BigQuery.Writing;
using HotSearch.Definitions;

namespace HotSearch.BigQuery.Tests;

public class CoverageTests
{
    [Theory]
    [InlineData(FhirVersion.Stu3)]
    [InlineData(FhirVersion.R4)]
    [InlineData(FhirVersion.R5)]
    public void Every_parameter_gives_sql_that_uses_real_columns_or_a_listed_reason(FhirVersion version)
    {
        var layout = Layout.For(version);
        var listed = Coverage.ParametersWithoutSql(Coverage.PagePath, version);
        var found = new SortedSet<string>(StringComparer.Ordinal);
        foreach (var type in layout.ResourceTypes)
        {
            foreach (var parameter in FhirDefinitions.For(version).ParametersFor(type))
            {
                var result = Coverage.Write(version, type, parameter, Coverage.SampleValue(version, parameter));
                if (result.Sql is null)
                {
                    found.Add($"{type}.{parameter.Code}");
                    continue;
                }

                Assert.All(result.UsedColumns, c => Assert.True(
                    layout.Rows(c.Table).Any(r => r.FieldPath == c.FieldPath),
                    $"{type}.{parameter.Code} uses {c.Table}.{c.FieldPath}, which is not a column."));
            }
        }

        Assert.Equal(listed, found);
    }

    [Fact]
    public void Every_sql_example_on_the_page_is_what_the_translator_writes()
    {
        var examples = Coverage.Examples(Coverage.PagePath);
        Assert.NotEmpty(examples);
        foreach (var (query, shown) in examples)
        {
            var sql = (QueryLook.IsQuery(query) ? Sql.Query(query) : Sql.English(query, Coverage.ExampleOptions())).Sql;
            Assert.True(sql is not null, $"{query} has no SQL.");
            var written = sql!.Readable;
            var actual = shown.StartsWith("SELECT", StringComparison.Ordinal)
                ? written
                : written[(written.IndexOf("\nWHERE ", StringComparison.Ordinal) + 1)..];
            Assert.Equal(shown, actual);
        }
    }

    [Theory]
    [InlineData(FhirVersion.Stu3)]
    [InlineData(FhirVersion.R4)]
    [InlineData(FhirVersion.R5)]
    public void The_page_lists_each_parameter_once(FhirVersion version)
    {
        var names = Coverage.ParametersWithoutSql(Coverage.PagePath, version);
        Assert.NotEmpty(names);
        Assert.Equal(names.Distinct(StringComparer.Ordinal).Count(), names.Count);
    }
}

internal static class Coverage
{
    public static string PagePath => Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "../../../../../docs/bigquery-coverage.md"));

    /// <summary>The mapping file of the check tool. An English example may use its mapping.</summary>
    // Reads the check tool's file.
    public static string MappingPath => Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "../../../../../tools/HotSearch.BigQueryCheck/uk-core-mappings.json"));

    /// <summary>The options of an English example: the dataset of the page and the UK Core mapping.</summary>
    public static BigQueryOptions ExampleOptions() =>
        new() { Dataset = Sql.Dataset, Mappings = ColumnMappings.Parse(File.ReadAllText(MappingPath)) };

    /// <summary>
    /// The names in the tables of the page for a version: rows that start with <c>| `Type.code` |</c>. A row
    /// <c>| `*.code` |</c> stands for the parameter of every resource type that has it. R4's rows come before the
    /// heading <c>## STU3 parameters with no SQL</c>. STU3's rows come after it and R5's after
    /// <c>## R5 parameters with no SQL</c>. Sorted.
    /// </summary>
    public static IReadOnlyList<string> ParametersWithoutSql(string path, FhirVersion version)
    {
        var names = new List<string>();
        var definitions = FhirDefinitions.For(version);
        var section = FhirVersion.R4;
        foreach (var line in File.ReadLines(path))
        {
            if (line == "## STU3 parameters with no SQL")
            {
                section = FhirVersion.Stu3;
            }
            else if (line == "## R5 parameters with no SQL")
            {
                section = FhirVersion.R5;
            }

            if (section != version)
            {
                continue;
            }

            var match = Regex.Match(line, @"^\| `([A-Za-z]+|\*)\.([^`\s|]+)` \|");
            if (!match.Success)
            {
                continue;
            }

            var code = match.Groups[2].Value;
            if (match.Groups[1].Value == "*")
            {
                names.AddRange(Layout.For(version).ResourceTypes
                    .Where(type => definitions.Find(type, code) is not null)
                    .Select(type => $"{type}.{code}"));
            }
            else
            {
                names.Add(match.Groups[1].Value + "." + code);
            }
        }

        names.Sort(StringComparer.Ordinal);
        return names;
    }

    /// <summary>
    /// The SQL examples of the page. Each is a <c>sql</c> fence whose first line is <c>-- &lt;query&gt;</c>. The rest
    /// is the readable SQL. It is either the whole statement (it starts with SELECT) or from the WHERE line on.
    /// </summary>
    public static IReadOnlyList<(string Query, string Sql)> Examples(string path)
    {
        var examples = new List<(string, string)>();
        var lines = File.ReadAllLines(path);
        for (var i = 0; i < lines.Length; i++)
        {
            if (lines[i] != "```sql")
            {
                continue;
            }

            Assert.StartsWith("-- ", lines[i + 1], StringComparison.Ordinal);
            var end = Array.IndexOf(lines, "```", i + 1);
            examples.Add((lines[i + 1][3..], string.Join("\n", lines[(i + 2)..end])));
            i = end;
        }

        return examples;
    }

    /// <summary>One value that the writer accepts for the type of the parameter.</summary>
    public static SearchValue SampleValue(FhirVersion version, ParameterDefinition parameter) => parameter.Type switch
    {
        ParameterType.Token => TokenSample(parameter),
        ParameterType.Date => new OrderedValue(null, "2024-01-01"),
        ParameterType.Number => new OrderedValue(null, "5"),
        ParameterType.Quantity => new QuantityValue(null, "5", null, "mg"),
        ParameterType.Reference => ReferenceSample(parameter),
        ParameterType.String => new TextValue("smith"),
        ParameterType.Uri => new TextValue("http://example.org"),
        ParameterType.Composite => new CompositeValue([.. parameter.Components.Select(c => PartValue(version, parameter, c))]),
        _ => new TextValue("x"),
    };

    // A coded element takes system|code. A code, an id or a string has no system. A boolean takes true.
    private static TokenValue TokenSample(ParameterDefinition parameter)
    {
        string[] coded = ["CodeableConcept", "Coding", "Identifier", "ContactPoint"];
        var types = parameter.ElementTypes;
        if (types.Count == 0 || types.All(coded.Contains))
        {
            return new TokenValue("http://snomed.info/sct", "271649006");
        }

        return new TokenValue(null, types.Contains("boolean") ? "true" : "x");
    }

    // A reference to the first type that the parameter can refer to. A canonical or a uri is given as a URL.
    private static SearchValue ReferenceSample(ParameterDefinition parameter)
    {
        if (parameter.Targets.Count > 0)
        {
            return parameter.ElementTypes.Contains("Reference") || parameter.ElementTypes.Contains("Resource")
                ? new ReferenceValue(parameter.Targets.Contains("Patient") ? "Patient" : parameter.Targets[0], "1", null)
                : new UrlReferenceValue("http://example.org/" + parameter.Targets[0], null);
        }

        return parameter.ElementTypes.Contains("Reference") || parameter.ElementTypes.Contains("Resource")
            ? new ReferenceValue("Patient", "1", null)
            : new UrlReferenceValue("http://example.org/x", null);
    }

    // The sample of the parameter that a part names. A part with no parameter of its own gets a token.
    private static SearchValue PartValue(FhirVersion version, ParameterDefinition composite, CompositeComponent part) =>
        FhirDefinitions.For(version).Find(composite.Resource, part.Code) is { } definition
            ? SampleValue(version, definition)
            : new TokenValue("http://snomed.info/sct", "271649006");

    /// <summary>One criterion through the request writer.</summary>
    public static WriteResult Write(FhirVersion version, string type, ParameterDefinition parameter, SearchValue value)
    {
        var request = new SearchRequest(version, new TypeScope(type),
            [new ParameterCriterion([], parameter.Code, null, [value])], [], new ResultOptions());
        return new RequestWriter(Layout.For(version), new BigQueryOptions(), FixedClock.Default).Write(request);
    }
}
