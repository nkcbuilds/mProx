using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace MProx;

// Credential names and emails stay in memory. The chart journal stores only hashed identities.
internal sealed record AccountInfo(string Id, string Name, string Email, string Provider, string Index,
    string AccountId, string Plan, bool Disabled, string Status, bool Verified)
{
    internal static List<AccountInfo> ReadAll(JsonElement root)
    {
        if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("files", out var files) || files.ValueKind != JsonValueKind.Array)
            throw new InvalidDataException("Proxy returned an invalid credential list.");
        return files.EnumerateArray().Where(e => e.ValueKind == JsonValueKind.Object).Select(Read).ToList();
    }
    internal static AccountInfo Read(JsonElement entry)
    {
        var claims = entry.TryGetProperty("id_token", out var token) && token.ValueKind == JsonValueKind.Object ? token : default;
        var name = Api.Text(entry, "name");
        var email = Api.Text(entry, "email");
        var provider = Api.Text(entry, "provider");
        if (provider.Length == 0) provider = Api.Text(entry, "type");
        provider = provider.Trim().ToLowerInvariant();
        var accountId = Api.Text(claims, "chatgpt_account_id");
        var identity = provider + "|" + (accountId.Length > 0 ? accountId + "|" + email : name);
        var id = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(identity)))[..24];
        var disabled = Api.Flag(entry, "disabled");
        var plan = provider == "claude" ? Api.Text(entry, "rate_limit_tier") switch {
            "default_claude_max_5x" => "Max 5x", "default_claude_max_20x" => "Max 20x",
            _ => Api.Text(entry, "organization_type") switch {
                "claude_pro" => "Pro", "claude_max" => "Max", "claude_team" => "Team", "claude_enterprise" => "Enterprise", _ => "" }
        } : Api.Text(claims, "plan_type");
        return new(id, name, email, provider, Api.Text(entry, "auth_index"), accountId,
            plan, disabled,
            disabled ? "Disabled" : Api.Flag(entry, "requires_sign_in") ? "Sign in required" : Api.Text(entry, "status"),
            Api.Flag(entry, "inference_verified"));
    }
    internal string Display(bool showEmail, int index) => showEmail ? (Email.Length > 0 ? Email : Name) : $"{QuotaMath.ProviderName(Provider)} account {index + 1:00}";
}

internal sealed record QuotaWindow(string Kind, double Used, long ResetAt, long DurationSeconds);
internal sealed record QuotaReading(string Id, string Provider, string Plan, string Status, List<QuotaWindow> Windows);
internal sealed record QuotaSample(DateTimeOffset At, string Id, string Kind, double Used, long ResetAt);
internal sealed record QuotaJournal(DateTimeOffset UpdatedAt, List<QuotaReading> Accounts, List<QuotaSample> Samples)
{
    internal static QuotaJournal Empty => new(default, [], []);
    internal static string PathFor(Store store) => Path.Combine(store.Root, "quota-history.json");
    internal static QuotaJournal Load(Store store)
    {
        try
        {
            var path = PathFor(store);
            if (new FileInfo(path).Length > 64 * 1024 * 1024) return Empty;
            var data = JsonSerializer.Deserialize<QuotaJournal>(File.ReadAllText(path));
            if (data?.Accounts is null || data.Samples is null || data.Samples.Count > 100000 ||
                data.Accounts.Any(a => a is null || a.Windows is null || a.Windows.Any(w => w is null || !Valid(w.Used, w.ResetAt))) ||
                data.Samples.Any(s => s is null || s.Id is null || !Valid(s.Used, s.ResetAt))) return Empty;
            return data;
        }
        catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException) { return Empty; }
    }
    static bool Valid(double used, long reset) => double.IsFinite(used) && used is >= 0 and <= 100 && reset is >= 0 and <= 253402300799;
}

// One collector owns the journal, in the daemon rather than the manager window.
internal sealed class QuotaCollector(Store store) : IDisposable
{
    readonly SemaphoreSlim wake = new(0, 1);
    internal void RequestRefresh() { try { wake.Release(); } catch (SemaphoreFullException) { } }
    internal async Task Run(CancellationToken stop)
    {
        while (!stop.IsCancellationRequested)
        {
            try { await Collect(stop); }
            catch (Exception e) when (e is HttpRequestException or IOException or JsonException or OperationCanceledException or UnauthorizedAccessException or InvalidOperationException) { }
            try { await wake.WaitAsync(TimeSpan.FromMinutes(5), stop); }
            catch (OperationCanceledException) { break; }
        }
    }

    internal async Task Collect(CancellationToken stop)
    {
        using var api = new Api(store, stop);
        using var credentials = await api.Get("/credentials");
        var accounts = AccountInfo.ReadAll(credentials.RootElement);
        var readings = new List<QuotaReading>();
        // Timestamp the completed batch together so partial pools are never summed as full pools.
        foreach (var account in accounts.Where(a => !a.Disabled && a.Provider is "codex" or "claude").DistinctBy(a => a.Id))
        {
            stop.ThrowIfCancellationRequested();
            try
            {
                var headers = new Dictionary<string, string> { ["Authorization"] = "Bearer $TOKEN$", ["User-Agent"] = "codex_cli_rs" };
                if (account.Provider == "claude") { headers["anthropic-beta"] = "oauth-2025-04-20"; headers["User-Agent"] = "mProx"; }
                else if (account.AccountId.Length > 0) headers["Chatgpt-Account-Id"] = account.AccountId;
                using var response = await api.Post("/requests/api-call", new { auth_index = account.Index, method = "GET",
                    url = account.Provider == "claude" ? "https://api.anthropic.com/api/oauth/usage" : "https://chatgpt.com/backend-api/wham/usage", header = headers });
                if (Api.Text(response.RootElement, "status_code") != "200")
                {
                    readings.Add(new(account.Id, account.Provider, account.Plan, "Usage unavailable", []));
                    continue;
                }
                using var usage = JsonDocument.Parse(Api.Text(response.RootElement, "body"));
                var windows = account.Provider == "claude" ? ParseClaudeWindows(usage.RootElement) : ParseWindows(usage.RootElement);
                readings.Add(new(account.Id, account.Provider, account.Provider == "claude" ? account.Plan : Api.Text(usage.RootElement, "plan_type"),
                    windows.Count == 0 ? "Limits not reported" : "Loaded", windows));
            }
            catch (Exception e) when (e is HttpRequestException or JsonException or InvalidOperationException or TaskCanceledException)
            {
                stop.ThrowIfCancellationRequested();
                readings.Add(new(account.Id, account.Provider, account.Plan, "Usage unavailable", []));
            }
        }
        var now = DateTimeOffset.UtcNow;
        var journal = QuotaJournal.Load(store);
        var samples = journal.Samples.Where(s => s.At >= now.AddDays(-30)).ToList();
        samples.AddRange(readings.SelectMany(a => a.Windows.Select(w => new QuotaSample(now, a.Id, w.Kind, w.Used, w.ResetAt))));
        // A manual refresh cannot make retention unbounded.
        if (samples.Count > 100000) samples = samples.TakeLast(100000).ToList();
        Store.WriteAtomic(QuotaJournal.PathFor(store), JsonSerializer.Serialize(new QuotaJournal(now, readings, samples)));
    }

    internal static List<QuotaWindow> ParseWindows(JsonElement usage)
    {
        var result = new List<QuotaWindow>();
        if (!usage.TryGetProperty("rate_limit", out var limits) || limits.ValueKind != JsonValueKind.Object) return result;
        foreach (var (key, kind) in new[] { ("primary_window", "Session"), ("secondary_window", "Weekly") })
        {
            if (!limits.TryGetProperty(key, out var window) || window.ValueKind != JsonValueKind.Object ||
                !window.TryGetProperty("used_percent", out var used) || !used.TryGetDouble(out var percent) || !double.IsFinite(percent) || percent < 0 || percent > 100) continue;
            var reset = window.TryGetProperty("reset_at", out var resetValue) && resetValue.TryGetInt64(out var r) ? r : 0;
            var duration = window.TryGetProperty("limit_window_seconds", out var durationValue) && durationValue.TryGetInt64(out var d) ? d : 0;
            if (reset < 0 || reset > 253402300799) reset = 0;
            result.Add(new(kind, percent, reset, duration));
        }
        return result;
    }
    internal static List<QuotaWindow> ParseClaudeWindows(JsonElement usage)
    {
        var result = new List<QuotaWindow>();
        if (usage.ValueKind != JsonValueKind.Object) return result;
        foreach (var (key, kind, duration) in new[] { ("five_hour", "Session", 18000L), ("seven_day", "Weekly", 604800L) })
        {
            if (!usage.TryGetProperty(key, out var window) || window.ValueKind != JsonValueKind.Object ||
                !window.TryGetProperty("utilization", out var used) || used.ValueKind != JsonValueKind.Number ||
                !used.TryGetDouble(out var percent) || !double.IsFinite(percent) || percent < 0 || percent > 100) continue;
            var reset = DateTimeOffset.TryParse(Api.Text(window, "resets_at"), System.Globalization.CultureInfo.InvariantCulture,
                System.Globalization.DateTimeStyles.AssumeUniversal, out var at) ? Math.Max(0, at.ToUnixTimeSeconds()) : 0;
            result.Add(new(kind, percent, reset, duration));
        }
        return result;
    }
    public void Dispose() => wake.Dispose();
}

internal sealed record PoolPoint(DateTimeOffset At, double Remaining, double? DrainPerHour = null);
internal sealed record PoolView(string Kind, int Total, int Loaded, double Remaining, bool Fresh,
    List<PoolPoint> History, double? BurnPerHour, DateTimeOffset? NextReset, List<(QuotaWindow Window, double? Burn)> Windows)
{
    // Per-account remaining history, keyed by hashed identity; only complete pool batches are included.
    internal Dictionary<string, List<PoolPoint>> Series { get; init; } = [];
    internal Dictionary<string, (QuotaWindow Window, double? Burn)> AccountWindows { get; init; } = [];
}

internal static class QuotaMath
{
    internal static string ProviderName(string provider) => provider switch {
        "codex" => "Codex", "claude" => "Claude", "antigravity" => "Antigravity", "gemini" => "Gemini", "" => "Other", _ => provider };

    internal static PoolView Pool(QuotaJournal journal, IEnumerable<AccountInfo> accounts, string kind, DateTimeOffset now, int burnHours)
    {
        var active = accounts.Where(a => !a.Disabled && a.Provider is "codex" or "claude").Select(a => a.Id).ToHashSet();
        var current = journal.Accounts.Where(a => active.Contains(a.Id)).SelectMany(a => a.Windows.Where(w => w.Kind == kind)
            .Select(w => (a.Id, Window: w))).GroupBy(a => a.Id).Select(g => g.Last()).ToList();
        var fresh = journal.UpdatedAt > now.AddMinutes(-15) && journal.UpdatedAt <= now.AddMinutes(1) &&
            current.Count == active.Count && active.Count > 0 && current.All(w => w.Window.ResetAt > now.ToUnixTimeSeconds());
        var relevant = journal.Samples.Where(s => s.Kind == kind && active.Contains(s.Id)).ToList();
        var batches = relevant.GroupBy(s => s.At)
            .OrderBy(g => g.Key).Where(g => active.Count > 0 && g.Select(s => s.Id).Distinct().Count() == active.Count)
            .Select(g => (At: g.Key, Samples: g.GroupBy(s => s.Id).ToDictionary(a => a.Key, a => a.Last()))).ToList();
        var history = new List<PoolPoint>();
        for (var i = 0; i < batches.Count; i++)
        {
            var batch = batches[i]; double? drain = null;
            if (i > 0)
            {
                var previous = batches[i - 1]; var hours = (batch.At - previous.At).TotalHours;
                if (hours > 0 && hours <= .25 && batch.Samples.All(pair =>
                    pair.Value.ResetAt == previous.Samples[pair.Key].ResetAt && pair.Value.Used >= previous.Samples[pair.Key].Used))
                    drain = batch.Samples.Sum(pair => pair.Value.Used - previous.Samples[pair.Key].Used) / hours;
            }
            history.Add(new(batch.At, batch.Samples.Values.Sum(s => 100 - s.Used), drain));
        }
        var series = active.ToDictionary(id => id, _ => new List<PoolPoint>());
        foreach (var batch in batches)
            foreach (var (id, sample) in batch.Samples) series[id].Add(new PoolPoint(batch.At, 100 - sample.Used));
        var since = now.AddHours(-burnHours);
        var recent = relevant.Where(s => s.At >= since).ToLookup(s => s.Id);
        var windows = current.Select(a => (a.Window, Burn(recent[a.Id]))).ToList();
        double? burn = fresh && windows.All(w => w.Item2.HasValue) ? windows.Sum(w => w.Item2!.Value) : null;
        var resets = current.Where(w => w.Window.ResetAt > now.ToUnixTimeSeconds()).Select(w => DateTimeOffset.FromUnixTimeSeconds(w.Window.ResetAt)).ToList();
        return new(kind, active.Count, current.Count, current.Sum(a => 100 - a.Window.Used), fresh,
            history, burn, resets.Count > 0 ? resets.Min() : null, windows) {
                Series = series, AccountWindows = current.Select((a, index) => (a.Id, Value: windows[index])).ToDictionary(a => a.Id, a => a.Value) };
    }

    internal static double? Burn(IEnumerable<QuotaSample> source)
    {
        var samples = source.GroupBy(s => s.At).Select(g => g.Last()).OrderBy(s => s.At).ToArray();
        double used = 0, hours = 0;
        for (var i = 1; i < samples.Length; i++)
        {
            var a = samples[i - 1]; var b = samples[i];
            var duration = (b.At - a.At).TotalHours;
            // Missing observations and reset boundaries are not evidence of consumption.
            if (a.ResetAt != b.ResetAt || b.Used < a.Used || duration <= 0 || duration > .25) continue;
            used += b.Used - a.Used; hours += duration;
        }
        return hours >= 1d / 30 ? used / hours : null;
    }

    internal static double Project(PoolView pool, DateTimeOffset from, DateTimeOffset at, double usage = 1)
        => pool.Windows.Sum(item => ProjectWindow(item.Window, item.Burn, from, at, usage));

    // Before the reported reset the window drains from its reported usage. Later resets repeat at the
    // reported window length, assuming usage continues at the selected rate. Without a reported length
    // only the next reset is applied.
    internal static double ProjectWindow(QuotaWindow w, double? burn, DateTimeOffset from, DateTimeOffset at, double usage = 1)
    {
        if (burn is null) return double.NaN;
        var rate = burn.Value * usage;
        var reset = w.ResetAt > 0 ? DateTimeOffset.FromUnixTimeSeconds(w.ResetAt) : DateTimeOffset.MaxValue;
        if (at < reset) return Math.Max(0, 100 - w.Used - rate * (at - from).TotalHours);
        var last = reset;
        if (w.DurationSeconds > 0)
            last = reset.AddSeconds(Math.Floor((at - reset).TotalSeconds / w.DurationSeconds) * w.DurationSeconds);
        return Math.Max(0, 100 - rate * (at - last).TotalHours);
    }

    internal static IEnumerable<DateTimeOffset> Resets(QuotaWindow w, DateTimeOffset after, DateTimeOffset until)
    {
        if (w.ResetAt <= 0) yield break;
        var at = DateTimeOffset.FromUnixTimeSeconds(w.ResetAt);
        while (at <= until)
        {
            if (at > after) yield return at;
            if (w.DurationSeconds <= 0 || w.DurationSeconds > (DateTimeOffset.MaxValue - at).TotalSeconds) yield break;
            at = at.AddSeconds(w.DurationSeconds);
        }
    }

    // Quota returned to the pool at each reset time, from the projection just before it.
    internal static List<(DateTimeOffset At, double Gain)> ResetGains(PoolView pool, DateTimeOffset from, DateTimeOffset until, double usage = 1) =>
        pool.Windows.SelectMany(item => Resets(item.Window, from, until).Select(at => (At: at,
                Gain: 100 - ProjectWindow(item.Window, item.Burn, from, at.AddMilliseconds(-1), usage))))
            .GroupBy(r => r.At).Select(g => (g.Key, g.Sum(r => r.Gain))).Where(r => double.IsFinite(r.Item2)).OrderBy(r => r.Key).ToList();

    // First moment the whole pool reaches zero, scanned at a resolution fine enough for chart labels.
    internal static DateTimeOffset? PoolEmpty(PoolView pool, DateTimeOffset from, DateTimeOffset until, double usage = 1)
    {
        if (pool.Total == 0 || pool.BurnPerHour is not > 0 || usage <= 0) return null;
        var step = TimeSpan.FromTicks(Math.Max(TimeSpan.FromMinutes(1).Ticks, (until - from).Ticks / 4000));
        for (var at = from; at <= until; at += step)
            if (Project(pool, from, at, usage) <= .05) return at;
        return null;
    }

    // Earliest moment any single account in the pool reaches zero.
    internal static DateTimeOffset? FirstEmpty(PoolView pool, DateTimeOffset from, DateTimeOffset until, double usage = 1)
    {
        DateTimeOffset? first = null;
        foreach (var (w, burn) in pool.Windows)
        {
            if (burn is not > 0 || usage <= 0) continue;
            var rate = burn.Value * usage;
            if (100 / rate > 24 * 400) continue; // effectively never within any chart range
            var reset = w.ResetAt > 0 ? DateTimeOffset.FromUnixTimeSeconds(w.ResetAt) : DateTimeOffset.MaxValue;
            var empty = from.AddHours((100 - w.Used) / rate);
            if (empty >= reset)
            {
                // After a reset, a full window lasts 100 / rate hours; it empties only if that is shorter than the window.
                var full = TimeSpan.FromHours(100 / rate);
                empty = w.DurationSeconds <= 0 || full.TotalSeconds < w.DurationSeconds ? reset + full : DateTimeOffset.MaxValue;
            }
            if (empty <= until && (first is null || empty < first)) first = empty;
        }
        return first;
    }
}
