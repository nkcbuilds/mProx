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
            CollectorFixture(root, now).GetAwaiter().GetResult();

            using var form = new MainForm(store, captureMode: true);
            form.StartPosition = FormStartPosition.Manual; form.Location = new Point(-32000, -32000); form.ShowInTaskbar = false;
            form.LoadPreview(accounts, journal); form.Show(); Application.DoEvents();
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
            form.LoadPreview([], QuotaJournal.Empty, width: 1440); Application.DoEvents();
            Capture(form, Path.Combine(output, "quota-empty.png"));
            Check(All(form).OfType<QuotaCard>().All(c => c.Pool.Total == 0 && c.Pool.History.Count == 0), "empty state has no fabricated account or chart data");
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
    static async Task CollectorFixture(string root, DateTimeOffset now)
    {
        var picker = new TcpListener(IPAddress.Loopback, 0); picker.Start(); var port = ((IPEndPoint)picker.LocalEndpoint).Port; picker.Stop();
        var store = new Store(Path.Combine(root, "collector")); store.Ensure(port);
        using var listener = new HttpListener(); listener.Prefixes.Add($"http://127.0.0.1:{port}/"); listener.Start();
        var calls = 0;
        var server = Task.Run(async () => {
            for (var i = 0; i < 2; i++)
            {
                var context = await listener.GetContextAsync().WaitAsync(TimeSpan.FromSeconds(10));
                string response;
                if (context.Request.Url!.AbsolutePath.EndsWith("credentials"))
                    response = """{"files":[{"name":"private-name.json","email":"private@example.invalid","provider":"codex","auth_index":"fake","id_token":{"chatgpt_account_id":"fake-id"}}]}""";
                else
                {
                    using var input = new StreamReader(context.Request.InputStream); using var data = JsonDocument.Parse(await input.ReadToEndAsync());
                    Check(data.RootElement.GetProperty("header").GetProperty("Authorization").GetString() == "Bearer $TOKEN$", "collector delegates credential resolution without reading tokens"); calls++;
                    response = JsonSerializer.Serialize(new { status_code = 200, body = JsonSerializer.Serialize(new { plan_type = "business", rate_limit = new {
                        primary_window = new { used_percent = 27, reset_at = now.AddHours(2).ToUnixTimeSeconds(), limit_window_seconds = 18000 },
                        secondary_window = new { used_percent = 51, reset_at = now.AddDays(2).ToUnixTimeSeconds(), limit_window_seconds = 604800 } } }) });
                }
                var bytes = Encoding.UTF8.GetBytes(response); context.Response.ContentType = "application/json"; context.Response.ContentLength64 = bytes.Length;
                await context.Response.OutputStream.WriteAsync(bytes); context.Response.Close();
            }
        });
        using var collector = new QuotaCollector(store); await collector.Collect(default); await server;
        var saved = File.ReadAllText(QuotaJournal.PathFor(store)); var journal = QuotaJournal.Load(store);
        Check(calls == 1 && journal.Accounts.Count == 1 && journal.Samples.Count == 2 && journal.Accounts[0].Windows[0].Used == 27, "collector persists actual parsed quotas through the management API");
        Check(!saved.Contains("private@example.invalid") && !saved.Contains("private-name") && !saved.Contains("fake-id") && !saved.Contains(store.Connection.ManagementKey), "quota journal excludes emails, credential names, account IDs and keys");
        File.WriteAllText(QuotaJournal.PathFor(store), "broken"); Check(QuotaJournal.Load(store).Samples.Count == 0, "corrupt history opens safely as an empty journal");
        File.WriteAllText(QuotaJournal.PathFor(store), "{\"Accounts\":null,\"Samples\":null}");
        Check(QuotaJournal.Load(store).Accounts.Count == 0, "valid JSON with an invalid journal schema is rejected safely");
    }
}
