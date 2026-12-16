using HotSearch.Definitions;

namespace HotSearch.English;

/// <summary>
/// Translates texts back, to see that each gives one request and nothing else (R156), and keeps what each gave. The work has
/// one limit for everything that is written for one text, so that many readings do not take long.
/// </summary>
/// <param name="vocabulary">The words of the translator.</param>
/// <param name="maxLength">The longest text to translate. A longer one gives nothing.</param>
internal sealed class ReadBacks(Vocabulary vocabulary, int maxLength)
{
    // The most work for everything that is written for one text: steps of the parser, and one for each character.
    private const int MostSteps = 400_000;

    // The words for a date are checked with a fixed day: none that the writer uses is about today.
    private static readonly DateTimeOffset AnyDay = new(2000, 1, 1, 0, 0, 0, TimeSpan.Zero);

    private readonly Dictionary<string, TextReading> _known = new(StringComparer.Ordinal);
    private int _left = MostSteps;
    private int _kept;

    /// <summary>The longest text to translate.</summary>
    public int MaxLength => maxLength;

    /// <summary>True when no work is left, so that nothing more can be checked.</summary>
    public bool IsGone => _left <= _kept;

    /// <summary>True when more than half of the work is used, so that a text that is not likely to be right is not tried.</summary>
    public bool IsScarce => _left < MostSteps / 2;

    /// <summary>The work that was used, in the same steps as the limit.</summary>
    public int Used => MostSteps - _left;

    /// <summary>The number of times that a text was translated back again after what it gives was known.</summary>
    public int Repeated { get; private set; }

    /// <summary>The number of texts that were translated back.</summary>
    public int Count => _known.Count;

    /// <summary>Lets the next texts take one share of the work that is left, of a number of shares.</summary>
    public void Share(int shares) => _kept = _left - (_left / shares);

    /// <summary>True when the text gives exactly the request. False too when there is no work left to see it.</summary>
    public bool Gives(string text, SearchRequest request)
    {
        if (_known.TryGetValue(text, out var known) && (known.IsOnly is not null || known.First != request))
        {
            return known.IsOnly == true && known.First == request;
        }

        if (IsGone || text.Length > maxLength)
        {
            return false;
        }

        if (_known.TryGetValue(text, out known) && known.IsOnly is not null)
        {
            Repeated++;
        }

        // A long text takes work for its length too.
        var read = SearchTranslator.ReadBack(text, request, vocabulary, AnyDay, _left - _kept);
        _left -= read.Steps + text.Length;
        if (read is { First: null, IsOnly: null })
        {
            return false;
        }

        _known[text] = read;
        return read.IsOnly == true && read.First == request;
    }
}

/// <summary>What a text gives, read until it is certain that it is not only the request that was asked about.</summary>
/// <param name="First">The first request that the text gives, or null when there is none.</param>
/// <param name="IsOnly">
/// True when the text gives only that, false when it gives another too or nothing, null when that is not known. With no first
/// request either, the steps were gone before there was one.
/// </param>
/// <param name="Steps">The work that it took.</param>
internal sealed record TextReading(SearchRequest? First, bool? IsOnly, int Steps);
