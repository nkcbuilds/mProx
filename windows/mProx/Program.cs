using System.Diagnostics;
using System.IO.Pipes;
using System.Reflection;
using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;
using System.Text.Json;
using Microsoft.Win32;

namespace MProx;

internal static class Program
{
    [STAThread]
    static int Main(string[] args)
    {
        if (Value(args, "--apply-update") is { } updatePlan) return UpdateInstaller.Run(updatePlan);
        var store = new Store(Value(args, "--data") ?? Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "mProx"));
        try
        {
            var port = int.TryParse(Value(args, "--port"), out var value) ? value : 8317;
            store.Ensure(port);
            if (args.Contains("--daemon"))
                return Supervisor.Run(store, Value(args, "--core"));
            if (args.Contains("--start"))
            {
                Supervisor.Start(store, Value(args, "--core")).GetAwaiter().GetResult();
                return 0;
            }
            if (args.Contains("--status") || args.Contains("--stop"))
            {
                Console.WriteLine(Supervisor.Send(store, args.Contains("--stop") ? "stop" : "status")
                    .GetAwaiter().GetResult());
                return 0;
            }
            if (args.Contains("--setup-only")) return 0;
            ApplicationConfiguration.Initialize();
            if (Value(args, "--capture") is { } capture)
            {
                using var form = new MainForm(store, captureMode: true);
                form.StartPosition = FormStartPosition.Manual;
                form.Location = new Point(-32000, -32000);
                form.ShowInTaskbar = false;
                form.Show();
                Application.DoEvents();
                form.Refresh();
                using var bitmap = new Bitmap(form.Width, form.Height);
                form.DrawToBitmap(bitmap, new Rectangle(Point.Empty, form.Size));
                bitmap.Save(capture);
                return 0;
            }
            var manager = new MainForm(store);
            if (Value(args, "--update-result") is { } updateResult) manager.ShowUpdateResult(updateResult);
            Application.Run(manager);
            return 0;
        }
        catch (Exception error)
        {
            if (args.Length == 0) MessageBox.Show(error.Message, "mProx", MessageBoxButtons.OK, MessageBoxIcon.Error);
            else Console.Error.WriteLine(error.Message);
            return 1;
        }
    }

    internal static string? Value(string[] args, string key)
    {
        var i = Array.IndexOf(args, key);
        return i >= 0 && i + 1 < args.Length ? args[i + 1] : null;
    }
}

internal sealed record Connection(int Port, string ClientKey, string ManagementKey);

internal sealed class Store(string root)
{
    internal string Root { get; } = Path.GetFullPath(root);
    internal string ConfigPath => Path.Combine(Root, "config.yaml");
    internal string LogPath => Path.Combine(Root, "daemon.log");
    internal string PipeName => "mProx-" + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(
        WindowsIdentity.GetCurrent().User!.Value + "|" + Root.ToUpperInvariant())))[..24];
    internal Connection Connection => JsonSerializer.Deserialize<Connection>(File.ReadAllText(Path.Combine(Root, "connection.json")))
        ?? throw new InvalidDataException("Invalid local connection file.");
    internal string Endpoint => $"http://127.0.0.1:{Connection.Port}";

    internal void Ensure(int port)
    {
        if (port < 1024 || port > 65535) throw new ArgumentOutOfRangeException(nameof(port));
        Directory.CreateDirectory(Root);
        var acl = new DirectorySecurity();
        acl.SetAccessRuleProtection(true, false);
        foreach (var sid in new[] { WindowsIdentity.GetCurrent().User!,
            new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null),
            new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null) })
            acl.AddAccessRule(new FileSystemAccessRule(sid, FileSystemRights.FullControl,
                InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit,
                PropagationFlags.None, AccessControlType.Allow));
        new DirectoryInfo(Root).SetAccessControl(acl);
        using var setupLock = new Mutex(false, @"Local\" + PipeName + "-setup");
        try { setupLock.WaitOne(); } catch (AbandonedMutexException) { }
        try
        {
            var connectionFile = Path.Combine(Root, "connection.json");
            if (!File.Exists(connectionFile))
            {
                if (File.Exists(ConfigPath)) throw new IOException("Existing config has no connection file. Restore the connection file before continuing.");
                WriteAtomic(connectionFile, JsonSerializer.Serialize(new Connection(port,
                    Convert.ToHexString(RandomNumberGenerator.GetBytes(32)),
                    Convert.ToHexString(RandomNumberGenerator.GetBytes(32)))));
            }
            var connection = Connection;
            Directory.CreateDirectory(Path.Combine(Root, "auths"));
            if (!File.Exists(ConfigPath))
            {
                var template = Resource("profile.yaml")
                    .Replace("{{CLIENT_KEY}}", connection.ClientKey)
                    .Replace("{{MANAGEMENT_KEY}}", connection.ManagementKey)
                    .Replace("{{AUTH_DIR}}", Path.Combine(Root, "auths").Replace('\\', '/').Replace("\"", "\\\""))
                    .Replace("port: 8317", $"port: {connection.Port}");
                WriteAtomic(ConfigPath, template);
            }
        }
        finally { setupLock.ReleaseMutex(); }
    }

    internal static string Resource(string name)
    {
        using var reader = new StreamReader(Assembly.GetExecutingAssembly().GetManifestResourceStream(name)
            ?? throw new InvalidOperationException($"Missing resource {name}"));
        return reader.ReadToEnd();
    }

    internal static void WriteAtomic(string path, string text)
    {
        var temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try { File.WriteAllText(temp, text, new UTF8Encoding(false)); File.Move(temp, path, true); }
        finally { if (File.Exists(temp)) File.Delete(temp); }
    }

    internal string LaunchArguments => "-c 'model_provider=\"mprox\"' -c 'features.api_key_model_discovery=true' -c 'model_providers.mprox=" +
        "{name=\"mProx\",base_url=\"" + Endpoint + "/v1\",wire_api=\"responses\"," +
        "model_catalog_url=\"" + Endpoint + "/v1/models\"," +
        "requires_openai_auth=false,supports_websockets=true,experimental_bearer_token=\"" + Connection.ClientKey + "\",http_headers={\"X-Api-Key\"=\"" +
        Connection.ClientKey + "\"}}'";

    internal string ClaudeEnvironment => "$env:ANTHROPIC_BASE_URL = '" + Endpoint + "'" + Environment.NewLine +
        "$env:ANTHROPIC_AUTH_TOKEN = '" + Connection.ClientKey + "'" + Environment.NewLine +
        "$env:ANTHROPIC_API_KEY = ''";

    internal void SetAutostart(bool enabled)
    {
        var executable = Environment.ProcessPath ?? throw new InvalidOperationException("Cannot locate the mProx executable.");
        using var key = Registry.CurrentUser.CreateSubKey(@"Software\Microsoft\Windows\CurrentVersion\Run");
        if (enabled) key.SetValue("mProx", StartupRegistration.BuildCommand(executable, Root));
        else if (StartupRegistration.Matches(key.GetValue("mProx") as string, executable, Root)) key.DeleteValue("mProx", false);
    }

    internal bool Autostart
    {
        get
        {
            using var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Run");
            return Environment.ProcessPath is { } executable && StartupRegistration.Matches(key?.GetValue("mProx") as string, executable, Root);
        }
    }
}

internal sealed record DaemonState(string Phase, int? CorePid, int Restarts, int DaemonPid = 0);

internal static class Supervisor
{
    internal static async Task<string> Send(Store store, string command)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(2));
        using var pipe = new NamedPipeClientStream(".", store.PipeName, PipeDirection.InOut, PipeOptions.Asynchronous);
        await pipe.ConnectAsync(timeout.Token);
        using var reader = new StreamReader(pipe, leaveOpen: true);
        using var writer = new StreamWriter(pipe, leaveOpen: true) { AutoFlush = true };
        await writer.WriteLineAsync(command.AsMemory(), timeout.Token);
        return await reader.ReadLineAsync(timeout.Token) ?? throw new IOException("Daemon closed the control pipe.");
    }

    internal static async Task Start(Store store, string? coreOverride = null)
    {
        Process? child = null;
        var connected = false;
        try
        {
            try { await Send(store, "status"); connected = true; } catch (Exception e) when (e is IOException or OperationCanceledException or TimeoutException) { }
            if (!connected)
            {
                var start = new ProcessStartInfo(Environment.ProcessPath!) { UseShellExecute = false, CreateNoWindow = true, WindowStyle = ProcessWindowStyle.Hidden };
                start.ArgumentList.Add("--daemon"); start.ArgumentList.Add("--data"); start.ArgumentList.Add(store.Root);
                if (coreOverride != null) { start.ArgumentList.Add("--core"); start.ArgumentList.Add(coreOverride); }
                child = Process.Start(start) ?? throw new IOException("Cannot start background daemon.");
            }
            var deadline = DateTime.UtcNow.AddSeconds(25);
            while (DateTime.UtcNow < deadline)
            {
                try
                {
                    var state = JsonSerializer.Deserialize<DaemonState>(await Send(store, "status"));
                    connected = true;
                    if (state?.Phase == "Ready") return;
                }
                catch (Exception e) when (e is IOException or OperationCanceledException or TimeoutException) { }
                if (child?.HasExited == true && !connected) throw new IOException("Daemon could not start. Open diagnostics for details.");
                await Task.Delay(200);
            }
            throw new IOException("Proxy did not become ready. Open diagnostics for details; check whether another app uses port 8317.");
        }
        finally { child?.Dispose(); }
    }

    internal static int Run(Store store, string? coreOverride)
    {
        // Named mutex ownership is thread-affine; acquire and release it synchronously.
        using var single = new Mutex(false, @"Local\" + store.PipeName + "-daemon");
        bool acquired;
        try { acquired = single.WaitOne(0); } catch (AbandonedMutexException) { acquired = true; }
        if (!acquired) return 0;
        try { return RunOwned(store, coreOverride).GetAwaiter().GetResult(); }
        finally { single.ReleaseMutex(); }
    }

    static async Task<int> RunOwned(Store store, string? coreOverride)
    {
        using var stop = new CancellationTokenSource();
        using var collector = new QuotaCollector(store);
        var state = new DaemonState("Starting", null, 0);
        var control = Control(store, () => state, stop, collector);
        var collecting = collector.Run(stop.Token);
        var core = Path.GetFullPath(coreOverride ?? Path.Combine(AppContext.BaseDirectory, "mprox-core.exe"));
        if (!File.Exists(core)) { Log(store, "Core executable missing."); stop.Cancel(); await Task.WhenAll(control, collecting); return 1; }
        var restarts = 0;
        while (!stop.IsCancellationRequested)
        {
            using var process = new Process { StartInfo = new ProcessStartInfo(core) {
                UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = store.Root,
                RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true } };
            process.StartInfo.ArgumentList.Add("--config"); process.StartInfo.ArgumentList.Add(store.ConfigPath);
            process.StartInfo.ArgumentList.Add("--supervised");
            try
            {
                process.Start();
                state = new("Starting", process.Id, restarts);
                Log(store, $"Core started, PID {process.Id}.");
                var stdout = Drain(process.StandardOutput, store);
                var stderr = Drain(process.StandardError, store);
                var exit = process.WaitForExitAsync();
                using var api = new Api(store);
                while (!exit.IsCompleted && !stop.IsCancellationRequested)
                {
                    try { using var ping = await api.Get("/credentials"); if (state.Phase != "Ready") collector.RequestRefresh(); state = new("Ready", process.Id, restarts); }
                    catch (Exception) { state = new("Starting", process.Id, restarts); }
                    try { await Task.Delay(1500, stop.Token); } catch (OperationCanceledException) { }
                }
                if (stop.IsCancellationRequested && !process.HasExited)
                {
                    state = new("Stopping", process.Id, restarts);
                    await process.StandardInput.WriteLineAsync("stop");
                    await process.StandardInput.FlushAsync();
                    if (await Task.WhenAny(exit, Task.Delay(40000)) != exit)
                    {
                        Log(store, "Graceful shutdown exceeded 40 seconds; terminating owned core.");
                        process.Kill(entireProcessTree: true);
                    }
                }
                await exit;
                await Task.WhenAll(stdout, stderr);
                Log(store, $"Core exited with code {process.ExitCode}.");
            }
            catch (Exception error)
            {
                Log(store, "Supervisor error: " + error.GetType().Name);
                try { if (process.Id > 0 && !process.HasExited) { process.Kill(entireProcessTree: true); await process.WaitForExitAsync(); } }
                catch (InvalidOperationException) { }
            }
            if (!stop.IsCancellationRequested)
            {
                state = new("Retrying", null, ++restarts);
                try { await Task.Delay(TimeSpan.FromSeconds(Math.Min(30, restarts * 2)), stop.Token); }
                catch (OperationCanceledException) { }
            }
        }
        stop.Cancel(); await Task.WhenAll(control, collecting);
        return 0;
    }

    static async Task Control(Store store, Func<DaemonState> state, CancellationTokenSource stop, QuotaCollector collector)
    {
        while (!stop.IsCancellationRequested)
        {
            try
            {
                using var pipe = new NamedPipeServerStream(store.PipeName, PipeDirection.InOut, 1,
                    PipeTransmissionMode.Byte, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
                await pipe.WaitForConnectionAsync(stop.Token);
                using var requestTimeout = CancellationTokenSource.CreateLinkedTokenSource(stop.Token);
                requestTimeout.CancelAfter(TimeSpan.FromSeconds(3));
                using var reader = new StreamReader(pipe, leaveOpen: true);
                using var writer = new StreamWriter(pipe, leaveOpen: true) { AutoFlush = true };
                var command = await reader.ReadLineAsync(requestTimeout.Token);
                if (command == "refresh-quotas") collector.RequestRefresh();
                await writer.WriteLineAsync(JsonSerializer.Serialize(state() with { DaemonPid = Environment.ProcessId }));
                if (command == "stop") stop.Cancel();
            }
            catch (OperationCanceledException) { }
            catch (IOException) { }
        }
    }

    static async Task Drain(StreamReader reader, Store store)
    {
        while (await reader.ReadLineAsync() is { } line) Log(store, line);
    }

    static readonly object logGate = new();
    static void Log(Store store, string line)
    {
        lock (logGate)
        {
            try
            {
                if (File.Exists(store.LogPath) && new FileInfo(store.LogPath).Length > 4 * 1024 * 1024)
                    File.Move(store.LogPath, store.LogPath + ".1", true);
                File.AppendAllText(store.LogPath, DateTimeOffset.Now.ToString("O") + " " + line + Environment.NewLine);
            }
            catch (IOException) { }
        }
    }
}
