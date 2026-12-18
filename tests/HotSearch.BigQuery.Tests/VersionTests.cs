using HotSearch.BigQuery.Writing;

namespace HotSearch.BigQuery.Tests;

// STU3 and R5 have layouts from the generator that made R4's (R249). What only R5 has gets no SQL (R250).
public class VersionTests
{
    private static BigQueryTranslation Query(FhirVersion version, string query) =>
        new BigQueryTranslator(version, new BigQueryOptions
        {
            Dataset = Sql.Dataset,
            Translator = new TranslatorOptions { Clock = FixedClock.Default },
        }).TranslateQuery(query);

    private static string Readable(FhirVersion version, string query)
    {
        var translation = Query(version, query);
        Assert.True(translation.Sql is not null, string.Join(" ", translation.Messages.Select(m => m.Text)));
        return translation.Sql!.Readable;
    }

    private static Message NotInSql(FhirVersion version, string query)
    {
        var translation = Query(version, query);
        Assert.Null(translation.Sql);
        return Assert.Single(translation.Messages, m => m.Code == BigQueryMessageCodes.NotInSql);
    }

    [Theory]
    [InlineData(FhirVersion.Stu3)]
    [InlineData(FhirVersion.R4)]
    [InlineData(FhirVersion.R5)]
    public void Every_version_loads(FhirVersion version)
    {
        var translator = new BigQueryTranslator(version);
        Assert.NotNull(translator);
        Assert.Same(Layout.For(version), Layout.For(version));
    }

    [Theory]
    [InlineData(FhirVersion.Stu3)]
    [InlineData(FhirVersion.R5)]
    public void Stu3_and_r5_write_sql(FhirVersion version) =>
        Assert.Contains("WHERE t.gender = 'male'", Readable(version, "Patient?gender=male"), StringComparison.Ordinal);

    [Fact]
    public void R5_codeable_reference()
    {
        var sql = Readable(FhirVersion.R5, "MedicationRequest?code=http://snomed.info/sct|123");
        Assert.Contains("UNNEST(t.medication.concept.coding)", sql, StringComparison.Ordinal);
    }

    // Check 5: the reference of a CodeableReference has the fields of a Reference to any type. It has resourceId and no
    // typed ids, even where the CodeableReference names its targets (R249). A search by id has no SQL there.
    [Fact]
    public void R5_codeable_reference_has_no_typed_ids()
    {
        NotInSql(FhirVersion.R5, "MedicationRequest?medication=Medication/1");
        var rows = Layout.For(FhirVersion.R5).Rows("MedicationRequest").Select(r => r.FieldPath).ToList();
        Assert.Contains("medication.reference.resourceId", rows);
        Assert.Contains("medication.reference.type", rows);
        Assert.DoesNotContain("medication.reference.medicationId", rows);
    }

    [Fact]
    public void R5_codeable_reference_is_searched_by_identifier()
    {
        var sql = Readable(FhirVersion.R5, "MedicationRequest?medication:identifier=http://example.org/meds|123");
        Assert.Contains("t.medication.reference.identifier", sql, StringComparison.Ordinal);
    }

    // Condition.evidence is a CodeableReference to any type. Its reference has only resourceId.
    [Fact]
    public void R5_codeable_reference_to_any_type_has_no_typed_ids()
    {
        NotInSql(FhirVersion.R5, "Condition?evidence-detail=Patient/1");
        var rows = Layout.For(FhirVersion.R5).Rows("Condition").Select(r => r.FieldPath).ToList();
        Assert.Contains("evidence.reference.resourceId", rows);
    }

    [Fact]
    public void R5_codeable_reference_is_a_struct_of_concept_and_reference()
    {
        var rows = Layout.For(FhirVersion.R5).Rows("MedicationRequest").ToDictionary(r => r.FieldPath, r => r.DataType);
        Assert.StartsWith("STRUCT<concept STRUCT<", rows["medication"], StringComparison.Ordinal);
        Assert.Contains(", reference STRUCT<", rows["medication"], StringComparison.Ordinal);
        Assert.Equal("STRING", rows["medication.reference.resourceId"]);
    }

    [Fact]
    public void R5_integer64_is_int64()
    {
        // integer64 is INT64 (R249). Check 5 confirms it.
        var rows = Layout.For(FhirVersion.R5).Rows("SubscriptionStatus").ToDictionary(r => r.FieldPath, r => r.DataType);
        Assert.Equal("INT64", rows["eventsSinceSubscriptionStart"]);
    }

    [Fact]
    public void Stu3_money_is_searched_as_a_quantity()
    {
        // STU3's Money has Quantity's fields and no currency (R249).
        var sql = Readable(FhirVersion.Stu3, "Account?balance=5||GBP");
        Assert.Contains("t.balance.value", sql, StringComparison.Ordinal);
        Assert.DoesNotContain("currency", sql, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("Condition?code:code-text=dia")]
    [InlineData("Condition?code:text-advanced=diabetes")]
    [InlineData("Observation?subject:above=Patient/1")]
    [InlineData("Observation?subject:below=Patient/1")]
    [InlineData("Patient?_in=Group/1")]
    public void R5_only_modifiers_have_no_sql(string query) =>
        NotInSql(FhirVersion.R5, query);

    [Fact]
    public void Iterate_has_no_sql_in_r5() =>
        NotInSql(FhirVersion.R5, "Observation?_include=Observation:subject&_include:iterate=Patient:general-practitioner");

    [Fact]
    public void In_says_why()
    {
        var error = NotInSql(FhirVersion.R5, "Patient?_in=Group/1");
        Assert.StartsWith("_in has no SQL.", error.Text, StringComparison.Ordinal);
        Assert.DoesNotContain("Group/1", error.Text, StringComparison.Ordinal);
    }

    // Filter-only names come from the R4 _filter page (R246).
    [Fact]
    public void A_filter_only_name_has_no_sql_in_r5() =>
        NotInSql(FhirVersion.R5, "DocumentReference?_filter=relatesTo[code eq replaces].target re DocumentReference/1");

    [Fact]
    public void A_filter_only_name_has_no_sql_in_stu3() =>
        NotInSql(FhirVersion.Stu3, "Group?_filter=characteristic[code eq snomed|263495000].value eq true");
}
