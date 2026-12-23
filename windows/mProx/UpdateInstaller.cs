using System.Diagnostics;
using System.Text.Json;

namespace MProx;

internal sealed record UpdatePlan(string Target, string DataRoot, string Version, string Architecture, string PackageHash,
    int ParentPid, long ParentStarted, bool Relaunch);

internal static class UpdateInstaller
{
    internal static async Task Launch(string stage, UpdatePlan plan, CancellationToken cancellation)
    {
        ValidatePaths(stage, plan);
        var runner = Path.Combine(stage, "runner"); Directory.CreateDirectory(runner);
        foreach (var name in new[] { "mProx.exe", "mProx.dll", "mProx.deps.json", "mProx.runtimeconfig.json" })
        {
            var source = Path.Combine(plan.Target, name);
            if (File.Exists(source)) File.Copy(source, Path.Combine(runner, name));
        }
        var planPath = Path.Combine(stage, "plan.json");
        Store.WriteAtomic(planPath, JsonSerializer.Serialize(plan));
        using var helper = Start(Path.Combine(runner, "mProx.exe"), "--apply-update", planPath);
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
        limit.CancelAfter(TimeSpan.FromSeconds(30));
        try
        {
            while (!File.Exists(Path.Combine(stage, "ready")))
            {
                if (helper.HasExited) throw new IOException("The update installer could not start. See " + Path.Combine(stage, "result.txt"));
                await Task.Delay(100, limit.Token);
            }
        }
        catch
        {
            Store.WriteAtomic(Path.Combine(stage, "cancel"), "Canceled before the manager closed.");
            throw;
        }
    }

    internal static int Run(string planPath)
    {
        var stage = Path.GetDirectoryName(Path.GetFullPath(planPath))!;
        try
        {
            if (Path.GetFileName(planPath) != "plan.json") throw new InvalidDataException("Invalid update plan filename.");
            var plan = JsonSerializer.Deserialize<UpdatePlan>(File.ReadAllText(planPath)) ?? throw new InvalidDataException("Missing update plan.");
            ValidatePaths(stage, plan);
            Apply(stage, plan).GetAwaiter().GetResult();
            return 0;
        }
        catch (Exception error)
        {
            try { if (!File.Exists(Path.Combine(stage, "result.txt"))) Store.WriteAtomic(Path.Combine(stage, "result.txt"), "Update failed: " + error.Message); } catch (Exception) { }
            return 1;
        }
    }

    internal static void ValidatePaths(string stage, UpdatePlan plan)
    {
        var target = Path.GetFullPath(plan.Target);
        var info = new DirectoryInfo(Path.GetFullPath(stage));
        if (!Path.IsPathFullyQualified(plan.Target) || !Path.IsPathFullyQualified(plan.DataRoot) ||
            !string.Equals(info.Parent?.FullName, Path.TrimEndingDirectorySeparator(target), StringComparison.OrdinalIgnoreCase) ||
            !info.Name.StartsWith(".mprox-update-", StringComparison.Ordinal) || info.Name.Length != 46 ||
            !Guid.TryParseExact(info.Name[14..], "N", out _) || plan.Architecture is not ("x64" or "arm64") || !AppUpdates.IsHash(plan.PackageHash))
            throw new InvalidDataException("Invalid update installation paths or metadata.");
        _ = ReleaseVersion.Parse(plan.Version);
        foreach (var path in new[] { target, info.FullName, Path.Combine(stage, "files"), Path.Combine(stage, "backup"), Path.Combine(stage, "runner") })
            CheckPlainPath(path);
        CheckPlainPath(Path.Combine(target, ".mprox-update.lock"));
        foreach (var file in AppUpdates.PackageFiles)
        {
            var path = Path.Combine(target, file);
            CheckPlainPath(path);
            if (Directory.Exists(path)) throw new IOException("An application file is a directory: " + file);
        }
        var data = Path.TrimEndingDirectorySeparator(Path.GetFullPath(plan.DataRoot));
        if (string.Equals(data, info.FullName, StringComparison.OrdinalIgnoreCase) || data.StartsWith(info.FullName + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Update staging cannot contain the data profile.");
    }

    static void CheckPlainPath(string path)
    {
        for (var current = Path.GetFullPath(path); current is not null; current = Path.GetDirectoryName(current))
            if ((File.Exists(current) || Directory.Exists(current)) && (File.GetAttributes(current) & FileAttributes.ReparsePoint) != 0)
                throw new IOException("Automatic updates cannot replace files through a symbolic link or junction.");
    }

    internal static async Task Apply(string stage, UpdatePlan plan, Func<string, Task>? probe = null)
    {
        ValidatePaths(stage, plan);
        using var installLock = new FileStream(Path.Combine(plan.Target, ".mprox-update.lock"), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
        var installed = FileVersionInfo.GetVersionInfo(Path.Combine(plan.Target, "mProx.exe")).ProductVersion;
        if (installed is not null && ReleaseVersion.Parse(installed).CompareTo(ReleaseVersion.Parse(plan.Version)) > 0)
            throw new IOException("A newer mProx version is already installed. Check for updates again.");
        AppUpdates.VerifyPackage(stage, plan);
        var targetExe = Path.Combine(plan.Target, "mProx.exe");
        var backup = Path.Combine(stage, "backup");
        if (Directory.Exists(backup)) throw new IOException("This update has already been attempted; download it again.");
        Store.WriteAtomic(Path.Combine(stage, "ready"), "Verified; waiting for manager exit.");
        if (plan.ParentPid > 0)
        {
            try
            {
                using var parent = Process.GetProcessById(plan.ParentPid);
                if (parent.StartTime.ToUniversalTime().Ticks != plan.ParentStarted || !SamePath(parent.MainModule?.FileName, targetExe))
                    throw new IOException("The manager process changed before the update could begin.");
                using var wait = new CancellationTokenSource(TimeSpan.FromSeconds(60));
                var exit = parent.WaitForExitAsync(wait.Token);
                while (!exit.IsCompleted)
                {
                    if (File.Exists(Path.Combine(stage, "cancel"))) throw new OperationCanceledException("Update canceled before installation.");
                    await Task.WhenAny(exit, Task.Delay(100, wait.Token));
                    wait.Token.ThrowIfCancellationRequested();
                }
                await exit;
            }
            catch (ArgumentException) { }
        }
        if (File.Exists(Path.Combine(stage, "cancel"))) throw new OperationCanceledException("Update canceled before installation.");
        var store = new Store(plan.DataRoot);
        var wasRunning = false;
        var copied = new List<string>();
        var changed = new List<string>();
        var stopped = false;
        try
        {
            var running = await ReadState(store);
            ValidateProcesses(plan.Target, running);
            wasRunning = running is not null;
            if (wasRunning) { await Stop(store, plan.Target); stopped = true; }
            ValidateProcesses(plan.Target, null);
            Directory.CreateDirectory(backup);
            foreach (var name in AppUpdates.PackageFiles)
            {
                var path = Path.Combine(plan.Target, name);
                if (File.Exists(path))
                {
                    using (File.Open(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None)) { }
                    File.Copy(path, Path.Combine(backup, name)); copied.Add(name);
                }
            }
            Store.WriteAtomic(Path.Combine(stage, "transaction.json"), JsonSerializer.Serialize(copied));
            foreach (var name in AppUpdates.PackageFiles)
            {
                File.Move(Path.Combine(stage, "files", name), Path.Combine(plan.Target, name), true);
                changed.Add(name);
            }
            if (probe is not null) await probe(targetExe);
            else await Command(targetExe, "--setup-only", "--data", Path.Combine(stage, "probe"));
            if (wasRunning) await Command(targetExe, "--start", "--data", plan.DataRoot);
            Store.WriteAtomic(Path.Combine(stage, "result.txt"), "Updated to " + plan.Version + ". Previous app files are retained in " + backup);
            Store.WriteAtomic(Path.Combine(stage, "complete"), plan.Version);
            try { PruneCompleted(stage, plan); } catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
        }
        catch (Exception error)
        {
            try
            {
                if (changed.Count > 0)
                {
                    await Stop(store, plan.Target);
                    ValidateProcesses(plan.Target, null);
                    foreach (var name in changed.AsEnumerable().Reverse())
                    {
                        var path = Path.Combine(plan.Target, name);
                        if (copied.Contains(name)) File.Copy(Path.Combine(backup, name), path, true);
                        else File.Delete(path);
                    }
                }
                if (wasRunning && stopped) await Command(targetExe, "--start", "--data", plan.DataRoot);
                Store.WriteAtomic(Path.Combine(stage, "result.txt"), "Update failed; the previous app files were restored. " + error.Message);
                if (plan.Relaunch) Relaunch(targetExe, plan, stage);
            }
            catch (Exception rollback)
            {
                Store.WriteAtomic(Path.Combine(stage, "result.txt"), "Update failed: " + error.Message + "\nRecovery also failed: " + rollback.Message + "\nPrevious files: " + backup);
                if (plan.Relaunch) MessageBox.Show("The update could not finish. Your account data was preserved. See " + Path.Combine(stage, "result.txt"), "mProx update", MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
            throw;
        }
        if (plan.Relaunch) Relaunch(targetExe, plan, stage);
    }

    static void Relaunch(string executable, UpdatePlan plan, string stage)
    {
        using var process = Start(executable, "--data", plan.DataRoot, "--update-result", Path.Combine(stage, "result.txt"));
    }

    static void PruneCompleted(string current, UpdatePlan plan)
    {
        foreach (var directory in Directory.EnumerateDirectories(plan.Target, ".mprox-update-*"))
        {
            if (SamePath(directory, current) || !File.Exists(Path.Combine(directory, "complete")) ||
                Path.GetFullPath(plan.DataRoot).StartsWith(directory + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase) || SamePath(plan.DataRoot, directory)) continue;
            try
            {
                var previous = JsonSerializer.Deserialize<UpdatePlan>(File.ReadAllText(Path.Combine(directory, "plan.json")));
                if (previous is null || !SamePath(previous.Target, plan.Target)) continue;
                ValidatePaths(directory, previous);
                void CheckTree(string root)
                {
                    foreach (var item in new DirectoryInfo(root).EnumerateFileSystemInfos())
                    {
                        if ((item.Attributes & FileAttributes.ReparsePoint) != 0) throw new IOException("Linked update directory.");
                        if (item is DirectoryInfo child) CheckTree(child.FullName);
                    }
                }
                CheckTree(directory);
                Directory.Delete(directory, true);
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException or InvalidDataException) { }
        }
    }

    static async Task<DaemonState?> ReadState(Store store)
    {
        try { return JsonSerializer.Deserialize<DaemonState>(await Supervisor.Send(store, "status")) ?? throw new IOException("Invalid daemon state."); }
        catch (OperationCanceledException) { return null; }
        catch (TimeoutException) { return null; }
    }

    static void ValidateProcesses(string target, DaemonState? state)
    {
        var daemonFound = false;
        foreach (var name in new[] { "mProx", "mprox-core" })
            foreach (var process in Process.GetProcessesByName(name))
                using (process)
                {
                    if (process.Id == Environment.ProcessId) continue;
                    string? path;
                    try { if (process.HasExited) continue; path = process.MainModule?.FileName; }
                    catch (System.ComponentModel.Win32Exception) { throw new IOException("Cannot identify a running mProx process. Close other copies before updating."); }
                    if (!SamePath(path, Path.Combine(target, name + ".exe"))) continue;
                    if (state is null || (process.Id != state.DaemonPid && process.Id != state.CorePid))
                        throw new IOException("Close other mProx windows and stop proxies using this app folder before updating.");
                    daemonFound |= process.Id == state.DaemonPid;
                }
        if (state is not null && !daemonFound)
            throw new IOException("This data profile is running from another or older mProx copy. Stop that proxy before updating.");
        if (state?.CorePid is { } corePid)
            try
            {
                using var core = Process.GetProcessById(corePid);
                if (!core.HasExited && !SamePath(core.MainModule?.FileName, Path.Combine(target, "mprox-core.exe")))
                    throw new IOException("The proxy core is running from another mProx copy.");
            }
            catch (ArgumentException) { }
    }

    static async Task Stop(Store store, string target)
    {
        var state = await ReadState(store);
        ValidateProcesses(target, state);
        if (state is null) return;
        var ids = new[] { state.DaemonPid, state.CorePid ?? 0 }.Where(id => id > 0).ToArray();
        var processes = new List<Process>();
        try
        {
            foreach (var id in ids)
                try { processes.Add(Process.GetProcessById(id)); } catch (ArgumentException) { }
            await Supervisor.Send(store, "stop");
            using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(60));
            await Task.WhenAll(processes.Select(p => p.WaitForExitAsync(deadline.Token)));
        }
        finally { processes.ForEach(p => p.Dispose()); }
    }

    static async Task Command(string executable, params string[] args)
    {
        using var child = Start(executable, args);
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(45));
        try { await child.WaitForExitAsync(deadline.Token); }
        catch (OperationCanceledException) { if (!child.HasExited) child.Kill(); throw new IOException("The updated app did not become ready."); }
        if (child.ExitCode != 0) throw new IOException("The updated app failed its startup check.");
    }

    static Process Start(string executable, params string[] args)
    {
        var info = new ProcessStartInfo(executable) { UseShellExecute = false, CreateNoWindow = true, WindowStyle = ProcessWindowStyle.Hidden, WorkingDirectory = Path.GetDirectoryName(executable)! };
        foreach (var arg in args) info.ArgumentList.Add(arg);
        return Process.Start(info) ?? throw new IOException("Cannot start the update helper.");
    }

    static bool SamePath(string? left, string right) => left is not null && string.Equals(Path.GetFullPath(left), Path.GetFullPath(right), StringComparison.OrdinalIgnoreCase);
}
