# Everyday Tool Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** A second page of the demo site, at `tool/`, for everyday use: one box, a large result with URL and curl, the
user's own server, its search parameters, and recent searches.

**Architecture:** The page is a second static shell (`wwwroot/tool/index.html`, `<base href="../">`) of the same
Blazor WebAssembly app; `App` renders the tool when the address ends in `tool/`. Logic without the browser lives in
`src/HotSearch.Demo/Tool/*.cs` and in `Workbench`, with xUnit tests. Razor components and a tool stylesheet draw it.

**Tech Stack:** .NET 10, Blazor WebAssembly, xUnit, plain JavaScript in `wwwroot/app.js`.

**Spec:** `docs/superpowers/specs/2026-12-16-everyday-tool-design.md`

## Global Constraints

- The library (`src/HotSearch`) does not change.
- No request to another site: no web fonts, analytics or CDN. `tool/index.html` has the demo's content security policy.
- Only these are kept in local storage: the version, the form, the Google choice, the server's address and its
  capability statement. Texts are never kept; recent searches live in memory only.
- Keyboard use, visible focus, and text contrast of at least 4.5 to 1.
- C# under `src/HotSearch.Demo/Tool/` uses the namespace `HotSearch.Demo.Tool`. Comments and copy follow the
  project's plain style: short sentences, no jargon.

## Review Focus

- A text that could be either: `Patient`, `patients with value = 5`, `Patient?name=Smith Jones`, a pasted absolute URL.
  The guess must follow the spec's rule exactly (Task 1 tests).
- An address with a trailing `/`, a query string, spaces or another scheme (Task 1 tests).
- A capability statement that is not JSON, not a statement, or for another FHIR version: a clear error, or the
  library's version warning, and never a crash (Task 2 tests).
- The POST form with a server: the URL is the POST path, and curl sends the body (Task 1 tests).
- Local storage that is blocked or full: the page still works and says the statement is kept until the tab closes
  (Task 3, checked by hand in the browser).

---

### Task 1: Guess, address, URL and curl, recent list

**Files:**
- Create: `src/HotSearch.Demo/Tool/Guess.cs`, `Tool/ServerAddress.cs`, `Tool/Commands.cs`, `Tool/Recent.cs`
- Test: `tests/HotSearch.Demo.Tests/ToolTests.cs`

**Interfaces:**
- Produces:
  - `public static class Guess { public static Direction Of(string text); }`
  - `public static class ServerAddress { public static string? Normalize(string text); }` (null when not usable)
  - `public static class Commands { public static string Url(string address, SearchQuery query, bool post); public static string Curl(string address, SearchQuery query, bool post); }`
  - `public sealed record RecentText(string Text, Direction Direction);`
    `public sealed class Recent { public const int Max = 20; public IReadOnlyList<RecentText> Items { get; } public void Add(string text, Direction direction); public void Clear(); }`

- [ ] **Step 1: Write the failing tests**

```csharp
[Theory]
[InlineData("Patient?name=Smith", Direction.ToEnglish)]
[InlineData("  Patient?name=Smith Jones ", Direction.ToEnglish)]
[InlineData("https://example.org/fhir/Patient?name=Smith", Direction.ToEnglish)]
[InlineData("http://example.org/Patient", Direction.ToEnglish)]
[InlineData("GET [base]/Patient?name=Smith", Direction.ToEnglish)]
[InlineData("POST Patient/_search", Direction.ToEnglish)]
[InlineData("[base]/Patient", Direction.ToEnglish)]
[InlineData("/Patient?name=Smith", Direction.ToEnglish)]
[InlineData("name=Smith", Direction.ToEnglish)]
[InlineData("patients named Smith", Direction.ToQuery)]
[InlineData("Patient", Direction.ToQuery)]
[InlineData("patients with value = 5", Direction.ToQuery)]
[InlineData("", Direction.ToQuery)]
public void The_guess_follows_the_rule(string text, Direction expected) => Assert.Equal(expected, Guess.Of(text));

[Theory]
[InlineData("https://example.org/fhir/", "https://example.org/fhir")]
[InlineData("  http://localhost:8080/fhir  ", "http://localhost:8080/fhir")]
[InlineData("https://example.org", "https://example.org")]
[InlineData("ftp://example.org", null)]
[InlineData("example.org/fhir", null)]
[InlineData("https://example.org/fhir?x=1", null)]
[InlineData("https://exa mple.org", null)]
[InlineData("", null)]
public void An_address_is_http_without_a_slash_at_the_end(string text, string? expected) =>
    Assert.Equal(expected, ServerAddress.Normalize(text));

private static readonly SearchQuery Query = new("Patient?name=O'Brien", "Patient?name=O%27Brien", "Patient/_search", "name=O'Brien");

[Fact] public void A_url_has_the_encoded_query() =>
    Assert.Equal("https://x.org/fhir/Patient?name=O%27Brien", Commands.Url("https://x.org/fhir", Query, post: false));

[Fact] public void A_post_url_has_the_post_path() =>
    Assert.Equal("https://x.org/fhir/Patient/_search", Commands.Url("https://x.org/fhir", Query, post: true));

[Fact] public void Curl_gets_json() =>
    Assert.Equal("curl -H 'Accept: application/fhir+json' 'https://x.org/fhir/Patient?name=O%27Brien'",
        Commands.Curl("https://x.org/fhir", Query, post: false));

[Fact] public void Curl_posts_the_form_body_without_a_single_quote() =>
    Assert.Equal("curl -X POST -H 'Accept: application/fhir+json' -H 'Content-Type: application/x-www-form-urlencoded' "
        + "--data 'name=O%27Brien' 'https://x.org/fhir/Patient/_search'",
        Commands.Curl("https://x.org/fhir", Query, post: true));

[Fact] public void Recent_is_newest_first_without_repeats_and_at_most_20()
{
    var recent = new Recent();
    for (var i = 0; i < 25; i++) recent.Add($"patients named P{i}", Direction.ToQuery);
    recent.Add("  patients named P20 ", Direction.ToQuery);
    recent.Add("   ", Direction.ToQuery);

    Assert.Equal(Recent.Max, recent.Items.Count);
    Assert.Equal("patients named P20", recent.Items[0].Text);
    Assert.Equal("patients named P24", recent.Items[1].Text);
    Assert.Single(recent.Items, r => r.Text == "patients named P20");
    recent.Clear();
    Assert.Empty(recent.Items);
}
```

- [ ] **Step 2: Run** `dotnet test tests/HotSearch.Demo.Tests --filter ToolTests` — expected: build fails, the types do not exist.

- [ ] **Step 3: Implement the four types.** `Guess.Of`: trim; query when it starts (ordinal) with `http://`,
  `https://`, `GET `, `POST `, `[base]` or `/`, or matches `\A[A-Za-z_$][A-Za-z0-9_$-]*\?`, or has an `=` before its
  first space (or has `=` and no space); else English. `ServerAddress.Normalize`: trim, `Uri.TryCreate` absolute,
  scheme http or https, non-empty host, no query, no fragment, no space; drop trailing `/`. `Commands`: replace `'`
  with `%27` in the URL and body. `Recent.Add`: trim; ignore blank; remove an equal text (ordinal); insert first; cut
  to `Max`.

- [ ] **Step 4: Run** the same command — expected: all pass.

- [ ] **Step 5: Commit** "Add the guess, the address, the URL and curl, and the recent list of the tool".

### Task 2: The user's server

**Files:**
- Create: `src/HotSearch.Demo/Tool/ServerStatement.cs`
- Modify: `src/HotSearch.Demo/Workbench.cs`
- Test: `tests/HotSearch.Demo.Tests/ServerStatementTests.cs`, `tests/HotSearch.Demo.Tests/WorkbenchTests.cs`

**Interfaces:**
- Produces:
  - `public sealed class ServerStatement { public static ServerStatement Read(string json); public ServerProfile Profile { get; } public string Name { get; } public string? FhirVersion { get; } public bool? Supports(string resourceType, string code); }`
    `Read` throws `ArgumentException` with the library's message (never the text). `Name` is the first of
    `software.name`, `name`, `title`, `implementation.description`, else `"your server"`. `Supports` is null when the
    statement does not list the type's parameters, true when the code is in the type's `searchParam` names or
    `rest.searchParam` names, false otherwise; false for every code when the statement lists resources but not this one.
  - `Workbench.Server` (`ServerProfile?`): checked together with Google when `CheckGoogle` is on (`Server.With(google)`).
    `Result.ServerChecked` is true when either was checked.
  - `Result.Search` (`SearchQuery?`, init): the query of a Done translation. `Result.ResourceType` (`string?`, init):
    the type of the search (a `TypeScope`'s type, or a `CompartmentScope`'s type) for Done, the first reading for
    Ambiguous, and the explained request.

- [ ] **Step 1: Write the failing tests**

```csharp
// ServerStatementTests
private const string Statement = """
    {"resourceType":"CapabilityStatement","fhirVersion":"4.0.1","software":{"name":"Test server"},
     "rest":[{"mode":"server","searchParam":[{"name":"_id"}],
              "resource":[{"type":"Patient","searchParam":[{"name":"name"},{"name":"birthdate"}]},{"type":"Observation"}]}]}
    """;

[Fact] public void It_reads_the_name_and_version()
{
    var s = ServerStatement.Read(Statement);
    Assert.Equal("Test server", s.Name);
    Assert.Equal("4.0.1", s.FhirVersion);
}

[Theory]
[InlineData("Patient", "name", true)]
[InlineData("Patient", "_id", true)]
[InlineData("Patient", "gender", false)]
[InlineData("Observation", "code", null)]
[InlineData("Encounter", "date", false)]
public void It_says_which_parameters_the_server_lists(string type, string code, bool? expected) =>
    Assert.Equal(expected, ServerStatement.Read(Statement).Supports(type, code));

[Theory]
[InlineData("not json", "not valid JSON")]
[InlineData("""{"resourceType":"Patient"}""", "not a CapabilityStatement")]
public void A_text_that_is_not_a_statement_is_an_error(string json, string expected) =>
    Assert.Contains(expected, Assert.Throws<ArgumentException>(() => ServerStatement.Read(json)).Message);

// WorkbenchTests
[Fact] public void The_server_check_uses_the_statement()
{
    var bench = With("patients with gender male");
    bench.Server = ServerStatement.Read(Statement).Profile;
    Assert.True(bench.Result.ServerChecked);
    Assert.Contains(bench.Result.ServerMessages, m => m.Text.Contains("gender"));
}

[Fact] public void A_statement_of_another_version_warns() { /* bench.Version = R5, Server from Statement (4.0.1): a warning whose text has "R4" */ }

[Fact] public void A_result_has_the_query_and_its_type()
{
    var result = With("patients named Smith").Result;
    Assert.Equal("Patient?name=Smith", result.Search!.Readable);
    Assert.Equal("Patient", result.ResourceType);
    Assert.Equal("Observation", With("Observation?patient=23", Direction.ToEnglish).Result.ResourceType);
}
```

- [ ] **Step 2: Run** `dotnet test tests/HotSearch.Demo.Tests` — expected: build fails.
- [ ] **Step 3: Implement** `ServerStatement` (System.Text.Json for name, version and parameter names; the profile
  from `ServerProfile.FromCapabilityStatement`), and the `Workbench` and `Result` additions.
- [ ] **Step 4: Run** the same command — expected: all pass, the old tests too.
- [ ] **Step 5: Commit** "Check a search against the user's own server".

### Task 3: The page

**Files:**
- Create: `src/HotSearch.Demo/wwwroot/tool/index.html`, `wwwroot/tool/tool.css`, `Tool/ToolPage.razor`,
  `Tool/ServerPanel.razor`, `Tool/ParameterList.razor`, `Tool/RecentList.razor`, `Tool/Settings.cs` (the kept
  settings: load and save through JS)
- Modify: `App.razor`, `_Imports.razor` (`@using HotSearch.Demo.Tool`), `wwwroot/app.js`, `wwwroot/index.html`
  (a link to the tool in the header), `src/HotSearch.Demo/README.md`

**Interfaces:**
- Consumes: Tasks 1 and 2; `Editor`, `Messages`, `QueryText` from the demo.
- Produces in `app.js`: `hotsearch.kept(key) -> string|null`, `hotsearch.keep(key, value|null) -> bool` (false when
  the browser refuses), `hotsearch.keys()` (installs the document key listener once).

- [ ] **Step 1: The shell.** `tool/index.html`: the demo's head (same CSP), `<base href="../">`, `app.css` and
  `tool/tool.css`, title "Hotsearch tool", a loading line, the HL7 line and "What you type stays in this page. Your
  server's address and capability statement are kept in this browser." `App.razor` renders `ToolPage` when
  `Nav.ToBaseRelativePath(Nav.Uri)` without query and fragment starts with `tool`.
- [ ] **Step 2: The page.** As the spec's "What a person sees": the box always left, the result always right; Read as
  Guess / English / Query; copy buttons with `data-key="copy"` on the first; a Clear button with `data-key="clear"`;
  each reading's button with `data-reading="n"`; the server panel as a `<details>`; the parameters panel with a type
  choice that follows `Result.ResourceType` until changed, a filter, and "on your server" / "not listed" marks from
  `Supports`; Recent, added to on each copy. The keys: `/` focuses `#text` unless an input has focus, Esc in `#text`
  clicks clear, Ctrl+Enter clicks `[data-key=copy]`, Alt+digit (by `event.code`) clicks `[data-reading=n]`.
- [ ] **Step 3: Run it.** `dotnet run --project src/HotSearch.Demo --urls http://localhost:5820`, open
  `http://localhost:5820/tool/` in the browser pane. Check: English and a pasted URL both give a result; the three
  copy buttons with and without an address; a statement from a file and pasted, its error, Forget; the parameters
  panel; Recent; every key; a phone width; and that the demo still works and links to the tool. Reload: settings
  stay, texts and Recent are gone.
- [ ] **Step 4: Publish check.** `dotnet publish src/HotSearch.Demo -c Release -o <scratch>`, and
  `dotnet test HotSearch.slnx` — expected: publish succeeds, all tests pass.
- [ ] **Step 5: Commit** "Add the everyday tool page".
