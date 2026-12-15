using System.Text;

namespace HotSearch.English;

/// <summary>A word, punctuation mark or quoted value of the English text.</summary>
/// <param name="Text">
/// The text: for a word, the word with curly quotes, unusual spaces and dashes made plain; for a quoted value, the
/// text inside the quotes.
/// </param>
/// <param name="Start">The position in the original text. For a quoted value, the position of the opening quote.</param>
/// <param name="Length">The length in the original text, with the quotes of a quoted value.</param>
/// <param name="Quoted">True for a quoted value, which is always a value, never a keyword or a name.</param>
internal readonly record struct Token(string Text, int Start, int Length, bool Quoted)
{
    /// <summary>The position after the token.</summary>
    public int End => Start + Length;

    /// <summary>True when the token is the unquoted word, in any case.</summary>
    public bool Is(string word) => !Quoted && string.Equals(Text, word, StringComparison.OrdinalIgnoreCase);

    /// <summary>True for an unquoted bracket or a comma.</summary>
    public bool IsPunctuation => !Quoted && Text is "(" or ")" or ",";
}

/// <summary>
/// Splits English into tokens. Words split at white space only. A comma before white space or the end, and a bracket
/// at the start or end of a word, are tokens of their own. Other punctuation stays in the word.
/// </summary>
internal static class Tokenizer
{
    /// <summary>
    /// Replaces curly quotes, unusual spaces and dashes with the plain characters, one for one, so positions do not
    /// change.
    /// </summary>
    public static string Normalise(string text)
    {
        var chars = text.ToCharArray();
        for (var i = 0; i < chars.Length; i++)
        {
            chars[i] = chars[i] switch
            {
                '“' or '”' or '„' or '‟' => '"',
                '‘' or '’' or '‚' or '‛' => '\'',
                '‐' or '‑' or '‒' or '–' or '—' or '―' or '−' => '-',
                var c when c != ' ' && char.IsWhiteSpace(c) => ' ',
                var c => c,
            };
        }

        return new string(chars);
    }

    /// <summary>Splits the text into tokens.</summary>
    /// <returns>The tokens, or no tokens and an <c>unclosed-quote</c> error.</returns>
    public static (IReadOnlyList<Token> Tokens, Message? Error) Tokenize(string text)
    {
        var s = Normalise(text);
        var end = s.Length;
        while (end > 0 && s[end - 1] == ' ')
        {
            end--;
        }

        if (end > 0 && s[end - 1] is '.' or '?' or '!')
        {
            end--;
        }

        var tokens = new List<Token>();
        var i = 0;
        while (i < end)
        {
            var c = s[i];
            if (c == ' ')
            {
                i++;
            }
            else if (c is '(' or ')' || (c == ',' && (i + 1 == end || s[i + 1] == ' ')))
            {
                tokens.Add(new Token(c.ToString(), i, 1, false));
                i++;
            }
            else if (c == '"')
            {
                if (ReadDoubleQuoted(s, i, end) is not { } quoted)
                {
                    return ([], UnclosedQuote(i));
                }

                tokens.Add(quoted);
                i = quoted.End;
            }
            else if (c == '\'' && SingleQuoteEnd(s, i, end) is { } close)
            {
                tokens.Add(new Token(s[(i + 1)..close], i, close + 1 - i, true));
                i = close + 1;
            }
            else
            {
                i = ReadWord(s, i, end, tokens);
            }
        }

        return (tokens.AsReadOnly(), null);
    }

    /// <summary>
    /// The word without a possessive <c>'s</c> or a final apostrophe after an s, such as Smith for <c>Smith's</c>.
    /// A value always uses the whole word.
    /// </summary>
    /// <returns>The stem, or null when the token is quoted or is not possessive.</returns>
    public static string? PossessiveStem(Token token)
    {
        var text = token.Text;
        if (token.Quoted || text.Length <= 2)
        {
            return null;
        }

        if (text.EndsWith("'s", StringComparison.OrdinalIgnoreCase))
        {
            return text[..^2];
        }

        return text.EndsWith("s'", StringComparison.OrdinalIgnoreCase) ? text[..^1] : null;
    }

    private static Token? ReadDoubleQuoted(string s, int start, int end)
    {
        var builder = new StringBuilder();
        for (var j = start + 1; j < end; j++)
        {
            if (s[j] == '\\' && j + 1 < end && s[j + 1] == '"')
            {
                builder.Append('"');
                j++;
            }
            else if (s[j] == '"')
            {
                return new Token(builder.ToString(), start, j + 1 - start, true);
            }
            else
            {
                builder.Append(s[j]);
            }
        }

        return null;
    }

    // The first later apostrophe that ends a word: before white space or the end, after any closing brackets and commas.
    private static int? SingleQuoteEnd(string s, int start, int end)
    {
        for (var j = start + 1; j < end; j++)
        {
            if (s[j] != '\'')
            {
                continue;
            }

            var k = j + 1;
            while (k < end && s[k] is ')' or ',')
            {
                k++;
            }

            if (k == end || s[k] == ' ')
            {
                return j;
            }
        }

        return null;
    }

    private static int ReadWord(string s, int start, int end, List<Token> tokens)
    {
        var wordEnd = start;
        while (wordEnd < end && s[wordEnd] != ' ')
        {
            wordEnd++;
        }

        var last = wordEnd;
        while (last > start && s[last - 1] is '(' or ')' or ',')
        {
            last--;
        }

        if (last > start)
        {
            tokens.Add(new Token(s[start..last], start, last - start, false));
        }

        for (var j = last; j < wordEnd; j++)
        {
            tokens.Add(new Token(s[j].ToString(), j, 1, false));
        }

        return wordEnd;
    }

    private static Message UnclosedQuote(int position) =>
        new(Severity.Error, MessageCodes.UnclosedQuote, "This quote has no closing quote.", position, 1, []);
}
