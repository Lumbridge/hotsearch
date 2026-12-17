# R4 search coverage

Hotsearch turns plain English into FHIR search queries. This page lists each section of the two pages of the FHIR R4
specification that define search. For each it says which tests check that Hotsearch handles it. Where a section is about
what a server does and not about the query a client writes, the page says so.

- The search page: https://hl7.org/fhir/R4/search.html
- The `_filter` page: https://hl7.org/fhir/R4/search_filter.html

The tests are in `tests/HotSearch.Tests`. The main one is `Spec/R4SearchPageTests`. It has one row for each example of
the search page: the section, an English sentence as a person would type it and the query. For each row the tests check
four things: the query reads with no error; it is written back exactly the same; the English gives that query; the query
is explained in English, without `raw`, that gives an equal search.

## What the page gets wrong

Some examples on the search page have a mistake. The tests use the corrected form. A second test
(`Page_mistakes_as_printed_give_a_message`) checks that each form as printed that names a parameter or a modifier R4
does not have gives a warning or an error. The two forms of 3.1.1.4.19 are not in that test: `124%2CValueSet/125` reads
as a valid query, with no message, for a value the page did not mean; the form with `%58` gives `bad-encoding`.

| Section | As printed | Tested as | Why |
|---|---|---|---|
| 3.1.1.3 | `Condition?onset=le1995` | `onset-date=le1995` | R4 Condition has no `onset` parameter. |
| 3.1.1.4.6 | `ImmunizationRecommendation?dose-number=2` | `RiskAssessment?probability=2` | R4 ImmunizationRecommendation has no number parameter. |
| 3.1.1.4.10 | `identifier:otype=...` | `identifier:of-type=...` | The modifier is `:of-type`. |
| 3.1.1.4.13 | `GET {base]/Observation?definition:below=http:http://acme.com/some-profile` | `PlanDefinition?definition:below=http://acme.com/some-profile` | A bracket and the URL are mistyped. R4 Observation has no `definition` parameter. |
| 3.1.1.4.14 | `MedicationAdministration?encounter:above=21` | `context:above=21` | In R4 the encounter of a MedicationAdministration is `context`. |
| 3.1.1.4.16 | `_has:AuditEvent:entity:user=MyUserId` | `...:agent=MyUserId` | R4 AuditEvent has no `user` parameter. |
| 3.1.1.4.19 | `124%2CValueSet/125` | `124%2C125` | Because it is given as the other form of `124,125`, `ValueSet/` is a mistake. |
| 3.1.1.4.19 | `http%58%47%47acme...` | the correct percent codes | The percent codes are wrong (`%58` for `:`). |
| 3.1.1.5.4 | `_include:iterate=MedicationRequest:performer` | `MedicationRequest:intended-performer` | R4 MedicationRequest has no `performer` parameter. |
| 3.1.1.5.4 | `Observation:related-target` | `Observation:has-member` | R4 Observation has no `related-target` parameter. |

## The search page

| Section | Covered by | Notes |
|---|---|---|
| 3.1.1 Search | | An introduction, with no example. |
| 3.1.1.1 Summary Table | `Definitions/FhirDefinitionsTests`, `Definitions/VersionRulesTests` | Lists the parameter types and the common parameters, which come from the official definition files and the tables of each version. |
| 3.1.1.2 Introduction | `Spec/R4SearchPageTests` (3.1.1.2), `English/ScopeTests`, `Query/QueryReaderTests` | A search of one type, of a compartment (`Patient/23/Procedure`) and of every type. `_format` is tested. A POST `_search` is the same query in another form; Hotsearch gives each query in that form too. |
| 3.1.1.3 Handling Errors | `Spec/R4SearchPageTests` (3.1.1.3) | The examples that a server cannot satisfy are valid queries and are tested as such. The examples of bad modifiers and bad dates are tested as errors. How a server answers is not for a client. |
| 3.1.1.4 Standard Parameters | | A heading. |
| 3.1.1.4.1 Parameters for all resources | `Spec/R4SearchPageTests` (3.1.1.4.1), `English/CommonParameterTests` | `Patient/23` is a read, not a search: Hotsearch says so. |
| 3.1.1.4.2 Parameters for each resource | `Definitions/FhirDefinitionsTests` | Every parameter of every R4 resource comes from the official files. |
| 3.1.1.4.3 Search Parameter Types | `Definitions/FhirDefinitionsTests`, `Query/RequestValidatorTests` | Each type has a section below. |
| 3.1.1.4.4 Modifiers | `Spec/R4SearchPageTests` (3.1.1.4.4), `English/ModifierTests`, `Query/RequestValidatorTests` | A modifier that a parameter type does not allow is an error. |
| 3.1.1.4.5 Prefixes | `English/ComparisonTests`, `Spec/R4SearchPageTests` (3.1.1.4.6, 3.1.1.4.7, 3.1.1.4.11) | Every prefix, said in English: over, under, at least, about, starting after and so on. |
| 3.1.1.4.6 number | `Spec/R4SearchPageTests` (3.1.1.4.6) | The page's templates are tested on RiskAssessment `probability`. |
| 3.1.1.4.7 date | `Spec/R4SearchPageTests` (3.1.1.4.7), `English/ComparisonTests` | `eq` is the same as no prefix and so is not written. |
| 3.1.1.4.8 string | `Spec/R4SearchPageTests` (3.1.1.4.8), `English/ModifierTests` | |
| 3.1.1.4.9 uri | `Spec/R4SearchPageTests` (3.1.1.4.9) | |
| 3.1.1.4.10 token | `Spec/R4SearchPageTests` (3.1.1.4.10), `English/SimpleRequestTests`, `English/ModifierTests` | The CDA form `identifier=\|[root],[root]` is a template; its English (`identifier 1.2.3 with no system, or 1.2.3`) has two readings, which Hotsearch gives both. |
| 3.1.1.4.10.1 Searching Mime Types | `Spec/R4SearchPageTests` (3.1.1.4.10.1) | |
| 3.1.1.4.11 quantity | `Spec/R4SearchPageTests` (3.1.1.4.11), `English/ComparisonTests` | A unit system is written only when the English names it (UCUM). |
| 3.1.1.4.12 reference | `Spec/R4SearchPageTests` (3.1.1.4.12), `English/LinkTests` | `subject:Patient=23` is the same search as `subject=Patient/23`. |
| 3.1.1.4.13 References and Versions | `Spec/R4SearchPageTests` (3.1.1.4.13) | Which version a server searches is up to the server. |
| 3.1.1.4.14 Searching Hierarchies | `Spec/R4SearchPageTests` (3.1.1.4.14) | |
| 3.1.1.4.15 Chained parameters | `Spec/R4SearchPageTests` (3.1.1.4.15), `English/LinkTests`, `English/SameRecordTests` | When the type of a chain is not named and several types fit, Hotsearch warns. When two chains are said of one record, it warns that they can match two records, as the page explains. |
| 3.1.1.4.16 Reverse Chaining | `Spec/R4SearchPageTests` (3.1.1.4.16), `English/LinkTests`, `English/InnerNounTests` | |
| 3.1.1.4.17 Composite Search Parameters | `Spec/R4SearchPageTests` (3.1.1.4.17), `English/AndOrTests`, `English/SameRecordTests` | Although `characteristic-value=gender$mixed,owner$Eve` reads and writes back, English cannot say it: "or" between two pairs gives a `_filter` instead. Hotsearch explains it with `raw`: `groups raw "characteristic-value=gender$mixed,owner$Eve"`, which gives the query back (`Cli/CommandLineTests`). |
| 3.1.1.4.18 Handling Missing Data | `Spec/R4SearchPageTests` (3.1.1.4.18), `Query/RequestValidatorTests` | Hotsearch warns that a value and `:missing=true` together match nothing. |
| 3.1.1.4.19 Escaping Search Parameters | `Spec/R4SearchPageTests` (3.1.1.4.19), `Query/ValueEscapingTests` | |
| 3.1.1.4.20 Text Search Parameters | `Spec/R4SearchPageTests` (3.1.1.4.20), `English/CommonParameterTests` | |
| 3.1.1.4.21 Special Parameters | `Spec/R4SearchPageTests` (3.1.1.4.21, 3.1.1.4.23), `English/CommonParameterTests` | `_filter` and `near` on Location. |
| 3.1.1.4.22 Searching by list | `Spec/R4SearchPageTests` (3.1.1.4.22), `English/CommonParameterTests` | |
| 3.1.1.4.23 Advanced filtering | `Spec/R4SearchPageTests` (3.1.1.4.23), `Query/FilterTests`, `English/FilterPhraseTests` | Hotsearch warns that many servers do not support `_filter`. |
| 3.1.1.4.24 Specifying the type of Resource | `Spec/R4SearchPageTests` (3.1.1.4.24), `English/ScopeTests` | |
| 3.1.1.5 Managing Returned Resources | | A heading. |
| 3.1.1.5.1 Sorting | `Spec/R4SearchPageTests` (3.1.1.5.1), `English/ResultOptionTests` | |
| 3.1.1.5.2 Total number of matching resources | `Spec/R4SearchPageTests` (3.1.1.5.2), `English/ResultOptionTests` | |
| 3.1.1.5.3 Page Count | `Spec/R4SearchPageTests` (3.1.1.5.3), `English/ResultOptionTests` | `_count=0` is the same search as `_summary=count`. Hotsearch notes that `_count` is a page size, not a limit. |
| 3.1.1.5.4 Including other resources | `Spec/R4SearchPageTests` (3.1.1.5.4), `English/IncludeTests`, `English/ConditionAfterIncludeTests` | |
| 3.1.1.5.5 Contained Resources | `Spec/R4SearchPageTests` (3.1.1.5.5), `English/ResultOptionTests` | Because `_contained=false` is the default, the English says nothing; the query reads and writes back. Hotsearch explains it with `raw`: `medications raw "_contained=false"`, which gives the query back (`Cli/CommandLineTests`). |
| 3.1.1.5.6 External References | | What a server includes; not for a client. |
| 3.1.1.5.7 Paging | | What a server returns; not for a client. |
| 3.1.1.5.8 Summary | `Spec/R4SearchPageTests` (3.1.1.5.8), `English/ResultOptionTests`, `Query/RequestValidatorTests` | Because `_summary=false` is the default, the English says nothing; the query reads and writes back. Hotsearch explains it with `raw`: `value sets raw "_summary=false"`, which gives the query back (`Cli/CommandLineTests`, `English/ExplainTests`). Includes with `_summary=text` are an error. |
| 3.1.1.5.9 Elements | `Spec/R4SearchPageTests` (3.1.1.5.9), `English/ResultOptionTests`, `Query/RequestValidatorTests` | Element names are checked against the resource. |
| 3.1.1.5.10 Relevance | `Spec/R4SearchPageTests` (3.1.1.5.1) | The score is in the server's answer. A sort by relevance (`_sort=_score`, from 3.1.1.5.1) is tested. |
| 3.1.1.6 Server Conformance | `Spec/R4SearchPageTests` (3.1.1.6), `Servers/ServerProfileTests` | What a server returns is not for a client. Hotsearch checks a query against a server's capability statement. |
| 3.1.1.7 Advanced Search | `Spec/R4SearchPageTests` (3.1.1.7), `English/CommonParameterTests` | `_query`. |
| 3.1.1.8 Search Result Currency | | How fresh a server's results are; not for a client. |
| 3.1.1.9 Summary Tables | `Definitions/FhirDefinitionsTests`, `English/CommonParameterTests`, `English/ResultOptionTests` | The common parameters and result parameters. |

## The `_filter` page

| Section | Covered by | Notes |
|---|---|---|
| 3.1.3.1 Introduction | `Query/FilterTests` (`Page_examples_read_check_and_write_back_unchanged`), `Spec/R4SearchPageTests` (filter 3.1.3.1) | Every example reads, is checked and is written back unchanged. Each has an English sentence. The grammar is tested in `Query/FilterTests`. |
| 3.1.3.2 Operators | `Query/FilterTests`, `English/FilterPhraseTests` | Each operator and whether it fits the type of the parameter. |
| 3.1.3.3 Additional Parameters | `Query/FilterTests`, `Spec/R4SearchPageTests` (filter 3.1.3.3) | The names that only a filter can use, such as `related[type eq has-component].target`. |

## Robustness

`Spec/RobustnessTests` translates 10,000 random texts from a fixed seed: random words that Hotsearch knows, random
characters and the sentences of the page joined to another or with a word removed, repeated or swapped. No text may
throw an exception or hang: the test allows 30 seconds a text (room for a slow machine) and prints the slowest. A text
longer than 5,000 characters gives the error `too-long` (a translator option can change the length).

Because the number of texts and the seed are settings, a longer run is one command (PowerShell):

```
$env:DOTNET_DbgEnableMiniDump=1; $env:HOTSEARCH_ROBUSTNESS_TEXTS=300000; dotnet test -c Release --filter "FullyQualifiedName~RobustnessTests"
```

A run shows only that the texts it tried do not throw. It does not show that no text can.
