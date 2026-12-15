# Task 4 report: Query reader and validator

Status: DONE_WITH_CONCERNS (minor; see Concerns)
Commit: `ce26ca5 Read and validate existing queries` on `build-r4` (not pushed).

## What was implemented

- `Message.cs`: `Severity`, `Message` (as in the brief), and `MessageCodes`, which holds all code ids as constants in one place.
- `QueryReader.Read(query, definitions)`: reads a query into a `SearchRequest`. It then runs `RequestValidator.Validate` and adds the validator's messages after its own. Reader messages have the position of the parameter (or the path) in the text as given. Validator messages have 0 and 0.
- `RequestValidator.Validate(request, definitions)`: does all the checks in the brief's table and in the decisions. The order is stable: scope, then criteria in order, then cross-criterion checks, then includes, then options. It does not check `RawCriterion`. It throws `ArgumentException` when the definitions are for another version.

### How the files are split (all in `src/HotSearch/Query/`)

| File | Contents |
|---|---|
| `QueryReader.cs` | Public entry. Strips `GET `, `[base]/` and `[base]`. Reads the path into a scope. Splits on `&` and keeps positions. Percent-decodes, with the `+` time zone rule. Reads `_type`, `_filter`, options and includes. Joins the STU3 `near-distance`. Normalises `_count=0` to `_summary=count`. |
| `NameReader.cs` (internal) | Parameter names: nested `_has`, then a chain, then the last code with its modifier or type modifier. Returns the definition or a problem. It also makes the shared `unknown-parameter` / `not-in-version` problem. |
| `ValueReader.cs` (internal) | Reads one value by parameter type and modifier. Also has the shared checks `IsDate`, `IsNumber`, `IsId`, `TrySplitPrefix` and `NearProblem`, which the English parser can reuse. |
| `SearchPaths.cs` (internal) | Scope types, finding a parameter on "any of these types" (an empty list means any type), the targets of a chain, common parameters, and the first version that has an underscore parameter. The name reader and the validator both use it. |
| `Suggestions.cs` (internal) | Levenshtein distance of 2 or less, case ignored, at most 5 results, nearest first. |
| `SyntaxNames.cs` (internal) | Modifier and prefix names in both directions. `QueryWriter` now uses it in place of its private switches. This was a small refactor and the writer behaves the same. |
| `RequestValidator.cs` | The validator. |

### Interpretations worth knowing

- **Read also validates.** The validator table is tested through `Read`, and `Patient/23/*` in R4 gives `not-in-version` from `Read`.
- **A parameter that cannot be read becomes a `RawCriterion`** with its decoded name and value, plus a message. This covers a bad value, a bad name, a bad include and a repeated option. The request still writes the same query. Only an empty value is dropped, with the note `empty-value`.
- `chain-through-identifier` comes from the reader, because the model cannot hold `subject:identifier.`. A modifier on a chain step gives `modifier-not-allowed`. A chain through a non-reference gives `chain-needs-reference` (a new error code). An unknown modifier gives `unknown-modifier` (a new error code).
- `subject:Patient=Patient/23` reads the same as `subject:Patient=23`. `subject:Patient=Group/23` and `subject:Patient=http://...` are `bad-value`.
- In a reference value, the type must look like a type (`[A-Z][A-Za-z]*`) for the value to read as a `ReferenceValue`. Then the validator gives `unknown-resource` for `Pateint/1`. Other text, such as `a/b/c`, reads as a `UrlReferenceValue`. A URL with an empty version (`http://x|`) is `bad-value`.
- **Not-in-version severity.** For an unknown underscore search parameter it is a warning, and the criterion is raw. For a result option (`_total` in STU3; `_maxresults`, `_graph` and `_score` before R5), for `Compartment/id/*` before R5, and for a bare `_include=*` before R5, it is an error. A `_sort=_score` key before R5 also gets the `not-in-version` warning.
- `not-a-target` for a `_has`: the decisions list both `not-a-target` and `no-link` for a `_has`. A `_has` names the *source* type, so its only possible fault is the link, and I report that as `no-link`. `not-a-target` is an error for a chain step type and an include target type, and a warning for a reference value type.
- **Missing links in multi-type searches.** `no-link` with several scope types errors only when the reference can refer to none of them (lenient, to avoid false errors).
- **The `_sort` rules mirror the criteria rules.** An unknown key is an `unknown-parameter` warning. A key that not every scope type has is `not-shared-by-types`. With no types, only common parameters are allowed.
- **`_elements`** is checked only when the scope has types. The element must be a root element of at least one type. `Type.element` is also accepted.
- **Path, beyond the decisions.**
  - `Compartment/id/Unknown` is `unknown-resource`, for absolute URLs as well. An absolute `.../Patient/23` is `not-a-search`.
  - Empty input, or input that is only `GET `, is `not-a-search`. `[base]` alone is an all-types search.
  - `_type` on a path that already has a type gives the new error `type-with-scope`, and the parameter stays raw.
- **Includes.** The include word that is not the version's (`recurse` in R4, `iterate` in STU3) is read with a `not-in-version` warning. Any other include modifier is `bad-name`.
- **Decoding.** A `%` without two hex digits, or bytes that are not UTF-8, gives the warning `bad-encoding`, and the text is kept as it is. A `+` stays `+` only after a digit and before `hh:mm` at the end of the value or before `,`, `|` or `$`.
- **Odd values.**
  - The STU3 `near` value is `lat:long`. R4 and R5 use `|`.
  - `near` is detected by the Location `near` definition, because STU3 defines it as a token.
  - A lone `\` at the end of a value reads as a literal backslash (so it writes back as `\\`).

## Message codes

| Code | Severity |
|---|---|
| not-a-search | Error |
| unknown-resource | Error |
| not-a-compartment | Error |
| not-in-compartment | Error |
| bad-id | Error |
| type-with-scope | Error |
| unknown-parameter | Warning |
| not-in-version | Warning on a search parameter name and on a non-version include word; Error on an option, on `Compartment/id/*` and on a bare `_include=*` |
| bad-name | Error |
| unknown-modifier | Error |
| modifier-not-allowed | Error |
| prefix-not-allowed | Error |
| pipe-not-allowed | Error |
| unknown-code | Error |
| not-with-list | Warning |
| bad-value | Error |
| bad-date | Error |
| bad-number | Error |
| bad-composite | Error |
| bad-near | Error |
| urn-not-allowed | Error |
| chain-target-unclear | Warning |
| chain-through-identifier | Error |
| chain-needs-reference | Error |
| not-a-target | Error on a chain or include; Warning on a reference value |
| no-link | Error |
| missing-with-value | Warning |
| include-needs-reference | Error |
| include-with-summary-text | Error |
| one-query-only | Error |
| not-shared-by-types | Error |
| repeated-option | Error |
| bad-option-value | Error |
| unknown-element | Error |
| bad-encoding | Warning |
| empty-value | Note |

## Tests

`tests/HotSearch.Tests/Query/QueryReaderTests.cs` and `RequestValidatorTests.cs` have 360 test cases.

- **Writer cases.** 24 cases are built so that each value has its parameter's type. They include every row of the Task 3 table plus escapes, references, `:of-type`, `:missing`, all-types scopes and options. Each case runs in STU3, R4 and R5 (the compartment `*` case in R5 only). Each is read back from both `Readable` and `Encoded`, behind 6 fronts: none, `GET `, `[base]/`, `[base]`, an absolute URL, and `GET` plus an absolute URL. Each must read to an equal request with no errors. A POST path plus body also reads back.
- **Equal spellings.** `eq` dropped, `subject:Patient=23`, `_count=0`, and `eq` on a quantity. There is also a "nothing else is normalised" theory.
- **Every reading decision**: path forms, decoding, each value type, names, options and includes.
- **Bad input.** 43 inputs run in all three versions and never throw. A request comes back unless there is an error. The request writes again, and the messages at position 0,0 are exactly the validator's.
- **Validator.**
  - All 13 table rows: the code and severity are asserted, and no other error is present. The table suggestions are asserted too.
  - Every decision check.
  - No errors on 72 valid R4-page-style queries and 10 R5 queries.

### TDD evidence

RED. I wrote the tests first, against stubs that threw `NotImplementedException`:

```
dotnet test HotSearch.slnx --filter "FullyQualifiedName~QueryReaderTests|FullyQualifiedName~RequestValidatorTests"
  Failed HotSearch.Tests.Query.QueryReaderTests.Composite_parts_are_read_by_their_component [< 1 ms]
  Error Message:
   System.NotImplementedException : The method or operation is not implemented.
  ...
Failed!  - Failed:   359, Passed:     1, Skipped:     0, Total:   360, Duration: 264 ms - HotSearch.Tests.dll (net10.0)
```

This failure was expected because nothing was implemented. The 1 pass is the test that checks the `MessageCodes` constants.

The first GREEN run had 1 failure. `Patient?_sort=_score` in R4 gave `not-in-version` (naming R5) and not `unknown-parameter`. That matches the names decision better, so I changed the test.

GREEN:

```
dotnet test HotSearch.slnx --filter "FullyQualifiedName~QueryReaderTests|FullyQualifiedName~RequestValidatorTests"
Passed!  - Failed:     0, Passed:   360, Skipped:     0, Total:   360, Duration: 197 ms - HotSearch.Tests.dll (net10.0)

dotnet build HotSearch.slnx --no-incremental   ->   0 Warning(s), 0 Error(s)
dotnet test HotSearch.slnx
Passed!  - Failed:     0, Passed:   613, Skipped:     0, Total:   613, Duration: 336 ms - HotSearch.Tests.dll (net10.0)
```

## Files changed

- Added `src/HotSearch/Message.cs`.
- Added `src/HotSearch/Query/QueryReader.cs`, `RequestValidator.cs`, `NameReader.cs`, `ValueReader.cs`, `SearchPaths.cs`, `Suggestions.cs` and `SyntaxNames.cs`.
- Changed `src/HotSearch/Query/QueryWriter.cs`: it uses `SyntaxNames` for modifier and prefix names. The behaviour is the same.
- Added `tests/HotSearch.Tests/Query/QueryReaderTests.cs` and `RequestValidatorTests.cs`.

## Self-review

- **Writer strings.** I read every `QueryWriterTests` string back in STU3, R4 and R5 with a temporary probe test, which I then deleted. Each one wrote back the same, except for the expected normalisations: the encoded form written as readable, and the version's include word. The only errors were ones the rules expect:
  - `_sort=name:exact` gives `modifier-not-allowed`.
  - A bare `_include=*` before R5 gives `not-in-version`.
  - `Patient/23/*` before R5 gives `not-in-version`.
  - The STU3 near form read in R4 and R5, and the R4 form read in STU3, give `bad-near`.
  - `Patient/a\,b` gives `bad-id`, which is correct: a comma is not allowed in an id.
  - `:of-type` in STU3 gives `modifier-not-allowed`.
  - The options case gives `not-in-version` for `_maxresults`, `_graph` and `_score` (and `_total` in STU3).
- **Malformed input.** Unbalanced `%`, `_has:` with missing parts, `a=b=c`, `&&` and a lone `\` are all handled, and all are in the no-throw theory.
- **Fixes from the review.** The wording "a R4" became "of Patient in R4". `\d` was replaced by `[0-9]`, and `$` by `\z`, in the regexes, so that Unicode digits and a trailing newline do not match.
- **Scope.** There is no other scope creep. The `QueryWriter` change is limited to sharing the name tables.

## Concerns

1. **Bare `_include=*` in R4.** `VersionRules.AllowsFullIncludeWildcard` (Task 2) makes it an error in STU3 and R4. I could not check the R4 page offline to see whether it shows `_include=*` as valid. If it does, the fix belongs in `VersionRules`.
2. **New codes.** I added codes that the brief does not name: `bad-name`, `unknown-modifier`, `chain-needs-reference`, `type-with-scope`, `not-a-compartment` and `bad-encoding`. Rename them if the controller prefers other ids. All codes are in `MessageCodes`.
3. **Mixed severity.** `not-in-version` and `not-a-target` each have two severities, as described above. If one severity per code is wanted, split them into separate codes.
4. **The validator does not check value types.** It does not check that a value's type matches its parameter type (for example a `TokenValue` on a string parameter), because the brief did not ask for it. The English parser builds values by type, so this is probably fine, but a check would catch parser bugs.

---

## Fix round 1

Commit: `cb4ec26 Keep the percent text of bytes that are not UTF-8, and read a misspelt type modifier as an unknown type`.

### Finding 1: bytes that are not UTF-8 became U+FFFD

**Correction.** The first report said that bytes that are not UTF-8 are "kept as they are". That was wrong. `Flush` decoded them as U+FFFD, so the written query had `%EF%BF%BD`, which the user did not write.

**What changed (`QueryReader.cs`).**
- `Decode` keeps the input position of each `%XX` byte.
- `Flush` decodes a run of bytes one UTF-8 sequence at a time with a strict decoder. The sequence length comes from the lead byte.
- When a sequence does not decode, its first byte keeps its `%XX` text exactly as given, in the same letter case. Decoding then goes on from the next byte. So `A%C3%A9%FFb` reads as `Aé%FFb`.
- The decoder never makes U+FFFD. `%EF%BF%BD` is valid UTF-8, so it still decodes to U+FFFD with no message.
- The rule is the same for path segments, names and values.

**Messages.** The two cases now get separate messages. Each text says what happens in its case:
- Bytes that are not UTF-8 are an Error `bad-encoding`.
- A `%` that is not followed by two hex digits is a Warning `bad-encoding`, and the `%` stays literal, as before.

### Finding 2: misspelt type modifier

**What changed (`NameReader.cs`).** An unknown modifier that starts with a capital letter is now read as a misspelt resource type, the same as a chain step:
- the criterion is a `RawCriterion`;
- the message is the warning `unknown-parameter`;
- the suggestions are type names, for example `Patient` for `subject:Pateint=23`.

A lower-case unknown modifier, such as `subject:foo`, is still the error `unknown-modifier`.

### Tests (in `QueryReaderTests.cs`)

- `Bytes_that_are_not_UTF8_keep_their_percent_text`, a theory with 7 cases. For each case it asserts the decoded value, the `Readable` query that is written back, and which `bad-encoding` severities appear (and how many):

  | Input | Decoded value | Written back | Messages |
  |---|---|---|---|
  | `%E0%A4%A` | `%E0%A4%A` | `%25E0%25A4%25A` | Error and Warning |
  | `%FF` | `%FF` | `%25FF` | Error |
  | `%ff` | `%ff` (letter case kept) | `%25ff` | Error |
  | `A%C3%A9%FFb` | `Aé%FFb` | `Aé%25FFb` | Error |
  | `%C3%A9` | `é` | `é` | none |
  | `100%` | `100%` | `100%25` | Warning only |
  | `%EF%BF%BD` | U+FFFD | U+FFFD | none |

- `Bytes_that_are_not_UTF8_in_a_name_keep_their_percent_text`: `Patient?na%FFme=x` reads as `RawCriterion("na%FFme", "x")`, is written back as `Patient?na%25FFme=x`, and gives the Error `bad-encoding`.
- `Misspelt_type_modifier_is_raw_with_an_unknown_parameter_warning`:
  - `Observation?subject:Pateint=23` reads as a `RawCriterion`. It gives one message, the warning `unknown-parameter`, which suggests `Patient`.
  - `Observation?subject:foo=23` is still a `RawCriterion` with the error `unknown-modifier`.

### RED

The new tests were run before the fix:

```
dotnet test HotSearch.slnx --filter "FullyQualifiedName~QueryReaderTests|FullyQualifiedName~RequestValidatorTests"
  Failed ...Misspelt_type_modifier_is_raw_with_an_unknown_parameter_warning
  Failed ...Bytes_that_are_not_UTF8_in_a_name_keep_their_percent_text
  Failed ...Bytes_that_are_not_UTF8_keep_their_percent_text(query: "Patient?name=%ff", ...)
  Failed ...Bytes_that_are_not_UTF8_keep_their_percent_text(query: "Patient?name=%E0%A4%A", ...)
  Failed ...Bytes_that_are_not_UTF8_keep_their_percent_text(query: "Patient?name=A%C3%A9%FFb", ...)
  Failed ...Bytes_that_are_not_UTF8_keep_their_percent_text(query: "Patient?name=%FF", ...)
Failed!  - Failed:     6, Passed:   363, Skipped:     0, Total:   369
```

Each failure was a value difference: U+FFFD in place of the `%XX` text, and the error `unknown-modifier` in place of the warning `unknown-parameter`. The three valid cases (`%C3%A9`, `100%` and `%EF%BF%BD`) already passed, as expected.

### GREEN

```
dotnet test HotSearch.slnx --filter "FullyQualifiedName~QueryReaderTests|FullyQualifiedName~RequestValidatorTests"
Passed!  - Failed:     0, Passed:   369, Skipped:     0, Total:   369
dotnet build HotSearch.slnx --no-incremental   ->   0 Warning(s), 0 Error(s)
dotnet test HotSearch.slnx
Passed!  - Failed:     0, Passed:   622, Skipped:     0, Total:   622
```

### Update to the code table

`bad-encoding` has two severities:
- Error: encoded bytes that are not UTF-8. They are kept as their `%XX` text.
- Warning: a `%` that is not followed by two hex digits. It is kept as a `%` character.
