using System.Net.Http.Headers;
using System.Text.Json;

namespace HotSearch.DataGen;

/// <summary>The official files of one version, parsed in memory.</summary>
internal sealed class SourceData(
    JsonDocument searchParameters,
    JsonDocument profilesResources,
    JsonDocument profilesTypes,
    JsonDocument valueSets,
    IReadOnlyList<JsonDocument> compartments) : IDisposable
{
    public JsonDocument SearchParameters { get; } = searchParameters;
    public JsonDocument ProfilesResources { get; } = profilesResources;
    public JsonDocument ProfilesTypes { get; } = profilesTypes;
    public JsonDocument ValueSets { get; } = valueSets;
    public IReadOnlyList<JsonDocument> Compartments { get; } = compartments;

    public void Dispose()
    {
        SearchParameters.Dispose();
        ProfilesResources.Dispose();
        ProfilesTypes.Dispose();
        ValueSets.Dispose();
        foreach (var c in Compartments)
        {
            c.Dispose();
        }
    }
}

/// <summary>Downloads the official files from hl7.org. Nothing is written to disk.</summary>
internal sealed class Sources : IDisposable
{
    private static readonly string[] CompartmentNames = ["patient", "encounter", "practitioner", "relatedperson", "device"];
    private readonly HttpClient _http;

    public Sources()
    {
        _http = new HttpClient { BaseAddress = new Uri("https://hl7.org/fhir/"), Timeout = TimeSpan.FromMinutes(10) };
        _http.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue("hotsearch-datagen", "1.0"));
    }

    public async Task<SourceData> LoadAsync(string version)
    {
        var searchParameters = GetAsync(version, "search-parameters.json");
        var profilesResources = GetAsync(version, "profiles-resources.json");
        var profilesTypes = GetAsync(version, "profiles-types.json");
        var valueSets = GetAsync(version, "valuesets.json");
        var compartments = CompartmentNames.Select(n => GetAsync(version, $"compartmentdefinition-{n}.json")).ToList();
        return new SourceData(
            await searchParameters.ConfigureAwait(false),
            await profilesResources.ConfigureAwait(false),
            await profilesTypes.ConfigureAwait(false),
            await valueSets.ConfigureAwait(false),
            await Task.WhenAll(compartments).ConfigureAwait(false));
    }

    public void Dispose() => _http.Dispose();

    private async Task<JsonDocument> GetAsync(string version, string file)
    {
        using var response = await _http.GetAsync(new Uri($"{version}/{file}", UriKind.Relative), HttpCompletionOption.ResponseHeadersRead)
            .ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
        using var stream = await response.Content.ReadAsStreamAsync().ConfigureAwait(false);
        return await JsonDocument.ParseAsync(stream).ConfigureAwait(false);
    }
}
