# Initial Windows build validation

Tested on this Windows laptop on 2026-12-04, against the source and runtime versions in `versions.json`. This is an initial development build. Full T3 feature certification remains pending.

A follow-up [code compatibility audit](CODE-COMPATIBILITY.md) reproduced and fixed missing proxy model discovery, exercised native model switches and concurrent forks, tested concurrent child-session affinity, and ran the installed Claude Code CLI through Codex translation and simulated quota failover. It also separates T3's control-plane behavior from model proxy behavior and records remaining live coverage.

## Desktop dashboard update

The redesigned native Windows UI was built and checked on 2026-12-04. It follows the supplied dark dashboard reference while retaining the independent supervisor and existing proxy profile. The upstream inference, translator and orchestration code was not changed by this UI update.

- Self-contained Windows x64 publish and both the custom core and standard upstream server compile passed.
- 30 UI/data checks passed: five-account arithmetic; disabled and missing accounts; stale readings and passed resets; burn and drain calculations; reset and collection gaps; first-render provider filters; actual management-API quota collection against a local fixture server; private history persistence; corrupt JSON and invalid journal schema recovery; email visibility; all seven pages; chart controls; and empty states.
- 23 Windows process checks passed, including the existing authentication, startup, OAuth URL/cancellation and lifecycle coverage, plus daemon-owned quota journaling and refresh after the desktop window exits.
- Native windows were captured and visually inspected at 1440 and 1130 client widths. Populated captures use synthetic `.invalid` accounts and local test data; they are not evidence of the owner's live quotas. Empty production states contain no generated usage data. Per-monitor transitions, accessibility screen readers and Windows sign-in startup remain live checks.

The collector queries only the Codex usage endpoint via the local management API. It records hashed identities, with 30-day / 100,000-sample retention. Forecasts require complete observations from every enabled account, readings younger than 15 minutes, future reported resets, and enough recent burn history. Other providers' desktop authorization and quota collection are not implemented. No real account login or paid inference was used for this update. The live T3 certification statuses remain pending.

Reproduce the current checks using the build and test commands in `README.md`. Local capture and check outputs are under `dist/ui-evidence` and are excluded from Git.

## Passed

- Seven complete Go package suites: the desktop core, Responses handlers, authentication manager, session extraction, runtime executors, executor helpers, and SDK service. These include the upstream continuation, interruption, steering, quota, and subagent-affinity regression tests.
- Twenty repetitions of the new five-account switching fixture in each WebSocket mode. It exercises the real Responses handler, authentication manager, and Codex executor with simulated account quotas, retaining tool contracts, call IDs, and a T3 task ID. Both full-duplex steering and ordinary WebSockets passed.
- The actual installed Codex 0.173.0 app-server, with an isolated temporary home and a local simulated model backend: client-key header authentication, a native code-mode tool round trip, native fork, resumed parent, and quota-driven switching across two accounts passed.
- Twenty Windows process smoke checks: restricted credential directory, stable independent keys, HTTP authentication, separation of management and client access, OAuth URL generation and cancellation, singleton daemon, native UI rendering, UI/process lifetime independence, core crash recovery, supervisor EOF shutdown, and graceful stop.
- Self-contained Windows x64 desktop publish, Go core build, whitespace checks, and visual inspection of the native manager.

## Not certified

The owner has not connected the five real ChatGPT Business accounts to this build. Real OAuth exchange and renewal, quota eligibility, business spend limits, and the complete T3 workflow list in `compatibility.csv` have not been verified. No production account tokens were copied into the test fixtures. No paid model request was used by these checks.

The isolated native runtime rejected a harmless shell-command probe with `blocked by policy`. The native tool test therefore uses a pure code-mode operation. It certifies the code-mode tool round trip, not shell execution or permission escalation. No command policy was changed.

Automated evidence is recorded separately from live certification in `compatibility.csv`. A passing proxy or runtime fixture does not change a T3 feature's live certification to passed. Native plugins were disabled only in the isolated Codex fixture to avoid background marketplace downloads and Windows cleanup races; the shipping proxy profile does not disable plugins.

## Required live phase

Connect the five accounts in the native manager, add a manually configured Codex provider using the generated launch arguments, connect the local usage hub, and exercise every row of `compatibility.csv` while repeatedly forcing account exhaustion, reconnects, cancellation, and application restarts. Preserve and investigate each failing reproduction before certifying that row. Use T3's own separate background service if agent work must continue after closing T3.

## mProx rename and standalone repository (2026-12-04)

The app was renamed from T3 Proxy to mProx (`mProx.exe`, `mprox-core.exe`, data in `%LOCALAPPDATA%\mProx`, Codex provider ID `mprox`) with a new pixel-art moon icon. The core now uses only its build-time model catalogs and no longer polls the original project's catalog servers. Upstream-only CI, release, Docker Compose, sponsor and translation files were removed, as was the `upstream` git remote.

- Go: `go vet` and `go test ./cmd/mprox-core/...` passed; `./cmd/server` still compiles.
- Windows: `windows/build.ps1` produced `dist/mProx-windows-x64.zip`.
- Process smoke test: 23 of 23 checks passed against the packaged build, including the `mprox` provider ID in generated launch arguments.
- UI test: 31 of 31 checks passed, including a new check that the mProx brand and pixel logo render.
- Native Codex fixtures (installed `codex.exe` app-server against a simulated backend): model discovery, tool/fork/resume across accounts, and model switch with concurrent forks all passed with the `mprox` provider ID.

## Quota dashboard redesign (2026-12-04)

The quota view now has the following:

- Grouped toolbar controls.
- Provider tabs with icons and counts.
- Pool-empty, first-empty, next-reset and burn statistics.
- A larger chart with reset step labels, a projected-empty marker and a hover readout.
- A future-usage multiplier, an optional per-account overlay, and 24-hour / 7-day / 14-day date navigation.

Projections now repeat resets at each window's reported length. Narrow windows move the statistics under the headline figure.

- UI test: 37 of 37 checks passed. New checks cover recurring resets, the usage multiplier, empty-time calculations, reset gains, the date range, the per-account overlay and hiding the projection.
