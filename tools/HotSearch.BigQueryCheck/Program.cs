using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using HotSearch.BigQueryCheck;

// A manual tool. It is never run in CI. It acts on your own Google Cloud project.
// It never deletes anything and never changes IAM.
const string Usage = """
    Usage: HotSearch.BigQueryCheck <command> [options]
    All commands take --project <id> --location <region>.

      create-store --dataset <healthcare dataset> --store <fhir store>
          Creates an R4 FHIR store with FHIRPath validation off. It fails if the store already exists.
      load --dataset <healthcare dataset> --store <fhir store> --bundle <file>
          Posts a transaction bundle to the store.
      export --dataset <healthcare dataset> --store <fhir store> --to <bigquery dataset>
          Creates the BigQuery dataset if missing. Exports with the ANALYTICS_V2 schema. Waits for the end.
      columns --to <bigquery dataset> --out <csv>
          Writes table_name,field_path,data_type for every column of the dataset.
      dry-run --to <bigquery dataset> --queries <file>[,<file>...] [--out <tsv>] [--mapping <file>] [--samples no]
          Writes SQL for one criterion of every R4 search parameter and for each query in the files.
          With --samples no it leaves out the search parameters and writes SQL for the files only.
          Sends the readable SQL and the parameterized SQL of each as a free dry run. Lists every one that BigQuery
          rejects. A line of a file is a FHIR query or an English sentence. A line that starts with # is ignored.
          The mapping file holds column mappings, such as uk-core-mappings.json.
      rows --to <bigquery dataset> --cases <file> [--mapping <file>]
          Runs the readable SQL of each case and compares the rows with the expected rows. A case is a FHIR query
          or an English line, told apart as in the query files of dry-run. Then come the expected rows, one for
          each line (cells separated by a tab, NULL for a null). A blank
          line ends it. Prints same or different for each case and the totals. It keeps nothing.
      compare --dataset <healthcare dataset> --store <fhir store> --to <bigquery dataset> --queries <file> [--out <tsv>]
          Runs each FHIR query of the file as a search on the store and as SQL on the export. Prints one line for each.
          It reports the resource ids that only one side finds. A _summary=count query compares the totals.
          Only the readable SQL is run. The parameterized SQL is checked by dry-run only.
          A compartment path is searched as one search for each parameter of the compartment. The ids are joined.

    Sign in first with: gcloud auth login
    """;

if (args.Length == 0 || args[0] is "--help" or "-h" or "help")
{
    var help = args.Length != 0;
    (help ? Console.Out : Console.Error).WriteLine(Usage);
    return help ? 0 : 2;
}

var required = args[0] switch
{
    "create-store" => new[] { "project", "location", "dataset", "store" },
    "load" => ["project", "location", "dataset", "store", "bundle"],
    "export" => ["project", "location", "dataset", "store", "to"],
    "columns" => ["project", "location", "to", "out"],
    "dry-run" => ["project", "location", "to", "queries"],
    "rows" => ["project", "location", "to", "cases"],
    "compare" => ["project", "location", "dataset", "store", "to", "queries"],
    _ => null,
};
string[] optional = args[0] switch
{
    "dry-run" => ["out", "mapping", "samples"],
    "compare" => ["out"],
    "rows" => ["mapping"],
    _ => [],
};
if (required is null)
{
    Console.Error.WriteLine("Unknown command.");
    Console.Error.WriteLine(Usage);
    return 2;
}

var options = new Dictionary<string, string>(StringComparer.Ordinal);
for (var i = 1; i < args.Length; i++)
{
    if (!args[i].StartsWith("--", StringComparison.Ordinal) || i + 1 >= args.Length
        || !(required.Contains(args[i][2..]) || optional.Contains(args[i][2..])) || !options.TryAdd(args[i][2..], args[i + 1]))
    {
        Console.Error.WriteLine("An option is bad or repeated. Or a value is missing.");
        Console.Error.WriteLine(Usage);
        return 2;
    }

    i++;
}

var missing = required.Where(r => !options.ContainsKey(r)).ToList();
if (missing.Count > 0)
{
    Console.Error.WriteLine("Missing: " + string.Join(", ", missing.Select(m => "--" + m)));
    Console.Error.WriteLine(Usage);
    return 2;
}

try
{
    var run = new Commands(options);
    run.Validate();
    await (args[0] switch
    {
        "create-store" => run.CreateStoreAsync(),
        "load" => run.LoadAsync(),
        "export" => run.ExportAsync(),
        "dry-run" => run.DryRunAsync(),
        "rows" => run.RowsAsync(),
        "compare" => run.CompareAsync(),
        _ => run.ColumnsAsync(),
    });
    return 0;
}
catch (CheckException e)
{
    Console.Error.WriteLine(e.Message);
    return 1;
}
catch (Exception e) when (e is HttpRequestException or TaskCanceledException or IOException)
{
    Console.Error.WriteLine("Request or file failed: " + e.GetType().Name);
    return 1;
}

internal sealed partial class Commands(Dictionary<string, string> options)
{
    private const string Healthcare = "https://healthcare.googleapis.com/v1";
    private const string BigQuery = "https://bigquery.googleapis.com/bigquery/v2";

    // Names are checked before any token or network call.
    public void Validate()
    {
        _ = Project;
        _ = Location;
        if (options.ContainsKey("dataset"))
        {
            _ = Dataset;
        }

        if (options.ContainsKey("store"))
        {
            _ = Store;
        }

        if (options.ContainsKey("to"))
        {
            _ = Target;
        }
    }

    private string Project => Checked("project", ProjectName());
    private string Location => Checked("location", LocationName());
    private string Dataset => Checked("dataset", Segment());
    private string Store => Checked("store", Segment());
    private string Target => Checked("to", BigQueryName());

    private string StorePath =>
        $"projects/{Uri.EscapeDataString(Project)}/locations/{Uri.EscapeDataString(Location)}"
        + $"/datasets/{Uri.EscapeDataString(Dataset)}/fhirStores";

    public async Task CreateStoreAsync()
    {
        var token = await Google.TokenAsync();
        var storeUrl = $"{Healthcare}/{StorePath}/{Uri.EscapeDataString(Store)}";
        var (status, existing) = await Google.TrySendAsync(token, HttpMethod.Get, storeUrl);
        using (existing)
        {
            if (status == 200)
            {
                throw new CheckException("The FHIR store already exists. Nothing was changed.");
            }

            if (status != 404)
            {
                throw new CheckException($"HTTP {status}: {Google.ErrorMessage(existing)}");
            }
        }

        var body = JsonSerializer.Serialize(new Dictionary<string, object>
        {
            ["version"] = "R4",
            ["enableUpdateCreate"] = true,
            ["disableReferentialIntegrity"] = true,
            ["validationConfig"] = new Dictionary<string, object> { ["disableFhirpathValidation"] = true },
        });
        var (createStatus, created) = await Google.TrySendAsync(
            token, HttpMethod.Post, $"{Healthcare}/{StorePath}?fhirStoreId={Uri.EscapeDataString(Store)}", body);
        using (created)
        {
            if (createStatus == 409)
            {
                throw new CheckException("The FHIR store already exists. Nothing was changed.");
            }

            if (createStatus is < 200 or >= 300)
            {
                throw new CheckException($"HTTP {createStatus}: {Google.ErrorMessage(created)}");
            }
        }

        Console.WriteLine("FHIR store created (R4).");
    }

    public async Task LoadAsync()
    {
        var file = options["bundle"];
        if (!File.Exists(file))
        {
            throw new CheckException("The bundle file was not found.");
        }

        var bundle = await File.ReadAllTextAsync(file);
        var token = await Google.TokenAsync();
        using var response = await Google.SendAsync(
            token, HttpMethod.Post, $"{Healthcare}/{StorePath}/{Uri.EscapeDataString(Store)}/fhir", bundle, "application/fhir+json");

        // Count the response entries and failures. The body itself is never printed.
        var entries = 0;
        var failed = 0;
        if (response.RootElement.TryGetProperty("entry", out var list) && list.ValueKind == JsonValueKind.Array)
        {
            foreach (var entry in list.EnumerateArray())
            {
                entries++;
                if (entry.TryGetProperty("response", out var r)
                    && r.TryGetProperty("status", out var s)
                    && s.GetString() is { } text
                    && !text.StartsWith('2'))
                {
                    failed++;
                }
            }
        }

        Console.WriteLine($"Bundle posted. {entries} response entries. {failed} not successful.");
        if (failed > 0)
        {
            throw new CheckException("Some entries failed.");
        }
    }

    public async Task ExportAsync()
    {
        var token = await Google.TokenAsync();
        var projectId = Uri.EscapeDataString(Project);
        var datasetId = Target;

        // Use the BigQuery dataset as it is when it exists. Otherwise create it in the store's location.
        var (status, found) = await Google.TrySendAsync(
            token, HttpMethod.Get, $"{BigQuery}/projects/{projectId}/datasets/{datasetId}");
        using (found)
        {
            if (status == 404)
            {
                var create = JsonSerializer.Serialize(new Dictionary<string, object>
                {
                    ["datasetReference"] = new Dictionary<string, string> { ["projectId"] = Project, ["datasetId"] = datasetId },
                    ["location"] = Location,
                });
                using var made = await Google.SendAsync(token, HttpMethod.Post, $"{BigQuery}/projects/{projectId}/datasets", create);
                Console.WriteLine("BigQuery dataset created.");
            }
            else if (status != 200)
            {
                throw new CheckException($"HTTP {status}: {Google.ErrorMessage(found)}");
            }
            else
            {
                Console.WriteLine("BigQuery dataset exists. Using it as it is.");
            }
        }

        var body = JsonSerializer.Serialize(new Dictionary<string, object>
        {
            ["bigqueryDestination"] = new Dictionary<string, object>
            {
                ["datasetUri"] = $"bq://{Project}.{datasetId}",
                ["schemaConfig"] = new Dictionary<string, object>
                {
                    ["schemaType"] = "ANALYTICS_V2",
                    ["recursiveStructureDepth"] = 2,
                },
                ["writeDisposition"] = "WRITE_EMPTY",
            },
        });
        string operation;
        using (var started = await Google.SendAsync(
            token, HttpMethod.Post, $"{Healthcare}/{StorePath}/{Uri.EscapeDataString(Store)}:export", body))
        {
            operation = started.RootElement.TryGetProperty("name", out var name) && name.GetString() is { Length: > 0 } n
                ? n
                : throw new CheckException("The export did not return an operation name.");
        }

        Console.WriteLine("Export started. Waiting for it to finish.");
        while (true)
        {
            await Task.Delay(TimeSpan.FromSeconds(10));
            using var poll = await Google.SendAsync(token, HttpMethod.Get, $"{Healthcare}/{operation}");
            if (!poll.RootElement.TryGetProperty("done", out var done) || done.ValueKind != JsonValueKind.True)
            {
                continue;
            }

            if (poll.RootElement.TryGetProperty("error", out _))
            {
                throw new CheckException("The export failed: " + Google.ErrorMessage(poll));
            }

            Console.WriteLine("Export finished.");
            return;
        }
    }

    public async Task ColumnsAsync()
    {
        var token = await Google.TokenAsync();
        var projectId = Uri.EscapeDataString(Project);
        var sql = $"SELECT table_name, field_path, data_type FROM `{Project}.{Target}`.INFORMATION_SCHEMA.COLUMN_FIELD_PATHS "
            + "ORDER BY table_name, field_path";
        var body = JsonSerializer.Serialize(new Dictionary<string, object>
        {
            ["query"] = sql,
            ["useLegacySql"] = false,
            ["location"] = Location,
            ["maxResults"] = 10000,
            ["timeoutMs"] = 60000,
        });

        var csv = new StringBuilder("table_name,field_path,data_type\n");
        var rows = 0;
        var jobId = (string?)null;
        var pageToken = (string?)null;
        var first = true;
        while (true)
        {
            JsonDocument page;
            if (first)
            {
                page = await Google.SendAsync(token, HttpMethod.Post, $"{BigQuery}/projects/{projectId}/queries", body);
                first = false;
            }
            else
            {
                var url = $"{BigQuery}/projects/{projectId}/queries/{Uri.EscapeDataString(jobId!)}"
                    + $"?location={Uri.EscapeDataString(Location)}&maxResults=10000";
                if (pageToken is not null)
                {
                    url += "&pageToken=" + Uri.EscapeDataString(pageToken);
                }

                page = await Google.SendAsync(token, HttpMethod.Get, url);
            }

            using (page)
            {
                var root = page.RootElement;
                jobId ??= root.GetProperty("jobReference").GetProperty("jobId").GetString();
                if (root.TryGetProperty("jobComplete", out var complete) && complete.ValueKind == JsonValueKind.False)
                {
                    pageToken = null;
                    await Task.Delay(TimeSpan.FromSeconds(2));
                    continue;
                }

                if (root.TryGetProperty("rows", out var list))
                {
                    foreach (var row in list.EnumerateArray())
                    {
                        var cells = row.GetProperty("f").EnumerateArray().Select(c => Csv(c.GetProperty("v").GetString())).ToArray();
                        csv.Append(string.Join(',', cells)).Append('\n');
                        rows++;
                    }
                }

                pageToken = root.TryGetProperty("pageToken", out var next) ? next.GetString() : null;
                if (pageToken is null)
                {
                    break;
                }
            }
        }

        await File.WriteAllTextAsync(options["out"], csv.ToString());
        Console.WriteLine($"{rows} columns written.");
    }

    private static string Csv(string? value)
    {
        value ??= "";
        return value.AsSpan().IndexOfAny(",\"\r\n") >= 0 ? "\"" + value.Replace("\"", "\"\"", StringComparison.Ordinal) + "\"" : value;
    }

    private string Checked(string key, Regex pattern)
    {
        var value = options[key];
        if (!pattern.IsMatch(value))
        {
            throw new CheckException($"The value of --{key} has characters that are not allowed.");
        }

        return value;
    }

    [GeneratedRegex("^[A-Za-z0-9][A-Za-z0-9:.\\-]*$")]
    private static partial Regex ProjectName();

    [GeneratedRegex("^[a-z0-9\\-]+$")]
    private static partial Regex LocationName();

    [GeneratedRegex("^[A-Za-z0-9_\\-]+$")]
    private static partial Regex Segment();

    [GeneratedRegex("^[A-Za-z0-9_]+$")]
    private static partial Regex BigQueryName();
}
