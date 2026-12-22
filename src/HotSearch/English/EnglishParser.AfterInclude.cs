using HotSearch.Definitions;
using HotSearch.Query;

namespace HotSearch.English;

// A condition straight after an include (R190). An include brings in every linked resource, so FHIR cannot put a
// condition on what it brings in. Words that describe what they follow, as in "patients including the GP named Smith",
// are an error when the included type has what they ask for. Any other condition, as in "observations including the
// encounter with status final", stays on the open nouns, with a warning when the included type has it too. After a comma,
// a clause is plainly about the subject, so both suggest one.
internal sealed partial class EnglishParser
{
    private const string CannotHaveCondition = "an include brings in every linked resource and cannot have a condition";

    // The words that describe what they follow, with the parameter they ask for and what a message calls it.
    private static readonly (string Word, string Code, string Name)[] Descriptions =
    [
        ("named", "name", "name"), ("born", "birthdate", "birth date"), ("aged", "birthdate", "age"),
        ("older", "birthdate", "age"), ("younger", "birthdate", "age"),
    ];

    // What the include straight before the clause brings in, or null. Set with _open.
    private Noun? _included;

    // True in a parse that checks whether another text reads, which makes no such check itself.
    private bool _checking;

    // What an include that ends at the position, or at an "and" straight before it, brings in: a noun inside the open
    // ones, with every type that the nouns of the include name. For almost any type, the types of the open nouns and
    // Patient stand for all: they have every parameter that a clause can ask an open noun for, and a name and a birth date.
    private Noun? Included(Draft draft, int position)
    {
        if (draft.LastInclude is not { } last || (last.End != position && (last.End != position - 1 || !_tokens[last.End].Is("and"))))
        {
            return null;
        }

        var types = last.Types ?? [.. _open.SelectMany(n => n.Types).Append("Patient").Distinct(StringComparer.Ordinal)];
        return new Noun(-1, types) { AnyType = types.Count > 1, Parent = _open[0] };
    }

    private static string IncludedWords(Noun included) =>
        included.Types.Count == 1 ? $"the included {string.Join(' ', ResourceNames.Words(included.Types[0]))}" : "the included resources";

    // The error for a clause that describes what the include before it brings in. True when there is one.
    private bool DescribesIncluded(Draft draft, Noun included, int position)
    {
        var (words, end) = (Original(position, position + 1), position + 1);
        if (IsWord(position, "whose"))
        {
            // A longer name that only an open noun has is not a name of the included type.
            end = included.Types.Select(t => NameEnd(new Noun(-1, [t]), position + 1)).DefaultIfEmpty(-1).Max();
            if (end < 0 || _open.Any(n => NameEnd(n, position + 1) > end))
            {
                return false;
            }

            words = $"whose {Stem(position + 1, end)}";
        }
        else if (!Descriptions.Any(d => IsWord(position, d.Word) && Has(included, n => ParameterOf(n, d.Code) is not null)))
        {
            return false;
        }

        end = Math.Max(end, ReadForIncluded(included, position));
        if (Keeps(end, Decisive))
        {
            var from = draft.LastInclude!.End;
            var comma = TranslatesWithComma(from);
            Fail(end, Decisive, Error(
                MessageCodes.ConditionOnInclude,
                $"\"{words}\" straight after an include is about {IncludedWords(included)}, but {CannotHaveCondition}."
                    + (comma ? $" To say it about {OwnerWords(Floor(draft))}, put a comma before it." : string.Empty),
                from,
                end,
                comma ? [", " + Original(from, end)] : null));
        }

        return true;
    }

    // The token after the longest name at a position that "whose" can give of the noun, with any possessive; or -1.
    private int NameEnd(Noun noun, int position)
    {
        var end = position < _tokens.Count ? NamesOf(noun, _tokens, position).Select(n => n.Next).DefaultIfEmpty(-1).Max() : -1;
        for (var i = position; i < _tokens.Count && i < position + LongestName && !_tokens[i].Quoted && !_tokens[i].IsPunctuation; i++)
        {
            if (Tokenizer.PossessiveStem(_tokens[i]) is { } stem)
            {
                Token[] words = [.. _tokens.Skip(position).Take(i - position), _tokens[i] with { Text = stem }];
                return NamesOf(noun, words, 0).Any(n => n.Next == words.Length) ? Math.Max(end, i + 1) : end;
            }
        }

        return end;
    }

    // The token after the clause at the position as each included type alone would read it, the furthest; or -1.
    private int ReadForIncluded(Noun included, int position)
    {
        var (failure, open, blocked) = (_failure, _open, _blocked);
        _included = null;
        var end = -1;
        foreach (var type in included.Types)
        {
            var draft = Draft.ForType(type);
            _open = [draft.Noun];
            foreach (var parser in _clauses)
            {
                Step();
                foreach (var (_, next) in parser(draft, position, false))
                {
                    Step();
                    end = Math.Max(end, next);
                }
            }
        }

        (_failure, _open, _blocked, _included) = (failure, open, blocked, included);
        return end;
    }

    // True when the whole text reads with a comma before a token, so that the clause there is about the subject.
    private bool TranslatesWithComma(int position)
    {
        var start = _tokens[position].Start;
        return Reads($"{_text[..start]}, {_text[start..]}");
    }

    // True when another text reads, such as the text of a suggestion. A parse that checks a text makes no such check.
    private bool Reads(string text)
    {
        if (_checking)
        {
            return false;
        }

        var (tokens, error) = Tokenizer.Tokenize(text);
        if (error is not null || tokens.Count == 0)
        {
            return false;
        }

        var parser = new EnglishParser(_vocabulary, text, tokens, _now) { _steps = _steps, _checking = true };
        var reads = parser.Parse().Any(d => d.ListCondition is null);
        _steps = parser._steps;
        return reads;
    }

    // A clause that was read for an open noun straight after an include, with the warning that says so. "and" keeps the
    // open nouns, so after it only a description warns. "named" and "whose" have their warning already.
    private Draft AfterInclude(Draft draft, Draft read, Noun owner, int position, int next, Noun included, bool date = false)
    {
        OuterClause? outer = null;
        if (Descriptions.FirstOrDefault(d => IsWord(position, d.Word)) is { Word: { } word } description)
        {
            outer = word == "named" ? null : AboutOuter(draft, owner, included, word, description.Name, n => ParameterOf(n, description.Code) is not null);
        }
        else if (read.LastInclude!.End == position && !IsWord(position, "whose") && (date ? IncludedHasDate(included, read) : IncludedHas(included, position, next, read.List)))
        {
            outer = new OuterClause(
                MessageCodes.ConditionAfterInclude,
                null,
                $"is read as about {OwnerWords(owner)}, not about {IncludedWords(included)}: {CannotHaveCondition}.",
                ReferenceEquals(owner, Floor(draft)));
        }

        return outer is null ? read
            : read.List is { } list && list.ClauseStart == position ? read with { List = list with { Outer = outer } }
            : read.Add(OfOuter(outer, position, next));
    }

    // True when an included type has what a clause asks for: the parameter that it names, whatever the value, or else all
    // of the clause. "with location period after 2020" is not about a type with only a location.
    private bool IncludedHas(Noun included, int position, int next, ListState? list) =>
        (list is { NameFrom: >= 0 } named && named.ClauseStart == position && Has(included, n => NamesOf(n, _tokens, named.NameFrom).Any(x => x.Next == named.NameTo)))
        || ReadForIncluded(included, position) >= next;

    // True when a date with no name, which was read for an open noun, could be that of an included type. Its birth and
    // death dates count only when the date read is one of those, as for the open nouns (R61).
    private bool IncludedHasDate(Noun included, Draft read)
    {
        var person = read.Criteria?.Head.Criterion is ParameterCriterion { Code: var code } && BirthAndDeath.Contains(code, StringComparer.Ordinal);
        return included.Types.Any(t => DefaultDates(Draft.ForType(t)).Any(d => person || !BirthAndDeath.Contains(d.Code, StringComparer.Ordinal)));
    }
}
