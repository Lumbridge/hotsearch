# hotsearch

The `hotsearch` command turns plain English into FHIR search queries and explains a query in English. It knows STU3,
R4 and R5. It writes the query. Running it is up to you.

```
dotnet tool install --global HotSearch.Cli
```

```
$ hotsearch "patients named Smith born after 1980"
Patient?name=Smith&birthdate=gt1980

$ hotsearch explain "Observation?patient=23&_sort=-date"
observations for patient 23, newest first
```

```
hotsearch "patients named Smith"           prints the query
hotsearch explain "Patient?name=Smith"     prints the query in English
hotsearch                                  asks for one text on each line, until exit
hotsearch params Patient                   lists the search parameters of a type
hotsearch sql "how many patients"          prints BigQuery SQL
hotsearch --help                           shows all the options
```

The `sql` command writes one BigQuery `SELECT` for the tables that the Google Cloud Healthcare API exports. It takes
English or a query. `--dataset my-project.fhir_export` names the dataset. Without it the SQL has bare table
names such as `Patient`, for a job that sets a default dataset. `--mapping <file>` gives columns for search parameters. `--columns <file>` gives the columns
of the dataset. `--fhir stu3|r4|r5` picks the version (R4 when left out). `--stream` reads the views of a stream (the current version of each resource, such as `PatientView`) and not the tables of an export. `--parameterized` prints the SQL with query parameters, a blank line and one `name TYPE value` line for
each parameter. Each value is written as JSON: a string in quotes, a number or a boolean as it is.

```
$ hotsearch sql "how many patients" --dataset my-project.fhir_export
SELECT COUNT(*) AS count
FROM `my-project.fhir_export.Patient` AS t
```

A text with a breakdown, such as `how many patients by gender`, has no FHIR query. `hotsearch` gives an error and exit code 1.
Run `hotsearch sql` with the same text to get the SQL.

- [Try it in the browser](https://lumbridge.github.io/hotsearch/)
- [What it understands, its rules and its limits](https://github.com/Lumbridge/hotsearch#readme)
- The library is the package [HotSearch](https://www.nuget.org/packages/HotSearch).

FHIR is a registered trademark of HL7. HL7 does not endorse this project.
