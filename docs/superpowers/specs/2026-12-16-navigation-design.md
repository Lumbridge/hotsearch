# Hotsearch site navigation and two-way design

Date: 2026-12-16. Status: approved in conversation. Size: a small change (the demo site's two pages, no change to the
library).

Items marked **(call)** were decided while writing this document and were not discussed first.

## Intent

A person on either page should see at once that Hotsearch works both ways, English to query and query to English, and
which way it is working now. They should get between the demo, the tool and the rest of the project without hunting.

Today the two pages give the same colours opposite meanings. On the demo, white is English and pink is the query. On
the tool, white is what you write and pink is the answer, so an English answer shows in carbon blue on pink. The demo's
introduction about FHIR also sits on the pink side. The demo links to the tool from inside a paragraph, the tool links
back with a small link, and the nine example sections have no way to jump between them.

## Goals

1. One meaning for the colours on both pages. White paper with dark ink is English. Pink carbon copy with blue
   typewriter text is a FHIR query. Nothing else is on pink.
2. The perforated line between the halves shows the link: a round arrow on the line points from what you write to
   what you get.
3. The same top bar on both pages, with the current page marked.
4. On the demo: the translator on the first screen of a phone, links to the example sections, and a way back to the
   example after picking one.

## Non-goals

- Any change to the library, to what the translator does, or to the tool's keys and settings.
- A router, or links that hold the text.

## Anti-goals

- The tool's box moving while a person types.
- A request to another site. The new links to GitHub are plain links, which the content security policy allows.

## Approaches

For the tool, which follows the language when a query is in its box:

1. **The colours follow the language, and the box stays on the left. Chosen.** A query in the box turns the box's half
   pink and the answer's half white, and their labels swap.
2. **The box moves to the query side, like the demo.** The pages would match, but the box would jump sides as the
   guess changes while a person types.
3. **The tool keeps colours by role, with labels and arrows added.** The least work, but pink would still mean "query"
   on one page and "answer" on the other.

## What a person sees

**The top bar**, the same on both pages, on white across the whole width, above the two halves: the name Hotsearch
(a link to the demo), then Examples (the demo), Tool, Command line and Source. Command line goes to the README's
section on GitHub, Source to the repository; both are marked as going to another site. The current page is marked
(`aria-current`). It is plain HTML in each page, so it shows while the translator loads. On a phone the links go on a
second line.

**The demo**

- Under the bar, on white across the whole width: the heading "Plain English to FHIR search, and back" **(call: the
  bar now carries the name)**, the lead sentence, and the paragraph on FHIR and privacy in dark ink, not on pink. The
  two halves start with the translator.
- The translator's first row is a strip with two heads, "English" on the white half and "FHIR query" on the pink half,
  with the round arrow on the line between them. The heads are the direction choice: the filled head is the side you
  write in, and choosing the other one turns around as today (the result is carried across, or the box starts empty).
  The arrow points from the filled head to the other. Clicking the arrow also turns around **(call: it is a mouse
  shortcut; the heads are the control for the keyboard and screen readers)**. On a phone the strip stays side by side.
- "Read it in English" and "Turn it back into a query" stay by the result.
- After the translator, a row "Examples" with links to the nine sections. Each section has an id to link to, and is
  named by its heading. A link puts the section in the address, and a page opened with a section in its address opens
  there **(call, after the review: so a link to a section can be shared)**.
- Every example row has a small arrow on the line, pointing from the text to its answer, so the "Read a query" examples
  point left. On a phone the halves stack, and the arrow sits where they meet and points down.
- After a person picks an example, a link above the translator goes back to that example and puts the focus on it.

**The tool**

- The FHIR version and Your server go in a band under the bar, on white across the whole width, and the two halves
  start under it **(call: they are settings, so they are off the pink; the tool's footer goes on white too)**. Your
  server opens on white under the band, and the search parameters are on white beside the recent list, with the names
  of the parameters in the query's blue **(call, after the review: they are about the server and the query, not a
  query)**.
- A strip of two heads over the box and the result, as on the demo, but not a choice: the left head names what the box
  holds and the right head names the answer. "Read as" stays the control. The answer's own caption ("FHIR search",
  "What it asks for") is only for screen readers now, on both pages, because the head says it **(call)**.
- While the box is read as English, the box's half is white and the answer's half pink, as now. While it is read as a
  query, the strip and the box's row swap colours: the box's half turns pink with typewriter text, and the answer's half
  white with dark ink. Nothing moves.
- The round arrow always points from the box to the answer. Clicking it puts the answer in the box ("Swap"), in both
  directions; it is a real button, and is turned off while there is no answer.
- Recent queries show in carbon blue, as queries do elsewhere **(call)**.

**The arrow** is a round disc on the perforated line, white with a dark ring, and the arrow in dark ink. When the
direction turns, the arrow turns with it; with reduced motion it turns without moving. A disc that is a button fills
dark on focus, and on hover where the pointer can hover **(call, after the review: an arrow that turned on hover kept
pointing the old way after a tap or Enter)**.

## Constraints

- The library does not change. No web fonts, scripts or requests to another site.
- Keyboard use, visible focus, and text contrast of at least 4.5 to 1.
- The tool's text box keeps its focus and caret when the colours swap: only class names change around it.
- The development server answers `tool/` with the demo, so links to the tool are `tool/index.html`.
