# Command line page Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** A plain HTML page `command-line/index.html` on the site for installing and using `hotsearch`, linked from the
bar, and the GitHub logo on the bar's Source link.

**Architecture:** A static page in `src/HotSearch.Demo/wwwroot/command-line/`, styled by `app.css` and its own
`command-line.css`, with no script. Runs of the command are written out in the page; a test in `HotSearch.Tests` runs
each through `Program.Run` and compares, as `ReadmeTests` does for the README.

**Tech Stack:** HTML, CSS, xUnit, .NET 10.

**Spec:** `docs/superpowers/specs/2026-12-16-command-line-page-design.md`

## Global Constraints

- Links to the page are `command-line/index.html`; the page sets `<base href="../" />`.
- The page's content security policy is the demo's, word for word. Nothing is fetched from another site; the logo is
  inline SVG with `aria-hidden="true" focusable="false"`.
- The Source link reads: logo, "Source", `<span class="away" aria-hidden="true">&#8599;</span>`,
  `<span class="unseen"> (on GitHub)</span>`.
- Copy is plain English in the site's voice.
- Commits have no attribution lines. Work is pushed to main after the final review, with no pull request.

## Review Focus

1. A long command on a 360 px phone: it wraps inside its half, and nothing scrolls the page sideways.
2. A run's halves on a phone: the command comes first and the arrow points down to what is printed, for both
   directions.
3. Characters that HTML changes (`&`, `"`, `<`) in a command or its output: the page shows them as typed, and the test
   reads them decoded.
4. The bar on all three pages at 360 px: Command line and Source with its logo fit, wrapping as the links do now.
5. The page opened at `command-line/` on GitHub Pages and at `command-line/index.html` on the development server:
   styles and links work at both.

---

### Task 1: The bar on every page, and the page's frame

**Files:**
- Create: `src/HotSearch.Demo/wwwroot/command-line/index.html`
- Modify: `src/HotSearch.Demo/wwwroot/index.html`, `src/HotSearch.Demo/wwwroot/tool/index.html`,
  `src/HotSearch.Demo/wwwroot/app.css`
- Test: `tests/HotSearch.Demo.Tests/PagesTests.cs`

**Interfaces:**
- Produces: the page's frame (head, bar, `header.intro`, `main`, `footer.band`) that Task 2 fills.

- [ ] **Step 1: Write the failing test.** Replace `Both_pages_have_the_same_bar` with
  `Every_page_has_the_same_bar`: the bars of `index.html`, `tool/index.html` and `command-line/index.html` each have
  exactly one `aria-current="page"`, on `./` (Examples), `tool/index.html` and `command-line/index.html` in that order,
  and are equal once it is removed. Add `The_source_link_has_the_github_logo`: the demo's bar contains
  `<a href="https://github.com/Lumbridge/hotsearch">` followed by an `<svg class="mark"` before `Source`, and the
  Command line link is `<a href="command-line/index.html">Command line</a>` on the demo.
- [ ] **Step 2: Run** `dotnet test tests/HotSearch.Demo.Tests --filter PagesTests`. Expected: FAIL (no
  `command-line/index.html`).
- [ ] **Step 3: Write the frame and the bar.** The new page copies the demo's head (charset, the policy, viewport, a
  description, title "Hotsearch on the command line", favicon, `app.css`, then `command-line/command-line.css`) and
  adds `<base href="../" />` before the links, as the tool does. Its body has the bar, an empty
  `<header class="intro">`, `<main>`, and `<footer class="band">` with the HL7 sentence. Change the bar on all three
  pages. In `app.css`, `.bar .mark { width: 1.1em; height: 1.1em; margin-right: .4em; vertical-align: -.15em; fill:
  currentColor; }`. The logo is GitHub's mark (`viewBox="0 0 16 16"`).
- [ ] **Step 4: Run** the same tests. Expected: PASS. Also the id test in `PagesTests` passes with the new page.
- [ ] **Step 5: Commit** "Link the bar to a page for the command line, and show GitHub's logo on Source".

### Task 2: The page's content, kept true by a test

**Files:**
- Modify: `src/HotSearch.Demo/wwwroot/command-line/index.html`, `src/HotSearch.Demo/README.md`
- Create: `src/HotSearch.Demo/wwwroot/command-line/command-line.css`,
  `tests/HotSearch.Tests/Cli/CommandLinePageTests.cs`
- Modify: `tests/HotSearch.Tests/Cli/ReadmeTests.cs` (`ShellWords` becomes `internal static`)

**Interfaces:**
- Consumes: Task 1's frame; `Program.Run(string[] args, TextReader input, TextWriter output, TextWriter error)`;
  `ReadmeTests.ShellWords(string commandLine)`.
- Produces: the markup the test reads. A run in one direction is `<div class="row run">` with
  `<pre class="command"><code>hotsearch …</code></pre>` in the half of the given language and
  `<pre class="printed"><code>…</code></pre>` after a `<span class="seam to-right|to-left" aria-hidden="true">` in the
  other half; the command's half comes first in the markup. A terminal block is
  `<pre class="terminal"><code>$ hotsearch …` followed by the lines printed.

- [ ] **Step 1: Write the failing tests** in `CommandLinePageTests`, reading the page from the repository (walk up to
  `HotSearch.slnx`) and decoding entities with `WebUtility.HtmlDecode`:
  - `Runs()`: one entry per `.run` row (command without `hotsearch`, printed) and per `$ hotsearch` line of a
    terminal block (as `ReadmeTests.Runs` does).
  - `The_page_shows_both_directions_and_more_than_one_meaning`: a run with ` explain `, a run without, and a shown
    output that starts with `ambiguous: `.
  - `A_run_on_the_page_prints_what_it_shows(commandLine, shown)`: as `A_run_in_the_readme_prints_what_it_shows`.
- [ ] **Step 2: Run** `dotnet test tests/HotSearch.Tests --filter CommandLinePageTests`. Expected: FAIL (no runs).
- [ ] **Step 3: Write the content**, from the README's Install and Use from the command line sections and `--help`:
  the intro (h1 "Hotsearch on the command line", a lead, and beside it that it only writes the query and sends
  nothing); Install (the .NET tool and its folder on the PATH, update and uninstall, the Windows download from the
  releases); Both ways (a run to a query and an `explain` run, as rows); More than one meaning (a terminal block for
  `patients born after 01/02/1980`, and the exit code 2); Many at once (the prompt, and `explain <query>` at it);
  Search parameters (`params Patient`, in words); Options (a list); Quoting (single quotes in bash, zsh and
  PowerShell, as a row with `'patients named "Smith, John"'`; PowerShell 5.1 and `cmd` in words); Output and exit
  codes. Sections are `section.guide` with an `h2`, like the demo's.
- [ ] **Step 4: Style it** in `command-line.css`: `pre` in `--type`, wrapping (`white-space: pre-wrap;
  overflow-wrap: anywhere`), ink on white and carbon in the query half; `.terminal` a block on white with a ruled
  edge; `.run` rows reuse the arrow; on a phone, `.run > :has(> .seam)` gets the padding that `.example` gets.
- [ ] **Step 5: Run** the tests. Expected: PASS. Then check the page in the browser at 1280 and 360 px.
- [ ] **Step 6: Update** the demo README's "How the pages look" bar bullet, and its list of pages.
- [ ] **Step 7: Commit** "Write the command line page, and test that its runs print what it shows".
