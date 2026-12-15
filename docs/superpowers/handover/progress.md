# SDD ledger — plan: docs/superpowers/plans/2026-12-15-hotsearch.md
Scope: tasks 1 to 16 (R4). Tasks 17 (STU3) and 18 (R5) are not in this run. Branch: build-r4. No pushes during the run.
Spec: docs/superpowers/specs/2026-12-15-hotsearch-design.md

## Pre-flight scan: task pairs that share a file or interface
| Pair | Produces / consumes | Found |
|---|---|---|
| 1 / 2 | FhirDefinitions, ParameterDefinition / adds Rules and hand-written common parameters | Agrees |
| 1 / 8 | Expression, Targets, AnyTarget / same-element and any-target rules | Expression must be per resource, not the whole union. R1 |
| 1 / 9 | Components, Repeats / composite matching | Agrees; top-level rule missing. R6 |
| 2 / 4 | VersionRules / validator | Agrees |
| 3 / 4 | Writer rows / reader reads them back | STU3 near and near-distance are one NearValue: the reader must join them. Agrees |
| 3 / 12 | Criterion.cs lists FilterCriterion / FilterExpression is created in 12 | Does not compile in 3. R2 |
| 4 / 12 | Reader of _filter / FilterReader | Nothing says what 4 does with _filter. R2 |
| 4 / 5 | Validator messages / Translate failures | Validator has no text positions. R3 |
| 5 / 6-12 | Parser rule (all results) / clause families | Agrees |
| 5 / 8 | `for patient 23` / LinkResolver | Same result by the named-after-type rule. Agrees |
| 5 / 13 | Reading.English empty / writer fills it | Stated in both. Agrees |
| 6 / 10 | DefaultDate.For / newest first | Agrees |
| 8 / 9 | Nouns and steps / record grouping | Parser must keep which noun a criterion came from. R5 |
| 9 / 12 | Chain warning / filter suggestion | 12 adds it. Agrees |
| 11 / 13 | raw / writer fallback | Agrees |
| 13 / 14-16 | Explain / coverage, CLI | Agrees |
| 3 / 15 | SearchRequest / Check | Agrees |

## Pre-flight scan: each task against itself
| Task | Found |
|---|---|
| 1 | `git status` check needs stable line endings on Windows. R4 |
| 2, 3, 6, 7, 10, 12, 13, 14, 16 | Agrees |
| 4 | Agrees, with R2 and R3 |
| 5 | Review Focus says `Smith\,John`; the test for "Smith, John" says `Smith\, John`. R7 |
| 8 | Agrees; candidates to be checked against the generated data before dispatch |
| 9 | `groups with characteristic gender and value mixed` is a top-level pair, outside the stated rule. R6 |
| 11 | Agrees |
| 15 | Agrees |

## Rulings
Ruling R1: one ParameterDefinition for each resource and code, with Expression reduced to the union parts for that resource — rule 2 of the spec compares elements of one resource — if wrong, rework in DataGen and LinkResolver.
Ruling R2: Task 3 leaves out FilterCriterion; Task 4 reads `_filter` as a RawCriterion with no warning; Task 12 replaces that — keeps each task compiling — if wrong, small.
Ruling R3: a message with Start 0 and Length 0 is about the whole request. When every complete parse is rejected by the validator, Translate returns the validator's messages; when no parse completes, the furthest-position message — the plan only covers the second case — if wrong, message positions change.
Ruling R4: `.gitattributes` gets `src/HotSearch/**/Data/*.json text eol=lf` — if wrong, none.
Ruling R5: the parser carries a noun id for each criterion until RecordGrouping has run; it is not in SearchRequest — keeps the public model clean — if wrong, rework in Task 9.
Ruling R6: at top level, a pair becomes a composite only when both component parameters have Repeats. No top-level warning otherwise — the spec's rule 4 is about separate records, and a warning on `given` and `family` would be noise — if wrong, a missing note.
Ruling R7: the space in a quoted value is kept: `Smith\, John` — spec anti-goal: no value the user did not write — if wrong, one test.

## Progress
Task 1: implementer reported DONE_WITH_CONCERNS (f4da5ca..abdb1ff)
Ruling R8: keep the fifth source, profiles-types.json — paths into data types (address.city, meta.lastUpdated) cannot be resolved without it, so Repeats would be wrong — if wrong, remove one download. The spec line "four official sources" is corrected at the end of the run.
Ruling R9: Targets narrowed for each resource to what its element allows is right — spec rule 2 asks which links exist on that resource — if wrong, one filter in DataGen.
Carry to Task 11: Patient `deceased` has no ElementTypes (expression uses exists()), so "deceased patients" needs the generator to call such expressions boolean.
Task 1: cannot-verify items resolved — commit body checked (clean); second generator run and runner SDK accepted on the report (CI will prove the SDK when the branch is pushed)
Task 1: minor (deferred): ElementTypes is partial when only some parts resolve (STU3 abatement-boolean); emit empty
Task 1: minor (deferred): WithParameters keeps the first of two equal (Resource, Code) items without notice
Task 1: minor (deferred): target narrowing returns the declared targets silently when the narrowed set is empty
Task 1: minor (deferred): contentReference takes the parent's targets (PathResolver)
Task 1: minor (deferred): Codes include notSelectable and deprecated concepts
Task 1: minor (deferred): no unit tests for PathResolver and ValueSetIndex
Task 1: note for Task 18: R5 defines _text on Resource and DomainResource
Task 1: complete (commits f4da5ca..abdb1ff, review clean)
Task 2: implementer reported DONE_WITH_CONCERNS (abdb1ff..3428e79)
Carry to Task 4: :above and :below on uri are for URLs only. The validator must reject them for a urn: value (code `urn-not-allowed`).
Task 2: cannot-verify items resolved — enum order is Stu3, R4, R5 from 0 (brief of Task 1); 167 passing tests cover the other two
Task 2: minor (deferred): Prefix_rule_agrees_with_the_official_R4_data is close to a tautology; rename or drop
Task 2: minor (deferred): no test cells for code-text, text-advanced, not-in and text on string, uri, number, date
Task 2: complete (commits abdb1ff..3428e79, review clean)
Ruling R10 (Task 3): Readable percent-encodes only `%`, `&`, `#` and `+` in values, and names get the same plus `=` and whitespace — Task 4 reads Readable back, and a raw value such as `A&B` would change the query — if wrong, Readable is slightly less pretty.
Ruling R11 (Task 3): an empty AllTypesScope with nothing else writes `?`; CompartmentScope with no type writes `*` (R5) — the plan does not say — if wrong, small.
Task 3: implementer reported DONE_WITH_CONCERNS (3428e79..2013ef6); no RED run was captured
Task 3: cannot-verify items resolved — VersionRules.For and IterateWord were reviewed in Task 2; no build files changed
Task 3: minor (deferred): Include drops a null SourceType, so `subject:Patient` is ambiguous (documented as null only with `*`)
Task 3: minor (deferred): STU3 near loses units without a distance and the modifier on near-distance; several near values AND their distances
Task 3: minor (deferred): ValueList copies twice on build; no null checks on nested lists; wrong parameter name in one exception; ValueListTests should call Equals directly; Encoded not tested for `_list` and STU3 near
Carry to Task 4: ids in a compartment path are not escaped by the writer. The validator must reject an id that does not match the FHIR id pattern (code `bad-id`).
Task 3: complete (commits 3428e79..2013ef6, review clean)
Ruling R12 (Task 4): percent-decode first, then split on FHIR separators, then unescape; `+` reads as a space except before a time zone at the end of a date — the R4 page says the backslash layer applies after URL decoding — if wrong, pasted queries with `+` read differently.
Ruling R13 (Task 4): extra checks beyond the plan table: urn-not-allowed, bad-id, bad-number, bad-composite, bad-near, bad-option-value, not-a-target, no-link, not-in-compartment, not-in-version, empty-value, not-a-search — later tasks name most of these and the spec's anti-goals need the rest — if wrong, extra messages to remove.
Task 4: implementer reported DONE_WITH_CONCERNS (2013ef6..ce26ca5)
Ruling R14: a bare `_include=*` is an error in STU3 and R4 — both pages allow the wildcard for the search parameter name only; R5 adds the bare form — checked on the pages — if wrong, one cell in VersionRules.
Ruling R15: the five extra codes (bad-name, unknown-modifier, chain-needs-reference, type-with-scope, not-a-compartment), bad-encoding, and Read running the validator are accepted — each names a real input fault — if wrong, rename.
Task 4: review found 2 open — bad UTF-8 becomes U+FFFD (Important); a misspelt type modifier is an error, not a warning (spec)
Ruling R16: bytes that are not UTF-8 keep their %XX text and give an Error `bad-encoding`; a lone `%` stays a Warning — no string can carry the bytes, so a query built from them cannot mean what was sent — if wrong, one severity.
Task 4: minor (deferred): `_sort` and `_elements` lists are copied once per repeated parameter (20,000 repeats take 2 s)
Task 4: minor (deferred): no cap on repeated `no-link` messages in a deep `_has`
Task 4: minor (deferred): leading relative path segments (`../../x/Procedure`) are dropped with no note
Task 4: minor (deferred): HasOption is called only for its side effect; variable `lower` holds upper case; percent decoder could be its own class
Task 4: minor (deferred): `Patient?_has:` and `_has:Observation` with no `=` give only `empty-value`
Task 4: cannot-verify item resolved — every composite component has a definition on its resource in STU3 (12 composites) and R4 (72). R5 has 18 component codes in 10 composites with none, because the official R5 data names components that are not search parameters.
Carry to Task 18: those 18 R5 components read as TextValue with no message (Observation.code-value-string -> value-string, Ingredient.strength-*, ResearchStudy.progress-status-*, TestScript.scope-*, Encounter.location-period, DeviceDefinition.specification-version). Task 18 decides how to type them.
Task 4: fix round 1/5 (2 addressed, 0 open; commits ce26ca5..cb4ec26). Fix report checked: covering tests, command and output are there.
Task 4: complete (commits 2013ef6..cb4ec26, review clean)
Ruling R17 (Task 5): an unquoted value is one word, except a fixed code of several words (`in progress`). A word left over after a value gives an error that suggests quotes around both — otherwise `named Smith with gender male` is also a name — if wrong, more quotes than needed.
Ruling R18 (Task 5): `for patient Smith` gives warning word-used-as-id and suggests `patients named Smith` — the same reason as rule 1 of the spec for codes — if wrong, one extra warning.
Ruling R19 (Task 5): word-used-as-code applies only when ElementTypes has code, Coding or CodeableConcept; a boolean parameter takes true or false only — otherwise `active true` warns — if wrong, one condition.
Ruling R20 (Task 5): single quotes also hold a value when they open and close it; the dedupe keeps the reading with the fewest warnings; Ambiguous has no Request or Query, and its Messages are those that every reading has; a work limit gives `too-complex` — the plan does not say — if wrong, small.
Task 5: implementer reported DONE (cb4ec26..e2249bd)
Task 5: minor (deferred): a missing `and` (`gender male gender female`) gives unknown-word with no suggestion to add it
Carry to Task 6: SearchTranslator must keep options.Clock. Carry to all later English tasks: the section "How the parser is put together" in task-5-report.md; the step limit of 100,000 is shared.
Task 5: review found 4 open (all Important) — a system name's second word read as a code (`SNOMED CT`); a longer parameter name read as name and value (`address city`); word-used-as-id only for `for`; validator messages have no span
Task 5: cannot-verify items resolved — SearchRequest value equality is tested in Task 3 (ValueList); the furthest-failure rule with several families is carried to Task 6
Ruling R21 (Task 5): word-used-as-code stays at 4 letters or more — groups of 2 and 3 letters are often real codes (fr, AMB) — if wrong, one number. The reviewer marked this plan-mandated (`code flu` has no warning).
Task 5: minor (deferred): `all patients` and `the patients` get the message about words and codes
Task 5: minor (deferred): the quote suggestion for a keyword on a parameter with a fixed list leads to unknown-code
Task 5: minor (deferred): `|` in a uri value is escaped, so `url X|1.0` is not a version
Task 5: minor (deferred): `deceased yes` gives deceased=yes (no ElementTypes; see the Task 11 carry)
Carry to Task 6: two messages at the same position and priority: the first wins, so the order of _clauses decides. Judge whether that still gives the useful message.
Carry to Task 7: two AND values of a parameter that does not repeat (`gender male and gender female`, `for patient 23 and patient 24`) can never match. Give a warning. Also `code text headache` must no longer suggest "text headache" in quotes.
Carry to Task 8: a second noun needs its own types (Draft.Types is one list). Add a suggestion to word-used-as-id for `with GP Smith`, when a phrase for it exists.
Carry to Tasks 7 to 10: each word that a task starts to read (exact, sorted, including, text) must stop the misleading quote suggestion.
Task 5: fix round 1/5 (4 addressed, 0 open; commits e2249bd..3d2e0c9). Fix report checked: covering tests, command and output are there.
Task 5: minor (deferred): a code system is accepted on a parameter with a fixed list, so `gender LOINC male` gives gender=http://loinc.org|male with no warning, and the suggestion for `gender LOINC mail` leads there. Fix it early: it is a wrong query.
Task 5: minor (deferred): `with address State Street` gives address-state=Street and not an ambiguity
Task 5: complete (commits cb4ec26..3d2e0c9, review clean)
Handover: build-r4 was pushed on 2026-12-15 at the owner's request, so that another machine can continue. Next: Task 6. No agent is running.
