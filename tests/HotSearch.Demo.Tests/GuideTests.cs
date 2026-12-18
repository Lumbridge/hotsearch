namespace HotSearch.Demo.Tests;

public class GuideTests
{
    public static TheoryData<string> Texts => [.. Guide.All.Select(e => e.Text)];

    private static (GuideExample Example, Workbench Workbench) Load(string text)
    {
        var example = Guide.All.Single(e => e.Text == text);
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
    public void An_example_sets_the_version_and_the_google_check_only_when_it_needs_them()
    {
        var workbench = new Workbench(FixedClock.Default) { CheckGoogle = true, Version = FhirVersion.R5, Form = QueryForm.Encoded };

        workbench.Load(new GuideExample("patients", "Patient"));
        Assert.Equal((true, FhirVersion.R5, QueryForm.Encoded), (workbench.CheckGoogle, workbench.Version, workbench.Form));

        workbench = new Workbench(FixedClock.Default);
        workbench.Load(new GuideExample("patients", "Patient", Version: FhirVersion.Stu3, CheckGoogle: true));
        Assert.Equal((true, FhirVersion.Stu3), (workbench.CheckGoogle, workbench.Version));
    }

    [Fact]
    public void The_try_list_does_what_its_labels_say()
    {
        Assert.Equal(8, Guide.Try.Count);
        Assert.All(Guide.Try, e => Assert.Equal((FhirVersion.R4, false), (e.Version, e.CheckGoogle)));
        Assert.All(Guide.Try, e => Assert.False(string.IsNullOrWhiteSpace(e.Shows)));
        Result Of(string shows) => Load(Guide.Try.Single(e => e.Shows == shows).Text).Workbench.Result;

        Assert.Contains(Of("a warning").Messages, m => m.Message.Severity == Severity.Warning);
        Assert.Equal(2, Of("two meanings").Readings.Count);
        Assert.NotEmpty(Of("a slip with a fix").Messages[0].Fixes);
        Assert.Equal(Direction.ToEnglish, Guide.Try.Single(e => e.Shows == "read a query").Direction);
        Assert.Equal("breakdown-needs-sql", Of("needs BigQuery SQL").Messages[0].Message.Code);
    }

    [Fact]
    public void No_text_is_in_the_guide_twice() =>
        Assert.Equal(Guide.All.Count(), Guide.All.Select(e => e.Text).Distinct().Count());

    [Fact]
    public void More_has_five_groups_of_27_examples()
    {
        Assert.Equal(5, Guide.More.Count);
        Assert.Equal(27, Guide.More.Sum(g => g.Examples.Count));
    }

    [Fact]
    public void A_tag_names_what_an_example_needs()
    {
        Assert.Null(new GuideExample("a", "b").Tag);
        Assert.Equal("STU3", new GuideExample("a", "b", Version: FhirVersion.Stu3).Tag);
        Assert.Equal("R5 · Google check", new GuideExample("a", "b", Version: FhirVersion.R5, CheckGoogle: true).Tag);
    }
}
