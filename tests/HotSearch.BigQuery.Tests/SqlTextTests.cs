using System.Globalization;
using System.Text;
using HotSearch.BigQuery.Sql;

namespace HotSearch.BigQuery.Tests;

public class SqlTextTests
{
    [Theory]
    [InlineData("O'Brien", @"'O\'Brien'")]
    [InlineData(@"back\slash", @"'back\\slash'")]
    [InlineData("line\nbreak", @"'line\u000Abreak'")]
    [InlineData("tick`", "'tick`'")]
    [InlineData("Zoë", "'Zoë'")]
    public void A_string_literal_is_quoted_and_escaped(string value, string expected) =>
        Assert.Equal(expected, SqlText.Quote(value));

    [Fact]
    public void Random_strings_never_leave_their_literal()
    {
        var random = new Random(17);
        for (var i = 0; i < 10_000; i++)
        {
            var value = new string([.. Enumerable.Range(0, random.Next(0, 20)).Select(_ => (char)random.Next(0, 0x3000))]);
            var quoted = SqlText.Quote(value);
            Assert.Equal(value, Unquote(quoted));
        }
    }

    [Fact]
    public void A_printable_character_above_the_basic_plane_passes_through()
    {
        Assert.Equal("'\U0001F600'", SqlText.Quote("\U0001F600"));
        Assert.Equal("\U0001F600", Unquote(SqlText.Quote("\U0001F600")));
    }

    [Fact]
    public void A_character_above_the_basic_plane_that_is_not_printable_is_escaped()
    {
        // U+E0001 is a format character.
        Assert.Equal(@"'\U000E0001'", SqlText.Quote("\U000E0001"));
        Assert.Equal("\U000E0001", Unquote(SqlText.Quote("\U000E0001")));
    }

    [Fact]
    public void A_lone_surrogate_becomes_the_replacement_character()
    {
        Assert.Equal(@"'a\uFFFDb'", SqlText.Quote("a\uD800b"));
        Assert.Equal(@"'\uFFFD'", SqlText.Quote("\uDC00"));
        Assert.Equal(@"'\uFFFD'", SqlText.Quote("\uD800"));
    }

    [Theory]
    [InlineData("my-project.fhir_export", true)]
    [InlineData("fhir_export", true)]
    [InlineData("my-project.fhir_export.Patient", false)]
    [InlineData("x`; DROP TABLE y; --", false)]
    [InlineData("", false)]
    public void Dataset_names_are_checked(string name, bool valid) => Assert.Equal(valid, Names.IsDataset(name));

    [Theory]
    [InlineData("end", true)]
    [InlineData("_x1", true)]
    [InlineData("1x", false)]
    [InlineData("a b", false)]
    [InlineData("a`b", false)]
    [InlineData("", false)]
    public void Field_names_are_checked(string name, bool valid) => Assert.Equal(valid, Names.IsField(name));

    [Fact]
    public void Reserved_words_are_found_whatever_their_case()
    {
        Assert.True(Names.IsReserved("end"));
        Assert.True(Names.IsReserved("SELECT"));
        Assert.False(Names.IsReserved("family"));
    }

    [Fact]
    public void A_bad_field_name_throws()
    {
        Assert.Throws<ArgumentException>(() => new SqlText().Field("a`b"));
        Assert.Throws<ArgumentException>(() => new SqlText().Field(""));
    }

    [Fact]
    public void A_bad_table_throws()
    {
        Assert.Throws<ArgumentException>(() => new SqlText().Table("x`y", "Patient"));
        Assert.Throws<ArgumentException>(() => new SqlText().Table(null, "Pat`ient"));
    }

    [Fact]
    public void A_table_without_a_dataset_is_just_the_type() =>
        Assert.Equal("`Patient`", new SqlText().Table(null, "Patient").ToQuery().Readable);

    [Fact]
    public void Both_forms_are_built_together()
    {
        var query = new SqlText().Sql("SELECT t.* FROM ").Table("my-project.fhir_export", "Patient").Sql(" AS t WHERE ")
            .Field("t").Sql(".").Field("end").Sql(" = ").Value("O'Brien", SqlType.String).ToQuery();
        Assert.Equal("SELECT t.* FROM `my-project.fhir_export.Patient` AS t WHERE t.`end` = 'O\\'Brien'", query.Readable);
        Assert.Equal("SELECT t.* FROM `my-project.fhir_export.Patient` AS t WHERE t.`end` = @p1", query.Parameterized);
        Assert.Equal([new SqlParameter("p1", "STRING", "O'Brien")], query.Parameters);
    }

    [Fact]
    public void Each_type_has_its_literal_and_parameter_type()
    {
        var query = new SqlText()
            .Value("1.5", SqlType.Float64).Sql(",")
            .Value("42", SqlType.Int64).Sql(",")
            .Value("true", SqlType.Bool).Sql(",")
            .Value("false", SqlType.Bool).Sql(",")
            .Value("2024-01-10", SqlType.Date).Sql(",")
            .Value("2024-01-10T23:30:00-05:00", SqlType.Timestamp).ToQuery();
        Assert.Equal("1.5,42,TRUE,FALSE,DATE '2024-01-10',TIMESTAMP '2024-01-10T23:30:00-05:00'", query.Readable);
        Assert.Equal("@p1,@p2,@p3,@p4,@p5,@p6", query.Parameterized);
        Assert.Equal(["FLOAT64", "INT64", "BOOL", "BOOL", "DATE", "TIMESTAMP"], query.Parameters.Select(p => p.Type));
        Assert.Equal(["p1", "p2", "p3", "p4", "p5", "p6"], query.Parameters.Select(p => p.Name));
    }

    [Fact]
    public void A_date_value_with_a_quote_stays_in_its_literal()
    {
        var query = new SqlText().Value("2024'--", SqlType.Date).ToQuery();
        Assert.Equal(@"DATE '2024\'--'", query.Readable);
    }

    [Theory]
    [InlineData("1; DROP", SqlType.Int64)]
    [InlineData("9223372036854775808", SqlType.Int64)]
    [InlineData("", SqlType.Int64)]
    [InlineData("1.5", SqlType.Int64)]
    [InlineData("x", SqlType.Float64)]
    [InlineData("", SqlType.Float64)]
    [InlineData("NaN", SqlType.Float64)]
    [InlineData("Infinity", SqlType.Float64)]
    [InlineData("-Infinity", SqlType.Float64)]
    [InlineData("1e400", SqlType.Float64)]
    [InlineData("maybe", SqlType.Bool)]
    [InlineData("True", SqlType.Bool)]
    [InlineData("TRUE", SqlType.Bool)]
    [InlineData("", SqlType.Bool)]
    internal void A_value_that_is_not_valid_for_its_type_throws(string value, SqlType type) =>
        Assert.Throws<ArgumentException>(() => new SqlText().Value(value, type));

    [Theory]
    [InlineData("1e5", SqlType.Float64, "100000")]
    [InlineData("1E-5", SqlType.Float64, "1E-05")]
    [InlineData(" 1.5", SqlType.Float64, "1.5")]
    [InlineData("+5", SqlType.Int64, "5")]
    [InlineData("-7", SqlType.Int64, "-7")]
    internal void A_number_is_written_the_same_in_both_forms(string value, SqlType type, string expected)
    {
        var query = new SqlText().Value(value, type).ToQuery();
        Assert.Equal(expected, query.Readable);
        Assert.Equal(expected, query.Parameters[0].Value);
        Assert.Equal("@p1", query.Parameterized);
    }

    [Fact]
    public void A_reset_takes_out_the_text_and_the_values_after_the_mark()
    {
        var sql = new SqlText().Sql("a = ").Value("1", SqlType.String);
        var mark = sql.Mark();
        sql.Sql(" OR b = ").Value("2", SqlType.String);
        sql.Reset(mark);
        var query = sql.Sql(" OR c = ").Value("3", SqlType.String).ToQuery();
        Assert.Equal("a = '1' OR c = '3'", query.Readable);
        Assert.Equal("a = @p1 OR c = @p2", query.Parameterized);
        Assert.Equal([new SqlParameter("p1", "STRING", "1"), new SqlParameter("p2", "STRING", "3")], query.Parameters);
    }

    // The lines of an inner query are indented. A line break in a value stays escaped in its literal.
    [Fact]
    public void An_indent_follows_each_line_break_of_fixed_text()
    {
        var sql = new SqlText().Sql("SELECT\n  a\nFROM (");
        sql.Indent = 2;
        sql.Sql("\nSELECT a\nFROM t\nWHERE a = ").Value("x\ny", SqlType.String);
        sql.Indent = 0;
        var query = sql.Sql("\n) AS r").ToQuery();

        Assert.Equal("SELECT\n  a\nFROM (\n  SELECT a\n  FROM t\n  WHERE a = 'x\\u000Ay'\n) AS r", query.Readable);
        Assert.Equal("SELECT\n  a\nFROM (\n  SELECT a\n  FROM t\n  WHERE a = @p1\n) AS r", query.Parameterized);
        Assert.Throws<ArgumentOutOfRangeException>(() => sql.Indent = -1);
    }

    [Fact]
    public void A_reserved_field_name_gets_backticks_and_others_do_not() =>
        Assert.Equal("`from`.family", new SqlText().Field("from").Sql(".").Field("family").ToQuery().Readable);

    // BigQuery's escapes in a single-quoted string literal: \\ \' \uXXXX \UXXXXXXXX. Anything else fails.
    private static string Unquote(string literal)
    {
        Assert.True(literal.Length >= 2 && literal[0] == '\'' && literal[^1] == '\'', "The literal is not closed.");
        var result = new StringBuilder();
        var i = 1;
        var end = literal.Length - 1;
        while (i < end)
        {
            var c = literal[i];
            if (c == '\'')
            {
                Assert.Fail("Unescaped quote inside the literal.");
            }
            if (c != '\\')
            {
                result.Append(c);
                i++;
                continue;
            }
            Assert.True(i + 1 < end, "Backslash at the end of the literal.");
            var next = literal[i + 1];
            switch (next)
            {
                case '\\':
                case '\'':
                    result.Append(next);
                    i += 2;
                    break;
                case 'u':
                    result.Append((char)ReadHex(literal, i + 2, 4, end));
                    i += 6;
                    break;
                case 'U':
                    result.Append(char.ConvertFromUtf32(ReadHex(literal, i + 2, 8, end)));
                    i += 10;
                    break;
                default:
                    Assert.Fail("Unknown escape.");
                    break;
            }
        }
        return result.ToString();
    }

    private static int ReadHex(string text, int start, int length, int end)
    {
        Assert.True(start + length <= end, "Short escape.");
        return int.Parse(text.AsSpan(start, length), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture);
    }
}
