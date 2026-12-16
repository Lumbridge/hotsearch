using System.Globalization;
using HotSearch.Definitions;
using HotSearch.Query;

namespace HotSearch.English;

// Clauses whose values only the server checks, and near (R90 to R92): "using query NAME with a=1 and b=2",
// "raw \"name=value\"", and "within 10 km of 52.48,-1.89" or "near 52.48,-1.89".
internal sealed partial class EnglishParser
{
    private static readonly PhraseTable<string> QueryWords = new(
    [
        ("using query", "using query"), ("using the query", "using the query"),
        ("using named query", "using named query"), ("using the named query", "using the named query"),
    ]);

    // The distance units of near (R91): the unit as written in the query, and whether that is the word itself.
    private static readonly Dictionary<string, string> NearUnits = new(StringComparer.OrdinalIgnoreCase)
    {
        ["km"] = "km", ["kilometre"] = "km", ["kilometres"] = "km", ["kilometer"] = "km", ["kilometers"] = "km",
        ["m"] = "m", ["metre"] = "m", ["metres"] = "m", ["meter"] = "m", ["meters"] = "m",
        ["mi"] = "[mi_i]", ["mile"] = "[mi_i]", ["miles"] = "[mi_i]",
    };

    // "using query" and "raw" are about the whole search, whatever nouns are open.
    private List<(Draft Draft, int Next)> PassThroughClause(Draft draft, int position, bool afterConnector)
    {
        var results = new List<(Draft Draft, int Next)>();
        foreach (var (_, next) in QueryWords.Match(_tokens, position))
        {
            if (!InBrackets(draft, position, next))
            {
                results.AddRange(NamedQuery(draft, position, next));
            }
        }

        if (IsWord(position, "raw") && !InBrackets(draft, position, position + 1))
        {
            results.AddRange(Raw(draft, position));
        }

        return results;
    }

    // What ReadRaw read, by the scope and the parameter.
    private readonly Dictionary<(SearchScope Scope, string Name, string Value), SearchRequest?> _rawRead = [];

    private List<(Draft Draft, int Next)> NearClause(Draft draft, int position, bool afterConnector) =>
        IsWord(position, "within") || IsWord(position, "near") ? Near(draft, position) : [];

    // "using query name with a=1 and b=2": _query, then each pair as it is (R90).
    private List<(Draft Draft, int Next)> NamedQuery(Draft draft, int clauseStart, int position)
    {
        var results = new List<(Draft Draft, int Next)>();
        if (position == _tokens.Count)
        {
            Fail(position, Specific, Error(MessageCodes.MissingValue, "Give the name of the query, such as \"using query current-high-risk\".", clauseStart, position));
            return results;
        }

        if (Common(draft, "_query", clauseStart, position) is not { } parameter || ValueToken(position) is not { } name)
        {
            return results;
        }

        SearchValue value = parameter.Type == ParameterType.Token ? new TokenValue(null, name.Text) : new TextValue(name.Text);
        var start = _tokens[clauseStart].Start;
        var query = new ParsedCriterion(new ParameterCriterion([], "_query", null, [value]), start, _tokens[position].End - start, SubjectOf(draft))
        {
            NameStart = start,
            NameLength = _tokens[position - 1].End - start,
            ValueStart = name.Start,
            ValueLength = name.Length,
        };
        var result = draft.Add(query) with { OpenValue = name.Quoted ? -1 : position };
        results.Add((result, position + 1));

        // "with a=1, b=2 and c=3": the pairs, up to the first text that is not one.
        var at = position + 1;
        if (!IsWord(at, "with"))
        {
            return results;
        }

        at++;
        var any = false;
        while (at < _tokens.Count && Pair(draft, at) is { } pair)
        {
            if (pair.Problem is not null)
            {
                BadRaw(pair.Problem, at, at, null);
                break;
            }

            result = PassThrough(result, pair.Name, pair.Value, at, at, $"{_tokens[at].Text} is a parameter of the named query, which only the server knows, so it is passed to the server as it is.");
            any = true;
            results.Add((result, at + 1));
            if (at + 1 == _tokens.Count || Connector(at + 1) is not { } next || next == _tokens.Count || Pair(result, next) is null)
            {
                break;
            }

            at = next;
        }

        if (!any && at < _tokens.Count && !_tokens[at].Quoted && Names(draft, at).Count == 0)
        {
            Fail(at, General, Error(MessageCodes.MissingValue, "Give the parameters of the query as name=value, such as \"with a=1 and b=2\".", at, at + 1));
        }

        return results;
    }

    /// <summary>A name=value token, with the problem when it is not one parameter; or null when it has no =.</summary>
    private (string Name, string Value, string? Problem, bool IsHeld)? Pair(Draft draft, int position)
    {
        var token = _tokens[position];
        if (token.IsPunctuation)
        {
            return null;
        }

        var text = token.Text;
        var equals = text.IndexOf('=', StringComparison.Ordinal);
        if (equals < 0)
        {
            return null;
        }

        var name = text[..equals].Trim();
        var value = text[(equals + 1)..];
        var problem = name.Length == 0 ? "The parameter has no name before the =."
            : text.Contains('&', StringComparison.Ordinal) ? "A parameter cannot have a & in it: give each parameter on its own."
            : value.Length == 0 ? $"{name} has no value after the =. A server ignores a parameter with no value."
            : value.Trim().Length != value.Length ? $"The value of {name} starts or ends with a space, which a server would read as part of it. Leave the space out."
            : null;
        var held = problem is null && QueryReader.IsHeldName(name);
        return (name, value, held ? Held(name, value, HeldEnglish(draft, name, value)) : problem, held);
    }

    // R112: a name that the query holds itself, which a parameter passed as it is would change.
    private static string Held(string name, string value, string? phrase)
    {
        var baseName = name.Split(':')[0];
        var english = baseName switch
        {
            "_type" => " Name the types at the start instead, such as \"observations and conditions\".",
            "_query" => $" Write \"using query {value}\" instead.",
            _ when phrase is not null => $" Write \"{phrase}\" instead.",
            _ => string.Empty,
        };
        return $"{baseName} is part of the search that Hotsearch writes itself, so it cannot be passed as it is.{english}";
    }

    // The English phrase for a result option or include given with raw (R112), or null when there is none. The phrase
    // translates back to the same option (R156).
    private string? HeldEnglish(Draft draft, string name, string value) =>
        ReadRaw(draft, name, value) is { Criteria.Count: 0 } held ? EnglishWriter.WriteOptions(held, _vocabulary) : null;

    // A raw parameter as the query reader reads it on the types searched, or null when it has an error there or would not be
    // written as the same name and value again (R157). Its text is plain, with nothing percent-encoded.
    private SearchRequest? ReadRaw(Draft draft, string name, string value)
    {
        if (_rawRead.TryGetValue((draft.Scope, name, value), out var known))
        {
            return known;
        }

        var definitions = _vocabulary.Definitions;
        var given = new SearchRequest(definitions.Version, draft.Scope, [new RawCriterion(name, value)], [], new ResultOptions());
        var (read, messages) = QueryReader.Read(QueryWriter.Write(given).Encoded, definitions);
        var same = read is { Criteria: [] or [ParameterCriterion] } && read.Scope == draft.Scope && !messages.Any(m => m.Severity == Severity.Error)
            && QueryWriter.Parameters(read).SequenceEqual(QueryWriter.Parameters(given))
            && !RequestValidator.ValidateWithSources(read, definitions, strict: true).Any(m => m.Message.Severity == Severity.Error);
        return _rawRead[(draft.Scope, name, value)] = same ? read : null;
    }

    // The draft with an option or an include that has no English, in the place that the model has for it; or null when the
    // option was given before.
    private Draft? Hold(Draft draft, SearchRequest read, int from, int next)
    {
        var (had, given) = (draft.Options, read.Options);
        var twice = (given.Sort.Count > 0 && had.Sort.Count > 0) || (given.Elements.Count > 0 && had.Elements.Count > 0)
            || (given.Count is not null && had.Count is not null) || (given.Summary is not null && had.Summary is not null)
            || (given.Total is not null && had.Total is not null) || (given.Contained is not null && had.Contained is not null)
            || (given.ContainedType is not null && had.ContainedType is not null) || (given.MaxResults is not null && had.MaxResults is not null)
            || (given.Graph is not null && had.Graph is not null) || (given.Score is not null && had.Score is not null)
            || (given.Format is not null && had.Format is not null) || (given.Pretty is not null && had.Pretty is not null);
        if (twice)
        {
            return null;
        }

        var includes = draft.Includes;
        foreach (var include in read.Includes.Where(i => !Chain<Include>.InOrder(draft.Includes).Contains(i)))
        {
            includes = new Chain<Include>(include, includes);
        }

        return draft with
        {
            Includes = includes,
            LastInclude = null,
            Options = had with
            {
                Sort = given.Sort.Count > 0 ? given.Sort : had.Sort,
                Elements = given.Elements.Count > 0 ? given.Elements : had.Elements,
                Count = given.Count ?? had.Count,
                Summary = given.Summary ?? had.Summary,
                Total = given.Total ?? had.Total,
                Contained = given.Contained ?? had.Contained,
                ContainedType = given.ContainedType ?? had.ContainedType,
                MaxResults = given.MaxResults ?? had.MaxResults,
                Graph = given.Graph ?? had.Graph,
                Score = given.Score ?? had.Score,
                Format = given.Format ?? had.Format,
                Pretty = given.Pretty ?? had.Pretty,
            },
            OpenValue = -1,
            OptionEnd = next,
            Joints = _hasOr ? new Chain<Joint>(new Joint(JointKind.Search, from) { SearchTo = next }, draft.Joints) : draft.Joints,
        };
    }

    // raw "name=value": one parameter, as it is (R92). What the query reader can read is in the request as if the text said it
    // in English, and an option or an include with no English is in its own place (R157).
    private List<(Draft Draft, int Next)> Raw(Draft draft, int position)
    {
        var at = position + 1;
        if (at == _tokens.Count)
        {
            Fail(at, Specific, Error(MessageCodes.MissingValue, "Give the parameter in quotes after raw, such as raw \"name=value\".", position, at));
            return [];
        }

        var token = _tokens[at];
        if (!token.Quoted)
        {
            // A result option has its English phrase (R112); any other parameter goes in quotes.
            if (Pair(draft, at) is { } held && QueryReader.IsHeldName(held.Name) && HeldEnglish(draft, held.Name, held.Value) is { } phrase)
            {
                BadRaw(held.Problem!, position, at, [phrase]);
                return [];
            }

            BadRaw("Put the parameter in quotes after raw, so that it is passed as it is.", position, at, [$"raw {Quote(at, at + 1)}"]);
            return [];
        }

        if (Pair(draft, at) is not { } pair)
        {
            BadRaw("A raw parameter is name=value, with an =.", position, at, null);
            return [];
        }

        // raw "_query=x" is "using query x".
        if (pair.Problem is not null && pair.Name == "_query" && pair.Value.Length > 0 && pair.Value.Trim().Length == pair.Value.Length
            && !token.Text.Contains('&', StringComparison.Ordinal))
        {
            var name = pair.Value.Any(c => char.IsWhiteSpace(c) || c == '"')
                ? "\"" + pair.Value.Replace("\"", "\\\"", StringComparison.Ordinal) + "\""
                : pair.Value;
            BadRaw(pair.Problem, position, at, [$"using query {name}"]);
            return [];
        }

        if (pair.Problem is not null)
        {
            var parts = token.Text.Split('&', StringSplitOptions.RemoveEmptyEntries);
            var split = pair.Name.Length > 0 && parts.Length > 1 && parts.All(p => p.IndexOf('=', StringComparison.Ordinal) > 0)
                ? string.Join(" and ", parts.Select(p => "raw \"" + p.Replace("\"", "\\\"", StringComparison.Ordinal) + "\""))
                : null;
            var english = QueryReader.IsHeldName(pair.Name) ? HeldEnglish(draft, pair.Name, pair.Value) : null;
            if (pair.IsHeld && english is null && ReadRaw(draft, pair.Name, pair.Value) is { Criteria.Count: 0 } held)
            {
                if (Hold(draft, held, position, at + 1) is { } kept)
                {
                    return [(kept, at + 1)];
                }

                Fail(at + 1, Decisive, Error(MessageCodes.RepeatedOption, $"{pair.Name} is given more than once. Give it once.", position, at + 1));
                return [];
            }

            BadRaw(pair.Problem, position, at, split is not null ? [split] : english is not null ? [english] : null);
            return [];
        }

        if (ReadRaw(draft, pair.Name, pair.Value) is { Criteria: [var criterion] })
        {
            var start = _tokens[position].Start;
            var parsed = new ParsedCriterion(criterion, start, token.End - start, SubjectOf(draft)) { Raw = true };
            return [(draft.Add(parsed) with { OpenValue = -1 }, at + 1)];
        }

        var result = PassThrough(draft, pair.Name, pair.Value, position, at, $"{pair.Name} is passed to the server as it is. Hotsearch does not check it.");
        return [(result, at + 1)];
    }

    private void BadRaw(string text, int from, int at, IReadOnlyList<string>? suggestions) =>
        Fail(at + 1, Specific, Error(MessageCodes.BadRaw, text, from, at + 1, suggestions));

    // The draft with a parameter that is written as it is, and the note that says so.
    private Draft PassThrough(Draft draft, string name, string value, int from, int at, string note)
    {
        var start = _tokens[from].Start;
        var parsed = new ParsedCriterion(new RawCriterion(name, value), start, _tokens[at].End - start, SubjectOf(draft));
        return draft.Add(parsed).Add(Message(Severity.Note, MessageCodes.PassedThrough, note, at, at + 1)) with { OpenValue = -1 };
    }

    // "within 10 km of 52.48,-1.89" and "near 52.48,-1.89" (R91).
    private List<(Draft Draft, int Next)> Near(Draft draft, int position)
    {
        if (FindParameter(draft, "near") is not { } parameter || !ValueReader.IsNear(parameter))
        {
            Fail(position + 1, Specific, Error(
                MessageCodes.UnknownParameter,
                $"{Subject(draft)} has no near parameter. Only locations can be found by distance.",
                position,
                position + 1));
            return [];
        }

        var notes = new List<Message>();
        string? distance = null;
        string? units = null;
        int at;
        if (IsWord(position, "near"))
        {
            at = position + 1;
            notes.Add(Message(Severity.Note, MessageCodes.NearDistance, "No distance is given, so the server decides how near.", position, position + 1));
        }
        else if (Distance(position + 1) is { } read)
        {
            (distance, units, at) = (read.Number, read.Units, read.Next);
            if (read.Note is { } note)
            {
                notes.Add(note);
            }

            if (!IsWord(at, "of"))
            {
                Fail(at, Specific, Error(MessageCodes.UnknownWord, "Write \"of\" and the place after the distance, such as \"within 10 km of 52.48,-1.89\".", position, at));
                return [];
            }

            at++;
        }
        else
        {
            return [];
        }

        if (Coordinates(at) is not { } place)
        {
            return [];
        }

        var start = _tokens[position].Start;
        var parsed = new ParsedCriterion(
            new ParameterCriterion(draft.Noun.Steps, "near", null, [new NearValue(place.Latitude, place.Longitude, distance, units)]),
            start,
            _tokens[place.Next - 1].End - start,
            draft.Noun)
        {
            ValueStart = _tokens[at].Start,
            ValueLength = _tokens[place.Next - 1].End - _tokens[at].Start,
        };
        var result = draft.Add(parsed) with { OpenValue = -1 };
        foreach (var note in notes)
        {
            result = result.Add(note);
        }

        return [(result, place.Next)];
    }

    // "10 km", "10km" or "5 miles": the number and the unit as written in the query.
    private (string Number, string Units, int Next, Message? Note)? Distance(int position)
    {
        if (position == _tokens.Count)
        {
            Fail(position, Specific, Error(MessageCodes.MissingValue, "Give a distance, such as \"within 10 km of 52.48,-1.89\".", position - 1, position));
            return null;
        }

        var token = _tokens[position];
        var text = token.Quoted ? string.Empty : token.Text;
        var digits = 0;
        while (digits < text.Length && (char.IsAsciiDigit(text[digits]) || text[digits] == '.'))
        {
            digits++;
        }

        var (number, unitText, unitAt, next) = digits == text.Length
            ? (text, position + 1 < _tokens.Count && !_tokens[position + 1].Quoted ? _tokens[position + 1].Text : string.Empty, position + 1, position + 2)
            : (text[..digits], text[digits..], position, position + 1);
        if (number.Length == 0 || !ValueReader.IsNumber(number))
        {
            Fail(position, Specific, Error(MessageCodes.BadValue, "Give a distance as a number and a unit, such as \"within 10 km of 52.48,-1.89\".", position, position + 1));
            return null;
        }

        if (!NearUnits.TryGetValue(unitText, out var units))
        {
            var at = Math.Min(unitAt, _tokens.Count - 1);
            Fail(unitAt, Specific, Error(
                MessageCodes.BadValue,
                "Give the unit of the distance: km, m or miles.",
                position,
                at + 1,
                Query.Suggestions.For(unitText, [.. NearUnits.Keys])));
            return null;
        }

        Message? note = null;
        if (!string.Equals(units, unitText, StringComparison.Ordinal))
        {
            note = Message(
                Severity.Note,
                MessageCodes.NearDistance,
                $"\"{unitText}\" is written as the UCUM code {units}.",
                unitAt,
                unitAt + 1);
        }

        return (number, units, next, note);
    }

    // "52.48,-1.89" or "52.48, -1.89": the latitude first, then the longitude.
    private (string Latitude, string Longitude, int Next)? Coordinates(int position)
    {
        const string Example = "Give the place as latitude, then longitude, such as 52.48,-1.89.";
        if (position == _tokens.Count)
        {
            Fail(position, Specific, Error(MessageCodes.MissingValue, Example, position - 1, position));
            return null;
        }

        string latitude;
        string longitude;
        int next;
        var token = _tokens[position];
        if (!token.Quoted && token.Text.Split(',') is [var first, var second])
        {
            (latitude, longitude, next) = (first, second, position + 1);
        }
        else if (!token.Quoted && IsWord(position + 1, ",") && position + 2 < _tokens.Count && !_tokens[position + 2].Quoted)
        {
            (latitude, longitude, next) = (token.Text, _tokens[position + 2].Text, position + 3);
        }
        else
        {
            Fail(position, Specific, Error(MessageCodes.BadValue, Example, position, position + 1));
            return null;
        }

        // A FHIR decimal has no plus sign, so "+52.48" is written 52.48.
        (latitude, longitude) = (NoPlus(latitude), NoPlus(longitude));
        if (!InRange(latitude, 90))
        {
            Fail(next, Specific, Error(MessageCodes.BadValue, $"\"{latitude}\" is not a latitude, from -90 to 90. {Example}", position, next));
            return null;
        }

        if (!InRange(longitude, 180))
        {
            Fail(next, Specific, Error(MessageCodes.BadValue, $"\"{longitude}\" is not a longitude, from -180 to 180. {Example}", position, next));
            return null;
        }

        return (latitude, longitude, next);

        static string NoPlus(string text) => text.Length > 1 && text[0] == '+' && char.IsAsciiDigit(text[1]) ? text[1..] : text;

        static bool InRange(string text, double limit) =>
            ValueReader.IsNumber(text) && double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var value)
            && Math.Abs(value) <= limit;
    }
}
