using HotSearch.BigQuery.Sql;
using HotSearch.BigQuery.Writing;

namespace HotSearch.BigQuery;

/// <summary>
/// Translates English or a FHIR search query into one BigQuery SELECT for the ANALYTICS_V2 tables of the Google Cloud
/// Healthcare API. The SQL finds the resources that the search finds on a server that follows the specification.
/// Where it cannot, a message says so. An instance can be used from several threads at once.
/// </summary>
public sealed class BigQueryTranslator
{
    private readonly SearchTranslator _translator;
    private readonly RequestWriter _writer;

    /// <summary>Makes a translator.</summary>
    /// <param name="version">The FHIR version of the searches and of the exported tables.</param>
    /// <param name="options">The options. Null for the defaults.</param>
    /// <exception cref="ArgumentOutOfRangeException">The version is not a known value.</exception>
    /// <exception cref="ArgumentException">
    /// One of these: the dataset is not a BigQuery dataset name; the source is not a known value; the translator options are null; the core's
    /// <see cref="SearchTranslator"/> rejects them; a mapping is not good. The message of a mapping starts
    /// <c>Mapping n:</c> with n from 1. It names the resource, the parameter and the column. It never names a request.
    /// </exception>
    public BigQueryTranslator(FhirVersion version, BigQueryOptions? options = null)
    {
        options ??= new BigQueryOptions();
        if (options.Translator is null)
        {
            throw new ArgumentException("The translator options cannot be null.", nameof(options));
        }

        if (options.Dataset is not null && !Names.IsDataset(options.Dataset))
        {
            throw new ArgumentException(
                "The dataset is not a BigQuery dataset name. Write it as project.dataset or as dataset.", nameof(options));
        }

        if (options.Translator.Clock is null || options.Translator.ExtraCodeSystems is null || options.Translator.ExtraParameters is null)
        {
            throw new ArgumentException("The clock, the extra code systems and the extra parameters cannot be null.", nameof(options));
        }

        if (!Enum.IsDefined(options.Source))
        {
            throw new ArgumentException("The source is not a known value.", nameof(options));
        }

        // A stream's SQL reads views. Each view's columns count for its type (R247).
        if (options is { Source: BigQuerySource.Stream, Columns: { } columns })
        {
            options = options with { Columns = columns.Views() };
        }

        var layout = Layout.For(version);
        var mapped = MappedColumns.Check(layout, options.Mappings, options.Columns, options.Translator.ExtraParameters);

        // A parameter that only a mapping has is known to the English of this translator and to nothing else.
        var translatorOptions = mapped.NewParameters.Count == 0
            ? options.Translator
            : options.Translator with { ExtraParameters = [.. options.Translator.ExtraParameters, .. mapped.NewParameters] };
        _translator = new SearchTranslator(version, translatorOptions);
        _writer = new RequestWriter(layout, options with { Translator = translatorOptions }, options.Translator.Clock, mapped.Columns);
    }

    /// <summary>
    /// Translates English into SQL, such as <c>how many patients</c> or <c>how many patients by gender</c>. A count by
    /// groups has SQL though it has no FHIR query.
    /// </summary>
    /// <param name="text">The English.</param>
    /// <returns>The SQL of each reading of the text and the messages.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="text"/> is null.</exception>
    public BigQueryTranslation Translate(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        var interpretation = _translator.Interpret(text);
        var translation = interpretation.Outcome switch
        {
            Outcome.Success => One(interpretation.Readings[0].English, interpretation.Readings[0].Words, interpretation.Request!, interpretation.Messages, interpretation.Readings[0].Messages),
            Outcome.Ambiguous => Several(interpretation),
            _ => Failed(interpretation.Messages),
        };
        return translation.Outcome == Outcome.Failed ? translation : translation with { Words = interpretation.Words };
    }

    /// <summary>
    /// Translates a FHIR search query into SQL, such as <c>Patient?birthdate=gt1980&amp;_summary=count</c>.
    /// </summary>
    /// <param name="query">The query or an absolute URL.</param>
    /// <returns>The SQL and the messages. Its one reading has the query's English.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="query"/> is null.</exception>
    public BigQueryTranslation TranslateQuery(string query)
    {
        ArgumentNullException.ThrowIfNull(query);
        var explanation = _translator.Explain(query);
        return explanation.Request is { } request
            ? One(explanation.English ?? string.Empty, explanation.Words, request, explanation.Messages, [])
            : Failed(explanation.Messages);
    }

    private static BigQueryTranslation Failed(IReadOnlyList<Message> messages) => new(Outcome.Failed, null, null, [], messages);

    // The reading's own messages, such as no-english, stay with the reading as the core keeps them.
    private BigQueryTranslation One(
        string english, IReadOnlyList<WordSpan> words, SearchRequest request, IReadOnlyList<Message> messages, IReadOnlyList<Message> readingMessages)
    {
        var written = _writer.Write(request);
        IReadOnlyList<Message> all = [.. AsWritten(messages), .. written.Messages];
        return written.Sql is { } sql
            ? new BigQueryTranslation(Outcome.Success, request, sql, [new SqlReading(english, request, sql, [.. AsWritten(readingMessages)]) { Words = words }], all)
            : Failed(all);
    }

    // The core's messages as they hold for SQL. Its warnings about _filter on a server are about FHIR servers. Many do
    // not support it. Some read a quantity in it in another way. SQL has neither problem. They are left out (R242).
    private static IEnumerable<Message> AsWritten(IEnumerable<Message> messages) =>
        messages.Where(m => m.Code is not (MessageCodes.FilterSupport or MessageCodes.FilterQuantity)).Select(AsWritten);

    // The core warns that :not with a list matches almost everything. The SQL is the NOT of the OR of the values. It
    // matches records that have none of them. The note says so and names only the parameter.
    private static Message AsWritten(Message message)
    {
        if (message.Code != MessageCodes.NotWithList)
        {
            return message;
        }

        var end = message.Text.IndexOf(":not", StringComparison.Ordinal);
        var name = end > 0 ? message.Text[..end] : "The parameter";
        return message with
        {
            Severity = Severity.Note,
            Text = $"{name}:not with several values matches records that have none of them.",
        };
    }

    // Each reading gets its own SQL or its own error. A warning or a note about the SQL that every reading has is
    // said once, with the core's messages that every reading has.
    private BigQueryTranslation Several(Interpretation interpretation)
    {
        var written = interpretation.Readings.Select(r => (Reading: r, Result: _writer.Write(r.Request))).ToList();
        var shared = written
            .Select(w => w.Result.Messages.Where(m => m.Severity != Severity.Error).Select(Key).ToHashSet())
            .Aggregate((a, b) =>
            {
                a.IntersectWith(b);
                return a;
            });
        var readings = written.Select(w => new SqlReading(
            w.Reading.English,
            w.Reading.Request,
            w.Result.Sql,
            [.. AsWritten(w.Reading.Messages), .. w.Result.Messages.Where(m => !shared.Contains(Key(m)))])
        {
            Words = w.Reading.Words,
        });
        IReadOnlyList<Message> messages =
            [.. AsWritten(interpretation.Messages), .. written[0].Result.Messages.Where(m => shared.Contains(Key(m)))];
        return new BigQueryTranslation(Outcome.Ambiguous, null, null, [.. readings], messages);

        static (Severity, string, string) Key(Message m) => (m.Severity, m.Code, m.Text);
    }
}
