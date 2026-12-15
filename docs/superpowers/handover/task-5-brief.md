> **From the plan header.** Its Global Constraints bind this task. The
> rest is context for the whole plan, not work for this task: your
> requirements are the Task 5 section after the line of dashes.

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

