using System.Text.Json;
using HotSearch.DataGen;

// Downloads the official definitions of each version into memory and writes one data file for each. For R4 it also
// writes Google's BigQuery layout to src/HotSearch.BigQuery/Data/r4.json.
// Usage: dotnet run --project tools/HotSearch.DataGen -- --out src/HotSearch/Definitions/Data

if (args.Length == 2 && args[0] == "--minimal-bundle")
{
    // Writes one resource of each concrete R4 type with only its required elements. Nothing else is written.
    using var r4Sources = new Sources();
    Console.WriteLine("R4: downloading");
    using var r4Data = await r4Sources.LoadAsync("R4");
    var r4Structures = new StructureIndex(r4Data.ProfilesResources.RootElement, r4Data.ProfilesTypes.RootElement);
    var written = MinimalBundleWriter.Write(r4Structures, new ValueSetIndex(r4Data.ValueSets.RootElement), args[1]);
    Console.WriteLine($"R4: {written} resources written to {args[1]}");
    return 0;
}

if (args.Length != 2 || args[0] != "--out")
{
    Console.Error.WriteLine("Usage: HotSearch.DataGen --out <directory>");
    Console.Error.WriteLine("       HotSearch.DataGen --minimal-bundle <file>");
    return 2;
}

var outDirectory = args[1];
Directory.CreateDirectory(outDirectory);
using var sources = new Sources();
foreach (var (version, file) in new[] { ("STU3", "stu3"), ("R4", "r4"), ("R5", "r5") })
{
    Console.WriteLine($"{version}: downloading");
    using var data = await sources.LoadAsync(version);

    var structures = new StructureIndex(data.ProfilesResources.RootElement, data.ProfilesTypes.RootElement);
    var resources = structures.Resources.OrderBy(r => r.Name, StringComparer.Ordinal).ToList();
    var concrete = resources.Where(r => !r.IsAbstract).Select(r => r.Name).ToList();

    if (version == "R4")
    {
        ParameterBuilder.CheckComparators(data.SearchParameters.RootElement);
    }

    var builder = new ParameterBuilder(structures, new ValueSetIndex(data.ValueSets.RootElement), concrete);
    var parameters = builder.Build(data.SearchParameters.RootElement);

    var generatedResources = resources.Select(r => new GeneratedResource(
        r.Name,
        r.Base is { } b && structures.Get(b) is { IsResource: true } ? b : null,
        r.IsAbstract,
        r.IsAbstract ? [] : RootElements(r)));
    var compartments = data.Compartments
        .Select(c => Compartment(c.RootElement))
        .OrderBy(c => c.Name, StringComparer.Ordinal)
        .ToList();

    DataFileWriter.Write(Path.Combine(outDirectory, file + ".json"), version, generatedResources, compartments, parameters);
    Console.WriteLine($"{version}: {concrete.Count} resource types, {parameters.Count} parameters, "
        + $"{builder.Unresolved.Count} expression parts not resolved");
    foreach (var part in builder.Unresolved)
    {
        Console.WriteLine("  not resolved: " + part);
    }

    if (version == "R4")
    {
        WriteLayout(structures, data, outDirectory);
    }
}

return 0;

// Writes Google's BigQuery layout into HotSearch.BigQuery, in the repository that holds the output directory.
static void WriteLayout(StructureIndex structures, SourceData data, string outDirectory)
{
    var root = new DirectoryInfo(Path.GetFullPath(outDirectory));
    while (root is not null && !File.Exists(Path.Combine(root.FullName, "HotSearch.slnx")))
    {
        root = root.Parent;
    }

    if (root is null)
    {
        Console.WriteLine("R4: no layout written, because the output directory is not in the repository");
        return;
    }

    var layout = new BigQueryLayoutWriter(structures);
    var path = Path.Combine(root.FullName, "src", "HotSearch.BigQuery", "Data", "r4.json");
    layout.Write(path, "R4", data.SearchParameters.RootElement, data.Compartments.Select(c => c.RootElement));
    Console.WriteLine($"R4: BigQuery layout written, {layout.Unresolved.Count} parameters have no columns");
    foreach (var parameter in layout.Unresolved)
    {
        Console.WriteLine("  no columns: " + parameter);
    }

    foreach (var component in layout.UnresolvedComponents)
    {
        Console.WriteLine("  no columns for a component: " + component);
    }

    foreach (var note in layout.Notes)
    {
        Console.WriteLine("  note: " + note);
    }
}

static List<string> RootElements(StructureInfo resource) =>
    resource.Elements.Keys
        .Where(path => path.Count(c => c == '.') == 1)
        .Select(path => path[(path.IndexOf('.', StringComparison.Ordinal) + 1)..].Replace("[x]", "", StringComparison.Ordinal))
        .Distinct()
        .Order(StringComparer.Ordinal)
        .ToList();

static GeneratedCompartment Compartment(JsonElement definition) => new(
    Json.String(definition, "code")!,
    definition.GetProperty("resource").EnumerateArray()
        .Where(r => Json.Strings(r, "param").Any())
        .Select(r => Json.String(r, "code")!)
        .Order(StringComparer.Ordinal)
        .ToList());
