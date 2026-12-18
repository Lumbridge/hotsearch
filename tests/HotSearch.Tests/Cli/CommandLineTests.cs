using System.Reflection;
using HotSearch.Cli;

namespace HotSearch.Tests.Cli;

public sealed partial class CommandLineTests
{
    // A small statement: Patient with name only.
    private const string PatientNameOnly = """
        {
          "resourceType": "CapabilityStatement",
          "status": "active",
          "kind": "instance",
          "fhirVersion": "4.0.1",
          "format": ["json"],
          "rest": [
            {
              "mode": "server",
              "resource": [
                { "type": "Patient", "searchParam": [ { "name": "name", "type": "string" } ] }
              ]
            }
          ]
        }
        """;

    private sealed record Ran(int Code, string Out, string Err)
    {
        public string[] OutLines => Lines(Out);

        public string[] ErrLines => Lines(Err);

        private static string[] Lines(string text) => text.Length == 0 ? [] : text.TrimEnd('\r', '\n').Split(["\r\n", "\n"], StringSplitOptions.None);
    }

    private static Ran Run(string[] args, string input = "", bool showPrompt = false) => Run(args, new StringReader(input), showPrompt);

    private static Ran Run(string[] args, TextReader input, bool showPrompt = false, string newLine = "\n")
    {
        var output = new StringWriter { NewLine = newLine };
        var error = new StringWriter { NewLine = newLine };
        var code = Program.Run(args, input, output, error, showPrompt);
        return new Ran(code, output.ToString(), error.ToString());
    }

    /// <summary>The line under the shown text: the carets of the last message that has them.</summary>
    private static string Carets(Ran result) => result.ErrLines.Last(l => l.Contains('^', StringComparison.Ordinal));

    /// <summary>A new folder, deleted afterwards, for a test that needs a file.</summary>
    private sealed class TempFolder : IDisposable
    {
        private readonly DirectoryInfo _folder = Directory.CreateTempSubdirectory("hotsearch-test-");

        public string Write(string name, string content)
        {
            var path = Path.Combine(_folder.FullName, name);
            File.WriteAllText(path, content);
            return path;
        }

        public string PathOf(string name) => Path.Combine(_folder.FullName, name);

        public void Dispose() => _folder.Delete(true);
    }

    // The result: standard output, exit code 0.

    [Fact]
    public void A_text_prints_only_the_query_on_standard_output()
    {
        var result = Run(["patients named Smith"]);

        Assert.Equal(0, result.Code);
        Assert.Equal(["Patient?name=Smith"], result.OutLines);
        Assert.Equal("", result.Err);
    }

    [Fact]
    public void A_warning_goes_to_standard_error_and_the_code_stays_0()
    {
        var result = Run(["observations with code headache"]);

        Assert.Equal(0, result.Code);
        Assert.Equal(["Observation?code=headache"], result.OutLines);
        Assert.Contains("warning: ", result.Err);
        Assert.Contains("headache", result.Err);
    }

    // Not understood: exit code 1, messages with carets.

    [Fact]
    public void A_text_that_is_not_understood_returns_1_with_carets_under_the_words_on_standard_error()
    {
        var result = Run(["pateints named Smith"]);

        Assert.Equal(1, result.Code);
        Assert.Equal("", result.Out);
        Assert.Contains("  pateints named Smith", result.ErrLines);
        Assert.Contains("  ^^^^^^^^", result.ErrLines);
        Assert.Contains(result.ErrLines, l => l.StartsWith("error: ", StringComparison.Ordinal));
        Assert.Contains(result.ErrLines, l => l.Contains("patients", StringComparison.Ordinal) && l.Contains("Suggestion", StringComparison.Ordinal));
    }

    [Fact]
    public void A_message_for_the_whole_text_shows_neither_text_nor_carets()
    {
        var result = Run([""]);

        Assert.Equal(1, result.Code);
        Assert.Single(result.ErrLines);
        Assert.DoesNotContain("^", result.Err);
    }

    [Fact]
    public void Carets_count_text_elements_not_utf16_units()
    {
        // The emoji is two UTF-16 units and the e with an accent is two, each is one place on the screen.
        var emoji = Run(["patients named \"\U0001F600\U0001F600\" zzz"]);
        var accent = Run(["patients named \"e\u0301\" zzz"]);

        Assert.Equal("  " + new string(' ', 20) + "^^^", emoji.ErrLines.Last(l => l.Contains('^')));
        Assert.Equal("  " + new string(' ', 19) + "^^^", accent.ErrLines.Last(l => l.Contains('^')));
    }

    [Fact]
    public void Control_characters_are_shown_as_spaces()
    {
        var result = Run(["patients\tnamed Smith zzz\u0007"]);

        Assert.Equal(1, result.Code);
        Assert.DoesNotContain(result.Err, c => char.IsControl(c) && c is not '\n' and not '\r');
        Assert.Contains("  patients named Smith zzz ", result.ErrLines);
    }

    [Fact]
    public void Control_characters_in_a_query_are_percent_encoded()
    {
        var result = Run(["patients named \"Sm\u0001th\""]);

        Assert.Equal(["Patient?name=Sm%01th"], result.OutLines);
    }

    [Fact]
    public void Carets_stay_under_the_words_after_crlf()
    {
        // CR and LF are one text element, but they are shown as two spaces.
        var crlf = Run(["patients\r\nnamed Smith zzz"]);
        var spaces = Run(["patients  named Smith zzz"]);

        Assert.Contains("  patients  named Smith zzz", crlf.ErrLines);
        Assert.Equal(Carets(spaces), Carets(crlf));
    }

    [Fact]
    public void Carets_stay_under_the_words_after_a_control_character_and_an_accent()
    {
        // The bell and the accent are two text elements, but the space that shows the bell takes the accent.
        var bell = Run(["patients named \"a\u0007\u0301b\" zzz"]);
        var space = Run(["patients named \"a \u0301b\" zzz"]);

        Assert.Equal(Carets(space), Carets(bell));
    }

    [Theory]
    [InlineData('\u202A')]
    [InlineData('\u202B')]
    [InlineData('\u202C')]
    [InlineData('\u202D')]
    [InlineData('\u202E')]
    [InlineData('\u2066')]
    [InlineData('\u2067')]
    [InlineData('\u2068')]
    [InlineData('\u2069')]
    [InlineData('\u200E')]
    [InlineData('\u200F')]
    [InlineData('\u061C')]
    public void Bidi_controls_are_shown_as_spaces_and_percent_encoded_in_a_query(char bidi)
    {
        var failed = Run([$"patients named Smith zzz{bidi}"]);
        var query = Run([$"patients named \"Sm{bidi}ith\""]);

        Assert.DoesNotContain(bidi.ToString(), failed.Err, StringComparison.Ordinal);
        Assert.Contains("  patients named Smith zzz ", failed.ErrLines);
        var encoded = Uri.EscapeDataString(bidi.ToString());
        Assert.Equal([$"Patient?name=Sm{encoded}ith"], query.OutLines);
    }

    // Ambiguous: exit code 2.

    [Fact]
    public void An_ambiguous_text_returns_2_prints_nothing_and_lists_each_reading_on_standard_error()
    {
        var result = Run(["patients born after 01/02/1980"]);

        Assert.Equal(2, result.Code);
        Assert.Equal("", result.Out);
        Assert.Contains("Patient?birthdate=gt1980-02-01", result.Err);
        Assert.Contains("Patient?birthdate=gt1980-01-02", result.Err);
        Assert.Contains(result.ErrLines, l => l.StartsWith("  1. ", StringComparison.Ordinal));
        Assert.Contains(result.ErrLines, l => l.StartsWith("  2. ", StringComparison.Ordinal));
    }

    [Fact]
    public void Each_reading_shows_its_english_and_its_own_messages_and_shared_messages_come_once()
    {
        var result = Run(["conditions for patient 23 newest first"]);

        Assert.Equal(2, result.Code);
        var lines = result.ErrLines;
        var first = Array.IndexOf(lines, "  1. Condition?patient=23&_sort=-abatement-date");
        Assert.True(first > 0);
        Assert.Equal("     conditions for patient 23, sorted by abatement date descending", lines[first + 1]);
        Assert.StartsWith("     note: ", lines[first + 2], StringComparison.Ordinal);

        // The note about other links is shared, so it comes once, before the list.
        Assert.Single(lines, l => l.StartsWith("note: ", StringComparison.Ordinal));
        Assert.True(Array.FindIndex(lines, l => l.StartsWith("note: ", StringComparison.Ordinal)) < Array.FindIndex(lines, l => l.StartsWith("ambiguous: ", StringComparison.Ordinal)));
        Assert.Equal(3, lines.Count(l => l.StartsWith("     note: ", StringComparison.Ordinal)));
    }

    [Theory]
    [InlineData("patients born after 01/02/1980")]
    [InlineData("conditions for patient 23 newest first")]
    [InlineData("observations for patients named Smith with identifier X")]
    [InlineData("encounters with a condition")]
    public void The_english_of_each_reading_gives_that_reading(string text)
    {
        var result = Run([text]);

        Assert.Equal(2, result.Code);
        var lines = result.ErrLines;
        var readings = 0;
        for (var i = 0; i < lines.Length; i++)
        {
            var reading = ReadingLine().Match(lines[i]);
            if (!reading.Success)
            {
                continue;
            }

            readings++;
            var english = lines[i + 1].Trim();
            var again = Run([english]);
            Assert.Equal(0, again.Code);
            Assert.Equal([reading.Groups[1].Value], again.OutLines);
        }

        Assert.True(readings >= 2);
    }

    [System.Text.RegularExpressions.GeneratedRegex(@"^  \d+\. (.+)$")]
    private static partial System.Text.RegularExpressions.Regex ReadingLine();

    // explain.

    [Fact]
    public void Explain_warns_when_the_english_has_a_control_character_shown_as_a_space()
    {
        var result = Run(["explain", "Patient?name=a%1Bb"]);

        Assert.Equal(0, result.Code);
        Assert.Equal(["patients named \"a b\""], result.OutLines);
        Assert.Contains(result.ErrLines, l => l.StartsWith("warning: ", StringComparison.Ordinal) && l.Contains("control character", StringComparison.Ordinal));
    }

    [Fact]
    public void Explain_gives_no_such_warning_for_plain_english()
    {
        Assert.Equal("", Run(["explain", "Patient?name=a%20b"]).Err);
    }

    [Fact]
    public void A_reading_warns_when_its_english_has_a_control_character_shown_as_a_space()
    {
        var result = Run(["patients named \"a\u001Bb\" born after 01/02/1980"]);

        Assert.Equal(2, result.Code);
        var lines = result.ErrLines;
        var first = Array.IndexOf(lines, "  1. Patient?name=a%1Bb&birthdate=gt1980-02-01");
        Assert.True(first > 0);
        Assert.Equal("     patients named \"a b\" and born after 1980-02-01", lines[first + 1]);
        Assert.StartsWith("     warning: ", lines[first + 2], StringComparison.Ordinal);
        Assert.Contains("control character", lines[first + 2], StringComparison.Ordinal);
        Assert.Equal(2, lines.Count(l => l.StartsWith("     warning: ", StringComparison.Ordinal)));
    }

    [Fact]
    public void Explain_prints_only_the_english_on_standard_output()
    {
        var result = Run(["explain", "Patient?name=Smith"]);

        Assert.Equal(0, result.Code);
        Assert.Equal(["patients named Smith"], result.OutLines);
        Assert.Equal("", result.Err);
    }

    [Fact]
    public void Explain_shows_a_warning_on_standard_error_with_carets_under_the_query()
    {
        var result = Run(["explain", "Patient?nmae=Smith"]);

        Assert.Equal(0, result.Code);
        Assert.Equal(["patients raw \"nmae=Smith\""], result.OutLines);
        Assert.Contains(result.ErrLines, l => l.StartsWith("warning: ", StringComparison.Ordinal) && l.Contains("nmae", StringComparison.Ordinal));
        Assert.Contains("  Patient?nmae=Smith", result.ErrLines);
        Assert.Contains("          ^^^^^^^^^^", result.ErrLines);
    }

    [Fact]
    public void Explain_of_a_query_with_an_error_prints_nothing_and_returns_1()
    {
        var result = Run(["explain", "Patient?birthdate=foo"]);

        Assert.Equal(1, result.Code);
        Assert.Equal("", result.Out);
        Assert.Contains(result.ErrLines, l => l.StartsWith("error: ", StringComparison.Ordinal) && l.Contains("foo", StringComparison.Ordinal));
        Assert.Contains("  Patient?birthdate=foo", result.ErrLines);
        Assert.Contains("          ^^^^^^^^^^^^^", result.ErrLines);
    }

    [Fact]
    public void Explain_of_a_query_with_no_english_prints_nothing_and_returns_1()
    {
        // A raw parameter cannot hold a &, so this query has no English.
        var result = Run(["explain", "Patient?name=Smith&x=a%20b%26c"]);

        Assert.Equal(1, result.Code);
        Assert.Equal("", result.Out);
        Assert.Contains("English", result.Err);
    }

    [Theory]
    [InlineData("explain")]
    [InlineData("explain|Patient?name=Smith|Patient?name=Jones")]
    public void Explain_takes_exactly_one_query(string args)
    {
        var result = Run(args.Split('|'));

        Assert.Equal(1, result.Code);
        Assert.Equal("", result.Out);
        Assert.Contains("explain", result.Err);
    }

    [Theory]
    [InlineData("--encoded")]
    [InlineData("--post")]
    public void Explain_with_an_option_that_prints_a_query_returns_1(string option)
    {
        var result = Run([option, "explain", "Patient?name=Smith"]);

        Assert.Equal(1, result.Code);
        Assert.Equal("", result.Out);
        Assert.Contains(option, result.Err);
    }

    [Fact]
    public void Explain_uses_the_fhir_version()
    {
        // _source is in R4 and not in STU3.
        var r4 = Run(["explain", "Patient?_source=http://example.org"]);
        var stu3 = Run(["--fhir", "stu3", "explain", "Patient?_source=http://example.org"]);

        Assert.Equal(0, r4.Code);
        Assert.Equal("", r4.Err);
        Assert.Equal(0, stu3.Code);
        Assert.Contains(stu3.ErrLines, l => l.StartsWith("warning: ", StringComparison.Ordinal) && l.Contains("_source", StringComparison.Ordinal));
        Assert.NotEqual(r4.Out, stu3.Out);
    }

    [Fact]
    public void Explain_checks_the_server()
    {
        using var folder = new TempFolder();
        var path = folder.Write("metadata.json", PatientNameOnly);

        var result = Run(["--server", path, "explain", "Patient?birthdate=gt1980"]);
        var missing = Run(["--server", folder.PathOf("none.json"), "explain", "Patient?birthdate=gt1980"]);

        Assert.Equal(0, result.Code);
        Assert.Equal(["patients born after 1980"], result.OutLines);
        Assert.Contains(result.ErrLines, l => l.StartsWith("server warning: ", StringComparison.Ordinal) && l.Contains("birthdate", StringComparison.Ordinal));
        Assert.Equal(1, missing.Code);
        Assert.Equal("", missing.Out);
    }

    [Fact]
    public void At_the_prompt_a_line_explain_explains_its_query()
    {
        var result = Run([], "explain Patient?name=Smith\nEXPLAIN \"Patient?birthdate=gt1980\"\npatients named Jones\nexplain Patient?birthdate=foo\n");

        Assert.Equal(0, result.Code);
        Assert.Equal(["patients named Smith", "patients born after 1980", "Patient?name=Jones"], result.OutLines);
        Assert.Contains("  Patient?birthdate=foo", result.ErrLines);
    }

    [Fact]
    public void At_the_prompt_explain_with_post_is_an_error_for_that_line()
    {
        var result = Run(["--post"], "explain Patient?name=Smith\npatients named Jones\n");

        Assert.Equal(0, result.Code);
        Assert.Equal(["POST Patient/_search", "name=Jones"], result.OutLines);
        Assert.Contains("--post", result.Err);
    }

    [Theory]
    [InlineData("Group?characteristic-value=gender$mixed,owner$Eve")]
    [InlineData("Medication?_contained=false")]
    [InlineData("ValueSet?_summary=false")]
    public void Search_page_examples_that_english_cannot_say_are_explained_with_raw(string query)
    {
        // The rows of 3.1.1.4.17, 3.1.1.5.5 and 3.1.1.5.8 in docs/r4-coverage.md.
        var explained = Run(["explain", query]);

        Assert.Equal(0, explained.Code);
        var english = Assert.Single(explained.OutLines);
        Assert.Contains(" raw \"", english, StringComparison.Ordinal);
        Assert.Equal([query], Run([english]).OutLines);
    }

    [Fact]
    public void A_text_with_one_reading_is_not_ambiguous()
    {
        var result = Run(["patients born after 13/02/1980"]);

        Assert.Equal(0, result.Code);
        Assert.Equal(["Patient?birthdate=gt1980-02-13"], result.OutLines);
    }

    // Options.

    [Theory]
    [InlineData("stu3")]
    [InlineData("R4")]
    [InlineData("r5")]
    [InlineData("Stu3")]
    public void Fhir_takes_each_version_in_any_case(string version)
    {
        var result = Run(["--fhir", version, "params", "Patient"]);
        var sameInLowerCase = Run(["--fhir", version.ToLowerInvariant(), "params", "Patient"]);
        var r4 = Run(["params", "Patient"]);

        Assert.Equal(0, result.Code);
        Assert.Equal(sameInLowerCase.Out, result.Out);
        Assert.Equal(version.Equals("r4", StringComparison.OrdinalIgnoreCase), result.Out == r4.Out);
    }

    [Fact]
    public void Fhir_changes_the_definitions()
    {
        var r4 = Run(["params", "Patient"]);
        var r5 = Run(["--fhir", "r5", "params", "Patient"]);
        var stu3 = Run(["params", "Patient", "--fhir", "stu3"]);

        Assert.NotEqual(r4.Out, r5.Out);
        Assert.NotEqual(r4.Out, stu3.Out);
    }

    [Fact]
    public void An_unknown_fhir_version_returns_1()
    {
        var result = Run(["--fhir", "r6", "patients"]);

        Assert.Equal(1, result.Code);
        Assert.Equal("", result.Out);
        Assert.Contains("r6", result.Err);
        Assert.Contains("stu3", result.Err);
    }

    [Fact]
    public void Encoded_prints_the_encoded_query()
    {
        var plain = Run(["patients named \"Smith, John\""]);
        var encoded = Run(["--encoded", "patients named \"Smith, John\""]);

        Assert.Equal(["Patient?name=Smith\\, John"], plain.OutLines);
        Assert.Equal(["Patient?name=Smith%5C%2C%20John"], encoded.OutLines);
    }

    [Fact]
    public void Post_prints_the_path_and_the_encoded_body()
    {
        var result = Run(["--post", "patients named \"Smith, John\""]);

        Assert.Equal(0, result.Code);
        Assert.Equal(["POST Patient/_search", "name=Smith%5C%2C%20John"], result.OutLines);
    }

    [Fact]
    public void A_server_file_checks_the_query_and_shows_server_messages_for_a_success()
    {
        using var folder = new TempFolder();
        var path = folder.Write("metadata.json", PatientNameOnly);

        var result = Run(["--server", path, "patients born after 1980"]);

        Assert.Equal(0, result.Code);
        Assert.Equal(["Patient?birthdate=gt1980"], result.OutLines);
        Assert.Contains(result.ErrLines, l => l.StartsWith("server warning: ", StringComparison.Ordinal) && l.Contains("birthdate", StringComparison.Ordinal));
        Assert.DoesNotContain("^", result.Err);
    }

    [Fact]
    public void Server_messages_are_not_shown_when_the_text_fails_or_is_ambiguous()
    {
        using var folder = new TempFolder();
        var path = folder.Write("metadata.json", PatientNameOnly);

        var failed = Run(["--server", path, "pateints named Smith"]);
        var ambiguous = Run(["--server", path, "patients born after 01/02/1980"]);

        Assert.Equal(1, failed.Code);
        Assert.Equal(2, ambiguous.Code);
        Assert.DoesNotContain("server", failed.Err);
        Assert.DoesNotContain("server", ambiguous.Err);
    }

    [Fact]
    public void Server_google_uses_the_built_in_profile()
    {
        var get = Run(["--server", "google", "patients named Smith"]);
        var post = Run(["--server", "google", "--post", "patients named Smith"]);

        Assert.Equal(0, get.Code);
        Assert.Equal(["Patient?name=Smith"], get.OutLines);
        Assert.Equal("", get.Err);
        Assert.Equal(0, post.Code);
        Assert.Equal(["POST Patient/_search", "name=Smith"], post.OutLines);
        Assert.Contains(post.ErrLines, l => l.StartsWith("server warning: ", StringComparison.Ordinal) && l.Contains("POST", StringComparison.Ordinal));
    }

    [Fact]
    public void Two_servers_are_checked_together()
    {
        using var folder = new TempFolder();
        var path = folder.Write("metadata.json", PatientNameOnly);

        var result = Run(["--server", path, "--server", "google", "--post", "patients born after 1980"]);

        Assert.Equal(0, result.Code);
        Assert.Contains("birthdate", result.Err);
        Assert.Contains("POST", result.Err);
    }

    [Fact]
    public void A_file_named_google_is_given_with_a_path()
    {
        using var folder = new TempFolder();
        var path = folder.Write("google", PatientNameOnly);

        var file = Run(["--server", path, "patients born after 1980"]);
        var builtIn = Run(["--server", "google", "patients born after 1980"]);

        // The file has only name, so it warns about birthdate; the built-in profile does not.
        Assert.Equal(0, file.Code);
        Assert.Contains(file.ErrLines, l => l.StartsWith("server warning: ", StringComparison.Ordinal) && l.Contains("birthdate", StringComparison.Ordinal));
        Assert.Equal(0, builtIn.Code);
        Assert.Equal("", builtIn.Err);
    }

    [Fact]
    public void Server_applies_to_every_line_of_the_prompt()
    {
        using var folder = new TempFolder();
        var path = folder.Write("metadata.json", PatientNameOnly);

        var result = Run(["--server", path], "patients born after 1980\npatients named Smith\npatients born before 2000\n");

        Assert.Equal(0, result.Code);
        Assert.Equal(["Patient?birthdate=gt1980", "Patient?name=Smith", "Patient?birthdate=lt2000"], result.OutLines);
        Assert.Equal(2, result.ErrLines.Count(l => l.StartsWith("server warning: ", StringComparison.Ordinal)));
    }

    [Fact]
    public void A_text_given_as_the_server_is_read_as_a_file_and_returns_1()
    {
        var result = Run(["--server", "patients named Smith"]);

        Assert.Equal(1, result.Code);
        Assert.Equal("", result.Out);
        Assert.Contains(result.ErrLines, l => l.StartsWith("error: ", StringComparison.Ordinal) && l.Contains("patients named Smith", StringComparison.Ordinal));
    }

    [Fact]
    public void A_folder_given_as_the_server_returns_1()
    {
        using var folder = new TempFolder();
        var path = folder.Write("metadata.json", PatientNameOnly);
        var parent = Path.GetDirectoryName(path)!;

        var result = Run(["--server", parent, "patients"]);

        Assert.Equal(1, result.Code);
        Assert.Equal("", result.Out);
        Assert.Contains("folder", result.Err);
    }

    [Fact]
    public void Server_messages_do_not_name_a_parameter_of_the_code()
    {
        using var folder = new TempFolder();
        var notJson = folder.Write("bad.json", "this is not json");

        var result = Run(["--server", notJson, "patients"]);

        Assert.Equal(1, result.Code);
        Assert.Contains("JSON", result.Err);
        Assert.DoesNotContain("Parameter", result.Err);
        Assert.DoesNotContain("'json'", result.Err);
    }

    [Fact]
    public void Params_checks_the_server_files_too()
    {
        using var folder = new TempFolder();
        var notJson = folder.Write("bad.json", "this is not json");
        var good = folder.Write("metadata.json", PatientNameOnly);

        var missing = Run(["params", "Patient", "--server", folder.PathOf("none.json")]);
        var bad = Run(["--server", notJson, "params", "Patient"]);
        var aFolder = Run(["--server", Path.GetDirectoryName(good)!, "params", "Patient"]);
        var fine = Run(["--server", good, "params", "Patient"]);

        foreach (var result in new[] { missing, bad, aFolder })
        {
            Assert.Equal(1, result.Code);
            Assert.Equal("", result.Out);
            Assert.Contains("server", result.Err);
        }

        Assert.Equal(0, fine.Code);
        Assert.Equal(Run(["params", "Patient"]).Out, fine.Out);
    }

    [Fact]
    public void A_server_file_that_is_missing_or_is_not_a_capability_statement_returns_1()
    {
        using var folder = new TempFolder();
        var notJson = folder.Write("bad.json", "this is not json");
        var notStatement = folder.Write("other.json", "{\"resourceType\":\"Patient\"}");

        var missing = Run(["--server", folder.PathOf("none.json"), "patients"]);
        var bad = Run(["--server", notJson, "patients"]);
        var other = Run(["--server", notStatement, "patients"]);

        foreach (var result in new[] { missing, bad, other })
        {
            Assert.Equal(1, result.Code);
            Assert.Equal("", result.Out);
            Assert.Contains("server", result.Err);
        }
    }

    // R118, one text argument.

    [Fact]
    public void Two_text_arguments_are_an_error_that_says_to_use_quotes()
    {
        var result = Run(["patients", "named", "Smith"]);

        Assert.Equal(1, result.Code);
        Assert.Equal("", result.Out);
        Assert.Contains("quotes", result.Err);
    }

    [Fact]
    public void Two_dashes_end_the_options()
    {
        var result = Run(["--", "--fhir r4 patients"]);

        Assert.Equal(1, result.Code);
        Assert.DoesNotContain("option", result.Err);
        Assert.Contains("--fhir", result.Err);
    }

    [Fact]
    public void A_word_that_looks_like_an_option_is_an_error_and_names_the_two_dashes()
    {
        var result = Run(["--nonsense", "patients"]);

        Assert.Equal(1, result.Code);
        Assert.Equal("", result.Out);
        Assert.Contains("--nonsense", result.Err);
        Assert.Contains(" -- ", result.Err);
    }

    [Theory]
    [InlineData("patients named Smith", "")]
    [InlineData("", "patients named Smith")]
    [InlineData("patients named Smith", " ")]
    public void Two_arguments_when_one_is_empty_say_that_one_is_empty(string first, string second)
    {
        var result = Run([first, second]);

        Assert.Equal(1, result.Code);
        Assert.Equal("", result.Out);
        Assert.Contains("empty", result.Err);
        Assert.DoesNotContain("quotes", result.Err);
    }

    [Theory]
    [InlineData("--fhir")]
    [InlineData("--server")]
    public void An_option_without_a_value_returns_1(string option)
    {
        var result = Run(["patients", option]);

        Assert.Equal(1, result.Code);
        Assert.Equal("", result.Out);
        Assert.Contains(option, result.Err);
    }

    [Fact]
    public void Help_is_a_result_on_standard_output()
    {
        var result = Run(["--help"]);

        Assert.Equal(0, result.Code);
        Assert.Equal("", result.Err);
        Assert.Contains("hotsearch", result.Out);
        Assert.Contains("--post", result.Out);
        Assert.Contains("params", result.Out);
        Assert.Contains("hotsearch [options] explain ", result.Out);

        // The exit codes say what they mean for explain too.
        var codes = Assert.Single(result.OutLines, l => l.StartsWith("Exit codes:", StringComparison.Ordinal));
        Assert.Contains("English", codes, StringComparison.Ordinal);

        // The prompt takes explain too.
        Assert.Contains(result.OutLines, l => l.Contains("explain <query>", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("--version")]
    [InlineData("patients named Smith", "--version")]
    public void Version_is_one_line_with_the_version_of_the_build(params string[] args)
    {
        var result = Run(args);

        // The release workflow sets the version from the tag. The build adds +commit, which is not shown.
        var built = typeof(Program).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()!.InformationalVersion;
        var version = built.Split('+')[0];
        Assert.Matches(@"^\d+\.\d+\.\d+(-[0-9A-Za-z.-]+)?$", version);
        Assert.Equal(0, result.Code);
        Assert.Equal("", result.Err);
        Assert.Equal([$"hotsearch {version}"], result.OutLines);
    }

    [Fact]
    public void Help_lists_the_version_option()
    {
        var result = Run(["--help"]);

        Assert.Contains(result.OutLines, l => l.TrimStart().StartsWith("--version", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("\n")]
    [InlineData("\r\n")]
    public void Help_has_one_kind_of_line_ending(string newLine)
    {
        var result = Run(["--help"], TextReader.Null, newLine: newLine);

        var lines = result.Out.Split(newLine);
        Assert.True(lines.Length > 10);
        Assert.DoesNotContain(lines, l => l.Contains('\r', StringComparison.Ordinal) || l.Contains('\n', StringComparison.Ordinal));
    }

    // The prompt.

    [Fact]
    public void Without_a_text_lines_are_read_until_exit()
    {
        var result = Run([], "patients named Smith\n\n  \nobservations with code headache\nexit\npatients named Never\n");

        Assert.Equal(0, result.Code);
        Assert.Equal(["Patient?name=Smith", "Observation?code=headache"], result.OutLines);
    }

    [Theory]
    [InlineData("EXIT")]
    [InlineData("Exit")]
    [InlineData("  exit  ")]
    public void Exit_is_read_in_any_case_and_with_spaces(string exit)
    {
        var result = Run([], $"patients named Smith\n{exit}\npatients named Never\n");

        Assert.Equal(0, result.Code);
        Assert.Equal(["Patient?name=Smith"], result.OutLines);
        Assert.Equal("", result.Err);
    }

    [Fact]
    public void Lines_that_end_with_crlf_are_read_until_exit()
    {
        var result = Run([], "patients named Smith\r\nexit\r\npatients named Never\r\n");

        Assert.Equal(0, result.Code);
        Assert.Equal(["Patient?name=Smith"], result.OutLines);
        Assert.Equal("", result.Err);
    }

    [Theory]
    [InlineData("utf-8")]
    [InlineData("utf-16")]
    [InlineData("utf-16BE")]
    [InlineData("utf-32")]
    public void Piped_input_with_a_byte_order_mark_is_read_in_its_encoding(string name)
    {
        var encoding = System.Text.Encoding.GetEncoding(name);
        byte[] bytes = [.. encoding.GetPreamble(), .. encoding.GetBytes("patients named Zo\u00EB\r\nexit\r\n")];

        using var input = Program.OpenInput(new MemoryStream(bytes));
        var result = Run([], input);

        Assert.Equal(0, result.Code);
        Assert.Equal(["Patient?name=Zo\u00EB"], result.OutLines);
        Assert.Equal("", result.Err);
    }

    [Fact]
    public void Piped_input_without_a_byte_order_mark_is_read_as_utf8()
    {
        var bytes = new System.Text.UTF8Encoding(false).GetBytes("patients named Zo\u00EB\n");

        using var input = Program.OpenInput(new MemoryStream(bytes));
        var result = Run([], input);

        Assert.Equal(["Patient?name=Zo\u00EB"], result.OutLines);
    }

    [Fact]
    public void Without_a_text_lines_are_read_until_the_end_of_input()
    {
        var result = Run([], "patients named Smith");

        Assert.Equal(0, result.Code);
        Assert.Equal(["Patient?name=Smith"], result.OutLines);
    }

    [Fact]
    public void A_line_that_fails_or_is_ambiguous_does_not_change_the_code_of_the_prompt()
    {
        var result = Run([], "pateints named Smith\npatients born after 01/02/1980\npatients named Smith\n");

        Assert.Equal(0, result.Code);
        Assert.Equal(["Patient?name=Smith"], result.OutLines);
        Assert.Contains("^^^^^^^^", result.Err);
    }

    [Fact]
    public void Options_without_a_text_apply_to_every_line()
    {
        var result = Run(["--post", "--fhir", "r5"], "patients named Smith\npatients named Jones\n");

        Assert.Equal(["POST Patient/_search", "name=Smith", "POST Patient/_search", "name=Jones"], result.OutLines);
    }

    [Fact]
    public void The_prompt_is_shown_only_when_input_is_a_console()
    {
        var console = Run([], "patients named Smith\n", showPrompt: true);
        var pipe = Run([], "patients named Smith\n", showPrompt: false);

        Assert.Contains("hotsearch>", console.Err);
        Assert.Equal("", console.Out.Replace("Patient?name=Smith", "").Trim());
        Assert.Equal("", pipe.Err);
    }

    // params.

    [Fact]
    public void Params_prints_a_line_for_each_parameter_sorted_by_code()
    {
        var result = Run(["params", "Patient"]);

        Assert.Equal(0, result.Code);
        Assert.Equal("", result.Err);
        var codes = result.OutLines.Select(l => l.Split(' ', StringSplitOptions.RemoveEmptyEntries)[0]).ToArray();
        Assert.Equal(codes.Order(StringComparer.Ordinal), codes);
        Assert.Contains("_id", codes);
        Assert.Contains("birthdate", codes);
        var name = Assert.Single(result.OutLines, l => l.StartsWith("name ", StringComparison.Ordinal));
        var columns = name.Split(' ', 3, StringSplitOptions.RemoveEmptyEntries);
        Assert.Equal("string", columns[1]);
        Assert.False(string.IsNullOrWhiteSpace(columns[2]));
    }

    [Fact]
    public void Params_matches_the_type_without_regard_to_case()
    {
        Assert.Equal(Run(["params", "Patient"]).Out, Run(["params", "patient"]).Out);
        Assert.Equal(Run(["params", "DiagnosticReport"]).Out, Run(["params", "DIAGNOSTICREPORT"]).Out);
    }

    [Fact]
    public void Params_for_an_unknown_type_returns_1_with_the_nearest_names()
    {
        var result = Run(["params", "Pateint"]);

        Assert.Equal(1, result.Code);
        Assert.Equal("", result.Out);
        Assert.Contains("Pateint", result.Err);
        Assert.Contains("Patient", result.Err);
    }

    [Fact]
    public void Params_without_a_type_returns_1()
    {
        var result = Run(["params"]);

        Assert.Equal(1, result.Code);
        Assert.Equal("", result.Out);
        Assert.Contains("params", result.Err);
    }

    [Fact]
    public void Sql_prints_the_query()
    {
        var result = Run(["sql", "how many patients", "--dataset", "my-project.fhir_export"]);
        Assert.Equal(0, result.Code);
        Assert.Equal(["SELECT COUNT(*) AS count", "FROM `my-project.fhir_export.Patient` AS t"], result.OutLines);
    }

    [Fact]
    public void A_breakdown_with_fhir_output_points_to_sql()
    {
        var result = Run(["how many patients by gender"]);
        Assert.Equal(1, result.Code);
        Assert.Equal("", result.Out);
        Assert.Contains("A FHIR query cannot count or average by group.", result.Err);
        Assert.Equal("To get SQL, run hotsearch sql with the same text.", result.ErrLines[^1]);
    }

    [Fact]
    public void Sql_writes_a_breakdown()
    {
        var result = Run(["sql", "how many patients by gender", "--dataset", "my-project.fhir_export"]);
        Assert.Equal(0, result.Code);
        Assert.Contains("GROUP BY 1", result.Out);
    }

    [Fact]
    public void Sql_reads_a_query_when_the_text_looks_like_one() =>
        Assert.Contains("WHERE t.gender = 'male'", Run(["sql", "Patient?gender=male"]).Out);

    [Fact]
    public void Sql_with_a_server_is_an_error() =>
        Assert.Equal(1, Run(["sql", "how many patients", "--server", "google"]).Code);

    [Fact]
    public void A_bad_dataset_is_an_error() =>
        Assert.Equal(1, Run(["sql", "how many patients", "--dataset", "x`;DROP"]).Code);

    [Fact]
    public void Stream_reads_views() =>
        Assert.Contains("FROM `PatientView` AS t", Run(["sql", "Patient?gender=male", "--stream"]).Out);

    [Fact]
    public void Stream_needs_sql()
    {
        var result = Run(["params", "Patient", "--stream"]);
        Assert.Equal(1, result.Code);
        Assert.Contains("--stream is for the sql command", result.Err);
    }

    [Fact]
    public void Sql_without_a_dataset_has_bare_table_names() =>
        Assert.Equal(["SELECT COUNT(*) AS count", "FROM `Patient` AS t"], Run(["sql", "how many patients"]).OutLines);

    [Fact]
    public void Sql_parameterized_prints_the_parameters_after_a_blank_line()
    {
        var result = Run(["sql", "Patient?gender=male", "--parameterized"]);
        Assert.Equal(0, result.Code);
        Assert.Contains("\n\n", result.Out);
        Assert.Contains("p1 STRING \"male\"", result.OutLines);
        Assert.DoesNotContain("'male'", result.Out);
    }

    [Fact]
    public void Sql_parameterized_with_several_readings_prints_the_parameters_of_each()
    {
        var result = Run(["sql", "patients born after 01/02/1980", "--parameterized"]);
        Assert.Equal(2, result.Code);
        Assert.Equal("", result.Out);
        Assert.Contains("     p1 DATE \"1980-02-02\"", result.ErrLines);
        Assert.Contains("     p1 DATE \"1980-01-03\"", result.ErrLines);
    }

    [Fact]
    public void Sql_parameterized_writes_a_value_with_a_new_line_on_one_line()
    {
        var result = Run(["sql", "Patient?family=a%0Ab", "--parameterized"]);
        Assert.Equal(0, result.Code);
        Assert.Contains(result.OutLines, l => l.StartsWith("p1 STRING \"", StringComparison.Ordinal) && l.Contains("\\n", StringComparison.Ordinal));
    }

    [Fact]
    public void Sql_with_a_missing_mapping_file_is_an_error()
    {
        var result = Run(["sql", "how many patients", "--mapping", "no-such-mapping.json"]);
        Assert.Equal(1, result.Code);
        Assert.Equal("", result.Out);
        Assert.Contains("no-such-mapping.json", result.Err);
    }

    [Fact]
    public void Sql_with_a_bad_mapping_file_is_an_error()
    {
        using var folder = new TempFolder();
        var result = Run(["sql", "how many patients", "--mapping", folder.Write("m.json", "[1]")]);
        Assert.Equal(1, result.Code);
        Assert.Equal("", result.Out);
        Assert.StartsWith("error:", result.Err, StringComparison.Ordinal);
    }

    [Fact]
    public void Sql_with_a_bad_columns_file_is_an_error()
    {
        using var folder = new TempFolder();
        var result = Run(["sql", "how many patients", "--columns", folder.Write("c.txt", "not a column list")]);
        Assert.Equal(1, result.Code);
        Assert.Equal("", result.Out);
    }

    [Theory]
    [InlineData("Patient?family=%22x%22", "p1 STRING \"\\\"x\\\"\"")]
    [InlineData("Patient?family=x", "p1 STRING \"x\"")]
    [InlineData("Patient?family=%20x", "p1 STRING \" x\"")]
    public void Sql_parameterized_writes_every_value_as_json(string query, string line)
    {
        var result = Run(["sql", query, "--parameterized"]);
        Assert.Equal(0, result.Code);
        Assert.Contains(line, result.OutLines);
    }

    [Theory]
    [InlineData("STRING", "", "\"\"")]
    [InlineData("STRING", "\"x\"", "\"\\\"x\\\"\"")]
    [InlineData("INT64", "12", "12")]
    [InlineData("FLOAT64", "1.5", "1.5")]
    [InlineData("BOOL", "true", "true")]
    [InlineData("DATE", "2024-01-10", "\"2024-01-10\"")]
    [InlineData("INT64", "x", "\"x\"")]
    [InlineData("ARRAY<STRING>", "[\"a\",\"b\"]", "[\"a\",\"b\"]")]
    public void A_parameter_value_is_one_json_value(string type, string value, string expected) =>
        Assert.Equal(expected, SqlCommand.ParameterValue(new HotSearch.BigQuery.SqlParameter("p1", type, value)));

    [Theory]
    [InlineData("--parameterized")]
    [InlineData("--dataset=x")]
    public void A_sql_option_with_another_command_is_an_error(string option)
    {
        var args = option.Contains('=') ? new[] { "params", "Patient", option.Split('=')[0], option.Split('=')[1] } : ["params", "Patient", option];
        var result = Run(args);
        Assert.Equal(1, result.Code);
        Assert.Equal("", result.Out);
        Assert.Contains("sql", result.Err, StringComparison.Ordinal);
    }

    [Fact]
    public void A_sql_option_without_a_command_is_an_error() =>
        Assert.Equal(1, Run(["patients named Smith", "--columns", "x.csv"]).Code);
}
