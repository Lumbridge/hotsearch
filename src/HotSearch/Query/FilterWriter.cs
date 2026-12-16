using System.Globalization;
using System.Text;

namespace HotSearch.Query;

/// <summary>
/// Writes the <c>_filter</c> expression language, the opposite of <see cref="FilterReader"/>. The writer does not check
/// the expression: it writes what the model holds, so that the reader reads it back with the same meaning.
/// </summary>
/// <remarks>
/// <para>
/// A group on the right of <c>and</c> or <c>or</c> has brackets, so a chain of one operator has none. A group of the other
/// operator on the left, as in <c>(a and b) or c</c>, has brackets too (ruling R64), but the reader does not need them,
/// because it reads left to right. The writer writes such a bracket only when the text stays within
/// <see cref="FilterReader.MaxDepth"/> levels with it: the levels inside it that the reader needs, plus the levels
/// around it, plus one. The other brackets (<c>not (...)</c>, <c>[...]</c> and a group on the right) each come from a
/// bracket of the text that was read, so a filter that the reader read is always written as text that it reads back.
/// </para>
/// <para>
/// Strings use JSON quoting. A value that is not
/// <see cref="FilterTest.Quoted"/> is written as a token when it can be one, and in quotes when it cannot: when it is
/// empty, starts with a quote, or has white space, <c>)</c>, <c>]</c> or half of a surrogate pair. The writer does not
/// use the call stack for nesting, so any depth is safe.
/// </para>
/// </remarks>
internal static class FilterWriter
{
    /// <summary>Writes a filter, with no percent-encoding.</summary>
    /// <exception cref="ArgumentNullException"><paramref name="expression"/> is null.</exception>
    /// <exception cref="ArgumentOutOfRangeException">The expression has an unknown type or operator.</exception>
    public static string Write(FilterExpression expression)
    {
        ArgumentNullException.ThrowIfNull(expression);
        var builder = new StringBuilder();
        var needed = NeededDepths(expression);

        // Work to do, last first: an expression to write with the levels of brackets around it, or text.
        var pending = new Stack<(object Item, int Depth)>();
        pending.Push((expression, 0));
        while (pending.Count > 0)
        {
            var (item, depth) = pending.Pop();
            switch (item)
            {
                case string text:
                    builder.Append(text);
                    break;
                case FilterAnd and:
                    PushGroup(pending, and.Left, and.Right, " and ", and.Left is FilterOr, depth, needed);
                    break;
                case FilterOr or:
                    PushGroup(pending, or.Left, or.Right, " or ", or.Left is FilterAnd, depth, needed);
                    break;
                case FilterNot not:
                    pending.Push((")", depth));
                    pending.Push((not.Inner, depth + 1));
                    pending.Push(("not (", depth));
                    break;
                case FilterTest test:
                    PushTest(pending, test, depth);
                    break;
                case var other:
                    throw new ArgumentOutOfRangeException(nameof(expression), other, "The writer cannot write this filter expression.");
            }
        }

        return builder.ToString();
    }

    /// <summary>True when the value reads back as the same token, with no quotes.</summary>
    internal static bool CanBeToken(string value)
    {
        if (value.Length == 0 || value[0] == '"')
        {
            return false;
        }

        for (var i = 0; i < value.Length; i++)
        {
            var c = value[i];
            if (char.IsWhiteSpace(c) || c is ')' or ']')
            {
                return false;
            }

            if (char.IsSurrogate(c))
            {
                if (!char.IsHighSurrogate(c) || i + 1 >= value.Length || !char.IsLowSurrogate(value[i + 1]))
                {
                    return false;
                }

                i++;
            }
        }

        return true;
    }

    /// <summary>The value as a JSON string, with its quotes.</summary>
    internal static string Quote(string value)
    {
        var builder = new StringBuilder(value.Length + 2).Append('"');
        for (var i = 0; i < value.Length; i++)
        {
            var c = value[i];
            switch (c)
            {
                case '"':
                    builder.Append("\\\"");
                    break;
                case '\\':
                    builder.Append("\\\\");
                    break;
                case '\n':
                    builder.Append("\\n");
                    break;
                case '\r':
                    builder.Append("\\r");
                    break;
                case '\t':
                    builder.Append("\\t");
                    break;
                case '\b':
                    builder.Append("\\b");
                    break;
                case '\f':
                    builder.Append("\\f");
                    break;
                default:
                    var pair = char.IsHighSurrogate(c) && i + 1 < value.Length && char.IsLowSurrogate(value[i + 1]);
                    if (pair)
                    {
                        builder.Append(c).Append(value[++i]);
                    }
                    else if (c < ' ' || char.IsSurrogate(c))
                    {
                        // A control character, or half of a pair, which percent-encoding cannot carry as it is.
                        builder.Append("\\u").Append(((int)c).ToString("x4", CultureInfo.InvariantCulture));
                    }
                    else
                    {
                        builder.Append(c);
                    }

                    break;
            }
        }

        return builder.Append('"').ToString();
    }

    private static void PushGroup(
        Stack<(object, int)> pending,
        FilterExpression left,
        FilterExpression right,
        string word,
        bool otherOnLeft,
        int depth,
        Dictionary<FilterExpression, int> needed)
    {
        // Pushed in reverse: left, word, right. The bracket on the left is only for people; see the remarks.
        PushOperand(pending, right, right is FilterAnd or FilterOr, depth);
        pending.Push((word, depth));
        PushOperand(pending, left, otherOnLeft && depth + 1 + needed[left] <= FilterReader.MaxDepth, depth);
    }

    private static void PushOperand(Stack<(object, int)> pending, FilterExpression operand, bool brackets, int depth)
    {
        if (brackets)
        {
            pending.Push((")", depth));
            pending.Push((operand, depth + 1));
            pending.Push(("(", depth));
        }
        else
        {
            pending.Push((operand, depth));
        }
    }

    private static void PushTest(Stack<(object, int)> pending, FilterTest test, int depth)
    {
        var value = test.Quoted || !CanBeToken(test.Value) ? Quote(test.Value) : test.Value;
        pending.Push((" " + FilterReader.OperatorName(test.Operator) + " " + value, depth));
        for (var i = test.Path.Count - 1; i >= 0; i--)
        {
            var step = test.Path[i];
            if (i < test.Path.Count - 1)
            {
                pending.Push((".", depth));
            }

            if (step.Where is not null)
            {
                pending.Push(("]", depth));
                pending.Push((step.Where, depth + 1));
                pending.Push(("[", depth));
            }

            pending.Push((step.Code, depth));
        }
    }

    // For each expression of the tree, the levels of brackets that the reader needs inside it: not (...), [...] and a
    // group on the right of and or or. Found after the children, with a stack of its own.
    private static Dictionary<FilterExpression, int> NeededDepths(FilterExpression root)
    {
        var depths = new Dictionary<FilterExpression, int>(ReferenceEqualityComparer.Instance);
        var pending = new Stack<(FilterExpression Expression, bool ChildrenDone)>();
        pending.Push((root, false));
        while (pending.Count > 0)
        {
            var (expression, childrenDone) = pending.Pop();
            if (depths.ContainsKey(expression))
            {
                continue;
            }

            var children = Children(expression);
            if (!childrenDone)
            {
                pending.Push((expression, true));
                foreach (var child in children)
                {
                    pending.Push((child, false));
                }

                continue;
            }

            depths[expression] = expression switch
            {
                FilterAnd and => Math.Max(depths[and.Left], depths[and.Right] + (and.Right is FilterAnd or FilterOr ? 1 : 0)),
                FilterOr or => Math.Max(depths[or.Left], depths[or.Right] + (or.Right is FilterAnd or FilterOr ? 1 : 0)),
                FilterNot not => depths[not.Inner] + 1,
                FilterTest test => test.Path.Where(s => s.Where is not null).Select(s => depths[s.Where!] + 1).DefaultIfEmpty(0).Max(),
                _ => 0,
            };
        }

        return depths;
    }

    private static IEnumerable<FilterExpression> Children(FilterExpression expression) => expression switch
    {
        FilterAnd and => [and.Left, and.Right],
        FilterOr or => [or.Left, or.Right],
        FilterNot not => [not.Inner],
        FilterTest test => test.Path.Select(s => s.Where).OfType<FilterExpression>(),
        _ => [],
    };
}
