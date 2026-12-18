# Hotsearch

Hotsearch turns plain English into FHIR search queries and explains a query in English. It knows STU3, R4 and R5.
It writes the query and has no dependencies.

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

var explanation = translator.Explain("Observation?patient=23&_sort=-date");
Console.WriteLine(explanation.English);  // observations for patient 23, newest first
```

When the outcome is `Ambiguous`, `result.Readings` has each query that the text can mean, with English that gives
only that query.

`result.Words` says which words give a part of the query: a type, a parameter name, a prefix or a value. The site
colours them as it colours the query.

`translator.Interpret(text)` gives the requests that the text means before they are written as FHIR queries. It is
for another output such as SQL: a request there can have a breakdown, which no FHIR query can ask.

A breakdown sentence counts or measures by groups: `how many patients by gender`, `how many observations by month`
or `average value of observations with code SNOMED 364075005 by year`. `Translate` reads it but gives no FHIR query.
The result is an error with the code `breakdown-needs-sql`. The package `HotSearch.BigQuery` writes SQL for it.

- [Try it in the browser](https://lumbridge.github.io/hotsearch/)
- [What it understands, its rules and its limits](https://github.com/Lumbridge/hotsearch#readme)
- The command line is the .NET tool [HotSearch.Cli](https://www.nuget.org/packages/HotSearch.Cli).

FHIR is a registered trademark of HL7. HL7 does not endorse this project.
