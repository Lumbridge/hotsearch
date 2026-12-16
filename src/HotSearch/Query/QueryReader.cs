using System.Globalization;
using System.Text;
using HotSearch.Definitions;

namespace HotSearch.Query;

/// <summary>
/// Reads a query into a <see cref="SearchRequest"/>, the opposite of <see cref="QueryWriter"/>, and then checks it with
/// <see cref="RequestValidator"/>.
/// </summary>
internal static class QueryReader
{
    /// <summary>
    /// Reads a query such as <c>Patient?name=Smith</c>, <c>GET [base]/Patient?name=Smith</c> or an absolute URL, in
    /// readable or percent-encoded form.
    /// </summary>
    /// <param name="query">The query.</param>
    /// <param name="definitions">The definitions of the FHIR version of the query.</param>
    /// <returns>
    /// The request, or null when the text is not a search. The messages of the reader have the position of the part
    /// of <paramref name="query"/> that they are about; those of the validator have position 0 and length 0. A
    /// parameter that cannot be read is in the request as a <see cref="RawCriterion"/>, so the request still writes
    /// the same query.
    /// </returns>
    /// <exception cref="ArgumentNullException">An argument is null.</exception>
    public static (SearchRequest? Request, IReadOnlyList<Message> Messages) Read(string query, FhirDefinitions definitions)
    {
        ArgumentNullException.ThrowIfNull(query);
        ArgumentNullException.ThrowIfNull(definitions);
        return new Reader(query, definitions).Run();
    }

    private sealed record Segment(string Name, string Value, int Start, int Length);

    /// <summary>
    /// True for a parameter name that the model holds itself rather than as a criterion: <c>_type</c>, <c>_query</c>,
    /// <c>_filter</c>, the includes and every result option, with or without a modifier (R112).
    /// </summary>
    internal static bool IsHeldName(string name)
    {
        var colon = name.IndexOf(':', StringComparison.Ordinal);
        var baseName = colon < 0 ? name : name[..colon];
        return baseName is "_type" or "_query" or "_filter" || Reader.OptionNames.Contains(baseName);
    }

    private sealed class Reader(string text, FhirDefinitions definitions)
    {
        internal static readonly HashSet<string> OptionNames = new(StringComparer.Ordinal)
        {
            "_sort", "_count", "_include", "_revinclude", "_summary", "_elements", "_total", "_contained",
            "_containedType", "_maxresults", "_graph", "_score", "_format", "_pretty",
        };

        private readonly List<Message> _messages = [];
        private readonly List<Criterion> _criteria = [];
        private readonly List<Include> _includes = [];
        private readonly HashSet<string> _seenOptions = new(StringComparer.Ordinal);
        private readonly string _version = SearchPaths.VersionName(definitions.Version);
        private ResultOptions _options = new();
        private IReadOnlyList<string> _scopeTypes = [];

        public (SearchRequest?, IReadOnlyList<Message>) Run()
        {
            var start = 0;
            var end = text.Length;
            while (start < end && char.IsWhiteSpace(text[start]))
            {
                start++;
            }

            while (end > start && char.IsWhiteSpace(text[end - 1]))
            {
                end--;
            }

            // A fragment is never sent to a server, so it is not part of the search. An encoded # (%23) is part of a value.
            var hash = text.IndexOf('#', start, end - start);
            if (hash >= 0)
            {
                Add(Severity.Note, MessageCodes.FragmentLeftOut, "The part after # is a fragment, which is never sent to a server, so it is left out.", hash, end - hash);
                end = hash;
            }

            if (string.CompareOrdinal(text, start, "GET ", 0, 4) == 0 && end - start >= 4)
            {
                start += 4;
                while (start < end && char.IsWhiteSpace(text[start]))
                {
                    start++;
                }
            }

            var hasBase = false;
            foreach (var front in (string[])["[base]/", "[base]"])
            {
                if (end - start >= front.Length && string.CompareOrdinal(text, start, front, 0, front.Length) == 0)
                {
                    start += front.Length;
                    hasBase = true;
                    break;
                }
            }

            if (start == end && !hasBase)
            {
                Add(Severity.Error, MessageCodes.NotASearch, "There is no query.", 0, 0);
                return (null, _messages.AsReadOnly());
            }

            var question = text.IndexOf('?', start, end - start);
            var pathEnd = question < 0 ? end : question;
            var scope = ReadScope(start, pathEnd);
            if (scope is null)
            {
                return (null, _messages.AsReadOnly());
            }

            var segments = question < 0 ? [] : Split(question + 1, end);
            if (scope is AllTypesScope)
            {
                scope = new AllTypesScope([.. segments.Where(s => s.Name == "_type").SelectMany(s => ReadTypes(s.Value))]);
            }

            _scopeTypes = SearchPaths.ScopeTypes(scope, definitions);
            foreach (var segment in segments)
            {
                ReadSegment(segment, scope);
            }

            JoinNearDistance();
            var options = _options;
            if (options.Count == 0 && options.Summary is null or "count")
            {
                options = options with { Count = null, Summary = "count" };
            }

            var request = new SearchRequest(definitions.Version, scope, [.. _criteria], [.. _includes], options);
            _messages.AddRange(RequestValidator.Validate(request, definitions));
            return (request, _messages.AsReadOnly());
        }

        private SearchScope? ReadScope(int start, int end)
        {
            var path = text[start..end];
            var offset = start;
            var scheme = path.IndexOf("://", StringComparison.Ordinal);
            var absolute = scheme > 0 && path[..scheme].All(c => char.IsAsciiLetterOrDigit(c) || c is '+' or '-' or '.');
            if (absolute)
            {
                var slash = path.IndexOf('/', scheme + 3);
                offset += slash < 0 ? path.Length : slash;
                path = slash < 0 ? string.Empty : path[slash..];
            }

            var problems = default(DecodeProblems);
            var parts = path.Split('/', StringSplitOptions.RemoveEmptyEntries).Select(p => Decode(p, false, ref problems)).ToList();
            AddDecodeProblems(problems, "The path", start, end - start);

            if (parts.Count > 0 && parts[^1] == "_search")
            {
                parts.RemoveAt(parts.Count - 1);
            }

            var n = parts.Count;
            if (n == 0)
            {
                return new AllTypesScope([]);
            }

            var last = parts[^1];
            var compartment = n >= 3 && SearchPaths.IsCompartment(parts[^3], definitions);
            if (compartment && (last == "*" || SearchPaths.IsType(last, definitions)))
            {
                return new CompartmentScope(parts[^3], parts[^2], last == "*" ? null : last);
            }

            if (SearchPaths.IsType(last, definitions))
            {
                return new TypeScope(last);
            }

            if (n >= 2 && SearchPaths.IsType(parts[^2], definitions))
            {
                Add(Severity.Error, MessageCodes.NotASearch, $"{parts[^2]}/{last} reads one resource. A search has a resource type and then ?parameters.", start, end - start);
                return null;
            }

            if (compartment || !absolute)
            {
                Add(Severity.Error, MessageCodes.UnknownResource, $"{last} is not a resource type in {_version}.", offset, end - offset,
                    Suggestions.For(last, definitions.ResourceTypes));
                return null;
            }

            return new AllTypesScope([]);
        }

        private List<Segment> Split(int start, int end)
        {
            var segments = new List<Segment>();
            var position = start;
            while (position <= end)
            {
                var amp = text.IndexOf('&', position, end - position);
                var stop = amp < 0 ? end : amp;
                if (stop > position)
                {
                    var raw = text[position..stop];
                    var equals = raw.IndexOf('=', StringComparison.Ordinal);
                    var problems = default(DecodeProblems);
                    var name = Decode(equals < 0 ? raw : raw[..equals], false, ref problems);
                    var value = equals < 0 ? string.Empty : (name == "_filter" ? DecodeFilter(raw[(equals + 1)..], ref problems) : Decode(raw[(equals + 1)..], true, ref problems));
                    AddDecodeProblems(problems, "The parameter", position, stop - position);

                    segments.Add(new Segment(name, value, position, stop - position));
                }

                position = stop + 1;
            }

            return segments;
        }

        private static IEnumerable<string> ReadTypes(string value) =>
            ValueEscaping.Split(value, ',').Where(t => t.Length > 0).Select(ValueEscaping.Unescape);

        private void ReadSegment(Segment segment, SearchScope scope)
        {
            if (segment.Value.Length == 0)
            {
                Add(Severity.Note, MessageCodes.EmptyValue, $"{segment.Name} has no value. FHIR ignores it, so it is left out.", segment);
                return;
            }

            if (segment.Name == "_type")
            {
                if (scope is not AllTypesScope)
                {
                    Add(Severity.Error, MessageCodes.TypeWithScope, "_type is only for a search on all types. The path already names a type.", segment);
                    Raw(segment);
                }

                return;
            }

            if (segment.Name == "_filter")
            {
                ReadFilter(segment);
                return;
            }

            var colon = segment.Name.IndexOf(':', StringComparison.Ordinal);
            var baseName = colon < 0 ? segment.Name : segment.Name[..colon];
            if (OptionNames.Contains(baseName))
            {
                if (baseName is "_include" or "_revinclude")
                {
                    ReadInclude(segment, baseName == "_revinclude", colon < 0 ? null : segment.Name[(colon + 1)..]);
                }
                else if (colon >= 0)
                {
                    Add(Severity.Error, MessageCodes.BadName, $"{baseName} has no modifiers.", segment);
                    Raw(segment);
                }
                else
                {
                    ReadOption(segment);
                }

                return;
            }

            ReadCriterion(segment);
        }

        private void ReadCriterion(Segment segment)
        {
            var (name, problem) = NameReader.Read(segment.Name, _scopeTypes, definitions);
            if (name is null)
            {
                Add(problem!.Severity, problem.Code, problem.Text, segment.Start, segment.Length, problem.Suggestions);
                Raw(segment);
                return;
            }

            var values = new List<SearchValue>();
            var empty = false;
            foreach (var item in ValueEscaping.Split(segment.Value, ','))
            {
                if (item.Length == 0)
                {
                    empty = true;
                    continue;
                }

                var result = ValueReader.Read(item, name.Definition, name.Modifier, name.TypeModifier, definitions);
                if (result.Value is null)
                {
                    Add(Severity.Error, result.Code!, result.Text!, segment);
                    Raw(segment);
                    return;
                }

                values.Add(result.Value);
            }

            if (empty)
            {
                Add(Severity.Note, MessageCodes.EmptyValue, $"{segment.Name} has an empty value in its list. FHIR ignores it, so it is left out.", segment);
            }

            if (values.Count > 0)
            {
                _criteria.Add(new ParameterCriterion(name.Steps, name.Code, name.Modifier, [.. values]));
            }
        }

        private void ReadFilter(Segment segment)
        {
            var (expression, problem) = FilterReader.Read(segment.Value);
            if (expression is null)
            {
                Add(Severity.Error, MessageCodes.BadFilter, problem!.Text, segment);
                Raw(segment);
                return;
            }

            _criteria.Add(new FilterCriterion(expression));
        }

        private void ReadInclude(Segment segment, bool reverse, string? modifier)
        {
            var rules = definitions.Rules;
            if (modifier is not (null or "iterate" or "recurse"))
            {
                Add(Severity.Error, MessageCodes.BadName, $"The only modifier of {segment.Name[..segment.Name.IndexOf(':', StringComparison.Ordinal)]} is :{rules.IterateWord}.", segment);
                Raw(segment);
                return;
            }

            var parts = segment.Value.Split(':');
            Include? include = parts.Length switch
            {
                _ when parts.Any(p => p.Length == 0) => null,
                1 when parts[0] == "*" => new Include(reverse, modifier is not null, null, "*", null),
                2 => new Include(reverse, modifier is not null, parts[0], parts[1], null),
                3 => new Include(reverse, modifier is not null, parts[0], parts[1], parts[2]),
                _ => null,
            };
            if (include is null)
            {
                Add(Severity.Error, MessageCodes.BadValue, "An include is Type:parameter or Type:parameter:TargetType.", segment);
                Raw(segment);
                return;
            }

            if (modifier is not null && modifier != rules.IterateWord)
            {
                Add(Severity.Warning, MessageCodes.NotInVersion, $":{modifier} is not the {_version} word. {_version} uses :{rules.IterateWord}.", segment, [rules.IterateWord]);
            }

            _includes.Add(include);
        }

        private void ReadOption(Segment segment)
        {
            var name = segment.Name;
            var value = segment.Value;
            var joins = name is "_sort" or "_elements";
            if (!joins && !_seenOptions.Add(name))
            {
                Add(Severity.Error, MessageCodes.RepeatedOption, $"{name} is given more than once. Only the first is used.", segment);
                Raw(segment);
                return;
            }

            switch (name)
            {
                case "_sort":
                    ReadSort(segment);
                    return;
                case "_elements":
                    var elements = value.Split(',');
                    if (elements.Any(e => e.Length == 0))
                    {
                        Add(Severity.Note, MessageCodes.EmptyValue, "_elements has an empty name in its list. It is left out.", segment);
                    }

                    _options = _options with { Elements = [.. _options.Elements, .. elements.Where(e => e.Length > 0)] };
                    return;
                case "_count" or "_maxresults":
                    if (!int.TryParse(value, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var number))
                    {
                        BadOption(segment, "a whole number");
                        return;
                    }

                    _options = name == "_count" ? _options with { Count = number } : _options with { MaxResults = number };
                    return;
                case "_score" or "_pretty":
                    if (value is not ("true" or "false"))
                    {
                        BadOption(segment, "true or false");
                        return;
                    }

                    _options = name == "_score" ? _options with { Score = value == "true" } : _options with { Pretty = value == "true" };
                    return;
                case "_summary":
                    _options = _options with { Summary = value };
                    return;
                case "_total":
                    _options = _options with { Total = value };
                    return;
                case "_contained":
                    _options = _options with { Contained = value };
                    return;
                case "_containedType":
                    _options = _options with { ContainedType = value };
                    return;
                case "_graph":
                    _options = _options with { Graph = value };
                    return;
                default:
                    _options = _options with { Format = value };
                    return;
            }
        }

        private void ReadSort(Segment segment)
        {
            var keys = new List<SortKey>();
            var items = segment.Value.Split(',');
            foreach (var item in items.Where(i => i.Length > 0))
            {
                var descending = item.StartsWith('-');
                var parts = item[(descending ? 1 : 0)..].Split(':');
                if (parts.Length > 2 || parts.Any(p => p.Length == 0))
                {
                    BadOption(segment, "a list of parameters, each with - in front to sort high to low");
                    return;
                }

                Modifier? modifier = null;
                if (parts.Length == 2)
                {
                    modifier = SyntaxNames.ParseModifier(parts[1]);
                    if (modifier is null)
                    {
                        Add(Severity.Error, MessageCodes.UnknownModifier, $":{parts[1]} is not a FHIR modifier.", segment);
                        Raw(segment);
                        return;
                    }
                }

                keys.Add(new SortKey(parts[0], descending, modifier));
            }

            if (keys.Count < items.Length)
            {
                Add(Severity.Note, MessageCodes.EmptyValue, "_sort has an empty key in its list. It is left out.", segment);
            }

            _options = _options with { Sort = [.. _options.Sort, .. keys] };
        }

        private void BadOption(Segment segment, string expected)
        {
            Add(Severity.Error, MessageCodes.BadOptionValue, $"{segment.Name} takes {expected}.", segment);
            Raw(segment);
        }

        // STU3 writes the distance of near as a second parameter. Join it to the one near value it belongs to.
        private void JoinNearDistance()
        {
            if (definitions.Version != FhirVersion.Stu3)
            {
                return;
            }

            var distances = _criteria.OfType<ParameterCriterion>().Where(c => c is
            {
                Code: "near-distance", Modifier: null, Values: [QuantityValue { Prefix: null, System: null }],
            }).ToList();
            if (distances.Count != 1)
            {
                return;
            }

            var distance = distances[0];
            var nears = _criteria.OfType<ParameterCriterion>().Where(c => c is
            {
                Code: "near", Modifier: null, Values: [NearValue { Distance: null, Units: null }],
            } && c.Steps.Equals(distance.Steps)).ToList();
            if (nears.Count != 1)
            {
                return;
            }

            var quantity = (QuantityValue)distance.Values[0];
            var near = (NearValue)nears[0].Values[0];
            _criteria[_criteria.IndexOf(nears[0])] = nears[0] with
            {
                Values = [near with { Distance = quantity.Number, Units = quantity.Unit }],
            };
            _criteria.Remove(distance);
        }

        private void AddDecodeProblems(DecodeProblems problems, string what, int start, int length)
        {
            if (problems.BadBytes)
            {
                Add(Severity.Error, MessageCodes.BadEncoding, $"{what} has percent-encoded bytes that are not UTF-8. They are kept as their %XX text, so the query that is written has that text, not those bytes.", start, length);
            }

            if (problems.LonePercent)
            {
                Add(Severity.Warning, MessageCodes.BadEncoding, $"{what} has a % that is not followed by two hex digits. It is read as a % character.", start, length);
            }
        }

        private void Raw(Segment segment) => _criteria.Add(new RawCriterion(segment.Name, segment.Value));

        private void Add(Severity severity, string code, string message, Segment segment, IReadOnlyList<string>? suggestions = null) =>
            Add(severity, code, message, segment.Start, segment.Length, suggestions);

        private void Add(Severity severity, string code, string message, int start, int length, IReadOnlyList<string>? suggestions = null) =>
            _messages.Add(new Message(severity, code, message, start, length, suggestions ?? []));
    }

    private struct DecodeProblems
    {
        public bool LonePercent;
        public bool BadBytes;
    }

    /// <summary>
    /// Percent-decodes text. A <c>+</c> is a space, except in a value before <c>hh:mm</c> at the end of a date, where it
    /// starts a time zone. A <c>%</c> that is not followed by two hex digits stays as it is. Encoded bytes that are not
    /// UTF-8 keep their <c>%XX</c> text as given; the bytes around them that are UTF-8 are decoded.
    /// </summary>
    /// <param name="text">The text.</param>
    /// <param name="value">True for a value, false for a name.</param>
    /// <param name="problems">What went wrong.</param>
    /// <param name="pluses">When not null, every <c>+</c> of the text is kept as a <c>+</c>, and its index in the result is added here.</param>
    private static string Decode(string text, bool value, ref DecodeProblems problems, List<int>? pluses = null)
    {
        if (text.IndexOfAny(['%', '+']) < 0)
        {
            return text;
        }

        var builder = new StringBuilder(text.Length);
        var bytes = new List<(byte Byte, int Index)>();
        for (var i = 0; i < text.Length; i++)
        {
            var c = text[i];
            if (c == '%' && i + 2 < text.Length && IsHex(text[i + 1]) && IsHex(text[i + 2]))
            {
                bytes.Add((byte.Parse(text.AsSpan(i + 1, 2), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture), i));
                i += 2;
                continue;
            }

            Flush(builder, text, bytes, ref problems);
            if (c == '%')
            {
                problems.LonePercent = true;
            }

            if (c == '+' && pluses is not null)
            {
                pluses.Add(builder.Length);
                builder.Append('+');
                continue;
            }

            builder.Append(c == '+' && !(value && StartsTimeZone(text, i)) ? ' ' : c);
        }

        Flush(builder, text, bytes, ref problems);
        return builder.ToString();
    }

    private static readonly UTF8Encoding StrictUtf8 = new(false, true);

    // Decodes a run of %XX bytes one UTF-8 sequence at a time. A byte that does not start a valid sequence keeps its
    // %XX text from the input, so no replacement character is made.
    private static void Flush(StringBuilder builder, string text, List<(byte Byte, int Index)> bytes, ref DecodeProblems problems)
    {
        var k = 0;
        while (k < bytes.Count)
        {
            var lead = bytes[k].Byte;
            var length = lead < 0x80 ? 1 : (lead & 0xE0) == 0xC0 ? 2 : (lead & 0xF0) == 0xE0 ? 3 : (lead & 0xF8) == 0xF0 ? 4 : 0;
            if (length > 0 && k + length <= bytes.Count)
            {
                var sequence = new byte[length];
                for (var j = 0; j < length; j++)
                {
                    sequence[j] = bytes[k + j].Byte;
                }

                try
                {
                    builder.Append(StrictUtf8.GetString(sequence));
                    k += length;
                    continue;
                }
                catch (DecoderFallbackException)
                {
                    // Not a valid sequence: keep the first byte as text and try again from the next byte.
                }
            }

            problems.BadBytes = true;
            builder.Append(text, bytes[k].Index, 3);
            k++;
        }

        bytes.Clear();
    }

    private static bool IsHex(char c) => char.IsAsciiHexDigit(c);

    /// <summary>
    /// Percent-decodes a <c>_filter</c> value (ruling R104). A <c>+</c> of the text is a plus only directly after a time,
    /// <c>Thh:mm</c> with optional seconds and fraction, and outside a quoted string; everywhere else it is a space. The
    /// quotes are found after decoding, so <c>%22</c> is a quote and <c>\"</c> in a string is not its end.
    /// </summary>
    private static string DecodeFilter(string text, ref DecodeProblems problems)
    {
        var pluses = new List<int>();
        var decoded = Decode(text, true, ref problems, pluses);
        if (pluses.Count == 0)
        {
            return decoded;
        }

        var chars = decoded.ToCharArray();
        var inString = false;
        var next = 0;
        for (var i = 0; i < chars.Length && next < pluses.Count; i++)
        {
            if (i == pluses[next])
            {
                next++;
                if (inString || !AfterTime(chars, i))
                {
                    chars[i] = ' ';
                }

                continue;
            }

            if (inString && chars[i] == '\\')
            {
                // The escaped character cannot end the string. An escaped + is still a space, as it is in a string.
                if (i + 1 < chars.Length && next < pluses.Count && pluses[next] == i + 1)
                {
                    chars[i + 1] = ' ';
                    next++;
                }

                i++;
            }
            else if (chars[i] == '"' && (inString || (i > 0 && char.IsWhiteSpace(chars[i - 1]))))
            {
                // A string starts a value, which follows white space (a + before it is a space by now). A quote inside a
                // token, as in a"b, a("b or a["b, is part of the token.
                inString = !inString;
            }
        }

        return new string(chars);
    }

    // True when the text before index end is Thh:mm, Thh:mm:ss or Thh:mm:ss.f with any number of digits of fraction.
    private static bool AfterTime(char[] text, int end)
    {
        static bool Digits(char[] t, int at, int count)
        {
            for (var k = at; k < at + count; k++)
            {
                if (k < 0 || !char.IsAsciiDigit(t[k]))
                {
                    return false;
                }
            }

            return true;
        }

        // Thh:mm ending at e.
        static bool HoursMinutes(char[] t, int e) => e >= 6 && t[e - 6] == 'T' && Digits(t, e - 5, 2) && t[e - 3] == ':' && Digits(t, e - 2, 2);

        // Thh:mm:ss ending at e.
        static bool WithSeconds(char[] t, int e) => e >= 3 && t[e - 3] == ':' && Digits(t, e - 2, 2) && HoursMinutes(t, e - 3);

        var start = end;
        while (start > 0 && char.IsAsciiDigit(text[start - 1]))
        {
            start--;
        }

        if (start < end && start > 0 && text[start - 1] == '.' && WithSeconds(text, start - 1))
        {
            return true;
        }

        return WithSeconds(text, end) || HoursMinutes(text, end);
    }

    // A + after a digit and before hh:mm at the end of the value or of one part of it.
    private static bool StartsTimeZone(string text, int i) =>
        i > 0 && char.IsAsciiDigit(text[i - 1])
        && i + 6 <= text.Length
        && char.IsAsciiDigit(text[i + 1]) && char.IsAsciiDigit(text[i + 2]) && text[i + 3] == ':'
        && char.IsAsciiDigit(text[i + 4]) && char.IsAsciiDigit(text[i + 5])
        && (i + 6 == text.Length || text[i + 6] is ',' or '|' or '$');
}
