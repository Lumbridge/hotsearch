using System.Reflection;
using System.Text;
using HotSearch.Definitions;

namespace HotSearch.Cli;

/// <summary>The hotsearch command line.</summary>
public static class Program
{
    private const string Usage = """
        Turns plain English into FHIR search queries.

        Usage:
          hotsearch [options] "patients named Smith"         Prints the query.
          hotsearch [options]                                Asks for one text on each line, until exit.
          hotsearch [options] explain "Patient?name=Smith"   Prints the query in English.
          hotsearch [options] params Patient                 Lists the search parameters of a resource type.
          hotsearch [options] sql "how many patients"        Prints BigQuery SQL for a text or a query. R4 only.

        Put the whole text in quotes. Put -- before a text that starts with a dash.
        At the prompt, a line explain <query> prints the query in English.

        Options:
          --fhir stu3|r4|r5   The FHIR version. The default is r4.
          --encoded           Prints the query with every value percent-encoded.
          --post              Prints a POST _search: the path, a new line and the form body.
          --server <file>     Checks the query against a capability statement (the metadata of a server).
          --server google     Checks the query against the Google Cloud Healthcare API. Can be given twice.
          --dataset <name>    For sql: the BigQuery dataset, as project.dataset. Without it the SQL has bare table names, for a job with a default dataset.
          --mapping <file>    For sql: a JSON file of columns for search parameters.
          --columns <file>    For sql: a text file with the columns of the dataset. Every column the SQL uses is checked.
          --stream            For sql: reads the views of a stream (the current version of each resource) and not the tables of an export.
          --parameterized     For sql: prints the SQL with query parameters, a blank line and one line for each
                              parameter: name TYPE value. Each value is written as JSON.
          --help              Shows this text.
          --version           Shows the version of hotsearch.

        Exit codes: 0 a query or the English of a query; 1 not understood, a query with no English or a wrong
        argument; 2 more than one reading.
        The query or the English is on standard output. Messages are on standard error.
        """;

    // To add a command, add its name and the method that runs it. A command is the first word that is not an option.
    private static readonly Dictionary<string, Func<Options, TextWriter, TextWriter, int>> Commands = new(StringComparer.Ordinal)
    {
        ["explain"] = Explain,
        ["params"] = Parameters,
        ["sql"] = SqlCommand.Run,
    };

    /// <summary>Runs the command line against the real console.</summary>
    public static int Main(string[] args)
    {
        // Set before the console streams are read, so that they use UTF-8 and not the code page of the terminal.
        // The code page belongs to the terminal, so it is put back when the program ends: also after an exception, and after
        // Ctrl+C at the prompt, which ends the program without the finally block.
        var outputEncoding = Console.OutputEncoding;
        var inputEncoding = Console.InputEncoding;
        void PutBack()
        {
            Console.Out.Flush();
            Console.Error.Flush();
            Console.OutputEncoding = outputEncoding;
            Console.InputEncoding = inputEncoding;
        }

        void Cancelled(object? sender, ConsoleCancelEventArgs e) => PutBack();
        Console.CancelKeyPress += Cancelled;
        try
        {
            var utf8 = new UTF8Encoding(false);
            Console.OutputEncoding = utf8;
            Console.InputEncoding = utf8;
            var input = Console.IsInputRedirected ? OpenInput(Console.OpenStandardInput()) : Console.In;
            return Run(args, input, Console.Out, Console.Error, !Console.IsInputRedirected);
        }
        finally
        {
            Console.CancelKeyPress -= Cancelled;
            PutBack();
        }
    }

    /// <summary>
    /// The version of this build, such as 0.1.0. A release takes it from its tag, and other builds are 0.0.0-dev. The
    /// build adds +commit, which is left out.
    /// </summary>
    private static string ShownVersion()
    {
        var built = typeof(Program).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? "0.0.0";
        return built.Split('+')[0];
    }

    /// <summary>
    /// The reader of piped standard input. A byte order mark says the encoding, such as the UTF-16 that Windows
    /// PowerShell 5.1 writes, and is not read as text. Without one, the input is UTF-8.
    /// </summary>
    internal static TextReader OpenInput(Stream stream) => new StreamReader(stream, new UTF8Encoding(false), detectEncodingFromByteOrderMarks: true);

    /// <summary>Runs the command line.</summary>
    /// <param name="args">The arguments.</param>
    /// <param name="input">Where the lines of the prompt come from.</param>
    /// <param name="output">Standard output: only results.</param>
    /// <param name="error">Standard error: messages, readings, usage errors and the prompt.</param>
    /// <param name="showPrompt">True when standard input is a console, so that the prompt is worth showing.</param>
    /// <returns>0 for a result, 1 when the text or an argument is not understood, 2 when the text is ambiguous.</returns>
    public static int Run(string[] args, TextReader input, TextWriter output, TextWriter error, bool showPrompt = false)
    {
        ArgumentNullException.ThrowIfNull(args);
        ArgumentNullException.ThrowIfNull(input);
        ArgumentNullException.ThrowIfNull(output);
        ArgumentNullException.ThrowIfNull(error);

        var options = Options.Parse(args);
        if (options.Problem is not null)
        {
            return Fail(error, options.Problem);
        }

        if (options.Help)
        {
            // The text has the line endings of this source file, so each line is written with those of the output.
            foreach (var line in Usage.Split('\n'))
            {
                output.WriteLine(line.TrimEnd('\r'));
            }

            return 0;
        }

        if (options.ShowVersion)
        {
            output.WriteLine($"hotsearch {ShownVersion()}");
            return 0;
        }

        if (!(options.Words.Count > 0 && options.Words[0] == "sql")
            && (options.Parameterized ? "--parameterized" : options.Stream ? "--stream" : options.Dataset is not null ? "--dataset"
                : options.Mapping is not null ? "--mapping" : options.Columns is not null ? "--columns" : null) is { } sqlOption)
        {
            return Fail(error, $"{sqlOption} is for the sql command, such as: hotsearch sql \"how many patients\" {sqlOption}.");
        }

        if (options.Words.Count > 0 && Commands.TryGetValue(options.Words[0], out var command))
        {
            return command(options, output, error);
        }

        if (options.Words.Count > 1 && options.Words.Any(string.IsNullOrWhiteSpace))
        {
            return Fail(error, $"There are {options.Words.Count} arguments and one of them is empty. Give only the text.");
        }

        if (options.Words.Count > 1)
        {
            // The shell removes quotes, so joining the words would change a text such as: named "Smith and Jones".
            return Fail(error, "Put the whole text in quotes, such as: hotsearch \"patients named Smith\".");
        }

        var session = Session.Create(options, error);
        if (session is null)
        {
            return 1;
        }

        if (options.Words.Count == 1)
        {
            return session.Translate(options.Words[0], output, error);
        }

        Prompt.Run(session, input, output, error, showPrompt);
        return 0;
    }

    private static int Fail(TextWriter error, string problem)
    {
        error.WriteLine("error: " + problem);
        return 1;
    }

    private static int Explain(Options options, TextWriter output, TextWriter error)
    {
        if (options.Words.Count != 2)
        {
            // R118: the shell removes quotes, so the query is exactly one argument.
            return Fail(error, "explain takes one query, in quotes, such as: hotsearch explain \"Patient?name=Smith\".");
        }

        var session = Session.Create(options, error);
        return session is null ? 1 : session.Explain(options.Words[1], output, error);
    }

    private static int Parameters(Options options, TextWriter output, TextWriter error)
    {
        if (options.Words.Count != 2)
        {
            return Fail(error, "params takes one resource type, such as: hotsearch params Patient.");
        }

        // The parameters are not checked against a server, but a server that cannot be used is still an error.
        if (!Session.TryLoadServers(options, error, out _))
        {
            return 1;
        }

        var definitions = FhirDefinitions.For(options.Version);
        var name = options.Words[1];
        var type = definitions.ResourceTypes.FirstOrDefault(t => t.Equals(name, StringComparison.OrdinalIgnoreCase));
        if (type is null)
        {
            var nearest = definitions.ResourceTypes
                .Select(t => (Type: t, Distance: Distance(t.ToLowerInvariant(), name.ToLowerInvariant())))
                .Where(t => t.Distance <= 3)
                .OrderBy(t => t.Distance)
                .ThenBy(t => t.Type, StringComparer.Ordinal)
                .Take(3)
                .Select(t => t.Type)
                .ToList();
            return Fail(error, $"\"{Display.Clean(name)}\" is not a resource type of {options.Version}."
                + (nearest.Count > 0 ? $" Did you mean {string.Join(", ", nearest)}?" : ""));
        }

        var parameters = definitions.ParametersFor(type).OrderBy(p => p.Code, StringComparer.Ordinal).ToList();
        var width = parameters.Max(p => p.Code.Length);
        foreach (var p in parameters)
        {
            var description = string.Join(' ', p.Description.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
            output.WriteLine($"{p.Code.PadRight(width)}  {p.Type.ToString().ToLowerInvariant().PadRight(9)}  {description}");
        }

        return 0;
    }

    /// <summary>The number of single-character edits between two words.</summary>
    private static int Distance(string a, string b)
    {
        var previous = Enumerable.Range(0, b.Length + 1).ToArray();
        for (var i = 1; i <= a.Length; i++)
        {
            var current = new int[b.Length + 1];
            current[0] = i;
            for (var j = 1; j <= b.Length; j++)
            {
                current[j] = Math.Min(
                    Math.Min(current[j - 1], previous[j]) + 1,
                    previous[j - 1] + (a[i - 1] == b[j - 1] ? 0 : 1));
            }

            previous = current;
        }

        return previous[b.Length];
    }
}
