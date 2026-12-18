namespace HotSearch.Demo;

/// <summary>A part of a text in the colour of a part of a query.</summary>
/// <param name="Start">The position.</param>
/// <param name="Length">The length.</param>
/// <param name="Part">The class of the colour: path, name, prefix, value or separator, as a query has them.</param>
public sealed record ColourSpan(int Start, int Length, string Part);

/// <summary>Where a text has the colours of a query.</summary>
public static class Colours
{
    /// <summary>The words of English in the colours of the parts that they give.</summary>
    public static IReadOnlyList<ColourSpan> OfWords(IReadOnlyList<WordSpan> words) =>
    [
        .. words.Select(w => new ColourSpan(w.Start, w.Length, w.Role switch
        {
            WordRole.Type => "path",
            WordRole.Name => "name",
            WordRole.Prefix => "prefix",
            _ => "value",
        })),
    ];

    /// <summary>A query in its colours, as the answer shows it. The prefix of a value has its own.</summary>
    public static IReadOnlyList<ColourSpan> OfQuery(string query)
    {
        var spans = new List<ColourSpan>();
        var at = 0;
        foreach (var part in QueryParts.Split(query))
        {
            var prefix = part.Kind == QueryPartKind.Value ? QueryParts.PrefixLength(part.Text) : 0;
            if (prefix > 0)
            {
                spans.Add(new ColourSpan(at, prefix, "prefix"));
                spans.Add(new ColourSpan(at + prefix, part.Text.Length - prefix, "value"));
            }
            else
            {
                spans.Add(new ColourSpan(at, part.Text.Length, part.Kind.ToString().ToLowerInvariant()));
            }

            at += part.Text.Length;
        }

        return spans;
    }

    /// <summary>
    /// The colours of an earlier text that still hold for the text now: those that end before the first character that
    /// is different. So the words before a change keep their colours while the change is read.
    /// </summary>
    public static IReadOnlyList<ColourSpan> Kept(string before, IReadOnlyList<ColourSpan> colours, string now)
    {
        var same = 0;
        while (same < before.Length && same < now.Length && before[same] == now[same])
        {
            same++;
        }

        // A word that ends at the change keeps its colour only when the text now ends there or has a space or a mark
        // after it. Else the word is longer now, such as Smith in Smithson.
        var ends = same == now.Length || !char.IsLetterOrDigit(now[same]);
        return [.. colours.Where(c => c.Start + c.Length < same || (ends && c.Start + c.Length == same))];
    }

    /// <summary>The colours of an example of the guide: of its words when it is English, of its parts when it is a query.</summary>
    public static IReadOnlyList<ColourSpan> OfExample(GuideExample example)
    {
        ArgumentNullException.ThrowIfNull(example);
        if (example.Direction == Direction.ToEnglish)
        {
            return OfQuery(example.Text);
        }

        // A count by groups has no FHIR query but has its words, so the words come from the requests and not the queries.
        var translator = Translators.GetOrAdd(example.Version, v => new SearchTranslator(v));
        return OfWords(translator.Interpret(example.Text).Words);
    }

    private static readonly System.Collections.Concurrent.ConcurrentDictionary<FhirVersion, SearchTranslator> Translators = new();
}
