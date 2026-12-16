# Hotsearch demo site design

Date: 2026-12-16. Status: approved in conversation. Size: a small change (one new project, no change to the library).

Items marked **(call)** were decided while writing this document and were not discussed first.

## Intent

A page that shows what Hotsearch does by letting a person use it. It is for people who have not used Hotsearch. Who
exactly was asked and not answered, so the page explains FHIR search in one sentence and then goes straight to the
translator **(call)**.

## Goals

1. The real translator is at the top of the page. Results change as you type.
2. Both directions: English to query, and query to English.
3. It shows what makes Hotsearch different, not only translation: readings for text with more than one meaning,
   warnings, notes, suggestions, errors that name the words, and the Google Cloud Healthcare check.
4. Guided examples below the translator. Clicking one loads it.
5. Nothing that a person types leaves the page.

## Non-goals

- Sending a query to a server, or showing made-up results.
- Putting the site online. The repository is private, and publishing is the owner's decision.
- Reading a capability statement in the page. The command line does that.
- Links that hold the text. A text can contain patient details, and a URL ends up in histories and logs **(call)**.

## Anti-goals

- An example on the page that no longer does what the page says. Every example is run by the real library in the page,
  and a test checks each one.

## Approaches

1. **A static Blazor WebAssembly site. Chosen.** The library runs in the browser, so there is no server and no text is
   sent. The cost is a download of about 3 MB before the translator works.
2. **A page with a server behind it.** A faster first load, but it needs hosting, and the text goes over the network.
3. **A static page with recorded results.** Nothing to load, but nobody can type their own text.

Measured before building: in a browser the slowest of 14 sentences took 61 ms the first time, and most repeats took
under 10 ms. Compiling ahead of time more than doubled the download with no gain that a person would
notice, so the site does not do that **(call)**.

## What a person sees

English is always on the left, on white. The query is always on the right, on pink, like the copy under a carbon form.
The first row is the translator. The guided examples go on below in the same two columns. On a phone the query goes
under the English.

- **Translator:** a choice of direction; the text, with the words behind each message underlined; the query as
  readable, percent-encoded or POST; a copy button; the FHIR version (STU3 and R5 marked as less tested); the Google
  check.
- **Messages:** errors, warnings and notes, each with the words it is about and buttons that apply its suggestions.
- **Readings:** each query with its English and a button that uses that English.
- **Guided examples:** simple searches, linked records, includes and results, more than one meaning, warnings, what
  FHIR cannot search for, versions, and queries to explain.
- **Limits:** it writes queries and does not send them, it does not turn words into codes, and dates use your clock.
- The line that HL7 does not endorse the project.

A text can be at most 500 characters on the page **(call)**.

Known limit: an ambiguous text that links three or more records, such as `patients` and then `with a condition with code
C` four times, makes the page stop for seconds, and for most of a minute when there are more. The time goes to the
English of each reading, in the library (Task 13 of the build plan, fix round 1). The limit on the length does not
prevent it. Check it again when that fix is in.

## Constraints

- The library stays without package dependencies and does not change.
- No request to another site: no web fonts, analytics or CDN.
- "FHIR" is not in the product name. Keyboard use, visible focus, and text contrast of at least 4.5 to 1.
