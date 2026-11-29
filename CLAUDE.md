# CLAUDE.md

Ancilla is an unofficial Halo Infinite stats viewer: a .NET 10 Blazor app that calls the undocumented
services behind halowaypoint.com with the user's Spartan token. The pages live in a Razor class
library (`Ancilla.UI`) with two hosts: the desktop app (`Ancilla.App`, .NET MAUI Blazor Hybrid, Windows
only) and a web dev host (`Ancilla.Web`, interactive server rendering) for hot reload and the
browser tests. See README.md for features, the API endpoint table and data quirks.

## Commands

```powershell
dotnet build                                                   # from the repo root (Ancilla.sln)
dotnet test                                                    # every test project (first run downloads Chromium)
dotnet test --filter "FullyQualifiedName!~Ancilla.Web.E2E"     # everything but the browser tests
.github/scripts/privacy-check.sh                               # no tokens, XUIDs, film data or machine paths
dotnet run --project src/Ancilla.Web --launch-profile http     # http://localhost:5260
dotnet watch --project src/Ancilla.Web --launch-profile http   # same, with hot reload
dotnet run --project src/Ancilla.App                            # the desktop app (Windows; needs the MAUI workload)
dotnet run --project site -- --out _site                       # the project website, as static HTML
HALO_SPARTAN_TOKEN=... dotnet run --project src/Ancilla.Theater.Cli -- drift   # live API shape vs models and fixtures (the user runs it)
```

`Ancilla.App` isn't in `Ancilla.sln`: it needs the MAUI workload and only builds on Windows (its
WinUI target), so `dotnet build` from the root skips it. Build it on its own on Windows after
changing it, or anything it registers.

With `dotnet watch`, some edits (new types, changed record parameters, `Program.cs`) can't be
hot reloaded and force a restart. A restart drops every session, so the user signs in again unless
`HALO_SPARTAN_TOKEN` is set. If you change a record's shape or other structure, tell the user
a restart is coming.

Tests (see the README's Tests section for the full table):

- `tests/Ancilla.Core.Tests` (xUnit): the API client, progress and service record maths, caches, snapshots.
- `tests/Ancilla.Data.Tests` (xUnit): the SQLite archive, its migrations, snapshot import and export.
- `tests/Ancilla.Theater.Tests` (xUnit): film decoding. Its films are synthetic, built bit by bit in
  `tests/Ancilla.Testing/Synthetic.cs`.
- `tests/Ancilla.UI.Tests` (xUnit, bUnit): `Ancilla.UI`'s services, `HaloSession`, and pages and components
  rendered without a browser. Derive from `Components/ComponentTest`; click through its `Click`/`OnRenderer`
  helpers, because pages re-render as background data arrives. It registers the web host's
  `IThemePreference` and `IFileExport`; set `Theme.Saved`, or register another `IFileExport`, to act as
  the desktop app.
- `tests/Ancilla.Web.E2E` (Playwright, axe): the web dev host in Chromium on a loopback port, signed in via
  `HALO_SPARTAN_TOKEN`, with axe run on every main page in every theme. `SiteTests` checks the project
  website the same way, and `SiteScreenshots` takes its screenshots when `ANCILLA_SITE_SCREENSHOTS` is set.
- `tests/Ancilla.Testing`: `FakeHalo`, a fake of the Halo services serving a made-up `HaloWorld`
  (films included, for its two custom games). Pages and the browser tests talk to it instead of halowaypoint.com. Add new endpoints here when you add them
  to `HaloWaypointClient`, and new pages to the routes in `SmokeTests` and `AccessibilityTests`.
  `Fixtures/` holds one hand-written response per endpoint in the real shape (never a recorded one), with
  XUIDs as `{xuid:NobleSix}` placeholders. A new endpoint also needs an entry in `ApiContract.Endpoints`
  (`src/Ancilla.Core/ApiContract.cs`), a fixture and a parsing test in `ApiContractTests`; a new model
  field needs adding to its fixture. Tests fail otherwise.

All test data is made up and Halo-themed (Noble Team, Blue Team, Sangheili). Never add real film
data, API responses, gamertags or XUIDs as fixtures. Write XUIDs in hex (`Spartans.Xuid`), so the privacy
check never sees a decimal one. Verify changes by building with zero warnings and running the tests.
For UI changes, also run the app. CI (`.github/workflows/ci.yml`) runs the privacy check, then builds
with warnings as errors and runs the tests on Ubuntu and Windows, with the browser tests in a separate
Ubuntu job and the desktop app built on Windows, for every pull request and every push to `main`. Each build-and-test job writes a coverage
summary to its page (reported, not enforced); see the README for running it locally. Dependabot (`.github/dependabot.yml`) opens weekly PRs
updating NuGet packages and the Actions CI uses; minor and patch updates come grouped. Every page needs a real Spartan token,
so you can't check pages against live data yourself; the fake backend shows they work, not that the
real API still returns what the fake does. Say so rather than claiming a page works.

## Layout

- `src/Ancilla.Core`: no NuGet dependencies, no ASP.NET. Holds the API client
  (`HaloWaypointClient`), JSON models (`Models.cs`, `StatsModels.cs`), progress maths
  (`ProgressService`), `HaloCache`, `SnapshotStore`, the Forge map navmesh reader (`NavMesh`), and the API
  contract and drift check (`ApiContract`, `JsonShape`).
- `src/Ancilla.Data`: the local SQLite archive (`ArchiveStore`) of matches, skill results, UGC names and
  progress snapshots, keyed by XUID, with numbered schema migrations in `ArchiveSchema`. It's the only
  project that uses `Microsoft.Data.Sqlite`. Add a schema change as a new migration at the end; never
  edit a released one. `HaloSession` reads through it: memory cache, then archive, then the API.
- `src/Ancilla.UI`: the Blazor app itself, a Razor class library both hosts share. It uses packages
  only, never the ASP.NET shared framework (`HttpContext`, endpoints, middleware), so the MAUI head
  can reference it and it builds and tests on Linux. Its static files are served at `_content/Ancilla.UI/`.
  - `Services/HaloSession.cs`: the signed-in client and the player's data, and the only thing pages
    should call for Halo data. Scoped per circuit on the web host, a singleton in the desktop app.
    A player's service records, history, matches list and skill results are a `PlayerData`, from
    `Session.Player(xuid)` (anyone) or `Session.Mine` (the signed-in player). Progress, snapshots,
    backfill and export stay on the session: they're yours only. Only your history, skill results and
    scoreboards go into the archive; another player's stay in memory (`MemoryHistory`) until sign-out.
  - `Services/AssetCache.cs`: token-gated CMS images, held in memory and served at `assets/{key}`
    (an endpoint on the web host, `AssetFileProvider` in the desktop app).
  - `Services/AncillaServices.cs`: `AddAncilla`, the registrations both hosts share.
    `Services/HostServices.cs`: what differs per host, `IThemePreference`, `IFileExport` and
    `IWaypointSignIn` (embedded sign-in; the web host's isn't available).
  - `Services/TokenSources.cs`: `ISpartanTokenSource` (pasted, environment variable, embedded
    sign-in). `HaloWaypointClient` asks the session for a new token on a 401; when the source can't
    get one, the session is `Expired` and the sign-in page shows, keeping the player's data.
  - `Services/Themes.cs` and `wwwroot/app.css`: the theme catalogue and its CSS variables.
  - `Components/Pages`: one page per route. `Components/Shared`: charts and widgets.
    Each component has a `.razor.css` scoped stylesheet.
- `src/Ancilla.App`: the desktop app, a .NET MAUI Blazor Hybrid head (WinUI). It
  shows `Ancilla.UI`'s `Routes` in a `BlazorWebView` (`MainPage.cs`), whose file provider also serves
  `assets/`. It keeps the theme in MAUI `Preferences` and saves exports to Downloads. `SignIn/` and
  `Platforms/Windows/WebProfile.cs` are its `IWaypointSignIn`: halowaypoint.com's sign-in in a native web
  view with its own cookie store, and hidden silent sign-ins (`prompt=none`) for new tokens.
- `src/Ancilla.Web`: the web dev host. `App.razor` (the page shell, which reads the theme cookie),
  `Program.cs` (the `/assets` endpoint) and the reconnect modal. Nothing else belongs here.
- `site/`: the project website (GitHub Pages, published by `.github/workflows/site.yml`). Razor
  components rendered to static HTML by `HtmlRenderer`, reusing `Ancilla.UI`'s `Logo` and `app.css`.
  No scripts, cookies, analytics or third-party requests. Its copy is public: keep it plain, accurate
  about what the app does, and in step with the About page (privacy) and the README (sign-in). Every page
  carries the disclaimer through `SiteLayout`. Add a page to `SiteBuilder.Pages`.
- `installer/`: the Windows installer. `build.ps1` publishes `Ancilla.App` self-contained (with the
  Windows App SDK runtime) and packs it with Inno Setup (`Ancilla.iss`) into a per-user, unsigned
  installer, plus `SHA256SUMS.txt`. `.github/workflows/release.yml` runs it on `v*` tags and creates
  the GitHub Release. Never change the `AppId` in `Ancilla.iss`: upgrades and uninstalls find the app by it.
- `branding/`: source logo and the full favicon suite. The icons the hosts use are copied into
  `src/Ancilla.Web/wwwroot` and `src/Ancilla.App/Resources`, and the navbar logo is inlined in
  `src/Ancilla.UI/Components/Shared/Logo.razor` (charcoal parts use `currentColor` so it follows each theme).
- `tests/`: unit, component and browser tests, and the fake Halo backend they share (see Commands).
- `src/Ancilla.Theater`: library that decodes Theater films into match analysis (see its `README.md`
  and `FORMAT.md`). `MatchTimeline` is what the match timeline page shows. It references
  `Ancilla.Core`, and `Ancilla.UI` references it.
- `src/Ancilla.Theater.Cli`: the research console (`fetch`, `inspect`, `timeline`, and `drift`, the API drift check), run with
  `dotnet run --project src/Ancilla.Theater.Cli -- <command>`. Films contain every player's gamertag and XUID: keep them in its cache outside
  the repo, and never commit film data or paste other players' gamertags into code, docs or
  commit messages.

## Architecture rules

- All Halo calls happen in the app's .NET process, never in page JS or web storage. The Spartan
  token lives only inside `HaloWaypointClient`, in that process's memory. Never log it, render it,
  pass it to JS interop, put it in a URL, cookie, web storage, preferences or file, or include it in
  exception messages. On the desktop app, the sign-in web view's cookie store also holds the token,
  as halowaypoint.com's own session cookie; Ancilla only reads it from there.
- On the web host, render mode is `InteractiveServer` with `prerender: false`, set once in
  `App.razor`, so the scoped `HaloSession` survives navigation and API calls aren't made twice. The
  desktop app has one `HaloSession` for the whole app. Don't write pages that depend on which host
  they're in: anything host-specific goes behind an interface in `Services/HostServices.cs`, with an
  implementation in each host.
- Shared caches (`HaloCache`, `AssetCache`) are singletons used by every session. Only put data
  in them that is the same for every user and never changes: finished matches, versioned UGC,
  medal metadata. Keep per-player data in `PlayerData` (through `HaloSession`), or key it by XUID.
- Throttle parallel API calls through `HaloSession._throttle` (8 at a time).
- Catch `HttpRequestException` for optional data (gamertags, skill, UGC) and degrade quietly.
  Don't let one failed request break a page.
- Keep `Ancilla.Core` free of package and web dependencies.

## Conventions

- British English in UI text, comments and identifiers (`Normalise`, `colour`, `localised`).
- UI copy is plain and direct, uses sentence case, and avoids jargon. Explain derived numbers on
  the About page whenever you add or change one.
- Every chart has a "Show as table" alternative. Chart colours use `--viz-1`, `--viz-2` and
  `--viz-neg`. Keep 3:1 contrast for chart marks and 4.5:1 for text in every theme.
- Firefight/PvE matches (`RecentMatch.IsPve`) stay out of Trends and Insights.
- Nullable reference types are on. Keep the build free of warnings.
- Update README.md when you add a page, endpoint, setting or theme.

## Privacy and security

- Never commit tokens, personal gamertags, XUIDs, or machine paths. `bin/` and `obj/` are
  gitignored because they contain absolute paths.
- Don't render absolute paths in the UI. Use `SnapshotStore.DisplayPath`, which shows the home
  folder as `~`.
- IDs go into Halo API URLs, and some come from the address bar. `HaloWaypointClient` checks
  every ID it puts in a URL with `HaloIds.RequireGuid` / `RequireXuid`. Keep doing that for any
  new endpoint. Pages taking an ID from the route check it with `HaloIds.IsGuid` / `IsXuid`
  first and show a friendly message. `HaloSession` skips malformed IDs from API data, because a
  bad ID now throws `ArgumentException`, not `HttpRequestException`.
- The web dev host is meant to run on localhost only. `HALO_SPARTAN_TOKEN` signs in every visitor, so
  never add anything that makes it listen on other interfaces by default. The desktop app doesn't
  listen at all; keep it that way.
- Keep the unofficial-fan-project disclaimer on the About page, in the footer, in the README and on
  every page of the website.
