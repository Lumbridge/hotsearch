# hotsearch

The `hotsearch` command turns plain English into FHIR search queries, and explains a query in English. It knows STU3,
R4 and R5. It only writes the query: it does not send it.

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
hotsearch --help                           shows all the options
```

- [Try it in the browser](https://lumbridge.github.io/hotsearch/)
- [What it understands, its rules and its limits](https://github.com/Lumbridge/hotsearch#readme)
- The library is the package [HotSearch](https://www.nuget.org/packages/HotSearch).

FHIR is a registered trademark of HL7. HL7 does not endorse this project.
