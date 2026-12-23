using System.Diagnostics;
using System.Text.Json;

namespace MProx;

internal sealed partial class MainForm : Form
{
    readonly Store store;
    readonly Panel body = new(), page = new();
    readonly Label heading = new(), subtitle = new(), status = new(), note = new();
    readonly FlowLayoutPanel filters = new();
    readonly Panel toolbar = new();
    readonly Dictionary<string, ActionButton> navigation = [];
    readonly List<Button> actions = [];
    readonly System.Windows.Forms.Timer timer = new() { Interval = 5000 };
    readonly ActionButton privacy = new(), refresh = new();
    ActionButton? startProxy;
    LinkLabel? stopProxy;
    readonly List<AccountInfo> credentials = [];
    readonly CancellationTokenSource lifetime = new();
    readonly SemaphoreSlim refreshing = new(1, 1);
    QuotaJournal journal = QuotaJournal.Empty;
    DateTime journalWriteTime;
    DataGridView? grid;
    string currentPage = "Quota Management", filter = "All", phase = "Checking";
    int burnHours = 3, rangeDays = 7, shift;
    double usage = 1;
    bool busy, polling, showEmails, projection = true, drain, byAccount;
    readonly bool captureMode;
    readonly List<QuotaCard> quotaCards = [];
    readonly List<Action> quotaSync = [];
    Dictionary<(string Provider, string Kind), PoolView> pools = [];
    (QuotaJournal Journal, int Credentials, int Burn)? poolKey;
    int credentialsVersion;
    internal int PageBuilds { get; private set; }
    internal int PoolComputations { get; private set; }

    internal MainForm(Store store, bool captureMode = false)
    {
        this.store = store; this.captureMode = captureMode;
        Text = "mProx"; Font = Theme.Font(); BackColor = Theme.Background; ForeColor = Theme.Text;
        using (var icon = typeof(MainForm).Assembly.GetManifestResourceStream("mprox.ico")) Icon = new Icon(icon!);
        AutoScaleMode = AutoScaleMode.Dpi; ClientSize = new Size(1440, 900); MinimumSize = new Size(900, 650);
        StartPosition = FormStartPosition.CenterScreen;
        SetStyle(ControlStyles.OptimizedDoubleBuffer, true);
        var sidebar = new Panel { Dock = DockStyle.Left, Width = 236, Padding = new Padding(14, 22, 14, 18), BackColor = Theme.Background };
        Controls.Add(body); Controls.Add(sidebar);
        body.Dock = DockStyle.Fill; body.Padding = new Padding(24, 22, 24, 14);
        var logo = new PixelLogo { Name = "logo", Location = new Point(20, 22), Size = new Size(32, 32) };
        var brand = new Label { Text = "mProx", Font = Theme.Font(14, true), Location = new Point(60, 24), Size = new Size(150, 30) };
        sidebar.Controls.Add(logo); sidebar.Controls.Add(brand);
        var menu = new FlowLayoutPanel { Location = new Point(12, 82), Width = 212, Height = 470, FlowDirection = FlowDirection.TopDown, WrapContents = false };
        sidebar.Controls.Add(menu);
        foreach (var (name, glyph, gap) in new[] { ("Dashboard", "\uE80F", 2), ("Accounts", "\uE716", 2), ("Quota Management", "\uE9D2", 18),
            ("Connect", "\uE71B", 2), ("Activity", "\uE81C", 2), ("Compatibility", "\uE73E", 18), ("Settings", "\uE713", 2) })
        {
            var nav = new ActionButton { Text = name, Glyph = glyph, Navigation = true, Width = 212, Height = 40, Font = Theme.Font(10.5f),
                BackColor = Theme.Background, ForeColor = Theme.Muted, Margin = new Padding(0, 0, 0, gap) };
            nav.Click += (_, _) => Navigate(name); navigation.Add(name, nav); menu.Controls.Add(nav);
        }
        var daemon = new SurfacePanel { Dock = DockStyle.Bottom, Height = 146, Padding = new Padding(12), BackColor = Theme.Surface };
        status.SetBounds(14, 14, 180, 24); status.Font = Theme.Font(9.5f, true); status.Text = "●  Checking proxy";
        var local = new Label { Text = "Local daemon  ·  127.0.0.1", ForeColor = Theme.Muted, Font = Theme.Font(8.5f), Location = new Point(14, 40), Size = new Size(180, 20) };
        var start = Button("Start proxy", async () => { await Supervisor.Start(store); await RefreshData(true); }, true); start.SetBounds(14, 70, 178, 34);
        var stop = new LinkLabel { Text = "Stop proxy", LinkColor = Theme.Muted, ActiveLinkColor = Theme.Text, AutoSize = true, Location = new Point(72, 113), Font = Theme.Font(9) };
        startProxy = start; stopProxy = stop;
        stop.LinkClicked += async (_, _) => await Busy(async () => {
            if (MessageBox.Show(this, "Stop the proxy? Active model requests will disconnect.", "Stop proxy", MessageBoxButtons.OKCancel) == DialogResult.OK)
            { await Supervisor.Send(store, "stop"); await PollStatus(); }
        });
        daemon.Controls.AddRange([status, local, start, stop]); sidebar.Controls.Add(daemon);

        var header = new Panel { Name = "header", Dock = DockStyle.Top, Height = 86 };
        heading.SetBounds(0, 4, 400, 40); heading.Font = Theme.Display(19); heading.AutoSize = true; heading.SendToBack();
        subtitle.SetBounds(2, 16, 700, 24); subtitle.ForeColor = Theme.Muted; subtitle.Font = Theme.Font(10.5f); subtitle.AutoEllipsis = true;
        privacy.Text = "Show emails"; privacy.Glyph = "\uE7B3"; privacy.Height = 38; privacy.BackColor = Theme.Raised; privacy.Width = privacy.Preferred;
        privacy.Click += (_, _) => { showEmails = !showEmails; privacy.Text = showEmails ? "Hide emails" : "Show emails"; privacy.Glyph = showEmails ? "\uED1A" : "\uE7B3"; privacy.Width = privacy.Preferred; LayoutHeader(header); RenderPage(); };
        refresh.Text = "Refresh"; refresh.Glyph = "\uE72C"; refresh.Height = 38; refresh.BackColor = Theme.Text; refresh.ForeColor = Color.Black; refresh.Width = refresh.Preferred;
        refresh.Click += async (_, _) => { refresh.Enabled = false; try { await RefreshData(true); } finally { if (!IsDisposed) refresh.Enabled = !busy; } }; actions.Add(refresh);
        header.Controls.AddRange([heading, subtitle, privacy, refresh]);
        header.Resize += (_, _) => LayoutHeader(header);
        heading.TextChanged += (_, _) => LayoutHeader(header);
        filters.Dock = DockStyle.Top; filters.AutoSize = true; filters.AutoSizeMode = AutoSizeMode.GrowAndShrink; filters.WrapContents = true; filters.Padding = new Padding(0, 2, 0, 10);
        toolbar.Name = "quotaToolbar"; toolbar.Dock = DockStyle.Top; toolbar.Height = 54;
        toolbar.Resize += (_, _) => LayoutToolbar();
        note.Dock = DockStyle.Bottom; note.Height = 26; note.ForeColor = Theme.Muted; note.Font = Theme.Font(9); note.TextAlign = ContentAlignment.BottomLeft;
        note.Text = "Closing this window leaves the proxy running. Account data stays on this Windows user profile.";
        page.Name = "page"; page.Dock = DockStyle.Fill; page.AutoScroll = true;
        body.Controls.Add(page); body.Controls.Add(toolbar); body.Controls.Add(filters); body.Controls.Add(header); body.Controls.Add(note);
        timer.Tick += async (_, _) => {
            if (!busy && !polling) await RefreshData(false);
            if (IsDisposed) return;
            foreach (var card in quotaCards) { card.Now = DateTimeOffset.UtcNow; card.Invalidate(); }
        };
        Shown += async (_, _) => {
            if (captureMode) return;
            var area = Screen.FromControl(this).WorkingArea;
            Size = new Size(Math.Min(Width, area.Width), Math.Min(Height, area.Height));
            Location = new Point(area.Left + (area.Width - Width) / 2, area.Top + (area.Height - Height) / 2);
            await LoadInitialHistory();
            if (IsDisposed) return;
            timer.Start(); await RefreshData(false);
        };
        FormClosed += (_, _) => { timer.Dispose(); lifetime.Cancel(); };
        Navigate(currentPage); ShowStatus();
    }

    internal void LoadPreview(IEnumerable<AccountInfo> accounts, QuotaJournal data, string targetPage = "Quota Management", int width = 1440)
    {
        // Used only by the off-screen test harness; production has no sample-data fallback.
        credentials.Clear(); credentials.AddRange(accounts); credentialsVersion++; journal = data; phase = "Ready";
        ClientSize = new Size(width, 960); Navigate(targetPage); ShowStatus();
    }

    internal async Task LoadInitialHistory()
    {
        try { await refreshing.WaitAsync(lifetime.Token); } catch (OperationCanceledException) { return; }
        try
        {
            var accounts = credentials.ToList(); var version = credentialsVersion; var burn = burnHours;
            var loaded = await Task.Run(() => {
                var writeTime = File.GetLastWriteTimeUtc(QuotaJournal.PathFor(store));
                var data = QuotaJournal.Load(store);
                return (Journal: data, WriteTime: writeTime, Pools: ComputePools(data, accounts, burn, DateTimeOffset.UtcNow));
            }, lifetime.Token);
            if (IsDisposed) return;
            journal = loaded.Journal; journalWriteTime = loaded.WriteTime;
            if (version == credentialsVersion && burn == burnHours)
            {
                pools = loaded.Pools; poolKey = (journal, credentialsVersion, burn); PoolComputations++;
            }
            else poolKey = null;
            RenderPage();
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException or OperationCanceledException)
        {
            if (!IsDisposed && error is not OperationCanceledException) note.Text = "Could not load quota history. Refresh to try again.";
        }
        finally { refreshing.Release(); }
    }

    void LayoutHeader(Panel header)
    {
        refresh.Location = new Point(header.Width - refresh.Width, 6); privacy.Location = new Point(refresh.Left - privacy.Width - 10, 6);
        subtitle.SetBounds(2, 48, Math.Max(0, header.Width - 4), 24);
    }
    void LayoutToolbar()
    {
        if (toolbar.Controls.Count < 2) return;
        Control left = toolbar.Controls[0], right = toolbar.Controls[1];
        left.MaximumSize = new Size(toolbar.Width, 0); right.MaximumSize = new Size(toolbar.Width, 0);
        left.Size = left.GetPreferredSize(new Size(toolbar.Width, 0)); right.Size = right.GetPreferredSize(new Size(toolbar.Width, 0));
        left.Location = new Point(0, 4);
        // The date controls wrap below the analysis controls at narrow widths.
        if (left.Width + right.Width + 16 <= toolbar.Width) { right.Location = new Point(toolbar.Width - right.Width, 4); toolbar.Height = 54; }
        else { right.Location = new Point(0, left.Bottom + 8); toolbar.Height = right.Bottom + 10; }
    }

    void Navigate(string name)
    {
        if (currentPage != name) page.AutoScrollPosition = Point.Empty;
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
        var firstRow = grid?.FirstDisplayedScrollingRowIndex ?? -1;
        var focusedName = ActiveControl?.ContainsFocus == true ? ActiveControl.Name : "";
        var scroll = page.AutoScrollPosition;
        PageBuilds++; quotaCards.Clear(); quotaSync.Clear();
        page.SuspendLayout(); page.AutoScrollPosition = Point.Empty; Clear(page); grid = null; Clear(filters); Clear(toolbar);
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
        page.AutoScrollPosition = new Point(-scroll.X, -scroll.Y);
        if (grid != null && firstRow >= 0 && firstRow < grid.RowCount) grid.FirstDisplayedScrollingRowIndex = firstRow;
        if (!string.IsNullOrEmpty(focusedName)) Controls.Find(focusedName, true).FirstOrDefault()?.Focus();
        NativeTheme.ApplyControls(page);
    }
    void BuildFilters()
    {
        var providers = new[] { "All", "codex", "claude" }.Concat(credentials.Select(a => a.Provider)).Distinct().ToList();
        if (!providers.Contains(filter)) filter = "All";
        foreach (var provider in providers)
        {
            var count = provider == "All" ? credentials.Count : credentials.Count(a => a.Provider == provider);
            var chip = new ActionButton { Name = "filter-" + provider, Text = provider == "All" ? "All" : QuotaMath.ProviderName(provider), Badge = count.ToString(), Flat = true, Height = 38,
                Glyph = provider == "All" ? "\uE80A" : "", Picture = provider == "All" ? null : Theme.ProviderIcon(provider, 16),
                Selected = provider == filter, BackColor = Theme.Background, ForeColor = provider == filter ? Theme.Text : Color.FromArgb(200, 200, 200), Margin = new Padding(0, 0, 4, 0) };
            chip.Width = chip.Preferred;
            chip.Click += (_, _) => { filter = provider; RenderPage(); }; filters.Controls.Add(chip);
        }
    }
    IEnumerable<AccountInfo> Filtered => credentials.Where(a => filter == "All" || a.Provider == filter);
    static Dictionary<(string Provider, string Kind), PoolView> ComputePools(QuotaJournal data, IReadOnlyList<AccountInfo> accounts, int burn, DateTimeOffset now) =>
        new[] { "codex", "claude" }.SelectMany(provider => new[] { "Session", "Weekly" }.Select(kind => (provider, kind)))
            .ToDictionary(key => key, key => QuotaMath.Pool(data, accounts.Where(a => a.Provider == key.provider), key.kind, now, burn));
    PoolView PoolFor(string provider, string kind)
    {
        if (poolKey != (journal, credentialsVersion, burnHours))
        {
            pools = ComputePools(journal, credentials.ToList(), burnHours, DateTimeOffset.UtcNow);
            poolKey = (journal, credentialsVersion, burnHours); PoolComputations++;
        }
        return pools[(provider, kind)];
    }
    (DateTimeOffset Start, DateTimeOffset End) QuotaRange(DateTimeOffset now)
    {
        var start = now.AddHours(-rangeDays * 24 * .3).AddDays(shift * rangeDays);
        return (start, start.AddDays(rangeDays));
    }
    static void Toggle(ActionButton button, bool on)
    {
        var color = on ? Theme.Text : Theme.Muted;
        if (button.Selected == on && button.ForeColor == color) return;
        button.Selected = on; button.ForeColor = color; button.Invalidate();
    }
    void ApplyQuota()
    {
        if (IsDisposed || currentPage != "Quota Management") return;
        var now = DateTimeOffset.UtcNow; var (start, end) = QuotaRange(now); var scroll = page.AutoScrollPosition;
        foreach (var sync in quotaSync) sync();
        foreach (var card in quotaCards)
        {
            card.Pool = PoolFor(card.Provider, card.Pool.Kind); card.ObservedAt = journal.UpdatedAt; card.Now = now;
            card.Start = start; card.End = end; card.RangeDays = rangeDays; card.BurnHours = burnHours; card.Projection = projection;
            card.DrainView = drain; card.Usage = usage; card.ShowAccounts = byAccount; card.Invalidate();
        }
        LayoutToolbar();
        if (page.AutoScrollPosition != scroll) page.AutoScrollPosition = new Point(-scroll.X, -scroll.Y);
    }
    void BuildQuota()
    {
        var left = new FlowLayoutPanel { AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, WrapContents = true, Height = 44 };
        var right = new FlowLayoutPanel { AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, WrapContents = true, Height = 44 };
        ActionButton Segment(SegmentPanel group, string label, Func<bool> selected, Action choose)
        {
            var b = new ActionButton { Name = "quota-" + label, Text = label, Height = 34, Flat = true, BackColor = group.BackColor, Margin = new Padding(0, 0, 2, 0) };
            b.Width = Math.Max(44, b.Preferred - 4); b.Click += (_, _) => { choose(); ApplyQuota(); }; group.Controls.Add(b);
            quotaSync.Add(() => Toggle(b, selected())); return b;
        }
        void Caption(FlowLayoutPanel host, string text) => host.Controls.Add(new Label { Text = text, AutoSize = true, ForeColor = Theme.Muted, Margin = new Padding(2, 11, 8, 0) });
        ActionButton Menu(FlowLayoutPanel host, Func<string> text, string name, IEnumerable<(string Label, Func<bool> Checked, Action Choose)> items)
        {
            var menu = new ContextMenuStrip { Renderer = new DarkMenuRenderer(), ShowImageMargin = true, Font = Theme.Font(10) };
            var entries = new List<(ToolStripMenuItem Item, Func<bool> Checked)>();
            foreach (var (label, check, choose) in items)
            {
                if (label == "-") { menu.Items.Add(new ToolStripSeparator()); continue; }
                var item = new ToolStripMenuItem(label) { Padding = new Padding(0, 3, 0, 3) };
                item.Click += (_, _) => { choose(); ApplyQuota(); }; menu.Items.Add(item); entries.Add((item, check));
            }
            var b = new ActionButton { Text = text(), Name = name, Dropdown = true, Menu = menu, Height = 36, BackColor = Color.FromArgb(17, 17, 17), Margin = new Padding(0, 1, 12, 0) };
            b.Width = b.Preferred; b.Disposed += (_, _) => menu.Dispose(); host.Controls.Add(b);
            quotaSync.Add(() => {
                var label = text(); if (b.Text != label) { b.Text = label; b.Width = b.Preferred; b.Invalidate(); }
                foreach (var (item, check) in entries) item.Checked = check();
            });
            return b;
        }

        var mode = new SegmentPanel(); left.Controls.Add(mode);
        Segment(mode, "Remaining", () => !drain, () => drain = false); Segment(mode, "Drain rate", () => drain, () => drain = true);
        var burnGroup = new FlowLayoutPanel { AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, WrapContents = false, Margin = Padding.Empty };
        left.Controls.Add(burnGroup); Caption(burnGroup, "Burn rate");
        var burn = new SegmentPanel(); burnGroup.Controls.Add(burn);
        foreach (var hours in new[] { 1, 3, 6 }) Segment(burn, $"{hours}h", () => burnHours == hours, () => burnHours = hours);
        var futureGroup = new FlowLayoutPanel { AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, WrapContents = false, Margin = Padding.Empty };
        left.Controls.Add(futureGroup); Caption(futureGroup, "Future usage");
        var usages = new[] { ("Same as now", 1.0), ("Half as much", .5), ("50% more", 1.5), ("Double", 2.0) };
        Menu(futureGroup, () => projection ? usages.First(u => u.Item2 == usage).Item1 : "Hidden", "usage",
            usages.Select(u => (u.Item1, (Func<bool>)(() => projection && usage == u.Item2), (Action)(() => { usage = u.Item2; projection = true; })))
                .Append(("-", () => false, () => { })).Append(("Hide projection", () => !projection, () => projection = false)));
        var accountsToggle = new ActionButton { Name = "quota-accounts", Text = "By account", Height = 36, BackColor = Color.FromArgb(17, 17, 17), Margin = new Padding(0, 1, 0, 0) };
        accountsToggle.Width = accountsToggle.Preferred; accountsToggle.Click += (_, _) => { byAccount = !byAccount; ApplyQuota(); };
        quotaSync.Add(() => Toggle(accountsToggle, byAccount));
        left.Controls.Add(accountsToggle);

        string DateText(DateTimeOffset at) => rangeDays == 1 ? at.ToLocalTime().ToString("MMM d, h tt") : at.ToLocalTime().ToString("MMM d");
        Menu(right, () => { var (start, end) = QuotaRange(DateTimeOffset.UtcNow); return $"{DateText(start)} to {DateText(end)}"; }, "range",
            new[] { ("24 hours", 1), ("7 days", 7), ("14 days", 14) }.Select(r => (r.Item1, (Func<bool>)(() => rangeDays == r.Item2), (Action)(() => { rangeDays = r.Item2; shift = 0; }))));
        ActionButton Nav(string text, string glyph, Action act, int width)
        {
            var b = new ActionButton { Text = text, Glyph = glyph, Height = 36, Flat = text.Length == 0, BackColor = Color.FromArgb(17, 17, 17), Width = width, Margin = new Padding(0, 1, 6, 0) };
            b.Click += (_, _) => { act(); ApplyQuota(); }; right.Controls.Add(b); return b;
        }
        Nav("", "\uE76B", () => shift--, 36).Name = "quota-previous";
        var today = Nav("Today", "", () => shift = 0, 72); quotaSync.Add(() => { if (today.Selected != (shift == 0)) { today.Selected = shift == 0; today.Invalidate(); } });
        var next = Nav("", "\uE76C", () => shift++, 36); next.Name = "quota-next"; next.Margin = Padding.Empty;
        toolbar.Controls.Add(left); toolbar.Controls.Add(right);

        if (filter is not ("All" or "codex" or "claude")) { ApplyQuota(); AddMessage("Quota support", "This provider's credentials are visible in Accounts. Quota collection supports ChatGPT and Claude accounts."); return; }
        var stack = Stack();
        foreach (var provider in (filter == "All" ? new[] { "codex", "claude" }.Where(p => p == "codex" || credentials.Any(a => a.Provider == p)) : new[] { filter }))
        foreach (var kind in new[] { "Session", "Weekly" })
        {
            var card = new QuotaCard { Name = $"quota-{provider}-{kind}", Provider = provider, Pool = PoolFor(provider, kind) };
            quotaCards.Add(card); AddStack(stack, card);
        }
        ApplyQuota();
        AddStack(stack, Paragraph("Each enabled account contributes up to 100 percentage points per window. Blue always marks Codex and orange always marks Claude; stacked shades are accounts within one provider. Totals describe reported limits; they do not combine Business credits or guarantee interchangeable capacity. Projections assume the selected usage and repeat each reported window length. History is kept locally for 30 days.", 58));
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
        var actionsBar = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, WrapContents = true, Padding = new Padding(0, 0, 0, 14) };
        actionsBar.Controls.Add(Button("Add ChatGPT account", () => SignIn(AccountProvider.Codex), true, 197));
        actionsBar.Controls.Add(Button("Add Claude account", () => SignIn(AccountProvider.Claude), width: 185));
        actionsBar.Controls.Add(Button("Enable / disable", ToggleAccount, width: 153));
        actionsBar.Controls.Add(Button("Sign in again", () => Selected is { } account ? SignIn(AccountProvider.For(account.Provider), account) : SelectAccount(), width: 132));
        var table = new DataGridView { Dock = DockStyle.Fill, BackgroundColor = Theme.Surface, BorderStyle = BorderStyle.None,
            ReadOnly = true, AllowUserToAddRows = false, AllowUserToDeleteRows = false, AllowUserToResizeRows = false,
            MultiSelect = false, SelectionMode = DataGridViewSelectionMode.FullRowSelect, RowHeadersVisible = false,
            AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill, ColumnHeadersHeight = 47, RowTemplate = { Height = 78 },
            EnableHeadersVisualStyles = false, GridColor = Theme.Border, CellBorderStyle = DataGridViewCellBorderStyle.SingleHorizontal,
            ColumnHeadersBorderStyle = DataGridViewHeaderBorderStyle.None };
        table.DefaultCellStyle = new() { BackColor = Theme.Surface, ForeColor = Theme.Text, SelectionBackColor = Theme.Raised,
            SelectionForeColor = Theme.Text, Padding = new Padding(12, 10, 8, 10), WrapMode = DataGridViewTriState.True, Font = Theme.Font(10) };
        table.ColumnHeadersDefaultCellStyle = new() { BackColor = Theme.Surface, ForeColor = Theme.Muted, SelectionBackColor = Theme.Surface,
            SelectionForeColor = Theme.Muted, Padding = new Padding(12), Font = Theme.Font(9) };
        foreach (var title in new[] { "Account", "Status", "Plan", "Session left", "Weekly left" }) table.Columns.Add(title, title);
        table.Columns[0].FillWeight = 160; table.Columns[1].FillWeight = 105;
        foreach (var account in Filtered)
        {
            var index = credentials.IndexOf(account); var reading = journal.Accounts.FirstOrDefault(a => a.Id == account.Id);
            string Window(string kind)
            {
                if (account.Disabled) return "Disabled";
                if (account.Provider is not ("codex" or "claude")) return "Not supported";
                var w = reading?.Windows.FirstOrDefault(w => w.Kind == kind);
                return w is null ? reading?.Status ?? "Not checked" : $"{100 - w.Used:0.#}%" +
                    (w.ResetAt > 0 ? $"\nResets {DateTimeOffset.FromUnixTimeSeconds(w.ResetAt).ToLocalTime():ddd h:mm tt}" : "") +
                    (journal.UpdatedAt < DateTimeOffset.UtcNow.AddMinutes(-15) || w.ResetAt <= DateTimeOffset.UtcNow.ToUnixTimeSeconds() ? " · stale" : "");
            }
            var row = table.Rows[table.Rows.Add(account.Display(showEmails, index) + "\n" + QuotaMath.ProviderName(account.Provider),
                account.Status.Length > 0 ? account.Status : "Connected", reading?.Plan.Length > 0 ? reading.Plan : account.Plan.Length > 0 ? account.Plan : "Not reported",
                Window("Session"), Window("Weekly"))]; row.Tag = account;
            if (account.Disabled) row.DefaultCellStyle.ForeColor = Theme.Muted;
            if (account.Id == selected) { row.Selected = true; table.CurrentCell = row.Cells[0]; }
        }
        grid = table;
        var hint = Paragraph(credentials.Count == 0 ? "No accounts connected. Start the proxy, then add a ChatGPT or Claude account. Provider sign-in opens in your browser; management stays here." :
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
        key.Location = new Point(206, 108); hub.Controls.Add(key);
        hub.Resize += (_, _) => {
            var first = hub.Controls.OfType<Button>().First();
            key.Location = new Point(first.Right + 12, first.Top);
        };
        AddStack(stack, hub);
        AddStack(stack, InfoCard("Claude Code connection", "Add a Claude account in Accounts, then set these environment variables on your Claude Code provider or shell. Choose a Claude model available to your account.", "Copy Claude environment", () => Clipboard.SetText(store.ClaudeEnvironment), 178));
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
        AddStack(stack, BuildUpdates());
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
    static Label Paragraph(string text, int height)
    {
        var label = new Label { Text = text, Height = height, ForeColor = Theme.Muted, Font = Theme.Font(9), Padding = new Padding(2, 6, 12, 0) };
        label.SizeChanged += (_, _) => {
            var needed = Math.Max(height, TextRenderer.MeasureText(text, label.Font, new Size(Math.Max(1, label.Width - label.Padding.Horizontal), int.MaxValue), TextFormatFlags.WordBreak).Height + label.Padding.Vertical + 4);
            if (label.Height != needed) label.Height = needed;
        };
        return label;
    }
    static Label Title(string text, int x, int y) => new() { Text = text, Font = Theme.Font(14, true), Location = new Point(x, y), Size = new Size(850, 34), AutoEllipsis = true };
    SurfacePanel InfoCard(string title, string description, string action, Action click, int height = 152)
    {
        var card = new SurfacePanel { Height = height };
        var text = new Label { Text = description, ForeColor = Theme.Muted, Location = new Point(25, 57), Height = 45, AutoEllipsis = true };
        var titleLabel = Title(title, 22, 16);
        card.Controls.Add(titleLabel); card.Controls.Add(text);
        var button = Button(action, () => { click(); return Task.CompletedTask; }, width: Math.Max(165, TextRenderer.MeasureText(action, Font).Width + 30)); button.Location = new Point(24, 104);
        card.Resize += (_, _) => {
            var width = Math.Max(200, card.Width - 50);
            titleLabel.Width = width;
            titleLabel.Height = Math.Max(34, TextRenderer.MeasureText(title, titleLabel.Font, new Size(width, int.MaxValue), TextFormatFlags.WordBreak).Height);
            text.SetBounds(25, titleLabel.Bottom + 8, width, Math.Max(32, TextRenderer.MeasureText(description, text.Font, new Size(width, int.MaxValue), TextFormatFlags.WordBreak).Height + 4));
            button.Top = text.Bottom + 14;
            var required = Math.Max(height, button.Bottom + 22);
            if (card.Height != required) card.Height = required;
        };
        card.Controls.Add(button); return card;
    }
    void AddMessage(string title, string description)
    {
        var stack = Stack(); AddStack(stack, InfoCard(title, description, "View accounts", () => Navigate("Accounts"), 180));
    }
    ActionButton Button(string text, Func<Task> click, bool primary = false, int width = 150)
    {
        var button = new ActionButton { Name = "action-" + text, Text = text, Width = width, Enabled = !busy, BackColor = primary ? Theme.Text : Theme.Raised, ForeColor = primary ? Color.Black : Theme.Text, Margin = new Padding(0, 0, 8, 8) };
        button.Click += async (_, _) => await Busy(click); actions.Add(button); return button;
    }
    async Task Busy(Func<Task> action)
    {
        if (busy) { note.Text = "An account or proxy operation is still in progress."; return; }
        busy = true; actions.ForEach(b => b.Enabled = false); ShowStatus();
        try { await action(); }
        catch (Exception error) { if (!IsDisposed) note.Text = error.Message; }
        finally { if (!IsDisposed) { busy = false; actions.ForEach(b => b.Enabled = true); ShowStatus(); } }
    }
    async Task PollStatus()
    {
        try { var state = JsonSerializer.Deserialize<DaemonState>(await Supervisor.Send(store, "status")); phase = state?.Phase ?? "Stopped"; }
        catch (Exception e) when (e is IOException or TimeoutException or OperationCanceledException) { phase = "Stopped"; }
        if (!IsDisposed) ShowStatus();
    }
    void ShowStatus()
    {
        status.Text = phase == "Ready" ? "●  Proxy running" : "○  Proxy " + phase.ToLowerInvariant();
        status.ForeColor = phase == "Ready" ? Theme.Green : Theme.Muted;
        if (startProxy != null) startProxy.Enabled = !busy && phase == "Stopped";
        if (stopProxy != null) stopProxy.Enabled = !busy && phase is "Ready" or "Starting" or "Retrying";
    }
    async Task RefreshData(bool requestQuotas)
    {
        if (!requestQuotas && polling) return;
        try { await refreshing.WaitAsync(lifetime.Token); } catch (OperationCanceledException) { return; }
        polling = true;
        try
        {
            await PollStatus(); if (IsDisposed) return;
            if (phase != "Ready") { if (requestQuotas) note.Text = "Start the proxy to connect accounts and refresh quotas."; return; }
            using var api = new Api(store, lifetime.Token); using var data = await api.Get("/credentials");
            var updated = AccountInfo.ReadAll(data.RootElement);
            var writeTime = File.GetLastWriteTimeUtc(QuotaJournal.PathFor(store));
            var nextJournal = writeTime != journalWriteTime ? await Task.Run(() => QuotaJournal.Load(store), lifetime.Token) : journal;
            journalWriteTime = writeTime;
            var accountsChanged = !updated.SequenceEqual(credentials);
            var changed = accountsChanged || nextJournal.UpdatedAt != journal.UpdatedAt;
            if (changed)
            {
                var burn = burnHours;
                var computed = await Task.Run(() => ComputePools(nextJournal, updated, burn, DateTimeOffset.UtcNow), lifetime.Token);
                if (IsDisposed) return;
                if (accountsChanged) { credentials.Clear(); credentials.AddRange(updated); credentialsVersion++; }
                journal = nextJournal;
                if (burn == burnHours) { pools = computed; poolKey = (journal, credentialsVersion, burn); PoolComputations++; }
                if (accountsChanged || currentPage == "Accounts") RenderPage(); else ApplyQuota();
            }
            if (IsDisposed) return;
            if (requestQuotas) { await Supervisor.Send(store, "refresh-quotas"); if (IsDisposed) return; note.Text = "Quota refresh requested. Results appear here when collection completes."; }
            if (!requestQuotas && changed && journal.UpdatedAt != default)
                note.Text = $"Quota observations updated {journal.UpdatedAt.ToLocalTime():h:mm tt}. Closing this window leaves collection running.";
        }
        catch (Exception e) when (e is HttpRequestException or IOException or JsonException or OperationCanceledException)
        { if (!IsDisposed) note.Text = "Could not refresh from the local proxy. Check Activity for diagnostics."; }
        finally { polling = false; refreshing.Release(); }
    }
    async Task ToggleAccount()
    {
        if (Selected is not { } account) { await SelectAccount(); return; }
        if (!account.Disabled && MessageBox.Show(this, "Disabling an account can disconnect its active requests. Continue?", "Disable account", MessageBoxButtons.OKCancel) != DialogResult.OK) return;
        using var api = new Api(store); using var result = await api.Patch("/credentials/status", new { name = account.Name, disabled = !account.Disabled });
        await RefreshData(true);
    }
    async Task SignIn(AccountProvider provider, AccountInfo? account = null)
    {
        using var api = new Api(store, lifetime.Token);
        var route = "/oauth/auth-url?provider=" + provider.Id + "&is_webui=true" + (account == null ? "" : "&name=" + Uri.EscapeDataString(account.Name));
        using var response = await api.Get(route);
        if (IsDisposed) return;
        var state = Api.Text(response.RootElement, "state");
        try
        {
            var authorization = provider.ValidateAuthorization(Api.Text(response.RootElement, "url"));
            if (string.IsNullOrWhiteSpace(state)) throw new InvalidDataException("Proxy returned an invalid sign-in session.");
            using var dialog = new LoginForm(store, provider, authorization, state); dialog.ShowDialog(this);
        }
        finally
        {
            // Also cancel sessions rejected before the sign-in dialog could be shown.
            if (state.Length > 0) { try { using var result = await api.Delete("/oauth/session?state=" + Uri.EscapeDataString(state)); } catch (HttpRequestException) { } }
        }
        await RefreshData(true);
    }

    protected override void OnHandleCreated(EventArgs e) { base.OnHandleCreated(e); NativeTheme.Apply(this); }
}
