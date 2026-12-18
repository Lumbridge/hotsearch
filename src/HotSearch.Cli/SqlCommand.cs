using System.Text.Json;
using HotSearch.BigQuery;

namespace HotSearch.Cli;

/// <summary>The <c>sql</c> command: BigQuery SQL for a text or a query.</summary>
internal static class SqlCommand
{
    /// <summary>Runs the command.</summary>
    /// <returns>0 for SQL, 1 for no SQL or a wrong argument, 2 when the text has more than one reading.</returns>
    public static int Run(Options options, TextWriter output, TextWriter error)
    {
        if (options.Words.Count != 2)
        {
            return Fail(error, "sql takes one text or query, in quotes, such as: hotsearch sql \"how many patients\".");
        }

        if (options.Servers.Count > 0)
        {
            return Fail(error, "sql does not check a server. --server cannot be used with it.");
        }

        if (options.Encoded || options.Post)
        {
            return Fail(error, $"sql prints SQL, not a query. {(options.Encoded ? "--encoded" : "--post")} cannot be used with it.");
        }

        var translator = Create(options, error);
        if (translator is null)
        {
            return 1;
        }

        var text = options.Words[1];
        var result = QueryLook.IsQuery(text) ? translator.TranslateQuery(text) : translator.Translate(text);
        foreach (var message in result.Messages)
        {
            Display.WriteMessage(error, message, text);
        }

        switch (result.Outcome)
        {
            case Outcome.Success:
                foreach (var message in result.Readings[0].Messages)
                {
                    Display.WriteMessage(error, message, text);
                }

                Write(output, result.Sql!, options.Parameterized);
                return 0;

            case Outcome.Ambiguous:
                error.WriteLine($"ambiguous: The text has {result.Readings.Count} readings. Say which is meant:");
                for (var i = 0; i < result.Readings.Count; i++)
                {
                    var reading = result.Readings[i];
                    error.WriteLine($"  {i + 1}. {Display.Clean(reading.English)}");
                    if (reading.Sql is { } sql)
                    {
                        var shown = options.Parameterized ? sql.Parameterized : sql.Readable;
                        foreach (var line in shown.Split('\n'))
                        {
                            error.WriteLine("     " + line.TrimEnd('\r'));
                        }

                        if (options.Parameterized && sql.Parameters.Count > 0)
                        {
                            error.WriteLine();
                            foreach (var p in sql.Parameters)
                            {
                                error.WriteLine($"     {p.Name} {p.Type} {ParameterValue(p)}");
                            }
                        }
                    }

                    foreach (var message in reading.Messages)
                    {
                        Display.WriteMessage(error, message, text, indent: "     ");
                    }
                }

                return 2;

            default:
                return 1;
        }
    }

    private static BigQueryTranslator? Create(Options options, TextWriter error)
    {
        try
        {
            var bigQuery = new BigQueryOptions
            {
                // With no dataset the table names stand alone (R230).
                Dataset = options.Dataset,
                Mappings = options.Mapping is null ? null : ColumnMappings.Parse(ReadFile(options.Mapping)),
                Columns = options.Columns is null ? null : ColumnList.Parse(ReadFile(options.Columns)),
                Source = options.Stream ? BigQuerySource.Stream : BigQuerySource.Export,
            };
            return new BigQueryTranslator(options.Version, bigQuery);
        }
        catch (ArgumentException e)
        {
            Fail(error, Display.Clean(WithoutParameterName(e)));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or NotSupportedException)
        {
            Fail(error, Display.Clean(e.Message));
        }

        return null;
    }

    private static string ReadFile(string path)
    {
        if (Directory.Exists(path))
        {
            throw new IOException($"\"{Display.Clean(path)}\" is a folder. Give a file.");
        }

        if (!File.Exists(path))
        {
            throw new IOException($"There is no file \"{Display.Clean(path)}\".");
        }

        return File.ReadAllText(path);
    }

    private static void Write(TextWriter output, SqlQuery sql, bool parameterized)
    {
        if (!parameterized)
        {
            output.WriteLine(sql.Readable);
            return;
        }

        output.WriteLine(sql.Parameterized);
        if (sql.Parameters.Count > 0)
        {
            output.WriteLine();
        }

        foreach (var p in sql.Parameters)
        {
            output.WriteLine($"{p.Name} {p.Type} {ParameterValue(p)}");
        }
    }

    /// <summary>
    /// The value as one JSON value on the line. A number or a boolean is JSON. A list is a JSON array. Anything else is
    /// a JSON string.
    /// </summary>
    internal static string ParameterValue(SqlParameter p)
    {
        var raw = p.Type switch
        {
            "INT64" or "FLOAT64" or "BOOL" => true,
            _ => p.Type.StartsWith("ARRAY", StringComparison.Ordinal),
        };
        if (raw && IsJson(p.Value))
        {
            return p.Value;
        }

        // The writer, not the serializer: the serializer needs reflection, which a native AOT build has not got.
        using var stream = new MemoryStream();
        using (var writer = new Utf8JsonWriter(stream, JsonEncoding))
        {
            writer.WriteStringValue(p.Value);
        }

        return System.Text.Encoding.UTF8.GetString(stream.ToArray());
    }

    private static readonly JsonWriterOptions JsonEncoding = new() { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    private static bool IsJson(string text)
    {
        try
        {
            using var document = JsonDocument.Parse(text);
            return !text.Any(char.IsControl);
        }
        catch (JsonException)
        {
            return false;
        }
    }

    private static int Fail(TextWriter error, string problem)
    {
        error.WriteLine("error: " + problem);
        return 1;
    }

    private static string WithoutParameterName(ArgumentException e)
    {
        var added = e.ParamName is null ? "" : new ArgumentException("", e.ParamName).Message;
        return added.Length > 0 && e.Message.EndsWith(added, StringComparison.Ordinal) ? e.Message[..^added.Length] : e.Message;
    }
}
