using System.Text;
using System.Text.Json;

namespace HotSearch.BigQuery;

/// <summary>
/// The columns of a dataset, as INFORMATION_SCHEMA.COLUMN_FIELD_PATHS lists them. With a list the translator checks
/// that every column it uses exists.
/// </summary>
public sealed class ColumnList
{
    private readonly Dictionary<string, Table> _tables = new(StringComparer.Ordinal);

    private ColumnList()
    {
    }

    /// <summary>
    /// Reads a list. It is CSV with the header <c>table_name,field_path,data_type</c> as the BigQuery console saves
    /// it. It can also be a JSON array of objects with those three keys. Text that starts with <c>[</c> is JSON. Any
    /// other text is CSV. A field of the CSV can be in double quotes. It can then hold commas and doubled quotes.
    /// </summary>
    /// <param name="text">The text of the file.</param>
    /// <returns>The list.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="text"/> is null.</exception>
    /// <exception cref="ArgumentException">
    /// The text is not a list. The message names the line of the CSV (the header is line 1) or the item of the JSON
    /// (the first is item 1). It never quotes the text.
    /// </exception>
    public static ColumnList Parse(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        var trimmed = text.TrimStart('\uFEFF').Trim();
        var list = new ColumnList();
        if (trimmed.StartsWith('['))
        {
            ParseJson(trimmed, list);
        }
        else
        {
            ParseCsv(text.TrimStart('\uFEFF'), list);
        }

        return list;
    }

    /// <summary>True when the table has the column or struct field. Names are case-sensitive.</summary>
    /// <param name="table">The table name, such as Patient.</param>
    /// <param name="fieldPath">The field path, such as name.family.</param>
    public bool Has(string table, string fieldPath) =>
        table is not null && fieldPath is not null && _tables.TryGetValue(table, out var t) && t.Types.ContainsKey(fieldPath);

    /// <summary>The data type of a column or struct field as the list gives it. Null when the list has none.</summary>
    /// <param name="table">The table name.</param>
    /// <param name="fieldPath">The field path.</param>
    public string? TypeOf(string table, string fieldPath) =>
        table is not null && fieldPath is not null && _tables.TryGetValue(table, out var t) && t.Types.TryGetValue(fieldPath, out var type)
            ? type
            : null;

    /// <summary>The field paths of a table in the order of the list. Empty for a table the list does not have.</summary>
    /// <param name="table">The table name.</param>
    public IEnumerable<string> FieldPaths(string table) =>
        table is not null && _tables.TryGetValue(table, out var t) ? t.Paths.ToArray() : [];

    /// <summary>
    /// The list as a stream's SQL reads it: the columns of each view, such as PatientView, count for its type, such as
    /// Patient. A table that is not a view is left out (R247). The translator asks it with resource types.
    /// </summary>
    internal ColumnList Views()
    {
        var views = new ColumnList();
        foreach (var (name, table) in _tables)
        {
            if (name.Length > "View".Length && name.EndsWith("View", StringComparison.Ordinal))
            {
                views._tables[name[..^"View".Length]] = table;
            }
        }

        return views;
    }

    private void Add(string table, string fieldPath, string dataType)
    {
        if (!_tables.TryGetValue(table, out var t))
        {
            _tables[table] = t = new Table();
        }

        if (t.Types.TryAdd(fieldPath, dataType))
        {
            t.Paths.Add(fieldPath);
        }
    }

    private static void ParseJson(string text, ColumnList list)
    {
        try
        {
            using var document = JsonDocument.Parse(text);
            if (document.RootElement.ValueKind != JsonValueKind.Array)
            {
                throw new ArgumentException("The column list is not a JSON array.", nameof(text));
            }

            var item = 0;
            foreach (var element in document.RootElement.EnumerateArray())
            {
                item++;
                var table = Read(element, "table_name", item);
                var path = Read(element, "field_path", item);
                var type = Read(element, "data_type", item);
                if (table.Length == 0 || path.Length == 0)
                {
                    throw new ArgumentException($"The column list has an empty table_name or field_path at item {item}.", nameof(text));
                }

                list.Add(table, path, type);
            }
        }
        catch (JsonException)
        {
            throw new ArgumentException("The column list is not valid JSON.", nameof(text));
        }

        static string Read(JsonElement element, string key, int item) =>
            element.ValueKind == JsonValueKind.Object
            && element.TryGetProperty(key, out var value)
            && value.ValueKind == JsonValueKind.String
                ? value.GetString()!
                : throw new ArgumentException($"The column list has no string {key} at item {item}.", nameof(text));
    }

    private static void ParseCsv(string text, ColumnList list)
    {
        var lines = text.Split('\n');
        var header = false;
        for (var i = 0; i < lines.Length; i++)
        {
            var line = lines[i].TrimEnd('\r');
            var number = i + 1;
            if (line.Trim().Length == 0)
            {
                continue;
            }

            var fields = Split(line, number);
            if (!header)
            {
                if (fields.Count != 3
                    || !string.Equals(fields[0].Trim(), "table_name", StringComparison.OrdinalIgnoreCase)
                    || !string.Equals(fields[1].Trim(), "field_path", StringComparison.OrdinalIgnoreCase)
                    || !string.Equals(fields[2].Trim(), "data_type", StringComparison.OrdinalIgnoreCase))
                {
                    throw new ArgumentException(
                        $"The column list does not start with the header table_name,field_path,data_type on line {number}.", nameof(text));
                }

                header = true;
                continue;
            }

            if (fields.Count != 3)
            {
                throw new ArgumentException($"The column list does not have three fields on line {number}.", nameof(text));
            }

            if (fields[0].Length == 0 || fields[1].Length == 0)
            {
                throw new ArgumentException($"The column list has an empty table_name or field_path on line {number}.", nameof(text));
            }

            list.Add(fields[0], fields[1], fields[2]);
        }

        if (!header)
        {
            throw new ArgumentException("The column list has no header. It needs one on line 1.", nameof(text));
        }
    }

    // Splits one line. A field in double quotes can hold commas and doubled quotes.
    private static List<string> Split(string line, int number)
    {
        var fields = new List<string>();
        var field = new StringBuilder();
        var i = 0;
        while (true)
        {
            field.Clear();
            if (i < line.Length && line[i] == '"')
            {
                i++;
                while (true)
                {
                    if (i >= line.Length)
                    {
                        throw new ArgumentException($"The column list has a quote that is not closed on line {number}.", nameof(line));
                    }

                    if (line[i] == '"')
                    {
                        if (i + 1 < line.Length && line[i + 1] == '"')
                        {
                            field.Append('"');
                            i += 2;
                            continue;
                        }

                        i++;
                        break;
                    }

                    field.Append(line[i++]);
                }

                if (i < line.Length && line[i] != ',')
                {
                    throw new ArgumentException($"The column list has text after a closing quote on line {number}.", nameof(line));
                }
            }
            else
            {
                while (i < line.Length && line[i] != ',')
                {
                    field.Append(line[i++]);
                }
            }

            fields.Add(field.ToString());
            if (i >= line.Length)
            {
                return fields;
            }

            i++;
        }
    }

    private sealed class Table
    {
        public List<string> Paths { get; } = [];

        public Dictionary<string, string> Types { get; } = new(StringComparer.Ordinal);
    }
}
