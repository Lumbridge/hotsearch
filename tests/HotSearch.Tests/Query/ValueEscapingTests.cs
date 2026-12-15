using HotSearch.Query;

namespace HotSearch.Tests.Query;

public class ValueEscapingTests
{
    [Theory]
    [InlineData("a,b", @"a\,b")]
    [InlineData("xx$xx", @"xx\$xx")]
    [InlineData(@"xx\xx", @"xx\\xx")]
    [InlineData("a|b", @"a\|b")]
    [InlineData("plain", "plain")]
    [InlineData("", "")]
    public void Escape_puts_a_backslash_in_front_of_special_characters(string value, string expected) =>
        Assert.Equal(expected, ValueEscaping.Escape(value));

    [Fact]
    public void Split_ignores_escaped_separators()
    {
        Assert.Equal([@"a\,b", "c"], ValueEscaping.Split(@"a\,b,c", ','));
    }

    [Fact]
    public void Split_does_not_treat_an_escaped_backslash_as_an_escape_of_the_separator()
    {
        Assert.Equal([@"a\\", "b"], ValueEscaping.Split(@"a\\,b", ','));
    }

    [Fact]
    public void Split_of_an_empty_value_gives_one_empty_part()
    {
        Assert.Equal([string.Empty], ValueEscaping.Split(string.Empty, ','));
    }

    [Fact]
    public void Split_keeps_empty_parts()
    {
        Assert.Equal(["a", string.Empty, "b"], ValueEscaping.Split("a,,b", ','));
    }

    [Theory]
    [InlineData(@"a\,b", "a,b")]
    [InlineData(@"xx\\xx", @"xx\xx")]
    [InlineData(@"end\", @"end\")]
    public void Unescape_removes_the_backslash(string value, string expected) =>
        Assert.Equal(expected, ValueEscaping.Unescape(value));

    [Theory]
    [InlineData("a,b|c$d\\e")]
    [InlineData(@"\\,,$$")]
    public void Unescape_reverses_Escape(string value) =>
        Assert.Equal(value, ValueEscaping.Unescape(ValueEscaping.Escape(value)));

    [Fact]
    public void Null_arguments_throw()
    {
        Assert.Throws<ArgumentNullException>(() => ValueEscaping.Escape(null!));
        Assert.Throws<ArgumentNullException>(() => ValueEscaping.Split(null!, ','));
        Assert.Throws<ArgumentNullException>(() => ValueEscaping.Unescape(null!));
    }
}
