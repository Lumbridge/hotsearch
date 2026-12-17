namespace HotSearch.Demo;

/// <summary>A part of a text and the most serious message about it. The message is null when there is none.</summary>
public sealed record Mark(string Text, Severity? Severity);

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
}
