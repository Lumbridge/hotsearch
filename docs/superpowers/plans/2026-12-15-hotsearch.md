# Hotsearch Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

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

### Task 1: Solution and definitions for all three versions

**Files:** Create the solution files, `.github/workflows/ci.yml` (restore, build, test on `windows-latest` and `ubuntu-latest`), `NOTICE`, `tools/HotSearch.DataGen/Program.cs`, `src/HotSearch/FhirVersion.cs`, `src/HotSearch/Definitions/*`. Test: `tests/HotSearch.Tests/Definitions/FhirDefinitionsTests.cs`.

**Interfaces, produces:**

```csharp
public enum FhirVersion { Stu3, R4, R5 }
public enum ParameterType { Number, Date, String, Token, Reference, Composite, Quantity, Uri, Special }
public sealed record CompositeComponent(string Code, string Expression);
public sealed record ParameterDefinition(string Resource, string Code, ParameterType Type, string Description,
    string? Expression, bool Repeats, bool AnyTarget, IReadOnlyList<string> ElementTypes, IReadOnlyList<string> Codes,
    IReadOnlyList<string> Targets, IReadOnlyList<CompositeComponent> Components);
public sealed class FhirDefinitions
{
    public static FhirDefinitions For(FhirVersion version);              // cached, thread safe
    public FhirVersion Version { get; }
    public IReadOnlyList<string> ResourceTypes { get; }                  // concrete types only
    public IReadOnlyList<ParameterDefinition> ParametersFor(string resourceType); // own and common
    public ParameterDefinition? Find(string resourceType, string code);  // ordinal, case-sensitive
    public IReadOnlyList<ParameterDefinition> Links(string fromType, string toType);
    public IReadOnlyList<string> RootElements(string resourceType);      // for _elements
    public bool IsInCompartment(string compartment, string resourceType);
    public FhirDefinitions WithParameters(IEnumerable<ParameterDefinition> extra);
}
```

Data sources, for `{v}` in STU3, R4, R5: `https://hl7.org/fhir/{v}/search-parameters.json`, `profiles-resources.json`, `valuesets.json` and `compartmentdefinition-{patient,encounter,practitioner,relatedperson,device}.json`. `Repeats` is true when any element on the expression's path has `max` other than `1`, and when the path cannot be resolved. `ElementTypes` are the data types at the end of the path, for example `Identifier`, `ContactPoint`, `boolean`. `Codes` is the code list when the element has a required binding, else empty. `AnyTarget` is true when `Targets` holds 90% or more of the concrete types. The generator fails if, in R4, the parameters that have a `comparator` are not exactly the number, date and quantity ones. STU3 gives a component definition as `{ "reference": "..." }`; R4 and R5 give a string.

- [ ] **Step 1: Write the failing tests**

```csharp
[Theory]
[InlineData(FhirVersion.Stu3, 117), InlineData(FhirVersion.R4, 146), InlineData(FhirVersion.R5, 158)]
public void Has_every_concrete_resource(FhirVersion v, int count) => Assert.Equal(count, FhirDefinitions.For(v).ResourceTypes.Count);

[Fact] public void Subject_does_not_repeat_and_performer_does()
{
    var d = FhirDefinitions.For(FhirVersion.R4);
    Assert.False(d.Find("Observation", "subject")!.Repeats);
    Assert.True(d.Find("Observation", "performer")!.Repeats);
}

[Fact] public void Reads_element_types_codes_and_any_targets()
{
    var d = FhirDefinitions.For(FhirVersion.R4);
    Assert.Contains("Identifier", d.Find("Patient", "identifier")!.ElementTypes);
    Assert.Equal(["female", "male", "other", "unknown"], d.Find("Patient", "gender")!.Codes.Order());
    Assert.True(d.Find("Observation", "focus")!.AnyTarget);
    Assert.False(d.Find("Observation", "subject")!.AnyTarget);
}

[Fact] public void Links_from_observation_to_patient() =>
    Assert.Equal(["focus", "patient", "performer", "subject"],
        FhirDefinitions.For(FhirVersion.R4).Links("Observation", "Patient").Select(p => p.Code).Order());

[Fact] public void Composite_components_are_codes()
{
    var p = FhirDefinitions.For(FhirVersion.R4).Find("Observation", "code-value-quantity")!;
    Assert.Equal(["code", "value-quantity"], p.Components.Select(c => c.Code));
}

[Fact] public void Procedure_is_in_the_patient_compartment() =>
    Assert.True(FhirDefinitions.For(FhirVersion.R4).IsInCompartment("Patient", "Procedure"));
```

- [ ] **Step 2: Run them.** `dotnet test HotSearch.slnx`. Expected: build fails, types missing.
- [ ] **Step 3: Implement the generator.** `dotnet run --project tools/HotSearch.DataGen -- --out src/HotSearch/Definitions/Data`. It downloads to memory, sorts everything by ordinal name and writes UTF-8 with LF, so a second run gives no diff. If a resource count differs from the test, check the version's `resourcelist.html` and correct whichever is wrong.
- [ ] **Step 4: Implement `FhirDefinitions`** over the embedded files.
- [ ] **Step 5: Run the tests.** Expected: pass. Run the generator again; `git status --short` shows no data change.
- [ ] **Step 6: Commit** `Add solution and generated FHIR definitions`.

### Task 2: Version rules

**Files:** Create `Definitions/VersionRules.cs`, `Model/Modifier.cs`, `Model/Prefix.cs`. Test: `Definitions/VersionRulesTests.cs`.

**Interfaces, produces:**

```csharp
public enum Modifier { Missing, Exact, Contains, Text, Not, Above, Below, In, NotIn, OfType, Identifier, CodeText, TextAdvanced }
public enum Prefix { Eq, Ne, Gt, Lt, Ge, Le, Sa, Eb, Ap }
public sealed class VersionRules
{
    public static VersionRules For(FhirVersion version);
    public bool Allows(Modifier modifier, ParameterDefinition parameter);  // OfType also needs ElementType Identifier
    public bool AllowsPrefix(ParameterType type);
    public bool HasParameter(string underscoreName);                       // _source, _in, _total, ...
    public string IterateWord { get; }                                     // "iterate" or "recurse"
    public bool AllowsFullIncludeWildcard { get; }                         // R5 "*"
}
```

A resource type used as a modifier (`subject:Patient=23`) is not in `Modifier`. The reader turns it into a typed value.

`FhirDefinitions` gains `VersionRules Rules { get; }`, and its common parameters gain the hand-written ones the official files omit: `_has _type _list _filter` (STU3, R4).

- [ ] **Step 1: Write the failing tests.** One `[Theory]` per table in the spec ("Version rules" and "Modifiers for each parameter type in R4"), with one `InlineData` per cell, both the yes and the no cells. Leave out "a resource type", which is not a `Modifier`. Example rows:

```csharp
[InlineData(FhirVersion.Stu3, "Patient", "identifier", Modifier.OfType, false)]
[InlineData(FhirVersion.R4,   "Patient", "identifier", Modifier.OfType, true)]
[InlineData(FhirVersion.R4,   "Patient", "gender",     Modifier.OfType, false)]
[InlineData(FhirVersion.R4,   "ValueSet", "url",       Modifier.Contains, false)]
[InlineData(FhirVersion.R5,   "ValueSet", "url",       Modifier.Contains, true)]
[InlineData(FhirVersion.R4,   "Observation", "code-value-quantity", Modifier.Missing, false)]
```

- [ ] **Step 2: Run, expect failure. Step 3: Implement as static tables. Step 4: Run, expect pass.**
- [ ] **Step 5: Commit** `Add modifier, prefix and parameter rules for each version`.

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

### Task 5: English: subjects and simple parameters

**Files:** Create `SearchTranslator.cs`, `Translation.cs`, `TranslatorOptions.cs`, `English/Tokenizer.cs`, `Vocabulary.cs`, `ResourceNames.cs`, `ParameterNames.cs`, `CodeSystems.cs`, `EnglishParser.cs`. Test: `English/SimpleRequestTests.cs`, `English/TokenizerTests.cs`.

**Interfaces, produces:**

```csharp
public enum Outcome { Success, Ambiguous, Failed }
public sealed record Reading(string English, SearchRequest Request, SearchQuery Query);
public sealed record Translation(Outcome Outcome, SearchRequest? Request, SearchQuery? Query, IReadOnlyList<Reading> Readings, IReadOnlyList<Message> Messages);
public sealed record TranslatorOptions { TimeProvider Clock; IReadOnlyDictionary<string, string> ExtraCodeSystems; IReadOnlyList<ParameterDefinition> ExtraParameters; }
public sealed class SearchTranslator { public SearchTranslator(FhirVersion version, TranslatorOptions? options = null); public Translation Translate(string text); }
```

**Parser rule for every later task:** a clause parser takes a position and returns all results, not the first: `IEnumerable<(T Value, int Next)>`. `Translate` keeps the complete parses, drops those that `RequestValidator` rejects, and removes equal `SearchRequest`s. One left is Success, several is Ambiguous, none is Failed with the message from the furthest position reached. Stop at 32 readings. `Reading.English` is empty until Task 13 supplies the writer.

Code systems: LOINC `http://loinc.org`, SNOMED `http://snomed.info/sct`, RxNorm `http://www.nlm.nih.gov/research/umls/rxnorm`, UCUM `http://unitsofmeasure.org`, ICD-10 `http://hl7.org/fhir/sid/icd-10`, dm+d `https://dmd.nhs.uk`, NHS number `https://fhir.nhs.uk/Id/nhs-number`.

- [ ] **Step 1: Write the failing tests**

```csharp
[InlineData("patients", "Patient")]
[InlineData("Find diagnostic reports", "DiagnosticReport")]
[InlineData("patients named Smith", "Patient?name=Smith")]
[InlineData("patients with gender male", "Patient?gender=male")]
[InlineData("patients whose family name is \"Le Fay\"", "Patient?family=Le Fay")]
[InlineData("observations with code LOINC 1234-5", "Observation?code=http://loinc.org|1234-5")]
[InlineData("observations with code 1234-5", "Observation?code=1234-5")]
[InlineData("observations with code 1234-5 without a system", "Observation?code=|1234-5")]
[InlineData("observations with any LOINC code", "Observation?code=http://loinc.org|")]
[InlineData("patients with NHS number 9434765919", "Patient?identifier=https://fhir.nhs.uk/Id/nhs-number|9434765919")]
[InlineData("observations for patient 23", "Observation?patient=23")]
[InlineData("observations with subject Group/5", "Observation?subject=Group/5")]
[InlineData("value sets with url http://acme.org/fhir/ValueSet/123", "ValueSet?url=http://acme.org/fhir/ValueSet/123")]
[InlineData("patients named O'Brien", "Patient?name=O'Brien")]
[InlineData("patients named \"Smith, John\"", "Patient?name=Smith\\, John")]
[InlineData("patients named “Le Fay”", "Patient?name=Le Fay")]
[InlineData("patients named May", "Patient?name=May")]
public void Translates(string english, string query) // Outcome.Success and Query.Readable
```

  Failures: `pateints named Smith` is Failed, `unknown-resource`, span 0 to 8, suggests `patients`. `diabetic patients` is Failed, `unknown-word`, and the text asks for a code. `patients with gender mail` is Failed, `unknown-code`, suggests `male`. `observations with code headache` is Success with warning `word-used-as-code`, which suggests `code text headache`; it applies to a value of 4 or more letters and nothing else, with no system, on a parameter whose `Codes` is empty. `encounters with status in progress` gives `Encounter?status=in-progress`. `patients named and gender male` is Failed and suggests quotes.
- [ ] **Step 2: Run, expect failure. Step 3: Implement.** Resource nouns come from the type name split at capitals, with English plurals. Parameter names come from the code with hyphens or spaces; everyday words are one table in `ParameterNames.cs`. Suggestions use edit distance of 2 or less. The tokenizer normalises curly quotes, non-breaking spaces and dashes one character for one character, so positions do not move.
- [ ] **Step 4: Run, expect pass. Step 5: Commit** `Translate subjects and simple parameters`.

### Task 6: Dates, numbers and quantities

**Files:** Create `English/DateWords.cs` and the comparison partial of `EnglishParser`. Test: `English/ComparisonTests.cs`. The clock is fixed at 2026-12-15T09:00Z.

- [ ] **Step 1: Write the failing tests**

| English | Query |
|---|---|
| `patients born after 1980` | `Patient?birthdate=gt1980` |
| `patients born on 2 Jan 1980` | `Patient?birthdate=1980-01-02` |
| `patients aged over 60` | `Patient?birthdate=le1965-12-15` |
| `patients aged 60 or over` | `Patient?birthdate=le1966-12-15` |
| `patients aged under 18` | `Patient?birthdate=gt2008-12-15` |
| `observations from 2010-01-01 up to 2011-12-31` | `Observation?date=ge2010-01-01&date=le2011-12-31` |
| `observations in the last 7 days` | `Observation?date=ge2026-12-08` |
| `observations starting after 2013-03-14` | `Observation?date=sa2013-03-14` |
| `observations ending before 2013-03-14` | `Observation?date=eb2013-03-14` |
| `observations about 2013-03-14` | `Observation?date=ap2013-03-14` |
| `risk assessments with probability over 0.8` | `RiskAssessment?probability=gt0.8` |
| `observations with value over 5.4 mg` | `Observation?value-quantity=gt5.4\|\|mg` |
| `observations with value over 5.4 UCUM mg` | `Observation?value-quantity=gt5.4\|http://unitsofmeasure.org\|mg` |
| `observations with value between 4 and 6` | `Observation?value-quantity=ge4&value-quantity=le6` |

  `patients born after 01/02/1980` is Ambiguous with `gt1980-02-01` and `gt1980-01-02`. `patients born after 13/02/1980` is Success. `patients with gender over 5` is Failed, `prefix-not-allowed`. Written digits are kept: `over 5.40` gives `gt5.40`.
- [ ] **Step 2: Run, expect failure. Step 3: Implement.** `value` picks `value-quantity`, `value-string`, `value-concept` or `value-date` from the shape of the value. A date clause with no parameter name uses the type's only date parameter (`_lastUpdated` does not count), else the one named `date`, else it is Ambiguous with one reading for each: `conditions after 2020` gives `abatement-date`, `onset-date` and `recorded-date`. Produce this as `DefaultDate.For(FhirDefinitions d, string resourceType) : IReadOnlyList<ParameterDefinition>` in `DateWords.cs`; Task 10 uses it for sorting.
- [ ] **Step 4: Run, expect pass. Step 5: Commit** `Translate dates, numbers and quantities`.

### Task 7: Modifiers, negatives, missing values, and/or

**Test:** `English/ModifierTests.cs`, `English/AndOrTests.cs`.

- [ ] **Step 1: Write the failing tests**

| English | Query |
|---|---|
| `patients whose given name is exactly Eve` | `Patient?given:exact=Eve` |
| `patients whose given name contains eve` | `Patient?given:contains=eve` |
| `patients whose gender is not male` | `Patient?gender:not=male`, note `not-includes-missing` |
| `patients whose gender is not male or female` | `Patient?gender:not=male&gender:not=female` |
| `patients whose gender is neither male nor female` | the same |
| `patients born not on 1980-01-02` | `Patient?birthdate=ne1980-01-02` |
| `patients without a gender` | `Patient?gender:missing=true` |
| `patients with any gender` | `Patient?gender:missing=false` |
| `conditions with code text headache` | `Condition?code:text=headache` |
| `conditions with code in value set http://acme.org/fhir/ValueSet/cardiac-conditions` | `Condition?code:in=http://acme.org/fhir/ValueSet/cardiac-conditions` |
| `conditions with code not in value set X` | `Condition?code:not-in=X` |
| `conditions with code under SNOMED 126851005` | `Condition?code:below=http://snomed.info/sct\|126851005` |
| `value sets with url under http://acme.org/fhir/` | `ValueSet?url:below=http://acme.org/fhir/` |
| `procedures with location under 42` | `Procedure?location:below=42` |
| `patients with identifier of type http://terminology.hl7.org/CodeSystem/v2-0203\|MR 446053` | `Patient?identifier:of-type=http://terminology.hl7.org/CodeSystem/v2-0203\|MR\|446053` |
| `observations with subject reference identifier http://acme.org/mrn\|123456` | `Observation?subject:identifier=http://acme.org/mrn\|123456` |
| `patients with language FR or NL` | `Patient?language=FR,NL` |
| `patients with language FR and language NL` | `Patient?language=FR&language=NL` |
| `patients with language FR or NL and language EN` | `Patient?language=FR,NL&language=EN` |

- [ ] **Step 2: Run, expect failure. Step 3: Implement. Step 4: Run, expect pass.**
- [ ] **Step 5: Commit** `Translate modifiers and value lists`.

### Task 8: Links: chains and reverse chains

**Files:** Create `English/LinkResolver.cs`. Test: `English/LinkTests.cs`, `English/AttachmentTests.cs`.

**Interfaces, produces:**

```csharp
public sealed record LinkChoice(ParameterDefinition Parameter, bool Reverse, IReadOnlyList<ParameterDefinition> LeftOut);
// Reverse: the parameter is on toType and refers to fromType. One item is a clear link; several are ambiguous; none is no link.
public static class LinkResolver { public static IReadOnlyList<LinkChoice> Resolve(FhirDefinitions d, string fromType, string toType); }
```

Apply the rules to each direction alone, then return the results of both. Order of rules: drop `AnyTarget` parameters unless nothing else is left; named after the type (hyphens removed, case ignored); only candidate; same element. Dropped parameters go in `LeftOut` and in the note. "Same element" compares `Expression` after `.where(...)`, `.as(...)`, `.ofType(...)` and `as X` are removed. Anything left returns all candidates.

- [ ] **Step 1: Write the failing tests**

| English | Query |
|---|---|
| `observations for patients named Smith` | `Observation?patient.name=Smith`, note `other-links` naming performer and focus |
| `diagnostic reports whose subject's name is peter` | `DiagnosticReport?subject.name=peter`, warning `chain-target-unclear` |
| `diagnostic reports whose subject is a patient named peter` | `DiagnosticReport?subject:Patient.name=peter` |
| `observations for patients whose GP is a practitioner named Jones` | `Observation?patient.general-practitioner:Practitioner.name=Jones` |
| `patients with an observation with code 1234-5` | `Patient?_has:Observation:patient:code=1234-5` |
| `patients with an observation with code 123 or 456` | `Patient?_has:Observation:patient:code=123,456` |
| `patients with an observation via performer with code 123` | `Patient?_has:Observation:performer:code=123` |
| `patients with an observation with an audit event via entity with agent MyUserId` | `Patient?_has:Observation:patient:_has:AuditEvent:entity:agent=MyUserId` |
| `observations for practitioner 5` | `Observation?performer=Practitioner/5`, note naming `focus` |

  Ambiguous: `practitioners with a task` has readings for `owner` and `requester` and not for `focus`. `encounters with a condition with code X` has readings `reason-reference:Condition.code=X`, `diagnosis:Condition.code=X` and `_has:Condition:encounter:code=X`. Failed: `patients without an observation` is `cannot-search-for-absence`; `patients with a value set` is `no-link`.
  Attachment: `observations for patients named Smith with identifier X` is Ambiguous with `identifier=X` and `patient.identifier=X`. `observations for patients named Smith, with identifier X` is `Observation?patient.name=Smith&identifier=X`. `observations for (patients named Smith with identifier X)` is `Observation?patient.name=Smith&patient.identifier=X`. `patients with an observation with code X and status final` attaches `status` to the observation, because Patient has none.
- [ ] **Step 2: Run, expect failure. Step 3: Implement. Step 4: Run, expect pass.**
- [ ] **Step 5: Commit** `Translate chains and reverse chains`.

### Task 9: The same record: composites and warnings

**Files:** Create `English/RecordGrouping.cs`. Test: `English/SameRecordTests.cs`.

When two or more criteria share one English noun reached through a `HasStep`, or through a `ChainStep` whose parameter has `Repeats`, first replace a pair with a composite whose components match, else add the warning `may-match-different-records`, whose text says what else would match.

- [ ] **Step 1: Write the failing tests**

| English | Result |
|---|---|
| `patients with an observation with code LOINC 59261-8 and value over 48` | `Patient?_has:Observation:patient:code-value-quantity=http://loinc.org\|59261-8$gt48`, no warning |
| `patients with an observation with code X and status final` | two `_has`, warning |
| `patients with an observation with code X and an observation with code Y` | two `_has`, no warning (two nouns) |
| `observations for patients named Smith born after 1980` | `patient.name` and `patient.birthdate`, no warning (subject does not repeat) |
| `patients whose GP is a practitioner named Joe with address state MN` | two chains, warning |
| `observations with code X and value over 48` | `Observation?code=X&value-quantity=gt48`, no composite (one record already) |
| `observations with component code LOINC 8480-6 and component value under 60` | `Observation?component-code-value-quantity=http://loinc.org\|8480-6$lt60` |
| `groups with characteristic gender and value mixed` | `Group?characteristic-value=gender$mixed` |

- [ ] **Step 2: Run, expect failure. Step 3: Implement. Step 4: Run, expect pass.**
- [ ] **Step 5: Commit** `Keep criteria on the same record`.

### Task 10: Includes and result options

**Test:** `English/IncludeTests.cs`, `English/ResultOptionTests.cs`.

- [ ] **Step 1: Write the failing tests**

| English | Query part |
|---|---|
| `patients including their encounters` | `_revinclude=Encounter:patient` |
| `medication requests including the patient` | `_include=MedicationRequest:patient` |
| `medication requests including their provenances via target` | `_revinclude=Provenance:target` |
| `medication dispenses including the prescription, then including its intended performer` | `_include=MedicationDispense:prescription&_include:iterate=MedicationRequest:intended-performer` |
| `observations including the subject if it is a patient` | `_include=Observation:subject:Patient` |
| `observations including everything they refer to` | `_include=Observation:*` |
| `conditions including their encounters` | Ambiguous: `_include=Condition:encounter`, `_revinclude=Encounter:diagnosis`, `_revinclude=Encounter:reason-reference` |
| `observations newest first` | `_sort=-date` |
| `conditions newest first` | Ambiguous: one reading for each of the 3 dates |
| `observations sorted by status then date descending then category` | `_sort=status,-date,category` |
| `observations by relevance` | `_sort=_score` |
| `patients 10 per page`; `first 10 patients` | `_count=10` |
| `how many patients` | `Patient?_summary=count` |
| `patients, summary only`; `narrative only`; `without narrative` | `_summary=true`; `text`; `data` |
| `patients, only identifier, active and link` | `_elements=identifier,active,link` |
| `patients with an exact total`; `an estimated total`; `no total` | `_total=accurate`; `estimate`; `none` |
| `medications including contained resources`; `only contained resources` | `_contained=both`; `_contained=true` |
| `medications, only contained resources, returning the contained resource` | `_contained=true&_containedType=contained` |
| `patients as XML`; `patients as JSON, indented` | `_format=xml`; `_format=json&_pretty=true` |

  `first 10 patients` also has the note `page-size-not-limit`. `patients, only birth date` gives `_elements=birthDate`, the element name. `patients, only shoe size` is Failed, `unknown-element`. `at most 500 patients in total` is Failed in R4, `not-in-version`.
- [ ] **Step 2: Run, expect failure. Step 3: Implement. Step 4: Run, expect pass.**
- [ ] **Step 5: Commit** `Translate includes and result options`.

### Task 11: Scopes, metadata, lists, named queries, near and raw

**Test:** `English/ScopeTests.cs`, `English/CommonParameterTests.cs`.

- [ ] **Step 1: Write the failing tests**

| English | Query |
|---|---|
| `everything updated since 2010-10-01` | `?_lastUpdated=ge2010-10-01` |
| `observations and conditions tagged needs-review` | `?_type=Observation,Condition&_tag=needs-review` |
| `procedures in the record of patient 23` | `Patient/23/Procedure` |
| `patients with id 23` | `Patient?_id=23` |
| `conditions with security label X`; `conforming to X`; `from source X` | `_security=X`; `_profile=X`; `_source=X` |
| `conditions mentioning metastases`; `with narrative mentioning metastases` | `_content=metastases`; `_text=metastases` |
| `female patients in list 42` | `Patient?_list=42&gender=female` (criteria may be in the order written) |
| `allergy intolerances for patient 42 in the current allergies list` | `AllergyIntolerance?patient=42&_list=$current-allergies` |
| `patients using query name with a=1` | `Patient?_query=name&a=1` |
| `locations within 10 km of 52.48,-1.89` | `Location?near=52.48\|-1.89\|10\|km` |
| `patients raw "-custom=5"` | `Patient?-custom=5`, note `passed-through` |

  `$` in a functional list name is not escaped. Functional lists: `$current-allergies`, `$current-drug-allergies`, `$current-medications`, `$current-problems`. `observations and patients with gender male` is Failed, `not-shared-by-types`. `goals in the record of device 5`, where the compartment has no such member, is Failed, `not-in-compartment`.
- [ ] **Step 2: Run, expect failure. Step 3: Implement.** An adjective before a noun is accepted when it is in the `Codes` of exactly one token parameter of that type (`female patients`, `final observations`), or is the name of a boolean parameter (`active patients` gives `active=true`). If it fits more than one, the request is Ambiguous.
- [ ] **Step 4: Run, expect pass. Step 5: Commit** `Translate scopes and common parameters`.

### Task 12: `_filter`

**Files:** Create `Model/FilterExpression.cs`, `Query/FilterReader.cs`, `Query/FilterWriter.cs`. Test: `Query/FilterTests.cs`, `English/FilterPhraseTests.cs`.

**Interfaces, produces:**

```csharp
public enum FilterOperator { Eq, Ne, Co, Sw, Ew, Gt, Lt, Ge, Le, Ap, Sa, Eb, Pr, Po, Ss, Sb, In, Ni, Re }
public abstract record FilterExpression;
public sealed record FilterTest(ValueList<FilterPathStep> Path, FilterOperator Operator, string Value, bool Quoted) : FilterExpression;
public sealed record FilterPathStep(string Code, FilterExpression? Where);
public sealed record FilterAnd(FilterExpression Left, FilterExpression Right) : FilterExpression;
public sealed record FilterOr(FilterExpression Left, FilterExpression Right) : FilterExpression;
public sealed record FilterNot(FilterExpression Inner) : FilterExpression;
```

`and` and `or` have the same precedence and read left to right, so the writer puts brackets round every mixed group. The filter-only parameters in section 3.1.3.3 of the R4 page are a table in `FilterReader.cs`.

- [ ] **Step 1: Write the failing tests.** Every example on the R4 `_filter` page reads and writes back unchanged, for example `related[type eq has-component].target re Observation/4` and `given eq "peter" and birthdate ge 2014-10-10`. English:

| English | Query |
|---|---|
| `patients whose gender is male or born after 1980` | `Patient?_filter=gender eq male or birthdate gt 1980`, warning `filter-support` |
| `patients matching filter (name co "pet")` | `Patient?_filter=name co "pet"` |
| `patients with gender male or language FR, and active` | `_filter` for the first part only, then `&active=true` |
| `patients whose GP is a practitioner named Joe with address state MN` | as Task 9, and the warning's `Suggestions` now holds `Patient?_filter=general-practitioner[name sw "Joe"].address-state sw "MN"` |

- [ ] **Step 2: Run, expect failure. Step 3: Implement. Step 4: Run, expect pass.**
- [ ] **Step 5: Commit** `Support _filter`.

### Task 13: Explain

**Files:** Create `English/EnglishWriter.cs`. Modify `SearchTranslator.cs`, `Translation.cs`. Test: `English/ExplainTests.cs`, `Spec/EveryParameterTests.cs`.

**Interfaces, produces:**

```csharp
public sealed record Explanation(string? English, SearchRequest? Request, IReadOnlyList<Message> Messages);
public Explanation Explain(string query);                        // on SearchTranslator
public static class EnglishWriter { public static string Write(SearchRequest request, FhirDefinitions definitions); }
```

The rule for this task: for every valid `SearchRequest` r, `Translate(Write(r))` is Success with `Request` equal to r. The writer uses `via`, brackets and quotes whenever the shorter form would be ambiguous. `Reading.English` in an ambiguous `Translation` now comes from this writer.

- [ ] **Step 1: Write the failing tests.** Every English row in Tasks 5 to 12: translate, write, translate again, equal request. A query that has no English phrase, such as `gender:not=male,female` or an unknown parameter, is written as `raw "..."`, and `raw` text is read with `QueryReader`, so the rule still holds. `EveryParameterTests` builds one request for every parameter, common ones included, of every concrete R4 type, and one for each modifier and prefix that `VersionRules` allows on it, and checks the rule. Every reading of every Ambiguous case translates to Success with that reading's request.
- [ ] **Step 2: Run, expect failure. Step 3: Implement. Step 4: Run, expect pass.**
- [ ] **Step 5: Commit** `Explain queries in English`.

### Task 14: R4 specification coverage

**Files:** Create `tests/HotSearch.Tests/Spec/R4SearchPageTests.cs`, `Spec/RobustnessTests.cs`, `docs/r4-coverage.md`.

- [ ] **Step 1: Write the tests.** One row for each valid example on the R4 search page: section number, English, query. The query reads, the English gives the query, and the round trip holds. Examples that the page prints with a mistake are tested in corrected form with a comment: `identifier:otype`, `http:http://acme.com`, `{base]`, and parameters that R4 does not define, which are Condition `onset` (`onset-date`), ImmunizationRecommendation `dose-number` (use RiskAssessment `probability`), MedicationAdministration `encounter` (`context`), AuditEvent `user` (`agent`), Observation `related-target` (`has-member`) and MedicationRequest `performer` (`intended-performer`). In the original form, each gives warning `unknown-parameter` or an include error. Examples that the page gives as errors are tested as errors.
- [ ] **Step 2: Robustness.** 10,000 texts from a fixed seed: random words from the vocabulary, random characters, and valid sentences with one token removed, repeated or swapped. None throws. Each takes less than 1 second. A 10,000-character input returns `too-long`.
- [ ] **Step 3: Fix what fails in the owning file. Run all tests, expect pass.**
- [ ] **Step 4: Write `docs/r4-coverage.md`:** each section of the search page, and the test class that covers it, or the reason it does not apply to a client.
- [ ] **Step 5: Commit** `Cover every R4 search page example`.

### Task 15: Server check

**Files:** Create `Servers/ServerProfile.cs`, `Servers/Data/google-cloud-healthcare.json`. Test: `Servers/ServerProfileTests.cs`.

**Interfaces, produces:**

```csharp
public sealed class ServerProfile
{
    public static ServerProfile FromCapabilityStatement(string json);
    public static ServerProfile GoogleCloudHealthcare(FhirVersion version);
    public ServerProfile With(ServerProfile other);     // both must allow
    public IReadOnlyList<Message> Check(SearchRequest request, bool asPost = false);
}
```

- [ ] **Step 1: Write the failing tests.** With a small hand-written capability statement that lists Patient `name` only: `Patient?name=x` gives nothing; `Patient?gender=male` gives warning `server-parameter`; `Observation?code=x` gives `server-resource`; `Patient?name:exact=x` gives note `server-not-stated`. With the Google profile, one case for each item in the spec's list gives warning `server-unsupported`, `Patient?name=x` with `asPost` gives the same warning, and `Patient?_revinclude=Encounter:patient` gives nothing. STU3 and R5 limits come from the same documentation pages, not from the R4 list. The data file has the documentation URLs and the date they were read.
- [ ] **Step 2: Run, expect failure. Step 3: Implement. Step 4: Run, expect pass.**
- [ ] **Step 5: Commit** `Check queries against a server`.

### Task 16: Command line

**Files:** Create `src/HotSearch.Cli/*` (a .NET tool, command `hotsearch`). Modify `README.md`. Test: `Cli/CommandLineTests.cs`, which calls `Program.Run(string[] args, TextReader input, TextWriter output, TextWriter error)`.

- [ ] **Step 1: Write the failing tests.** `hotsearch "patients named Smith"` prints only `Patient?name=Smith` on standard output and returns 0. Messages go to standard error, with a caret under the words. Not understood returns 1. Ambiguous returns 2, prints nothing on standard output, and lists each reading with its English on standard error. `explain`, `params Patient`, `--fhir stu3|r4|r5`, `--encoded`, `--post`, `--server file.json` and `--server google` each have one test. No arguments reads lines until `exit` or the end of input. Input is not saved anywhere.
- [ ] **Step 2: Run, expect failure. Step 3: Implement. Step 4: Run, expect pass.**
- [ ] **Step 5: Write the README:** install from source, 10 examples, the 9 rules in short form, limits.
- [ ] **Step 6: Commit** `Add command line`.

### Task 17: STU3

**Test:** `Spec/Stu3Tests.cs`; extend `EveryParameterTests` to every STU3 type and parameter.

- [ ] **Step 1: Write the failing tests.** Include again gives `_include:recurse`. `within 10 km of 52.48,-1.89` gives `near` and `near-distance`. `of type`, `reference identifier`, `from source X` and `with an exact total` are Failed, `not-in-version`, and the text names the first version that has it. Each valid example on the STU3 search page has a row, as in Task 14.
- [ ] **Step 2: Run, expect failure. Step 3: Implement the differences in `VersionRules` and the writer, not in the parser. Step 4: Run, expect pass.**
- [ ] **Step 5: Commit** `Support STU3`.

### Task 18: R5

**Test:** `Spec/R5Tests.cs`; extend `EveryParameterTests` to every R5 type and parameter.

- [ ] **Step 1: Write the failing tests**

| English | Query |
|---|---|
| `patients in language en` | `Patient?_language=en` |
| `patients who are members of Group/102` | `Patient?_in=Group/102` |
| `conditions, at most 500 in total` | `_maxresults=500` |
| `conditions with relevance scores` | `_score=true` |
| `patients using graph X` | `_graph=X` |
| `value sets whose url contains acme` | `url:contains=acme` |
| `conditions with code words heart attack` | `code:code-text=heart attack` |
| `conditions with code text search "heart AND attack"` | `code:text-advanced=heart AND attack` |
| `observations sorted by code text` | `_sort=code:text` |
| `encounters for patients in group 102` | `Encounter?patient._has:Group:member:_id=102` |
| `observations including everything` | `_include=*` |

  Each valid example on the R5 search page has a row, as in Task 14.
- [ ] **Step 2: Run, expect failure. Step 3: Implement. Step 4: Run, expect pass.**
- [ ] **Step 5: Update the README and commit** `Support R5`.
