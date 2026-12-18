using System.Net;
using System.Text.RegularExpressions;

namespace HotSearch.Demo.Tests;

/// <summary>Every pair of English and SQL on the site's BigQuery page is what the translator writes.</summary>
public sealed partial class BigQueryPageTests
{
    private static readonly string Page = File.ReadAllText(Path.Combine(
        PagesTests.Repository().FullName, "src", "HotSearch.Demo", "wwwroot", "bigquery", "index.html")).ReplaceLineEndings("\n");

    /// <summary>Each pair on the page: the English and the SQL shown for it, as a browser shows them.</summary>
    public static TheoryData<string, string> Pairs()
    {
        var data = new TheoryData<string, string>();
        foreach (Match pair in Pair().Matches(Page))
        {
            data.Add(WebUtility.HtmlDecode(pair.Groups[1].Value), WebUtility.HtmlDecode(pair.Groups[2].Value));
        }

        return data;
    }

    [Theory]
    [MemberData(nameof(Pairs))]
    public void A_pair_on_the_page_is_what_the_translator_writes(string english, string sql)
    {
        var bench = new Workbench(FixedClock.Default) { Form = QueryForm.Sql, Dataset = "my-project.fhir_export", Text = english };

        Assert.Equal(sql, bench.Result.Query);
    }

    [Fact]
    public void Every_printed_sql_is_in_a_pair() =>
        // SQL written some other way would not be checked: it is counted here.
        Assert.Equal(Pair().Count(Page), Regex.Count(Page, "class=\"printed"));

    [Fact]
    public void The_page_has_three_pairs() => Assert.Equal(3, Pair().Count(Page));

    // A pair: the English and its SQL on the copy.
    [GeneratedRegex("<div class=\"pair\"><p class=\"english\">(.*?)</p><pre class=\"printed query\"><code>(.*?)</code></pre></div>", RegexOptions.Singleline)]
    private static partial Regex Pair();
}
