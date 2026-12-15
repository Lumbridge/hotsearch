using HotSearch.Definitions;

namespace HotSearch.Tests.Definitions;

public class FhirDefinitionsTests
{
    [Theory]
    [InlineData(FhirVersion.Stu3, 117), InlineData(FhirVersion.R4, 146), InlineData(FhirVersion.R5, 158)]
    public void Has_every_concrete_resource(FhirVersion v, int count) => Assert.Equal(count, FhirDefinitions.For(v).ResourceTypes.Count);

    [Fact] public void Subject_does_not_repeat_and_performer_does()
    {
        var d = FhirDefinitions.For(FhirVersion.R4);
        Assert.False(d.Find("Observation", "subject")!.Repeats);
        Assert.True(d.Find("Observation", "performer")!.Repeats);
    }

    [Fact] public void Reads_element_types_codes_and_any_targets()
    {
        var d = FhirDefinitions.For(FhirVersion.R4);
        Assert.Contains("Identifier", d.Find("Patient", "identifier")!.ElementTypes);
        Assert.Equal(["female", "male", "other", "unknown"], d.Find("Patient", "gender")!.Codes.Order());
        Assert.True(d.Find("Observation", "focus")!.AnyTarget);
        Assert.False(d.Find("Observation", "subject")!.AnyTarget);
    }

    // An expression such as Patient.deceased.exists() is true or false (R84).
    [Theory]
    [InlineData(FhirVersion.Stu3, "Patient"), InlineData(FhirVersion.R4, "Patient"), InlineData(FhirVersion.R5, "Patient"),
     InlineData(FhirVersion.R5, "Person"), InlineData(FhirVersion.R5, "Practitioner")]
    public void Deceased_is_boolean(FhirVersion v, string type)
    {
        var p = FhirDefinitions.For(v).Find(type, "deceased")!;
        Assert.Equal(["boolean"], p.ElementTypes);
        Assert.False(p.Repeats);
        Assert.Empty(p.Codes);
    }

    [Fact] public void Links_from_observation_to_patient() =>
        Assert.Equal(["focus", "patient", "performer", "subject"],
            FhirDefinitions.For(FhirVersion.R4).Links("Observation", "Patient").Select(p => p.Code).Order());

    [Fact] public void Composite_components_are_codes()
    {
        var p = FhirDefinitions.For(FhirVersion.R4).Find("Observation", "code-value-quantity")!;
        Assert.Equal(["code", "value-quantity"], p.Components.Select(c => c.Code));
    }

    [Fact] public void Procedure_is_in_the_patient_compartment() =>
        Assert.True(FhirDefinitions.For(FhirVersion.R4).IsInCompartment("Patient", "Procedure"));

    [Fact] public void Stu3_composite_components_are_codes()
    {
        var p = FhirDefinitions.For(FhirVersion.Stu3).Find("Observation", "code-value-quantity")!;
        Assert.Equal(["code", "value-quantity"], p.Components.Select(c => c.Code));
    }

    [Fact] public void Common_parameters_apply_by_base_type()
    {
        var d = FhirDefinitions.For(FhirVersion.R4);
        Assert.NotNull(d.Find("Bundle", "_id"));
        Assert.NotNull(d.Find("Patient", "_text"));
        Assert.Null(d.Find("Bundle", "_text"));
        Assert.Contains(d.ParametersFor("Patient"), p => p.Code == "_lastUpdated");
    }

    [Fact] public void Abstract_types_are_not_resource_types()
    {
        var types = FhirDefinitions.For(FhirVersion.R5).ResourceTypes;
        Assert.DoesNotContain("Resource", types);
        Assert.DoesNotContain("DomainResource", types);
        Assert.DoesNotContain("CanonicalResource", types);
        Assert.DoesNotContain("MetadataResource", types);
        Assert.NotNull(FhirDefinitions.For(FhirVersion.R5).Find("ValueSet", "url"));
    }

    [Fact] public void Root_elements_use_element_names() =>
        Assert.Contains("birthDate", FhirDefinitions.For(FhirVersion.R4).RootElements("Patient"));

    [Fact] public void Find_is_case_sensitive() =>
        Assert.Null(FhirDefinitions.For(FhirVersion.R4).Find("Patient", "BirthDate"));

    [Fact] public void With_parameters_adds_without_changing_the_original()
    {
        var d = FhirDefinitions.For(FhirVersion.R4);
        var extra = new ParameterDefinition("Patient", "shoe-size", ParameterType.Number, "Shoe size", null,
            false, false, [], [], [], []);
        var more = d.WithParameters([extra]);
        Assert.Same(extra, more.Find("Patient", "shoe-size"));
        Assert.Null(d.Find("Patient", "shoe-size"));
        Assert.Same(d, FhirDefinitions.For(FhirVersion.R4));
    }

    [Fact] public void Unknown_version_throws() =>
        Assert.Throws<ArgumentOutOfRangeException>(() => FhirDefinitions.For((FhirVersion)99));
}
