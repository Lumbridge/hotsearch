# Versions and releases

## Intent

Hotsearch is public and MIT licensed. The owner wants each version shipped to NuGet and to winget, starting at
0.1.0. Shipping is one step for the owner, and nothing is published without it.

## Decisions

- Versions follow Semantic Versioning, and the first is **0.1.0** (the owner's choice). While the major version is
  0, a change that breaks callers of the public C# interface raises the minor version, such as 0.2.0. A fix raises the
  patch version. From 1.0, a break raises the major version.
- A text that gives a different query after a change is listed in the release notes, so that callers can see it.
  `PublicInterfaceTests` already shows each change to the public types.
- **The tag is the version.** Pushing the tag `v0.1.0` releases 0.1.0. The number is written nowhere else, so it
  cannot disagree with the tag. Builds that are not a release are `0.0.0-dev`. A tag that is not on `main`, or is not
  a version, stops the release.
- What ships:
  - NuGet: `HotSearch`, the library, and `HotSearch.Cli`, the .NET tool with the command `hotsearch`. Each has
    symbols, a link to its source, the MIT licence and a README.
  - A GitHub release: `hotsearch-<version>-win-x64.zip` and `-win-arm64.zip`, each with a native `hotsearch.exe`
    (Native AOT: 8.5 MB, no .NET needed, about 55 ms to start against 195 ms), `LICENSE` and `NOTICE`.
  - winget: `Lumbridge.Hotsearch`, a portable package made from those zips, with the command `hotsearch`.
- `hotsearch --version` prints `hotsearch <version>`.
- A release is built with the newest .NET 10 SDK, and warnings are errors, so a runtime with a known advisory stops
  it. This computer's SDK has runtime 10.0.13, which has one.
- The owner does what only an account holder can, once: a nuget.org account with a trusted publishing policy for
  this repository and workflow (no stored API key), the first winget submission, and a token for later winget
  updates. Until each is set up, its step of the release is skipped and the rest still runs.
- The release workflow can also run by hand as a rehearsal. It builds and tests everything and publishes nothing.

## Approaches

1. **The tag alone (chosen).** One place for the number. A build from source cannot tell its version, so it is
   `0.0.0-dev`.
2. A version in `Directory.Build.props` that the tag must match. A source build knows its version, but each release
   changes two places, and a mismatch stops it.
3. MinVer or Nerdbank.GitVersioning. Each computes the version from git, but is a package, and the design keeps
   Hotsearch free of packages.

## Not now

- After 0.1.0 is on NuGet, `EnablePackageValidation` with 0.1.0 as the baseline compares each build's public
  interface with the release. Under 1.0, that makes a break fail the build.
- Signing the exe. winget accepts unsigned packages.
- Builds for Linux and macOS. The .NET tool covers them.
