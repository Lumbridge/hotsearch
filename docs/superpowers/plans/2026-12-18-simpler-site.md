# A simpler Hotsearch site Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** One translator on the home page with its settings folded away, a short Try list, quieter docs pages and one
visual language: a code editor, dark first, with syntax-coloured queries.

**Architecture:** The Tool's page (`Tool/ToolPage.razor`) becomes the home page's `Translator.razor`. The old home
translator, the example sections and the arrows go. `tool/index.html` becomes a page that sends people home. The CSS is
rewritten around one column with a two-column work row.

**Tech Stack:** .NET 10, Blazor WebAssembly, xUnit, plain HTML and CSS, a little JavaScript in `wwwroot/app.js`.

**Spec:** `docs/superpowers/specs/2026-12-18-simpler-site-design.md`. Read it first. It fixes the copy, the order of
the page and the calls. This plan does not repeat them.

## Global Constraints

- The library (`src/HotSearch`, `src/HotSearch.BigQuery`, `src/HotSearch.Cli`) does not change.
- No request to another site: no web fonts, CDNs, analytics or scripts from elsewhere. The content security policy
  stays the same on every page.
- Keyboard use, visible focus (the 3px ring), controls at least 2.5rem high and text contrast of at least 4.5:1 in light
  and dark. The palettes keep their names and values.
- No typed text is stored. The kept settings and their keys in `Tool/Settings.cs` do not change.
- Site copy: plain short sentences, with no clause joined by a comma and a joining word (", and", ", so", ", but",
  ", or", ", then", ", yet").
- The heads of the three pages keep the canonical link, the Open Graph tags, the home page's schema.org description
  and its `google-site-verification` meta tag.
- Build: `dotnet build HotSearch.slnx -c Release`. Tests: `dotnet test HotSearch.slnx -c Release`. Both clean, no
  warnings (the solution treats warnings as errors).
- Commits: short imperative subject, no attribution lines.

## Review Focus

1. **A kept SQL form with a bad setup.** A daily user whose kept form is BigQuery SQL and whose mappings no longer parse
   lands on the home page. A query in the box must still show its English. English shows the setup error and the
   Settings summary says it needs a fix (Task 1, Task 3 tests).
2. **A fold closing while a person types.** Blazor must never render the `open` attribute of a `details` element, or
   each keystroke can close Settings (Task 4 test `No_fold_sets_its_open_attribute`).
3. **An untagged example switching a kept setting.** A person with a kept R5 picks a Try row. The version must stay R5
   (Task 2 test).
4. **The old addresses.** `/tool/`, `/tool/index.html` and a home address with an old section fragment such as
   `#find-records` must land on a working translator (Task 4 stub test and a browser check in Task 6).
5. **A long query on a phone.** A long `_has` query or SQL in its pane must wrap or scroll inside the pane at
   375px. It must never widen the page (browser check in Task 6).

---

### Task 1: A bad SQL setup still reads a query

**Files:**
- Modify: `src/HotSearch.Demo/Workbench.cs` (`Work()`)
- Test: `tests/HotSearch.Demo.Tests/WorkbenchTests.cs`

**Interfaces:**
- Produces: `Workbench.Result` for `Form == QueryForm.Sql`, `Direction == ToEnglish` and a setup problem is the result
  of reading the query in English (`Kind == Done`, `English` set, `Query` null) with one extra message: severity
  `Warning`, code `"no-sql"`, text `SetupProblem`, no place in the text.

- [ ] **Step 1: Write the failing tests**

```csharp
[Fact]
public void A_bad_sql_setup_still_reads_a_query_in_english()
{
    var bench = new Workbench(FixedClock.Default)
        { Form = QueryForm.Sql, MappingsJson = "[1]", Text = "Patient?name=Smith", Direction = Direction.ToEnglish };

    Assert.Equal(ResultKind.Done, bench.Result.Kind);
    Assert.Equal("patients named Smith", bench.Result.English);
    Assert.Null(bench.Result.Query);
    var message = Assert.Single(bench.Result.Messages, m => m.Message.Code == "no-sql");
    Assert.Equal((Severity.Warning, bench.SetupProblem), (message.Message.Severity, message.Message.Text));
}

[Fact]
public void A_bad_sql_setup_still_fails_english()
{
    var bench = new Workbench(FixedClock.Default) { Form = QueryForm.Sql, MappingsJson = "[1]", Text = "how many patients" };

    Assert.Equal(ResultKind.Failed, bench.Result.Kind);
    Assert.Equal("no-sql", bench.Result.Messages[0].Message.Code);
}
```

- [ ] **Step 2: Run them to see the first fail**

Run: `dotnet test tests/HotSearch.Demo.Tests -c Release --filter "FullyQualifiedName~A_bad_sql_setup"`
Expected: `A_bad_sql_setup_still_reads_a_query_in_english` FAILS (Kind is Failed). The second passes already.

- [ ] **Step 3: In `Work()`, before `WriteSql()`, read the query in English when the setup is bad**

When `Form == QueryForm.Sql`, `Direction == ToEnglish` and `SetupProblem is not null`, return `Explain()`'s result with
the warning appended to its `Messages`. Keep `Other` and `ResourceType` of that result.

- [ ] **Step 4: Run the Demo tests**

Run: `dotnet test tests/HotSearch.Demo.Tests -c Release`
Expected: all pass.

- [ ] **Step 5: Commit**

```bash
git add src/HotSearch.Demo/Workbench.cs tests/HotSearch.Demo.Tests/WorkbenchTests.cs
git commit -m "Read a query in English when the SQL setup is bad"
```

### Task 2: The examples become First, Try and More

**Files:**
- Modify: `src/HotSearch.Demo/Guide.cs`, `src/HotSearch.Demo/Workbench.cs` (`Load`)
- Test: `tests/HotSearch.Demo.Tests/GuideTests.cs`

**Interfaces:**
- Produces:
  - `GuideExample(string Text, string Expected, Direction Direction = ToQuery, FhirVersion Version = FhirVersion.R4, bool CheckGoogle = false, string? Shows = null)`.
    `Shows` is the quiet label of a Try row.
  - `string? GuideExample.Tag` (computed): `"STU3"`, `"R5"`, `"Google check"`, both joined with `" · "`, or null.
  - `GuideGroup(string Title, IReadOnlyList<GuideExample> Examples)`.
  - `Guide.First`, `Guide.Try` (`IReadOnlyList<GuideExample>`, 8), `Guide.More` (`IReadOnlyList<GuideGroup>`, 5
    groups, 27 examples), `Guide.All` (`IEnumerable<GuideExample>`: First, then Try, then More in order).
  - `Workbench.Load(GuideExample)` sets `Direction` and `Text`. It sets `Version` only when the example's version is not
    R4. It sets `CheckGoogle = true` only when the example has `CheckGoogle`. Otherwise both stay.
- `GuideSection`, `Guide.Sections` and `Guide.IdOf` stay until Task 4 deletes them with the old page. They are not in
  `All`.

- [ ] **Step 1: Write the failing tests**

In `GuideTests`, `All` becomes `Guide.All`. Replace `Loading_an_example_sets_every_choice_but_the_form` with:

```csharp
[Fact]
public void An_example_sets_the_version_and_the_google_check_only_when_it_needs_them()
{
    var workbench = new Workbench(FixedClock.Default) { CheckGoogle = true, Version = FhirVersion.R5, Form = QueryForm.Encoded };

    workbench.Load(new GuideExample("patients", "Patient"));
    Assert.Equal((true, FhirVersion.R5, QueryForm.Encoded), (workbench.CheckGoogle, workbench.Version, workbench.Form));

    workbench = new Workbench(FixedClock.Default);
    workbench.Load(new GuideExample("patients", "Patient", Version: FhirVersion.Stu3, CheckGoogle: true));
    Assert.Equal((true, FhirVersion.Stu3), (workbench.CheckGoogle, workbench.Version));
}
```

Add:

```csharp
[Fact]
public void The_try_list_does_what_its_labels_say()
{
    Assert.Equal(8, Guide.Try.Count);
    Assert.All(Guide.Try, e => Assert.Equal((FhirVersion.R4, false), (e.Version, e.CheckGoogle)));
    Assert.All(Guide.Try, e => Assert.False(string.IsNullOrWhiteSpace(e.Shows)));
    Result Of(string shows) => Load(Guide.Try.Single(e => e.Shows == shows).Text).Workbench.Result;

    Assert.Contains(Of("a warning").Messages, m => m.Message.Severity == Severity.Warning);
    Assert.Equal(2, Of("two meanings").Readings.Count);
    Assert.NotEmpty(Of("a slip with a fix").Messages[0].Fixes);
    Assert.Equal(Direction.ToEnglish, Guide.Try.Single(e => e.Shows == "read a query").Direction);
    Assert.Equal("breakdown-needs-sql", Of("needs BigQuery SQL").Messages[0].Message.Code);
}

[Fact]
public void No_text_is_in_the_guide_twice() =>
    Assert.Equal(Guide.All.Count(), Guide.All.Select(e => e.Text).Distinct().Count());

[Fact]
public void More_has_five_groups_of_27_examples()
{
    Assert.Equal(5, Guide.More.Count);
    Assert.Equal(27, Guide.More.Sum(g => g.Examples.Count));
}

[Fact]
public void A_tag_names_what_an_example_needs()
{
    Assert.Null(new GuideExample("a", "b").Tag);
    Assert.Equal("STU3", new GuideExample("a", "b", Version: FhirVersion.Stu3).Tag);
    Assert.Equal("R5 · Google check", new GuideExample("a", "b", Version: FhirVersion.R5, CheckGoogle: true).Tag);
}
```

Delete `A_section_that_shows_messages_has_one_for_each_example`, `Each_section_has_its_own_id` and
`Each_example_has_its_own_id`.

- [ ] **Step 2: Run them to see them fail**

Run: `dotnet test tests/HotSearch.Demo.Tests -c Release --filter "FullyQualifiedName~GuideTests"`
Expected: compile errors for `Guide.All`, `Guide.Try`, `Guide.More`, `Shows`, `Tag`.

- [ ] **Step 3: Write the new guide and change `Load`**

`First` is `new("patients named Smith born after 1980", "Patient?name=Smith&birthdate=gt1980")`. `Try` is the spec's
eight rows in its order, each with its `Shows` label exactly as the spec writes it in brackets. The new row is
`new("how many patients by gender", "breakdown-needs-sql", Shows: "needs BigQuery SQL")`. `More` holds every other
example of today's sections plus the old first sample (`"patients whose gender is not male"`,
`"Patient?gender:not=male"`), in five groups with these titles: "Find records and follow links", "Choose what comes
back", "Meanings, warnings and errors", "Read a query", "Other versions and servers". Keep each example's `Expected`,
direction, version and Google check as today.

- [ ] **Step 4: Run all tests**

Run: `dotnet test HotSearch.slnx -c Release`
Expected: all pass.

- [ ] **Step 5: Commit**

```bash
git add src/HotSearch.Demo/Guide.cs src/HotSearch.Demo/Workbench.cs tests/HotSearch.Demo.Tests/GuideTests.cs
git commit -m "Group the examples as First, Try and More"
```

### Task 3: The labels of the answer and of Settings

**Files:**
- Create: `src/HotSearch.Demo/Tool/Labels.cs`
- Test: `tests/HotSearch.Demo.Tests/ToolTests.cs`

**Interfaces:**
- Produces:
  - `static string Labels.Caption(Direction direction, QueryForm form, FhirVersion version)`: "FHIR query",
    "BigQuery SQL" or "In English", with `" · STU3"` or `" · R5"` added when the version is not R4.
  - `static string Labels.Summary(FhirVersion version, QueryForm form, string? server, bool google, bool sqlProblem)`:
    the state after "Settings:" in the fold's summary. Parts joined by `" · "`: the version (`R4`, `STU3`, `R5`); the
    form (`readable`, `encoded`, `POST`, `BigQuery SQL`, with `" (needs a fix)"` after `BigQuery SQL` when
    `sqlProblem`); the server label or `no server`; `Google check` when `google`.

- [ ] **Step 1: Write the failing tests**

```csharp
[Theory]
[InlineData(Direction.ToQuery, QueryForm.Readable, FhirVersion.R4, "FHIR query")]
[InlineData(Direction.ToQuery, QueryForm.Post, FhirVersion.R5, "FHIR query · R5")]
[InlineData(Direction.ToQuery, QueryForm.Sql, FhirVersion.Stu3, "BigQuery SQL · STU3")]
[InlineData(Direction.ToEnglish, QueryForm.Sql, FhirVersion.R4, "In English")]
public void The_caption_names_the_answer(Direction direction, QueryForm form, FhirVersion version, string expected) =>
    Assert.Equal(expected, Labels.Caption(direction, form, version));

[Theory]
[InlineData(FhirVersion.R4, QueryForm.Readable, null, false, false, "R4 · readable · no server")]
[InlineData(FhirVersion.Stu3, QueryForm.Encoded, "example.org", true, false, "STU3 · encoded · example.org · Google check")]
[InlineData(FhirVersion.R5, QueryForm.Post, null, false, false, "R5 · POST · no server")]
[InlineData(FhirVersion.R4, QueryForm.Sql, null, false, true, "R4 · BigQuery SQL (needs a fix) · no server")]
public void The_summary_shows_the_settings(FhirVersion version, QueryForm form, string? server, bool google, bool problem, string expected) =>
    Assert.Equal(expected, Labels.Summary(version, form, server, google, problem));
```

- [ ] **Step 2: Run them to see them fail**

Run: `dotnet test tests/HotSearch.Demo.Tests -c Release --filter "FullyQualifiedName~ToolTests"`
Expected: compile error, `Labels` does not exist.

- [ ] **Step 3: Write `Tool/Labels.cs`** (a static class in `HotSearch.Demo.Tool`, with doc comments like its neighbours).

- [ ] **Step 4: Run all tests.** Run: `dotnet test HotSearch.slnx -c Release`. Expected: all pass.

- [ ] **Step 5: Commit**

```bash
git add src/HotSearch.Demo/Tool/Labels.cs tests/HotSearch.Demo.Tests/ToolTests.cs
git commit -m "Name the answer and the settings in one line each"
```

### Task 4: One translator on the home page

The markup and behaviour of the new home page, the stub, the bar and the sitemap. The page will look unfinished until
Task 6. Do not push between Task 4 and Task 6.

**Files:**
- Create: `src/HotSearch.Demo/Translator.razor` (from `Tool/ToolPage.razor`), `src/HotSearch.Demo/TryList.razor`,
  `src/HotSearch.Demo/Tool/ServerFields.razor` (from `Tool/ServerPanel.razor`),
  `src/HotSearch.Demo/Tool/BigQueryFields.razor` (from `Tool/BigQueryPanel.razor`)
- Delete: the old `Translator.razor`, `Examples.razor`, `Seam.razor`, `Tool/ToolPage.razor`, `Tool/ServerPanel.razor`,
  `Tool/BigQueryPanel.razor`; `GuideSection`, `Guide.Sections`, `Guide.IdOf`; `Workbench.Face` and its test
  `Changing_the_direction_by_hand_takes_the_result_along`
- Modify: `App.razor`, `Editor.razor`, `Messages.razor`, `Tool/ParameterList.razor`, `Tool/RecentList.razor`,
  `wwwroot/app.js`, `wwwroot/index.html`, `wwwroot/tool/index.html`, `wwwroot/sitemap.xml`, the bar of
  `wwwroot/command-line/index.html` and `wwwroot/bigquery/index.html` (bar only: Task 5 owns their bodies)
- Test: `tests/HotSearch.Demo.Tests/PagesTests.cs`, `WorkbenchTests.cs`

**Interfaces:**
- Consumes: `Guide.First/Try/More/All`, `GuideExample.Shows/Tag` (Task 2); `Labels.Caption/Summary` (Task 3);
  `Workbench`, `Guess`, `ReadAsChoice`, `Copying`, `Commands`, `Recent`, `Settings`, `ServerAddress`,
  `ServerStatement` as they are.
- Produces, for Task 6's CSS (class names and ids are fixed here):
  - `index.html`: `header.intro` (h1, `p.lead`), `#app`, `section.limits`, `section.elsewhere`, `footer.band` with
    `p.keys`. No `.sheet`, `.row`, `.english`, `.query` or `.about` anywhere in the home page or the stub.
  - `Translator.razor`: `section.work` (`aria-label="Translator"`) holding `div.box` (`label.caption`, the `Editor`,
    `p.box-line` with `span.read-as`, `button.link` for the other reading and `button.link[data-key=clear]`),
    `div#messages.notes`, `div.answer-side` (`p.caption`, then `div.copy-block` holding the query or SQL, or
    `p.answer` holding English, or `p.answer.none`; `div.actions` with the copy buttons, the first one
    `button.primary`; `p.check`), then `ol.readings` with `li.reading` (`button.phrase[data-reading]`, `div.copy-block`,
    `Messages`).
  - `details.fold#settings` (`summary`, `div.fold-body`, `fieldset.group` with `legend`, `div.choice` for a segmented
    radio, `p.field` for a label and a field, `label.check` for a checkbox), `details.fold#parameters`,
    `section.recent`, `section.try` and `details.fold.more` from `TryList` (`ul.examples` of
    `li` > `button.phrase` + `span.shows` or `span.tag`; in More an `h3` per group).
  - `Editor`: new parameter `bool Query`. While true the editor's root gets the class `is-query`.
  - `Messages`: a fix is `button.link.fix` inside the message's paragraph.
  - `app.js`: `offer(id)`, `reveal(viewId, focusId)`, `open(id, focusId)`; `show`, `showId` and `goTo` go.

- [ ] **Step 1: Write the failing page tests**

In `PagesTests`: `Pages` becomes `["index.html", "command-line/index.html", "bigquery/index.html"]` and a new
`const string Stub = "tool/index.html"`. `Every_page_has_the_same_bar` checks the three pages. On the home page the
current link is `<a class="wordmark" href="./" aria-current="page">Hotsearch</a>`. On the others it is the page's own
link as today. The policy and colour tests read `Pages.Append(Stub)`. Delete
`The_ids_of_the_examples_are_not_ids_that_the_pages_already_use`. Add:

```csharp
[Fact]
public void The_old_tool_address_sends_people_to_the_translator()
{
    var stub = Html(Stub);
    var head = Assert.Single(Head().Matches(stub)).Groups[1].Value;

    Assert.True(head.IndexOf("<base href=\"../\" />", StringComparison.Ordinal)
        < head.IndexOf("<meta http-equiv=\"refresh\" content=\"0; url=./\" />", StringComparison.Ordinal));
    Assert.Contains("<link rel=\"canonical\" href=\"https://lumbridge.github.io/hotsearch/\" />", head, StringComparison.Ordinal);
    Assert.Contains("<a href=\"./\">", stub, StringComparison.Ordinal);
    Assert.DoesNotContain("blazor.webassembly", stub, StringComparison.Ordinal);
    Assert.DoesNotContain("<nav class=\"bar\"", stub, StringComparison.Ordinal);
    Assert.DoesNotContain("tool/", Html("sitemap.xml"), StringComparison.Ordinal);
}

[Fact]
public void No_fold_sets_its_open_attribute()
{
    // Blazor would set it again at each render and close a fold that a person opened.
    var demo = Path.Combine(Repository().FullName, "src", "HotSearch.Demo");
    foreach (var file in Directory.EnumerateFiles(demo, "*.razor", SearchOption.AllDirectories))
    {
        Assert.DoesNotMatch(new Regex("<details[^>]*\\bopen\\b"), File.ReadAllText(file));
    }
}

[Fact]
public void The_bar_has_no_examples_or_tool_link()
{
    var bar = Bar("index.html");

    Assert.DoesNotContain(">Examples<", bar, StringComparison.Ordinal);
    Assert.DoesNotContain("tool/index.html", bar, StringComparison.Ordinal);
}
```

`Every_page_has_its_own_address_in_the_sitemap` keeps its body and now reads three pages.

- [ ] **Step 2: Run them to see them fail**

Run: `dotnet test tests/HotSearch.Demo.Tests -c Release --filter "FullyQualifiedName~PagesTests"`
Expected: the bar, stub and sitemap tests FAIL.

- [ ] **Step 3: The static pages**

- The bar on all four HTML files is the same: the wordmark, Command line, BigQuery, Source (the SVG and its spans as
  today), Dark. The home page marks the wordmark with `aria-current="page"`.
- `index.html` follows the spec's top-to-bottom list: the intro with the spec's lead, `#app` with today's loading
  content, "What it leaves to you", "Use it in your code or a terminal", the footer band. Its meta description, Open
  Graph description and schema.org description become the lead's first two sentences. Keep the verification tag.
- `tool/index.html` is the stub the spec describes. It keeps the policy, the `<base href="../" />`, `app.css`,
  `theme.js` and `favicon.svg`. Its canonical link is the home page's address. No Open Graph tags.
- `sitemap.xml` lists the three pages.

- [ ] **Step 4: The translator**

- `App.razor` renders `<main><Translator /></main>`. The tool check goes.
- `Translator.razor` is `ToolPage.razor` rewritten to the spec's work row, copy row, Settings fold and the rest. It
  keeps ToolPage's state, the kept-settings code, the copy code, Recent, `CopyFirstAsync` (`[JSInvokable]`, the name
  `keys()` calls), `Typed` with its 150 ms pause and `Change`.
- The first render puts `Guide.First.Text` in the box with `Use`, not `Load`, then calls `hotsearch.offer("text")`.
- The read-as line: "Read as English." with "Read it as a query instead", or "Read as a query." with "Read it as English
  instead". The link pins the other reading (`ReadAs.Query` or `ReadAs.English`). `Clear` empties the box and sets
  `ReadAs.Guess`.
- "Edit this query" and "Edit it in English" call today's `Swap`.
- The answer choice in Settings sets `QueryForm.Sql` or the last FHIR form (remember it in a field; Readable when the
  kept form was Sql). "Show the FHIR query" in the caption does the same. "Add your dataset" calls
  `hotsearch.open("settings", "dataset")`.
- `TryList.razor`: parameters `EventCallback<GuideExample> OnPick`. It renders "Try one" and the closed "More examples
  (27)" (the count from `Guide.More`). It is static: `ShouldRender` returns false after the first render.
- Picking a Try, More or Recent row: `_readAs = ReadAsChoice.For(text, direction)`, `Change(() => _bench.Load(example))`,
  then `hotsearch.reveal("work", "text")` (give `section.work` the id `work`). The version or Google check an example
  sets is not saved.
- `ServerFields.razor` and `BigQueryFields.razor` keep their panels' parameters except `OnClose`, and lose their section,
  heading, prose blocks and Done button. The statement textarea uses `@onchange` and the "Use the pasted statement"
  button goes. The Settings fold gives each a `fieldset.group` and the spec's one sentence.
- `ParameterList.razor` renders inside `details.fold#parameters`; its summary is "Search parameters of {Type}
  ({count})" or "Search parameters". The "Choose a type" option goes when there is a type.
- `RecentList.razor` renders nothing while it has no items.
- The keys line in the footer is static HTML. The Keys section goes.
- The status line keeps `Summary(result)` ("Done." in both directions).

- [ ] **Step 5: `app.js`**

- `offer(id)`: where `matchMedia("(hover: hover)").matches`, focus the element and select its text. Until the next
  `input` event on it, focusing it selects its text.
- `reveal(viewId, focusId)`: when the top of the element `viewId` is out of the window, scroll it to the top
  (`behavior: "auto"` for reduced motion, otherwise `"smooth"`). Then, where the pointer can hover, focus `focusId` with
  `preventScroll: true`.
- `open(id, focusId)`: set `open = true` on the `details` element `id` and focus `focusId` in it.
- Delete `show`, `showId` and `goTo`. `copy`, `focus`, `kept`, `keep` and `keys` stay as they are.

- [ ] **Step 6: Delete the old pieces**

Delete the files and members listed under Files. In `WorkbenchTests` delete
`Changing_the_direction_by_hand_takes_the_result_along`.

- [ ] **Step 7: Build and run all tests**

Run: `dotnet build HotSearch.slnx -c Release` then `dotnet test HotSearch.slnx -c Release`
Expected: no warnings, all pass. (`CommandLinePageTests` still pass: Task 4 changed only the bar of that page.)

- [ ] **Step 8: Run the site and use it**

Run: `dotnet run --project src/HotSearch.Demo --urls http://localhost:5820` in the background and open it in the
browser. Check: the sample shows its query; typing a query turns the box to `is-query` and shows English; a Try row
loads; Settings opens and stays open while typing; Ctrl+Enter copies; Alt+1 picks a meaning; `/tool/index.html` sends
you home. The look is unfinished until Task 6.

- [ ] **Step 9: Commit**

```bash
git add -A src/HotSearch.Demo tests/HotSearch.Demo.Tests
git commit -m "Put one translator on the home page"
```

### Task 5: The command line and BigQuery pages

**Files:**
- Modify: `src/HotSearch.Demo/wwwroot/command-line/index.html`, `src/HotSearch.Demo/wwwroot/bigquery/index.html`
  (their heads and bodies: the bar is Task 4's)
- Test: `tests/HotSearch.Tests/Cli/CommandLinePageTests.cs`; Create: `tests/HotSearch.Demo.Tests/BigQueryPageTests.cs`

**Interfaces:**
- Consumes: the bar from Task 4; `Workbench` with `Form = QueryForm.Sql`.
- Produces, for Task 6's CSS: `header.intro` (h1, `p.lead`), `main.doc` with `section` elements (their ids kept), a run
  as `<div class="run"><pre class="command"><code>…</code></pre><pre class="printed query"><code>…</code></pre></div>`
  (`class="printed"` without `query` when it prints English), a pair as
  `<div class="pair"><p class="english">…</p><pre class="printed query"><code>…</code></pre></div>`, `pre.terminal`,
  `pre.shell`, `dl`, `footer.band`. No `.sheet`, `.row`, `.english` or `.query` halves, no `.seam`, no contents rows.

- [ ] **Step 1: Change `CommandLinePageTests` to the new markup**

- `RunRow`: `<div class="run">.*?</div>` (Singleline).
- `Printed`: `<pre class="printed(?: query)?"><code>(.*?)</code></pre>`.
- `Every_run_on_the_page_is_tested`: count `class="run"` and `class="printed` (without the closing quote).
- Replace `A_run_is_in_the_halves_of_its_languages`, `CommandHalf` and `PrintedHalf` with:

```csharp
[Fact]
public void A_printed_query_is_on_the_copy()
{
    foreach (Match row in RunRow().Matches(Page))
    {
        var explain = Text(Command().Match(row.Value)).StartsWith("hotsearch explain ", StringComparison.Ordinal);

        Assert.Contains(explain ? "<pre class=\"printed\">" : "<pre class=\"printed query\">", row.Value, StringComparison.Ordinal);
    }
}
```

- [ ] **Step 2: Write `BigQueryPageTests`**

```csharp
public sealed partial class BigQueryPageTests
{
    public static TheoryData<string, string> Pairs() { /* each Pair() match: decoded English, decoded SQL */ }

    [Theory]
    [MemberData(nameof(Pairs))]
    public void A_pair_on_the_page_is_what_the_translator_writes(string english, string sql)
    {
        var bench = new Workbench(FixedClock.Default) { Form = QueryForm.Sql, Dataset = "my-project.fhir_export", Text = english };

        Assert.Equal(sql, bench.Result.Query);
    }

    [Fact]
    public void Every_printed_sql_is_in_a_pair() =>
        Assert.Equal(Pair().Count(Page), Regex.Count(Page, "class=\"printed"));

    [Fact]
    public void The_page_has_three_pairs() => Assert.Equal(3, Pair().Count(Page));

    // <div class="pair"><p class="english">(.*?)</p><pre class="printed query"><code>(.*?)</code></pre></div>, Singleline
    [GeneratedRegex(...)] private static partial Regex Pair();
}
```

Read the page with `PagesTests.Repository()` and `ReplaceLineEndings("\n")`. Decode with `WebUtility.HtmlDecode`.

- [ ] **Step 3: Run them to see them fail**

Run: `dotnet test HotSearch.slnx -c Release --filter "FullyQualifiedName~CommandLinePageTests|FullyQualifiedName~BigQueryPageTests"`
Expected: FAIL (the old markup has rows and halves).

- [ ] **Step 4: Rewrite the two pages as the spec says**

The command line page: the spec's lead and seven sections with today's ids (`install`, `both-ways`,
`more-than-one-meaning`, `other-commands`, `options`, `quoting`, `output-and-exit-codes`). "Other commands" takes in
today's "Many at once" and "Search parameters" text and adds one line on `hotsearch sql` that links to
`bigquery/index.html`. Keep every run and terminal block of today, with the same text.

The BigQuery page: four sections, `from-english-to-sql`, `where-to-use-it`, `your-own-columns`, `before-you-run-it`.
The three pairs are "how many patients", "conditions with code SNOMED 44054006" and "how many patients by gender", with
the SQL that `Workbench` writes for the dataset `my-project.fhir_export`. "Where to use it" says the translator's way in
the spec's words, then today's terminal and .NET blocks. Links to `tool/index.html` become `./`.

Both pages keep their heads (policy, base, theme, canonical, Open Graph) and `command-line/command-line.css`.

- [ ] **Step 5: Run all tests.** Run: `dotnet test HotSearch.slnx -c Release`. Expected: all pass.

- [ ] **Step 6: Commit**

```bash
git add src/HotSearch.Demo/wwwroot/command-line/index.html src/HotSearch.Demo/wwwroot/bigquery/index.html tests
git commit -m "Write the command line and BigQuery pages as one column"
```

### Task 6: The look (Terminal)

**Files:**
- Modify: `src/HotSearch.Demo/wwwroot/app.css` (rewrite: new palettes and rules), `wwwroot/command-line/command-line.css`,
  `wwwroot/theme.js` (dark by default), `src/HotSearch.Demo/QueryText.razor` only if the syntax colours need a class it
  lacks
- Delete: `src/HotSearch.Demo/wwwroot/tool/tool.css` and its `<link>` anywhere
- Test: `tests/HotSearch.Demo.Tests/ThemeTests.cs`

**Interfaces:**
- Consumes: the class names and ids of Task 4 and Task 5; `QueryText` spans with the classes of `QueryPartKind`
  (lower case); the mockup `docs/superpowers/specs/2026-12-18-terminal-look.html` (direction C) as the visual reference.

- [ ] **Step 1: New palettes and their tests**

Write the two palette rules in `app.css` (`:root` for light, `:root[data-theme="dark"]` inside `@media screen` for
dark) with the mockup's colours under role names (page, pane, bar, line, text, muted, focus, link, button, the syntax
colours, error, warning, note, and any field or placeholder colour the page needs). Six hex digits each. In
`ThemeTests`: `Sheets` becomes `["app.css", "command-line/command-line.css"]`; `Text` lists every text colour on every
background it is used on (4.5:1); `Marks` lists the focus ring and the three wavy underlines on the backgrounds they
sit on (3:1). Run `dotnet test tests/HotSearch.Demo.Tests -c Release --filter "FullyQualifiedName~ThemeTests"` and
retune colours until it passes in both palettes.

- [ ] **Step 2: Rewrite the rest of `app.css`**

Keep every rule a `ThemeTests` regex reads (`#blazor-error-ui a:focus-visible { outline-color: var(--…); }`,
`@media screen { :root[data-theme="dark"]`, `:root:not([data-theme]) .bar .theme { display: none; }`, one
`.bar .theme:hover` inside `@media (hover: hover)`). Everything else follows the spec's "The look" and the mockup: the
bar, the intro, the split-pane translator with its status lines, syntax-coloured queries, wavy underlines in the box's
echo layer, the folds, the Try list, readings, messages, Recent, the parameter list, the Settings groups, the footer,
the docs pages' runs, pairs and code blocks. Controls keep a 2.5rem hit area and a visible focus ring. The Dark button
keeps its markup and looks like the mockup's switch. Long queries and SQL wrap at `wbr` or scroll inside their pane;
they never widen the page.

- [ ] **Step 3: `theme.js`**: with no kept choice the page is dark. The device setting is no longer followed. The
  rest stays (the kept choice, `pageshow`, `storage`, the button).

- [ ] **Step 4: `command-line.css`** keeps only what the docs pages need beyond `app.css`.

- [ ] **Step 5: Run all tests.** Run: `dotnet test HotSearch.slnx -c Release`. Expected: all pass.

- [ ] **Step 6: Check it in the browser**

With the dev server (preview_start {name: "simpler-site"}), compare the home page with the mockup side by side. Check
the home page, `/tool/index.html`, the command line page and the BigQuery page in dark and light at 375, 768 and
1440px. Check the Review Focus items 4 and 5. Use the translator: type, paste a query, pick rows, open Settings.

- [ ] **Step 7: Commit**

```bash
git add -A src/HotSearch.Demo tests/HotSearch.Demo.Tests/ThemeTests.cs
git commit -m "Give the site the look of a code editor"
```

### Task 7: Fewer words

**Files:**
- Modify: the visible text in `src/HotSearch.Demo/*.razor`, `src/HotSearch.Demo/Tool/*.razor`, `Guide.cs` (the Try
  labels), `Tool/Labels.cs` only if a label gets shorter, and the three pages and the stub in `wwwroot`
- Test: whichever tests pin a changed text (`GuideTests` for the Try labels, `PagesTests`, `CommandLinePageTests`)

**Interfaces:**
- Consumes: the spec's "The words".

- [ ] **Step 1:** Change the tests that pin a text to the new words first (for example the Try labels in
  `The_try_list_does_what_its_labels_say`). Run them to see them fail.
- [ ] **Step 2:** Go through every visible text of the site and make it the shortest that is still true: the spec's
  "The words" first, then everything else in the same spirit (captions, empty states, hints, Settings groups, the
  parameter list, Recent, the stub, the docs pages' prose). Do not touch library messages, commands, their output or
  anything a test runs. Keep `aria-label`s and screen-reader texts clear rather than short.
- [ ] **Step 3:** Run all tests. Expected: all pass.
- [ ] **Step 4:** Look at each page in the browser in dark and light. Nothing reads as cut off or cryptic.
- [ ] **Step 5: Commit**

```bash
git add -A src/HotSearch.Demo tests
git commit -m "Say it in fewer words"
```

Push Tasks 1 to 7 to `main` together after the review: rebase on `origin/main`, run the tests, push.

### Task 8: The READMEs

**Files:**
- Modify: `README.md` (the paragraph on the site, lines 7-9), `src/HotSearch.Demo/README.md`

- [ ] **Step 1: `README.md`.** One paragraph: the site has one translator that works both ways, keeps your server's
  address and capability statement and gives a URL or curl command to copy. One link to
  `https://lumbridge.github.io/hotsearch/`. No link to `/tool/`.
- [ ] **Step 2: `src/HotSearch.Demo/README.md`.** Three pages and the stub; the look (a code editor, dark first, syntax-coloured queries); the
  one translator, its Settings fold and its keys; BigQuery SQL for STU3, R4 and R5; the file table without
  `Examples.razor`, `Seam.razor` and `tool/tool.css`, with `TryList.razor`, `Tool/Labels.cs`, `Tool/ServerFields.razor`
  and `Tool/BigQueryFields.razor`. Keep the sections on running, publishing and the 500-character limit.
- [ ] **Step 3: Run the README tests.** Run: `dotnet test HotSearch.slnx -c Release`. Expected: all pass.
- [ ] **Step 4: Commit and push**

```bash
git add README.md src/HotSearch.Demo/README.md
git commit -m "Describe the simpler site in the READMEs"
```
