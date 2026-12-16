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

    /// <summary>
    /// Each line <c>$ hotsearch "text"</c> or <c>$ hotsearch explain "query"</c> in a code block, with the lines shown under
    /// it. The arguments are joined with a line break.
    /// </summary>
    public static TheoryData<string, string> Runs()
    {
        var data = new TheoryData<string, string>();
        for (var i = 0; i < Readme.Length; i++)
        {
            var command = Command().Match(Readme[i]);
            if (!command.Success)
            {
                continue;
            }

            var indent = command.Groups["indent"].Value;
            var shown = new List<string>();
            for (var j = i + 1; !Readme[j].Trim().StartsWith("```", StringComparison.Ordinal); j++)
            {
                Assert.StartsWith(indent, Readme[j], StringComparison.Ordinal);
                shown.Add(Readme[j][indent.Length..]);
            }

            var args = command.Groups["explain"].Success ? "explain\n" + command.Groups["text"].Value : command.Groups["text"].Value;
            data.Add(args, string.Join("\n", shown));
        }

        return data;
    }

    [Fact]
    public void The_readme_has_10_examples_and_shows_each_kind_of_message()
    {
        Assert.Equal(10, Examples().Count);
        var runs = Runs().ToList();
        Assert.Contains(runs, r => ((string)r[0]).StartsWith("explain\n", StringComparison.Ordinal));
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
    public void A_run_in_the_readme_prints_what_it_shows(string args, string shown)
    {
        // A terminal shows both streams, in the order they are written.
        var both = new StringWriter { NewLine = "\n" };
        Program.Run(args.Split('\n'), TextReader.Null, both, both);

        Assert.Equal(shown, both.ToString().TrimEnd('\n'));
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

    [GeneratedRegex("^(?<indent> *)\\$ hotsearch (?<explain>explain )?\"(?<text>[^\"]*)\"$")]
    private static partial Regex Command();
}
