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

/// <summary>
/// Builds the readable SQL and the parameterized SQL together. A value goes in only through <see cref="Value"/>.
/// It is a literal in one text and a parameter in the other.
/// </summary>
internal sealed class SqlText
{
    private readonly StringBuilder _readable = new();
    private readonly StringBuilder _parameterized = new();
    private readonly List<SqlParameter> _parameters = [];

    /// <summary>Adds fixed text. It is never built from request text.</summary>
    public SqlText Sql(string fixedText)
    {
        _readable.Append(fixedText);
        _parameterized.Append(fixedText);
        return this;
    }

    /// <summary>Adds a table path in backticks: dataset.Type or just Type.</summary>
    public SqlText Table(string? dataset, string resourceType)
    {
        if (dataset is not null && !Names.IsDataset(dataset))
        {
            throw new ArgumentException("The dataset name is not valid.", nameof(dataset));
        }
        if (!Names.IsField(resourceType))
        {
            throw new ArgumentException("The resource type is not a valid name.", nameof(resourceType));
        }
        return Sql(dataset is null ? $"`{resourceType}`" : $"`{dataset}.{resourceType}`");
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

    /// <summary>Adds a value: a literal in the readable text and the next parameter in the other.</summary>
    public SqlText Value(string value, SqlType type)
    {
        var literal = Literal(value, type);
        var name = "p" + (_parameters.Count + 1).ToString(CultureInfo.InvariantCulture);
        _readable.Append(literal);
        _parameterized.Append('@').Append(name);
        _parameters.Add(new SqlParameter(name, TypeName(type), value));
        return this;
    }

    /// <summary>Returns both texts and the parameters.</summary>
    public SqlQuery ToQuery() => new(_readable.ToString(), _parameterized.ToString(), [.. _parameters]);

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

    private static string Literal(string value, SqlType type) => type switch
    {
        SqlType.String => Quote(value),
        SqlType.Float64 => double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out var number) && double.IsFinite(number)
            ? number.ToString("R", CultureInfo.InvariantCulture)
            : throw new ArgumentException("The value is not a number.", nameof(value)),
        SqlType.Int64 => long.TryParse(value, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var whole)
            ? whole.ToString(CultureInfo.InvariantCulture)
            : throw new ArgumentException("The value is not a whole number.", nameof(value)),
        SqlType.Bool => value switch
        {
            "true" => "TRUE",
            "false" => "FALSE",
            _ => throw new ArgumentException("The value is not true or false.", nameof(value)),
        },
        SqlType.Date => "DATE " + Quote(value),
        SqlType.Timestamp => "TIMESTAMP " + Quote(value),
        _ => throw new ArgumentOutOfRangeException(nameof(type)),
    };
}
