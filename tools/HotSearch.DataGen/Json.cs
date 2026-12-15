using System.Text.Json;

namespace HotSearch.DataGen;

internal static class Json
{
    public static string? String(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    public static IEnumerable<string> Strings(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Array
            ? v.EnumerateArray().Select(x => x.GetString()!)
            : [];

    /// <summary>The resources of a Bundle that have the given resourceType.</summary>
    public static IEnumerable<JsonElement> Resources(JsonElement bundle, string resourceType)
    {
        foreach (var entry in bundle.GetProperty("entry").EnumerateArray())
        {
            if (entry.TryGetProperty("resource", out var r) && String(r, "resourceType") == resourceType)
            {
                yield return r;
            }
        }
    }
}
