using System.Diagnostics;
using HotSearch.Definitions;
using HotSearch.English;

namespace HotSearch.Tests.English;

public class LinkResolverTests
{
    private static readonly FhirDefinitions R4 = FhirDefinitions.For(FhirVersion.R4);

    // A choice as text: the code, "reverse" for the reverse direction, and what was left out.
    private static string[] Show(string from, string to, FhirDefinitions? d = null) =>
        [.. LinkResolver.Resolve(d ?? R4, from, to).Select(c => $"{(c.Reverse ? "reverse " : "")}{c.Parameter.Code} [{string.Join(", ", c.LeftOut.Select(p => p.Code))}]")];

    [Fact] public void Observation_to_patient_is_patient() =>
        Assert.Equal(["patient [focus, performer]"], Show("Observation", "Patient"));

    [Fact] public void Observation_to_practitioner_is_performer() =>
        Assert.Equal(["performer [focus]"], Show("Observation", "Practitioner"));

    [Fact] public void Task_to_practitioner_is_owner_and_requester() =>
        Assert.Equal(["owner [based-on, focus, subject]", "requester [based-on, focus, subject]"], Show("Task", "Practitioner"));

    [Fact] public void Encounter_and_condition_link_both_ways() =>
        Assert.Equal(
            ["diagnosis []", "reason-reference []", "reverse encounter [evidence-detail]"],
            Show("Encounter", "Condition"));

    [Fact] public void Condition_to_encounter_starts_with_its_own_direction() =>
        Assert.Equal(
            ["encounter [evidence-detail]", "reverse diagnosis []", "reverse reason-reference []"],
            Show("Condition", "Encounter"));

    [Fact] public void Only_any_target_links_are_all_candidates() =>
        Assert.Equal(["entity []", "reverse focus []"], Show("AuditEvent", "Observation"));

    [Fact] public void Observation_to_audit_event_has_both_any_target_links() =>
        Assert.Equal(["focus []", "reverse entity []"], Show("Observation", "AuditEvent"));

    [Fact] public void Observation_to_observation_links_both_ways() =>
        Assert.Equal(
            ["derived-from [focus]", "has-member [focus]", "reverse derived-from [focus]", "reverse has-member [focus]"],
            Show("Observation", "Observation"));

    [Fact] public void Patient_to_patient_links_both_ways() =>
        Assert.Equal(["link []", "reverse link []"], Show("Patient", "Patient"));

    [Fact] public void Patient_to_practitioner_is_general_practitioner() =>
        Assert.Equal(["general-practitioner []"], Show("Patient", "Practitioner"));

    [Fact] public void Practitioner_to_patient_is_the_reverse_of_general_practitioner() =>
        Assert.Equal(["reverse general-practitioner []"], Show("Practitioner", "Patient"));

    [Fact] public void An_any_target_link_in_the_other_direction_is_left_out_of_the_only_choice()
    {
        // R51: the report of an observation is result, and Observation focus is not a second reading.
        var choices = LinkResolver.Resolve(R4, "DiagnosticReport", "Observation");
        var choice = Assert.Single(choices);
        Assert.Equal("result", choice.Parameter.Code);
        Assert.False(choice.Reverse);
        Assert.Contains(choice.LeftOut, p => p.Resource == "Observation" && p.Code == "focus");
    }

    [Fact] public void An_any_target_link_in_the_other_direction_is_left_out_the_other_way_too()
    {
        var choice = Assert.Single(LinkResolver.Resolve(R4, "Observation", "DiagnosticReport"));
        Assert.Equal("result", choice.Parameter.Code);
        Assert.True(choice.Reverse);
        Assert.Contains(choice.LeftOut, p => p.Resource == "Observation" && p.Code == "focus");
    }

    [Fact] public void Unknown_types_have_no_links()
    {
        Assert.Empty(LinkResolver.Resolve(R4, "Nothing", "Patient"));
        Assert.Empty(LinkResolver.Resolve(R4, "Patient", "Nothing"));
        Assert.Empty(LinkResolver.AllLinks(R4, "Patient", "Nothing"));
    }

    [Fact] public void Types_with_no_link_give_nothing() => Assert.Empty(Show("Patient", "ValueSet"));

    [Fact] public void Null_arguments_throw()
    {
        Assert.Throws<ArgumentNullException>(() => LinkResolver.Resolve(null!, "Patient", "Observation"));
        Assert.Throws<ArgumentNullException>(() => LinkResolver.Resolve(R4, null!, "Observation"));
        Assert.Throws<ArgumentNullException>(() => LinkResolver.Resolve(R4, "Patient", null!));
        Assert.Throws<ArgumentNullException>(() => LinkResolver.AllLinks(null!, "Patient", "Observation"));
        Assert.Throws<ArgumentNullException>(() => LinkResolver.AllLinks(R4, null!, "Observation"));
        Assert.Throws<ArgumentNullException>(() => LinkResolver.AllLinks(R4, "Patient", null!));
    }

    [Fact] public void All_links_include_any_target_links_in_both_directions() =>
        Assert.Equal(
            ["Observation.focus", "Observation.patient", "Observation.performer", "Observation.subject"],
            LinkResolver.AllLinks(R4, "Observation", "Patient").Select(c => $"{c.Parameter.Resource}.{c.Parameter.Code}").Order(StringComparer.Ordinal));

    [Fact] public void All_links_say_which_direction()
    {
        var links = LinkResolver.AllLinks(R4, "Encounter", "Condition");
        Assert.Equal(["diagnosis", "reason-reference"], links.Where(c => !c.Reverse && !c.Parameter.AnyTarget).Select(c => c.Parameter.Code));
        Assert.Contains(links, c => c.Reverse && c.Parameter.Code == "encounter");
        Assert.Contains(links, c => c.Reverse && c.Parameter.Code == "evidence-detail");
        Assert.All(links, c => Assert.Empty(c.LeftOut));
    }

    [Fact] public void Extra_parameters_are_seen()
    {
        ParameterDefinition Extra(string resource, string code, string target) =>
            new(resource, code, ParameterType.Reference, "An extra link.", $"{resource}.{code}", false, false, [], [], [target], []);

        var extended = R4.WithParameters([Extra("Patient", "extra-observation", "Observation")]);
        Assert.Equal(["patient [focus, performer]", "reverse extra-observation []"], Show("Observation", "Patient", extended));
        Assert.Equal(["patient [focus, performer]"], Show("Observation", "Patient", R4));

        var named = R4.WithParameters([Extra("Patient", "observation", "Observation")]);
        Assert.Equal(["patient [focus, performer]", "reverse observation []"], Show("Observation", "Patient", named));

        var linked = R4.WithParameters([Extra("Patient", "extra", "ValueSet")]);
        Assert.Equal(["extra []"], Show("Patient", "ValueSet", linked));
        Assert.Empty(Show("Patient", "ValueSet", R4));
    }

    private static ParameterDefinition OnPatient(string code, string? expression, params string[] targets) =>
        new("Patient", code, ParameterType.Reference, "An extra link.", expression, false, false, [], [], targets, []);

    [Fact] public void A_parameter_named_after_the_type_wins_with_hyphens_and_case_ignored()
    {
        var d = R4.WithParameters(
        [
            OnPatient("other", "Patient.a", "ValueSet"),
            OnPatient("valueset", "Patient.b", "ValueSet"),
            OnPatient("code-system", "Patient.c", "CodeSystem"),
            OnPatient("a", "Patient.d", "CodeSystem"),
        ]);
        Assert.Equal(["valueset [other]"], Show("Patient", "ValueSet", d));
        Assert.Equal(["code-system [a]"], Show("Patient", "CodeSystem", d));
    }

    [Fact] public void Parameters_that_read_the_same_element_count_as_one()
    {
        var d = R4.WithParameters(
        [
            OnPatient("b-wide", "Patient.thing", "ValueSet", "Group", "Device"),
            OnPatient("a-wide", "Patient.thing.where(resolve() is ValueSet)", "ValueSet", "Group"),
            OnPatient("narrow", "Patient.thing.as(Reference)", "ValueSet"),
            OnPatient("different", "Patient.different", "ValueSet"),
        ]);
        Assert.Equal(["different []", "narrow []"], Show("Patient", "ValueSet", d));
    }

    [Fact] public void Same_element_ties_take_the_fewest_targets_then_the_first_code()
    {
        var d = R4.WithParameters(
        [
            OnPatient("b", "Patient.thing", "ValueSet", "Group"),
            OnPatient("a", "Patient.thing", "ValueSet", "Group"),
            OnPatient("c", "Patient.thing", "ValueSet", "Group", "Device"),
        ]);
        Assert.Equal(["a []"], Show("Patient", "ValueSet", d));
    }

    [Fact] public void Parameters_without_an_expression_are_never_the_same_element()
    {
        var d = R4.WithParameters([OnPatient("a", null, "ValueSet"), OnPatient("b", null, "ValueSet")]);
        Assert.Equal(["a []", "b []"], Show("Patient", "ValueSet", d));
    }

    [Fact] public void Left_out_links_do_not_include_the_other_readings_or_their_same_element()
    {
        var d = R4.WithParameters(
        [
            OnPatient("a", "Patient.x", "ValueSet"),
            OnPatient("a-same", "Patient.x", "ValueSet", "Group"),
            OnPatient("b", "Patient.y", "ValueSet"),
        ]);
        Assert.Equal(["a []", "b []"], Show("Patient", "ValueSet", d));
    }

    [Theory]
    [InlineData("Observation.subject.where(resolve() is Patient)", "Observation.subject")]
    [InlineData("Observation.subject.where(resolve() is Patient or resolve() is Group)", "Observation.subject")]
    [InlineData("Observation.subject", "Observation.subject")]
    [InlineData("(Observation.value as Reference)", "Observation.value")]
    [InlineData("Observation.value as Reference", "Observation.value")]
    [InlineData("Observation.value.as(Reference)", "Observation.value")]
    [InlineData("Observation.value.ofType(Reference)", "Observation.value")]
    [InlineData("(ConceptMap.source as uri)", "ConceptMap.source as uri")]
    [InlineData("(ConceptMap.source as canonical)", "ConceptMap.source as canonical")]
    [InlineData("Library.relatedArtifact.where(type='composed-of').resource", "Library.relatedArtifact.where(type='composed-of').resource")]
    [InlineData("Observation.x.where(a = ')' or b[0].where(c))", "Observation.x.where(a = ')' or b[0].where(c))")]
    [InlineData("B.y | A.x.where(resolve() is Patient)", "A.x | B.y")]
    public void Expressions_are_reduced_to_the_element(string expression, string expected) =>
        Assert.Equal(expected, LinkResolver.ElementOf(expression));

    [Fact] public void Different_filters_are_different_elements()
    {
        Assert.NotEqual(
            LinkResolver.ElementOf("Library.relatedArtifact.where(type='composed-of').resource"),
            LinkResolver.ElementOf("Library.relatedArtifact.where(type='depends-on').resource"));
        Assert.NotEqual(LinkResolver.ElementOf("(ConceptMap.source as uri)"), LinkResolver.ElementOf("(ConceptMap.source as canonical)"));
    }

    private static readonly string[] GroupTypes =
    [
        "CarePlan", "CareTeam", "ClinicalImpression", "Composition", "Condition", "DeviceRequest", "DiagnosticReport",
        "DocumentManifest", "DocumentReference", "Encounter", "Flag", "Goal", "ImagingStudy", "List", "MedicationAdministration",
        "MedicationDispense", "MedicationRequest", "MedicationStatement", "Observation", "Procedure", "RiskAssessment", "ServiceRequest",
    ];

    [Fact] public void Patient_does_not_link_to_a_group()
    {
        foreach (var type in GroupTypes)
        {
            Assert.DoesNotContain(LinkResolver.Resolve(R4, type, "Group"), c => c.Parameter.Code == "patient");
            Assert.DoesNotContain(LinkResolver.Resolve(R4, "Group", type), c => c.Parameter.Code == "patient");
            Assert.DoesNotContain(LinkResolver.AllLinks(R4, type, "Group"), c => c.Parameter.Code == "patient");
            Assert.DoesNotContain(LinkResolver.AllLinks(R4, "Group", type), c => c.Parameter.Code == "patient");
            Assert.Contains(LinkResolver.Resolve(R4, type, "Group"), c => c.Parameter.Code == "subject" && !c.Reverse);
        }
    }

    [Fact] public void Observation_to_group_is_subject() =>
        Assert.Equal("subject", Assert.Single(LinkResolver.Resolve(R4, "Observation", "Group"), c => !c.Reverse).Parameter.Code);

    [Fact] public void A_library_has_a_link_for_each_relation()
    {
        var forward = LinkResolver.Resolve(R4, "Library", "Library").Where(c => !c.Reverse).Select(c => c.Parameter.Code);
        Assert.Equal(["composed-of", "depends-on", "derived-from", "predecessor", "successor"], forward.Where(c => c is "composed-of" or "depends-on" or "derived-from" or "predecessor" or "successor").Order(StringComparer.Ordinal));
        var choice = LinkResolver.Resolve(R4, "Library", "Library").First(c => c.Parameter.Code == "composed-of");
        Assert.DoesNotContain(choice.LeftOut, p => p.Code == "depends-on");
    }

    [Fact] public void Concept_map_source_and_target_link_to_a_value_set()
    {
        var codes = LinkResolver.Resolve(R4, "ConceptMap", "ValueSet").Where(c => !c.Reverse).Select(c => c.Parameter.Code);
        Assert.Contains("source", codes);
        Assert.Contains("target", codes);
    }

    [Fact] public void Custom_parameters_with_different_extension_filters_are_different_links()
    {
        var d = R4.WithParameters(
        [
            OnPatient("ext-a", "Patient.extension.where(url='A').value.as(Reference)", "ValueSet"),
            OnPatient("ext-b", "Patient.extension.where(url='B').value.as(Reference)", "ValueSet"),
        ]);
        Assert.Equal(["ext-a []", "ext-b []"], Show("Patient", "ValueSet", d));
    }

    [Fact] public void A_filter_names_the_types_a_link_reaches()
    {
        var d = R4.WithParameters(
        [
            OnPatient("one", "Patient.x.where(resolve() is Group)", "Group", "Device"),
            OnPatient("two", "Patient.x.where(resolve() is Group or resolve() is Device)", "Group", "Device", "Location"),
            OnPatient("part", "(Patient.y.where(resolve() is Group) | Patient.z)", "Group", "Device"),
        ]);
        // one and two read the same element, so the one with fewer targets stands for both.
        Assert.Equal(["one []", "part []", "reverse member []"], Show("Patient", "Group", d));
        Assert.Equal(["part []", "two []", "reverse patient []"], Show("Patient", "Device", d));
        Assert.DoesNotContain(Show("Patient", "Device", d), x => x.StartsWith("one", StringComparison.Ordinal));
        Assert.Empty(Show("Patient", "Location", d));
        Assert.Contains(LinkResolver.AllLinks(d, "Patient", "Device"), c => c.Parameter.Code == "part");
        Assert.DoesNotContain(LinkResolver.AllLinks(d, "Patient", "Location"), c => c.Parameter.Code == "one");
    }

    [Fact] public void Patient_to_practitioner_role_and_organization() 
    {
        Assert.Equal(["general-practitioner []"], Show("Patient", "PractitionerRole"));
        Assert.Equal(["organization [general-practitioner]"], Show("Patient", "Organization"));
    }

    [Theory]
    [InlineData(FhirVersion.Stu3)]
    [InlineData(FhirVersion.R4)]
    [InlineData(FhirVersion.R5)]
    public void No_listed_link_is_filtered_to_other_types(FhirVersion version)
    {
        var d = FhirDefinitions.For(version);
        foreach (var from in d.ResourceTypes)
        {
            foreach (var to in d.ResourceTypes)
            {
                foreach (var link in LinkResolver.AllLinks(d, from, to).Concat(LinkResolver.Resolve(d, from, to)))
                {
                    var target = link.Reverse ? from : to;
                    var named = System.Text.RegularExpressions.Regex.Matches(link.Parameter.Expression ?? "", @"resolve\(\) is (\w+)").Select(m => m.Groups[1].Value).ToList();
                    if (named.Count > 0 && !(link.Parameter.Expression ?? "").Contains('|', StringComparison.Ordinal))
                    {
                        Assert.True(named.Contains(target), $"{link.Parameter.Resource}.{link.Parameter.Code} {link.Parameter.Expression} linked to {target}");
                    }
                }
            }
        }
    }

    [Fact] public void The_order_is_stable()
    {
        var first = Show("Observation", "Observation");
        Assert.Equal(first, Show("Observation", "Observation"));
        Assert.Equal(first, Show("Observation", "Observation", R4.WithParameters([])));
        var d = FhirDefinitions.For(FhirVersion.R4);
        Assert.Same(LinkResolver.Resolve(d, "Task", "Practitioner"), LinkResolver.Resolve(d, "Task", "Practitioner"));
    }

    [Theory]
    [InlineData(FhirVersion.Stu3)]
    [InlineData(FhirVersion.R4)]
    [InlineData(FhirVersion.R5)]
    public void Every_pair_of_types_resolves_quickly(FhirVersion version)
    {
        var d = FhirDefinitions.For(version);
        var watch = Stopwatch.StartNew();
        var total = 0;
        foreach (var from in d.ResourceTypes)
        {
            foreach (var to in d.ResourceTypes)
            {
                var choices = LinkResolver.Resolve(d, from, to);
                total += choices.Count;
                Assert.Equal(choices.Count, choices.Select(c => (c.Parameter, c.Reverse)).Distinct().Count());
                Assert.True(choices.Select(c => c.Reverse).SequenceEqual(choices.Select(c => c.Reverse).Order()), $"{from} to {to}");
                Assert.All(choices, c => Assert.Contains(c.Parameter, LinkResolver.AllLinks(d, from, to).Select(l => l.Parameter)));
            }
        }

        Assert.True(total > 0);
        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(10), $"{version}: {watch.Elapsed}");
    }

    [Fact] public void Many_threads_get_the_same_answer()
    {
        var d = R4.WithParameters([]);
        var expected = Show("Observation", "Observation", R4);
        Parallel.For(0, 200, _ => Assert.Equal(expected, Show("Observation", "Observation", d)));
    }
}
