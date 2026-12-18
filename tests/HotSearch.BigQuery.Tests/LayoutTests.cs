using System.Text.RegularExpressions;
using HotSearch.Definitions;

namespace HotSearch.BigQuery.Tests;

public class LayoutTests
{
    [Theory]
    [InlineData(FhirVersion.Stu3, "stu3-columns.csv")]
    [InlineData(FhirVersion.R4, "r4-columns.csv")]
    [InlineData(FhirVersion.R5, "r5-columns.csv")]
    public void Generated_layout_matches_the_export_for_every_table(FhirVersion version, string fixture)
    {
        var definitions = FhirDefinitions.For(version);
        var expected = Fixture.Columns(fixture); // (Table, FieldPath, DataType) rows
        var differences = new List<string>();
        foreach (var table in expected.Select(r => r.Table).Distinct())
        {
            // Extension and contained columns depend on the data. Only core columns are compared.
            var core = definitions.RootElements(table).Append("commitTimestamp").ToHashSet(StringComparer.Ordinal);
            var export = expected
                .Where(r => r.Table == table && core.Contains(r.FieldPath.Split('.')[0]) && r.FieldPath != "contained")
                .Select(r => (r.FieldPath, r.DataType))
                .ToHashSet();
            var generated = Layout.For(version).Rows(table).ToHashSet();
            differences.AddRange(export.Except(generated).Order().Select(r => $"{table} export only: {r.FieldPath} {r.DataType}"));
            differences.AddRange(generated.Except(export).Order().Select(r => $"{table} layout only: {r.FieldPath} {r.DataType}"));
        }

        Assert.True(differences.Count == 0, $"{differences.Count} differences:\n" + string.Join("\n", differences));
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
    public void Every_where_narrows_its_paths_or_leaves_the_parameter_without_sql()
    {
        // A path from a where() part must carry the step condition or the one target. A path without them would match
        // more records than the FHIR search.
        var condition = new Regex(@"^\.where\(([a-z][A-Za-z]*) ?= ?'([^']*)'\)");
        var resolve = new Regex(@"^\.where\(resolve\(\) is ([A-Za-z]+)\)");
        var layout = Layout.For(FhirVersion.R4);
        var wider = new List<string>();
        var checkedParts = 0;
        foreach (var type in layout.ResourceTypes)
        foreach (var p in FhirDefinitions.For(FhirVersion.R4).ParametersFor(type))
        {
            if (p.Expression is not { } expression || layout.Parameter(type, p.Code)?.Paths is not { } paths)
            {
                continue;
            }

            foreach (var part in expression.Split(" | "))
            {
                var at = part.IndexOf(".where(", StringComparison.Ordinal);
                if (at < 0)
                {
                    continue;
                }

                // The element names before the where(), such as subject in Composition.subject.where(...).
                var names = part[..at].Split('.')[1..];
                var fromPart = paths
                    .Where(path => path.Steps.Select(s => s.Name).Take(names.Length).SequenceEqual(names))
                    .ToList();
                var c = condition.Match(part[at..]);
                var r = resolve.Match(part[at..]);
                var expected = c.Success ? new StepCondition(c.Groups[1].Value, c.Groups[2].Value) : null;
                var narrowed = fromPart.Count > 0 && fromPart.All(path => expected is not null
                    ? path.Steps[names.Length - 1].Where == expected
                    : r.Success && path.Targets.SequenceEqual([r.Groups[1].Value]));
                if (!narrowed)
                {
                    wider.Add($"{type}.{p.Code}");
                }

                checkedParts++;
            }
        }

        Assert.True(wider.Count == 0, "Wider than the FHIR search: " + string.Join(", ", wider));
        Assert.True(checkedParts > 50, $"{checkedParts} where() parts checked");
    }

    [Fact]
    public void Each_target_of_a_reference_path_has_its_typed_id()
    {
        // References, chains, _has and compartments compare <lowerCamel(target)>Id. Each must be a field of the column.
        var layout = Layout.For(FhirVersion.R4);
        var missing = new List<string>();
        var checkedTargets = 0;
        foreach (var type in layout.ResourceTypes)
        foreach (var p in FhirDefinitions.For(FhirVersion.R4).ParametersFor(type))
        foreach (var path in layout.Parameter(type, p.Code)?.Paths ?? [])
        {
            if (path.Type != "Reference")
            {
                continue;
            }

            // :missing on a narrowed path also reads the absolute URL in reference.
            var fields = string.Join('.', path.Steps.Select(s => s.Name));
            if (layout.Shape(type, fields + ".reference") is null)
            {
                missing.Add($"{type}.{p.Code} reference");
            }

            var ids = layout.TypedIds(type, fields);
            foreach (var target in path.Targets)
            {
                checkedTargets++;
                if (!ids.Contains(char.ToLowerInvariant(target[0]) + target[1..] + "Id"))
                {
                    missing.Add($"{type}.{p.Code} {target}");
                }
            }
        }

        Assert.True(missing.Count == 0, "No field: " + string.Join(", ", missing));
        Assert.True(checkedTargets > 500, $"{checkedTargets} targets checked");
    }

    [Fact]
    public void A_component_path_is_below_the_element_of_its_composite()
    {
        var layout = Layout.For(FhirVersion.R4);
        var component = layout.Parameter("Observation", "component-code-value-quantity")!;
        Assert.Equal([new ColumnStep("component", true, null)], Assert.Single(component.Paths!).Steps);
        var parts = Assert.Single(component.Components);
        Assert.Equal(["component-code", "component-value-quantity"], parts.Select(p => p.Code));
        Assert.Equal(["code"], Assert.Single(parts[0].Paths!).Steps.Select(s => s.Name));
        Assert.Equal("CodeableConcept", parts[0].Paths![0].Type);
        Assert.Equal(["value", "quantity"], Assert.Single(parts[1].Paths!).Steps.Select(s => s.Name));
        Assert.Equal("Quantity", parts[1].Paths![0].Type);

        // Observation | Observation.component: the same parts below each element.
        var combo = layout.Parameter("Observation", "combo-code-value-quantity")!;
        Assert.Equal([[], ["component"]], combo.Paths!.Select(p => p.Steps.Select(s => s.Name).ToArray()));
        Assert.Equal(2, combo.Components.Count);
        Assert.All(combo.Components, c => Assert.Equal(["value", "quantity"], Assert.Single(c[1].Paths!).Steps.Select(s => s.Name)));

        // Other parameters have no components.
        Assert.Empty(layout.Parameter("Observation", "code")!.Components);
    }

    [Fact]
    public void Every_component_path_of_a_composite_has_its_columns_in_the_export()
    {
        // A part is written on its composite's element. Its columns are that element's path and the component's path.
        var layout = Layout.For(FhirVersion.R4);
        var columns = Fixture.Columns("r4-columns.csv").Select(r => (r.Table, r.FieldPath)).ToHashSet();
        var missing = new List<string>();
        var unresolved = new List<string>();
        var checkedPaths = 0;
        foreach (var type in layout.ResourceTypes)
        foreach (var p in FhirDefinitions.For(FhirVersion.R4).ParametersFor(type).Where(p => p.Type == ParameterType.Composite))
        {
            var parameter = layout.Parameter(type, p.Code)!;
            var bases = parameter.Paths!;
            Assert.Equal(bases.Count, parameter.Components.Count);
            for (var i = 0; i < bases.Count; i++)
            {
                Assert.Equal(p.Components.Select(c => c.Code), parameter.Components[i].Select(c => c.Code));
                foreach (var component in parameter.Components[i])
                {
                    if (component.Paths is null)
                    {
                        unresolved.Add($"{type}.{p.Code} {component.Code}: {component.Unresolved}");
                        continue;
                    }

                    foreach (var path in component.Paths)
                    {
                        checkedPaths++;
                        var steps = bases[i].Steps.Concat(path.Steps).ToList();
                        var fields = new List<string>();
                        for (var j = 0; j < steps.Count; j++)
                        {
                            var field = string.Join('.', steps.Take(j + 1).Select(s => s.Name));
                            fields.Add(field);
                            if (steps[j].Where is { } where)
                            {
                                fields.Add(field + "." + where.Path);
                            }
                        }

                        var end = string.Join('.', steps.Select(s => s.Name));
                        fields.AddRange(path.Targets.Select(t => end + "." + char.ToLowerInvariant(t[0]) + t[1..] + "Id"));
                        missing.AddRange(fields.Where(f => !columns.Contains((type, f))).Select(f => $"{type}.{p.Code} {f}"));
                    }
                }
            }
        }

        Assert.True(missing.Count == 0, "No column: " + string.Join(", ", missing));
        Assert.Equal(
            [
                "MolecularSequence.chromosome-variant-coordinate chromosome: %resource.referenceSeq.chromosome",
                "MolecularSequence.referenceseqid-variant-coordinate referenceseqid: %resource.referenceSeq.referenceSeqId",
            ],
            unresolved);
        Assert.True(checkedPaths > 150, $"{checkedPaths} component paths checked");
    }

    [Fact]
    public void A_resolve_on_a_reference_to_any_type_leaves_the_parameter_without_sql()
    {
        // Composition.subject.where(resolve() is Patient). Composition.subject can refer to any type. Its column has
        // resourceId and no patientId. The SQL cannot tell a Patient subject from any other.
        var layout = Layout.For(FhirVersion.R4);
        var patient = layout.Parameter("Composition", "patient")!;
        Assert.Null(patient.Paths);
        Assert.Equal("Composition.subject.where(resolve() is Patient)", patient.Unresolved);
        Assert.Equal("STRING", layout.Shape("Composition", "subject.resourceId")!.BigQueryType);

        // The subject parameter itself has no where(). Its path has no targets.
        Assert.Empty(Assert.Single(layout.Parameter("Composition", "subject")!.Paths!).Targets);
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
    public void Each_version_has_its_own_layout()
    {
        Assert.Same(Layout.For(FhirVersion.R4), Layout.For(FhirVersion.R4));
        Assert.Equal(FhirVersion.Stu3, Layout.For(FhirVersion.Stu3).Version);
        Assert.Equal(FhirVersion.R5, Layout.For(FhirVersion.R5).Version);
    }
}
