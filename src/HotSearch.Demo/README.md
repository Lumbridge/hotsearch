# Hotsearch demo site

One page where a person can use Hotsearch and try guided examples. The library itself runs in the browser (Blazor
WebAssembly), so there is no server part, and what a person types is not sent anywhere. The page's content security
policy makes the browser block requests to other sites.

Run it:

```
dotnet run --project src/HotSearch.Demo
```

Then open the address that it prints. To choose the address, add `--urls http://localhost:5820`.

Make the static files:

```
dotnet publish src/HotSearch.Demo -c Release -o artifacts/demo
```

`artifacts/demo/wwwroot` is the whole site. Any static web server can serve it, also from a folder of a site. The
server must send `.wasm` files as `application/wasm`. The first visit downloads about 3 MB when the server uses the
`.br` files that are next to the others, and about 10 MB when it does not.

On GitHub, `.github/workflows/pages.yml` tests and publishes the site to GitHub Pages each time that the library or the
demo changes on `main`. It starts to do that when Pages is turned on: Settings, Pages, Source: GitHub Actions.

## Where things are

| File | What it has |
|---|---|
| `Guide.cs` | The guided examples. To add one, add a line with the text and what it gives. A test checks every line. |
| `Workbench.cs` | What the translator on the page does, without the browser. |
| `Marks.cs`, `QueryParts.cs` | The words to underline, and the parts of a query. |
| `*.razor`, `wwwroot` | What the page looks like. |

A text on the page can be at most 500 characters. An ambiguous text that links three or more records can still make the
page stop for a few seconds.
