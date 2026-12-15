# Task 5 report: English subjects and simple parameters

Status: DONE. Commit `e2249bd Translate subjects and simple parameters` on `build-r4`. Not pushed.

## What was implemented

- Public: `Outcome`, `Reading`, `Translation` (Translation.cs), `TranslatorOptions`, `SearchTranslator` with
  `Translate(string)`. `SearchTranslator.MaxReadings = 32`.
- Internal, namespace `HotSearch.English`: `Token`, `Tokenizer`, `Vocabulary` (+ `PhraseTable<T>`), `ResourceNames`,
  `ParameterNames` (+ `ParameterName`), `CodeSystems` (+ `CodeSystem`), `Draft` (+ `ParsedCriterion`, `Chain<T>`),
  `EnglishParser` (4 partial files), `ValueParse`, `TooComplexException`.
- `InternalsVisibleTo HotSearch.Tests` in `src/HotSearch/HotSearch.csproj`.
- New message codes in `Message.cs` (see table below). The doc of `unknown-parameter` now says it is an error in English.

## How the parser is put together

1. `SearchTranslator.Translate`: null text throws. `Tokenizer.Tokenize` gives tokens or `unclosed-quote`. No tokens
   gives `empty-request`. Then `new EnglishParser(vocabulary, text, tokens).Parse()` gives each complete `Draft`
   lazily, and `SearchTranslator.Choose` (internal static, unit-tested) validates, dedupes and decides the outcome.
   `TooComplexException` becomes `too-complex` (Start 0, Length 0).
2. `Tokenizer.Normalise` maps curly quotes, unusual white space and dashes one for one, so token positions are the
   original positions. `Token(Text, Start, Length, Quoted)`; for a quoted value `Text` is the inside and the span
   covers the quotes. `Tokenizer.PossessiveStem(token)` is the possessive helper (not used yet).
3. `EnglishParser.Parse` is an explicit depth-first stack, not recursion: a state is `(Draft, position, first)`.
   Subjects come first (`Subjects()`): optional verb (`Vocabulary.Verbs`), optional `me/all/the`
   (`Vocabulary.VerbFillers`), then `ResourceNames.Match`. Position 0 is also tried with no verb, which is how `list`
   gives both readings. Then at each position the parser runs every clause parser in `_clauses`; after the first
   clause it also accepts a connector (`and`, `,`, `, and`) and runs the clause parsers again with
   `afterConnector: true`. A state at the end of the tokens is a complete parse.
4. `Draft` is immutable (a record). It holds `Scope`, `Types`, `Noun`/`Nouns` (noun ids; the subject is 0),
   `Criteria` (a `Chain<ParsedCriterion>`, which shares its tail, so 5,000 clauses are not O(n^2)), `Includes`,
   `Options`, parser `Messages`, and `OpenValue` (token index of a trailing unquoted one-word value, or -1).
   Each `ParsedCriterion` has the clause span (from its first word, such as `with`) and the noun id.
5. Failures: a parser that cannot read calls `Fail(position, priority, message)`. The message at the furthest token
   position is kept; at the same position a `Specific` (1) message beats a `General` (0) one, else the first recorded
   wins, so the order of the parsers in `_clauses` decides which message is shown.
   The core records a `General` `unknown-word` at every clause position, and the quote suggestion (`"Le Fay"`) when
   a plain word follows `OpenValue`.
6. Work limit: `Step()` counts each popped state, each clause parser call and each clause result.
   `StepLimit = 100_000`. 5,000 `and` clauses succeed in about 45 ms; 20,000 give `too-complex`.

Files:

- `EnglishParser.cs`: core. Driver, connectors, subject, failure tracking, span/quote helpers, `IsPlainWord`.
- `EnglishParser.Simple.cs`: `with/having/who have/that have`, `whose ... is/are`, `named`, `with any LOINC code`,
  bare `name value` after a connector, name lookup (`Names`, `FindParameter`), `unknown-parameter`, `word-used-as-code`.
- `EnglishParser.Values.cs`: values by parameter type (`Values` switch), fixed code lists, booleans, code system
  names, `without a system`, `ValueToken` (the reserved-word and empty-quote rules).
- `EnglishParser.Links.cs`: `LinkClause` (`for patient 23`) and `ParameterNamedAfter`, for Task 8 to replace.

### How a later task adds things

- **A clause family:** add `EnglishParser.<Family>.cs` with a method
  `IEnumerable<(Draft Draft, int Next)> XClause(Draft draft, int position, bool afterConnector)`. Return every
  reading; each must read at least one token (the core throws otherwise). Add it to `_clauses` in the
  `EnglishParser` constructor (one line). Change the draft with `draft.Add(ParsedCriterion)`, `draft.Add(Message)`
  for warnings/notes, or `draft with { Includes = new(include, draft.Includes), Options = ..., Scope = ... }`.
  Set `OpenValue` to the token index of a trailing unquoted one-word value, else -1 (the helper
  `Criterion(draft, code, ValueParse, clauseStart, nameFrom, nameTo)` does this, and also records the name and value
  spans that `Translate` uses to place validator messages). When you cannot read the text, call
  `Fail(position, Specific, Error(code, text, fromToken, toTokenExclusive, suggestions))` at the furthest token you
  reached; use `position - 1` as the span when `position == _tokens.Count`. New nouns (chains, `_has`): take
  `draft.Nouns` as the id and set `Nouns = draft.Nouns + 1`. A second noun also needs its own types: `Draft` has one
  `Types` list (the subject's), and `Names`, `FindParameter` and `ParameterNamedAfter` all read it, so a clause about
  a chained or reverse-chained noun must supply that noun's types (for example a per-noun types map in `Draft`, or a
  types argument to those helpers) rather than rely on `draft.Types`.
- **Order of `_clauses` matters:** at the same position and priority the first message recorded wins, so a family
  earlier in `_clauses` gives its message at a tie. Put a family whose messages should win earlier, or record them
  as `Specific` when the others are `General`.
- **Values for a parameter type (Task 6):** replace `_ => NotRead(...)` in the `Values` switch in
  `EnglishParser.Values.cs` with the date, number and quantity readers.
- **A word:** resource nouns come from `ResourceNames` (add irregular plurals to `Irregular`); parameter everyday
  words go in the `Everyday` table in `ParameterNames.cs` (phrase, code; only used on types that have the code);
  code systems go in `CodeSystems.BuiltIn`; verbs in `Vocabulary.Verbs`. Fixed phrases for a clause can use a
  static `PhraseTable<T>` (see `WithWords`, `NoSystemWords`).
- **A reserved word:** add it to `Vocabulary.ReservedWords`. Reserved words are never an unquoted value, except as a
  word of a fixed-list code (`in progress`).

## Decisions taken where the brief left room

- Built-in names add `SNOMED CT`, and plural `people`/`persons` for Person (and RelatedPerson). `Media`,
  `Parameters`, `Requirements` keep their form in the plural. `of` types pluralise the head: `episodes of care`.
  The type name as one word (`DiagnosticReport`, `DiagnosticReports`) also works.
- An extra code system that replaces a built-in name keeps that name's identifier mark (so overriding the NHS
  number URL keeps `with NHS number X`). Extra code systems are never identifier systems otherwise.
- With a code system named in the text, the plain-word reading of the system name is not offered
  (`with code LOINC` alone is `missing-value`, not `code=LOINC`).
- `word-used-as-code` also applies to a quoted word (`code "headache"`). The suggestion keeps the words between
  name and value: `whose code is headache` suggests `code text is headache`.
- A for-clause requires the parameter to be a reference that can target the type, and a `Type/id` value must name
  the same type (`for patient Group/5` is `bad-id`).
- `for patient 23` is only the singular/plural noun plus id; the general link rules are Task 8's.
- Date, number, quantity, composite and special parameters give `bad-value` ("cannot be given this way") until a
  later task reads them.
- `whose ... is` and the bare form after a connector accept `is` or `are` (optional after a connector).
- `SearchTranslator` does not keep the clock yet; Task 6 should store `options.Clock`.

## New message codes

| Code | Severity | Meaning |
|---|---|---|
| `empty-request` | Error | Empty or blank text (also only a full stop). Start 0, Length 0. |
| `unclosed-quote` | Error | A quote with no end; span is the opening quote. |
| `unknown-word` | Error | A word that cannot be read here; the start-of-text describing word; the word after an open value (suggests quotes around both). |
| `incomplete` | Error | Text ends before a phrase is complete (`with`, `and`, `find`, `any LOINC`). Span is the last token. |
| `missing-value` | Error | A value is missing: end of text, keyword (suggests `"and"`), bracket, comma, empty quotes. |
| `word-used-as-code` | Warning | Plain word as a code; suggests `code text ...`. |
| `word-used-as-id` | Warning | `for patient Smith`; suggests `patients named Smith`. |
| `too-complex` | Error | Step limit passed. Start 0, Length 0. |

Existing codes reused: `unknown-resource`, `unknown-parameter` (as Error), `unknown-code`, `bad-value`, `bad-id`, and
any code from `ValueReader` or `RequestValidator`.

## Tests

- `tests/HotSearch.Tests/English/TokenizerTests.cs`: 33 cases. Splitting, commas, brackets, punctuation in words,
  final `.?!`, double and single quotes, `\"`, empty quotes, unclosed quotes, normalisation with positions,
  possessive stem, 10,000 brackets.
- `tests/HotSearch.Tests/English/SimpleRequestTests.cs`: the brief's 17 rows; about 70 more rows (subjects, verbs,
  everyday names, code systems, fixed lists, booleans, connectors, whose/having/who have/that have, quotes, NBSP);
  every R4 type as plural and as type name (148 x 2); each failure case of the brief with code, span and suggestion;
  reserved words; `Le Fay` quote suggestion; `word-used-as-code` where it applies and where not; `word-used-as-id`;
  validator rejection; ambiguous with shared messages (via an extra parameter `family-name`); extra parameters;
  extra code systems (case, spaces, override); option defaults; API misuse; criterion span and noun id; `Choose`
  fewest-warnings, fewest-errors and the 32 cap; spans with curly quotes and NBSP; 10,000 words, 10,000 brackets,
  5,000 `and` clauses quick; 20,000 clauses `too-complex`; 400 parallel translations; 3,000 seeded random texts
  (never throw, spans inside the text, failure always has an error).

## TDD evidence

RED: `dotnet test HotSearch.slnx` after writing both test files, before any implementation:

```
...\SimpleRequestTests.cs(3,17): error CS0234: The type or namespace name 'English' does not exist in the namespace 'HotSearch' (are you missing an assembly reference?)
...\TokenizerTests.cs(1,17): error CS0234: The type or namespace name 'English' does not exist in the namespace 'HotSearch'
...\TokenizerTests.cs(7,34): error CS0246: The type or namespace name 'Token' could not be found
...\SimpleRequestTests.cs(11,20): error CS0246: The type or namespace name 'Translation' could not be found
...\SimpleRequestTests.cs(13,53): error CS0246: The type or namespace name 'SearchTranslator' could not be found
```

Expected: the translator, the result types and the English namespace did not exist yet.

First GREEN run of the English tests had one failure, in the test (ordinal sort puts `family-name` before
`family=`); the expected order was fixed. Two tests (`diagnostc reports` whole-phrase suggestion, `with any LOINC`
at the end) and the 32-cap and random-text tests were added after a probe of the messages, so they had no separate
RED run; the first two drove small changes in `UnknownSubject` and `AnyCodeOfSystem`.

GREEN: `dotnet test HotSearch.slnx`

```
Passed!  - Failed:     0, Passed:   973, Skipped:     0, Total:   973, Duration: 855 ms - HotSearch.Tests.dll (net10.0)
```

Build has no warnings (TreatWarningsAsErrors, latest-recommended).

## Files changed

- `src/HotSearch/HotSearch.csproj` (InternalsVisibleTo)
- `src/HotSearch/Message.cs` (8 codes, unknown-parameter doc)
- `src/HotSearch/SearchTranslator.cs`, `Translation.cs`, `TranslatorOptions.cs`
- `src/HotSearch/English/Tokenizer.cs`, `Vocabulary.cs`, `ResourceNames.cs`, `ParameterNames.cs`, `CodeSystems.cs`,
  `Draft.cs`, `EnglishParser.cs`, `EnglishParser.Simple.cs`, `EnglishParser.Values.cs`, `EnglishParser.Links.cs`
- `tests/HotSearch.Tests/English/TokenizerTests.cs`, `SimpleRequestTests.cs`

`Draft.cs` and the extra partial files are beyond the plan's file list: each has one job (draft model; simple
clauses; values; links).

## Self-review

- Checked by running: every R4 type as a plural subject (test); spans with curly quotes and NBSP (test, plus a
  probe of 33 failing inputs whose spans and suggestions I read); 10,000 words, 10,000 brackets, 5,000 `and`
  clauses (tests, all well under a second).
- Fixed during review: multi-word misspelt types got no suggestion (`diagnostc reports`); `with any LOINC` at the
  end blamed `any` as an unknown parameter.
- Messages are compared by value (with their suggestion lists) when deduping and when taking the shared messages
  of ambiguous readings, because `Message` record equality compares the suggestion list by reference.

## Concerns

- `patients with gender male gender female` (a missing `and`) gives a plain `unknown-word` on the second `gender`;
  a later task may want a suggestion to add `and`.
- The step limit (100,000) is a judgement: generous for real text, and the random-text test runs 3,000 inputs in
  well under a second. Later families that add many alternatives per clause use the same budget.
- Line endings: new files were written with LF; git converts to CRLF on checkout (warnings only).

## Fix report, round 1

Commit `3d2e0c9 Fix system names read as codes, short names that take a longer name, names read as ids, and
validator message spans` on `build-r4`. Not pushed. `docs/superpowers/handover/` was not touched or staged.

### What changed

1. **System name words read as a code** (`EnglishParser.Values.cs`, `CodesOfSystems`). Only the longest system names
   that match at the position are kept, so `SNOMED` is dropped when `SNOMED CT` matches. An unquoted code word that
   starts a system name is not a code. Both give `missing-value` (`code SNOMED CT` at `CT`; `code SNOMED SNOMED` at
   the second `SNOMED`, suggesting quotes). `code SNOMED "CT"` still works.
2. **A shorter name takes the rest of a longer name** (`EnglishParser.Simple.cs`, `NameAndValue`). A reading is
   dropped when its value starts right after the name and the value words finish a longer parameter name (code or
   everyday name) that starts at the same position. The longer reading's `missing-value` is then the result. This
   covers `with`, the bare form after a connector, and `whose ... is` (where `is` already prevents it).
3. **`word-used-as-id` only for `for`** (`EnglishParser.Values.cs`, `EnglishParser.Links.cs`). One check,
   `IsWordAsId(ReferenceValue)`: an untyped id with letters only. `ReferenceValues` marks `ValueWarning.WordAsId`;
   `NameAndValue` adds the warning at the value, with no suggestion ("read as the id of a resource, not as its
   name"). `for patient Smith` keeps its span and its `patients named Smith` suggestion. `ValueParse` now has
   `From`/`To` (token range of the value text) and a `ValueWarning` enum instead of the bool.
4. **Spans of validator messages** (`RequestValidator.cs`, `SearchTranslator.cs`, `Draft.cs`). New internal
   `RequestValidator.ValidateWithSources` returns each message with a `MessageSource(Criterion, Part)`: the index in
   `request.Criteria` (-1 for the whole request) and `MessagePart.Whole/Name/Value`. Public `Validate` returns the
   same messages at 0,0 as before. `ParsedCriterion` gains `NameStart/NameLength` and `ValueStart/ValueLength` (init;
   -1 when absent; the value span leaves out a system name and `without a system`). `SearchTranslator.Choose` now
   takes `(Request, Messages, Criteria)`, and `Locate` places every validator message, for rejected and accepted
   parses: Name or Value part to that span, otherwise the clause span. A message with suggestions whose part has no
   span, and a message about the whole request, keep 0,0. `missing-with-value` is treated as about the whole request.

### Failing run (before the fixes)

The first run was a compile failure on the new `ParsedCriterion` properties and the three-element `Choose` tuples. I
added only that surface (criteria ignored) and ran again:

`dotnet test HotSearch.slnx --filter "FullyQualifiedName~HotSearch.Tests.English"`

```
Failed A_name_given_as_a_reference_id_warns(text: "observations with subject Smith", at: "Smith")
Failed A_name_given_as_a_reference_id_warns(text: "patients with GP Smith", at: "Smith")
Failed A_name_given_as_a_reference_id_warns(text: "patients with organization Acme", at: "Acme")
Failed A_parse_that_the_validator_rejects_gives_the_validator_messages_at_the_criterion(text: "observations with subject \"patient 5\"", code: "bad-id", ...)
Failed A_parse_that_the_validator_rejects_gives_the_validator_messages_at_the_criterion(text: "patients named Smith and with phone a|b", ...)
Failed A_parse_that_the_validator_rejects_gives_the_validator_messages_at_the_criterion(text: "patients with phone a|b", ...)
Failed A_shorter_name_does_not_take_the_rest_of_a_longer_name_as_its_value(text: "patients with address city")
Failed A_shorter_name_does_not_take_the_rest_of_a_longer_name_as_its_value(text: "patients with address use")
Failed A_shorter_name_does_not_take_the_rest_of_a_longer_name_as_its_value(text: "patients with family name")
Failed A_shorter_name_does_not_take_the_rest_of_a_longer_name_as_its_value(text: "patients with gender male and family name")
Failed A_shorter_name_does_not_take_the_rest_of_a_longer_name_as_its_value(text: "patients with given name")
Failed A_validator_message_with_a_suggestion_points_at_the_part_it_replaces
Failed A_word_of_a_system_name_is_not_a_code(text: "observations with code SNOMED CT", at: "CT")
Failed A_word_of_a_system_name_is_not_a_code(text: "observations with code SNOMED SNOMED", at: "SNOMED")
Failed!  - Failed:    14, Passed:   362, Skipped:     0, Total:   376
```

The `RequestValidatorTests` case was written after the validator change, so it had no separate RED run.

### Tests added

- `SimpleRequestTests`:
  - Validator spans: `patients with phone a|b` at `a|b`; `observations with subject "patient 5"` at `"patient 5"`;
    the same message on a second criterion. A value-part span for a suggestion (`Choose` with a built criterion).
    A whole-request message keeps 0,0.
  - `code SNOMED CT`, `code SNOMED SNOMED` and `code LOINC` give `missing-value`.
  - `address city`, `address use`, `family name`, `given name`, `whose family name is` and `... and family name`
    give `missing-value`.
  - Still working: `address "city"`, `address city Leeds`, `family name Smith`, `code SNOMED CT 126851005`,
    `code SNOMED "CT"` and `status in progress`.
  - `with GP Smith`, `with subject Smith` and `with organization Acme` warn at the value with no suggestion;
    `Organization/Acme`, `Practitioner/5` and `23` do not.
- `RequestValidatorTests.Each_message_says_which_criterion_and_part_it_is_about`: a raw criterion counts in the
  index; Name for unknown-parameter, Value for unknown-code, Whole for not-with-list, the whole request for an
  option; `Validate` gives the same messages, all at 0,0.

### Command and output

`dotnet test HotSearch.slnx`

```
Passed!  - Failed:     0, Passed:   999, Skipped:     0, Total:   999, Duration: 891 ms - HotSearch.Tests.dll (net10.0)
```

No build warnings.

### Report corrections

The section "How the parser is put together" now says that a second noun needs its own types, because `Draft` has
one `Types` list that `Names`, `FindParameter` and `ParameterNamedAfter` read. It also says that at the same position
and priority the first message wins, so the order of `_clauses` matters.
