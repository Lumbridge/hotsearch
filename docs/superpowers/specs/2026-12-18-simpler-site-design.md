# A simpler Hotsearch site

Date: 2026-12-18. Status: approved in conversation. Size: a project (the whole demo site, no change to the library).

Items marked **(call)** were decided while writing this document and were not discussed first.

## Intent

The owner: "the website needs a refactor, there's too much going on, needs to be simpler and more intuitive".

An audit from four angles (a first visit, daily use, how the pages fit together, visual density) found the same causes:

- Two translators. The home page ("Examples") and the Tool do the same job with different controls. A newcomer cannot
  tell which to use. The home page has three names: the wordmark, "Examples" in the bar and "demo" in the README.
- Too many controls at once. The home page shows 12 translator controls on its first screen. Three of them turn the
  direction around (the heads, the arrow and "Read it in English"). The version, the query form and the Google check
  are expert options.
- A long home page: 9 sections and 34 examples, about 8 screens. Each example already shows its answer, so picking one
  only scrolls back to the top. A "Back to the example" link exists to undo that jump.
- The split look everywhere: white and pink halves, a dotted line and round arrows on every page and every example row.

Someone who arrives from the README should get a query in seconds without reading anything first. Someone who uses it
every day keeps everything they use.

## Goals

1. One translator, on the home page. It is the Tool's one box that guesses English or a query.
2. The first screen holds the box, the answer and its copy buttons. Everything else is folded or further down.
3. Every setting is in one fold whose summary shows the current state.
4. A short "Try one" list of eight examples, one for each thing Hotsearch does. The other examples stay on the page,
   closed, and all stay tested.
5. One visual language. Pink is only behind query text. The page-wide halves, the dotted line and the arrows go (the
   owner's decision).
6. Fewer links in the bar. The old addresses keep working.

## Non-goals

- Any change to the library, the CLI or the BigQuery package.
- New features. Everything the Tool does today stays: the server's address, Copy URL and Copy curl, the capability
  statement check, the Google check, the BigQuery SQL and its setup, the search parameters, Recent and the keys.
- A router or links that hold the text.

## Anti-goals

- A daily user who loses a kept setting. The kept settings and their storage keys do not change.
- A first visit that overwrites a kept setting. The sample text goes in without touching the version or the Google
  check.
- The box jumping sides or losing its focus and caret while a person types.
- A request to another site. The content security policy stays the same on every page.
- A colour that fails 4.5:1 in light or dark.

## Approaches

1. **One translator. Chosen.** The Tool becomes the home page. Its settings fold away. The examples become a short
   list under it. It fixes the cause all four reviews named (two translators). It is the largest change but mostly
   deletion.
2. **Strip in place.** Keep both translators and cut each page hard. Less disruptive, but a visitor still has to choose
   between two pages that now look alike and differ in features. Rewriting both costs nearly as much as merging them.
3. **Task first.** Arrange the site around three jobs with the fewest pages. Bold, but it drops 27 tested examples and
   the BigQuery setup from the site, and puts a BigQuery switch on every first screen.

Grafted from 2 and 3: the "Read as English." state line, the four-section BigQuery page with a test for its SQL, "Edit
this query", and a Try row that needs BigQuery SQL.

## Pages and the bar

- Pages: `index.html` (the translator), `command-line/index.html`, `bigquery/index.html`. `tool/index.html` becomes a
  page that sends people to the home page.
- The heads of the three pages keep their tags for search engines: the canonical link, the Open Graph tags, the
  home page's schema.org description and its Google verification. The descriptions follow the new lead.
- The bar on the three pages: the wordmark "Hotsearch" (`href="./"`, the current page on the home page) | Command line
  | BigQuery | Source (the GitHub logo, "(on GitHub)" for screen readers) | Dark. "Examples" and "Tool" go. On a phone
  the wordmark and Dark take the first line. The three links take the second.

## The home page, top to bottom

Static, in `index.html`:

1. The bar.
2. The h1 "Plain English to FHIR search and back" and one lead paragraph: "Write what you want from a FHIR server and
   get the search for it. Paste a search to read it in English. It runs in your browser." The paragraph on FHIR and the
   `.about` column go.
3. The app's place. While the app loads it shows the loading line and bar as today, and the noscript line.

The app (`Translator.razor`):

4. **The work row.** Two columns from a width of 56rem, one column below. The order in the page is box, answer, notes.
   On a wide screen the notes sit under the box they explain and the answer column does not move.
   - **The box.** The label "Search in English or paste a query" (`for="text"`), the text box (`id="text"`, placeholder
     "patients named Smith"). Each time the page opens it holds `Guide.First`, as the old home page did. Where the pointer
     can hover, the focus is in the box with the text selected. On a phone the box is not focused, so the keyboard does
     not open. While the box still holds the untouched sample, focusing it selects the sample. Either way the first key
     replaces it **(call)**.
     While it holds a query its class is `is-query`: mono text. Only the class changes. The
     box never moves.
   - Under the box one quiet line, only while there is text: "Read as English." with the link-button "Read it as a
     query instead" (or "Read as a query." with "Read it as English instead"). "Clear" is at the right of that line
     (`data-key="clear"`, `aria-keyshortcuts="Escape"`).
   - **The notes** (`id="messages"`, the box's `aria-describedby`): errors, warnings and notes as today. Each fix is a
     quiet button 'Use "…"', at most four. Then "In other words: …" when the text is English.
   - **The answer.** A small caption names it: "FHIR query", "In English" or "BigQuery SQL", with " · STU3" or " · R5"
     when the version is not R4. A query (syntax-coloured) or SQL is in mono. English is in the sans. Empty: "The query shows here."
     or "The English shows here." Ambiguous: "This can mean 2 things. Pick the one you mean." and an ordered list. Each
     item has its English as a button (`data-reading`, title "Alt+n"), its query and its notes. Failed:
     "No query. The error says why." When the text needs SQL, the link "Show the BigQuery SQL" follows.
   - **The copy row.** Without a server address: **Copy query** (filled, `aria-keyshortcuts="Control+Enter"`) and
     **Edit this query**. With an address: **Copy URL** (filled), **Copy curl**, **Copy query** and **Edit this query**.
     For a query in the box: **Copy** (filled) and **Edit it in English**. For SQL: **Copy SQL**, then, without a
     dataset, "Add your dataset to write its name in the SQL." whose link opens Settings at the dataset field. While the
     answer is SQL its caption has the link "Show the FHIR query", which goes back to the last FHIR form.
   - **The check line**, only when a server or Google is checked: "As far as Hotsearch knows, your server supports
     everything in this query." (or names Google Cloud Healthcare). Otherwise the check's messages.
5. Under the work row, in this order (The look says how they sit):
   1. **Settings**, a `details` element. Its summary always shows the state, such as "Settings: R4 · readable · no
      server". The form is readable, encoded, POST or BigQuery SQL. The server is its host or "no server". "Google
      check" is added when it is on. Inside, each group has a visible legend:
      - FHIR version (a select).
      - Answer: FHIR query | BigQuery SQL.
      - Query form: Readable | Encoded | POST, while the answer is a FHIR query.
      - Your server: one sentence ("Add your server's address to copy a URL or a curl command. Add its capability
        statement to check each query against it."), the address, the capability statement (a file or pasted), "Also
        check against Google Cloud Healthcare" and "Forget this server".
      - BigQuery, only while the answer is SQL: one sentence with a link to the BigQuery page, the dataset, streamed
        tables, the column mappings and the column list (each a file or pasted) and "Forget this setup".
      - No closing line: the footer covers it.
   2. **Search parameters**, a `details` element. Its summary reads "Search parameters of Patient (36)", or "Search
      parameters" when there is no type. Inside: the type, the filter and the list with its "on your server" marks.
   3. **Recent**, only once it has items: its heading, the list and "Clear the list". In the page's memory only.
   4. **Try one**: eight rows. Each row is its text as a button with a quiet label after it:
      - conditions with code SNOMED 44054006 (a coded search)
      - observations for patients named Smith (linked records)
      - patients born after 01/02/1980 (two meanings)
      - patients with gender male or born after 1980 (a warning)
      - pateints named Smith (a slip with a fix)
      - diabetic patients (names are not codes)
      - Patient?gender=female&birthdate=ge1980&birthdate=le1990 (read a query, in mono)
      - how many patients by gender (needs BigQuery SQL)
   5. **More examples (27)**, a closed `details` element with five groups, each a small heading and its rows: Find
      records and follow links; Choose what comes back; Meanings, warnings and errors (with the old first sample,
      "patients whose gender is not male"); Read a query; Other versions and servers. Each row is its text as a button. A tag says "STU3", "R5" or "Google check" when the example needs one.
      No answer is worked out ahead of time.

Static again:

6. "What it leaves to you": the four points of today.
7. "Use it in your code or a terminal": `dotnet add package HotSearch` with a link to the package,
   `dotnet tool install --global HotSearch.Cli` with a link to the Command line page, and one line that points to the
   BigQuery page.
8. The footer band: the keys in one line ("/ goes to the box. Esc clears it. Ctrl+Enter copies. Alt+1 to Alt+9 picks
   a meaning."), hidden where the pointer cannot hover; "Everything stays on your machine."; the HL7 line.

A text sketch of the first screen on a wide screen:

```
Hotsearch                  Command line   BigQuery   Source ↗   Dark

Plain English to FHIR search and back
Write what you want from a FHIR server and get the search for it. ...

Search in English or paste a query      FHIR query
┌─────────────────────────────────┐     ░ Patient?name=Smith&birthdate=gt1980 ░
│ patients named Smith born after │     [Copy query]  [Edit this query]
│ 1980                            │
└─────────────────────────────────┘
Read as English. Read it as a query instead            Clear

▸ Settings: R4 · readable · no server
▸ Search parameters of Patient (36)

Try one
  conditions with code SNOMED 44054006       a coded search
  …
▸ More examples (27)
```

On a phone the same order runs in one column: the box, its line, the answer and the copy row, the notes, then the rest.

## The words

The owner finds the text too verbose. Every visible text is the shortest that is still true. The mockup's words win
over longer ones quoted above:

- Lead: "Type what you want. Get the query. Paste a query to read it."
- Under the box: "Reading as English" with "Read as a query" (or "Reading as a query" with "Read as English"), and
  "Clear".
- Buttons: "Copy" and "Edit". With a server address: "Copy URL", "Copy curl", "Copy query" and "Edit".
- Try labels: coded search, linked records, two meanings, a warning, a typo, needs a code, read a query, BigQuery
  SQL.
- Footer: "Everything stays on your machine."
- "What it leaves to you" and "Use it in your code or a terminal" are a few words each, or go where a link says it.
- The command line and BigQuery pages: each section as short as its commands allow.

Library messages (errors, warnings, notes, readings) are the library's and do not change.

## Behaviour

- One box guesses English or a query (`Guess`). The link under the box pins the other reading. Clear empties the box
  and goes back to the guess. "Edit this query" and "Edit it in English" are today's Swap.
- Picking a Try or More row puts the example in the box and sets the reading. An example changes the version or the
  Google check only when it needs one (it is tagged STU3, R5 or Google check). Otherwise the person's own settings stay
  as they are. Such a change is for this visit only and is not saved. The caption and the Settings summary show it
  **(call: an untagged example must not switch a person with a kept R5 to R4)**.
- After a pick, the work row comes into view when it is not in view (at once with reduced motion). The focus goes to
  the box where the pointer can hover. On a phone the box is not focused, so the keyboard does not open **(call)**.
- The sample goes in as text only, not with `Load`, so a kept version or Google check stays.
- With SQL chosen and a query in the box, the answer is the English followed by the SQL, as in the Tool today
  **(call)**.
- The kept settings do not change: the version, the form (Readable, Encoded, Post or Sql), the Google check, the
  address, the statement, the dataset, streamed tables, the mappings and the column list. No typed text is kept.
- A bad BigQuery setup no longer stops a query being read in English. With SQL chosen and a query in the box, the
  English shows and the setup problem is a message. English to SQL with a bad setup still fails with the setup error.
- The keys stay: `/`, Esc, Ctrl+Enter and Alt+1 to Alt+9.
- The folds are native `details` elements. They are always in the page so that they keep their state while a person
  types.

## The command line page

One column. The h1 "Hotsearch on the command line". The lead replaces today's side notes, which were unclear (the
owner asked what they meant): "The same translator in a terminal. It turns plain English into a FHIR search and reads
a search back in English. It only writes the search. It never connects to a FHIR server." Then: "It needs .NET 10 on
Windows, macOS or Linux. On Windows you can also download a version that runs without .NET." No contents row. The sections keep their ids: Install, Both ways, More than one meaning, Other commands, Options,
Quoting, Output and exit codes. Other commands takes in "Many at once" and "Search parameters", and one line on
`hotsearch sql` that links to the BigQuery page. A run is a command block followed by what it prints. A printed query
is syntax-coloured. Printed English is plain. No arrows. The terminal blocks stay.

## The BigQuery page

One column. The h1 "Hotsearch for BigQuery" and today's lead, with today's first side note added to it: "The SQL is
one SELECT over a FHIR STU3, R4 or R5 export." The second side note goes: "Where to use it" says the same. No contents
row. Four sections:

1. From English to SQL: the paragraphs on links and breakdowns, and three pairs (how many patients; conditions with
   code SNOMED 44054006; how many patients by gender). The SQL keeps its lines and scrolls sideways when it is wide.
2. Where to use it: in the translator (Settings, BigQuery SQL, your dataset), in a terminal (`hotsearch sql` and its
   options) and in .NET (the code block).
3. Your own columns: the mappings and the column list, briefly, with a link to the package README.
4. Before you run it: the points of today, then the link to the coverage page.

Links to `tool/index.html` become `./`. A test runs each pair through the translator and checks the SQL shown.

## The old tool address

`tool/index.html` keeps the head of every page (the content security policy, `<base href="../">`, `theme.js`,
`app.css`) and adds `<meta http-equiv="refresh" content="0; url=./">`. Its canonical link is the home page's address.
It has no Open Graph tags. The sitemap lists the three pages only **(call)**. Its body says "The translator is now on the home
page." with a link to it. No bar and no Blazor. Kept settings carry over because the site is the same.

## The look

The owner picked direction C, "Terminal", from four mockups. The reference is
[2026-12-18-terminal-look.html](2026-12-18-terminal-look.html) next to this document: match it. It replaces the white
paper and pink carbon copy entirely.

- No side column on any page. Today a second column of notes floats beside each page's heading, apart from what it
  explains. Each page now opens with its heading and its lead, one under the other. Anything worth keeping from the side
  notes goes in the lead (the owner's request).
- Dark first, like a code editor: a graphite page, panes a shade darker, crisp 1px borders, compact spacing. The light
  mode is a soft light editor theme with the same roles retuned. The site opens dark. The switch in the bar turns it
  light and every page keeps that choice **(call: the owner picked the look in dark; a first visit no longer follows
  the device)**. A page whose script did not run is dark too. The switch keeps its markup (the bar test pins it) and
  looks like the mockup's switch.
- Type: a system sans for prose and controls. System mono ("Cascadia Code", "SF Mono", Menlo, Consolas) for the box
  while it holds a query, the query, SQL, commands and code.
- The query is syntax-coloured, as in the mockup: the resource type, the parameter names, the values and the
  separators each have their colour (`QueryParts` already splits a query into these kinds). SQL and printed output are
  plain mono.
- The translator is a split pane as in the mockup: the box on the left with its status line under it (the read-as
  line and Clear), the answer on the right with the copy buttons. One column on a phone.
- A problem in the box has a wavy underline in the colour of its message (error, warning, note).
- Layout: one column of at most 72rem, lined up with the bar. Prose keeps a 44rem measure. The work row has two
  columns from 56rem. As in the mockup, Settings and Search parameters hang under it side by side as one tray. The
  lists of examples have two columns from 64rem. Below 56rem everything is one column.
- Colour: the two palettes in `app.css` get new names for these roles (page, pane, bar, lines, text, muted text, focus,
  link, button, the syntax colours, error, warning, note). Light and dark name the same colours. No colour is written
  outside them. The contrast test's pairs follow the new names: text at least 4.5:1, marks at least 3:1.
- Controls: one filled primary button (the first copy button), quiet buttons, link-buttons, one segmented choice, one
  field style, one tag. A fold's summary has a turning marker. Controls keep a 2.5rem minimum height (a 2.5rem hit
  area where the mockup draws them smaller) and a visible focus ring.
- No uppercase letter-spaced labels. One footer band on every page. `tool/tool.css` folds into `app.css` and goes.

## What goes

The Examples and Tool links; the old home translator (its radio heads, Face, "Read it in English", "Turn it back into a
query", "Back to the example"); `Examples.razor` with its contents row, nine sections and answers worked out on load;
`Seam.razor` and every arrow; both rows of heads; the Auto/English/Query radio; the settings band and the panels above
the box; the Keys section; empty-state texts that say left or right; the page-wide halves, the dotted line and
`.flipped`; the contents rows of the docs pages; three of the six SQL examples of the BigQuery page (the coverage page
covers them); the scrolling helpers in `app.js` that only the old examples used.

## Code

In `src/HotSearch.Demo`:

- `App.razor` shows the one translator. Its tool check goes.
- `Tool/ToolPage.razor` becomes the root `Translator.razor`. The old `Translator.razor`, `Examples.razor` and
  `Seam.razor` go. New pieces: a settings fold, the server fields and the BigQuery fields (from the two panels, without
  their own headings and Done buttons) and the Try list.
- `Editor.razor` takes a flag for the `is-query` class. `Messages.razor` puts each fix inline. `ParameterList.razor`
  goes in its fold. `RecentList.razor` draws nothing while it is empty.
- `Guide.cs`: `First` becomes "patients named Smith born after 1980". `Try` holds the eight rows, with "how many
  patients by gender" new. `More` holds five groups of 27. Sections, their ids and their texts go. No text is in the
  guide twice.
- `Workbench.cs`: `Face` goes. The bad-setup fix above. `Load` and `Turn` stay.
- `Tool/*.cs` stays.
- `wwwroot`: the three pages and the stub as above. `app.css` is rewritten. `tool/tool.css` goes. The command line
  stylesheet gets the run and pair styles.

## Tests

- `PagesTests`: the bar and sitemap tests read the three pages. The bar test expects the wordmark as the current page
  on the home page. The policy and colour tests also read the stub. The test on example ids goes. New: the old tool address sends people to
  the translator.
- `ThemeTests`: the sheets it reads are `app.css` and the command line stylesheet.
- `GuideTests`: they read First, Try and More. The test that loading an example sets every choice but the form
  becomes: an example sets the version and the Google check only when it needs them. The id tests go. New: the Try list does what its labels say (every Try
  example is R4 without the Google check, the warning has a warning, "two meanings" gives two readings, the slip has a
  fix, the query row is read as a query, the SQL row needs SQL), and no text is in the guide twice.
- `WorkbenchTests`: the test of `Face` goes. New: a bad SQL setup still reads a query in English.
- `ToolTests`: unchanged.
- `CommandLinePageTests`: they follow the new markup of a run.
- New `BigQueryPageTests`: each pair gives the SQL shown.

## Docs

- `README.md`: one link to the site, which now has the one translator.
- `src/HotSearch.Demo/README.md`: three pages and the stub, the new look, one translator, Settings and the keys. The
  SQL works for STU3, R4 and R5.
- The earlier specs stay as they are.

## Order of work

Each step leaves the tests green and is pushed to `main`.

1. The Workbench fix and its test.
2. The one translator: its markup and CSS, the Guide, the Try list, Settings, the stub, the bar and the tests. Checked
   in light and dark at 375, 768 and 1440px.
3. The docs pages, their CSS and tests.
4. The READMEs.

## Constraints

- The library does not change. No web fonts, scripts or requests to another site.
- Keyboard use, visible focus and text contrast of at least 4.5:1 in light and dark.
- The site copy is terse: the fewest words that are still true (the owner: the text is "too verbose"). One short line
  where one will do. Cut what a person can infer. What is kept and where is one phrase: "Everything stays on your
  machine." The copy texts quoted in this document are the longest allowed, not targets. No clause is joined by a comma
  and a joining word.

## Left to the builder

- Exact spacing, sizes and colours within the palettes.
- How the new components are split and named.
- The wording of quiet labels and empty states, within the style above.
