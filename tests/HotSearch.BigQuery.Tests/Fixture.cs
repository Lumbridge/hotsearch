using System.Text;

namespace HotSearch.BigQuery.Tests;

/// <summary>Reads the files in Fixtures. The build copies them next to the tests.</summary>
internal static class Fixture
{
    public static string Text(string name) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Fixtures", name));

    /// <summary>
    /// The rows of a column list saved from INFORMATION_SCHEMA.COLUMN_FIELD_PATHS as CSV, with the header
    /// table_name,field_path,data_type. A value with a comma is in double quotes.
    /// </summary>
    public static IReadOnlyList<(string Table, string FieldPath, string DataType)> Columns(string name)
    {
        var rows = new List<(string, string, string)>();
        using var reader = new StringReader(Text(name));
        if (reader.ReadLine() != "table_name,field_path,data_type")
        {
            throw new InvalidDataException($"{name} does not start with the expected header.");
        }

        for (var line = reader.ReadLine(); line is not null; line = reader.ReadLine())
        {
            if (line.Length == 0)
            {
                continue;
            }

            var values = Split(line);
            if (values.Count != 3)
            {
                throw new InvalidDataException($"{name} has a line with {values.Count} values.");
            }

            rows.Add((values[0], values[1], values[2]));
        }

        return rows;
    }

    private static List<string> Split(string line)
    {
        var values = new List<string>();
        var value = new StringBuilder();
        var quoted = false;
        for (var i = 0; i < line.Length; i++)
        {
            var c = line[i];
            if (quoted && c == '"' && i + 1 < line.Length && line[i + 1] == '"')
            {
                value.Append('"');
                i++;
            }
            else if (c == '"')
            {
                quoted = !quoted;
            }
            else if (c == ',' && !quoted)
            {
                values.Add(value.ToString());
                value.Clear();
            }
            else
            {
                value.Append(c);
            }
        }

        values.Add(value.ToString());
        return values;
    }
}
