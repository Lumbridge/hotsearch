# Releasing

A release is one tag. Pushing `v0.1.0` releases 0.1.0. The workflow `.github/workflows/release.yml` checks that the tag
is a version and is on `main`, runs every test and then publishes:

1. A GitHub release with `hotsearch-<version>-win-x64.zip`, `-win-arm64.zip` and the three `.nupkg` files. Each zip has
   `LICENSE`, `NOTICE` and a native `hotsearch.exe` that needs no .NET.
2. The NuGet packages `HotSearch` (the library), `HotSearch.BigQuery` (the library for BigQuery SQL) and
   `HotSearch.Cli` (the .NET tool), with their symbols. They have the same version.
3. A pull request to winget that adds the version to `Lumbridge.Hotsearch`.

Each of 2 and 3 runs only once it is set up, below. Without them, the release still makes the GitHub release.

## Choose the version

Versions follow [Semantic Versioning](https://semver.org).

- Before 1.0: a change that breaks callers of the public C# interface raises the minor version (0.1.0 to 0.2.0). So
  does a new feature. A fix raises the patch version (0.1.0 to 0.1.1).
- From 1.0: a break raises the major version, a feature the minor version and a fix the patch version.
- A change to `PublicInterfaceTests` is a change to the public interface.
- A text that gives a different query than before is a change too, even when it is a fix. Say it in the notes.
- A version with a dash, such as `0.2.0-beta.1`, is a prerelease. It goes to GitHub and NuGet as a prerelease. It does
  not go to winget.

## Release

First, on `main`, put the new version in two places. A test checks that they agree:

- The `PackageReference` lines of `README.md`.
- A new section at the top of `src/HotSearch.Demo/wwwroot/changelog/index.html`, with the date and what changed.

Then, from an up-to-date `main`, with the notes as the message of the tag:

```powershell
git switch main
git pull
git tag -a v0.1.0 -m "First release: plain English to FHIR search queries and back. STU3, R4 and R5."
git push origin v0.1.0
```

Then watch the run on the Actions page. To rehearse first, run the workflow by hand from the Actions page (Release, Run
workflow). A rehearsal builds and tests everything with the version `0.0.0-rehearsal.<run>`. It publishes nothing.

A tag that is wrong can be deleted before anything is published: `git push origin :refs/tags/v0.1.0`. Because a version
on NuGet can be unlisted but not deleted or replaced, the next fix is a new version.

## Set up once

### NuGet

1. Sign in to [nuget.org](https://www.nuget.org) with a Microsoft account and choose a username.
2. Under your account, open **Trusted Publishing** and add a policy for GitHub Actions:
   owner `Lumbridge`, repository `hotsearch`, workflow file `release.yml`, environment `nuget`. Give it the scope to
   push new packages and package versions. Under its packages, list `HotSearch`, `HotSearch.BigQuery` and
   `HotSearch.Cli`. A new package needs its name added there before its first release. Without it, NuGet answers its
   push with 403.
3. On GitHub, in the repository's Settings, Secrets and variables, Actions, Variables, add the variable
   `NUGET_USER` with your nuget.org username. It is a name, not a secret.
4. If you want to approve each NuGet upload by hand, add yourself as a required reviewer of the environment `nuget`
   (Settings, Environments). The environment appears after the first release or can be made there first.

No API key is stored. Each run exchanges a GitHub token for a NuGet key that lasts one hour.

### winget

winget packages are pull requests to [microsoft/winget-pkgs](https://github.com/microsoft/winget-pkgs), checked by
its robots and reviewers. The first version, 0.1.0, was sent by hand as
[microsoft/winget-pkgs#508754](https://github.com/microsoft/winget-pkgs/pull/508754), from the fork
`Lumbridge/winget-pkgs`. Its manifests are in `manifests/l/Lumbridge/Hotsearch/0.1.0`. Microsoft's bot asks the
owner of the GitHub account to sign its Contributor License Agreement once; until then the pull request cannot merge.

Once that pull request is merged:

1. Make a classic personal access token with the `public_repo` scope only. wingetcreate uses it to fork winget-pkgs
   and open the pull request for each new version.
2. Add it as the repository secret `WINGET_TOKEN`.
3. Add the repository variable `WINGET_PACKAGE` with `Lumbridge.Hotsearch`.

From then on, each release that is not a prerelease sends its own pull request.

## Later

- When `Lumbridge.Hotsearch` is in winget, add `winget install Lumbridge.Hotsearch` to the Install section of
  `README.md`.
- From 1.0, turn on package validation against the last release so that a break of the public interface stops the build:
  `<EnablePackageValidation>true</EnablePackageValidation>` and
  `<PackageValidationBaselineVersion>1.0.0</PackageValidationBaselineVersion>` in each packable project. Before 1.0 the
  check would only get in the way: a break is allowed in a minor version.
