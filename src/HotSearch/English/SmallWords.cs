namespace HotSearch.English;

/// <summary>
/// Makes small words plain before the parser reads them (R253). <c>Called</c> becomes <c>named</c>. <c>The</c> after
/// <c>with</c> is left out, and so is <c>who are</c> before a word that describes a person by itself, such as
/// <c>aged</c>. Each token keeps its place in the text.
/// </summary>
internal static class SmallWords
{
    private static readonly string[] Relatives = ["who", "that", "which"];

    private static readonly string[] Verbs = ["is", "are", "was", "were"];

    private static readonly string[] Describing = ["named", "called", "born", "aged", "older", "younger"];

    // Before a number these are an age: "who are over 65".
    private static readonly string[] AgeWords = ["over", "under", "above", "below", "between", "at"];

    /// <summary>The tokens with the small words made plain.</summary>
    public static List<Token> Plain(List<Token> tokens)
    {
        var plain = new List<Token>(tokens.Count);
        for (var i = 0; i < tokens.Count; i++)
        {
            var token = tokens[i];
            if (IsAny(i, Relatives) && IsAny(i + 1, Verbs) && i > 0 && (IsAny(i + 2, Describing) || IsAny(i + 2, AgeWords)))
            {
                i++;
                continue;
            }

            if (token.Is("the") && i + 1 < tokens.Count && IsAny(i - 1, ["with", "having", "have", "has"]))
            {
                continue;
            }

            plain.Add(token.Is("called") && StartsValue(i + 1) ? token with { Text = "named" } : token);
        }

        return plain;

        bool IsAny(int at, string[] words) => at >= 0 && at < tokens.Count && Array.Exists(words, tokens[at].Is);

        // "with address called" and "with address called born after 1980" have the value called.
        bool StartsValue(int at) =>
            at < tokens.Count && (tokens[at].Quoted
                || (!tokens[at].IsPunctuation && !Vocabulary.IsReserved(tokens[at].Text) && !Vocabulary.IsClauseStart(tokens[at].Text))
                || tokens[at].Is("not"));
    }
}
