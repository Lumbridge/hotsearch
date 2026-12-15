using HotSearch.English;

namespace HotSearch.Tests.English;

public class TokenizerTests
{
    private static IReadOnlyList<Token> Tokens(string text)
    {
        var (tokens, error) = Tokenizer.Tokenize(text);
        Assert.Null(error);
        return tokens;
    }

    private static string[] Texts(string text) => [.. Tokens(text).Select(t => t.Text)];

    [Fact]
    public void Splits_at_white_space_and_keeps_positions()
    {
        var tokens = Tokens("  patients   named\tSmith ");
        Assert.Equal(["patients", "named", "Smith"], tokens.Select(t => t.Text));
        Assert.Equal([2, 13, 19], tokens.Select(t => t.Start));
        Assert.Equal([8, 5, 5], tokens.Select(t => t.Length));
        Assert.All(tokens, t => Assert.False(t.Quoted));
    }

    [Fact]
    public void Empty_text_has_no_tokens() => Assert.Empty(Tokens("   "));

    [Theory]
    [InlineData("Smith, John", new[] { "Smith", ",", "John" })]
    [InlineData("Smith,", new[] { "Smith", "," })]
    [InlineData("a,b c", new[] { "a,b", "c" })]
    [InlineData(",a", new[] { ",a" })]
    public void A_comma_before_white_space_or_the_end_is_its_own_token(string text, string[] expected) =>
        Assert.Equal(expected, Texts(text));

    [Theory]
    [InlineData("((a b))", new[] { "(", "(", "a", "b", ")", ")" })]
    [InlineData("(a), b", new[] { "(", "a", ")", ",", "b" })]
    [InlineData("f(x)y", new[] { "f(x)y" })]
    public void Brackets_at_the_start_or_end_of_a_word_are_their_own_tokens(string text, string[] expected) =>
        Assert.Equal(expected, Texts(text));

    [Fact]
    public void Punctuation_inside_a_word_stays_in_the_word() =>
        Assert.Equal(
            ["http://acme.org/a|b$c", "O'Brien", "1234-5", "a:b", "x.y"],
            Texts("http://acme.org/a|b$c O'Brien 1234-5 a:b x.y"));

    [Theory]
    [InlineData("patients.", new[] { "patients" })]
    [InlineData("patients?", new[] { "patients" })]
    [InlineData("patients! ", new[] { "patients" })]
    [InlineData("patients..", new[] { "patients." })]
    [InlineData("Dr. Smith", new[] { "Dr.", "Smith" })]
    public void One_full_stop_question_mark_or_exclamation_mark_at_the_end_is_ignored(string text, string[] expected) =>
        Assert.Equal(expected, Texts(text));

    [Fact]
    public void Double_quotes_hold_a_value_together()
    {
        var token = Tokens("named \"Le Fay\" x")[1];
        Assert.Equal(new Token("Le Fay", 6, 8, true), token);
    }

    [Fact]
    public void A_backslash_quote_is_a_quote_inside_double_quotes() =>
        Assert.Equal("say \"hi\" now", Tokens("\"say \\\"hi\\\" now\"")[0].Text);

    [Fact]
    public void A_quoted_value_can_be_empty() => Assert.Equal(new Token("", 0, 2, true), Tokens("\"\"")[0]);

    [Fact]
    public void Brackets_and_commas_next_to_quotes_are_tokens() =>
        Assert.Equal(["(", "Le Fay", ")", ","], Texts("(\"Le Fay\"),"));

    [Fact]
    public void Single_quotes_hold_a_value_together_when_one_opens_a_word_and_a_later_one_closes_a_word()
    {
        var tokens = Tokens("named 'Le Fay', x");
        Assert.Equal(new Token("Le Fay", 6, 8, true), tokens[1]);
        Assert.Equal(",", tokens[2].Text);
    }

    [Theory]
    [InlineData("O'Brien", "O'Brien")]
    [InlineData("'tis", "'tis")]
    [InlineData("patients'", "patients'")]
    public void An_apostrophe_that_does_not_open_and_close_stays_in_the_word(string text, string expected)
    {
        var token = Assert.Single(Tokens(text));
        Assert.Equal(expected, token.Text);
        Assert.False(token.Quoted);
    }

    [Theory]
    [InlineData("named \"Le Fay", 6)]
    [InlineData("named \"a\" and \"b", 14)]
    [InlineData("\"a \\\"", 0)]
    public void A_quote_with_no_end_is_an_error_at_the_opening_quote(string text, int start)
    {
        var (tokens, error) = Tokenizer.Tokenize(text);
        Assert.Empty(tokens);
        Assert.NotNull(error);
        Assert.Equal(Severity.Error, error.Severity);
        Assert.Equal("unclosed-quote", error.Code);
        Assert.Equal((start, 1), (error.Start, error.Length));
    }

    [Fact]
    public void Curly_quotes_non_breaking_spaces_and_dashes_are_read_as_plain_characters_in_place()
    {
        const string text = "named “Le Fay” code 1234–5 ‘x y’ O’Brien";
        var tokens = Tokens(text);
        Assert.Equal(["named", "Le Fay", "code", "1234-5", "x y", "O'Brien"], tokens.Select(t => t.Text));
        Assert.Equal([false, true, false, false, true, false], tokens.Select(t => t.Quoted));
        Assert.Equal("“Le Fay”", text.Substring(tokens[1].Start, tokens[1].Length));
        Assert.Equal("1234–5", text.Substring(tokens[3].Start, tokens[3].Length));
        Assert.Equal(text.Length, Tokenizer.Normalise(text).Length);
    }

    [Theory]
    [InlineData("Smith's", "Smith")]
    [InlineData("patients'", "patients")]
    [InlineData("O'Brien", null)]
    [InlineData("s's", "s")]
    [InlineData("'s", null)]
    public void The_possessive_stem_is_offered_but_not_split(string word, string? stem)
    {
        var token = Assert.Single(Tokens(word));
        Assert.Equal(word, token.Text);
        Assert.Equal(stem, Tokenizer.PossessiveStem(token));
    }

    [Fact]
    public void A_quoted_word_has_no_possessive_stem() =>
        Assert.Null(Tokenizer.PossessiveStem(Tokens("\"Smith's\"")[0]));

    [Fact]
    public void Many_brackets_are_quick()
    {
        var tokens = Tokens(new string('(', 10_000));
        Assert.Equal(10_000, tokens.Count);
    }
}
