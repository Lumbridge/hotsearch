# BigQuery SQL: Breakdowns Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Sentences such as `how many patients by gender` and `average value of observations with code SNOMED
364075005 by month` give one BigQuery SELECT with `GROUP BY`, in the library, the `sql` command and the browser tool.

**Architecture:** The core gains `ResultOptions.Breakdown` (groups, measures, top N). The English parser reads
breakdown sentences and the English writer writes them back. A new public `SearchTranslator.Interpret` returns the
requests that English means before they become FHIR queries. `Translate` keeps its contract and refuses a breakdown
with `breakdown-needs-sql`. `HotSearch.BigQuery` calls `Interpret` and writes a breakdown with three new writers:
`BreakdownSql` (the statement), `GroupSql` (a group's values) and `MeasureSql` (a measure's values and units).

**Tech Stack:** .NET 10, C# 14, xUnit, Blazor WebAssembly (browser tool), BigQuery REST API (check tool only).

**Spec:** `docs/superpowers/specs/2026-12-17-bigquery-sql-design.md`, sections "Core changes", "Breakdown
sentences", "What each part of a request gives" and "Messages". This plan covers the spec's Order step 3. Plan 1
(`2026-12-17-bigquery-records-and-counts.md`) built steps 1 and 2. `_filter`, streaming and STU3/R5 (steps 4 to 6)
get a third plan.

## Global Constraints

- .NET 10, C# 14, nullable on, warnings as errors, no package dependencies. `HotSearch.BigQuery` depends only on
  `HotSearch`.
- The core changes only by adding. Every sentence and query without a breakdown gives exactly what it gives today:
  every existing test passes unchanged.
- Released with the core, at the same version, by the same tag.
- The repository is public. Test data and fixtures are synthetic. Examples use UK Core and SNOMED CT. Public text
  never names the owner's Google Cloud project, datasets or stores.
- Messages never repeat a value (R196). Request text never goes in a log, a file or a network call.
- The output is always one `SELECT` statement. Identifiers come only from the layout, the mappings, the column list,
  the dataset option and the output names this plan defines. Values appear only as literals (readable form) and
  query parameters (parameterized form).
- The spec's anti-goals bind every task: a record never counts twice in one group; units are never mixed in one
  measure; a time zone is never converted (a TIMESTAMP column is grouped in UTC, with a note); a query that looks
  right but asks something else is never written.
- Bad input never throws. Bad options throw `ArgumentException` when they are built.
- Prose in docs, comments and messages: short sentences with no comma before a joining word (", and", ", so",
  ", but", ", or", ", then", ", yet").
- Each run against BigQuery needs the owner's OK when it comes up, with the number of queries. Only the synthetic
  test datasets are queried.
- Work is committed and pushed straight to `main`. No pull requests.
- A decision that the code names goes in `docs/decisions.md` in the task that names it. This plan uses R231 to R241
  as listed in each task (`DecisionsTests` checks this).

## Review Focus

- A breakdown with FHIR output: an error, `breakdown-needs-sql`. Never a FHIR query with the breakdown dropped,
  which would look right and count something else (Task 1 and Task 3 tests).
- A grouped parameter that repeats, such as a Condition with two codings: the record counts once in each group and
  never twice in one group. A measure counts each record once in each group (Task 7 and Task 9 tests).
- A quantity measure over values in mm[Hg] and kPa: the units are separate rows unless the sentence names one unit
  (Task 9 test).
- `by month` on a type with several default dates, and a sentence with two readings: each reading keeps its own
  breakdown and its own SQL. The outcome is `Ambiguous` (Task 4 and Task 8 tests).
- Stored dates `1975`, `2024-01-10T23:30:00-05:00` and a Period with no start, grouped by month: `1975` and the
  Period go in the none row with notes. The second is in `2024-01`. Task 8 tests pin the expressions that do this.
  Task 11's rows check the offset date, which the UK Core bundle holds.

---

## File Structure

```
src/HotSearch/
  Model/Breakdown.cs                  new: Breakdown, Grouping, Measure, DatePart, MeasureKind
  Model/ResultOptions.cs              + Breakdown
  Translation.cs                      + Interpretation, RequestReading
  SearchTranslator.cs                 + Interpret; the FHIR-only check runs only for Translate
  Query/RequestValidator.cs           + breakdown-needs-sql when the output is a FHIR query
  Message.cs                          + MessageCodes: BreakdownNeedsSql, BreakdownNeedsMeasure, CannotGroup,
                                        CannotMeasure, NotWithBreakdown, GroupDate
  English/EnglishParser.Breakdowns.cs new: the by clause, the measure lead, top N
  English/EnglishParser.Options.cs    CompleteOptions checks a breakdown; "how many" with groups becomes Count
  English/Draft.cs                    + the pending measure of a measure lead
  English/SentenceWriter.Breakdowns.cs new: English for a breakdown
src/HotSearch.BigQuery/
  BigQueryTranslator.cs               Translate uses Interpret
  BigQueryMessageCodes.cs             + MeasureNeedsPart, CountsInEachGroup, DateTooShort, PeriodByStart,
                                        TimingNotGrouped, NotASingleNumber, ReferenceNotGrouped
  Sql/SqlText.cs                      + indented lines for the inner query
  Writing/RequestWriter.cs            a request with a breakdown goes to BreakdownSql
  Writing/BreakdownSql.cs             new: SELECT list, FROM joins, GROUP BY, ORDER BY, LIMIT
  Writing/GroupSql.cs                 new: the values of a group, by parameter and path type
  Writing/MeasureSql.cs               new: the value and unit of a measure, picked parts
  Writing/OutputNames.cs              new: output column names
src/HotSearch.Cli/                    a hint to use `sql` after breakdown-needs-sql
src/HotSearch.Demo/                   a button to show the SQL after breakdown-needs-sql; site page section
tools/HotSearch.BigQueryCheck/        English lines in query files; breakdown-queries.txt; the rows command
tests/HotSearch.Tests/English/        BreakdownParserTests.cs, BreakdownWriterTests.cs, InterpretTests.cs
tests/HotSearch.BigQuery.Tests/       BreakdownTests.cs, GroupDateTests.cs, MeasureTests.cs
docs/bigquery-coverage.md             + Breakdowns section
```

---

### Task 1: The breakdown model and the FHIR error

**Files:**
- Create: `src/HotSearch/Model/Breakdown.cs`
- Modify: `src/HotSearch/Model/ResultOptions.cs`, `src/HotSearch/Message.cs`, `src/HotSearch/Query/RequestValidator.cs`,
  `tests/HotSearch.Tests/PublicInterfaceTests.cs`, `docs/decisions.md`
- Test: `tests/HotSearch.Tests/Query/BreakdownValidatorTests.cs`

**Interfaces:**
- Produces:
  ```csharp
  public sealed record Breakdown(ValueList<Grouping> Groups, ValueList<Measure> Measures, int? Top);
  public sealed record Grouping(string Code, DatePart? Part, string? System);
  public sealed record Measure(MeasureKind Kind, string? Code, string? UnitSystem = null, string? Unit = null);
  public enum DatePart { Year, Month, Day }
  public enum MeasureKind { Count, Average, Smallest, Largest }
  // ResultOptions
  public Breakdown? Breakdown { get; init; }   // null when the request has none
  // MessageCodes
  public const string BreakdownNeedsSql = "breakdown-needs-sql";
  // RequestValidator
  internal static ... ValidateWithSources(SearchRequest request, FhirDefinitions definitions, bool strict = false,
      bool forQuery = true)
  ```
- `Measure.Code` is null for `Count`. `UnitSystem` and `Unit` hold a unit that the sentence names, as a quantity
  search value holds one (`Unit` alone matches `code` or `unit`).
- A request with a breakdown has `Summary` null. The measures say what is computed.

- [ ] **Step 1: Write the failing tests** in `BreakdownValidatorTests`:
  - `A_breakdown_is_an_error_for_a_fhir_query`: a hand-built `Patient` request with
    `Breakdown([new Grouping("gender", null, null)], [new Measure(MeasureKind.Count, null)], null)` gives exactly one
    error from `ValidateWithSources(request, defs, strict: true)`, with code `breakdown-needs-sql`. Its text says that
    SQL output can answer it and names no value.
  - `A_breakdown_is_not_an_error_for_other_outputs`: the same request with `forQuery: false` gives no message.
  - `Breakdowns_with_equal_lists_are_equal`: two `ResultOptions` built from separate but equal lists are equal and
    have equal hash codes.
  - Add the five new public types to `The_public_types_are_these`.
- [ ] **Step 2: Run them.** Run: `dotnet test tests/HotSearch.Tests --filter BreakdownValidatorTests`. Expected: FAIL
  (the types do not exist).
- [ ] **Step 3: Implement** the records, the property and the check. The check goes in `CheckOptions` and runs only
  when `forQuery` is true. `QueryWriter` does not change: no FHIR query is ever written for a request with a
  breakdown (Task 2 makes sure). Add **R231** to `docs/decisions.md` under "BigQuery SQL": a request with a breakdown
  has no FHIR query. `Translate` refuses it with `breakdown-needs-sql`. The model is the spec's with a unit on a
  measure.
- [ ] **Step 4: Run** `dotnet test tests/HotSearch.Tests`. Expected: PASS, every existing test included.
- [ ] **Step 5: Commit** `git commit -m "Add the breakdown model and refuse it in FHIR queries"`

---

### Task 2: Interpret: the requests before they are FHIR queries

**Files:**
- Modify: `src/HotSearch/Translation.cs`, `src/HotSearch/SearchTranslator.cs`, `src/HotSearch/English/ReadBacks.cs`
  (only if the read-back needs the flag passed), `src/HotSearch/README.md`, `docs/decisions.md`
- Test: `tests/HotSearch.Tests/English/InterpretTests.cs`

**Interfaces:**
- Produces:
  ```csharp
  /// The requests that English means, before they are written as FHIR queries. For an output such as SQL.
  public Interpretation Interpret(string text);   // on SearchTranslator; ArgumentNullException for null
  public sealed record Interpretation(Outcome Outcome, SearchRequest? Request, IReadOnlyList<RequestReading> Readings,
      IReadOnlyList<Message> Messages);
  public sealed record RequestReading(string English, SearchRequest Request, IReadOnlyList<Message> Messages);
  ```
- `Interpret` runs the same pipeline as `Translate`: the length check, the parser, the validator (strict) and the
  choice of readings, the English of each reading and the `no-english` warning. It differs in two ways only. The
  validator runs with `forQuery: false`. No `QueryWriter` call is made.
- The read-back that checks the English of a reading (`SearchTranslator.ReadBack`) validates with
  `forQuery: false`, so that English for a breakdown can be checked.
- Suggestions: `Translate` keeps a suggestion when the replaced text gives no error other than `breakdown-needs-sql`
  (a person who uses FHIR output is then led to the breakdown and told that SQL answers it). `Interpret` keeps a
  suggestion when the replaced text gives a request under `Interpret`.

- [ ] **Step 1: Write the failing tests** in `InterpretTests`:
  - `Interpret_gives_what_translate_gives` (theory over at least 30 sentences: every English example in
    `README.md`, ten from `tests/HotSearch.Tests/English/ResultOptionTests.cs`, one with two readings such as
    `patients born after 01/02/1980`, one that fails such as `the weather tomorrow`, and one over the length limit):
    the outcomes are equal. Each reading's English, request and messages are equal to the `Translate` reading's.
    The top-level request and messages are equal.
  - `Interpret_null_throws`: `ArgumentNullException`.
- [ ] **Step 2: Run them.** Expected: FAIL (`Interpret` does not exist).
- [ ] **Step 3: Implement.** Give the private pipeline a `forQuery` flag. Build `Translation` from the readings by
  adding each query. Do not copy the pipeline. Add **R232**: `Interpret` is the core's step for outputs other than a
  FHIR query. `Translate` is `Interpret` and a FHIR query for each reading. Document `Interpret` in
  `src/HotSearch/README.md` in two sentences.
- [ ] **Step 4: Run** `dotnet test tests/HotSearch.Tests`. Expected: PASS.
- [ ] **Step 5: Commit** `git commit -m "Add Interpret for outputs other than a FHIR query"`

---

### Task 3: Read counts by groups

**Files:**
- Create: `src/HotSearch/English/EnglishParser.Breakdowns.cs`
- Modify: `src/HotSearch/English/EnglishParser.cs` (register the clause), `src/HotSearch/English/EnglishParser.Options.cs`,
  `src/HotSearch/Message.cs`, `docs/decisions.md`
- Test: `tests/HotSearch.Tests/English/BreakdownParserTests.cs`

**Interfaces:**
- Consumes: Task 1's model; Task 2's `Interpret` (all tests in this task use it).
- Produces: `MessageCodes.BreakdownNeedsMeasure = "breakdown-needs-measure"`, `CannotGroup = "cannot-group"`,
  `NotWithBreakdown = "not-with-breakdown"` (all errors).
- Grammar, in this task:
  - `by <group> {and|, <group>}` is an option clause of the subject, read where `sorted by` is read.
  - A group is a parameter of the subject type named by its code, its code with spaces or an everyday word, through
    the same lookup that filters use (`ParameterNames.Match`). Parameters from `ExtraParameters` work the same way.
  - `by` straight after `sorted` or `ordered` stays a sort. `by` inside a quoted value stays the value.
  - `how many` (the `CountWords`) with groups gives `Summary` null and the measure `Count`.

- [ ] **Step 1: Write the failing tests** (all through `new SearchTranslator(FhirVersion.R4).Interpret(text)`):
  - `How_many_by_one_group`: `how many patients by gender` succeeds with
    `Breakdown([new("gender", null, null)], [new(MeasureKind.Count, null)], null)`, `Summary` null and no criteria.
  - `Groups_follow_the_conditions`: `how many conditions with clinical status active by code` has the criterion on
    `clinical-status` and the group `code`.
  - `Two_groups`: `how many patients by gender and address city` and `how many patients by gender, address city`
    both give the groups `gender` then `address-city`.
  - `A_group_is_on_the_subject`: `how many patients with a condition with code SNOMED 44054006 by gender` gives a
    `_has` criterion and the group `gender` on Patient.
  - `A_group_from_extra_parameters`: with an extra token parameter `ethnic-category` on Patient,
    `how many patients by ethnic category` groups `ethnic-category`.
  - `By_without_a_measure_is_an_error`: `patients by gender` fails with `breakdown-needs-measure`. Its suggestion is
    `how many patients by gender`.
  - `Sorted_by_stays_a_sort`: `patients sorted by gender` gives the sort key `gender` and no breakdown.
  - `By_in_a_quoted_value_stays_a_value`: `practitioners named "Stand by"` gives a name criterion and no breakdown.
  - `A_number_or_quantity_cannot_be_a_group`: `how many observations by value quantity` fails with `cannot-group`.
    The message says that a number or quantity is measured with average, smallest or largest. A composite or
    special parameter fails the same way.
  - `Options_not_with_a_breakdown` (theory): `how many patients by gender newest first`,
    `... by gender, first 10`, `... by gender, count only`, `how many patients and practitioners by gender`,
    `how many observations by code including the patient` each fail with `not-with-breakdown`. The message names the
    option (not a value). The `first N` one suggests `top N`.
  - `Translate_refuses_a_breakdown`: `Translate("how many patients by gender")` fails with `breakdown-needs-sql`.
    `Translate("patients by gender")` fails with `breakdown-needs-measure` and keeps its suggestion.
- [ ] **Step 2: Run them.** Expected: FAIL.
- [ ] **Step 3: Implement** the clause and the checks in `CompleteOptions`. A group named twice is `cannot-group`.
  Add **R233**: a breakdown needs a measure. Groups are token, string, date, reference and uri parameters of the
  subject. A breakdown has one resource type and no sort, page size, include or other result option.
- [ ] **Step 4: Run** `dotnet test tests/HotSearch.Tests`. Expected: PASS.
- [ ] **Step 5: Commit** `git commit -m "Read counts by groups"`

---

### Task 4: Dates, code systems and top N in groups

**Files:**
- Modify: `src/HotSearch/English/EnglishParser.Breakdowns.cs`, `src/HotSearch/Message.cs`
- Test: `tests/HotSearch.Tests/English/BreakdownParserTests.cs`

**Interfaces:**
- Produces: `MessageCodes.GroupDate = "group-date"` (note).
- Grammar:
  - `by year`, `by month`, `by day` with no parameter use the dates that `newest first` uses
    (`DefaultDates`). Several dates give a reading for each, each with a `group-date` note that names the parameter.
    No date is `cannot-group` with the suggestion `by year of last updated`.
  - `by year|month|day of <date parameter>` names the date. `of birth` names `birthdate` where the type has it.
  - `by <date parameter>` with no part groups by the value as written: `Part` null.
  - `by <code system name> <token parameter>` sets `System` to the system's URL from the vocabulary.
  - `top N` (N a whole number of 1 or more), alone or after a comma, sets `Top`. `top N` with no breakdown is
    `bad-option-value` with the suggestion `first N`.

- [ ] **Step 1: Write the failing tests:**
  - `By_month_uses_the_default_date`: `how many encounters in 2024 by month` groups `new("date", DatePart.Month, null)`.
  - `By_year_of_birth`: `how many patients born after 1980 by gender and year of birth` groups `gender` then
    `new("birthdate", DatePart.Year, null)`.
  - `By_month_of_a_named_date`: `how many conditions by month of onset date` groups `onset-date` by month.
  - `A_date_with_no_part`: `how many patients by birth date` groups `birthdate` with `Part` null.
  - `By_month_with_several_dates` (Review Focus): a type whose `newest first` has two readings gives two readings
    for `how many <type> by month`. Each groups one of the dates and has a `group-date` note. The outcome is
    `Ambiguous`.
  - `A_part_on_a_date_only`: `how many patients by month of gender` fails with `cannot-group`.
  - `By_snomed_code`: `how many conditions by SNOMED code` groups `new("code", null, "http://snomed.info/sct")`.
  - `Top_n`: `how many observations by patient, top 10` and `how many observations by patient top 10` give
    `Top` 10. `top 0` is `bad-option-value`. `top 10 observations` is `bad-option-value` with the suggestion
    `first 10`.
- [ ] **Step 2: Run them.** Expected: FAIL.
- [ ] **Step 3: Implement.**
- [ ] **Step 4: Run** `dotnet test tests/HotSearch.Tests`. Expected: PASS.
- [ ] **Step 5: Commit** `git commit -m "Read dates, code systems and top N in groups"`

---

### Task 5: Read measures

**Files:**
- Modify: `src/HotSearch/English/EnglishParser.Breakdowns.cs`, `src/HotSearch/English/EnglishParser.Options.cs`
  (`LeadingSubjects`), `src/HotSearch/English/Draft.cs`, `src/HotSearch/Message.cs`, `docs/decisions.md`
- Test: `tests/HotSearch.Tests/English/BreakdownParserTests.cs`

**Interfaces:**
- Produces: `MessageCodes.CannotMeasure = "cannot-measure"` (error).
- Grammar: `<measure> <parameter> [in [<code system name>] <unit>] of <subject> [<conditions>] [by <groups>] [top N]`,
  read where `how many` is read (before the subject, after an optional verb and `the`).
  - Measure words: `average` or `mean` (Average); `smallest`, `lowest` or `minimum` (Smallest); `largest`,
    `highest` or `maximum` (Largest); `smallest and largest` or `lowest and highest` (Smallest then Largest).
  - The parameter is named as in a filter and is looked up on the subject type after `of`. `value` means
    `value-quantity` where the type has it. `component value` means `component-value-quantity`.
  - The unit is read as a quantity value's unit is (`UnitAt`, `IsUnitWord`, quotes). Its system comes from a code
    system name before it.
  - A measure with no `by` is a breakdown with no groups.

- [ ] **Step 1: Write the failing tests:**
  - `Average_by_month`: `average value of observations with code SNOMED 364075005 by month` gives the measure
    `new(MeasureKind.Average, "value-quantity")`, the code criterion and the group `date` by month.
  - `Smallest_and_largest`: `smallest and largest value of observations with code SNOMED 271649006 by patient`
    gives two measures on `value-quantity` in that order and the group `patient`.
  - `Component_value`: `average component value of observations with component code SNOMED 271649006 by month`
    measures `component-value-quantity` with a `component-code` criterion.
  - `A_named_unit`: `average value in UCUM mm[Hg] of observations with code SNOMED 271649006` gives
    `new(MeasureKind.Average, "value-quantity", "http://unitsofmeasure.org", "mm[Hg]")` and no groups.
  - `A_measure_needs_a_number`: `average gender of patients` fails with `cannot-measure`. The message names the
    parameter and says that average, smallest and largest take a number or a quantity.
  - `Synonyms` (theory): `mean`, `lowest`, `minimum`, `highest`, `maximum` and `lowest and highest` give the same
    measures as the spec's words.
- [ ] **Step 2: Run them.** Expected: FAIL.
- [ ] **Step 3: Implement.** Add **R234**: `value` in a measure means `value-quantity` where the type has it. A unit
  named in a measure keeps only that unit. It is held on the measure.
- [ ] **Step 4: Run** `dotnet test tests/HotSearch.Tests`. Expected: PASS.
- [ ] **Step 5: Commit** `git commit -m "Read measures of numbers and quantities"`

---

### Task 6: Write breakdowns in English

**Files:**
- Create: `src/HotSearch/English/SentenceWriter.Breakdowns.cs`
- Modify: `src/HotSearch/English/SentenceWriter.cs` (a breakdown is written before the `how many` path),
  `src/HotSearch/English/SentenceWriter.Options.cs`
- Test: `tests/HotSearch.Tests/English/BreakdownWriterTests.cs`

**Interfaces:**
- Consumes: Tasks 3 to 5.
- The English, in the forms the parser reads:
  - Count: `how many <subject> <conditions> by <groups>`. Other measures: `<measures> <parameter words> [in <system>
    <unit>] of <subject> <conditions> [by <groups>]`. Then `, top N`.
  - Groups are joined with ` and `. A date part on the type's only default date is `by <part>`. Otherwise it is
    `by <part> of <parameter words>`. `birthdate` is `of birth`. A system is `by <system name> <parameter words>`.

- [ ] **Step 1: Write the failing tests:**
  - `Every_spec_sentence_reads_back` (theory over the ten sentences of the spec's "Breakdown sentences" table, the
    ethnic category one with an extra parameter): `Interpret(text)` succeeds. Its reading's English is not empty.
    `Interpret(english)` gives the same request. No reading has `no-english`.
  - `The_english_is_the_sentence` (theory): for `how many patients by gender`,
    `how many observations by patient, top 10` and
    `smallest and largest value of observations with code SNOMED 271649006 by patient` the English is the sentence
    itself.
  - `A_date_that_is_not_the_default_is_named`: the readings of Task 4's `By_month_with_several_dates` each name
    their date in English. Each English reads back to its own request only.
- [ ] **Step 2: Run them.** Expected: FAIL.
- [ ] **Step 3: Implement.**
- [ ] **Step 4: Run** `dotnet test tests/HotSearch.Tests`. Expected: PASS.
- [ ] **Step 5: Commit** `git commit -m "Write breakdowns in English"`

---

### Task 7: SQL for counts by groups

**Files:**
- Create: `src/HotSearch.BigQuery/Writing/BreakdownSql.cs`, `src/HotSearch.BigQuery/Writing/GroupSql.cs`,
  `src/HotSearch.BigQuery/Writing/OutputNames.cs`
- Modify: `src/HotSearch.BigQuery/BigQueryTranslator.cs`, `src/HotSearch.BigQuery/BigQueryMessageCodes.cs`,
  `src/HotSearch.BigQuery/Writing/RequestWriter.cs`, `docs/decisions.md`
- Test: `tests/HotSearch.BigQuery.Tests/BreakdownTests.cs`

**Interfaces:**
- Consumes: `SearchTranslator.Interpret` (Task 2). `BigQueryTranslator.Translate` calls it in place of `Translate`.
  `TranslateQuery` does not change.
- Produces: `internal static bool BreakdownSql.TryWrite(WriterContext context, SearchRequest request, string type,
  Breakdown breakdown, SqlText sql)`, called by `RequestWriter.Write` when `request.Options.Breakdown` is not null.
  `GroupSql` writes one group's columns and, where needed, its `LEFT JOIN UNNEST`. `OutputNames` gives each output
  column a name that passes `Names.IsField`.
- Produces: `BigQueryMessageCodes.CountsInEachGroup = "counts-in-each-group"`,
  `ReferenceNotGrouped = "reference-not-grouped"` (notes).
- The statement for a count:
  ```sql
  SELECT
    <group column> AS <name>,
    ...
    COUNT(DISTINCT t.id) AS count
  FROM `<dataset>.<Type>` AS t
  LEFT JOIN UNNEST(<values of a group>) AS g1
  WHERE <the criteria, as the writer writes them now>
  GROUP BY 1, 2
  ORDER BY 1 ASC NULLS LAST, 2 ASC NULLS LAST
  ```
  With `Top`: `ORDER BY <the first measure's position> DESC, 1 ASC NULLS LAST, ...` then `LIMIT <n>` (a value, as
  `_count`'s limit is).
- A group's column:
  - One path, no repeating step and no step condition: the column itself, such as `t.gender`.
  - Paths without a repeating step that start with the same step (the types of one choice element): `COALESCE` of
    each, as a record has one value of a choice.
  - Otherwise `LEFT JOIN UNNEST(<values>) AS gN`. The values of a path are `ARRAY(SELECT <leaf> FROM UNNEST(...)
    AS cN ... [WHERE <step conditions>])`, or `IF(<leaf> IS NULL, [], [<leaf>])` with no repeating step. Several
    paths are joined with `ARRAY_CONCAT`. A record with no value has one row with NULL: the none row. This form adds
    the note `counts-in-each-group`, which names the parameter only.
- The leaf and the columns, by parameter type and path type:
  - token: code, boolean, string, id and uri paths give one column `<name>`. Coding and CodeableConcept give
    `STRUCT(system, code)` and the columns `<name>_system` and `<name>_code`. Identifier and ContactPoint give
    `<name>_system` and `<name>_value`. Kinds that differ in one parameter are `not-in-sql`. With a `System`, only
    the codings of that system count (`c.system = <value>`) and the one column `<name>` holds the code.
  - string: string and markdown give `<name>`. HumanName, Address and other complex types are `not-in-sql`, with a
    message that suggests a part such as `family`.
  - uri: the value as stored, `<name>`.
  - reference: the typed ids. A path narrowed to one type gives `<name>` holding the id, such as
    `t.subject.patientId`. Several types give `STRUCT(<type as a value> AS type, <id> AS id)` and the columns
    `<name>_type` and `<name>_id`. A `Reference(Any)` path is `not-in-sql`. Every reference group adds the note
    `reference-not-grouped`: a reference that is not to a record in the dataset, such as an absolute URL, is in the
    none row.
  - date: Task 8. Until then a date group is `not-in-sql`.
- Output names (`OutputNames`): the parameter code in lower case with each character outside `a-z`, `0-9` and `_`
  changed to `_`, and `_` in front of a leading digit. Suffixes as above. A name already used gets `_2`, `_3`. Names
  are written with `Field`, which quotes a reserved word.

- [ ] **Step 1: Write the failing tests** (through `Sql.English`, dataset `my-project.fhir_export`; add a helper
  `Sql.Where(string english)` that returns the readable SQL from `\nWHERE` up to the end, for the same sentence
  without its breakdown):
  - `Count_by_gender`: `how many patients by gender` gives exactly
    `"SELECT\n  t.gender AS gender,\n  COUNT(DISTINCT t.id) AS count\nFROM `my-project.fhir_export.Patient` AS t\nGROUP BY 1\nORDER BY 1 ASC NULLS LAST"`
    and no message.
  - `Count_by_code_counts_each_coding_once` (Review Focus): `how many conditions by code` has
    `LEFT JOIN UNNEST(ARRAY(SELECT AS STRUCT c1.system, c1.code FROM UNNEST(t.code.coding) AS c1)) AS g1`, the
    columns `g1.system AS code_system` and `g1.code AS code_code`, `COUNT(DISTINCT t.id)`, `GROUP BY 1, 2` and the
    `counts-in-each-group` note.
  - `By_snomed_code`: `how many conditions by SNOMED code` keeps only codings whose system is the parameter
    `http://snomed.info/sct` and has the one column `code`.
  - `Groups_after_conditions`: `how many conditions with clinical status active by code` has the WHERE of
    `how many conditions with clinical status active` after the joins.
  - `By_patient_top_10`: `how many observations by patient, top 10` has `t.subject.patientId AS patient` (or the
    UNNEST form if the layout's `patient` path repeats), `ORDER BY 2 DESC, 1 ASC NULLS LAST`, `LIMIT 10`
    (`LIMIT @p1` in the parameterized form) and the `reference-not-grouped` note.
  - `By_ethnic_category_with_a_mapping`: with the mapping of `ethnic-category` that `MappingTests` uses
    (`Extension_UKCore_EthnicCategory.value.codeableConcept`), `how many patients by ethnic category` groups the
    codings of every repeat of the extension and uses only columns of the mapping.
  - `A_name_is_not_grouped`: `how many patients by name` is `not-in-sql` and suggests `family`.
  - `Every_name_is_a_field` (theory over extra parameters coded `9-x`, `from` and `a.b`): each output name passes
    `Names.IsField` and the SQL is written.
  - `Readings_keep_their_own_sql`: a breakdown sentence with two readings gives `Ambiguous` with SQL for each.
- [ ] **Step 2: Run them.** Expected: FAIL.
- [ ] **Step 3: Implement.** Add **R235**: `GROUP BY` and `ORDER BY` use column positions, so an output name never
  meets a column of the table. Add **R236**: a count is `COUNT(DISTINCT t.id)`, so a record counts once in each of
  its groups. Add **R237**: a reference group uses the typed ids. Other references are in the none row, with a note.
- [ ] **Step 4: Run** `dotnet test HotSearch.slnx`. Expected: PASS.
- [ ] **Step 5: Commit** `git commit -m "Write SQL for counts by groups"`
- [ ] **Step 6 (controller, owner's OK first): dry run.** Send the readable and parameterized SQL of ten count
  breakdowns from the tests to BigQuery as free dry runs against the all-types test dataset. Every one is accepted.
  This checks `GROUP BY 1`, `ORDER BY 1`, `LEFT JOIN UNNEST(ARRAY(SELECT AS STRUCT ...))`, `ARRAY_CONCAT` and a value
  inside `STRUCT` before Tasks 8 to 10 build on them.

---

### Task 8: SQL for date groups

**Files:**
- Modify: `src/HotSearch.BigQuery/Writing/GroupSql.cs`, `src/HotSearch.BigQuery/BigQueryMessageCodes.cs`,
  `docs/decisions.md`
- Test: `tests/HotSearch.BigQuery.Tests/GroupDateTests.cs`

**Interfaces:**
- Produces: `BigQueryMessageCodes.DateTooShort = "date-too-short"`, `PeriodByStart = "period-by-start"`,
  `TimingNotGrouped = "timing-not-grouped"` (notes). The existing `utc-dates` note is used for TIMESTAMP columns.
- A date group's value, by path type. The name is `<name>` with no part and `<name>_year`, `_month` or `_day`:
  - date and dateTime (STRING): no part is the value as written. Year is `IF(LENGTH(x) >= 4, SUBSTR(x, 1, 4), NULL)`.
    Month uses 7 and Day uses 10. Month and Day add the note `date-too-short`.
  - instant (TIMESTAMP): `FORMAT_TIMESTAMP('%Y', x, 'UTC')`, `'%Y-%m'`, `'%Y-%m-%d'`. No part is
    `FORMAT_TIMESTAMP('%Y-%m-%dT%H:%M:%E*SZ', x, 'UTC')`. These add `utc-dates`.
  - Period: its `start` as a dateTime. A Period with no start has no value. This adds `period-by-start`.
  - Timing: no value. This adds `timing-not-grouped`.
  - Other path types are left out with no message, as in a search (R229).

- [ ] **Step 1: Write the failing tests:**
  - `By_gender_and_year_of_birth`: `how many patients born after 1980 by gender and year of birth` gives exactly
    `"SELECT\n  t.gender AS gender,\n  IF(LENGTH(t.birthDate) >= 4, SUBSTR(t.birthDate, 1, 4), NULL) AS birthdate_year,\n  COUNT(DISTINCT t.id) AS count\nFROM `my-project.fhir_export.Patient` AS t"`
    then `Sql.Where(...)` then `"\nGROUP BY 1, 2\nORDER BY 1 ASC NULLS LAST, 2 ASC NULLS LAST"`.
  - `Encounters_by_month`: `how many encounters in 2024 by month` groups
    `IF(LENGTH(t.period.start) >= 7, SUBSTR(t.period.start, 1, 7), NULL) AS date_month` and has the notes
    `period-by-start` and `date-too-short`.
  - `A_choice_of_dates_is_one_column` (Review Focus): `how many observations by month` writes one `COALESCE` over
    `effective.dateTime`, `effective.period.start` and `effective.instant` (the last with `FORMAT_TIMESTAMP`) and no
    UNNEST. It has `timing-not-grouped`, `period-by-start`, `utc-dates` and `date-too-short`.
  - `Last_updated_by_day`: `how many patients by day of last updated` uses
    `FORMAT_TIMESTAMP('%Y-%m-%d', t.meta.lastUpdated, 'UTC')` and has `utc-dates`.
  - `A_date_with_no_part`: `how many patients by birth date` groups `t.birthDate AS birthdate`.
  - `By_month_with_several_dates`: Task 4's ambiguous sentence gives a reading for each date, each with its own SQL.
- [ ] **Step 2: Run them.** Expected: FAIL.
- [ ] **Step 3: Implement.** Add **R238**: paths of one choice element are one column with `COALESCE`. Add **R239**: a
  date is grouped as written. A TIMESTAMP is grouped in UTC. A Period is grouped by its start. A Timing and a date too
  short for the part go in the none row. Each has a note.
- [ ] **Step 4: Run** `dotnet test HotSearch.slnx`. Expected: PASS.
- [ ] **Step 5: Commit** `git commit -m "Write SQL for date groups"`

---

### Task 9: SQL for measures

**Files:**
- Create: `src/HotSearch.BigQuery/Writing/MeasureSql.cs`
- Modify: `src/HotSearch.BigQuery/Writing/BreakdownSql.cs`, `src/HotSearch.BigQuery/Sql/SqlText.cs`,
  `src/HotSearch.BigQuery/BigQueryMessageCodes.cs`, `docs/decisions.md`
- Test: `tests/HotSearch.BigQuery.Tests/MeasureTests.cs`

**Interfaces:**
- Produces: `BigQueryMessageCodes.NotASingleNumber = "not-a-single-number"` (note).
- A breakdown with a measure other than `Count` uses an inner query that has one row for each record and group:
  ```sql
  SELECT
    r.<group name> AS <group name>,
    ...
    r.unit_system AS unit_system,
    r.unit_code AS unit_code,
    r.unit AS unit,
    AVG(r.value) AS average_value
  FROM (
    SELECT DISTINCT
      t.id AS id,
      <group column> AS <group name>,
      ...
      <value> AS value,
      <unit columns>
    FROM `<dataset>.<Type>` AS t
    <group joins>
    WHERE <criteria>
  ) AS r
  GROUP BY 1, 2, 3, 4
  ORDER BY 1 ASC NULLS LAST, ...
  ```
  The inner lines are indented by two spaces (`SqlText` gains a way to indent the lines it writes). `Count` in this
  form is `COUNT(DISTINCT r.id)`. Smallest is `MIN`, Largest is `MAX`. Measure names are `average_<name>`,
  `smallest_<name>` and `largest_<name>`, where `<name>` drops a trailing `-quantity` (`average_value`).
- The value, by path type: integer, positiveInt, unsignedInt and decimal are the column. Quantity, Age, Count,
  Distance, Duration and SimpleQuantity are `.value`, with `IF(<q>.comparator IS NULL, <q>.value, NULL)` where the
  column has a comparator. Money is `.value`. Range, Ratio, SampledData and other types are left out with the note
  `not-a-single-number`. A value with a comparator is left out with the same note.
- Units (rule 7): a quantity measure adds the columns `unit_system`, `unit_code` and `unit` (the stored `system`,
  `code` and `unit`) to the groups, after the named groups. Money adds `currency`. A number adds nothing. A unit named
  in the measure adds an inner condition (`<q>.system = <value>` when it has a system, and
  `(<q>.code = <value> OR <q>.unit = <value>)`) and no unit columns.
- Paths of one choice element are one value with `COALESCE`, as for groups. A measure parameter that can give
  several values for one record goes to Task 10. Until then it is `not-in-sql`.

- [ ] **Step 1: Write the failing tests:**
  - `Average_by_month`: `average value of observations with code SNOMED 364075005 by month` has the inner
    `SELECT DISTINCT`, `AVG(r.value) AS average_value`, the unit columns after `date_month`, `GROUP BY 1, 2, 3, 4`
    and the WHERE of `observations with code SNOMED 364075005` inside the inner query.
  - `Units_are_never_mixed` (Review Focus): the unit columns are in the SELECT list and in `GROUP BY` of every quantity
    measure without a named unit.
  - `A_named_unit`: `average value in UCUM mm[Hg] of observations with code SNOMED 271649006` has the inner unit
    condition with the values `http://unitsofmeasure.org` and `mm[Hg]`, no unit columns and no `GROUP BY`.
  - `Smallest_and_largest_by_patient`: two measure columns, `MIN(r.value) AS smallest_value` then
    `MAX(r.value) AS largest_value`.
  - `A_comparator_is_left_out`: the value uses `IF(... .comparator IS NULL, ..., NULL)` and the note
    `not-a-single-number` is present.
  - `A_record_counts_once_in_each_group` (Review Focus): `average value of observations by code` keeps
    `SELECT DISTINCT` with `t.id`, so two equal codings on one record give one row.
  - `Top_orders_by_the_first_measure`: `average value of observations by patient, top 5` orders by the position of
    `average_value` descending, then the groups.
- [ ] **Step 2: Run them.** Expected: FAIL.
- [ ] **Step 3: Implement.** Add **R240**: a measure takes single numbers only. A Range, a SampledData and a value
  with a comparator are left out, with a note. A quantity measure is grouped by unit unless the sentence names one.
- [ ] **Step 4: Run** `dotnet test HotSearch.slnx`. Expected: PASS.
- [ ] **Step 5: Commit** `git commit -m "Write SQL for measures"`

---

### Task 10: Measures on picked parts

**Files:**
- Modify: `src/HotSearch.BigQuery/Writing/MeasureSql.cs`, `src/HotSearch.BigQuery/Writing/CompositeSql.cs` (share
  the re-rooting of a path below an element), `src/HotSearch.BigQuery/BigQueryMessageCodes.cs`, `docs/decisions.md`
- Test: `tests/HotSearch.BigQuery.Tests/MeasureTests.cs`

**Interfaces:**
- Produces: `BigQueryMessageCodes.MeasureNeedsPart = "measure-needs-part"` (error).
- A measure parameter can give several values for one record when a kept path has a repeating step. A criterion
  picks out a part when it is a plain parameter criterion on the subject (no chain, `_has` or modifier) whose paths
  all start with the same steps as the measure path, up to and including its first repeating step.
- SQL: the inner query adds `JOIN UNNEST(t.<repeating step>) AS m1 WITH OFFSET AS m1_part`. `m1_part` is in the
  inner `SELECT DISTINCT`, so two picked parts with equal values both count. The value is read below `m1`. Each
  picking criterion is also written on `m1`, with its path below the shared step, in the inner WHERE. The criteria
  stay in the WHERE as they are, as conditions on the record.
- No picking criterion is `measure-needs-part`. The message names the measured parameter and suggests a condition on
  the same part by its parameter name, such as `component code`. A measure whose paths mix a repeating and a
  non-repeating part (such as `combo-value-quantity`) is `not-in-sql`.

- [ ] **Step 1: Write the failing tests:**
  - `Average_component_value`: `average component value of observations with component code SNOMED 271649006 by
    month` has `JOIN UNNEST(t.component) AS m1 WITH OFFSET AS m1_part`, the component code condition on `m1` in the
    inner WHERE, and the value `m1.value.quantity.value` (with its comparator rule).
  - `A_part_needs_a_condition`: `average component value of observations` fails with `measure-needs-part`. Its text
    names no value.
  - `A_mixed_parameter_is_not_in_sql`: `average combo value of observations with combo code SNOMED 271649006` is
    `not-in-sql`.
- [ ] **Step 2: Run them.** Expected: FAIL.
- [ ] **Step 3: Implement.** Add **R241**: a measure on a repeating part counts only the parts that a condition on the
  same part picks out. Each picked part counts.
- [ ] **Step 4: Run** `dotnet test HotSearch.slnx`. Expected: PASS.
- [ ] **Step 5: Commit** `git commit -m "Measure only the parts that a condition picks out"`

---

### Task 11: The coverage page and the check tool

**Files:**
- Modify: `docs/bigquery-coverage.md`, `tests/HotSearch.BigQuery.Tests/CoverageTests.cs`,
  `tests/HotSearch.BigQuery.Tests/HotSearch.BigQuery.Tests.csproj` (link `src/Shared/QueryLook.cs`),
  `tools/HotSearch.BigQueryCheck/SqlChecks.cs`, `tools/HotSearch.BigQueryCheck/Program.cs`
- Create: `tools/HotSearch.BigQueryCheck/breakdown-queries.txt`, `tools/HotSearch.BigQueryCheck/breakdown-rows.txt`,
  `tools/HotSearch.BigQueryCheck/uk-core-mappings.json`

**Interfaces:**
- The coverage page gains a `## Breakdowns` section: the rules in short sentences, every sentence of the spec's
  table as a ` ```sql ` example whose first line is `-- <English>`, and the messages.
- `CoverageTests`: an example whose first line is not a FHIR query (by `QueryLook`) is translated as English.
- Check tool:
  - Query files take English lines too, by the same rule. `dry-run` takes an optional `--mapping <file>`.
  - `breakdown-queries.txt` has every spec sentence and at least 25 more: each group type, each date part, a
    TIMESTAMP, a Period, a mapping, each measure, a named unit, a picked part and top N.
  - A new command `rows --to <bigquery dataset> --cases <file> [--mapping <file>]` runs each case's readable SQL
    and compares the rows with the expected rows. A case is an English line, then one expected row per line
    (tab-separated, `NULL` for null), then a blank line. It prints one line for each case (`same` or `different`)
    and the totals. It keeps nothing. Only cases whose data the committed bundles hold go in the file. A new test
    export needs the owner's OK and is not part of this plan.
  - `breakdown-rows.txt` has about 20 cases with rows worked out by hand from `Bundles/uk-core.json` and
    `Bundles/all-types.json`. They cover the observation dated `2024-01-10T23:30:00-05:00` grouped by day (the 10th),
    a Period grouped by month, a component measure, a record with no value for a group (the none row) and a
    TIMESTAMP grouped by day. The writer of the file reads the bundles for each case and says which records give
    each row.

- [ ] **Step 1: Write the page section and the failing coverage test** (`Every_sql_example_on_the_page_is_what_the_translator_writes`
  runs the English examples). Run: `dotnet test tests/HotSearch.BigQuery.Tests --filter CoverageTests`. Expected:
  FAIL until the harness reads English.
- [ ] **Step 2: Implement the harness change.** Expected: PASS.
- [ ] **Step 3: Write the tool changes and the two files.** Run: `dotnet build tools/HotSearch.BigQueryCheck`.
  Expected: no warnings. `dotnet run --project tools/HotSearch.BigQueryCheck` prints the usage with `rows`.
- [ ] **Step 4: Commit** `git commit -m "List breakdowns on the coverage page and check them"`

---

### Task 12: The command line, the browser tool and the site

**Files:**
- Modify: `src/HotSearch.Cli/Program.cs` (or where errors are printed), `src/HotSearch.Cli/README.md`,
  `src/HotSearch.Demo/Workbench.cs`, `src/HotSearch.Demo/Tool/ToolPage.razor`,
  `src/HotSearch.Demo/wwwroot/bigquery/index.html`
- Test: `tests/HotSearch.Tests/Cli/CommandLineTests.cs`, `tests/HotSearch.Demo.Tests/WorkbenchTests.cs`,
  `tests/HotSearch.Demo.Tests/ToolTests.cs`

**Interfaces:**
- CLI: after a `breakdown-needs-sql` error, a line `To get SQL, run hotsearch sql with the same text.` The exit code
  stays 1. `hotsearch sql "how many patients by gender"` prints the SQL.
- Demo: `Workbench.NeedsSql` is true when the result failed with `breakdown-needs-sql`. The tool page then shows a
  button `Show the BigQuery SQL` under the error. It sets the form to BigQuery SQL and keeps that choice, as the form
  buttons do.
- Site: the BigQuery page gains a section `By groups` (`#by-groups`, in its contents list) with three runs in the
  page's sheet style: `how many patients by gender`, `how many encounters in 2024 by month` and
  `average component value of observations with component code SNOMED 271649006 by month`. Each shows the exact
  output of `hotsearch sql "<text>" --dataset my-project.fhir_export`.

- [ ] **Step 1: Write the failing tests:**
  - CLI `A_breakdown_with_fhir_output_points_to_sql`: `hotsearch "how many patients by gender"` exits 1 and its
    standard error has the `breakdown-needs-sql` message and the hint line. `Sql_writes_a_breakdown`: the `sql`
    command prints a statement with `GROUP BY 1`.
  - Demo `A_breakdown_needs_sql`: the bench with `how many patients by gender` and the readable form has
    `NeedsSql` true. With the SQL form it succeeds.
- [ ] **Step 2: Run them.** Expected: FAIL.
- [ ] **Step 3: Implement**, and the site section. Check the page and the tool in the browser: the button switches the
  form and the SQL shows.
- [ ] **Step 4: Run** `dotnet test HotSearch.slnx`. Expected: PASS.
- [ ] **Step 5: Commit** `git commit -m "Point FHIR output to SQL for breakdowns"`

---

### Task 13: Check breakdowns against BigQuery (controller)

Needs the owner's OK first, with the number of queries.

- [ ] **Step 1: Dry run.** Run: `dotnet run --project tools/HotSearch.BigQueryCheck -- dry-run --to <all-types
  dataset> --queries tools/HotSearch.BigQueryCheck/breakdown-queries.txt --mapping
  tools/HotSearch.BigQueryCheck/uk-core-mappings.json` and the same against the UK Core dataset. Dry runs are free.
  Expected: every query accepted in both forms.
- [ ] **Step 2: Rows.** Run `rows` with `breakdown-rows.txt` against each test dataset (about 20 small queries).
  Expected: every case `same`.
- [ ] **Step 3:** Each rejected query or different case goes to a fix round on the task that wrote that SQL. The
  results (counts only, no names) go in the ledger.

---

### Task 14: Documents

**Files:**
- Modify: `README.md`, `src/HotSearch.BigQuery/README.md`, `src/HotSearch/README.md`,
  `docs/superpowers/specs/2026-12-17-bigquery-sql-design.md`

- [ ] **Step 1: Package README:** a section on breakdowns: the sentence forms, one example with its exact SQL from
  the tests, the measures, units, top N, the none row and the notes. Link the coverage page's Breakdowns section.
- [ ] **Step 2: Main README:** one more line in the `hotsearch sql` example: `hotsearch sql "how many patients by
  gender"` with its exact output (`ReadmeTests` checks it).
- [ ] **Step 3: Core README:** breakdown sentences in a sentence or two and the `breakdown-needs-sql` error.
- [ ] **Step 4: Spec:** say what was built where it differs: `Measure` has a unit, `GROUP BY` and `ORDER BY` use
  positions, a comparator value is left out of a measure, a reference group uses typed ids, and the names of the new
  message codes.
- [ ] **Step 5: Run** `dotnet test HotSearch.slnx`. Expected: PASS.
- [ ] **Step 6: Commit** `git commit -m "Document breakdowns"`
