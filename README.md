<div align="center">

<img src="docs/mprox-logo.png" alt="mProx" width="88" height="88">

# mProx

**Your Codex and Claude accounts. One local endpoint.**

A native Windows app for managing accounts, sharing work across them, and keeping track of their limits.

[Download](#download) · [Get started](#get-started) · [Connect your client](#connect-your-client) · [Updates](#updates) · [Documentation](#documentation)

</div>

![mProx quota dashboard with synthetic account data](docs/mprox-dashboard.png)

## Download

| Windows PC | Download v0.1.4 |
| --- | --- |
| Intel or AMD | [Windows x64 ZIP](https://github.com/nkcbuilds/mProx/releases/download/v0.1.4/mProx-windows-x64.zip) |
| Snapdragon or other ARM64 PC | [Windows ARM64 ZIP](https://github.com/nkcbuilds/mProx/releases/download/v0.1.4/mProx-windows-arm64.zip) |

Portable and self-contained: extract the ZIP and run `mProx.exe`. No installer, Go, or .NET installation is needed. Keep `mprox-core.exe` beside it.

[Release notes and checksums](https://github.com/nkcbuilds/mProx/releases) · [GitHub Packages](https://github.com/nkcbuilds/mProx/pkgs/container/mprox-windows)

## What it does

- **Manage your accounts.** Add ChatGPT/Codex and Claude accounts through their provider sign-in, then enable, disable, or reauthorize them in the app.
- **Share the load.** New conversations use eligible accounts in turn. Conversations keep their account binding, with failover when the provider reports quota or authentication problems.
- **See your limits.** View separate Codex and Claude session/weekly pools, account breakdowns, usage history, reset times, and estimated drain. Codex is blue; Claude is orange.
- **Keep the proxy running.** Closing the window leaves the background daemon running. Windows sign-in startup is optional.
- **Update in the app.** Check for new versions in Settings, verify the download, and install when you're ready to restart.

## Get started

1. Download and extract the ZIP for your PC into a folder you can write to.
2. Open **mProx.exe** and click **Start proxy**.
3. Open **Accounts**, choose **Add ChatGPT account** or **Add Claude account**, and complete the provider's browser sign-in. Repeat for your other accounts.
4. Open **Connect** and copy the settings for your client.

The default endpoint is `http://127.0.0.1:8317`. Quota readings appear after collection runs; they do not require model inference calls.

Closing the window keeps the proxy running. Use **Stop proxy** to stop it. To launch the background daemon when you sign in to Windows, enable **Settings → Start daemon at Windows sign-in**.

## Connect your client

### T3 Code / Codex

1. In T3 Code, open **Settings → Providers** and add a **manually configured Codex** instance.
2. Keep your native Codex binary and existing `CODEX_HOME`.
3. In mProx's **Connect** page, choose **Copy launch arguments** and paste them into that provider's launch arguments.
4. Select that provider for your threads.

The copied arguments configure inference and model discovery. T3 Code's built-in **Connect with ChatGPT** option uses its own routing. mProx does not edit your client configuration.

For usage reporting inside T3 Code, the same Connect page provides an optional local usage hub.

### Claude Code

Add a Claude account, then choose **Connect → Copy Claude environment**. Run the copied PowerShell commands in the shell where you launch Claude Code. They set the local endpoint and client key and clear a conflicting `ANTHROPIC_API_KEY`.

For a manually configured Claude provider in T3 Code, put those same values in its environment settings. Choose a Claude model available to your account.

Copied launch arguments and environment values contain private client keys. Keep them private.

## Updates

Open **Settings → App updates → Check for updates**. The updater includes development releases and selects the matching Windows architecture.

Downloading and verification leave the proxy running. Installation requires confirmation, restarts a running proxy, and keeps your accounts, keys, settings, and history. Finish active agent work before installing. Previous app files are retained for rollback.

**Upgrading from v0.1.3 or earlier?** One manual upgrade is needed to get the updater: stop the proxy, close mProx, replace `mProx.exe` and `mprox-core.exe` in the existing app folder with those from the new ZIP, and reopen it. No uninstall or account setup is needed.

## Your data

Accounts, configuration, connection keys, logs, and quota history live in `%LOCALAPPDATA%\mProx`, separately from the app files. Access is restricted to your Windows user, Administrators, and SYSTEM. Use `--data <folder>` for a separate profile.

The proxy listens on localhost by default. Client keys authorize model requests; a separate management key controls accounts. Quota history uses hashed identities, and the app hides email addresses until you choose **Show emails**.

## Status

mProx is a development release. Automated Windows, protocol, and updater tests cover isolated fixtures; complete live T3 workflows and real Claude OAuth renewal/inference remain unverified. See the [validation record](windows/VALIDATION.md) for what was actually tested.

Quota forecasts are estimates. Codex and Claude limits stay separate, and pooled percentages do not create a larger provider quota. Claude model-specific limits and extra usage billing are outside the general charts. Model catalogs ship with the core; see the technical notes for catalog behavior and configuration.

## Build from source

Requires **Windows**, **Go 1.26.10+**, and **.NET SDK 9**.

```powershell
.\windows\build.ps1
```

The script produces `dist/windows` and `dist/mProx-windows-x64.zip`. Use `-Arch arm64` for ARM64. Build and test commands are in the [Windows technical notes](windows/README.md#build-and-test).

## Documentation

| Document | Contents |
| --- | --- |
| [Windows technical notes](windows/README.md) | Routing, background processes, updates, storage, and testing |
| [Compatibility audit](windows/CODE-COMPATIBILITY.md) | Client behavior, verification boundaries, and remaining live checks |
| [Validation record](windows/VALIDATION.md) | Checks performed for each release |
| [Feature checklist](windows/compatibility.csv) | Individual compatibility scenarios |

## Credits and license

mProx is built on [CLIProxyAPI](https://github.com/router-for-me/CLIProxyAPI) by its original contributors, with a Windows desktop app, daemon, quota dashboard, and client integration work. Original copyright and license notices are retained. [Source history and release provenance](docs/HISTORY.md) document the history archive.

Independent of OpenAI, Anthropic, T3 Code, and the CLIProxyAPI maintainers. Licensed under [MIT](LICENSE).
