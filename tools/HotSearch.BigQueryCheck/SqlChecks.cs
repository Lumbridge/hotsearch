using System.Text;
using System.Text.Json;
using HotSearch;
using HotSearch.BigQuery;
using HotSearch.BigQueryCheck;
using HotSearch.Definitions;

internal sealed partial class Commands
{
    private const int MaxRows = 1000;

    // One query to check. Parameters is empty when the readable SQL has no values.
    private sealed record Item(string Label, string Readable, string Parameterized, IReadOnlyList<SqlParameter> Parameters);

    // Dry runs the readable and the parameterized SQL of every parameter sample and of every query of the files.
    public async Task DryRunAsync()
    {
        var translator = Translator();
        var items = new List<Item>();
        var skipped = new List<string>();
        if (options.TryGetValue("samples", out var samples) && samples is not ("yes" or "no"))
        {
            throw new CheckException("--samples takes yes or no.");
        }

        var sampled = samples is null or "yes" ? ParameterSamples(Fhir) : [];
        foreach (var query in sampled.Concat(ReadQueries(options["queries"])))
        {
            var translation = Translate(translator, query);
            if (translation.Sql is { } sql)
            {
                items.Add(new Item(query, sql.Readable, sql.Parameterized, sql.Parameters));
            }
            else
            {
                skipped.Add(query);
            }
        }

        var token = await Google.TokenAsync();
        var results = new string?[items.Count * 2];
        using var gate = new SemaphoreSlim(6);
        await Task.WhenAll(items.SelectMany((item, i) => new[] { (i * 2, false), (i * 2 + 1, true) }).Select(async slot =>
        {
            await gate.WaitAsync();
            try
            {
                var item = items[slot.Item1 / 2];
                results[slot.Item1] = await DryRunOneAsync(token, item, slot.Item2);
            }
            finally
            {
                gate.Release();
            }
        }));

        var report = new StringBuilder("query\tform\tresult\tsql\n");
        var rejected = new[] { 0, 0 };
        for (var i = 0; i < results.Length; i++)
        {
            var parameterized = i % 2 == 1;
            var item = items[i / 2];
            var error = results[i];
            report.Append(Tsv(item.Label)).Append('\t').Append(parameterized ? "parameterized" : "readable").Append('\t')
                .Append(Tsv(error ?? "accepted")).Append('\t').Append(Tsv(parameterized ? item.Parameterized : item.Readable)).Append('\n');
            if (error is not null)
            {
                rejected[parameterized ? 1 : 0]++;
                Console.WriteLine($"REJECTED ({(parameterized ? "parameterized" : "readable")}) {item.Label}");
                Console.WriteLine("  " + error);
            }
        }

        foreach (var query in skipped)
        {
            report.Append(Tsv(query)).Append("\t-\tno SQL\t\n");
        }

        if (options.TryGetValue("out", out var path))
        {
            await File.WriteAllTextAsync(path, report.ToString());
        }

        Console.WriteLine(
            $"{items.Count} queries with SQL. {skipped.Count} with no SQL (not sent). "
            + $"Readable: {items.Count - rejected[0]} accepted and {rejected[0]} rejected. "
            + $"Parameterized: {items.Count - rejected[1]} accepted and {rejected[1]} rejected.");
        if (rejected[0] + rejected[1] > 0)
        {
            throw new CheckException("BigQuery rejected some SQL.");
        }
    }

    // Returns null when BigQuery accepts the SQL. Else the error.
    private async Task<string?> DryRunOneAsync(string token, Item item, bool parameterized)
    {
        var body = QueryBody(parameterized ? item.Parameterized : item.Readable, parameterized ? item.Parameters : [], true);
        var (status, document) = await Google.TrySendAsync(
            token, HttpMethod.Post, $"{BigQuery}/projects/{Uri.EscapeDataString(Project)}/queries", body);
        using (document)
        {
            return status is >= 200 and < 300 ? null : $"HTTP {status}: {Google.ErrorMessage(document)}";
        }
    }

    // Runs the readable SQL of each case and compares its rows with the expected rows.
    public async Task RowsAsync()
    {
        if (!File.Exists(options["cases"]))
        {
            throw new CheckException("The cases file was not found.");
        }

        var cases = Cases.Parse(File.ReadLines(options["cases"]));
        if (cases.Count == 0)
        {
            throw new CheckException("The cases file has no cases: " + options["cases"]);
        }

        var translator = Translator();
        var token = await Google.TokenAsync();
        int same = 0, different = 0;
        foreach (var rowCase in cases)
        {
            string result;
            var details = "";
            try
            {
                var sql = Translate(translator, rowCase.English).Sql
                    ?? throw new CheckException("The sentence has no SQL.");
                var actual = await SqlTableAsync(token, sql.Readable);
                var equal = Cases.Same(rowCase.Rows, actual);
                result = equal ? "same" : "different";
                if (!equal)
                {
                    details = $"expected [{Cases.Show(rowCase.Rows)}]; got [{Cases.Show(actual)}]";
                }
            }
            catch (Exception e) when (e is CheckException or JsonException or HttpRequestException or TaskCanceledException)
            {
                result = "different";
                details = e is CheckException ? e.Message : "Request failed: " + e.GetType().Name;
            }

            if (result == "same")
            {
                same++;
            }
            else
            {
                different++;
            }

            Console.WriteLine($"{result,-9} {rowCase.English}  {details}");
        }

        Console.WriteLine($"{same} same. {different} different.");
        if (different > 0)
        {
            throw new CheckException("Some cases gave other rows.");
        }
    }

    // Runs the SQL. Every row, every cell as text. A null cell is null.
    private async Task<List<string?[]>> SqlTableAsync(string token, string sql)
    {
        var projectId = Uri.EscapeDataString(Project);
        var result = new List<string?[]>();
        string? jobId = null;
        string? pageToken = null;
        var first = true;
        while (true)
        {
            JsonDocument page;
            if (first)
            {
                page = await Google.SendAsync(token, HttpMethod.Post, $"{BigQuery}/projects/{projectId}/queries", QueryBody(sql, [], false));
                first = false;
            }
            else
            {
                var url = $"{BigQuery}/projects/{projectId}/queries/{Uri.EscapeDataString(jobId!)}"
                    + $"?location={Uri.EscapeDataString(Location)}&maxResults={MaxRows}";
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

                if (root.TryGetProperty("rows", out var rows))
                {
                    result.AddRange(rows.EnumerateArray().Select(r => r.GetProperty("f").EnumerateArray()
                        .Select(c => c.GetProperty("v").ValueKind == JsonValueKind.Null ? null : c.GetProperty("v").GetString()).ToArray()));
                }

                pageToken = root.TryGetProperty("pageToken", out var next) ? next.GetString() : null;
                if (pageToken is null)
                {
                    return result;
                }
            }
        }
    }

    public async Task CompareAsync()
    {
        var translator = Translator();
        var token = await Google.TokenAsync();
        var report = new StringBuilder("query\tresult\tdetails\tsql\n");
        int same = 0, different = 0, other = 0;
        foreach (var query in ReadQueries(options["queries"]))
        {
            string result;
            string details = "";
            string sqlText = "";
            try
            {
                var translation = translator.TranslateQuery(query);
                if (translation.Sql is not { } sql)
                {
                    result = "NO SQL";
                    details = string.Join(" ", translation.Messages.Where(m => m.Severity == Severity.Error).Select(m => m.Code));
                    other++;
                }
                else
                {
                    sqlText = sql.Readable;
                    var count = query.Contains("_summary=count", StringComparison.Ordinal);
                    var sorted = query.Contains("_sort=", StringComparison.Ordinal);
                    var fhir = await FhirSearchAsync(token, query, count);
                    var bq = await SqlRowsAsync(token, sql.Readable, count);
                    if (count)
                    {
                        result = fhir[0] == bq[0] ? "same" : "DIFFERENT";
                        details = $"fhir total {fhir[0]}; sql total {bq[0]}";
                    }
                    else
                    {
                        var onlyFhir = Remove(fhir, bq);
                        var onlySql = Remove(bq, fhir);
                        var orderOk = !sorted || onlyFhir.Count + onlySql.Count > 0 || fhir.SequenceEqual(bq);
                        result = onlyFhir.Count + onlySql.Count == 0 && orderOk ? "same" : "DIFFERENT";
                        details = $"{fhir.Count} ids";
                        if (onlyFhir.Count + onlySql.Count > 0)
                        {
                            details = $"only in FHIR [{string.Join(", ", onlyFhir)}]; only in SQL [{string.Join(", ", onlySql)}]";
                        }
                        else if (!orderOk)
                        {
                            details = $"same ids but order differs: FHIR [{string.Join(", ", fhir)}]; SQL [{string.Join(", ", bq)}]";
                        }
                    }

                    if (result == "same")
                    {
                        same++;
                    }
                    else
                    {
                        different++;
                    }
                }
            }
            catch (CheckException e)
            {
                result = "ERROR";
                details = e.Message;
                other++;
            }

            Console.WriteLine($"{result,-9} {query}  {details}");
            report.Append(Tsv(query)).Append('\t').Append(result).Append('\t').Append(Tsv(details)).Append('\t').Append(Tsv(sqlText)).Append('\n');
        }

        if (options.TryGetValue("out", out var path))
        {
            await File.WriteAllTextAsync(path, report.ToString());
        }

        Console.WriteLine($"{same} same. {different} different. {other} with no SQL or an error.");
    }

    // The ids that are in first and not in second. Each id counts as often as it occurs.
    private static List<string> Remove(List<string> first, List<string> second)
    {
        var rest = new List<string>(second);
        var only = new List<string>();
        foreach (var id in first)
        {
            if (!rest.Remove(id))
            {
                only.Add(id);
            }
        }

        return only;
    }

    // One FHIR search. A count query gives the total as the only item. With _count only the first page is read.
    // Google's store has no compartment search by path. Patient/id/Type is searched once for each parameter that puts
    // the type in the Patient compartment: Type?code=Patient/id. The ids are joined. This is what the SQL of a
    // compartment writes. A count of a compartment is the number of distinct ids. With _count each search reads its
    // first page only.
    private async Task<List<string>> FhirSearchAsync(string token, string query, bool count)
    {
        var split = query.IndexOf('?', StringComparison.Ordinal);
        var path = split < 0 ? query : query[..split];
        var pairs = split < 0 ? [] : query[(split + 1)..].Split('&', StringSplitOptions.RemoveEmptyEntries);
        var parts = path.Split('/');
        if (parts.Length == 1)
        {
            return await FhirSearchAsync(token, path, pairs, count, query.Contains("_count=", StringComparison.Ordinal));
        }

        if (parts.Length != 3 || parts[0] != "Patient")
        {
            throw new CheckException("This tool cannot search that compartment on the store.");
        }

        var codes = CompartmentCodes(parts[0], parts[2]);
        if (codes.Count == 0)
        {
            throw new CheckException("The type is not in that compartment.");
        }

        var rest = pairs.Where(p => p != "_summary=count").ToArray();
        var firstPageOnly = query.Contains("_count=", StringComparison.Ordinal);
        var ids = new List<string>();
        foreach (var code in codes)
        {
            var own = code == "{def}" ? "_id=" + parts[1] : code + "=" + parts[0] + "/" + parts[1];
            foreach (var id in await FhirSearchAsync(token, parts[2], [own, .. rest], false, firstPageOnly))
            {
                if (!ids.Contains(id))
                {
                    ids.Add(id);
                }
            }
        }

        return count ? [ids.Count.ToString(System.Globalization.CultureInfo.InvariantCulture)] : ids;
    }

    // The parameters that put a type in a compartment, from the layout file of the library (embedded in this tool).
    private static List<string> CompartmentCodes(string compartment, string type)
    {
        using var stream = typeof(Commands).Assembly.GetManifestResourceStream("r4-layout.json")
            ?? throw new CheckException("The layout file is missing from the tool.");
        using var layout = JsonDocument.Parse(stream);
        return layout.RootElement.GetProperty("compartments").TryGetProperty(compartment, out var members)
            && members.TryGetProperty(type, out var codes)
            ? [.. codes.EnumerateArray().Select(c => c.GetString()!)]
            : [];
    }

    private async Task<List<string>> FhirSearchAsync(string token, string path, string[] pairs, bool count, bool firstPageOnly)
    {
        // Google's store does not support _summary=count. A page of one with an accurate total gives the same number.
        if (count)
        {
            pairs = [.. pairs.Where(p => p != "_summary=count"), "_total=accurate", "_count=1"];
        }

        var encoded = string.Join('&', pairs.Select(p =>
        {
            var eq = p.IndexOf('=', StringComparison.Ordinal);
            return eq < 0 ? Uri.EscapeDataString(p) : Uri.EscapeDataString(p[..eq]) + "=" + Uri.EscapeDataString(p[(eq + 1)..]);
        }));
        var url = $"{Healthcare}/{StorePath}/{Uri.EscapeDataString(Store)}/fhir/{path}" + (encoded.Length > 0 ? "?" + encoded : "");
        firstPageOnly |= count;
        var ids = new List<string>();
        while (url is not null)
        {
            using var page = await Google.SendAsync(token, HttpMethod.Get, url);
            var root = page.RootElement;
            if (count)
            {
                return [root.TryGetProperty("total", out var total) ? total.GetRawText() : "none"];
            }

            if (root.TryGetProperty("entry", out var entries))
            {
                ids.AddRange(entries.EnumerateArray()
                    .Where(e => e.TryGetProperty("search", out var s) && s.TryGetProperty("mode", out var m) ? m.GetString() == "match" : true)
                    .Select(e => e.GetProperty("resource").GetProperty("id").GetString()!));
            }

            url = null;
            if (!firstPageOnly && root.TryGetProperty("link", out var links))
            {
                foreach (var link in links.EnumerateArray())
                {
                    if (link.GetProperty("relation").GetString() == "next")
                    {
                        url = link.GetProperty("url").GetString();
                    }
                }
            }
        }

        return ids;
    }

    // Runs the SQL. A count query gives the count as the only item. Else the id column of every row.
    private async Task<List<string>> SqlRowsAsync(string token, string sql, bool count)
    {
        var projectId = Uri.EscapeDataString(Project);
        var wanted = count ? "count" : "id";
        var result = new List<string>();
        string? jobId = null;
        string? pageToken = null;
        var first = true;
        var column = -1;
        while (true)
        {
            JsonDocument page;
            if (first)
            {
                page = await Google.SendAsync(token, HttpMethod.Post, $"{BigQuery}/projects/{projectId}/queries", QueryBody(sql, [], false));
                first = false;
            }
            else
            {
                var url = $"{BigQuery}/projects/{projectId}/queries/{Uri.EscapeDataString(jobId!)}"
                    + $"?location={Uri.EscapeDataString(Location)}&maxResults={MaxRows}";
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

                if (column < 0)
                {
                    var names = root.GetProperty("schema").GetProperty("fields").EnumerateArray().Select(f => f.GetProperty("name").GetString()).ToList();
                    column = names.IndexOf(wanted);
                    if (column < 0)
                    {
                        throw new CheckException("The SQL has no column named " + wanted + ".");
                    }
                }

                if (root.TryGetProperty("rows", out var rows))
                {
                    result.AddRange(rows.EnumerateArray().Select(r => r.GetProperty("f")[column].GetProperty("v").GetString() ?? "null"));
                }

                pageToken = root.TryGetProperty("pageToken", out var next) ? next.GetString() : null;
                if (pageToken is null)
                {
                    return result;
                }
            }
        }
    }

    private string QueryBody(string sql, IReadOnlyList<SqlParameter> parameters, bool dryRun)
    {
        var body = new Dictionary<string, object>
        {
            ["query"] = sql,
            ["useLegacySql"] = false,
            ["location"] = Location,
        };
        if (dryRun)
        {
            body["dryRun"] = true;
        }
        else
        {
            body["maxResults"] = MaxRows;
            body["timeoutMs"] = 60000;
        }

        if (parameters.Count > 0)
        {
            body["parameterMode"] = "NAMED";
            body["queryParameters"] = parameters.Select(p => new Dictionary<string, object>
            {
                ["name"] = p.Name,
                ["parameterType"] = new Dictionary<string, string> { ["type"] = p.Type },
                ["parameterValue"] = new Dictionary<string, string> { ["value"] = p.Value },
            }).ToList();
        }

        return JsonSerializer.Serialize(body);
    }

    // The options carry the column mappings of the --mapping file when there is one.
    private BigQueryTranslator Translator()
    {
        var mappings = options.TryGetValue("mapping", out var file)
            ? File.Exists(file) ? ColumnMappings.Parse(File.ReadAllText(file)) : throw new CheckException("The mapping file was not found.")
            : null;
        if (options.TryGetValue("stream", out var stream) && stream is not ("yes" or "no"))
        {
            throw new CheckException("--stream takes yes or no.");
        }

        var source = stream == "yes" ? BigQuerySource.Stream : BigQuerySource.Export;
        return new(Fhir, new BigQueryOptions { Dataset = $"{Project}.{Target}", Mappings = mappings, Source = source });
    }

    // A line is a FHIR query or English. QueryLook tells which.
    private static BigQueryTranslation Translate(BigQueryTranslator translator, string line) =>
        QueryLook.IsQuery(line) ? translator.TranslateQuery(line) : translator.Translate(line);

    private static IEnumerable<string> ReadQueries(string files) =>
        files.Split(',', StringSplitOptions.RemoveEmptyEntries).SelectMany(file =>
            File.Exists(file)
                ? File.ReadLines(file).Select(l => l.Trim()).Where(l => l.Length > 0 && !l.StartsWith('#'))
                : throw new CheckException("A queries file was not found."));

    // The version that --fhir names. R4 when it is left out.
    private FhirVersion Fhir => options.GetValueOrDefault("fhir", "r4") switch
    {
        "stu3" => FhirVersion.Stu3,
        "r4" => FhirVersion.R4,
        "r5" => FhirVersion.R5,
        _ => throw new CheckException("The value of --fhir must be stu3, r4 or r5."),
    };

    // One criterion for every search parameter of every resource type of the version, as a FHIR query.
    private static IEnumerable<string> ParameterSamples(FhirVersion version)
    {
        var definitions = FhirDefinitions.For(version);
        foreach (var type in definitions.ResourceTypes)
        {
            foreach (var parameter in definitions.ParametersFor(type))
            {
                yield return $"{type}?{parameter.Code}={SampleValue(definitions, parameter)}";
            }
        }
    }

    // A value that the type of the parameter accepts.
    private static string SampleValue(FhirDefinitions definitions, ParameterDefinition parameter)
    {
        switch (parameter.Type)
        {
            case ParameterType.Token:
                string[] coded = ["CodeableConcept", "Coding", "Identifier", "ContactPoint"];
                var types = parameter.ElementTypes;
                return types.Count == 0 || types.All(coded.Contains)
                    ? "http://snomed.info/sct|271649006"
                    : types.Contains("boolean") ? "true" : "x";
            case ParameterType.Date:
                return "2024-01-01";
            case ParameterType.Number:
                return "5";
            case ParameterType.Quantity:
                return "5||mg";
            case ParameterType.Reference:
                var isReference = parameter.ElementTypes.Contains("Reference") || parameter.ElementTypes.Contains("Resource");
                if (parameter.Targets.Count > 0)
                {
                    return isReference
                        ? (parameter.Targets.Contains("Patient") ? "Patient" : parameter.Targets[0]) + "/1"
                        : "http://example.org/" + parameter.Targets[0];
                }

                return isReference ? "Patient/1" : "http://example.org/x";
            case ParameterType.String:
                return "smith";
            case ParameterType.Uri:
                return "http://example.org";
            case ParameterType.Composite:
                return string.Join('$', parameter.Components.Select(c =>
                    definitions.Find(parameter.Resource, c.Code) is { } part
                        ? SampleValue(definitions, part)
                        : "http://snomed.info/sct|271649006"));
            default:
                return "x";
        }
    }

    private static string Tsv(string value) => value.Replace('\t', ' ').Replace('\r', ' ').Replace('\n', ' ');
}
