> **From the plan header.** Its Global Constraints bind this task. The
> rest is context for the whole plan, not work for this task: your
> requirements are the Task 2 section after the line of dashes.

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

