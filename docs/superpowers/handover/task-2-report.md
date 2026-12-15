# Task 2 report: Version rules

## Implemented
- `Model/Modifier.cs`, `Model/Prefix.cs` (namespace `HotSearch`, XML docs).
- `Definitions/VersionRules.cs`: `For` (cached, throws ArgumentOutOfRangeException), `Allows`, `AllowsPrefix`, `HasParameter`, `IterateWord`, `AllowsFullIncludeWildcard`.
- `FhirDefinitions.Rules`; STU3 and R4 gain `_has _type _list _filter` (Special, Resource "Resource") in `Create`. R5 data is untouched.

## Tests
`VersionRulesTests`: version table cells, R4 type table cells (checked in all three versions), OfType with and without Identifier, prefixes, underscore parameters (all versions, version-specific, case, null/empty), include rules, caching, bad enum, null arguments, hand-written parameters.

## TDD
- RED: `dotnet test tests/HotSearch.Tests` -> 19 compile errors, `VersionRules` does not exist (expected, not written yet).
- GREEN: `dotnet test HotSearch.slnx` -> Passed 167, Failed 0. One test of mine was wrong first: STU3 `Location.near` is a token in the official data, so the Special test runs on R4 and R5 only.

## Files
src/HotSearch/Definitions/VersionRules.cs, FhirDefinitions.cs; src/HotSearch/Model/Modifier.cs, Prefix.cs; tests/HotSearch.Tests/Definitions/VersionRulesTests.cs.

## Self-review / concerns
- `AllowsPrefix` is an instance member per the interface; CA1822 is suppressed with a justification.
- Uri "URLs only, not URNs" cannot be decided from the definition; `Allows` permits above/below on every uri parameter. The validator (Task 4) must check the value.
- `:identifier` is allowed on references only (per the R4 table); token identifier parameters get `OfType`.
