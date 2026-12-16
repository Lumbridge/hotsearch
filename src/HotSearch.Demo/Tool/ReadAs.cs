namespace HotSearch.Demo.Tool;

/// <summary>How the tool reads the text in its box.</summary>
public enum ReadAs
{
    /// <summary>As the guess says.</summary>
    Guess,

    /// <summary>As English, to be turned into a query.</summary>
    English,

    /// <summary>As a query, to be read in English.</summary>
    Query,
}

/// <summary>Between the choice of how to read the text and the direction of the translation.</summary>
public static class ReadAsChoice
{
    /// <summary>The choice that reads a text in a direction: the guess when it already gives that direction.</summary>
    public static ReadAs For(string text, Direction direction) =>
        Guess.Of(text) == direction ? ReadAs.Guess : direction == Direction.ToQuery ? ReadAs.English : ReadAs.Query;

    /// <summary>The direction in which a choice reads a text.</summary>
    public static Direction DirectionOf(ReadAs readAs, string text) => readAs switch
    {
        ReadAs.English => Direction.ToQuery,
        ReadAs.Query => Direction.ToEnglish,
        _ => Guess.Of(text),
    };
}
