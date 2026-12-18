# English in the colours of its query

## Intent

The site shows a query in colours: the type, the parameter names, the prefixes and the values. English has no
colours. A word of the English gets the colour of the part of the query that it gives. In
`patients named Smith born after 1980`:

| Words | Part of `Patient?name=Smith&birthdate=gt1980` | Colour |
|---|---|---|
| patients | `Patient` | type |
| named, born | `name`, `birthdate` | name |
| after | `gt` | prefix |
| Smith, 1980 | `Smith`, `1980` | value |
| other words (*with*, *and*, *or*) | none | plain |

The colours go on the English in the box and on the examples of the Try list and its fold. A query in the box gets
the colours of the answer's query.

## Goals

- A person sees which words the library read as what. A word that it did not read keeps no colour. A misspelt
  type stays plain.
- English and its query read as one thing: the same four colours mean the same four parts.
- The box keeps its caret, its selection and its wavy underlines.

## Non-goals

- No colours for joining words, modifiers (*not*, *exactly*), sorts, includes and page sizes beyond the types,
  names and values in them.
- No colours in the meanings of the answer side. They can come later.
- No change to the command line.

## Anti-goals

- A word coloured as something that the search does not have. A colour has to come from the search.
- A caret that is out of line with the text. Colours change only the colour of the text, never its weight or its
  width.

## Approaches

1. **The library says which words gave which part. Chosen.** Only the library knows that *born* is the birth date.
   It already knows the types, the parameters and the values of each reading. It compares the words with that
   search and gives a list of spans, each with a role.
2. **Word lists in the site.** Cheap but blind. It would colour *with* or *born* whatever they meant. It can't say
   which parameter *named* is. Dropped.
3. **Spans recorded by each clause as the parser reads.** Exact. But it touches some 25 parser files and the parse
   state, for a small gain over 1. Dropped.

## The library

- `public enum WordRole { Type, Name, Prefix, Value }`.
- `public sealed record WordSpan(int Start, int Length, WordRole Role)`: positions in the text as written, in
  order, with no overlaps.
- `Interpretation`, `Translation` and `BigQueryTranslation` get `IReadOnlyList<WordSpan> Words { get; init; } = []`.
  As init properties with a default they leave the records' constructors as they are.
- A new internal `WordRoles` finds the spans of one request from the tokens. From the left, at each token it takes
  the longest match of these, in this order:
  1. **Type:** a resource name or plural that the vocabulary knows, whose type is one of the request's types (the
     scope, a chain target, a `_has` source, an include, a reference value's type).
  2. **Name:** a parameter name that the vocabulary knows for one of those types, whose code the request uses (a
     criterion, a chain or `_has` step, a filter path, a sort key, an include, a group or measure of a
     breakdown). The words that the parser reads as parameters on their own count: *named* (name), *born* and
     *aged* (birthdate). *value* counts for any `value-*` code.
  3. **Prefix:** a comparison word of the parser, such as *after*, *over*, *at least*, *between*, when the request
     has a value with a prefix.
  4. **Value:** a quoted token; a code system name whose URL a value has; a number, date or unit word when the
     request has a number, date, quantity or near value; a word that equals a value of the request, case ignored.
- Ambiguous text: the spans of every reading, and only those that all readings share.
- Failed text: no spans.
- The cost is one tokenising and one pass over the tokens for each reading.

## The site

- `Result` gets `Words`. `Mark` gets `Role`. `Marks.Split` takes the messages and the spans and splits at both.
- **Box, English:** the echo behind the text box draws each span in its colour. The text box's own text is
  transparent with a visible caret. The echo already draws the text at the same place for the underlines.
- **Box, query:** the echo draws the query in the parts of `QueryParts`, in the colours of the answer's query.
- **While typing and on failure:** until the new text is translated, and when it fails, the spans of the last
  translation stay where the text has not changed. That is up to the first character that is different. So
  colours do not flash off at each key, and the words before a typo keep theirs.
- **Try list and fold:** each English example is drawn with its spans, which the library gives for the example
  when the page opens. If that is slow in the browser, the spans are worked out in a test and kept with the
  examples instead.
- The colours are those of `.query-text`: `--path`, `--name`, `--prefix`, `--value`. No bold in the box, so that
  the echo and the text box keep the same widths.

## Left to the builder

- The exact names in the code, and how `WordRoles` walks the request.
- Tests: the examples of the site, each with the words that it colours.
