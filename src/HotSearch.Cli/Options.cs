namespace HotSearch.Cli;

/// <summary>The arguments of one run: the options, and the words that are not options.</summary>
internal sealed class Options
{
    /// <summary>The FHIR version. R4 unless <c>--fhir</c> says otherwise.</summary>
    public FhirVersion Version { get; private set; } = FhirVersion.R4;

    /// <summary>True for <c>--encoded</c>: print the encoded query.</summary>
    public bool Encoded { get; private set; }

    /// <summary>True for <c>--post</c>: print a POST search.</summary>
    public bool Post { get; private set; }

    /// <summary>True for <c>--help</c>.</summary>
    public bool Help { get; private set; }

    /// <summary>True for <c>--version</c>: print the version of Hotsearch. <see cref="Version"/> is the FHIR version.</summary>
    public bool ShowVersion { get; private set; }

    /// <summary>The <c>--server</c> values, in order.</summary>
    public List<string> Servers { get; } = [];

    /// <summary>The arguments that are not options: the text, or a command and what it takes.</summary>
    public List<string> Words { get; } = [];

    /// <summary>What is wrong with the arguments, or null.</summary>
    public string? Problem { get; private set; }

    /// <summary>Reads the arguments. Stops at the first problem.</summary>
    public static Options Parse(IReadOnlyList<string> args)
    {
        var options = new Options();
        var optionsEnded = false;
        for (var i = 0; i < args.Count && options.Problem is null; i++)
        {
            var arg = args[i];
            if (optionsEnded || !arg.StartsWith('-') || arg == "-")
            {
                options.Words.Add(arg);
                continue;
            }

            switch (arg)
            {
                case "--":
                    optionsEnded = true;
                    break;
                case "--help" or "-h":
                    options.Help = true;
                    break;
                case "--version":
                    options.ShowVersion = true;
                    break;
                case "--encoded":
                    options.Encoded = true;
                    break;
                case "--post":
                    options.Post = true;
                    break;
                case "--fhir" or "--server":
                    if (i + 1 == args.Count)
                    {
                        options.Problem = $"{arg} needs a value. See hotsearch --help.";
                        break;
                    }

                    options.Take(arg, args[++i]);
                    break;
                default:
                    options.Problem = $"Unknown option {Display.Clean(arg)}. To translate a text that starts with a dash, put -- before it.";
                    break;
            }
        }

        return options;
    }

    private void Take(string option, string value)
    {
        if (option == "--server")
        {
            Servers.Add(value);
        }
        else if (value.Equals("stu3", StringComparison.OrdinalIgnoreCase))
        {
            Version = FhirVersion.Stu3;
        }
        else if (value.Equals("r4", StringComparison.OrdinalIgnoreCase))
        {
            Version = FhirVersion.R4;
        }
        else if (value.Equals("r5", StringComparison.OrdinalIgnoreCase))
        {
            Version = FhirVersion.R5;
        }
        else
        {
            Problem = $"--fhir takes stu3, r4 or r5, not \"{Display.Clean(value)}\".";
        }
    }
}
