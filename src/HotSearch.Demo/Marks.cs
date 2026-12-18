namespace HotSearch.Demo;

/// <summary>A part of a text and the most serious message about it. The message is null when there is none.</summary>
/// <param name="Text">The text.</param>
/// <param name="Severity">The most serious message about it, or null.</param>
/// <param name="Part">The class of its colour, as <see cref="ColourSpan.Part"/> has it, or null for none.</param>
public sealed record Mark(string Text, Severity? Severity, string? Part = null);

/// <summary>Splits a text at the words that messages are about so that the page can underline them.</summary>
public static class Marks
{
    /// <summary>The parts in order. Joined again they are always the text.</summary>
    public static IReadOnlyList<Mark> Split(string text, IEnumerable<Message> messages)
    {
        ArgumentNullException.ThrowIfNull(text);
        ArgumentNullException.ThrowIfNull(messages);
        var severities = new Severity?[text.Length];
        foreach (var message in messages.Where(m => m.Length > 0))
        {
            var start = Math.Clamp(message.Start, 0, text.Length);
            var end = Math.Clamp((long)message.Start + message.Length, start, text.Length);
            for (var i = start; i < end; i++)
            {
                if (severities[i] is not { } other || message.Severity > other)
                {
                    severities[i] = message.Severity;
                }
            }
        }

        var marks = new List<Mark>();
        for (var start = 0; start < text.Length;)
        {
            var end = start + 1;
            while (end < text.Length && severities[end] == severities[start])
            {
                end++;
            }

            marks.Add(new Mark(text[start..end], severities[start]));
            start = end;
        }

        return marks;
    }

    /// <summary>The marks split again where the colours start and end, each with its colour. No text is lost.</summary>
    public static IReadOnlyList<Mark> Paint(IReadOnlyList<Mark> marks, IReadOnlyList<ColourSpan> colours)
    {
        ArgumentNullException.ThrowIfNull(marks);
        ArgumentNullException.ThrowIfNull(colours);
        if (colours.Count == 0)
        {
            return marks;
        }

        var length = marks.Sum(m => m.Text.Length);
        var parts = new string?[length];
        foreach (var colour in colours)
        {
            var start = Math.Clamp(colour.Start, 0, length);
            var end = Math.Clamp((long)colour.Start + colour.Length, start, length);
            for (var i = start; i < end; i++)
            {
                parts[i] = colour.Part;
            }
        }

        var painted = new List<Mark>();
        var at = 0;
        foreach (var mark in marks)
        {
            for (var start = 0; start < mark.Text.Length;)
            {
                var end = start + 1;
                while (end < mark.Text.Length && parts[at + end] == parts[at + start])
                {
                    end++;
                }

                painted.Add(mark with { Text = mark.Text[start..end], Part = parts[at + start] });
                start = end;
            }

            at += mark.Text.Length;
        }

        return painted;
    }
}
