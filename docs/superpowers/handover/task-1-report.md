# Task 1 report: Solution and definitions for all three versions

Status: DONE_WITH_CONCERNS (small concerns only; see the last section)
Commit: abdb1ff Add solution and generated FHIR definitions (branch build-r4, not pushed)

## What I implemented

- Solution: `HotSearch.slnx`, `global.json` (SDK 10.0.200, rollForward latestFeature), `Directory.Build.props`
  (net10.0, LangVersion 14.0, Nullable, TreatWarningsAsErrors, AnalysisLevel latest-recommended, ImplicitUsings,
  EnforceCodeStyleInBuild), `Directory.Packages.props` (central management: Microsoft.NET.Test.Sdk 17.14.1,
  xunit 2.9.3, xunit.runner.visualstudio 3.1.4), `NOTICE` (names the HL7 source and CC0),
  `.github/workflows/ci.yml` (restore, build, test on windows-latest and ubuntu-latest),
  `.gitattributes` line `src/HotSearch/**/Data/*.json text eol=lf`.
- `src/HotSearch` (no PackageReference): `FhirVersion.cs`; `Definitions/ParameterDefinition.cs` (ParameterType,
  CompositeComponent, ParameterDefinition, exact signatures from the brief); `Definitions/FhirDefinitions.cs`
  (exact public API from the brief); `Definitions/DefinitionData.cs` (internal loader of the embedded JSON);
  `Definitions/Data/{stu3,r4,r5}.json` (embedded as `HotSearch.Definitions.Data.{v}.json`).
- `tools/HotSearch.DataGen`: `Program.cs` (orchestration, `--out <dir>`), `Sources.cs` (HttpClient, 10 min timeout,
  User-Agent `hotsearch-datagen/1.0`, `JsonDocument.ParseAsync` from the response stream, nothing saved to disk),
  `StructureIndex.cs` (StructureDefinition snapshots), `PathResolver.cs` (the simple FHIRPath used by search
  expressions), `ValueSetIndex.cs` (required-binding codes), `ParameterBuilder.cs` (one definition per resource and
  code), `DataFileWriter.cs` (compact JSON, one item per line, UTF-8 no BOM, LF), `Json.cs` (helpers).

### Behaviour notes

- One `ParameterDefinition` per resource and code. `Expression` holds only the union parts rooted at that resource
  (or, for common parameters, the `Resource.`/`DomainResource.` part). Common parameters keep
  `Resource = "Resource"` or `"DomainResource"` and are merged into `ParametersFor`/`Find` of each concrete type
  through the base chain, so DomainResource ones (`_text`) do not reach Binary, Bundle or Parameters. Abstract types
  (Resource, DomainResource; R5 also CanonicalResource, MetadataResource) are in the data file with `abstract: true`
  and are not in `ResourceTypes`.
- `Repeats`: true if any element on the path has max other than 1, or a part cannot be resolved, or the resource
  has no part. An indexer `[0]` or `first()` makes the result single.
- `ElementTypes`: type codes at the end of the path. `as`, `.as()`, `.ofType()` filter the choice types.
- `Codes`: only for token parameters, only when every part resolves and every end element has a required binding
  that `valuesets.json` expands fully (include with concepts, or a whole CodeSystem with `content: complete`,
  nested concepts flattened, excludes subtracted). Any filter, value set import or missing code system gives empty.
- `Targets`: the declared targets, narrowed per resource to the targets that the resource's own element allows
  (targetProfile). No narrowing when an element allows any resource. `AnyTarget`: Targets >= 90% of concrete types.
- `Description`: for a "Multiple Resources" description, the bullet line for that resource; else the whole text.
  CRLF is normalised to LF.
- Components: code from the component definition's URL (STU3 `{reference}`, R4/R5 string). Order kept.
- `RootElements`: top-level element names of the snapshot, `[x]` removed, ordinal order (includes inherited
  id, meta, text, contained and so on).
- Compartments: members are resources with a non-empty `param` list, from the five compartment definitions.
- `WithParameters`: a new instance; a parameter with the same Resource and Code replaces the old one; an unknown
  resource throws ArgumentException; the cached instance is not changed.
- `For`: one `Lazy<T>` per version (thread safe); an undefined enum value throws ArgumentOutOfRangeException.
  Null arguments throw ArgumentNullException. Unknown resource types give empty lists or null, not exceptions.
- Lists exposed from the cache are read-only wrappers.
- The generator fails if, in R4, the parameters with `comparator` are not exactly the number, date and quantity ones
  (it passes: no mismatch). It also fails on an unknown base, an unknown component, or a duplicate resource and code.

## Facts from the official data

- Counts match the brief and spec: concrete types STU3 117, R4 146, R5 158. Search parameters 1,217 / 1,375 / 1,239;
  resource and parameter pairs 1,370 / 1,706 / 1,988 (one line each in the data files).
- Dangling component URLs: 22 component definitions point at a URL that no SearchParameter has (STU3: the four
  Observation code-value-* use `SearchParameter/Observation-code`, while the code parameter is `clinical-code`;
  R5: 18 more, such as `Encounter-period`, `Ingredient-numerator`, `ResearchStudy-state`, `TestScript-artifact`).
  The generator falls back to the URL tail `{Resource}-{code}` when `{Resource}` is a base of the composite.
  Every dangling URL has this form, so all components have codes.
- Expression parts that remain unresolved (so Repeats true, no ElementTypes, no Codes):
  STU3: Condition `abatement-boolean` (5 `.is(...)` parts), Patient `deceased` (`exists()`).
  R4: Patient `deceased` (`exists() and ... != false`).
  R5: CareTeam `name` and Location `contains` (`extension('...').value`), Observation `value-canonical`,
  `value-markdown`, `component-value-canonical` (`ofType(canonical|markdown)`, but Observation.value has no such
  type: an error in the R5 data), Patient, Person, Practitioner `deceased`.
- R5 `clinical-date` has an unrooted part `(start | requestedPeriod.start).first()`. It belongs to no resource, so
  it is dropped from every resource's Expression.

## Tests and results

`tests/HotSearch.Tests/Definitions/FhirDefinitionsTests.cs`: the 6 tests from the brief (8 cases with the theory),
plus 7 more for behaviour I implemented: STU3 component references, common parameters by base type, abstract R5
types, RootElements element names, case-sensitive Find, WithParameters, unknown version.

### TDD evidence

RED: `dotnet test HotSearch.slnx` before any library code:

```
FhirDefinitionsTests.cs(1,17): error CS0234: The type or namespace name 'Definitions' does not exist in the namespace 'HotSearch'
FhirDefinitionsTests.cs(9,45): error CS0246: The type or namespace name 'FhirVersion' could not be found
```

Expected: the brief's Step 2 says the build fails because the types are missing.

GREEN: `dotnet test HotSearch.slnx`:

```
Passed!  - Failed:     0, Passed:    15, Skipped:     0, Total:    15, Duration: 184 ms - HotSearch.Tests.dll (net10.0)
```

`dotnet build HotSearch.slnx -c Release`: 0 Warning(s), 0 Error(s).

Determinism: after the commit, `dotnet run --project tools/HotSearch.DataGen -- --out src/HotSearch/Definitions/Data`
again, then `git status --short`: empty output. Before the commit, md5 of the three files matched across two runs.
The data files contain no CR and no BOM.

## Files changed

.gitattributes, .github/workflows/ci.yml, Directory.Build.props, Directory.Packages.props, HotSearch.slnx, NOTICE,
global.json, src/HotSearch/HotSearch.csproj, src/HotSearch/FhirVersion.cs,
src/HotSearch/Definitions/{FhirDefinitions,ParameterDefinition,DefinitionData}.cs,
src/HotSearch/Definitions/Data/{stu3,r4,r5}.json (457 KB, 683 KB, 775 KB),
tests/HotSearch.Tests/HotSearch.Tests.csproj, tests/HotSearch.Tests/Definitions/FhirDefinitionsTests.cs,
tools/HotSearch.DataGen/{HotSearch.DataGen.csproj,Program,Sources,StructureIndex,PathResolver,ValueSetIndex,ParameterBuilder,DataFileWriter,Json}.cs

## Spot checks (generated R4 data)

- Task reference parameters that target Practitioner and are not AnyTarget: `owner`, `requester`.
  (AnyTarget ones that also include Practitioner: `based-on`, `focus`, `subject`.)
- Encounter parameters that target Condition: `diagnosis`, `reason-reference` (neither AnyTarget).
- Observation `component-code-value-quantity` components: `component-code`, `component-value-quantity`.
  Group `characteristic-value` components: `characteristic`, `value`.
- Repeats: Observation `code` false; `component-code` true; `value-quantity` false
  (expression `(Observation.value as Quantity) | (Observation.value as SampledData)`, types Quantity, SampledData);
  Patient `general-practitioner` true. Also Observation `subject` false, `performer` true.
- Codes: Encounter `status`: arrived, cancelled, entered-in-error, finished, in-progress, onleave, planned, triaged,
  unknown. Observation `status`: amended, cancelled, corrected, entered-in-error, final, preliminary, registered,
  unknown. Condition `clinical-status`: active, inactive, recurrence, relapse, remission, resolved.
- Patient `language` (`Patient.communication.language`, preferred binding): Codes empty. Yes.
- Other: Observation `focus` has 145 of 146 targets, AnyTarget true; Observation `subject` targets Device, Group,
  Location, Patient; Observation `patient` targets Group, Patient (the official target list has both).
  157 of 672 R4 token parameter rows have Codes.

## Self-review findings

- Fixed during work: analyzer errors CA1859 and CA1720. `ParameterType.String` is required by the brief, so CA1720
  is suppressed on that one member with a justification. Tests suppress CA1707 (underscores in test names) in the
  test csproj only.
- Checked: no PackageReference in src/HotSearch; no network, logging or file writes in src/HotSearch; "FHIR" is not
  in any project or assembly name; commit has no attribution lines; .superpowers not committed.

## Issues and concerns

1. I added a fifth source, `profiles-types.json`, which the brief does not list. Without it, every path that goes
   into a data type (for example `Patient.address.city`, `Location.address.city`, `Resource.meta.lastUpdated`,
   R5 `CodeableReference.concept`) is unresolved, so those parameters get Repeats true and no ElementTypes or Codes
   (for example Patient `address-use` codes come from the Address data type). With it, only the parts listed
   above stay unresolved. Easy to remove if the controller prefers the strict four sources.
2. Per-resource narrowing of `Targets` (intersection of the declared targets with the element's targetProfile) is
   my reading of decision 1; the brief does not say it. It only removes targets the resource's element cannot hold.
3. The 22 dangling component URLs are resolved by the `{Resource}-{code}` URL-tail fallback (see above).
4. Composite parameters whose expression is just the resource (Observation `code-value-quantity`) have
   Repeats false and no ElementTypes.
5. Common parameters keep `Resource` = "Resource" or "DomainResource" (not the concrete type). Later tasks that
   read `ParameterDefinition.Resource` should know this.
