using System.IO.Compression;
using System.Net.Http;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Security.AccessControl;
using System.Text.Json;

namespace MProx;

internal sealed record ReleaseVersion(int Major, int Minor, int Patch, string Preview) : IComparable<ReleaseVersion>
{
    internal static ReleaseVersion Parse(string text)
    {
        var version = (text.StartsWith('v') ? text[1..] : text).Split('+')[0].Split('-', 2);
        var parts = version[0].Split('.');
        if (parts.Length != 3 || parts.Any(p => p.Length == 0 || p.Any(c => c is < '0' or > '9') || (p.Length > 1 && p[0] == '0')) ||
            !int.TryParse(parts[0], out var major) || !int.TryParse(parts[1], out var minor) || !int.TryParse(parts[2], out var patch))
            throw new InvalidDataException("Invalid release version.");
        var preview = version.Length == 2 ? version[1] : "";
        if (version.Length == 2 && (preview.Length == 0 || preview.Split('.').Any(p => p.Length == 0 ||
            p.Any(c => !char.IsAsciiLetterOrDigit(c) && c != '-') || (p.Length > 1 && p[0] == '0' && p.All(char.IsAsciiDigit)))))
            throw new InvalidDataException("Invalid preview version.");
        return new(major, minor, patch, preview);
    }

    public int CompareTo(ReleaseVersion? other)
    {
        if (other is null) return 1;
        foreach (var comparison in new[] { Major.CompareTo(other.Major), Minor.CompareTo(other.Minor), Patch.CompareTo(other.Patch) })
            if (comparison != 0) return comparison;
        if (Preview == other.Preview) return 0;
        if (Preview.Length == 0) return 1;
        if (other.Preview.Length == 0) return -1;
        var left = Preview.Split('.'); var right = other.Preview.Split('.');
        for (var i = 0; i < Math.Min(left.Length, right.Length); i++)
        {
            var numericLeft = left[i].All(char.IsAsciiDigit); var numericRight = right[i].All(char.IsAsciiDigit);
            var comparison = numericLeft && numericRight ? left[i].Length.CompareTo(right[i].Length) : 0;
            if (comparison == 0) comparison = numericLeft != numericRight ? (numericLeft ? -1 : 1) : string.CompareOrdinal(left[i], right[i]);
            if (comparison != 0) return comparison;
        }
        return left.Length.CompareTo(right.Length);
    }
}

internal sealed record UpdateRelease(string Tag, string Version, string Architecture, Uri Package, Uri Checksums, string Digest, long Size);

internal sealed class AppUpdates(HttpClient http)
{
    internal static readonly string[] PackageFiles = ["mProx.exe", "mprox-core.exe", "LICENSE", "compatibility.csv", "versions.json", "README.md", "VALIDATION.md", "CODE-COMPATIBILITY.md", "SHA256SUMS.txt", "BUILD.json"];
    internal static string CurrentVersion => typeof(AppUpdates).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion.Split('+')[0] ?? "0.0.0-dev";
    internal static string Architecture => RuntimeInformation.ProcessArchitecture switch { System.Runtime.InteropServices.Architecture.X64 => "x64", System.Runtime.InteropServices.Architecture.Arm64 => "arm64", _ => throw new PlatformNotSupportedException("Automatic updates support x64 and ARM64 Windows.") };
    const long MaxPackageBytes = 400L * 1024 * 1024;

    internal static HttpClient CreateClient()
    {
        var client = new HttpClient { Timeout = Timeout.InfiniteTimeSpan };
        client.DefaultRequestHeaders.UserAgent.ParseAdd("mProx/" + CurrentVersion);
        client.DefaultRequestHeaders.Accept.ParseAdd("application/vnd.github+json");
        return client;
    }

    internal async Task<UpdateRelease?> Check(CancellationToken cancellation)
    {
        using var response = await http.GetAsync("https://api.github.com/repos/nkcbuilds/mProx/releases?per_page=100", HttpCompletionOption.ResponseHeadersRead, cancellation);
        if ((int)response.StatusCode == 403 || (int)response.StatusCode == 429)
            throw new IOException("GitHub's update-check limit was reached. Try again later.");
        response.EnsureSuccessStatusCode();
        using var bytes = new MemoryStream();
        await CopyBounded(await response.Content.ReadAsStreamAsync(cancellation), bytes, 4 * 1024 * 1024, null, cancellation);
        return SelectRelease(bytes.ToArray(), CurrentVersion, Architecture);
    }

    internal static UpdateRelease? SelectRelease(byte[] json, string current, string architecture)
    {
        if (architecture is not ("x64" or "arm64")) throw new InvalidDataException("Unsupported update architecture.");
        using var releases = JsonDocument.Parse(json);
        var installed = ReleaseVersion.Parse(current);
        UpdateRelease? selected = null;
        foreach (var release in releases.RootElement.EnumerateArray())
        {
            if (release.GetProperty("draft").GetBoolean()) continue;
            var tag = release.GetProperty("tag_name").GetString() ?? "";
            ReleaseVersion version;
            try { version = ReleaseVersion.Parse(tag); } catch (InvalidDataException) { continue; }
            if (!tag.StartsWith('v') || tag.Contains('+') || version.CompareTo(installed) <= 0 ||
                (selected is not null && version.CompareTo(ReleaseVersion.Parse(selected.Tag)) <= 0)) continue;
            var assets = release.GetProperty("assets").EnumerateArray().ToArray();
            var package = assets.Where(a => a.GetProperty("name").GetString() == $"mProx-windows-{architecture}.zip").ToArray();
            var sums = assets.Where(a => a.GetProperty("name").GetString() == "SHA256SUMS.txt").ToArray();
            if (package.Length != 1 || sums.Length != 1) continue;
            var size = package[0].GetProperty("size").GetInt64();
            if (size <= 0 || size > MaxPackageBytes) continue;
            var digest = package[0].TryGetProperty("digest", out var value) ? value.GetString() ?? "" : "";
            if (!digest.StartsWith("sha256:", StringComparison.Ordinal) || !IsHash(digest[7..])) continue;
            var packageUrl = AssetUrl(package[0], tag, $"mProx-windows-{architecture}.zip");
            var sumsUrl = AssetUrl(sums[0], tag, "SHA256SUMS.txt");
            selected = new(tag, tag[1..], architecture, packageUrl, sumsUrl, digest[7..], size);
        }
        return selected;
    }

    static Uri AssetUrl(JsonElement asset, string tag, string name)
    {
        var expected = $"https://github.com/nkcbuilds/mProx/releases/download/{tag}/{name}";
        if (asset.GetProperty("browser_download_url").GetString() != expected)
            throw new InvalidDataException("The release contains an unexpected download address.");
        return new Uri(expected);
    }

    internal async Task<UpdatePlan> Download(UpdateRelease release, string target, string dataRoot, IProgress<long>? progress, CancellationToken cancellation)
    {
        var stage = CreateStage(target);
        try
        {
            var checksums = Path.Combine(stage, "release-checksums.txt");
            await DownloadFile(release.Checksums, checksums, 64 * 1024, null, cancellation);
            var hashes = ReadHashes(File.ReadAllText(checksums));
            if (!hashes.TryGetValue($"mProx-windows-{release.Architecture}.zip", out var hash) || !hash.Equals(release.Digest, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("The release checksums do not match GitHub's package digest.");
            var zip = Path.Combine(stage, "package.zip");
            await DownloadFile(release.Package, zip, release.Size, progress, cancellation);
            if (new FileInfo(zip).Length != release.Size || !Hash(zip).Equals(hash, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("The update download failed checksum verification.");
            var plan = new UpdatePlan(Path.GetFullPath(target), dataRoot, release.Version, release.Architecture, hash,
                Environment.ProcessId, System.Diagnostics.Process.GetCurrentProcess().StartTime.ToUniversalTime().Ticks, true);
            await Task.Run(() => VerifyPackage(stage, plan), cancellation);
            return plan;
        }
        catch { Directory.Delete(stage, true); throw; }
        finally { CurrentStage = stage; }
    }

    internal string? CurrentStage { get; private set; }

    async Task DownloadFile(Uri uri, string file, long limit, IProgress<long>? progress, CancellationToken cancellation)
    {
        using var response = await http.GetAsync(uri, HttpCompletionOption.ResponseHeadersRead, cancellation);
        response.EnsureSuccessStatusCode();
        if (response.RequestMessage?.RequestUri is not { Scheme: "https" } final || final.Host is not ("github.com" or "release-assets.githubusercontent.com" or "objects.githubusercontent.com"))
            throw new InvalidDataException("The update redirected to an unexpected host.");
        if (response.Content.Headers.ContentLength > limit) throw new InvalidDataException("The update download is too large.");
        await using var output = new FileStream(file, FileMode.CreateNew, FileAccess.Write, FileShare.None, 81920, true);
        await CopyBounded(await response.Content.ReadAsStreamAsync(cancellation), output, limit, progress, cancellation);
    }

    static async Task CopyBounded(Stream input, Stream output, long limit, IProgress<long>? progress, CancellationToken cancellation)
    {
        using (input)
        {
            var buffer = new byte[81920]; long total = 0; long reported = 0;
            int count;
            while ((count = await input.ReadAsync(buffer, cancellation)) != 0)
            {
                total += count;
                if (total > limit) throw new InvalidDataException("The update download is too large.");
                await output.WriteAsync(buffer.AsMemory(0, count), cancellation);
                if (total - reported >= 1024 * 1024) { progress?.Report(total); reported = total; }
            }
            progress?.Report(total);
        }
    }

    internal static string CreateStage(string target)
    {
        var root = Path.GetFullPath(target);
        var stage = Path.Combine(root, ".mprox-update-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(stage);
        var security = new System.Security.AccessControl.DirectorySecurity();
        security.SetAccessRuleProtection(true, false);
        foreach (var sid in new[] { System.Security.Principal.WindowsIdentity.GetCurrent().User!,
            new System.Security.Principal.SecurityIdentifier(System.Security.Principal.WellKnownSidType.LocalSystemSid, null),
            new System.Security.Principal.SecurityIdentifier(System.Security.Principal.WellKnownSidType.BuiltinAdministratorsSid, null) })
            security.AddAccessRule(new System.Security.AccessControl.FileSystemAccessRule(sid, System.Security.AccessControl.FileSystemRights.FullControl,
                System.Security.AccessControl.InheritanceFlags.ContainerInherit | System.Security.AccessControl.InheritanceFlags.ObjectInherit,
                System.Security.AccessControl.PropagationFlags.None, System.Security.AccessControl.AccessControlType.Allow));
        new DirectoryInfo(stage).SetAccessControl(security);
        File.SetAttributes(stage, File.GetAttributes(stage) | FileAttributes.Hidden);
        return stage;
    }

    internal static void VerifyPackage(string stage, UpdatePlan plan)
    {
        var zipPath = Path.Combine(stage, "package.zip");
        if (!IsHash(plan.PackageHash) || !Hash(zipPath).Equals(plan.PackageHash, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("The update package checksum changed.");
        using var zip = ZipFile.OpenRead(zipPath);
        if (zip.Entries.Count != PackageFiles.Length || !zip.Entries.Select(e => e.FullName).Order().SequenceEqual(PackageFiles.Order()) ||
            zip.Entries.Sum(e => e.Length) > 600L * 1024 * 1024 || zip.Entries.Any(e => (e.ExternalAttributes >> 16 & 0xf000) == 0xa000))
            throw new InvalidDataException("The update package contains unexpected files.");
        var files = Path.Combine(stage, "files"); Directory.CreateDirectory(files);
        foreach (var name in PackageFiles)
            zip.GetEntry(name)!.ExtractToFile(Path.Combine(files, name), true);
        using var build = JsonDocument.Parse(File.ReadAllBytes(Path.Combine(files, "BUILD.json")));
        var metadata = build.RootElement;
        if (metadata.GetProperty("version").GetString() != plan.Version || metadata.GetProperty("sourceDirty").GetBoolean() ||
            metadata.GetProperty("runtime").GetString() != $"win-{plan.Architecture}; self-contained .NET 9" ||
            metadata.GetProperty("sourceCommit").GetString() is not { Length: 40 } revision || revision.Any(c => !char.IsAsciiHexDigit(c)))
            throw new InvalidDataException("The update build provenance does not match the selected release.");
        var hashes = ReadHashes(File.ReadAllText(Path.Combine(files, "SHA256SUMS.txt")));
        if (hashes.Count != 2) throw new InvalidDataException("Invalid executable checksums.");
        foreach (var name in new[] { "mProx.exe", "mprox-core.exe" })
        {
            var path = Path.Combine(files, name);
            if (!hashes.TryGetValue(name, out var hash) || !Hash(path).Equals(hash, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("The update executable checksum is invalid.");
            using var binary = new BinaryReader(File.OpenRead(path));
            if (binary.ReadUInt16() != 0x5a4d) throw new InvalidDataException("Invalid Windows executable.");
            binary.BaseStream.Position = 0x3c; var offset = binary.ReadInt32();
            if (offset < 64 || offset > binary.BaseStream.Length - 6) throw new InvalidDataException("Invalid Windows executable header.");
            binary.BaseStream.Position = offset;
            if (binary.ReadUInt32() != 0x4550 || binary.ReadUInt16() != (plan.Architecture switch { "x64" => 0x8664, "arm64" => 0xaa64, _ => 0 }))
                throw new InvalidDataException("The update executable targets a different architecture.");
        }
        if (System.Diagnostics.FileVersionInfo.GetVersionInfo(Path.Combine(files, "mProx.exe")).ProductVersion?.Split('+')[0] != plan.Version)
            throw new InvalidDataException("The desktop executable version does not match the release.");
    }

    internal static Dictionary<string, string> ReadHashes(string text)
    {
        var hashes = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var line in text.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            if (line.Length < 67 || !IsHash(line[..64]) || line[64] != ' ' || line[65] is not (' ' or '*') ||
                !hashes.TryAdd(line[66..], line[..64])) throw new InvalidDataException("Invalid or duplicated checksum entry.");
        }
        return hashes;
    }

    internal static bool IsHash(string value) => value.Length == 64 && value.All(char.IsAsciiHexDigit);
    internal static string Hash(string path) { using var input = File.OpenRead(path); return Convert.ToHexString(SHA256.HashData(input)).ToLowerInvariant(); }
}
