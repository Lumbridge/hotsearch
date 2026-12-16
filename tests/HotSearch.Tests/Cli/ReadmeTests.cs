using System.Text.RegularExpressions;
using HotSearch.Cli;

namespace HotSearch.Tests.Cli;

/// <summary>Every example in README.md gives what the README says.</summary>
public sealed partial class ReadmeTests
{
    private static readonly string[] Readme =
        File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "README.md")).Split(["\r\n", "\n"], StringSplitOptions.None);

    /// <summary>The rows of the table in the Examples section: the English and the query.</summary>
    public static TheoryData<string, string> Examples()
    {
        var data = new TheoryData<string, string>();
        foreach (var line in Section("## Examples").Where(l => l.StartsWith("| `", StringComparison.Ordinal)))
        {
            var cells = CellBreak().Split(line.Trim().Trim('|'))
                .Select(c => c.Trim().Trim('`').Replace("\\|", "|", StringComparison.Ordinal))
                .ToArray();
            data.Add(cells[0], cells[1]);
        }

        return data;
    }

    /// <summary>Each line that starts with <c>$ hotsearch</c>, as it is written, with the lines shown under it.</summary>
    public static TheoryData<string, string> Runs()
    {
        var data = new TheoryData<string, string>();
        for (var i = 0; i < Readme.Length; i++)
        {
            var trimmed = Readme[i].TrimStart(' ');
            if (!trimmed.StartsWith("$ hotsearch", StringComparison.Ordinal))
            {
                continue;
            }

            var indent = Readme[i][..^trimmed.Length];
            var shown = new List<string>();
            for (var j = i + 1; !Readme[j].Trim().StartsWith("```", StringComparison.Ordinal); j++)
            {
                Assert.StartsWith(indent, Readme[j], StringComparison.Ordinal);
                shown.Add(Readme[j][indent.Length..]);
            }

            data.Add(trimmed["$ hotsearch".Length..], string.Join("\n", shown));
        }

        return data;
    }

    [Fact]
    public void The_readme_has_10_examples_and_shows_each_kind_of_message()
    {
        Assert.Equal(10, Examples().Count);
        var runs = Runs().ToList();
        Assert.Contains(runs, r => ((string)r[0]).StartsWith(" explain ", StringComparison.Ordinal));
        var shown = runs.Select(r => (string)r[1]).ToList();
        foreach (var start in new[] { "error: ", "warning: ", "note: ", "ambiguous: " })
        {
            Assert.Contains(shown, s => s.StartsWith(start, StringComparison.Ordinal));
        }
    }

    [Theory]
    [MemberData(nameof(Examples))]
    public void An_example_gives_the_query_in_the_table(string english, string query)
    {
        var output = new StringWriter();
        var code = Program.Run([english], TextReader.Null, output, new StringWriter());

        Assert.Equal(0, code);
        Assert.Equal(query, output.ToString().TrimEnd('\r', '\n'));
    }

    [Theory]
    [MemberData(nameof(Runs))]
    public void A_run_in_the_readme_prints_what_it_shows(string commandLine, string shown)
    {
        // A terminal shows both streams, in the order they are written.
        var both = new StringWriter { NewLine = "\n" };
        var code = Program.Run(ShellWords(commandLine), TextReader.Null, both, both);

        Assert.Equal(shown, both.ToString().TrimEnd('\n'));
        var expected = shown.StartsWith("ambiguous: ", StringComparison.Ordinal) ? 2
            : shown.Split('\n').Any(l => l.StartsWith("error: ", StringComparison.Ordinal)) ? 1
            : 0;
        Assert.Equal(expected, code);
    }

    [Theory]
    [InlineData(" \"patients named Smith\"", "patients named Smith")]
    [InlineData(" --fhir r5 params Patient", "--fhir|r5|params|Patient")]
    [InlineData(" 'patients named \"Smith, John\"'", "patients named \"Smith, John\"")]
    [InlineData(" explain 'Observation?code=a$b'", "explain|Observation?code=a$b")]
    public void A_command_line_is_split_as_bash_and_powershell_split_it(string commandLine, string words)
    {
        Assert.Equal(words.Split('|'), ShellWords(commandLine));
    }

    [Theory]
    [InlineData(" explain \"Observation?code=a$b\"")]
    [InlineData(" \"patients named `Smith`\"")]
    [InlineData(" \"patients named Smith!\"")]
    [InlineData(" \"patients named \\\"Smith\\\"\"")]
    [InlineData(" patients&named")]
    [InlineData(" 'patients named Smith")]
    public void A_command_line_that_a_shell_changes_is_refused(string commandLine)
    {
        Assert.Throws<FormatException>(() => ShellWords(commandLine));
    }

    /// <summary>
    /// The words of a command line, as bash and PowerShell 7 give them to the program. Only what both read the same is
    /// allowed: single quotes, double quotes with nothing that either shell changes in them, and plain words.
    /// </summary>
    internal static string[] ShellWords(string commandLine)
    {
        var words = new List<string>();
        var i = 0;
        while (i < commandLine.Length)
        {
            if (commandLine[i] == ' ')
            {
                i++;
                continue;
            }

            var word = new System.Text.StringBuilder();
            while (i < commandLine.Length && commandLine[i] != ' ')
            {
                var c = commandLine[i];
                if (c is '\'' or '"')
                {
                    var end = commandLine.IndexOf(c, i + 1);
                    if (end < 0)
                    {
                        throw new FormatException($"A quote is not closed: {commandLine}");
                    }

                    var quoted = commandLine[(i + 1)..end];
                    if (c == '"' && quoted.IndexOfAny(['$', '`', '!', '\\']) >= 0)
                    {
                        throw new FormatException($"A shell changes $, `, ! or \\ in double quotes: {commandLine}");
                    }

                    word.Append(quoted);
                    i = end + 1;
                }
                else if (char.IsAsciiLetterOrDigit(c) || c is '-' or '_' or '.' or '/' or ':' or '=')
                {
                    word.Append(c);
                    i++;
                }
                else
                {
                    throw new FormatException($"A shell reads {c} outside quotes: {commandLine}");
                }
            }

            words.Add(word.ToString());
        }

        return [.. words];
    }

    [Fact]
    public void The_csharp_examples_give_what_their_comments_say()
    {
        var csharp = string.Join("\n", Readme);
        var translator = new SearchTranslator(FhirVersion.R4);

        var translate = CsharpTranslate().Match(csharp);
        Assert.True(translate.Success);
        Assert.Equal(translate.Groups["result"].Value, translator.Translate(translate.Groups["input"].Value).Query!.Readable);

        var explain = CsharpExplain().Match(csharp);
        Assert.True(explain.Success);
        Assert.Equal(explain.Groups["result"].Value, translator.Explain(explain.Groups["input"].Value).English);
    }

    /// <summary>The lines of a section, up to the next heading of the same level.</summary>
    private static IEnumerable<string> Section(string heading) =>
        Readme.SkipWhile(l => l != heading).Skip(1).TakeWhile(l => !l.StartsWith("## ", StringComparison.Ordinal));

    [GeneratedRegex("Translate\\(\"(?<input>[^\"]*)\"\\);(?s:.*?)\\.Readable\\);\\s*// (?<result>[^\n]*)")]
    private static partial Regex CsharpTranslate();

    [GeneratedRegex("Explain\\(\"(?<input>[^\"]*)\"\\);(?s:.*?)\\.English\\);\\s*// (?<result>[^\n]*)")]
    private static partial Regex CsharpExplain();

    [GeneratedRegex(@"(?<!\\)\|")]
    private static partial Regex CellBreak();
}
