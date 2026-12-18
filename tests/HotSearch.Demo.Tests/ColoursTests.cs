namespace HotSearch.Demo.Tests;

public class ColoursTests
{
    private static string Show(string text, IEnumerable<ColourSpan> colours) =>
        string.Join(' ', colours.Select(c => $"{text.Substring(c.Start, c.Length)}:{c.Part}"));

    [Fact]
    public void English_has_the_colours_of_the_parts_of_its_query()
    {
        var workbench = new Workbench(FixedClock.Default) { Text = "patients named Smith born after 1980" };

        Assert.Equal(
            "patients:path named:name Smith:value born:name after:prefix 1980:value",
            Show(workbench.Text, workbench.Result.Colours));
    }

    [Fact]
    public void A_query_has_the_colours_of_the_answer()
    {
        const string query = "Patient?birthdate=gt1980";
        var workbench = new Workbench(FixedClock.Default) { Direction = Direction.ToEnglish, Text = query };

        Assert.Equal(
            "Patient:path ?:separator birthdate:name =:separator gt:prefix 1980:value",
            Show(query, workbench.Result.Colours));
    }

    [Fact]
    public void The_english_of_a_query_has_the_colours_of_the_query()
    {
        var workbench = new Workbench(FixedClock.Default) { Direction = Direction.ToEnglish, Text = "Patient?name=Smith&birthdate=gt1980" };
        var english = workbench.Result.English!;

        Assert.Equal(
            "patients:path named:name Smith:value born:name after:prefix 1980:value",
            Show(english, workbench.Result.EnglishColours));
    }

    [Fact]
    public void Sql_from_english_keeps_the_colours_of_the_english()
    {
        var workbench = new Workbench(FixedClock.Default) { Form = QueryForm.Sql, Text = "how many patients by gender" };

        Assert.Equal("patients:path gender:name", Show(workbench.Text, workbench.Result.Colours));
    }

    [Fact]
    public void English_that_fails_has_none()
    {
        var workbench = new Workbench(FixedClock.Default) { Text = "pateints named Smith" };

        Assert.Empty(workbench.Result.Colours);
    }

    [Theory]
    [InlineData("patients named Smith", "patients:path named:name Smith:value")]
    [InlineData("patients named Smith born", "patients:path named:name Smith:value")]
    [InlineData("patients named Smit", "patients:path named:name")]
    [InlineData("patients nam", "patients:path")]
    [InlineData("", "")]
    public void The_colours_before_a_change_stay(string now, string expected)
    {
        const string before = "patients named Smith";
        IReadOnlyList<ColourSpan> colours =
            [new(0, 8, "path"), new(9, 5, "name"), new(15, 5, "value")];

        Assert.Equal(expected, Show(now, Colours.Kept(before, colours, now)));
    }

    [Fact]
    public void Each_example_of_english_that_gives_a_search_has_colours_in_good_time()
    {
        var watch = System.Diagnostics.Stopwatch.StartNew();
        var english = Guide.All.Where(e => e.Direction == Direction.ToQuery).ToList();
        var bare = english.Where(e => Colours.OfExample(e).Count == 0).Select(e => e.Text).ToList();
        var elapsed = watch.Elapsed;

        // These are there to show an error.
        Assert.Equal(["pateints named Smith", "diabetic patients", "patients without an observation", "patients with gender mail"], bare);
        Assert.True(elapsed < TimeSpan.FromSeconds(5), elapsed.ToString());
    }
}
