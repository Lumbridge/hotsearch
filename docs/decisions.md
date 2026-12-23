# Decisions

The code and the tests name decisions by number, such as R143. This page has every decision that still holds: what was
decided and why. They are grouped by subject. Where a later decision changed an earlier one, both are here. The later
one says what holds now. Numbers that are missing were about how the work was organised.

The [design](superpowers/specs/2026-12-15-hotsearch-design.md) has the final say. These decisions settle what it leaves
open.

## Definitions and data

- **R1** There is one parameter definition for each resource and code. Its expression has only the parts for that
  resource. Rule 2 of the design compares the elements of one resource.
- **R4** The data files are stored with LF line endings. Then a new run of the generator gives no diff on any system.
- **R8** The generator reads a fifth source, `profiles-types.json`. Without the data types, paths such as `address.city`
  cannot be followed. Whether an element repeats would also be wrong.
- **R9** The targets of a reference are narrowed to what the element allows on each resource. Rule 2 asks which links
  exist on that resource.
- **R93** Two parameters read the same element when their expressions are the same after type filters are removed
  (`where(resolve() is T)`, `ofType`, `as`). Any other `where` makes a different element. A wrong "same" would hide a
  reading; a wrong "different" only asks a question.
- **R94** A reference whose expression is filtered with `resolve() is T` links only to T. A query to another type
  could match nothing.
- **R95** Pairs of types that are linked only by several any-target parameters stay ambiguous. Rule 2 of the design
  counts them that way.

## The model and the text of a query

- **R5** The parser keeps a noun for each condition until the records are grouped. The noun is not in
  `SearchRequest`, which stays a plain model of the query.
- **R10** `Readable` percent-encodes only `%`, `&`, `#` and `+` in values; names also get `=` and white space. The
  reader reads `Readable` back. A value such as `A&B` must not change the query.
- **R11** A search of all types with nothing else is written `?`. A compartment with no type is written `*`.
- **R12** A query is percent-decoded first, split on the FHIR separators next and unescaped last. `+` is a space, except
  before a time zone at the end of a date. The R4 page puts the backslash layer after URL decoding.
- **R16** Bytes that are not UTF-8 keep their `%XX` text and are the error `bad-encoding`. A lone `%` is a warning.
  Because no string can carry those bytes, a query made from them would not mean what was sent.
- **R2, R63** `_filter` is read into a `FilterCriterion`. A filter that cannot be read stays a `RawCriterion` with the
  error `bad-filter`, which says where it went wrong. R63 replaced R2, which passed every filter on unread.
- **R14** `_include=*` alone is an error in STU3 and R4. Their pages allow the wildcard only for the parameter name;
  R5 adds the bare form.
- **R110** `Patient/23/*` is valid in all three versions. Their pages say so.
- **R113** Several types in a compartment are an error, in English and in a query. The model holds one type there.
- **R208** The longest text is an option, `MaxTextLength`, 5,000 characters by default. A longer text is the error
  `too-long`.

## Checks and messages

- **R3** A message at position 0 with length 0 is about the whole text. When the checks reject every reading, the
  result has their messages; when no reading is complete, it has the message from the furthest position.
- **R13, R15** The checks have more codes than the plan, such as `bad-id`, `not-a-target` and `bad-name`. Each names a
  real fault in the input. Reading a query also runs the checks.
- **R45** Conditions that can never match get the warning `never-matches`: an empty range or two different codes on a
  parameter that does not repeat. It is given only when it is certain.
- **R111** With several types, a parameter is shared only when it has the same type on each. A fixed code must be in
  the list of at least one type; a type that cannot match it gets a warning. The order of the types changes nothing. A
  useful search should not be refused when the query says what the text says. R132 extends it to chains.
- **R132** (extends R111) After a chain with no type, a parameter is read only when every target type reads it the same
  way. Otherwise English asks for the type; a query gets a warning.
- **R149** A chain followed by `_has` stays. In STU3 and R4, which do not describe that form, it has a warning.
- **R196** An error about a word that could not be read may repeat that word. A warning or a note never repeats a
  value, because a value can be a health detail.

## Values and words

- **R7** The space in a quoted value is kept: `"Smith, John"` is `Smith\, John`. Nothing is added to or taken from a
  value.
- **R17** An unquoted value is one word, except a fixed code of several words (`in progress`). A word left over after
  a value is an error that suggests quotes. Otherwise `named Smith with gender male` could be one name.
- **R18** `for patient Smith` gets the warning `word-used-as-id` and suggests `patients named Smith`. An id is rarely a
  name.
- **R19** The warning for a word used as a code is only for parameters of codes. A true-or-false parameter takes only
  `true` or `false`. The checks give an error for any other value, as for a code outside a fixed list.
- **R20** Single quotes also hold a value. Of two equal readings the one with fewer warnings is kept. An ambiguous
  result has no query. Its messages are those that every reading has. A limit on the work gives `too-complex`.
- **R21** The warning for a word used as a code is for words of 4 letters or more. Shorter ones are often real codes,
  such as `fr` and `AMB`.
- **R22** A named code system on a parameter with a fixed list or on a true-or-false one is the error
  `system-not-allowed`. `gender LOINC male` would otherwise search for a wrong code. A whole `url|code` still works.
- **R50** A word that starts a clause, such as `born` or `today`, is not an unquoted id. In quotes it is. R62 reads
  `for patients born after 1980` and the like, which were errors under R50.
- **R84** A code that is also an everyday word before a noun, such as `other` or `unknown`, is not read as an
  adjective. It is an error that suggests the full form. `other patients` must not mean `gender=other`.
- **R150** In a list or after `or`, a type word that starts a noun phrase is never a value. In quotes it is.
- **R174, R180** A singular type with no article starts a noun before `named`, `born`, `whose` and the other clause
  words. Before `with`, when no open noun has that type, it stays a value with a warning that suggests quotes. R180
  replaced the part of R174 about `with`: a confident wrong name is worse than a warning.
- **R252** Another name that means the same as a type or parameter is read, such as `prescriptions`, `vaccinations`,
  `surname` and `postcode`. A name that is only near a type, such as `women`, `doctors` or `letters`, is an error that
  suggests the type. A doctor is a practitioner. A practitioner need not be a doctor.
- **R253** Small words that add no meaning are read past: `all` and `the` at the start, `the` after `with`, `a` before a
  parameter name and `of` after one (`with a surname of Smith`). `called` before a value means `named`. `the` after
  `including` still counts (R193).
- **R254** `who are`, `that are` and `which are` before a code or a true-or-false name say what an adjective says, and
  take `not`. `in progress` and `on hold` can follow the noun. `dead`, `living` and `alive` are `deceased`, `inactive` is
  `active=false`. R84 holds here too. A word that is no code is still an error.
- **R183** A type word at the end of a list, before a comma and a clause, stays a value with the warning of R180.

## Comparisons, dates and units

- **R23** The comparison words are those of the design and also `since`, `on or after`, `until`, `more than`,
  `less than`, `around`, `from A to B`, `or over`, `or more`, `>` and the like. `on` and `in` before a date give no
  prefix.
- **R24** Where a value is expected, a comparison phrase followed by something is a comparison. On a type that takes no
  prefix it is `prefix-not-allowed`. Ordinary names such as `May` still work. R39 changes this for `under`, `below` and
  `above` on token, uri and reference, where they are hierarchy.
- **R25** Dates in the usual forms are read. A date with no year or with two digits for the year is an error: a year is
  never guessed.
- **R26** A date such as `01/02/1980` has both readings, day first and month first, when both are real dates. All such
  dates in one text use one order. A note says how a date was read.
- **R27** `in the last N days` is one `ge` date, with a note that later dates match too. `last week` is not read, because
  its start is unclear. Today is read once for each translation.
- **R28** Ages are in whole, completed years. `aged 60` covers both limits. Another unit is an error.
- **R29, R34** A comparison with no name, straight after one, repeats that parameter when the value fits it; else a date
  word means the default date. R34 replaced part of R29 and R32: after a quantity, words of time with a date mean the
  type's date; `value after 1980` is `value-date`. An Observation has one value.
- **R30** Readings for several default dates come in the order of the parameter code.
- **R31, R49** One unit covers both numbers of `between`. A word after a number is a unit only when it has a character
  that is not a letter, is a known unit or follows a code system name. Other words are an error that suggests quotes.
  R49 replaced "one word" in R31: `over 5 recorded after 2020` must not search for the unit "recorded".
- **R32** On a type with no `value` of its own, `value` means the value parameter that fits the shape of the value: a
  number is the quantity, a date the date, a system the concept, a word the string. Because a code such as `LA6576-8`
  can be a string or a code, it has both readings. R34 and R215 change parts of it.
- **R33** `between A and B` is one clause and two conditions. Its `and` joins nothing else.
- **R35** One unit covers a repeated comparison both ways (`over 5 mg/dL and under 10`), with the note `unit-shared`.
  Nobody means 10 of any unit.
- **R36** Everyday forms such as `observations today`, `aged 18 and over` and `older than 60` are read. Each has one
  meaning.
- **R255** (amends R29) `patients over 65`, `under 18` and `between 40 and 50` are ages on a type that has a birth date
  and no amount to compare. The words come straight after the noun, or no inner noun is open. `observations over 65` is
  still an error. A number above 150 is not an age.
- **R257** A verb with a date names the date parameter that FHIR defines for it: `conditions recorded in 2023` is
  `recorded-date`, `procedures performed in 2023` is `date`. `observations recorded in 2023` is `date`, with the note
  `verb-date`: FHIR has no search for the time an observation was recorded. `who died in 2023` is `death-date`. `who died`
  is `deceased`. A verb that FHIR has no parameter for, such as `diagnosed`, is an error.
- **R48** `value from 2020` and `value about 2020` stay the quantity. A bare number after `value` is an amount.
- **R100** Numbers without a unit between two different units are ambiguous: all take the unit before or all take the
  unit after.
- **R215** (amends R32) A plain word with no quotes after `value`, on a type that has a coded value too, gets a warning
  that names the coded parameter and suggests `with value concept ...`.

## Modifiers, lists, `and` and `or`

- **R38** Modifier words such as `exactly`, `contains`, `text`, `not` and `of type` come after the parameter name. A form
  that the type or version does not allow is `modifier-not-allowed`.
- **R39** `under`, `below` and `above` are hierarchy on token, uri and reference. On numbers, dates and quantities they
  are comparisons.
- **R40** `not` on a token is `:not`, with a note that it also finds records with no value. On numbers and dates it is
  `ne`. `not A or B` gives a condition for each value. String, uri and reference have no "not" in R4.
- **R41** `without X` gives `:missing=true`; `with any X` gives `:missing=false`. After `and` or a comma, `any X` needs
  no `with`.
- **R42** `A or B`, `A, B or C` and `either A or B` are a list of values for one name. A comma makes a list only when the
  list ends in `or`. Each value of a date or number keeps its own comparison.
- **R43** A code system, unit or type named once covers the list, with a note that says so. R99 and R108 limit it.
- **R44** `language FR and NL` is an error: people write it for both meanings. It suggests both forms.
- **R46** `of type` needs the system, the code and the value, as R4 requires.
- **R99** A system written as a URL belongs to its own value only. The bare code after it has no system, with a note.
  Rule 1 adds a system only when the text names it.
- **R101** `without a system` first in a list gives two readings: that code only or every code after it.
- **R106** A type written in a value is shared (`subject Group/5 or 6`), with a note. An id with no type means little
  there.
- **R108** Saying the parameter name again in a list starts a new group: nothing is shared across it. The values stay one
  condition.
- **R109** (with R108) `without a system` is one choice for each group. Each is a meaning a person could have.
- **R115, R127** A word after `and` or a comma that can be a list item or the start of a condition never gives a
  Success. With one reading it is the error `condition-in-list`; with two, the result is ambiguous. R127 replaced R115,
  which made it an error in every case.
- **R117** `only status` has one reading. The second reading of R82 is for true-or-false parameters only.

## Links and nouns

- **R51** An any-target parameter, such as `focus`, counts only when there is no other link or when the text names it.
  The design's rule 2 has the final say over the plan.
- **R52** A parameter that reads the same element as the chosen one is not "left out". The note `other-links` names the
  others. Each works after `via`.
- **R53** A chain or reference has the type only when the parameter has more than one target type.
- **R54** `via P` names the link, in either direction. A `via` that is not a link is an error that lists the links.
- **R55** Every direction and link has a phrase with one reading: `whose P is a T` is forward, `referred to by a T` is
  the reverse. Explain needs one for each.
- **R56** The phrases that open a noun: `with a T`, `who have a T`, `for T`, `whose P is a T`, `referred to by a T`. `with
  a P ...`, for a reference P, is a chain with no type.
- **R258** `of` and `belonging to` before a type mean `for`. So does `at` before a location or an organization.
  `performed by practitioner 12` uses the one link that the verb names, such as `performer` or `requester`. `by` with no
  verb is an error.
- **R57** A noun with nothing said about it means that one exists, written with `_id:missing=false`, with the note
  `exists-by-id`.
- **R58** `without a T` is the error `cannot-search-for-absence`, unless the type has a parameter of that name. FHIR
  cannot search for what is not there.
- **R59** The subject and the nouns after it are open. A clause goes to an open noun that has the parameter. A comma
  closes the nouns down to the subject; brackets close theirs at `)`.
- **R60, R130** `and a T` is parallel to the last noun. After `for`, `for patients with gender male and a specimen` has
  both readings (R130).
- **R61** A date with no name goes to the open noun with one clear default date. When several have one, the result is
  ambiguous.
- **R62** `for patients born after 1980` and the like are read. The suggestions of `word-used-as-id` translate.
- **R96** `for T ID` takes its link from the same rules and is ambiguous when the links are.
- **R131, R151, R212** A phrase straight after a noun with nothing said about it describes that noun. R151 made `for` an
  exception: when an outer open noun also links to the type, both readings are given. R212 extends that: after `for Y`,
  with or without an adjective, `with a X` gives both readings when an outer open noun also links to X. After `with a Y`
  the rule of R131 stays; so do `named`, `born`, `aged` and `whose`.
- **R133** `observations for patients with NHS number X` stays ambiguous, because an Observation has an identifier too
  (rule 3). Brackets or a comma settle it. Because it is a common search, the readings say how to write each.
- **R173, R189** `named X` or `whose P is` straight after a noun that has no such parameter goes to the outer noun that
  has it, with a warning that says so and the comma form. A name on the wrong record with no message is the worst fault.
  R189 extended R173 to `whose`.
- **R177, R191** After a record given by its id, `named` and `whose` are about the outer record, with no warning. A
  record given by its id needs no name.
- **R190** A condition straight after an include, with no comma, is about the included record, which FHIR cannot filter.
  It is an error for `named`, `born`, `aged` and `whose`; for the rest it is a warning. Rule 9: no near match.

## The same record and composites

- **R6** At the top level, a pair of conditions becomes a composite only when both parameters repeat. There is no
  warning otherwise: one on `given` and `family` would be noise. R139 and R170 say which composites.
- **R137** Two conditions that FHIR evaluates apart but that the text puts on one record get the warning
  `may-match-different-records`, once for each such record. Conditions on the subject do not; R170 changes that for the
  components of one element.
- **R138** The warning names the type and the parameters. It never names a value.
- **R139** A composite replaces conditions on one record when its components read the same elements. On the subject,
  only for an element that can repeat, such as `component`. A list in a part gives every combination, up to 16. R170
  changes this for components given more than once.
- **R140** Two conditions on an element that can repeat, such as `address`, get no warning.
- **R141** Grouping runs on each complete reading, before the checks. A query that is read keeps its form.
- **R170** (amends R137, R139) Components given in the same order each time, as in a blood pressure, give one composite
  for each. Any other order warns, also on the subject.
- **R171, R178** A possessive or `whose P is` said again is about the same record. R178 adds that chain steps are the
  same when the parameter is the same and one names no type.
- **R172** An outer and an inner record with the same conditions give one warning.
- **R179** Conditions that all use one parameter of an element, such as `component code X and component code Y`, give no
  warning. The text means two components.
- **R182** When the link can refer to one type, the warning names the type; when it can refer to several, the warning
  names the link.
- **R204** The warning about one condition outside a filter and one inside it stays. It is true.

## Or and filters

- **R64** A filter reads and writes back with the same meaning. `and` and `or` have one precedence and read left to
  right.
- **R65** Inside a filter, names, operators, codes, dates and numbers are checked as the filter page allows. Where the
  page is unclear, the filter is accepted: a server can know more.
- **R66** Deep brackets and long chains never throw or take long: after 100 levels they give `bad-filter`.
- **R74** `A or B and C` with different parameters and no brackets has both readings. Brackets or a comma before `and`
  settle it. R198 to R200 extend it.
- **R198, R199, R200** (extend R74) An `or` whose second side names the same parameter again has both readings when a
  condition follows. A word before the first noun can be about both sides. A comma before `or` ends the side before it,
  which gives one reading.
- **R98** In a filter, `:below` is `ss` and `:above` is `sb`. The filter page says so.
- **R104** In a filter, `+` stays a plus only straight after a time, outside quotes. That is the only place for a zone.
- **R105** Operators that the filter page does not list for a type stay accepted. An error about a valid filter is worse
  than a missing warning.
- **R142** A filter is used only for an `or` that ordinary parameters cannot say. The rest stay ordinary parameters.
- **R143, R202** A condition goes into a filter only when the filter means the same. If any part cannot, the whole text
  is the error `or-needs-filter`. A part is never left out or changed. R202 confirmed it for `value over 5 or value
  under 2` after a linked noun.
- **R144** `not` in a filter is `not (gender eq male)`, which also finds records with no value, as `:not` does.
- **R145** A condition on a linked record uses a path in the filter, only when the parameter has one target type.
- **R146** Every filter made from English has the warning `filter-support`. Many servers do not support it.
- **R147** The warning of R137 about a chain suggests the `_filter` query that means one record.
- **R148** `matching filter (...)` takes the filter text as it is.
- **R185** The subject said again after `or` adds nothing. Another type after `or` is an error: FHIR cannot search two
  types with a condition on each.
- **R186** A clause after the `or` part with no comma has both readings. An option or include after it is never part of
  the `or`.
- **R187** Each `or` part is its own `_filter`, in the order of the text.
- **R188** Where the filter page gives an operator another meaning than the prefix of the same name, R143 applies.
- **R194, R197** A number with no unit may go into a filter, with a warning that units are not compared. Every quantity
  in a filter gets a message of its own, because the page gives no format for one.
- **R195** A uri may go into a filter with `eq`. URLs that differ only in case are practically one.
- **R203** (extends R169, R175) A date with no name after a date sort key or a date in `only` is unclear after `or` and
  `and` too.
- **R210** A condition from `raw` never goes into a filter. Beside `or` it is `or-needs-filter`.

## Includes and result options

- **R75** Includes and result options apply to the subject, wherever they are in the text. An option with one value,
  given twice, is an error.
- **R76** A singular word that is a reference parameter of the subject names it: one reading. Because a type name uses
  the link rules in both directions, it can have several readings.
- **R77** `_include` has the target type when the text names a type and the parameter has several targets.
  `_revinclude` never has one.
- **R78, R114, R126** `then including` starts from what the include before it brought in, with one `:iterate` for each
  type that has the link. When that can be almost any type, it is an error that asks for the type. After `then`, a link
  from a type to itself gives more readings (R126).
- **R79** With several types, each must have the link or sort key.
- **R80** `newest first` uses the same default date as a date with no name. Only "updated" uses `_lastUpdated`. It
  applies to groups too: `by month` with no date named uses that date.
- **R256** `latest`, `newest`, `most recent`, `oldest` and `earliest` before the type sort as `newest first` and
  `oldest first` do. A number with them is the page size, as in `latest 5 observations`. `latest observation` is a page
  of one. R81 holds for both.
- **R81** `first 10` has the note `page-size-not-limit`. `last 10` is an error that suggests `newest first`.
- **R82** After `only` comes a list of elements. R117 changes this: only one name that is also a true-or-false parameter
  gives two readings, `returning only active` and `with active true`. `patients, only gender` has one.
- **R83** `including contained resources` is not an include; `no total` is not `:missing`; `as` is a format only before
  XML, JSON or Turtle.
- **R116, R154** Because `date` is not the main date on MedicationRequest, a date with no name and `newest first` are
  ambiguous there. With several types, a date with no name is an error when the types do not agree on one. The rules
  exist to prevent a wrong query.
- **R168** An include for several types that brings in more than was asked for has a warning that says so. When one
  parameter links every type, it also has a `via` suggestion. It only brings in more.
- **R169, R175** A date with no name straight after a date sort key other than the main date is ambiguous. After an
  `only` list that ends in a date element that is not a parameter, it is `condition-in-list`. R203 extends both. They
  apply to groups too: a date with no name straight after a date group is read as after a date sort key.
- **R184, R192, R213** `their X` or `the X` after an inner noun (or after another include) that also links to X gets the
  warning `include-of-subject`, with a suggestion that says it the other way. "Their" can be either.
- **R193** `including encounters`, with no `the` or `their`, is about the subject. It names no earlier record.

## Scopes, common parameters and raw

- **R85** `in the record of T ID` is a compartment search; `everything in the record of patient 23` is `Patient/23/*`.
- **R86** When a type has a parameter with the name of a common one, such as `source`, both readings are given.
  `_source` names the common one.
- **R87** `updated` takes every date comparison. `not updated since 2020` is an error that suggests `updated before
  2020`.
- **R88** `everything` and several types take only the parameters that every type has.
- **R89** Only the four functional lists of FHIR are read. `not in list 42` is an error: FHIR cannot say it.
- **R90** The pairs after `using query NAME with` are passed on with a note. Only the server knows them.
- **R91** `near` is checked for range. Miles are written as `[mi_i]`, with a note.
- **R92** `raw "name=value"` is one parameter, plain text. A `&` in it is an error. It never changes another part of the
  query. R157 and R216 change what it gives: see below.
- **R112** `raw` with a name that the model holds itself, such as `_sort`, is refused with the English phrase for it.
  R157 and R216 change this: one with no phrase is read into its own place.
- **R157, R209, R216** `raw` that the query reader can read and that writes back as the same text becomes an ordinary
  condition or option. It is checked like any other condition and has no note, also when the reader only warns (R209).
  What Hotsearch cannot read or finds an error in is passed on as it is with the note `passed-through`. R157 amended R92
  and R112; R216 confirmed R157 and R209.
- **R201** A list of types with commas only, which is the whole text, reads a repeated type once, with the warning
  `repeated-type`.

## English from a query

- **R156** English is shown only when it translates back to exactly the same request. English that means something else
  is the worst fault. When none is found, there is a message that says so.
- **R158** Conditions share a noun only when the path to it cannot repeat. Otherwise each gets a noun of its own, as FHIR
  evaluates it.
- **R159** Good English uses the everyday forms that the parser reads. It never uses a value, system or unit that the
  request does not have.
- **R160** The English keeps the order of the request.
- **R161** Explain gives the messages of the query reader. A query with an error has no English.
- **R162** Explain works for STU3 and R5 too, with the same check.
- **R163** A filter is always written as `matching filter (...)`.
- **R176, R181** Each reading has its own messages, those that not every reading has. R181 replaced R176, which dropped
  them: a user who picks a reading must see its warnings.

## The parts of the words

- **R251** `Words` says which words of English give a type, a parameter, a prefix or a value. It compares the words with
  the request after the parse. It does not record them during it. A word counts only for a part that the request has.
  When the text has several readings, only the words that every reading shares count. Text that gives no request has
  none.

## Server check

- **R67** A text that is not a capability statement throws. The message never holds the JSON.
- **R68, R102** What a statement does not list gets a warning; what it cannot state gets one note for each kind. A
  composite that is not listed is `server-parameter` (R102 amended R68).
- **R69** Server messages name a parameter or a type, never a value from the request.
- **R70** `a.With(b)` gives the messages of both. A request passes only if both allow it.
- **R71** The Google profile comes from its documentation pages, with each page and date in the data file.
- **R97** A limit on a Google page that is not split by version applies to every version. "data" in its sort sentence
  is read as "date".
- **R103** Google's R5 sentence about `:above` and `:below` names no type and so covers all three.
- **R107** Whether an `:in` value set is in the same store is not checked. It depends on the store.
- **R128** The Google profile warns for every compartment search and says how to search by the reference instead. The
  Google Cloud Healthcare API is a common server.
- **R129, R152** A statement for another FHIR version gives one warning `server-version`. Every version in HL7's list
  counts.
- **R134** A compartment search that a statement does not list is a warning; with no list there is a note.
- **R135** Google's list of result parameters is read as complete.
- **R136, R153** With `_query`, a parameter that the version does not define belongs to the named query: a note, not a
  warning.

## Command line

- **R118** The English is exactly one argument. Because the shell removes quotes, joining words could change the text.
- **R119** Exit codes: 0 success, 1 not understood or wrong use, 2 ambiguous. The design gives three.
- **R120** Standard output has only results. Everything else goes to standard error.
- **R121** The prompt is shown only when the input is a console. Nothing is saved.
- **R122** `--post` prints the path and then the form body.
- **R123** `--server` takes a capability statement or `google` and can be given twice.
- **R124** Carets line up under the words. Control characters from the input are never written to the terminal as they
  are.
- **R125** `params` lists code, type and description, sorted by code.

## BigQuery SQL

- **R217** The SQL finds the resources that the FHIR search finds on a server that follows the specification. Where it
  cannot, a message says so. A part with no SQL is an error with the code `not-in-sql`. It never gives a wider match.
- **R218** A chain and `_has` are semi-joins: `column IN (SELECT ...)`. Nothing inside refers to a row outside.
  BigQuery refuses another table inside a correlated subquery that it cannot de-correlate. Two `_has` criteria are two
  links, as in FHIR.
- **R219** A date-only search is compared with the stored date as written. The time zone of a stored value is
  ignored. The specification leaves the time zone of such a search to the server. A search with a time is compared as
  an instant. A note says when a TIMESTAMP column is compared in UTC.
- **R220** A stored FLOAT64 is a point. A search number gets its precision from its digits: `5.4` means 5.35 up to
  5.45.
- **R221** A sort puts a record with no value last. An open Period end sorts as the latest value and an open start as
  the earliest.
- **R222** `_count` is a `LIMIT`. It keeps the first rows and is not a page. A note says so.
- **R223** A mapping wins over the column that the layout would give. A column that the layout does not know needs the
  column list.
- **R224** An include on a count is left out with a note. The count is the same without it. An include on records is
  a `not-in-sql` error.
- **R225** `:missing` on a reference that is narrowed to some types counts an absolute URL to an allowed type as a
  value.
- **R226** `:contains` on a string is `STRPOS` on text with the case and accents folded. It needs no escaping.
- **R227** `:below` and `:above` on a uri work on path segments. `http://a/b` is below `http://a` and not
  `http://ab`.
- **R228** An extension column named with no column list uses the short name and a warning, `extension-name-assumed`.
  Google names two extensions with the same ending after their whole URLs.
- **R229** A column path of a type that FHIR does not search for the parameter's type is left out with no message. A
  string, an Age or a Range is not searched for a date. A Quantity, a Range or a Reference is not searched for a
  token. An Attachment is not searched for a reference. `:missing` counts the same paths as the search does. A type
  that FHIR searches and SQL cannot, such as a Timing for a date, gets a `part-not-searched` warning in a search. A
  Timing column that is present counts as a value for `:missing`.
- **R230** With no dataset the CLI and the Demo write bare table names such as `Patient`, for a job that sets a
  default dataset. They never put in a placeholder dataset.
- **R231** A request with a breakdown has no FHIR query. `Translate` refuses it with `breakdown-needs-sql`. The model
  is `Breakdown` with groups, measures and a top N. A measure can name a unit.
- **R232** `Interpret` is the core's step for outputs other than a FHIR query. It gives the requests that English
  means with their English and messages. `Translate` is `Interpret` and a FHIR query for each reading. Only for a FHIR
  query does the validator refuse a breakdown. The English of a reading is always read back as `Interpret` reads it.
  The refused `or` of R143 gives its suggestion only when the text with that suggestion gives a request as `Interpret`
  reads it. `Translate` and `Interpret` check this in the same way. For a FHIR query too a suggestion that leads to a
  breakdown is kept. Its error then says that SQL answers it. No other suggestion is checked this way.
- **R233** A breakdown needs a measure. `patients by gender` is an error that suggests `how many patients by gender`.
  Groups are token, string, date, reference and uri parameters of the subject. A number or quantity is measured, not
  grouped. A breakdown has one resource type and no sort, page size, include or other result option. `by` straight
  after `sorted` or `ordered` is a sort.
- **R234** `value` in a measure means `value-quantity` where the type has it. `component value` means
  `component-value-quantity`. A unit named in a measure keeps only that unit. It is held on the measure.
- **R235** `GROUP BY` and `ORDER BY` in the SQL of a breakdown use column positions. An output name then never meets
  a column of the table.
- **R236** A count by groups is `COUNT(DISTINCT t.id)`. A record counts once in each of its groups and never twice in
  one. A note, `counts-in-each-group`, says so where a record can have several values. A value whose output fields
  are all NULL is left out. Its record is then not in the row with no value as well.
- **R237** A group by a reference uses the typed ids, such as `subject.patientId`. A reference to several types gives
  the type and the id. Other references, such as absolute URLs, are in the row with no value. A note,
  `reference-not-grouped`, says so. A canonical or a uri of a reference parameter is grouped by its stored text with
  no note.
- **R238** The paths of one choice element, such as `effective.dateTime`, `effective.period` and `effective.instant`,
  are one column in a group. It is the `COALESCE` of their values. A record has one of them. There is no UNNEST.
- **R239** A date is grouped as written. `2024-01-10T23:30:00-05:00` is in January 2024 and on the 10th. A date too
  short for the part goes in the row with no value. A TIMESTAMP column is grouped in UTC. A Period is grouped by its
  start. A Period with no start goes in the row with no value. A Timing has no single date and goes there too. Each
  has a note: `date-too-short`, `utc-dates`, `period-by-start` and `timing-not-grouped`.
- **R240** A measure takes single numbers only. A Range, a SampledData and a value with a comparator are left out,
  with a note, `not-a-single-number`. A quantity measure is grouped by unit: the system, the code and the unit text as
  stored, never merged. Money is grouped by currency. A unit named in the sentence keeps only that unit and has no
  unit group. It is matched as a quantity search matches a unit. A top N over unit groups ranks the rows of every
  unit together. A note, `ranked-across-units`, says so. An average, a smallest and a largest value read an inner
  query with one row for each record and group. A record then counts once in each group.
- **R241** A measure on a repeating part, such as `component-value-quantity`, counts only the parts that a condition on
  the same part picks out, such as `component-code`. Each picked part counts. Two with the same value count twice. A
  condition picks out a part when it has no chain, `_has` or modifier and all its paths start with the steps of the
  part. A measure with no such condition is an error, `measure-needs-part`. Its message names a parameter on the part
  and no value. A parameter with values on the record and on its parts, such as `combo-value-quantity`, has no SQL as
  a measure. A group on the measured part, such as by `component-code`, has no SQL. Two conditions on the part have no
  SQL. They would both have to hold on one part. One condition with values joined by `or` picks out each part that has
  any of them.
- **R242** `_filter` is its tree in the WHERE: one condition, with `and` and `or` as AND and OR in brackets. Each test
  is written by its type's writer as a search with one value. A NOT is `NOT IFNULL(..., FALSE)`. A record with no
  value then passes it as in FHIR. A pair of type and operator with no SQL is an error, `not-in-sql`. Its message names
  the operator and the parameter and no value. The core's warnings about servers that do not support `_filter` are
  left out of SQL. The `loinc`, `snomed`, `rxnorm` and `ucum` systems stand for their URLs.
- **R243** In `_filter` a token is compared with case ignored, except the resource id. A string `eq`, `ne` and `ew`
  fold case and accents as a string search does. `ne` is "an item has an unequal value": a record with no value does
  not match. A token item needs a value in each part that `ne` compares: the system when the value has one and the
  code or value when the value has one. In a CodeableConcept the item is a coding. A uri `eq` is the uri search and a
  uri `ne` is unequal text. The `_filter` page has no column for uris. Their other operators have no SQL. String
  order operators, `co` on numbers, terminology operators and composites have no SQL.
- **R244** A date `eq` in `_filter` needs the same precision and time zone. It is a text match with `Z` and `+00:00`
  as one. A TIMESTAMP is compared at the value's precision in UTC, with a note. `ne` is `eq` negated on an item with a
  value. `co` is a stored range that contains the value's range. It is compared in microseconds. A stored time is
  then its own range and not its whole day. A date-only `co` value is read as a UTC day and compared to the
  microsecond. That is an exception to R219. An open end of a Period is open. `po` is an overlap of the two ranges. A
  Period and a Timing are left out of `eq` and `ne`. A TIMESTAMP is one point. It is left out of `co`.
- **R245** A path left out of a `_filter` test under an odd number of NOTs is an error, `not-in-sql`. Leaving it out
  there would find more. So is any other warning that the test gives. A note is allowed.
- **R246** A chain in `_filter` is a semi-join as in R218. A bracket on a chain step holds on the same target record as
  the rest. A filter-only name of the R4 page tests its bracket and the name after it on one element. The element is
  the run of first steps that the paths of its children share, ending at a repeating step. It has no SQL where its
  children have no parameters or no shared element. It has none in STU3 or R5.
- **R247** With the stream option every table the SQL reads is the view of current versions that Google's stream
  keeps. The view of a type is the type followed by `View`, such as `PatientView`. The main table, the chain and
  `_has` semi-joins, the compartments and the breakdowns all read views. A column list for a stream lists the views.
  The columns of a view count for its type.
- **R248** The view leaves out a resource whose latest version is a delete. The SQL adds no condition for deletes.
  Google adds a tag to every version. It has no system. Its code is `CREATE`, `UPDATE` or `DELETE`. The view keeps
  these tags. In stream mode a `_tag` search, `_tag:missing`, a sort and a group by `_tag` skip every tag with no
  system and one of those codes. The codes are constants of the code. They are never values of the request. A user's
  own tag with no system and one of those codes is skipped too. The owner accepted that.
  Google's view leaves out an id whose latest version has any tag with the code `DELETE`, whatever its system. A live
  resource with a user tag whose code is `DELETE` is left out by Google's view. Stream mode does not find it.
- **R249** The STU3 and R5 layouts come from the generator that made R4's. Where Google's export of a version differs,
  check 5 says so and the generator follows it. R5's `integer64` is INT64. R5's CodeableReference is a struct of
  `concept` and `reference`, as its definition has it. Its `reference` has the fields of a Reference to any type:
  `resourceId` and no typed ids, whatever targets the element allows. A search by id or URL through it has no SQL, as
  on any such Reference. STU3's Money is a profile of Quantity with Quantity's fields. It is searched as a Quantity.
  STU3's Reference has no `type`. STU3 has no column for a resource held in an element, such as
  `Parameters.parameter.resource`. R5's `Bundle.issues` holds an OperationOutcome. Its column has that resource's
  columns.
- **R250** Modifiers and parameters that only R5 has get no SQL unless a later plan adds it. They are `:code-text`,
  `:text-advanced`, `:above` and `:below` on a reference and the parameter `_in`. Each is `not-in-sql`. An include
  with `:iterate` has no SQL in any version. It is refused as every include is.

## Tests

- **R165** The R4 search page is the source of its examples, section by section. Every section has a line in
  `docs/r4-coverage.md`.
- **R166** The English for each example is what a person would type, not what fits the parser.

## Changes of this round

- **R212** See R131. **R213** see R184. **R215** see R32. **R216** see R157.
- **R214** A later word of a parameter name with a capital that the first word does not have (`address State Street`)
  gets a warning that suggests the quoted value, such as `address "State Street"`.
