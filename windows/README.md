# T3 Proxy for Windows

This is an independent, local CLIProxyAPI fork for Codex accounts used through T3 Code. It is not an official T3 Code or OpenAI product. The desktop manager is a native Windows Forms application; everyday management does not require a browser dashboard or a proxy-service account. OpenAI account authorization still uses OpenAI's browser sign-in.

## Run

Keep `T3Proxy.exe` and `t3proxy-core.exe` together and open `T3Proxy.exe`. Click **Start proxy**, then open **Accounts → Add ChatGPT account** for each account. Open **T3 Code** for the provider launch arguments and local usage-hub connection details. Create a manually configured Codex provider in T3, retaining the native Codex binary and the existing CODEX_HOME. No shared Codex configuration or live T3 settings are rewritten by this application.

The launch arguments configure both inference and authenticated proxy model discovery. If upgrading from the initial build, copy the updated arguments into your manual T3 provider. Managed “Connect with ChatGPT” mode uses T3's own routing. Read the [code compatibility audit](CODE-COMPATIBILITY.md) for model-switch boundaries, other provider setup, and the exact tests performed.

Closing the manager leaves the daemon running. **Stop proxy** stops the daemon and core, disconnecting active model requests. The optional **Start daemon at Windows sign-in** setting uses the current user's Windows startup entry. It does not require an administrator or keep the laptop awake. Closing T3 does not stop this proxy; continuing T3's own agent work after T3 closes depends on T3's separate background-service settings.

Account credentials, connection keys, configuration, and rotating diagnostics live under `%LOCALAPPDATA%\T3Proxy`, restricted to the current user, Administrators, and SYSTEM. The listener binds to `127.0.0.1:8317`. Client and management keys are separate. Keep copied launch arguments and management keys private.

## Desktop dashboard

The native Windows interface takes its visual direction from the supplied dark quota dashboard: sidebar navigation, provider filters, pooled quota cards, recorded and estimated curves, account privacy controls, and per-account limits. It does not embed the upstream management website. The [linked setup guide](https://gist.github.com/t3dotgg/59a521d2ee8d70aaf90e280c175072af) is a hub guide, not the source code for the screenshot's interface.

**Quota Management** shows Codex session and weekly windows separately. Each enabled account contributes up to 100 reported percentage points per window. Summing these percentages is a visibility aid, not a guarantee of interchangeable capacity, a token balance, or a weighted Business-credit total. Disabled accounts are excluded. Other configured providers can be viewed and filtered in Accounts; their usage collection and desktop authorization are not implemented in this build.

The independent daemon collects the Codex usage endpoint every five minutes, including while the desktop window is closed. **Refresh credentials** requests a new collection. It does not make an inference request. The private `quota-history.json` journal retains up to 30 days / 100,000 samples and stores hashed account identities rather than emails, credential names, account IDs or tokens. Account labels come directly from the running local proxy. Emails are hidden on each app launch.

Solid curves show complete observations for the currently enabled pool. Gaps longer than 15 minutes remain gaps. Dashed curves are estimates based on recent consumption and each account's next reported reset; they do not invent recurring reset schedules. Forecasts need complete, fresh readings and at least two minutes of usable observations per account. Stale readings, missing windows, passed resets, and unsupported providers are explicitly marked. Burn and drain calculations exclude reset boundaries and long collection gaps. The 1h / 3h / 6h controls select the burn lookback; 24h / 7d selects the chart range. Predictions are estimates, not availability promises.

**Dashboard**, **Accounts**, **T3 Code**, **Activity**, **Compatibility**, and **Settings** provide working native views. No browser management URL or management-key entry is required for this app. OpenAI authorization still opens OpenAI's browser sign-in, and connecting the separate T3 usage view still requires its one-time hub configuration.

## Account switching

The profile retains each conversation's credential binding, including native child relationships. Quota or authentication failures can rebind eligible requests; ordinary transient errors do not permanently move a healthy conversation. The upstream implementation's early-stream buffering permits safe retries before generated content reaches the client. Continuations tied to a previous upstream socket require the runtime's replay/reconnection path. Already emitted tool calls and accepted steering operations must never be blindly replayed on a different account.

This fork enables native Codex multi-agent compatibility, full-duplex Responses WebSockets, bootstrap buffering, persisted cooldowns, and bounded retries over five credentials. It preserves the upstream SDK's API and executor surface. It does not replace T3's orchestration, native Codex session store, task IDs, or MCP tool injection.

## Verification boundary

`compatibility.csv` lists the features required for live T3 certification. **Pending means pending**, even when a lower-level protocol test passes. The current native-runtime fixture verifies a pure code-mode tool, fork, and resumed parent through simulated quota-driven account switching. The five-account fixture verifies task/call identities and tool contracts with and without full-duplex steering. Neither fixture uses the owner's real account credentials or a paid model endpoint.

The Windows smoke executable verifies private setup, management/client key separation, singleton startup, desktop lifetime independence, core crash recovery, supervisor EOF shutdown, and graceful stop. Windows sign-in, sleep/wake, real OAuth recovery, account-specific features, business credits, remote clients, and the complete T3 feature inventory still require live testing. A native shell probe was rejected by the test runtime's command policy; shell execution is not certified by the passing code-mode fixture.

## Build and test

Requirements: Go 1.26.10 or later and .NET SDK 9 on Windows.

```powershell
./windows/build.ps1
go test ./cmd/t3proxy-core ./sdk/api/handlers/openai ./sdk/cliproxy/auth ./sdk/cliproxy/session ./internal/runtime/executor ./internal/runtime/executor/helps ./sdk/cliproxy -count=1
go test ./sdk/api/handlers/openai -run TestT3FiveAccountSwitchingPreservesTools -count=20
dotnet run --project windows/T3Proxy.SmokeTests -c Release -- dist/windows/T3Proxy.exe dist/windows/t3proxy-core.exe
dotnet run --project windows/T3Proxy.UiTests -c Release -- dist/ui-evidence

# Optional: actual native runtime against a local simulated model backend
$env:T3_CODEX_TEST_BINARY = 'C:\path\to\codex.exe'
go test ./sdk/api/handlers/openai -run TestT3NativeCodex -count=1 -v
```

The output is `dist/windows` and the ready-to-extract `dist/T3Proxy-windows-x64.zip`. This portable, self-contained Windows x64 package includes executable hashes and a source-commit / dirty-tree provenance record. The manager supports `--start`, `--stop`, `--status`, and `--daemon`; `--data <directory>` selects an isolated configuration. A supervisor owns its core's stdin and cancels the SDK on `stop` or EOF, allowing request draining before a bounded forced shutdown. No model-request timeout is added.

## Maintain the fork

The public repository is [nkcbuilds/CLIProxyAPI-T3](https://github.com/nkcbuilds/CLIProxyAPI-T3), a GitHub fork of [router-for-me/CLIProxyAPI](https://github.com/router-for-me/CLIProxyAPI). The local checkout is `X:\PROJECTS\CLIProxyAPI-T3`. `origin` points to this fork; `upstream` points to the original project. The fork's custom changes live on `main`, with the complete upstream history retained.

To bring in upstream changes without replacing the fork's work:

```powershell
git switch main
git fetch upstream
git merge upstream/main
# Resolve any conflicts, then run the build and compatibility tests above.
git push origin main
```

Review upstream changes before publishing them. Merging does not certify new upstream behavior against every T3 feature; keep `compatibility.csv` and the validation evidence current as testing progresses.
