# Hotsearch for BigQuery design

Date: 2026-12-17. Status: approved.

Items marked **(call)** were decided while writing this document and were not discussed first. Items marked
**(to check)** depend on a test export listed under [To check before building](#to-check-before-building).

## Intent

A Google Cloud Healthcare FHIR store can export or stream its resources into BigQuery. People then count and
compare records with SQL. Google's table layout is hard to write SQL for. Lists are arrays. A choice element
such as `Observation.value[x]` is a struct with one field per type. References are split into typed ids. Dates
are strings, stored as written. Each extension is a column named after its URL.

Hotsearch already turns English into a FHIR search. This adds a second output: BigQuery SQL for Google's layout.
It also adds breakdowns, such as `how many patients by gender`, which FHIR search cannot express. It is for
people who know what they want to count but not Google's layout or its SQL.

It is a new package, `HotSearch.BigQuery`, in this repository. The core learns to read breakdown sentences. The
command line and the browser tool get SQL output.

## Goals

1. English or a FHIR search query in. One BigQuery SQL statement out, for Google's `ANALYTICS_V2` layout.
2. Three kinds of answer: records, counts and breakdowns.
3. For records and counts, the SQL finds the same resources that the FHIR query finds on a server that follows
   the specification. Where it cannot, a message says so.
4. The same messages, readings and rules as the FHIR output. The same text, version, clock, options and mappings
   always give the same SQL.
5. Column mappings that users write for data that does not follow Google's naming.
6. Batch exports and streaming.
7. R4 first, then STU3 and R5.

## Non-goals

- Running the SQL, connecting to BigQuery or reading a dataset at run time. Hotsearch writes SQL. It does not
  send it.
- AI and terminology lookup, as in the core.
- Google's older `ANALYTICS` layout and its `LOSSLESS` layout.
- Tables of a user's own, such as flattened views or SQL on FHIR ViewDefinitions. Mappings point only at
  columns in Google's tables.
- SQL for other databases.
- Breakdowns that group one resource type by another type's values, such as patients counted by observation
  date.

## Anti-goals

These make it a failure even if it works in other ways:

- SQL that looks right but asks a different question, with no warning. That includes counting a record twice
  in one group, mixing units in one average, converting a time zone, and matching a column that holds more than
  one extension.
- A value, code system or unit in the SQL that the user did not write.
- Request text in a log, a file or a network call.
- SQL that does anything but read. A value can never end up outside a string literal or a query parameter.

## Constraints

- As the core: .NET 10, C# 14, nullable on, warnings as errors, no package dependencies. `HotSearch.BigQuery`
  depends only on `HotSearch`.
- Released with the core, at the same version, by the same tag.
- The repository is public. Test data and fixtures are synthetic. Examples use UK Core and SNOMED CT.
- Messages never repeat a value (R196).

## Approaches

1. **A new package writes the SQL; the core reads breakdowns. Chosen.** The core keeps one parser. People who
   never use BigQuery don't carry its layout data or code. The cost is two packages released together. The core
   also reads a kind of sentence that its own FHIR output cannot use.
2. **Everything in the core package.** One package, with nothing to keep in step. Everyone who only wants FHIR
   queries would carry the layout data and the BigQuery code. The R4 data file alone is about 680 KB. The core
   would also stop being simply "English to FHIR search".
3. **The new package picks the breakdown words out of the sentence and hands the rest to the core. Dropped.**
   Two parsers on one sentence drift apart. A word such as "by" inside a value could be split off, giving a query
   that looks right but asks something else.

Google's layout is generated from the FHIR definitions, not copied from an export's column list. A copied list
fits only one recursion depth. It also cannot say which column a search parameter means. The generator has to
work that out either way.

## How it works

```
English ------parse---> SearchRequest --+
FHIR query ---read----> SearchRequest --+--> SQL writer --> SQL
                                              ^
             Google's layout + mappings + column list (optional)
```

The SQL writer takes the same `SearchRequest` that the FHIR renderer takes. English goes through
`SearchTranslator.Translate`. A FHIR query goes through `SearchTranslator.Explain`, which already returns the
request. Readings stay readings: each one gets its own SQL.

The SQL means what the FHIR query means, also where that is surprising. Two `_has` conditions are two separate
semi-joins, as in FHIR. The core's warning about it stays (core rule 4).

### Core changes

- `ResultOptions.Breakdown`, null when the request has none. It holds the groups, the measures and an optional
  top N. Proposed shape **(call)**:

  ```csharp
  public sealed record Breakdown(ValueList<Grouping> Groups, ValueList<Measure> Measures, int? Top);
  public sealed record Grouping(string Code, DatePart? Part, string? System); // System: "by SNOMED code"
  public sealed record Measure(MeasureKind Kind, string? Code, string? UnitSystem, string? Unit); // Code is null for Count
  public enum DatePart { Year, Month, Day }
  public enum MeasureKind { Count, Average, Smallest, Largest }
  ```

  `Measure` also has `UnitSystem` and `Unit`, for a unit that the sentence names. They are null when it names
  none. A named unit with a system matches the system and the code. Without a system it matches the code or the unit
  text, as a quantity search does.

- The English parser reads breakdown sentences (below).
- The English writer writes them. Readings then show their English. A request with a breakdown also
  round-trips.
- The FHIR renderer gives a new error, `breakdown-needs-sql`, for a request with a breakdown. The message says
  that SQL output can answer it.
- Parameters that mappings add reach the parser through `TranslatorOptions.ExtraParameters`, which already
  exists.

### Breakdown sentences

These examples were agreed while designing. Each one must work.

| English | Groups | Measures |
|---|---|---|
| `how many patients by gender` | gender | count |
| `how many patients born after 1980 by gender and year of birth` | gender, birthdate year | count |
| `how many encounters in 2024 by month` | date month | count |
| `how many conditions with clinical status active by code` | code | count |
| `average value of observations with code SNOMED 364075005 by month` | date month, unit | average of value-quantity |
| `how many patients with a condition with code SNOMED 44054006 by gender` | gender | count |
| `how many observations by patient, top 10` | patient | count, top 10 |
| `smallest and largest value of observations with code SNOMED 271649006 by patient` | patient, unit | smallest and largest of value-quantity |
| `how many patients by ethnic category`, with the mapping under [Mappings](#mappings) | ethnic-category | count |
| `average component value of observations with component code SNOMED 271649006 by month` | date month, unit | average of component-value-quantity, only on the components with that code |

In SNOMED CT, 364075005 is heart rate, 271649006 is systolic blood pressure and 44054006 is type 2 diabetes.
Only this document knows that. Hotsearch does not.

Rules:

1. A breakdown needs a measure. `patients by gender` is an error that suggests `how many patients by gender`
   **(call)**. "by" after "sorted" or "ordered" stays a sort.
2. `by <parameter>` takes any parameter by its name or an everyday word, as filters do. `by year`, `by month` and
   `by day` with no parameter named use the date that `newest first` would use (core rule 8). Where that date is
   ambiguous, the breakdown is too, with a reading for each date.
3. `by year of birth` and `by month of <date parameter>` group a date parameter by part. A month is a calendar
   month: January 2024 and January 2025 are separate groups. A day is a calendar date. Grouping every January
   together is not supported yet **(call)**. A date parameter with no part groups by the value as written
   **(call)**.
4. `by SNOMED code` groups only the codings in that system **(call)**. `by code` groups every coding by its
   system and code.
5. Groups are allowed on token, string, date, reference and uri parameters. A number or quantity group is an
   error **(call)**. Those are measured, not grouped.
6. The measures are `how many` (a count of the records the sentence is about), `average`, `smallest`, `largest`,
   and `smallest and largest`. Average, smallest and largest take a number or quantity parameter. `value` means
   `value-quantity` where the type has it.
   - A parameter that gives at most one value for each record is measured as it is.
   - A parameter that can give several values for one record, such as `component-value-quantity`, is measured
     only on the parts that a condition in the sentence picks out. A condition picks out a part when it is on the
     same repeating element, as `component-code` is for `component-value-quantity`. So `average component value of
     observations with component code SNOMED 271649006` averages only the components with that code. Blood
     pressure panels then give their systolic part and never mix in the diastolic one. If the condition picks out
     more than one part of a record, each one counts **(call)**.
   - A measure on such a parameter with no condition that picks out a part is an error.
   - A value that is not a single number, such as a Range or SampledData, is left out of the measure, with a note.
     A value with a comparator, such as `<5`, is left out in the same way (`not-a-single-number`).
7. A quantity measure is always also grouped by unit: the system, code and unit text as stored, never merged.
   A sentence that names a unit, such as `average value in UCUM mm[Hg]`, keeps only that unit and has no unit
   group.
8. `top N` keeps the N groups with the largest first measure, largest first. Without it, rows are sorted by the
   group values, with empty values last. `top N` is written after the groups. `first N` with a breakdown is an error.
   It suggests `top N` when it comes after the groups. `top N` over a quantity measure with a group for each unit ranks across the units. A note
   says so (`ranked-across-units`).
9. A record counts at most once in each group. A record with several values for a grouped parameter counts once
   in each of their groups. A note says so whenever the grouped parameter can repeat (`counts-in-each-group`). A
   value whose output fields are all empty, such as a coding with only a display, is left out. A record with codes is
   then never also in the none row.
10. Records with no value for a grouped parameter form one group whose value is NULL: the "none" row.
11. Dates are grouped as written. `2024-01-10T23:30:00-05:00` is in January 2024 and on the 10th, whatever the
    time zone. A date too short for the part, such as `1975` grouped by month, goes in the none row, with a note.
    TIMESTAMP columns (`instant` elements and `meta.lastUpdated`) are grouped in UTC, with a note **(call)**.
12. A Period is grouped by its start, as written. An encounter from 30 January to 2 February counts in January
    only. Every record counts once. The rows add up to the total. A note says that periods are grouped by when
    they start. An encounter from December 2023 into January 2024 matches `in 2024` and is in the December 2023
    group. A Period with no start goes in the none row. A Timing goes in the none row, with a note **(call)**.

The output columns are named after the groups and measures, such as `gender`, `birthdate_year`, `count` and
`average_value`.

An example of the shape, for `how many patients born after 1980 by gender and year of birth`:

```sql
SELECT
  t.gender AS gender,
  IF(LENGTH(t.birthDate) >= 4, SUBSTR(t.birthDate, 1, 4), NULL) AS birthdate_year,
  COUNT(DISTINCT t.id) AS count
FROM `my-project.fhir_export.Patient` AS t
WHERE <birthdate after 1980, by the date rules below>
GROUP BY 1, 2
ORDER BY 1 ASC NULLS LAST, 2 ASC NULLS LAST
```

The SQL: `GROUP BY` and `ORDER BY` use the column positions. An output name then never meets a column of the table. A
count is `COUNT(DISTINCT t.id)`. A measure takes one row for each record and group with an inner `SELECT DISTINCT`. It
then groups those rows. A reference group uses typed ids. A reference that is not to a record is in the none row with
the note `reference-not-grouped`. A canonical or uri reference path is grouped by the stored text.

### What each part of a request gives

Tables are `` `<dataset>.<ResourceType>` ``. The dataset, `project.dataset`, is an option. With no dataset the
table name stands alone, for a job that sets a default dataset **(call)**.

| Request | SQL |
|---|---|
| Records | `SELECT t.*`. `_elements` selects `id` and the named elements **(call)** |
| `how many` (`_summary=count`) | `SELECT COUNT(*) AS count` |
| Breakdown | `GROUP BY` the groups, with `COUNT(DISTINCT t.id)` so that a record counts once in each group |
| Several types (`_type`) | Counts only: one row for each type, joined with `UNION ALL`. Records are an error **(call)** |
| All types | An error. Which tables exist depends on the data **(call)** |
| `_sort` | `ORDER BY`. A repeating element sorts by its smallest value going up and its largest going down **(call)** |
| `_count`, `first 10` | `LIMIT`, with a note that only the first rows are kept **(call)** |
| `_maxresults` (R5) | `LIMIT` |
| Compartment | The compartment's parameters for the type, joined with `OR` |
| Chain | A semi-join: the typed id `IN (SELECT id` from the target table `...)`. Nothing inside refers to a row outside it, because BigQuery refuses another table inside a correlated subquery that it cannot de-correlate |
| `_has` | A semi-join: the row's id `IN (SELECT` the typed id from the other table `...)`, uncorrelated in the same way |
| `_filter` | The same tree in `WHERE`. Operators that need terminology (`ss`, `sb`, `in`, `ni`, `re`) are errors |
| `_id`, `_lastUpdated`, `_tag`, `_profile`, `_security`, `_source` | The `id` and `meta` columns |

These are errors, with a new code `not-in-sql`, because SQL on Google's tables cannot give them or because they
need terminology **(call)**: `_include` and `_revinclude` on records, `_contained`, `_containedType`, `_summary`
other than `count`, `_content`, `_text`, `_list`, `_query`, `near`, `_graph`, `_score`, and `:in`, `:not-in`,
`:above` and `:below` on tokens. `_total`, `_format` and `_pretty` do not change the match. They are left out of
the SQL, with a note. So are `_include` and `_revinclude` on a count, which brings in nothing.

A column path of a type that FHIR does not search for the parameter's type is left out with no message, such as a
string, an Age or a Range for a date. A path of a type that FHIR searches and SQL cannot, such as a Timing for a date,
is left out with a warning **(call)**.

By parameter type:

| Type | SQL |
|---|---|
| token | The code, Coding, CodeableConcept or Identifier fields, through `UNNEST` where they repeat. `:text` matches `text` and `coding.display` as a string search does. `:of-type` uses `identifier.type`. `:not` also matches records with no value, as FHIR does |
| string | Starts with, ignoring case and accents, as the specification says. `:exact` is equality. `:contains` is a substring match with `STRPOS` on the folded text. It needs no escaping |
| date | The stored value as a range by its precision, compared with the search range by the specification's prefix rules. See the date rules below |
| number, quantity | Ranges from the precision of the written value, as the specification says: `5.4` means 5.35 up to 5.45. A stored FLOAT64 is a point. Its precision comes from the digits of the search number only. A unit with no system matches `code` or `unit`. `ap` is plus or minus 10% |
| reference | The typed id, such as `subject.patientId`, for a typed or relative reference. An absolute URL to another server uses `reference`. A `Reference(Any)` element is a `not-in-sql` error until it is checked **(call)**. See Google's layout. `:identifier` uses the reference's `identifier` |
| uri | Equality. `:below` and `:above` work on path segments: `http://a/b` is below `http://a` and `http://ab` is not |
| composite | Both parts on the same element, inside one `EXISTS` |
| `:missing` | `IS NULL` or an empty array. Only the paths of the types that FHIR searches for the parameter count. A Timing column counts for a date. A `string` for a date does not. On a reference narrowed to some types, an absolute URL to an allowed type counts as a value |

Date rules:

- Google stores `date` and `dateTime` as the text written, at any precision: `1975`, `2020-03`, `2024-01-10`,
  `2024-01-10T09:10:00Z`.
- A search value with no time is compared with the stored value's date as written, ignoring its time zone. This
  matches the grouping rule. The specification leaves the time zone of a date-only search to the server.
- A search value with a time is compared as an instant. R4 requires a time zone on any stored value with a time,
  so both sides are instants.
- `instant` elements and `meta.lastUpdated` are TIMESTAMP columns. A date-only search compares them in UTC, with
  a note **(call)**.
- A Period uses `start` and `end`. A missing end is open.

### Google's layout

A test export of synthetic R4 resources (`ANALYTICS_V2`, recursion depth 2) showed this:

- There is one table for each resource type, named after the type. A type has a table only once it has records.
- Every core element of the type is a column, used or not.
- `date`, `dateTime` and `time` are STRING, as written. `instant` is TIMESTAMP. `decimal` is FLOAT64, `integer`
  is INT64 and `boolean` is BOOL.
- Lists are ARRAY. Complex types are STRUCT, with their fields in alphabetical order.
- A choice element is a STRUCT with a field for each allowed type, in lower camel case: `value.quantity.value`,
  `value.codeableConcept`, `effective.dateTime`, `effective.period`, `deceased.boolean`.
- A Reference has `reference`, `type`, `display` and `identifier`. It also has a typed id field for each target
  type of the element: `Observation.subject` has `patientId`, `groupId`, `deviceId` and `locationId`. When a
  reference is parsed into a typed id, `reference` is NULL. `reference` keeps only what was not parsed, such as
  `#med1` or an absolute URL to another server. Joins use the typed ids. Whether Google parses an absolute URL on
  the store's own base into a typed id is not checked. A `Reference(Any)` element, such as `Observation.focus`, has
  one `resourceId` field in place of typed ids. How Google fills `resourceId` and `type` for a relative reference
  there is not checked yet.
- There is no `extension` column. Each extension is a column named after the last segment of its URL, with `-`
  changed to `_`. Its type is `ARRAY<STRUCT<value STRUCT<...>>>`, holding only the value types and fields that
  the data used. A nested extension becomes a nested array named by its URL, such as `ombCategory` inside a race
  extension. An extension on a primitive goes in a column named after the element with a leading underscore:
  `_birthDate.patient_birthTime.value.dateTime`. An extension on a complex element is a field of that element's
  struct: `identifier.Extension_UKCore_NHSNumberVerificationStatus`.
- When two extension URLs on one element end with the same segment, each column was seen named after its whole URL
  without the scheme, with `.`, `/` and `-` changed to `_`: `http://example.org/a/shared-name` becomes
  `example_org_a_shared_name`. They were not merged. Ports, `_`, query strings and `https` were not tried.
- For an extension ending in `gender` on a Patient, no column exists for it. Whether Google drops it or merges it
  into the core field is not known. Nested structs were not tried.
- An extension's `valueInteger` is stored as FLOAT64.
- `contained` is `ARRAY<STRING>` of JSON. It exists only when records had contained resources.
- Every table has a `commitTimestamp` TIMESTAMP column, even after a batch export.
- Recursive types stop at the depth: `identifier.assigner.identifier.assigner` has only `display`,
  `organizationId`, `reference` and `type`.
- `end`, `range` and `when` are reserved words and are quoted with backticks.

So UK Core's `Extension-UKCore-EthnicCategory` becomes `Extension_UKCore_EthnicCategory`. The capitals stay
(check 1).

### Layout data

`tools/HotSearch.DataGen` already loads the structure definitions and resolves each search parameter's
expression to element paths (`StructureIndex`, `PathResolver`). It also writes a layout file for each version,
embedded in `HotSearch.BigQuery` the way the core embeds its data files **(call)**. The file holds:

- for each resource type, the core columns at depth 2, with whether each step repeats and the BigQuery type;
- for each search parameter, the column paths of its expression, after Google's rules: choice types, a typed id
  for each target type, and an extension URL turned into its column.

A parameter whose expression cannot be resolved to columns has no SQL. Using it is a `not-in-sql` error. The
generator prints the list, as it does now for unresolved expression parts.

A dataset exported with a deeper recursion depth has more columns, which do no harm. A path deeper than depth 2
needs the column list **(call)**.

### Extension columns with no mapping

Code that uses the library can add custom search parameters through `ExtraParameters`. When a parameter's
expression names an extension by its URL, as `extension('<url>')` or `extension.where(url = '<url>')`, its column
comes from Google's rule. So:

```
Patient.extension('https://fhir.hl7.org.uk/StructureDefinition/Extension-UKCore-EthnicCategory').value
```

gives `Extension_UKCore_EthnicCategory.value.codeableConcept`, because that is the value field the data has.

Google keeps only the value fields that the data used. Where the expression names the value type (`.value as
CodeableConcept`, `.value.ofType(CodeableConcept)`), Hotsearch uses that field. Where it does not, Hotsearch
uses the fields that the column list shows for the parameter's type. With no column list, that parameter is an
error that asks for the column list or a mapping **(call)**.

Google keeps two extensions whose URLs end the same way apart by naming each after its whole URL (check 2). So an
extension's column name depends on which other extensions the data holds. With a column list, Hotsearch uses
whichever of the two names the list has. With no column list, it uses the short name, with the warning
`extension-name-assumed`. The warning says that the name assumes no other extension URL on that element ends the
same way **(call)**. An extension whose short name is a
core element's name had no column (seen for `gender` on Patient). A parameter on one is a `not-in-sql` error **(call)**.

### Mappings

A mapping points a search parameter at a column in Google's table for a resource type. It is for data that does
not follow Google's naming. It is also how the command line and the browser tool add parameters, since neither
can add custom parameters today.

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

The second and third entries show a complex extension. UK Core's death notification status has the
sub-extensions `deathNotificationStatus` (a CodeableConcept) and `systemEffectiveDate` (a dateTime). Each
becomes a nested column.

- A mapping can point a known parameter, built in or from `ExtraParameters`, at a different column. It can also
  add a parameter that only SQL output uses. FHIR output does not know such a parameter. Using it there is the
  usual unknown-parameter error.
- A new parameter needs a `type`: token, string, date, number, quantity, reference or uri. A known parameter
  takes its type from its definition. A `type` that disagrees with that is an error.
- A mapped parameter works anywhere a built-in one does, in filters and in breakdowns.
- A mapping wins over the column Hotsearch would choose.
- Hotsearch knows a column's shape from its path. In an extension path, every extension level repeats and the
  last step names the value type (`codeableConcept`, `string`, `quantity`). A core path takes its shape from the
  FHIR definitions. Any other column needs the column list. Without it, that mapping is an error that says so.
- These are errors when the mappings are read, before any sentence is translated:
  - an unknown resource type;
  - two mappings for the same parameter on the same resource;
  - a new parameter with no type;
  - a column type that cannot be compared the way the parameter needs, such as a token on a FLOAT64 column;
  - a path that is missing from the column list, when one is given.
- The library takes mappings as an option, with a parser for the file. The command line takes `--mapping <file>`.
  The browser tool has a box to paste the file into.

### Column list

The column list is optional. It is the result of this query, saved as CSV or JSON **(call: both)**:

```sql
SELECT table_name, field_path, data_type
FROM `my-project.fhir_export`.INFORMATION_SCHEMA.COLUMN_FIELD_PATHS
```

With it, Hotsearch checks that every column it uses exists. It also learns the shape of columns that it cannot
type from the FHIR definitions, such as a column that someone added. Without it, a missing column is an error
from BigQuery when the SQL runs. That failure is loud. It is not a silent wrong answer.

### Streaming

Google streams each change into the tables. Its documentation describes views that hold only the current
version of each resource. With the stream option, Hotsearch queries those views **(call)**. The view names, how
history and deletes appear, and whether `commitTimestamp` matters are **(to check)** before streaming ships.

For batch exports, Hotsearch assumes one row for each resource. An export with `WRITE_APPEND` adds rows for the
same resource each time it runs. The package README says to use `WRITE_TRUNCATE` or streaming **(call)**.

### Safety of the SQL

- The output is always one `SELECT` statement.
- Identifiers come only from the layout, the mappings, the column list and the dataset option, never from the
  sentence. Each one is checked against BigQuery's naming rules. The table path is always quoted with backticks.
  A field name is quoted only when it is a reserved word. The dataset option and mapping paths are checked when the
  options are built.
- Values appear only as literals in the readable form and as query parameters in the parameterized form. A string
  literal is in single quotes. `\` and `'` are escaped with a backslash. Control characters are written as
  `\uXXXX` escapes **(call)**.
- The SQL has no comments. It never carries the English.

### What the caller sees

```csharp
var translator = new BigQueryTranslator(FhirVersion.R4, new BigQueryOptions
{
    Dataset = "my-project.fhir_export",           // optional
    Mappings = ColumnMappings.Parse(mappingJson), // optional
    Columns = ColumnList.Parse(columnCsv),        // optional
    Source = BigQuerySource.Export,               // or Stream
});

BigQueryTranslation result = translator.Translate("how many patients by gender");
// result.Outcome   Success, Ambiguous or Failed
// result.Request   the SearchRequest
// result.Sql       Readable (values inlined) and Parameterized (@p1, @p2) text, with Parameters (name, type, value)
// result.Readings  when ambiguous: each reading's English, request and SQL
// result.Messages  as in the core, with the core's messages and the SQL writer's

BigQueryTranslation fromQuery = translator.TranslateQuery("Patient?birthdate=gt1980&_summary=count");
```

The names are proposals **(call)**. Bad input never throws. Bad options, such as a malformed mapping file or
dataset name, throw when they are built. Those messages name the mapping entry but never quote request text.

Both SQL forms run as they are. The readable form is for people. The parameterized form is for programs.

**Command line:**

```
hotsearch sql "how many patients by gender"
hotsearch sql "Patient?birthdate=gt1980&_summary=count" --dataset my-project.fhir_export --mapping mappings.json --columns columns.csv
```

- Options: `--dataset`, `--mapping`, `--columns`, `--stream`, and `--parameterized` to print the parameterized
  form and its parameters. `--fhir` works as it does now.
- `--server` with `sql` is an error **(call)**. Server profiles describe FHIR servers.
- Text that starts like a FHIR query is read as one, by the rule the browser tool uses now **(call)**.
- Exit codes are as now.

**Browser tool:** a choice between FHIR query and BigQuery SQL output. Settings for the dataset, the mapping
file and the column list, pasted in or loaded from a file, kept the way the tool keeps its other settings. A
breakdown sentence with FHIR output shows the `breakdown-needs-sql` error, with a way to switch to SQL.

### Messages

New messages, with codes and wording left to the builder:

- Error, core: a breakdown with FHIR output (`breakdown-needs-sql`).
- Errors, core: a breakdown with no measure (`breakdown-needs-measure`), a parameter that cannot be grouped
  (`cannot-group`) or measured (`cannot-measure`).
- Error, core: a sort, page size, include, other result option or several types with a breakdown
  (`not-with-breakdown`).
- Note, core: `by month` with no date named used one of several dates of the type (`group-date`).
- Error: a part of the request with no SQL (`not-in-sql`).
- Error: a column that the column list does not have.
- Error: an extension parameter whose value field is not known (no value type in the expression and no column
  list).
- Error: a measure on a parameter with several values for one record, with no condition that picks out a part
  (`measure-needs-part`).
- Warning (`extension-name-assumed`): an extension column named with no column list, whose name assumes that no
  other extension URL on that element ends the same way.
- Note: a record with several values counts in each of their groups (`counts-in-each-group`).
- Note: dates too short for the grouping went in the none row (`date-too-short`).
- Note: periods are grouped by when they start (`period-by-start`).
- Note: Timing dates went in the none row (`timing-not-grouped`).
- Note: values that are not a single number, such as ranges, are left out of the measure
  (`not-a-single-number`).
- Note: a reference that is not to a record is in the none row (`reference-not-grouped`).
- Note: `top N` over a measure with a group for each unit ranks across the units (`ranked-across-units`).
- Note: a TIMESTAMP column is compared or grouped in UTC.
- Note: `LIMIT` keeps only the first rows. FHIR's `_count` is a page size.
- Note: `_total`, `_format` or `_pretty` was left out.

## To check before building

Each check needs a test export from a synthetic FHIR store. For each export, the Healthcare service agent is
given BigQuery roles for the length of the export and they are removed afterwards. The owner agrees to that each
time.

1. **UK Core.** Synthetic records with an NHS number and its verification status, ethnic category, birth sex,
   death notification status, and observations coded in SNOMED CT. This shows whether the capitals in
   `Extension-UKCore-EthnicCategory` are kept. It also shows where an extension on `Patient.identifier` goes,
   such as UK Core's NHS number verification status.
   **Done 2026-12-17.** The capitals stay. The identifier's extension is the field
   `identifier.Extension_UKCore_NHSNumberVerificationStatus`. Nested extensions are nested arrays:
   `Extension_UKCore_DeathNotificationStatus.deathNotificationStatus.value.codeableConcept`. Extension value
   structs hold only the fields the data used (a coding had `code`, `display` and `system`).
2. **Clashes.** Two extension URLs whose last segments are the same. An extension whose last segment is the name
   of a core element, such as `gender`.
   **Done 2026-12-17.** The two were kept apart, each named after its whole URL. The `gender` extension had no
   column. See [Google's layout](#googles-layout).
3. **Every R4 resource type.** One synthetic record of each type. Its column list is committed as the fixture
   that the generated layout is tested against. It holds names and types only. This also shows how
   `Reference(Any)` elements and absolute URL references are stored.
   **Done 2026-12-17.** All 146 types exported. An absolute URL to another server stays in `reference` with the
   typed ids NULL. One on the store's own base is not checked. A `Reference(Any)` element has `display`,
   `identifier`, `reference`, `resourceId` and `type`. How a relative reference fills `resourceId` and `type` there
   needs a record with one, which this export did not have.
4. **Streaming.** A stream from the test store, with an update and a delete. This shows the table and view
   names, history rows and deletes.
   **Done 2026-12-18.** The table of a type is named after the type and holds a row for each version. The view is
   the type followed by `View`, such as `PatientView`. It keeps the latest version of each id by `meta.lastUpdated`
   and then `commitTimestamp`. It leaves out an id whose latest version has a tag with the code `DELETE` of any
   system. A delete adds a row to the table that repeats the last content with that tag. Google adds one tag to every
   version. It has no system and no display. Its code is `CREATE`, `UPDATE` or `DELETE`. The view keeps the tags of
   `CREATE` and `UPDATE`. `commitTimestamp` is the same as `meta.lastUpdated` and differs between versions.
5. **STU3 and R5.** One test export of each, before that version ships.
   **Done 2026-12-18.** `ANALYTICS_V2` works for both: 117 STU3 types and 158 R5 types. `integer64` is `INT64`. A
   `CodeableReference` is a struct of `concept` and `reference`. Its `reference` has `display`, `identifier`,
   `reference`, `resourceId` and `type`, as a `Reference(Any)` has. It has no typed ids. STU3 Money has the fields of
   a Quantity. A STU3 reference has no `type`. Other rules are the same as R4's.

## How we know it works

- The generated R4 layout equals the fixture from check 3 for every core column. Extension and contained columns
  are left out of that comparison.
- Every example in this document gives the expected SQL.
- A generated test makes SQL for every parameter of every concrete R4 resource and checks that each column it
  uses is in the layout. Parameters with no SQL are listed, with the reason, in `docs/bigquery-coverage.md`.
- `docs/bigquery-coverage.md` also lists each part of the R4 search page with its SQL or its error.
- A manual check tool under `tools/`, never run in CI **(call)**:
  - sends generated SQL to BigQuery as dry runs, which are free and check syntax and columns, against the
    dataset from check 3;
  - runs a list of FHIR searches on the synthetic store and compares the ids with the SQL's results on its export.
  It takes the project and dataset as arguments and keeps nothing.
- Values with quotes, backslashes, backticks, new lines and other characters never leave their literal. This is
  a fuzz test.
- Random text never throws and never hangs.

## Order

1. Checks 1 to 3. Then the layout generator and its fixture test.
2. Records and counts: every parameter type, chains, `_has`, compartments, sort and limit; mappings and the
   column list; the command line and the browser tool.
3. Breakdowns: the core model, the English parser and writer, and the FHIR error. Then the SQL.
4. `_filter` in SQL.
   **Built 2026-12-18** (R242 to R246). The tree is a WHERE of tests that each type's writer gives. A NOT is
   `NOT IFNULL(..., FALSE)`. A test that SQL leaves out under an odd number of NOTs is an error. The filter-only names
   of the R4 page have SQL where their children share one element. English with `or` between parameters gives a
   `_filter`.
5. Streaming, after check 4.
   **Built 2026-12-18** (R247 and R248). `BigQueryOptions.Source` is `Export` or `Stream`. With `Stream` every table is
   the view of its type. Google's operation tags are never the user's. The command line has `--stream`. The tool has a
   setting for it. The check tool has `stream`, `history` and `--stream yes`.
6. STU3 and R5, after check 5.
   **Built 2026-12-18** (R249 and R250). The layouts come from the generator and equal the fixtures of check 5. R5 has
   no SQL for its own modifiers and for `_in`. The filter-only names have none in STU3 and R5. The generator also
   writes minimal bundles of each version for the check tool. That is not in this document. The command line has
   `--fhir stu3|r4|r5` for `sql`. The `dry-run` of the check tool has it too.
7. Packages are published only when the owner asks, as for the core. `release.yml` packs the new package too.

## Left to the builder

Class, file and message names, message wording, the layout of the SQL text, output column names, synonyms for
breakdown phrases, the exact SQL for date and number ranges, the layout file format, and the order of work
inside each step. New decisions go in `docs/decisions.md` with R numbers, as now.
