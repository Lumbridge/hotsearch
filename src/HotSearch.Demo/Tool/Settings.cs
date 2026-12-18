using Microsoft.JSInterop;

namespace HotSearch.Demo.Tool;

/// <summary>
/// What the tool keeps in this browser: the version, the form, the Google choice, the server's address and its capability
/// statement. The SQL setup is kept too: the dataset, the column mappings and the column list. Never a text.
/// </summary>
public sealed class Settings(IJSRuntime js)
{
    /// <summary>The FHIR version.</summary>
    public const string Version = "hotsearch.version";

    /// <summary>The form of the query.</summary>
    public const string Form = "hotsearch.form";

    /// <summary>"true" to show the SQL after the FHIR query or the English.</summary>
    public const string Both = "hotsearch.both";

    /// <summary>"true" to check against Google Cloud Healthcare.</summary>
    public const string Google = "hotsearch.google";

    /// <summary>The server's address.</summary>
    public const string Address = "hotsearch.address";

    /// <summary>The server's capability statement.</summary>
    public const string Statement = "hotsearch.statement";

    /// <summary>The BigQuery dataset of the SQL.</summary>
    public const string Dataset = "hotsearch.dataset";

    /// <summary>"true" to read the views of a stream.</summary>
    public const string Stream = "hotsearch.stream";

    /// <summary>The JSON of the column mappings of the SQL.</summary>
    public const string Mappings = "hotsearch.mappings";

    /// <summary>The column list of the dataset.</summary>
    public const string Columns = "hotsearch.columns";

    /// <summary>A kept value or null.</summary>
    public ValueTask<string?> GetAsync(string key) => js.InvokeAsync<string?>("hotsearch.kept", key);

    /// <summary>
    /// Keeps a value or forgets it when it is null. False when the browser refuses, as when it is full.
    /// </summary>
    public ValueTask<bool> SetAsync(string key, string? value) => js.InvokeAsync<bool>("hotsearch.keep", key, value);
}
