using HotSearch.BigQuery.Writing;

namespace HotSearch.BigQuery.Tests;

// A chain in _filter is a semi-join as in a search. A bracket on a chain step holds on the same target record. A
// filter-only name tests its bracket and the name after it on one element (R246).
public class FilterChainTests
{
    private const string Table = "`my-project.fhir_export.";

    private static string Where(string query)
    {
        var translation = Sql.Query(query);
        Assert.True(translation.Sql is not null, string.Join(" ", translation.Messages.Select(m => m.Text)));
        var readable = translation.Sql!.Readable;
        var start = readable.IndexOf("\nWHERE ", StringComparison.Ordinal);
        Assert.True(start >= 0, readable);
        return readable[(start + "\nWHERE ".Length)..];
    }

    private static Message NotInSql(string query)
    {
        var translation = Sql.Query(query);
        Assert.Null(translation.Sql);
        return Assert.Single(translation.Messages, m => m.Code == BigQueryMessageCodes.NotInSql);
    }

    private static int Count(string text, string part) => text.Split(part).Length - 1;

    [Fact]
    public void A_chain() =>
        Assert.Equal(Where("Observation?subject.name:contains=pet"), Where("Observation?_filter=subject.name co \"pet\""));

    // The chain cases of ReferenceTests give the same SQL through _filter.
    [Theory]
    [InlineData("Observation?performer.name=smith", "performer.name sw \"smith\"")]
    [InlineData("Observation?patient.general-practitioner.name=jones", "patient.general-practitioner.name sw \"jones\"")]
    [InlineData("ImagingStudy?endpoint.name=pacs", "endpoint.name sw \"pacs\"")]
    [InlineData("Observation?patient.birthdate:missing=true", "patient.birthdate pr false")]
    [InlineData("Observation?patient.organization.name=leeds", "patient.organization.name sw \"leeds\"")]
    [InlineData("Observation?subject.name=Smith", "subject.name sw \"Smith\"")]
    public void Every_chain_test_still_passes(string search, string filter)
    {
        var type = search[..search.IndexOf('?', StringComparison.Ordinal)];
        Assert.Equal(Where(search), Where($"{type}?_filter={filter}"));
    }

    [Fact]
    public void A_bracket_on_a_chain_step()
    {
        var where = Where("Observation?_filter=subject[gender eq female].name sw \"Jones\"");
        Assert.Equal(1, Count(where, Table));
        Assert.StartsWith($"t.subject.patientId IN (SELECT t2.id FROM {Table}Patient` AS t2 WHERE (LOWER(t2.gender) = LOWER('female') AND ", where, StringComparison.Ordinal);
        Assert.Contains("UNNEST(t2.name)", where, StringComparison.Ordinal);
        Assert.EndsWith("))", where, StringComparison.Ordinal);
    }

    [Fact]
    public void A_bracket_with_an_or_on_a_chain_step()
    {
        var where = Where("Observation?_filter=subject[gender eq female or birthdate gt 1980].name sw \"Jones\"");
        Assert.Equal(1, Count(where, Table));
        Assert.StartsWith($"t.subject.patientId IN (SELECT t2.id FROM {Table}Patient` AS t2 WHERE ((LOWER(t2.gender) = LOWER('female') OR ", where, StringComparison.Ordinal);
    }

    // Review Focus: the bracket and the name after it hold on the same relatesTo.
    [Fact]
    public void A_filter_only_name_tests_one_element()
    {
        var where = Where("DocumentReference?_filter=relatesTo[code eq replaces].target re DocumentReference/1");
        const string Exists = "EXISTS (SELECT 1 FROM UNNEST(t.relatesTo) AS c1 WHERE ";
        Assert.Equal(1, Count(where, Exists));
        Assert.Equal($"{Exists}LOWER(c1.code) = LOWER('replaces') AND c1.target.documentReferenceId = '1')", where);
    }

    [Fact]
    public void A_filter_only_name_on_group()
    {
        var where = Where("Group?_filter=characteristic[code eq snomed|263495000].value eq true");
        Assert.StartsWith("EXISTS (SELECT 1 FROM UNNEST(t.characteristic) AS c1 WHERE ", where, StringComparison.Ordinal);
        Assert.Equal(1, Count(where, "UNNEST(t.characteristic)"));
        Assert.Contains("c1.code.coding", where, StringComparison.Ordinal);
        Assert.Contains("c1.value.codeableConcept.coding", where, StringComparison.Ordinal);
    }

    [Fact]
    public void A_filter_only_name_under_not_keeps_its_element() =>
        Assert.Equal(
            "NOT IFNULL(EXISTS (SELECT 1 FROM UNNEST(t.relatesTo) AS c1 WHERE LOWER(c1.code) = LOWER('replaces') AND c1.target.documentReferenceId = '1'), FALSE)",
            Where("DocumentReference?_filter=not (relatesTo[code eq replaces].target re DocumentReference/1)"));

    [Fact]
    public void A_filter_only_name_with_no_parameter()
    {
        var error = NotInSql("Observation?_filter=related[type eq has-component].target re Observation/4");
        Assert.Contains("related[type].target", error.Text, StringComparison.Ordinal);
        Assert.DoesNotContain("has-component", error.Text, StringComparison.Ordinal);
        Assert.DoesNotContain("Observation/4", error.Text, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("ServiceRequest?_filter=event[status eq active].date gt 2024")]
    [InlineData("ServiceRequest?_filter=item[code eq x].status eq active")]
    public void Filter_only_names_of_service_request_have_no_sql(string query) =>
        Assert.StartsWith("_filter has no SQL for ", NotInSql(query).Text, StringComparison.Ordinal);

    [Fact]
    public void Pr_on_a_chain()
    {
        var where = Where("Observation?_filter=subject.name pr true");
        Assert.Equal(Where("Observation?subject.name:missing=false"), where);
        Assert.StartsWith($"(t.subject.patientId IN (SELECT t2.id FROM {Table}Patient` AS t2 WHERE ", where, StringComparison.Ordinal);
    }

    [Fact]
    public void A_deep_chain_built_in_code_does_not_overflow()
    {
        var steps = Enumerable.Repeat(new FilterPathStep("link", null), 10_000).Append(new FilterPathStep("gender", null));
        var test = new FilterTest([.. steps], FilterOperator.Pr, "true", false);
        var request = new SearchRequest(FhirVersion.R4, new TypeScope("Patient"), [new FilterCriterion(test)], [], new ResultOptions());
        var result = new RequestWriter(Layout.For(FhirVersion.R4), new BigQueryOptions(), FixedClock.Default).Write(request);
        Assert.Null(result.Sql);
        Assert.Contains(result.Messages, m => m.Code == BigQueryMessageCodes.NotInSql);
    }
}
