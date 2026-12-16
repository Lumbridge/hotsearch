# Hotsearch everyday tool design

Date: 2026-12-16. Status: approved in conversation. Size: a small change (a second page in the demo site, no change to
the library).

Items marked **(call)** were decided while writing this document and were not discussed first.

## Intent

A page that people who work with FHIR servers open every day to get a query, or to read one, quickly. The demo page is
for people who have never seen Hotsearch: it explains FHIR, then teaches with guided examples. Someone who uses it every
day has to scroll past all of that. The everyday page leaves the teaching out, and adds what daily work against one
server needs: that server's address, a URL or curl command ready to paste into Postman or a shell, a check against the
server's own capability statement, and its search parameters at hand.

## Goals

1. It opens on one text box with the focus in it. Results change as you type, as in the demo.
2. One box for both directions. A query or a URL is explained; anything else is translated. A small switch overrides
   the guess.
3. The result is large, with **Copy query**, **Copy URL** (the server's address in front) and **Copy curl**. The
   readable, encoded and POST forms stay. Messages, suggestions and readings work as in the demo, but take less room.
4. Keys: Ctrl+Enter copies the first copy button, Esc clears the box, `/` goes to the box, Alt+1 to Alt+9 picks a
   reading.
5. Your server: an address, and its capability statement (the `/metadata` JSON) from a file or pasted. Every query is
   checked against it. The Google Cloud Healthcare check stays as a choice.
6. A panel with the search parameters of the type being searched. It can be filtered, and it marks the ones that your
   server lists.
7. Recent searches for this tab only.
8. The demo's paper and carbon look, denser.

## Non-goals

- Sending a query, or showing results. The page still cannot send anything anywhere: the same content security policy
  as the demo.
- Keeping what a person types. A text can contain patient details. Recent searches live in the page's memory only, and
  are gone when the tab is closed or reloaded **(call: memory, not sessionStorage, which some browsers restore)**.
- Authentication in the curl command. People add their own header.

## Anti-goals

- A tool page that gives a different answer from the demo for the same text. Both use the same `Workbench`.
- Settings that leak: only the version, the form, the Google choice, the server's address and its capability statement
  are kept, in this browser's local storage, and there is a button that forgets the server.

## Approaches

1. **A second page in the same Blazor WebAssembly site. Chosen.** It shares the translator code and its tests, the
   browser downloads the 3 MB once for both pages, and the same workflow publishes it.
2. **A compact mode of the demo page.** One page for two audiences: the demo's header and examples are static HTML
   around the app, and would fight a mode switch.
3. **A separate site.** A second project, build and workflow, and a second download, for no gain.

## What a person sees

The page has the demo's two sheets, but here the left half is what you write and the right half is what you get,
whichever direction **(call: the box would jump sides if it followed the demo's English-left rule)**.

- **Top bar:** the name, a link to the demo ("Examples and how it works"), the FHIR version, and "Your server" with
  its address or "none". Opening it shows the address field, the capability statement (file or paste), what was
  loaded, the Google choice and "Forget this server".
- **Left:** the box, with a switch "Read as: Guess / English / Query"; under it the messages with their suggestion
  buttons, the readings (numbered for Alt+1 to 9), "In other words", then Recent.
- **Right:** the result, the copy buttons (the first one shows Ctrl+Enter), the form choice for a query, what the
  server check found, then the search parameters panel.
- On a phone everything goes in one column in that order.

## Rules

- **The guess.** The text is a query when, without the spaces around it, it starts with `http://`, `https://`,
  `GET `, `POST `, `[base]` or `/`, or a word followed straight by `?`, or a word with a capital first letter followed
  straight by `/` (`Patient/123/Observation`), or has an `=` before its first space. Anything else is English
  **(call; the capital and `/` were added after the review)**.
- **Copy URL** is the server's address, a `/`, and the encoded query; for the POST form it is the address and the
  POST path. Without an address the URL and curl buttons are replaced by a link that opens "Your server".
- **Copy curl** is `curl` with `-H 'Accept: application/fhir+json'` and the URL in single quotes; the POST form adds
  `-X POST`, the form content type and `--data` with the body. A `'` in the URL or body is written `%27`, so the same
  command works in bash, zsh and PowerShell 7 **(call)**.
- **The address** must start with `http://` or `https://`; a `/` at the end is dropped.
- **The capability statement** is read by the library (`ServerProfile.FromCapabilityStatement`), and its error is
  shown when it cannot be read. The page reads the names of the server's search parameters from the same JSON for the
  panel. If the browser cannot keep it (it can be large), the page says it is kept until the tab is closed.
- **The parameters panel** follows the type of the search, and has a choice of any type of the version. The filter
  matches the code and the description.
- **Recent** gets a text when one of its results is copied. At most 20, newest first, no repeats; clicking one puts it
  back in the box. A button clears the list.

## Where things go

- `src/HotSearch.Demo/wwwroot/tool/index.html`: the static part of the page, `<base href="../">`. `App` shows the tool
  when the address ends in `tool/` **(call)**.
- Logic without the browser, with tests in `tests/HotSearch.Demo.Tests`: the guess, the URL and curl, the address,
  the server statement, the recent list, and a server profile in `Workbench`.
- The demo links to the tool from its header. The demo README describes the tool.

## Constraints

- The library does not change.
- No request to another site: no web fonts, analytics or CDN.
- Keyboard use, visible focus, and text contrast of at least 4.5 to 1.
