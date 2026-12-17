using HotSearch.BigQueryCheck;

namespace HotSearch.BigQuery.Tests;

// The case file of the check tool's rows command.
public class CasesTests
{
    [Fact]
    public void A_case_is_an_english_line_and_its_rows()
    {
        var cases = Cases.Parse(["# a comment", "how many patients by gender", "female\t2", "NULL\t1", "", "", "how many patients", "3", ""]);

        Assert.Equal(2, cases.Count);
        Assert.Equal("how many patients by gender", cases[0].English);
        Assert.Equal(["female", "2"], cases[0].Rows[0]);
        Assert.Equal(["NULL", "1"], cases[0].Rows[1]);
        Assert.Equal("how many patients", cases[1].English);
        Assert.Single(cases[1].Rows);
    }

    [Fact]
    public void The_last_case_needs_no_blank_line_and_a_case_may_have_no_rows()
    {
        var cases = Cases.Parse(["first", "", "second", "x"]);

        Assert.Equal(["first", "second"], cases.Select(c => c.English));
        Assert.Empty(cases[0].Rows);
        Assert.Single(cases[1].Rows);
    }

    [Fact]
    public void Rows_are_the_same_when_each_cell_is_the_same_in_order()
    {
        string[][] expected = [["female", "2"], ["NULL", "1"]];

        Assert.True(Cases.Same(expected, [["female", "2"], [null, "1"]]));
        Assert.False(Cases.Same(expected, [[null, "1"], ["female", "2"]]));
        Assert.False(Cases.Same(expected, [["female", "2"]]));
    }

    [Fact]
    public void Numbers_are_the_same_by_value()
    {
        Assert.True(Cases.Same([["72"]], [["72.0"]]));
        Assert.True(Cases.Same([["72.5"]], [["7.25E1"]]));
        Assert.False(Cases.Same([["72"]], [["73"]]));
    }

    [Theory]
    [InlineData("breakdown-rows.txt")]
    [InlineData("breakdown-rows-all-types.txt")]
    public void The_committed_case_files_have_rows_of_one_width_for_each_case(string file)
    {
        // Reads the check tool's files.
        var path = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "../../../../../tools/HotSearch.BigQueryCheck", file));
        var cases = Cases.Parse(File.ReadLines(path));

        Assert.NotEmpty(cases);
        Assert.All(cases, c =>
        {
            Assert.False(QueryLook.IsQuery(c.English), c.English);
            Assert.NotEmpty(c.Rows);
            Assert.Single(c.Rows.Select(r => r.Length).Distinct());
        });
    }
}
