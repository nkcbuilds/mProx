using System.Diagnostics;
using System.Text.Json;

namespace MProx;

internal sealed class MainForm : Form
{
    readonly Store store;
    readonly Panel body = new(), page = new();
    readonly Label heading = new(), subtitle = new(), status = new(), note = new();
    readonly FlowLayoutPanel filters = new(), toolbar = new();
    readonly Dictionary<string, ActionButton> navigation = [];
    readonly List<Button> actions = [];
    readonly System.Windows.Forms.Timer timer = new() { Interval = 5000 };
    readonly ActionButton privacy = new(), refresh = new();
    readonly List<AccountInfo> credentials = [];
    QuotaJournal journal = QuotaJournal.Empty;
    DateTime journalWriteTime;
    DataGridView? grid;
    string currentPage = "Quota Management", filter = "All", phase = "Checking";
    int burnHours = 3, rangeDays = 1;
    bool busy, polling, showEmails, projection = true, drain;
    readonly bool captureMode;

    internal MainForm(Store store, bool captureMode = false)
    {
        this.store = store; this.captureMode = captureMode;
        Text = "mProx"; Font = Theme.Font(); BackColor = Theme.Background; ForeColor = Theme.Text;
        using (var icon = typeof(MainForm).Assembly.GetManifestResourceStream("mprox.ico")) Icon = new Icon(icon!);
        AutoScaleMode = AutoScaleMode.Dpi; ClientSize = new Size(1440, 960); MinimumSize = new Size(1130, 760);
        StartPosition = FormStartPosition.CenterScreen;
        SetStyle(ControlStyles.OptimizedDoubleBuffer, true);
        var sidebar = new Panel { Dock = DockStyle.Left, Width = 226, Padding = new Padding(14, 22, 14, 20), BackColor = Theme.Background };
        Controls.Add(body); Controls.Add(sidebar);
        body.Dock = DockStyle.Fill; body.Padding = new Padding(32, 26, 32, 14);
        var logo = new PixelLogo { Name = "logo", Location = new Point(20, 24), Size = new Size(48, 48) };
        var brand = new Label { Text = "mProx", Font = Theme.Font(19, true), Location = new Point(74, 27), Size = new Size(140, 45) };
        sidebar.Controls.Add(logo); sidebar.Controls.Add(brand);
        var menu = new FlowLayoutPanel { Location = new Point(12, 100), Width = 202, Height = 470, FlowDirection = FlowDirection.TopDown, WrapContents = false };
        sidebar.Controls.Add(menu);
        foreach (var (name, glyph) in new[] { ("Dashboard", "\uE80F"), ("Accounts", "\uE716"), ("Quota Management", "\uE9D9"),
            ("Connect", "\uE71B"), ("Activity", "\uE9D9"), ("Compatibility", "\uE73E"), ("Settings", "\uE713") })
        {
            var nav = new ActionButton { Text = name, Glyph = glyph, Navigation = true, Width = 202, Height = 44,
                BackColor = Theme.Background, ForeColor = Theme.Muted, Margin = new Padding(0, 0, 0, 7) };
            nav.Click += (_, _) => Navigate(name); navigation.Add(name, nav); menu.Controls.Add(nav);
        }
        var daemon = new SurfacePanel { Dock = DockStyle.Bottom, Height = 153, Padding = new Padding(12), BackColor = Theme.Surface };
        status.SetBounds(12, 15, 170, 24); status.Font = Theme.Font(9, true); status.Text = "●  Checking proxy";
        var local = new Label { Text = "LOCAL DAEMON", ForeColor = Theme.Muted, Font = Theme.Font(8), Location = new Point(12, 44), Size = new Size(170, 20) };
        var start = Button("Start proxy", async () => { await Supervisor.Start(store); await RefreshData(true); }, true); start.SetBounds(12, 74, 168, 36);
        var stop = new LinkLabel { Text = "Stop proxy", LinkColor = Theme.Muted, ActiveLinkColor = Theme.Text, AutoSize = true, Location = new Point(64, 121) };
        stop.LinkClicked += async (_, _) => await Busy(async () => {
            if (MessageBox.Show(this, "Stop the proxy? Active model requests will disconnect.", "Stop proxy", MessageBoxButtons.OKCancel) == DialogResult.OK)
            { await Supervisor.Send(store, "stop"); await PollStatus(); }
        });
        daemon.Controls.AddRange([status, local, start, stop]); sidebar.Controls.Add(daemon);

        var header = new Panel { Dock = DockStyle.Top, Height = 88 };
        heading.SetBounds(0, 1, 590, 43); heading.Font = Theme.Font(23, true);
        subtitle.SetBounds(2, 51, 700, 24); subtitle.ForeColor = Theme.Muted;
        privacy.Text = "Show emails"; privacy.Width = 128; privacy.Height = 40;
        privacy.Click += (_, _) => { showEmails = !showEmails; privacy.Text = showEmails ? "Hide emails" : "Show emails"; RenderPage(); };
        refresh.Text = "Refresh credentials"; refresh.Width = 182; refresh.Height = 40; refresh.BackColor = Theme.Text; refresh.ForeColor = Color.Black;
        refresh.Click += async (_, _) => await Busy(() => RefreshData(true)); actions.Add(refresh);
        header.Controls.AddRange([heading, subtitle, privacy, refresh]);
        header.Resize += (_, _) => { refresh.Location = new Point(header.Width - refresh.Width, 4); privacy.Location = new Point(refresh.Left - privacy.Width - 10, 4); heading.Width = Math.Max(100, privacy.Left - 14); };
        filters.Dock = DockStyle.Top; filters.Height = 52; filters.WrapContents = false;
        toolbar.Dock = DockStyle.Top; toolbar.Height = 56; toolbar.WrapContents = false;
        note.Dock = DockStyle.Bottom; note.Height = 28; note.ForeColor = Theme.Muted; note.Font = Theme.Font(9);
        note.Text = "Closing this window leaves the proxy running. Account data stays on this Windows user profile.";
        page.Dock = DockStyle.Fill; page.AutoScroll = true;
        body.Controls.Add(page); body.Controls.Add(toolbar); body.Controls.Add(filters); body.Controls.Add(header); body.Controls.Add(note);
        timer.Tick += async (_, _) => { if (!busy && !polling) await RefreshData(false); };
        Shown += async (_, _) => { if (!captureMode) { timer.Start(); await Busy(() => RefreshData(true)); } };
        FormClosed += (_, _) => timer.Dispose();
        journal = QuotaJournal.Load(store); journalWriteTime = File.GetLastWriteTimeUtc(QuotaJournal.PathFor(store)); Navigate(currentPage);
    }

    internal void LoadPreview(IEnumerable<AccountInfo> accounts, QuotaJournal data, string targetPage = "Quota Management", int width = 1440)
    {
        // Used only by the off-screen test harness; production has no sample-data fallback.
        credentials.Clear(); credentials.AddRange(accounts); journal = data; phase = "Ready";
        ClientSize = new Size(width, 960); Navigate(targetPage); ShowStatus();
    }

    void Navigate(string name)
    {
        currentPage = name;
        foreach (var entry in navigation) { entry.Value.Selected = entry.Key == name; entry.Value.ForeColor = entry.Key == name ? Theme.Text : Theme.Muted; entry.Value.Invalidate(); }
        RenderPage();
    }
    void Clear(Control control)
    {
        foreach (var child in control.Controls.Cast<Control>().ToArray()) { RemoveActions(child); child.Dispose(); }
        control.Controls.Clear();
    }
    void RemoveActions(Control control) { if (control is Button b) actions.Remove(b); foreach (Control child in control.Controls) RemoveActions(child); }
    void RenderPage()
    {
        if (IsDisposed) return;
        var selected = grid?.SelectedRows.Count == 1 ? (grid.SelectedRows[0].Tag as AccountInfo)?.Id : null;
        page.SuspendLayout(); Clear(page); grid = null; Clear(filters); Clear(toolbar);
        heading.Text = currentPage;
        subtitle.Text = $"{credentials.Count} credentials  ·  {credentials.Count(a => !a.Disabled)} enabled";
        var showFilters = currentPage is "Quota Management" or "Accounts" or "Dashboard";
        filters.Visible = showFilters;
        toolbar.Visible = currentPage == "Quota Management";
        if (showFilters) BuildFilters();
        switch (currentPage)
        {
            case "Quota Management": BuildQuota(); break;
            case "Dashboard": BuildDashboard(); break;
            case "Accounts": BuildAccounts(selected); break;
            case "Connect": BuildSetup(); break;
            case "Activity": BuildActivity(); break;
            case "Compatibility": BuildCompatibility(); break;
            case "Settings": BuildSettings(); break;
        }
        page.ResumeLayout(true);
    }
    void BuildFilters()
    {
        var providers = new[] { "All", "codex" }.Concat(credentials.Select(a => a.Provider)).Distinct().ToList();
        if (!providers.Contains(filter)) filter = "All";
        foreach (var provider in providers)
        {
            var count = provider == "All" ? credentials.Count : credentials.Count(a => a.Provider == provider);
            var chip = new ActionButton { Text = $"{(provider == "All" ? "All" : QuotaMath.ProviderName(provider))}   {count}",
                Width = provider == "All" ? 90 : 140, Selected = provider == filter, BackColor = Theme.Background, ForeColor = provider == filter ? Theme.Text : Theme.Muted };
            chip.Click += (_, _) => { filter = provider; RenderPage(); }; filters.Controls.Add(chip);
        }
    }
    IEnumerable<AccountInfo> Filtered => credentials.Where(a => filter == "All" || a.Provider == filter);
    void BuildQuota()
    {
        void Choice(string label, int width, bool selected, Action choose)
        {
            var b = new ActionButton { Text = label, Width = width, Height = 37, Selected = selected, ForeColor = selected ? Theme.Text : Theme.Muted };
            b.Click += (_, _) => { choose(); RenderPage(); }; toolbar.Controls.Add(b);
        }
        Choice("Remaining", 108, !drain, () => drain = false); Choice("Drain rate", 100, drain, () => drain = true);
        toolbar.Controls.Add(new Label { Text = "Burn", AutoSize = true, ForeColor = Theme.Muted, Margin = new Padding(12, 9, 10, 0) });
        foreach (var hours in new[] { 1, 3, 6 }) Choice($"{hours}h", 43, burnHours == hours, () => burnHours = hours);
        toolbar.Controls.Add(new Label { Text = "Range", AutoSize = true, ForeColor = Theme.Muted, Margin = new Padding(12, 9, 10, 0) });
        foreach (var days in new[] { 1, 7 }) Choice(days == 1 ? "24h" : "7d", 48, rangeDays == days, () => rangeDays = days);
        Choice("Projection", 103, projection, () => projection = !projection);
        if (filter is not ("All" or "codex")) { AddMessage("Quota support", "This provider's credentials are visible in Accounts. Quota collection in this Windows build currently supports Codex accounts."); return; }
        var stack = Stack();
        foreach (var kind in new[] { "Session", "Weekly" })
        {
            var card = new QuotaCard { Pool = QuotaMath.Pool(journal, Filtered, kind, DateTimeOffset.UtcNow, burnHours),
                ObservedAt = journal.UpdatedAt, RangeDays = rangeDays, BurnHours = burnHours, Projection = projection, DrainView = drain };
            AddStack(stack, card);
        }
        AddStack(stack, Paragraph("Each enabled account contributes up to 100 percentage points per window. These totals describe reported limits; they do not combine Business credits or guarantee interchangeable capacity. History is retained locally for 30 days.", 58));
    }
    void BuildDashboard()
    {
        subtitle.Text = "One local connection for your coding agents.";
        var stack = Stack();
        var summary = new SurfacePanel { Height = 170 };
        summary.Controls.Add(Title("Your account pool", 20, 20));
        summary.Controls.Add(new Label { Text = $"{Filtered.Count(a => !a.Disabled)} enabled   /   {Filtered.Count()} connected", Font = Theme.Font(25, true), Location = new Point(24, 60), Size = new Size(700, 48) });
        summary.Controls.Add(new Label { Text = "Session affinity keeps conversations bound to an account until eligible failover.", ForeColor = Theme.Muted, Location = new Point(25, 119), Size = new Size(900, 28) });
        AddStack(stack, summary);
        AddStack(stack, InfoCard("Independent background daemon", "Close this window and the proxy keeps running. Windows sign-in startup is optional in Settings.", "Open settings", () => Navigate("Settings")));
        AddStack(stack, InfoCard("Connect your coding app", "Works with T3 Code through a manually configured Codex provider. Launch arguments include authenticated model discovery.", "Open connection setup", () => Navigate("Connect")));
        AddStack(stack, InfoCard("Verification you can inspect", "Protocol and Windows checks have passed. Complete live feature certification is still pending.", "View compatibility", () => Navigate("Compatibility")));
    }
    void BuildAccounts(string? selected)
    {
        var actionsBar = new FlowLayoutPanel { Dock = DockStyle.Top, Height = 58, WrapContents = false };
        actionsBar.Controls.Add(Button("Add ChatGPT account", () => SignIn(null), true, 197));
        actionsBar.Controls.Add(Button("Enable / disable", ToggleAccount, width: 153));
        actionsBar.Controls.Add(Button("Sign in again", () => Selected is { } account ? SignIn(account) : SelectAccount(), width: 132));
        var table = new DataGridView { Dock = DockStyle.Fill, BackgroundColor = Theme.Surface, BorderStyle = BorderStyle.None,
            ReadOnly = true, AllowUserToAddRows = false, AllowUserToDeleteRows = false, AllowUserToResizeRows = false,
            MultiSelect = false, SelectionMode = DataGridViewSelectionMode.FullRowSelect, RowHeadersVisible = false,
            AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill, ColumnHeadersHeight = 47, RowTemplate = { Height = 78 },
            EnableHeadersVisualStyles = false, GridColor = Theme.Border, CellBorderStyle = DataGridViewCellBorderStyle.SingleHorizontal,
            ColumnHeadersBorderStyle = DataGridViewHeaderBorderStyle.None };
        table.DefaultCellStyle = new() { BackColor = Theme.Surface, ForeColor = Theme.Text, SelectionBackColor = Theme.Raised,
            SelectionForeColor = Theme.Text, Padding = new Padding(12, 10, 8, 10), WrapMode = DataGridViewTriState.True, Font = Theme.Font(10) };
        table.ColumnHeadersDefaultCellStyle = new() { BackColor = Theme.Surface, ForeColor = Theme.Muted, Padding = new Padding(12), Font = Theme.Font(9) };
        foreach (var title in new[] { "Account", "Status", "Plan", "Session left", "Weekly left" }) table.Columns.Add(title, title);
        table.Columns[0].FillWeight = 160; table.Columns[1].FillWeight = 105;
        foreach (var account in Filtered)
        {
            var index = credentials.IndexOf(account); var reading = journal.Accounts.FirstOrDefault(a => a.Id == account.Id);
            string Window(string kind)
            {
                if (account.Disabled) return "Disabled";
                if (account.Provider != "codex") return "Not supported";
                var w = reading?.Windows.FirstOrDefault(w => w.Kind == kind);
                return w is null ? reading?.Status ?? "Not checked" : $"{100 - w.Used:0.#}%" +
                    (w.ResetAt > 0 ? $"\nResets {DateTimeOffset.FromUnixTimeSeconds(w.ResetAt).ToLocalTime():ddd h:mm tt}" : "") +
                    (journal.UpdatedAt < DateTimeOffset.UtcNow.AddMinutes(-15) || w.ResetAt <= DateTimeOffset.UtcNow.ToUnixTimeSeconds() ? " · stale" : "");
            }
            var row = table.Rows[table.Rows.Add(account.Display(showEmails, index) + "\n" + QuotaMath.ProviderName(account.Provider),
                account.Status.Length > 0 ? account.Status : "Connected", reading?.Plan.Length > 0 ? reading.Plan : account.Plan,
                Window("Session"), Window("Weekly"))]; row.Tag = account;
            if (account.Disabled) row.DefaultCellStyle.ForeColor = Theme.Muted;
            if (account.Id == selected) { row.Selected = true; table.CurrentCell = row.Cells[0]; }
        }
        grid = table;
        var hint = Paragraph(credentials.Count == 0 ? "No accounts connected. Start the proxy, then add each ChatGPT Business account. OpenAI sign-in opens in your browser; management stays here." :
            "Emails are hidden by default. Quotas refresh in the daemon every five minutes. Enabling or disabling an account changes its eligibility for new requests.", 60);
        hint.Dock = DockStyle.Bottom;
        page.Controls.Add(table); page.Controls.Add(hint); page.Controls.Add(actionsBar);
    }
    AccountInfo? Selected => grid?.SelectedRows.Count == 1 ? grid.SelectedRows[0].Tag as AccountInfo : null;
    Task SelectAccount() { note.Text = "Select an account first."; return Task.CompletedTask; }

    void BuildSetup()
    {
        subtitle.Text = "A one-time connection. Everyday management stays on your desktop.";
        var stack = Stack();
        AddStack(stack, InfoCard("1   Add a manual Codex provider", "In T3 Code → Settings → Providers, add a manually configured Codex instance. Keep the native Codex binary and your existing CODEX_HOME.", "Copy launch arguments", () => Clipboard.SetText(store.LaunchArguments), 162));
        AddStack(stack, InfoCard("2   Select this provider for your threads", "Paste the copied launch arguments into that instance, then use it for your threads. T3 Code's separately managed ChatGPT connection does not go through mProx.", "View compatibility", () => Navigate("Compatibility"), 162));
        var hub = InfoCard("3   Optional: pooled usage inside T3 Code", "Under Usage providers, add this local hub. T3 Code needs the internal endpoint and management key once; mProx handles them automatically for its own screens.", "Copy hub address", () => Clipboard.SetText(store.Endpoint), 162);
        var key = Button("Copy management key", () => { Clipboard.SetText(store.Connection.ManagementKey); return Task.CompletedTask; }, width: 194);
        key.Location = new Point(206, 108); hub.Controls.Add(key); AddStack(stack, hub);
        AddStack(stack, Paragraph("Copied launch arguments and keys are private. The loopback address connects apps on this laptop; you do not need to open a management URL or enter a key in this app. mProx never rewrites your T3 Code or Codex settings.", 70));
    }
    void BuildActivity()
    {
        subtitle.Text = "Local daemon diagnostics. No model transcripts are collected by this view.";
        var bar = new FlowLayoutPanel { Dock = DockStyle.Top, Height = 57 };
        bar.Controls.Add(Button("Open data folder", () => { Process.Start(new ProcessStartInfo("explorer.exe", store.Root) { UseShellExecute = true }); return Task.CompletedTask; }, width: 163));
        bar.Controls.Add(Button("Reload diagnostics", () => { BuildActivityRefresh(); return Task.CompletedTask; }, width: 173));
        var log = new TextBox { Name = "log", Dock = DockStyle.Fill, Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Both,
            WordWrap = false, BackColor = Theme.Surface, ForeColor = Theme.Muted, BorderStyle = BorderStyle.None, Font = new Font("Consolas", 10) };
        page.Controls.Add(log); page.Controls.Add(bar); BuildActivityRefresh();
    }
    void BuildActivityRefresh()
    {
        if (page.Controls.Find("log", true).FirstOrDefault() is not TextBox log) return;
        try
        {
            using var stream = new FileStream(store.LogPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            if (stream.Length > 96000) stream.Seek(-96000, SeekOrigin.End);
            using var reader = new StreamReader(stream); if (stream.Position > 0) reader.ReadLine();
            log.Text = reader.ReadToEnd(); log.SelectionStart = log.TextLength; log.ScrollToCaret();
        }
        catch (IOException) { log.Text = "No diagnostics yet. Start the proxy to create its local log."; }
    }
    void BuildCompatibility()
    {
        subtitle.Text = "Automated evidence and live T3 Code verification are tracked separately.";
        var coverage = new ListView { Dock = DockStyle.Fill, View = View.Details, FullRowSelect = true,
            BackColor = Theme.Surface, ForeColor = Theme.Text, BorderStyle = BorderStyle.None,
            HeaderStyle = ColumnHeaderStyle.Nonclickable, ShowItemToolTips = true };
        coverage.Columns.Add("Feature", 250); coverage.Columns.Add("Automated evidence", 545); coverage.Columns.Add("Live check", 95);
        using var csv = new Microsoft.VisualBasic.FileIO.TextFieldParser(new StringReader(Store.Resource("compatibility.csv")));
        csv.SetDelimiters(","); csv.HasFieldsEnclosedInQuotes = true; csv.ReadFields();
        var groups = new Dictionary<string, ListViewGroup>();
        while (!csv.EndOfData)
        {
            var fields = csv.ReadFields(); if (fields is not { Length: >= 5 }) continue;
            if (!groups.TryGetValue(fields[0], out var group)) { group = new(fields[0]); groups.Add(fields[0], group); coverage.Groups.Add(group); }
            coverage.Items.Add(new ListViewItem([fields[1], fields[4], fields[3]], group) { ToolTipText = fields[2] });
        }
        page.Controls.Add(coverage);
        var hint = Paragraph("Live T3 Code certification is pending. Hover over a feature for its acceptance requirement. A redesigned dashboard does not establish full provider or orchestration compatibility.", 54);
        hint.Dock = DockStyle.Top; page.Controls.Add(hint);
    }
    void BuildSettings()
    {
        subtitle.Text = "Local to your Windows user. No proxy-service account required.";
        var stack = Stack();
        var startup = new SurfacePanel { Height = 146 };
        startup.Controls.Add(Title("Background startup", 22, 18));
        var check = new CheckBox { Text = "Start daemon at Windows sign-in", Checked = store.Autostart, ForeColor = Theme.Text,
            AutoSize = true, Location = new Point(25, 66), BackColor = Theme.Surface };
        check.CheckedChanged += (_, _) => { try { store.SetAutostart(check.Checked); note.Text = check.Checked ? "Windows sign-in startup enabled." : "Windows sign-in startup disabled."; } catch (Exception error) { note.Text = error.Message; } };
        startup.Controls.Add(check); startup.Controls.Add(new Label { Text = "Runs independently of this window. Your laptop can still sleep normally.", ForeColor = Theme.Muted, Location = new Point(25, 104), Size = new Size(800, 24) });
        AddStack(stack, startup);
        AddStack(stack, InfoCard("Private local storage", "Credentials and keys are restricted to your Windows user, SYSTEM and Administrators. Quota history stores hashed account identities, never tokens or emails.", "Open data folder", () => Process.Start(new ProcessStartInfo("explorer.exe", store.Root) { UseShellExecute = true }), 162));
        AddStack(stack, InfoCard("History and privacy", "Quota observations are retained for 30 days, with a bounded journal. Emails are hidden on every app launch. Usage endpoints are polled every five minutes without making model inference calls.", "Open quota management", () => Navigate("Quota Management"), 162));
    }

    FlowLayoutPanel Stack()
    {
        var stack = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink,
            FlowDirection = FlowDirection.TopDown, WrapContents = false, Margin = Padding.Empty, Padding = Padding.Empty };
        page.Controls.Add(stack);
        void SizeItems() { foreach (Control c in stack.Controls) c.Width = Math.Max(300, page.ClientSize.Width - SystemInformation.VerticalScrollBarWidth - 3); }
        EventHandler resize = (_, _) => { if (!stack.IsDisposed) SizeItems(); };
        page.Resize += resize; stack.Disposed += (_, _) => page.Resize -= resize;
        stack.ControlAdded += (_, _) => SizeItems(); return stack;
    }
    static void AddStack(FlowLayoutPanel stack, Control control) { control.Margin = new Padding(0, 0, 0, 18); stack.Controls.Add(control); }
    static Label Paragraph(string text, int height) => new() { Text = text, Height = height, ForeColor = Theme.Muted, Font = Theme.Font(9), Padding = new Padding(2, 6, 12, 0) };
    static Label Title(string text, int x, int y) => new() { Text = text, Font = Theme.Font(14, true), Location = new Point(x, y), Size = new Size(850, 34), AutoEllipsis = true };
    SurfacePanel InfoCard(string title, string description, string action, Action click, int height = 152)
    {
        var card = new SurfacePanel { Height = height };
        var text = new Label { Text = description, ForeColor = Theme.Muted, Location = new Point(25, 57), Height = 45, AutoEllipsis = true };
        card.Controls.Add(Title(title, 22, 16)); card.Controls.Add(text);
        card.Resize += (_, _) => { text.Width = Math.Max(200, card.Width - 50); foreach (var label in card.Controls.OfType<Label>().Where(l => l != text)) label.Width = card.Width - 48; };
        var button = Button(action, () => { click(); return Task.CompletedTask; }, width: Math.Max(165, TextRenderer.MeasureText(action, Font).Width + 30)); button.Location = new Point(24, 104);
        card.Controls.Add(button); return card;
    }
    void AddMessage(string title, string description)
    {
        var stack = Stack(); AddStack(stack, InfoCard(title, description, "View accounts", () => Navigate("Accounts"), 180));
    }
    ActionButton Button(string text, Func<Task> click, bool primary = false, int width = 150)
    {
        var button = new ActionButton { Text = text, Width = width, BackColor = primary ? Theme.Text : Theme.Raised, ForeColor = primary ? Color.Black : Theme.Text };
        button.Click += async (_, _) => await Busy(click); actions.Add(button); return button;
    }
    async Task Busy(Func<Task> action)
    {
        if (busy) return; busy = true; actions.ForEach(b => b.Enabled = false); UseWaitCursor = true;
        try { await action(); }
        catch (Exception error) { if (!IsDisposed) note.Text = error.Message; }
        finally { if (!IsDisposed) { busy = false; actions.ForEach(b => b.Enabled = true); UseWaitCursor = false; } }
    }
    async Task PollStatus()
    {
        try { var state = JsonSerializer.Deserialize<DaemonState>(await Supervisor.Send(store, "status")); phase = state?.Phase ?? "Stopped"; }
        catch (Exception e) when (e is IOException or TimeoutException or OperationCanceledException) { phase = "Stopped"; }
        if (!IsDisposed) ShowStatus();
    }
    void ShowStatus() { status.Text = phase == "Ready" ? "●  Proxy running" : "○  Proxy " + phase.ToLowerInvariant(); status.ForeColor = phase == "Ready" ? Theme.Green : Theme.Muted; }
    async Task RefreshData(bool requestQuotas)
    {
        if (polling) return; polling = true;
        try
        {
            await PollStatus(); if (IsDisposed) return;
            if (phase != "Ready") { if (requestQuotas) note.Text = "Start the proxy to connect accounts and refresh quotas."; return; }
            using var api = new Api(store); using var data = await api.Get("/credentials");
            var updated = AccountInfo.ReadAll(data.RootElement);
            var writeTime = File.GetLastWriteTimeUtc(QuotaJournal.PathFor(store));
            var nextJournal = writeTime != journalWriteTime ? QuotaJournal.Load(store) : journal;
            journalWriteTime = writeTime;
            var changed = !updated.SequenceEqual(credentials) || nextJournal.UpdatedAt != journal.UpdatedAt;
            if (IsDisposed) return;
            credentials.Clear(); credentials.AddRange(updated); journal = nextJournal;
            if (requestQuotas) { await Supervisor.Send(store, "refresh-quotas"); note.Text = "Quota refresh requested. Results appear here when collection completes."; }
            if (changed || requestQuotas) RenderPage();
            if (!requestQuotas && changed && journal.UpdatedAt != default)
                note.Text = $"Quota observations updated {journal.UpdatedAt.ToLocalTime():h:mm tt}. Closing this window leaves collection running.";
        }
        catch (Exception e) when (e is HttpRequestException or IOException or JsonException or OperationCanceledException)
        { if (!IsDisposed) note.Text = "Could not refresh from the local proxy. Check Activity for diagnostics."; }
        finally { polling = false; }
    }
    async Task ToggleAccount()
    {
        if (Selected is not { } account) { await SelectAccount(); return; }
        if (!account.Disabled && MessageBox.Show(this, "Disabling an account can disconnect its active requests. Continue?", "Disable account", MessageBoxButtons.OKCancel) != DialogResult.OK) return;
        using var api = new Api(store); using var result = await api.Patch("/credentials/status", new { name = account.Name, disabled = !account.Disabled });
        await RefreshData(true);
    }
    async Task SignIn(AccountInfo? account)
    {
        if (account is not null && account.Provider != "codex") { note.Text = "Desktop sign-in currently supports Codex / ChatGPT accounts."; return; }
        using var api = new Api(store);
        var route = "/oauth/auth-url?provider=codex" + (account == null ? "" : "&name=" + Uri.EscapeDataString(account.Name));
        JsonDocument response;
        try { response = await api.Get(route + "&is_webui=true"); } catch (HttpRequestException) { response = await api.Get(route); }
        using var login = response;
        if (!Uri.TryCreate(Api.Text(response.RootElement, "url"), UriKind.Absolute, out var authorization) || authorization.Scheme != "https" ||
            !new[] { "auth.openai.com", "auth0.openai.com" }.Contains(authorization.Host)) throw new InvalidDataException("Proxy returned an unexpected OpenAI authorization address.");
        using var dialog = new LoginForm(store, authorization, Api.Text(response.RootElement, "state")); dialog.ShowDialog(this); await RefreshData(true);
    }

    protected override void OnHandleCreated(EventArgs e) { base.OnHandleCreated(e); NativeTheme.Apply(this); }
}
