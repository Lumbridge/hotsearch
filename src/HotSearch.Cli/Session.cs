using HotSearch.Servers;

namespace HotSearch.Cli;

/// <summary>What one run translates with: the translator, the server check and how the query is shown.</summary>
internal sealed class Session(SearchTranslator translator, ServerProfile? server, bool encoded, bool post)
{
    /// <summary>
    /// Makes the session of the options. Reads each <c>--server</c> file: a path to a capability statement, or
    /// <c>google</c> for the built-in profile of the FHIR version. A file named google is given as <c>./google</c>.
    /// </summary>
    /// <param name="options">The options.</param>
    /// <param name="error">Where the reason goes when a server cannot be used.</param>
    /// <returns>The session, or null when a server cannot be used.</returns>
    public static Session? Create(Options options, TextWriter error)
    {
        ServerProfile? server = null;
        foreach (var name in options.Servers)
        {
            try
            {
                var next = name == "google"
                    ? ServerProfile.GoogleCloudHealthcare(options.Version)
                    : ServerProfile.FromCapabilityStatement(File.ReadAllText(name));
                server = server?.With(next) ?? next;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
            {
                error.WriteLine($"error: Cannot use the server \"{Display.Clean(name)}\": {Display.Clean(e.Message)}");
                return null;
            }
        }

        return new Session(new SearchTranslator(options.Version), server, options.Encoded, options.Post);
    }

    /// <summary>Translates one text and writes the result.</summary>
    /// <returns>0 for a search, 1 when the text is not understood, 2 when it is ambiguous.</returns>
    public int Translate(string text, TextWriter output, TextWriter error)
    {
        var result = translator.Translate(text);
        foreach (var message in result.Messages)
        {
            Display.WriteMessage(error, message, text);
        }

        switch (result.Outcome)
        {
            case Outcome.Success:
                var query = result.Query!;
                if (post)
                {
                    output.WriteLine("POST " + Display.EncodeControls(query.PostPath));
                    output.WriteLine(Display.EncodeControls(query.PostBody));
                }
                else
                {
                    output.WriteLine(Display.EncodeControls(encoded ? query.Encoded : query.Readable));
                }

                // The server's messages are not about the text, and they only matter for a search that can be sent.
                foreach (var message in server?.Check(result.Request!, post) ?? [])
                {
                    Display.WriteMessage(error, message, text, "server");
                }

                return 0;

            case Outcome.Ambiguous:
                error.WriteLine($"ambiguous: The text has {result.Readings.Count} readings. Say which is meant:");
                for (var i = 0; i < result.Readings.Count; i++)
                {
                    var reading = result.Readings[i];
                    var shown = encoded ? reading.Query.Encoded : reading.Query.Readable;
                    error.WriteLine($"  {i + 1}. {Display.EncodeControls(shown)}");
                    if (reading.English.Length > 0)
                    {
                        error.WriteLine($"     {Display.Clean(reading.English)}");
                    }
                }

                return 2;

            default:
                return 1;
        }
    }
}
