using HotSearch.Definitions;

namespace HotSearch.Tests.English;

// Breakdowns in English: "how many" with "by" and the groups after it (R233). They are read through Interpret, as a
// FHIR query cannot give them. The clock is 2026-12-15T09:00Z, in UTC.
public class BreakdownParserTests
{
    private static readonly SearchTranslator R4 = new(FhirVersion.R4, new TranslatorOptions { Clock = FixedClock.Default });

    private static Interpretation Success(string text, SearchTranslator? translator = null)
    {
        var result = (translator ?? R4).Interpret(text);
        Assert.True(result.Outcome == Outcome.Success, $"{text}: {result.Outcome} {Describe(result)}");
        return result;
    }

    private static Message FailedWith(string text, string code)
    {
        var result = R4.Interpret(text);
        Assert.True(result.Outcome == Outcome.Failed, $"{text}: {result.Outcome} {Describe(result)}");
        var message = Assert.Single(result.Messages);
        Assert.True(code == message.Code, $"{text}: {message.Code} {message.Text}");
        Assert.Equal(Severity.Error, message.Severity);
        return message;
    }

    private static string Describe(Interpretation result) =>
        string.Join("; ", result.Readings.Select(r => r.Request.ToString())) + " "
        + string.Join("; ", result.Messages.Select(m => m.Code + " " + m.Text));

    private static string Replace(string text, Message message) =>
        string.Concat(text.AsSpan(0, message.Start), message.Suggestions[0], text.AsSpan(message.Start + message.Length));

    private static List<string> Groups(SearchRequest request) =>
        [.. BreakdownOf(request).Groups.Select(g => g.Code)];

    private static Breakdown BreakdownOf(SearchRequest request) => Assert.IsType<Breakdown>(request.Options.Breakdown);

    // The messages of a reading: those of the result too, where a single reading has them.
    private static List<Message> MessagesOf(Interpretation result, RequestReading reading) => [.. result.Messages, .. reading.Messages];

    private static string CodeOf(Criterion criterion) => Assert.IsType<ParameterCriterion>(criterion).Code;

    [Fact]
    public void How_many_by_one_group()
    {
        var request = Success("how many patients by gender").Request!;

        Assert.Equal(new Breakdown([new("gender", null, null)], [new(MeasureKind.Count, null)], null), request.Options.Breakdown);
        Assert.Null(request.Options.Summary);
        Assert.Empty(request.Criteria);
        Assert.Equal(new TypeScope("Patient"), request.Scope);
    }

    // The English of a reading never leaves the breakdown out. With no words for one, a reading has none and says so.
    [Theory]
    [InlineData("how many patients by gender")]
    [InlineData("how many patients with name Smith by gender")]
    public void English_never_leaves_the_breakdown_out(string text)
    {
        var reading = Assert.Single(Success(text).Readings);

        if (reading.English.Length == 0)
        {
            Assert.Contains(reading.Messages, m => m.Code == MessageCodes.NoEnglish);
        }
        else
        {
            Assert.Equal(reading.Request, R4.Interpret(reading.English).Request);
        }
    }

    [Fact]
    public void Groups_follow_the_conditions()
    {
        var request = Success("how many conditions with clinical status active by code").Request!;

        var criterion = Assert.IsType<ParameterCriterion>(Assert.Single(request.Criteria));
        Assert.Equal("clinical-status", criterion.Code);
        Assert.Equal(["code"], Groups(request));
    }

    [Theory]
    [InlineData("how many patients by gender and address city")]
    [InlineData("how many patients by gender, address city")]
    public void Two_groups(string text) => Assert.Equal(["gender", "address-city"], Groups(Success(text).Request!));

    [Fact]
    public void A_group_is_on_the_subject()
    {
        var request = Success("how many patients with a condition with code SNOMED 44054006 by gender").Request!;

        var criterion = Assert.IsType<ParameterCriterion>(Assert.Single(request.Criteria));
        Assert.Equal("Condition", Assert.IsType<HasStep>(Assert.Single(criterion.Steps)).SourceType);
        Assert.Equal("code", criterion.Code);
        Assert.Equal(new TypeScope("Patient"), request.Scope);
        Assert.Equal(["gender"], Groups(request));
    }

    [Fact]
    public void A_group_from_extra_parameters()
    {
        var extra = new ParameterDefinition("Patient", "ethnic-category", ParameterType.Token, "A test parameter.", null, false, false, ["CodeableConcept"], [], [], []);
        var translator = new SearchTranslator(FhirVersion.R4, new TranslatorOptions { Clock = FixedClock.Default, ExtraParameters = [extra] });

        Assert.Equal(["ethnic-category"], Groups(Success("how many patients by ethnic category", translator).Request!));
    }

    [Fact]
    public void By_without_a_measure_is_an_error()
    {
        const string text = "patients by gender";
        var message = FailedWith(text, MessageCodes.BreakdownNeedsMeasure);

        Assert.Equal("how many patients by gender", Assert.Single(message.Suggestions));
        Assert.Equal("how many patients by gender", Replace(text, message));
        Assert.DoesNotContain("gender", message.Text, StringComparison.Ordinal);
    }

    // The suggestion replaces the words before the subject too, such as a leading verb.
    [Theory]
    [InlineData("show me the patients by gender", "how many patients by gender")]
    [InlineData("find all patients by gender", "how many patients by gender")]
    [InlineData("only patients by gender", "how many patients by gender")]
    [InlineData("find only active patients by gender", "how many active patients by gender")]
    public void The_suggestion_starts_with_how_many(string text, string replaced)
    {
        var message = FailedWith(text, MessageCodes.BreakdownNeedsMeasure);

        Assert.Equal(replaced, Replace(text, message));
        Assert.Equal(["gender"], Groups(Success(replaced).Request!));
    }

    [Theory]
    [InlineData("patients sorted by gender")]
    [InlineData("patients ordered by gender")]
    [InlineData("patients sort by gender")]
    [InlineData("patients order by gender")]
    public void Sorted_by_stays_a_sort(string text)
    {
        var request = Success(text).Request!;

        Assert.Equal([new SortKey("gender", false, null)], request.Options.Sort);
        Assert.Null(request.Options.Breakdown);
    }

    [Fact]
    public void By_in_a_quoted_value_stays_a_value()
    {
        var request = Success("practitioners named \"Stand by\"").Request!;

        var criterion = Assert.IsType<ParameterCriterion>(Assert.Single(request.Criteria));
        Assert.Equal("name", criterion.Code);
        Assert.Null(request.Options.Breakdown);
    }

    [Theory]
    [InlineData("how many observations by value quantity")]
    [InlineData("how many observations by component value quantity")]
    [InlineData("how many risk assessments by probability")]
    public void A_number_or_quantity_cannot_be_a_group(string text)
    {
        var message = FailedWith(text, MessageCodes.CannotGroup);

        Assert.Contains("A number or quantity is measured with average, smallest or largest", message.Text, StringComparison.Ordinal);
    }

    // A composite has several values. A special parameter has none of its own. Nor has a name that stands for several.
    [Theory]
    [InlineData("how many observations by code value quantity")]
    [InlineData("how many patients by _has")]
    [InlineData("how many observations by value")]
    public void A_composite_or_special_parameter_cannot_be_a_group(string text) => FailedWith(text, MessageCodes.CannotGroup);

    [Fact]
    public void An_identifier_system_is_not_a_group()
    {
        var message = FailedWith("how many patients by NHS number", MessageCodes.CannotGroup);

        Assert.Contains("identifiers", message.Text, StringComparison.Ordinal);
    }

    [Fact]
    public void A_group_named_twice_is_an_error() => FailedWith("how many patients by gender and gender", MessageCodes.CannotGroup);

    [Theory]
    [InlineData("how many patients by gender newest first", "sort order")]
    [InlineData("how many patients by gender, first 10", "page size")]
    [InlineData("how many patients by gender, count only", "summary")]
    [InlineData("how many patients and practitioners by gender", "one resource type")]
    [InlineData("how many patients and practitioners by month", "one resource type")]
    [InlineData("how many observations by code including the patient", "include")]
    [InlineData("how many patients newest first by gender", "sort order")]
    [InlineData("first 10 patients by gender", "page size")]
    public void Options_not_with_a_breakdown(string text, string option)
    {
        var message = FailedWith(text, MessageCodes.NotWithBreakdown);

        Assert.Contains(option, message.Text, StringComparison.Ordinal);
        Assert.DoesNotContain("10", message.Text, StringComparison.Ordinal);
        if (text.EndsWith("first 10", StringComparison.Ordinal))
        {
            Assert.Equal(["top 10"], message.Suggestions);
            Assert.Equal("first 10", text.Substring(message.Start, message.Length));
        }
    }

    [Fact]
    public void Translate_refuses_a_breakdown()
    {
        var count = R4.Translate("how many patients by gender");
        Assert.Equal(Outcome.Failed, count.Outcome);
        Assert.Equal(MessageCodes.BreakdownNeedsSql, Assert.Single(count.Messages).Code);

        var noMeasure = R4.Translate("patients by gender");
        Assert.Equal(Outcome.Failed, noMeasure.Outcome);
        var message = Assert.Single(noMeasure.Messages);
        Assert.Equal(MessageCodes.BreakdownNeedsMeasure, message.Code);
        Assert.Equal(["how many patients by gender"], message.Suggestions);
    }

    [Fact]
    public void First_n_suggests_top_n_which_reads()
    {
        const string text = "how many patients by gender, first 10";
        var message = FailedWith(text, MessageCodes.NotWithBreakdown);

        var request = Success(Replace(text, message)).Request!;
        Assert.Equal(new Breakdown([new("gender", null, null)], [new(MeasureKind.Count, null)], 10), request.Options.Breakdown);
    }

    [Fact]
    public void A_clause_after_the_groups_stays()
    {
        var request = Success("how many patients by gender, only active").Request!;

        Assert.Equal("active", CodeOf(Assert.Single(request.Criteria)));
        Assert.Equal(["gender"], Groups(request));
        Assert.Empty(request.Options.Elements);
    }

    [Fact]
    public void By_twice_is_an_error() => FailedWith("how many patients by gender by address city", MessageCodes.RepeatedOption);

    [Theory]
    [InlineData("how many patients by GP", "general-practitioner")]
    [InlineData("how many patients by the gender", "gender")]
    [InlineData("how many patients by gender and the address city", "gender,address-city")]
    public void A_group_by_its_everyday_name_or_after_the(string text, string groups) =>
        Assert.Equal(groups.Split(','), Groups(Success(text).Request!));

    // A search of the text and a query that the server names have no values of their own.
    [Theory]
    [InlineData("how many document references by _text")]
    [InlineData("how many document references by _content")]
    [InlineData("how many patients by _query")]
    public void A_text_search_cannot_be_a_group(string text) => FailedWith(text, MessageCodes.CannotGroup);

    [Fact]
    public void By_month_uses_the_default_date() =>
        Assert.Equal([new Grouping("date", DatePart.Month, null)], BreakdownOf(Success("how many encounters in 2024 by month").Request!).Groups);

    [Fact]
    public void By_year_of_birth()
    {
        var request = Success("how many patients born after 1980 by gender and year of birth").Request!;

        Assert.Equal([new Grouping("gender", null, null), new Grouping("birthdate", DatePart.Year, null)], BreakdownOf(request).Groups);
        Assert.Equal("birthdate", CodeOf(Assert.Single(request.Criteria)));
    }

    [Theory]
    [InlineData("how many conditions by month of onset date", "onset-date", DatePart.Month)]
    [InlineData("how many conditions by the day of onset date", "onset-date", DatePart.Day)]
    [InlineData("how many patients by year of date of birth", "birthdate", DatePart.Year)]
    [InlineData("how many organizations by month of last updated", "_lastUpdated", DatePart.Month)]
    [InlineData("how many organizations by year of _lastUpdated", "_lastUpdated", DatePart.Year)]
    public void By_month_of_a_named_date(string text, string code, DatePart part) =>
        Assert.Equal([new Grouping(code, part, null)], BreakdownOf(Success(text).Request!).Groups);

    [Theory]
    [InlineData("how many patients by birth date", "birthdate")]
    [InlineData("how many organizations by last updated", "_lastUpdated")]
    public void A_date_with_no_part(string text, string code) =>
        Assert.Equal([new Grouping(code, null, null)], BreakdownOf(Success(text).Request!).Groups);

    // Patient has two dates that "newest first" can mean: birthdate and death-date.
    [Fact]
    public void By_month_with_several_dates()
    {
        const string text = "how many patients by month";
        Assert.Equal(2, R4.Interpret("patients newest first").Readings.Count);

        var result = R4.Interpret(text);

        Assert.Equal(Outcome.Ambiguous, result.Outcome);
        Assert.Equal(
            [new Grouping("birthdate", DatePart.Month, null), new Grouping("death-date", DatePart.Month, null)],
            result.Readings.Select(r => Assert.Single(BreakdownOf(r.Request).Groups)).OrderBy(g => g.Code, StringComparer.Ordinal));
        foreach (var reading in result.Readings)
        {
            var note = Assert.Single(MessagesOf(result, reading), m => m.Code == MessageCodes.GroupDate);
            Assert.Equal(Severity.Note, note.Severity);
            Assert.Equal("month", text.Substring(note.Start, note.Length));
            Assert.StartsWith($"Grouped by month of {BreakdownOf(reading.Request).Groups[0].Code}.", note.Text, StringComparison.Ordinal);
        }
    }

    // A date group has a note exactly where "newest first" has one for the same type.
    [Theory]
    [InlineData("patients")]
    [InlineData("encounters")]
    [InlineData("observations")]
    [InlineData("value sets")]
    public void A_group_date_note_where_newest_first_has_a_sort_date_note(string type)
    {
        var sorted = R4.Interpret($"{type} newest first");
        var grouped = R4.Interpret($"how many {type} by month");

        Assert.Equal(
            sorted.Readings.Select(r => MessagesOf(sorted, r).Count(m => m.Code == MessageCodes.SortDate)),
            grouped.Readings.Select(r => MessagesOf(grouped, r).Count(m => m.Code == MessageCodes.GroupDate)));
    }

    [Theory]
    [InlineData("how many organizations by year", "by year of last updated")]
    [InlineData("how many organizations by name and month", "by name and month of last updated")]
    public void A_part_with_no_date_suggests_last_updated(string text, string suggestion)
    {
        var message = FailedWith(text, MessageCodes.CannotGroup);

        Assert.Equal([suggestion], message.Suggestions);
        Assert.Contains("_lastUpdated", Groups(Success(Replace(text, message)).Request!));
    }

    [Fact]
    public void A_part_on_a_date_only()
    {
        var message = FailedWith("how many patients by month of gender", MessageCodes.CannotGroup);

        Assert.Contains("part of a date", message.Text, StringComparison.Ordinal);
    }

    [Fact]
    public void By_snomed_code() =>
        Assert.Equal(
            [new Grouping("code", null, "http://snomed.info/sct")],
            BreakdownOf(Success("how many conditions by SNOMED code").Request!).Groups);

    [Theory]
    [InlineData("how many conditions by SNOMED CT code", "http://snomed.info/sct")]
    [InlineData("how many observations by LOINC code", "http://loinc.org")]
    public void By_a_code_system(string text, string system) =>
        Assert.Equal(system, Assert.Single(BreakdownOf(Success(text).Request!).Groups).System);

    [Fact]
    public void A_code_system_on_a_token_only() => FailedWith("how many patients by SNOMED birthdate", MessageCodes.CannotGroup);

    [Fact]
    public void Top_n()
    {
        Assert.Equal(10, BreakdownOf(Success("how many observations by patient, top 10").Request!).Top);
        Assert.Equal(10, BreakdownOf(Success("how many observations by patient top 10").Request!).Top);
        FailedWith("how many observations by patient, top 0", MessageCodes.BadOptionValue);

        const string text = "top 10 observations";
        var message = FailedWith(text, MessageCodes.BadOptionValue);
        Assert.Equal(["first 10"], message.Suggestions);
        Assert.Equal("first 10 observations", Replace(text, message));
    }

    // With no groups after it, "top 10" suggests a page size. "by relevance" and "sorted by" are sorts, not groups.
    [Theory]
    [InlineData("how many observations, top 10")]
    [InlineData("top 10 observations")]
    [InlineData("top 10 observations by relevance")]
    [InlineData("observations sorted by code, top 10")]
    public void Top_n_with_no_groups_is_an_error(string text)
    {
        var message = FailedWith(text, MessageCodes.BadOptionValue);

        Assert.Equal(["first 10"], message.Suggestions);
        Assert.Equal("top 10", text.Substring(message.Start, message.Length));
        Assert.DoesNotContain("10", message.Text, StringComparison.Ordinal);
        Assert.NotNull(R4.Interpret(Replace(text, message)).Request);
    }

    // Before the groups, the suggestion moves "top 10" after them. It starts with "how many" when nothing is measured.
    [Theory]
    [InlineData("top 10 observations by code", "how many observations by code, top 10")]
    [InlineData("show me the top 10 observations by code", "how many observations by code, top 10")]
    [InlineData("observations top 10 by code", "how many observations by code, top 10")]
    [InlineData("how many observations top 10 by patient", "how many observations by patient, top 10")]
    [InlineData("how many observations with status final top 10 by code", "how many observations with status final by code, top 10")]
    public void Top_n_before_the_groups_moves_after_them(string text, string replaced)
    {
        var message = FailedWith(text, MessageCodes.BadOptionValue);

        Assert.Equal(replaced, Replace(text, message));
        Assert.DoesNotContain("10", message.Text, StringComparison.Ordinal);
        Assert.Equal(10, BreakdownOf(Success(replaced).Request!).Top);
    }

    // A suggestion is given only when its text reads.
    [Fact]
    public void Top_n_before_the_groups_with_no_text_that_reads()
    {
        var message = FailedWith("top 10 observations by code newest first", MessageCodes.BadOptionValue);

        Assert.Empty(message.Suggestions);
        Assert.Contains("after \"by\" and the groups", message.Text, StringComparison.Ordinal);
    }

    [Fact]
    public void Top_n_twice_is_an_error() => FailedWith("how many observations by patient, top 10, top 5", MessageCodes.RepeatedOption);

    // As after a date sort key (R169), a date with no name straight after a date group is about that date.
    [Fact]
    public void A_date_after_a_date_group_is_about_it()
    {
        var result = R4.Interpret("how many patients by gender and birthdate after 1980");

        Assert.All(result.Readings, r => Assert.Equal("birthdate", CodeOf(Assert.Single(r.Request.Criteria))));
        Assert.Contains(result.Readings, r => Groups(r.Request) is ["gender", "birthdate"]);
        Assert.Equal(R4.Interpret("patients sorted by gender and birthdate after 1980").Readings.Count, result.Readings.Count);
    }

    [Fact]
    public void A_date_after_a_part_of_a_default_date_is_about_it()
    {
        var result = R4.Interpret("how many patients by month after 1980");

        Assert.Equal(2, result.Readings.Count);
        Assert.All(result.Readings, r => Assert.Equal(BreakdownOf(r.Request).Groups[0].Code, CodeOf(Assert.Single(r.Request.Criteria))));
    }

    // Measures (R234): average, smallest and largest of a parameter of the subject after "of".
    [Fact]
    public void Average_by_month()
    {
        var request = Success("average value of observations with code SNOMED 364075005 by month").Request!;

        var breakdown = BreakdownOf(request);
        Assert.Equal([new Measure(MeasureKind.Average, "value-quantity")], breakdown.Measures);
        Assert.Equal([new Grouping("date", DatePart.Month, null)], breakdown.Groups);
        Assert.Equal("code", CodeOf(Assert.Single(request.Criteria)));
        Assert.Null(request.Options.Summary);
        Assert.Equal(new TypeScope("Observation"), request.Scope);
    }

    [Fact]
    public void Smallest_and_largest()
    {
        var request = Success("smallest and largest value of observations with code SNOMED 271649006 by patient").Request!;

        var breakdown = BreakdownOf(request);
        Assert.Equal([new Measure(MeasureKind.Smallest, "value-quantity"), new Measure(MeasureKind.Largest, "value-quantity")], breakdown.Measures);
        Assert.Equal(["patient"], Groups(request));
    }

    [Fact]
    public void Component_value()
    {
        var request = Success("average component value of observations with component code SNOMED 271649006 by month").Request!;

        Assert.Equal([new Measure(MeasureKind.Average, "component-value-quantity")], BreakdownOf(request).Measures);
        Assert.Equal("component-code", CodeOf(Assert.Single(request.Criteria)));
    }

    [Fact]
    public void A_named_unit()
    {
        var request = Success("average value in UCUM mm[Hg] of observations with code SNOMED 271649006").Request!;

        var breakdown = BreakdownOf(request);
        Assert.Equal([new Measure(MeasureKind.Average, "value-quantity", "http://unitsofmeasure.org", "mm[Hg]")], breakdown.Measures);
        Assert.Empty(breakdown.Groups);
        Assert.Null(breakdown.Top);
        Assert.Equal("code", CodeOf(Assert.Single(request.Criteria)));
    }

    // A unit with no system is read as a quantity value's unit is: a known unit, a word with other characters or quotes.
    [Theory]
    [InlineData("average value in mmHg of observations", "mmHg")]
    [InlineData("average value in mg/dL of observations", "mg/dL")]
    [InlineData("average value in \"beats\" of observations", "beats")]
    public void A_unit_with_no_system(string text, string unit) =>
        Assert.Equal([new Measure(MeasureKind.Average, "value-quantity", null, unit)], BreakdownOf(Success(text).Request!).Measures);

    [Fact]
    public void A_word_that_is_not_a_unit_suggests_quotes()
    {
        const string text = "average value in beats of observations";
        var message = FailedWith(text, MessageCodes.UnknownWord);

        Assert.Equal("average value in \"beats\" of observations", Replace(text, message));
    }

    [Fact]
    public void A_measure_needs_a_number()
    {
        var message = FailedWith("average gender of patients", MessageCodes.CannotMeasure);

        Assert.Contains("gender", message.Text, StringComparison.Ordinal);
        Assert.Contains("Average, smallest and largest take a number or a quantity.", message.Text, StringComparison.Ordinal);
    }

    [Fact]
    public void A_number_is_measured() =>
        Assert.Equal([new Measure(MeasureKind.Largest, "probability")], BreakdownOf(Success("largest probability of risk assessments").Request!).Measures);

    [Fact]
    public void A_number_takes_no_unit() => FailedWith("largest probability in mg of risk assessments", MessageCodes.BadValue);

    [Theory]
    [InlineData("mean", "average")]
    [InlineData("lowest", "smallest")]
    [InlineData("minimum", "smallest")]
    [InlineData("highest", "largest")]
    [InlineData("maximum", "largest")]
    [InlineData("lowest and highest", "smallest and largest")]
    public void Synonyms(string word, string spec)
    {
        const string Rest = " value of observations with code SNOMED 271649006 by patient";

        Assert.Equal(Success(spec + Rest).Request, Success(word + Rest).Request);
    }

    // As "how many" is, a measure is read after a leading verb and "the".
    [Theory]
    [InlineData("the average value of observations by month")]
    [InlineData("find the average value of observations by month")]
    [InlineData("show me the average value of the observations by month")]
    public void A_measure_after_a_verb_and_the(string text) =>
        Assert.Equal(Success("average value of observations by month").Request, Success(text).Request);

    [Theory]
    [InlineData("average value of observations newest first", "sort order")]
    [InlineData("average value of observations including the patient", "include")]
    [InlineData("average value of observations and conditions", "one resource type. Measure each type on its own.")]
    public void Options_not_with_a_measure(string text, string option) =>
        Assert.Contains(option, FailedWith(text, MessageCodes.NotWithBreakdown).Text, StringComparison.Ordinal);

    // With no groups, "top 10" has nothing to keep. A page size is not for a breakdown either. So nothing is suggested.
    [Fact]
    public void Top_n_with_a_measure_and_no_groups()
    {
        var message = FailedWith("average value of observations, top 10", MessageCodes.BadOptionValue);

        Assert.Empty(message.Suggestions);
    }

    // With no groups, "top 10" is not suggested for a page size either.
    [Fact]
    public void First_n_with_a_measure_and_no_groups()
    {
        var message = FailedWith("average value of observations first 10", MessageCodes.NotWithBreakdown);

        Assert.Contains("page size", message.Text, StringComparison.Ordinal);
        Assert.DoesNotContain("top", message.Text, StringComparison.Ordinal);
        Assert.Empty(message.Suggestions);
    }

    [Theory]
    [InlineData("average value")]
    [InlineData("average value observations")]
    [InlineData("average body weight of observations")]
    public void A_measure_that_cannot_be_read(string text) => Assert.Equal(Outcome.Failed, R4.Interpret(text).Outcome);

    // A caller's code system name can have "of" in it. The unit then ends at a later "of".
    [Fact]
    public void A_unit_system_with_of_in_its_name()
    {
        var translator = new SearchTranslator(
            FhirVersion.R4,
            new TranslatorOptions { Clock = FixedClock.Default, ExtraCodeSystems = new Dictionary<string, string> { ["Register of Substances"] = "http://example.org/register" } });

        Assert.Equal(Outcome.Failed, translator.Interpret("average quantity in Register of substances mg").Outcome);
        Assert.Equal(
            [new Measure(MeasureKind.Average, "quantity", "http://example.org/register", "mg")],
            BreakdownOf(Success("average quantity in Register of Substances mg of substances", translator).Request!).Measures);
    }
}
