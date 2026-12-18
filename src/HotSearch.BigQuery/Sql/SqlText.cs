using System.Globalization;
using System.Text;

namespace HotSearch.BigQuery.Sql;

/// <summary>The type of a value that goes into SQL.</summary>
internal enum SqlType
{
    String,
    Float64,
    Int64,
    Bool,
    Date,
    Timestamp,
}

/// <summary>A point in a <see cref="SqlText"/>: the length of each text and the number of values.</summary>
internal readonly record struct SqlMark(int Readable, int Parameterized, int Parameters);

/// <summary>
/// Builds the readable SQL and the parameterized SQL together. A value goes in only through <see cref="Value"/>.
/// It is a literal in one text and a parameter in the other.
/// </summary>
internal sealed class SqlText
{
    private readonly StringBuilder _readable = new();
    private readonly StringBuilder _parameterized = new();
    private readonly List<SqlParameter> _parameters = [];
    private int _indent;
    private string _lineBreak = "\n";

    /// <summary>
    /// The number of spaces that <see cref="Sql"/> puts after each line break, such as 2 for the lines of an inner
    /// query. It starts at 0. A value never holds a line break: its literal escapes one.
    /// </summary>
    /// <exception cref="ArgumentOutOfRangeException">The number is negative.</exception>
    public int Indent
    {
        get => _indent;
        set
        {
            ArgumentOutOfRangeException.ThrowIfNegative(value);
            _indent = value;
            _lineBreak = "\n" + new string(' ', value);
        }
    }

    /// <summary>Adds fixed text. It is never built from request text. Each line break gets the indent.</summary>
    public SqlText Sql(string fixedText)
    {
        var text = _indent == 0 ? fixedText : fixedText.Replace("\n", _lineBreak, StringComparison.Ordinal);
        _readable.Append(text);
        _parameterized.Append(text);
        return this;
    }

    /// <summary>
    /// Adds a table path in backticks: dataset.name or just name. The name is the one that
    /// <c>WriterContext.TableName</c> gives, such as Patient or PatientView.
    /// </summary>
    public SqlText Table(string? dataset, string name)
    {
        if (dataset is not null && !Names.IsDataset(dataset))
        {
            throw new ArgumentException("The dataset name is not valid.", nameof(dataset));
        }
        if (!Names.IsField(name))
        {
            throw new ArgumentException("The table name is not a valid name.", nameof(name));
        }
        return Sql(dataset is null ? $"`{name}`" : $"`{dataset}.{name}`");
    }

    /// <summary>Adds a column or alias name. Reserved keywords get backticks.</summary>
    public SqlText Field(string name)
    {
        if (!Names.IsField(name))
        {
            throw new ArgumentException("The name is not a valid column name.", nameof(name));
        }
        return Sql(Names.IsReserved(name) ? $"`{name}`" : name);
    }

    /// <summary>
    /// Adds a value: a literal in the readable text and the next parameter in the other. Both forms hold the same
    /// text. It throws for text that is not valid for the type. Writers must check values before calling it
    /// because the package's rule is that bad input never throws.
    /// </summary>
    public SqlText Value(string value, SqlType type)
    {
        var (literal, text) = Literal(value, type);
        var name = "p" + (_parameters.Count + 1).ToString(CultureInfo.InvariantCulture);
        _readable.Append(literal);
        _parameterized.Append('@').Append(name);
        _parameters.Add(new SqlParameter(name, TypeName(type), text));
        return this;
    }

    /// <summary>Returns both texts and the parameters.</summary>
    public SqlQuery ToQuery() => new(_readable.ToString(), _parameterized.ToString(), [.. _parameters]);

    /// <summary>The point reached so far, for <see cref="Reset"/>.</summary>
    public SqlMark Mark() => new(_readable.Length, _parameterized.Length, _parameters.Count);

    /// <summary>
    /// Removes the text and the values added after the mark. The next value takes the next free name.
    /// </summary>
    public void Reset(SqlMark mark)
    {
        _readable.Length = mark.Readable;
        _parameterized.Length = mark.Parameterized;
        _parameters.RemoveRange(mark.Parameters, _parameters.Count - mark.Parameters);
    }

    /// <summary>
    /// Writes a single-quoted string literal. A backslash and a quote get a backslash. A character that is not
    /// printable is written as a unicode escape.
    /// </summary>
    public static string Quote(string value)
    {
        var result = new StringBuilder(value.Length + 2);
        result.Append('\'');
        for (var i = 0; i < value.Length; i++)
        {
            var c = value[i];
            if (c == '\\' || c == '\'')
            {
                result.Append('\\').Append(c);
            }
            else if (char.IsHighSurrogate(c) && i + 1 < value.Length && char.IsLowSurrogate(value[i + 1]))
            {
                var pair = value.AsSpan(i, 2);
                var codePoint = char.ConvertToUtf32(c, value[i + 1]);
                if (IsPrintable(CharUnicodeInfo.GetUnicodeCategory(value, i)))
                {
                    result.Append(pair);
                }
                else
                {
                    result.Append(@"\U").Append(codePoint.ToString("X8", CultureInfo.InvariantCulture));
                }
                i++;
            }
            else if (char.IsSurrogate(c))
            {
                result.Append(@"\uFFFD");
            }
            else if (IsPrintable(CharUnicodeInfo.GetUnicodeCategory(c)))
            {
                result.Append(c);
            }
            else
            {
                result.Append(@"\u").Append(((int)c).ToString("X4", CultureInfo.InvariantCulture));
            }
        }
        return result.Append('\'').ToString();
    }

    private static bool IsPrintable(UnicodeCategory category) => category is not (
        UnicodeCategory.Control or UnicodeCategory.Format or UnicodeCategory.Surrogate or
        UnicodeCategory.PrivateUse or UnicodeCategory.OtherNotAssigned or
        UnicodeCategory.LineSeparator or UnicodeCategory.ParagraphSeparator);

    private static string TypeName(SqlType type) => type switch
    {
        SqlType.String => "STRING",
        SqlType.Float64 => "FLOAT64",
        SqlType.Int64 => "INT64",
        SqlType.Bool => "BOOL",
        SqlType.Date => "DATE",
        SqlType.Timestamp => "TIMESTAMP",
        _ => throw new ArgumentOutOfRangeException(nameof(type)),
    };

    // Returns the literal and the text of the parameter. For numbers both come from the parsed number.
    private static (string Literal, string Text) Literal(string value, SqlType type)
    {
        switch (type)
        {
            case SqlType.String:
                return (Quote(value), value);
            case SqlType.Float64:
                if (!double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out var number) || !double.IsFinite(number))
                {
                    throw new ArgumentException("The value is not a number.", nameof(value));
                }
                var decimalText = number.ToString("R", CultureInfo.InvariantCulture);
                return (decimalText, decimalText);
            case SqlType.Int64:
                if (!long.TryParse(value, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var whole))
                {
                    throw new ArgumentException("The value is not a whole number.", nameof(value));
                }
                var wholeText = whole.ToString(CultureInfo.InvariantCulture);
                return (wholeText, wholeText);
            case SqlType.Bool:
                return value switch
                {
                    "true" => ("TRUE", value),
                    "false" => ("FALSE", value),
                    _ => throw new ArgumentException("The value is not true or false.", nameof(value)),
                };
            case SqlType.Date:
                return ("DATE " + Quote(value), value);
            case SqlType.Timestamp:
                return ("TIMESTAMP " + Quote(value), value);
            default:
                throw new ArgumentOutOfRangeException(nameof(type));
        }
    }
}
