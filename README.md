<div align="center">

<img src="docs/mprox-logo.png" alt="mProx logo: a pixel-art crescent moon with three linked stars" width="112" height="112">

# mProx

**Pool your ChatGPT and Claude accounts behind one local endpoint, so your coding agents can keep working when one account runs out.**

A Windows desktop app and background daemon. A fork of [CLIProxyAPI](https://github.com/router-for-me/CLIProxyAPI), rebuilt to work properly with [T3 Code](https://github.com/pingdotgg/t3code).

![Platform: Windows x64 and ARM64](https://img.shields.io/badge/platform-Windows%20x64%20%2B%20ARM64-0b0b0b)
![License: MIT](https://img.shields.io/badge/license-MIT-0b0b0b)
![Status: development build](https://img.shields.io/badge/status-development%20build-0b0b0b)

[Why](#why-mprox-exists) · [Features](#what-you-get) · [Get started](#get-started) · [Connect T3 Code](#connect-t3-code) · [How it works](#how-it-works) · [Account switching](#how-account-switching-works) · [Build](#build-from-source) · [Credits](#credits)

</div>

## Download

| Your PC | Portable download |
| --- | --- |
| Intel / AMD Windows PCs | [Windows x64 ZIP](https://github.com/nkcbuilds/mProx/releases/download/v0.1.4/mProx-windows-x64.zip) |
| Windows on ARM | [Windows ARM64 ZIP](https://github.com/nkcbuilds/mProx/releases/download/v0.1.4/mProx-windows-arm64.zip) |

[All releases and checksums](https://github.com/nkcbuilds/mProx/releases) · [GitHub Packages](https://github.com/nkcbuilds/mProx/pkgs/container/mprox-windows)

Extract the ZIP and open **mProx.exe**, keeping **mprox-core.exe** beside it. Both downloads include their runtime. The Packages entry contains the same Windows ZIPs and checksums as an OCI artifact; use the ZIP links above for normal installation. Registry users can retrieve the bundle with `oras pull ghcr.io/nkcbuilds/mprox-windows:v0.1.4`.

From v0.1.4, open **Settings → App updates → Check for updates** to get future versions. Updates download and verify before restarting the app and a running proxy, with your confirmation. Accounts, keys, settings and history stay in place. Earlier versions need one manual upgrade: stop the proxy, close mProx, replace the two executable files from the new ZIP in the same app folder, then reopen it. There is no uninstall step.

![The mProx quota dashboard showing pooled session limits for five accounts, with recorded and projected usage](docs/mprox-dashboard.png)

<sub>The quota dashboard, shown with synthetic test data for five accounts.</sub>

> [!NOTE]
> mProx is an independent project. It is not affiliated with or endorsed by T3 Code, OpenAI, Anthropic or the CLIProxyAPI maintainers. It is a development build: the automated protocol and Windows checks pass, but every T3 Code feature has not yet been certified live with real accounts. See [validation results](windows/VALIDATION.md).

## Why mProx exists

If you have several ChatGPT seats, for example five Business accounts, each has its own 5-hour and weekly Codex limits. Heavy agent work in T3 Code drains one account quickly while the others sit unused. A local proxy like CLIProxyAPI can put all your accounts behind a single endpoint. In practice, using it with T3 Code on Windows caused problems:

- **Agent features broke.** T3 Code's subagents, task IDs, forked threads and session handoffs rely on one conversation's requests staying consistent. When requests from the same conversation, or from a subagent and its parent, were spread across different accounts, those workflows broke.
- **Models went missing.** The default way of connecting routed requests to the proxy but did not let Codex discover the pool's models, so T3 Code's model picker could show the wrong list.
- **It was awkward to run on Windows.** Setup and management happened through a browser web panel and keys pasted around. The proxy stopped when you closed its window.

mProx keeps CLIProxyAPI's proxy engine and fixes those problems:

- A profile tuned for T3 Code: conversations stick to one account, and subagents follow their parent.
- A native Windows app, so there's no browser dashboard to manage.
- A background daemon that keeps running after you close the window.

## What you get

- **One endpoint, many accounts.** Connect Codex and Claude Code to `http://127.0.0.1:8317`. Add ChatGPT and Claude accounts from the desktop; each model uses its eligible provider pool.
- **T3 Code features keep working.** Conversations stay on one account. Subagents and forks use their parent's account. Native Codex multi-agent, full-duplex Responses WebSockets and steering pass straight through.
- **Automatic failover.** When an account runs out of quota, its conversations move to an account that still has quota. See [how switching works](#how-account-switching-works).
- **A native desktop app.** Manage accounts, quotas, diagnostics and settings in a normal Windows window. Adding an account opens its provider's browser sign-in.
- **Runs in the background.** Close the window and the proxy keeps serving. You can optionally start it when you sign in to Windows, without administrator rights.
- **Quota dashboard.** Separate ChatGPT and Claude session and weekly pools, with history, burn rate and reset-aware estimates. Provider percentages are never added together.
- **Private by default.** The proxy listens only on your own machine. Credentials stay in your Windows profile. Model lists ship inside the app, so mProx never calls home to a proxy-project server.

## Get started

1. [Download the ZIP for your PC](#download), or [build from source](#build-from-source). Extract it anywhere.
2. Keep `mProx.exe` and `mprox-core.exe` in the same folder, then open **mProx.exe**.
3. Click **Start proxy** at the bottom of the sidebar.
4. Go to **Accounts → Add ChatGPT account** or **Add Claude account** and sign in with that provider. Repeat this for each account.

The proxy now runs in the background at `http://127.0.0.1:8317`, and quota readings start appearing within a few minutes.

## Connect T3 Code

Open the **Connect** page in mProx:

1. In T3 Code, open **Settings → Providers** and add a **manually configured Codex** instance. Keep the native Codex binary and your existing `CODEX_HOME`.
2. In mProx, click **Copy launch arguments**, paste them into that instance, and use it for your threads. The arguments register a provider called `mprox`, which covers both requests and model discovery.
3. *(Optional)* To see pooled usage inside T3 Code, add the hub address and management key from the same page under **Usage providers**.

mProx never edits your T3 Code or Codex settings. T3 Code's built-in "Connect with ChatGPT" mode does not go through mProx. Treat the copied arguments and keys like passwords.

### Connect Claude Code

Add a Claude account, then open **Connect → Copy Claude environment**. The copied PowerShell commands set `ANTHROPIC_BASE_URL` to the local proxy and `ANTHROPIC_AUTH_TOKEN` to its client key, and clear `ANTHROPIC_API_KEY` to avoid conflicting authentication. Run those commands in the shell where you launch Claude Code. For a manually configured Claude provider in T3 Code, enter the same environment variable values in that provider's environment settings. Choose a Claude model available to your account. The management key is not used for inference.

Claude quota collection reads the provider's OAuth usage endpoint without inference calls. Model-specific limits and extra usage billing are not pooled into the general session or weekly charts. Real-account Claude sign-in, renewal, and inference remain live validation steps; the automated desktop checks use local fixtures.

## How it works

```text
 T3 Code / Codex / other clients
            │  OpenAI-compatible requests (client key)
            ▼
 ┌──────────────────────────────┐      ┌──────────────────────────┐
 │ mprox-core  127.0.0.1:8317   │ ───► │ ChatGPT account 1 … N    │
 │ routing · affinity · failover│      │ (your OAuth sign-ins)    │
 └──────────────▲───────────────┘      └──────────────────────────┘
                │ starts, watches, restarts
 ┌──────────────┴───────────────┐
 │ mProx.exe --daemon           │  polls usage every 5 min,
 │ supervisor + quota collector │  writes quota history
 └──────────────▲───────────────┘
                │ local control pipe (your Windows user only)
 ┌──────────────┴───────────────┐
 │ mProx.exe (desktop window)   │  optional; close it any time
 └──────────────────────────────┘
```

**Three pieces**

- **`mprox-core.exe`** is the proxy. It is CLIProxyAPI's engine running a T3-focused profile. It translates and forwards requests, holds your account tokens, and decides which account serves each request.
- **The daemon** is `mProx.exe --daemon`. It owns the core: it starts it, restarts it if it crashes, and stops it gracefully, letting in-flight requests finish first. Every five minutes it reads each unique account's usage from its provider's usage endpoint and saves the readings to local history. This doesn't make inference calls or spend model quota.
- **The desktop window** is just a viewer and controller. It talks to the daemon over a named pipe that only your Windows user can open, and to the core through a separate management key. Closing it changes nothing.

**Data and security**

- Everything lives in `%LOCALAPPDATA%\mProx`, readable only by your user, Administrators and SYSTEM.
- The client key that apps use for requests can't manage accounts. Account management needs a separate key that only the desktop app uses.
- Quota history stores hashed account identities, never emails, tokens or account IDs. Emails are hidden in the app until you click **Show emails**.

## How account switching works

Account switching is automatic and works per conversation:

1. **New conversations are spread out.** Each new conversation goes to the next healthy account in turn (round-robin), so load is shared across the pool.
2. **A conversation then stays on its account.** For up to 7 days, every request in that conversation uses the same account. Subagents and forks inherit their parent's account. This is what keeps T3 Code's task IDs, forks and handoffs working.
3. **Switching starts when an account runs out.** mProx switches when the provider reports the account's limit is used up (a usage-limit error), or when its sign-in fails or expires. It does not switch early at a fixed percentage such as 90%. Each account is used up to its real limit.
4. **The empty account rests until its reset.** It goes into cooldown until the reset time the provider reports, and new work skips it. The cooldown survives restarts. Once the reset passes, the account rejoins the pool automatically.
5. **The conversation moves and continues.** Its binding moves to an account that still has quota. One request tries up to five accounts before giving up.
6. **Brief hiccups don't move anything.** Timeouts, server errors and dropped streams are retried for that request, but the conversation stays bound to its original account.
7. **Nothing is ever done twice.** A request is only retried on another account if no output has reached T3 Code yet. Once a tool call or reply has started streaming, mProx won't silently replay it elsewhere, because that could run the same action twice.

The **Quota Management** page shows how close you are to that point. You can see each pool's remaining percentage, when the first account will run out ("First empty"), when the whole pool will ("Pool empty"), and how much the next reset returns. Use **Future usage** to see what happens if you work at half or double your current pace. Use **By account** to see each account's line.

## Using the app

| Page | What it's for |
| --- | --- |
| **Dashboard** | Pool overview and shortcuts |
| **Accounts** | Add, re-sign-in, enable or disable accounts; session and weekly quota per account |
| **Quota Management** | Pooled charts, forecasts, burn rate, history (24 hours / 7 days / 14 days) |
| **Connect** | Launch arguments and hub details for T3 Code |
| **Activity** | Daemon diagnostics (never model transcripts) |
| **Compatibility** | Which T3 Code features are verified, and how |
| **Settings** | Start at Windows sign-in, data folder, privacy |

Command line: `mProx.exe --start | --stop | --status | --daemon`. Add `--data <folder>` to use a separate profile.

## Build from source

Requirements: Windows, Go 1.26.10+, .NET SDK 9.

```powershell
./windows/build.ps1
```

This produces `dist/windows` and `dist/mProx-windows-x64.zip`, a self-contained x64 build with SHA-256 hashes and a provenance record. Test commands are in [windows/README.md](windows/README.md#build-and-test).

More detail:

- [Desktop app and switching notes](windows/README.md)
- [T3 Code compatibility audit](windows/CODE-COMPATIBILITY.md)
- [Feature checklist](windows/compatibility.csv)
- [Validation results](windows/VALIDATION.md)

## Limitations

- Portable Windows x64 and ARM64 builds are available; other desktop operating systems are not packaged.
- Quota tracking and desktop sign-in support ChatGPT / Codex and Claude accounts. Other providers configured in the core appear in Accounts but have no quota charts. Claude model-specific limits and extra usage billing are outside the general session and weekly charts.
- Model lists are fixed at build time. Rebuild to pick up newly released models.
- Forecasts are estimates based on recent usage, not guarantees. Pooled percentages don't add up to a single larger quota.
- Live certification of every T3 Code feature with real accounts is still in progress.

## Credits

mProx is a fork of **[CLIProxyAPI](https://github.com/router-for-me/CLIProxyAPI)** by the router-for-me contributors. The protocol translation, OAuth, routing and executor work all comes from that project.

This fork adds:

- the Windows app and daemon
- the T3 Code profile and its compatibility fixes
- the quota dashboard
- the test suites

mProx no longer tracks or merges the original repository, but its full commit history is kept for attribution. For CLIProxyAPI's own features, providers and documentation, see the original project.

The Go module path is still `github.com/router-for-me/CLIProxyAPI/v8` to keep the fork's diff small. It is only an import path and is never downloaded.

## License

MIT. See [LICENSE](LICENSE). The original CLIProxyAPI copyright notices are retained.
