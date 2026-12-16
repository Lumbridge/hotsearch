# Site Navigation and Two-Way Design Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** One top bar on both pages, colours that always mean the language (white = English, pink = FHIR query), and
a round arrow on the perforated line that shows and turns the direction.

**Architecture:** The bar and the demo's introduction are static HTML outside `.sheet`, so they show while the app
loads and are never on pink. A new `Seam` component draws the arrow disc; the demo's translator, its examples and its
readings use it, and the tool uses it as a swap button. The tool keeps its box on the left and swaps the classes
`english` / `query` of its halves, with a `flipped` class on the row, when the box holds a query. Section and example
ids, and the tool's read-as rule, are plain C# with xUnit tests.

**Tech Stack:** .NET 10, Blazor WebAssembly, xUnit, CSS, plain JavaScript in `wwwroot/app.js`.

**Spec:** `docs/superpowers/specs/2026-12-16-navigation-design.md`

## Global Constraints

- The library (`src/HotSearch`) does not change. No web fonts, scripts or requests to another site; the content
  security policy of both pages stays as it is.
- Keyboard use, visible focus, and text contrast of at least 4.5 to 1.
- Links to the tool are `tool/index.html` (the development server answers `tool/` with the demo).
- Bar links, in order: `Hotsearch` (wordmark, `./`), `Examples` (`./`), `Tool` (`tool/index.html`), `Command line`
  (`https://github.com/Lumbridge/hotsearch#use-from-the-command-line`), `Source`
  (`https://github.com/Lumbridge/hotsearch`). The two GitHub links show `↗` and say "on GitHub" to screen readers.
- Head names: `English` and `FHIR query`. Demo heading: `Plain English to FHIR search, and back`.
- Copy and comments follow the project's plain style: short sentences, no jargon.

## Review Focus

- The tool's box keeps the focus and the caret when a typed `?` turns the guess to a query and the halves swap colours
  (Task 4: the box's elements stay the same, only class names change; checked by hand in the browser).
- The demo page opened as `.../index.html` rather than `.../`: the section links must scroll in the page, not load
  another address (Task 3: the links prevent the default and scroll with `hotsearch.showId`).
- A phone at 375 px: the bar's links wrap without overflow, the heads strip stays side by side, and the translator's box
  starts on the first screen (Task 2 and Task 3, checked by hand).
- The tool's swap with no answer (empty box, an error, more than one meaning): the button is off and does nothing
  (Task 4 test of `ReadAsChoice` plus a hand check).
- A flipped row's background on a wide screen: the perforated line still shows over it, and the disc shows over the line
  (Task 3 CSS: `.sheet::before` gets `z-index: 1`, `.seam` `z-index: 2`, `#blazor-error-ui` `z-index: 3`).

---

### Task 1: Section and example ids, and the read-as rule

**Files:**
- Modify: `src/HotSearch.Demo/Guide.cs`
- Create: `src/HotSearch.Demo/Tool/ReadAs.cs`
- Modify: `src/HotSearch.Demo/Tool/ToolPage.razor` (use the new rule; remove its private `ReadAs` enum)
- Test: `tests/HotSearch.Demo.Tests/GuideTests.cs`, `tests/HotSearch.Demo.Tests/ToolTests.cs`

**Interfaces:**
- Produces:
  - `GuideSection.Id` (`string`): the title in lower case, every run of characters other than `a-z0-9` made one `-`,
    no `-` at either end. `"Find records"` → `"find-records"`.
  - `public static string? Guide.IdOf(GuideExample example)`: `"{section.Id}-{n}"` with `n` counted from 1 in its
    section; `null` for an example in no section (such as `Guide.First`).
  - `public enum ReadAs { Guess, English, Query }` in `HotSearch.Demo.Tool`.
  - `public static class ReadAsChoice` with `public static ReadAs For(string text, Direction direction)` (the choice
    that reads `text` in `direction`: `Guess` when `Guess.Of(text)` already gives it) and
    `public static Direction DirectionOf(ReadAs readAs, string text)` (`English` → `ToQuery`, `Query` → `ToEnglish`,
    `Guess` → `Guess.Of(text)`).

- [ ] **Step 1: Write the failing tests**

```csharp
// GuideTests
[Fact]
public void Each_section_has_its_own_id()
{
    var ids = Guide.Sections.Select(s => s.Id).ToList();
    Assert.Equal("find-records", ids[0]);
    Assert.Equal(ids.Count, ids.Distinct().Count());
    Assert.All(ids, id => Assert.Matches("^[a-z0-9]+(-[a-z0-9]+)*$", id));
}

[Fact]
public void Each_example_has_its_own_id()
{
    var ids = Guide.Sections.SelectMany(s => s.Examples).Select(Guide.IdOf).ToList();
    Assert.Equal("find-records-1", ids[0]);
    Assert.Equal(ids.Count, ids.Distinct().Count());
    Assert.Null(Guide.IdOf(Guide.First));
}

// ToolTests
[Theory]
[InlineData("Patient?name=Smith", Direction.ToEnglish, ReadAs.Guess)]
[InlineData("Patient", Direction.ToEnglish, ReadAs.Query)]
[InlineData("patients named Smith", Direction.ToQuery, ReadAs.Guess)]
[InlineData("name=Smith", Direction.ToQuery, ReadAs.English)]
public void The_read_as_choice_keeps_the_direction(string text, Direction direction, ReadAs expected)
{
    var readAs = ReadAsChoice.For(text, direction);
    Assert.Equal(expected, readAs);
    Assert.Equal(direction, ReadAsChoice.DirectionOf(readAs, text));
}
```

- [ ] **Step 2: Run them to make sure they fail**

Run: `dotnet test tests/HotSearch.Demo.Tests --filter "FullyQualifiedName~Each_section|FullyQualifiedName~Each_example_has|FullyQualifiedName~read_as"`
Expected: build fails, `Id`, `IdOf`, `ReadAs` and `ReadAsChoice` do not exist.

- [ ] **Step 3: Add `GuideSection.Id`, `Guide.IdOf`, `ReadAs` and `ReadAsChoice`; in `ToolPage.razor`, `Change` uses
  `ReadAsChoice.DirectionOf` and `PickRecent` uses `ReadAsChoice.For`**

- [ ] **Step 4: Run all the demo tests**

Run: `dotnet test tests/HotSearch.Demo.Tests`
Expected: all pass.

- [ ] **Step 5: Commit**

```bash
git add src/HotSearch.Demo/Guide.cs src/HotSearch.Demo/Tool/ReadAs.cs src/HotSearch.Demo/Tool/ToolPage.razor tests/HotSearch.Demo.Tests
git commit -m "Give the example sections ids, and name the tool's read-as rule"
```

### Task 2: The top bar, and the demo's introduction off the pink

**Files:**
- Modify: `src/HotSearch.Demo/wwwroot/index.html`, `src/HotSearch.Demo/wwwroot/tool/index.html`,
  `src/HotSearch.Demo/wwwroot/app.css`
- Test: `tests/HotSearch.Demo.Tests/PagesTests.cs` (new)

**Interfaces:**
- Produces: `<nav class="bar" aria-label="Site">` as the first element of `<body>` in both pages, the same markup in
  both except `aria-current="page"` (on `./` Examples in the demo, on `tool/index.html` in the tool). The wordmark is
  `<a class="wordmark" href="./">Hotsearch</a>`, not a heading.

- [ ] **Step 1: Write the failing test**

`PagesTests.Both_pages_have_the_same_bar`: find the repository by walking up from `AppContext.BaseDirectory` to the
folder with `HotSearch.slnx`; read both `index.html` files; take the `<nav class="bar" ...>...</nav>` of each (a
`Singleline` regex). Assert that each page has exactly one `aria-current="page"`, on `href="./"` with the text
`Examples` in the demo and on `href="tool/index.html"` in the tool, and that the two bars are equal once
` aria-current="page"` is removed.

- [ ] **Step 2: Run it to make sure it fails**

Run: `dotnet test tests/HotSearch.Demo.Tests --filter "FullyQualifiedName~PagesTests"`
Expected: FAIL, no bar.

- [ ] **Step 3: Add the bar to both pages, and move the demo's introduction**

The demo becomes: bar; `<header class="intro">` on white across the whole width, outside `.sheet`, with the `h1`
`Plain English to FHIR search, and back`, the old lead sentence, and the FHIR and privacy paragraphs (the paragraph that
links to the tool goes: the bar links to it); then `.sheet` with `#app`, the limits and the footer as now. In the tool,
only the bar is added in this task.

CSS in `app.css`: the bar on `var(--paper)` with a 2px `var(--ink)` rule under it, its content lined up with the
English column's left edge (`padding-inline: var(--edge)`), links in `var(--ink)`, the current one with a thick
underline; the wordmark in the old `h1` style at about 1.5rem. The intro reuses `.row` / `.english` / `.query` for its
two columns but its `.query` is ink on paper. Under 54rem the bar's links wrap to a second line, and the intro's
padding shrinks so that the translator's box starts within the first 812px of a 375px-wide screen.

- [ ] **Step 4: Run the tests, then look**

Run: `dotnet test tests/HotSearch.Demo.Tests` — all pass.
Run the site (`dotnet run --project src/HotSearch.Demo --urls http://localhost:5820`) and look at both pages at 1280px
and at 375px wide: one bar, current page marked, the bar shows before the translator loads, no prose on pink.

- [ ] **Step 5: Commit**

```bash
git add src/HotSearch.Demo/wwwroot tests/HotSearch.Demo.Tests/PagesTests.cs
git commit -m "Put the same bar on both pages, and take the demo's introduction off the pink"
```

### Task 3: The arrow on the line, the demo's heads, section links and the way back

**Files:**
- Create: `src/HotSearch.Demo/Seam.razor`
- Modify: `src/HotSearch.Demo/Translator.razor`, `src/HotSearch.Demo/Examples.razor`, `src/HotSearch.Demo/App.razor`
  (if needed), `src/HotSearch.Demo/wwwroot/app.js`, `src/HotSearch.Demo/wwwroot/app.css`

**Interfaces:**
- Consumes: `GuideSection.Id`, `Guide.IdOf` (Task 1).
- Produces:
  - `Seam.razor` parameters: `bool PointsLeft`; `EventCallback OnTurn` (when it has a delegate, the disc is a
    `<button type="button">`, otherwise an `aria-hidden` `<span>`); `string? Label` (the button's `aria-label` and
    `title`; when null the button is `aria-hidden="true" tabindex="-1"`); `bool Disabled`. Markup: an element with
    classes `seam` and `to-left` or `to-right`, holding an inline SVG arrow that points right (stroke
    `currentColor`).
  - The disc always goes inside the half (or head) that its arrow points to: `to-right` sits on that half's left edge,
    `to-left` on its right edge.
  - `hotsearch.showId(id)` in `app.js`: `show` the element with that id, if there is one.

- [ ] **Step 1: Add `Seam.razor` and its CSS**

Disc: 2.5rem as a button and 1.5rem otherwise, `var(--paper)` fill, 1.5px `var(--ink)` ring (`var(--ink-soft)` when
decorative), arrow in `var(--ink)`, `z-index: 2`; `.to-left svg` turned 180°. A button's arrow turns 180° more on
hover and `:focus-visible` (transition .2s only under `prefers-reduced-motion: no-preference`); disabled at 40%
opacity with no turn. `.sheet::before` gets `z-index: 1`, `#blazor-error-ui` `z-index: 3`, and every `.english` and
`.query` `position: relative`. Under 54rem, in rows that stack, the disc sits at the top centre of its half and the
arrow points down.

- [ ] **Step 2: Turn the demo's direction choice into the heads strip**

`Translator.razor`: the `fieldset.choice` becomes `<fieldset class="row heads">` with the unseen legend `Write in`
and two halves, `div.english.head` and `div.query.head`, each with a `label` holding the radio (as now: `Face`) and
the name. The answer's head also holds `<Seam PointsLeft="@(!toQuery)" OnTurn="TurnAround" />` with no `Label`, where
`TurnAround()` calls `Face` with the other direction. The checked head is filled: ink with paper text on the English side,
carbon with white text on the query side; the other is outlined. `.heads` stays a two-column grid under 54rem. The
answer's caption `h2` gets the class `unseen`. A box label in the query half reads `Paste a search`.

- [ ] **Step 3: Arrows on the examples and the readings, ids, section links**

`Examples.razor`: each `section.guide` gets `id="@section.Id"` and `tabindex="-1"`; each example's button gets
`id="@Guide.IdOf(example)"`; each example row puts `<Seam PointsLeft="@(example.Direction == Direction.ToEnglish)" />`
in its answer half. Before the first section, `<nav class="row contents" aria-labelledby="examples-title">` with
`h2#examples-title` `Examples` and a list of `<a href="#@section.Id">` links, each with `@onclick:preventDefault` and
a click that calls `hotsearch.showId(section.Id)`; the links wrap as an inline list. `Translator.razor`: each reading
row gets a `<Seam />` in its query half.

- [ ] **Step 4: The way back**

`Translator.LoadAsync(GuideExample example)` remembers the example. While it remembers one with an id, a
`p.back` above the heads strip holds `<button type="button" class="link">Back to the example</button>`, which calls
`hotsearch.showId(Guide.IdOf(example))`. `.example` rows get `scroll-margin-top: 1rem`.

- [ ] **Step 5: Build, run the tests, then look**

Run: `dotnet build src/HotSearch.Demo -warnaserror` and `dotnet test tests/HotSearch.Demo.Tests` — no warnings,
all pass. In the browser at 1280px and 375px: the arrow points → then ← after turning around; clicking the disc turns
around; keyboard arrows on the heads turn around; the "Read a query" examples point left; a section link scrolls to its
section, also on `.../index.html`; picking an example then "Back to the example" lands on it with the focus on it.

- [ ] **Step 6: Commit**

```bash
git add src/HotSearch.Demo
git commit -m "Show the direction with an arrow on the line, and link the example sections"
```

### Task 4: The tool's colours follow the language

**Files:**
- Modify: `src/HotSearch.Demo/Tool/ToolPage.razor`, `src/HotSearch.Demo/Tool/RecentList.razor` (if needed),
  `src/HotSearch.Demo/wwwroot/tool/index.html`, `src/HotSearch.Demo/wwwroot/tool/tool.css`

**Interfaces:**
- Consumes: `Seam` (Task 3), `ReadAsChoice` (Task 1), `Workbench.Turn()` and `Result.Other`.

- [ ] **Step 1: The settings band and the footer off the pink**

`tool/index.html`: `#app` and the footer move out of `.sheet`; the loading text gets its own `.sheet > .row`. The
footer is one block on white. `ToolPage.razor`: the header row becomes `<div class="band">` on white across the
width, holding an unseen `<h1>Hotsearch tool</h1>`, the FHIR version and the Your server button (the old brand and
its link go: the bar has them); everything after it is inside `<div class="sheet">`.

- [ ] **Step 2: Heads strip and the flip**

Before the work row, `div.row.heads` with two `div.head` halves: the box's language (filled) and the answer's
language as an `h2` (the old answer caption goes). The answer's head holds
`<Seam OnTurn="Swap" Label="Swap: put the answer in the box" Disabled="@(result.Other is null)" />`.
The box's half has the class `english` while the box is read as English and `query` while it is read as a query; the
answer's half the other one; the heads strip and the work row get `flipped` while the box holds a query. Only class
attribute values change; the elements stay the same, so the box keeps its focus. The `box` wrapper's `as-query` class
goes.

CSS in `app.css` (the demo may use it later): `.flipped` has the background `linear-gradient(90deg, var(--copy) 50%,
var(--paper) 50%)` on wide screens and none under 54rem; `.flipped > .query` is in column 1, `justify-self: end`;
`.flipped > .english` in column 2, `justify-self: start`. `tool.css` replaces its `.as-query` rules with `.tool .query`
ones (the box's typewriter text at 1.0625rem). Queries in Recent show in `var(--carbon)`.

- [ ] **Step 3: Swap**

`Swap()`: does nothing without `result.Other`; otherwise sets `_readAs = ReadAsChoice.For(other, opposite direction)`
and puts `other` in the box (through `Use`), then moves the focus to the box.

- [ ] **Step 4: Build, run the tests, then look**

Run: `dotnet build src/HotSearch.Demo -warnaserror` and `dotnet test` — no warnings, all pass. In the browser at
1280px and 375px: type `patients named Smith` (white box, pink answer), then clear and type `Patient?name=Smith` —
the halves swap colours when the `?` goes in, the caret stays in the box; Swap puts the other side in the box both
ways; Swap is off for an empty box and for a sentence with two meanings; the perforated line shows over the flipped
row; Ctrl+Enter, Esc, `/` and Alt+1 still work.

- [ ] **Step 5: Commit**

```bash
git add src/HotSearch.Demo
git commit -m "Let the tool's colours follow the language, and add Swap"
```

### Task 5: README, review and push

**Files:**
- Modify: `src/HotSearch.Demo/README.md`

- [ ] **Step 1: Say in the demo README what the colours and the arrow mean, and what the bar links to**

- [ ] **Step 2: Run everything**

Run: `dotnet build -warnaserror` and `dotnet test` — no warnings, all pass.

- [ ] **Step 3: Commit and push to main**

```bash
git add src/HotSearch.Demo/README.md
git commit -m "Describe the site's bar and its two-way look"
git push origin main
```
