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

    /// <summary>Each line <c>$ hotsearch "text"</c> in a code block, with the lines shown under it.</summary>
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

            data.Add(command.Groups["text"].Value, string.Join("\n", shown));
        }

        return data;
    }

    [Fact]
    public void The_readme_has_10_examples_and_shows_each_kind_of_message()
    {
        Assert.Equal(10, Examples().Count);
        var shown = Runs().Select(r => (string)r[1]).ToList();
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
    public void A_run_in_the_readme_prints_what_it_shows(string text, string shown)
    {
        // A terminal shows both streams, in the order they are written.
        var both = new StringWriter { NewLine = "\n" };
        Program.Run([text], TextReader.Null, both, both);

        Assert.Equal(shown, both.ToString().TrimEnd('\n'));
    }

    /// <summary>The lines of a section, up to the next heading of the same level.</summary>
    private static IEnumerable<string> Section(string heading) =>
        Readme.SkipWhile(l => l != heading).Skip(1).TakeWhile(l => !l.StartsWith("## ", StringComparison.Ordinal));

    [GeneratedRegex(@"(?<!\\)\|")]
    private static partial Regex CellBreak();

    [GeneratedRegex("^(?<indent> *)\\$ hotsearch \"(?<text>[^\"]*)\"$")]
    private static partial Regex Command();
}
