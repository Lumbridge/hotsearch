using HotSearch.Demo.Tool;

namespace HotSearch.Demo.Tests;

public class ToolTests
{
    private static readonly SearchQuery Query = new("Patient?name=O'Brien", "Patient?name=O%27Brien", "Patient/_search", "name=O'Brien");

    [Theory]
    [InlineData("Patient?name=Smith", Direction.ToEnglish)]
    [InlineData("  Patient?name=Smith Jones ", Direction.ToEnglish)]
    [InlineData("https://example.org/fhir/Patient?name=Smith", Direction.ToEnglish)]
    [InlineData("http://example.org/Patient", Direction.ToEnglish)]
    [InlineData("GET [base]/Patient?name=Smith", Direction.ToEnglish)]
    [InlineData("POST Patient/_search", Direction.ToEnglish)]
    [InlineData("[base]/Patient", Direction.ToEnglish)]
    [InlineData("/Patient?name=Smith", Direction.ToEnglish)]
    [InlineData("name=Smith", Direction.ToEnglish)]
    [InlineData("Patient/123/Observation", Direction.ToEnglish)]
    [InlineData("Patient/_search", Direction.ToEnglish)]
    [InlineData("patients/123", Direction.ToQuery)]
    [InlineData("patients named Smith", Direction.ToQuery)]
    [InlineData("Patient", Direction.ToQuery)]
    [InlineData("patients with value = 5", Direction.ToQuery)]
    [InlineData("patients named \"a=b\"", Direction.ToQuery)]
    [InlineData("", Direction.ToQuery)]
    public void The_guess_follows_the_rule(string text, Direction expected) => Assert.Equal(expected, Guess.Of(text));

    [Theory]
    [InlineData("https://example.org/fhir/", "https://example.org/fhir")]
    [InlineData("  http://localhost:8080/fhir  ", "http://localhost:8080/fhir")]
    [InlineData("https://example.org", "https://example.org")]
    [InlineData("https://example.org//", "https://example.org")]
    [InlineData("ftp://example.org", null)]
    [InlineData("example.org/fhir", null)]
    [InlineData("https://example.org/fhir?x=1", null)]
    [InlineData("https://example.org/fhir#x", null)]
    [InlineData("https://exa mple.org", null)]
    [InlineData("", null)]
    public void An_address_is_http_without_a_slash_at_the_end(string text, string? expected) =>
        Assert.Equal(expected, ServerAddress.Normalize(text));

    [Fact]
    public void An_address_with_a_password_is_not_kept()
    {
        Assert.Null(ServerAddress.Normalize("https://user:secret@example.org/fhir"));
        Assert.Contains("user name and password", ServerAddress.Problem("https://user:secret@example.org/fhir"), StringComparison.Ordinal);
        Assert.Contains("http:// or https://", ServerAddress.Problem("example.org"), StringComparison.Ordinal);
        Assert.Null(ServerAddress.Problem("https://example.org/fhir"));
    }

    [Theory]
    [InlineData("https://example.org/fhir", "example.org")]
    [InlineData("http://localhost:8080/fhir", "localhost:8080")]
    [InlineData("https://example.org:443/fhir", "example.org")]
    public void The_label_of_an_address_has_its_host_and_port(string address, string expected) =>
        Assert.Equal(expected, ServerAddress.Label(address));

    [Theory]
    [InlineData(FhirVersion.R4, null, "Patient", "Patient")]
    [InlineData(FhirVersion.R4, "Observation", "Patient", "Observation")]
    [InlineData(FhirVersion.R4, "Ingredient", "Patient", "Patient")]
    [InlineData(FhirVersion.R4, "Ingredient", null, null)]
    [InlineData(FhirVersion.R4, null, "Ingredient", null)]
    [InlineData(FhirVersion.R5, "Ingredient", "Patient", "Ingredient")]
    public void The_parameter_list_shows_a_type_of_the_version(FhirVersion version, string? chosen, string? searched, string? expected) =>
        Assert.Equal(expected, ParameterChoice.Shown(version, chosen, searched));

    [Fact]
    public void A_url_has_the_encoded_query() =>
        Assert.Equal("https://x.org/fhir/Patient?name=O%27Brien", Commands.Url("https://x.org/fhir", Query, post: false));

    [Fact]
    public void A_search_of_all_types_has_no_slash_before_the_question_mark() =>
        Assert.Equal(
            "https://x.org/fhir?_lastUpdated=ge2020",
            Commands.Url("https://x.org/fhir", new SearchQuery("?_lastUpdated=ge2020", "?_lastUpdated=ge2020", "_search", "_lastUpdated=ge2020"), post: false));

    [Fact]
    public void A_post_url_has_the_post_path() =>
        Assert.Equal("https://x.org/fhir/Patient/_search", Commands.Url("https://x.org/fhir", Query, post: true));

    [Fact]
    public void Curl_gets_json() =>
        Assert.Equal(
            "curl -H 'Accept: application/fhir+json' 'https://x.org/fhir/Patient?name=O%27Brien'",
            Commands.Curl("https://x.org/fhir", Query, post: false));

    [Fact]
    public void Curl_posts_the_form_body_without_a_single_quote() =>
        Assert.Equal(
            "curl -X POST -H 'Accept: application/fhir+json' -H 'Content-Type: application/x-www-form-urlencoded' "
            + "--data 'name=O%27Brien' 'https://x.org/fhir/Patient/_search'",
            Commands.Curl("https://x.org/fhir", Query, post: true));

    [Fact]
    public void Recent_is_newest_first_without_repeats_and_at_most_20()
    {
        var recent = new Recent();
        for (var i = 0; i < 25; i++)
        {
            recent.Add($"patients named P{i}", Direction.ToQuery);
        }

        recent.Add("  patients named P20 ", Direction.ToQuery);
        recent.Add("   ", Direction.ToQuery);

        Assert.Equal(Recent.Max, recent.Items.Count);
        Assert.Equal("patients named P20", recent.Items[0].Text);
        Assert.Equal("patients named P24", recent.Items[1].Text);
        Assert.Single(recent.Items, r => r.Text == "patients named P20");

        recent.Clear();
        Assert.Empty(recent.Items);
    }

    [Theory]
    [InlineData("patients named Smith", true, CopyKind.Url)]
    [InlineData("patients named Smith", false, CopyKind.Query)]
    [InlineData("Patient?name=Smith", true, CopyKind.English)]
    [InlineData("patients born after 01/02/1980", true, null)]
    [InlineData("pateints named Smith", true, null)]
    [InlineData("", true, null)]
    public void Ctrl_Enter_copies_what_the_new_result_shows_first(string text, bool hasAddress, CopyKind? expected)
    {
        var workbench = new Workbench(FixedClock.Default) { Text = text, Direction = Guess.Of(text) };

        Assert.Equal(expected, Copying.First(workbench.Direction, workbench.Form, workbench.Result, hasAddress));
    }

    [Fact]
    public void Ctrl_Enter_copies_the_sql_of_a_query_when_sql_is_chosen()
    {
        var workbench = new Workbench(FixedClock.Default) { Direction = Direction.ToEnglish, Form = QueryForm.Sql, Text = "Patient?name=Smith" };

        Assert.Equal(CopyKind.Query, Copying.First(workbench.Direction, workbench.Form, workbench.Result, false));
    }

    [Fact]
    public void Recent_keeps_the_direction()
    {
        var recent = new Recent();
        recent.Add("Patient?name=Smith", Direction.ToEnglish);

        Assert.Equal(new RecentText("Patient?name=Smith", Direction.ToEnglish), recent.Items[0]);
    }

    [Theory]
    [InlineData("Patient?name=Smith", Direction.ToEnglish, ReadAs.Guess)]
    [InlineData("Patient", Direction.ToEnglish, ReadAs.Query)]
    [InlineData("patients named Smith", Direction.ToQuery, ReadAs.Guess)]
    [InlineData("name=Smith", Direction.ToQuery, ReadAs.English)]
    public void The_read_as_choice_keeps_the_direction(string text, Direction direction, ReadAs expected)
    {
        var readAs = ReadAsChoice.For(text, direction);

        Assert.Equal(expected, readAs);
        Assert.Equal(direction, ReadAsChoice.DirectionOf(readAs, text));
    }

    [Theory]
    [InlineData(Direction.ToQuery, QueryForm.Readable, FhirVersion.R4, "FHIR query")]
    [InlineData(Direction.ToQuery, QueryForm.Post, FhirVersion.R5, "FHIR query · R5")]
    [InlineData(Direction.ToQuery, QueryForm.Sql, FhirVersion.Stu3, "BigQuery SQL · STU3")]
    [InlineData(Direction.ToEnglish, QueryForm.Readable, FhirVersion.R4, "In English")]
    [InlineData(Direction.ToEnglish, QueryForm.Sql, FhirVersion.R4, "BigQuery SQL")]
    public void The_caption_names_the_answer(Direction direction, QueryForm form, FhirVersion version, string expected) =>
        Assert.Equal(expected, Labels.Caption(direction, form, version));

    [Theory]
    [InlineData(FhirVersion.R4, QueryForm.Readable, null, false, false, "R4 · readable · no server")]
    [InlineData(FhirVersion.Stu3, QueryForm.Encoded, "example.org", true, false, "STU3 · encoded · example.org · Google check")]
    [InlineData(FhirVersion.R5, QueryForm.Post, null, false, false, "R5 · POST · no server")]
    [InlineData(FhirVersion.R4, QueryForm.Sql, null, false, true, "R4 · BigQuery SQL (needs a fix) · no server")]
    public void The_summary_shows_the_settings(FhirVersion version, QueryForm form, string? server, bool google, bool problem, string expected) =>
        Assert.Equal(expected, Labels.Summary(version, form, false, server, google, problem));

    [Theory]
    [InlineData(QueryForm.Readable, false, "R4 · readable and BigQuery SQL · no server")]
    [InlineData(QueryForm.Post, true, "R4 · POST and BigQuery SQL (needs a fix) · no server")]
    [InlineData(QueryForm.Sql, false, "R4 · BigQuery SQL · no server")]
    public void The_summary_names_both_answers(QueryForm form, bool problem, string expected) =>
        Assert.Equal(expected, Labels.Summary(FhirVersion.R4, form, true, null, false, problem));
}
