using System.Globalization;
using System.Text;

namespace HotSearch.Query;

/// <summary>Why a filter could not be read.</summary>
/// <param name="Position">The index in the filter text where reading stopped, from 0 to the length of the text.</param>
/// <param name="Text">What was expected there, as a sentence that names the character, counted from 1.</param>
internal sealed record FilterProblem(int Position, string Text);

/// <summary>A filter-only parameter of section 3.1.3.3 of the <c>_filter</c> page, such as <c>related</c> on Observation.</summary>
/// <param name="ResourceType">The resource type that has the name.</param>
/// <param name="Name">The name used in a filter.</param>
/// <param name="Children">
/// The names that can follow it, in its filter and after the full stop, and the search parameter each one is, as the
/// page writes them.
/// </param>
/// <param name="Example">A correct path with the name, for messages, such as <c>related[type eq has-component].target</c>.</param>
internal sealed record FilterOnlyParameter(
    string ResourceType, string Name, IReadOnlyList<(string Name, string Parameter)> Children, string Example);

/// <summary>
/// Reads the <c>_filter</c> expression language of https://hl7.org/fhir/R4/search_filter.html. The reader does not
/// know the resource types: <see cref="RequestValidator"/> checks the names, operators and values.
/// </summary>
/// <remarks>
/// <para>
/// <c>and</c> and <c>or</c> have one precedence and read left to right. The words <c>and</c>, <c>or</c> and <c>not</c>
/// and the operators are read in any case, as ABNF strings are, and written in lower case. A value is a JSON string
/// or a token: any run of characters that are not white space, <c>)</c> or <c>]</c>. A step of a path is a name, and
/// can have a filter in brackets when a full stop and another step follow.
/// </para>
/// <para>
/// Brackets can be <see cref="MaxDepth"/> deep. A chain of <c>and</c> and <c>or</c> does not use the call stack.
/// </para>
/// </remarks>
internal static class FilterReader
{
    /// <summary>The most levels of brackets, round and square together, in a filter.</summary>
    public const int MaxDepth = 100;

    /// <summary>
    /// The filter-only parameters of section 3.1.3.3 of the R4 <c>_filter</c> page, as it writes them. The page writes
    /// the child <c>type</c> of <c>related</c> as <c>Type</c>, and a parameter with the case of its element, such as
    /// <c>relatesTo</c>; the validator finds a parameter with any case.
    /// </summary>
    internal static IReadOnlyList<FilterOnlyParameter> FilterOnlyParameters { get; } =
    [
        new("Observation", "related", [("target", "related-target"), ("type", "related-type")], "related[type eq has-component].target"),
        new("Group", "characteristic", [("value", "value"), ("code", "characteristic")], "characteristic[code eq x].value"),
        new("DocumentReference", "relatesTo", [("code", "relation"), ("target", "relatesTo")], "relatesTo[code eq replaces].target"),
        new("ServiceRequest", "event", [("status", "event-status"), ("date", "event-date")], "event[status eq x].date"),
        new("ServiceRequest", "item", [("status", "item-status"), ("code", "item-code"), ("site", "bodysite"), ("event", "item-event")], "item[code eq x].status"),
        new("ServiceRequest", "item-event", [("status", "item-past-status"), ("date", "item-date"), ("actor", "actor")], "item-event[status eq x].date"),
    ];

    private static readonly string[] OperatorNames =
        ["eq", "ne", "co", "sw", "ew", "gt", "lt", "ge", "le", "ap", "sa", "eb", "pr", "po", "ss", "sb", "in", "ni", "re"];

    /// <summary>Reads a filter.</summary>
    /// <param name="filter">The filter, with no percent-encoding.</param>
    /// <returns>The expression, or null and the problem when the text is not a filter.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="filter"/> is null.</exception>
    public static (FilterExpression? Expression, FilterProblem? Problem) Read(string filter)
    {
        ArgumentNullException.ThrowIfNull(filter);
        var parser = new Parser(filter);
        try
        {
            return (parser.ReadAll(), null);
        }
        catch (FilterSyntaxException e)
        {
            return (null, new FilterProblem(e.Position, e.Message));
        }
    }

    /// <summary>The operator with this name, in any case, or null.</summary>
    internal static FilterOperator? ParseOperator(string name)
    {
        for (var i = 0; i < OperatorNames.Length; i++)
        {
            if (string.Equals(OperatorNames[i], name, StringComparison.OrdinalIgnoreCase))
            {
                return (FilterOperator)i;
            }
        }

        return null;
    }

    /// <summary>The name of an operator, in lower case.</summary>
    /// <exception cref="ArgumentOutOfRangeException">The operator is not a known value.</exception>
    internal static string OperatorName(FilterOperator op) =>
        (int)op >= 0 && (int)op < OperatorNames.Length
            ? OperatorNames[(int)op]
            : throw new ArgumentOutOfRangeException(nameof(op), op, "Unknown filter operator.");

    /// <summary>True for a name of the grammar: a letter or <c>_</c>, then letters, digits, <c>_</c> and <c>-</c>.</summary>
    internal static bool IsName(string text) =>
        text.Length > 0 && IsNameStart(text[0]) && text.AsSpan(1).IndexOfAnyExcept(NameChars) < 0;

    private static readonly System.Buffers.SearchValues<char> NameChars =
        System.Buffers.SearchValues.Create("_-0123456789abcdefghijklmnopqrstuvwxyzABCDEFGHIJKLMNOPQRSTUVWXYZ");

    private static bool IsNameStart(char c) => c == '_' || char.IsAsciiLetter(c);

    private static bool IsNameChar(char c) => NameChars.Contains(c);

    private sealed class FilterSyntaxException(int position, string message) : Exception(message)
    {
        public int Position { get; } = position;
    }

    private sealed class Parser(string text)
    {
        private int _position;
        private int _depth;

        public FilterExpression ReadAll() => ReadFilter(null);

        // A chain of operands joined by and and or, read left to right. Stops at the end, or before the closing
        // bracket when there is one.
        private FilterExpression ReadFilter(char? closing)
        {
            var left = ReadOperand();
            while (true)
            {
                SkipSpace();
                if (_position >= text.Length || text[_position] == closing)
                {
                    return left;
                }

                var isAnd = IsKeyword("and");
                if (!isAnd && !IsKeyword("or"))
                {
                    throw Expected(closing is { } c ? $"and, or, or {c}" : "and, or, or the end of the filter");
                }

                var word = isAnd ? "and" : "or";
                _position += word.Length;
                SkipSpace();
                if (_position >= text.Length)
                {
                    throw Expected($"a filter after {word}");
                }

                var right = ReadOperand();
                left = isAnd ? new FilterAnd(left, right) : new FilterOr(left, right);
            }
        }

        // A test, a filter in round brackets, or not and a filter in round brackets.
        private FilterExpression ReadOperand()
        {
            SkipSpace();
            if (_position >= text.Length)
            {
                throw Expected("a filter");
            }

            if (text[_position] == '(')
            {
                return ReadBracketed();
            }

            if (IsKeyword("not"))
            {
                var after = _position + 3;
                while (after < text.Length && char.IsWhiteSpace(text[after]))
                {
                    after++;
                }

                if (after < text.Length && text[after] == '(')
                {
                    _position = after;
                    return new FilterNot(ReadBracketed());
                }
            }

            if (!IsNameStart(text[_position]))
            {
                throw Expected("a parameter name, ( or not (");
            }

            return ReadTest();
        }

        private FilterExpression ReadBracketed()
        {
            var open = _position;
            Enter();
            _position++;
            var inner = ReadFilter(')');
            if (_position >= text.Length || text[_position] != ')')
            {
                throw Expected(_position >= text.Length ? $") to close the ( at character {open + 1}" : ")");
            }

            _position++;
            _depth--;
            return inner;
        }

        private FilterTest ReadTest()
        {
            var steps = new List<FilterPathStep>();
            while (true)
            {
                var name = ReadName();
                FilterExpression? where = null;
                if (_position < text.Length && text[_position] == '[')
                {
                    Enter();
                    _position++;
                    where = ReadFilter(']');
                    if (_position >= text.Length || text[_position] != ']')
                    {
                        throw Expected("]");
                    }

                    _position++;
                    _depth--;
                    if (_position >= text.Length || text[_position] != '.')
                    {
                        throw Expected(". and a parameter name after ]: a filter in square brackets is followed by a chained name");
                    }
                }

                steps.Add(new FilterPathStep(name, where));
                if (_position < text.Length && text[_position] == '.')
                {
                    _position++;
                    continue;
                }

                break;
            }

            var hint = steps is [{ Code: var only, Where: null }] && only.Equals("not", StringComparison.OrdinalIgnoreCase)
                ? " For not, write not (filter)."
                : string.Empty;
            if (_position < text.Length && !char.IsWhiteSpace(text[_position]))
            {
                throw Expected("a space and an operator after the parameter name: a name has only letters, digits, - and _, and a full stop joins names", hint);
            }

            SkipSpace();
            if (_position >= text.Length)
            {
                throw Expected("an operator such as eq, co or sw", hint);
            }

            var opStart = _position;
            while (_position < text.Length && char.IsAsciiLetter(text[_position]))
            {
                _position++;
            }

            var opText = text[opStart.._position];
            if (ParseOperator(opText) is not { } op || (_position < text.Length && !char.IsWhiteSpace(text[_position])))
            {
                _position = opStart;
                throw Expected("an operator such as eq, co or sw, and then a space", hint);
            }

            SkipSpace();
            if (_position >= text.Length)
            {
                throw Expected("a value after the operator");
            }

            var (value, quoted) = text[_position] == '"' ? ReadString() : ReadToken();
            return new FilterTest([.. steps], op, value, quoted);
        }

        private string ReadName()
        {
            var start = _position;
            if (_position >= text.Length || !IsNameStart(text[_position]))
            {
                throw Expected("a parameter name");
            }

            _position++;
            while (_position < text.Length && IsNameChar(text[_position]))
            {
                _position++;
            }

            return text[start.._position];
        }

        private (string Value, bool Quoted) ReadToken()
        {
            var start = _position;
            while (_position < text.Length && !char.IsWhiteSpace(text[_position]) && text[_position] is not (')' or ']'))
            {
                _position++;
            }

            if (_position == start)
            {
                throw Expected("a value after the operator");
            }

            return (text[start.._position], false);
        }

        // A JSON string. After the closing quote comes white space, a closing bracket or the end.
        private (string Value, bool Quoted) ReadString()
        {
            var open = _position;
            var builder = new StringBuilder();
            _position++;
            while (true)
            {
                if (_position >= text.Length)
                {
                    _position = open;
                    throw Expected("a closing quote for the string that starts here");
                }

                var c = text[_position];
                if (c == '"')
                {
                    _position++;
                    break;
                }

                if (c < ' ')
                {
                    throw Expected("\\n, \\t or \\u and four hex digits in place of a control character in a string");
                }

                if (c != '\\')
                {
                    builder.Append(c);
                    _position++;
                    continue;
                }

                var next = _position + 1 < text.Length ? text[_position + 1] : '\0';
                switch (next)
                {
                    case '"' or '\\' or '/':
                        builder.Append(next);
                        break;
                    case 'b':
                        builder.Append('\b');
                        break;
                    case 'f':
                        builder.Append('\f');
                        break;
                    case 'n':
                        builder.Append('\n');
                        break;
                    case 'r':
                        builder.Append('\r');
                        break;
                    case 't':
                        builder.Append('\t');
                        break;
                    case 'u' when _position + 6 <= text.Length
                        && ushort.TryParse(text.AsSpan(_position + 2, 4), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out var code):
                        builder.Append((char)code);
                        _position += 4;
                        break;
                    default:
                        throw Expected("an escape of JSON after \\ in a string: \\\", \\\\, \\/, \\b, \\f, \\n, \\r, \\t or \\u and four hex digits");
                }

                _position += 2;
            }

            if (_position < text.Length && !char.IsWhiteSpace(text[_position]) && text[_position] is not (')' or ']'))
            {
                throw Expected("a space after the closing quote");
            }

            return (builder.ToString(), true);
        }

        private void Enter()
        {
            if (++_depth > MaxDepth)
            {
                throw new FilterSyntaxException(_position, $"The filter has more than {MaxDepth} levels of brackets at character {_position + 1}.");
            }
        }

        // A word in any case, with white space, a bracket or the end after it.
        private bool IsKeyword(string word)
        {
            if (string.Compare(text, _position, word, 0, word.Length, StringComparison.OrdinalIgnoreCase) != 0
                || _position + word.Length > text.Length)
            {
                return false;
            }

            var end = _position + word.Length;
            return end == text.Length || char.IsWhiteSpace(text[end]) || text[end] == '(';
        }

        private void SkipSpace()
        {
            while (_position < text.Length && char.IsWhiteSpace(text[_position]))
            {
                _position++;
            }
        }

        private FilterSyntaxException Expected(string what, string hint = "")
        {
            string found;
            if (_position >= text.Length)
            {
                found = "the end of the filter";
            }
            else
            {
                var end = _position;
                while (end < text.Length && end - _position < 20 && !char.IsWhiteSpace(text[end]))
                {
                    end++;
                }

                found = end == _position ? "a space" : $"\"{text[_position..end]}\"";
            }

            return new FilterSyntaxException(
                _position, $"The filter cannot be read at character {_position + 1}: expected {what}, but found {found}.{hint}");
        }
    }
}
