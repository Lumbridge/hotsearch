namespace HotSearch.Demo.Tool;

/// <summary>Guesses whether a text is English or a query so that the tool needs only one box.</summary>
public static class Guess
{
    /// <summary>
    /// <see cref="Direction.ToEnglish"/> when the text looks like a query: it starts with an address, a method,
    /// <c>[base]</c> or <c>/</c>; with a word and a <c>?</c>; or with a word that starts with a capital and a <c>/</c>
    /// (<c>Patient/123/Observation</c>). It also looks like one when it has an <c>=</c> before its first space.
    /// Anything else is English.
    /// </summary>
    public static Direction Of(string text) => QueryLook.IsQuery(text) ? Direction.ToEnglish : Direction.ToQuery;
}
