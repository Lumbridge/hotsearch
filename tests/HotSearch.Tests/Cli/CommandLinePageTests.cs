using System.Net;
using System.Text.RegularExpressions;
using HotSearch.Cli;

namespace HotSearch.Tests.Cli;

/// <summary>Every run of hotsearch on the site's command line page prints what the page shows.</summary>
public sealed partial class CommandLinePageTests
{
    private static readonly string Page = ReadPage();

    /// <summary>
    /// Each run on the page: the command line after <c>hotsearch</c>, and what it prints. A run is a row of the two
    /// halves, with the command in one and what it prints in the other, or a line of a terminal block that starts with
    /// <c>$ hotsearch</c>, with the lines under it.
    /// </summary>
    public static TheoryData<string, string> Runs()
    {
        var data = new TheoryData<string, string>();
        foreach (Match row in RunRow().Matches(Page))
        {
            var command = Text(Command().Match(row.Value));
            Assert.StartsWith("hotsearch ", command, StringComparison.Ordinal);
            data.Add(command["hotsearch".Length..], Text(Printed().Match(row.Value)));
        }

        foreach (Match block in Terminal().Matches(Page))
        {
            var lines = Text(block).Split('\n');
            for (var i = 0; i < lines.Length; i++)
            {
                if (lines[i].StartsWith("$ hotsearch", StringComparison.Ordinal))
                {
                    var shown = lines.Skip(i + 1).TakeWhile(l => !l.StartsWith("$ ", StringComparison.Ordinal));
                    data.Add(lines[i]["$ hotsearch".Length..], string.Join("\n", shown));
                }
            }
        }

        return data;
    }

    [Fact]
    public void The_page_shows_both_directions_and_more_than_one_meaning()
    {
        var runs = Runs().ToList();

        Assert.Contains(runs, r => ((string)r[0]).StartsWith(" explain ", StringComparison.Ordinal));
        Assert.Contains(runs, r => !((string)r[0]).StartsWith(" explain ", StringComparison.Ordinal));
        Assert.Contains(runs, r => ((string)r[1]).StartsWith("ambiguous: ", StringComparison.Ordinal));
    }

    [Theory]
    [MemberData(nameof(Runs))]
    public void A_run_on_the_page_prints_what_it_shows(string commandLine, string shown)
    {
        // A terminal shows both streams, in the order they are written.
        var both = new StringWriter { NewLine = "\n" };
        var code = Program.Run(ReadmeTests.ShellWords(commandLine), TextReader.Null, both, both);

        Assert.Equal(shown, both.ToString().TrimEnd('\n'));
        var expected = shown.StartsWith("ambiguous: ", StringComparison.Ordinal) ? 2
            : shown.Split('\n').Any(l => l.StartsWith("error: ", StringComparison.Ordinal)) ? 1
            : 0;
        Assert.Equal(expected, code);
    }

    // The text of the code in a match, as a browser shows it.
    private static string Text(Match match)
    {
        Assert.True(match.Success);
        return WebUtility.HtmlDecode(match.Groups[1].Value).TrimEnd('\n');
    }

    private static string ReadPage()
    {
        var folder = new DirectoryInfo(AppContext.BaseDirectory);
        while (!File.Exists(Path.Combine(folder.FullName, "HotSearch.slnx")))
        {
            folder = folder.Parent ?? throw new InvalidOperationException("The repository was not found.");
        }

        var page = Path.Combine(folder.FullName, "src", "HotSearch.Demo", "wwwroot", "command-line", "index.html");
        return File.ReadAllText(page).ReplaceLineEndings("\n");
    }

    // A row of a run, up to the next row or the end of its section.
    [GeneratedRegex("<div class=\"row run\">.*?(?=<div class=\"row|</section>)", RegexOptions.Singleline)]
    private static partial Regex RunRow();

    [GeneratedRegex("<pre class=\"command\"><code>(.*?)</code></pre>", RegexOptions.Singleline)]
    private static partial Regex Command();

    [GeneratedRegex("<pre class=\"printed\"><code>(.*?)</code></pre>", RegexOptions.Singleline)]
    private static partial Regex Printed();

    [GeneratedRegex("<pre class=\"terminal\"><code>(.*?)</code></pre>", RegexOptions.Singleline)]
    private static partial Regex Terminal();
}
