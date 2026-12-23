using System.Diagnostics;
using System.IO.Pipes;
using System.Net;
using System.Net.Sockets;
using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;
using System.Text.Json;

var startupOnly = args.Length == 1 && args[0] == "--startup-tests-only";
var updatesOnly = args.Length == 1 && args[0] == "--update-tests-only";
var updatePackage = args.Length == 3 && args[0] == "--update-package-tests";
if (!startupOnly && !updatesOnly && !updatePackage && args.Length != 2) throw new ArgumentException("Usage: smoke-tests <manager.exe> <core.exe>, --startup-tests-only, --update-tests-only or --update-package-tests <manager.exe> <core.exe>");
var passed = 0;
void Check(bool valid, string label)
{
    if (!valid) throw new Exception("FAIL: " + label);
    Console.WriteLine("PASS: " + label); passed++;
}
StartupChecks.Run(Check);
if (updatesOnly || updatePackage)
{
    await UpdateChecks.Run(Check);
    if (updatePackage) await UpdateChecks.Packaged(Path.GetFullPath(args[1]), Path.GetFullPath(args[2]), Check);
    Console.WriteLine($"{passed} startup/update checks passed.");
    return;
}
if (startupOnly)
{
    Console.WriteLine($"{passed} startup checks passed without changing registry or proxy state.");
    return;
}
var manager = Path.GetFullPath(args[0]);
var core = Path.GetFullPath(args[1]);
var root = Path.Combine(Path.GetTempPath(), "mProx-smoke-" + Guid.NewGuid().ToString("N"));
Directory.CreateDirectory(root);
var portPicker = new TcpListener(IPAddress.Loopback, 0); portPicker.Start();
var port = ((IPEndPoint)portPicker.LocalEndpoint).Port; portPicker.Stop();
var spawned = new List<Process>();
Process Start(params string[] command)
{
    var info = new ProcessStartInfo(manager) { UseShellExecute = false, CreateNoWindow = true,
        WindowStyle = ProcessWindowStyle.Hidden, RedirectStandardOutput = true, RedirectStandardError = true };
    foreach (var arg in command.Concat(new[] { "--data", root, "--port", port.ToString() })) info.ArgumentList.Add(arg);
    var process = Process.Start(info) ?? throw new Exception("Cannot start manager");
    spawned.Add(process); return process;
}
var pipeName = "mProx-" + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(
    WindowsIdentity.GetCurrent().User!.Value + "|" + root.ToUpperInvariant())))[..24];
async Task<JsonElement> Control(string command)
{
    using var timeout = new CancellationTokenSource(2500);
    using var pipe = new NamedPipeClientStream(".", pipeName, PipeDirection.InOut, PipeOptions.Asynchronous);
    await pipe.ConnectAsync(timeout.Token);
    using var writer = new StreamWriter(pipe, leaveOpen: true) { AutoFlush = true };
    using var reader = new StreamReader(pipe, leaveOpen: true);
    await writer.WriteLineAsync(command);
    using var data = JsonDocument.Parse(await reader.ReadLineAsync(timeout.Token) ?? "{}");
    return data.RootElement.Clone();
}
async Task<JsonElement> Ready(int? previousPid = null)
{
    var deadline = DateTime.UtcNow.AddSeconds(40);
    while (DateTime.UtcNow < deadline)
    {
        try
        {
            var state = await Control("status");
            if (state.GetProperty("Phase").GetString() == "Ready" &&
                state.GetProperty("CorePid").GetInt32() != previousPid)
            {
                try { using var child = Process.GetProcessById(state.GetProperty("CorePid").GetInt32()); if (!child.HasExited) return state; }
                catch (ArgumentException) { }
            }
        }
        catch (Exception e) when (e is OperationCanceledException or IOException or TimeoutException) { }
        await Task.Delay(150);
    }
    var log = Path.Combine(root, "daemon.log");
    // Logs are retained locally, without including credentials or raw config in test output.
    throw new Exception("Proxy did not become ready. Diagnostics: " + log);
}
async Task<bool> Exited(Process process, int timeout = 12000)
{
    try { await process.WaitForExitAsync().WaitAsync(TimeSpan.FromMilliseconds(timeout)); return true; }
    catch (TimeoutException) { return false; }
}
try
{
    var setup = Start("--setup-only");
    Check(await Exited(setup) && setup.ExitCode == 0, "private setup completes");
    var initial = File.ReadAllText(Path.Combine(root, "connection.json"));
    using var secrets = JsonDocument.Parse(initial);
    var key = secrets.RootElement.GetProperty("ClientKey").GetString()!;
    var managementKey = secrets.RootElement.GetProperty("ManagementKey").GetString()!;
    Check(key.Length == 64 && managementKey.Length == 64 && key != managementKey, "independent random client and management keys");
    var launch = new MProx.Store(root).LaunchArguments;
    Check(launch.Contains("model_provider=\"mprox\"") && launch.Contains("model_providers.mprox=") && launch.Contains("features.api_key_model_discovery=true") && launch.Contains($"model_catalog_url=\"http://127.0.0.1:{port}/v1/models\"") && launch.Contains($"experimental_bearer_token=\"{key}\""),
        "generated Codex provider routing enables proxy model discovery");
    var security = new DirectoryInfo(root).GetAccessControl();
    Check(security.AreAccessRulesProtected && security.GetAccessRules(true, true, typeof(SecurityIdentifier)).Count == 3,
        "credential directory has restricted inherited access");
    setup = Start("--setup-only");
    Check(await Exited(setup) && setup.ExitCode == 0 && File.ReadAllText(Path.Combine(root, "connection.json")) == initial,
        "reopening manager preserves keys");
    var daemon = Start("--daemon", "--core", core);
    var state = await Ready();
    var coreProcess = Process.GetProcessById(state.GetProperty("CorePid").GetInt32());
    Check(!daemon.HasExited && !coreProcess.HasExited, "independent daemon and core become ready");
    var journalPath = Path.Combine(root, "quota-history.json");
    async Task<MProx.QuotaJournal> WaitJournal(DateTimeOffset previous = default)
    {
        var deadline = DateTimeOffset.UtcNow.AddSeconds(10);
        while (DateTimeOffset.UtcNow < deadline)
        {
            var saved = MProx.QuotaJournal.Load(new MProx.Store(root));
            if (saved.UpdatedAt > previous) return saved;
            await Task.Delay(100);
        }
        throw new Exception("Background quota journal did not update");
    }
    var quotaJournal = await WaitJournal();
    Check(quotaJournal.Accounts.Count == 0 && quotaJournal.Samples.Count == 0 && File.Exists(journalPath),
        "daemon records empty quota state without inventing accounts");
    using var http = new HttpClient(new SocketsHttpHandler { UseProxy = false }) { Timeout = TimeSpan.FromSeconds(4) };
    var address = $"http://127.0.0.1:{port}";
    Check((await http.GetAsync(address + "/v1/models")).StatusCode == HttpStatusCode.Unauthorized,
        "model endpoint rejects unauthenticated requests");
    http.DefaultRequestHeaders.Add("X-Api-Key", key);
    Check((await http.GetAsync(address + "/v1/models")).IsSuccessStatusCode, "client-key routing accepts authenticated requests");
    Check((await http.GetAsync(address + "/v8/management/credentials")).StatusCode == HttpStatusCode.Unauthorized,
        "client key cannot manage accounts");
    using (var management = new HttpClient(new SocketsHttpHandler { UseProxy = false }) { Timeout = TimeSpan.FromSeconds(5) })
    {
        management.DefaultRequestHeaders.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", managementKey);
        using var login = JsonDocument.Parse(await management.GetStringAsync(address + "/v8/management/oauth/auth-url?provider=codex"));
        var url = new Uri(login.RootElement.GetProperty("url").GetString()!);
        Check(url.Scheme == "https" && url.Host == "auth.openai.com", "native sign-in receives an OpenAI authorization URL");
        var stateId = login.RootElement.GetProperty("state").GetString()!;
        using var waiting = JsonDocument.Parse(await management.GetStringAsync(address + "/v8/management/oauth/status?state=" + Uri.EscapeDataString(stateId)));
        Check(waiting.RootElement.GetProperty("status").GetString() == "wait", "OAuth stays pending until account authorization completes");
        Check((await management.DeleteAsync(address + "/v8/management/oauth/session?state=" + Uri.EscapeDataString(stateId))).IsSuccessStatusCode,
            "native sign-in cancellation releases the pending OAuth session");
        using var claude = JsonDocument.Parse(await management.GetStringAsync(address + "/v8/management/oauth/auth-url?provider=claude&is_webui=true"));
        var claudeUrl = new Uri(claude.RootElement.GetProperty("url").GetString()!);
        var claudeState = claude.RootElement.GetProperty("state").GetString()!;
        Check(claudeUrl.Host == "claude.ai" && claudeUrl.Scheme == "https" && System.Web.HttpUtility.ParseQueryString(claudeUrl.Query)["redirect_uri"] == "http://localhost:54545/callback", "Claude desktop sign-in starts with its local callback listener");
        using var claudeWaiting = JsonDocument.Parse(await management.GetStringAsync(address + "/v8/management/oauth/status?state=" + Uri.EscapeDataString(claudeState)));
        Check(claudeWaiting.RootElement.GetProperty("status").GetString() == "wait" && (await management.DeleteAsync(address + "/v8/management/oauth/session?state=" + Uri.EscapeDataString(claudeState))).IsSuccessStatusCode,
            "Claude sign-in stays pending and can be canceled without an upstream request");
    }
    var duplicate = Start("--daemon", "--core", core);
    Check(await Exited(duplicate) && duplicate.ExitCode == 0 && (await Control("status")).GetProperty("CorePid").GetInt32() == coreProcess.Id,
        "concurrent start does not duplicate daemon or listener");
    var capture = Path.Combine(root, "manager.png");
    var ui = Start("--capture", capture);
    Check(await Exited(ui) && ui.ExitCode == 0 && File.Exists(capture) && !coreProcess.HasExited,
        "native manager renders and exits while proxy remains alive");
    await Control("refresh-quotas");
    var refreshedJournal = await WaitJournal(quotaJournal.UpdatedAt);
    Check(refreshedJournal.UpdatedAt > quotaJournal.UpdatedAt && !coreProcess.HasExited,
        "quota refresh and history continue after the desktop window closes");
    // This PID came from our private daemon, started above with the explicit test data directory.
    coreProcess.Kill(); await coreProcess.WaitForExitAsync();
    state = await Ready(coreProcess.Id);
    var restartedCore = Process.GetProcessById(state.GetProperty("CorePid").GetInt32());
    Check(restartedCore.Id != coreProcess.Id && state.GetProperty("Restarts").GetInt32() >= 1,
        "owned core crash is recovered automatically");
    daemon.Kill(); await daemon.WaitForExitAsync();
    Check(await Exited(restartedCore), "supervisor crash closes stdin and gracefully stops its core");
    daemon = Start("--daemon", "--core", core);
    state = await Ready();
    using var stoppedCore = Process.GetProcessById(state.GetProperty("CorePid").GetInt32());
    await Control("stop");
    Check(await Exited(daemon, 45000) && daemon.ExitCode == 0 && await Exited(stoppedCore), "explicit stop drains and closes daemon and core");
    Check(File.ReadAllText(Path.Combine(root, "connection.json")) == initial, "crashes and restarts preserve credential keys");
    var starter = Start("--start", "--core", core);
    Check(await Exited(starter, 35000) && starter.ExitCode == 0, "desktop start helper waits for readiness and exits");
    state = await Ready();
    using var independentCore = Process.GetProcessById(state.GetProperty("CorePid").GetInt32());
    Check(!independentCore.HasExited, "daemon survives the process that launched it");
    await Control("stop");
    Check(await Exited(independentCore, 45000), "independently launched daemon stops gracefully");
    Console.WriteLine($"{passed} checks passed. Isolated diagnostics: {root}");
}
finally
{
    try { await Control("stop"); } catch (Exception) { }
    foreach (var process in spawned)
    {
        if (!process.HasExited && !await Exited(process, 5000)) { process.Kill(entireProcessTree: true); await process.WaitForExitAsync(); }
        process.Dispose();
    }
}
