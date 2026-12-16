# Dark mode for the Hotsearch site

## Intent

The site's three pages (the examples, the tool and the command line page) are light only. People who keep their
screens dark get a bright page. A switch in the bar lets them read the site in dark colours, and a first visit follows
the device's own setting.

## Goals

1. A "Dark" button with a moon at the right end of the bar, on all three pages. When it is on, it is underlined the way
   the current page's link is. A screen reader hears a toggle button, "Dark mode", pressed or not pressed.
2. On a first visit the pages follow the device's light or dark setting, and follow it when it changes. Pressing the
   button overrides it. The browser keeps the choice for all three pages and later visits.
3. The colour language carries over: English in off-white on a dark slate, the query in pale blue typewriter on a deep
   rose, so that the two halves still read as two sheets. Errors and warnings are lighter, so that they read on the
   dark. The browser's own controls and scrollbars are dark too.
4. No flash: the page is drawn in its colours from the first paint.
5. Every text colour has a contrast of at least 4.5:1 against its background, and the marks that are not text (the
   focus ring, the underlines that mark a problem) at least 3:1, in both modes. A test checks it.

## Non-goals

- A third "follow my device" state on the button (the person's call: two states). Once someone has pressed it, the
  pages keep their choice.
- A different favicon in dark mode.
- Any change to the translator or to what the pages say.

## Anti-goals

- A dark page where the query half no longer looks like the pink copy under the English.
- Colours that pass in light and fail in dark, or a colour written outside the two palettes, so that one mode drifts.
- A white flash on every page load in dark mode.

## Constraints

- The pages' content security policy stays as it is. It allows scripts from the site itself.
- The bar is the same on all three pages, and a test keeps it so.
- The command line page has had no script. It gets the one shared script for the colours, and nothing else.

## Approaches

1. **The colour names in a second palette, picked by an attribute that a small script in the head sets (chosen).**
   The site already names almost every colour. Light is the palette on `:root`, dark the same names on
   `:root[data-theme="dark"]`. A script in each page's head reads the kept choice or the device's setting and sets the
   attribute before the page is drawn, then wires the button. One palette per mode, and nothing else changes.
2. **Only the device's setting, with `prefers-color-scheme`.** No script, but no switch, which is what was asked for.
3. **A separate dark stylesheet that the switch loads.** Every rule that has a colour would be written twice, and the
   page flashes while the sheet loads.

## Decided

- The button, its place, its states and its default are as in the goals.
- The dark colours: English half `#12161f` with ink `#e4e8f1`, query half `#3a1d26` with carbon `#c3caff`.

## Left to the builder

- The rest of the dark palette, within the contrast rule, and names for the colours that are written as hex today.
- Where the choice is kept and under what key, and what a page does without scripts.
