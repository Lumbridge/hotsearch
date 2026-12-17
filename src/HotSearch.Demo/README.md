# Hotsearch demo site

Three pages. The demo, `index.html`, is where a person who has not used Hotsearch tries it with guided examples. The
everyday tool, `tool/index.html`, is for people who use it every day. Both run the same translator. The library itself
runs in the browser (Blazor WebAssembly). There is no server part. The
command line page, `command-line/index.html`, is plain HTML: how to install and use `hotsearch` in a terminal. The
content security policy of each page makes the browser block requests to other sites.

## How the pages look

- English is written on white, in dark ink. A FHIR query is on pink, like the copy under a carbon form, in blue
  typewriter text. Nothing else is on pink.
- The dotted line between the halves is where the translation happens. A round arrow on it points from what you write
  to what you get. On the demo, the heads "English" and "FHIR query" choose the side you write in. The arrow turns the
  translation around. On the tool, the box stays on the left: while it holds a query its half turns pink and the
  answer's half white. There the arrow swaps the answer into the box.
- Every page has the same bar: the demo (Examples), the tool, the command line page and the source on GitHub, with
  GitHub's logo. On the demo, links under the translator go to each section of examples. After you pick one, "Back to
  the example" goes back.
- On the command line page, a run of `hotsearch` is a row of the two halves: the command in the half of the language it
  is given, with the arrow pointing to what it prints. A test runs each one and checks that it prints what the page
  shows.
- "Dark" at the end of the bar turns the pages dark: the English on a dark slate, the query on a deep rose. Until it is
  pressed, the pages follow the device's setting; after, the browser keeps the choice for every page.

Run it:

```
dotnet run --project src/HotSearch.Demo
```

Then open the address that it prints. To choose the address, add `--urls http://localhost:5820`. For the tool, open
`tool/index.html` at that address: this development server answers `tool/` with the demo's page, while a static web
server, such as GitHub Pages, answers it with the tool. The same goes for `command-line/index.html`.

## The everyday tool

- One box. A query or a URL is explained, anything else is translated: the text is read as "Auto" until English or Query is chosen.
- Copy the query. Once your server's address is set, you can copy a URL or a curl command too. A `'` in a curl
  command is written `%27`: that way the same command works in bash, zsh and PowerShell 7.
- Your server: its address and its capability statement (the JSON of `[base]/metadata`) from a file or pasted. Every
  query is checked against it. The search parameters are marked by what it lists. The Google Cloud Healthcare check
  is a choice there too.
- Keys: `/` goes to the box, `Esc` clears it, `Ctrl+Enter` copies the first result, `Alt+1` to `Alt+9` picks a
  meaning.
- BigQuery SQL: "BigQuery SQL" in "Form of the query" writes the SQL for the tables that the Google Cloud Healthcare
  API exports. It is for R4. The BigQuery panel has the dataset and two files: column mappings (JSON) and the column
  list of the dataset. Each is loaded from a file or pasted. The page reads them in the browser and sends nothing. A file
  that is not good is named in the panel and no SQL is shown until it is fixed.
- Kept in the browser's local storage: the FHIR version, the form of the query, the Google choice, the server's address
  and its capability statement. The SQL setup is kept too: the dataset, the column mappings and the column list. Never a
  text. Recent searches are in the page's memory only. They are gone when it is
  closed or reloaded.

Make the static files:

```
dotnet publish src/HotSearch.Demo -c Release -o artifacts/demo
```

`artifacts/demo/wwwroot` is the whole site. Any static web server can serve it, also from a folder of a site. The
server must send `.wasm` files as `application/wasm`. The first visit downloads about 3 MB when the server uses the
`.br` files that are next to the others. It downloads about 10 MB when it does not.

On GitHub, `.github/workflows/pages.yml` tests and publishes the site to GitHub Pages each time that the library or the
demo changes on `main`. It starts to do that when Pages is turned on: Settings, Pages, Source: GitHub Actions.

## Where things are

| File | What it has |
|---|---|
| `Guide.cs` | The guided examples. To add one, add a line with the text and what it gives. A test checks every line. |
| `Workbench.cs` | What the translator on the page does, without the browser. |
| `Tool/*.cs` | The tool without the browser: the guess, the URL and curl, the server's statement, the recent list. |
| `Tool/*.razor`, `wwwroot/tool` | What the tool looks like. |
| `wwwroot/command-line` | The command line page. Its runs are checked by `tests/HotSearch.Tests/Cli/CommandLinePageTests.cs`. |
| `wwwroot/app.css`, `wwwroot/theme.js` | The colours, light and dark, named once at the top; and the switch between them. A test checks that every colour reads on its background, in both. |
| `Marks.cs`, `QueryParts.cs` | The words to underline and the parts of a query. |
| `*.razor`, `wwwroot` | What the page looks like. |

A text on the page can be at most 500 characters. An ambiguous text that links three or more records can still make the
page stop for a few seconds.
