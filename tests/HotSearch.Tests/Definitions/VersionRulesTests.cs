using HotSearch.Definitions;

namespace HotSearch.Tests.Definitions;

public class VersionRulesTests
{
    private static bool Allows(FhirVersion v, string resource, string code, Modifier m)
    {
        var d = FhirDefinitions.For(v);
        return d.Rules.Allows(m, d.Find(resource, code) ?? throw new InvalidOperationException($"{resource}.{code} is not defined."));
    }

    // The version table.
    [Theory]
    [InlineData(FhirVersion.Stu3, "Patient", "identifier", Modifier.OfType, false)]
    [InlineData(FhirVersion.R4, "Patient", "identifier", Modifier.OfType, true)]
    [InlineData(FhirVersion.R5, "Patient", "identifier", Modifier.OfType, true)]
    [InlineData(FhirVersion.R4, "Patient", "gender", Modifier.OfType, false)]
    [InlineData(FhirVersion.R5, "Patient", "gender", Modifier.OfType, false)]
    [InlineData(FhirVersion.Stu3, "Observation", "subject", Modifier.Identifier, false)]
    [InlineData(FhirVersion.R4, "Observation", "subject", Modifier.Identifier, true)]
    [InlineData(FhirVersion.R5, "Observation", "subject", Modifier.Identifier, true)]
    [InlineData(FhirVersion.Stu3, "Observation", "subject", Modifier.Above, false)]
    [InlineData(FhirVersion.R4, "Observation", "subject", Modifier.Above, true)]
    [InlineData(FhirVersion.R5, "Observation", "subject", Modifier.Above, true)]
    [InlineData(FhirVersion.Stu3, "Observation", "subject", Modifier.Below, false)]
    [InlineData(FhirVersion.R4, "Observation", "subject", Modifier.Below, true)]
    [InlineData(FhirVersion.R5, "Observation", "subject", Modifier.Below, true)]
    [InlineData(FhirVersion.Stu3, "Observation", "code", Modifier.Above, true)]
    [InlineData(FhirVersion.Stu3, "Observation", "code", Modifier.Below, true)]
    [InlineData(FhirVersion.Stu3, "Observation", "code", Modifier.CodeText, false)]
    [InlineData(FhirVersion.R4, "Observation", "code", Modifier.CodeText, false)]
    [InlineData(FhirVersion.R5, "Observation", "code", Modifier.CodeText, true)]
    [InlineData(FhirVersion.Stu3, "Observation", "code", Modifier.TextAdvanced, false)]
    [InlineData(FhirVersion.R4, "Observation", "code", Modifier.TextAdvanced, false)]
    [InlineData(FhirVersion.R5, "Observation", "code", Modifier.TextAdvanced, true)]
    [InlineData(FhirVersion.R4, "Observation", "subject", Modifier.CodeText, false)]
    [InlineData(FhirVersion.R5, "Observation", "subject", Modifier.CodeText, true)]
    [InlineData(FhirVersion.R4, "Observation", "subject", Modifier.TextAdvanced, false)]
    [InlineData(FhirVersion.R5, "Observation", "subject", Modifier.TextAdvanced, true)]
    [InlineData(FhirVersion.R5, "Patient", "family", Modifier.CodeText, false)]
    [InlineData(FhirVersion.R5, "Patient", "family", Modifier.TextAdvanced, false)]
    [InlineData(FhirVersion.Stu3, "ValueSet", "url", Modifier.Contains, false)]
    [InlineData(FhirVersion.R4, "ValueSet", "url", Modifier.Contains, false)]
    [InlineData(FhirVersion.R5, "ValueSet", "url", Modifier.Contains, true)]
    [InlineData(FhirVersion.Stu3, "Observation", "subject", Modifier.NotIn, false)]
    [InlineData(FhirVersion.R4, "Observation", "subject", Modifier.NotIn, false)]
    [InlineData(FhirVersion.R5, "Observation", "subject", Modifier.NotIn, true)]
    [InlineData(FhirVersion.Stu3, "Observation", "subject", Modifier.Text, false)]
    [InlineData(FhirVersion.R4, "Observation", "subject", Modifier.Text, false)]
    [InlineData(FhirVersion.R5, "Observation", "subject", Modifier.Text, true)]
    [InlineData(FhirVersion.R4, "Observation", "code-value-quantity", Modifier.Missing, false)]
    public void Version_table(FhirVersion v, string resource, string code, Modifier m, bool expected) =>
        Assert.Equal(expected, Allows(v, resource, code, m));

    // The R4 table, repeated for STU3 and R5 where the version table does not change the cell.
    [Theory]
    // string
    [InlineData("Patient", "family", Modifier.Missing, true)]
    [InlineData("Patient", "family", Modifier.Exact, true)]
    [InlineData("Patient", "family", Modifier.Contains, true)]
    [InlineData("Patient", "family", Modifier.Text, true)]
    [InlineData("Patient", "family", Modifier.Not, false)]
    [InlineData("Patient", "family", Modifier.Above, false)]
    [InlineData("Patient", "family", Modifier.Below, false)]
    [InlineData("Patient", "family", Modifier.In, false)]
    [InlineData("Patient", "family", Modifier.NotIn, false)]
    [InlineData("Patient", "family", Modifier.OfType, false)]
    [InlineData("Patient", "family", Modifier.Identifier, false)]
    // token
    [InlineData("Patient", "gender", Modifier.Missing, true)]
    [InlineData("Patient", "gender", Modifier.Exact, false)]
    [InlineData("Patient", "gender", Modifier.Contains, false)]
    [InlineData("Patient", "gender", Modifier.Text, true)]
    [InlineData("Patient", "gender", Modifier.Not, true)]
    [InlineData("Patient", "gender", Modifier.Above, true)]
    [InlineData("Patient", "gender", Modifier.Below, true)]
    [InlineData("Patient", "gender", Modifier.In, true)]
    [InlineData("Patient", "gender", Modifier.NotIn, true)]
    [InlineData("Patient", "gender", Modifier.Identifier, false)]
    // reference
    [InlineData("Observation", "subject", Modifier.Missing, true)]
    [InlineData("Observation", "subject", Modifier.Exact, false)]
    [InlineData("Observation", "subject", Modifier.Contains, false)]
    [InlineData("Observation", "subject", Modifier.Not, false)]
    [InlineData("Observation", "subject", Modifier.In, false)]
    [InlineData("Observation", "subject", Modifier.OfType, false)]
    // uri
    [InlineData("ValueSet", "url", Modifier.Missing, true)]
    [InlineData("ValueSet", "url", Modifier.Exact, false)]
    [InlineData("ValueSet", "url", Modifier.Text, false)]
    [InlineData("ValueSet", "url", Modifier.Not, false)]
    [InlineData("ValueSet", "url", Modifier.Above, true)]
    [InlineData("ValueSet", "url", Modifier.Below, true)]
    [InlineData("ValueSet", "url", Modifier.In, false)]
    [InlineData("ValueSet", "url", Modifier.Identifier, false)]
    // number, date, quantity
    [InlineData("RiskAssessment", "probability", Modifier.Missing, true)]
    [InlineData("RiskAssessment", "probability", Modifier.Exact, false)]
    [InlineData("RiskAssessment", "probability", Modifier.Not, false)]
    [InlineData("Patient", "birthdate", Modifier.Missing, true)]
    [InlineData("Patient", "birthdate", Modifier.Exact, false)]
    [InlineData("Patient", "birthdate", Modifier.Not, false)]
    [InlineData("Observation", "value-quantity", Modifier.Missing, true)]
    [InlineData("Observation", "value-quantity", Modifier.Contains, false)]
    [InlineData("Observation", "value-quantity", Modifier.Not, false)]
    // composite
    [InlineData("Observation", "code-value-quantity", Modifier.Missing, false)]
    [InlineData("Observation", "code-value-quantity", Modifier.Exact, false)]
    [InlineData("Observation", "code-value-quantity", Modifier.Not, false)]
    public void Modifiers_by_type(string resource, string code, Modifier m, bool expected)
    {
        foreach (var v in Enum.GetValues<FhirVersion>())
        {
            Assert.Equal(expected, Allows(v, resource, code, m));
        }
    }

    [Theory]
    [InlineData(FhirVersion.R4, Modifier.Missing), InlineData(FhirVersion.R4, Modifier.Exact), InlineData(FhirVersion.R4, Modifier.Text)]
    [InlineData(FhirVersion.R5, Modifier.Missing), InlineData(FhirVersion.R5, Modifier.Exact), InlineData(FhirVersion.R5, Modifier.Text)]
    public void Special_parameters_take_no_modifier(FhirVersion v, Modifier m)
    {
        // In STU3 the official data has Location near as a token, so the special type is checked on R4 and R5.
        Assert.Equal(ParameterType.Special, FhirDefinitions.For(v).Find("Location", "near")!.Type);
        Assert.False(Allows(v, "Location", "near", m));
    }

    [Theory]
    [InlineData(FhirVersion.Stu3, "Patient", "identifier", Modifier.Missing, true)]
    [InlineData(FhirVersion.R4, "Patient", "identifier", Modifier.Identifier, false)]
    [InlineData(FhirVersion.R4, "Patient", "identifier", Modifier.Not, true)]
    [InlineData(FhirVersion.R4, "Patient", "organization", Modifier.OfType, false)]
    public void Identifier_parameters(FhirVersion v, string resource, string code, Modifier m, bool expected) =>
        Assert.Equal(expected, Allows(v, resource, code, m));

    [Fact]
    public void Of_type_needs_an_identifier_element_not_just_a_token()
    {
        var token = new ParameterDefinition("Patient", "x", ParameterType.Token, "", null, false, false, ["code"], [], [], []);
        var identifier = token with { ElementTypes = ["Identifier"] };
        var rules = VersionRules.For(FhirVersion.R4);
        Assert.False(rules.Allows(Modifier.OfType, token));
        Assert.True(rules.Allows(Modifier.OfType, identifier));
    }

    [Theory]
    [InlineData(ParameterType.Number, true), InlineData(ParameterType.Date, true), InlineData(ParameterType.Quantity, true)]
    [InlineData(ParameterType.String, false), InlineData(ParameterType.Token, false), InlineData(ParameterType.Reference, false)]
    [InlineData(ParameterType.Uri, false), InlineData(ParameterType.Composite, false), InlineData(ParameterType.Special, false)]
    public void Prefixes_apply_to_number_date_and_quantity(ParameterType type, bool expected)
    {
        foreach (var v in Enum.GetValues<FhirVersion>())
        {
            Assert.Equal(expected, VersionRules.For(v).AllowsPrefix(type));
        }
    }

    [Fact]
    public void Prefix_rule_agrees_with_the_official_R4_data()
    {
        // The official file does not list prefixes, so check the types the rule is for: these parameters take them.
        var d = FhirDefinitions.For(FhirVersion.R4);
        var byType = d.ResourceTypes.SelectMany(d.ParametersFor).DistinctBy(p => (p.Resource, p.Code))
            .Where(p => d.Rules.AllowsPrefix(p.Type)).Select(p => p.Type).Distinct().Order();
        Assert.Equal([ParameterType.Number, ParameterType.Date, ParameterType.Quantity], byType.Order());
    }

    [Theory]
    [InlineData("_id"), InlineData("_lastUpdated"), InlineData("_tag"), InlineData("_profile"), InlineData("_security")]
    [InlineData("_text"), InlineData("_content"), InlineData("_list"), InlineData("_has"), InlineData("_type")]
    [InlineData("_query"), InlineData("_filter"), InlineData("_sort"), InlineData("_count"), InlineData("_include")]
    [InlineData("_revinclude"), InlineData("_summary"), InlineData("_elements"), InlineData("_contained")]
    [InlineData("_containedType"), InlineData("_format"), InlineData("_pretty")]
    public void Every_version_has_the_common_underscore_parameters(string name)
    {
        foreach (var v in Enum.GetValues<FhirVersion>())
        {
            Assert.True(VersionRules.For(v).HasParameter(name), $"{v} {name}");
        }
    }

    [Theory]
    [InlineData("_source", false, true, true), InlineData("_total", false, true, true)]
    [InlineData("_in", false, false, true), InlineData("_language", false, false, true)]
    [InlineData("_maxresults", false, false, true), InlineData("_graph", false, false, true)]
    [InlineData("_score", false, false, true)]
    [InlineData("_Id", false, false, false), InlineData("_lastupdated", false, false, false)]
    [InlineData("_nothing", false, false, false), InlineData("id", false, false, false)]
    [InlineData("", false, false, false), InlineData("_", false, false, false)]
    public void Underscore_parameters_that_depend_on_the_version(string name, bool stu3, bool r4, bool r5)
    {
        Assert.Equal(stu3, VersionRules.For(FhirVersion.Stu3).HasParameter(name));
        Assert.Equal(r4, VersionRules.For(FhirVersion.R4).HasParameter(name));
        Assert.Equal(r5, VersionRules.For(FhirVersion.R5).HasParameter(name));
    }

    [Theory]
    [InlineData(FhirVersion.Stu3, "recurse", false), InlineData(FhirVersion.R4, "iterate", false), InlineData(FhirVersion.R5, "iterate", true)]
    public void Include_rules(FhirVersion v, string word, bool wildcard)
    {
        Assert.Equal(word, VersionRules.For(v).IterateWord);
        Assert.Equal(wildcard, VersionRules.For(v).AllowsFullIncludeWildcard);
    }

    [Fact]
    public void For_returns_one_instance_for_each_version()
    {
        Assert.Same(VersionRules.For(FhirVersion.R4), VersionRules.For(FhirVersion.R4));
        Assert.NotSame(VersionRules.For(FhirVersion.R4), VersionRules.For(FhirVersion.R5));
        Assert.Same(VersionRules.For(FhirVersion.R5), FhirDefinitions.For(FhirVersion.R5).Rules);
    }

    [Fact]
    public void For_rejects_an_unknown_version() =>
        Assert.Throws<ArgumentOutOfRangeException>(() => VersionRules.For((FhirVersion)99));

    [Fact]
    public void Allows_rejects_null() =>
        Assert.Throws<ArgumentNullException>(() => VersionRules.For(FhirVersion.R4).Allows(Modifier.Missing, null!));

    [Fact]
    public void HasParameter_rejects_null() =>
        Assert.Throws<ArgumentNullException>(() => VersionRules.For(FhirVersion.R4).HasParameter(null!));

    [Theory]
    [InlineData(FhirVersion.Stu3), InlineData(FhirVersion.R4), InlineData(FhirVersion.R5)]
    public void Hand_written_parameters_are_in_every_version(FhirVersion v)
    {
        var d = FhirDefinitions.For(v);
        foreach (var code in new[] { "_has", "_type", "_list", "_filter" })
        {
            var p = d.Find("Patient", code);
            Assert.NotNull(p);
            Assert.Equal(ParameterType.Special, p.Type);
            Assert.Equal("Resource", p.Resource);
        }
    }

    [Fact]
    public void Hand_written_parameters_do_not_replace_the_R5_ones()
    {
        var official = FhirDefinitions.For(FhirVersion.R5).Find("Patient", "_has")!;
        Assert.False(string.IsNullOrEmpty(official.Description));
    }
}
