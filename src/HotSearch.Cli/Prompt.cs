namespace HotSearch.Cli;

/// <summary>The prompt that runs when there is no text: one text for each line. Nothing is saved.</summary>
internal static class Prompt
{
    private const string Text = "hotsearch> ";

    /// <summary>Reads lines until <c>exit</c> or the end of input.</summary>
    /// <param name="session">What each line is translated with.</param>
    /// <param name="input">The lines.</param>
    /// <param name="output">Where the queries go.</param>
    /// <param name="error">Where the messages and the prompt go.</param>
    /// <param name="show">True when the prompt text is shown, because a person is typing.</param>
    public static void Run(Session session, TextReader input, TextWriter output, TextWriter error, bool show)
    {
        while (true)
        {
            if (show)
            {
                error.Write(Text);
                error.Flush();
            }

            var line = input.ReadLine();
            if (line is null)
            {
                // The person ended the input on the prompt's line.
                if (show)
                {
                    error.WriteLine();
                }

                return;
            }

            if (line.Trim().Equals("exit", StringComparison.OrdinalIgnoreCase))
            {
                return;
            }

            if (string.IsNullOrWhiteSpace(line))
            {
                continue;
            }

            // The code of one line does not matter: a line that fails does not end the prompt.
            session.Translate(line, output, error);
            output.Flush();
        }
    }
}
