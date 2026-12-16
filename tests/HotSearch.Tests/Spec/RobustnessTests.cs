using System.Diagnostics;
using System.Globalization;
using System.Reflection;
using System.Text;
using HotSearch.Definitions;
using HotSearch.English;
using Xunit.Abstractions;

namespace HotSearch.Tests.Spec;

// Random texts never throw and never hang. The number of texts is HOTSEARCH_ROBUSTNESS_TEXTS (default 10,000), and the
// seed HOTSEARCH_ROBUSTNESS_SEED (default 14), so a long run is one command, such as in PowerShell:
//   $env:HOTSEARCH_ROBUSTNESS_TEXTS=300000; dotnet test -c Release --filter "FullyQualifiedName~RobustnessTests"
// Text i depends only on the seed and i, so a failure names a text that can be run again alone.
public class RobustnessTests(ITestOutputHelper output)
{
    private const int DefaultTexts = 10_000;
    private const int DefaultSeed = 14;

    // Room for a slow machine: on a fast one the slowest text takes well under a second, and the test prints it.
    private static readonly TimeSpan Limit = TimeSpan.FromSeconds(30);
    private static readonly SearchTranslator R4 = new(FhirVersion.R4);

    // Characters for random text: letters, digits, the punctuation that the parser reads, and what Word or Teams pastes.
    private const string Characters =
        "abcdefghijklmnopqrstuvwxyzABCDEFGHIJKLMNOPQRSTUVWXYZ0123456789      .,;:'\"()[]{}|$\\/-_+*=<>?!&%#@~`^" +
        "‘’“” –—éǘ\t\n\r​﻿😀";

    // The letters, digits and spaces at the start of Characters.
    private const int Alphabet = 68;

    private static readonly string[] Sentences = [.. R4SearchPageTests.Examples().Select(row => (string)row[1])];

    private static readonly string[] Types =
    [
        .. FhirDefinitions.For(FhirVersion.R4).ResourceTypes.Select(t => new ResourceNames([t]).Plural(t)),
    ];

    private static readonly string[] Words = VocabularyWords();

    [Fact]
    public void Random_texts_do_not_throw_or_hang()
    {
        var count = Setting("HOTSEARCH_ROBUSTNESS_TEXTS", DefaultTexts);
        var seed = Setting("HOTSEARCH_ROBUSTNESS_SEED", DefaultSeed);
        R4.Translate("patients named Smith");

        var failures = new List<string>();
        var outcomes = new int[3];
        var slowest = TimeSpan.Zero;
        var slowestText = string.Empty;
        for (var i = 0; i < count; i++)
        {
            var text = Text(seed, i);
            var watch = Stopwatch.StartNew();
            try
            {
                outcomes[(int)R4.Translate(text).Outcome]++;
            }
#pragma warning disable CA1031 // Every exception is a failure to report with its text.
            catch (Exception e)
#pragma warning restore CA1031
            {
                failures.Add($"text {i}: {e.GetType().Name}: {e.Message} in {Show(text)}");
            }

            watch.Stop();
            if (watch.Elapsed > slowest)
            {
                (slowest, slowestText) = (watch.Elapsed, text);
            }

            if (watch.Elapsed > Limit)
            {
                failures.Add($"text {i}: {watch.Elapsed.TotalMilliseconds:F0} ms for {Show(text)}");
            }
        }

        output.WriteLine($"{count} texts, seed {seed}: {outcomes[0]} success, {outcomes[1]} ambiguous, {outcomes[2]} failed; slowest {slowest.TotalMilliseconds:F0} ms.");
        Assert.True(failures.Count == 0, $"{failures.Count} of {count} texts (seed {seed}):\n{string.Join('\n', failures.Take(20))}");
        Assert.True(slowest <= Limit, $"slowest {slowest.TotalMilliseconds:F0} ms: {Show(slowestText)}");
    }

    [Fact]
    public void A_text_of_10000_characters_is_too_long()
    {
        var text = string.Concat(Enumerable.Repeat("patients named Smith ", 500))[..10_000];
        var result = R4.Translate(text);
        Assert.Equal(Outcome.Failed, result.Outcome);
        var message = Assert.Single(result.Messages);
        Assert.Equal(MessageCodes.TooLong, message.Code);
        Assert.Equal(Severity.Error, message.Severity);
        Assert.Equal(TranslatorOptions.DefaultMaxTextLength, message.Start);
        Assert.Equal(text.Length, message.Start + message.Length);
    }

    [Fact]
    public void A_text_of_the_longest_length_is_read()
    {
        var text = "patients named " + new string('a', TranslatorOptions.DefaultMaxTextLength - "patients named ".Length);
        Assert.Equal(Outcome.Success, R4.Translate(text).Outcome);
    }

    [Fact]
    public void The_texts_are_the_same_for_a_seed()
    {
        Assert.Equal(new string(' ', 6), Characters[62..Alphabet]);
        Assert.Equal(Text(DefaultSeed, 12345), Text(DefaultSeed, 12345));
        Assert.NotEmpty(Words);
        Assert.Contains("with", Words);
    }

    // Text i of a seed, of four kinds: random words, random characters, a page sentence with one word removed, repeated or
    // swapped with the next, and the start of one page sentence joined to the end of another.
    internal static string Text(int seed, int i)
    {
        // Not HashCode.Combine, which changes from one process to the next.
        var random = new Random(unchecked((seed * 1_000_003) + i));
        switch (i % 4)
        {
            case 0:
                // Most start with a type, so that the parser reads further than the first word.
                var start = random.Next(4) == 0 ? string.Empty : Types[random.Next(Types.Length)] + " ";
                return start + string.Join(' ', Enumerable.Range(0, random.Next(1, 16)).Select(_ => Words[random.Next(Words.Length)]));
            case 1:
                var characters = new StringBuilder();
                var length = random.Next(1, 80);
                for (var c = 0; c < length; c++)
                {
                    // Mostly letters, digits and spaces, so that some words are read.
                    characters.Append(random.Next(4) == 0
                        ? Characters[random.Next(Characters.Length)]
                        : Characters[random.Next(Alphabet)]);
                }

                return characters.ToString();
            case 3:
                // The start of one page sentence and the end of another, joined by nothing, "and", "or" or a comma.
                var first = Sentences[random.Next(Sentences.Length)].Split(' ');
                var second = Sentences[random.Next(Sentences.Length)].Split(' ');
                string[] joins = ["", "and", "or", ",", "then", "with"];
                return string.Join(' ', first.Take(random.Next(1, first.Length + 1))
                    .Append(joins[random.Next(joins.Length)])
                    .Concat(second.Skip(random.Next(1, second.Length))));
            default:
                var words = Sentences[random.Next(Sentences.Length)].Split(' ').ToList();
                var at = random.Next(words.Count);
                switch (random.Next(3))
                {
                    case 0 when words.Count > 1:
                        words.RemoveAt(at);
                        break;
                    case 1:
                        words.Insert(at, words[at]);
                        break;
                    default:
                        var other = (at + 1) % words.Count;
                        (words[at], words[other]) = (words[other], words[at]);
                        break;
                }

                return string.Join(' ', words);
        }
    }

    // The keywords of the parser, the English names of the types and the parameter codes, code system names, the words of
    // the page sentences, and values.
    private static string[] VocabularyWords()
    {
        var definitions = FhirDefinitions.For(FhirVersion.R4);
        var keywords = typeof(Vocabulary)
            .GetFields(BindingFlags.NonPublic | BindingFlags.Static)
            .Where(f => f.FieldType == typeof(string[]))
            .SelectMany(f => (string[])f.GetValue(null)!);
        var types = definitions.ResourceTypes.SelectMany(t => new[] { string.Join(' ', ResourceNames.Words(t)), new ResourceNames([t]).Plural(t) });
        var parameters = definitions.ResourceTypes.SelectMany(t => definitions.ParametersFor(t)).Select(p => p.Code).Distinct();
        string[] others =
        [
            "LOINC", "SNOMED", "UCUM", "RxNorm", "ICD-10", "dm+d", "NHS", "number", "1234-5", "5.4", "mg", "0", "-1", "1e2",
            "2024", "1980-01-02", "01/02/1980", "2013-01-14T10:00", "today", "\"", "\"Le Fay\"", "(", ")", ",", "'s", "|", "$",
            "http://loinc.org|1234-5", "Patient/23", "co", "eq", "pr", "true", "false", "via", "then", "first", "page",
        ];
        return
        [
            .. keywords.Concat(types).Concat(parameters).Concat(Sentences.SelectMany(s => s.Split(' '))).Concat(others)
                .Where(w => w.Length > 0)
                .Distinct(StringComparer.Ordinal)
                .Order(StringComparer.Ordinal),
        ];
    }

    private static int Setting(string name, int otherwise) =>
        int.TryParse(Environment.GetEnvironmentVariable(name), NumberStyles.Integer, CultureInfo.InvariantCulture, out var value) && value > 0
            ? value
            : otherwise;

    // The text with characters that a test log cannot show as escapes.
    private static string Show(string text)
    {
        var shown = new StringBuilder("\"");
        foreach (var c in text)
        {
            shown.Append(c is < ' ' or > '~' ? $"\\u{(int)c:X4}" : c.ToString());
        }

        return shown.Append('"').ToString();
    }
}
