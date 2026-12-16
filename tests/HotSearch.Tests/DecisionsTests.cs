using System.Text.RegularExpressions;

namespace HotSearch.Tests;

// The code and the tests name decisions by number, such as R143. Each one is on docs/decisions.md, so that a reader can look it up.
public partial class DecisionsTests
{
    [Fact]
    public void Every_decision_that_the_code_names_is_on_the_page()
    {
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "HotSearch.slnx")))
        {
            root = root.Parent;
        }

        Assert.NotNull(root);
        var page = File.ReadAllText(Path.Combine(root.FullName, "docs", "decisions.md"));
        var listed = Listed().Matches(page).Select(m => m.Groups[1].Value).ToHashSet(StringComparer.Ordinal);
        var named = ((string[])["src", "tests"])
            .SelectMany(folder => Directory.EnumerateFiles(Path.Combine(root.FullName, folder), "*.cs", SearchOption.AllDirectories))
            .Where(f => !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal))
            .SelectMany(f => Named().Matches(File.ReadAllText(f)).Select(m => m.Value))
            .ToHashSet(StringComparer.Ordinal);
        Assert.True(named.Count > 100, $"{named.Count} numbers found");
        Assert.Empty(named.Where(n => !listed.Contains(n)).Order(StringComparer.Ordinal));
    }

    // R4 and R5 are also FHIR versions; both are decisions too, so every number counts.
    [GeneratedRegex(@"\bR[0-9]{1,3}\b")]
    private static partial Regex Named();

    // A decision on the page is in bold, alone or with others: **R29, R34**.
    [GeneratedRegex(@"(?:\*\*|, )(R[0-9]{1,3})(?=\*\*|,)")]
    private static partial Regex Listed();
}
