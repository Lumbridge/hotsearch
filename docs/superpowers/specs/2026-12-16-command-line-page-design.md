# A page for the command line

## Intent

The site's bar sends "Command line" to a section of the README on GitHub. A person who finds the demo should learn to
install and use `hotsearch` without leaving the site, on a page that looks like the rest of it. The bar's Source link
should say where it goes, with the GitHub logo.

## Goals

1. A page `command-line/index.html` with the same bar as the demo and the tool, where "Command line" is the current
   page. It opens at once: it is plain HTML and CSS, with no translator to load.
2. The page covers what the README's install and command line sections cover: installing (the .NET tool, the Windows
   download), both directions, more than one meaning, the prompt, the search parameters, the options, quoting in each
   shell, and the output and exit codes.
3. The page uses the site's two halves. A run in one direction is a row: the command in the half of the language that
   it is given, the arrow on the line pointing to what `hotsearch` prints, in the half of its language.
4. Every run on the page prints what the page shows. A test runs each through the command line and compares.
5. The Source link in the bar has the GitHub logo before "Source", and keeps the arrow ↗ after it **(the person's
   call)**. Screen readers still hear "(on GitHub)".

## Non-goals

- No copy buttons and no script on the page.
- The README keeps its sections. The page is the site's own account of the same command.

## Anti-goals

- A page that shows output the command does not print.
- A page that needs the 3 MB translator to read instructions.

## Approaches

1. **A plain HTML page in the site (chosen).** Opens at once and uses the site's look. Its examples are written out, so
   a test keeps them true.
2. **A page that runs the translator, like the tool.** Its examples could be live, but reading the instructions would
   cost a 3 MB download.
3. **A page made from the README when the site is built.** Never out of step with the README, but a build step, and
   the README's layout does not fit the two halves.

## Calls left to the builder, and made

- A run whose output mixes English and queries (more than one meaning) is a terminal block on white, as in the README,
  with `$` before the command **(call: it belongs to neither half)**.
- Commands that are not runs of `hotsearch` (installing) are typewriter text on white **(call: they are not queries)**.
- `params` is described, not shown: its output is long **(call)**.

## Constraints

- The development server answers `command-line/` with the demo, so links to the page are `command-line/index.html`, as
  for the tool. The page sets `<base href="../" />`, so its bar is the same as the others.
- The same content security policy as the other pages. The logo is inline SVG, so nothing is fetched from another site.
