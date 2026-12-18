namespace HotSearch.Demo.Tests;

public class SqlPartsTests
{
    private const string Sql =
        "SELECT t.*\nFROM `my-project.fhir_export.Patient` AS t\n"
        + "WHERE EXISTS (SELECT 1 FROM UNNEST(t.name) AS c1 WHERE STARTS_WITH(LOWER(c1.family), 'smith'))\n"
        + "  AND SAFE.PARSE_DATE('%Y', t.birthDate) > DATE '1980-12-31' AND x = @p1 AND s = 'it\\'s'"
        + " AND REGEXP_REPLACE(c1.text, r'\\pM', '') = ''";

    [Fact]
    public void Each_line_joined_again_is_the_line()
    {
        var lines = SqlParts.Lines(Sql);

        Assert.Equal(Sql.Split('\n'), lines.Select(l => new string(' ', l.Indent) + string.Concat(l.Parts.Select(p => p.Text))));
    }

    [Fact]
    public void A_line_knows_its_indent()
    {
        var lines = SqlParts.Lines(Sql);

        Assert.Equal([0, 0, 0, 2], lines.Select(l => l.Indent));
        Assert.Equal("AND", lines[3].Parts[0].Text);
    }

    [Theory]
    [InlineData("SELECT", SqlPartKind.Keyword)]
    [InlineData("EXISTS", SqlPartKind.Keyword)]
    [InlineData("SAFE", SqlPartKind.Keyword)]
    [InlineData("UNNEST", SqlPartKind.Function)]
    [InlineData("STARTS_WITH", SqlPartKind.Function)]
    [InlineData("PARSE_DATE", SqlPartKind.Function)]
    [InlineData("`my-project.fhir_export.Patient`", SqlPartKind.Table)]
    [InlineData("'smith'", SqlPartKind.Value)]
    [InlineData("'it\\'s'", SqlPartKind.Value)]
    [InlineData("'1980-12-31'", SqlPartKind.Value)]
    [InlineData("1", SqlPartKind.Value)]
    [InlineData("@p1", SqlPartKind.Value)]
    [InlineData("r'\\pM'", SqlPartKind.Value)]
    [InlineData("''", SqlPartKind.Value)]
    public void A_part_has_its_kind(string text, SqlPartKind kind) =>
        Assert.Contains(SqlParts.Lines(Sql).SelectMany(l => l.Parts), p => p.Text == text && p.Kind == kind);

    [Fact]
    public void A_column_is_plain() =>
        Assert.Contains(SqlParts.Lines(Sql).SelectMany(l => l.Parts), p => p.Kind == SqlPartKind.Plain && p.Text.Contains("t.birthDate"));

    [Fact]
    public void A_digit_in_a_name_is_not_a_value() =>
        Assert.DoesNotContain(SqlParts.Lines(Sql).SelectMany(l => l.Parts), p => p.Kind == SqlPartKind.Value && p.Text.StartsWith('c'));
}
