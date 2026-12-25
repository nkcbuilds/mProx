# mProx for Windows: technical notes

The [main README](../README.md) covers setup. This page has the details on how the desktop app, daemon and account switching behave, and how to test them.

mProx is an independent fork of CLIProxyAPI for ChatGPT and Claude accounts. It is not an official T3 Code, OpenAI, Anthropic or CLIProxyAPI product. The desktop manager is a native Windows Forms application; everyday management does not require a browser dashboard or a proxy-service account. Account authorization uses the provider's browser sign-in.

## Run

Download the [Windows x64 ZIP](https://github.com/nkcbuilds/mProx/releases/download/v0.1.4/mProx-windows-x64.zip) or [ARM64 ZIP](https://github.com/nkcbuilds/mProx/releases/download/v0.1.4/mProx-windows-arm64.zip). [Releases](https://github.com/nkcbuilds/mProx/releases) has checksums and release notes. [GitHub Packages](https://github.com/nkcbuilds/mProx/pkgs/container/mprox-windows) contains the same bundles as OCI artifacts for registry clients; it is not a runnable container image.

Keep `mProx.exe` and `mprox-core.exe` together and open `mProx.exe`. Click **Start proxy**, then open **Accounts → Add ChatGPT account** or **Add Claude account**. Open **Connect** for Codex launch arguments, Claude environment variables, and usage-hub connection details. Create a manually configured provider in T3 Code, retaining its native binary and existing profile. mProx never rewrites shared Codex configuration or T3 Code settings.

The launch arguments configure both inference and authenticated proxy model discovery under the provider ID `mprox`. If you configured an earlier T3 Proxy build, copy the new arguments into your manual provider. Managed “Connect with ChatGPT” mode uses T3 Code's own routing. Read the [code compatibility audit](CODE-COMPATIBILITY.md) for model-switch boundaries, other provider setup, and the exact tests performed.

Closing the manager leaves the daemon running. **Stop proxy** stops the daemon and core, disconnecting active model requests. The optional **Start daemon at Windows sign-in** setting uses the current user's Windows startup entry. It does not require an administrator or keep the laptop awake. Closing T3 Code does not stop the proxy; continuing T3 Code's own agent work after it closes depends on its separate background-service settings.

Account credentials, connection keys, configuration, and rotating diagnostics live under `%LOCALAPPDATA%\mProx`, restricted to the current user, Administrators, and SYSTEM. The listener binds to `127.0.0.1:8317`. Client and management keys are separate. Keep copied launch arguments and management keys private.

Model catalogs are the copies embedded in `mprox-core.exe` at build time. The core does not poll the original project's catalog servers; rebuild to pick up newer catalogs.

## Desktop dashboard

The native interface has sidebar navigation, provider filters, pooled quota cards, recorded and estimated curves, account privacy controls, and per-account limits. It does not embed CLIProxyAPI's web management panel.

**Quota Management** shows session and weekly windows in separate Codex and Claude pools. Each enabled account contributes up to 100 reported percentage points per window. Provider pools are never summed together. These percentages are a visibility aid, not a guarantee of interchangeable capacity, a token balance, or a weighted credit total. Disabled accounts are excluded. Claude model-specific limits and extra usage billing are not included. Other providers can be viewed and filtered in Accounts; their usage collection and desktop authorization remain unsupported.

The independent daemon collects the Codex and Claude OAuth usage endpoints every five minutes, including while the desktop window is closed. **Refresh** requests a new collection. It does not make an inference request. The private `quota-history.json` journal retains up to 30 days / 100,000 samples and stores hashed account identities rather than emails, credential names, account IDs or tokens. Account labels come directly from the running local proxy. Emails are hidden on each app launch.

Blue identifies Codex and orange identifies Claude in both session and weekly charts. Solid curves show complete observations for the currently enabled pool. Gaps longer than 15 minutes remain gaps. Dashed, lighter curves are projections: each account drains at its recent burn rate (scaled by **Future usage**: same as now, half, 50% more or double), refills at its next reported reset, and then repeats at the reported window length. Reset labels are limited to avoid crowding. Each card also shows when the pool would be empty, when the first account would be empty, the next reset and the recent burn rate. Forecasts need complete, fresh readings and a few minutes of usable observations per account; stale readings, missing windows, passed resets and unsupported providers are marked. Burn and drain calculations exclude reset boundaries and long collection gaps. Drain bars use readable time buckets and time-weighted averages of covered observation intervals, so extra manual refreshes do not change the average. **Burn rate** 1h / 3h / 6h selects the lookback, the date menu selects a 24-hour, 7-day or 14-day window, and the arrows move through history. **By account** stacks accounts in shades of their provider colour on the same pool-total scale. Hovering shows the recorded, projected, or binned-drain value. Predictions are estimates, not availability promises.

**Dashboard**, **Accounts**, **Connect**, **Activity**, **Compatibility**, and **Settings** provide working native views. No browser management URL or management-key entry is required for this app. Account authorization opens the provider's browser sign-in, and connecting T3 Code's separate usage view still requires its one-time hub configuration.

## Windows sign-in startup

Enable background startup in Settings to run the proxy when your Windows user signs in, without opening the manager window. The registration targets the selected executable and data directory; a different portable copy or isolated test profile is not treated as the same startup registration. Turning off startup in one copy does not remove another copy's registration. Existing credentials, configuration, and the running proxy are not restarted by changing this setting.

If you move the portable app to another folder, enable startup again from that copy so Windows launches the intended executable.

## App updates

In v0.1.4 and later, **Settings → App updates** shows the installed version and checks the project's GitHub releases on request, including development releases. The updater selects the newest compatible x64 or ARM64 package. It never updates automatically in the background.

**Download and install** asks you to finish active agent work first. Downloading and verification leave the proxy running; the installer then closes the manager, stops the proxy, replaces only the packaged app files, restarts the proxy if it was running, and reopens Settings. A stopped proxy stays stopped. Existing accounts, connection keys, configuration, history, unrelated portable files, and the Windows startup registration are preserved. Another window or proxy using the same app folder must be closed before installation.

Downloads must match both the release checksum file and GitHub's asset digest. The installer also validates the package file list, clean-source build metadata, executable checksums, version and architecture before replacement. These integrity checks use the project's HTTPS release metadata; the executables are not code-signed. A startup failure restores the previous files and attempts to restart the previous proxy. The most recent previous app files and update result remain in a hidden `.mprox-update-*` folder beside the app; older successful update backups are removed after a subsequent successful update. Interrupted installations that cannot recover automatically can be restored from that backup after stopping the app and proxy. The updater does not request administrator elevation; use a writable portable app folder.

Versions before v0.1.4 require one manual upgrade to obtain the updater. Stop the proxy and close its window, replace `mProx.exe` and `mprox-core.exe` in the existing app folder with the matching new ZIP's executables, and reopen it. Keep `%LOCALAPPDATA%\mProx` (or your custom `--data` directory); no uninstall or account setup is required.

## Account switching

The profile retains each conversation's credential binding, including native child relationships. Quota or authentication failures can rebind eligible requests; ordinary transient errors do not permanently move a healthy conversation. CLIProxyAPI's early-stream buffering permits safe retries before generated content reaches the client. Continuations tied to a previous upstream socket require the runtime's replay/reconnection path. Already emitted tool calls and accepted steering operations must never be blindly replayed on a different account.

This fork enables native Codex multi-agent compatibility, full-duplex Responses WebSockets, bootstrap buffering, persisted cooldowns, and bounded retries over five credentials. It preserves the CLIProxyAPI SDK's API and executor surface. It does not replace T3 Code's orchestration, native Codex session store, task IDs, or MCP tool injection.

## Verification boundary

`compatibility.csv` lists the features required for live T3 Code certification. **Pending means pending**, even when a lower-level protocol test passes. The current native-runtime fixture verifies a pure code-mode tool, fork, and resumed parent through simulated quota-driven account switching. The five-account fixture verifies task/call identities and tool contracts with and without full-duplex steering. Neither fixture uses the owner's real account credentials or a paid model endpoint.

The Windows smoke executable verifies private setup, management/client key separation, singleton startup, desktop lifetime independence, core crash recovery, supervisor EOF shutdown, and graceful stop. Windows sign-in, sleep/wake, real OAuth recovery, account-specific features, business credits, remote clients, and the complete T3 Code feature inventory still require live testing. A native shell probe was rejected by the test runtime's command policy; shell execution is not certified by the passing code-mode fixture.

## Build and test

Requirements: Go 1.26.10 or later and .NET SDK 9 on Windows.

```powershell
./windows/build.ps1
go test ./cmd/mprox-core ./sdk/api/handlers/openai ./sdk/cliproxy/auth ./sdk/cliproxy/session ./internal/runtime/executor ./internal/runtime/executor/helps ./sdk/cliproxy -count=1
go test ./sdk/api/handlers/openai -run TestT3FiveAccountSwitchingPreservesTools -count=20
dotnet run --project windows/mProx.SmokeTests -c Release -- dist/windows/mProx.exe dist/windows/mprox-core.exe
dotnet run --project windows/mProx.SmokeTests -c Release -- --update-package-tests dist/windows/mProx.exe dist/windows/mprox-core.exe
dotnet run --project windows/mProx.UiTests -c Release -- dist/ui-evidence

# Optional: actual native runtime against a local simulated model backend
$env:T3_CODEX_TEST_BINARY = 'C:\path\to\codex.exe'
go test ./sdk/api/handlers/openai -run TestT3NativeCodex -count=1 -v
```

The output is `dist/windows` and the ready-to-extract `dist/mProx-windows-x64.zip`. This portable, self-contained Windows x64 package includes executable hashes and a source-commit / dirty-tree provenance record. The manager supports `--start`, `--stop`, `--status`, and `--daemon`; `--data <directory>` selects an isolated configuration. A supervisor owns its core's stdin and cancels the SDK on `stop` or EOF, allowing request draining before a bounded forced shutdown. No model-request timeout is added.

## Origin

mProx started as a fork of [router-for-me/CLIProxyAPI](https://github.com/router-for-me/CLIProxyAPI) at commit `c5e4a6d6` (recorded in `versions.json`). It is now a standalone repository at [nkcbuilds/mProx](https://github.com/nkcbuilds/mProx) and does not track or automatically merge the original project. Its active history retains the mProx development commits; inherited ancestry is preserved in an external archive. Original license and copyright notices remain in the source. See [source history and release provenance](../docs/HISTORY.md) for the commit mapping used by existing release artifacts. If you port a fix from CLIProxyAPI by hand, rerun the build and compatibility tests above, and keep `compatibility.csv` and the validation evidence current.
