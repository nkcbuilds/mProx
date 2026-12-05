# T3 code compatibility audit

Audited on 2026-12-04. Fork base: `621c06a8`. T3 source reference: `62c98d9d50631f8b29c6eada597fd7425e219884`. Installed runtimes exercised: Codex `0.173.0` and Claude Code `2.1.335` on Windows. Native probes used isolated configuration directories, local simulated backends, and fake credentials. No real account quota or paid model endpoint was used.

The final regression run passed all twelve relevant Go package suites with the native probes enabled. The Windows suite passed 21 checks. The catalog and native model-switch/concurrent-fork probes were also repeated three times; the child-affinity probe was repeated ten times.

## Confirmed defect and fix

**High: proxy model discovery was missing from generated Codex configuration.** The original launch arguments in `windows/mProx/Program.cs` routed inference to the proxy but did not configure a model catalog or a provider credential recognized by Codex's model-discovery gate. A native app-server probe returned no proxy-only model and made **zero** requests to the proxy catalog. This could leave T3's model picker and agent model metadata using bundled information instead of the actual pool's models.

The generated configuration now sets `features.api_key_model_discovery=true`, the explicit local `/v1/models` catalog URL, and the local client key as `experimental_bearer_token`. It uses the stable `mprox` provider ID and separate management key. Native Codex now makes an authenticated catalog request and includes the proxy-only model in `model/list`.

The [native discovery regression](../sdk/api/handlers/openai/t3_native_catalog_test.go) passes. The Windows smoke test also checks the actual generated launch arguments, so changing only the fixture cannot conceal a regression in the manager. Codex's upstream [model-manager discovery gate](https://github.com/openai/codex/blob/main/codex-rs/models-manager/src/manager.rs) explains why an inference-only header did not establish discovery eligibility.

Existing users must copy the updated launch arguments from the new manager into their manually configured T3 Codex instance. Updating the executable does not rewrite live T3 settings.

## Executed checks

| Scenario | Evidence | What it establishes |
| --- | --- | --- |
| Proxy model discovery | Native Codex `model/list` includes a proxy-only model after one authenticated catalog request. | The corrected catalog and authentication configuration reaches the native runtime. |
| Model switches in one conversation | Native parent runs Sol → Luna → Sol through the actual handler and executor. | Two model IDs reach the backend; native turn completion survives simulated quota-driven credential changes. |
| Concurrent forked threads | Two native forks run on different models, with an upstream barrier requiring both to be active together. | Independent thread/turn IDs and completion routing survive concurrent requests and account failover. This does not certify the complete native spawn/wait lifecycle. |
| Native child-session identity | 64 concurrent synthetic child sessions under two parent/model identities, four requests each, repeated ten times. | Explicit parent/child identities do not collide despite identical prompts; account affinity stays stable across 2,560 selections. No model-generated subagent was created by this fixture. |
| Claude Code using the Codex pool | Actual Claude CLI consumes Messages → Codex → Messages streaming output after the first simulated account returns 429. | Basic native Claude harness compatibility and account failover work across the real translation/executor path. Complex Claude Agent SDK controls are not established by a text completion. |
| Native Codex tool/fork/resume | Existing pure code-mode tool round trip, fork, and resumed parent. | Native tool results and persisted thread identities survive the tested simulated account boundary. |
| Cross-protocol tool lifecycle | Codex multi-agent normalization, Claude/Responses translation, and parallel function-call suites. | The exercised tool contracts, agent-message normalization, and streaming block lifecycles pass their regression checks. |
| Windows manager/daemon | Windows smoke suite, including generated discovery settings. | Local authentication separation, OAuth cancellation, singleton startup, process independence, crash recovery, and stop behavior. |

These are code and protocol compatibility results. They are not a full T3 application certification or proof of real provider eligibility, limits, OAuth renewal, or model quality.

## T3 control-plane findings

### Delegation, task IDs, and one provider controlling another

T3 injects its own MCP servers into native Codex sessions in [`CodexAdapterV2.ts`](https://github.com/pingdotgg/t3code/blob/62c98d9d50631f8b29c6eada597fd7425e219884/apps/server/src/orchestration-v2/Adapters/CodexAdapterV2.ts#L1803). The two registrations keep blocking delegate/wait tools reachable outside Code Mode. The proxy does not replace those servers or their per-thread session credentials.

[`OrchestratorMcpService.delegateTask`](https://github.com/pingdotgg/t3code/blob/62c98d9d50631f8b29c6eada597fd7425e219884/apps/server/src/mcp/OrchestratorMcpService.ts#L3037) validates the active parent, resolves the target provider/model from T3's provider registry, creates the child run, and returns a task ID from stored orchestration events. `taskStatus` reads that task state. [`ProviderContinuationService`](https://github.com/pingdotgg/t3code/blob/62c98d9d50631f8b29c6eada597fd7425e219884/apps/server/src/orchestration-v2/ProviderContinuationService.ts#L30) delivers child completion using stored task IDs and delivery generations.

This means a Claude or Antigravity agent delegating to Codex, or Codex delegating to another provider, is controlled by T3's MCP/orchestration services. Changing the model pool's upstream account does not require changing those T3 task IDs. The source boundary is compatible with a model proxy; actual cross-provider completion delivery still requires a live T3 test.

### Managed ChatGPT mode bypasses this setup

T3's [`CodexManagedRuntime`](https://github.com/pingdotgg/t3code/blob/62c98d9d50631f8b29c6eada597fd7425e219884/apps/server/src/provider/CodexManagedRuntime.ts#L24) fixes its own provider, token broker, and endpoint. It also configures native-agent restrictions for that mode. Its runtime assembly removes ambient endpoint overrides and replaces launch arguments. Consequently, the manager's configuration applies to a **manually configured Codex provider**, not an existing managed “Connect with ChatGPT” connection.

The shipping setup instructions already specify manual configuration. This distinction is required for interpreting any compatibility result.

### Switching while work is active has explicit boundaries

T3's Claude adapter [defers a changed model until the active turn settles](https://github.com/pingdotgg/t3code/blob/62c98d9d50631f8b29c6eada597fd7425e219884/apps/server/src/orchestration-v2/Adapters/ClaudeAdapterV2.ts#L16026). Some session replacements [fail visibly while background agents or commands are running](https://github.com/pingdotgg/t3code/blob/62c98d9d50631f8b29c6eada597fd7425e219884/apps/server/src/orchestration-v2/Adapters/ClaudeAdapterV2.ts#L944), because replacement would terminate them. A proxy should preserve these guards. The passing model-switch fixture tests turn-boundary switching, not an arbitrary replacement of a model after it has begun producing output.

The proxy's Responses handler checks whether a pinned credential still supports the selected model and demands replay/reconnection when an incremental continuation cannot use the retained upstream. Early quota errors may fail over before content is committed. After generated tool content or accepted steering has become observable, silently replaying the request could duplicate effects. Existing upstream regression tests exercise that refusal to replay.

### Cross-provider handoff does not transfer every kind of native state

T3's [portable-handoff contract](https://github.com/pingdotgg/t3code/blob/62c98d9d50631f8b29c6eada597fd7425e219884/docs/user/portable-handoffs.md) transfers selected conversation history, with references to omitted records. It does not copy reasoning traces, raw tool-call state, or attachments. This differs from a native fork or resume. The model proxy cannot make that transfer lossless without changes to T3 and the provider runtimes.

### Provider setup remains provider-specific

As of 2026-12-05, the desktop manager adds and displays both Codex and Claude OAuth credentials and collects their general usage windows in separate pools. Its launch arguments configure the Codex driver; **Copy Claude environment** supplies the local endpoint and client token for a manually configured Claude Code provider. These desktop additions do not certify real Claude OAuth renewal or the complete native T3 Claude workflow. Antigravity still needs separate provider setup.

T3's Claude driver supports a custom endpoint through its per-instance environment; the native Claude probe exercised that transport with a simulated Codex backend. A real setup must explicitly set its endpoint/token and model aliases. T3's native Antigravity integration uses its own ACP runtime and profile. Routing an Antigravity model through a Codex endpoint and running T3's native Antigravity driver are different configurations. No native Antigravity runtime was executed in this audit.

## Windows-only test portability issue

The initial tool-search golden suite failed because Git checked out its raw JSON fixtures with CRLF while the stored expected strings contained LF. The apparent request differences were formatting line endings. Keeping the two golden fixture JSON files at LF made the same suite pass without changing any production translator. A narrowly scoped `.gitattributes` rule preserves that behavior for future Windows checkouts. This is a test portability fix, not evidence of a provider protocol defect.

## Remaining live coverage

- Real five-account OAuth exchange, refresh, recovery, eligibility, quotas, and business credits.
- T3-owned delegated task creation, result delivery, cancellation, permissions, worktree isolation, and remote environments.
- The full provider-native subagent lifecycle, particularly spawn/wait/message/cancel during account exhaustion.
- Cross-provider handoff, merge-back, restart recovery, and T3's background-work guards in the running application.
- Connected apps, MCP OAuth, browser/computer controls, image/file attachments, image generation, voice/realtime, and account-bound first-party services.
- Native Antigravity and other provider runtimes not exercised here.

The complete T3 server/desktop test suite was not installed or executed. Its source and existing test contracts were inspected at the pinned reference. This audit does not turn the pending rows in `compatibility.csv` into live passes.

## Reproduce the focused probes

```powershell
$env:T3_CODEX_TEST_BINARY = 'C:\path\to\codex.exe'
$env:T3_CLAUDE_TEST_BINARY = 'C:\path\to\claude.exe'
go test ./sdk/api/handlers/openai ./sdk/api/handlers/claude -run TestT3Native -count=1 -v
go test ./sdk/cliproxy/auth -run TestT3ConcurrentSubagentIdentityAndAffinity -count=10
go test ./internal/client/codex/optimize-multi-agent-v2 ./internal/translator/codex/claude ./internal/translator/claude/openai/responses ./test -run 'Test.*(ParallelFunction|MultiAgent|AgentMessage|ToolSearch|FunctionCall)' -count=1
./windows/build.ps1
dotnet run --project windows/mProx.SmokeTests -c Release -- dist/windows/mProx.exe dist/windows/mprox-core.exe
```
