namespace HotSearch.Demo.Tests;

public class WorkbenchTests
{
    private static Workbench With(string text, Direction direction = Direction.ToQuery) =>
        new(FixedClock.Default) { Text = text, Direction = direction };

    [Theory]
    [InlineData("")]
    [InlineData("  \n ")]
    public void An_empty_text_is_not_an_error(string text)
    {
        foreach (var direction in Enum.GetValues<Direction>())
        {
            var result = With(text, direction).Result;

            Assert.Equal(ResultKind.Empty, result.Kind);
            Assert.Empty(result.Messages);
        }
    }

    [Fact]
    public void A_breakdown_needs_sql()
    {
        var bench = With("how many patients by gender");

        Assert.Equal(ResultKind.Failed, bench.Result.Kind);
        Assert.True(bench.NeedsSql);

        bench.Form = QueryForm.Sql;

        Assert.Equal(ResultKind.Done, bench.Result.Kind);
        Assert.False(bench.NeedsSql);
    }

    [Fact]
    public void A_text_without_a_breakdown_does_not_need_sql() => Assert.False(With("how many patients").NeedsSql);

    [Fact]
    public void English_gives_the_query()
    {
        var result = With("patients named Smith born after 1980").Result;

        Assert.Equal(ResultKind.Done, result.Kind);
        Assert.Equal("Patient?name=Smith&birthdate=gt1980", result.Query);
    }

    [Fact]
    public void The_result_follows_each_change()
    {
        var workbench = With("patients named Smith at most 500 in total");
        Assert.Equal(ResultKind.Failed, workbench.Result.Kind);

        workbench.Version = FhirVersion.R5;
        Assert.Equal("Patient?name=Smith&_maxresults=500", workbench.Result.Query);

        workbench.Text = "patients named Jones";
        Assert.Equal("Patient?name=Jones", workbench.Result.Query);
    }

    [Theory]
    [InlineData(QueryForm.Readable, "Condition?code=http://snomed.info/sct|44054006")]
    [InlineData(QueryForm.Encoded, "Condition?code=http%3A%2F%2Fsnomed.info%2Fsct%7C44054006")]
    [InlineData(QueryForm.Post, "POST Condition/_search\ncode=http%3A%2F%2Fsnomed.info%2Fsct%7C44054006")]
    public void A_query_has_three_forms(QueryForm form, string expected)
    {
        var workbench = With("conditions with code SNOMED 44054006");
        workbench.Form = form;

        Assert.Equal(expected, workbench.Result.Query);
    }

    [Fact]
    public void The_english_of_the_query_is_shown_only_when_it_says_something_else()
    {
        Assert.Equal("patients born on or before 1965-12-15", With("patients aged over 60").Result.English);
        Assert.Null(With("patients named Smith").Result.English);
        Assert.Null(With(" Patients named Smith ").Result.English);
    }

    [Fact]
    public void Text_with_several_meanings_gives_each_one()
    {
        var result = With("encounters with a condition").Result;

        Assert.Equal(ResultKind.Ambiguous, result.Kind);
        Assert.Null(result.Query);
        Assert.Equal(3, result.Readings.Count);
        Assert.Equal("encounters with a condition via diagnosis", result.Readings[0].English);
        Assert.Equal("Encounter?diagnosis:Condition._id:missing=false", result.Readings[0].Query);
    }

    [Fact]
    public void A_message_quotes_its_words_and_its_fix_is_the_whole_new_text()
    {
        var message = Assert.Single(With("pateints named Smith").Result.Messages);

        Assert.Equal(Severity.Error, message.Message.Severity);
        Assert.Equal("pateints", message.Quote);
        Assert.Equal(new Fix("patients", "patients named Smith"), Assert.Single(message.Fixes));
    }

    [Fact]
    public void A_fix_that_would_fail_is_not_offered()
    {
        var message = new Message(Severity.Error, "x", "x", 0, 8, ["patients", "nonsense"]);

        var fixes = With("pateints named Smith").FixesOf(message);

        Assert.Equal(["patients"], fixes.Select(f => f.Label));
    }

    [Theory]
    [InlineData(0, 0)]
    [InlineData(-1, 3)]
    [InlineData(15, 9)]
    [InlineData(99, 1)]
    public void A_message_with_no_place_in_the_text_has_no_quote_and_no_fix(int start, int length)
    {
        var message = new Message(Severity.Warning, "x", "x", start, length, ["patients"]);
        var workbench = With("patients named Smith");

        Assert.Empty(workbench.FixesOf(message));
        Assert.Equal("", workbench.QuoteOf(message));
    }

    [Fact]
    public void The_google_check_adds_messages_about_the_query()
    {
        var workbench = With("patients in list 42");
        Assert.False(workbench.Result.ServerChecked);

        workbench.CheckGoogle = true;

        Assert.True(workbench.Result.ServerChecked);
        Assert.Contains("_list", Assert.Single(workbench.Result.ServerMessages).Text, StringComparison.Ordinal);

        workbench.Text = "patients named Smith";
        Assert.True(workbench.Result.ServerChecked);
        Assert.Empty(workbench.Result.ServerMessages);
    }

    [Fact]
    public void The_google_check_knows_that_the_query_is_a_post()
    {
        var workbench = With("patients named Smith");
        workbench.CheckGoogle = true;
        workbench.Form = QueryForm.Post;

        Assert.NotEmpty(workbench.Result.ServerMessages);
    }

    [Fact]
    public void A_query_gives_the_english()
    {
        var result = With("Patient?_has:Observation:patient:code=http://loinc.org|8867-4", Direction.ToEnglish).Result;

        Assert.Equal(ResultKind.Done, result.Kind);
        Assert.Equal("patients with an observation with code LOINC 8867-4", result.English);
    }

    [Fact]
    public void A_query_with_an_error_says_why()
    {
        var result = With("Patiant?name=Smith", Direction.ToEnglish).Result;

        Assert.Equal(ResultKind.Failed, result.Kind);
        Assert.Equal("Patiant", Assert.Single(result.Messages).Quote);
    }

    [Fact]
    public void Turning_moves_the_result_to_the_other_side()
    {
        var workbench = With("patients named Smith");
        workbench.Form = QueryForm.Post;

        workbench.Turn();
        Assert.Equal((Direction.ToEnglish, "Patient?name=Smith"), (workbench.Direction, workbench.Text));

        workbench.Turn();
        Assert.Equal((Direction.ToQuery, "patients named Smith"), (workbench.Direction, workbench.Text));
    }

    [Fact]
    public void Turning_without_a_result_keeps_the_text()
    {
        var workbench = With("diabetic patients");

        workbench.Turn();

        Assert.Equal((Direction.ToQuery, "diabetic patients"), (workbench.Direction, workbench.Text));
    }

    [Fact]
    public void Changing_the_direction_by_hand_takes_the_result_along()
    {
        var workbench = With("patients named Smith");
        workbench.Face(Direction.ToEnglish);
        Assert.Equal("Patient?name=Smith", workbench.Text);

        workbench.Text = "not a query";
        workbench.Face(Direction.ToQuery);
        Assert.Equal((Direction.ToQuery, ""), (workbench.Direction, workbench.Text));
    }

    [Fact]
    public void A_text_that_is_too_long_is_an_error()
    {
        Assert.Equal(ResultKind.Done, With("patients named " + new string('a', 485)).Result.Kind);

        var result = With("patients named " + new string('a', 486)).Result;

        Assert.Equal(ResultKind.Failed, result.Kind);
        Assert.Equal(MessageCodes.TooLong, Assert.Single(result.Messages).Message.Code);
    }

    [Theory]
    [InlineData("patients named <b>x</b>")]
    [InlineData("patients named \"<script>alert(1)</script>\"")]
    [InlineData("&lt;patients")]
    public void Markup_is_kept_as_text(string text)
    {
        var result = With(text).Result;

        Assert.Equal(text, string.Concat(result.Marks.Select(m => m.Text)));
    }

    [Fact]
    public void The_server_check_uses_the_statement()
    {
        var workbench = With("patients with gender male");
        workbench.Server = Tool.ServerStatement.Read(ServerStatementTests.Statement).Profile;

        Assert.True(workbench.Result.ServerChecked);
        Assert.Contains(workbench.Result.ServerMessages, m => m.Text.Contains("gender", StringComparison.Ordinal));
    }

    [Fact]
    public void The_server_check_also_uses_google_when_it_is_on()
    {
        var google = With("patients in list 42");
        google.CheckGoogle = true;
        var both = With("patients in list 42");
        both.CheckGoogle = true;
        both.Server = Tool.ServerStatement.Read(ServerStatementTests.Statement).Profile;

        Assert.NotEmpty(google.Result.ServerMessages);
        Assert.All(google.Result.ServerMessages, m => Assert.Contains(m, both.Result.ServerMessages));
        Assert.Contains(both.Result.ServerMessages, m => m.Text.Contains("capability statement", StringComparison.Ordinal));
    }

    [Fact]
    public void A_statement_of_another_version_warns()
    {
        var workbench = With("patients named Smith");
        workbench.Version = FhirVersion.R5;
        workbench.Server = Tool.ServerStatement.Read(ServerStatementTests.Statement).Profile;

        Assert.Contains(workbench.Result.ServerMessages, m => m.Severity == Severity.Warning && m.Text.Contains("(R4)", StringComparison.Ordinal));
    }

    [Fact]
    public void A_result_has_the_query_and_its_type()
    {
        var result = With("patients named Smith").Result;

        Assert.Equal("Patient?name=Smith", result.Search!.Readable);
        Assert.Equal("Patient", result.ResourceType);
        Assert.Equal("Observation", With("Observation?patient=23", Direction.ToEnglish).Result.ResourceType);
        Assert.Equal("Patient", With("patients born after 01/02/1980").Result.ResourceType);
        Assert.Null(With("pateints named Smith").Result.ResourceType);
    }

    [Fact]
    public void A_search_in_a_record_has_the_type_it_finds()
    {
        Assert.Equal("Observation", With("Patient/123/Observation", Direction.ToEnglish).Result.ResourceType);
        Assert.Equal("Observation", With("observations in the record of patient 123").Result.ResourceType);
        Assert.Null(With("everything in the record of patient 123").Result.ResourceType);
    }

    [Fact]
    public void The_sql_form_shows_sql()
    {
        var bench = new Workbench { Form = QueryForm.Sql, Dataset = "my-project.fhir_export", Text = "how many patients" };
        Assert.Equal("SELECT COUNT(*) AS count\nFROM `my-project.fhir_export.Patient` AS t", bench.Result.Query);
    }

    [Fact]
    public void Stream_setting_reads_views()
    {
        var bench = new Workbench { Form = QueryForm.Sql, Dataset = "my-project.fhir_export", Text = "how many patients", Stream = true };
        Assert.Equal("SELECT COUNT(*) AS count\nFROM `my-project.fhir_export.PatientView` AS t", bench.Result.Query);
        bench.Stream = false;
        Assert.Equal("SELECT COUNT(*) AS count\nFROM `my-project.fhir_export.Patient` AS t", bench.Result.Query);
    }

    [Fact]
    public void A_bad_mapping_file_is_shown_not_thrown()
    {
        var bench = new Workbench { Form = QueryForm.Sql, MappingsJson = "[1]", Text = "how many patients" };
        Assert.NotNull(bench.SetupProblem);
        Assert.Null(bench.Result.Query);
    }

    [Fact]
    public void The_sql_form_without_a_dataset_has_bare_table_names()
    {
        var bench = new Workbench { Form = QueryForm.Sql, Text = "how many patients" };
        Assert.Null(bench.SetupProblem);
        Assert.Equal("SELECT COUNT(*) AS count\nFROM `Patient` AS t", bench.Result.Query);
    }

    [Fact]
    public void A_bad_dataset_is_shown_not_thrown()
    {
        var bench = new Workbench { Form = QueryForm.Sql, Dataset = "x`;DROP", Text = "how many patients" };
        Assert.NotNull(bench.SetupProblem);
        Assert.Equal(ResultKind.Failed, bench.Result.Kind);
        Assert.DoesNotContain("how many", bench.SetupProblem, StringComparison.Ordinal);
    }

    [Fact]
    public void Fixing_the_mapping_file_brings_the_sql_back()
    {
        var bench = new Workbench { Form = QueryForm.Sql, MappingsJson = "[1]", Text = "how many patients" };
        Assert.Null(bench.Result.Query);
        bench.MappingsJson = "";
        Assert.Null(bench.SetupProblem);
        Assert.NotNull(bench.Result.Query);
    }

    [Fact]
    public void A_bad_sql_setup_still_reads_a_query_in_english()
    {
        var bench = new Workbench(FixedClock.Default)
            { Form = QueryForm.Sql, MappingsJson = "[1]", Text = "Patient?name=Smith", Direction = Direction.ToEnglish };

        Assert.Equal(ResultKind.Done, bench.Result.Kind);
        Assert.Equal("patients named Smith", bench.Result.English);
        Assert.Null(bench.Result.Query);
        var message = Assert.Single(bench.Result.Messages, m => m.Message.Code == "no-sql");
        Assert.Equal((Severity.Warning, bench.SetupProblem), (message.Message.Severity, message.Message.Text));
    }

    [Fact]
    public void A_bad_sql_setup_still_fails_english()
    {
        var bench = new Workbench(FixedClock.Default) { Form = QueryForm.Sql, MappingsJson = "[1]", Text = "how many patients" };

        Assert.Equal(ResultKind.Failed, bench.Result.Kind);
        Assert.Equal("no-sql", bench.Result.Messages[0].Message.Code);
    }

    [Fact]
    public void A_query_gives_sql_with_its_english()
    {
        var bench = new Workbench { Form = QueryForm.Sql, Text = "Patient?gender=male", Direction = Direction.ToEnglish };
        Assert.Contains("WHERE t.gender = 'male'", bench.Result.Query);
        Assert.NotNull(bench.Result.English);
    }

    [Theory]
    [InlineData(FhirVersion.Stu3)]
    [InlineData(FhirVersion.R5)]
    public void The_sql_form_works_for_stu3_and_r5(FhirVersion version)
    {
        var bench = new Workbench { Form = QueryForm.Sql, Version = version, Text = "how many patients" };
        Assert.NotEqual(ResultKind.Failed, bench.Result.Kind);
        Assert.Contains("COUNT(*)", bench.Result.Query, StringComparison.Ordinal);
    }

    [Fact]
    public void A_new_dataset_changes_the_sql()
    {
        var bench = new Workbench { Form = QueryForm.Sql, Dataset = "my-project.one", Text = "how many patients" };
        Assert.Contains("`my-project.one.Patient`", bench.Result.Query);
        bench.Dataset = "my-project.two";
        Assert.Contains("`my-project.two.Patient`", bench.Result.Query);
    }

    [Fact]
    public void A_new_version_makes_the_translator_again()
    {
        var bench = new Workbench { Form = QueryForm.Sql, Text = "how many patients" };
        Assert.NotNull(bench.Result.Query);
        bench.Text = "MedicationRequest?code=http://snomed.info/sct|123";
        bench.Direction = Direction.ToEnglish;
        bench.Version = FhirVersion.R5;
        Assert.Contains("medication.concept.coding", bench.Result.Query, StringComparison.Ordinal);
        bench.Version = FhirVersion.R4;
        Assert.DoesNotContain("medication.concept", bench.Result.Query, StringComparison.Ordinal);
    }

    [Fact]
    public void A_broken_mappings_box_is_a_setup_problem() =>
        Assert.NotNull(new Workbench { MappingsJson = "{" }.SetupProblem);
}
