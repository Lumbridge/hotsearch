> **From the plan header.** Its Global Constraints bind this task. The
> rest is context for the whole plan, not work for this task: your
> requirements are the Task 1 section after the line of dashes.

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

