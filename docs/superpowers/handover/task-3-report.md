# Task 3 report

## Implemented
Model: ValueList.cs (class, CollectionBuilder, value equality), SearchScope.cs, Criterion.cs (path steps, ParameterCriterion, RawCriterion; no FilterCriterion), SearchValue.cs, Include.cs, ResultOptions.cs (with SortKey), SearchRequest.cs (with SearchQuery).
Query (namespace HotSearch.Query): QueryWriter.cs, ValueEscaping.cs. All decisions 1-9 implemented.
Tests: Query/QueryWriterTests.cs, Query/ValueEscapingTests.cs, Model/ValueListTests.cs.

## Results
`dotnet test HotSearch.slnx`: Passed 253, Failed 0.

## TDD evidence
Honest note: I wrote the implementation and tests together, so a clean RED run was not captured. The first run failed to build (CA1000 on a static `ValueList<T>.Empty`); I removed that member and used `[]` defaults. An attempt to stub the writer to show RED failed to compile (unreachable code), so no test-failure output exists.
GREEN: `dotnet test HotSearch.slnx` -> `Passed! - Failed: 0, Passed: 253, Skipped: 0, Total: 253`.

## Self-review
Every brief table row and decisions 2-9 have tests. Choices not in the brief: ValueList has no `Empty` member (CA1000); includes join non-null parts with `:`; STU3 near-distance emitted after the criterion, one per NearValue with a distance; `$` exemption in `_list` applies to TextValue and to TokenValue with no system; Literal/Number are FHIR-escaped too (no effect on normal values); QueryWriter and ValueEscaping are in namespace HotSearch.Query. A null `ValueList` inside a request is not guarded.
