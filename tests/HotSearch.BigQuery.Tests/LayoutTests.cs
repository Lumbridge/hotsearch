using System.Text.RegularExpressions;
using HotSearch.Definitions;

namespace HotSearch.BigQuery.Tests;

public class LayoutTests
{
    [Fact]
    public void Generated_layout_matches_the_export_for_every_table()
    {
        var definitions = FhirDefinitions.For(FhirVersion.R4);
        var expected = Fixture.Columns("r4-columns.csv"); // (Table, FieldPath, DataType) rows
        foreach (var table in expected.Select(r => r.Table).Distinct())
        {
            // Extension and contained columns depend on the data. Only core columns are compared.
            var core = definitions.RootElements(table).Append("commitTimestamp").ToHashSet(StringComparer.Ordinal);
            Assert.Equal(
                expected.Where(r => r.Table == table && core.Contains(r.FieldPath.Split('.')[0]) && r.FieldPath != "contained")
                    .Select(r => (r.FieldPath, r.DataType)).Order(),
                Layout.For(FhirVersion.R4).Rows(table).Order());
        }
    }

    [Fact]
    public void A_reference_to_patients_becomes_the_typed_id()
    {
        var paths = Layout.For(FhirVersion.R4).Parameter("Observation", "patient")!.Paths!;
        var path = Assert.Single(paths);
        Assert.Equal(["subject"], path.Steps.Select(s => s.Name));
        Assert.Equal(["Patient"], path.Targets);
    }

    [Fact]
    public void A_where_that_is_not_understood_leaves_the_parameter_without_sql()
    {
        // The forms the generator understands. Anything else in a where() must leave the parameter unresolved.
        var understood = new Regex(@"\.where\((resolve\(\) is [A-Za-z]+|[a-z][A-Za-z]* ?= ?'[^']*')\)");
        var layout = Layout.For(FhirVersion.R4);
        foreach (var type in layout.ResourceTypes)
        foreach (var p in FhirDefinitions.For(FhirVersion.R4).ParametersFor(type))
        {
            if (p.Expression is { } expression && understood.Replace(expression, "").Contains(".where(", StringComparison.Ordinal))
            {
                Assert.Null(layout.Parameter(type, p.Code)?.Paths);
            }
        }
    }

    [Fact]
    public void A_where_on_a_child_becomes_a_condition_on_the_step()
    {
        // Patient.telecom.where(system='phone'). Without the condition the SQL would match every telecom.
        var path = Assert.Single(Layout.For(FhirVersion.R4).Parameter("Patient", "phone")!.Paths!);
        Assert.Equal([new ColumnStep("telecom", true, new StepCondition("system", "phone"))], path.Steps);
    }

    [Fact]
    public void A_reference_to_any_type_has_no_targets()
    {
        // Composition.subject.where(resolve() is Patient). Composition.subject can refer to any type. It has
        // resourceId and no patientId.
        var path = Assert.Single(Layout.For(FhirVersion.R4).Parameter("Composition", "patient")!.Paths!);
        Assert.Empty(path.Targets);
        Assert.Equal("STRING", Layout.For(FhirVersion.R4).Shape("Composition", "subject.resourceId")!.BigQueryType);
    }

    [Fact]
    public void A_test_or_an_indexer_has_no_columns()
    {
        var layout = Layout.For(FhirVersion.R4);
        Assert.Equal("Patient.deceased.exists() and Patient.deceased != false", layout.Parameter("Patient", "deceased")!.Unresolved);
        Assert.Null(layout.Parameter("Bundle", "composition")!.Paths);
    }

    [Fact]
    public void Common_parameters_are_found_for_each_type()
    {
        var path = Assert.Single(Layout.For(FhirVersion.R4).Parameter("Observation", "_lastUpdated")!.Paths!);
        Assert.Equal(["meta", "lastUpdated"], path.Steps.Select(s => s.Name));
        Assert.Null(Layout.For(FhirVersion.R4).Parameter("Observation", "_content"));
    }

    [Fact]
    public void A_shape_has_the_bigquery_type_and_the_fhir_type()
    {
        var layout = Layout.For(FhirVersion.R4);
        Assert.Equal(new FieldShape("ARRAY<STRING>", "string", true), layout.Shape("Patient", "name.given"));
        Assert.Equal(new FieldShape("STRING", "date", false), layout.Shape("Patient", "birthDate"));
        Assert.Equal("Quantity", layout.Shape("Observation", "value.quantity")!.FhirType);
        Assert.Null(layout.Shape("Observation", "value")!.FhirType);
        Assert.Null(layout.Shape("Patient", "nickname"));
        Assert.Empty(layout.Rows("NotAType"));
    }

    [Fact]
    public void Compartments_name_their_parameters()
    {
        Assert.Equal(["subject", "performer"], Layout.For(FhirVersion.R4).CompartmentParameters("Patient", "Observation"));
        Assert.Empty(Layout.For(FhirVersion.R4).CompartmentParameters("Patient", "CodeSystem"));
    }

    [Fact]
    public void Only_r4_has_a_layout()
    {
        Assert.Same(Layout.For(FhirVersion.R4), Layout.For(FhirVersion.R4));
        Assert.Throws<NotSupportedException>(() => Layout.For(FhirVersion.Stu3));
        Assert.Throws<NotSupportedException>(() => Layout.For(FhirVersion.R5));
    }
}
