<div align="center">

<img src="docs/mprox-logo.png" alt="mProx logo: a pixel-art crescent moon with three linked stars" width="128" height="128">

# mProx

**One local endpoint for all your ChatGPT accounts, built to work properly with T3 Code on Windows.**

[Get started](#get-started) · [Connect T3 Code](#connect-t3-code) · [How it works](#how-it-works) · [Build](#build-from-source) · [Credits](#credits)

</div>

mProx is a small Windows desktop app and background daemon. It pools several ChatGPT / Codex accounts (for example, five Business seats) behind one local, OpenAI-compatible endpoint, so your coding agents can keep working when one account hits its limit.

It is a fork of [CLIProxyAPI](https://github.com/router-for-me/CLIProxyAPI), reworked for **T3 Code** on Windows. Stock CLIProxyAPI can break T3 Code features such as subagents, task IDs, forked threads and session handoffs, and it is managed through a browser panel. mProx fixes those issues and runs as a normal desktop app.

> [!NOTE]
> mProx is an independent project. It is not affiliated with or endorsed by T3 Code, OpenAI, or the CLIProxyAPI maintainers. It is a development build: automated protocol and Windows checks pass, but live certification of every T3 Code feature is still in progress. See [VALIDATION.md](windows/VALIDATION.md).

## What you get

- **A native Windows app, no browser dashboard.** Accounts, quotas, diagnostics and settings all live in a desktop window. The only browser step is OpenAI's own sign-in when you add an account.
- **A daemon that keeps running.** Close the window and the proxy keeps serving requests. You can optionally start it when you sign in to Windows; no administrator rights are needed.
- **T3 Code compatibility fixes.** Each conversation stays on one account, and subagents and forks inherit their parent's account. Native Codex multi-agent, full-duplex Responses WebSockets and steering pass through intact. Accounts change only on quota or auth failures, and only where a retry is safe.
- **Pooled quota view.** Session and weekly limits for every account, history, burn rate and a reset-aware forecast. Emails are hidden by default.
- **Private by default.** The proxy listens only on `127.0.0.1`. Credentials and keys stay in your Windows profile with restricted permissions. Model catalogs ship inside the app, so mProx does not call home to any proxy-project server.

## Get started

1. [Build](#build-from-source) `mProx-windows-x64.zip`, or download it from Releases once one is published. Extract it anywhere.
2. Keep `mProx.exe` and `mprox-core.exe` in the same folder, then open **mProx.exe**.
3. Click **Start proxy**.
4. Open **Accounts → Add ChatGPT account** and sign in. Repeat this for each account.

That's it. The proxy now runs in the background at `http://127.0.0.1:8317`.

## Connect T3 Code

Open the **Connect** page in mProx and follow the three steps:

1. In T3 Code, go to **Settings → Providers** and add a **manually configured Codex** instance. Keep the native Codex binary and your existing `CODEX_HOME`.
2. Click **Copy launch arguments** in mProx, paste them into that instance, and use it for your threads. The arguments enable both inference and authenticated model discovery.
3. *(Optional)* To see pooled usage inside T3 Code, add the local hub address and management key under **Usage providers**.

mProx never edits your T3 Code or Codex settings. T3 Code's separately managed "Connect with ChatGPT" mode does not go through mProx. Treat the copied arguments and keys like passwords.

## How it works

```text
T3 Code / Codex  ──►  mprox-core (127.0.0.1:8317)  ──►  ChatGPT account 1..N
                          ▲
                          │ supervised, restarted on crash
                   mProx.exe --daemon  ◄──  mProx.exe (window, optional)
```

- `mProx.exe` is the desktop manager. With `--daemon`, it supervises the core, restarts it if it crashes, and collects quota usage every five minutes.
- `mprox-core.exe` is the proxy itself, built from the CLIProxyAPI SDK with a T3-focused profile: session affinity, subagent binding, bootstrap buffering and bounded retries across five accounts.
- Data lives in `%LOCALAPPDATA%\mProx`, readable only by your user, Administrators and SYSTEM.

Command line: `mProx.exe --start | --stop | --status | --daemon`, plus `--data <folder>` for an isolated profile.

More detail:

- [Desktop app and account-switching notes](windows/README.md)
- [T3 Code compatibility audit](windows/CODE-COMPATIBILITY.md)
- [Feature checklist](windows/compatibility.csv)
- [Validation results](windows/VALIDATION.md)

## Build from source

Requirements: Windows, Go 1.26.10+, .NET SDK 9.

```powershell
./windows/build.ps1
```

This produces `dist/windows` and `dist/mProx-windows-x64.zip`, a self-contained x64 build with SHA-256 hashes and a provenance record. Test commands are in [windows/README.md](windows/README.md#build-and-test).

## Credits

mProx is a fork of **[CLIProxyAPI](https://github.com/router-for-me/CLIProxyAPI)** by the router-for-me contributors. All the protocol translation, OAuth and executor work comes from that project. This fork adds the Windows app, daemon, T3 Code profile and compatibility tests. It no longer tracks the original repository. For CLIProxyAPI's own features, providers and documentation, see the original project.

The Go module path is still `github.com/router-for-me/CLIProxyAPI/v8` to keep the fork's diff small. It is only an import path and is never downloaded.

## License

MIT. See [LICENSE](LICENSE). The original CLIProxyAPI copyright notice is retained.
