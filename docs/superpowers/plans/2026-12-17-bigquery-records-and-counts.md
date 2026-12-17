# BigQuery SQL: Records and Counts Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** A new package, `HotSearch.BigQuery`, that turns English or a FHIR query into one BigQuery SQL statement
for Google's `ANALYTICS_V2` tables, for records and counts, with column mappings, an optional column list, a `sql`
command and SQL output in the browser tool.

**Architecture:** `tools/HotSearch.DataGen` also writes a layout file per FHIR version: every core column of
Google's tables and the column paths of every search parameter. The package embeds it. `BigQueryTranslator` runs
the core's `SearchTranslator` (English) or `Explain` (a query) and hands each `SearchRequest` to an internal
`RequestWriter`. `SqlText` builds the readable and the parameterized SQL together. A value is never written
anywhere but a literal or a parameter. A manual tool, `tools/HotSearch.BigQueryCheck`, loads synthetic data into a
test FHIR store, exports it and checks generated SQL against BigQuery. It never runs in CI.

**Tech Stack:** .NET 10, C# 14, xUnit, Blazor WebAssembly (browser tool), BigQuery and Cloud Healthcare REST APIs
(check tool only).

**Spec:** `docs/superpowers/specs/2026-12-17-bigquery-sql-design.md`. This plan covers the spec's Order steps 1 and
2. Breakdowns (step 3) get their own plan. `_filter`, streaming and STU3/R5 (steps 4 to 6) get a third.

## Global Constraints

- .NET 10, C# 14, nullable on, warnings as errors, no package dependencies. `HotSearch.BigQuery` depends only on
  `HotSearch`. The core library (`src/HotSearch`) does not change in this plan.
- Released with the core, at the same version, by the same tag.
- The repository is public. Test data and fixtures are synthetic. Examples use UK Core and SNOMED CT.
- Messages never repeat a value (R196). Request text never goes in a log, a file or a network call.
- The output is always one `SELECT` statement. Identifiers come only from the layout, the mappings, the column list
  and the dataset option, never from the sentence. Values appear only as literals (readable form) and query
  parameters (parameterized form).
- For records and counts, the SQL finds the same resources that the FHIR query finds on a server that follows the
  specification. Where it cannot, a message says so. Two `_has` conditions stay two `EXISTS` tests.
- Bad input never throws. Bad options throw `ArgumentException` when they are built. Those messages name the
  mapping entry or the column list line but never quote request text.
- Prose in docs, comments and messages: short sentences with no comma before a joining word (", and", ", so",
  ", but", ", or", ", then", ", yet").
- Public text never names the owner's Google Cloud project, datasets or stores. The check tool takes them as
  arguments.
- Each test export needs the owner's OK first. Granting the Healthcare service agent BigQuery roles is done by hand
  and only for the export. The roles are removed straight after. Only the synthetic test store is ever exported.
- Work is committed and pushed straight to `main`. No pull requests.
- A decision that the code names goes in `docs/decisions.md` with the next free R number (`DecisionsTests` checks
  this).

## Review Focus

- A value with `'`, `\`, a backtick, a new line or a non-Latin character, in English or in a query: it stays inside
  its literal or parameter. The readable SQL still runs (Task 4 fuzz test, Task 8 end-to-end test).
- English with two readings, where one reading has no SQL: the other reading keeps its SQL. The outcome stays
  `Ambiguous` (Task 14 test).
- Stored dates of mixed precision (`1975`, `2020-03`, `2024-01-10T23:30:00-05:00`) against date-only and
  date-time searches: ranges by precision, date-only searches by the date as written (Task 9 tests).
- A parameter whose expression has a `where(...)` that the generator cannot turn into a column condition: the
  parameter has no SQL (`not-in-sql`). It never gives a wider match (Task 5 test).
- A mapping file with a duplicate, an unknown resource, a new parameter with no type, or a type that disagrees with
  the built-in one: an `ArgumentException` that names the entry (Task 16 tests).

---

## File Structure

```
src/HotSearch.BigQuery/
  HotSearch.BigQuery.csproj      package; embeds Data/*.json; InternalsVisibleTo HotSearch.BigQuery.Tests
  README.md                      package README
  BigQueryTranslator.cs          public entry point
  BigQueryOptions.cs             public options
  BigQueryTranslation.cs         public results: BigQueryTranslation, SqlReading, SqlQuery, SqlParameter
  BigQueryMessageCodes.cs        public message codes
  ColumnMappings.cs              public: ColumnMapping, ColumnMappings
  ColumnList.cs                  public: ColumnList
  Layout/Layout.cs               internal: reads Data/<version>.json
  Layout/LayoutModel.cs          internal: ColumnPath, ColumnStep, StepCondition, FieldShape
  Layout/ExtensionPaths.cs       internal: extension expressions of extra parameters to column paths
  Sql/SqlText.cs                 internal: readable and parameterized text built together
  Sql/Names.cs                   internal: name and dataset checks, reserved words
  Writing/RequestWriter.cs       internal: SearchRequest to SQL and messages
  Writing/Links.cs               internal: chains, _has, compartments
  Writing/TokenSql.cs, StringSql.cs, UriSql.cs, DateSql.cs, NumberSql.cs, ReferenceSql.cs, CompositeSql.cs
  Data/r4.json                   generated layout
src/Shared/QueryLook.cs          linked into HotSearch.Cli and HotSearch.Demo
tests/HotSearch.BigQuery.Tests/
  HotSearch.BigQuery.Tests.csproj, Sql.cs (helpers), FixedClock.cs
  Fixtures/r4-columns.csv, uk-core-columns.csv, clash-columns.csv
  SqlTextTests.cs, LayoutTests.cs, TranslatorTests.cs, TokenTests.cs, StringTests.cs, DateTests.cs,
  NumberTests.cs, ReferenceTests.cs, CompositeTests.cs, ResultOptionTests.cs, ColumnListTests.cs,
  ExtensionTests.cs, MappingTests.cs, CoverageTests.cs
tools/HotSearch.DataGen/         + BigQueryLayoutWriter.cs, MinimalBundleWriter.cs; Program.cs, StructureIndex.cs change
tools/HotSearch.BigQueryCheck/   manual check tool: Program.cs, Google.cs, Bundles/uk-core.json, Bundles/clashes.json,
                                 compare-queries.txt
docs/bigquery-coverage.md        every R4 search feature: its SQL or its error
```

---

### Task 1: Synthetic bundles for the test exports

**Files:**
- Modify: `tools/HotSearch.DataGen/StructureIndex.cs` (`ElementInfo` gains `int Min`), `tools/HotSearch.DataGen/Program.cs`
- Create: `tools/HotSearch.DataGen/MinimalBundleWriter.cs`
- Create: `tools/HotSearch.BigQueryCheck/Bundles/uk-core.json`, `tools/HotSearch.BigQueryCheck/Bundles/clashes.json`

**Interfaces:**
- Produces: `dotnet run --project tools/HotSearch.DataGen -- --minimal-bundle <file>` writes an R4 transaction
  bundle with one resource of each concrete R4 resource type. Each resource has `id` `min-<type in lower case>` and
  only its required elements (min ≥ 1). A required choice element takes its first type. A required code with a
  required binding takes the first code of its value set. A Reference is `{"display": "synthetic"}`. Other
  values are the smallest valid value of their type (`"x"`, `0`, `true`, `"2024-01-10"`, `{"text": "x"}`).

- [ ] **Step 1: Add `Min` to `ElementInfo`**, read from `min` in the snapshot (0 when absent).
- [ ] **Step 2: Write `MinimalBundleWriter.Write(StructureIndex structures, ValueSetIndex valueSets, string path)`** and the
  `--minimal-bundle` switch in `Program.cs`. The R4 definitions are downloaded as now. Nothing else is written.
- [ ] **Step 3: Run it**

  Run: `dotnet run --project tools/HotSearch.DataGen -- --minimal-bundle tools/HotSearch.BigQueryCheck/Bundles/all-types.json`
  Expected: a bundle with one entry for each concrete R4 type (the count matches `structures.Resources` that are not abstract).
- [ ] **Step 4: Write `uk-core.json` by hand**: a transaction bundle of synthetic R4 resources (ids start `uk-`):
  - Patient `uk-pat-1`: identifier with system `https://fhir.nhs.uk/Id/nhs-number`, value `9000000009` and the
    extension `https://fhir.hl7.org.uk/StructureDefinition/Extension-UKCore-NHSNumberVerificationStatus`
    (valueCodeableConcept); the extensions `Extension-UKCore-EthnicCategory` (valueCodeableConcept),
    `Extension-UKCore-BirthSex` (valueCodeableConcept) and `Extension-UKCore-DeathNotificationStatus` with the
    sub-extensions `deathNotificationStatus` (valueCodeableConcept, system
    `https://fhir.hl7.org.uk/CodeSystem/UKCore-DeathNotificationStatus`, code `2`) and `systemEffectiveDate`
    (valueDateTime).
  - Observations coded in SNOMED CT: heart rate 364075005 (valueQuantity, `effectiveDateTime` with a time zone),
    systolic blood pressure 271649006 (valueQuantity, `effectivePeriod`), a blood pressure panel with components
    271649006 and 72313002 (diastolic), and one with `subject.reference` an absolute URL.
  - An Encounter with a `period` that spans two months.
- [ ] **Step 5: Write `clashes.json` by hand**: a Patient `clash-1` with two extensions whose URLs end in the same
  segment (`http://example.org/a/shared-name`, `http://example.org/b/shared-name`, different value types) and one
  extension whose URL ends in `gender`.
- [ ] **Step 6: Commit**

```bash
git add tools/HotSearch.DataGen tools/HotSearch.BigQueryCheck/Bundles
git commit -m "Write synthetic bundles for the BigQuery test exports"
```

---

### Task 2: Check tool: load, export and columns

**Files:**
- Create: `tools/HotSearch.BigQueryCheck/HotSearch.BigQueryCheck.csproj` (Exe, not packable), `Program.cs`, `Google.cs`
- Modify: `HotSearch.slnx` (add under `/tools/`)

**Interfaces:**
- Produces, all with `--project <id> --location <region>`:
  - `load --dataset <healthcare dataset> --store <fhir store> --bundle <file>`: POSTs the transaction bundle.
  - `export --dataset <healthcare dataset> --store <fhir store> --to <bigquery dataset>`: starts
    `fhirStores.export` with `schemaType` `ANALYTICS_V2`, `recursiveStructureDepth` 2 and `writeDisposition`
    `WRITE_EMPTY`. It waits for the operation to finish.
  - `columns --to <bigquery dataset> --out <csv>`: writes `table_name,field_path,data_type` from
    `INFORMATION_SCHEMA.COLUMN_FIELD_PATHS`, ordered by table then path, all pages.
- `Google.cs`: `static Task<string> TokenAsync()` runs `gcloud auth print-access-token`. Requests use
  `HttpClient` only. No Google SDK package.

- [ ] **Step 1: Write the three commands.** An error prints the HTTP status and Google's error message. The tool then
  exits with 1.
- [ ] **Step 2: Build**

  Run: `dotnet build tools/HotSearch.BigQueryCheck`
  Expected: Build succeeded, 0 warnings.
- [ ] **Step 3: Commit**

```bash
git add tools/HotSearch.BigQueryCheck HotSearch.slnx
git commit -m "Add a manual tool for BigQuery test exports"
```

---

### Task 3: Run checks 1 to 3 (needs the owner)

**Files:**
- Create: `tests/HotSearch.BigQuery.Tests/Fixtures/r4-columns.csv`, `uk-core-columns.csv`, `clash-columns.csv`
- Modify: `docs/superpowers/specs/2026-12-17-bigquery-sql-design.md` (replace **(to check)** items 1 to 3 with what was found)

- [ ] **Step 1: Ask the owner** for the project, region, Healthcare dataset and synthetic test store. Ask for their OK
  to grant the Healthcare service agent `roles/bigquery.jobUser` on the project and WRITER on three new BigQuery
  datasets. Do nothing more until they say yes.
- [ ] **Step 2: Load and export each bundle** into its own new BigQuery dataset with `load` and `export`: the
  all-types bundle, `uk-core.json` and `clashes.json`.
- [ ] **Step 3: Remove both grants** and check that the service agent has only the roles it had before.
- [ ] **Step 4: Write the three fixtures** with `columns`. Keep only the tables of each bundle's own resources.
- [ ] **Step 5: Record the findings in the spec**: whether capitals in `Extension-UKCore-EthnicCategory` are kept;
  where `Patient.identifier`'s extension goes; what Google does with two URLs that end the same way and with an
  extension named `gender`; how an absolute URL reference and a `Reference(Any)` element are stored.
- [ ] **Step 6: Commit and push**

```bash
git add tests/HotSearch.BigQuery.Tests/Fixtures docs/superpowers/specs/2026-12-17-bigquery-sql-design.md
git commit -m "Record what the BigQuery test exports showed"
git push origin main
```

---

### Task 4: Package, test project and safe SQL text

**Files:**
- Create: `src/HotSearch.BigQuery/HotSearch.BigQuery.csproj`, `README.md` (one paragraph for now), `Sql/SqlText.cs`, `Sql/Names.cs`,
  `BigQueryTranslation.cs` (only `SqlQuery` and `SqlParameter` here)
- Create: `tests/HotSearch.BigQuery.Tests/HotSearch.BigQuery.Tests.csproj`, `SqlTextTests.cs`
- Modify: `HotSearch.slnx`, `.github/workflows/release.yml` (pack loop: `src/HotSearch src/HotSearch.BigQuery src/HotSearch.Cli`)

**Interfaces:**
- Produces:
  - `public sealed record SqlParameter(string Name, string Type, string Value);` (`Type` is `STRING`, `FLOAT64`,
    `INT64`, `BOOL`, `DATE` or `TIMESTAMP`; `Name` is `p1`, `p2` and so on)
  - `public sealed record SqlQuery(string Readable, string Parameterized, IReadOnlyList<SqlParameter> Parameters);`
  - `internal enum SqlType { String, Float64, Int64, Bool, Date, Timestamp }`
  - `internal sealed class SqlText { SqlText Sql(string fixedText); SqlText Table(string? dataset, string resourceType); SqlText Field(string name); SqlText Value(string value, SqlType type); SqlQuery ToQuery(); static string Quote(string value); }`
  - `internal static class Names { static bool IsField(string name); static bool IsDataset(string name); static bool IsReserved(string name); }`
- Rules: `Table` writes `` `dataset.Type` `` or `` `Type` `` with no dataset. `Field` writes the name bare. It uses
  backticks when the name is a BigQuery reserved keyword (the list at
  https://cloud.google.com/bigquery/docs/reference/standard-sql/lexical#reserved_keywords). It throws for a name
  that `IsField` rejects. `Value` writes a literal into the readable text and `@pN` into the parameterized text.
  Literals: STRING `'…'`; FLOAT64 and INT64 as invariant text; BOOL `TRUE`/`FALSE`; `DATE '…'`; `TIMESTAMP '…'`.
- Table paths are always in backticks. Field names are in backticks only where BigQuery needs it, as in the spec's
  example SQL.

- [ ] **Step 1: Write the failing tests**

```csharp
[Theory]
[InlineData("O'Brien", @"'O\'Brien'")]
[InlineData(@"back\slash", @"'back\\slash'")]
[InlineData("line\nbreak", @"'line\u000Abreak'")]
[InlineData("tick`", "'tick`'")]
[InlineData("Zoë", "'Zoë'")]
public void A_string_literal_is_quoted_and_escaped(string value, string expected) =>
    Assert.Equal(expected, SqlText.Quote(value));

[Fact]
public void Random_strings_never_leave_their_literal()
{
    var random = new Random(17);
    for (var i = 0; i < 10_000; i++)
    {
        var value = new string([.. Enumerable.Range(0, random.Next(0, 20)).Select(_ => (char)random.Next(0, 0x3000))]);
        var quoted = SqlText.Quote(value);
        Assert.Equal(value, Unquote(quoted)); // test helper: BigQuery's escapes, rejects an unescaped quote
    }
}

[Theory]
[InlineData("my-project.fhir_export", true)]
[InlineData("fhir_export", true)]
[InlineData("my-project.fhir_export.Patient", false)]
[InlineData("x`; DROP TABLE y; --", false)]
[InlineData("", false)]
public void Dataset_names_are_checked(string name, bool valid) => Assert.Equal(valid, Names.IsDataset(name));

[Fact]
public void Both_forms_are_built_together()
{
    var query = new SqlText().Sql("SELECT t.* FROM ").Table("my-project.fhir_export", "Patient").Sql(" AS t WHERE ")
        .Field("t").Sql(".").Field("end").Sql(" = ").Value("O'Brien", SqlType.String).ToQuery();
    Assert.Equal("SELECT t.* FROM `my-project.fhir_export.Patient` AS t WHERE t.`end` = 'O\\'Brien'", query.Readable);
    Assert.Equal("SELECT t.* FROM `my-project.fhir_export.Patient` AS t WHERE t.`end` = @p1", query.Parameterized);
    Assert.Equal([new SqlParameter("p1", "STRING", "O'Brien")], query.Parameters);
}
```

- [ ] **Step 2: Run them to see them fail**

  Run: `dotnet test tests/HotSearch.BigQuery.Tests --filter SqlTextTests`
  Expected: build errors for the missing types.
- [ ] **Step 3: Implement `SqlText`, `Names`, `SqlQuery` and `SqlParameter`.** `Quote` escapes `\` and `'` with a
  backslash. It writes every control character and every character outside printable Unicode as `\uXXXX` (upper
  case hex). A project id matches `[a-z][a-z0-9-]{4,28}[a-z0-9]`. A dataset id matches `[A-Za-z0-9_]{1,1024}`.
  A field matches `[A-Za-z_][A-Za-z0-9_]*`.
- [ ] **Step 4: Run the tests to see them pass**

  Run: `dotnet test tests/HotSearch.BigQuery.Tests --filter SqlTextTests`
  Expected: PASS.
- [ ] **Step 5: Commit**

```bash
git add src/HotSearch.BigQuery tests/HotSearch.BigQuery.Tests HotSearch.slnx .github/workflows/release.yml
git commit -m "Add the BigQuery package with safe SQL text"
```

---

### Task 5: The layout: generated, embedded and checked against the export

**Files:**
- Create: `tools/HotSearch.DataGen/BigQueryLayoutWriter.cs`
- Modify: `tools/HotSearch.DataGen/Program.cs` (R4 only: also write `src/HotSearch.BigQuery/Data/r4.json`)
- Create: `src/HotSearch.BigQuery/Layout/Layout.cs`, `Layout/LayoutModel.cs`, `src/HotSearch.BigQuery/Data/r4.json`
- Test: `tests/HotSearch.BigQuery.Tests/LayoutTests.cs` (needs Task 3's `r4-columns.csv`), `Fixture.cs`
  (`Fixture.Text(string name)` and `Fixture.Columns(string name)` returning `(Table, FieldPath, DataType)` rows;
  the test project copies `Fixtures/*` to its output)

**Interfaces:**
- Consumes: `StructureIndex`, `PathResolver` (DataGen).
- Produces the file format (keys in this order; `repeats` and `where` left out when false or null):

```json
{
  "version": "R4",
  "depth": 2,
  "types": { "HumanName": { "family": { "type": "string" }, "given": { "type": "string", "repeats": true } } },
  "resources": { "Patient": { "birthDate": { "type": "date" }, "deceased": { "type": ["boolean", "dateTime"] },
                              "contact": { "repeats": true, "fields": { "name": { "type": "HumanName" } } } } },
  "parameters": { "Observation": {
      "patient": { "paths": [ { "steps": [ { "name": "subject" } ], "type": "Reference", "targets": ["Patient"] } ] },
      "phone": { "unresolved": "Patient.telecom.where(system='phone' and use='home')" },
      "value-quantity": { "paths": [ { "steps": [ { "name": "value" }, { "name": "quantity" } ], "type": "Quantity" },
                                     { "steps": [ { "name": "value" }, { "name": "sampledData" } ], "type": "SampledData" } ] } } },
  "compartments": { "Patient": { "Observation": ["subject", "performer"] } }
}
```

- A step may carry `"where": { "path": "system", "equals": "phone" }`. The generator turns `where(resolve() is X)`
  into `targets`. It turns `where(<child> = '<literal>')` into a step condition. Any other `where` makes the
  parameter `unresolved` with that part. So does any expression part that `PathResolver` does not resolve. Common parameters (`_id`,
  `_lastUpdated`, `_tag`, `_profile`, `_security`, `_source`) are under `"Resource"`.
- Package side:
  - `internal sealed record StepCondition(string Path, string EqualsValue);`
  - `internal sealed record ColumnStep(string Name, bool Repeats, StepCondition? Where);`
  - `internal sealed record ColumnPath(ValueList<ColumnStep> Steps, string Type, ValueList<string> Targets);`
  - `internal sealed record ParameterColumns(IReadOnlyList<ColumnPath>? Paths, string? Unresolved);`
  - `internal sealed class Layout { static Layout For(FhirVersion version); IReadOnlyList<string> ResourceTypes { get; } ParameterColumns? Parameter(string resourceType, string code); IReadOnlyList<string> CompartmentParameters(string compartment, string resourceType); FieldShape? Shape(string resourceType, string fieldPath); IEnumerable<(string FieldPath, string DataType)> Rows(string resourceType); }`
  - `internal sealed record FieldShape(string BigQueryType, string? FhirType, bool Repeats);`
  - `Layout.For` throws `NotSupportedException` for STU3 and R5 in this plan.
- `Rows` walks the layout the way Google does: no `extension` or `modifierExtension`, choice types as structs with
  lower camel fields, Reference with `display`, `identifier`, `reference`, `type` and `<lowerCamel(target)>Id` for
  each target, recursion cut at `depth`, `commitTimestamp` on every table, struct fields in alphabetical order, and
  BigQuery type strings exactly as `INFORMATION_SCHEMA` writes them.

- [ ] **Step 1: Write the failing tests**

```csharp
[Fact]
public void Generated_layout_matches_the_export_for_every_table()
{
    var definitions = FhirDefinitions.For(FhirVersion.R4);
    var expected = Fixture.Columns("r4-columns.csv"); // (Table, FieldPath, DataType) rows
    foreach (var table in expected.Select(r => r.Table).Distinct())
    {
        // Extension and contained columns depend on the data. Only core columns are compared.
        var core = definitions.RootElements(table).Append("commitTimestamp").ToHashSet(StringComparer.Ordinal);
        Assert.Equal(
            expected.Where(r => r.Table == table && core.Contains(r.FieldPath.Split('.')[0]) && r.FieldPath != "contained")
                .Select(r => (r.FieldPath, r.DataType)).Order(),
            Layout.For(FhirVersion.R4).Rows(table).Order());
    }
}

[Fact]
public void A_reference_to_patients_becomes_the_typed_id()
{
    var paths = Layout.For(FhirVersion.R4).Parameter("Observation", "patient")!.Paths!;
    var path = Assert.Single(paths);
    Assert.Equal(["subject"], path.Steps.Select(s => s.Name));
    Assert.Equal(["Patient"], path.Targets);
}

[Fact]
public void A_where_that_is_not_understood_leaves_the_parameter_without_sql()
{
    // The forms the generator understands. Anything else in a where() must leave the parameter unresolved.
    var understood = new Regex(@"\.where\((resolve\(\) is [A-Za-z]+|[a-z][A-Za-z.]* ?= ?'[^']*')\)");
    var layout = Layout.For(FhirVersion.R4);
    foreach (var type in layout.ResourceTypes)
    foreach (var p in FhirDefinitions.For(FhirVersion.R4).ParametersFor(type))
    {
        if (p.Expression is { } expression && understood.Replace(expression, "").Contains(".where(", StringComparison.Ordinal))
        {
            Assert.Null(layout.Parameter(type, p.Code)?.Paths);
        }
    }
}
```
- [ ] **Step 2: Run them to see them fail**

  Run: `dotnet test tests/HotSearch.BigQuery.Tests --filter LayoutTests`
  Expected: FAIL (no layout file).
- [ ] **Step 3: Write `BigQueryLayoutWriter`** and run DataGen:
  `dotnet run --project tools/HotSearch.DataGen -- --out src/HotSearch/Definitions/Data`. Expected: the core's data
  files do not change (`git diff --stat src/HotSearch` is empty) and `src/HotSearch.BigQuery/Data/r4.json` is
  written. The console lists the unresolved parameters.
- [ ] **Step 4: Write `Layout` and the model.** Embed `Data/*.json` as `HotSearch.BigQuery.Data.<name>.json`.
- [ ] **Step 5: Run the tests until they pass.** Where `Rows` and the fixture differ, change the generator's rules,
  never the fixture.
- [ ] **Step 6: Commit**

```bash
git add tools/HotSearch.DataGen src/HotSearch.BigQuery tests/HotSearch.BigQuery.Tests
git commit -m "Generate Google's BigQuery layout from the FHIR definitions"
```

---

### Task 6: The translator: records, counts and what SQL cannot do

**Files:**
- Create: `src/HotSearch.BigQuery/BigQueryTranslator.cs`, `BigQueryOptions.cs`, `BigQueryMessageCodes.cs`, `Writing/RequestWriter.cs`
- Modify: `src/HotSearch.BigQuery/BigQueryTranslation.cs`
- Create: `tests/HotSearch.BigQuery.Tests/Sql.cs`, `FixedClock.cs`, `TranslatorTests.cs`

**Interfaces:**
- Consumes: `SqlText`, `Layout` (Tasks 4 and 5); `SearchTranslator.Translate`, `SearchTranslator.Explain` (core).
- Produces:
  - `public sealed record BigQueryOptions { string? Dataset { get; init; } ColumnMappings? Mappings { get; init; } ColumnList? Columns { get; init; } TranslatorOptions Translator { get; init; } = new(); }`
  - `public sealed record SqlReading(string English, SearchRequest Request, SqlQuery? Sql, IReadOnlyList<Message> Messages);`
  - `public sealed record BigQueryTranslation(Outcome Outcome, SearchRequest? Request, SqlQuery? Sql, IReadOnlyList<SqlReading> Readings, IReadOnlyList<Message> Messages);`
  - `public sealed class BigQueryTranslator { BigQueryTranslator(FhirVersion version, BigQueryOptions? options = null); BigQueryTranslation Translate(string text); BigQueryTranslation TranslateQuery(string query); }`
  - `public static class BigQueryMessageCodes { NotInSql = "not-in-sql"; MissingColumn = "missing-column"; UnknownValueField = "unknown-value-field"; LimitNotPage = "limit-not-page"; UtcDates = "utc-dates"; LeftOut = "left-out"; PartNotSearched = "part-not-searched"; }` (Task 15 may add `SharedExtensionColumn`.)
  - `internal sealed record WriteResult(SqlQuery? Sql, IReadOnlyList<Message> Messages, IReadOnlyList<(string Table, string FieldPath)> UsedColumns);`
  - `internal sealed class RequestWriter { RequestWriter(Layout layout, BigQueryOptions options, TimeProvider clock); WriteResult Write(SearchRequest request); }`
  - `internal sealed class WriterContext { Layout Layout { get; } ColumnList? Columns { get; } string? Dataset { get; } TimeProvider Clock { get; } string NextTableAlias(); string NextUnnestAlias(); void Use(string table, string fieldPath); void Add(Message message); }`
  - Later tasks add, per parameter type, `internal static bool TryWrite(WriterContext context, string row, ColumnPath path, ParameterCriterion criterion, SqlText sql)`
    in `Writing/<Kind>Sql.cs`. `row` is the alias of the table row (`t`, `t2`). It returns false after adding an
    error message. Until a type is written, its criteria give `not-in-sql`.
- Rules:
  - The text has one clause per line, joined with `\n`: `SELECT`, `FROM`, `WHERE` (later conditions start
    `  AND `), `ORDER BY`, `LIMIT`. The table alias is `t`. Inner aliases are `t2`, `t3` for tables and `c1`, `c2`
    for `UNNEST`, numbered in order of writing.
  - Writer messages have position 0 and length 0, as `ServerProfile.Check` gives.
  - The outcome is `Failed` when the core fails or when the one request has an error from the writer. When
    ambiguous, each reading has its own SQL or null with its error. The outcome stays `Ambiguous`.
  - `TranslateQuery` uses `Explain`. Its one reading has the explanation's English.

- [ ] **Step 1: Write the failing tests**

```csharp
[Fact]
public void A_search_by_id_gives_both_forms()
{
    var result = Sql.Query("Patient?_id=23");
    Assert.Equal(Outcome.Success, result.Outcome);
    Assert.Equal("SELECT t.*\nFROM `my-project.fhir_export.Patient` AS t\nWHERE t.id = '23'", result.Sql!.Readable);
    Assert.Equal("SELECT t.*\nFROM `my-project.fhir_export.Patient` AS t\nWHERE t.id = @p1", result.Sql.Parameterized);
    Assert.Equal([new SqlParameter("p1", "STRING", "23")], result.Sql.Parameters);
}

[Fact]
public void How_many_counts() =>
    Assert.Equal("SELECT COUNT(*) AS count\nFROM `my-project.fhir_export.Patient` AS t", Sql.English("how many patients").Sql!.Readable);

[Fact]
public void With_no_dataset_the_table_name_stands_alone() =>
    Assert.Equal("SELECT t.*\nFROM `Patient` AS t", Sql.Query("Patient", new BigQueryOptions()).Sql!.Readable);

[Theory]
[InlineData("Patient?_include=Patient:organization")]
[InlineData("Patient?_revinclude=Observation:subject")]
[InlineData("Patient?_summary=true")]
[InlineData("Patient?_content=asthma")]
[InlineData("Patient?_list=42")]
[InlineData("Location?near=52.48|-1.89|10|km")]
[InlineData("Condition?code:below=http://snomed.info/sct|44054006")]
[InlineData("Condition?code:in=http://example.org/vs")]
public void Parts_with_no_sql_are_errors(string query)
{
    var result = Sql.Query(query);
    Assert.Equal(Outcome.Failed, result.Outcome);
    Assert.Null(result.Sql);
    Assert.Contains(result.Messages, m => m.Code == BigQueryMessageCodes.NotInSql && m.Severity == Severity.Error);
}

[Theory]
[InlineData("Patient?_total=accurate")]
[InlineData("Patient?_format=json")]
[InlineData("Patient?_pretty=true")]
public void Parts_that_do_not_change_the_match_are_left_out_with_a_note(string query)
{
    var result = Sql.Query(query);
    Assert.Equal(Outcome.Success, result.Outcome);
    Assert.Contains(result.Messages, m => m.Code == BigQueryMessageCodes.LeftOut && m.Severity == Severity.Note);
}

[Fact]
public void Random_text_never_throws_or_hangs()
{
    const string Chars = " abcdefghijklmnopqrstuvwxyz0123456789'\"`\\?=&|$,.:-";
    var random = new Random(5);
    var translator = Sql.Translator();
    var clock = Stopwatch.StartNew();
    for (var i = 0; i < 2_000; i++)
    {
        var text = new string([.. Enumerable.Range(0, random.Next(0, 60)).Select(_ => Chars[random.Next(Chars.Length)])]);
        _ = translator.Translate(text);
        _ = translator.TranslateQuery(text);
    }
    Assert.True(clock.Elapsed < TimeSpan.FromSeconds(30));
}
```

  `Sql.Translator(options?)`, `Sql.Query(query, options?)` and `Sql.English(text, options?)` build a translator for
  R4 with the clock fixed at 2026-12-17 and `Dataset = "my-project.fhir_export"` unless options are given.
- [ ] **Step 2: Run them to see them fail**

  Run: `dotnet test tests/HotSearch.BigQuery.Tests --filter TranslatorTests`
  Expected: build errors.
- [ ] **Step 3: Implement the translator, options, results and `RequestWriter`** for `TypeScope`, `_id`, records,
  `_summary=count`, the `not-in-sql` list from the spec and the `left-out` note. The dataset is checked with
  `Names.IsDataset` in the constructor.
- [ ] **Step 4: Run the tests to see them pass**

  Run: `dotnet test tests/HotSearch.BigQuery.Tests --filter TranslatorTests`
  Expected: PASS.
- [ ] **Step 5: Commit**

```bash
git add src/HotSearch.BigQuery tests/HotSearch.BigQuery.Tests
git commit -m "Write SQL for records and counts"
```

---

### Task 7: Token parameters

**Files:**
- Create: `src/HotSearch.BigQuery/Writing/TokenSql.cs`, `Writing/StringSql.cs` (the folding helper only); Test: `tests/HotSearch.BigQuery.Tests/TokenTests.cs`

**Interfaces:**
- Consumes: `RequestWriter`, `ColumnPath` (`Type` is `code`, `Coding`, `CodeableConcept`, `Identifier`, `boolean`,
  `string`, `uri`, `ContactPoint` and the like).
- Produces: `internal static class TokenSql { static bool TryWrite(WriterContext context, string row, ColumnPath path, ParameterCriterion criterion, SqlText sql); }`

- [ ] **Step 1: Write the failing tests**

```csharp
[Fact]
public void A_code_compares_the_column() =>
    Assert.EndsWith("WHERE t.gender = 'male'", Sql.Query("Patient?gender=male").Sql!.Readable);

[Fact]
public void A_codeable_concept_looks_in_each_coding() =>
    Assert.EndsWith(
        "WHERE EXISTS (SELECT 1 FROM UNNEST(t.code.coding) AS c1 WHERE c1.system = 'http://snomed.info/sct' AND c1.code = '364075005')",
        Sql.Query("Observation?code=http://snomed.info/sct|364075005").Sql!.Readable);

[Theory]
[InlineData("Observation?code=364075005", "c1.code = '364075005'", "system")]
[InlineData("Observation?code=|364075005", "c1.system IS NULL AND c1.code = '364075005'", null)]
[InlineData("Observation?code=http://snomed.info/sct|", "c1.system = 'http://snomed.info/sct'", "c1.code")]
public void The_system_is_compared_only_as_written(string query, string expected, string? absent)
{
    var text = Sql.Query(query).Sql!.Readable;
    Assert.Contains(expected, text);
    if (absent is not null) Assert.DoesNotContain(absent + " =", text);
}

[Fact]
public void An_nhs_number_looks_in_each_identifier() =>
    Assert.Contains("FROM UNNEST(t.identifier) AS c1 WHERE c1.system = 'https://fhir.nhs.uk/Id/nhs-number' AND c1.value = '9000000009'",
        Sql.Query("Patient?identifier=https://fhir.nhs.uk/Id/nhs-number|9000000009").Sql!.Readable);

[Fact]
public void Not_also_matches_records_with_no_value() =>
    Assert.EndsWith("WHERE NOT IFNULL(t.gender = 'male', FALSE)", Sql.Query("Patient?gender:not=male").Sql!.Readable);

[Theory]
[InlineData("Patient?gender:missing=true", "WHERE t.gender IS NULL")]
[InlineData("Patient?identifier:missing=true", "WHERE ARRAY_LENGTH(t.identifier) = 0")]
public void Missing_is_null_or_empty(string query, string expected) =>
    Assert.EndsWith(expected, Sql.Query(query).Sql!.Readable);

[Fact]
public void Either_value_is_or() =>
    Assert.EndsWith("WHERE (t.gender = 'male' OR t.gender = 'female')", Sql.Query("Patient?gender=male,female").Sql!.Readable);

[Fact]
public void Text_searches_the_text_and_each_display_like_a_string()
{
    var text = Sql.Query("Condition?code:text=asthma").Sql!.Readable;
    Assert.Contains("NORMALIZE(t.code.text, NFD)", text);
    Assert.Contains("NORMALIZE(c1.display, NFD)", text);
}

[Fact]
public void Of_type_matches_the_type_coding_and_the_value()
{
    var text = Sql.Query("Patient?identifier:of-type=http://terminology.hl7.org/CodeSystem/v2-0203|MR|446053").Sql!.Readable;
    Assert.Contains("c2.system = 'http://terminology.hl7.org/CodeSystem/v2-0203' AND c2.code = 'MR'", text);
    Assert.Contains("c1.value = '446053'", text);
}
```

  `:text` uses the same folding as a string search. This task creates `Writing/StringSql.cs` with only
  `internal static void StartsWithFolded(SqlText sql, Action<SqlText> column, string value)`. Task 8 adds the rest.
- [ ] **Step 2: Run them to see them fail.** Run: `dotnet test tests/HotSearch.BigQuery.Tests --filter TokenTests`. Expected: FAIL with `not-in-sql`.
- [ ] **Step 3: Implement `TokenSql`.** A repeating step becomes `EXISTS (SELECT 1 FROM UNNEST(...) AS cN WHERE ...)`.
  Nested repeating steps nest. A step condition (`where`) is one more `AND` inside the innermost `UNNEST` of its step.
- [ ] **Step 4: Run the tests to see them pass.** Expected: PASS.
- [ ] **Step 5: Commit** — `git commit -m "Write SQL for token parameters"` with the two files.

---

### Task 8: String and uri parameters

**Files:**
- Modify: `Writing/StringSql.cs`; Create: `Writing/UriSql.cs`; Test: `StringTests.cs`

**Interfaces:**
- Consumes: `StringSql.StartsWithFolded` (Task 7).
- Produces: `StringSql.TryWrite` and `UriSql.TryWrite`, the same shape as `TokenSql.TryWrite`.
- Rules: a plain string search is
  `STARTS_WITH(LOWER(REGEXP_REPLACE(NORMALIZE(col, NFD), r'\pM', '')), LOWER(REGEXP_REPLACE(NORMALIZE(<value>, NFD), r'\pM', '')))`.
  The value stays as written. The folding is done in SQL on both sides. A HumanName or Address column searches
  each of its string parts as the specification lists them (`text`, `family`, `given`, `prefix`, `suffix`; `text`,
  `line`, `city`, `district`, `state`, `postalCode`, `country`). `:contains` uses `LIKE` with `%`, `_` and `\`
  escaped by a backslash in the value. A uri `:below` and `:above` are prefix tests with `STARTS_WITH`.

- [ ] **Step 1: Write the failing tests**

```csharp
[Fact]
public void A_name_starts_with_the_value_ignoring_case_and_accents() =>
    Assert.Contains("STARTS_WITH(LOWER(REGEXP_REPLACE(NORMALIZE(c1.family, NFD), r'\\pM', '')), LOWER(REGEXP_REPLACE(NORMALIZE('Zoë', NFD), r'\\pM', '')))",
        Sql.Query("Patient?family=Zoë").Sql!.Readable);

[Fact]
public void Exact_is_equality() =>
    Assert.Contains("c1.family = 'Le Fay'", Sql.Query("Patient?family:exact=Le%20Fay").Sql!.Readable);

[Fact]
public void Contains_escapes_like_characters()
{
    var sql = Sql.Query("Patient?family:contains=50%25_off").Sql!;
    Assert.Contains(@"LIKE '%50\\%\\_off%'", sql.Readable);
    Assert.Equal(@"%50\%\_off%", sql.Parameters.Single().Value);
}

[Fact]
public void A_value_with_a_quote_and_a_new_line_stays_in_its_literal() =>
    Assert.Contains(@"c1.family = 'O\'Brien\u000A'", Sql.Query("Patient?family:exact=O'Brien%0A").Sql!.Readable);

[Fact]
public void A_uri_below_is_a_prefix_test() =>
    Assert.Contains("STARTS_WITH(t.url, 'http://example.org/fhir/')", Sql.Query("ValueSet?url:below=http://example.org/fhir/").Sql!.Readable);
```

- [ ] **Step 2: Run them to see them fail.** `dotnet test tests/HotSearch.BigQuery.Tests --filter StringTests`. Expected: FAIL.
- [ ] **Step 3: Implement.**
- [ ] **Step 4: Run them to see them pass.** Expected: PASS.
- [ ] **Step 5: Commit** — `git commit -m "Write SQL for string and uri parameters"`.

---

### Task 9: Date parameters

**Files:**
- Create: `Writing/DateSql.cs`; Test: `DateTests.cs`

**Interfaces:**
- Produces: `DateSql.TryWrite`, the same shape.
- Rules, from the spec's date rules and the R4 search page's prefix table:
  - A stored `date` or `dateTime` string is a range by its precision. A search value with no time compares the
    stored value's date as written: start `DATE` from the year, month or day it has; end one year, month or day
    later.
  - A search value with a time compares instants: the stored value with `PARSE_TIMESTAMP` and its own offset. A
    stored value with no time is the UTC day **(plan call)**.
  - Prefixes on ranges [ts, te) stored and [ss, se) searched: `eq` ts ≥ ss and te ≤ se; `ne` not `eq`; `gt` te > se;
    `lt` ts < ss; `ge` `gt` or `eq`; `le` `lt` or `eq`; `sa` ts ≥ se; `eb` te ≤ ss; `ap` the search range widened
    on each side by 10% of the time between the search value and today by the translator's clock, overlapping the
    stored range.
  - A Period uses `start` and `` `end` ``. A missing `end` is open. A missing `start` is open.
  - `instant` and `meta.lastUpdated` are TIMESTAMP columns. A date-only search compares them by UTC day and adds the
    `utc-dates` note.
  - A Timing column has no SQL. When it is one of several paths, it is left out with the `part-not-searched` note.

- [ ] **Step 1: Write the failing tests**

```csharp
[Fact]
public void A_year_is_a_range_of_dates()
{
    var text = Sql.Query("Patient?birthdate=1975").Sql!.Readable;
    Assert.Contains("DATE '1975-01-01'", text);
    Assert.Contains("DATE '1976-01-01'", text);
}

[Fact]
public void A_period_uses_start_and_end() =>
    Assert.Contains("period.`end`", Sql.Query("Encounter?date=2024").Sql!.Readable);

[Fact]
public void A_date_only_search_on_last_updated_is_in_utc()
{
    var result = Sql.Query("Patient?_lastUpdated=2024-01-10");
    Assert.Contains("meta.lastUpdated", result.Sql!.Readable);
    Assert.Contains(result.Messages, m => m.Code == BigQueryMessageCodes.UtcDates);
}

[Fact]
public void A_time_compares_instants() =>
    Assert.Contains("PARSE_TIMESTAMP", Sql.Query("Observation?date=ge2024-01-10T09:00:00Z").Sql!.Readable);

[Fact]
public void Born_after_1980_uses_the_end_of_both_ranges() =>
    Assert.Contains("DATE '1981-01-01'", Sql.English("patients born after 1980").Sql!.Readable);

[Fact]
public void The_spec_example_counts_patients_born_after_1980()
{
    var text = Sql.Query("Patient?birthdate=gt1980&_summary=count").Sql!.Readable;
    Assert.StartsWith("SELECT COUNT(*) AS count\nFROM `my-project.fhir_export.Patient` AS t\nWHERE ", text);
    Assert.Contains("DATE '1981-01-01'", text);
}
```

- [ ] **Step 2: Run them to see them fail.** `dotnet test tests/HotSearch.BigQuery.Tests --filter DateTests`. Expected: FAIL.
- [ ] **Step 3: Implement.** Put the range expressions in one place in `DateSql` so that Plan 2's grouping can use
  the same date parts.
- [ ] **Step 4: Run them to see them pass.** Expected: PASS.
- [ ] **Step 5: Commit** — `git commit -m "Write SQL for date parameters"`.

---

### Task 10: Number and quantity parameters

**Files:**
- Create: `Writing/NumberSql.cs`; Test: `NumberTests.cs`

**Interfaces:**
- Produces: `NumberSql.TryWrite`, the same shape.
- Rules: an `eq` (or no prefix) value matches the range of its written precision: `5.4` is [5.35, 5.45). The bounds
  are worked out with `decimal`, never `double`. `gt`, `lt`, `ge`, `le` compare with the value. `ap` is plus or
  minus 10% of the value. A quantity with a system compares `system` and `code`. One with no system compares
  `code` or `unit`. A Range target matches when the search range overlaps [low, high]. A SampledData path is left
  out with the `part-not-searched` note.

- [ ] **Step 1: Write the failing tests**

```csharp
[Fact]
public void A_value_is_a_range_from_its_precision()
{
    var text = Sql.Query("Observation?value-quantity=5.4|http://unitsofmeasure.org|mg").Sql!.Readable;
    Assert.Contains(">= 5.35", text);
    Assert.Contains("< 5.45", text);
    Assert.Contains("system = 'http://unitsofmeasure.org'", text);
    Assert.Contains("code = 'mg'", text);
}

[Fact]
public void A_unit_with_no_system_matches_code_or_unit() =>
    Assert.Contains("(t.value.quantity.code = 'mg' OR t.value.quantity.unit = 'mg')", Sql.Query("Observation?value-quantity=5.4||mg").Sql!.Readable);

[Fact]
public void Approximately_is_ten_percent()
{
    var text = Sql.Query("Observation?value-quantity=ap5.4").Sql!.Readable;
    Assert.Contains("4.86", text);
    Assert.Contains("5.94", text);
}

[Fact]
public void Sampled_data_is_left_out_with_a_note() =>
    Assert.Contains(Sql.Query("Observation?value-quantity=5.4").Messages, m => m.Code == BigQueryMessageCodes.PartNotSearched);
```

- [ ] **Step 2: Run them to see them fail.** Expected: FAIL.
- [ ] **Step 3: Implement.**
- [ ] **Step 4: Run them to see them pass.** Expected: PASS.
- [ ] **Step 5: Commit** — `git commit -m "Write SQL for number and quantity parameters"`.

---

### Task 11: References, chains, reverse chains and compartments

**Files:**
- Create: `Writing/ReferenceSql.cs`, `Writing/Links.cs`; Test: `ReferenceTests.cs`

**Interfaces:**
- Consumes: `Layout.CompartmentParameters`, `ColumnPath.Targets`.
- Produces: `ReferenceSql.TryWrite`; `internal static class Links { static bool TryWriteChain(...); static bool TryWriteHas(...); static bool TryWriteCompartment(...); }`
- Rules:
  - The typed id field is `<lowerCamel(target)>Id`. A reference with a type uses that type's field. One without a
    type compares every target's field. An absolute URL compares `reference` as Task 3 found. So does a path with no
    targets.
  - A chain is `EXISTS (SELECT 1 FROM <target table> AS tN WHERE tN.id = <typed id> AND ...)`. A `_has` is
    `EXISTS (SELECT 1 FROM <source table> AS tN WHERE <its typed id to this type> = t.id AND ...)`. A repeating
    reference unnests first.
  - A compartment is the compartment's parameters for the type, each as a reference to the compartment resource,
    joined with `OR`. `Patient/23/*` (all types) is `not-in-sql`.

- [ ] **Step 1: Write the failing tests**

```csharp
[Theory]
[InlineData("Observation?subject=Patient/23", "WHERE t.subject.patientId = '23'")]
[InlineData("Observation?patient=23", "WHERE t.subject.patientId = '23'")]
public void A_reference_uses_the_typed_id(string query, string expected) =>
    Assert.EndsWith(expected, Sql.Query(query).Sql!.Readable);

[Fact]
public void A_reference_with_no_type_tries_each_target()
{
    var text = Sql.Query("Observation?subject=23").Sql!.Readable;
    foreach (var field in new[] { "patientId", "groupId", "deviceId", "locationId" })
        Assert.Contains($"t.subject.{field} = '23'", text);
}

[Fact]
public void A_reference_by_identifier_uses_its_identifier() =>
    Assert.Contains("t.subject.identifier.system = 'https://fhir.nhs.uk/Id/nhs-number'",
        Sql.Query("Observation?subject:identifier=https://fhir.nhs.uk/Id/nhs-number|9000000009").Sql!.Readable);

[Fact]
public void A_chain_joins_on_the_typed_id() =>
    Assert.Contains("EXISTS (SELECT 1 FROM `my-project.fhir_export.Patient` AS t2 WHERE t2.id = t.subject.patientId AND ",
        Sql.Query("Observation?patient.family=Smith").Sql!.Readable);

[Fact]
public void Two_reverse_chains_stay_two_tests()
{
    var text = Sql.Query("Patient?_has:Observation:patient:code=http://snomed.info/sct|364075005&_has:Observation:patient:status=final").Sql!.Readable;
    Assert.Equal(2, text.Split("FROM `my-project.fhir_export.Observation` AS").Length - 1);
}

[Fact]
public void A_compartment_is_its_parameters_with_or()
{
    var text = Sql.Query("Patient/23/Observation").Sql!.Readable;
    Assert.Contains("t.subject.patientId = '23'", text);
    Assert.Contains(".patientId = '23'", text[(text.IndexOf("performer", StringComparison.Ordinal))..]);
}

[Fact]
public void Each_reading_gets_its_own_sql()
{
    var result = Sql.English("encounters with a condition");
    Assert.Equal(Outcome.Ambiguous, result.Outcome);
    Assert.Equal(2, result.Readings.Count);
    Assert.All(result.Readings, r => Assert.NotNull(r.Sql));
}
```

- [ ] **Step 2: Run them to see them fail.** Expected: FAIL.
- [ ] **Step 3: Implement.**
- [ ] **Step 4: Run them to see them pass.** Expected: PASS.
- [ ] **Step 5: Commit** — `git commit -m "Write SQL for references, chains and compartments"`.

---

### Task 12: Composite parameters

**Files:**
- Create: `Writing/CompositeSql.cs`; Test: `CompositeTests.cs`

**Interfaces:**
- Produces: `CompositeSql.TryWrite`. The parts are written by the part's own `TryWrite` against the composite's
  element. When the parts share a repeating element, both go inside one `EXISTS` over it.

- [ ] **Step 1: Write the failing tests**

```csharp
[Fact]
public void Both_parts_are_on_the_same_component()
{
    var text = Sql.Query("Observation?component-code-value-quantity=http://snomed.info/sct|271649006$gt100").Sql!.Readable;
    Assert.Equal(1, text.Split("UNNEST(t.component)").Length - 1);
    Assert.Contains("> 100", text);
}

[Fact]
public void Parts_on_the_root_are_and() =>
    Assert.Contains("AND", Sql.Query("Observation?code-value-quantity=http://snomed.info/sct|364075005$gt100").Sql!.Readable);
```

- [ ] **Step 2: Run them to see them fail.** Expected: FAIL.
- [ ] **Step 3: Implement.**
- [ ] **Step 4: Run them to see them pass.** Expected: PASS.
- [ ] **Step 5: Commit** — `git commit -m "Write SQL for composite parameters"`.

---

### Task 13: Sort, limit, elements and several types

**Files:**
- Modify: `Writing/RequestWriter.cs`; Test: `ResultOptionTests.cs`

**Interfaces:**
- Consumes: the `TryWrite` methods' column choice for a parameter (sorting uses the same paths).
- Rules: `_sort` is `ORDER BY`. A repeating path sorts by `MIN` going up and `MAX` going down, in a subquery.
  `_count` and `_maxresults` are `LIMIT`. `_count` adds the `limit-not-page` note. `_elements` selects `t.id` and
  the named root elements. `_type` with `_summary=count` is one `SELECT '<Type>' AS type, COUNT(*) AS count` per
  type joined with `UNION ALL`. Records of several types or of all types are `not-in-sql`.

- [ ] **Step 1: Write the failing tests**

```csharp
[Theory]
[InlineData("Patient?_sort=birthdate", "ORDER BY t.birthDate ASC")]
[InlineData("Patient?_sort=-birthdate", "ORDER BY t.birthDate DESC")]
[InlineData("Patient?_count=10", "LIMIT 10")]
public void Options_become_clauses(string query, string expected) =>
    Assert.Contains(expected, Sql.Query(query).Sql!.Readable);

[Fact]
public void A_page_size_is_a_limit_with_a_note() =>
    Assert.Contains(Sql.Query("Patient?_count=10").Messages, m => m.Code == BigQueryMessageCodes.LimitNotPage);

[Fact]
public void Elements_select_columns() =>
    Assert.StartsWith("SELECT t.id, t.identifier, t.name\n", Sql.Query("Patient?_elements=identifier,name").Sql!.Readable);

[Fact]
public void Several_types_count_one_row_each() =>
    Assert.Equal(
        "SELECT 'Patient' AS type, COUNT(*) AS count\nFROM `my-project.fhir_export.Patient` AS t\nUNION ALL\nSELECT 'Observation' AS type, COUNT(*) AS count\nFROM `my-project.fhir_export.Observation` AS t",
        Sql.Query("?_type=Patient,Observation&_summary=count").Sql!.Readable);

[Theory]
[InlineData("?_type=Patient,Observation")]
[InlineData("?_lastUpdated=2024")]
[InlineData("Patient/23/*")]
public void Records_of_several_types_have_no_sql(string query) =>
    Assert.Contains(Sql.Query(query).Messages, m => m.Code == BigQueryMessageCodes.NotInSql);
```

- [ ] **Step 2: Run them to see them fail.** Expected: FAIL.
- [ ] **Step 3: Implement.**
- [ ] **Step 4: Run them to see them pass.** Expected: PASS.
- [ ] **Step 5: Commit** — `git commit -m "Write SQL for sort, limit, elements and several types"`.

---

### Task 14: The column list

**Files:**
- Create: `src/HotSearch.BigQuery/ColumnList.cs`; Test: `ColumnListTests.cs`
- Modify: `Writing/RequestWriter.cs` (check every used column when a list is given)

**Interfaces:**
- Produces: `public sealed class ColumnList { static ColumnList Parse(string text); bool Has(string table, string fieldPath); string? TypeOf(string table, string fieldPath); IEnumerable<string> FieldPaths(string table); }`
- `Parse` reads CSV with the header `table_name,field_path,data_type` (as the BigQuery console saves it, quoted or
  not) or a JSON array of objects with those three keys. Anything else throws `ArgumentException` that names the
  line or item number.

- [ ] **Step 1: Write the failing tests**

```csharp
[Fact]
public void Csv_and_json_give_the_same_list()
{
    var csv = ColumnList.Parse("table_name,field_path,data_type\n\"Patient\",\"gender\",\"STRING\"\n");
    var json = ColumnList.Parse("""[{"table_name":"Patient","field_path":"gender","data_type":"STRING"}]""");
    Assert.Equal("STRING", csv.TypeOf("Patient", "gender"));
    Assert.Equal("STRING", json.TypeOf("Patient", "gender"));
}

[Fact]
public void A_list_without_the_header_is_an_error() =>
    Assert.Contains("line 1", Assert.Throws<ArgumentException>(() => ColumnList.Parse("Patient,gender,STRING")).Message);

[Fact]
public void A_column_missing_from_the_list_is_an_error()
{
    var columns = ColumnList.Parse("table_name,field_path,data_type\nPatient,id,STRING\n");
    var result = Sql.Query("Patient?gender=male", new BigQueryOptions { Dataset = "d", Columns = columns });
    Assert.Null(result.Sql);
    Assert.Contains(result.Messages, m => m.Code == BigQueryMessageCodes.MissingColumn && m.Text.Contains("gender"));
}

[Fact]
public void A_reading_without_sql_keeps_the_others()
{
    // "newest first" on Condition has a reading for each of its dates (core rule 8). Only one date is in the list.
    var columns = ColumnList.Parse("table_name,field_path,data_type\nCondition,id,STRING\nCondition,recordedDate,STRING\n");
    var result = Sql.English("conditions newest first", new BigQueryOptions { Dataset = "d", Columns = columns });
    Assert.Equal(Outcome.Ambiguous, result.Outcome);
    Assert.Contains(result.Readings, r => r.Sql is not null);
    Assert.Contains(result.Readings, r => r.Sql is null && r.Messages.Any(m => m.Code == BigQueryMessageCodes.MissingColumn));
}
```

- [ ] **Step 2: Run them to see them fail.** Expected: FAIL.
- [ ] **Step 3: Implement.**
- [ ] **Step 4: Run them to see them pass.** Expected: PASS.
- [ ] **Step 5: Commit** — `git commit -m "Read the dataset's column list"`.

---

### Task 15: Extension columns for custom parameters

**Files:**
- Create: `src/HotSearch.BigQuery/Layout/ExtensionPaths.cs`; Test: `ExtensionTests.cs`
- Modify: `BigQueryTranslator.cs` (resolve `TranslatorOptions.ExtraParameters` that the layout does not have)

**Interfaces:**
- Produces: `internal static class ExtensionPaths { static ParameterColumns Resolve(ParameterDefinition parameter, ColumnList? columns); }`
- Rules: the expressions read are `extension('<url>')` and `extension.where(url = '<url>')` at one level or more.
  Then comes `.value` with an optional `as X`, `.as(X)` or `.ofType(X)`. The column name is the URL's last segment with `-` changed to `_`, adjusted by
  Task 3's findings (capitals, clashes). A nested extension's step is named by its url. Each extension step
  repeats. With no value type in the expression, the value fields are those the column list has under the
  extension's `value` that fit the parameter type. With no column list, it is an `unknown-value-field` error. If
  Task 3 found that Google merges clashing extensions, add `SharedExtensionColumn = "shared-extension-column"`
  and give that warning for every column found this way.

- [ ] **Step 1: Write the failing tests**

```csharp
static ParameterDefinition Extra(string code, ParameterType type, string expression) =>
    new("Patient", code, type, "A test parameter.", expression, true, false, ["CodeableConcept"], [], [], []);

[Fact]
public void A_named_value_type_needs_no_column_list()
{
    var options = new BigQueryOptions
    {
        Dataset = "d",
        Translator = new TranslatorOptions { ExtraParameters = [Extra("ethnic-category", ParameterType.Token,
            "Patient.extension('https://fhir.hl7.org.uk/StructureDefinition/Extension-UKCore-EthnicCategory').value.ofType(CodeableConcept)")] },
    };
    Assert.Contains("UNNEST(t.Extension_UKCore_EthnicCategory)", Sql.Query("Patient?ethnic-category=http://example.org/codes|A", options).Sql!.Readable);
}

[Fact]
public void Without_a_value_type_or_a_column_list_it_is_an_error()
{
    var options = new BigQueryOptions
    {
        Dataset = "d",
        Translator = new TranslatorOptions { ExtraParameters = [Extra("ethnic-category", ParameterType.Token,
            "Patient.extension('https://fhir.hl7.org.uk/StructureDefinition/Extension-UKCore-EthnicCategory').value")] },
    };
    Assert.Contains(Sql.Query("Patient?ethnic-category=A", options).Messages, m => m.Code == BigQueryMessageCodes.UnknownValueField);
}

[Fact]
public void A_nested_extension_is_a_nested_column()
{
    var options = new BigQueryOptions
    {
        Dataset = "d",
        Translator = new TranslatorOptions { ExtraParameters = [Extra("death-notification-status", ParameterType.Token,
            "Patient.extension('https://fhir.hl7.org.uk/StructureDefinition/Extension-UKCore-DeathNotificationStatus')"
            + ".extension('deathNotificationStatus').value")] },
        Columns = ColumnList.Parse(Fixture.Text("uk-core-columns.csv")),
    };
    var text = Sql.Query("Patient?death-notification-status=https://fhir.hl7.org.uk/CodeSystem/UKCore-DeathNotificationStatus|2", options).Sql!.Readable;
    Assert.Contains("UNNEST(t.Extension_UKCore_DeathNotificationStatus)", text);
    Assert.Contains(".deathNotificationStatus)", text);
}
```

  The expected column names assume that Google keeps capitals. If Task 3 found otherwise, use the names it found.
- [ ] **Step 2: Run them to see them fail.** Expected: FAIL.
- [ ] **Step 3: Implement.**
- [ ] **Step 4: Run them to see them pass.** Expected: PASS.
- [ ] **Step 5: Commit** — `git commit -m "Find extension columns for custom parameters"`.

---

### Task 16: Mappings

**Files:**
- Create: `src/HotSearch.BigQuery/ColumnMappings.cs`; Test: `MappingTests.cs`
- Modify: `BigQueryTranslator.cs` (check the mappings in the constructor, add new parameters to the core's `ExtraParameters`, prefer a mapping over the layout)

**Interfaces:**
- Produces:
  - `public sealed record ColumnMapping(string Resource, string Parameter, ParameterType? Type, string Column);`
  - `public sealed class ColumnMappings { static ColumnMappings Parse(string json); IReadOnlyList<ColumnMapping> Items { get; } }`
- Rules from the spec's Mappings section. `Parse` throws for JSON that is not `{"mappings": [...]}`, a missing
  `resource`, `parameter` or `column`, or a `type` that is not token, string, date, number, quantity, reference or
  uri. The translator's constructor throws for an unknown resource type, two mappings for one parameter on one
  resource, a new parameter with no type, a type that disagrees with the known parameter, a column whose shape
  cannot be worked out with no column list, a column type the parameter cannot compare, and a path missing from the
  column list. Each message starts `Mapping <n>:` (1-based).

- [ ] **Step 1: Write the failing tests**

```csharp
// The spec's example, word for word.
const string Example = """
{ "mappings": [
  { "resource": "Patient", "parameter": "ethnic-category", "type": "token", "column": "Extension_UKCore_EthnicCategory.value.codeableConcept" },
  { "resource": "Patient", "parameter": "death-notification-status", "type": "token", "column": "Extension_UKCore_DeathNotificationStatus.deathNotificationStatus.value.codeableConcept" },
  { "resource": "Patient", "parameter": "death-notification-date", "type": "date", "column": "Extension_UKCore_DeathNotificationStatus.systemEffectiveDate.value.dateTime" } ] }
""";

[Theory]
[InlineData("Patient?ethnic-category=A", "UNNEST(t.Extension_UKCore_EthnicCategory)")]
[InlineData("Patient?death-notification-status=https://fhir.hl7.org.uk/CodeSystem/UKCore-DeathNotificationStatus|2", "UNNEST(t.Extension_UKCore_DeathNotificationStatus)")]
[InlineData("Patient?death-notification-date=2024", "systemEffectiveDate")]
[InlineData("patients with death notification status 2", "UNNEST(t.Extension_UKCore_DeathNotificationStatus)")]
public void The_spec_example_mappings_work(string text, string expected)
{
    var options = new BigQueryOptions { Dataset = "d", Mappings = ColumnMappings.Parse(Example) };
    var result = text.Contains('?') ? Sql.Query(text, options) : Sql.English(text, options);
    Assert.Contains(expected, result.Sql!.Readable);
}

[Fact]
public void A_mapping_wins_over_the_layout()
{
    var json = """{ "mappings": [ { "resource": "Patient", "parameter": "gender", "column": "Extension_Sex.value.code" } ] }""";
    var options = new BigQueryOptions { Dataset = "d", Mappings = ColumnMappings.Parse(json) };
    Assert.Contains("Extension_Sex", Sql.Query("Patient?gender=male", options).Sql!.Readable);
}

[Theory]
[InlineData("""{ "mappings": [ { "resource": "Patinet", "parameter": "x", "type": "token", "column": "a.value.code" } ] }""", "Mapping 1:")]
[InlineData("""{ "mappings": [ { "resource": "Patient", "parameter": "x", "column": "a.value.code" } ] }""", "Mapping 1:")]
[InlineData("""{ "mappings": [ { "resource": "Patient", "parameter": "gender", "type": "date", "column": "a.value.code" } ] }""", "Mapping 1:")]
[InlineData("""{ "mappings": [ { "resource": "Patient", "parameter": "x", "type": "token", "column": "a.value.code" }, { "resource": "Patient", "parameter": "x", "type": "token", "column": "b.value.code" } ] }""", "Mapping 2:")]
public void Bad_mappings_are_errors_when_the_translator_is_built(string json, string start) =>
    Assert.StartsWith(start, Assert.Throws<ArgumentException>(() => new BigQueryTranslator(FhirVersion.R4,
        new BigQueryOptions { Mappings = ColumnMappings.Parse(json) })).Message);

[Fact]
public void Json_of_the_wrong_shape_is_an_error() =>
    Assert.Throws<ArgumentException>(() => ColumnMappings.Parse("""[ "not", "mappings" ]"""));
```

- [ ] **Step 2: Run them to see them fail.** Expected: FAIL.
- [ ] **Step 3: Implement.** Shapes come from the column path itself (extension levels repeat, the last step names
  the value type), from `Layout.Shape` for core paths, or from the column list.
- [ ] **Step 4: Run them to see them pass.** Expected: PASS.
- [ ] **Step 5: Commit** — `git commit -m "Let users map parameters to columns"`.

---

### Task 17: Every parameter and the coverage page

**Files:**
- Create: `tests/HotSearch.BigQuery.Tests/CoverageTests.cs`, `docs/bigquery-coverage.md`

**Interfaces:**
- Consumes: `WriteResult.UsedColumns`, `Layout.Rows`, `FhirDefinitions.For(FhirVersion.R4)`.

- [ ] **Step 1: Write the failing test**

```csharp
[Fact]
public void Every_parameter_gives_sql_that_uses_real_columns_or_a_listed_reason()
{
    var listed = Coverage.ParametersWithoutSql("../../../../../docs/bigquery-coverage.md"); // "Type.code" names in its table
    var found = new SortedSet<string>(StringComparer.Ordinal);
    foreach (var type in Layout.For(FhirVersion.R4).ResourceTypes)
    foreach (var parameter in FhirDefinitions.For(FhirVersion.R4).ParametersFor(type))
    {
        var result = Sql.Write(type, parameter, Coverage.SampleValue(parameter)); // one criterion through RequestWriter
        if (result.Sql is null) { found.Add($"{type}.{parameter.Code}"); continue; }
        Assert.All(result.UsedColumns, c => Assert.Contains(c.FieldPath, Layout.For(FhirVersion.R4).Rows(c.Table).Select(r => r.FieldPath)));
    }
    Assert.Equal(listed, found);
}
```

  Helpers in `CoverageTests.cs`: `Coverage.ParametersWithoutSql(string path)` reads the names in the page's table;
  `Coverage.SampleValue(ParameterDefinition)` gives one valid value for the parameter's type. `Sql.Write(string
  type, ParameterDefinition parameter, SearchValue value)` (added to `Sql.cs`) builds a `SearchRequest` with that one
  criterion and calls `RequestWriter.Write`.
- [ ] **Step 2: Run it to see it fail.** Expected: FAIL (the page does not exist).
- [ ] **Step 3: Write `docs/bigquery-coverage.md`**: a section for each part of the R4 search page with its SQL or
  its error. After it comes a table of parameters with no SQL and the reason: the unresolved expression part or the
  terminology the parameter needs.
- [ ] **Step 4: Run it to see it pass.** Expected: PASS. Fix the generator or a writer when a parameter fails for a
  reason that is a bug, not a limit.
- [ ] **Step 5: Commit** — `git commit -m "List the SQL for every R4 search parameter"`.

---

### Task 18: The `sql` command

**Files:**
- Create: `src/Shared/QueryLook.cs`
- Modify: `src/HotSearch.Cli/HotSearch.Cli.csproj` (reference `HotSearch.BigQuery`; link `../Shared/QueryLook.cs`),
  `Options.cs`, `Program.cs`, `README.md`; `src/HotSearch.Demo/HotSearch.Demo.csproj` (link the same file),
  `src/HotSearch.Demo/Tool/Guess.cs` (call `QueryLook.IsQuery`)
- Test: `tests/HotSearch.Tests/Cli/CommandLineTests.cs`

**Interfaces:**
- Produces: `internal static class QueryLook { static bool IsQuery(string text); }`, the rule now in `Guess.Of`
  (`Guess.Of` becomes `QueryLook.IsQuery(text) ? Direction.ToEnglish : Direction.ToQuery`).
- `Options` gains `Dataset`, `Mapping`, `Columns` (each takes a value) and `Parameterized` (a flag). `Program.Commands` gains `["sql"] = Sql`.
- `hotsearch sql "<text>"` prints the readable SQL. With `--parameterized` it prints the parameterized SQL, a blank
  line and one `name TYPE value` line per parameter. Readings and messages go to standard error as for queries. `--server`
  with `sql` is an error. Exit codes are as now.

- [ ] **Step 1: Write the failing tests**

```csharp
[Fact]
public void Sql_prints_the_query()
{
    var result = Run(["sql", "how many patients", "--dataset", "my-project.fhir_export"]);
    Assert.Equal(0, result.Code);
    Assert.Equal(["SELECT COUNT(*) AS count", "FROM `my-project.fhir_export.Patient` AS t"], result.OutLines);
}

[Fact]
public void Sql_reads_a_query_when_the_text_looks_like_one() =>
    Assert.Contains("WHERE t.gender = 'male'", Run(["sql", "Patient?gender=male"]).Out);

[Fact]
public void Sql_with_a_server_is_an_error() =>
    Assert.Equal(1, Run(["sql", "how many patients", "--server", "google"]).Code);

[Fact]
public void A_bad_dataset_is_an_error() =>
    Assert.Equal(1, Run(["sql", "how many patients", "--dataset", "x`;DROP"]).Code);
```

  `Run` and `Ran(Code, Out, Err)` are the helpers already in `CommandLineTests`.
- [ ] **Step 2: Run them to see them fail.** `dotnet test tests/HotSearch.Tests --filter CommandLineTests`. Expected: FAIL.
- [ ] **Step 3: Implement.** Add the command and options to `Usage` and to `src/HotSearch.Cli/README.md`.
- [ ] **Step 4: Run all tests.** `dotnet test HotSearch.slnx`. Expected: PASS, including the demo's guess tests.
- [ ] **Step 5: Commit** — `git commit -m "Add the sql command"`.

---

### Task 19: SQL in the browser tool

**Files:**
- Modify: `src/HotSearch.Demo/HotSearch.Demo.csproj` (reference `HotSearch.BigQuery`), `Workbench.cs`,
  `Tool/Settings.cs`, `Tool/ToolPage.razor`, `src/HotSearch.Demo/README.md`
- Test: `tests/HotSearch.Demo.Tests/WorkbenchTests.cs`

**Interfaces:**
- `QueryForm` gains `Sql`. `Workbench` gains `Dataset`, `MappingsJson` and `ColumnsText` (strings, empty by
  default) and `SetupProblem` (the `ArgumentException` message when they are bad, else null). With `Form = Sql`,
  `Result.Query` is the readable SQL and readings show SQL.
- `Settings` gains keys `hotsearch.dataset`, `hotsearch.mappings` and `hotsearch.columns`. These are setup, not
  request text.
- The page: "Form of the query" gains "BigQuery SQL". A BigQuery panel beside the server panel has the dataset box
  and two file boxes (paste or load) for the mappings and the column list.

- [ ] **Step 1: Write the failing tests**

```csharp
[Fact]
public void The_sql_form_shows_sql()
{
    var bench = new Workbench { Form = QueryForm.Sql, Dataset = "my-project.fhir_export", Text = "how many patients" };
    Assert.Equal("SELECT COUNT(*) AS count\nFROM `my-project.fhir_export.Patient` AS t", bench.Result.Query);
}

[Fact]
public void A_bad_mapping_file_is_shown_not_thrown()
{
    var bench = new Workbench { Form = QueryForm.Sql, MappingsJson = "[1]", Text = "how many patients" };
    Assert.NotNull(bench.SetupProblem);
    Assert.Null(bench.Result.Query);
}
```

- [ ] **Step 2: Run them to see them fail.** `dotnet test tests/HotSearch.Demo.Tests --filter WorkbenchTests`. Expected: FAIL.
- [ ] **Step 3: Implement the workbench, settings and page.**
- [ ] **Step 4: Run the tests to see them pass.** Then check the page with the `demo` dev server: a sentence gives
  SQL, a bad mapping file shows its problem and the settings stay after a reload.
- [ ] **Step 5: Commit** — `git commit -m "Show BigQuery SQL in the tool"`.

---

### Task 20: Check the SQL against BigQuery (needs the owner)

**Files:**
- Modify: `tools/HotSearch.BigQueryCheck/Program.cs`
- Create: `tools/HotSearch.BigQueryCheck/compare-queries.txt` (FHIR queries over the synthetic data, one per line)

**Interfaces:**
- Produces:
  - `dry-run --to <bigquery dataset>`: writes SQL for every R4 parameter (as Task 17 does) and for each line of
    `compare-queries.txt`, sends each as a dry-run job (free) and lists every one BigQuery rejects.
  - `compare --dataset <healthcare dataset> --store <fhir store> --to <bigquery dataset>`: for each line of
    `compare-queries.txt`, runs the FHIR search on the store (all pages) and the SQL on the export. It lists the
    queries whose ids differ.

- [ ] **Step 1: Write the two commands and about 40 queries** that cover every parameter type, chains, `_has`,
  compartments and dates of each precision, using the synthetic bundles' values.
- [ ] **Step 2: Ask the owner** before running. These read the owner's datasets and run small queries in the
  owner's project.
- [ ] **Step 3: Run `dry-run`.** Expected: none rejected. Fix and re-run until none are.
- [ ] **Step 4: Run `compare`.** Expected: no differences other than those Google's documentation says its FHIR
  search has. List those in `docs/bigquery-coverage.md`.
- [ ] **Step 5: Commit and push** — `git commit -m "Check the generated SQL against BigQuery"` then `git push origin main`.

---

### Task 21: Documents

**Files:**
- Modify: `README.md`, `src/HotSearch.BigQuery/README.md`, `docs/decisions.md`, `docs/releasing.md` (the new package is
  packed and pushed with the others)
- Test: the existing `ReadmeTests` and `DecisionsTests`

- [ ] **Step 1: Write the package README**: what it does, the example from the spec's "What the caller sees", the
  mapping file format, the column list query, and `WRITE_TRUNCATE` for batch exports.
- [ ] **Step 2: Add a short section to the main README** with one `hotsearch sql` example.
- [ ] **Step 3: Add the decisions** that the code names, with the next free R numbers.
- [ ] **Step 4: Run all tests.** `dotnet test HotSearch.slnx`. Expected: PASS.
- [ ] **Step 5: Commit and push** — `git commit -m "Document the BigQuery package"` then `git push origin main`.
