# HotSearch.BigQuery

Turns plain English or a FHIR search query into one BigQuery SQL statement. The SQL reads the `ANALYTICS_V2` tables that the Google Cloud Healthcare API exports. It builds on the HotSearch package.

It handles records, counts and breakdowns. `patients born after 1980` gives a `SELECT t.*`. `how many patients born after 1980` gives a `SELECT COUNT(*)`. `how many patients by gender` gives a `SELECT` with a `GROUP BY`. The SQL finds the same resources that the FHIR search finds on a server that follows the specification. Where it cannot, a message says so. [What it covers](https://github.com/Lumbridge/hotsearch/blob/main/docs/bigquery-coverage.md) lists each part of FHIR search and its SQL or its error.

## Use

```csharp
using HotSearch;
using HotSearch.BigQuery;

var translator = new BigQueryTranslator(FhirVersion.R4, new BigQueryOptions
{
    Dataset = "my-project.fhir_export",           // optional: without it, bare names such as Patient
    Mappings = ColumnMappings.Parse(mappingJson), // optional
    Columns = ColumnList.Parse(columnCsv),        // optional
    Source = BigQuerySource.Export,               // optional: Stream reads the views of a stream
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

## Breakdowns

A breakdown counts or measures records in groups. A FHIR query cannot ask this. Only SQL answers it. `Translate` of
the core package refuses it with `breakdown-needs-sql`. This package reads it with `Interpret` and writes the SQL.

The sentence forms:

- `how many <type> by <parameter>` counts the records in each group. Several groups follow one `by`: `by gender and year of birth`.
- `by month`, `by year` or `by day` groups by a part of a date. `by year of birth` names the date. With no date named
  the part is of the date that `newest first` uses. A type with several default dates gives one reading for each.
- `by SNOMED code` groups only the codes of that system.
- `average`, `smallest`, `largest` or `smallest and largest` with a parameter and `of` the type measure a value. An
  example is `average value of observations with code SNOMED 364075005 by month`. `value` is the quantity of the
  observation. A measure with no `by` gives one row for each unit.
- `in <unit>` after the parameter keeps one unit: `average value in mm[Hg] of observations`. With a system such as
  `UCUM mm[Hg]` the system and the code must match. Without a system the code or the unit text matches.
- `top 10` after the groups keeps the 10 largest. It comes last: `how many conditions by SNOMED code, top 10`. A
  `first 10` with a breakdown is an error. It suggests `top 10` when it comes after the groups.

A breakdown has one resource type. It has no sort, page size, include or other result option. A parameter that is a
number or a quantity is measured and not grouped. `patients by gender` with no count or measure is an error that
suggests `how many patients by gender`.

For example `hotsearch sql "how many conditions by SNOMED code, top 10" --dataset my-project.fhir_export` prints:

```
note: A record with several values of code counts once in each of their groups. A record with none is in the row where code is empty.
SELECT
  g1 AS code,
  COUNT(DISTINCT t.id) AS count
FROM `my-project.fhir_export.Condition` AS t
LEFT JOIN UNNEST(ARRAY(SELECT c1.code FROM UNNEST(t.code.coding) AS c1 WHERE c1.system = 'http://snomed.info/sct' AND c1.code IS NOT NULL)) AS g1
GROUP BY 1
ORDER BY 2 DESC, 1 ASC NULLS LAST
LIMIT 10
```

What the SQL does:

- `GROUP BY` and `ORDER BY` use column positions. An output name never meets a column of the table.
- A count is `COUNT(DISTINCT t.id)`. A record that has several values of a group parameter counts once in each group
  and never twice in one group. The note `counts-in-each-group` says so. It is given only when the group can repeat.
- A measure first selects each record once for each group with `SELECT DISTINCT`. It then takes the `AVG`, `MIN` or
  `MAX` of those rows. A record with two values in one unit counts once.
- Units are never mixed. A quantity measure gives a row for each unit: the system, the code and the unit text. Naming
  one unit with `in` gives one row. A parameter that can give several values for one record, such as
  `component value`, is measured only on the parts that a condition of the sentence picks out. `component code` picks
  out the components. A measure of it with no such condition has the error `measure-needs-part`.
- A value that is not a single number is left out of a measure. A Range and a SampledData are not single numbers. A
  value with a comparator such as `<5` is not one either. The note `not-a-single-number` says what was left out.
- The none row holds the records that have no value for the group. It is the row where the group is `NULL` and it
  sorts last. A record with a value is never also in the none row. A value whose fields are all empty counts as no value.
- A date group takes the start of a period. A period with no start is in the none row (`period-by-start`). A date as
  short as a year is in the none row when the group is a month or a day (`date-too-short`). A Timing has no single date
  and is in the none row (`timing-not-grouped`). A timestamp is grouped in UTC. The time zone is never converted.
- A reference group uses typed ids such as `Patient/123`. A reference that is not to a record is in the none row with
  the note `reference-not-grouped`. A canonical or uri reference is grouped by its stored text.
- `top 10` over a quantity measure with a row for each unit ranks across all the units. The note
  `ranked-across-units` says so.

[What the SQL covers](https://github.com/Lumbridge/hotsearch/blob/main/docs/bigquery-coverage.md#breakdowns) lists each
case with its SQL or its error.

## _filter

A `_filter` search gives SQL. So does English with `or` between parameters, such as `patients named Smith or with
gender male`. Each test is written like the search of its type. `not` keeps a record with no value. `ne` does not
match one. A pair of operator and type that has no SQL is a `not-in-sql` error. The
[coverage page](https://github.com/Lumbridge/hotsearch/blob/main/docs/bigquery-coverage.md#_filter) lists the operators
and the SQL of each.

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

## Exports and streams

The translator assumes one row for each resource. An export with `WRITE_APPEND` adds rows for the same resource each
time it runs. A search then finds a resource once for each export and a count is too high. Use `WRITE_TRUNCATE` for a
batch export.

A stream keeps every version of a resource in its table. It also keeps a view of the current versions for each type.
Set `Source = BigQuerySource.Stream` and every table name becomes the name of its view, such as `PatientView`. The
view leaves out a deleted resource. Google adds a tag to every version with the code `CREATE`, `UPDATE` or `DELETE`
and no system. With the stream option `_tag` searches, `_tag:missing`, sorts and groups skip those tags. Google's
view also leaves out an id whose latest version has any tag with the code `DELETE`, whatever its system. A live
resource with a user tag whose code is `DELETE` is left out by the view. Stream mode does not find it. With the
default `Source = BigQuerySource.Export` the SQL reads the tables of an export. Use the stream option only for a
dataset that a stream fills. `hotsearch sql` takes `--stream`.

## Limits

- STU3, R4 and R5 have layouts of their own. [The coverage page](https://github.com/Lumbridge/hotsearch/blob/main/docs/bigquery-coverage.md#stu3-and-r5) says where they differ from R4.
- The SQL is written for the layout of `ANALYTICS_V2`. A dataset exported with another schema is not supported.
- A part of a search that SQL on these tables cannot give is an error with the code `not-in-sql`. It is never a
  wider match.

The command line has the same through `hotsearch sql`: see [HotSearch.Cli](https://www.nuget.org/packages/HotSearch.Cli).

FHIR is a registered trademark of HL7. HL7 does not endorse this project.
