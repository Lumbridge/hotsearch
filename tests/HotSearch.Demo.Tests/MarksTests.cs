namespace HotSearch.Demo.Tests;

public class MarksTests
{
    private static Message At(Severity severity, int start, int length) => new(severity, "x", "x", start, length, []);

    [Fact]
    public void Text_without_messages_is_one_part()
    {
        Assert.Equal([new Mark("patients", null)], Marks.Split("patients", []));
        Assert.Empty(Marks.Split("", []));
    }

    [Fact]
    public void Words_of_a_message_are_marked()
    {
        Assert.Equal(
            [new Mark("ab", null), new Mark("cd", Severity.Note), new Mark("ef", null)],
            Marks.Split("abcdef", [At(Severity.Note, 2, 2)]));
    }

    [Fact]
    public void Where_messages_overlap_the_most_serious_wins()
    {
        Assert.Equal(
            [new Mark("a", Severity.Note), new Mark("bc", Severity.Error), new Mark("d", Severity.Note), new Mark("ef", null)],
            Marks.Split("abcdef", [At(Severity.Note, 0, 4), At(Severity.Error, 1, 2)]));
    }

    [Theory]
    [InlineData(0, 0)]
    [InlineData(-1, 2)]
    [InlineData(6, 1)]
    [InlineData(4, 9)]
    [InlineData(int.MaxValue, int.MaxValue)]
    public void No_text_is_lost_when_a_position_is_outside(int start, int length)
    {
        var marks = Marks.Split("abcdef", [At(Severity.Warning, start, length)]);

        Assert.Equal("abcdef", string.Concat(marks.Select(m => m.Text)));
    }

    [Fact]
    public void Colours_split_the_marks_and_keep_their_messages()
    {
        IReadOnlyList<Mark> marks = [new("ab", null), new("cd", Severity.Error)];

        Assert.Equal(
            [new Mark("a", null), new Mark("b", null, "path"), new Mark("c", Severity.Error, "path"), new Mark("d", Severity.Error)],
            Marks.Paint(marks, [new ColourSpan(1, 2, "path")]));
    }

    [Fact]
    public void No_text_is_lost_when_a_colour_is_outside()
    {
        var painted = Marks.Paint([new Mark("abc", null)], [new ColourSpan(-2, 3, "name"), new ColourSpan(2, 9, "value")]);

        Assert.Equal([new Mark("a", null, "name"), new Mark("b", null), new Mark("c", null, "value")], painted);
    }
}
