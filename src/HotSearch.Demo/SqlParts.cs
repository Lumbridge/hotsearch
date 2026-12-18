namespace HotSearch.Demo;

/// <summary>What a part of SQL is.</summary>
public enum SqlPartKind
{
    /// <summary>Names, marks and spaces.</summary>
    Plain,

    /// <summary>A word of SQL, such as SELECT or AND.</summary>
    Keyword,

    /// <summary>A function, such as UNNEST or STARTS_WITH, before its bracket.</summary>
    Function,

    /// <summary>A table in backticks.</summary>
    Table,

    /// <summary>A string, a number or a parameter.</summary>
    Value,
}

/// <summary>A part of a line of SQL.</summary>
public sealed record SqlPart(SqlPartKind Kind, string Text);

/// <summary>A line of SQL: how many spaces it starts with and the rest in parts.</summary>
public sealed record SqlLine(int Indent, IReadOnlyList<SqlPart> Parts);

/// <summary>Splits the SQL that Hotsearch writes so that the page can show its words, tables and values apart.</summary>
public static class SqlParts
{
    /// <summary>The lines in order. Each line's spaces and parts joined again are that line.</summary>
    /// <param name="sql">The SQL.</param>
    public static IReadOnlyList<SqlLine> Lines(string sql)
    {
        ArgumentNullException.ThrowIfNull(sql);
        return [.. sql.Split('\n').Select(Line)];
    }

    private static SqlLine Line(string line)
    {
        var indent = line.Length - line.TrimStart(' ').Length;
        var parts = new List<SqlPart>();
        var plain = new System.Text.StringBuilder();
        var i = indent;
        while (i < line.Length)
        {
            var c = line[i];
            // A raw string, such as r'\pM', is a value with its r.
            if (c is 'r' or 'R' && i + 1 < line.Length && line[i + 1] == '\'' && !WordBefore(line, i))
            {
                Flush(parts, plain);
                var close = Quoted(line, i + 1, '\'');
                parts.Add(new SqlPart(SqlPartKind.Value, line[i..close]));
                i = close;
                continue;
            }

            var end = c switch
            {
                '\'' => Quoted(line, i, '\''),
                '`' => Quoted(line, i, '`'),
                '@' => Word(line, i + 1),
                _ when char.IsAsciiDigit(c) && !WordBefore(line, i) => Word(line, i),
                _ when char.IsAsciiLetter(c) || c == '_' => Word(line, i),
                _ => i + 1,
            };
            var text = line[i..end];
            var kind = c switch
            {
                '\'' or '@' => SqlPartKind.Value,
                '`' => SqlPartKind.Table,
                _ when char.IsAsciiDigit(c) && !WordBefore(line, i) => SqlPartKind.Value,
                _ when IsUpper(text) && end < line.Length && line[end] == '(' => SqlPartKind.Function,
                _ when IsUpper(text) && (i == 0 || line[i - 1] != '.') && text.Length > 1 => SqlPartKind.Keyword,
                _ => SqlPartKind.Plain,
            };
            if (kind == SqlPartKind.Plain)
            {
                plain.Append(text);
            }
            else
            {
                Flush(parts, plain);
                parts.Add(new SqlPart(kind, text));
            }

            i = end;
        }

        Flush(parts, plain);
        return new SqlLine(indent, parts);
    }

    // The end of a quoted part, after its closing mark. A backslash escapes the next character.
    private static int Quoted(string line, int start, char mark)
    {
        var i = start + 1;
        while (i < line.Length && line[i] != mark)
        {
            i += line[i] == '\\' ? 2 : 1;
        }

        return Math.Min(i + 1, line.Length);
    }

    private static int Word(string line, int start)
    {
        var i = start;
        while (i < line.Length && (char.IsAsciiLetterOrDigit(line[i]) || line[i] == '_'))
        {
            i++;
        }

        return Math.Max(i, start + 1);
    }

    // A digit straight after a letter, a digit or an underscore is part of a name, such as c1.
    private static bool WordBefore(string line, int i) =>
        i > 0 && (char.IsAsciiLetterOrDigit(line[i - 1]) || line[i - 1] == '_');

    private static bool IsUpper(string text) =>
        text.Any(char.IsAsciiLetter) && text.All(c => char.IsAsciiLetterUpper(c) || char.IsAsciiDigit(c) || c == '_');

    private static void Flush(List<SqlPart> parts, System.Text.StringBuilder plain)
    {
        if (plain.Length > 0)
        {
            parts.Add(new SqlPart(SqlPartKind.Plain, plain.ToString()));
            plain.Clear();
        }
    }
}
