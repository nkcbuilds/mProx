using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using MProx;

namespace MProx.UiTests;

internal static class Program
{
    static int passed;
    static void Check(bool value, string description)
    {
        if (!value) throw new Exception("FAIL: " + description);
        Console.WriteLine("PASS: " + description); passed++;
    }
    [STAThread]
    static int Main(string[] args)
    {
        Application.SetHighDpiMode(HighDpiMode.PerMonitorV2);
        Application.EnableVisualStyles(); Application.SetCompatibleTextRenderingDefault(false);
        var root = Path.Combine(Path.GetTempPath(), "mProx-ui-" + Guid.NewGuid().ToString("N"));
        var output = Path.GetFullPath(args.FirstOrDefault() ?? "dist/ui-evidence"); Directory.CreateDirectory(output);
        var store = new Store(root); store.Ensure(8317);
        try
        {
            var profile = File.ReadAllText(store.ConfigPath);
            Check(profile.Contains("session-affinity-subagents: true") && profile.Contains("request-retry: 1") &&
                profile.Contains("max-retry-credentials: 5") && profile.Contains("max-retry-interval: 0") &&
                !profile.Contains("session-affinity-subagent-max-per-auth:"),
                "new installs retain the original routing and retry defaults without a child-agent cap");
            store.Ensure(8317);
            Check(File.ReadAllText(store.ConfigPath) == profile, "repeated startup leaves the original configuration unchanged");
            var customConfig = Encoding.UTF8.GetBytes(profile.Replace("session-affinity-subagents: true", "session-affinity-subagents: false")
                .Replace("request-retry: 1", "request-retry: 0").Replace("max-retry-credentials: 5", "max-retry-credentials: 2")
                .Replace("max-retry-interval: 0", "max-retry-interval: 45"));
            File.WriteAllBytes(store.ConfigPath, customConfig);
            store.Ensure(8318);
            Check(File.ReadAllBytes(store.ConfigPath).SequenceEqual(customConfig) && store.Connection.Port == 8317,
                "startup preserves existing custom configuration byte-for-byte and retains its connection port");
            File.WriteAllText(store.ConfigPath, profile);
            var now = DateTimeOffset.UtcNow;
            var reset = now.AddHours(3).ToUnixTimeSeconds();
            var weeklyReset = now.AddDays(2).ToUnixTimeSeconds();
            var accounts = Enumerable.Range(0, 5).Select(i => new AccountInfo("fixture-" + i, "fixture-" + i + ".json", $"sample-{i}@example.invalid", "codex", i.ToString(), "fake-account-" + i, "business", false, "Ready", true)).ToList();
            var samples = new List<QuotaSample>();
            foreach (var account in accounts)
                for (var minute = -1080; minute <= 0; minute += 5)
                {
                    samples.Add(new(now.AddMinutes(minute), account.Id, "Session", Math.Clamp(18 + minute * .011, 0, 100), reset));
                    samples.Add(new(now.AddMinutes(minute), account.Id, "Weekly", Math.Clamp(42 + minute * .007, 0, 100), weeklyReset));
                }
            var journal = new QuotaJournal(now, accounts.Select(a => new QuotaReading(a.Id, "codex", "business", "Loaded", [new("Session", 18, reset, 18000), new("Weekly", 42, weeklyReset, 604800)])).ToList(), samples);
            var pool = QuotaMath.Pool(journal, accounts, "Session", now, 3);
            Check(pool.Total == 5 && pool.Loaded == 5 && Math.Abs(pool.Remaining - 410) < .001 && pool.Fresh, "five-account totals use reported percentage points");
            Check(pool.BurnPerHour is > 3.29 and < 3.31, "burn derives from elapsed time and per-account observations");
            var reordered = journal with { Accounts = journal.Accounts.Select((a, i) => i == 0 ? a with { Windows = [new("Session", 9, reset, 18000)] } : a).Reverse().ToList() };
            var reorderedPool = QuotaMath.Pool(reordered, accounts, "Session", now, 3);
            Check(reorderedPool.AccountWindows[accounts[0].Id].Window.Used == 9 && reorderedPool.Windows[0].Window.Used == 18, "per-account projections retain identity when credential ordering changes");
            var duplicate = accounts[0] with { Name = "same-account-alias.json", Index = "alias" };
            var duplicateJournal = journal with { Accounts = journal.Accounts.Append(journal.Accounts[0] with { Windows = [new("Session", 73, reset, 18000)] }).ToList() };
            var duplicatePool = QuotaMath.Pool(duplicateJournal, accounts.Append(duplicate), "Session", now, 3);
            Check(duplicatePool.Total == 5 && duplicatePool.Loaded == 5 && duplicatePool.Remaining == 355 && duplicatePool.AccountWindows[duplicate.Id].Window.Used == 73, "duplicate credentials share one account quota and cannot crash a fresh pool");
            Check(QuotaMath.Pool(duplicateJournal, accounts.Append(duplicate), "Session", now.AddMinutes(16), 3).Loaded == 5, "persisted duplicate readings remain safe after becoming stale");
            Check(QuotaMath.Burn([new(now.AddMinutes(-5), "x", "Session", 10, reset), new(now.AddMinutes(-5), "x", "Session", 20, reset), new(now, "x", "Session", 30, reset)]) == 120, "duplicate historical timestamps use the same last-reading policy as charts");
            using (var aging = new QuotaCard { Pool = pool, ObservedAt = now, Now = now })
            {
                Check(aging.CanForecast, "fresh chart permits a forecast");
                aging.Now = now.AddMinutes(16);
                Check(!aging.Fresh && !aging.CanForecast, "an unchanged chart expires its forecast when observations become stale");
                aging.Now = now.AddHours(4);
                Check(!aging.CanForecast, "an unchanged chart cannot forecast past a reported reset");
            }
            Check(QuotaMath.Resets(new("Session", 1, reset, long.MaxValue), now, now.AddDays(1)).Count() == 1, "invalid reset durations cannot overflow chart timestamps");
            Check(QuotaMath.Pool(journal, accounts.Select(a => a.Id == "fixture-0" ? a with { Disabled = true } : a), "Session", now, 3).Total == 4, "disabled accounts are excluded from the pool");
            var missing = journal with { Accounts = journal.Accounts.Skip(1).ToList() };
            Check(!QuotaMath.Pool(missing, accounts, "Session", now, 3).Fresh, "partial quota coverage cannot produce a forecast");
            Check(!QuotaMath.Pool(journal, accounts, "Session", now.AddMinutes(16), 3).Fresh, "stale readings cannot produce a forecast");
            Check(!QuotaMath.Pool(journal, accounts, "Session", now.AddHours(4), 3).Fresh, "passed resets invalidate old remaining quotas");
            Check(QuotaMath.Burn([new(now.AddMinutes(-5), "x", "Session", 90, reset), new(now, "x", "Session", 2, reset + 18000)]) is null, "reset jumps are not counted as negative consumption");
            var resetJournal = journal with { Samples = [new(now.AddMinutes(-5), accounts[0].Id, "Session", 90, reset), new(now, accounts[0].Id, "Session", 2, reset + 18000)] };
            Check(QuotaMath.Pool(resetJournal, accounts.Take(1), "Session", now, 3).History.Last().DrainPerHour is null,
                "drain bars exclude per-account reset transitions");
            Check(QuotaMath.Burn([new(now.AddHours(-1), "x", "Session", 20, reset), new(now, "x", "Session", 25, reset)]) is null, "missing collection intervals do not invent a burn rate");
            Check(QuotaMath.Burn([new(now, "x", "Session", 20, reset)]) is null, "a single observation never produces a forecast");
            Check(QuotaMath.Project(pool, now, now.AddHours(1)) < pool.Remaining && QuotaMath.Project(pool, now, now.AddHours(3)) > 499, "forecast drains and applies the next reported reset");
            Check(QuotaMath.Project(pool, now, now.AddHours(7.9)) < 490 && QuotaMath.Project(pool, now, now.AddHours(8)) > 499, "projection repeats each reported window length");
            Check(QuotaMath.Project(pool, now, now.AddHours(2), 2) < QuotaMath.Project(pool, now, now.AddHours(2)), "future usage multiplier changes the projection");
            var weekly = QuotaMath.Pool(journal, accounts, "Weekly", now, 3);
            Check(QuotaMath.FirstEmpty(weekly, now, now.AddDays(14), 100) is { } firstEmpty && Math.Abs((firstEmpty - now).TotalHours - 58 / 42.0) < .02 &&
                QuotaMath.PoolEmpty(weekly, now, now.AddDays(14), 100) is { } poolEmpty && Math.Abs((poolEmpty - now).TotalHours - 58 / 42.0) < .1,
                "first-account and pool empty times follow burn and remaining quota");
            Check(QuotaMath.PoolEmpty(pool, now, now.AddDays(14)) is null && QuotaMath.ResetGains(pool, now, now.AddHours(4)).Single().Gain is > 95 and < 105,
                "resets report the quota they return without inventing exhaustion");
            var changedPool = QuotaMath.Pool(journal, accounts.Append(accounts[0] with { Id = "new-account" }), "Session", now, 3);
            Check(changedPool.History.Count == 0 && !changedPool.Fresh, "new pool membership cannot reuse an incomplete historical total");
            using (var payload = JsonDocument.Parse("""{"rate_limit":{"primary_window":{"used_percent":101},"secondary_window":{"used_percent":34,"reset_at":999999999999999}}}"""))
            {
                var parsed = QuotaCollector.ParseWindows(payload.RootElement);
                Check(parsed.Count == 1 && parsed[0].Kind == "Weekly" && parsed[0].ResetAt == 0, "invalid percentages and reset timestamps are handled safely");
            }
            Task.Run(() => CollectorFixture(root, now)).GetAwaiter().GetResult();
            ProviderChecks(store);
            LoginFixture(root);

            using var form = new MainForm(store, captureMode: true);
            form.StartPosition = FormStartPosition.Manual; form.Location = new Point(-32000, -32000); form.ShowInTaskbar = false;
            form.LoadPreview(accounts, journal); form.Show(); Application.DoEvents();
            StatusChecks(form);
            Capture(form, Path.Combine(output, "quota-five-accounts.png"));
            Check(All(form).OfType<QuotaCard>().Count() == 2, "quota view renders session and weekly cards");
            Check(All(form).OfType<PixelLogo>().Count() == 1 && All(form).OfType<Label>().Any(l => l.Text == "mProx") && form.Text == "mProx", "mProx brand and pixel logo render");
            Check(All(form).OfType<ActionButton>().Any(b => b.Text == "All" && b.Badge == "5") && All(form).OfType<ActionButton>().Any(b => b.Text == "Codex" && b.Picture != null),
                "provider filters with icons and counts appear on the first window render");
            var card = All(form).OfType<QuotaCard>().First();
            var hover = typeof(Control).GetMethod("OnMouseMove", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!;
            hover.Invoke(card, [new MouseEventArgs(MouseButtons.None, 0, card.Width - 300, 260, 0)]);
            Capture(form, Path.Combine(output, "quota-hover.png"));
            var privacy = Find(form, "Show emails"); privacy.PerformClick();
            Find(form, "Accounts").PerformClick(); Application.DoEvents();
            var grid = All(form).OfType<DataGridView>().Single();
            Check(grid.Rows.Count == 5 && grid.Rows[0].Cells[0].Value?.ToString()?.Contains("sample-0@example.invalid") == true, "privacy toggle reveals actual account labels on request");
            Find(form, "Hide emails").PerformClick(); Application.DoEvents();
            grid = All(form).OfType<DataGridView>().Single();
            Check(grid.Rows[0].Cells[0].Value?.ToString()?.Contains('@') == false, "privacy toggle masks account identities again");
            Capture(form, Path.Combine(output, "accounts.png"));
            foreach (var name in new[] { "Dashboard", "Connect", "Activity", "Compatibility", "Settings" })
            {
                Find(form, name).PerformClick(); Application.DoEvents();
                Capture(form, Path.Combine(output, name.Replace(' ', '-').ToLowerInvariant() + ".png"));
                Check(All(form).Count() > 10, name + " navigation builds a real view");
            }
            form.LoadPreview(accounts, journal, width: 1130); Application.DoEvents();
            Capture(form, Path.Combine(output, "quota-minimum-width.png"));
            Find(form, "Drain rate").PerformClick(); Application.DoEvents();
            Check(All(form).OfType<QuotaCard>().All(c => c.DrainView), "drain toolbar changes chart behavior");
            Capture(form, Path.Combine(output, "drain-minimum-width.png"));
            PickMenu(form, "range", "14 days"); Find(form, "6h").PerformClick(); Find(form, "By account").PerformClick();
            Check(All(form).OfType<QuotaCard>().All(c => c.RangeDays == 14 && c.BurnHours == 6 && c.ShowAccounts && (c.End - c.Start).TotalDays == 14), "range, burn window and per-account controls update charts");
            Find(form, "Remaining").PerformClick(); PickMenu(form, "usage", "Double");
            Check(All(form).OfType<QuotaCard>().All(c => c.Usage == 2 && c.Projection), "future usage menu updates projections");
            Capture(form, Path.Combine(output, "quota-accounts-14d.png"));
            PickMenu(form, "usage", "Hide projection");
            Check(All(form).OfType<QuotaCard>().All(c => !c.Projection), "projection can be hidden");
            var claude = accounts[0] with { Id = "claude-fixture", Name = "claude-fixture.json", Provider = "claude", Email = "claude@example.invalid" };
            var mixed = accounts.Append(claude).ToList();
            var mixedJournal = journal with { Accounts = journal.Accounts.Append(new(claude.Id, "claude", "", "Loaded", [new("Session", 36, reset, 18000), new("Weekly", 64, weeklyReset, 604800)])).ToList() };
            form.LoadPreview(mixed, mixedJournal); Application.DoEvents();
            Check(All(form).OfType<QuotaCard>().Count() == 4 && All(form).OfType<QuotaCard>().Where(c => c.Provider == "claude").All(c => c.Pool.Total == 1), "mixed pools show separate Codex and Claude quota cards");
            Find(form, "Claude").PerformClick(); Application.DoEvents();
            Check(All(form).OfType<QuotaCard>().All(c => c.Provider == "claude") && All(form).OfType<QuotaCard>().First().Pool.Remaining == 64, "Claude filter shows actual provider limits");
            Capture(form, Path.Combine(output, "claude-quotas.png"));
            Find(form, "Accounts").PerformClick(); Application.DoEvents();
            Check(All(form).OfType<DataGridView>().Single().Rows.Count == 1 && Find(form, "Add Claude account").Enabled, "Claude accounts can be filtered and added from the desktop");
            Find(form, "All").PerformClick();
            foreach (var width in new[] { 900, 1130, 1440 })
            {
                foreach (var target in new[] { "Quota Management", "Accounts", "Connect", "Settings", "Dashboard" })
                {
                    form.LoadPreview(mixed, mixedJournal, target, width); form.ClientSize = new Size(width, 650); Application.DoEvents();
                    var header = All(form).Single(c => c.Name == "header");
                    var title = header.Controls.OfType<Label>().Single(l => l.Text == target);
                    Check(!title.Bounds.IntersectsWith(Find(form, "Show emails").Bounds), $"{target} header fits at {width}px");
                    if (target == "Quota Management")
                    {
                        var toolbar = All(form).Single(c => c.Name == "quotaToolbar");
                        Check(toolbar.Controls.Cast<Control>().All(c => c.Right <= toolbar.ClientSize.Width && c.Bottom <= toolbar.ClientSize.Height) &&
                            toolbar.Controls.Cast<Control>().SelectMany(c => c.Controls.Cast<Control>()).All(c => c.Right <= c.Parent!.ClientSize.Width), $"quota controls wrap within {width}px");
                        var page = (Panel)All(form).Single(c => c.Name == "page"); page.AutoScrollPosition = new Point(0, 180); Application.DoEvents();
                        var position = page.AutoScrollPosition.Y;
                        Find(form, "By account").Focus(); Find(form, "By account").PerformClick(); Application.DoEvents();
                        Check(page.AutoScrollPosition.Y == position && position < 0, "chart interaction preserves scroll position");
                        Check(Find(form, "By account").Focused, "chart interaction preserves keyboard focus");
                    }
                    if (target == "Accounts")
                    {
                        var add = Find(form, "Add Claude account"); var bar = add.Parent!;
                        Check(bar.Controls.Cast<Control>().All(c => c.Right <= bar.ClientSize.Width && c.Bottom <= bar.ClientSize.Height), $"account actions remain reachable at {width}px");
                    }
                    if (target == "Settings")
                    {
                        var updates = All(form).Single(c => c.Name == "updates");
                        var checkUpdate = All(updates).Single(c => c.Name == "checkUpdates");
                        Check(checkUpdate.Enabled && !All(updates).Single(c => c.Name == "installUpdate").Visible &&
                            All(updates).OfType<Label>().Any(l => l.Text.Contains(AppUpdates.CurrentVersion)), "Settings shows the installed version and requires an update check before installation");
                        Check(updates.Controls.Cast<Control>().All(c => c.Right <= updates.ClientSize.Width && c.Bottom <= updates.ClientSize.Height), $"update controls and description fit at {width}px");
                        var flags = System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance;
                        var releaseField = typeof(MainForm).GetField("availableUpdate", flags)!;
                        var workingField = typeof(MainForm).GetField("updateWorking", flags)!;
                        var syncUpdate = typeof(MainForm).GetMethod("UpdateControls", flags)!;
                        releaseField.SetValue(form, new UpdateRelease("v9.9.9", "9.9.9", "x64", new Uri("https://example.invalid/package"), new Uri("https://example.invalid/sums"), new string('a', 64), 100));
                        syncUpdate.Invoke(form, null); Application.DoEvents();
                        Check(All(updates).Single(c => c.Name == "installUpdate").Visible && All(updates).Single(c => c.Name == "installUpdate").Enabled,
                            "a discovered release enables the installation action");
                        Capture(form, Path.Combine(output, $"updates-available-{width}.png"));
                        workingField.SetValue(form, true); syncUpdate.Invoke(form, null); Application.DoEvents();
                        var cancelUpdate = All(updates).Single(c => c.Name == "cancelUpdate");
                        Check(cancelUpdate.Visible && cancelUpdate.Enabled && !checkUpdate.Enabled && !All(updates).Single(c => c.Name == "installUpdate").Enabled,
                            "update downloads expose cancellation and prevent duplicate update actions");
                        Check(cancelUpdate.Parent!.Controls.Cast<Control>().Where(c => c.Visible).All(c => c.Right <= c.Parent!.ClientSize.Width && c.Bottom <= c.Parent!.ClientSize.Height),
                            $"available, download and cancel actions fit at {width}px");
                        workingField.SetValue(form, false); releaseField.SetValue(form, null); syncUpdate.Invoke(form, null);
                    }
                    Capture(form, Path.Combine(output, target.Replace(' ', '-').ToLowerInvariant() + $"-{width}.png"));
                }
            }
            Find(form, "Connect").PerformClick(); Application.DoEvents();
            Find(form, "Copy Claude environment").PerformClick();
            Check(Clipboard.GetText() == store.ClaudeEnvironment && !Clipboard.GetText().Contains(store.Connection.ManagementKey), "Claude connection copies only client credentials");
            Clipboard.Clear();
            form.LoadPreview([], QuotaJournal.Empty, width: 1440); Application.DoEvents();
            Capture(form, Path.Combine(output, "quota-empty.png"));
            Check(All(form).OfType<QuotaCard>().All(c => c.Pool.Total == 0 && c.Pool.History.Count == 0), "empty state has no fabricated account or chart data");
            GraphChecks(store, output);
            DrainCadenceChecks();
            InitialHistoryFixture(root);
            RefreshFixture(root);
            Console.WriteLine($"{passed} checks passed. Captures use isolated synthetic fixtures only: {output}");
            return 0;
        }
        finally
        {
            var resolved = Path.GetFullPath(root);
            if (!resolved.StartsWith(Path.GetFullPath(Path.GetTempPath()), StringComparison.OrdinalIgnoreCase) ||
                !Path.GetFileName(resolved).StartsWith("mProx-ui-", StringComparison.Ordinal)) throw new IOException("Unexpected test cleanup target");
            Directory.Delete(resolved, recursive: true);
        }
    }
    static Button Find(Control root, string text) => All(root).OfType<Button>().Single(b => b.Text == text);
    static void PickMenu(Control root, string name, string item)
    {
        var button = All(root).OfType<ActionButton>().Single(b => b.Name == name);
        button.Menu!.Items.OfType<ToolStripMenuItem>().Single(i => i.Text == item).PerformClick(); Application.DoEvents();
    }
    static IEnumerable<Control> All(Control root)
    {
        foreach (Control child in root.Controls) { yield return child; foreach (var descendant in All(child)) yield return descendant; }
    }
    static void Capture(Form form, string path)
    {
        form.Refresh(); using var image = new Bitmap(form.Width, form.Height); form.DrawToBitmap(image, new Rectangle(Point.Empty, form.Size)); image.Save(path);
    }
    static void ProviderChecks(Store store)
    {
        Check(AccountProvider.Claude.ValidateAuthorization("https://claude.ai/oauth/authorize?state=test").Host == "claude.ai", "Claude authorization accepts the core's provider URL");
        foreach (var address in new[] { "http://claude.ai/oauth/authorize", "https://claude.ai.evil.invalid/", "https://auth.openai.com/", "https://claude.ai:444/", "https://user@claude.ai/" })
        {
            var rejected = false;
            try { AccountProvider.Claude.ValidateAuthorization(address); } catch (InvalidDataException) { rejected = true; }
            Check(rejected, "Claude authorization rejects an unexpected address");
        }
        var body = JsonSerializer.SerializeToElement(AccountProvider.Claude.Callback("http://localhost:54545/callback?code=test&state=fixture", "fixture"));
        Check(body.GetProperty("provider").GetString() == "claude", "manual Claude callback retains provider identity");
        foreach (var address in new[] { "http://localhost/callback?code=test&state=other", "https://evil.invalid/?code=test&state=fixture", "http://localhost/callback?state=fixture" })
        {
            var rejected = false;
            try { AccountProvider.Claude.Callback(address, "fixture"); } catch (InvalidDataException) { rejected = true; }
            Check(rejected, "manual callback rejects foreign sessions and invalid redirects");
        }
        using var malformed = JsonDocument.Parse("""{"five_hour":{"utilization":"invalid"},"seven_day":{"utilization":101}}""");
        Check(QuotaCollector.ParseClaudeWindows(malformed.RootElement).Count == 0, "malformed Claude quotas do not become fabricated readings");
        using var unknownReset = JsonDocument.Parse("""{"five_hour":{"utilization":25,"resets_at":"invalid"},"seven_day":null}""");
        var windows = QuotaCollector.ParseClaudeWindows(unknownReset.RootElement);
        Check(windows.Count == 1 && windows[0].ResetAt == 0 && windows[0].DurationSeconds == 18000, "unknown Claude reset remains unknown without losing valid utilization");
        Check(store.ClaudeEnvironment.Contains("ANTHROPIC_BASE_URL = '" + store.Endpoint + "'") && store.ClaudeEnvironment.Contains(store.Connection.ClientKey), "Claude connection uses the local endpoint and client key");
        using var account = JsonDocument.Parse("""{"name":"claude.json","provider":"Claude","organization_type":"claude_max","rate_limit_tier":"default_claude_max_20x"}""");
        Check(AccountInfo.Read(account.RootElement) is { Provider: "claude", Plan: "Max 20x" }, "Claude account plan comes from reported provider metadata");
    }
    static readonly System.Reflection.MethodInfo MouseMove = typeof(Control).GetMethod("OnMouseMove", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!;
    static Bitmap Render(Control control)
    {
        var image = new Bitmap(control.Width, control.Height); control.DrawToBitmap(image, new Rectangle(Point.Empty, control.Size)); return image;
    }
    static (int Blue, int Orange) Classify(Color c)
    {
        if (Math.Max(c.R, Math.Max(c.G, c.B)) - Math.Min(c.R, Math.Min(c.G, c.B)) < 40 || Math.Max(c.R, c.B) < 60) return (0, 0);
        var hue = c.GetHue();
        return hue is >= 200 and <= 230 ? (1, 0) : hue is >= 15 and <= 40 ? (0, 1) : (0, 0);
    }
    static Color[,] Pixels(Bitmap image)
    {
        var result = new Color[image.Width, image.Height];
        var data = image.LockBits(new Rectangle(Point.Empty, image.Size), System.Drawing.Imaging.ImageLockMode.ReadOnly, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
        try
        {
            var row = new int[image.Width];
            for (var y = 0; y < image.Height; y++)
            {
                System.Runtime.InteropServices.Marshal.Copy(data.Scan0 + y * data.Stride, row, 0, image.Width);
                for (var x = 0; x < row.Length; x++) result[x, y] = Color.FromArgb(row[x]);
            }
        }
        finally { image.UnlockBits(data); }
        return result;
    }
    static (int Blue, int Orange) Hues(Bitmap image)
    {
        var pixels = Pixels(image); int blue = 0, orange = 0;
        foreach (var c in pixels) { var (b, o) = Classify(c); blue += b; orange += o; }
        return (blue, orange);
    }
    static (int Blue, int Orange) ChartHues(QuotaCard card)
    {
        var provider = card.Provider;
        using var actual = Render(card);
        card.Provider = "neutral-audit";
        using var neutral = Render(card);
        card.Provider = provider; using (Render(card)) { }
        var a = Pixels(actual); var n = Pixels(neutral); int blue = 0, orange = 0;
        for (var y = Math.Max(0, card.PlotBounds.Top - 36); y < actual.Height; y++)
            for (var x = 0; x < actual.Width; x++)
                if (a[x, y] != n[x, y]) { var (b, o) = Classify(a[x, y]); blue += b; orange += o; }
        return (blue, orange);
    }
    static void CaptureControl(Control control, string path) { using var image = Render(control); image.Save(path); }
    static QuotaJournal LargeJournal(List<AccountInfo> accounts, DateTimeOffset now, int days, int minutes, int cap = 100000)
    {
        var samples = new List<QuotaSample>(); var epoch = DateTimeOffset.UnixEpoch;
        var session = TimeSpan.FromHours(5); var week = TimeSpan.FromDays(7);
        QuotaWindow Window(string kind, int i, DateTimeOffset at)
        {
            var length = kind == "Session" ? session : week; var offset = kind == "Session" ? TimeSpan.FromMinutes(37 * i) : TimeSpan.FromHours(13 * i);
            var phase = TimeSpan.FromTicks((at - epoch + offset).Ticks % length.Ticks);
            var used = Math.Min(100, kind == "Session" ? phase.TotalHours * (6 + i) : phase.TotalHours * .45 + i);
            return new(kind, Math.Round(used, 1), (at + (length - phase)).ToUnixTimeSeconds(), (long)length.TotalSeconds);
        }
        for (var at = now.AddDays(-days); at <= now; at = at.AddMinutes(minutes))
        {
            if (at > now.AddDays(-2) && at < now.AddDays(-2).AddHours(3)) continue;
            for (var i = 0; i < accounts.Count; i++)
                foreach (var kind in new[] { "Session", "Weekly" })
                {
                    var w = Window(kind, i, at); samples.Add(new(at, accounts[i].Id, kind, w.Used, w.ResetAt));
                }
        }
        if (samples.Count > cap) samples = samples.Skip(samples.Count - cap).ToList();
        var last = samples[^1].At;
        return new(last, accounts.Select((a, i) => new QuotaReading(a.Id, a.Provider, "", "Loaded", [Window("Session", i, last), Window("Weekly", i, last)])).ToList(), samples);
    }
    static void GraphChecks(Store store, string output)
    {
        Check(Theme.ProviderColor("codex") is { } codex && codex.GetHue() is >= 200 and <= 230 && codex.B > codex.R + 100, "Codex uses the blue provider color");
        Check(Theme.ProviderColor("claude") is { } claude && claude.GetHue() is >= 15 and <= 40 && claude.R > claude.G && claude.G > claude.B, "Claude uses the orange provider color");
        Check(Hues(Theme.ProviderIcon("codex", 32)) is { Blue: > 0, Orange: 0 } && Hues(Theme.ProviderIcon("claude", 32)) is { Orange: > 0, Blue: 0 } &&
            Hues(Theme.ProviderIcon("gemini", 32)) is { Blue: 0, Orange: 0 }, "provider marks use blue for Codex, orange for Claude and neutral tones otherwise");

        var now = DateTimeOffset.UtcNow;
        var accounts = Enumerable.Range(0, 7).Select(i => new AccountInfo("large-" + i, $"large-{i}.json", "", i < 5 ? "codex" : "claude", i.ToString(), "", "", false, "Ready", true)).ToList();
        var large = LargeJournal(accounts, now, 18, 7);
        var capped = LargeJournal(accounts, now, 30, 5);
        Check(large.Samples.Count is > 50000 and < 60000 && capped.Samples.Count == 100000, "large synthetic journals match the observed size and the retention cap");
        var timer = System.Diagnostics.Stopwatch.StartNew();
        foreach (var provider in new[] { "codex", "claude" }) foreach (var kind in new[] { "Session", "Weekly" })
            QuotaMath.Pool(capped, accounts.Where(a => a.Provider == provider), kind, capped.UpdatedAt, 3);
        var poolMs = timer.ElapsedMilliseconds;
        Console.WriteLine($"INFO: four pools from 100,000 samples took {poolMs} ms");
        Check(poolMs < 1500, "pool summaries of a capped journal stay bounded");

        using var form = new MainForm(store, captureMode: true) { StartPosition = FormStartPosition.Manual, Location = new Point(-32000, -32000), ShowInTaskbar = false };
        form.LoadPreview(accounts, large); form.Show(); Application.DoEvents();
        var cards = All(form).OfType<QuotaCard>().ToList();
        Check(cards.Count == 4 && cards.Select(c => c.Provider).Distinct().Count() == 2, "large mixed journal renders Codex and Claude cards");
        foreach (var card in cards) CaptureControl(card, Path.Combine(output, $"graph-{card.Provider}-{card.Pool.Kind.ToLowerInvariant()}-1440.png"));
        void AuditColors(string mode)
        {
            foreach (var card in All(form).OfType<QuotaCard>())
            {
                var (blue, orange) = ChartHues(card);
                Check(card.Provider == "codex" ? blue > 200 && orange == 0 : orange > 200 && blue == 0,
                    $"{QuotaMath.ProviderName(card.Provider)} {card.Pool.Kind} chart uses only its provider hue ({mode})");
            }
        }
        AuditColors("remaining");

        var builds = form.PageBuilds; var computations = form.PoolComputations; var renders = cards.Sum(c => c.LayerRenders);
        var times = new List<double>();
        foreach (var name in new[] { "By account", "Drain rate", "Remaining", "By account", "Today" })
        {
            timer.Restart(); Find(form, name).PerformClick(); Application.DoEvents();
            foreach (var card in cards) { using var _ = Render(card); }
            times.Add(timer.Elapsed.TotalMilliseconds);
        }
        PickMenu(form, "range", "14 days"); PickMenu(form, "usage", "Double"); Find(form, "Today").PerformClick();
        Console.WriteLine($"INFO: view change plus repaint of four large charts averaged {times.Average():0} ms (max {times.Max():0} ms)");
        Check(form.PageBuilds == builds && All(form).OfType<QuotaCard>().SequenceEqual(cards), "chart view options update charts in place without rebuilding the page");
        Check(form.PoolComputations == computations, "chart view options reuse pool summaries instead of rescanning the journal");
        Check(times.Average() < 400, "view changes with a large journal repaint promptly");
        var card0 = cards[0]; using (Render(card0)) { }
        var before = card0.LayerRenders;
        timer.Restart();
        for (var x = card0.PlotBounds.Left + 5; x < card0.PlotBounds.Right; x += 25)
        {
            MouseMove.Invoke(card0, [new MouseEventArgs(MouseButtons.None, 0, x, card0.PlotBounds.Top + 40, 0)]);
            using (Render(card0)) { }
        }
        var hoverCount = (card0.PlotBounds.Width - 5) / 25 + 1;
        Console.WriteLine($"INFO: hover repaint averaged {timer.Elapsed.TotalMilliseconds / hoverCount:0.0} ms");
        Check(card0.LayerRenders == before, "hover repaints reuse the rendered chart instead of redrawing it");
        var tick = card0.Now; card0.Now = tick.AddSeconds(tick.Second < 50 ? 5 : -5); using (Render(card0)) { }
        Check(card0.LayerRenders == before, "five-second ticks within a minute reuse the rendered chart");
        Find(form, "1h").PerformClick(); Application.DoEvents();
        Check(form.PoolComputations == computations + 1 && cards.All(c => c.BurnHours == 1), "changing the burn window recomputes pools once");
        Check(renders < cards.Sum(c => c.LayerRenders), "chart layers re-render after view changes");

        Find(form, "By account").PerformClick(); Find(form, "Today").PerformClick(); PickMenu(form, "range", "7 days"); PickMenu(form, "usage", "Same as now"); Application.DoEvents();
        AuditColors("stacked by account");
        foreach (var card in cards) CaptureControl(card, Path.Combine(output, $"graph-{card.Provider}-{card.Pool.Kind.ToLowerInvariant()}-stacked.png"));
        foreach (var card in cards.Where(c => c.Pool.Series.Count > 1))
        {
            var shades = Enumerable.Range(0, card.Pool.Series.Count).Select(i => card.AccountShade(i, card.Pool.Series.Count)).ToList();
            Check(shades.All(s => Math.Abs(s.GetHue() - card.Accent.GetHue()) < 6) && shades.Distinct().Count() == shades.Count,
                $"{QuotaMath.ProviderName(card.Provider)} account shades are distinct shades of the provider hue");
        }
        var stackedPool = cards[0].Pool;
        var stack = QuotaCard.StackHistory(stackedPool, stackedPool.History);
        Check(stack.Count == stackedPool.History.Count && stack.Zip(stackedPool.History).All(p => Math.Abs(p.First.Cumulative[^1] - p.Second.Remaining) < .001),
            "stacked account bands sum exactly to the pool line on the pool axis");
        Check(cards[0].HistorySegments == 2, "a collection gap splits the line instead of being interpolated");
        var chartStart = cards[0].Start;
        Check(cards[0].VisibleHistory[0].At < chartStart && cards[0].VisibleHistory[0].At >= chartStart.AddMinutes(-7),
            "the recorded line reaches the left plot edge instead of starting with a false gap");

        Find(form, "By account").PerformClick(); Find(form, "Drain rate").PerformClick(); Application.DoEvents();
        foreach (var card in cards) { using (Render(card)) { } }
        AuditColors("drain");
        foreach (var card in cards)
        {
            var bars = card.DrainBars;
            DateTimeOffset start = card.Start, end = card.End;
            var widths = bars.Select(b => (b.End - b.Start).TotalSeconds / (end - start).TotalSeconds * card.PlotBounds.Width).ToList();
            Check(bars.Count > 0 && bars.Count <= card.PlotBounds.Width / 5 && widths.All(w => w >= 5.9) && bars.Zip(bars.Skip(1)).All(p => p.First.End <= p.Second.Start),
                $"{QuotaMath.ProviderName(card.Provider)} {card.Pool.Kind} drain is binned into readable, non-overlapping bars");
            CaptureControl(card, Path.Combine(output, $"graph-{card.Provider}-{card.Pool.Kind.ToLowerInvariant()}-drain.png"));
        }
        var drainCard = cards[0];
        var bar = drainCard.DrainBars[drainCard.DrainBars.Count / 2];
        var intervals = drainCard.Pool.History.Zip(drainCard.Pool.History.Skip(1)).Select(pair => {
            var start = pair.First.At > bar.Start ? pair.First.At : bar.Start;
            var end = pair.Second.At < bar.End ? pair.Second.At : bar.End;
            return (Hours: Math.Max(0, (end - start).TotalHours), Rate: pair.Second.DrainPerHour);
        }).Where(interval => interval.Hours > 0 && interval.Rate.HasValue).ToList();
        var expected = intervals.Sum(interval => interval.Hours * interval.Rate!.Value) / intervals.Sum(interval => interval.Hours);
        Check(Math.Abs(bar.Rate - expected) < .001, "drain bars report the time-weighted observed drain of their interval");
        DateTimeOffset drainStart = drainCard.Start, drainEnd = drainCard.End;
        MouseMove.Invoke(drainCard, [new MouseEventArgs(MouseButtons.None, 0, (int)((bar.Start + (bar.End - bar.Start) / 2 - drainStart).TotalSeconds / (drainEnd - drainStart).TotalSeconds * drainCard.PlotBounds.Width) + drainCard.PlotBounds.Left, drainCard.PlotBounds.Bottom - 10, 0)]);
        CaptureControl(drainCard, Path.Combine(output, "graph-drain-hover.png"));
        Find(form, "Remaining").PerformClick(); Application.DoEvents();

        var grown = accounts.Append(accounts[0] with { Id = "large-new", Name = "large-new.json" }).ToList();
        var grownJournal = large with { Accounts = large.Accounts.Append(large.Accounts[0] with { Id = "large-new" }).ToList() };
        form.LoadPreview(grown, grownJournal); Application.DoEvents();
        var restarted = All(form).OfType<QuotaCard>().First(c => c.Provider == "codex");
        using (Render(restarted)) { }
        Check(restarted.EmptyMessage == "Collecting pool history", "a new pool membership explains why the chart restarts instead of claiming no observations");
        CaptureControl(restarted, Path.Combine(output, "graph-membership-restart.png"));

        foreach (var width in new[] { 900, 1130 })
        {
            form.LoadPreview(accounts, large, width: width); form.ClientSize = new Size(width, 650); Application.DoEvents();
            var page = (Panel)All(form).Single(c => c.Name == "page");
            var charts = All(form).OfType<QuotaCard>().ToList();
            foreach (var card in charts) { using (Render(card)) { } }
            Check(charts.All(c => c.Right <= page.ClientSize.Width && c.PlotBounds.Right < c.Width - 20 && c.PlotBounds.Height >= 150), $"charts fit without clipping at {width}px");
            var note = All(form).OfType<Label>().Single(l => l.Text.StartsWith("Each enabled account"));
            Check(TextRenderer.MeasureText(note.Text, note.Font, new Size(note.Width - note.Padding.Horizontal, int.MaxValue), TextFormatFlags.WordBreak).Height <= note.Height - note.Padding.Vertical,
                $"quota notes wrap without clipping at {width}px");
            Capture(form, Path.Combine(output, $"graph-page-{width}.png"));
            CaptureControl(charts[0], Path.Combine(output, $"graph-codex-session-{width}.png"));
        }
    }
    static void PumpUntil(Func<bool> done)
    {
        var deadline = DateTime.UtcNow.AddSeconds(12);
        while (!done()) { if (DateTime.UtcNow > deadline) throw new TimeoutException("UI fixture did not complete"); Application.DoEvents(); Thread.Yield(); }
    }
    static void LoginFixture(string root)
    {
        var picker = new TcpListener(IPAddress.Loopback, 0); picker.Start(); var port = ((IPEndPoint)picker.LocalEndpoint).Port; picker.Stop();
        var store = new Store(Path.Combine(root, "login")); store.Ensure(port);
        using var listener = new HttpListener(); listener.Prefixes.Add($"http://127.0.0.1:{port}/"); listener.Start();
        var canceled = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var server = Task.Run(async () => {
            for (var i = 0; i < 2; i++)
            {
                var context = await listener.GetContextAsync().WaitAsync(TimeSpan.FromSeconds(12));
                var deleting = context.Request.HttpMethod == "DELETE";
                Check(context.Request.Headers["Authorization"] == "Bearer " + store.Connection.ManagementKey, "OAuth dialog authenticates only to the local management API");
                var bytes = Encoding.UTF8.GetBytes("{\"status\":\"ok\"}");
                await context.Response.OutputStream.WriteAsync(bytes); context.Response.Close();
                if (deleting) canceled.TrySetResult();
            }
        });
        using (var login = new LoginForm(store, AccountProvider.Claude, new Uri("https://claude.ai/oauth/authorize"), "success", openBrowser: false))
        {
            login.ShowInTaskbar = false; login.StartPosition = FormStartPosition.Manual; login.Location = new Point(-32000, -32000);
            login.Show();
            Check(login.Text == "Connect Claude account" && Find(login, "Open Claude sign-in").Enabled, "Claude dialog displays its provider-specific sign-in");
            PumpUntil(() => login.IsDisposed);
        }
        using (var login = new LoginForm(store, AccountProvider.Claude, new Uri("https://claude.ai/oauth/authorize"), "cancel", openBrowser: false))
        {
            login.ShowInTaskbar = false; login.StartPosition = FormStartPosition.Manual; login.Location = new Point(-32000, -32000);
            login.Show(); login.Close(); PumpUntil(() => canceled.Task.IsCompleted);
        }
        server.GetAwaiter().GetResult();
        Check(canceled.Task.IsCompletedSuccessfully, "closing Claude sign-in cancels its pending session; successful sign-in closes automatically");
    }
    static void StatusChecks(MainForm form)
    {
        var state = typeof(MainForm).GetField("phase", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!;
        var update = typeof(MainForm).GetMethod("ShowStatus", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!;
        var start = Find(form, "Start proxy");
        var stop = All(form).OfType<LinkLabel>().Single(link => link.Text == "Stop proxy");
        foreach (var (phase, canStart, canStop) in new[] { ("Ready", false, true), ("Stopped", true, false),
            ("Starting", false, true), ("Retrying", false, true), ("Checking", false, false), ("Stopping", false, false) })
        {
            state.SetValue(form, phase); update.Invoke(form, null);
            Check(start.Enabled == canStart && stop.Enabled == canStop, $"proxy controls match the {phase} state");
        }
        state.SetValue(form, "Ready"); update.Invoke(form, null);
        var busy = typeof(MainForm).GetMethod("Busy", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!;
        ((Task)busy.Invoke(form, [(Func<Task>)(() => Task.CompletedTask)])!).GetAwaiter().GetResult();
        Check(!start.Enabled && stop.Enabled, "finishing an account action does not re-enable Start for an already running proxy");
    }

    static void DrainCadenceChecks()
    {
        var start = new DateTimeOffset(2026, 12, 22, 12, 0, 0, TimeSpan.Zero);
        var history = new List<PoolPoint> { new(start, 100), new(start.AddMinutes(1), 90, 600), new(start.AddMinutes(5), 90, 0) };
        using var card = new QuotaCard { Width = 1000, Start = start, End = start.AddHours(1), Now = start.AddHours(1),
            ObservedAt = start.AddMinutes(5), DrainView = true, Projection = false,
            Pool = new PoolView("Session", 1, 1, 90, false, history, null, null, []) };
        using (Render(card)) { }
        Check(card.DrainBars.Count == 1 && Math.Abs(card.DrainBars[0].Rate - 120) < .001,
            "uneven refresh intervals are averaged by observed time instead of sample count");
        var frequent = new List<PoolPoint> { new(start, 100), new(start.AddMinutes(1), 90, 600) };
        frequent.AddRange(Enumerable.Range(2, 4).Select(minute => new PoolPoint(start.AddMinutes(minute), 90, 0)));
        card.Pool = card.Pool with { History = frequent };
        using (Render(card)) { }
        Check(card.DrainBars.Count == 1 && Math.Abs(card.DrainBars[0].Rate - 120) < .001,
            "extra manual refreshes do not change the displayed drain average");
        card.Pool = card.Pool with { History = [new(start, 100), new(start.AddMinutes(4), 96, 60), new(start.AddMinutes(6), 94, 60)] };
        using (Render(card)) { }
        Check(card.DrainBars.Count == 2 && card.DrainBars.All(bar => Math.Abs(bar.Rate - 60) < .001),
            "observed drain intervals are split correctly across chart buckets");
        card.Pool = card.Pool with { History = [new(start, 100), new(start.AddMinutes(1), 90, 600), new(start.AddMinutes(21), 80)] };
        using (Render(card)) { }
        Check(card.DrainBars.Count == 1 && Math.Abs(card.DrainBars[0].Rate - 600) < .001,
            "missing collection time is excluded instead of fabricating zero drain");
    }

    static void InitialHistoryFixture(string root)
    {
        var store = new Store(Path.Combine(root, "initial-history")); store.Ensure(8317);
        var accounts = Enumerable.Range(0, 7).Select(index => new AccountInfo($"initial-{index}", $"initial-{index}.json", "",
            index < 5 ? "codex" : "claude", index.ToString(), "", "", false, "Ready", true)).ToList();
        var expected = LargeJournal(accounts, DateTimeOffset.UtcNow, 30, 5);
        File.WriteAllText(QuotaJournal.PathFor(store), JsonSerializer.Serialize(expected));
        using var form = new MainForm(store, captureMode: true) { ShowInTaskbar = false, StartPosition = FormStartPosition.Manual, Location = new Point(-32000, -32000) };
        var field = typeof(MainForm).GetField("journal", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!;
        Check(((QuotaJournal)field.GetValue(form)!).UpdatedAt == default,
            "constructing the window does not synchronously load quota history");
        Exception? failure = null;
        form.Shown += async (_, _) => {
            try
            {
                var loading = form.LoadInitialHistory();
                Find(form, "Settings").PerformClick();
                await loading.WaitAsync(TimeSpan.FromSeconds(12));
                Check(((QuotaJournal)field.GetValue(form)!).UpdatedAt == expected.UpdatedAt,
                    "initial history loads asynchronously without requiring a running proxy");
                Check(((ActionButton)Find(form, "Settings")).Selected,
                    "initial history loading preserves navigation made while it was pending");
            }
            catch (Exception error) { failure = error; }
            finally { form.Close(); }
        };
        Application.Run(form);
        if (failure != null) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(failure).Throw();
    }

    static void RefreshFixture(string root)
    {
        var picker = new TcpListener(IPAddress.Loopback, 0); picker.Start(); var port = ((IPEndPoint)picker.LocalEndpoint).Port; picker.Stop();
        var store = new Store(Path.Combine(root, "refresh")); store.Ensure(port);
        using var listener = new HttpListener(); listener.Prefixes.Add($"http://127.0.0.1:{port}/"); listener.Start();
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var requests = 0; var refreshes = 0;
        var server = Task.Run(async () => {
            for (var i = 0; i < 2; i++)
            {
                var context = await listener.GetContextAsync().WaitAsync(TimeSpan.FromSeconds(12));
                Interlocked.Increment(ref requests);
                if (i == 0) { entered.SetResult(); await release.Task.WaitAsync(TimeSpan.FromSeconds(12)); }
                var bytes = Encoding.UTF8.GetBytes(i == 0 ? "{\"files\":[]}" : """{"files":[{"name":"new-claude.json","provider":"claude","auth_index":"new"}]}""");
                await context.Response.OutputStream.WriteAsync(bytes); context.Response.Close();
            }
        });
        var daemon = Task.Run(async () => {
            for (var i = 0; i < 3; i++)
            {
                using var pipe = new System.IO.Pipes.NamedPipeServerStream(store.PipeName, System.IO.Pipes.PipeDirection.InOut, 1,
                    System.IO.Pipes.PipeTransmissionMode.Byte, System.IO.Pipes.PipeOptions.Asynchronous);
                await pipe.WaitForConnectionAsync().WaitAsync(TimeSpan.FromSeconds(12));
                using var reader = new StreamReader(pipe, leaveOpen: true); using var writer = new StreamWriter(pipe, leaveOpen: true) { AutoFlush = true };
                var command = await reader.ReadLineAsync();
                if (command == "refresh-quotas") { Interlocked.Increment(ref refreshes); continue; } // Simulate a lost acknowledgement.
                await writer.WriteLineAsync(JsonSerializer.Serialize(new DaemonState("Ready", null, 0)));
            }
        });
        using var form = new MainForm(store, captureMode: true) { ShowInTaskbar = false, StartPosition = FormStartPosition.Manual, Location = new Point(-32000, -32000) };
        Exception? failure = null;
        form.Shown += async (_, _) => {
            try
            {
                var method = typeof(MainForm).GetMethod("RefreshData", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!;
                var background = (Task)method.Invoke(form, [false])!;
                await entered.Task.WaitAsync(TimeSpan.FromSeconds(12));
                Find(form, "Accounts").PerformClick();
                Check(Find(form, "Add Claude account").Enabled && All(form).OfType<DataGridView>().Any(), "navigation and account actions stay responsive during a pending background refresh");
                var refresh = Find(form, "Refresh");
                var refreshed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                refresh.EnabledChanged += (_, _) => { if (refresh.Enabled) refreshed.TrySetResult(); };
                refresh.PerformClick();
                Check(!refresh.Enabled && requests == 1, "manual refresh waits for the in-flight background read");
                release.SetResult();
                await refreshed.Task.WaitAsync(TimeSpan.FromSeconds(12));
                await Task.WhenAll(server, daemon, background);
                Check(refreshes == 1, "manual refresh is delivered after background collection rather than silently dropped");
                Check(All(form).OfType<DataGridView>().Single().Rows.Count == 1, "new account data renders even when the quota refresh acknowledgement fails");
            }
            catch (Exception error) { failure = error; }
            finally { form.Close(); }
        };
        // Exercise real UI continuation scheduling instead of an off-screen DoEvents-only loop.
        Application.Run(form);
        if (failure != null) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(failure).Throw();
    }
    static async Task CollectorFixture(string root, DateTimeOffset now)
    {
        var picker = new TcpListener(IPAddress.Loopback, 0); picker.Start(); var port = ((IPEndPoint)picker.LocalEndpoint).Port; picker.Stop();
        var store = new Store(Path.Combine(root, "collector")); store.Ensure(port);
        using var listener = new HttpListener(); listener.Prefixes.Add($"http://127.0.0.1:{port}/"); listener.Start();
        var calls = 0;
        var server = Task.Run(async () => {
            for (var i = 0; i < 3; i++)
            {
                var context = await listener.GetContextAsync().WaitAsync(TimeSpan.FromSeconds(10));
                string response;
                if (context.Request.Url!.AbsolutePath.EndsWith("credentials"))
                    response = """{"files":[{"name":"private-name.json","email":"private@example.invalid","provider":"codex","auth_index":"fake","id_token":{"chatgpt_account_id":"fake-id"}},{"name":"private-alias.json","email":"private@example.invalid","provider":"codex","auth_index":"fake-alias","id_token":{"chatgpt_account_id":"fake-id"}},{"name":"private-claude.json","email":"claude@example.invalid","provider":"claude","auth_index":"claude-fake"}]}""";
                else
                {
                    using var input = new StreamReader(context.Request.InputStream); using var data = JsonDocument.Parse(await input.ReadToEndAsync());
                    Check(data.RootElement.GetProperty("header").GetProperty("Authorization").GetString() == "Bearer $TOKEN$", "collector delegates credential resolution without reading tokens"); calls++;
                    if (data.RootElement.GetProperty("auth_index").GetString() == "claude-fake")
                    {
                        Check(data.RootElement.GetProperty("url").GetString() == "https://api.anthropic.com/api/oauth/usage" && data.RootElement.GetProperty("header").GetProperty("anthropic-beta").GetString() == "oauth-2025-04-20", "Claude collector uses the OAuth usage endpoint and required header");
                        response = JsonSerializer.Serialize(new { status_code = 200, body = JsonSerializer.Serialize(new { five_hour = new { utilization = 36, resets_at = now.AddHours(2).ToString("O") }, seven_day = new { utilization = 64, resets_at = now.AddDays(2).ToString("O") } }) });
                    }
                    else response = JsonSerializer.Serialize(new { status_code = 200, body = JsonSerializer.Serialize(new { plan_type = "business", rate_limit = new {
                        primary_window = new { used_percent = 27, reset_at = now.AddHours(2).ToUnixTimeSeconds(), limit_window_seconds = 18000 },
                        secondary_window = new { used_percent = 51, reset_at = now.AddDays(2).ToUnixTimeSeconds(), limit_window_seconds = 604800 } } }) });
                }
                var bytes = Encoding.UTF8.GetBytes(response); context.Response.ContentType = "application/json"; context.Response.ContentLength64 = bytes.Length;
                await context.Response.OutputStream.WriteAsync(bytes); context.Response.Close();
            }
        });
        using var collector = new QuotaCollector(store); await collector.Collect(default); await server;
        var saved = File.ReadAllText(QuotaJournal.PathFor(store)); var journal = QuotaJournal.Load(store);
        Check(calls == 2 && journal.Accounts.Count == 2 && journal.Samples.Count == 4 && journal.Accounts[0].Windows[0].Used == 27 && journal.Accounts[1].Windows[0].Used == 36, "collector persists Codex and Claude quotas through the management API");
        Check(!saved.Contains("private@example.invalid") && !saved.Contains("private-name") && !saved.Contains("fake-id") && !saved.Contains(store.Connection.ManagementKey), "quota journal excludes emails, credential names, account IDs and keys");
        File.WriteAllText(QuotaJournal.PathFor(store), "broken"); Check(QuotaJournal.Load(store).Samples.Count == 0, "corrupt history opens safely as an empty journal");
        File.WriteAllText(QuotaJournal.PathFor(store), "{\"Accounts\":null,\"Samples\":null}");
        Check(QuotaJournal.Load(store).Accounts.Count == 0, "valid JSON with an invalid journal schema is rejected safely");
    }
}
