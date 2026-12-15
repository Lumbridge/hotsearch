> **From the plan header.** Its Global Constraints bind this task. The
> rest is context for the whole plan, not work for this task: your
> requirements are the Task 3 section after the line of dashes.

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

### Task 3: Request model and query writer

**Files:** Create `Model/*`, `Query/QueryWriter.cs`, `Query/ValueEscaping.cs`. Test: `Query/QueryWriterTests.cs`, `Query/ValueEscapingTests.cs`.

**Interfaces, produces:**

```csharp
public sealed class ValueList<T> : IReadOnlyList<T>, IEquatable<ValueList<T>>;   // equal when items are equal; supports [..]
public sealed record SearchRequest(FhirVersion Version, SearchScope Scope, ValueList<Criterion> Criteria,
    ValueList<Include> Includes, ResultOptions Options);

public abstract record SearchScope;
public sealed record TypeScope(string ResourceType) : SearchScope;
public sealed record AllTypesScope(ValueList<string> Types) : SearchScope;       // empty: no _type
public sealed record CompartmentScope(string Compartment, string Id, string? ResourceType) : SearchScope;

public abstract record PathStep;
public sealed record ChainStep(string Code, string? TargetType) : PathStep;
public sealed record HasStep(string SourceType, string ReferenceCode) : PathStep;

public abstract record Criterion;
public sealed record ParameterCriterion(ValueList<PathStep> Steps, string Code, Modifier? Modifier,
    ValueList<SearchValue> Values) : Criterion;
public sealed record FilterCriterion(FilterExpression Expression) : Criterion;   // defined in Task 12
public sealed record RawCriterion(string Name, string Value) : Criterion;

public abstract record SearchValue;
public sealed record TextValue(string Text) : SearchValue;                        // string, uri
public sealed record OrderedValue(Prefix? Prefix, string Literal) : SearchValue;  // number, date
public sealed record TokenValue(string? System, string? Code) : SearchValue;      // null: not stated; System "": no system
public sealed record TypedIdentifierValue(string System, string Code, string Value) : SearchValue;
public sealed record QuantityValue(Prefix? Prefix, string Number, string? System, string? Unit) : SearchValue;
public sealed record ReferenceValue(string? Type, string Id, string? Version) : SearchValue;
public sealed record UrlReferenceValue(string Url, string? Version) : SearchValue;
public sealed record CompositeValue(ValueList<SearchValue> Parts) : SearchValue;
public sealed record NearValue(string Latitude, string Longitude, string? Distance, string? Units) : SearchValue;
public sealed record BooleanValue(bool Value) : SearchValue;                      // :missing

public sealed record Include(bool Reverse, bool Iterate, string? SourceType, string Code, string? TargetType); // Code "*"
public sealed record SortKey(string Code, bool Descending, Modifier? Modifier);
public sealed record ResultOptions { /* init properties: ValueList<SortKey> Sort; int? Count; string? Summary;
    ValueList<string> Elements; string? Total; string? Contained; string? ContainedType; int? MaxResults;
    string? Graph; bool? Score; string? Format; bool? Pretty */ }

public sealed record SearchQuery(string Readable, string Encoded, string PostPath, string PostBody);
public static class QueryWriter { public static SearchQuery Write(SearchRequest request); }
public static class ValueEscaping { public static string Escape(string value); public static IReadOnlyList<string> Split(string value, char separator); public static string Unescape(string value); }
```

- [ ] **Step 1: Write the failing tests.** `Escape("a,b")` is `a\,b`; `xx$xx` is `xx\$xx`; `xx\xx` is `xx\\xx`; `a|b` is `a\|b`. `Split(@"a\,b,c", ',')` is `a\,b` and `c`. Writer cases, each built as a `SearchRequest`:

| Case | Readable |
|---|---|
| token, system and code | `Observation?code=http://loinc.org\|1234-5` |
| token, no system; any code | `Observation?code=\|1234-5`; `Observation?code=http://loinc.org\|` |
| quantity | `Observation?value-quantity=gt5.4\|\|mg` |
| typed chain, two steps | `Observation?subject:Patient.general-practitioner:Practitioner.name=Jones` |
| nested reverse chain | `Patient?_has:Observation:patient:_has:AuditEvent:entity:agent=MyUserId` |
| functional list, `$` not escaped | `AllergyIntolerance?_list=$current-allergies` |
| composite with OR | `Group?characteristic-value=gender$mixed,owner$Eve` |
| iterate, R4 and STU3 | `_include:iterate=...`; `_include:recurse=...` |
| compartment | `Patient/23/Procedure?date=ge2010-01-01&date=le2011-12-31` |
| near, R4 and STU3 | `Location?near=52.48\|-1.89\|10\|km`; `Location?near=52.48:-1.89&near-distance=10\|\|km` |

  Also: `Encoded` for the first row is `Observation?code=http%3A%2F%2Floinc.org%7C1234-5`, `PostPath` is `Observation/_search`, and `PostBody` is `code=http%3A%2F%2Floinc.org%7C1234-5`.
- [ ] **Step 2: Run, expect failure. Step 3: Implement.** Names are not encoded; values use `Uri.EscapeDataString`. Order: criteria in the order given, then includes, then options in the order of `ResultOptions`.
- [ ] **Step 4: Run, expect pass. Step 5: Commit** `Add request model and query writer`.

