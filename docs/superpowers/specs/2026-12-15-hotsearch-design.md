# Hotsearch design

Date: 2026-12-15. Status: approach approved; this document is for review.

Items marked **(call)** were decided while writing this document and were not discussed first.

## Intent

`cdecl` turns "declare x as pointer to int" into C, and back. Hotsearch does the same for FHIR search:
plain English in, a correct FHIR search query out, and the reverse. It is for people who know what they
want from a FHIR store but not the search syntax.

It is a standalone .NET library in its own repository.

## Goals

1. Cover everything on the R4 search page (https://hl7.org/fhir/R4/search.html) and the `_filter` page
   (https://hl7.org/fhir/R4/search_filter.html), for every R4 resource and search parameter.
2. Support STU3 and R5 the same way, after R4 is complete.
3. The same text always gives the same query. Text that has more than one meaning gives all the readings.
   Text that is not understood gives an error that names the words.
4. Explain an existing query in English. The English translates back to the same query.
5. Warn when a given server does not support part of a query.

## Non-goals

- Sending queries, or any network access at run time.
- AI, or free-form questions. "Diabetic patients" is an error that asks for a code.
- Terminology lookup. Hotsearch does not know that 44054006 is diabetes.
- GraphQL, FHIRPath, and operations such as `$everything`.

## Anti-goals

These make the tool a failure even if it works in other ways:

- A query that looks right but asks a different question, with no warning.
- A value, code system or unit in the query that the user did not write.
- Request text in a log, a file or a network call. It can contain patient details.

## Constraints

- .NET 10, C# 14, nullable on, warnings as errors.
- The library has no package dependencies. A caller may already use `Hl7.Fhir.R4`, and the Firely packages for
  different FHIR versions are awkward to load together.
- "FHIR" is an HL7 trademark, so it is not in the product or package name. It can be in descriptions.
- FHIR definitions are CC0. The repository has a `NOTICE` file that names the source.

## Approaches

1. **Set phrasing with many synonyms, driven by the official definitions. Chosen.** Repeatable, offline and
   testable. The cost is that users must learn which phrases work, so errors must suggest the fix.
2. **AI model.** Accepts any wording. Can be wrong without showing it, and can send patient details to an
   outside service. It could be added later in front of option 1, writing phrases that Hotsearch checks.
3. **Form-style builder API with no English.** Simplest to get right, but it is not what was asked for.

## How it works

```
English --parse--> SearchRequest --check--> SearchRequest --render--> query
query   --read---> SearchRequest --write--> English
```

`SearchRequest` is the one model of a search. Both directions and the server check use it.

### Definitions

A developer tool downloads the official `search-parameters.json` and compartment definitions for each
version and writes one compact data file per version. The files are committed and embedded in the library.

| Version | Search parameters | Resource and parameter pairs |
|---|---|---|
| STU3 | 1,217 | 1,370 |
| R4 | 1,375 | 1,706 |
| R5 | 1,239 | 1,988 |

The official files do not contain modifiers, prefixes, result parameters, or (before R5) `_has`, `_type`,
`_list` and `_filter`. Those are hand-written tables for each version, taken from the search pages.

### Version rules

| Rule | STU3 | R4 | R5 |
|---|---|---|---|
| Repeat an include on included resources | `:recurse` | `:iterate` | `:iterate` |
| `:identifier`, `:of-type` | no | yes | yes |
| `:above` / `:below` on references | no | yes | yes |
| `:code-text`, `:text-advanced` | no | no | token, reference |
| `:contains` on uri | no | no | yes |
| `:not-in`, `:text` on references | no | no | yes |
| `_source`, `_total` | no | yes | yes |
| `_in`, `_language`, `_maxresults`, `_graph` | no | no | yes |
| `_sort` with `:text` | no | no | yes |
| Include wildcard | `Type:*` | `Type:*` | `*` and `Type:*` |
| Location near | `near=lat:long` and `near-distance` | `near=lat|long|distance|units` | as R4 |

Modifiers for each parameter type in R4. A modifier that is not in the list is an error.

| Type | Modifiers |
|---|---|
| string | missing, exact, contains, text |
| token | missing, text, not, above, below, in, not-in, of-type (Identifier only) |
| reference | missing, a resource type, identifier, above, below |
| uri | missing, above, below (URLs only, not URNs) |
| number, date, quantity | missing |
| composite, special | none |

Prefixes `eq ne gt lt ge le sa eb ap` apply to number, date and quantity only.

STU3's page uses both `:missing` and `:exists`. `:missing` is in its modifier list, so Hotsearch uses that.

## The English

A request is a subject and then clauses, in any order. Case does not matter outside values. A leading
"find", "show", "get", "list" or "search for" is ignored. Quotes hold a value together: `named "Le Fay"`.

| To say | Phrases | R4 result |
|---|---|---|
| Resource type | `patients`, `diagnostic reports` | `Patient`, `DiagnosticReport` |
| Several types | `observations and conditions` | `?_type=Observation,Condition` |
| All types | `everything`, `all resources` | `?` |
| Compartment | `procedures in the record of patient 23` | `Patient/23/Procedure` |
| Parameter | `with gender male`, `whose gender is male` | `gender=male` |
| Text start, whole, anywhere | `named Eve`, `named exactly Eve`, `name containing eve` | `name=`, `name:exact=`, `name:contains=` |
| Code and system | `with code LOINC 1234-5`, `with code http://loinc.org\|1234-5` | `code=http://loinc.org\|1234-5` |
| Code with no system; any code in a system | `code 1234-5 without a system`, `any LOINC code` | `code=\|1234-5`, `code=http://loinc.org\|` |
| Value set, hierarchy | `code in value set X`, `code under SNOMED X`, `code above SNOMED X` | `:in`, `:below`, `:above` |
| Not | `whose gender is not male` | `gender:not=male`; `ne` for dates, numbers and quantities |
| Present or absent | `without a gender`, `with any gender` | `:missing=true`, `:missing=false` |
| Compare | `after`, `before`, `from`, `up to`, `over`, `under`, `at least`, `at most`, `about`, `between A and B`, `starting after`, `ending before` | `gt lt ge le gt lt ge le ap`, `ge`+`le`, `sa`, `eb` |
| Quantity | `value over 5.4 mg`, `value over 5.4 UCUM mg` | `gt5.4\|\|mg`, `gt5.4\|http://unitsofmeasure.org\|mg` |
| Either | `with status final or amended` | `status=final,amended` |
| Both | `with language French and language Dutch` | `language=..&language=..` |
| Reference | `for patient 23`, `with subject Group/5` | `patient=23`, `subject=Group/5` |
| Reference by its own identifier | `with subject reference identifier X\|1` | `subject:identifier=X\|1` |
| Chain | `for patients named Smith`, `whose subject's name is Smith` | `patient.name=Smith`, `subject.name=Smith` with the type added when more than one type fits |
| Reverse chain | `patients with an observation with code X` | `_has:Observation:patient:code=X` |
| Name the link | `patients with an observation via performer` | `_has:Observation:performer:...` |
| Composite | `with component code X and component value over 60` | `component-code-value-quantity=X$gt60` |
| Include | `including their encounters`, `including the performer` | `_revinclude=` or `_include=` |
| Include again | `then including their participants` | `_include:iterate=` |
| Include all | `including everything they refer to` | `_include=Type:*` |
| Sort | `newest first`, `sorted by status then date descending`, `by relevance` | `_sort=` |
| Page size, count | `10 per page`, `first 10`, `how many patients` | `_count=10`, `_summary=count` |
| Shape | `summary only`, `without narrative`, `narrative only`, `only identifier and name`, `with an exact total` | `_summary=`, `_elements=`, `_total=accurate` |
| Contained | `including contained resources`, `only contained resources`, `returning the contained resource` | `_contained=`, `_containedType=` |
| Metadata | `tagged X`, `with security label X`, `conforming to X`, `updated since X`, `from source X` | `_tag`, `_security`, `_profile`, `_lastUpdated`, `_source` |
| Text | `mentioning X`, `with narrative mentioning X` | `_content`, `_text` |
| Lists | `in list 42`, `in the current allergies list` | `_list=42`, `_list=$current-allergies` |
| Named query | `using query X with a=1` | `_query=X&a=1` |
| Near | `within 10 km of 52.48,-1.89` | `near=52.48\|-1.89\|10\|km` |
| Format | `as JSON`, `as XML` | `_format=` |
| Filter | `matching filter (...)`, or `or` between different parameters | `_filter=` |
| Anything else | `raw "name=value"` | passed through, with a note |

Every parameter also works by its own name, with hyphens or spaces: `general-practitioner` and
`general practitioner` are the same. A short hand-written list adds everyday words such as GP, DOB and born.

### Rules that prevent a wrong query

1. **Nothing is added to a value.** `value over 5.4 mg` gives `5.4||mg`, because the text names no unit
   system. A code system is added only when the text names it. The built-in names are LOINC, SNOMED, RxNorm,
   UCUM, ICD-10, dm+d and NHS number **(call)**. A caller can add more.
2. **Which link.** In R4 about 2,700 pairs of types are linked by more than one parameter. An Observation can
   refer to a Patient by `patient`, `subject`, `performer` or `focus`. The rules, in order:
   a parameter named after the type wins (`patient`); then the only candidate; then candidates that read the
   same element count as one. Otherwise the request is ambiguous and the readings say `via ...`.
   When rule 1 drops a candidate that reads a different element, a note says so.
3. **Which record.** In `observations for patients named Smith with identifier X`, the identifier can belong to
   the patient or the observation. If only one has the parameter, it belongs there. If both do, the request is
   ambiguous. A comma ends the inner part, and brackets group it, so either meaning can be written.
4. **The same record.** `patients with an observation with code X and status final` means one observation. FHIR
   evaluates each `_has` and each chain alone, so `_has:..:code=X&_has:..:status=final` also finds a patient
   with two different observations. Hotsearch uses a composite parameter when the version has one that fits
   (code and value do). Otherwise it gives the query with a warning that says this.
5. **Either, across parameters.** Only `_filter` can say "gender male or born after 1980". Hotsearch uses
   `_filter` and warns that many servers do not support it.
6. **Dates relative to today.** `in the last 7 days` and `aged over 60` use the caller's clock. The result
   contains the real date. Age is in completed years: `over 60` is 61 or more, `60 or over` is 60 or more.
7. **No way to say it.** FHIR cannot search for "patients without an observation". That is an error that says
   so, not a near match.

## What the caller sees

```csharp
var translator = new SearchTranslator(FhirVersion.R4);
Translation result = translator.Translate("patients named Smith born after 1980");
// result.Outcome   Success, Ambiguous or Failed
// result.Query     "Patient?name=Smith&birthdate=gt1980", with Readable and Encoded forms
// result.Readings  when ambiguous: each query with the English that gives only that query
// result.Messages  errors, warnings and notes, each with its position in the text and suggested words

Explanation english = translator.Explain("Patient?_has:Observation:patient:code=1234-5");
IReadOnlyList<Message> problems = ServerProfile.FromCapabilityStatement(json).Check(result.Request!);
```

- Values are escaped for FHIR (`\`, `$`, `,`, `|`) and then percent-encoded. `Encoded` is safe to send.
  `Readable` is for people.
- A query can also be given as a POST `_search` request: a path and a form body.
- Bad input never throws. Only misuse of the API throws.

**Command line:** `hotsearch "patients named Smith"`, `hotsearch explain "Patient?name=Smith"`,
`hotsearch params Patient`, and an interactive prompt when there are no arguments. Options: `--fhir`,
`--encoded`, `--post`, `--server <metadata.json>`. Exit codes: 0 success, 1 not understood, 2 ambiguous.

### Server check

A capability statement lists resources, parameters and includes. It does not list modifiers, prefixes or
chaining. So the check warns about the first group, and says "not stated by the server" for the second group
when the query uses it.

Hotsearch also has a built-in profile for the Google Cloud Healthcare API **(call)**, because it is widely used
and it ignores unknown parameters unless strict handling is on. Google's documentation says that it does
not support `_filter`, `_query`, `_list`, `:identifier`, `:of-type`, `_contained`, `_containedType`,
`_summary=count`, `_summary=true`, `near`, or a wildcard `_revinclude`.

## How we know it works

- Every example on the R4 search page that is a valid query has an English sentence. English gives the query,
  and the query explained gives English that gives the query again.
- A generated test does the same for all 1,706 R4 resource and parameter pairs, then for STU3 and R5.
- Each of the 7 rules above has tests for the right result and for the message.
- Random text never throws and never hangs.
- `docs/r4-coverage.md` lists every section of the R4 page and the test that covers it.

## Order

1. R4 complete: translate, explain, server check, command line.
2. STU3, then R5.
3. Packages are published, and the repository made public, only when the owner asks. A licence is chosen then.

## Left to the builder

File layout, parser technique, data file format, the wording of messages, and extra synonyms.
