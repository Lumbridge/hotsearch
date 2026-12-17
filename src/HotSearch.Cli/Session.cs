using HotSearch.Servers;

namespace HotSearch.Cli;

/// <summary>What one run translates with: the translator, the server check and how the query is shown.</summary>
internal sealed class Session(SearchTranslator translator, ServerProfile? server, bool encoded, bool post)
{
    /// <summary>Makes the session of the options.</summary>
    /// <param name="options">The options.</param>
    /// <param name="error">Where the reason goes when a server cannot be used.</param>
    /// <returns>The session, or null when a server cannot be used.</returns>
    public static Session? Create(Options options, TextWriter error) =>
        TryLoadServers(options, error, out var server)
            ? new Session(new SearchTranslator(options.Version), server, options.Encoded, options.Post)
            : null;

    /// <summary>Explains one query in English and writes the English.</summary>
    /// <returns>0 for English, 1 for an error, or a query that no English gives.</returns>
    public int Explain(string query, TextWriter output, TextWriter error)
    {
        if (encoded || post)
        {
            // There is no query to print, so these options mean nothing here, and saying so is better than ignoring them.
            error.WriteLine($"error: explain prints English, not a query. {(encoded ? "--encoded" : "--post")} cannot be used with it.");
            return 1;
        }

        var result = translator.Explain(query);
        foreach (var message in result.Messages)
        {
            Display.WriteMessage(error, message, query);
        }

        if (string.IsNullOrEmpty(result.English) || result.Request is null)
        {
            // The library gives an error, or a warning that there is no English, which says why.
            return 1;
        }

        output.WriteLine(Display.Clean(result.English));
        WarnIfCleaned(error, result.English, "");
        foreach (var message in server?.Check(result.Request, false) ?? [])
        {
            Display.WriteMessage(error, message, query, "server");
        }

        return 0;
    }

    /// <summary>
    /// Reads each <c>--server</c>: a path to a capability statement, or <c>google</c> for the built-in profile of the
    /// FHIR version. A file named google is given as <c>./google</c>. Several are joined into one.
    /// </summary>
    /// <param name="options">The options.</param>
    /// <param name="error">Where the reason goes when a server cannot be used.</param>
    /// <param name="server">The servers joined, or null when there are none.</param>
    /// <returns>False when a server cannot be used.</returns>
    public static bool TryLoadServers(Options options, TextWriter error, out ServerProfile? server)
    {
        server = null;
        foreach (var name in options.Servers)
        {
            string? problem = null;
            try
            {
                if (name == "google")
                {
                    var google = ServerProfile.GoogleCloudHealthcare(options.Version);
                    server = server?.With(google) ?? google;
                }
                else if (Directory.Exists(name))
                {
                    problem = "It is a folder. Give the file of a capability statement.";
                }
                else if (!File.Exists(name))
                {
                    problem = "There is no such file.";
                }
                else
                {
                    var next = ServerProfile.FromCapabilityStatement(File.ReadAllText(name));
                    server = server?.With(next) ?? next;
                }
            }
            catch (ArgumentException e)
            {
                problem = WithoutParameterName(e);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or NotSupportedException)
            {
                problem = e.Message;
            }

            if (problem is not null)
            {
                error.WriteLine($"error: Cannot use the server \"{Display.Clean(name)}\": {Display.Clean(problem)}");
                server = null;
                return false;
            }
        }

        return true;
    }

    /// <summary>The message of an exception, without the name of the parameter, which means nothing to a user.</summary>
    private static string WithoutParameterName(ArgumentException e)
    {
        // The runtime adds the name in its own words, so they are made the same way to be found.
        var added = e.ParamName is null ? "" : new ArgumentException("", e.ParamName).Message;
        return added.Length > 0 && e.Message.EndsWith(added, StringComparison.Ordinal) ? e.Message[..^added.Length] : e.Message;
    }

    /// <summary>
    /// Warns when the English holds a control character, which is shown as a space: pasted back, the English shown gives
    /// another query.
    /// </summary>
    private static void WarnIfCleaned(TextWriter error, string english, string indent)
    {
        if (Display.Clean(english) != english)
        {
            error.WriteLine($"{indent}warning: The English has a control character, shown as a space. Pasted back, it gives another query.");
        }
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

        if (result.Messages.Any(m => m.Code == MessageCodes.BreakdownNeedsSql))
        {
            error.WriteLine("To get SQL, run hotsearch sql with the same text.");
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
                        WarnIfCleaned(error, reading.English, "     ");
                    }

                    // The messages that every reading has were written once, before the list (R181).
                    foreach (var message in reading.Messages)
                    {
                        Display.WriteMessage(error, message, text, indent: "     ");
                    }
                }

                return 2;

            default:
                return 1;
        }
    }
}
