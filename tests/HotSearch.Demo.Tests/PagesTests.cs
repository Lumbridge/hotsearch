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

    [Fact]
    public void The_ids_of_the_examples_are_not_ids_that_the_pages_already_use()
    {
        // The ids written out in the pages and their components, such as "text" for the box.
        var demo = Path.Combine(Repository().FullName, "src", "HotSearch.Demo");
        var fixedIds = Directory.EnumerateFiles(demo, "*.razor", SearchOption.AllDirectories)
            .Concat(Directory.EnumerateFiles(Path.Combine(demo, "wwwroot"), "*.html", SearchOption.AllDirectories))
            .SelectMany(file => WrittenId().Matches(File.ReadAllText(file)).Select(m => m.Groups[1].Value))
            .ToHashSet(StringComparer.Ordinal);
        var made = Guide.Sections
            .SelectMany(s => s.Examples.Select(Guide.IdOf).Append(s.Id).Append($"{s.Id}-title"))
            .ToList();

        Assert.Contains("text", fixedIds);
        Assert.DoesNotContain(made, id => fixedIds.Contains(id!));
    }

    // The bar of a page of the site, as it is in the repository.
    private static string Bar(string page)
    {
        var html = File.ReadAllText(Path.Combine(Repository().FullName, "src", "HotSearch.Demo", "wwwroot", page));
        return Assert.Single(NavBar().Matches(html.ReplaceLineEndings("\n"))).Value;
    }

    private static DirectoryInfo Repository()
    {
        var folder = new DirectoryInfo(AppContext.BaseDirectory);
        while (!File.Exists(Path.Combine(folder.FullName, "HotSearch.slnx")))
        {
            folder = folder.Parent ?? throw new InvalidOperationException("The repository was not found.");
        }

        return folder;
    }

    [GeneratedRegex("<nav class=\"bar\".*?</nav>", RegexOptions.Singleline | RegexOptions.CultureInvariant)]
    private static partial Regex NavBar();

    // An id, or the Id of a component, that is written out rather than worked out with @.
    [GeneratedRegex("\\b[Ii]d=\"([A-Za-z][\\w-]*)\"", RegexOptions.CultureInvariant)]
    private static partial Regex WrittenId();
}
