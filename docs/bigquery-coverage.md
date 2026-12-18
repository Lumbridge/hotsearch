# BigQuery SQL coverage

Hotsearch turns a FHIR search into one BigQuery `SELECT` for the `ANALYTICS_V2` tables that Google's FHIR export
writes. This page lists each part of the R4 search page with the SQL it gives or the error it gives instead. The
last section lists every search parameter that has no SQL and says why.

- The search page: https://hl7.org/fhir/R4/search.html
- Examples use the dataset `my-project.fhir_export`. Each example is the readable SQL. The comment line above it holds the query. An example that starts with `WHERE` shows the conditions only. The parameterized form has
  the same text with `@p1`, `@p2` and so on in place of the values.
- A search that has no SQL gives an error with the code `not-in-sql`. The error names the parameter. It never
  repeats a value.

## What the SQL finds

The SQL finds the resources that the FHIR query finds on a server that follows the specification. Where it cannot
do that it gives an error. Where it finds fewer resources than a server would it says so in a note or a warning.
It never finds more.

Google stores each resource type in its own table. A type has a table once it has records. Each core element is a
column. A repeating element is an `ARRAY`. A choice element has a field for each type, such as `value.quantity`.
A reference has a typed id field for each type it can refer to, such as `subject.patientId`.

## Records, counts and options

| Request | SQL |
|---|---|
| Records of one type | ``SELECT t.* FROM `my-project.fhir_export.Patient` AS t`` with a `WHERE` for the conditions. |
| `_summary=count` | `SELECT COUNT(*) AS count FROM ...`. A count leaves out `_sort`, `_count`, `_elements`, `_maxresults`, `_include` and `_revinclude`. A note says so for each. |
| Count of several types | One row for each type: `SELECT 'Patient' AS type, COUNT(*) AS count ... UNION ALL SELECT 'Observation' AS type, COUNT(*) AS count ...`. |
| Records of several types | Error. Only a count can be of several types. |
| All types | Error. Which tables exist depends on the data. |
| `_count=10` | `LIMIT 10`. A note says that `_count` is a page size in FHIR and that `LIMIT` keeps only the first rows. It is not a page. |
| `_elements=name` | `SELECT t.id, t.name`. |
| `_total`, `_format`, `_pretty` | Left out of the SQL. A note says so. |
| `_include`, `_revinclude` in a record search | Error. Search for the included resources on their own. |
| `_contained`, `_containedType` | Error. Google's tables keep contained resources as JSON text. |
| `_summary` other than `count`, `_score`, `_graph` | Error. |

### Sort

`_sort` gives an `ORDER BY`. Records with no value come last in both directions.

- Going up, a record sorts by its lowest value. Going down, it sorts by its highest value. A repeating element
  such as `Patient.name` uses `MIN` and `MAX` over its values.
- A partial date sorts by its bounds. `2024` is the start of 2024 going up and the end of 2024 going down.
- The open end of a Period sorts as the extreme. A Period with a start and no end counts as the latest possible
  going down. A Period with an end and no start counts as the earliest possible going up.
- Several keys give several `ORDER BY` terms in the order written.

```sql
-- Patient?_sort=family
SELECT t.*
FROM `my-project.fhir_export.Patient` AS t
ORDER BY (SELECT MIN(c1.family) FROM UNNEST(t.name) AS c1) ASC NULLS LAST
```

## Breakdowns

A sentence such as `how many patients by gender` gives one `SELECT` with a `GROUP BY`. The sentence names the groups
and the measures. The output is SQL only. The same sentence as a FHIR query gives the error `breakdown-needs-sql`.
It never gives a query with the breakdown left out.

- A breakdown needs a measure. `patients by gender` gives `breakdown-needs-measure` and suggests `how many patients
  by gender`.
- The measures are `how many`, `average`, `smallest`, `largest` and `smallest and largest`. The last four take a
  number or a quantity parameter. A parameter of another type gives `cannot-measure`.
- A group can be a token, a string, a date, a reference or a uri parameter. A number, a quantity or a composite gives
  `cannot-group`. A group named twice gives it too.
- A breakdown with a sort, a page size, an include or several resource types gives `not-with-breakdown`.
- `by year`, `by month` and `by day` with no date named use the date that `newest first` would use. A type with
  several dates gives a note, `group-date`, that names the date used and the others.
- A date group is the date as written. A month is a calendar month. `2024-01-10T23:30:00-05:00` is in `2024-01` and
  on the 10th. A date too short for the part, such as `1975` by month, is in the row where the group is empty
  (`date-too-short`).
- A Period is grouped by its start (`period-by-start`). A Timing is in the row where the group is empty
  (`timing-not-grouped`). A TIMESTAMP column is grouped in UTC (`utc-dates`).
- A record counts once in each of its groups. A parameter that can repeat, such as a code, gives a note,
  `counts-in-each-group`. The counts can then add up to more than the records.
- A record with no value is in one row where the group is `NULL`. Rows are sorted by the groups with that row last.
- A reference group uses the ids of the records it refers to. Other references are in the empty row
  (`reference-not-grouped`).
- A quantity measure is also grouped by unit: the system, the code and the unit text as stored. Units are never
  merged. A sentence that names a unit, such as `average value in UCUM mm[Hg]`, keeps that unit and has no unit group.
- A value that is not a single number is left out of a measure (`not-a-single-number`).
- A parameter that can give several values for one record, such as `component-value-quantity`, is measured only on
  the parts that a condition picks out. `with component code SNOMED 271649006` picks out the systolic part of a blood
  pressure panel. With no such condition the sentence gives `measure-needs-part`. Only one condition may pick out the
  parts. Join several codes with `or` in that condition.
- `top 10` keeps the 10 groups with the largest first measure. When the measure is also grouped by unit the note
  `ranked-across-units` says that the units are ranked together.

The example for `by ethnic category` uses the mapping in `tools/HotSearch.BigQueryCheck/uk-core-mappings.json`. It
maps the `ethnic-category` parameter of Patient to `Extension_UKCore_EthnicCategory.value.codeableConcept`.

### Breakdown messages

| Code | Meaning |
|---|---|
| `breakdown-needs-sql` | Error. A FHIR query cannot give a breakdown. Ask for SQL. |
| `breakdown-needs-measure` | Error. Groups with no measure. Add `how many`. |
| `cannot-group` | Error. A number, a quantity, a composite or a group named twice. |
| `cannot-measure` | Error. Average, smallest or largest of a parameter that is not a number or a quantity. |
| `not-with-breakdown` | Error. A sort, a page size, an include or several types with a breakdown. |
| `measure-needs-part` | Error. A measure of a part with no condition that picks the part out. |
| `group-date` | Note. The date used for `by month` and the other dates of the type. |
| `counts-in-each-group` | Note. A record counts once in each of its groups. |
| `reference-not-grouped` | Note. A reference to no record in the dataset is in the empty row. |
| `date-too-short` | Note. A date too short for the part is in the empty row. |
| `period-by-start` | Note. A Period is grouped by its start. |
| `timing-not-grouped` | Note. A Timing is in the empty row. |
| `utc-dates` | Note. A TIMESTAMP column is grouped in UTC. |
| `not-a-single-number` | Note. A value that is not a single number is left out of a measure. |
| `ranked-across-units` | Note. A top N ranks the units together. |

```sql
-- how many patients by gender
SELECT
  t.gender AS gender,
  COUNT(DISTINCT t.id) AS count
FROM `my-project.fhir_export.Patient` AS t
GROUP BY 1
ORDER BY 1 ASC NULLS LAST
```

```sql
-- how many patients born after 1980 by gender and year of birth
SELECT
  t.gender AS gender,
  IF(LENGTH(t.birthDate) >= 4, SUBSTR(t.birthDate, 1, 4), NULL) AS birthdate_year,
  COUNT(DISTINCT t.id) AS count
FROM `my-project.fhir_export.Patient` AS t
WHERE CASE LENGTH(t.birthDate) WHEN 4 THEN LAST_DAY(SAFE.PARSE_DATE('%Y', t.birthDate), YEAR) WHEN 7 THEN LAST_DAY(SAFE.PARSE_DATE('%Y-%m', t.birthDate), MONTH) ELSE SAFE.PARSE_DATE('%Y-%m-%d', SUBSTR(t.birthDate, 1, 10)) END >= DATE '1981-01-01'
GROUP BY 1, 2
ORDER BY 1 ASC NULLS LAST, 2 ASC NULLS LAST
```

```sql
-- how many encounters in 2024 by month
SELECT
  IF(LENGTH(t.period.start) >= 7, SUBSTR(t.period.start, 1, 7), NULL) AS date_month,
  COUNT(DISTINCT t.id) AS count
FROM `my-project.fhir_export.Encounter` AS t
WHERE (CASE LENGTH(t.period.start) WHEN 4 THEN SAFE.PARSE_DATE('%Y', t.period.start) WHEN 7 THEN SAFE.PARSE_DATE('%Y-%m', t.period.start) ELSE SAFE.PARSE_DATE('%Y-%m-%d', SUBSTR(t.period.start, 1, 10)) END >= DATE '2024-01-01' AND CASE LENGTH(t.period.`end`) WHEN 4 THEN LAST_DAY(SAFE.PARSE_DATE('%Y', t.period.`end`), YEAR) WHEN 7 THEN LAST_DAY(SAFE.PARSE_DATE('%Y-%m', t.period.`end`), MONTH) ELSE SAFE.PARSE_DATE('%Y-%m-%d', SUBSTR(t.period.`end`, 1, 10)) END < DATE '2025-01-01')
GROUP BY 1
ORDER BY 1 ASC NULLS LAST
```

```sql
-- how many conditions with clinical status active by code
SELECT
  g1.system AS code_system,
  g1.code AS code_code,
  COUNT(DISTINCT t.id) AS count
FROM `my-project.fhir_export.Condition` AS t
LEFT JOIN UNNEST(ARRAY(SELECT AS STRUCT c1.system, c1.code FROM UNNEST(t.code.coding) AS c1 WHERE c1.system IS NOT NULL OR c1.code IS NOT NULL)) AS g1
WHERE EXISTS (SELECT 1 FROM UNNEST(t.clinicalStatus.coding) AS c1 WHERE c1.code = 'active')
GROUP BY 1, 2
ORDER BY 1 ASC NULLS LAST, 2 ASC NULLS LAST
```

```sql
-- average value of observations with code SNOMED 364075005 by month
SELECT
  r.date_month AS date_month,
  r.unit_system AS unit_system,
  r.unit_code AS unit_code,
  r.unit AS unit,
  AVG(r.value) AS average_value
FROM (
  SELECT DISTINCT
    t.id AS id,
    COALESCE(IF(LENGTH(t.effective.dateTime) >= 7, SUBSTR(t.effective.dateTime, 1, 7), NULL), IF(LENGTH(t.effective.period.start) >= 7, SUBSTR(t.effective.period.start, 1, 7), NULL), FORMAT_TIMESTAMP('%Y-%m', t.effective.instant, 'UTC')) AS date_month,
    IF(t.value.quantity.comparator IS NULL, t.value.quantity.value, NULL) AS value,
    t.value.quantity.system AS unit_system,
    t.value.quantity.code AS unit_code,
    t.value.quantity.unit AS unit
  FROM `my-project.fhir_export.Observation` AS t
  WHERE EXISTS (SELECT 1 FROM UNNEST(t.code.coding) AS c1 WHERE c1.system = 'http://snomed.info/sct' AND c1.code = '364075005')
) AS r
GROUP BY 1, 2, 3, 4
ORDER BY 1 ASC NULLS LAST, 2 ASC NULLS LAST, 3 ASC NULLS LAST, 4 ASC NULLS LAST
```

```sql
-- how many patients with a condition with code SNOMED 44054006 by gender
SELECT
  t.gender AS gender,
  COUNT(DISTINCT t.id) AS count
FROM `my-project.fhir_export.Patient` AS t
WHERE t.id IN (SELECT t2.subject.patientId FROM `my-project.fhir_export.Condition` AS t2 WHERE t2.subject.patientId IS NOT NULL AND EXISTS (SELECT 1 FROM UNNEST(t2.code.coding) AS c1 WHERE c1.system = 'http://snomed.info/sct' AND c1.code = '44054006'))
GROUP BY 1
ORDER BY 1 ASC NULLS LAST
```

```sql
-- how many observations by patient, top 10
SELECT
  t.subject.patientId AS patient,
  COUNT(DISTINCT t.id) AS count
FROM `my-project.fhir_export.Observation` AS t
GROUP BY 1
ORDER BY 2 DESC, 1 ASC NULLS LAST
LIMIT 10
```

```sql
-- smallest and largest value of observations with code SNOMED 271649006 by patient
SELECT
  r.patient AS patient,
  r.unit_system AS unit_system,
  r.unit_code AS unit_code,
  r.unit AS unit,
  MIN(r.value) AS smallest_value,
  MAX(r.value) AS largest_value
FROM (
  SELECT DISTINCT
    t.id AS id,
    t.subject.patientId AS patient,
    IF(t.value.quantity.comparator IS NULL, t.value.quantity.value, NULL) AS value,
    t.value.quantity.system AS unit_system,
    t.value.quantity.code AS unit_code,
    t.value.quantity.unit AS unit
  FROM `my-project.fhir_export.Observation` AS t
  WHERE EXISTS (SELECT 1 FROM UNNEST(t.code.coding) AS c1 WHERE c1.system = 'http://snomed.info/sct' AND c1.code = '271649006')
) AS r
GROUP BY 1, 2, 3, 4
ORDER BY 1 ASC NULLS LAST, 2 ASC NULLS LAST, 3 ASC NULLS LAST, 4 ASC NULLS LAST
```

```sql
-- average component value of observations with component code SNOMED 271649006 by month
SELECT
  r.date_month AS date_month,
  r.unit_system AS unit_system,
  r.unit_code AS unit_code,
  r.unit AS unit,
  AVG(r.value) AS average_component_value
FROM (
  SELECT DISTINCT
    t.id AS id,
    m1_part AS part,
    COALESCE(IF(LENGTH(t.effective.dateTime) >= 7, SUBSTR(t.effective.dateTime, 1, 7), NULL), IF(LENGTH(t.effective.period.start) >= 7, SUBSTR(t.effective.period.start, 1, 7), NULL), FORMAT_TIMESTAMP('%Y-%m', t.effective.instant, 'UTC')) AS date_month,
    IF(m1.value.quantity.comparator IS NULL, m1.value.quantity.value, NULL) AS value,
    m1.value.quantity.system AS unit_system,
    m1.value.quantity.code AS unit_code,
    m1.value.quantity.unit AS unit
  FROM `my-project.fhir_export.Observation` AS t
  CROSS JOIN UNNEST(t.component) AS m1 WITH OFFSET AS m1_part
  WHERE EXISTS (SELECT 1 FROM UNNEST(t.component) AS c1 WHERE EXISTS (SELECT 1 FROM UNNEST(c1.code.coding) AS c2 WHERE c2.system = 'http://snomed.info/sct' AND c2.code = '271649006'))
    AND EXISTS (SELECT 1 FROM UNNEST(m1.code.coding) AS c3 WHERE c3.system = 'http://snomed.info/sct' AND c3.code = '271649006')
) AS r
GROUP BY 1, 2, 3, 4
ORDER BY 1 ASC NULLS LAST, 2 ASC NULLS LAST, 3 ASC NULLS LAST, 4 ASC NULLS LAST
```

```sql
-- how many patients by ethnic category
SELECT
  g1.system AS ethnic_category_system,
  g1.code AS ethnic_category_code,
  COUNT(DISTINCT t.id) AS count
FROM `my-project.fhir_export.Patient` AS t
LEFT JOIN UNNEST(ARRAY(SELECT AS STRUCT c2.system, c2.code FROM UNNEST(t.Extension_UKCore_EthnicCategory) AS c1, UNNEST(c1.value.codeableConcept.coding) AS c2 WHERE c2.system IS NOT NULL OR c2.code IS NOT NULL)) AS g1
GROUP BY 1, 2
ORDER BY 1 ASC NULLS LAST, 2 ASC NULLS LAST
```

## Search parameter types

### Token

A token searches a `code`, a `Coding`, a `CodeableConcept`, an `Identifier` or a `ContactPoint`. Where the element
repeats the SQL goes through `UNNEST`.

```sql
-- Observation?code=http://snomed.info/sct|271649006
WHERE EXISTS (SELECT 1 FROM UNNEST(t.code.coding) AS c1 WHERE c1.system = 'http://snomed.info/sct' AND c1.code = '271649006')
```

- A value with no system matches the code in any system.
- `:not` matches records with no value as well. FHIR does the same.
- A `Quantity`, a `Range` or a `Reference` is not searched. FHIR does not search them for a token. No message says so.
- `:text` matches `text` and each `coding.display`. It folds case and ignores accents as a string search does.
- `:of-type` on an Identifier compares `identifier.type` and `identifier.value`.
- `:in`, `:not-in`, `:above` and `:below` need a terminology server. They give an error.
- A token value with a system on an element that has none, such as a `boolean`, gives an error. A value with no
  system works there.

### String

A string search starts with the value. It folds case with `LOWER` and ignores accents. The accents go by
`NORMALIZE(... , NFD)` with the combining marks removed.

```sql
-- Patient?family=smith
WHERE EXISTS (SELECT 1 FROM UNNEST(t.name) AS c1 WHERE STARTS_WITH(LOWER(REGEXP_REPLACE(NORMALIZE(c1.family, NFD), r'\pM', '')), LOWER(REGEXP_REPLACE(NORMALIZE('smith', NFD), r'\pM', ''))))
```

- `:exact` is equality on the stored text. Case and accents matter.
- `:contains` uses `STRPOS` on the folded text.
- `name`, `address` and similar parameters search every part of the element: `text`, `family`, `given` and so on.
- The `phonetic` parameter has no SQL. It needs a sounds-like match.

### Date

A stored date is a range from its precision. `1975` is the whole year. `2024-01-10` is the day. A value with a
time is an instant. A Period uses `start` and `end`. A Period with no end is open. A search is compared with the
stored range by the prefix rules of the specification.

- A search with no time is compared with the stored date as written. The time zone of the stored value is
  ignored.
- A search with a time is compared as an instant. R4 requires a time zone on a stored value with a time.
- `instant` columns and `meta.lastUpdated` are `TIMESTAMP`. A date-only search compares them by their UTC date. A
  note says so.
- All nine prefixes work: `eq`, `ne`, `gt`, `lt`, `ge`, `le`, `sa`, `eb` and `ap`. `ap` widens the range by a tenth
  of the distance to now.
- A Timing value is not searched. A warning says so.
- A `string`, an `Age` or a `Range` is not searched. FHIR does not search them for a date either. No message says so.

```sql
-- Patient?birthdate=gt1980
WHERE CASE LENGTH(t.birthDate) WHEN 4 THEN LAST_DAY(SAFE.PARSE_DATE('%Y', t.birthDate), YEAR) WHEN 7 THEN LAST_DAY(SAFE.PARSE_DATE('%Y-%m', t.birthDate), MONTH) ELSE SAFE.PARSE_DATE('%Y-%m-%d', SUBSTR(t.birthDate, 1, 10)) END >= DATE '1981-01-01'
```

### Number

A stored number is one point. Google stores a `decimal` as `FLOAT64`. A search number is a range. Its precision
comes from its digits.

- `100` covers [99.5, 100.5).
- `5.4` covers [5.35, 5.45).
- `1e2` covers [95, 105). That is what FHIR R4 gives for it. Hotsearch follows the core library here.
- `gt`, `lt`, `ge` and `le` compare with the value as written. `ap` is plus or minus 10 percent.
- A stored `Range` matches when its low and high values both lie in the search range.

```sql
-- RiskAssessment?probability=100
WHERE (EXISTS (SELECT 1 FROM UNNEST(t.prediction) AS c1 WHERE (c1.probability.decimal >= 99.5 AND c1.probability.decimal < 100.5)) OR EXISTS (SELECT 1 FROM UNNEST(t.prediction) AS c2 WHERE (c2.probability.`range`.low.value >= 99.5 AND c2.probability.`range`.high.value < 100.5)))
```

### Quantity

A quantity is a number with an optional system and unit. A value with a unit and no system matches `code` or
`unit`. A value with a system and a code matches both.

- A stored quantity has a comparator (`<`, `<=`, `>=`, `>`). The stored quantity is a one-sided range. The SQL
  compares each comparator by the rule of that range. A stored value with no comparator is one point.
- A stored `SampledData` is not searched. FHIR does not search it either. No message says so.

```sql
-- Observation?value-quantity=5||mg
WHERE ((CASE WHEN t.value.quantity.comparator IS NULL THEN t.value.quantity.value >= 4.5 AND t.value.quantity.value < 5.5 ELSE FALSE END AND (t.value.quantity.code = 'mg' OR t.value.quantity.unit = 'mg')))
```

### Reference

A relative reference is stored in a typed id field. A reference to a Patient is in `patientId`. An absolute URL
is stored in `reference`.

```sql
-- Observation?subject=Patient/1
WHERE t.subject.patientId = '1'
```

- A value with no type compares the typed id of each type that the element allows. A value with a type that the
  element does not allow has no SQL. It would match nothing.
- An absolute URL compares `reference` as it is written. A URL to the store's own base may be stored as a typed
  id. Such a record is not found. The SQL finds fewer records than FHIR here and never more.
- A reference with a version has no SQL.
- An `Attachment` is not searched. FHIR does not search it for a reference. No message says so.
- `:identifier` compares the reference's identifier. It works on every Reference. It finds a reference only when the
  reference says its type or has a typed id.
- A reference to any type (`Observation.focus`) has `resourceId` and no typed ids. A search by id or URL has no
  SQL. `:identifier` still works there. The table at the end lists these parameters.
- A canonical or a `uri` element is searched by URL. A canonical with no version also matches the stored versions
  (`url|1.0`).

### Uri

A uri search is equality.

- `:below` matches the value and every uri that continues it after a `/`. A value that ends with `/` matches the
  uris that start with it.
- `:above` matches a stored uri that the value is or continues after a `/`.
- Both work on path segments. `http://example.org/fhir` is not above `http://example.org/fhirx`.
- On a canonical such as `_profile`, `:below` also matches each stored version (a value followed by `|`). A value
  with a version and `:above` have no SQL.

```sql
-- ValueSet?url:below=http://example.org/fhir/ValueSet
WHERE (t.url = 'http://example.org/fhir/ValueSet' OR STARTS_WITH(t.url, CONCAT('http://example.org/fhir/ValueSet', '/')))
```

### Composite

Both parts must hold on the same element. The SQL puts them in one `EXISTS`.

```sql
-- Observation?code-value-quantity=http://snomed.info/sct|364075005$gt100
WHERE EXISTS (SELECT 1 FROM UNNEST(t.code.coding) AS c1 WHERE c1.system = 'http://snomed.info/sct' AND c1.code = '364075005') AND CASE WHEN t.value.quantity.comparator IS NULL THEN t.value.quantity.value > 100 WHEN t.value.quantity.comparator = '<' THEN t.value.quantity.value > 100 WHEN t.value.quantity.comparator = '<=' THEN t.value.quantity.value > 100 WHEN t.value.quantity.comparator = '>=' THEN t.value.quantity.value IS NOT NULL WHEN t.value.quantity.comparator = '>' THEN t.value.quantity.value IS NOT NULL ELSE FALSE END
```

- `Group?characteristic-value` with a coded value has no SQL. The path of the value includes a boolean path and
  that path refuses a code with a system. A boolean value such as `...$true` works. This is a known gap.
- The two composites of `MolecularSequence` that name `%resource` have no SQL. The table at the end lists them.

## Modifiers

| Modifier | SQL |
|---|---|
| `:missing=true` | `IS NULL`. For a repeating element on the row: `ARRAY_LENGTH(...) = 0`. For a repeating element below another: `NOT EXISTS (SELECT 1 FROM UNNEST(...) ...)`. |
| `:missing=false` | `IS NOT NULL`. For a repeating element on the row: `ARRAY_LENGTH(...) > 0`. For one below another: the same `EXISTS` without the `NOT`. |
| `:exact`, `:contains` | A string search as above. |
| `:text`, `:not`, `:of-type` | A token search as above. |
| `:above`, `:below` | A uri search as above. On a token they have no SQL. |
| `:in`, `:not-in` | No SQL. They need a terminology server. |
| `:identifier` | A reference search as above. |
| `:[type]` | The typed id of that type. |

`:missing` counts the types that FHIR searches for the parameter. A Timing column counts for a date. A `string`
for a date does not. That is the same rule as the search itself.

`:missing` on a reference that allows only some types, such as `patient` on an Observation, counts an absolute
URL to an allowed type as a value. It is not missing.

```sql
-- Observation?patient:missing=true
WHERE NOT (t.subject.patientId IS NOT NULL OR IFNULL(REGEXP_CONTAINS(t.subject.reference, r'/(?:Patient)/[^/?#]+(?:/_history/[^/?#]+)?(?:[?#].*)?$'), FALSE))
```

## Chaining and reverse chaining

A chain and a `_has` are each an uncorrelated semi-join. The column is tested with `IN` against a `SELECT` on the
other table. BigQuery refuses another table inside a correlated subquery. So the SQL is not an `EXISTS`.

```sql
-- Observation?subject:Patient.gender=female
WHERE t.subject.patientId IN (SELECT t2.id FROM `my-project.fhir_export.Patient` AS t2 WHERE t2.gender = 'female')
```

```sql
-- Patient?_has:Observation:patient:code=http://snomed.info/sct|364075005
WHERE t.id IN (SELECT t2.subject.patientId FROM `my-project.fhir_export.Observation` AS t2 WHERE t2.subject.patientId IS NOT NULL AND EXISTS (SELECT 1 FROM UNNEST(t2.code.coding) AS c1 WHERE c1.system = 'http://snomed.info/sct' AND c1.code = '364075005'))
```

- Two `_has` conditions stay two separate `IN` tests joined with `AND`. Each one may be met by a different
  referring resource. That is how FHIR reads them.
- A chain through a reference to any type, such as `focus`, has no SQL. The reference has no typed id.
- A chain or a `_has` through a parameter with no SQL gives the error of that parameter.

## _filter

A `_filter` is its tree in the `WHERE`. One condition is a test. `and` and `or` give `AND` and `OR` in brackets.
Each test is written by the writer of its parameter's type as a search with one value. The `_filter` page is
https://hl7.org/fhir/R4/search_filter.html.

| Type | Operators | Meaning |
|---|---|---|
| String | `sw`, `co` | The same as a search with no modifier and with `:contains`. |
| String | `eq`, `ne`, `ew` | Equal, not equal and ends with. Case and accents are folded as in a string search. |
| Token | `eq`, `ne` | Equal and not equal. Case is ignored. The resource id keeps its case. |
| Uri | `eq`, `ne` | Equal and not equal. `eq` is the uri search. `ne` is unequal text. |
| Date | `eq`, `ne` | The same precision and time zone. `Z` and `+00:00` are the same. |
| Date | `co`, `po` | The stored range contains the value's range. The ranges overlap. |
| Date | `gt`, `lt`, `ge`, `le`, `ap`, `sa`, `eb` | The same as the search prefixes. |
| Number, Quantity | `eq`, `ne`, `gt`, `lt`, `ge`, `le`, `ap`, `sa`, `eb` | The same as the search prefixes. |
| Reference | `re` | The same as a reference search. |
| Any but composite | `pr` | `pr true` is "has a value". `pr false` is "has none". It is `:missing`. |

The other pairs have no SQL. They are string `gt`, `lt`, `ge` and `le`. They are `co` on a token, a number or a
quantity and `po` on any type but date. They are `ss`, `sb`, `in` and `ni`, which need terminology. They are every
operator but `pr` on a composite. A pair with no SQL gives `not-in-sql`. The message names the operator and the
parameter. It never repeats a value. The core's warnings that a server may not support `_filter` are left out. The
SQL does not ask a server.

### Not

A record with no value for a test is not found by the test. In FHIR `not` is true when the test is false. So
`not (gender eq male)` finds a patient who has no gender. The SQL is `NOT IFNULL(..., FALSE)`. A bare `NOT` of `NULL`
would drop that patient.

```sql
-- Patient?_filter=not (gender eq male)
WHERE NOT IFNULL(LOWER(t.gender) = LOWER('male'), FALSE)
```

### ne

`ne` means "an item has an unequal value". It is not `not (... eq ...)`.

- A record with no value does not match `ne`. A patient with no gender does not match `gender ne male`. The patient
  does match `not (gender eq male)`.
- A token `ne` needs every part that it compares. A value with a system and a code needs both in the stored item.
  A coding with a code and no system does not match.
- In a CodeableConcept the item is a coding. A condition with the codings A and B matches `code ne A` because B
  differs.
- A string `ne` on a name or an address matches when any part differs. A part is the text, the family name or one of
  the given names and so on. So `name ne "Smith"` matches nearly every patient. It is nearly never what a person
  means. Use `not (name sw "Smith")` for a patient with no such name.

```sql
-- Patient?_filter=gender ne male
WHERE (t.gender IS NOT NULL AND NOT IFNULL(LOWER(t.gender) = LOWER('male'), FALSE))
```

```sql
-- Patient?_filter=not (gender ne male)
WHERE NOT IFNULL((t.gender IS NOT NULL AND NOT IFNULL(LOWER(t.gender) = LOWER('male'), FALSE)), FALSE)
```

```sql
-- Observation?_filter=code ne snomed|271649006
WHERE EXISTS (SELECT 1 FROM UNNEST(t.code.coding) AS c1 WHERE (c1.system IS NOT NULL AND c1.code IS NOT NULL AND NOT IFNULL(LOWER(c1.system) = LOWER('http://snomed.info/sct') AND LOWER(c1.code) = LOWER('271649006'), FALSE)))
```

```sql
-- Patient?_filter=name ne "Smith"
WHERE EXISTS (SELECT 1 FROM UNNEST(t.name) AS c1 WHERE (LOWER(REGEXP_REPLACE(NORMALIZE(c1.text, NFD), r'\pM', '')) <> LOWER(REGEXP_REPLACE(NORMALIZE('Smith', NFD), r'\pM', '')) OR LOWER(REGEXP_REPLACE(NORMALIZE(c1.family, NFD), r'\pM', '')) <> LOWER(REGEXP_REPLACE(NORMALIZE('Smith', NFD), r'\pM', '')) OR EXISTS (SELECT 1 FROM UNNEST(c1.given) AS c2 WHERE LOWER(REGEXP_REPLACE(NORMALIZE(c2, NFD), r'\pM', '')) <> LOWER(REGEXP_REPLACE(NORMALIZE('Smith', NFD), r'\pM', ''))) OR EXISTS (SELECT 1 FROM UNNEST(c1.prefix) AS c3 WHERE LOWER(REGEXP_REPLACE(NORMALIZE(c3, NFD), r'\pM', '')) <> LOWER(REGEXP_REPLACE(NORMALIZE('Smith', NFD), r'\pM', ''))) OR EXISTS (SELECT 1 FROM UNNEST(c1.suffix) AS c4 WHERE LOWER(REGEXP_REPLACE(NORMALIZE(c4, NFD), r'\pM', '')) <> LOWER(REGEXP_REPLACE(NORMALIZE('Smith', NFD), r'\pM', '')))))
```

### Strings, tokens and uris

```sql
-- Patient?_filter=family sw "smi"
WHERE EXISTS (SELECT 1 FROM UNNEST(t.name) AS c1 WHERE STARTS_WITH(LOWER(REGEXP_REPLACE(NORMALIZE(c1.family, NFD), r'\pM', '')), LOWER(REGEXP_REPLACE(NORMALIZE('smi', NFD), r'\pM', ''))))
```

```sql
-- Patient?_filter=name co "mit"
WHERE EXISTS (SELECT 1 FROM UNNEST(t.name) AS c1 WHERE (STRPOS(LOWER(REGEXP_REPLACE(NORMALIZE(c1.text, NFD), r'\pM', '')), LOWER(REGEXP_REPLACE(NORMALIZE('mit', NFD), r'\pM', ''))) > 0 OR STRPOS(LOWER(REGEXP_REPLACE(NORMALIZE(c1.family, NFD), r'\pM', '')), LOWER(REGEXP_REPLACE(NORMALIZE('mit', NFD), r'\pM', ''))) > 0 OR EXISTS (SELECT 1 FROM UNNEST(c1.given) AS c2 WHERE STRPOS(LOWER(REGEXP_REPLACE(NORMALIZE(c2, NFD), r'\pM', '')), LOWER(REGEXP_REPLACE(NORMALIZE('mit', NFD), r'\pM', ''))) > 0) OR EXISTS (SELECT 1 FROM UNNEST(c1.prefix) AS c3 WHERE STRPOS(LOWER(REGEXP_REPLACE(NORMALIZE(c3, NFD), r'\pM', '')), LOWER(REGEXP_REPLACE(NORMALIZE('mit', NFD), r'\pM', ''))) > 0) OR EXISTS (SELECT 1 FROM UNNEST(c1.suffix) AS c4 WHERE STRPOS(LOWER(REGEXP_REPLACE(NORMALIZE(c4, NFD), r'\pM', '')), LOWER(REGEXP_REPLACE(NORMALIZE('mit', NFD), r'\pM', ''))) > 0)))
```

```sql
-- Patient?_filter=family eq "Smith"
WHERE EXISTS (SELECT 1 FROM UNNEST(t.name) AS c1 WHERE LOWER(REGEXP_REPLACE(NORMALIZE(c1.family, NFD), r'\pM', '')) = LOWER(REGEXP_REPLACE(NORMALIZE('Smith', NFD), r'\pM', '')))
```

```sql
-- Patient?_filter=family ne "Smith"
WHERE EXISTS (SELECT 1 FROM UNNEST(t.name) AS c1 WHERE LOWER(REGEXP_REPLACE(NORMALIZE(c1.family, NFD), r'\pM', '')) <> LOWER(REGEXP_REPLACE(NORMALIZE('Smith', NFD), r'\pM', '')))
```

```sql
-- Patient?_filter=family ew "son"
WHERE EXISTS (SELECT 1 FROM UNNEST(t.name) AS c1 WHERE ENDS_WITH(LOWER(REGEXP_REPLACE(NORMALIZE(c1.family, NFD), r'\pM', '')), LOWER(REGEXP_REPLACE(NORMALIZE('son', NFD), r'\pM', ''))))
```

```sql
-- Patient?_filter=gender eq male
WHERE LOWER(t.gender) = LOWER('male')
```

```sql
-- Observation?_filter=code eq snomed|271649006
WHERE EXISTS (SELECT 1 FROM UNNEST(t.code.coding) AS c1 WHERE LOWER(c1.system) = LOWER('http://snomed.info/sct') AND LOWER(c1.code) = LOWER('271649006'))
```

```sql
-- ValueSet?_filter=url eq "http://example.org/fhir/ValueSet/a"
WHERE t.url = 'http://example.org/fhir/ValueSet/a'
```

```sql
-- ValueSet?_filter=url ne "http://example.org/fhir/ValueSet/a"
WHERE t.url <> 'http://example.org/fhir/ValueSet/a'
```

- A token `eq` or `ne` ignores case. The resource id is the exception.
- The systems `loinc`, `snomed`, `rxnorm` and `ucum` stand for their URLs.

### Dates

- A date `eq` needs the same precision and the same time zone. `1975-02` does not match `1975-02-10`.
- A TIMESTAMP column is compared at the precision of the value in UTC. A note says so.
- A Period or a Timing alone is left out of `eq` and `ne` with a warning. A Period is a range. A search finds fewer
  records.
- `ne` is `eq` negated on an item that has a value.
- `co` is a stored range that contains the value's range. It is compared to the microsecond. A stored time is its own
  range and not its whole day. An open end of a Period is open. A date-only `co` value is read as a UTC day and
  compared to the microsecond. That is an exception to the rule for a date-only search above (R219).
- `po` is an overlap of the two ranges.
- A TIMESTAMP is one point. It is left out of `co`.

```sql
-- Patient?_filter=birthdate eq 1975-02
WHERE t.birthDate = '1975-02'
```

```sql
-- Patient?_filter=birthdate ne 1975-02
WHERE t.birthDate <> '1975-02'
```

```sql
-- Encounter?_filter=date co 2024-01-10
WHERE ((CASE LENGTH(t.period.start) WHEN 4 THEN TIMESTAMP(SAFE.PARSE_DATE('%Y', t.period.start), 'UTC') WHEN 7 THEN TIMESTAMP(SAFE.PARSE_DATE('%Y-%m', t.period.start), 'UTC') WHEN 10 THEN TIMESTAMP(SAFE.PARSE_DATE('%Y-%m-%d', SUBSTR(t.period.start, 1, 10)), 'UTC') ELSE SAFE.PARSE_TIMESTAMP('%Y-%m-%dT%H:%M:%E*S%Ez', REPLACE(t.period.start, 'Z', '+00:00')) END < TIMESTAMP '2024-01-10 00:00:00.000001+00:00' OR (t.period.start IS NULL AND t.period.`end` IS NOT NULL)) AND (CASE LENGTH(t.period.`end`) WHEN 4 THEN TIMESTAMP_ADD(TIMESTAMP(LAST_DAY(SAFE.PARSE_DATE('%Y', t.period.`end`), YEAR), 'UTC'), INTERVAL 86399999999 MICROSECOND) WHEN 7 THEN TIMESTAMP_ADD(TIMESTAMP(LAST_DAY(SAFE.PARSE_DATE('%Y-%m', t.period.`end`), MONTH), 'UTC'), INTERVAL 86399999999 MICROSECOND) WHEN 10 THEN TIMESTAMP_ADD(TIMESTAMP(SAFE.PARSE_DATE('%Y-%m-%d', SUBSTR(t.period.`end`, 1, 10)), 'UTC'), INTERVAL 86399999999 MICROSECOND) ELSE TIMESTAMP_ADD(SAFE.PARSE_TIMESTAMP('%Y-%m-%dT%H:%M:%E*S%Ez', REPLACE(t.period.`end`, 'Z', '+00:00')), INTERVAL (CAST(POW(10, 6 - LEAST(IFNULL(LENGTH(REGEXP_EXTRACT(t.period.`end`, r'\.([0-9]+)')), 0), 6)) AS INT64) - 1) MICROSECOND) END >= TIMESTAMP '2024-01-10 23:59:59.999999+00:00' OR (t.period.`end` IS NULL AND t.period.start IS NOT NULL)))
```

```sql
-- Encounter?_filter=date po 2024-01
WHERE ((CASE LENGTH(t.period.start) WHEN 4 THEN SAFE.PARSE_DATE('%Y', t.period.start) WHEN 7 THEN SAFE.PARSE_DATE('%Y-%m', t.period.start) ELSE SAFE.PARSE_DATE('%Y-%m-%d', SUBSTR(t.period.start, 1, 10)) END < DATE '2024-02-01' OR (t.period.start IS NULL AND t.period.`end` IS NOT NULL)) AND (CASE LENGTH(t.period.`end`) WHEN 4 THEN LAST_DAY(SAFE.PARSE_DATE('%Y', t.period.`end`), YEAR) WHEN 7 THEN LAST_DAY(SAFE.PARSE_DATE('%Y-%m', t.period.`end`), MONTH) ELSE SAFE.PARSE_DATE('%Y-%m-%d', SUBSTR(t.period.`end`, 1, 10)) END >= DATE '2024-01-01' OR (t.period.`end` IS NULL AND t.period.start IS NOT NULL)))
```

```sql
-- Patient?_filter=birthdate gt 1980
WHERE CASE LENGTH(t.birthDate) WHEN 4 THEN LAST_DAY(SAFE.PARSE_DATE('%Y', t.birthDate), YEAR) WHEN 7 THEN LAST_DAY(SAFE.PARSE_DATE('%Y-%m', t.birthDate), MONTH) ELSE SAFE.PARSE_DATE('%Y-%m-%d', SUBSTR(t.birthDate, 1, 10)) END >= DATE '1981-01-01'
```

```sql
-- Patient?_filter=birthdate sa 2000-01
WHERE CASE LENGTH(t.birthDate) WHEN 4 THEN SAFE.PARSE_DATE('%Y', t.birthDate) WHEN 7 THEN SAFE.PARSE_DATE('%Y-%m', t.birthDate) ELSE SAFE.PARSE_DATE('%Y-%m-%d', SUBSTR(t.birthDate, 1, 10)) END >= DATE '2000-02-01'
```

```sql
-- Patient?_filter=_lastUpdated eq 2024-01-10T09:00:00Z
WHERE (t.meta.lastUpdated >= TIMESTAMP '2024-01-10 09:00:00+00:00' AND t.meta.lastUpdated < TIMESTAMP '2024-01-10 09:00:01+00:00')
```

### Numbers, quantities, references and presence

```sql
-- RiskAssessment?_filter=probability le 0.5
WHERE (EXISTS (SELECT 1 FROM UNNEST(t.prediction) AS c1 WHERE c1.probability.decimal <= 0.5) OR EXISTS (SELECT 1 FROM UNNEST(t.prediction) AS c2 WHERE (c2.probability.`range`.low.value <= 0.5 OR (c2.probability.`range`.low.value IS NULL AND c2.probability.`range`.high.value IS NOT NULL))))
```

```sql
-- Observation?_filter=value-quantity gt 90
WHERE (CASE WHEN t.value.quantity.comparator IS NULL THEN t.value.quantity.value > 90 WHEN t.value.quantity.comparator = '<' THEN t.value.quantity.value > 90 WHEN t.value.quantity.comparator = '<=' THEN t.value.quantity.value > 90 WHEN t.value.quantity.comparator = '>=' THEN t.value.quantity.value IS NOT NULL WHEN t.value.quantity.comparator = '>' THEN t.value.quantity.value IS NOT NULL ELSE FALSE END)
```

```sql
-- Observation?_filter=subject re Patient/1
WHERE t.subject.patientId = '1'
```

```sql
-- Patient?_filter=birthdate pr true
WHERE t.birthDate IS NOT NULL
```

```sql
-- Patient?_filter=gender pr false
WHERE t.gender IS NULL
```

### Under an odd number of nots

A test can leave a path out and give a warning. A date `eq` on `Observation.effective[x]` leaves out the Period. That
finds fewer records. Under `not` it would find more. Under an odd number of `not`s every test that would give a
warning is an error with the code `not-in-sql`. This holds for a left-out path and for an assumed extension name. A
note is allowed. Under an even number the warning stays a warning.

For example `Observation?_filter=not (date eq 2024-01-10)` has no SQL. The same test without the `not` has SQL and a
warning.

### Brackets

`and` and `or` have no order of their own. A run of them is read from left to right. Put in brackets to group.

```sql
-- Patient?_filter=gender eq female and (family sw "Smith" or birthdate gt 1980)
WHERE (LOWER(t.gender) = LOWER('female') AND (EXISTS (SELECT 1 FROM UNNEST(t.name) AS c1 WHERE STARTS_WITH(LOWER(REGEXP_REPLACE(NORMALIZE(c1.family, NFD), r'\pM', '')), LOWER(REGEXP_REPLACE(NORMALIZE('Smith', NFD), r'\pM', '')))) OR CASE LENGTH(t.birthDate) WHEN 4 THEN LAST_DAY(SAFE.PARSE_DATE('%Y', t.birthDate), YEAR) WHEN 7 THEN LAST_DAY(SAFE.PARSE_DATE('%Y-%m', t.birthDate), MONTH) ELSE SAFE.PARSE_DATE('%Y-%m-%d', SUBSTR(t.birthDate, 1, 10)) END >= DATE '1981-01-01'))
```

### Chains

A chain in `_filter` is a semi-join as in a search chain. A bracket after a chain step holds on the same target
record as the rest of the chain.

```sql
-- Observation?_filter=subject.name co "pet"
WHERE (t.subject.patientId IN (SELECT t2.id FROM `my-project.fhir_export.Patient` AS t2 WHERE EXISTS (SELECT 1 FROM UNNEST(t2.name) AS c1 WHERE (STRPOS(LOWER(REGEXP_REPLACE(NORMALIZE(c1.text, NFD), r'\pM', '')), LOWER(REGEXP_REPLACE(NORMALIZE('pet', NFD), r'\pM', ''))) > 0 OR STRPOS(LOWER(REGEXP_REPLACE(NORMALIZE(c1.family, NFD), r'\pM', '')), LOWER(REGEXP_REPLACE(NORMALIZE('pet', NFD), r'\pM', ''))) > 0 OR EXISTS (SELECT 1 FROM UNNEST(c1.given) AS c2 WHERE STRPOS(LOWER(REGEXP_REPLACE(NORMALIZE(c2, NFD), r'\pM', '')), LOWER(REGEXP_REPLACE(NORMALIZE('pet', NFD), r'\pM', ''))) > 0) OR EXISTS (SELECT 1 FROM UNNEST(c1.prefix) AS c3 WHERE STRPOS(LOWER(REGEXP_REPLACE(NORMALIZE(c3, NFD), r'\pM', '')), LOWER(REGEXP_REPLACE(NORMALIZE('pet', NFD), r'\pM', ''))) > 0) OR EXISTS (SELECT 1 FROM UNNEST(c1.suffix) AS c4 WHERE STRPOS(LOWER(REGEXP_REPLACE(NORMALIZE(c4, NFD), r'\pM', '')), LOWER(REGEXP_REPLACE(NORMALIZE('pet', NFD), r'\pM', ''))) > 0)))) OR t.subject.locationId IN (SELECT t3.id FROM `my-project.fhir_export.Location` AS t3 WHERE (STRPOS(LOWER(REGEXP_REPLACE(NORMALIZE(t3.name, NFD), r'\pM', '')), LOWER(REGEXP_REPLACE(NORMALIZE('pet', NFD), r'\pM', ''))) > 0 OR EXISTS (SELECT 1 FROM UNNEST(t3.alias) AS c5 WHERE STRPOS(LOWER(REGEXP_REPLACE(NORMALIZE(c5, NFD), r'\pM', '')), LOWER(REGEXP_REPLACE(NORMALIZE('pet', NFD), r'\pM', ''))) > 0))))
```

```sql
-- Observation?_filter=subject[gender eq female].name sw "Jones"
WHERE t.subject.patientId IN (SELECT t2.id FROM `my-project.fhir_export.Patient` AS t2 WHERE (LOWER(t2.gender) = LOWER('female') AND EXISTS (SELECT 1 FROM UNNEST(t2.name) AS c1 WHERE (STARTS_WITH(LOWER(REGEXP_REPLACE(NORMALIZE(c1.text, NFD), r'\pM', '')), LOWER(REGEXP_REPLACE(NORMALIZE('Jones', NFD), r'\pM', ''))) OR STARTS_WITH(LOWER(REGEXP_REPLACE(NORMALIZE(c1.family, NFD), r'\pM', '')), LOWER(REGEXP_REPLACE(NORMALIZE('Jones', NFD), r'\pM', ''))) OR EXISTS (SELECT 1 FROM UNNEST(c1.given) AS c2 WHERE STARTS_WITH(LOWER(REGEXP_REPLACE(NORMALIZE(c2, NFD), r'\pM', '')), LOWER(REGEXP_REPLACE(NORMALIZE('Jones', NFD), r'\pM', '')))) OR EXISTS (SELECT 1 FROM UNNEST(c1.prefix) AS c3 WHERE STARTS_WITH(LOWER(REGEXP_REPLACE(NORMALIZE(c3, NFD), r'\pM', '')), LOWER(REGEXP_REPLACE(NORMALIZE('Jones', NFD), r'\pM', '')))) OR EXISTS (SELECT 1 FROM UNNEST(c1.suffix) AS c4 WHERE STARTS_WITH(LOWER(REGEXP_REPLACE(NORMALIZE(c4, NFD), r'\pM', '')), LOWER(REGEXP_REPLACE(NORMALIZE('Jones', NFD), r'\pM', ''))))))))
```

### Filter-only names

The R4 page has names that are not search parameters. Each tests its bracket and the name after it on one element.
`relatesTo[code eq replaces].target re DocumentReference/1` does not find a document whose `replaces` points elsewhere
while another `relatesTo` points at 1.

| Name | Resource | SQL |
|---|---|---|
| `relatesTo` | DocumentReference | Yes. |
| `characteristic` | Group | Yes. |
| `related` | Observation | No. Its children have no parameter. |
| `event`, `item`, `item-event` | ServiceRequest | No. Their children share no element. |

STU3 and R5 have none of these names.

```sql
-- DocumentReference?_filter=relatesTo[code eq replaces].target re DocumentReference/1
WHERE EXISTS (SELECT 1 FROM UNNEST(t.relatesTo) AS c1 WHERE LOWER(c1.code) = LOWER('replaces') AND c1.target.documentReferenceId = '1')
```

```sql
-- Group?_filter=characteristic[code eq snomed|263495000].value eq true
WHERE EXISTS (SELECT 1 FROM UNNEST(t.characteristic) AS c1 WHERE EXISTS (SELECT 1 FROM UNNEST(c1.code.coding) AS c2 WHERE LOWER(c2.system) = LOWER('http://snomed.info/sct') AND LOWER(c2.code) = LOWER('263495000')) AND (EXISTS (SELECT 1 FROM UNNEST(c1.value.codeableConcept.coding) AS c3 WHERE LOWER(c3.code) = LOWER('true')) OR c1.value.boolean = TRUE))
```

### English

A sentence with `or` between parameters gives a `_filter`. The SQL for the three sentences below is the SQL of the
tests joined with `OR`.

```sql
-- patients with gender male or born after 1980
WHERE (LOWER(t.gender) = LOWER('male') OR CASE LENGTH(t.birthDate) WHEN 4 THEN LAST_DAY(SAFE.PARSE_DATE('%Y', t.birthDate), YEAR) WHEN 7 THEN LAST_DAY(SAFE.PARSE_DATE('%Y-%m', t.birthDate), MONTH) ELSE SAFE.PARSE_DATE('%Y-%m-%d', SUBSTR(t.birthDate, 1, 10)) END >= DATE '1981-01-01')
```

```sql
-- patients named Smith or with gender male
WHERE (EXISTS (SELECT 1 FROM UNNEST(t.name) AS c1 WHERE (STARTS_WITH(LOWER(REGEXP_REPLACE(NORMALIZE(c1.text, NFD), r'\pM', '')), LOWER(REGEXP_REPLACE(NORMALIZE('Smith', NFD), r'\pM', ''))) OR STARTS_WITH(LOWER(REGEXP_REPLACE(NORMALIZE(c1.family, NFD), r'\pM', '')), LOWER(REGEXP_REPLACE(NORMALIZE('Smith', NFD), r'\pM', ''))) OR EXISTS (SELECT 1 FROM UNNEST(c1.given) AS c2 WHERE STARTS_WITH(LOWER(REGEXP_REPLACE(NORMALIZE(c2, NFD), r'\pM', '')), LOWER(REGEXP_REPLACE(NORMALIZE('Smith', NFD), r'\pM', '')))) OR EXISTS (SELECT 1 FROM UNNEST(c1.prefix) AS c3 WHERE STARTS_WITH(LOWER(REGEXP_REPLACE(NORMALIZE(c3, NFD), r'\pM', '')), LOWER(REGEXP_REPLACE(NORMALIZE('Smith', NFD), r'\pM', '')))) OR EXISTS (SELECT 1 FROM UNNEST(c1.suffix) AS c4 WHERE STARTS_WITH(LOWER(REGEXP_REPLACE(NORMALIZE(c4, NFD), r'\pM', '')), LOWER(REGEXP_REPLACE(NORMALIZE('Smith', NFD), r'\pM', '')))))) OR LOWER(t.gender) = LOWER('male'))
```

```sql
-- patients without a gender or named Smith
WHERE (t.gender IS NULL OR EXISTS (SELECT 1 FROM UNNEST(t.name) AS c1 WHERE (STARTS_WITH(LOWER(REGEXP_REPLACE(NORMALIZE(c1.text, NFD), r'\pM', '')), LOWER(REGEXP_REPLACE(NORMALIZE('Smith', NFD), r'\pM', ''))) OR STARTS_WITH(LOWER(REGEXP_REPLACE(NORMALIZE(c1.family, NFD), r'\pM', '')), LOWER(REGEXP_REPLACE(NORMALIZE('Smith', NFD), r'\pM', ''))) OR EXISTS (SELECT 1 FROM UNNEST(c1.given) AS c2 WHERE STARTS_WITH(LOWER(REGEXP_REPLACE(NORMALIZE(c2, NFD), r'\pM', '')), LOWER(REGEXP_REPLACE(NORMALIZE('Smith', NFD), r'\pM', '')))) OR EXISTS (SELECT 1 FROM UNNEST(c1.prefix) AS c3 WHERE STARTS_WITH(LOWER(REGEXP_REPLACE(NORMALIZE(c3, NFD), r'\pM', '')), LOWER(REGEXP_REPLACE(NORMALIZE('Smith', NFD), r'\pM', '')))) OR EXISTS (SELECT 1 FROM UNNEST(c1.suffix) AS c4 WHERE STARTS_WITH(LOWER(REGEXP_REPLACE(NORMALIZE(c4, NFD), r'\pM', '')), LOWER(REGEXP_REPLACE(NORMALIZE('Smith', NFD), r'\pM', '')))))))
```

## Compartments

`Patient/1/Observation` gives the compartment's parameters for the type joined with `OR`.

```sql
-- Patient/1/Observation
WHERE (t.subject.patientId = '1' OR EXISTS (SELECT 1 FROM UNNEST(t.performer) AS c1 WHERE c1.patientId = '1'))
```

A search of every type in a compartment (`Patient/1/*`) has no SQL.

## Common parameters

| Parameter | SQL |
|---|---|
| `_id` | `t.id = '1'` |
| `_lastUpdated` | `t.meta.lastUpdated` as a `TIMESTAMP`. A date-only value compares by its UTC date. |
| `_tag`, `_security` | A token search on `meta.tag` and `meta.security`. |
| `_profile` | A canonical search on `meta.profile`. |
| `_source` | `t.meta.source = '...'`. |
| `_filter` | A tree of tests. See the `_filter` section. |
| `_content`, `_text`, `_list`, `_query` | No SQL. See the table below. |

## Streaming

With the stream option every table is read as the view that Google's stream keeps. The view holds the current version
of each resource. The view of a type is the type followed by `View`, such as `PatientView`. Chains, `_has`,
compartments and breakdowns read views too.

```text
# Patient?gender=male with the stream option
SELECT t.*
FROM `my-project.fhir_export.PatientView` AS t
WHERE t.gender = 'male'
```

- The view leaves out a resource whose latest version is a delete. The SQL adds no condition for it.
- Google adds one tag to every version. It has no system. Its code is `CREATE`, `UPDATE` or `DELETE`. In stream mode
  a `_tag` search, `_tag:missing`, a sort and a group by `_tag` skip these tags. A tag of the user with no system and
  one of those codes is skipped too.
- Google's view leaves out an id whose latest version has any tag with the code `DELETE`, whatever its system. A live
  resource with a user tag whose code is `DELETE` is left out by Google's view. Stream mode does not find it.
- A column list for a stream lists the views.

## STU3 and R5

STU3, R4 and R5 each have a layout of their own. It comes from the same generator. It is checked against a real
export of each version. `--fhir stu3|r4|r5` on the command line and the version of the translator pick it. The rules
of this page are R4's. Here is what differs.

- R5 has the type `integer64`. Its column is `INT64`. R4 and STU3 have no such type.
- An R5 `CodeableReference` is a struct of `concept` and `reference`. A token search reads the `concept` such as
  `MedicationRequest?code=http://snomed.info/sct|387517004`. A search with `:identifier` reads
  `reference.identifier`. A search by id or URL through `reference` has no SQL. The `reference` has `resourceId` and
  no typed ids. It is a Reference to any type. See the lists below.
- STU3 Money is searched as a Quantity. It has the fields of one. R5 Money has a `value` and a `currency`. Its search
  takes the currency system `urn:iso:std:iso:4217` only.
- A STU3 reference has no `type` column. A search that needs it has no SQL.
- STU3 has no column for a resource held in an element. `Parameters.parameter.resource` is one.
- R5 modifiers and a parameter that only R5 has give no SQL. They are `:code-text` and `:text-advanced`. On a reference
  they are `:above` and `:below`. The parameter is `_in`. Each is a `not-in-sql` error.
- `_include` with `:iterate` has no SQL in any version.
- The filter-only names of `_filter` (`relatesTo`, `characteristic` and the others) are R4's. STU3 and R5 give
  `not-in-sql` for them.
- Every other rule is the same. The sections above show R4. Table names and columns follow the version.

```text
# MedicationRequest?code=http://snomed.info/sct|387517004 in R5
SELECT t.*
FROM `my-project.fhir_export.MedicationRequest` AS t
WHERE EXISTS (SELECT 1 FROM UNNEST(t.medication.concept.coding) AS c1 WHERE c1.system = 'http://snomed.info/sct' AND c1.code = '387517004')
```

```text
# Account?balance=gt100 in STU3
SELECT t.*
FROM `my-project.fhir_export.Account` AS t
WHERE CASE WHEN t.balance.comparator IS NULL THEN t.balance.value > 100 WHEN t.balance.comparator = '<' THEN t.balance.value > 100 WHEN t.balance.comparator = '<=' THEN t.balance.value > 100 WHEN t.balance.comparator = '>=' THEN t.balance.value IS NOT NULL WHEN t.balance.comparator = '>' THEN t.balance.value IS NOT NULL ELSE FALSE END
```

The lists of parameters with no SQL for STU3 and R5 are at the end of this page. The check tool sends SQL for a version
to BigQuery with `dry-run --fhir stu3|r4|r5`. The files `stu3-queries.txt` and `r5-queries.txt` hold queries for each.

## Where Google's FHIR search differs

The SQL finds what R4 says a search finds. The search of a Google FHIR store does not always do the same. The check
tool runs a search on a store and the readable SQL on its export and compares the ids. The parameterized SQL is
only checked as a dry run. These are the differences found.
Each one is a fact about Google's search. Where the SQL follows a design choice, the item says so.

1. **Date prefixes.** Google supports `eq`, `ne`, `lt`, `le`, `gt` and `ge` on a date. It rejects `sa`, `eb` and `ap`
   with an error. The SQL writes all nine prefixes.
2. **Quantity `ap`.** Google rejects `Observation?value-quantity=ap72` as an invalid number. The SQL writes it.
3. **`_summary=count`.** Google rejects it. A search with `_total=accurate` and `_count=1` gives the same total.
   The SQL gives the count.
4. **Compartment search.** Google has no search by path such as `Patient/uk-pat-1/Observation`. It answers 404.
   The check tool searches once for each parameter that puts the type in the compartment. For Observation that is
   `subject` and `performer`. It joins the ids. The SQL writes the compartment as those
   conditions joined with OR.
5. **Time zones.** Google compares a date with a stored date-time in UTC. `Observation?date=2024-01-10` does not
   find a value stored as `2024-01-10T23:30:00-05:00`. `date=2024-01-11` does. The SQL compares a search with no
   time against the stored date as written. It finds that value for `2024-01-10`. This is a design choice. See
   the Date section.
6. **`eq` on a Period.** Google finds a Period that overlaps the search range. `Encounter?date=2024-01` finds an
   encounter from `2024-01-28` to `2024-02-03`. R4 says the range of the search must contain the stored range. The
   SQL follows R4 and does not find it. This is a design choice.
7. **`ne` on a missing value.** Google's `Observation?value-quantity=ne72` also finds an observation with no
   `valueQuantity`. The SQL does not find it. A record with no value is not a value other than 72.
8. **Sort and `_count`.** Google puts records with no value first going up. The SQL puts them last in both
   directions. This is a design choice. Google sorts a date-only value as the start of its day. The SQL sorts
   going down by the end of the range. The two can disagree on the order of values on the same day. Google's
   `_count` is the size of a page. The SQL makes `_count` a `LIMIT`. This is a design choice.

## Parameters with no SQL

Each parameter of each R4 resource type is tested with one sample value. A token is `http://snomed.info/sct|271649006`
or a plain code where the element has no system. A date is `2024-01-01`. A number is `5`. A quantity is `5||mg`. A
reference is `Patient/1`. A string is `smith`. A uri is `http://example.org`. A composite joins the samples of its
parts with `$`. The parameters below have no SQL for their sample. None has SQL for another value.

In the tables a row `*.name` stands for the parameter `name` of every resource type that has it.

### Parameters that are not a condition on a column

| Parameter | Reason |
|---|---|
| `*._content` | It needs a search of the text of the whole resource. |
| `*._filter` | Its value is a tree of tests. The sample is not one. See the `_filter` section above. |
| `*._has` | A reverse chain is written as a step before a parameter. See the section above. It has no form of its own. |
| `*._list` | Search the List resource for its entries instead. |
| `*._query` | Only the server knows what a named query does. |
| `*._text` | It needs a search of the text of the narrative. |
| `*._type` | `_type` sets the table. It is not a condition. |

### A reference to any type

Google keeps such a reference in `resourceId`. How it fills that field is not known. A search by id or URL has no
SQL. `:identifier` works.

| Parameter | Expression |
|---|---|
| `Appointment.supporting-info` | `Appointment.supportingInformation` |
| `AuditEvent.entity` | `AuditEvent.entity.what` |
| `Basic.subject` | `Basic.subject` |
| `ClinicalImpression.supporting-info` | `ClinicalImpression.supportingInfo` |
| `Communication.based-on` | `Communication.basedOn` |
| `Communication.part-of` | `Communication.partOf` |
| `CommunicationRequest.based-on` | `CommunicationRequest.basedOn` |
| `Composition.entry` | `Composition.section.entry` |
| `Composition.subject` | `Composition.subject` |
| `Condition.evidence-detail` | `Condition.evidence.detail` |
| `Consent.data` | `Consent.provision.data.reference` |
| `Contract.subject` | `Contract.subject` |
| `DetectedIssue.implicated` | `DetectedIssue.implicated` |
| `DeviceRequest.based-on` | `DeviceRequest.basedOn` |
| `DeviceRequest.prior-request` | `DeviceRequest.priorRequest` |
| `DocumentManifest.item` | `DocumentManifest.content` |
| `DocumentManifest.related-ref` | `DocumentManifest.related.ref` |
| `DocumentReference.related` | `DocumentReference.context.related` |
| `ImmunizationRecommendation.information` | `ImmunizationRecommendation.recommendation.supportingPatientInformation` |
| `ImplementationGuide.resource` | `ImplementationGuide.definition.resource.reference` |
| `Linkage.item` | `Linkage.item.resource` |
| `Linkage.source` | `Linkage.item.resource` |
| `List.item` | `List.entry.item` |
| `MeasureReport.evaluated-resource` | `MeasureReport.evaluatedResource` |
| `MessageHeader.focus` | `MessageHeader.focus` |
| `Observation.focus` | `Observation.focus` |
| `PaymentNotice.request` | `PaymentNotice.request` |
| `PaymentNotice.response` | `PaymentNotice.response` |
| `Provenance.entity` | `Provenance.entity.what` |
| `Provenance.target` | `Provenance.target` |
| `QuestionnaireResponse.subject` | `QuestionnaireResponse.subject` |
| `Task.based-on` | `Task.basedOn` |
| `Task.focus` | `Task.focus` |
| `Task.subject` | `Task.for` |
| `VerificationResult.target` | `VerificationResult.target` |

### A `patient` parameter whose expression has no column

The expression is a `where(resolve() is Patient)` on a reference to any type. The table has no typed id to test.

| Parameter | Expression |
|---|---|
| `AuditEvent.patient` | `AuditEvent.agent.who.where(resolve() is Patient) \| AuditEvent.entity.what.where(resolve() is Patient)` |
| `Basic.patient` | `Basic.subject.where(resolve() is Patient)` |
| `Composition.patient` | `Composition.subject.where(resolve() is Patient)` |
| `Contract.patient` | `Contract.subject.where(resolve() is Patient)` |
| `Provenance.patient` | `Provenance.target.where(resolve() is Patient)` |
| `QuestionnaireResponse.patient` | `QuestionnaireResponse.subject.where(resolve() is Patient)` |
| `Task.patient` | `Task.for.where(resolve() is Patient)` |

### A sounds-like match

The `phonetic` parameter needs a sounds-like match. BigQuery has `SOUNDEX`. It does not give the match that the
specification asks for. The parameter has no SQL.

| Parameter | Expression |
|---|---|
| `InsurancePlan.phonetic` | `InsurancePlan.name` |
| `Organization.phonetic` | `Organization.name` |
| `Patient.phonetic` | `Patient.name` |
| `Person.phonetic` | `Person.name` |
| `Practitioner.phonetic` | `Practitioner.name` |
| `RelatedPerson.phonetic` | `RelatedPerson.name` |

### Other parameters

| Parameter | Reason |
|---|---|
| `Bundle.composition` | Google's tables have no column for `Bundle.entry[0].resource`. |
| `Bundle.message` | Google's tables have no column for `Bundle.entry[0].resource`. |
| `DocumentReference.relationship` | R4's published definition swaps the expressions of its two parts. |
| `InsurancePlan.name` | R4 gives the parameter no expression. It has no column to read. |
| `Location.near` | A distance search needs geography functions. It has no SQL. |
| `MolecularSequence.chromosome-variant-coordinate` | Google's tables have no column for `%resource.referenceSeq.chromosome`. |
| `MolecularSequence.referenceseqid-variant-coordinate` | Google's tables have no column for `%resource.referenceSeq.referenceSeqId`. |
| `Patient.deceased` | The expression `Patient.deceased.exists() and Patient.deceased != false` has no column condition. |

## STU3 parameters with no SQL

Each parameter of each STU3 resource type is tested with the samples of the R4 list above. The parameters
below have no SQL for their sample.

### Parameters that are not a condition on a column

| Parameter | Reason |
|---|---|
| `*._content` | It needs a search of the text of the whole resource. |
| `*._filter` | Its value is a tree of tests. The sample is not one. See the `_filter` section above. |
| `*._has` | A reverse chain is written as a step before a parameter. See the section above. It has no form of its own. |
| `*._list` | Search the List resource for its entries instead. |
| `*._query` | Only the server knows what a named query does. |
| `*._text` | It needs a search of the text of the narrative. |
| `*._type` | `_type` sets the table. It is not a condition. |

### A reference to any type

| Parameter | Expression |
|---|---|
| `ActivityDefinition.composed-of` | `ActivityDefinition.relatedArtifact.where(type='composed-of').resource` |
| `ActivityDefinition.depends-on` | `ActivityDefinition.relatedArtifact.where(type='depends-on').resource \| ActivityDefinition.library` |
| `ActivityDefinition.derived-from` | `ActivityDefinition.relatedArtifact.where(type='derived-from').resource` |
| `ActivityDefinition.predecessor` | `ActivityDefinition.relatedArtifact.where(type='predecessor').resource` |
| `ActivityDefinition.successor` | `ActivityDefinition.relatedArtifact.where(type='successor').resource` |
| `AuditEvent.entity` | `AuditEvent.entity.reference` |
| `AuditEvent.patient` | `AuditEvent.agent.reference \| AuditEvent.entity.reference` |
| `Basic.patient` | `Basic.subject` |
| `Basic.subject` | `Basic.subject` |
| `Communication.based-on` | `Communication.basedOn` |
| `Communication.part-of` | `Communication.partOf` |
| `CommunicationRequest.based-on` | `CommunicationRequest.basedOn` |
| `Composition.entry` | `Composition.section.entry` |
| `Composition.patient` | `Composition.subject` |
| `Composition.subject` | `Composition.subject` |
| `Condition.evidence-detail` | `Condition.evidence.detail` |
| `Consent.data` | `Consent.data.reference \| Consent.except.data.reference` |
| `Contract.patient` | `Contract.subject` |
| `Contract.subject` | `Contract.subject` |
| `Contract.term-topic` | `Contract.term.topic` |
| `DetectedIssue.implicated` | `DetectedIssue.implicated` |
| `DeviceRequest.based-on` | `DeviceRequest.basedOn` |
| `DeviceRequest.priorrequest` | `DeviceRequest.priorRequest` |
| `DocumentManifest.content-ref` | `DocumentManifest.content.p.as(Reference)` |
| `DocumentManifest.related-ref` | `DocumentManifest.related.ref` |
| `DocumentReference.related-ref` | `DocumentReference.context.related.ref` |
| `Library.composed-of` | `Library.relatedArtifact.where(type='composed-of').resource` |
| `Library.depends-on` | `Library.relatedArtifact.where(type='depends-on').resource` |
| `Library.derived-from` | `Library.relatedArtifact.where(type='derived-from').resource` |
| `Library.predecessor` | `Library.relatedArtifact.where(type='predecessor').resource` |
| `Library.successor` | `Library.relatedArtifact.where(type='successor').resource` |
| `Linkage.item` | `Linkage.item.resource` |
| `Linkage.source` | `Linkage.item.resource` |
| `List.item` | `List.entry.item` |
| `Measure.composed-of` | `Measure.relatedArtifact.where(type='composed-of').resource` |
| `Measure.depends-on` | `Measure.relatedArtifact.where(type='depends-on').resource \| Measure.library` |
| `Measure.derived-from` | `Measure.relatedArtifact.where(type='derived-from').resource` |
| `Measure.predecessor` | `Measure.relatedArtifact.where(type='predecessor').resource` |
| `Measure.successor` | `Measure.relatedArtifact.where(type='successor').resource` |
| `MessageHeader.focus` | `MessageHeader.focus` |
| `PaymentNotice.request` | `PaymentNotice.request` |
| `PaymentNotice.response` | `PaymentNotice.response` |
| `PlanDefinition.composed-of` | `PlanDefinition.relatedArtifact.where(type='composed-of').resource` |
| `PlanDefinition.depends-on` | `PlanDefinition.relatedArtifact.where(type='depends-on').resource \| PlanDefinition.library` |
| `PlanDefinition.derived-from` | `PlanDefinition.relatedArtifact.where(type='derived-from').resource` |
| `PlanDefinition.predecessor` | `PlanDefinition.relatedArtifact.where(type='predecessor').resource` |
| `PlanDefinition.successor` | `PlanDefinition.relatedArtifact.where(type='successor').resource` |
| `ProcedureRequest.based-on` | `ProcedureRequest.basedOn` |
| `ProcedureRequest.replaces` | `ProcedureRequest.replaces` |
| `ProcessResponse.request` | `ProcessResponse.request` |
| `Provenance.entity-ref` | `Provenance.entity.what.as(Reference)` |
| `Provenance.patient` | `Provenance.target` |
| `Provenance.target` | `Provenance.target` |
| `QuestionnaireResponse.patient` | `QuestionnaireResponse.subject` |
| `QuestionnaireResponse.subject` | `QuestionnaireResponse.subject` |
| `RequestGroup.definition` | `RequestGroup.definition` |
| `ServiceDefinition.composed-of` | `ServiceDefinition.relatedArtifact.where(type='composed-of').resource` |
| `ServiceDefinition.depends-on` | `ServiceDefinition.relatedArtifact.where(type='depends-on').resource` |
| `ServiceDefinition.derived-from` | `ServiceDefinition.relatedArtifact.where(type='derived-from').resource` |
| `ServiceDefinition.predecessor` | `ServiceDefinition.relatedArtifact.where(type='predecessor').resource` |
| `ServiceDefinition.successor` | `ServiceDefinition.relatedArtifact.where(type='successor').resource` |
| `Task.based-on` | `Task.basedOn` |
| `Task.focus` | `Task.focus` |
| `Task.patient` | `Task.for` |
| `Task.subject` | `Task.for` |

### A sounds-like match

| Parameter | Expression |
|---|---|
| `Organization.phonetic` | `Organization.name` |
| `Patient.phonetic` | `Patient.name` |
| `Person.phonetic` | `Person.name` |
| `Practitioner.phonetic` | `Practitioner.name` |
| `RelatedPerson.phonetic` | `RelatedPerson.name` |

### Other parameters

| Parameter | Reason |
|---|---|
| `Bundle.composition` | Google's tables have no column for `Bundle.entry[0].resource`. |
| `Bundle.message` | Google's tables have no column for `Bundle.entry[0].resource`. |
| `Condition.abatement-boolean` | Google's tables have no column for `Condition.abatement.is(dateTime)`. |
| `DataElement.objectClass` | STU3 gives the parameter no expression. It has no column to read. |
| `DataElement.objectClassProperty` | STU3 gives the parameter no expression. It has no column to read. |
| `DocumentReference.relationship` | STU3's published definition swaps the expressions of its two parts. |
| `ImagingManifest.selected-study` | Its values are oids. SQL has no token search of an oid. |
| `ImagingStudy.dicom-class` | Its values are oids. SQL has no token search of an oid. |
| `ImagingStudy.series` | Its values are oids. SQL has no token search of an oid. |
| `ImagingStudy.study` | Its values are oids. SQL has no token search of an oid. |
| `ImagingStudy.uid` | Its values are oids. SQL has no token search of an oid. |
| `ImplementationGuide.resource` | Its values are uris. They are found by URL only. The sample is a reference by id. |
| `Location.near` | A distance search needs geography functions. It has no SQL. |
| `Location.near-distance` | It goes with `near`. It has no SQL of its own. |
| `Patient.deceased` | The expression `Patient.deceased.exists()` has no column condition. |
| `Provenance.agent` | Its values are uris. They are found by URL only. The sample is a reference by id. |
| `Sequence.coordinate` | Google's tables have no column for `%resource.referenceSeq.chromosome`. |
| `StructureDefinition.valueset` | Its values are uris. They are found by URL only. The sample is a reference by id. |

## R5 parameters with no SQL

Each parameter of each R5 resource type is tested with the samples of the R4 list above. The parameters
below have no SQL for their sample.

### Parameters that are not a condition on a column

| Parameter | Reason |
|---|---|
| `*._content` | It needs a search of the text of the whole resource. |
| `*._filter` | Its value is a tree of tests. The sample is not one. See the `_filter` section above. |
| `*._has` | A reverse chain is written as a step before a parameter. See the section above. It has no form of its own. |
| `*._in` | Membership is held by the CareTeam, Group or List. Search it for its members instead. |
| `*._list` | Search the List resource for its entries instead. |
| `*._query` | Only the server knows what a named query does. |
| `*._text` | It needs a search of the text of the narrative. |
| `*._type` | `_type` sets the table. It is not a condition. |

### A reference to any type

A CodeableReference keeps its reference as a reference to any type. Its `reference` field has `resourceId` and no
typed ids, whatever types the element allows. So its parameters are in this table too.

| Parameter | Expression |
|---|---|
| `AllergyIntolerance.manifestation-reference` | `AllergyIntolerance.reaction.manifestation.reference` |
| `Appointment.reason-reference` | `Appointment.reason.reference` |
| `Appointment.service-type-reference` | `Appointment.serviceType.reference` |
| `Appointment.supporting-info` | `Appointment.supportingInformation` |
| `AuditEvent.entity` | `AuditEvent.entity.what` |
| `Basic.subject` | `Basic.subject` |
| `CarePlan.condition` | `CarePlan.addresses.reference` |
| `ChargeItem.service` | `ChargeItem.service.reference` |
| `ClinicalImpression.finding-ref` | `ClinicalImpression.finding.item.reference` |
| `ClinicalImpression.supporting-info` | `ClinicalImpression.supportingInfo` |
| `ClinicalUseDefinition.contraindication-reference` | `ClinicalUseDefinition.contraindication.diseaseSymptomProcedure.reference` |
| `ClinicalUseDefinition.effect-reference` | `ClinicalUseDefinition.undesirableEffect.symptomConditionEffect.reference` |
| `ClinicalUseDefinition.indication-reference` | `ClinicalUseDefinition.indication.diseaseSymptomProcedure.reference` |
| `Communication.based-on` | `Communication.basedOn` |
| `Communication.part-of` | `Communication.partOf` |
| `CommunicationRequest.based-on` | `CommunicationRequest.basedOn` |
| `Composition.entry` | `Composition.section.entry` |
| `Composition.event-reference` | `Composition.event.detail.reference` |
| `Composition.related` | `Composition.relatesTo.resourceReference` |
| `Composition.subject` | `Composition.subject` |
| `Condition.evidence-detail` | `Condition.evidence.reference` |
| `Consent.data` | `Consent.provision.data.reference` |
| `Contract.subject` | `Contract.subject` |
| `DetectedIssue.implicated` | `DetectedIssue.implicated` |
| `Device.definition` | `Device.definition.reference` |
| `DeviceRequest.based-on` | `DeviceRequest.basedOn` |
| `DeviceRequest.device` | `DeviceRequest.code.reference` |
| `DeviceRequest.performer` | `DeviceRequest.performer.reference` |
| `DocumentReference.bodysite-reference` | `DocumentReference.bodySite.reference` |
| `DocumentReference.event-reference` | `DocumentReference.event.reference` |
| `DocumentReference.subject` | `DocumentReference.subject` |
| `Encounter.diagnosis-reference` | `Encounter.diagnosis.condition.reference` |
| `Encounter.reason-reference` | `Encounter.reason.value.reference` |
| `EpisodeOfCare.diagnosis-reference` | `EpisodeOfCare.diagnosis.condition.reference` |
| `EpisodeOfCare.reason-reference` | `EpisodeOfCare.reason.value.reference` |
| `GenomicStudy.focus` | `GenomicStudy.analysis.focus` |
| `Group.characteristic-reference` | `(Group.characteristic.value.ofType(Reference))` |
| `ImagingSelection.body-structure` | `ImagingSelection.bodySite.reference` |
| `ImagingStudy.body-structure` | `ImagingStudy.series.bodySite.reference` |
| `Immunization.manufacturer` | `Immunization.manufacturer.reference` |
| `Immunization.reaction` | `Immunization.reaction.manifestation.reference` |
| `Immunization.reason-reference` | `Immunization.reason.reference` |
| `ImmunizationRecommendation.information` | `ImmunizationRecommendation.recommendation.supportingPatientInformation` |
| `ImplementationGuide.resource` | `ImplementationGuide.definition.resource.reference` |
| `Ingredient.substance` | `Ingredient.substance.code.reference` |
| `Ingredient.substance-definition` | `Ingredient.substance.code.reference` |
| `InventoryReport.item-reference` | `InventoryReport.inventoryListing.item.item.reference` |
| `Linkage.item` | `Linkage.item.resource` |
| `Linkage.source` | `Linkage.item.resource` |
| `List.item` | `List.entry.item` |
| `List.subject` | `List.subject` |
| `MeasureReport.evaluated-resource` | `MeasureReport.evaluatedResource` |
| `Medication.ingredient` | `Medication.ingredient.item.reference` |
| `MedicationAdministration.device` | `MedicationAdministration.device.reference` |
| `MedicationAdministration.medication` | `MedicationAdministration.medication.reference` |
| `MedicationAdministration.performer` | `MedicationAdministration.performer.actor.reference` |
| `MedicationAdministration.reason-given` | `MedicationAdministration.reason.reference` |
| `MedicationDispense.medication` | `MedicationDispense.medication.reference` |
| `MedicationKnowledge.ingredient` | `MedicationKnowledge.definitional.ingredient.item.reference` |
| `MedicationRequest.medication` | `MedicationRequest.medication.reference` |
| `MedicationStatement.medication` | `MedicationStatement.medication.reference` |
| `MessageHeader.focus` | `MessageHeader.focus` |
| `MolecularSequence.focus` | `MolecularSequence.focus` |
| `Observation.focus` | `Observation.focus` |
| `PackagedProductDefinition.biological` | `PackagedProductDefinition.packaging.containedItem.item.reference` |
| `PackagedProductDefinition.contained-item` | `PackagedProductDefinition.packaging.containedItem.item.reference` |
| `PackagedProductDefinition.device` | `PackagedProductDefinition.packaging.containedItem.item.reference` |
| `PackagedProductDefinition.manufactured-item` | `PackagedProductDefinition.packaging.containedItem.item.reference` |
| `PackagedProductDefinition.medication` | `PackagedProductDefinition.packaging.containedItem.item.reference` |
| `PackagedProductDefinition.nutrition` | `PackagedProductDefinition.packaging.containedItem.item.reference` |
| `PackagedProductDefinition.package` | `PackagedProductDefinition.packaging.containedItem.item.reference` |
| `PaymentNotice.request` | `PaymentNotice.request` |
| `PaymentNotice.response` | `PaymentNotice.response` |
| `Procedure.reason-reference` | `Procedure.reason.reference` |
| `Provenance.entity` | `Provenance.entity.what` |
| `Provenance.target` | `Provenance.target` |
| `QuestionnaireResponse.subject` | `QuestionnaireResponse.subject` |
| `RequestOrchestration.based-on` | `RequestOrchestration.basedOn` |
| `ResearchStudy.focus-reference` | `ResearchStudy.focus.reference` |
| `Schedule.service-type-reference` | `Schedule.serviceType.reference` |
| `ServiceRequest.code-reference` | `ServiceRequest.code.reference` |
| `Slot.service-type-reference` | `Slot.serviceType.reference` |
| `Specimen.bodysite` | `Specimen.collection.bodySite.reference` |
| `Substance.code-reference` | `Substance.code.reference` |
| `Task.based-on` | `Task.basedOn` |
| `Task.focus` | `Task.focus` |
| `Task.output` | `Task.output.value.ofType(Reference)` |
| `Task.requestedperformer-reference` | `Task.requestedPerformer.reference` |
| `Task.subject` | `Task.for` |
| `TestPlan.scope` | `TestPlan.scope` |
| `VerificationResult.target` | `VerificationResult.target` |

### A `patient` parameter whose expression has no column

| Parameter | Expression |
|---|---|
| `Basic.patient` | `Basic.subject.where(resolve() is Patient)` |
| `Composition.patient` | `Composition.subject.where(resolve() is Patient)` |
| `Contract.patient` | `Contract.subject.where(resolve() is Patient)` |
| `DocumentReference.patient` | `DocumentReference.subject.where(resolve() is Patient)` |
| `List.patient` | `List.subject.where(resolve() is Patient)` |
| `QuestionnaireResponse.patient` | `QuestionnaireResponse.subject.where(resolve() is Patient)` |
| `Task.patient` | `Task.for.where(resolve() is Patient)` |

### A sounds-like match

| Parameter | Expression |
|---|---|
| `InsurancePlan.phonetic` | `InsurancePlan.name` |
| `Organization.phonetic` | `Organization.name` |
| `Patient.phonetic` | `Patient.name` |
| `Person.phonetic` | `Person.name` |
| `Practitioner.phonetic` | `Practitioner.name` |
| `RelatedPerson.phonetic` | `RelatedPerson.name` |

### Other parameters

| Parameter | Reason |
|---|---|
| `Appointment.date` | R5 gives the parameter no expression. It has no column to read. |
| `Appointment.requested-period` | R5 gives the parameter no expression. It has no column to read. |
| `Bundle.composition` | Google's tables have no column for `Bundle.entry[0].resource as Composition`. |
| `Bundle.message` | Google's tables have no column for `Bundle.entry[0].resource as MessageHeader`. |
| `CareTeam.date` | R5 gives the parameter no expression. It has no column to read. |
| `CareTeam.name` | Google's tables have no column for an extension of the `careteam-alias` kind. |
| `Composition.section-code-text` | Its `section-text` part is a special parameter. |
| `Composition.section-text` | It is a special parameter. A Narrative has no search in SQL. |
| `Device.code-value-concept` | Google's tables have no column for `specification.ofType(CodeableConcept)`. |
| `Device.serial-number` | Google's tables have no column for `Device.identifier.where(type='SNO')`. |
| `DeviceDefinition.specification-version` | R5 has no parameter named for its `version` part. |
| `DocumentReference.relationship` | R5's published definition swaps the expressions of its two parts. |
| `Encounter.location-period` | R5 has no parameter named for its `period` part. |
| `EvidenceVariable.topic` | R5 gives the parameter no expression. It has no column to read. |
| `ImagingStudy.reason` | R5 gives the parameter no expression. It has no column to read. |
| `Ingredient.strength-concentration-ratio` | R5 has no parameters named for its `numerator` and `denominator` parts. |
| `Ingredient.strength-presentation-ratio` | R5 has no parameters named for its `numerator` and `denominator` parts. |
| `Location.contains` | It is a special parameter. A shape search needs geography functions. |
| `Location.near` | A distance search needs geography functions. It has no SQL. |
| `Medication.form` | R5 gives the parameter no expression. It has no column to read. |
| `MedicationKnowledge.packaging-cost` | R5 gives the parameter no expression. It has no column to read. |
| `MedicationKnowledge.packaging-cost-concept` | R5 gives the parameter no expression. It has no column to read. |
| `Observation.code-value-string` | R5 has no parameter named for its `value-string` part. |
| `Observation.component-value-canonical` | Google's tables have no column for `Observation.component.value.ofType(canonical)`. |
| `Observation.value-canonical` | Google's tables have no column for `Observation.value.ofType(canonical)`. |
| `Observation.value-markdown` | Google's tables have no column for `Observation.value.ofType(markdown)`. |
| `Patient.deceased` | The expression `Patient.deceased.exists() and Patient.deceased != false` has no column condition. |
| `Person.deceased` | The expression `Person.deceased.exists() and Person.deceased != false` has no column condition. |
| `Practitioner.deceased` | The expression `Practitioner.deceased.exists() and Practitioner.deceased != false` has no column condition. |
| `QuestionnaireResponse.item-subject` | Its `where()` tests an extension. It has no column condition. |
| `RequestOrchestration.participant` | Its canonical values are found by URL only. The sample is a reference by id. |
| `ResearchStudy.progress-status-state-actual` | R5 has no parameters named for its `state` and `actual` parts. |
| `ResearchStudy.progress-status-state-period` | R5 has no parameters named for its `state` and `period` parts. |
| `ResearchStudy.progress-status-state-period-actual` | R5 has no parameters named for its `state`, `period` and `actual` parts. |
| `TestScript.scope-artifact-conformance` | R5 has no parameters named for its `artifact` and `conformance` parts. |
| `TestScript.scope-artifact-phase` | R5 has no parameters named for its `artifact` and `phase` parts. |
