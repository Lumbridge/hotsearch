using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;

namespace HotSearch.DataGen;

internal sealed record GeneratedResource(string Name, string? Base, bool IsAbstract, IReadOnlyList<string> Elements);

internal sealed record GeneratedCompartment(string Name, IReadOnlyList<string> Members);

/// <summary>
/// Writes one version's data file: compact JSON with one resource, compartment or parameter on each line,
/// UTF-8 without a byte order mark, LF line ends.
/// </summary>
internal static class DataFileWriter
{
    private static readonly JsonWriterOptions LineOptions = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    public static void Write(string path, string version, IEnumerable<GeneratedResource> resources,
        IEnumerable<GeneratedCompartment> compartments, IEnumerable<GeneratedParameter> parameters)
    {
        var text = new StringBuilder();
        text.Append("{\n\"version\": ").Append(Line(w => w.WriteStringValue(version))).Append(",\n");
        AppendArray(text, "resources", resources.Select(r => Line(w => WriteResource(w, r))));
        text.Append(",\n");
        AppendArray(text, "compartments", compartments.Select(c => Line(w => WriteCompartment(w, c))));
        text.Append(",\n");
        AppendArray(text, "parameters", parameters.Select(p => Line(w => WriteParameter(w, p))));
        text.Append("\n}\n");
        File.WriteAllText(path, text.ToString(), new UTF8Encoding(false));
    }

    private static void AppendArray(StringBuilder text, string name, IEnumerable<string> lines) =>
        text.Append('"').Append(name).Append("\": [\n").AppendJoin(",\n", lines).Append("\n]");

    private static string Line(Action<Utf8JsonWriter> write)
    {
        using var stream = new MemoryStream();
        using (var writer = new Utf8JsonWriter(stream, LineOptions))
        {
            write(writer);
        }

        return Encoding.UTF8.GetString(stream.ToArray());
    }

    private static void WriteResource(Utf8JsonWriter w, GeneratedResource r)
    {
        w.WriteStartObject();
        w.WriteString("name", r.Name);
        if (r.Base is not null)
        {
            w.WriteString("base", r.Base);
        }

        if (r.IsAbstract)
        {
            w.WriteBoolean("abstract", true);
        }

        WriteList(w, "elements", r.Elements);
        w.WriteEndObject();
    }

    private static void WriteCompartment(Utf8JsonWriter w, GeneratedCompartment c)
    {
        w.WriteStartObject();
        w.WriteString("name", c.Name);
        WriteList(w, "members", c.Members);
        w.WriteEndObject();
    }

    private static void WriteParameter(Utf8JsonWriter w, GeneratedParameter p)
    {
        w.WriteStartObject();
        w.WriteString("resource", p.Resource);
        w.WriteString("code", p.Code);
        w.WriteString("type", p.Type);
        if (p.Expression is not null)
        {
            w.WriteString("expression", p.Expression);
        }

        if (p.Repeats)
        {
            w.WriteBoolean("repeats", true);
        }

        if (p.AnyTarget)
        {
            w.WriteBoolean("anyTarget", true);
        }

        WriteList(w, "elementTypes", p.ElementTypes);
        WriteList(w, "codes", p.Codes);
        WriteList(w, "targets", p.Targets);
        if (p.Components.Count > 0)
        {
            w.WriteStartArray("components");
            foreach (var c in p.Components)
            {
                w.WriteStartObject();
                w.WriteString("code", c.Code);
                w.WriteString("expression", c.Expression);
                w.WriteEndObject();
            }

            w.WriteEndArray();
        }

        w.WriteString("description", p.Description);
        w.WriteEndObject();
    }

    private static void WriteList(Utf8JsonWriter w, string name, IReadOnlyList<string> values)
    {
        if (values.Count == 0)
        {
            return;
        }

        w.WriteStartArray(name);
        foreach (var v in values)
        {
            w.WriteStringValue(v);
        }

        w.WriteEndArray();
    }
}
