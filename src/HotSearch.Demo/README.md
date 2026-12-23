# Hotsearch demo site

Four pages and one stub. The home page, `index.html`, has the translator: one box that turns English into a FHIR search
and reads a search back in English. The library runs in the browser (Blazor WebAssembly). There is no server part. The
command line page (`command-line/index.html`), the BigQuery page (`bigquery/index.html`) and the changelog
(`changelog/index.html`) are plain HTML.
`tool/index.html` is the old address of the tool: it sends people to the home page. The content security policy of each
page makes the browser block requests to other sites.

## How the pages look

- Like a code editor. The pages open dark. "Dark" at the end of the bar turns them light and the browser keeps that
  choice for every page.
- One column. The translator is a split pane: the box on the left, the answer on the right. On a phone they stack.
- A query is in mono and coloured by its parts: the resource type, the parameter names, the values and the
  separators. SQL and printed output are plain mono.
- A problem in the box has a wavy underline in the colour of its message.
- Every page has the same bar: Hotsearch, Command line, BigQuery, Changelog, the source on GitHub and Dark.
- On the command line page a test runs each command and checks that it prints what the page shows.

Run it:

```
dotnet run --project src/HotSearch.Demo
```

Then open the address that it prints. To choose the address, add `--urls http://localhost:5820`. Open
`command-line/index.html` and the other plain pages by their full names: this development server answers a folder with
the home page, while a static web server, such as GitHub Pages, answers it with the folder's page.

## The translator

- One box. A query or a URL is read in English. Anything else is turned into a query. "Read as a query" or "Read as
  English" under the box overrides the guess.
- "Try one" has a few examples that show what it can do. "More examples" has the rest.
- Copy the query. Once your server's address is set, you can copy a URL or a curl command too. A `'` in a curl
  command is written `%27`: that way the same command works in bash, zsh and PowerShell 7.
- Settings, in one fold: the FHIR version, the form of the query, the Google Cloud Healthcare check, your server's
  address and its capability statement (the JSON of `[base]/metadata`, from a file or pasted). Every query is checked
  against the statement. The search parameters are marked by what it lists.
- BigQuery SQL is the other answer under Answer in Settings. It is the SQL for the tables that the Google Cloud Healthcare API exports from a
  FHIR STU3, R4 or R5 store. Settings then has the dataset and two files: column mappings (JSON) and the column list of
  the dataset. Each is loaded from a file or pasted. The page reads them in the browser and sends nothing. A file that
  is not good is named in Settings. A query is still read in English while it is fixed.
- Keys: `/` goes to the box, `Esc` clears it, `Ctrl+Enter` copies the first result, `Alt+1` to `Alt+9` picks a
  meaning.
- Kept in the browser's local storage: the settings and the SQL setup. Never a text. Recent searches are in the page's
  memory only. They are gone when it is closed or reloaded.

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
| `Guide.cs` | The examples: the first text, "Try one" and "More examples". A test checks every line. |
| `Workbench.cs` | What the translator does, without the browser. |
| `Translator.razor`, `Editor.razor`, `TryList.razor` | The translator, its box and the examples. |
| `Tool/*.cs` | The guess, the labels, the URL and curl, the server's statement, the settings, the recent list. |
| `Tool/ServerFields.razor`, `Tool/BigQueryFields.razor`, `Tool/ParameterList.razor`, `Tool/RecentList.razor` | The parts of Settings, the search parameters and the recent list. |
| `wwwroot/command-line`, `wwwroot/bigquery` | The command line and BigQuery pages. The command line page's runs are checked by `tests/HotSearch.Tests/Cli/CommandLinePageTests.cs`. The BigQuery page's SQL is checked by `tests/HotSearch.Demo.Tests/BigQueryPageTests.cs`. |
| `wwwroot/changelog` | What changed in each release, newest first. A test checks that it starts with the version in the install lines of the main README. |
| `wwwroot/app.css`, `wwwroot/theme.js` | The colours, light and dark, named once at the top; and the switch between them. A test checks that every colour reads on its background, in both. |
| `Marks.cs`, `QueryParts.cs` | The words to underline and the parts of a query. |

A text on the page can be at most 500 characters. An ambiguous text that links three or more records can still make the
page stop for a few seconds.
