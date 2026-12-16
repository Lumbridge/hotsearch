using System.Reflection;
using HotSearch.Definitions;
using HotSearch.English;
using HotSearch.Query;
using Xunit.Sdk;

namespace HotSearch.Tests.English;

// The way back, from a query to English. English is shown only when it translates to exactly the same request (R156), so
// each test translates it again. The clock is 2026-12-15T09:00Z, in UTC.
public class ExplainTests
{
    private static readonly Dictionary<FhirVersion, SearchTranslator> Translators = Enum.GetValues<FhirVersion>()
        .ToDictionary(v => v, v => new SearchTranslator(v, new TranslatorOptions { Clock = FixedClock.Default }));

    private static readonly SearchTranslator R4 = Translators[FhirVersion.R4];

    private static string English(string query, FhirVersion version = FhirVersion.R4)
    {
        var translator = Translators[version];
        var explained = translator.Explain(query);
        Assert.True(explained.English is not null, $"{query}: {string.Join("; ", explained.Messages.Select(m => m.Code + " " + m.Text))}");
        var back = translator.Translate(explained.English);
        Assert.True(back.Outcome == Outcome.Success, $"{query}: {explained.English}: {back.Outcome}");
        Assert.Equal(explained.Request, back.Request);
        return explained.English;
    }

    [Theory]
    [InlineData("Patient", "patients")]
    [InlineData("Patient?name=Smith", "patients named Smith")]
    [InlineData("Patient?name=Smith&birthdate=gt1980", "patients named Smith and born after 1980")]
    [InlineData("Patient?gender=female&birthdate=ge1980&birthdate=le1990", "female patients born between 1980 and 1990")]
    [InlineData("Patient?active=true&family=Smith,Jones", "active patients with family name Smith or Jones")]
    [InlineData("Patient?birthdate=1980-01-02", "patients born on 1980-01-02")]
    [InlineData("Patient?gender:missing=true", "patients without a gender")]
    [InlineData("Patient?identifier=https://fhir.nhs.uk/Id/nhs-number|9434765919", "patients with NHS number 9434765919")]
    [InlineData("Observation?patient=23", "observations for patient 23")]
    [InlineData("Observation?patient.name=Smith&patient.birthdate=gt1980", "observations for patients named Smith and born after 1980")]
    [InlineData("Observation?patient.name=Smith&status=final", "observations for patients named Smith, and with status final")]
    [InlineData("Observation?code=http://loinc.org|1234-5,http://loinc.org|5678-9", "observations with code LOINC 1234-5 or 5678-9")]
    [InlineData("Observation?value-quantity=gt5.4||mg&status=final", "observations with value over 5.4 mg and status final")]
    [InlineData("Patient?_has:Observation:patient:code=X&_has:Observation:patient:status=final", "patients with an observation with code X and a final observation")]
    [InlineData("Patient?_has:Observation:patient:code-value-quantity=X$gt5", "patients with an observation with code X and value over 5")]
    [InlineData("Patient?general-practitioner.name=Jones&general-practitioner.name=Smith", "patients with a GP named Jones and a GP named Smith")]
    [InlineData("Observation?_include=Observation:encounter", "observations including the encounter")]
    [InlineData("Patient?name=Smith&_revinclude=Observation:patient&_sort=birthdate&_count=10", "patients named Smith, including their observations, sorted by date of birth, 10 per page")]
    [InlineData("Observation?_sort=-date", "observations, newest first")]
    [InlineData("Patient?name=Smith&_summary=count", "how many patients named Smith")]
    [InlineData("Location?_revinclude=Location:partof", "locations including the locations that refer to them via partof")]
    [InlineData("Location?_has:Location:partof:name=X", "locations referred to by a location via partof named X")]
    [InlineData("?_type=Observation,Condition&patient=23", "observations and conditions for patient 23")]
    [InlineData("?_type=Observation", "everything of type observation")]
    [InlineData("?_type=Observation&_tag=x", "everything of type observation tagged x")]
    [InlineData("Practitioner?_elements=name,telecom", "practitioners, returning only name and telecom")]
    [InlineData("Patient?_elements=name,active", "patients, returning only \"name\" and \"active\"")]
    [InlineData("Patient/23/Procedure?status=completed", "completed procedures in the record of patient 23")]
    [InlineData("Location?near=52.48|-1.89|10|km", "locations within 10 km of 52.48,-1.89")]
    [InlineData("Observation?_filter=code eq X or status eq final", "observations matching filter (code eq X or status eq final)")]
    public void Explains(string query, string english) => Assert.Equal(english, English(query));

    // What English cannot say is written as it is in the query.
    [Theory]
    [InlineData("Patient?gender:not=male,female", "patients raw \"gender:not=male,female\"")]
    [InlineData("Patient?x=1", "patients raw \"x=1\"")]
    [InlineData("Patient?name=Smith&x=a%20b%26c", null)]
    [InlineData("Patient?name=Smith&x=100%25", "patients named Smith and raw \"x=100%\"")]
    [InlineData("Observation?component-code=X&component-value-quantity=lt60", "observations with component code X and raw \"component-value-quantity=lt60\"")]
    [InlineData("Patient?_summary=false", "patients raw \"_summary=false\"")]
    [InlineData("Patient?_format=application/fhir%2Bjson", "patients raw \"_format=application/fhir+json\"")]
    public void Writes_the_rest_as_raw(string query, string? english)
    {
        if (english is null)
        {
            // A raw parameter cannot have a & in it (R92).
            var explained = R4.Explain(query);
            Assert.Null(explained.English);
            Assert.NotNull(explained.Request);
            Assert.Contains(explained.Messages, m => m.Code == MessageCodes.NoEnglish);
            return;
        }

        Assert.Equal(english, English(query));
    }

    [Fact]
    public void The_messages_are_those_of_the_reader()
    {
        const string query = "Patient?x=1&name=Smith";
        var explained = R4.Explain(query);
        var message = Assert.Single(explained.Messages);
        Assert.Equal((MessageCodes.UnknownParameter, Severity.Warning), (message.Code, message.Severity));
        Assert.Equal("x=1", query.Substring(message.Start, message.Length));
        Assert.NotNull(explained.English);
    }

    [Theory]
    [InlineData("")]
    [InlineData("Patiant?name=Smith")]
    [InlineData("Patient/23")]
    [InlineData("Patient?gender=purple")]
    [InlineData("Patient?birthdate=yesterday")]
    public void A_query_with_an_error_has_no_English_and_no_request(string query)
    {
        var explained = R4.Explain(query);
        Assert.Null(explained.English);
        Assert.Null(explained.Request);
        Assert.Contains(explained.Messages, m => m.Severity == Severity.Error);
    }

    [Fact]
    public void Null_is_refused()
    {
        Assert.Throws<ArgumentNullException>(() => R4.Explain(null!));
        Assert.Throws<ArgumentNullException>(() => EnglishWriter.Write(null!, FhirDefinitions.For(FhirVersion.R4)));
        Assert.Throws<ArgumentNullException>(() => EnglishWriter.Write(new SearchRequest(FhirVersion.R4, new TypeScope("Patient"), [], [], new ResultOptions()), null!));
    }

    [Fact]
    public void The_request_and_the_definitions_have_one_version() => Assert.Throws<ArgumentException>(() =>
        EnglishWriter.Write(new SearchRequest(FhirVersion.R5, new TypeScope("Patient"), [], [], new ResultOptions()), FhirDefinitions.For(FhirVersion.R4)));

    // R161: the same length limit as Translate, also for the English.
    [Fact]
    public void A_long_query_is_an_error_at_what_is_too_much()
    {
        var query = "Patient?name=" + new string('x', TranslatorOptions.DefaultMaxTextLength);
        var explained = R4.Explain(query);
        Assert.Equal((null, null), (explained.English, explained.Request));
        var message = Assert.Single(explained.Messages);
        Assert.Equal((MessageCodes.TooLong, Severity.Error), (message.Code, message.Severity));
        Assert.Equal((TranslatorOptions.DefaultMaxTextLength, query.Length - TranslatorOptions.DefaultMaxTextLength), (message.Start, message.Length));

        // The query is short enough, but its English is not.
        var brief = new SearchTranslator(FhirVersion.R4, new TranslatorOptions { MaxTextLength = 19 });
        explained = brief.Explain("Patient?name=Smith");
        Assert.Null(explained.English);
        Assert.NotNull(explained.Request);
        Assert.Equal(MessageCodes.NoEnglish, Assert.Single(explained.Messages).Code);
        var reading = Assert.Single(brief.Translate("patient, name Smith").Readings);
        Assert.Equal((string.Empty, MessageCodes.NoEnglish), (reading.English, Assert.Single(reading.Messages).Code));
    }

    [Fact]
    public void Long_queries_end_soon()
    {
        foreach (var query in (string[])[
            "Patient?" + string.Join('&', Enumerable.Range(0, 400).Select(i => $"name=n{i}")),
            "Patient?" + string.Join('&', Enumerable.Range(0, 150).Select(i => $"gender:not=male,female&x=%26{i}")),
            "Patient?name=" + string.Join(',', Enumerable.Range(0, 800).Select(i => $"n{i}")),
            "Observation?" + string.Concat(Enumerable.Repeat("_has:Observation:has-member:", 150)) + "code=x",
            "Patient?" + string.Concat(Enumerable.Repeat("link:Patient.", 300)) + "name=x",
        ])
        {
            var watch = System.Diagnostics.Stopwatch.StartNew();
            var explained = R4.Explain(query);
            // Room for a slow machine; on a fast one each takes well under a second.
            Assert.True(watch.Elapsed < TimeSpan.FromSeconds(30), $"{query[..40]}: {watch.Elapsed}");
            Assert.NotNull(explained.Request);
            if (explained.English is { } english)
            {
                Assert.Equal(explained.Request, R4.Translate(english).Request);
            }
        }
    }

    [Fact]
    public void Any_text_gives_a_result()
    {
        string[] parts =
        [
            "Patient", "Observation", "?", "&", "=", "/", ":", ",", "|", "$", "\\", "\"", "%", "%22", "%5C", "%E2%80%93", "+", "(", ")", " ", "\t", " ", "\ud800", "é",
            "name", "code", "_has:Observation:patient:", "subject.", "subject:Patient.", "_include", "_revinclude", "_sort", "_summary", "_filter", "_type", "_query",
            "*", "gt5", "2020", "Smith", "not", "and", "raw", "http://x", "GET ", "[base]", "_count", "0", "-1", "near", "true",
        ];
        var random = new Random(13);
        foreach (var (version, translator) in Translators)
        {
            for (var i = 0; i < 700; i++)
            {
                var text = (i % 3 == 0 ? string.Empty : "Patient?") + string.Concat(Enumerable.Range(0, random.Next(1, 12)).Select(_ => parts[random.Next(parts.Length)]));
                var explained = translator.Explain(text);
                if (explained.English is { } english)
                {
                    var back = translator.Translate(english);
                    Assert.True(back.Request == explained.Request, $"{version} {text}: {english}");
                }
                else
                {
                    Assert.NotEmpty(explained.Messages);
                }
            }
        }
    }

    // Every English text of the tests of this folder: the request that it gives is written and translated again, and so is
    // each reading of a text with several.
    [Theory]
    [InlineData(FhirVersion.R4)]
    [InlineData(FhirVersion.Stu3)]
    [InlineData(FhirVersion.R5)]
    public void Every_request_of_the_tests_goes_to_English_and_back(FhirVersion version)
    {
        var translator = Translators[version];
        var definitions = FhirDefinitions.For(version);
        var problems = new List<string>();
        var requests = 0;
        foreach (var text in Texts())
        {
            var translation = translator.Translate(text);
            foreach (var reading in translation.Readings)
            {
                requests++;
                foreach (var english in (string[])[reading.English, EnglishWriter.Write(reading.Request, definitions)])
                {
                    var back = translator.Translate(english);
                    if (back.Outcome != Outcome.Success || back.Request != reading.Request)
                    {
                        problems.Add($"{text}\n  {reading.Query.Readable}\n  {english}\n  {back.Outcome} {back.Query?.Readable}");
                    }
                }
            }
        }

        Assert.True(requests > 1000, $"{requests}");
        Assert.True(problems.Count == 0, $"{problems.Count} of {requests}:\n{string.Join("\n", problems.Distinct().Take(20))}");
    }

    // The texts of the [InlineData] rows of the English tests.
    internal static IEnumerable<string> Texts() =>
        typeof(ExplainTests).Assembly.GetTypes()
            .Where(t => t.Namespace == typeof(ExplainTests).Namespace && t != typeof(ExplainTests))
            .OrderBy(t => t.Name, StringComparer.Ordinal)
            .SelectMany(t => t.GetMethods())
            .SelectMany(m => m.GetCustomAttributes<InlineDataAttribute>().SelectMany(a => a.GetData(m)))
            .SelectMany(d => d.Take(1).OfType<string>())
            .Where(t => t.Contains(' ', StringComparison.Ordinal))
            .Distinct(StringComparer.Ordinal);

    // R157: raw is read as the query reader reads it, when that is the same text again.
    [Theory]
    [InlineData("patients raw \"gender=male\"", "Patient?gender=male")]
    [InlineData("patients raw \"name=50%25\"", "Patient?name=50%2525")]
    [InlineData("patients raw \"name=a+b\"", "Patient?name=a%2Bb")]
    [InlineData("observations raw \"code-value-quantity=X$gt5\"", "Observation?code-value-quantity=X$gt5")]
    public void Raw_is_read_where_it_can_be(string text, string query)
    {
        var translation = R4.Translate(text);
        Assert.Equal(query, translation.Query?.Readable);
        Assert.IsType<ParameterCriterion>(Assert.Single(translation.Request!.Criteria));
        Assert.DoesNotContain(translation.Messages, m => m.Code == MessageCodes.PassedThrough);
    }

    // A true-or-false parameter is checked like a code of a fixed list: another value is an error in a query, and raw passes it
    // on unread, with a note (R216).
    [Theory]
    [InlineData("Patient?active=yes", "active")]
    [InlineData("Patient?deceased=maybe", "deceased")]
    public void A_true_or_false_parameter_with_another_value_is_an_error(string query, string code)
    {
        var explained = R4.Explain(query);
        Assert.Null(explained.English);
        var message = Assert.Single(explained.Messages);
        Assert.Equal((MessageCodes.UnknownCode, Severity.Error), (message.Code, message.Severity));
        Assert.Contains(code, message.Text, StringComparison.Ordinal);
        Assert.DoesNotContain(query[(query.IndexOf('=', StringComparison.Ordinal) + 1)..], message.Text, StringComparison.Ordinal);
    }

    [Fact]
    public void Raw_with_a_true_or_false_parameter_and_another_value_is_passed_with_a_note()
    {
        var translation = R4.Translate("patients raw \"active=yes\"");
        Assert.IsType<RawCriterion>(Assert.Single(translation.Request!.Criteria));
        Assert.Equal(MessageCodes.PassedThrough, Assert.Single(translation.Messages).Code);
    }

    [Theory]
    [InlineData("Patient?name=Smith#frag", "patients named Smith", true)]
    [InlineData("Patient?name=Smith%23frag", "patients named Smith#frag", false)]
    public void A_fragment_is_not_part_of_the_search(string query, string english, bool note)
    {
        var explained = R4.Explain(query);
        Assert.Equal(english, explained.English);
        Assert.Equal(note, explained.Messages.Any(m => m.Code == MessageCodes.FragmentLeftOut));
    }

    // An include from a type that the search does not find brings in nothing. Raw that can be read is checked the same way,
    // and has no note (R216).
    [Fact]
    public void An_include_from_another_type_can_match_nothing()
    {
        var explained = R4.Explain("Condition?_include=Observation:patient");
        Assert.NotNull(explained.English);
        var message = Assert.Single(explained.Messages);
        Assert.Equal((MessageCodes.IncludeOfOtherType, Severity.Warning), (message.Code, message.Severity));

        var translation = R4.Translate("conditions raw \"_include=Observation:patient\"");
        Assert.Equal(Outcome.Success, translation.Outcome);
        Assert.Equal("Condition?_include=Observation:patient", translation.Query!.Readable);
        Assert.Equal(MessageCodes.IncludeOfOtherType, Assert.Single(translation.Messages).Code);
    }

    [Theory]
    [InlineData("patients raw \"x=1\"")]
    [InlineData("patients raw \"birthdate=yesterday\"")]
    [InlineData("patients raw \"name=a,,b\"")]
    public void Other_raw_text_is_passed_as_it_is(string text)
    {
        var translation = R4.Translate(text);
        Assert.IsType<RawCriterion>(Assert.Single(translation.Request!.Criteria));
        Assert.Contains(translation.Messages, m => m.Code == MessageCodes.PassedThrough);
    }

    [Theory]
    [InlineData("patients raw \"_include:iterate=Patient:organization\"", "Patient?_include:iterate=Patient:organization")]
    [InlineData("patients raw \"_revinclude=Observation:*\"", "Patient?_revinclude=Observation:*")]
    [InlineData("patients raw \"_summary=false\"", "Patient?_summary=false")]
    [InlineData("patients raw \"_pretty=false\"", "Patient?_pretty=false")]
    [InlineData("patients named Smith, raw \"_include:iterate=Observation:device\", 10 per page", "Patient?name=Smith&_include:iterate=Observation:device&_count=10")]
    public void A_held_name_with_no_English_is_read_into_its_own_place(string text, string query)
    {
        var translation = R4.Translate(text);
        Assert.True(translation.Outcome == Outcome.Success, string.Join("; ", translation.Messages.Select(m => m.Text)));
        Assert.Equal(query, translation.Query!.Readable);
        Assert.DoesNotContain(translation.Request!.Criteria, c => c is RawCriterion);
    }

    // The English that a refused option suggests translates to that option (R112, R156).
    [Theory]
    [InlineData("_sort=code:text", FhirVersion.R5)]
    [InlineData("_sort=date:asc", FhirVersion.R4)]
    [InlineData("_sort=first", FhirVersion.R4)]
    [InlineData("_sort=-date", FhirVersion.R4)]
    [InlineData("_elements=valueQuantity", FhirVersion.R4)]
    [InlineData("_elements=value[x]", FhirVersion.R4)]
    [InlineData("_elements=Observation.code", FhirVersion.R4)]
    [InlineData("_maxresults=10", FhirVersion.R5)]
    [InlineData("_include=Observation:encounter", FhirVersion.R4)]
    [InlineData("_total=accurate", FhirVersion.R4)]
    public void A_suggested_phrase_is_right(string option, FhirVersion version)
    {
        var translator = Translators[version];
        var text = $"observations raw \"{option}\"";
        var translation = translator.Translate(text);
        if (translation.Outcome == Outcome.Success)
        {
            Assert.Equal($"Observation?{option}", translation.Query!.Readable);
            return;
        }

        var message = Assert.Single(translation.Messages);
        Assert.Equal(MessageCodes.BadRaw, message.Code);
        foreach (var suggestion in message.Suggestions)
        {
            var fixedText = string.Concat(text.AsSpan(0, message.Start), suggestion, text.AsSpan(message.Start + message.Length));
            Assert.Equal($"Observation?{option}", translator.Translate(fixedText).Query?.Readable);
        }
    }

    // A comma alone does not say whose condition the next one is: where the linked resource could have it too, what is said about
    // that resource is in brackets.
    [Theory]
    [InlineData("Encounter?patient.gender=male&identifier=X1", "encounters for (patients with gender male) and with identifier X1")]
    [InlineData("Observation?patient.name=Smith&_id=5", "observations for (patients named Smith) and with id 5")]
    [InlineData("Observation?patient.name=Smith&_lastUpdated=gt2026", "observations for (patients named Smith) and updated after 2026")]
    [InlineData("Observation?patient.name=Smith&_tag=x", "observations for (patients named Smith) and tagged x")]
    [InlineData("Patient?organization.name=Acme&identifier=X1", "patients with (an organization named Acme) and identifier X1")]
    [InlineData("Practitioner?_has:Encounter:practitioner:patient.name=Smith&name=Jones", "practitioners with (an encounter for patients named Smith) and named Jones")]
    [InlineData("Observation?device:Device._id:missing=false&patient=5", "observations with (a device) and for patient 5")]

    // The linked resource has no such condition, so the comma stays.
    [InlineData("Observation?patient.name=Smith&status=final", "observations for patients named Smith, and with status final")]
    [InlineData("Observation?patient.name=Smith&_sort=-date", "observations for patients named Smith, newest first")]

    // "a ... and a ..." names two of them beside each other.
    [InlineData("Patient?_has:Observation:patient:code=X&_has:Observation:patient:status=final", "patients with an observation with code X and a final observation")]
    public void A_condition_after_a_linked_resource_is_clear(string query, string english) => Assert.Equal(english, R4.Explain(query).English);

    // The readings of one text share the work of checking their English, so that many of them do not take long. The test counts
    // that work, in steps of the parser, and not the time, which depends on the machine. The most is the limit of the writer and
    // the length of a last text; it takes about 300 ms in Release on a fast machine. What a text gives is kept, so no text is
    // translated back twice.
    private const int MostWork = 400_000 + TranslatorOptions.DefaultMaxTextLength;

    [Theory]
    [InlineData("patients", " and with an observation with code C{0} and status final", 4)]
    [InlineData("patients", " and with an observation with code C{0} and status final", 8)]
    [InlineData("patients", " and with an observation with code C{0} and status final", 20)]
    [InlineData("observations for patients named S", " and with an encounter with status finished and class C{0}", 3)]
    [InlineData("observations for patients named S", " and with an encounter with status finished and class C{0}", 12)]
    [InlineData("observations for patients named S", " and with an encounter with status finished and class C{0}", 40)]
    public void The_English_of_many_readings_does_not_take_long(string start, string group, int count)
    {
        var groups = string.Concat(Enumerable.Range(0, count).Select(i => string.Format(System.Globalization.CultureInfo.InvariantCulture, group, i)));
        var text = start + (start == "patients" ? groups[" and".Length..] : groups);
        var translation = R4.Translate(text);
        var vocabulary = new Vocabulary(FhirDefinitions.For(FhirVersion.R4), new TranslatorOptions());
        var texts = new ReadBacks(vocabulary, TranslatorOptions.DefaultMaxTextLength);
        _ = new SentenceWriter(vocabulary, texts).WriteAll([.. translation.Readings.Select(r => r.Request)]).ToList();
        Assert.True(texts.Used <= MostWork, $"{texts.Used} steps");
        Assert.Equal(0, texts.Repeated);
        Assert.Equal(Outcome.Ambiguous, translation.Outcome);
        foreach (var reading in translation.Readings)
        {
            // What was not checked is not shown, and a message says so.
            Assert.Equal(reading.English.Length == 0, reading.Messages.Any(m => m.Code == MessageCodes.NoEnglish));
            if (reading.English.Length > 0)
            {
                Assert.Equal(reading.Request, R4.Translate(reading.English).Request);
            }
        }
    }

    // Up to eight groups, each of the 32 readings has English.
    [Theory]
    [InlineData(4)]
    [InlineData(8)]
    public void Many_readings_have_English(int count)
    {
        var text = "patients with " + string.Join(" and with ", Enumerable.Range(0, count).Select(i => $"an observation with code C{i} and status final"));
        Assert.DoesNotContain(R4.Translate(text).Readings, r => r.English.Length == 0);
    }

    // A single reading has English, also when it is long and no part of it has the nicest form.
    [Fact]
    public void A_long_success_has_English()
    {
        foreach (var text in (string[])[
            "patients raw \"_list=a/0\"" + string.Concat(Enumerable.Range(1, 200).Select(i => $", raw \"_list=a/{i}\"")),
            "patients" + string.Concat(Enumerable.Range(1, 90).Select(i => $" raw \"gender:not=male,female\" and raw \"x=%{i}\" and"))[..^4],
        ])
        {
            var translation = R4.Translate(text);
            Assert.Equal(Outcome.Success, translation.Outcome);
            Assert.NotEmpty(translation.Readings[0].English);
        }
    }

    // R181: what only one reading has is with that reading.
    [Theory]
    [InlineData("observations for patients with an observation with code K1 and status final", "may-match-different-records", null)]
    [InlineData("male patients named Jones and with gender female or with gender female", "never-matches", "Patient?gender=male&name=Jones&gender=female")]
    [InlineData("observations with value over 5 mg and status final or code X", "filter-quantity", null)]
    public void A_reading_has_its_own_messages(string text, string code, string? query)
    {
        var translation = R4.Translate(text);
        Assert.Equal(Outcome.Ambiguous, translation.Outcome);
        Assert.DoesNotContain(translation.Messages, m => m.Code == code);
        var having = translation.Readings.Where(r => r.Messages.Any(m => m.Code == code)).ToList();
        Assert.NotEmpty(having);
        Assert.True(having.Count < translation.Readings.Count);
        if (query is not null)
        {
            Assert.Contains(having, r => r.Query.Readable == query);
        }
    }

    [Fact]
    public void A_single_reading_has_no_messages_of_its_own()
    {
        var translation = R4.Translate("observations for patients named Smith");
        Assert.NotEmpty(translation.Messages);
        Assert.Empty(Assert.Single(translation.Readings).Messages);
    }
}
