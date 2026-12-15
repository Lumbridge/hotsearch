using System.Globalization;
using System.Text;

namespace HotSearch.Query;

/// <summary>
/// Writes the <c>_filter</c> expression language, the opposite of <see cref="FilterReader"/>. The writer does not check
/// the expression: it writes what the model holds, so that the reader reads it back with the same meaning.
/// </summary>
/// <remarks>
/// A group of <c>and</c> or <c>or</c> inside the other has brackets, and so does a group on the right of its own
/// operator, so a chain of one operator has none. Strings use JSON quoting. A value that is not
/// <see cref="FilterTest.Quoted"/> is written as a token when it can be one, and in quotes when it cannot: when it is
/// empty, starts with a quote, or has white space, <c>)</c>, <c>]</c> or half of a surrogate pair. The writer does not
/// use the call stack for nesting, so any depth is safe.
/// </remarks>
public static class FilterWriter
{
    /// <summary>Writes a filter, with no percent-encoding.</summary>
    /// <exception cref="ArgumentNullException"><paramref name="expression"/> is null.</exception>
    /// <exception cref="ArgumentOutOfRangeException">The expression has an unknown type or operator.</exception>
    public static string Write(FilterExpression expression)
    {
        ArgumentNullException.ThrowIfNull(expression);
        var builder = new StringBuilder();

        // Work to do, last first: an expression to write, or text.
        var pending = new Stack<object>();
        pending.Push(expression);
        while (pending.Count > 0)
        {
            switch (pending.Pop())
            {
                case string text:
                    builder.Append(text);
                    break;
                case FilterAnd and:
                    PushGroup(pending, and.Left, and.Right, " and ", isAnd: true);
                    break;
                case FilterOr or:
                    PushGroup(pending, or.Left, or.Right, " or ", isAnd: false);
                    break;
                case FilterNot not:
                    pending.Push(")");
                    pending.Push(not.Inner);
                    pending.Push("not (");
                    break;
                case FilterTest test:
                    PushTest(pending, test);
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

    private static void PushGroup(Stack<object> pending, FilterExpression left, FilterExpression right, string word, bool isAnd)
    {
        // Pushed in reverse: left, word, right.
        PushOperand(pending, right, right is FilterAnd or FilterOr);
        pending.Push(word);
        PushOperand(pending, left, isAnd ? left is FilterOr : left is FilterAnd);
    }

    private static void PushOperand(Stack<object> pending, FilterExpression operand, bool brackets)
    {
        if (brackets)
        {
            pending.Push(")");
            pending.Push(operand);
            pending.Push("(");
        }
        else
        {
            pending.Push(operand);
        }
    }

    private static void PushTest(Stack<object> pending, FilterTest test)
    {
        var value = test.Quoted || !CanBeToken(test.Value) ? Quote(test.Value) : test.Value;
        pending.Push(" " + FilterReader.OperatorName(test.Operator) + " " + value);
        for (var i = test.Path.Count - 1; i >= 0; i--)
        {
            var step = test.Path[i];
            if (i < test.Path.Count - 1)
            {
                pending.Push(".");
            }

            if (step.Where is not null)
            {
                pending.Push("]");
                pending.Push(step.Where);
                pending.Push("[");
            }

            pending.Push(step.Code);
        }
    }
}
