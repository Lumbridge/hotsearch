# HotSearch.BigQuery

Turns plain English or a FHIR search query into one BigQuery SQL statement. The SQL reads the `ANALYTICS_V2` tables that the Google Cloud Healthcare API exports. It builds on the HotSearch package.

It handles records and counts. `patients born after 1980` gives a `SELECT t.*`. `how many patients born after 1980` gives a `SELECT COUNT(*)`. The SQL finds the same resources that the FHIR search finds on a server that follows the specification. Where it cannot, a message says so. [What it covers](https://github.com/Lumbridge/hotsearch/blob/main/docs/bigquery-coverage.md) lists each part of FHIR search and its SQL or its error.

## Use

```csharp
using HotSearch;
using HotSearch.BigQuery;

var translator = new BigQueryTranslator(FhirVersion.R4, new BigQueryOptions
{
    Dataset = "my-project.fhir_export",           // optional: without it a table name stands alone
    Mappings = ColumnMappings.Parse(mappingJson), // optional
    Columns = ColumnList.Parse(columnCsv),        // optional
});

BigQueryTranslation result = translator.Translate("how many patients born after 1980");
if (result.Outcome == Outcome.Success)
{
    Console.WriteLine(result.Sql!.Readable);       // values written as literals
    Console.WriteLine(result.Sql.Parameterized);   // values as @p1, @p2 ...
    foreach (var parameter in result.Sql.Parameters)
    {
        Console.WriteLine($"{parameter.Name} {parameter.Type} {parameter.Value}");
    }
}

foreach (var message in result.Messages)
{
    Console.WriteLine($"{message.Severity}: {message.Text}");
}

BigQueryTranslation fromQuery = translator.TranslateQuery("Patient?birthdate=gt1980&_summary=count");
```

`mappingJson` and `columnCsv` are the text of the files below. Leave `Mappings` and `Columns` out when you have none.

- `Outcome` is `Success`, `Ambiguous` or `Failed`. Bad input never throws. A text with two meanings is `Ambiguous`
  and `Readings` has the English, the search and the SQL of each one.
- A reading whose search has no SQL has an error that says which part. The other readings keep their SQL.
- Bad options throw `ArgumentException` when the translator is built. The message names the mapping or the dataset.
  It never quotes a request.
- An instance can be used from several threads at once.

## The SQL

- The output is always one `SELECT` statement.
- Both forms run as they are. `Readable` has each value as a literal. It is for people. `Parameterized` has each
  value as a query parameter and `Parameters` has the name, the type and the value of each. It is for programs.
- A value is never written anywhere but a literal or a parameter. A table or column name comes only from the layout,
  the mappings, the column list and the dataset option. Never from the text.
- The SQL has no comments and never carries the English.
- `_count` and `first 10` give a `LIMIT`. That keeps the first rows. It is not a page. A note says so.

For example `hotsearch sql "conditions with code SNOMED 44054006" --dataset my-project.fhir_export --parameterized` prints:

```
SELECT t.*
FROM `my-project.fhir_export.Condition` AS t
WHERE EXISTS (SELECT 1 FROM UNNEST(t.code.coding) AS c1 WHERE c1.system = @p1 AND c1.code = @p2)

p1 STRING "http://snomed.info/sct"
p2 STRING "44054006"
```

## Mappings

Google names a column after the extension's URL. Data that does not follow that naming needs a mapping from a search
parameter to a column. A mapping wins over the column that the translator would choose. A mapping file is JSON:

```json
{
  "mappings": [
    { "resource": "Patient", "parameter": "ethnic-category", "type": "token",
      "column": "Extension_UKCore_EthnicCategory.value.codeableConcept" },
    { "resource": "Patient", "parameter": "death-notification-status", "type": "token",
      "column": "Extension_UKCore_DeathNotificationStatus.deathNotificationStatus.value.codeableConcept" },
    { "resource": "Patient", "parameter": "death-notification-date", "type": "date",
      "column": "Extension_UKCore_DeathNotificationStatus.systemEffectiveDate.value.dateTime" }
  ]
}
```

- `column` is a path of plain names with dots between them. It is in the table of the `resource`.
- A mapping can point a known parameter at a different column. It can also add a parameter. A new parameter needs a
  `type`: token, string, date, number, quantity, reference or uri. A known parameter takes its type from its
  definition and a `type` that disagrees is an error.
- A mapped parameter works anywhere a built-in one does. Only the SQL output knows a parameter that a mapping adds.
- Hotsearch knows the shape of a column from its path. In an extension path every extension level repeats and the
  last step names the value type. A core path takes its shape from the FHIR definitions. Any other column needs the
  column list.
- A duplicate, an unknown resource, a new parameter with no type or a type that disagrees with the built-in one is an
  `ArgumentException` that names the entry, as `Mapping 2:`.

With no mapping, an extension named in a custom search parameter's expression gets Google's column name. Google keeps
two extensions whose URLs end the same way apart by naming each after its whole URL. Without a column list the
translator uses the short name and warns (`extension-name-assumed`).

## The column list

The column list is optional. It is the result of this query, saved as CSV or as JSON:

```sql
SELECT table_name, field_path, data_type
FROM `my-project.fhir_export`.INFORMATION_SCHEMA.COLUMN_FIELD_PATHS
```

With it the translator checks that every column it uses exists. It also learns the shape of a column that it cannot
type from the FHIR definitions. Without it a missing column is an error from BigQuery when the SQL runs. It is not a
silent wrong answer.

## Batch exports

The translator assumes one row for each resource. An export with `WRITE_APPEND` adds rows for the same resource each
time it runs. A search then finds a resource once for each export and a count is too high. Use `WRITE_TRUNCATE` for a
batch export. Streaming the changes also works. This package has no option for the streaming views yet.

## Limits

- Counts and records only. Breakdowns, `_filter` and streaming views are not here yet.
- R4 only. STU3 and R5 give `NotSupportedException` when the translator is built.
- The SQL is written for the layout of `ANALYTICS_V2`. A dataset exported with another schema is not supported.
- A part of a search that SQL on these tables cannot give is an error with the code `not-in-sql`. It is never a
  wider match.

The command line has the same through `hotsearch sql`: see [HotSearch.Cli](https://www.nuget.org/packages/HotSearch.Cli).

FHIR is a registered trademark of HL7. HL7 does not endorse this project.
