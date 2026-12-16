namespace HotSearch.Demo.Tests;

public class GuideTests
{
    private static IEnumerable<GuideExample> All => Guide.Sections.SelectMany(s => s.Examples).Prepend(Guide.First);

    public static TheoryData<string> Texts => [.. All.Select(e => e.Text)];

    private static (GuideExample Example, Workbench Workbench) Load(string text)
    {
        var example = All.Single(e => e.Text == text);
        var workbench = new Workbench(FixedClock.Default);
        workbench.Load(example);
        return (example, workbench);
    }

    [Theory]
    [MemberData(nameof(Texts))]
    public void An_example_gives_what_it_is_there_to_show(string text)
    {
        var (example, workbench) = Load(text);
        var result = workbench.Result;

        Assert.Equal(example.Expected, result.Kind switch
        {
            ResultKind.Done => example.Direction == Direction.ToQuery ? result.Query : result.English,
            ResultKind.Ambiguous => $"{result.Readings.Count} readings",
            _ => result.Messages[0].Message.Code,
        });
    }

    [Fact]
    public void A_section_that_shows_messages_has_one_for_each_example()
    {
        foreach (var example in Guide.Sections.Where(s => s.ShowsMessages).SelectMany(s => s.Examples))
        {
            var result = Load(example.Text).Workbench.Result;

            Assert.True(result.Messages.Count + result.ServerMessages.Count > 0, example.Text);
        }
    }

    [Theory]
    [MemberData(nameof(Texts))]
    public void Each_reading_can_be_used_and_then_has_one_meaning(string text)
    {
        var (_, workbench) = Load(text);
        foreach (var reading in workbench.Result.Readings)
        {
            workbench.Text = reading.English;

            Assert.Equal(reading.Query, workbench.Result.Query);
        }
    }

    [Theory]
    [MemberData(nameof(Texts))]
    public void Each_fix_gives_a_result(string text)
    {
        var (_, workbench) = Load(text);
        foreach (var fix in workbench.Result.Messages.SelectMany(m => m.Fixes).ToList())
        {
            workbench.Text = fix.Text;

            Assert.NotEqual(ResultKind.Failed, workbench.Result.Kind);
        }
    }

    [Theory]
    [MemberData(nameof(Texts))]
    public void Turning_twice_gives_the_same_search(string text)
    {
        var (example, workbench) = Load(text);
        if (example.Direction == Direction.ToEnglish || workbench.Result.Kind != ResultKind.Done)
        {
            return;
        }

        workbench.Turn();
        Assert.Equal(ResultKind.Done, workbench.Result.Kind);
        workbench.Turn();

        Assert.Equal(example.Expected, workbench.Result.Query);
    }

    [Theory]
    [MemberData(nameof(Texts))]
    public void No_text_is_lost_in_the_marks_or_in_the_parts_of_the_query(string text)
    {
        var (_, workbench) = Load(text);
        var result = workbench.Result;

        Assert.Equal(text, string.Concat(result.Marks.Select(m => m.Text)));
        foreach (var query in result.Readings.Select(r => r.Query).Append(result.Query ?? ""))
        {
            Assert.Equal(query, string.Concat(QueryParts.Split(query).Select(p => p.Text)));
        }
    }

    [Fact]
    public void Loading_an_example_sets_every_choice_but_the_form()
    {
        var workbench = new Workbench(FixedClock.Default) { CheckGoogle = true, Version = FhirVersion.R5, Form = QueryForm.Encoded };

        workbench.Load(new GuideExample("patients", "Patient"));

        Assert.Equal((false, FhirVersion.R4, QueryForm.Encoded), (workbench.CheckGoogle, workbench.Version, workbench.Form));
    }

    [Fact]
    public void Each_section_has_its_own_id()
    {
        var ids = Guide.Sections.Select(s => s.Id).ToList();

        Assert.Equal("find-records", ids[0]);
        Assert.Equal(ids.Count, ids.Distinct().Count());
        Assert.All(ids, id => Assert.Matches("^[a-z0-9]+(-[a-z0-9]+)*$", id));
    }

    [Fact]
    public void Each_example_has_its_own_id()
    {
        var ids = Guide.Sections.SelectMany(s => s.Examples).Select(Guide.IdOf).ToList();

        Assert.Equal("find-records-1", ids[0]);
        Assert.Equal(ids.Count, ids.Distinct().Count());
        Assert.Null(Guide.IdOf(Guide.First));
    }
}
