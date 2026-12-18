using System.Diagnostics;
using HotSearch.Definitions;

namespace HotSearch.BigQuery.Tests;

public class TranslatorTests
{
    [Fact]
    public void A_reading_with_no_english_keeps_its_no_english_message()
    {
        var options = new BigQueryOptions { Dataset = Sql.Dataset, Translator = new TranslatorOptions { MaxTextLength = 19 } };
        var result = Sql.English("patient, name Smith", options);
        Assert.Equal(Outcome.Success, result.Outcome);
        var reading = Assert.Single(result.Readings);
        Assert.Equal((string.Empty, MessageCodes.NoEnglish), (reading.English, Assert.Single(reading.Messages).Code));
    }

    [Fact]
    public void A_search_by_id_gives_both_forms()
    {
        var result = Sql.Query("Patient?_id=23");
        Assert.Equal(Outcome.Success, result.Outcome);
        Assert.Equal("SELECT t.*\nFROM `my-project.fhir_export.Patient` AS t\nWHERE t.id = '23'", result.Sql!.Readable);
        Assert.Equal("SELECT t.*\nFROM `my-project.fhir_export.Patient` AS t\nWHERE t.id = @p1", result.Sql.Parameterized);
        Assert.Equal([new SqlParameter("p1", "STRING", "23")], result.Sql.Parameters);
    }

    [Fact]
    public void English_has_the_parts_of_its_words()
    {
        const string text = "how many patients by gender";
        var words = Sql.English(text).Words;
        Assert.Equal(
            [("patients", WordRole.Type), ("gender", WordRole.Name)],
            words.Select(w => (text.Substring(w.Start, w.Length), w.Role)));
    }

    [Fact]
    public void A_query_has_no_words() => Assert.Empty(Sql.Query("Patient?gender=male").Words);

    [Fact]
    public void How_many_counts() =>
        Assert.Equal("SELECT COUNT(*) AS count\nFROM `my-project.fhir_export.Patient` AS t", Sql.English("how many patients").Sql!.Readable);

    [Fact]
    public void With_no_dataset_the_table_name_stands_alone() =>
        Assert.Equal("SELECT t.*\nFROM `Patient` AS t", Sql.Query("Patient", new BigQueryOptions()).Sql!.Readable);

    [Fact]
    public void Either_id_is_or() =>
        Assert.EndsWith("\nWHERE (t.id = 'a' OR t.id = 'b')", Sql.Query("Patient?_id=a,b").Sql!.Readable);

    [Fact]
    public void Each_later_condition_starts_its_own_line_with_and()
    {
        var sql = Sql.Query("Patient?_id=a&_id=b").Sql!;
        Assert.EndsWith("\nWHERE t.id = 'a'\n  AND t.id = 'b'", sql.Readable);
        Assert.EndsWith("\nWHERE t.id = @p1\n  AND t.id = @p2", sql.Parameterized);
    }

    [Theory]
    [InlineData("Patient?_include=Patient:organization")]
    [InlineData("Patient?_revinclude=Observation:subject")]
    [InlineData("Patient?_summary=true")]
    [InlineData("Patient?_content=asthma")]
    [InlineData("Patient?_list=42")]
    [InlineData("Location?near=52.48|-1.89|10|km")]
    [InlineData("Condition?code:below=http://snomed.info/sct|44054006")]
    [InlineData("Condition?code:in=http://example.org/vs")]
    public void Parts_with_no_sql_are_errors(string query)
    {
        var result = Sql.Query(query);
        Assert.Equal(Outcome.Failed, result.Outcome);
        Assert.Null(result.Sql);
        Assert.Contains(result.Messages, m => m.Code == BigQueryMessageCodes.NotInSql && m.Severity == Severity.Error);
    }

    [Theory]
    [InlineData("Patient?_total=accurate")]
    [InlineData("Patient?_format=json")]
    [InlineData("Patient?_pretty=true")]
    public void Parts_that_do_not_change_the_match_are_left_out_with_a_note(string query)
    {
        var result = Sql.Query(query);
        Assert.Equal(Outcome.Success, result.Outcome);
        Assert.Contains(result.Messages, m => m.Code == BigQueryMessageCodes.LeftOut && m.Severity == Severity.Note);
    }

    [Fact]
    public void Missing_on_a_choice_needs_every_type_to_be_empty()
    {
        // A choice sets one of its types. Only an AND of the four is "no date". The Timing counts too.
        var result = Sql.Query("Observation?date:missing=true");
        Assert.EndsWith(
            "\nWHERE (t.effective.dateTime IS NULL AND t.effective.period IS NULL AND t.effective.timing IS NULL AND t.effective.instant IS NULL)",
            result.Sql!.Readable);
        Assert.DoesNotContain(result.Messages, m => m.Code == BigQueryMessageCodes.PartNotSearched);
    }

    [Theory]
    [InlineData("Patient?gender:missing=false", "t.gender IS NOT NULL")]
    [InlineData("Patient?gender:missing=true", "t.gender IS NULL")]
    [InlineData("Patient?identifier:missing=true", "ARRAY_LENGTH(t.identifier) = 0")]
    [InlineData("Patient?_tag:missing=true", "NOT EXISTS (SELECT 1 FROM UNNEST(t.meta.tag) AS c1)")]
    [InlineData("Patient?family:missing=true", "NOT EXISTS (SELECT 1 FROM UNNEST(t.name) AS c1 WHERE c1.family IS NOT NULL)")]
    [InlineData("Patient?phone:missing=true", "NOT EXISTS (SELECT 1 FROM UNNEST(t.telecom) AS c1 WHERE c1.system = 'phone')")]
    [InlineData("Observation?date:missing=false",
        "(t.effective.dateTime IS NOT NULL OR t.effective.period IS NOT NULL OR t.effective.timing IS NOT NULL OR t.effective.instant IS NOT NULL)")]
    [InlineData("DocumentReference?identifier:missing=false", "(t.masterIdentifier IS NOT NULL OR ARRAY_LENGTH(t.identifier) > 0)")]
    public void Missing_is_written_from_the_shape_of_each_path(string query, string expected) =>
        Assert.EndsWith("\nWHERE " + expected, Sql.Query(query).Sql!.Readable);

    [Theory]
    // Condition.subject.where(resolve() is Patient). A Condition about a Group has a subject but no patient. A
    // reference to a patient is a typed id or an absolute URL whose type is Patient.
    [InlineData("Condition?patient:missing=false", "(t.subject.patientId IS NOT NULL OR IFNULL(REGEXP_CONTAINS(t.subject.reference, r'/(?:Patient)/[^/?#]+(?:/_history/[^/?#]+)?(?:[?#].*)?$'), FALSE))")]
    [InlineData("Condition?patient:missing=true", "NOT (t.subject.patientId IS NOT NULL OR IFNULL(REGEXP_CONTAINS(t.subject.reference, r'/(?:Patient)/[^/?#]+(?:/_history/[^/?#]+)?(?:[?#].*)?$'), FALSE))")]
    // Encounter.participant.individual.where(resolve() is Practitioner). A RelatedPerson is not a practitioner.
    [InlineData("Encounter?practitioner:missing=true",
        "NOT EXISTS (SELECT 1 FROM UNNEST(t.participant) AS c1 WHERE (c1.individual.practitionerId IS NOT NULL OR IFNULL(REGEXP_CONTAINS(c1.individual.reference, r'/(?:Practitioner)/[^/?#]+(?:/_history/[^/?#]+)?(?:[?#].*)?$'), FALSE)))")]
    // Account.subject repeats. Its length alone would count a subject that is a Device.
    [InlineData("Account?patient:missing=true", "NOT EXISTS (SELECT 1 FROM UNNEST(t.subject) AS c1 WHERE (c1.patientId IS NOT NULL OR IFNULL(REGEXP_CONTAINS(c1.reference, r'/(?:Patient)/[^/?#]+(?:/_history/[^/?#]+)?(?:[?#].*)?$'), FALSE)))")]
    // Condition.subject allows Patient and Group, every type its column has. The struct is tested.
    [InlineData("Condition?subject:missing=false", "t.subject IS NOT NULL")]
    public void Missing_on_a_reference_tests_only_the_types_the_parameter_allows(string query, string expected) =>
        Assert.EndsWith("\nWHERE " + expected, Sql.Query(query).Sql!.Readable);

    [Fact]
    public void An_include_on_a_count_is_left_out_with_a_note()
    {
        var result = Sql.English("how many patients including their observations");
        Assert.Equal("SELECT COUNT(*) AS count\nFROM `my-project.fhir_export.Patient` AS t", result.Sql!.Readable);
        Assert.Contains(result.Messages, m => m.Code == BigQueryMessageCodes.LeftOut && m.Text.StartsWith("_revinclude ", StringComparison.Ordinal));
    }

    [Fact]
    public void A_parameter_with_no_columns_has_no_sql_and_the_message_names_it()
    {
        // The expression of Patient's deceased has a part with no column.
        var result = Sql.Query("Patient?deceased=true");
        Assert.Equal(Outcome.Failed, result.Outcome);
        Assert.Contains("deceased", Assert.Single(result.Messages, m => m.Code == BigQueryMessageCodes.NotInSql).Text);
    }

    [Fact]
    public void A_parameter_that_is_passed_on_as_it_is_has_no_sql() =>
        Assert.Contains(Sql.Query("Patient?foo=bar").Messages, m => m.Code == BigQueryMessageCodes.NotInSql);

    [Theory]
    [InlineData("Patient?_content=asthma", "asthma")]
    [InlineData("Condition?code:in=http://example.org/vs", "example.org")]
    [InlineData("Patient?foo=private", "private")]
    [InlineData("Patient?_id=23&_total=accurate", "23")]
    public void Messages_never_repeat_a_value(string query, string value) =>
        Assert.All(Sql.Query(query).Messages, m => Assert.DoesNotContain(value, m.Text, StringComparison.Ordinal));

    [Fact]
    public void Messages_about_the_sql_are_about_the_whole_request() =>
        Assert.Equal(
            [(BigQueryMessageCodes.NotInSql, 0, 0), (BigQueryMessageCodes.LeftOut, 0, 0)],
            Sql.Query("Patient?_content=asthma&_total=accurate").Messages.Select(m => (m.Code, m.Start, m.Length)));

    [Fact]
    public void A_reading_has_its_english_request_and_sql()
    {
        var result = Sql.English("how many patients");
        var reading = Assert.Single(result.Readings);
        Assert.Equal("how many patients", reading.English);
        Assert.Equal(result.Request, reading.Request);
        Assert.Same(result.Sql, reading.Sql);
    }

    [Fact]
    public void A_query_has_the_english_of_its_explanation() =>
        Assert.Equal("patients with id 23", Assert.Single(Sql.Query("Patient?_id=23").Readings).English);

    [Fact]
    public void When_ambiguous_each_reading_has_its_own_sql_or_its_own_error()
    {
        // "newest first" on Condition has a reading for each of its dates (core rule 8).
        var result = Sql.English("conditions newest first");
        Assert.Equal(Outcome.Ambiguous, result.Outcome);
        Assert.Null(result.Request);
        Assert.Null(result.Sql);
        Assert.Equal(3, result.Readings.Count);
        Assert.All(result.Readings, r =>
            Assert.True(r.Sql is not null ^ r.Messages.Any(m => m.Severity == Severity.Error)));
    }

    [Fact]
    public void A_note_about_the_sql_that_every_reading_has_is_given_once()
    {
        var result = Sql.English("conditions newest first, as JSON");
        Assert.Equal(Outcome.Ambiguous, result.Outcome);
        Assert.Single(result.Messages, m => m.Code == BigQueryMessageCodes.LeftOut);
        Assert.All(result.Readings, r => Assert.DoesNotContain(r.Messages, m => m.Code == BigQueryMessageCodes.LeftOut));
    }

    [Fact]
    public void An_extra_parameter_never_uses_the_columns_of_the_built_in_one()
    {
        // The extra gender replaces the built-in one, whose column is t.gender.
        var gender = new ParameterDefinition("Patient", "gender", ParameterType.Token, "A test parameter.",
            "Patient.extension('https://example.org/StructureDefinition/sex').value", false, false, ["code"], [], [], []);
        var options = new BigQueryOptions { Dataset = "d", Translator = new TranslatorOptions { ExtraParameters = [gender] } };
        Assert.DoesNotContain("t.gender", Sql.Query("Patient?gender=male", options).Sql?.Readable ?? "", StringComparison.Ordinal);
    }

    [Fact]
    public void When_the_core_fails_its_messages_are_the_result()
    {
        var result = Sql.Query("Patinet?_id=23");
        Assert.Equal(Outcome.Failed, result.Outcome);
        Assert.Null(result.Request);
        Assert.Empty(result.Readings);
        Assert.Contains(result.Messages, m => m.Code == MessageCodes.UnknownResource);
    }

    [Theory]
    [InlineData("x`; DROP TABLE y; --")]
    [InlineData("")]
    [InlineData("my-project.fhir_export.Patient")]
    public void A_bad_dataset_is_an_error_when_the_translator_is_built(string dataset)
    {
        var error = Assert.Throws<ArgumentException>(() => Sql.Translator(new BigQueryOptions { Dataset = dataset }));
        Assert.DoesNotContain("DROP", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Random_text_never_throws_or_hangs()
    {
        const string Chars = " abcdefghijklmnopqrstuvwxyz0123456789'\"`\\?=&|$,.:-";
        var random = new Random(5);
        var translator = Sql.Translator();
        var clock = Stopwatch.StartNew();
        for (var i = 0; i < 2_000; i++)
        {
            var text = new string([.. Enumerable.Range(0, random.Next(0, 60)).Select(_ => Chars[random.Next(Chars.Length)])]);
            _ = translator.Translate(text);
            _ = translator.TranslateQuery(text);
        }
        Assert.True(clock.Elapsed < TimeSpan.FromSeconds(30));
    }

    [Fact]
    public void Not_with_several_values_is_the_not_of_the_or_and_the_message_says_so()
    {
        var result = Sql.Query("Patient?gender:not=male,female");
        Assert.EndsWith("WHERE NOT IFNULL((t.gender = 'male' OR t.gender = 'female'), FALSE)", result.Sql!.Readable);
        var message = Assert.Single(result.Messages);
        Assert.Equal(MessageCodes.NotWithList, message.Code);
        Assert.Equal(Severity.Note, message.Severity);
        Assert.Equal("gender:not with several values matches records that have none of them.", message.Text);
    }
}
