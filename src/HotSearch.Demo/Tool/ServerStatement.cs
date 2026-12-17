using System.Text.Json;
using HotSearch.Servers;

namespace HotSearch.Demo.Tool;

/// <summary>
/// A server's capability statement: what the page shows of it and the profile that the library checks a search against.
/// </summary>
public sealed class ServerStatement
{
    // Null when the statement does not list resource types. A type's set is null when it does not list its parameters.
    private readonly Dictionary<string, HashSet<string>?>? _resources;
    private readonly HashSet<string> _common;

    private ServerStatement(
        ServerProfile profile, string name, string? fhirVersion, Dictionary<string, HashSet<string>?>? resources, HashSet<string> common)
    {
        Profile = profile;
        Name = name;
        FhirVersion = fhirVersion;
        _resources = resources;
        _common = common;
    }

    /// <summary>The profile, for <see cref="Workbench.Server"/>.</summary>
    public ServerProfile Profile { get; }

    /// <summary>The name of the server's software or of the statement. Otherwise "your server".</summary>
    public string Name { get; }

    /// <summary>The statement's <c>fhirVersion</c>, as it is written. Null when it has none.</summary>
    public string? FhirVersion { get; }

    /// <summary>Reads a statement, the JSON of a server's <c>metadata</c>.</summary>
    /// <exception cref="ArgumentException">
    /// The text is not a statement. The message is only why, for the page to show. It does not contain the text.
    /// </exception>
    public static ServerStatement Read(string json)
    {
        // The library checks the text first so that what follows can read it without checks.
        ServerProfile profile;
        try
        {
            profile = ServerProfile.FromCapabilityStatement(json);
        }
        catch (ArgumentException e) when (e.ParamName is not null)
        {
            throw new ArgumentException(Reason(e));
        }

        using var document = JsonDocument.Parse(json);
        var root = document.RootElement;
        var rest = root.GetProperty("rest").EnumerateArray()
            .First(r => r.ValueKind == JsonValueKind.Object && String(r, "mode") == "server");

        Dictionary<string, HashSet<string>?>? resources = null;
        if (rest.TryGetProperty("resource", out var list) && list.ValueKind == JsonValueKind.Array)
        {
            resources = new(StringComparer.Ordinal);
            foreach (var resource in list.EnumerateArray().Where(r => r.ValueKind == JsonValueKind.Object))
            {
                if (String(resource, "type") is { } type)
                {
                    resources.TryAdd(type, Names(resource));
                }
            }
        }

        var name = Child(root, "software", "name") ?? Shown(root, "name") ?? Shown(root, "title")
            ?? Child(root, "implementation", "description") ?? "your server";
        return new ServerStatement(profile, name, Shown(root, "fhirVersion"), resources, Names(rest) ?? []);
    }

    /// <summary>
    /// True when the statement lists the parameter for the type or for every type. False when it lists the type's
    /// parameters without it or lists resource types without this one. Null when it does not say.
    /// </summary>
    public bool? Supports(string resourceType, string code)
    {
        ArgumentNullException.ThrowIfNull(resourceType);
        ArgumentNullException.ThrowIfNull(code);
        if (_resources is not null && !_resources.ContainsKey(resourceType))
        {
            return false;
        }

        if (_common.Contains(code))
        {
            return true;
        }

        return _resources?.GetValueOrDefault(resourceType) is { } names ? names.Contains(code) : null;
    }

    // The message of an exception with a parameter name ends with that name: "(Parameter 'json')". In a trimmed browser
    // build it ends with "Arg_ParamName_Name, json". The reason is the sentence before it.
    private static string Reason(ArgumentException e)
    {
        var text = e.Message;
        var at = text.LastIndexOf(e.ParamName!, StringComparison.Ordinal);
        var end = at > 0 ? text.LastIndexOf('.', at - 1) : -1;
        return end > 0 ? text[..(end + 1)] : text;
    }

    // As it is written, as the library reads the statement. That way both read the same entries.
    private static string? String(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    // For the page: without the spaces around it. Null when that leaves nothing.
    private static string? Shown(JsonElement e, string name) =>
        String(e, name)?.Trim() is { Length: > 0 } text ? text : null;

    private static string? Child(JsonElement e, string name, string child) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Object ? Shown(v, child) : null;

    private static HashSet<string>? Names(JsonElement e) =>
        e.TryGetProperty("searchParam", out var v) && v.ValueKind == JsonValueKind.Array
            ? new HashSet<string>(
                v.EnumerateArray().Where(x => x.ValueKind == JsonValueKind.Object).Select(x => String(x, "name")).OfType<string>(),
                StringComparer.Ordinal)
            : null;
}
