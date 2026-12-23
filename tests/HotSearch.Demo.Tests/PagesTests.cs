using System.Net;
using System.Text.RegularExpressions;

namespace HotSearch.Demo.Tests;

public partial class PagesTests
{
    private const string Current = " aria-current=\"page\"";

    // The old address of the tool. It sends people to the home page.
    private const string Stub = "tool/index.html";

    // The pages of the site.
    private static readonly string[] Pages = ["index.html", "command-line/index.html", "bigquery/index.html", "changelog/index.html"];

    [Fact]
    public void Every_page_has_the_same_bar()
    {
        // Each page with the link of the bar that it marks as the current page. The home page's is the wordmark.
        (string Page, string Link)[] pages =
            [("index.html", $"<a class=\"wordmark\" href=\"./\"{Current}>Hotsearch</a>"),
             ("command-line/index.html", $"<a href=\"command-line/index.html\"{Current}>"),
             ("bigquery/index.html", $"<a href=\"bigquery/index.html\"{Current}>"),
             ("changelog/index.html", $"<a href=\"changelog/index.html\"{Current}>")];
        var bars = pages.Select(p => Bar(p.Page)).ToList();

        for (var i = 0; i < pages.Length; i++)
        {
            Assert.Single(Regex.Matches(bars[i], Current));
            Assert.Contains(pages[i].Link, bars[i], StringComparison.Ordinal);
        }

        Assert.Single(bars.Select(b => b.Replace(Current, "", StringComparison.Ordinal)).Distinct());
    }

    [Fact]
    public void Every_page_has_its_own_address_in_the_sitemap()
    {
        var sitemap = Html("sitemap.xml");
        var addresses = Pages
            .Select(page => Assert.Single(Canonical().Matches(Html(page))).Groups[1].Value)
            .ToList();

        Assert.Equal(Pages.Length, addresses.Distinct().Count());
        Assert.Equal(addresses.Count, Regex.Count(sitemap, "<loc>"));
        Assert.All(addresses, address =>
        {
            Assert.StartsWith("https://lumbridge.github.io/hotsearch/", address, StringComparison.Ordinal);
            Assert.Contains($"<loc>{address}</loc>", sitemap, StringComparison.Ordinal);
        });
    }

    [Fact]
    public void The_changelog_starts_with_the_version_that_the_readme_installs()
    {
        var versions = Release().Matches(Html("changelog/index.html")).Select(m => m.Groups[1].Value).ToList();
        var readme = File.ReadAllText(Path.Combine(Repository().FullName, "README.md"));
        var installed = InstalledVersion().Matches(readme).Select(m => m.Groups[1].Value).Distinct();

        Assert.Equal(Assert.Single(installed), versions[0]);
        Assert.Equal(versions.OrderByDescending(Version.Parse), versions);
        Assert.Equal(versions.Count, Regex.Count(Html("changelog/index.html"), "<section "));
    }

    [Fact]
    public void Every_page_has_the_same_content_security_policy()
    {
        var policies = Pages.Append(Stub)
            .Select(page => Assert.Single(Policy().Matches(Html(page))).Groups[1].Value)
            .ToList();

        Assert.Single(policies.Distinct());
        Assert.StartsWith("default-src 'self';", policies[0], StringComparison.Ordinal);
    }

    [Fact]
    public void The_source_link_has_the_github_logo()
    {
        var bar = Bar("index.html");

        Assert.Contains("<a href=\"command-line/index.html\">Command line</a>", bar, StringComparison.Ordinal);
        Assert.Contains("<a href=\"bigquery/index.html\">BigQuery</a>", bar, StringComparison.Ordinal);
        Assert.Matches(new Regex("<a href=\"https://github.com/Lumbridge/hotsearch\"><svg class=\"mark\"[^>]*aria-hidden=\"true\""
            + "[^>]*>.*?</svg>Source<span class=\"away\" aria-hidden=\"true\">&#8599;</span><span class=\"unseen\"> \\(on GitHub\\)</span></a>",
            RegexOptions.Singleline), bar);
    }

    [Fact]
    public void The_old_tool_address_sends_people_to_the_translator()
    {
        var stub = Html(Stub);
        var head = Assert.Single(Head().Matches(stub)).Groups[1].Value;

        Assert.True(head.IndexOf("<base href=\"../\" />", StringComparison.Ordinal)
            < head.IndexOf("<meta http-equiv=\"refresh\" content=\"0; url=./\" />", StringComparison.Ordinal));
        Assert.Contains("<link rel=\"canonical\" href=\"https://lumbridge.github.io/hotsearch/\" />", head, StringComparison.Ordinal);
        Assert.Contains("<a href=\"./\">", stub, StringComparison.Ordinal);
        Assert.DoesNotContain("blazor.webassembly", stub, StringComparison.Ordinal);
        Assert.DoesNotContain("<nav class=\"bar\"", stub, StringComparison.Ordinal);
        Assert.DoesNotContain("tool/", Html("sitemap.xml"), StringComparison.Ordinal);
    }

    [Fact]
    public void No_fold_sets_its_open_attribute()
    {
        // Blazor would set it again at each render and close a fold that a person opened.
        var demo = Path.Combine(Repository().FullName, "src", "HotSearch.Demo");
        foreach (var file in Directory.EnumerateFiles(demo, "*.razor", SearchOption.AllDirectories))
        {
            Assert.DoesNotMatch(new Regex("<details[^>]*\\bopen\\b"), File.ReadAllText(file));
        }
    }

    [Fact]
    public void The_bar_has_no_examples_or_tool_link()
    {
        var bar = Bar("index.html");

        Assert.DoesNotContain(">Examples<", bar, StringComparison.Ordinal);
        Assert.DoesNotContain("tool/index.html", bar, StringComparison.Ordinal);
    }

    [Fact]
    public void The_bar_has_the_dark_mode_switch() =>
        // Every page has the same bar, so the first page's is every page's.
        Assert.Matches(DarkSwitch(), Bar("index.html"));

    [Fact]
    public void Every_page_sets_its_colours_before_it_is_drawn()
    {
        foreach (var page in Pages.Append(Stub))
        {
            var head = Assert.Single(Head().Matches(Html(page))).Groups[1].Value;
            var @base = head.IndexOf("<base ", StringComparison.Ordinal);
            var script = head.IndexOf("<script src=\"theme.js\"></script>", StringComparison.Ordinal);

            // In the head, the script runs before the body is drawn. After the base, it is found from every page.
            Assert.True(@base >= 0 && script > @base, $"{page} does not load theme.js in its head after its base.");
        }
    }

    [Fact]
    public void A_printed_query_has_the_colours_of_the_translator()
    {
        // The command line page colours its printed queries by hand. Each must have the colours that the translator
        // gives it.
        var printed = PrintedQuery().Matches(Html("command-line/index.html"));

        Assert.NotEmpty(printed);
        foreach (Match match in printed)
        {
            var code = match.Groups[1].Value;
            Assert.Equal(Coloured(WebUtility.HtmlDecode(Markup().Replace(code, ""))), code);
        }
    }

    [Fact]
    public void The_home_page_shows_what_each_place_makes_of_its_sentence()
    {
        var home = Html("index.html");
        var said = Assert.Single(Said().Matches(home)).Groups[1].Value;
        var bench = new Workbench(FixedClock.Default) { Text = Text(said) };
        var sentence = string.Concat(Marks.Paint([new Mark(bench.Text, null)], bench.Result.Colours)
            .Select(m => m.Part is { } part ? Span(part, m.Text) : WebUtility.HtmlEncode(m.Text)));

        // The sentence has the colours that the box gives it, each time.
        Assert.Equal(sentence, said);
        Assert.Equal([said, said], Quoted().Matches(home).Select(m => m.Groups[1].Value));

        // The .NET code and the terminal give the query.
        var query = Coloured(bench.Result.Query!);
        Assert.Equal([query, query], Answered().Matches(home).Select(m => m.Groups[1].Value));

        bench.Form = QueryForm.Sql;
        Assert.Equal(bench.Result.Query, Text(Assert.Single(PrintedSql().Matches(home)).Groups[1].Value));
    }

    // The text of a piece of a page, as a browser shows it.
    private static string Text(string html) => WebUtility.HtmlDecode(Markup().Replace(html, ""));

    // A query as QueryText draws it: each part in a span of its kind, the prefix of a value in a span of its own and a
    // break after each separator.
    private static string Coloured(string query) =>
        string.Concat(QueryParts.Split(query).Select(part =>
        {
            var prefix = part.Kind == QueryPartKind.Value ? QueryParts.PrefixLength(part.Text) : 0;
            var spans = prefix > 0
                ? Span("prefix", part.Text[..prefix]) + Span("value", part.Text[prefix..])
                : Span(part.Kind.ToString().ToLowerInvariant(), part.Text);
            return part.Kind == QueryPartKind.Separator ? spans + "<wbr>" : spans;
        }));

    private static string Span(string kind, string text) => $"<span class=\"{kind}\">{WebUtility.HtmlEncode(text)}</span>";

    // The bar of a page of the site, as it is in the repository.
    private static string Bar(string page) => Assert.Single(NavBar().Matches(Html(page))).Value;

    // A page of the site, as it is in the repository.
    private static string Html(string page) =>
        File.ReadAllText(Path.Combine(Repository().FullName, "src", "HotSearch.Demo", "wwwroot", page)).ReplaceLineEndings("\n");

    internal static DirectoryInfo Repository()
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

    [GeneratedRegex("<meta http-equiv=\"Content-Security-Policy\" content=\"([^\"]*)\"", RegexOptions.CultureInvariant)]
    private static partial Regex Policy();

    // The switch at the end of the bar: a toggle button with a moon that is hidden from screen readers, named Dark mode.
    [GeneratedRegex("</ul>\\s*<button class=\"theme\" type=\"button\" aria-pressed=\"false\"><svg class=\"mark\"[^>]* aria-hidden=\"true\" focusable=\"false\"><path d=\"[^\"]+\" /></svg>Dark<span class=\"unseen\"> mode</span></button>\\s*</nav>", RegexOptions.CultureInvariant)]
    private static partial Regex DarkSwitch();

    [GeneratedRegex("<link rel=\"canonical\" href=\"([^\"]*)\" />", RegexOptions.CultureInvariant)]
    private static partial Regex Canonical();

    [GeneratedRegex("<head>(.*?)</head>", RegexOptions.Singleline | RegexOptions.CultureInvariant)]
    private static partial Regex Head();

    // The heading of a release on the changelog, which links to that release on GitHub, and its date.
    [GeneratedRegex("<h2 id=\"v([0-9.]+)-title\"><a href=\"https://github.com/Lumbridge/hotsearch/releases/tag/v\\1\">\\1</a> <time datetime=\"[0-9]{4}-[0-9]{2}-[0-9]{2}\">", RegexOptions.CultureInvariant)]
    private static partial Regex Release();

    [GeneratedRegex("<PackageReference Include=\"HotSearch[^\"]*\" Version=\"([^\"]*)\"", RegexOptions.CultureInvariant)]
    private static partial Regex InstalledVersion();

    // The code of a printed query on the command line page.
    [GeneratedRegex("<pre class=\"printed query\"><code>(.*?)</code></pre>", RegexOptions.Singleline | RegexOptions.CultureInvariant)]
    private static partial Regex PrintedQuery();

    // The sentence of the home page, the same sentence in quotes, the query under it and its SQL.
    [GeneratedRegex("<p class=\"said english-text\">(.*?)</p>", RegexOptions.CultureInvariant)]
    private static partial Regex Said();

    [GeneratedRegex("\"<span class=\"english-text\">(.*?)</span>\"", RegexOptions.CultureInvariant)]
    private static partial Regex Quoted();

    [GeneratedRegex("<span class=\"answered\">(.*?)</span></code>", RegexOptions.CultureInvariant)]
    private static partial Regex Answered();

    [GeneratedRegex("<pre class=\"printed sql\"><code>(.*?)</code></pre>", RegexOptions.Singleline | RegexOptions.CultureInvariant)]
    private static partial Regex PrintedSql();

    [GeneratedRegex("<[^>]*>", RegexOptions.CultureInvariant)]
    private static partial Regex Markup();
}
