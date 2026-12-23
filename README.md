# Hotsearch

Hotsearch turns plain English into FHIR search queries. From `patients named Smith born after 1980` it gives
`Patient?name=Smith&birthdate=gt1980`. It also explains a query in English. It is for people who know what they want
from a FHIR server but not the search syntax. It is a .NET library and a CLI tool.

Try it on the [demo site](https://lumbridge.github.io/hotsearch/). One box works both ways and the library runs in your
browser. It keeps your server's address and capability statement. It also gives a URL or curl command to copy.

## Install

The command line is the .NET tool [HotSearch.Cli](https://www.nuget.org/packages/HotSearch.Cli). It needs .NET 10.

```
dotnet tool install --global HotSearch.Cli
```

The tool goes in `~/.dotnet/tools` (on Windows, `%USERPROFILE%\.dotnet\tools`). That folder must be on the PATH. To
update it, use `dotnet tool update --global HotSearch.Cli`. To remove it, use `dotnet tool uninstall --global
HotSearch.Cli`.

On Windows without .NET, download `hotsearch-<version>-win-x64.zip` (or `-win-arm64.zip`) from the
[releases](https://github.com/Lumbridge/hotsearch/releases). Unzip it and run `hotsearch.exe`.

### NuGet packages

| Package | Version | What it is |
|---|---|---|
| [HotSearch](https://www.nuget.org/packages/HotSearch) | [![HotSearch](https://img.shields.io/nuget/v/HotSearch.svg)](https://www.nuget.org/packages/HotSearch) | Main library: allows for bi-directional English to FHIR search translation |
| [HotSearch.BigQuery](https://www.nuget.org/packages/HotSearch.BigQuery) | [![HotSearch.BigQuery](https://img.shields.io/nuget/v/HotSearch.BigQuery.svg)](https://www.nuget.org/packages/HotSearch.BigQuery) | Add-on package which allows for translating English to a SQL query directly usable in (Google Cloud Platform) BigQuery FHIR resource tables |
| [HotSearch.Cli](https://www.nuget.org/packages/HotSearch.Cli) | [![HotSearch.Cli](https://img.shields.io/nuget/v/HotSearch.Cli.svg)](https://www.nuget.org/packages/HotSearch.Cli) | A `hotsearch` .NET tool usable in your terminal |

```
dotnet add package HotSearch
dotnet add package HotSearch.BigQuery
```

Or in the project file:

```xml
<ItemGroup>
  <PackageReference Include="HotSearch" Version="0.3.0" />
  <PackageReference Include="HotSearch.BigQuery" Version="0.3.0" />
</ItemGroup>
```

- The packages target .NET 10. They are AOT compatible.
- `HotSearch` has no dependencies. `HotSearch.BigQuery` depends only on `HotSearch`.
- All three share one version. Use the same version of each.
- Before 1.0, a minor version (0.1 to 0.2) can break the C# interface. A patch version does not.
- Each package has a symbol package and Source Link. The debugger can step into the source.

### From source

You need the .NET 10 SDK. A build from source has the version `0.0.0-dev`.

```
git clone https://github.com/Lumbridge/hotsearch
cd hotsearch
dotnet pack src/HotSearch.Cli -c Release -o artifacts
dotnet tool install --global HotSearch.Cli --add-source artifacts
```

To try it without installing, use `dotnet run --project src/HotSearch.Cli -- "patients named Smith"`.

## Use from the command line

```
hotsearch "patients named Smith"           prints the query
hotsearch explain "Patient?name=Smith"     prints the query in English
hotsearch                                  asks for one text on each line, until exit
hotsearch params Patient                   lists the search parameters of a type
hotsearch --help                           shows all the options
hotsearch --version                        shows the version
```

At the prompt, a line `explain <query>` explains that query.

```
$ hotsearch explain "Patient?_has:Observation:patient:code=http://loinc.org|8867-4"
patients with an observation with code LOINC 8867-4
```

Put the whole text in quotes. In bash, zsh and PowerShell, double quotes change a `$`. A text with `$` or with double
quotes in it goes in single quotes, which keep it as it is:

```
$ hotsearch 'patients named "Smith, John"'
Patient?name=Smith\, John
```

In Windows PowerShell 5.1, also put a backslash before each double quote inside: `'patients named \"Smith, John\"'`.
In `cmd`, use double quotes and write each double quote inside twice: `"patients named ""Smith, John"""`.

Options:

- `--fhir stu3`, `--fhir r4` or `--fhir r5` chooses the FHIR version. The default is R4.
- `--encoded` prints the query percent-encoded, ready to send.
- `--post` prints a POST `_search`: the path, a new line and the form body.
- `--server metadata.json` checks the query against the capability statement of a server: the answer to
  `GET [base]/metadata`, saved as a file.
  `--server google` checks it against the Google Cloud Healthcare API.

The query (or the English of `explain`) goes to standard output. Messages go to standard error. The exit codes:

- 0: a query or its English.
- 1: the text is not understood; a query has an error or no English; an argument is wrong.
- 2: the text has more than one meaning.

## BigQuery SQL

`hotsearch sql` gives one BigQuery `SELECT` for the tables that the Google Cloud Healthcare API exports. It takes
English or a FHIR query. `--dataset` names the dataset, such as `my-project.fhir_export`. Without it the SQL uses bare table names such as
`Patient`. The query job must then set a default dataset. The package [HotSearch.BigQuery](src/HotSearch.BigQuery/README.md)
does the same from C#, with column mappings for extensions. It works for STU3, R4 and R5. `--fhir stu3|r4|r5` picks the version.

```
$ hotsearch sql "conditions with code SNOMED 44054006" --dataset my-project.fhir_export
SELECT t.*
FROM `my-project.fhir_export.Condition` AS t
WHERE EXISTS (SELECT 1 FROM UNNEST(t.code.coding) AS c1 WHERE c1.system = 'http://snomed.info/sct' AND c1.code = '44054006')
```

A breakdown counts or measures by groups. Only SQL can answer it. A FHIR query cannot.

```
$ hotsearch sql "how many patients by gender" --dataset my-project.fhir_export
SELECT
  t.gender AS gender,
  COUNT(DISTINCT t.id) AS count
FROM `my-project.fhir_export.Patient` AS t
GROUP BY 1
ORDER BY 1 ASC NULLS LAST
```

[What the SQL covers](docs/bigquery-coverage.md) lists each part of FHIR search and its SQL or its error.

## Use from C#

Add the package `HotSearch` (`dotnet add package HotSearch`) or a project reference to
`src/HotSearch/HotSearch.csproj`. Then:

```csharp
using HotSearch;

var translator = new SearchTranslator(FhirVersion.R4);
var result = translator.Translate("patients named Smith born after 1980");
if (result.Outcome == Outcome.Success)
{
    Console.WriteLine(result.Query!.Readable);  // Patient?name=Smith&birthdate=gt1980
    Console.WriteLine(result.Query.Encoded);    // the same, percent-encoded
}

foreach (var message in result.Messages)
{
    Console.WriteLine($"{message.Severity}: {message.Text}");
}
```

When the outcome is `Ambiguous`, `result.Readings` has each query that the text can mean, with English that gives
only that query.

`result.Words` says which words give a part of the query: a type, a parameter name, a prefix or a value. The site
colours them as it colours the query.

To explain a query:

```csharp
var explanation = translator.Explain("Observation?patient=23&_sort=-date");
Console.WriteLine(explanation.English);  // observations for patient 23, newest first
```

`English` is null when the query has an error or when no English gives exactly that query. `Messages` says why.

## Examples

| English | Query |
|---|---|
| `patients named Smith born after 1980` | `Patient?name=Smith&birthdate=gt1980` |
| `patients named "Smith, John"` | `Patient?name=Smith\, John` |
| `conditions with code SNOMED 44054006` | `Condition?code=http://snomed.info/sct\|44054006` |
| `patients with an observation with code LOINC 8867-4 and value over 100` | `Patient?_has:Observation:patient:code-value-quantity=http://loinc.org\|8867-4$gt100` |
| `observations for patient 23 sorted by date descending` | `Observation?patient=23&_sort=-date` |
| `diagnostic reports for patient 23 with status final including the performer` | `DiagnosticReport?patient=23&status=final&_include=DiagnosticReport:performer` |
| `medication requests with status active or completed, 10 per page` | `MedicationRequest?status=active,completed&_count=10` |
| `encounters for patient 23 from 2024-01-01 to 2024-06-30` | `Encounter?patient=23&date=ge2024-01-01&date=le2024-06-30` |
| `patients without a gender` | `Patient?gender:missing=true` |
| `patients with gender male or born after 1980` | `Patient?_filter=gender eq male or birthdate gt 1980` |

Some of these also give a note or a warning. The next section shows what they look like.

## Messages

A message says what is wrong or worth knowing. It shows the words it is about. There are three kinds.

An **error** means there is no query. It often suggests other words.

```
$ hotsearch "pateints named Smith"
error: "pateints" is not a resource type. Start with what to find, such as patients or observations.
  pateints named Smith
  ^^^^^^^^
  Suggestion: patients
```

A **warning** means the query can find something other than what you meant or that a server can reject it.

```
$ hotsearch "patients with gender male or born after 1980"
warning: This needs the _filter parameter, which many servers do not support. A server that does not know it can return an error, or ignore it and find too much.
  patients with gender male or born after 1980
                            ^^
Patient?_filter=gender eq male or birthdate gt 1980
```

A **note** is for information. The query is what you asked for.

```
$ hotsearch "patients whose gender is not male"
note: "not" also finds patients with no gender. To leave them out, add "with any gender".
  patients whose gender is not male
           ^^^^^^^^^^^^^^^^^^^^^^^^
  Suggestion: whose gender is not male and with any gender
Patient?gender:not=male
```

**Ambiguous** means the text has more than one meaning. Hotsearch does not choose. It lists each query with the English
that gives only that query and the messages of that reading. Say which one you mean or use its English.

```
$ hotsearch "patients born after 01/02/1980"
ambiguous: The text has 2 readings. Say which is meant:
  1. Patient?birthdate=gt1980-02-01
     patients born after 1980-02-01
     note: 01/02/1980 is read as 1 February 1980.
       patients born after 01/02/1980
                           ^^^^^^^^^^
  2. Patient?birthdate=gt1980-01-02
     patients born after 1980-01-02
     note: 01/02/1980 is read as 2 January 1980.
       patients born after 01/02/1980
                           ^^^^^^^^^^
```

## The rules

Hotsearch follows nine rules. With them, a query never asks a different question than the text without saying so.

1. Nothing is added: no code system or unit that the text does not name.
2. When two types are linked in more than one way and none is the clear choice, each link is a reading.
3. When a condition can belong to two records, each is a reading. A comma or brackets say which one.
4. `an observation with code X and value over 100` means one observation. Where FHIR cannot say that, a warning does.
5. `or` between two parameters needs `_filter`, with a warning.
6. Dates such as `in the last 7 days` use your clock. The query holds the real date.
7. `not male` also finds records with no gender. A note says so.
8. `newest first` uses the type's only date or the one named `date`. Otherwise each date is a reading.
9. What FHIR cannot search for is an error, not a near match.

The [design](docs/superpowers/specs/2026-12-15-hotsearch-design.md) has each rule in full.

## Limits

- Words are not turned into codes. "diabetes" does not become a SNOMED code. Give the code.

  ```
  $ hotsearch "diabetic patients"
  error: "diabetic" is not a code that can describe patients. Words are not turned into codes: give a parameter and a code, such as "with code SNOMED 123".
    diabetic patients
    ^^^^^^^^
  ```

- Many servers do not support `_filter`. Hotsearch uses it only when nothing else can say the text. It warns when
  it does.
- R4 is the version that is tested against every example of the FHIR search page. STU3 and R5 are read the same
  way. They are not tested as far.
- A text can be at most 5,000 characters long.
- There is no network access. Nothing is saved: no history, no log.

## More

- [Design](docs/superpowers/specs/2026-12-15-hotsearch-design.md)
- [Build plan](docs/superpowers/plans/2026-12-15-hotsearch.md)
- [Decisions](docs/decisions.md): each ruling that the code names (such as R143) and why
- [R4 coverage](docs/r4-coverage.md): which test covers each part of the FHIR search page
- [BigQuery coverage](docs/bigquery-coverage.md): each part of FHIR search and its SQL or its error
- [Releasing](docs/releasing.md): versions and how a version is published

Hotsearch is under the MIT licence: see [LICENSE](LICENSE). The FHIR definitions it uses are CC0: see [NOTICE](NOTICE).

FHIR is a registered trademark of HL7. HL7 does not endorse this project.
