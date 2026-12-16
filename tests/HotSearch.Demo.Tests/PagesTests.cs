using System.Text.RegularExpressions;

namespace HotSearch.Demo.Tests;

public partial class PagesTests
{
    private const string Current = " aria-current=\"page\"";

    [Fact]
    public void Both_pages_have_the_same_bar()
    {
        var demo = Bar("index.html");
        var tool = Bar("tool/index.html");

        Assert.Single(Regex.Matches(demo, Current));
        Assert.Contains($"<a href=\"./\"{Current}>Examples</a>", demo, StringComparison.Ordinal);
        Assert.Single(Regex.Matches(tool, Current));
        Assert.Contains($"<a href=\"tool/index.html\"{Current}>", tool, StringComparison.Ordinal);
        Assert.Equal(demo.Replace(Current, "", StringComparison.Ordinal), tool.Replace(Current, "", StringComparison.Ordinal));
    }

    // The bar of a page of the site, as it is in the repository.
    private static string Bar(string page)
    {
        var folder = new DirectoryInfo(AppContext.BaseDirectory);
        while (!File.Exists(Path.Combine(folder.FullName, "HotSearch.slnx")))
        {
            folder = folder.Parent ?? throw new InvalidOperationException("The repository was not found.");
        }

        var html = File.ReadAllText(Path.Combine(folder.FullName, "src", "HotSearch.Demo", "wwwroot", page));
        return Assert.Single(NavBar().Matches(html)).Value;
    }

    [GeneratedRegex("<nav class=\"bar\".*?</nav>", RegexOptions.Singleline | RegexOptions.CultureInvariant)]
    private static partial Regex NavBar();
}
