using System.Text.Json;
using HotSearch.DataGen;

// Downloads the official definitions of each version into memory and writes one data file for each. It also writes
// Google's BigQuery layout of each version to src/HotSearch.BigQuery/Data.
// Usage: dotnet run --project tools/HotSearch.DataGen -- --out src/HotSearch/Definitions/Data

var versions = new Dictionary<string, (string Version, string File)>(StringComparer.Ordinal)
{
    ["stu3"] = ("STU3", "stu3"),
    ["r4"] = ("R4", "r4"),
    ["r5"] = ("R5", "r5"),
};

if (args.Length is 2 or 4 && args[0] == "--minimal-bundle")
{
    // Writes one resource of each concrete type of a version with only its required elements. R4 when no version is
    // given. Nothing else is written.
    if (args.Length == 4 && (args[2] != "--fhir" || !versions.ContainsKey(args[3])))
    {
        return Usage();
    }

    var (bundleVersion, _) = versions[args.Length == 4 ? args[3] : "r4"];
    using var bundleSources = new Sources();
    Console.WriteLine($"{bundleVersion}: downloading");
    using var bundleData = await bundleSources.LoadAsync(bundleVersion);
    var bundleStructures = new StructureIndex(bundleData.ProfilesResources.RootElement, bundleData.ProfilesTypes.RootElement);
    var written = MinimalBundleWriter.Write(bundleStructures, new ValueSetIndex(bundleData.ValueSets.RootElement), args[1]);
    Console.WriteLine($"{bundleVersion}: {written} resources written to {args[1]}");
    return 0;
}

if (args.Length != 2 || args[0] != "--out")
{
    return Usage();
}

var outDirectory = args[1];
Directory.CreateDirectory(outDirectory);
using var sources = new Sources();
foreach (var (version, file) in versions.Values)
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

    WriteLayout(version, file, structures, data, outDirectory);
}

return 0;

static int Usage()
{
    Console.Error.WriteLine("Usage: HotSearch.DataGen --out <directory>");
    Console.Error.WriteLine("       HotSearch.DataGen --minimal-bundle <file> [--fhir stu3|r4|r5]");
    return 2;
}

// Writes Google's BigQuery layout into HotSearch.BigQuery, in the repository that holds the output directory.
static void WriteLayout(string version, string file, StructureIndex structures, SourceData data, string outDirectory)
{
    var root = new DirectoryInfo(Path.GetFullPath(outDirectory));
    while (root is not null && !File.Exists(Path.Combine(root.FullName, "HotSearch.slnx")))
    {
        root = root.Parent;
    }

    if (root is null)
    {
        Console.WriteLine($"{version}: no layout written. The output directory is not in the repository.");
        return;
    }

    var layout = new BigQueryLayoutWriter(structures, version);
    var path = Path.Combine(root.FullName, "src", "HotSearch.BigQuery", "Data", file + ".json");
    layout.Write(path, version, data.SearchParameters.RootElement, data.Compartments.Select(c => c.RootElement));
    Console.WriteLine($"{version}: BigQuery layout written. {layout.Unresolved.Count} parameters have no columns.");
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
