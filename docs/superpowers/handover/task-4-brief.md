> **From the plan header.** Its Global Constraints bind this task. The
> rest is context for the whole plan, not work for this task: your
> requirements are the Task 4 section after the line of dashes.

# Hotsearch Implementation Plan

**Goal:** A .NET library and command line that turn plain English into FHIR search queries and back, for R4, then STU3 and R5.

**Architecture:** Text and queries both become one `SearchRequest` model. The English parser is driven by definitions generated from the official FHIR files, and returns every valid reading, not the first one. A writer and a reader convert `SearchRequest` to and from a query; an English writer converts it back to text.

**Tech Stack:** .NET 10, C# 14, xUnit 2.9.3, System.Text.Json (in the framework). No other run-time packages.

**Spec:** `docs/superpowers/specs/2026-12-15-hotsearch-design.md`

## Global Constraints

- `net10.0`, `LangVersion` 14.0, `Nullable` enable, `TreatWarningsAsErrors` true, `AnalysisLevel` latest-recommended.
- `src/HotSearch` has no `PackageReference`.
- "FHIR" is not in a product, package or assembly name. `FhirVersion` as a type name is fine.
- No network access, logging or file writes in `src/HotSearch`.
- Bad input returns a `Translation` with messages. Only API misuse (null argument, unknown enum value) throws.
- Nothing goes in a query that the user did not write: no added code system, unit system or resource type, except a type on a chain or reference that the English names.
- Test data contains no real patient details.
- Commit messages have no attribution lines.

## Review Focus

1. Names with punctuation: `named O'Brien`, `named "Smith, John"`. Expected: the apostrophe is not read as a possessive; the comma is escaped as `Smith\,John`. (Task 5)
2. Values that are also keywords: `named May`, `named "And"`. Expected: the value is kept; an unquoted keyword that cannot be read gives an error that suggests quotes. (Task 5)
3. Slash dates: `born after 01/02/1980`. Expected: ambiguous with two readings, never a silent UK or US choice. `13/02/1980` has one reading. (Task 6)
4. Text pasted from Word or Teams: curly quotes, non-breaking spaces, en dashes. Expected: read as the plain characters, with message positions that still match the original text. (Task 5)
5. Misspelled resource or parameter: `pateints named Smith`. Expected: failed, with `patients` suggested. (Task 5)

## File Structure

```
HotSearch.slnx, Directory.Build.props, Directory.Packages.props, global.json, NOTICE
.github/workflows/ci.yml
src/HotSearch/
  FhirVersion.cs  SearchTranslator.cs  Translation.cs  Message.cs  TranslatorOptions.cs
  Definitions/    FhirDefinitions.cs  ParameterDefinition.cs  VersionRules.cs  Data/{stu3,r4,r5}.json
  Model/          SearchRequest.cs  SearchScope.cs  Criterion.cs  SearchValue.cs  Modifier.cs
                  Prefix.cs  Include.cs  ResultOptions.cs  FilterExpression.cs  ValueList.cs
  Query/          QueryWriter.cs  QueryReader.cs  FilterWriter.cs  FilterReader.cs  ValueEscaping.cs  RequestValidator.cs
  English/        Tokenizer.cs  Vocabulary.cs  ResourceNames.cs  ParameterNames.cs  CodeSystems.cs  DateWords.cs
                  EnglishParser.cs (+ partials per clause family)  LinkResolver.cs  RecordGrouping.cs  EnglishWriter.cs
  Servers/        ServerProfile.cs  Data/google-cloud-healthcare.json
src/HotSearch.Cli/             Program.cs  Prompt.cs
tools/HotSearch.DataGen/       Program.cs
tests/HotSearch.Tests/         one folder per library folder, plus Spec/
docs/r4-coverage.md
```

Run all tests with `dotnet test HotSearch.slnx`. A filter is `--filter "FullyQualifiedName~ClassName"`.

---

### Task 4: Query reader and validator

**Files:** Create `Message.cs`, `Query/QueryReader.cs`, `Query/RequestValidator.cs`. Test: `Query/QueryReaderTests.cs`, `Query/RequestValidatorTests.cs`.

**Interfaces, produces:**

```csharp
public enum Severity { Note, Warning, Error }
public sealed record Message(Severity Severity, string Code, string Text, int Start, int Length, IReadOnlyList<string> Suggestions);
public static class QueryReader { public static (SearchRequest? Request, IReadOnlyList<Message> Messages) Read(string query, FhirDefinitions definitions); }
public static class RequestValidator { public static IReadOnlyList<Message> Validate(SearchRequest request, FhirDefinitions definitions); }
```

`Code` is a stable kebab-case id, for example `unknown-parameter`, `modifier-not-allowed`, `prefix-not-allowed`, `pipe-not-allowed`, `chain-target-unclear`. Tests assert codes, not wording.

- [ ] **Step 1: Write the failing tests.** Every row of the Task 3 table reads back to an equal `SearchRequest`, from both `Readable` and `Encoded`, with and without `GET `, `[base]/` or an absolute URL in front. Equal spellings read to equal requests: `birthdate=eq1980` and `birthdate=1980`; `subject:Patient=23` and `subject=Patient/23`; `_count=0` and `_summary=count`. Nothing else is normalised. A parameter that the version does not define reads as a `RawCriterion` with warning `unknown-parameter`, because a server can have its own. Validator cases:

| Query (R4) | Code |
|---|---|
| `Patient?nmae=x` | warning `unknown-parameter`, suggests `name` |
| `Patient?gender:not=male,female` | warning `not-with-list` |
| `Patient?gender=mail` | `unknown-code`, suggests `male` |
| `Condition?code:exact=x` | `modifier-not-allowed` |
| `Patient?telecom=x\|y` | `pipe-not-allowed` (ContactPoint) |
| `Patient?birthdate=23 May 2009` | `bad-date` |
| `DiagnosticReport?subject.name=peter` | warning `chain-target-unclear`, suggests `subject:Patient` and `subject:Location` |
| `Observation?subject:identifier.name=x` | `chain-through-identifier` |
| `AllergyIntolerance?clinical-status=active&clinical-status:missing=true` | warning `missing-with-value` |
| `Patient?_include=Patient:name` | `include-needs-reference` |
| `Patient?_summary=text&_include=Patient:organization` | `include-with-summary-text` |
| `Patient?_query=a&_query=b` | `one-query-only` |
| `?_type=Patient,Observation&gender=male` | `not-shared-by-types` |

  Every code in this table without "warning" is an error.

- [ ] **Step 2: Run, expect failure. Step 3: Implement. Step 4: Run, expect pass.**
- [ ] **Step 5: Commit** `Read and validate existing queries`.

