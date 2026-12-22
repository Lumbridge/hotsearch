using HotSearch.Definitions;
using HotSearch.English;

namespace HotSearch.Tests.English;

// Dates, numbers and quantities. The clock is 2026-12-15T09:00Z, in UTC.
public class ComparisonTests
{
    // The longest text is off: the tests of long texts check the parser itself.
    private static readonly SearchTranslator R4 = new(FhirVersion.R4, new TranslatorOptions { Clock = FixedClock.Default, MaxTextLength = int.MaxValue });

    private static Translation Translate(string text, SearchTranslator? translator = null) => (translator ?? R4).Translate(text);

    private static Translation Success(string text, SearchTranslator? translator = null)
    {
        var result = Translate(text, translator);
        Assert.True(result.Outcome == Outcome.Success, $"{text}: {result.Outcome} {Describe(result)}");
        return result;
    }

    private static string Query(string text, SearchTranslator? translator = null) => Success(text, translator).Query!.Readable;

    private static Message FailedWith(string text, string code, SearchTranslator? translator = null)
    {
        var result = Translate(text, translator);
        Assert.True(result.Outcome == Outcome.Failed, $"{text}: {result.Outcome} {Describe(result)}");
        var message = Assert.Single(result.Messages);
        Assert.Equal(code, message.Code);
        Assert.Equal(Severity.Error, message.Severity);
        return message;
    }

    private static List<string> Readings(string text, SearchTranslator? translator = null)
    {
        var result = Translate(text, translator);
        Assert.True(result.Outcome == Outcome.Ambiguous, $"{text}: {result.Outcome} {Describe(result)}");
        Assert.Null(result.Query);
        return [.. result.Readings.Select(r => r.Query.Readable)];
    }

    private static string Describe(Translation result) =>
        result.Query?.Readable + " " + string.Join("; ", result.Readings.Select(r => r.Query.Readable)) + " "
        + string.Join("; ", result.Messages.Select(m => m.Code + " " + m.Text));

    private static string At(string text, Message message) => text.Substring(message.Start, message.Length);

    private static string Replace(string text, Message message) =>
        string.Concat(text.AsSpan(0, message.Start), message.Suggestions[0], text.AsSpan(message.Start + message.Length));

    private static SearchTranslator At(DateTimeOffset now, TimeZoneInfo? zone = null) =>
        new(FhirVersion.R4, new TranslatorOptions { Clock = new FixedClock(now, zone) });

    // The brief.
    [Theory]
    [InlineData("patients born after 1980", "Patient?birthdate=gt1980")]
    [InlineData("patients born on 2 Jan 1980", "Patient?birthdate=1980-01-02")]
    [InlineData("patients aged over 60", "Patient?birthdate=le1965-12-15")]
    [InlineData("patients aged 60 or over", "Patient?birthdate=le1966-12-15")]
    [InlineData("patients aged under 18", "Patient?birthdate=gt2008-12-15")]
    [InlineData("observations from 2010-01-01 up to 2011-12-31", "Observation?date=ge2010-01-01&date=le2011-12-31")]
    [InlineData("observations in the last 7 days", "Observation?date=ge2026-12-08")]
    [InlineData("observations starting after 2013-03-14", "Observation?date=sa2013-03-14")]
    [InlineData("observations ending before 2013-03-14", "Observation?date=eb2013-03-14")]
    [InlineData("observations about 2013-03-14", "Observation?date=ap2013-03-14")]
    [InlineData("risk assessments with probability over 0.8", "RiskAssessment?probability=gt0.8")]
    [InlineData("observations with value over 5.4 mg", "Observation?value-quantity=gt5.4||mg")]
    [InlineData("observations with value over 5.4 UCUM mg", "Observation?value-quantity=gt5.4|http://unitsofmeasure.org|mg")]
    [InlineData("observations with value between 4 and 6", "Observation?value-quantity=ge4&value-quantity=le6")]
    public void Translates(string english, string query) => Assert.Equal(query, Query(english));

    [Fact]
    public void A_date_with_day_and_month_either_way_round_is_ambiguous() =>
        Assert.Equal(["Patient?birthdate=gt1980-02-01", "Patient?birthdate=gt1980-01-02"], Readings("patients born after 01/02/1980"));

    [Fact]
    public void A_date_with_one_reading_is_not_ambiguous() =>
        Assert.Equal("Patient?birthdate=gt1980-02-13", Query("patients born after 13/02/1980"));

    [Fact]
    public void A_comparison_on_a_parameter_without_prefixes_is_prefix_not_allowed()
    {
        const string text = "patients with gender over 5";
        Assert.Equal("over", At(text, FailedWith(text, "prefix-not-allowed")));
    }

    [Theory]
    [InlineData("risk assessments with probability over 5.40", "RiskAssessment?probability=gt5.40")]
    [InlineData("observations with value over 5.40 mg", "Observation?value-quantity=gt5.40||mg")]
    [InlineData("risk assessments with probability over 0.80", "RiskAssessment?probability=gt0.80")]
    [InlineData("risk assessments with probability over -1.0e2", "RiskAssessment?probability=gt-1.0e2")]
    public void Written_digits_are_kept(string english, string query) => Assert.Equal(query, Query(english));

    [Fact]
    public void A_date_with_no_parameter_name_on_a_type_with_several_dates_is_ambiguous() =>
        Assert.Equal(
            ["Condition?abatement-date=gt2020", "Condition?onset-date=gt2020", "Condition?recorded-date=gt2020"],
            Readings("conditions after 2020"));

    // R116: on MedicationRequest, date is when to take the medicine and authoredon when it was written.
    [Fact]
    public void A_date_with_no_name_on_medication_requests_is_ambiguous() =>
        Assert.Equal(
            ["MedicationRequest?authoredon=gt2024", "MedicationRequest?date=gt2024"],
            Readings("medication requests after 2024"));

    [Theory]
    [InlineData("Observation", new[] { "date" })]
    [InlineData("Procedure", new[] { "date" })]
    [InlineData("Account", new[] { "period" })]
    [InlineData("Immunization", new[] { "date" })]
    [InlineData("Patient", new[] { "birthdate", "death-date" })]
    [InlineData("Condition", new[] { "abatement-date", "onset-date", "recorded-date" })]
    [InlineData("MedicationRequest", new[] { "authoredon", "date" })]
    [InlineData("Organization", new string[0])]
    [InlineData("Nothing", new string[0])]
    public void Default_date_is_the_only_date_else_date_else_every_date(string type, string[] codes) =>
        Assert.Equal(codes, DefaultDate.For(FhirDefinitions.For(FhirVersion.R4), type).Select(p => p.Code));

    [Fact]
    public void Default_date_never_uses_last_updated()
    {
        var definitions = FhirDefinitions.For(FhirVersion.R4);
        foreach (var type in definitions.ResourceTypes)
        {
            var dates = DefaultDate.For(definitions, type);
            Assert.DoesNotContain(dates, p => p.Code == "_lastUpdated");
            Assert.All(dates, p => Assert.Equal(ParameterType.Date, p.Type));
            Assert.Equal(dates.Select(p => p.Code).Order(StringComparer.Ordinal), dates.Select(p => p.Code));
        }
    }

    // R23: comparison words.
    [Theory]
    [InlineData("observations since 2020", "Observation?date=ge2020")]
    [InlineData("observations on or after 2020", "Observation?date=ge2020")]
    [InlineData("observations on or before 2020", "Observation?date=le2020")]
    [InlineData("observations until 2020", "Observation?date=le2020")]
    [InlineData("observations up to 2020", "Observation?date=le2020")]
    [InlineData("observations from 2020", "Observation?date=ge2020")]
    [InlineData("observations after 2020", "Observation?date=gt2020")]
    [InlineData("observations before 2020", "Observation?date=lt2020")]
    [InlineData("observations around 2020", "Observation?date=ap2020")]
    [InlineData("observations approximately 2020", "Observation?date=ap2020")]
    [InlineData("observations on 2013-03-14", "Observation?date=2013-03-14")]
    [InlineData("observations in 2013", "Observation?date=2013")]
    [InlineData("observations between 2010 and 2011", "Observation?date=ge2010&date=le2011")]
    [InlineData("observations from 2010 to 2011", "Observation?date=ge2010&date=le2011")]
    [InlineData("observations with value more than 5", "Observation?value-quantity=gt5")]
    [InlineData("observations with value greater than 5", "Observation?value-quantity=gt5")]
    [InlineData("observations with value less than 5", "Observation?value-quantity=lt5")]
    [InlineData("observations with value under 5", "Observation?value-quantity=lt5")]
    [InlineData("observations with value at least 5", "Observation?value-quantity=ge5")]
    [InlineData("observations with value at most 5", "Observation?value-quantity=le5")]
    [InlineData("observations with value about 5", "Observation?value-quantity=ap5")]
    [InlineData("observations with value around 5", "Observation?value-quantity=ap5")]
    [InlineData("observations with value from 4 to 6", "Observation?value-quantity=ge4&value-quantity=le6")]
    [InlineData("observations with value 5 or over", "Observation?value-quantity=ge5")]
    [InlineData("observations with value 5 or more", "Observation?value-quantity=ge5")]
    [InlineData("observations with value 5 or under", "Observation?value-quantity=le5")]
    [InlineData("observations with value 5 or less", "Observation?value-quantity=le5")]
    [InlineData("observations with value 5 mg or more", "Observation?value-quantity=ge5||mg")]
    [InlineData("observations with value > 5", "Observation?value-quantity=gt5")]
    [InlineData("observations with value >5", "Observation?value-quantity=gt5")]
    [InlineData("observations with value >=5", "Observation?value-quantity=ge5")]
    [InlineData("observations with value < 5", "Observation?value-quantity=lt5")]
    [InlineData("observations with value <5", "Observation?value-quantity=lt5")]
    [InlineData("observations with value <= 5", "Observation?value-quantity=le5")]
    [InlineData("observations with value >5.4mg", "Observation?value-quantity=gt5.4||mg")]
    [InlineData("observations with value 5", "Observation?value-quantity=5")]
    [InlineData("observations whose value is over 5", "Observation?value-quantity=gt5")]
    [InlineData("observations whose value is 5 or more", "Observation?value-quantity=ge5")]
    [InlineData("risk assessments with probability at least 0.5", "RiskAssessment?probability=ge0.5")]
    [InlineData("risk assessments whose probability is under 0.5", "RiskAssessment?probability=lt0.5")]
    [InlineData("risk assessments with probability between 0.2 and 0.5", "RiskAssessment?probability=ge0.2&probability=le0.5")]
    [InlineData("risk assessments with probability >0.5", "RiskAssessment?probability=gt0.5")]
    [InlineData("risk assessments with probability 0.5 or more", "RiskAssessment?probability=ge0.5")]
    [InlineData("risk assessments with probability 0.5", "RiskAssessment?probability=0.5")]
    [InlineData("patients with birthdate after 1980", "Patient?birthdate=gt1980")]
    [InlineData("patients with birthdate 1980", "Patient?birthdate=1980")]
    [InlineData("patients with date of birth before 1980", "Patient?birthdate=lt1980")]
    [InlineData("patients whose birthdate is after 1980", "Patient?birthdate=gt1980")]
    [InlineData("patients whose DOB is on or before 1980-06", "Patient?birthdate=le1980-06")]
    [InlineData("patients born over 1980", "Patient?birthdate=gt1980")]
    [InlineData("patients born 1980", "Patient?birthdate=1980")]
    [InlineData("patients born in 1980", "Patient?birthdate=1980")]
    [InlineData("patients born >1980", "Patient?birthdate=gt1980")]
    [InlineData("observations with date after 2020", "Observation?date=gt2020")]
    [InlineData("observations with value-quantity over 5", "Observation?value-quantity=gt5")]
    [InlineData("observations with value quantity over 5 mg", "Observation?value-quantity=gt5||mg")]
    [InlineData("observations with value date after 2020", "Observation?value-date=gt2020")]
    [InlineData("observations with value-date in 2020", "Observation?value-date=2020")]
    [InlineData("conditions with onset date after 2020", "Condition?onset-date=gt2020")]
    [InlineData("conditions with onset age over 5 years", "Condition?onset-age=gt5||years")]
    public void Comparison_words(string english, string query) => Assert.Equal(query, Query(english));

    // R24: a comparison is never a value.
    [Theory]
    [InlineData("patients with gender over 5", "over")]
    [InlineData("patients with address over 5", "over")]
    [InlineData("patients named over 5", "over")]
    [InlineData("patients named at least 5", "at least")]
    [InlineData("patients named >5", ">5")]
    [InlineData("patients with active over true", "over")]
    [InlineData("observations for patient over 5", "over")]
    [InlineData("observations with code LOINC over 5", "over")]
    public void A_comparison_where_a_value_cannot_be_compared_is_prefix_not_allowed(string text, string at) =>
        Assert.Equal(at, At(text, FailedWith(text, "prefix-not-allowed")));

    [Theory]
    [InlineData("patients named Over", "Over")]
    [InlineData("patients named after", "after")]
    [InlineData("patients named Between and gender male", "Between")]
    [InlineData("patients named at most", "at most")]
    [InlineData("patients named Since", "Since")]
    public void A_comparison_word_alone_as_a_value_is_missing_value_and_suggests_quotes(string text, string at)
    {
        var message = FailedWith(text, "missing-value");
        Assert.Equal(at, At(text, message));
        Assert.Equal([$"\"{at}\""], message.Suggestions);
    }

    [Theory]
    [InlineData("patients named \"Over\"", "Patient?name=Over")]
    [InlineData("patients named May", "Patient?name=May")]
    [InlineData("patients named Born", "Patient?name=Born")]
    [InlineData("patients named Last", "Patient?name=Last")]
    [InlineData("patients named Aged", "Patient?name=Aged")]
    [InlineData("encounters with status on leave", "Encounter?status=onleave")]
    [InlineData("encounters with status in progress", "Encounter?status=in-progress")]
    public void Ordinary_names_and_quoted_comparison_words_are_values(string text, string query) =>
        Assert.Equal(query, Query(text));

    // R25: dates.
    [Theory]
    [InlineData("1980", "1980")]
    [InlineData("1980-01", "1980-01")]
    [InlineData("1980-01-02", "1980-01-02")]
    [InlineData("1980-01-02T10:30:00Z", "1980-01-02T10:30:00Z")]
    [InlineData("1980-01-02T10:30+01:00", "1980-01-02T10:30%2B01:00")]
    [InlineData("1980/01/02", "1980-01-02")]
    [InlineData("1980/1/2", "1980-01-02")]
    [InlineData("2 Jan 1980", "1980-01-02")]
    [InlineData("2nd January 1980", "1980-01-02")]
    [InlineData("31st december 1980", "1980-12-31")]
    [InlineData("Jan 2 1980", "1980-01-02")]
    [InlineData("January 2, 1980", "1980-01-02")]
    [InlineData("2 January, 1980", "1980-01-02")]
    [InlineData("Sept 3 1980", "1980-09-03")]
    [InlineData("May 1980", "1980-05")]
    [InlineData("today", "2026-12-15")]
    [InlineData("yesterday", "2026-12-14")]
    [InlineData("Tomorrow", "2026-12-16")]
    [InlineData("13/02/1980", "1980-02-13")]
    [InlineData("13.02.1980", "1980-02-13")]
    [InlineData("13-02-1980", "1980-02-13")]
    [InlineData("02/13/1980", "1980-02-13")]
    [InlineData("05/05/1980", "1980-05-05")]
    [InlineData("\"2 Jan 1980\"", "1980-01-02")]
    [InlineData("29 Feb 1980", "1980-02-29")]
    [InlineData("0001-01-01", "0001-01-01")]
    [InlineData("9999-12-31", "9999-12-31")]
    public void Date_forms(string date, string literal) =>
        Assert.Equal($"Patient?birthdate={literal}", Query($"patients born {date}"));

    [Theory]
    [InlineData("patients born on 2 Jan", "year")]
    [InlineData("patients born on Jan 2", "year")]
    [InlineData("patients born in May", "year")]
    [InlineData("patients born on 2 Jan 80", "four digits")]
    [InlineData("patients born on 01/02/80", "four digits")]
    [InlineData("patients born on 01/02", "year")]
    [InlineData("patients born after 31/02/1980", "not a real date")]
    [InlineData("patients born on 29 Feb 1981", "not a real date")]
    [InlineData("patients born on 1980-02-30", "not a real date")]
    [InlineData("patients born on 1980-13", "not a date")]
    [InlineData("patients born on 0000", "not a date")]
    [InlineData("patients born on 19800", "not a date")]
    [InlineData("patients born on Smith", "not a date")]
    [InlineData("patients born on \"2 Jan\"", "year")]
    [InlineData("patients born on \"2 Jan 1980 and\"", "not a date")]
    public void A_date_that_cannot_be_read_is_bad_date_and_the_year_is_never_guessed(string text, string words) =>
        Assert.Contains(words, FailedWith(text, "bad-date").Text, StringComparison.Ordinal);

    // R26: day or month first.
    [Theory]
    [InlineData("01.02.1980")]
    [InlineData("01-02-1980")]
    [InlineData("1/2/1980")]
    public void Day_and_month_either_way_round_with_other_separators_is_ambiguous(string date) =>
        Assert.Equal(["Patient?birthdate=gt1980-02-01", "Patient?birthdate=gt1980-01-02"], Readings($"patients born after {date}"));

    [Fact]
    public void Each_reading_of_an_ambiguous_date_has_its_own_note_so_none_is_shown()
    {
        var result = Translate("patients born after 01/02/1980");
        Assert.Empty(result.Messages);
    }

    [Fact]
    public void Another_date_settles_the_order_for_the_whole_request_with_a_note()
    {
        const string text = "patients born after 01/02/1980 and before 13/02/1980";
        var result = Success(text);
        Assert.Equal("Patient?birthdate=gt1980-02-01&birthdate=lt1980-02-13", result.Query!.Readable);
        var note = Assert.Single(result.Messages);
        Assert.Equal(("date-order", Severity.Note, "01/02/1980"), (note.Code, note.Severity, At(text, note)));
        Assert.Equal("01/02/1980 is read as 1 February 1980.", note.Text);
    }

    [Theory]
    [InlineData("patients born after 02/13/1980 and before 01/02/1990", "Patient?birthdate=gt1980-02-13&birthdate=lt1990-01-02")]
    [InlineData("patients born between 01/02/1980 and 13/02/1980", "Patient?birthdate=ge1980-02-01&birthdate=le1980-02-13")]
    [InlineData("patients born after 01/02/1980 and with death-date before 13/02/2000", "Patient?birthdate=gt1980-02-01&death-date=lt2000-02-13")]
    [InlineData("patients born after 13/02/1980 and before 05/05/1990", "Patient?birthdate=gt1980-02-13&birthdate=lt1990-05-05")]
    public void All_dates_of_a_request_use_one_order(string text, string query) => Assert.Equal(query, Query(text));

    [Fact]
    public void Dates_that_need_different_orders_are_bad_date()
    {
        const string text = "patients born after 13/02/1980 and before 02/13/1990";
        var message = FailedWith(text, "bad-date");
        Assert.Equal("02/13/1990", At(text, message));
    }

    [Fact]
    public void Two_dates_that_are_each_either_way_round_give_two_readings_not_four() =>
        Assert.Equal(
            ["Patient?birthdate=gt1980-02-01&birthdate=lt1990-04-03", "Patient?birthdate=gt1980-01-02&birthdate=lt1990-03-04"],
            Readings("patients born after 01/02/1980 and before 03/04/1990"));

    // R27: relative periods.
    [Theory]
    [InlineData("observations in the last 7 days", "Observation?date=ge2026-12-08")]
    [InlineData("observations in the past 7 days", "Observation?date=ge2026-12-08")]
    [InlineData("observations in the last day", "Observation?date=ge2026-12-14")]
    [InlineData("observations in the last 2 weeks", "Observation?date=ge2026-12-01")]
    [InlineData("observations in the last week", "Observation?date=ge2026-12-08")]
    [InlineData("observations in the last month", "Observation?date=ge2026-11-15")]
    [InlineData("observations in the last 3 months", "Observation?date=ge2026-09-15")]
    [InlineData("observations in the last year", "Observation?date=ge2025-12-15")]
    [InlineData("observations in the last 2 years", "Observation?date=ge2024-12-15")]
    [InlineData("observations with date in the last 7 days", "Observation?date=ge2026-12-08")]
    [InlineData("patients born in the last 2 years", "Patient?birthdate=ge2024-12-15")]
    public void A_period_in_the_past_is_ge_its_start_with_a_note(string text, string query)
    {
        var result = Success(text);
        Assert.Equal(query, result.Query!.Readable);
        var note = Assert.Single(result.Messages);
        Assert.Equal(("includes-later-dates", Severity.Note), (note.Code, note.Severity));
        Assert.Contains("up to today", note.Text, StringComparison.Ordinal);
        Assert.EndsWith(" up to today", note.Suggestions[0], StringComparison.Ordinal);
    }

    [Fact]
    public void Following_the_note_adds_up_to_today_and_takes_the_note_away()
    {
        const string text = "observations in the last 7 days";
        var note = Assert.Single(Success(text).Messages);
        Assert.Equal("in the last 7 days", At(text, note));
        var fixedText = Replace(text, note);
        Assert.Equal("observations in the last 7 days up to today", fixedText);
        var result = Success(fixedText);
        Assert.Equal("Observation?date=ge2026-12-08&date=le2026-12-15", result.Query!.Readable);
        Assert.Empty(result.Messages);
    }

    [Fact]
    public void An_upper_limit_after_today_keeps_the_note() =>
        Assert.Single(Success("observations in the last 7 days and before 2030").Messages);

    [Theory]
    [InlineData("observations in the next 7 days", "Observation?date=ge2026-12-15&date=le2026-12-22")]
    [InlineData("observations in the next month", "Observation?date=ge2026-12-15&date=le2027-01-15")]
    [InlineData("observations in the next 2 hours", "Observation?date=ge2026-12-15T09:00:00Z&date=le2026-12-15T11:00:00Z")]
    public void A_period_in_the_future_is_ge_today_and_le_its_end(string text, string query)
    {
        var result = Success(text);
        Assert.Equal(query, result.Query!.Readable);
        Assert.Empty(result.Messages);
    }

    [Fact]
    public void A_period_in_hours_is_a_UTC_time()
    {
        var result = Success("observations in the last 24 hours");
        Assert.Equal("Observation?date=ge2026-12-14T09:00:00Z", result.Query!.Readable);
        Assert.Equal("includes-later-dates", Assert.Single(result.Messages).Code);
    }

    [Theory]
    [InlineData("observations last week", "in the last 7 days")]
    [InlineData("observations this week", "in the last 7 days")]
    [InlineData("observations this month", "in the last month")]
    [InlineData("observations last month", "in the last month")]
    [InlineData("observations last year", "in the last year")]
    [InlineData("observations next week", "in the next 7 days")]
    [InlineData("observations last 7 days", "in the last 7 days")]
    [InlineData("observations with date last week", "in the last 7 days")]
    [InlineData("observations since last week", "in the last 7 days")]
    [InlineData("patients born this year", "in the last year")]
    public void A_period_whose_start_is_unclear_is_not_read(string text, string suggestion)
    {
        var message = FailedWith(text, "bad-date");
        Assert.Equal(suggestion, message.Suggestions[0]);
    }

    [Fact]
    public void Today_is_the_callers_local_date()
    {
        var plusTwo = TimeZoneInfo.CreateCustomTimeZone("Test+2", TimeSpan.FromHours(2), "Test+2", "Test+2");
        var late = At(new DateTimeOffset(2026, 12, 15, 23, 30, 0, TimeSpan.Zero), plusTwo);
        Assert.Equal("Patient?birthdate=2026-12-16", Query("patients born today", late));
        Assert.Equal("Patient?birthdate=le1966-12-16", Query("patients aged 60 or over", late));
        Assert.Equal("Observation?date=ge2026-12-15T22:30:00Z", Query("observations in the last 1 hour", late));
    }

    [Theory]
    [InlineData("observations in the last 0 days")]
    [InlineData("observations in the last 99999999999999999999 days")]
    [InlineData("observations in the last 100000000 years")]
    [InlineData("observations in the last 7")]
    [InlineData("observations in the last")]
    public void A_period_that_cannot_be_read_is_bad_date(string text) => FailedWith(text, "bad-date");

    // Dates near year 1 and 9999 are errors, never exceptions.
    [Theory]
    [InlineData("0001-01-01T00:00:00Z", "observations in the last 7 days")]
    [InlineData("0001-01-01T00:00:00Z", "observations in the last 24 hours")]
    [InlineData("0001-01-01T00:00:00Z", "observations in the last month")]
    [InlineData("0001-01-01T00:00:00Z", "patients born yesterday")]
    [InlineData("0001-06-01T00:00:00Z", "patients aged over 0")]
    [InlineData("9999-12-31T23:00:00Z", "observations in the next 7 days")]
    [InlineData("9999-12-31T23:00:00Z", "observations in the next 2 hours")]
    [InlineData("9999-12-31T23:00:00Z", "observations in the next year")]
    [InlineData("9999-12-31T23:00:00Z", "patients born tomorrow")]
    public void Dates_that_leave_the_calendar_are_errors(string now, string text)
    {
        var result = Translate(text, At(DateTimeOffset.Parse(now, System.Globalization.CultureInfo.InvariantCulture)));
        Assert.Equal(Outcome.Failed, result.Outcome);
        Assert.Contains(result.Messages, m => m.Severity == Severity.Error);
    }

    [Theory]
    [InlineData("0001-01-01T00:00:00Z", "patients born today", "Patient?birthdate=0001-01-01")]
    [InlineData("9999-12-31T00:00:00Z", "patients born today", "Patient?birthdate=9999-12-31")]
    [InlineData("0002-06-01T00:00:00Z", "patients aged under 1", "Patient?birthdate=gt0001-06-01")]
    [InlineData("9999-12-31T00:00:00Z", "observations in the last 7 days up to today", "Observation?date=ge9999-12-24&date=le9999-12-31")]
    public void Dates_at_the_ends_of_the_calendar_work(string now, string text, string query) =>
        Assert.Equal(query, Query(text, At(DateTimeOffset.Parse(now, System.Globalization.CultureInfo.InvariantCulture))));

    // R28: ages.
    [Theory]
    [InlineData("patients aged 60", "Patient?birthdate=gt1965-12-15&birthdate=le1966-12-15")]
    [InlineData("patients aged between 18 and 65", "Patient?birthdate=le2008-12-15&birthdate=gt1960-12-15")]
    [InlineData("patients aged at least 18", "Patient?birthdate=le2008-12-15")]
    [InlineData("patients aged at most 65", "Patient?birthdate=gt1960-12-15")]
    [InlineData("patients aged 60 or under", "Patient?birthdate=gt1965-12-15")]
    [InlineData("patients aged 60 or less", "Patient?birthdate=gt1965-12-15")]
    [InlineData("patients aged 60 or more", "Patient?birthdate=le1966-12-15")]
    [InlineData("patients aged over 60 years", "Patient?birthdate=le1965-12-15")]
    [InlineData("patients aged over 60 years old", "Patient?birthdate=le1965-12-15")]
    [InlineData("patients aged 60 years or over", "Patient?birthdate=le1966-12-15")]
    [InlineData("patients aged 60 years old", "Patient?birthdate=gt1965-12-15&birthdate=le1966-12-15")]
    [InlineData("patients aged more than 60", "Patient?birthdate=le1965-12-15")]
    [InlineData("patients aged less than 18", "Patient?birthdate=gt2008-12-15")]
    [InlineData("patients aged >60", "Patient?birthdate=le1965-12-15")]
    [InlineData("patients aged under 1", "Patient?birthdate=gt2025-12-15")]
    [InlineData("patients aged 0", "Patient?birthdate=gt2025-12-15&birthdate=le2026-12-15")]
    [InlineData("patients aged over 2024", "Patient?birthdate=le0001-12-15")]
    public void Ages_are_completed_years(string text, string query) => Assert.Equal(query, Query(text));

    [Fact]
    public void Ages_on_29_February()
    {
        var leap = At(new DateTimeOffset(2028, 2, 29, 9, 0, 0, TimeSpan.Zero));
        Assert.Equal("Patient?birthdate=le1968-02-29", Query("patients aged 60 or over", leap));
        Assert.Equal("Patient?birthdate=le1967-02-28", Query("patients aged over 60", leap));
    }

    [Theory]
    [InlineData("patients aged under 6 months", "born after 2026-06-15")]
    [InlineData("patients aged over 2 weeks", "born before 2026-12-01")]
    [InlineData("patients aged at least 10 days", "born on or before 2026-12-05")]
    [InlineData("patients aged 3 months", "birth date")]
    [InlineData("patients aged 60.5", "whole years")]
    [InlineData("patients aged over 2025", "year 1")]
    [InlineData("patients aged over 99999", "year 1")]
    [InlineData("patients aged over 99999999999999999999999", "year 1")]
    [InlineData("patients aged about 60", "over, under")]
    [InlineData("patients aged after 60", "over, under")]
    [InlineData("patients aged sixty", "not an age")]
    public void An_age_that_is_not_in_whole_years_or_leaves_the_calendar_is_an_error(string text, string words) =>
        Assert.Contains(words, FailedWith(text, "bad-value").Text, StringComparison.Ordinal);

    [Theory]
    [InlineData("observations aged over 60", "aged")]
    [InlineData("observations born after 1980", "born")]
    public void Born_and_aged_need_a_birth_date(string text, string at) =>
        Assert.Equal(at, At(text, FailedWith(text, "unknown-parameter")));

    // R29: a comparison with no name.
    [Theory]
    [InlineData("patients born after 1980 and before 1990", "Patient?birthdate=gt1980&birthdate=lt1990")]
    [InlineData("patients born after 1980 before 1990", "Patient?birthdate=gt1980&birthdate=lt1990")]
    [InlineData("patients born after 1980, before 1990", "Patient?birthdate=gt1980&birthdate=lt1990")]
    [InlineData("patients with death-date after 2000 and before 2010", "Patient?death-date=gt2000&death-date=lt2010")]
    [InlineData("observations with value over 5 and under 10", "Observation?value-quantity=gt5&value-quantity=lt10")]
    [InlineData("observations with value over 5 mg and under 10 mg", "Observation?value-quantity=gt5||mg&value-quantity=lt10||mg")]
    [InlineData("patients aged over 18 and under 65", "Patient?birthdate=le2007-12-15&birthdate=gt1961-12-15")]
    [InlineData("risk assessments with probability over 0.2 and under 0.5", "RiskAssessment?probability=gt0.2&probability=lt0.5")]
    [InlineData("observations with value-date after 2020 and before 2021", "Observation?value-date=gt2020&value-date=lt2021")]
    [InlineData("observations after 2020 and before 2021", "Observation?date=gt2020&date=lt2021")]
    [InlineData("patients born after 1980 and before 1990 and after 1985", "Patient?birthdate=gt1980&birthdate=lt1990&birthdate=gt1985")]
    [InlineData("patients aged over 18 and in the last 2 years", "Patient?birthdate=le2007-12-15&birthdate=ge2024-12-15")]
    public void A_comparison_with_no_name_repeats_the_one_before(string text, string query) => Assert.Equal(query, Query(text));

    [Fact]
    public void Any_other_clause_ends_the_repeat_so_a_date_word_uses_the_default_date() =>
        Assert.Equal(
            ["Patient?birthdate=gt1980&name=Smith&birthdate=lt1990", "Patient?birthdate=gt1980&name=Smith&death-date=lt1990"],
            Readings("patients born after 1980 and named Smith and before 1990"));

    [Theory]
    [InlineData("practitioners over 60", "over")]
    [InlineData("practitioners named Smith and over 60", "over")]
    [InlineData("observations at least 5", "at least")]
    [InlineData("observations >5", ">5")]
    public void Over_and_under_with_no_name_do_not_start_a_default_date(string text, string at)
    {
        var message = FailedWith(text, "unknown-parameter");
        Assert.Equal(at, At(text, message)[..at.Length]);
    }

    [Theory]
    [InlineData("organizations after 2020")]
    [InlineData("organizations named Acme and since 2020")]
    public void A_date_word_on_a_type_with_no_date_is_unknown_parameter(string text) =>
        Assert.Contains("no date", FailedWith(text, "unknown-parameter").Text, StringComparison.Ordinal);

    [Theory]
    [InlineData("patients in hospital")]
    [InlineData("organizations in england")]
    [InlineData("patients on leave")]
    public void In_and_on_with_no_date_give_only_a_general_failure(string text) =>
        Assert.Equal("unknown-word", FailedWith(text, "unknown-word").Code);

    // R34: a repeat stays on the same parameter.
    [Theory]
    [InlineData("observations with value over 5 after 2020", "Observation?value-quantity=gt5&date=gt2020")]
    [InlineData("observations with value over 5 and since 2020", "Observation?value-quantity=gt5&date=ge2020")]
    [InlineData("observations with value over 5 since 2 Jan 2020", "Observation?value-quantity=gt5&date=ge2020-01-02")]
    [InlineData("observations with value over 5 and after 2020-01-01", "Observation?value-quantity=gt5&date=gt2020-01-01")]
    [InlineData("observations with value over 5 and on 2 Jan 2020", "Observation?value-quantity=gt5&date=2020-01-02")]
    [InlineData("observations with value over 5 and in 2020", "Observation?value-quantity=gt5&date=2020")]
    [InlineData("observations with value over 5 and until 2020", "Observation?value-quantity=gt5&date=le2020")]
    [InlineData(
        "observations with value over 5 in the last 7 days up to today",
        "Observation?value-quantity=gt5&date=ge2026-12-08&date=le2026-12-15")]
    [InlineData("observations with value over 5 and from 2 Jan 2020", "Observation?value-quantity=gt5&date=ge2020-01-02")]
    [InlineData("observations with value over 5 and up to 10", "Observation?value-quantity=gt5&value-quantity=le10")]
    [InlineData("observations with value over 5 and about 7", "Observation?value-quantity=gt5&value-quantity=ap7")]
    [InlineData("observations with value over 5 and from 6 to 8", "Observation?value-quantity=gt5&value-quantity=ge6&value-quantity=le8")]
    [InlineData("observations with value over 5 and between 6 and 8", "Observation?value-quantity=gt5&value-quantity=ge6&value-quantity=le8")]
    [InlineData("observations with value over 5 and under 2020", "Observation?value-quantity=gt5&value-quantity=lt2020")]
    [InlineData("observations with value over 5 and starting after 5.4", "Observation?value-quantity=gt5&value-quantity=sa5.4")]
    [InlineData("observations with value-quantity over 5 and since 2 Jan 2020", "Observation?value-quantity=gt5&date=ge2020-01-02")]
    [InlineData("risk assessments with probability over 0.5 after 2020", "RiskAssessment?probability=gt0.5&date=gt2020")]
    [InlineData("risk assessments with probability over 0.5 and up to 0.8", "RiskAssessment?probability=gt0.5&probability=le0.8")]
    public void After_a_number_or_quantity_a_comparison_with_no_name_is_read_by_its_word(string text, string query) =>
        Assert.Equal(query, Query(text));

    [Theory]
    [InlineData("observations with value over 5 and from 2020", "value-quantity=ge2020", "date=ge2020")]
    [InlineData("observations with value over 5 and up to 2020", "value-quantity=le2020", "date=le2020")]
    [InlineData("observations with value over 5 and about 2020", "value-quantity=ap2020", "date=ap2020")]
    [InlineData("observations with value over 5 and between 2020 and 2021", "value-quantity=ge2020&value-quantity=le2021", "date=ge2020&date=le2021")]
    public void After_a_quantity_a_bare_year_after_a_word_for_either_gives_both_readings(string text, string quantity, string date) =>
        Assert.Equal(
            [$"Observation?value-quantity=gt5&{date}", $"Observation?value-quantity=gt5&{quantity}"],
            Readings(text).Order(StringComparer.Ordinal));

    [Theory]
    [InlineData("observations with value after 1980", "Observation?value-date=gt1980")]
    [InlineData("observations with value since 2020", "Observation?value-date=ge2020")]
    [InlineData("observations with value until 2020", "Observation?value-date=le2020")]
    [InlineData("observations with value starting after 5.4", "Observation?value-quantity=sa5.4")]
    [InlineData("observations with value over 1980", "Observation?value-quantity=gt1980")]
    [InlineData("observations with value after 1980 and before 2 Feb 1980", "Observation?value-date=gt1980&value-date=lt1980-02-02")]
    [InlineData("observations with value 2 Jan 1980 and before 2 Feb 1980", "Observation?value-date=1980-01-02&value-date=lt1980-02-02")]
    public void Value_with_a_time_word_and_a_date_or_year_is_the_value_date(string text, string query) =>
        Assert.Equal(query, Query(text));

    [Fact]
    public void A_repeat_of_value_does_not_cross_another_clause() =>
        Assert.Equal("unknown-parameter", Assert.Single(Translate("observations with value over 5 and in list 42 and under 10").Messages).Code);

    // R35: one unit covers a repeat, both ways, with a note.
    [Theory]
    [InlineData("observations with value over 5 mg/dL and under 10", "Observation?value-quantity=gt5||mg/dL&value-quantity=lt10||mg/dL", "10")]
    [InlineData("observations with value over 5 and under 10 mg/dL", "Observation?value-quantity=gt5||mg/dL&value-quantity=lt10||mg/dL", "5")]
    [InlineData(
        "observations with value over 3 UCUM mg and between 4 and 6",
        "Observation?value-quantity=gt3|http://unitsofmeasure.org|mg&value-quantity=ge4|http://unitsofmeasure.org|mg&value-quantity=le6|http://unitsofmeasure.org|mg",
        "4 and 6")]
    [InlineData("observations with value between 4 and 6 mg", "Observation?value-quantity=ge4||mg&value-quantity=le6||mg", "4")]
    [InlineData("observations with value between 4 mg and 6", "Observation?value-quantity=ge4||mg&value-quantity=le6||mg", "6")]
    [InlineData("observations with value-quantity over 5 and under 10 mg", "Observation?value-quantity=gt5||mg&value-quantity=lt10||mg", "5")]
    public void A_shared_unit_has_a_note(string text, string query, string at)
    {
        var result = Success(text);
        Assert.Equal(query, result.Query!.Readable);
        var note = Assert.Single(result.Messages);
        Assert.Equal(("unit-shared", Severity.Note, at), (note.Code, note.Severity, At(text, note)));
        Assert.Contains(" is read as ", note.Text, StringComparison.Ordinal);
    }

    [Fact]
    public void A_unit_at_the_end_covers_every_number_of_the_repeat_before_it()
    {
        const string run = "observations with value over 5 and under 10 and at most 20 mg";
        var shared = Success(run);
        Assert.Equal("Observation?value-quantity=gt5||mg&value-quantity=lt10||mg&value-quantity=le20||mg", shared.Query!.Readable);
        Assert.Equal(["10", "5"], shared.Messages.Select(m => At(run, m)).Order(StringComparer.Ordinal));
        Assert.All(shared.Messages, m => Assert.Equal("unit-shared", m.Code));
    }

    [Theory]
    [InlineData("observations with value over 5 mg/dL and value under 10", "Observation?value-quantity=gt5||mg/dL&value-quantity=lt10")]
    [InlineData("observations with value over 5 mg and under 10 g", "Observation?value-quantity=gt5||mg&value-quantity=lt10||g")]
    [InlineData("observations with value over 5 and under 10", "Observation?value-quantity=gt5&value-quantity=lt10")]
    [InlineData("observations with value between 4 g and 6 mg", "Observation?value-quantity=ge4||g&value-quantity=le6||mg")]
    public void A_unit_is_not_shared_with_a_named_parameter_or_another_unit(string text, string query)
    {
        var result = Success(text);
        Assert.Equal(query, result.Query!.Readable);
        Assert.Empty(result.Messages);
    }

    // R36: everyday forms.
    [Theory]
    [InlineData("observations today", "Observation?date=2026-12-15")]
    [InlineData("observations yesterday", "Observation?date=2026-12-14")]
    [InlineData("appointments tomorrow", "Appointment?date=2026-12-16")]
    [InlineData("patients born today", "Patient?birthdate=2026-12-15")]
    [InlineData("observations with code 1234-5 today", "Observation?code=1234-5&date=2026-12-15")]
    [InlineData("observations with value over 5 today", "Observation?value-quantity=gt5&date=2026-12-15")]
    [InlineData("patients aged 18 and over", "Patient?birthdate=le2008-12-15")]
    [InlineData("patients aged 18 and under", "Patient?birthdate=gt2007-12-15")]
    [InlineData("patients aged 60 or older", "Patient?birthdate=le1966-12-15")]
    [InlineData("patients aged 60 or younger", "Patient?birthdate=gt1965-12-15")]
    [InlineData("patients older than 60", "Patient?birthdate=le1965-12-15")]
    [InlineData("patients aged older than 60", "Patient?birthdate=le1965-12-15")]
    [InlineData("patients younger than 18", "Patient?birthdate=gt2008-12-15")]
    [InlineData("patients aged younger than 18", "Patient?birthdate=gt2008-12-15")]
    [InlineData("patients older than 18 and younger than 65", "Patient?birthdate=le2007-12-15&birthdate=gt1961-12-15")]
    [InlineData("patients aged over 18 and younger than 65", "Patient?birthdate=le2007-12-15&birthdate=gt1961-12-15")]
    [InlineData("patients named Smith older than 60", "Patient?name=Smith&birthdate=le1965-12-15")]
    [InlineData("patients aged 18 and over and named Smith", "Patient?birthdate=le2008-12-15&name=Smith")]
    [InlineData("patients aged 18 and over 65", "Patient?birthdate=gt2007-12-15&birthdate=le2008-12-15&birthdate=le1960-12-15")]
    [InlineData("observations today and in the last 7 days up to today", "Observation?date=2026-12-15&date=ge2026-12-08&date=le2026-12-15")]
    public void Everyday_date_and_age_words(string text, string query) => Assert.Equal(query, Query(text));

    [Theory]
    [InlineData("observations older than 60", "unknown-parameter")]
    [InlineData("observations with value older than 5", null)]
    [InlineData("risk assessments with probability 5 or older", null)]
    public void Older_and_younger_are_only_ages(string text, string? code)
    {
        var result = Translate(text);
        Assert.Equal(Outcome.Failed, result.Outcome);
        if (code is not null)
        {
            Assert.Equal(code, Assert.Single(result.Messages).Code);
        }
    }

    [Theory]
    [InlineData("observations in the last seven days", "in the last 7 days")]
    [InlineData("observations in the past two weeks", "in the past 2 weeks")]
    [InlineData("observations in the next Ten Days", "in the next 10 days")]
    public void A_number_in_words_in_a_period_asks_for_digits(string text, string suggestion)
    {
        var message = FailedWith(text, "bad-date");
        Assert.Contains("digits", message.Text, StringComparison.Ordinal);
        Assert.Equal([suggestion], message.Suggestions);
    }

    [Fact]
    public void A_vague_count_in_a_period_asks_for_digits_with_no_suggestion()
    {
        var message = FailedWith("observations in the last few days", "bad-date");
        Assert.Contains("digits", message.Text, StringComparison.Ordinal);
        Assert.Empty(message.Suggestions);
    }

    [Theory]
    [InlineData("observations with value 19800", "Observation?value-quantity=19800")]
    [InlineData("observations with value over 5 after 7", "Observation?value-quantity=gt5&value-quantity=gt7")]
    [InlineData("observations with value around 2020 and before 2021", "Observation?value-quantity=ap2020&date=lt2021")]
    public void Probed_phrases(string text, string query) => Assert.Equal(query, Query(text));

    [Fact]
    public void A_code_of_digits_and_a_hyphen_is_not_a_date() =>
        Assert.Equal(
            ["Observation?value-concept=1234-5", "Observation?value-string=1234-5"],
            Readings("observations with value 1234-5").Order(StringComparer.Ordinal));

    [Fact]
    public void A_number_is_never_a_unit()
    {
        const string text = "risk assessments with probability between 0.2 0.5";
        var message = FailedWith(text, "unknown-word");
        Assert.Equal("0.5", At(text, message));
        Assert.Contains("and", message.Text, StringComparison.Ordinal);
    }

    // Fix round 1: a number with an exponent is a number, not a number and a unit.
    [Theory]
    [InlineData("observations with value over 1e3", "Observation?value-quantity=gt1e3")]
    [InlineData("observations with value over 1e-3", "Observation?value-quantity=gt1e-3")]
    [InlineData("observations with value over 1E+3", "Observation?value-quantity=gt1E%2B3")]
    [InlineData("observations with value under 2E5 mg", "Observation?value-quantity=lt2E5||mg")]
    [InlineData("observations with value over 1e3mg", "Observation?value-quantity=gt1e3||mg")]
    [InlineData("observations with value 1e3", "Observation?value-quantity=1e3")]
    [InlineData("observations with value-quantity over 1e-3", "Observation?value-quantity=gt1e-3")]
    [InlineData("risk assessments with probability over 1e-3", "RiskAssessment?probability=gt1e-3")]
    public void A_number_with_an_exponent_is_one_number(string text, string query) => Assert.Equal(query, Query(text));

    // R49: what counts as a unit.
    [Theory]
    [InlineData("observations with value over 5 mg", "Observation?value-quantity=gt5||mg")]
    [InlineData("observations with value over 5 MG", "Observation?value-quantity=gt5||MG")]
    [InlineData("observations with value over 120 mmHg", "Observation?value-quantity=gt120||mmHg")]
    [InlineData("observations with value over 5 mg/dL", "Observation?value-quantity=gt5||mg/dL")]
    [InlineData("observations with value over 5 %", "Observation?value-quantity=gt5||%25")]
    [InlineData("observations with value over 70 kg", "Observation?value-quantity=gt70||kg")]
    [InlineData("observations with value over 5 years", "Observation?value-quantity=gt5||years")]
    [InlineData("observations with value over 5 milligrams", "Observation?value-quantity=gt5||milligrams")]
    [InlineData("observations with value over 5 IU", "Observation?value-quantity=gt5||IU")]
    [InlineData("observations with value over 60 bpm", "Observation?value-quantity=gt60||bpm")]
    [InlineData("observations with value over 37 Cel", "Observation?value-quantity=gt37||Cel")]
    [InlineData("observations with value over 5 10*9/L", "Observation?value-quantity=gt5||10*9/L")]
    [InlineData("observations with value over 5 \"tablets\"", "Observation?value-quantity=gt5||tablets")]
    [InlineData("observations with value over 5mg", "Observation?value-quantity=gt5||mg")]
    [InlineData("observations with value over 5 UCUM tablets", "Observation?value-quantity=gt5|http://unitsofmeasure.org|tablets")]
    [InlineData("observations with value 5 kg", "Observation?value-quantity=5||kg")]
    [InlineData("observations with value-quantity between 4 and 6 mmol/L", "Observation?value-quantity=ge4||mmol/L&value-quantity=le6||mmol/L")]
    public void A_unit_is_a_known_unit_a_word_with_a_symbol_a_quoted_or_joined_unit_or_one_after_a_system(string text, string query) =>
        Assert.Equal(query, Query(text));

    [Fact]
    public void A_known_unit_is_shared_with_a_repeat()
    {
        const string text = "observations with value over 5 kg and under 10";
        var result = Success(text);
        Assert.Equal("Observation?value-quantity=gt5||kg&value-quantity=lt10||kg", result.Query!.Readable);
        Assert.Equal("unit-shared", Assert.Single(result.Messages).Code);
    }

    [Theory]
    [InlineData("observations with value over 5 dispensed after 2020", "dispensed")]
    [InlineData("observations with value over 140 systolic", "systolic")]
    [InlineData("observations with value over 5 pills", "pills")]
    [InlineData("observations with value 5 tablets", "tablets")]
    [InlineData("observations with value-quantity over 5 tablets", "tablets")]
    [InlineData("observations with value between 4 and 6 tablets", "tablets")]
    [InlineData("observations with value over 5 kg and under 10 tablets", "tablets")]
    public void A_word_that_is_not_a_known_unit_is_an_error(string text, string word)
    {
        var message = FailedWith(text, "unknown-word");
        Assert.Equal(word, At(text, message));
        Assert.Contains("unit", message.Text, StringComparison.Ordinal);
        Assert.Equal([$"\"{word}\""], message.Suggestions);
    }

    [Fact]
    public void A_word_after_a_number_parameter_is_not_called_a_unit()
    {
        var result = Translate("risk assessments with probability over 0.5 recorded");
        Assert.Equal(Outcome.Failed, result.Outcome);
        Assert.DoesNotContain(result.Messages, m => m.Text.Contains("unit", StringComparison.Ordinal));
    }

    // R31: quantities.
    [Theory]
    [InlineData("observations with value over 5.4mg", "Observation?value-quantity=gt5.4||mg")]
    [InlineData("observations with value over 5%", "Observation?value-quantity=gt5||%25")]
    [InlineData("observations with value over 5 %", "Observation?value-quantity=gt5||%25")]
    [InlineData("observations with value over 5.4 \"mg/dL\"", "Observation?value-quantity=gt5.4||mg/dL")]
    [InlineData("observations with value over 5.4 mg/dL", "Observation?value-quantity=gt5.4||mg/dL")]
    [InlineData("observations with value over 5.4 UCUM \"mg/dL\"", "Observation?value-quantity=gt5.4|http://unitsofmeasure.org|mg/dL")]
    [InlineData("observations with value over 5.4|http://unitsofmeasure.org|mg", "Observation?value-quantity=gt5.4|http://unitsofmeasure.org|mg")]
    [InlineData("observations with value 5.4|http://unitsofmeasure.org|mg", "Observation?value-quantity=5.4|http://unitsofmeasure.org|mg")]
    [InlineData("observations with value-quantity 5.4|http://unitsofmeasure.org|mg", "Observation?value-quantity=5.4|http://unitsofmeasure.org|mg")]
    [InlineData("observations with value between 4 and 6 mg", "Observation?value-quantity=ge4||mg&value-quantity=le6||mg")]
    [InlineData("observations with value between 4 mg and 6", "Observation?value-quantity=ge4||mg&value-quantity=le6||mg")]
    [InlineData("observations with value between 4 g and 6 mg", "Observation?value-quantity=ge4||g&value-quantity=le6||mg")]
    [InlineData("observations with value between 4 and 6 UCUM mg", "Observation?value-quantity=ge4|http://unitsofmeasure.org|mg&value-quantity=le6|http://unitsofmeasure.org|mg")]
    [InlineData("observations with value over 5 for patient 23", "Observation?value-quantity=gt5&patient=23")]
    [InlineData("observations with value over 5 and code 1234-5", "Observation?value-quantity=gt5&code=1234-5")]
    [InlineData("observations with value over 5 \"and\"", "Observation?value-quantity=gt5||and")]
    [InlineData("observations with value over 5 \"for\" for patient 23", "Observation?value-quantity=gt5||for&patient=23")]
    public void Quantities(string text, string query) => Assert.Equal(query, Query(text));

    [Fact]
    public void A_system_with_no_unit_is_missing_value()
    {
        const string text = "observations with value over 5.4 UCUM";
        Assert.Equal("UCUM", At(text, FailedWith(text, "missing-value")));
    }

    [Theory]
    [InlineData("risk assessments with probability over 0.8 mg", "mg")]
    [InlineData("risk assessments with probability over 80%", "80%")]
    public void A_number_parameter_takes_no_unit(string text, string at) =>
        Assert.Equal(at, At(text, FailedWith(text, "bad-value")));

    [Theory]
    [InlineData("observations with value over 1,000", "1000")]
    [InlineData("risk assessments with probability over 1,000.5", "1000.5")]
    public void A_number_with_a_thousands_comma_is_bad_number(string text, string suggestion) =>
        Assert.Equal([suggestion], FailedWith(text, "bad-number").Suggestions);

    [Theory]
    [InlineData("risk assessments with probability over abc")]
    [InlineData("observations with value-quantity over abc")]
    public void A_number_that_is_not_a_number_is_bad_number(string text) => FailedWith(text, "bad-number");

    // R32: value.
    [Theory]
    [InlineData("observations with value 1980", "Observation?value-quantity=1980")]
    [InlineData("observations with value 5 mg", "Observation?value-quantity=5||mg")]
    [InlineData("observations with value 2 Jan 1980", "Observation?value-date=1980-01-02")]
    [InlineData("observations with value after 2 Jan 1980", "Observation?value-date=gt1980-01-02")]
    [InlineData("observations with value 1980-01", "Observation?value-date=1980-01")]
    [InlineData("observations with value today", "Observation?value-date=2026-12-15")]
    [InlineData("observations with value in 1980", "Observation?value-date=1980")]
    [InlineData("observations with value on 2 Jan 1980", "Observation?value-date=1980-01-02")]
    [InlineData("observations with value 13/02/1980", "Observation?value-date=1980-02-13")]
    [InlineData("observations with value in the last 7 days", "Observation?value-date=ge2026-12-08")]
    [InlineData("observations with value between 2 Jan 1980 and 3 Jan 1980", "Observation?value-date=ge1980-01-02&value-date=le1980-01-03")]
    [InlineData("observations with value LOINC LA6576-8", "Observation?value-concept=http://loinc.org|LA6576-8")]
    [InlineData("observations with value http://loinc.org|LA6576-8", "Observation?value-concept=http://loinc.org|LA6576-8")]
    [InlineData("observations with value \"positive\"", "Observation?value-string=positive")]
    [InlineData("observations with value \"5\"", "Observation?value-string=5")]
    [InlineData("observations with value positive", "Observation?value-string=positive")]
    [InlineData("observations with value May", "Observation?value-string=May")]
    [InlineData("observations whose value is positive", "Observation?value-string=positive")]
    [InlineData("observations with component value over 5", "Observation?component-value-quantity=gt5")]
    [InlineData("observations with component value LOINC LA6576-8", "Observation?component-value-concept=http://loinc.org|LA6576-8")]
    [InlineData("observations with combo value over 5 mg", "Observation?combo-value-quantity=gt5||mg")]
    [InlineData("observations with value quantity 5", "Observation?value-quantity=5")]
    [InlineData("observations with value string abc", "Observation?value-string=abc")]
    [InlineData("groups with value abc", "Group?value=abc")]
    [InlineData("naming systems with value 1980", "NamingSystem?value=1980")]
    public void Value_is_chosen_by_the_shape_of_the_value(string text, string query) => Assert.Equal(query, Query(text));

    [Fact]
    public void A_word_of_letters_and_digits_can_be_a_string_or_a_code() =>
        Assert.Equal(
            ["Observation?value-concept=LA6576-8", "Observation?value-string=LA6576-8"],
            Readings("observations with value LA6576-8").Order(StringComparer.Ordinal));

    // R215: a plain word is the text, so a coded value is not found by its code. The warning names the coded parameter and
    // suggests it; the text names no word of the value.
    [Theory]
    [InlineData("observations with value positive", "value positive", "value concept positive", "Observation?value-concept=positive")]
    [InlineData("observations whose value is positive", "value is positive", "value concept is positive", "Observation?value-concept=positive")]
    [InlineData("observations with value positive or negative", "value positive", "value concept positive", "Observation?value-concept=positive,negative")]
    [InlineData("observations with value May and status final", "value May", "value concept May", "Observation?value-concept=May&status=final")]
    [InlineData(
        "patients with an observation with value positive",
        "value positive",
        "value concept positive",
        "Patient?_has:Observation:patient:value-concept=positive")]
    public void A_plain_word_after_value_warns_that_codes_are_not_searched(string text, string at, string suggestion, string query)
    {
        foreach (var translator in new[] { R4, new SearchTranslator(FhirVersion.Stu3) })
        {
            var result = Success(text, translator);
            Assert.Contains("value-string", result.Query!.Readable, StringComparison.Ordinal);
            var message = Assert.Single(result.Messages, m => m.Severity == Severity.Warning);
            Assert.Equal("value-as-text", message.Code);
            Assert.Contains("value-concept", message.Text, StringComparison.Ordinal);
            Assert.DoesNotContain(at.Split(' ')[^1], message.Text, StringComparison.Ordinal);
            Assert.Equal(at, At(text, message));
            Assert.Equal([suggestion], message.Suggestions);
            Assert.Equal(query, Query(Replace(text, message), translator));
        }
    }

    [Theory]
    [InlineData("observations with value \"positive\"")]
    [InlineData("observations with value string abc")]
    [InlineData("observations with value 5 mg")]
    [InlineData("observations with value LOINC LA6576-8")]
    [InlineData("groups with value abc")]
    public void A_value_that_says_its_kind_has_no_warning(string text) =>
        Assert.DoesNotContain(Translate(text).Messages, m => m.Code == "value-as-text");

    [Fact]
    public void A_word_that_can_be_a_code_has_no_warning() =>
        Assert.DoesNotContain(Translate("observations with value LA6576-8").Readings.SelectMany(r => r.Messages), m => m.Code == "value-as-text");

    [Theory]
    [InlineData("observations with value gt5", "over 5")]
    [InlineData("observations with value-quantity gt5", "over 5")]
    [InlineData("observations with value GE5.4", "at least 5.4")]
    [InlineData("observations with value-quantity gt5.4|http://unitsofmeasure.org|mg", "over 5.4|http://unitsofmeasure.org|mg")]
    [InlineData("risk assessments with probability gt0.8", "over 0.8")]
    [InlineData("patients born gt1980", "after 1980")]
    [InlineData("patients with birthdate le1980-01-02", "on or before 1980-01-02")]
    [InlineData("observations with date sa2013-03-14", "starting after 2013-03-14")]
    [InlineData("observations with value eq5", "5")]
    public void A_value_written_as_in_a_query_is_an_error_that_suggests_English(string text, string english) =>
        Assert.Equal([english], FailedWith(text, "bad-value").Suggestions);

    [Theory]
    [InlineData("observations with component value 2 Jan 1980")]
    [InlineData("observations with component value \"abc\"")]
    public void A_value_whose_parameter_is_missing_is_bad_value(string text) => FailedWith(text, "bad-value");

    [Theory]
    [InlineData("observations with value over 2 Jan", "bad-date")]
    [InlineData("observations with value 01/02", "bad-date")]
    [InlineData("observations with value over Smith", "bad-value")]
    [InlineData("observations with value over", "missing-value")]
    public void A_value_that_looks_like_a_date_or_cannot_be_compared_is_not_guessed(string text, string code) =>
        FailedWith(text, code);

    // R33: between.
    [Fact]
    public void Between_gives_two_criteria_with_the_span_of_the_clause()
    {
        const string text = "observations with value between 4 and 6 and code 1234-5";
        var vocabulary = new Vocabulary(FhirDefinitions.For(FhirVersion.R4), new TranslatorOptions());
        var (tokens, _) = Tokenizer.Tokenize(text);
        var draft = Assert.Single(new EnglishParser(vocabulary, text, tokens, FixedClock.Default.GetLocalNow()).Parse());
        var criteria = draft.CriteriaInOrder();
        Assert.Equal(
            ["value-quantity=ge4", "value-quantity=le6", "code=1234-5"],
            criteria.Select(c => Write(c.Criterion)));
        Assert.Equal(["with value between 4 and 6", "with value between 4 and 6", "code 1234-5"], criteria.Select(c => text.Substring(c.Start, c.Length)));
        Assert.Equal("4 and 6", text.Substring(criteria[0].ValueStart, criteria[0].ValueLength));
        Assert.Equal("value", text.Substring(criteria[1].NameStart, criteria[1].NameLength));
    }

    [Theory]
    [InlineData("observations with value between 4", "incomplete")]
    [InlineData("observations with value between 4 or 6", "unknown-word")]
    [InlineData("patients aged between 18", "incomplete")]
    public void Between_needs_both_ends(string text, string code) => FailedWith(text, code);

    [Fact]
    public void A_validator_message_about_a_criterion_of_between_points_at_the_clause()
    {
        var extra = new ParameterDefinition("Observation", "my-date", ParameterType.Date, "A test parameter.", null, false, false, ["dateTime"], [], [], []);
        var translator = new SearchTranslator(FhirVersion.R4, new TranslatorOptions { Clock = FixedClock.Default, ExtraParameters = [extra] });
        Assert.Equal("Observation?my-date=ge2010&my-date=le2011", Query("observations with my date between 2010 and 2011", translator));
    }

    // Bad input never throws.
    [Fact]
    public void Random_comparisons_never_throw_and_every_failure_has_an_error_inside_the_text()
    {
        string[] words =
        [
            "patients", "observations", "conditions", "born", "aged", "after", "before", "over", "under", "at", "least",
            "most", "between", "and", "or", "in", "the", "last", "next", "past", "on", "from", "to", "up", "since", "1980",
            "01/02/1980", "13/02/1980", "2", "Jan", "May", "today", "7", "days", "hours", "years", "old", "value", "5.4",
            "mg", "UCUM", "LOINC", ">5", ">", "gt5", "1,000", "99999999999999999999", "0000", "9999-12-31", "with",
            "probability", "\"mg\"", ",", "more", "less", "this", "week", "month", "named", "Smith", "date", "-1",
        ];
        var random = new Random(6);
        var clocks = new[]
        {
            R4,
            At(new DateTimeOffset(1, 1, 1, 0, 0, 0, TimeSpan.Zero)),
            At(new DateTimeOffset(9999, 12, 31, 23, 59, 59, TimeSpan.Zero)),
        };
        for (var i = 0; i < 3_000; i++)
        {
            var text = string.Join(' ', Enumerable.Range(0, random.Next(1, 10)).Select(_ => words[random.Next(words.Length)]));
            var result = clocks[i % clocks.Length].Translate(text);
            Assert.All(result.Messages, m => Assert.InRange(m.Start + m.Length, 0, text.Length));
            if (result.Outcome == Outcome.Failed)
            {
                Assert.Contains(result.Messages, m => m.Severity == Severity.Error);
            }
        }
    }

    [Fact]
    public void Many_comparison_clauses_return_quickly()
    {
        var text = "observations with value over 5" + string.Concat(Enumerable.Repeat(" and under 10", 3_000));
        var watch = System.Diagnostics.Stopwatch.StartNew();
        var result = Translate(text);
        Assert.Equal(Outcome.Success, result.Outcome);
        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(5), $"Took {watch.Elapsed}.");
    }

    [Fact]
    public void Many_ambiguous_dates_stay_within_the_limits()
    {
        var text = "patients born after 01/02/1980" + string.Concat(Enumerable.Repeat(" and before 03/04/1990", 200));
        var result = Translate(text);
        Assert.Equal(Outcome.Ambiguous, result.Outcome);
        Assert.Equal(2, result.Readings.Count);
    }

    private static string Write(Criterion criterion) =>
        HotSearch.Query.QueryWriter.Write(new SearchRequest(FhirVersion.R4, new TypeScope("Observation"), [criterion], [], new ResultOptions())).Readable["Observation?".Length..];
}
