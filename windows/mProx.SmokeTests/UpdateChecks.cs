using System.Diagnostics;
using System.IO.Compression;
using System.Net;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using MProx;

internal static class UpdateChecks
{
    internal static async Task Run(Action<bool, string> check)
    {
        var ordered = new[] { "0.1.3", "0.1.4-alpha.2", "0.1.4-alpha.10", "0.1.4-beta", "0.1.4", "0.2.0", "1.0.0" };
        check(ordered.Select(ReleaseVersion.Parse).Zip(ordered.Skip(1).Select(ReleaseVersion.Parse)).All(p => p.First.CompareTo(p.Second) < 0), "updates compare stable and numeric preview versions correctly");
        check(ReleaseVersion.Parse("v1.2.3+commit").CompareTo(ReleaseVersion.Parse("1.2.3")) == 0, "update comparisons ignore build metadata");
        foreach (var value in new[] { "1.2", "vv1.2.3", "01.2.3", "1.2.3-", "1.2.3-a..1", "1.2.3-01", "1.2.3-../escape" })
            Reject(() => ReleaseVersion.Parse(value), check, "updates reject invalid version " + value);
        var releases = Catalog(("v0.1.3", false), ("v0.1.4-beta.2", false), ("v0.1.4-beta.10", false), ("v0.1.4", true));
        var selected = AppUpdates.SelectRelease(releases, "0.1.3", "arm64");
        check(selected?.Tag == "v0.1.4-beta.10" && selected.Package.AbsolutePath.EndsWith("mProx-windows-arm64.zip"), "update discovery includes development releases, ignores drafts and selects ARM64");
        check(AppUpdates.SelectRelease(releases, "0.2.0", "x64") is null, "updates never offer a downgrade");
        check(AppUpdates.SelectRelease(Catalog(("v0.1.4", false), ("v0.1.4-beta.99", false)), "0.1.3", "x64")?.Version == "0.1.4", "a stable release outranks its previews");
        var hostile = Encoding.UTF8.GetBytes(Encoding.UTF8.GetString(releases).Replace("https://github.com/nkcbuilds/mProx/releases/download/", "https://example.invalid/releases/"));
        Reject(() => AppUpdates.SelectRelease(hostile, "0.1.3", "x64"), check, "updates reject download addresses outside the release repository");
        Reject(() => AppUpdates.ReadHashes(new string('a', 64) + "  file.zip\n" + new string('b', 64) + "  file.zip"), check, "updates reject duplicate checksum entries");
        Reject(() => AppUpdates.ReadHashes("not a checksum"), check, "updates reject malformed checksum files");
        using var limited = new HttpClient(new Handler((_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.Forbidden))));
        await RejectAsync(() => new AppUpdates(limited).Check(CancellationToken.None), check, "update API rate limiting fails without touching the proxy");
        using var canceled = new CancellationTokenSource(); canceled.Cancel();
        using var cancelClient = new HttpClient(new Handler((_, token) => Task.FromCanceled<HttpResponseMessage>(token)));
        await RejectAsync(() => new AppUpdates(cancelClient).Check(canceled.Token), check, "update checks honor cancellation");
    }

    internal static async Task Packaged(string manager, string core, Action<bool, string> check)
    {
        var root = Path.Combine(Path.GetTempPath(), "mProx updater ' spaces " + Guid.NewGuid().ToString("N"));
        var target = Path.Combine(root, "app"); Directory.CreateDirectory(target);
        var data = Path.Combine(root, "profile with spaces");
        var store = new Store(data);
        var listener = new System.Net.Sockets.TcpListener(IPAddress.Loopback, 0); listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port; listener.Stop();
        store.Ensure(port);
        File.WriteAllText(Path.Combine(data, "auths", "keep.txt"), "private fixture credential");
        File.WriteAllText(Path.Combine(data, "history-fixture.txt"), "history sentinel");
        var config = File.ReadAllBytes(store.ConfigPath);
        var connection = File.ReadAllBytes(Path.Combine(data, "connection.json"));
        File.Copy(manager, Path.Combine(target, "mProx.exe")); File.Copy(core, Path.Combine(target, "mprox-core.exe"));
        File.WriteAllText(Path.Combine(target, "README.md"), "previous documentation");
        File.WriteAllText(Path.Combine(target, "unrelated.txt"), "keep portable file");
        var stage = AppUpdates.CreateStage(target);
        var version = FileVersionInfo.GetVersionInfo(manager).ProductVersion!.Split('+')[0];
        var architecture = RuntimeInformation.ProcessArchitecture == Architecture.Arm64 ? "arm64" : "x64";
        var completed = false;
        UpdatePlan Plan(string directory) => new(target, data, version, architecture, AppUpdates.Hash(Path.Combine(directory, "package.zip")), 0, 0, false);
        void Package(string directory, Action<string>? modify = null)
        {
            var source = Path.Combine(directory, "fixture"); Directory.CreateDirectory(source);
            foreach (var name in AppUpdates.PackageFiles) File.WriteAllText(Path.Combine(source, name), "release fixture " + name);
            File.Copy(manager, Path.Combine(source, "mProx.exe"), true); File.Copy(core, Path.Combine(source, "mprox-core.exe"), true);
            File.WriteAllText(Path.Combine(source, "BUILD.json"), JsonSerializer.Serialize(new { version, sourceDirty = false, sourceCommit = new string('a', 40), runtime = $"win-{architecture}; self-contained .NET 9" }));
            File.WriteAllText(Path.Combine(source, "SHA256SUMS.txt"), string.Join('\n', new[] { "mProx.exe", "mprox-core.exe" }.Select(n => AppUpdates.Hash(Path.Combine(source, n)) + "  " + n)));
            modify?.Invoke(source);
            ZipFile.CreateFromDirectory(source, Path.Combine(directory, "package.zip"), CompressionLevel.Fastest, false);
        }
        try
        {
            Package(stage); var plan = Plan(stage);
            AppUpdates.VerifyPackage(stage, plan);
            check(true, "an architecture-matched package passes outer/inner checksums, provenance and executable validation");
            await RunCommand(Path.Combine(target, "mProx.exe"), "--start", "--data", data);
            var untouched = JsonSerializer.Deserialize<DaemonState>(await Supervisor.Send(store, "status"))!;
            config = File.ReadAllBytes(store.ConfigPath);
            var assetName = $"mProx-windows-{architecture}.zip";
            var packageUri = new Uri($"https://github.com/nkcbuilds/mProx/releases/download/v{version}/{assetName}");
            var sumsUri = new Uri($"https://github.com/nkcbuilds/mProx/releases/download/v{version}/SHA256SUMS.txt");
            var release = new UpdateRelease("v" + version, version, architecture, packageUri, sumsUri, plan.PackageHash, new FileInfo(Path.Combine(stage, "package.zip")).Length);
            using var fixtureHttp = new HttpClient(new Handler((request, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) {
                RequestMessage = request,
                Content = request.RequestUri == sumsUri ? new StringContent(plan.PackageHash + "  " + assetName + "\n") :
                    new StreamContent(File.OpenRead(Path.Combine(stage, "package.zip"))) })));
            var downloader = new AppUpdates(fixtureHttp);
            var downloaded = await downloader.Download(release, target, data, null, CancellationToken.None);
            check(downloaded.PackageHash == plan.PackageHash && File.Exists(Path.Combine(downloader.CurrentStage!, "files", "mProx.exe")), "the updater streams and verifies a release before preparing installation");
            Directory.Delete(downloader.CurrentStage!, true);
            using var downloadCancel = new CancellationTokenSource();
            await RejectAsync(() => downloader.Download(release, target, data, new InlineProgress(_ => downloadCancel.Cancel()), downloadCancel.Token), check, "canceling an in-progress download aborts before installation");
            check(!Directory.Exists(downloader.CurrentStage!) && File.ReadAllBytes(store.ConfigPath).SequenceEqual(config), "canceled downloads remove staging and preserve the existing profile");
            await RejectAsync(() => downloader.Download(release with { Digest = new string('b', 64) }, target, data, null, CancellationToken.None), check, "release checksum disagreement rejects the update before downloading the app");
            await RejectAsync(() => downloader.Download(release with { Size = 64 }, target, data, null, CancellationToken.None), check, "download size limits reject oversized package responses");
            Reject(() => AppUpdates.VerifyPackage(stage, plan with { PackageHash = new string('b', 64) }), check, "a damaged package is rejected before installation");
            Reject(() => AppUpdates.VerifyPackage(stage, plan with { Architecture = architecture == "x64" ? "arm64" : "x64" }), check, "updates reject packages for another architecture");
            Reject(() => UpdateInstaller.ValidatePaths(stage, plan with { Target = root }), check, "update staging must be a direct child of its app folder");
            foreach (var (name, mutate) in new (string, Action<string>)[] {
                ("unexpected archive entries", p => File.WriteAllText(Path.Combine(p, "config.yaml"), "must not overwrite user config")),
                ("dirty build provenance", p => File.WriteAllText(Path.Combine(p, "BUILD.json"), File.ReadAllText(Path.Combine(p, "BUILD.json")).Replace("false", "true"))),
                ("modified executable bytes", p => File.AppendAllText(Path.Combine(p, "mprox-core.exe"), "corruption")),
                ("wrong desktop version", p => File.WriteAllText(Path.Combine(p, "BUILD.json"), File.ReadAllText(Path.Combine(p, "BUILD.json")).Replace(version, "9.9.9"))) })
            {
                var invalid = AppUpdates.CreateStage(target); Package(invalid, mutate);
                Reject(() => AppUpdates.VerifyPackage(invalid, Plan(invalid)), check, "updates reject " + name);
                Directory.Delete(invalid, true);
            }
            var zipSlip = AppUpdates.CreateStage(target); Package(zipSlip);
            using (var zip = ZipFile.Open(Path.Combine(zipSlip, "package.zip"), ZipArchiveMode.Update))
            { zip.GetEntry("LICENSE")!.Delete(); using var writer = new StreamWriter(zip.CreateEntry("../escape.txt").Open()); writer.Write("escape"); }
            Reject(() => AppUpdates.VerifyPackage(zipSlip, Plan(zipSlip)), check, "updates reject archive path traversal");
            check(!File.Exists(Path.Combine(target, "escape.txt")), "archive traversal writes no files outside staging");
            Directory.Delete(zipSlip, true);
            var stillRunning = JsonSerializer.Deserialize<DaemonState>(await Supervisor.Send(store, "status"))!;
            check(stillRunning.CorePid == untouched.CorePid && stillRunning.DaemonPid == untouched.DaemonPid, "downloads, cancellation and rejected packages never restart the running proxy");
            await Supervisor.Send(store, "stop");
            using (var originalDaemon = Process.GetProcessById(untouched.DaemonPid)) await originalDaemon.WaitForExitAsync();
            using (File.Open(Path.Combine(target, ".mprox-update.lock"), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None))
                await RejectAsync(() => UpdateInstaller.Apply(stage, plan), check, "a second installer cannot enter an active installation");
            var readme = Path.Combine(target, "README.md");
            using (File.Open(readme, FileMode.Open, FileAccess.Read, FileShare.None))
                await RejectAsync(() => UpdateInstaller.Apply(stage, plan), check, "locked installed files abort before app replacement");
            check(File.ReadAllText(readme) == "previous documentation", "file-lock rejection preserves the installed app files");
            var rollback = AppUpdates.CreateStage(target); Package(rollback);
            var previous = AppUpdates.Hash(Path.Combine(target, "mProx.exe"));
            await RejectAsync(() => UpdateInstaller.Apply(rollback, Plan(rollback), _ => throw new IOException("Simulated startup failure")), check, "a failed startup check triggers rollback");
            check(AppUpdates.Hash(Path.Combine(target, "mProx.exe")) == previous && File.ReadAllText(readme) == "previous documentation" &&
                !File.Exists(Path.Combine(target, "BUILD.json")), "rollback restores previous files and removes newly introduced package files");
            await RunCommand(Path.Combine(target, "mProx.exe"), "--start", "--data", data);
            var before = JsonSerializer.Deserialize<DaemonState>(await Supervisor.Send(store, "status"))!;
            var success = AppUpdates.CreateStage(target); Package(success); var successPlan = Plan(success);
            await UpdateInstaller.Launch(success, successPlan, CancellationToken.None);
            using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(90));
            while (!File.Exists(Path.Combine(success, "complete")))
            {
                if (File.Exists(Path.Combine(success, "result.txt")) && File.ReadAllText(Path.Combine(success, "result.txt")).StartsWith("Update failed"))
                    throw new Exception(File.ReadAllText(Path.Combine(success, "result.txt")));
                await Task.Delay(100, limit.Token);
            }
            var after = JsonSerializer.Deserialize<DaemonState>(await Supervisor.Send(store, "status"))!;
            check(after.Phase == "Ready" && after.CorePid != before.CorePid && after.DaemonPid != before.DaemonPid,
                "the copied installer replaces the app and restarts a running proxy with fresh daemon/core processes");
            check(File.ReadAllBytes(store.ConfigPath).SequenceEqual(config) && File.ReadAllBytes(Path.Combine(data, "connection.json")).SequenceEqual(connection) &&
                File.ReadAllText(Path.Combine(data, "auths", "keep.txt")) == "private fixture credential" && File.ReadAllText(Path.Combine(data, "history-fixture.txt")) == "history sentinel",
                "packaged updates preserve configuration, connection keys, credentials and history");
            check(File.ReadAllText(Path.Combine(target, "unrelated.txt")) == "keep portable file" && File.ReadAllText(Path.Combine(success, "backup", "README.md")) == "previous documentation",
                "updates preserve unrelated portable files and retain previous app files for recovery");
            await Supervisor.Send(store, "stop");
            using var daemon = Process.GetProcessById(after.DaemonPid); await daemon.WaitForExitAsync(limit.Token);
            var stoppedStage = AppUpdates.CreateStage(target); Package(stoppedStage);
            await UpdateInstaller.Apply(stoppedStage, Plan(stoppedStage));
            check(File.Exists(Path.Combine(stoppedStage, "complete")), "updating a stopped proxy leaves it stopped");
            completed = true;
            Console.WriteLine("Updater fixture diagnostics: " + root);
        }
        finally
        {
            try { await Supervisor.Send(store, "stop"); } catch (Exception) { }
            if (completed && Path.GetFullPath(root).StartsWith(Path.GetFullPath(Path.GetTempPath()) + "mProx updater ", StringComparison.OrdinalIgnoreCase))
                try { Directory.Delete(root, true); } catch (IOException) { }
        }
    }

    static byte[] Catalog(params (string Tag, bool Draft)[] releases) => JsonSerializer.SerializeToUtf8Bytes(releases.Select(r => new {
        tag_name = r.Tag, draft = r.Draft, prerelease = true,
        assets = new[] { "mProx-windows-x64.zip", "mProx-windows-arm64.zip", "SHA256SUMS.txt" }.Select(n => new {
            name = n, size = 100, digest = "sha256:" + new string('a', 64), browser_download_url = $"https://github.com/nkcbuilds/mProx/releases/download/{r.Tag}/{n}"
        }) }));

    static void Reject(Action action, Action<bool, string> check, string label)
    {
        try { action(); } catch (Exception e) when (e is IOException or InvalidDataException or ArgumentException) { check(true, label); return; }
        throw new Exception("FAIL: " + label);
    }
    static async Task RejectAsync(Func<Task> action, Action<bool, string> check, string label)
    {
        try { await action(); } catch (Exception e) when (e is IOException or InvalidDataException or OperationCanceledException or System.Net.Http.HttpRequestException) { check(true, label); return; }
        throw new Exception("FAIL: " + label);
    }
    static async Task RunCommand(string executable, params string[] args)
    {
        var start = new ProcessStartInfo(executable) { UseShellExecute = false, CreateNoWindow = true, WindowStyle = ProcessWindowStyle.Hidden };
        foreach (var arg in args) start.ArgumentList.Add(arg);
        using var child = Process.Start(start)!; using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(45));
        await child.WaitForExitAsync(limit.Token);
        if (child.ExitCode != 0) throw new Exception("Fixture app failed to start.");
    }
    sealed class Handler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> send) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) => send(request, cancellationToken);
    }
    sealed class InlineProgress(Action<long> report) : IProgress<long>
    {
        public void Report(long value) => report(value);
    }
}
