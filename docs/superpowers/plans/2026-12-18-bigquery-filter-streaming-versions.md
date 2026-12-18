# BigQuery SQL: `_filter`, Streaming, STU3 and R5 Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** `_filter` gets SQL. English with `or` between parameters then works in BigQuery. A stream option queries
Google's current-version views. STU3 and R5 get layouts of their own.

**Architecture:** A new `FilterSql` walks the `_filter` tree that the core already reads. Each test becomes a call to
the parameter type's writer through `RequestWriter.TryWritePaths`. Operators that no search has, such as string `eq`
or date `po`, get a `TryWriteFilter` entry in that type's writer. A NOT is `NOT IFNULL(..., FALSE)`. A record with
no value then passes it as in FHIR. Streaming adds `BigQueryOptions.Source`. With `Stream`, every table name becomes its
view name. What the view holds is learned first by check 4. STU3 and R5 layouts come from the same generator as R4's
and are tested against column lists from check 5.

**Tech Stack:** .NET 10, C# 14, xUnit, Blazor WebAssembly (browser tool), Cloud Healthcare and BigQuery REST APIs
(check tool only).

**Spec:** `docs/superpowers/specs/2026-12-17-bigquery-sql-design.md`, sections "What each part of a request gives"
(the `_filter` row), "Streaming", "Layout data", "To check before building" (checks 4 and 5) and "Order" (steps 4 to
6). Plan 1 (`2026-12-17-bigquery-records-and-counts.md`) built steps 1 and 2. Plan 2
(`2026-12-17-bigquery-breakdowns.md`) built step 3. This plan is the last.

**Sources read for this plan:** the R4 and R5 `_filter` pages (https://hl7.org/fhir/R4/search_filter.html,
https://hl7.org/fhir/R5/search_filter.html) and Google's streaming how-to
(https://cloud.google.com/healthcare-api/docs/how-tos/fhir-bigquery-streaming).

## Global Constraints

- .NET 10, C# 14, nullable on, warnings as errors, no package dependencies. `HotSearch.BigQuery` depends only on
  `HotSearch` and uses only its public API.
- The core does not change in this plan.
- Every existing test passes unchanged, except the tests that expect `_filter has no SQL` (Task 1) and
  `NotSupportedException` for STU3 and R5 (Task 12). Those change with the task that changes the behaviour.
- Released with the core, at the same version, by the same tag.
- The repository is public. Test data and fixtures are synthetic. Examples use UK Core and SNOMED CT. Public text
  never names the owner's Google Cloud project, datasets or stores.
- Messages never repeat a value (R196). Request text never goes in a log, a file or a network call.
- The output is always one `SELECT` statement. Identifiers come only from the layout, the mappings, the column list
  and the dataset option. Values appear only as literals (readable form) and query parameters (parameterized form).
- The SQL never finds more than a FHIR server that follows the specification would (R217). A part it cannot give is
  a `not-in-sql` error. A part it gives with fewer matches has a warning.
- Bad input never throws. Bad options throw `ArgumentException` when they are built.
- Prose in docs, comments and messages: short sentences with no comma before a joining word (", and", ", so",
  ", but", ", or", ", then", ", yet").
- Each run against Google Cloud needs the owner's OK when it comes up, with the number of queries and what it creates.
  The Healthcare service agent gets BigQuery roles only for the length of an export or a stream. They are removed
  afterwards. The check tool never changes IAM and never deletes anything.
- Work is committed and pushed straight to `main`. No pull requests.
- A decision that the code names goes in `docs/decisions.md` under "BigQuery SQL" in the task that names it. This
  plan uses R242 to R250 as listed in each task (`DecisionsTests` checks this).
- Items marked **(call)** were decided while writing this plan. The owner reviews them with the plan.

## Review Focus

- `not (gender eq male)` on a patient with no gender: the patient matches. FHIR's `not` is true when the inner test
  is false. A test on no value is false. A bare `NOT` would give NULL in BigQuery and drop the patient (Task 1
  test `Not_keeps_a_record_with_no_value`).
- `gender ne male` is not `not (gender eq male)`. `ne` means "an item in the set has an unequal value". A patient with
  no gender does not match `ne`. A condition with codings A and B matches `code ne A` (Task 2 tests
  `Ne_needs_a_value` and `Ne_matches_another_coding`).
- A path that SQL leaves out with a warning, such as a Period for a date `eq`, finds fewer records. Under a `not` it
  would find more. There it is an error (Task 3 test `A_left_out_path_under_not_is_an_error`).
- The bracket of a filter-only name applies to the same element as the name after it.
  `relatesTo[code eq replaces].target re DocumentReference/1` must not match a document whose `replaces` points
  elsewhere while another `relatesTo` points at 1 (Task 4 test `A_filter_only_name_tests_one_element`).
- With the stream option a deleted resource is never found or counted. Google's own operation tags in `meta.tag`, if
  the views keep them, never match `_tag` and never count as a tag for `_tag:missing` (Task 9 tests
  `Stream_leaves_out_deleted_resources` and `Stream_tags_are_not_the_users`).

---

## File Structure

```
src/HotSearch.BigQuery/
  Writing/FilterSql.cs              new: the _filter tree, polarity, chains, filter-only names
  Writing/FilterValues.cs           new: a _filter value as the SearchValue that a writer reads
  Writing/RequestWriter.cs          WriteCondition sends FilterCriterion to FilterSql
  Writing/Links.cs                  + TryWriteChainTo: a chain whose rest is a delegate
  Writing/StringSql.cs              + TryWriteFilter: eq, ne, ew
  Writing/TokenSql.cs               + TryWriteFilter: eq, ne, with case ignored
  Writing/DateSql.cs                + TryWriteFilter: eq, ne (same precision), co, po
  Writing/UriSql.cs                 + TryWriteFilter: ne
  Writing/WriterContext.cs          + Source; the table name of a type
  Sql/SqlText.cs                    Table takes the name that the context gives
  BigQuerySource.cs                 new: Export, Stream
  BigQueryOptions.cs                + Source
  BigQueryTranslator.cs             drops filter-support and filter-quantity
  ColumnList.cs                     a column of a view counts for its type
  Layout/Layout.cs                  loads stu3.json and r5.json
  Data/stu3.json, Data/r5.json      new, generated
tools/HotSearch.DataGen/            layouts and minimal bundles for every version
tools/HotSearch.BigQueryCheck/      create-store --version, stream, history, dry-run --fhir; new query and case files
src/HotSearch.Cli/                  --stream
src/HotSearch.Demo/                 a stream setting
tests/HotSearch.BigQuery.Tests/     FilterTests.cs, FilterDateTests.cs, FilterChainTests.cs, StreamTests.cs,
                                    VersionTests.cs, Fixtures/stu3-columns.csv, Fixtures/r5-columns.csv
docs/bigquery-coverage.md           + _filter, streaming and version sections
```

---

## Part A: `_filter`

### Task 1: The filter tree and the tests that are searches

**Files:**
- Create: `src/HotSearch.BigQuery/Writing/FilterSql.cs`, `src/HotSearch.BigQuery/Writing/FilterValues.cs`
- Modify: `src/HotSearch.BigQuery/Writing/RequestWriter.cs`, `src/HotSearch.BigQuery/BigQueryTranslator.cs`,
  `docs/decisions.md`
- Test: `tests/HotSearch.BigQuery.Tests/FilterTests.cs`; the test that expects `_filter has no SQL` in
  `ResultOptionTests.cs` or `TranslatorTests.cs` changes to a parameter that still has none (`_text`)

**Interfaces:**
- Produces: `internal static bool FilterSql.TryWrite(WriterContext context, string row, FilterExpression expression,
  SqlText sql)`. `RequestWriter.WriteCondition` calls it for a `FilterCriterion`. It returns false after an error.
- Produces: `internal static SearchValue? FilterValues.Read(ParameterType type, FilterOperator op, string value)`.
  Null when the value has no form for the type. It never repeats the value in a message.
- A test is written by building a `ParameterCriterion(Steps: [], Code, Modifier, Values: [value])` and calling `RequestWriter.TryWritePaths` with a
  `PathWriter` lambda. Plain searches use `RequestWriter.TryWritePath`. Tasks 2 and 3 pass their `TryWriteFilter`.
- The tree, written with a stack of its own (a filter can be 100 brackets deep, `FilterReader.MaxDepth`):
  - `FilterAnd`: `(<left> AND <right>)`. `FilterOr`: `(<left> OR <right>)`.
  - `FilterNot`: `NOT IFNULL(<inner>, FALSE)`. FilterSql counts the NOTs above each test (its polarity).
  - The whole filter is one condition of the WHERE. Other criteria are ANDed as now.
- A test whose path has one step is written on the row. Its parameter comes from `context.Definition(type, code)` and
  `context.Paths(type, code)`. A mapping then works in a filter as it does elsewhere. Chains and brackets are Task 4.
  Until then a test with more than one step is `not-in-sql`.
- `FilterValues.Read`:
  - token: `system|code`, `|code`, `system|` or `code` as `TokenValue`. Split on a `|` with no `\` before it.
    `\|`, `\,`, `\$` and `\\` stand for the character. The system `loinc`, `snomed`, `rxnorm` or `ucum` stands for
    `http://loinc.org`, `http://snomed.info/sct`, `http://www.nlm.nih.gov/research/umls/rxnorm` or
    `http://unitsofmeasure.org`, as the `_filter` page says **(call)**.
  - string and uri: `TextValue`.
  - date and number: `OrderedValue(prefix, value)`. The prefix has the operator's name: `eq`, `ne`, `gt`, `lt`, `ge`,
    `le`, `ap`, `sa`, `eb`.
  - quantity: `number` or `number|system|code` as `QuantityValue(prefix, number, system, code)`. The system aliases
    apply here too.
  - reference: `Type/id` and `Type/id/_history/v` as `ReferenceValue`. An absolute URL as `UrlReferenceValue`, with
    the version after `/_history/`. A bare id as `ReferenceValue(null, id, null)`.
  - `pr`: `BooleanValue`. `pr true` is `:missing=false`. `pr false` is `:missing=true`. Both go to `MissingSql`.
- The operators of this task and what they are:

  | Type | Operator | SQL |
  |---|---|---|
  | string | `sw` | the plain search (starts with, folded) |
  | string | `co` | `:contains` |
  | number, quantity | `eq` `ne` `gt` `lt` `ge` `le` `ap` `sa` `eb` | the search with that prefix |
  | date | `gt` `lt` `ge` `le` `ap` `sa` `eb` | the search with that prefix |
  | reference | `re` | the plain reference search |
  | any | `pr` | `:missing` |

  Tasks 2 and 3 add the rest. Every other pair of type and operator is `not-in-sql`, with the text
  `_filter has no SQL for <op> on <code>.` and a reason where there is one: `ss`, `sb`, `in` and `ni` need
  terminology. `gt`, `lt`, `ge` and `le` on a string compare first characters only, which the page does not say how to
  do **(call)**. `co` on a number or quantity needs the stored precision, which a FLOAT64 does not keep. A composite has
  no SQL in `_filter` **(call)**.
- `BigQueryTranslator` drops the core's `filter-support` and `filter-quantity` warnings from SQL results. They are
  about FHIR servers. In SQL a quantity with no unit matches every unit, as a quantity search does.

- [ ] **Step 1: Write the failing tests** in `FilterTests.cs`, through `Sql.Query`:
  - `Or_of_two_parameters`: `Patient?_filter=name sw "Smith" or birthdate gt 1980` succeeds. Its WHERE is one
    condition `(<a> OR <b>)`. `<a>` is the WHERE of `Patient?name=Smith` after `WHERE `. `<b>` is that of
    `Patient?birthdate=gt1980`.
  - `English_or_gives_sql`: `Sql.English("patients named Smith or born after 1980")` succeeds with no
    `filter-support` message.
  - `Not_keeps_a_record_with_no_value` (Review Focus): `Patient?_filter=not (birthdate gt 1980)` has WHERE
    `NOT IFNULL(<b>, FALSE)` with `<b>` as above.
  - `Starts_with_and_contains`: `name sw "Smith"` has the WHERE of `Patient?name=Smith`. `name co "mit"` has the
    WHERE of `Patient?name:contains=mit`.
  - `Number_prefixes`: `Observation?_filter=value-quantity ap 5.4` has the WHERE of `Observation?value-quantity=ap5.4`.
    The same for `ge`, `ne` and `eb`.
  - `Quantity_with_a_unit_alias`: `value-quantity gt 5|ucum|mm[Hg]` has the WHERE of
    `Observation?value-quantity=gt5|http://unitsofmeasure.org|mm[Hg]`.
  - `Reference_re`: `Observation?_filter=subject re Patient/123` has the WHERE of `Observation?subject=Patient/123`.
  - `Present`: `gender pr false` has `t.gender IS NULL`. `gender pr true` has `t.gender IS NOT NULL`.
  - `Terminology_has_no_sql` (theory over `ss`, `sb`, `in`, `ni`): `Condition?_filter=code <op> x` is `not-in-sql`
    and its message has no `x`.
  - `String_order_has_no_sql`: `name gt "a"` is `not-in-sql`.
  - `Deep_brackets`: a filter of 100 nested `not (...)` around `gender pr true` gives SQL and does not overflow.
  - `Values_stay_in_literals` (fuzz, as the existing fuzz test does): random string values in `name sw "<v>"` never
    end outside their literal.
- [ ] **Step 2: Run** `dotnet test tests/HotSearch.BigQuery.Tests --filter FilterTests`. Expected: FAIL with
  `_filter has no SQL.`
- [ ] **Step 3: Implement** `FilterValues`, `FilterSql` and the change in `WriteCondition` and the translator. Add
  **R242**: `_filter` is its tree in the WHERE. Each test is written by its type's writer. A NOT is
  `NOT IFNULL(..., FALSE)`. A record with no value then passes it as in FHIR. The core's warnings about servers that do
  not support `_filter` are left out of SQL. The `loinc`, `snomed`, `rxnorm` and `ucum` systems stand for their URLs.
- [ ] **Step 4: Run** `dotnet test HotSearch.slnx`. Expected: PASS.
- [ ] **Step 5: Commit** `git commit -m "Write SQL for _filter"`

---

### Task 2: Strings, tokens and uris that no search has

**Files:**
- Modify: `src/HotSearch.BigQuery/Writing/StringSql.cs`, `src/HotSearch.BigQuery/Writing/TokenSql.cs`,
  `src/HotSearch.BigQuery/Writing/UriSql.cs`, `src/HotSearch.BigQuery/Writing/FilterSql.cs`, `docs/decisions.md`
- Test: `tests/HotSearch.BigQuery.Tests/FilterTests.cs`

**Interfaces:**
- Consumes: `FilterSql`, `FilterValues` (Task 1).
- Produces, each with the `PathWriter` shape plus the operator:
  `internal static bool StringSql.TryWriteFilter(WriterContext context, string row, ColumnPath path, ParameterCriterion
  criterion, FilterOperator op, SqlText sql)`. `TokenSql` and `UriSql` get the same. FilterSql passes them to
  `RequestWriter.TryWritePaths` as a lambda.
- string, on each value and each part of a HumanName or Address, with both sides folded as `StringSql` folds them
  (case and accents):
  - `eq`: `<folded column> = <folded value>`.
  - `ew`: `ENDS_WITH(<folded column>, <folded value>)`.
  - `ne`: `<folded column> <> <folded value>`. A part with no value is not an item. It never matches.
- token `eq` and `ne`: the token search with `ignoreCase: true` for every code, value and system, as the `_filter`
  page says tokens are compared **(call)**. The resource id stays case sensitive. `ne` writes each item as
  `NOT IFNULL(<the eq test of the item>, FALSE)`. A single column also needs `<column> IS NOT NULL`. In a
  CodeableConcept the item is a coding: `EXISTS (SELECT 1 FROM UNNEST(t.code.coding) AS c1 WHERE NOT IFNULL(...,
  FALSE))`.
- uri `eq` is the plain uri search. `ne` is `<column> <> <value>` on each item. Other operators on a uri are
  `not-in-sql` **(call)**. The `_filter` page has no column for uris.

- [ ] **Step 1: Write the failing tests:**
  - `String_eq_folds_case_and_accents`: `Patient?_filter=family eq "Zoë"` has
    `LOWER(REGEXP_REPLACE(NORMALIZE(c1.family, NFD), r'\pM', '')) = LOWER(REGEXP_REPLACE(NORMALIZE('Zoë', NFD), r'\pM', ''))`
    inside the UNNEST of `t.name`.
  - `String_ew`: `family ew "son"` has `ENDS_WITH(` and both sides folded.
  - `Token_eq_ignores_case`: `Patient?_filter=gender eq male` has exactly `WHERE LOWER(t.gender) = LOWER('male')`.
    `Condition?_filter=code eq snomed|44054006` has `LOWER(c1.system) = LOWER('http://snomed.info/sct') AND
    LOWER(c1.code) = LOWER('44054006')`.
  - `English_or_with_a_token`: `Sql.English("patients with gender male or born after 1980")` succeeds.
  - `Id_keeps_its_case`: `Patient?_filter=_id eq Ab1` has `t.id = 'Ab1'`.
  - `Ne_needs_a_value` (Review Focus): `Patient?_filter=gender ne male` has exactly
    `WHERE (t.gender IS NOT NULL AND NOT IFNULL(LOWER(t.gender) = LOWER('male'), FALSE))`.
  - `Ne_matches_another_coding` (Review Focus): `Condition?_filter=code ne 44054006` has
    `EXISTS (SELECT 1 FROM UNNEST(t.code.coding) AS c1 WHERE NOT IFNULL(LOWER(c1.code) = LOWER('44054006'), FALSE))`.
  - `Uri_ne`: `ValueSet?_filter=url ne http://a` has `t.url <> 'http://a'`. `url sw http://a` is `not-in-sql`.
- [ ] **Step 2: Run** `dotnet test tests/HotSearch.BigQuery.Tests --filter FilterTests`. Expected: FAIL.
- [ ] **Step 3: Implement.** Add **R243**: in `_filter` a token is compared with case ignored, except the resource
  id. A string `eq`, `ne` and `ew` fold case and accents as a string search does. `ne` is "an item has an unequal
  value": a record with no value does not match. String order operators, `co` on numbers, terminology operators and
  composites have no SQL.
- [ ] **Step 4: Run** `dotnet test HotSearch.slnx`. Expected: PASS.
- [ ] **Step 5: Commit** `git commit -m "Write _filter string, token and uri tests"`

---

### Task 3: Dates in `_filter`

**Files:**
- Modify: `src/HotSearch.BigQuery/Writing/DateSql.cs`, `src/HotSearch.BigQuery/Writing/FilterSql.cs`,
  `docs/decisions.md`
- Test: `tests/HotSearch.BigQuery.Tests/FilterDateTests.cs`

**Interfaces:**
- Consumes: `FilterSql` (Task 1).
- Produces: `internal static bool DateSql.TryWriteFilter(WriterContext context, string row, ColumnPath path,
  ParameterCriterion criterion, FilterOperator op, SqlText sql)` for `eq`, `ne`, `co` and `po`.
- `eq` is "the same date, with the same precision and time zone", as the `_filter` page says. A STRING column matches
  when its text equals the value's text. `Z` and `+00:00` are the same on both sides. So stored `2024-01-10` is
  `eq 2024-01-10` and not `eq 2024-01`. `ne` is the same test negated on each item that has a value.
- A TIMESTAMP column (`instant`, `meta.lastUpdated`) has lost the precision it was written with. It is compared at
  the value's precision in UTC: `DATE(<column>) = DATE '2024-01-10'` for a day. The note `utc-dates` says so
  **(call)**.
- A Period or a Timing has no single date to compare for `eq` and `ne`. The writer calls `context.LeaveOut()`. The
  test then has the warning `part-not-searched`.
- `co`: the stored value's range contains the value's whole range. A Period's range is its start and end. An open end
  is open. `po`: the two ranges overlap. Both use the ranges `DateSql` already builds for prefixes.
- Polarity: `FilterSql` gives `TryWritePaths` the polarity of the test. A path left out of a test under an odd number
  of NOTs is an error, `not-in-sql`: `_filter has no SQL for <code> under not. SQL cannot search its <type> values.`
  `TryWritePaths` gets a parameter `bool negated`, false by default.

- [ ] **Step 1: Write the failing tests** in `FilterDateTests.cs`:
  - `Eq_is_the_same_precision`: `Patient?_filter=birthdate eq 1980` has exactly `WHERE t.birthDate = '1980'`.
  - `Eq_with_a_time`: `Observation?_filter=date eq 2024-01-10T09:10:00Z` matches the text with `Z` and `+00:00` taken
    as one. It leaves out `effective.period` and `effective.timing` with `part-not-searched`. `effective.instant`
    is compared as a TIMESTAMP with the note `utc-dates`.
  - `Eq_on_a_timestamp`: `Patient?_filter=_lastUpdated eq 2024-01-10` has `DATE(t.meta.lastUpdated) = ` and the
    note `utc-dates`.
  - `Contains`: `Encounter?_filter=date co 2024-01-10` writes the range test on `period.start` and `period.end` with
    an open end allowed.
  - `Overlaps`: `Encounter?_filter=date po 2024` writes the overlap of the stored period with 2024.
  - `A_left_out_path_under_not_is_an_error` (Review Focus): `Observation?_filter=not (date eq 2024-01-10)` is
    `not-in-sql`. `Observation?_filter=not (not (date eq 2024-01-10))` gives SQL with the warning.
- [ ] **Step 2: Run** `dotnet test tests/HotSearch.BigQuery.Tests --filter FilterDateTests`. Expected: FAIL.
- [ ] **Step 3: Implement.** Add **R244**: a date `eq` in `_filter` needs the same precision and time zone. It is a
  text match with `Z` and `+00:00` as one. A TIMESTAMP is compared at the value's precision in UTC, with a note. `co`
  is a range that contains the value. `po` is an overlap. A Period and a Timing are left out of `eq` and `ne`. Add
  **R245**: a path left out under a `not` is an error. Leaving it out there would find more.
- [ ] **Step 4: Run** `dotnet test HotSearch.slnx`. Expected: PASS.
- [ ] **Step 5: Commit** `git commit -m "Write _filter date tests"`

---

### Task 4: Chains, brackets and filter-only names

**Files:**
- Modify: `src/HotSearch.BigQuery/Writing/Links.cs`, `src/HotSearch.BigQuery/Writing/FilterSql.cs`,
  `docs/decisions.md`
- Test: `tests/HotSearch.BigQuery.Tests/FilterChainTests.cs`

**Interfaces:**
- Consumes: `FilterSql` (Tasks 1 to 3).
- Produces: `internal delegate bool RowCondition(WriterContext context, string row, SqlText sql);` and
  `internal static bool Links.TryWriteChainTo(WriterContext context, string row, string referenceCode, string?
  targetType, Func<string, bool> fits, RowCondition rest, SqlText sql)`. It writes the same semi-joins as
  `TryWriteChain` and the same errors. `fits(target)` says whether a target type takes the rest. `TryWriteChain`
  becomes a call to it. Every existing chain test passes unchanged.
- A chain step `subject.name co "pet"`: `TryWriteChainTo(context, row, "subject", null, fits, rest)`. A target fits
  when it has the next step's parameter and every parameter named in this step's bracket at its own level.
- A bracket on a chain step, `subject[gender eq female].name sw "Jones"`: inside the semi-join the target row gets
  `(<bracket> AND <rest>)`. Both hold on the same target record.
- A filter-only name of the R4 page (`FilterReader.FilterOnlyParameters` lists them; FilterSql keeps its own copy of
  the six entries, as the list is internal to the core): its bracket and the name after it are tests of the child
  parameters on one element. The element is the run of first steps that the paths of both child parameters share,
  ending at a repeating step. The SQL is `EXISTS (SELECT 1 FROM UNNEST(<element>) AS cN WHERE <bracket on cN> AND
  <rest on cN>)`. Each child test is written with `PathWalk.Below` on the element row, as `CompositeSql` writes its
  parts. With no shared repeating step both are written on the row itself.
- A filter-only name is `not-in-sql` when the version or the type has no parameter for a child. It is also `not-in-sql` when
  the children share no element. In R4 that is `related` on Observation and `event`, `item` and `item-event` on ServiceRequest.
  `relatesTo` on DocumentReference and `characteristic` on Group have SQL. STU3 and R5 give `not-in-sql` for every
  filter-only name: the R5 page dropped them **(call)**.

- [ ] **Step 1: Write the failing tests** in `FilterChainTests.cs`:
  - `A_chain`: `Observation?_filter=subject.name co "pet"` has the semi-joins of `Observation?subject.name:contains=pet`.
  - `Every_chain_test_still_passes`: run the existing `ReferenceTests` chain cases. No change.
  - `A_bracket_on_a_chain_step`: `Observation?_filter=subject[gender eq female].name sw "Jones"` has one semi-join
    into `Patient` whose WHERE has both tests. It has no semi-join into a type without `gender`.
  - `A_filter_only_name_tests_one_element` (Review Focus): `DocumentReference?_filter=relatesTo[code eq
    replaces].target re DocumentReference/1` has exactly one `EXISTS (SELECT 1 FROM UNNEST(t.relatesTo) AS c1 WHERE `
    with `LOWER(c1.code) = LOWER('replaces')` and `c1.target.documentReferenceId = '1'` inside it.
  - `A_filter_only_name_with_no_parameter`: `Observation?_filter=related[type eq has-component].target re
    Observation/4` is `not-in-sql`.
  - `Pr_on_a_chain`: `Observation?_filter=subject.name pr true` has a semi-join whose WHERE is the
    `:missing=false` test of `name`.
- [ ] **Step 2: Run** `dotnet test tests/HotSearch.BigQuery.Tests --filter FilterChainTests`. Expected: FAIL.
- [ ] **Step 3: Implement.** Add **R246**: a chain in `_filter` is a semi-join as in R218. A bracket on a chain step
  holds on the same target record as the rest. A filter-only name of the R4 page tests its bracket and the name after
  it on one element. It has no SQL where its children have no parameters. It has none in STU3 or R5.
- [ ] **Step 4: Run** `dotnet test HotSearch.slnx`. Expected: PASS.
- [ ] **Step 5: Commit** `git commit -m "Write _filter chains and filter-only names"`

---

### Task 5: Document `_filter` and add its checks

**Files:**
- Modify: `docs/bigquery-coverage.md`, `src/HotSearch.BigQuery/README.md`,
  `tools/HotSearch.BigQueryCheck/Program.cs`, `tools/HotSearch.BigQueryCheck/SqlChecks.cs`
- Create: `tools/HotSearch.BigQueryCheck/filter-queries.txt`, `tools/HotSearch.BigQueryCheck/filter-rows.txt`

**Interfaces:**
- Coverage page: a section `## _filter` with the operator table of Tasks 1 to 3 by type, the NOT rule, `ne`, chains,
  brackets and filter-only names. One ` ```sql ` example for each row of the table, run by `CoverageTests` as the
  other examples are. The rows `_filter` in "Common parameters" and `*._filter` in "Parameters with no SQL" change to
  point at the section. The English `or` sentences from the core's tests (`patients with gender male or born after
  1980`, `patients named Smith or with gender male`, `patients without a gender or named Smith`) appear as English
  examples.
- Package README: "Limits" drops `_filter`. A short `_filter` section links the coverage page.
- Check tool: `rows` cases may start with a FHIR query as well as English, by the rule query files use.
- `filter-queries.txt`: every example of the coverage section and at least 25 more: each operator on each type it
  works on, `not`, nested brackets, a chain, a bracket on a chain step, `relatesTo[...]`, a TIMESTAMP and a mapping.
- `filter-rows.txt`: about 12 cases on the UK Core dataset with `&_elements=id`. Each expected row is then one id. Work
  each one out from `Bundles/uk-core.json` and say in a comment which records give the rows. Include `not` on a value
  the patient lacks and `ne` on the same value. No new export is needed.

- [ ] **Step 1: Write the section and its examples.** Run `dotnet test tests/HotSearch.BigQuery.Tests --filter
  CoverageTests`. Expected: PASS.
- [ ] **Step 2: Write the tool change and the two files.** Run `dotnet build tools/HotSearch.BigQueryCheck`.
  Expected: no warnings.
- [ ] **Step 3: Run** `dotnet test HotSearch.slnx`. Expected: PASS.
- [ ] **Step 4: Commit** `git commit -m "Document _filter in SQL and add its checks"`

---

### Task 6: Check `_filter` against BigQuery (controller)

Needs the owner's OK first, with the number of queries. It uses the existing UK Core and all-types test datasets.

- [ ] **Step 1: Dry run** `filter-queries.txt` against both datasets, with `--samples no` and the UK Core mapping.
  Dry runs are free. Expected: every query accepted in both forms.
- [ ] **Step 2: Rows** with `filter-rows.txt` on the UK Core dataset (about 12 small queries). Expected: every case
  `same`.
- [ ] **Step 3:** A rejected query or a different case goes to a fix round on the task that wrote that SQL. The
  counts (no names) go in the ledger.

---

## Part B: Streaming

### Task 7: Check tool commands for streaming

**Files:**
- Modify: `tools/HotSearch.BigQueryCheck/Program.cs`, `tools/HotSearch.BigQueryCheck/Google.cs`
- Create: `tools/HotSearch.BigQueryCheck/Bundles/stream-create.json`,
  `tools/HotSearch.BigQueryCheck/Bundles/stream-change.json`

**Interfaces:**
- `create-store` takes `--version STU3|R4|R5`, R4 when left out.
- `stream --dataset <healthcare dataset> --store <fhir store> --to <bigquery dataset>`: creates the BigQuery dataset
  if missing and patches the store's `streamConfigs` with one config: every resource type, `ANALYTICS_V2`, recursion
  depth 2. It prints the config the store returns.
- `history --to <bigquery dataset> --type <resource type>`: for the table `<type>` and for each view of the dataset
  whose name starts with the type, prints one line per row: `id`, `meta.versionId`, `meta.lastUpdated`, the system and
  code of each `meta.tag` and `commitTimestamp`. The bundles are synthetic. The ids are safe to print. It keeps
  nothing.
- `columns` already lists views, since `INFORMATION_SCHEMA.COLUMN_FIELD_PATHS` has them. Check that it does.
- `stream-create.json`: a transaction of three UK Core patients with fixed ids `s1`, `s2` and `s3`, each with a
  `meta.tag` of its own (`http://example.org/tags|test`). It also has two observations for `s1`.
- `stream-change.json`: a transaction that updates `s1` with PUT (a new family name) and deletes `s2`.

- [ ] **Step 1: Write the commands and the bundles.** Run `dotnet build tools/HotSearch.BigQueryCheck`. Expected: no
  warnings. The usage lists `stream` and `history`.
- [ ] **Step 2: Commit** `git commit -m "Add stream and history to the check tool"`

---

### Task 8: Check 4, a stream (controller)

Needs the owner's OK first: a new R4 store, a stream into a new BigQuery dataset, the service agent's BigQuery roles
for the length of the check, about 10 queries.

- [ ] **Step 1:** Create the store. Grant the roles. Run `stream`. Load `stream-create.json`. Wait a minute. Load
  `stream-change.json`. Wait a minute.
- [ ] **Step 2:** Run `columns` into a scratch file outside the repository. Run `history` for `Patient` and
  `Observation`.
- [ ] **Step 3:** Remove the service agent's roles. The store and its stream stay until the owner removes them. The
  tool never deletes.
- [ ] **Step 4: Record what the check showed** in the spec under check 4 ("Done 2026-12-…"), in the words of checks 1
  to 3:
  - the view names (the how-to says `Patientview`);
  - whether the table holds a row for each version and what the delete left in the table and in the view;
  - whether the view still has `s2`. If it has, how its row tells the delete;
  - every `meta.tag` that Google added, with its system and codes, in the table and in the view;
  - whether `commitTimestamp` differs between versions.
- [ ] **Step 5:** Ask the owner before Task 9 if the view holds deleted resources with no column that marks them. Ask
  too if Google's tags have no system of their own. Otherwise put the facts in Task 9's Interfaces block. Commit
  `git commit -m "Record what the stream check showed"`.

---

### Task 9: The stream option

**Files:**
- Create: `src/HotSearch.BigQuery/BigQuerySource.cs`
- Modify: `src/HotSearch.BigQuery/BigQueryOptions.cs`, `src/HotSearch.BigQuery/Writing/WriterContext.cs`,
  `src/HotSearch.BigQuery/Sql/SqlText.cs`, the six callers of `SqlText.Table`, `src/HotSearch.BigQuery/ColumnList.cs`,
  `src/HotSearch.BigQuery/Writing/TokenSql.cs`, `src/HotSearch.BigQuery/Writing/MissingSql.cs`,
  `src/HotSearch.BigQuery/Writing/GroupSql.cs`, `docs/decisions.md`
- Test: `tests/HotSearch.BigQuery.Tests/StreamTests.cs`

**Interfaces:**
- Consumes: the facts of Task 8. The text below assumes what Google's how-to says: the view of `Patient` is
  `Patientview` and holds the current version of each resource. Where Task 8 recorded otherwise, use its facts.
- Produces: `public enum BigQuerySource { Export, Stream }` and `public BigQuerySource Source { get; init; } =
  BigQuerySource.Export;` on `BigQueryOptions`. A value outside the enum throws `ArgumentException` in the
  translator's constructor.
- Produces: `internal string WriterContext.TableName(string resourceType)`: the type for `Export`, the view name for
  `Stream`. Every table the SQL reads goes through it: the main table, the chain and `_has` semi-joins, the
  compartments and the breakdowns. `SqlText.Table(string? dataset, string name)` takes the name it gives.
- With a column list, `Has(table, fieldPath)` is asked with the name the SQL reads. A stream's column list has the
  views.
- Deletes: if the view of Task 8 kept deleted resources, every read of a view gets the condition that leaves them out,
  in the WHERE of the main table and of each semi-join. If it left them out, nothing is added.
- Google's tags: if the view keeps tags that Google added, a token search, a `:missing` and a group on `meta.tag` see
  only the tags whose system is not Google's **(call)**. The system comes from Task 8 as a constant of the code. It
  is never a value of the request.

- [ ] **Step 1: Write the failing tests** in `StreamTests.cs`:
  - `Stream_reads_the_view`: with `Source = Stream`, `Patient?gender=male` reads
    ``FROM `my-project.fhir_export.Patientview` AS t``.
  - `Every_table_is_a_view`: a chain, a `_has`, a compartment and a breakdown read only views.
  - `Export_is_unchanged`: the default gives exactly what it gives now.
  - `Stream_leaves_out_deleted_resources` (Review Focus): pins the condition Task 8 calls for. With none it pins that there is none.
  - `Stream_tags_are_not_the_users` (Review Focus): pins `_tag=x`, `_tag:missing=true` and
    `how many patients by _tag` in stream mode, as Task 8 calls for.
  - `A_column_list_of_views`: a column list with `Patientview,gender,STRING` and no `Patient` rows accepts
    `Patient?gender=male` in stream mode and gives `missing-column` in export mode.
- [ ] **Step 2: Run** `dotnet test tests/HotSearch.BigQuery.Tests --filter StreamTests`. Expected: FAIL.
- [ ] **Step 3: Implement.** Add **R247**: with the stream option every table the SQL reads is the view of current
  versions that Google's stream keeps. Add **R248** with what Task 8 found about deletes and Google's tags and what
  the SQL does about them.
- [ ] **Step 4: Run** `dotnet test HotSearch.slnx`. Expected: PASS.
- [ ] **Step 5: Commit** `git commit -m "Query the stream's views"`

---

### Task 10: Streaming in the command line, the browser tool and the documents

**Files:**
- Modify: `src/HotSearch.Cli/Options.cs`, `src/HotSearch.Cli/SqlCommand.cs`, `src/HotSearch.Cli/Program.cs` (usage),
  `src/HotSearch.Cli/README.md`, `src/HotSearch.Demo/Workbench.cs`, `src/HotSearch.Demo/Tool/ToolPage.razor`,
  `src/HotSearch.BigQuery/README.md`, `docs/bigquery-coverage.md`, `src/HotSearch.Demo/wwwroot/bigquery/index.html`,
  `tools/HotSearch.BigQueryCheck/Program.cs`
- Create: `tools/HotSearch.BigQueryCheck/stream-rows.txt`
- Test: `tests/HotSearch.Tests/Cli/CommandLineTests.cs`, `tests/HotSearch.Demo.Tests/WorkbenchTests.cs`

**Interfaces:**
- CLI: `hotsearch sql <text> --stream` sets `Source = Stream`. `--stream` without `sql` is an error, as `--dataset`
  is.
- Check tool: `dry-run` and `rows` take `--stream`, which sets `Source = Stream`.
- Demo: `Workbench.Stream` (bool), a setting beside the dataset, kept as the other settings are. The SQL form shows a
  checkbox `Streamed tables (current versions)`.
- Package README: "Batch exports" becomes "Exports and streams". It says when to use the option. It drops "no option
  for the streaming views yet" from Limits.
- Coverage page: a short `## Streaming` section with one example.
- `stream-rows.txt`: five cases for the stream bundles of Task 7 after both loads: `how many patients` (2),
  `Patient?_elements=id` (`s1` and `s3`), `Patient?family=<the new name>&_elements=id` (`s1`), `how many
  observations` (2) and `how many patients by _tag` with the rows that Task 8's findings give.

- [ ] **Step 1: Write the failing tests:** CLI `Stream_reads_views` (`sql "Patient?gender=male" --stream` prints a
  `FROM` of `Patientview`) and `Stream_needs_sql`. Demo `Stream_setting_reads_views`.
- [ ] **Step 2: Run them.** Expected: FAIL.
- [ ] **Step 3: Implement** and write the documents. Check the setting in the browser tool.
- [ ] **Step 4: Run** `dotnet test HotSearch.slnx`. Expected: PASS.
- [ ] **Step 5: Commit** `git commit -m "Add the stream option to the command line and the tool"`

---

### Task 11: Check the stream SQL against BigQuery (controller)

Needs the owner's OK first, with the number of queries. It uses the stream dataset of Task 8.

- [ ] **Step 1: Dry run** `dry-run-queries.txt` and `filter-queries.txt` with `--stream`. Expected: every query
  accepted.
- [ ] **Step 2: Rows** with `stream-rows.txt` and `--stream`. Expected: every case `same`.

---

## Part C: STU3 and R5

### Task 12: Layouts for STU3 and R5

**Files:**
- Modify: `tools/HotSearch.DataGen/Program.cs`, `tools/HotSearch.DataGen/MinimalBundleWriter.cs`,
  `tools/HotSearch.DataGen/BigQueryLayoutWriter.cs` (only where a version needs it),
  `src/HotSearch.BigQuery/Layout/Layout.cs`, `src/HotSearch.BigQuery/Writing/RequestWriter.cs`, `docs/decisions.md`
- Create: `src/HotSearch.BigQuery/Data/stu3.json`, `src/HotSearch.BigQuery/Data/r5.json` (generated)
- Test: `tests/HotSearch.BigQuery.Tests/VersionTests.cs`, `tests/HotSearch.BigQuery.Tests/CoverageTests.cs`,
  the CLI and Demo tests that expect `NotSupportedException` or its message for STU3 and R5

**Interfaces:**
- DataGen writes `stu3.json`, `r4.json` and `r5.json` into `src/HotSearch.BigQuery/Data/`. R4's file does not
  change (check it with `git diff`). It prints the parameters with no columns for each version.
- `--minimal-bundle <file> [--fhir stu3|r4|r5]` writes the bundle for that version, R4 when left out.
- `Layout.For` loads each version once. It no longer throws `NotSupportedException`. The XML doc of the translator's
  constructor drops that exception.
- R5's types that R4 lacks: `CodeableReference` is a struct with `concept` and `reference`, as its definition has it.
  `integer64` is INT64 **(call; check 5 confirms)**. A parameter whose expression goes through `.concept` or
  `.reference` resolves to those fields.
- Modifiers that only R5 has (`:code-text`, `:text-advanced`, `:iterate`, `:above` and `:below` on a reference)
  and the parameter `_in` are `not-in-sql` **(call)**.

- [ ] **Step 1: Write the failing tests** in `VersionTests.cs`:
  - `Every_version_loads` (theory over STU3, R4 and R5): `new BigQueryTranslator(version)` does not throw.
  - `Stu3_and_r5_write_sql`: `Patient?gender=male` gives `WHERE t.gender = 'male'` in each version.
  - `R5_codeable_reference`: `MedicationRequest?code=http://snomed.info/sct|123` in R5 goes through
    `medication.concept.coding`.
  - `R5_only_modifiers_have_no_sql`: `Condition?code:code-text=dia` in R5 is `not-in-sql`.
  - `CoverageTests`: the test that makes SQL for every parameter of every concrete R4 type runs for each version.
    Each column it uses is in that version's layout. A parameter with no SQL must be listed for its version.
- [ ] **Step 2: Run** `dotnet test tests/HotSearch.BigQuery.Tests --filter "VersionTests|CoverageTests"`. Expected:
  FAIL with `NotSupportedException`.
- [ ] **Step 3: Implement.** Run `dotnet run --project tools/HotSearch.DataGen -- --out src/HotSearch/Definitions/Data`
  (it downloads from hl7.org). Expected: three layouts. `git diff --stat` shows no change to R4's files. Add **R249**:
  the STU3 and R5 layouts come from the generator that made R4's. Where Google's export of a version differs, check 5
  says so and the generator follows it. Add **R250**: modifiers and parameters that only R5 has get no SQL unless a
  later plan adds it.
- [ ] **Step 4: Run** `dotnet test HotSearch.slnx`. Expected: PASS.
- [ ] **Step 5: Commit** `git commit -m "Generate BigQuery layouts for STU3 and R5"`

---

### Task 13: Check 5, STU3 and R5 exports (controller)

Needs the owner's OK first: two new stores (STU3 and R5), two exports into two new BigQuery datasets, the service
agent's BigQuery roles for the length of the exports, two column queries.

- [ ] **Step 1:** Write the minimal bundles of each version with DataGen into a scratch folder outside the
  repository. Read them: every value is synthetic.
- [ ] **Step 2:** For each version: `create-store --version <v>`, `load`, `export`, `columns --out
  tests/HotSearch.BigQuery.Tests/Fixtures/<v>-columns.csv`. The fixture holds names and types only. Remove the roles
  after the exports.
- [ ] **Step 3:** Record in the spec under check 5 ("Done 2026-12-…"): whether `ANALYTICS_V2` works for each version,
  the type of `integer64`, how a `CodeableReference` is stored and any rule that differs from R4's. If an export of a
  version fails, stop and ask the owner before Task 14.
- [ ] **Step 4: Commit** `git commit -m "Add the STU3 and R5 column fixtures"`

---

### Task 14: The STU3 and R5 layouts equal their exports

**Files:**
- Modify: `tests/HotSearch.BigQuery.Tests/LayoutTests.cs`, `tools/HotSearch.DataGen/BigQueryLayoutWriter.cs` and
  `src/HotSearch.BigQuery/Layout/Layout.cs` (only where check 5 showed a difference),
  `src/HotSearch.BigQuery/Data/stu3.json`, `src/HotSearch.BigQuery/Data/r5.json` (regenerated), `docs/decisions.md`

**Interfaces:**
- Consumes: the fixtures and the findings of Task 13.
- `LayoutTests`: the test that compares R4's layout with `r4-columns.csv` becomes a theory over the three versions.
  Extension and contained columns stay out of the comparison, as for R4.

- [ ] **Step 1: Make the comparison a theory.** Run `dotnet test tests/HotSearch.BigQuery.Tests --filter
  LayoutTests`. Expected: R4 passes. STU3 and R5 list their differences.
- [ ] **Step 2: Fix the generator or the reader** for each difference, a rule at a time, with the export as the
  source. A difference that a rule cannot explain goes to the owner. Regenerate. R4's file must not change.
- [ ] **Step 3: Run** `dotnet test HotSearch.slnx`. Expected: PASS. Add each rule that differs from R4's to R249.
- [ ] **Step 4: Commit** `git commit -m "Match the STU3 and R5 layouts to their exports"`

---

### Task 15: Document STU3 and R5

**Files:**
- Modify: `docs/bigquery-coverage.md`, `src/HotSearch.BigQuery/README.md`, `src/HotSearch.Cli/README.md`,
  `README.md`, `src/HotSearch.Demo/wwwroot/bigquery/index.html`, `docs/superpowers/specs/2026-12-17-bigquery-sql-design.md`
- Create: `tools/HotSearch.BigQueryCheck/stu3-queries.txt`, `tools/HotSearch.BigQueryCheck/r5-queries.txt`
- Modify: `tools/HotSearch.BigQueryCheck/Program.cs` (`dry-run --fhir stu3|r4|r5`)

**Interfaces:**
- Coverage page: a section `## STU3 and R5` with what differs from R4: the rules from Task 14, R5's modifiers with no
  SQL, filter-only names, with a list of each version's parameters with no SQL by reason, as R4's list. `CoverageTests`
  checks the lists.
- READMEs: Limits drop "R4 only". The site page says which versions work.
- Spec: the order steps 4 to 6 say what was built and where it differs from the spec.
- `stu3-queries.txt` and `r5-queries.txt`: about 30 lines each, every parameter type, a chain, a `_has`, a `_filter`
  and a breakdown.

- [ ] **Step 1: Write the sections, the lists and the files.** Run `dotnet test HotSearch.slnx`. Expected: PASS.
- [ ] **Step 2: Commit** `git commit -m "Document STU3 and R5 in SQL"`

---

### Task 16: Check STU3 and R5 SQL against BigQuery (controller)

Needs the owner's OK first, with the number of queries. Dry runs are free.

- [ ] **Step 1: Dry run** the SQL of every parameter (the tool's samples) and `<v>-queries.txt` against the dataset of
  Task 13 for each version, with `--fhir <v>`. Expected: every query accepted in both forms.
- [ ] **Step 2:** A rejected query goes to a fix round on Task 12 or 14. The counts go in the ledger. Update the memory
  note: the BigQuery add-on's three plans are done. Publishing waits for the owner, as for the core.
