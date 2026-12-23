# Initial Windows build validation

## v0.1.4 built-in desktop updater (2026-12-23)

Settings now shows the installed version, checks GitHub releases on request (including development releases), and offers an architecture-matched download and installation. Downloads are cancellable and complete checksum, package, provenance, version and executable checks before any proxy interruption. Installation requires confirmation, uses a temporary copy of the manager, preserves the data profile and startup path, and restarts a proxy only if it was already running. File replacement failures and failed startup checks restore previous app files; the latest backup and result remain beside the app. Older successful backups are pruned after another successful update. Versions before v0.1.4 need one manual upgrade to obtain this feature.

- 174 UI/data checks passed, including installed-version display, initially unavailable install actions, available-release/download/cancel states and control layout at 900, 1130 and 1440 pixels. Synthetic Settings captures were inspected.
- 51 startup/update checks passed against the self-contained x64 manager/core. Fixtures cover version and preview ordering, drafts, architecture selection, no downgrade offers, trusted release URLs, API rate limiting, cancellation, streamed downloads, size limits, matching release/asset/executable checksums, clean build provenance, wrong versions/architectures, unexpected files and archive traversal.
- Packaged installation checks exercise the copied installer with paths containing spaces and apostrophes, exclusive installation locking, locked app files, startup-failure rollback, a complete stop/replace/restart cycle with fresh daemon/core PIDs, preserving configuration/connection keys/credentials/history/unrelated app files, and leaving a stopped proxy stopped. Downloads and rejected packages are checked against a running fixture proxy to verify its PIDs do not change.
- The original packaged process suite passed all 34 checks. The standard Go server compiled; no Go source or routing/profile setting changed.
- The first new fixture compared a never-started configuration against one after the core's normal first-start management-key normalization. The fixture was corrected to snapshot the established profile after its first ready state; subsequent updates preserve that configuration byte-for-byte.

Tests use isolated profiles, synthetic release metadata and local fixture downloads. Fixture archives explicitly identify themselves as clean builds for validator testing and are not published. Real GitHub assets are independently checked during publication. The installed v0.1.0 app/core were not restarted, replaced or stopped. Physical DPI transitions, real Claude OAuth renewal/inference and recovery after power loss during replacement remain outside automated acceptance. An interrupted replacement retains its backup for manual recovery.

## v0.1.3 UI graphs, responsiveness, and startup (2026-12-22)

The UI now consistently uses blue for Codex and orange for Claude, rather than colouring charts by their session/weekly window. Account views stack provider-coloured bands on the pool-total scale. Drain charts use readable, non-overlapping bins and time-weighted averages, excluding missing collection intervals and reset boundaries. Historical gaps remain visible, range edges include neighboring observations, and reset labels no longer crowd the graph.

View-only controls update existing charts instead of rebuilding the entire page. Pool summaries and rendered chart layers are cached; hover and short timer ticks reuse them. Initial history loading and refresh-time summaries run off the UI thread. Start/Stop controls reflect the actual daemon state and remain correct after account operations.

- 159 UI/data checks passed in independent parent runs, covering the existing provider/OAuth/data checks plus provider-colour pixel audits, stacked totals, graph gaps and edges, bin sizing, uneven refresh cadence, date ranges, 900/1130-pixel layouts, scroll/focus retention, daemon control states, and asynchronous history loading.
- Synthetic journals cover about 55,000 samples and the 100,000-sample retention cap. The asynchronous initial-load regression reads a 100,000-sample file and runs under the real WinForms message loop. The first draft of that fixture used only `DoEvents` and failed with a control-disposal exception; it was corrected to use the same message-loop scheduling as production before validation passed.
- Nine isolated startup checks passed. Windows command-line parsing verifies paths containing spaces, trailing separators, drive roots and UNC roots, preserving the data profile's existing control-pipe identity. Startup detection is scoped to both the executable and data directory, and disabling another copy cannot unregister the current installation.
- Parent-inspected captures cover both providers, both quota windows, stacked and drain views, hover tooltips, and narrow layouts. These are synthetic WinForms captures, not live-account screenshots.
- The self-contained Windows x64 package passed all 34 startup/process checks. The desktop core, Claude API handler, and OpenAI API handler Go suites passed again, and the standard server compiled. No Go source or routing/profile setting changed; the earlier complete 114-suite Go run is recorded in the v0.1.2 section rather than claimed as a new full-suite run here.

The installed v0.1.0 app/core were not restarted, replaced, or stopped. At the user's request, its background daemon was registered in the current user's Windows sign-in startup entry and the command was read back; an actual sign-out/reboot was not performed. The native Computer Use helper was unavailable, so compositor-specific scrollbar appearance and physical monitor/DPI transitions remain unverified. The original inference, routing, retries, credentials and configuration are unchanged. Earlier dated sections describe their own builds.

## v0.1.2 Claude revalidation and original routing (2026-12-22)

The unshipped parallel-child investigation changes were discarded. The desktop profile retains the original parent-account inheritance, one additional credential retry round, five credentials per round, and no cooldown waiting. There is no added child-count limit, independent-child routing change, or startup configuration migration. The inference runtime and desktop production code are unchanged from the reviewed `acbe5326` baseline.

- 103 desktop/data checks passed, including Claude authorization-address validation, callback state checks, sign-in completion/cancellation, separate Claude quota collection and display, provider filtering, client-key-only connection settings, and asynchronous refresh behavior.
- New startup regressions verify the original routing defaults and byte-for-byte preservation of an existing custom configuration, including its existing connection port.
- Installed Claude Code 2.1.353 completed the native CLI fixture through the Messages-to-Codex proxy path after a simulated first-account quota refusal. It used an isolated temporary CLI configuration, fake credentials, and a local model backend.
- The desktop core, Claude authentication, and Claude API handler Go package suites passed.
- The self-contained Windows x64 package passed all 25 isolated process checks, including Claude authorization URL/callback setup and cancellation, daemon independence, and crash recovery. The standard Go server also compiled.
- Claude quota and connection captures were inspected, including the narrow 900-pixel connection view.

The initial unrestricted `go test ./... -count=1` run passed 110 package suites and failed four packages: a 500 ms HTTP connection-close deadline, the Claude cache-control test's 20 ms performance threshold, a WebSocket error-frame assertion, and two Home lifecycle synchronization assertions. No runtime or test thresholds were changed. The HTTP and Claude performance tests each passed three isolated repetitions; the WebSocket overload test passed 20 isolated repetitions.

The complete controlled rerun, `go test -p 2 -parallel 2 ./... -count=1`, passed all 114 tested package suites, including the full Claude authentication, management OAuth, provider executor, translator, API handler, and SDK suites. Both the initial failures and the successful lower-parallelism rerun are recorded here rather than describing the initial run as a pass.

The installed mProx 0.1.0 process and its configuration were inspected read-only and were not replaced, restarted, or modified. No Claude credential is connected locally. Real Anthropic authorization-code exchange, token renewal, inference, live account eligibility, and complete T3 workflows therefore remain unverified; no paid inference was requested. This remains a development release, not full live-provider certification.

## Claude accounts and desktop responsiveness (2026-12-05)

The desktop now supports adding and reauthorizing Claude accounts through the maintained v8 OAuth API, collecting the Claude OAuth usage endpoint, displaying reported plan metadata, and copying Claude Code environment settings. Session and weekly quotas stay in separate provider pools. Model-specific Claude limits and extra usage billing are outside these charts.

The UI now wraps toolbar and account controls at narrow widths, sizes explanatory cards to their text, fits the initial window to the working area, retains scroll position and keyboard focus across chart changes, and reapplies native dark styling to recreated controls. Background reads no longer disable account actions; an explicit refresh queues behind an active read. History loading during refresh runs off the UI thread, and forecast scans are cached across repaints.

- 100 desktop/data checks passed, including mixed-provider collection, invalid quota and OAuth data, automatic sign-in completion and cancellation, client-key-only connection copying, provider filtering, delayed local responses, aging forecast invalidation, account identity retention, duplicate credential/history handling, and rendering after a lost refresh acknowledgement. The asynchronous refresh regression runs under the real WinForms message loop.
- Native captures at 900, 1130, and 1440 client widths were visually inspected. The narrow-window runs also verify header separation, reachable account actions, wrapped quota controls, scrolling and keyboard focus.
- 25 packaged Windows process checks passed, including Claude authorization URL generation, local callback startup and session cancellation, as well as daemon independence and crash recovery.
- The standard Go server compiled. The desktop core and Claude handler Go test suites passed. The Windows x64 self-contained app and core were packaged together.

Tests use isolated temporary data and local simulated responses. No real account was authorized and no paid inference was requested. Real Claude OAuth exchange/renewal, account eligibility, model-specific exhaustion, live T3 workflows, and physical monitor/DPI transitions remain unverified. Earlier results below describe their dated builds.

### Broader audit and publishing

The complete `go test ./... -count=1` run passed 112 package suites and failed two pre-existing Go tests under concurrent load: `internal/api/TestServerRejectsIncompleteUnauthenticatedRequestBodiesPromptly` (a 500 ms connection deadline) and `sdk/cliproxy/TestDiscoveryManagerConcurrentShutdownIsSafe` (initial advertisement setup). Both passed in isolation; the discovery test passed three consecutive repetitions. No Go production or test code changed in this update. The full run is recorded as failed, rather than reported as a complete pass.

The audit fixed account-to-forecast association when credential order changes, forecast expiration without new journal writes, timestamp overflow from invalid reset durations, and per-account lines crossing collection gaps. The existing daemon/process boundaries were rechecked against the built app.

Publishing now tests the core, Claude/OpenAI handlers, desktop UI, and process lifecycle before releasing native x64 and ARM64 packages. The release workflow publishes the identical ZIP files and checksums to GHCR as an OCI artifact, checks registry digests against the release files, and associates the package with this repository. A retry reuses existing release assets. README download links point directly to the versioned Windows builds. Workflow syntax was checked with actionlint; the ORAS artifact format was exercised locally before registry publication.

Release-retry probes also verify that a complete, checksum-verified draft is published, an already-published release stays unchanged, and a bad checksum prevents draft publication.

Tested on this Windows laptop on 2026-12-04, against the source and runtime versions in `versions.json`. This is an initial development build. Full T3 feature certification remains pending.

A follow-up [code compatibility audit](CODE-COMPATIBILITY.md) reproduced and fixed missing proxy model discovery, exercised native model switches and concurrent forks, tested concurrent child-session affinity, and ran the installed Claude Code CLI through Codex translation and simulated quota failover. It also separates T3's control-plane behavior from model proxy behavior and records remaining live coverage.

## Desktop dashboard update

The redesigned native Windows UI was built and checked on 2026-12-04. It follows the supplied dark dashboard reference while retaining the independent supervisor and existing proxy profile. The upstream inference, translator and orchestration code was not changed by this UI update.

- Self-contained Windows x64 publish and both the custom core and standard upstream server compile passed.
- 30 UI/data checks passed: five-account arithmetic; disabled and missing accounts; stale readings and passed resets; burn and drain calculations; reset and collection gaps; first-render provider filters; actual management-API quota collection against a local fixture server; private history persistence; corrupt JSON and invalid journal schema recovery; email visibility; all seven pages; chart controls; and empty states.
- 23 Windows process checks passed, including the existing authentication, startup, OAuth URL/cancellation and lifecycle coverage, plus daemon-owned quota journaling and refresh after the desktop window exits.
- Native windows were captured and visually inspected at 1440 and 1130 client widths. Populated captures use synthetic `.invalid` accounts and local test data; they are not evidence of the owner's live quotas. Empty production states contain no generated usage data. Per-monitor transitions, accessibility screen readers and Windows sign-in startup remain live checks.

At the time of this initial update, the collector queried only the Codex usage endpoint via the local management API. It records hashed identities, with 30-day / 100,000-sample retention. Forecasts require complete observations from every enabled account, readings younger than 15 minutes, future reported resets, and enough recent burn history. Claude desktop authorization and collection were added on 2026-12-05 as described above. No real account login or paid inference was used for these updates. The live T3 certification statuses remain pending.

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
