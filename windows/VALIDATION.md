# Initial Windows build validation

Tested on this Windows laptop on 2026-12-04, against the source and runtime versions in `upstream.json`. This is an initial development build. Full T3 feature certification remains pending.

A follow-up [code compatibility audit](CODE-COMPATIBILITY.md) reproduced and fixed missing proxy model discovery, exercised native model switches and concurrent forks, tested concurrent child-session affinity, and ran the installed Claude Code CLI through Codex translation and simulated quota failover. It also separates T3's control-plane behavior from model proxy behavior and records remaining live coverage.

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
