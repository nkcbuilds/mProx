using System.Diagnostics;
using System.Text.Json;

namespace T3Proxy;

internal sealed class MainForm : Form
{
    readonly Store store;
    readonly Label status = new();
    readonly Label note = new();
    readonly DataGridView accounts = new();
    readonly List<Button> actions = [];
    readonly System.Windows.Forms.Timer timer = new() { Interval = 4000 };
    readonly Color background = Color.FromArgb(20, 24, 31);
    readonly Color surface = Color.FromArgb(29, 35, 44);
    readonly Color muted = Color.FromArgb(159, 174, 191);
    bool busy;
    bool polling;

    internal MainForm(Store store)
    {
        this.store = store;
        Text = "T3 Proxy";
        Font = new Font("Segoe UI", 10);
        BackColor = background; ForeColor = Color.FromArgb(237, 242, 247);
        ClientSize = new Size(1080, 730); MinimumSize = new Size(920, 650);
        StartPosition = FormStartPosition.CenterScreen;
        var layout = new TableLayoutPanel { Dock = DockStyle.Fill, Padding = new Padding(30), ColumnCount = 1, RowCount = 5 };
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 100));
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 64));
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 52));
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 35));
        Controls.Add(layout);
        var header = new Panel { Dock = DockStyle.Fill };
        header.Controls.Add(new Label { Text = "T3 Proxy", AutoSize = true, Font = new Font("Segoe UI Semibold", 26), Location = new Point(0, 0) });
        header.Controls.Add(new Label { Text = "Your Codex accounts. One local connection.", AutoSize = true, ForeColor = muted, Location = new Point(3, 57) });
        status.Text = "Checking daemon…"; status.AutoSize = true;
        status.Location = new Point(730, 20); status.ForeColor = Color.FromArgb(115, 213, 182);
        header.Controls.Add(status); layout.Controls.Add(header, 0, 0);
        void PositionStatus() => status.Location = new Point(Math.Max(350, header.ClientSize.Width - status.PreferredWidth - 8), 23);
        header.Resize += (_, _) => PositionStatus();
        status.TextChanged += (_, _) => PositionStatus();

        var controls = new FlowLayoutPanel { Dock = DockStyle.Fill, Padding = new Padding(0, 4, 0, 0), WrapContents = false };
        AddAction(controls, "Start proxy", async () => { await Supervisor.Start(store); await RefreshAll(); }, true);
        AddAction(controls, "Stop proxy", async () => {
            if (MessageBox.Show(this, "Stop the proxy? Active model requests will disconnect.", "Stop proxy", MessageBoxButtons.OKCancel) == DialogResult.OK)
                await Supervisor.Send(store, "stop");
        });
        AddAction(controls, "Add ChatGPT account", Login);
        AddAction(controls, "Refresh", RefreshAll);
        layout.Controls.Add(controls, 0, 1);

        var tabs = new TabControl { Dock = DockStyle.Fill, Padding = new Point(16, 8) };
        layout.Controls.Add(tabs, 0, 2);
        var accountTab = Page("Accounts"); tabs.TabPages.Add(accountTab);
        accounts.Dock = DockStyle.Fill; accounts.BackgroundColor = surface; accounts.BorderStyle = BorderStyle.None;
        accounts.AllowUserToAddRows = false; accounts.AllowUserToDeleteRows = false; accounts.ReadOnly = true;
        accounts.MultiSelect = false; accounts.SelectionMode = DataGridViewSelectionMode.FullRowSelect;
        accounts.RowHeadersVisible = false; accounts.AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill;
        accounts.AutoSizeRowsMode = DataGridViewAutoSizeRowsMode.AllCells; accounts.ColumnHeadersHeight = 44;
        accounts.EnableHeadersVisualStyles = false; accounts.GridColor = Color.FromArgb(48, 57, 70);
        accounts.DefaultCellStyle = new DataGridViewCellStyle { BackColor = surface, ForeColor = ForeColor,
            SelectionBackColor = Color.FromArgb(42, 68, 88), SelectionForeColor = ForeColor, Padding = new Padding(10, 12, 10, 12), WrapMode = DataGridViewTriState.True };
        accounts.ColumnHeadersDefaultCellStyle = new DataGridViewCellStyle { BackColor = surface, ForeColor = muted, Padding = new Padding(10), Font = Font };
        foreach (var column in new[] { "Account", "State", "Plan", "Session", "Weekly", "Verified" }) accounts.Columns.Add(column, column);
        accounts.Columns[0].FillWeight = 210; accounts.Columns[1].FillWeight = 140;
        accountTab.Controls.Add(accounts);
        var accountActions = new FlowLayoutPanel { Dock = DockStyle.Bottom, Height = 62, Padding = new Padding(0, 10, 0, 0) };
        AddAction(accountActions, "Check quotas", RefreshQuotas);
        AddAction(accountActions, "Enable / disable", ToggleAccount);
        AddAction(accountActions, "Sign in again", Reauthenticate);
        accountTab.Controls.Add(accountActions);

        var setup = Page("T3 setup"); tabs.TabPages.Add(setup);
        var setupLayout = new TableLayoutPanel { Dock = DockStyle.Fill, RowCount = 4, ColumnCount = 1 };
        setupLayout.RowStyles.Add(new RowStyle(SizeType.Absolute, 110));
        setupLayout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        setupLayout.RowStyles.Add(new RowStyle(SizeType.Absolute, 62));
        setupLayout.RowStyles.Add(new RowStyle(SizeType.Absolute, 52));
        setup.Controls.Add(setupLayout);
        setupLayout.Controls.Add(new Label { Dock = DockStyle.Fill, ForeColor = muted, Text =
            "In T3 Code → Settings → Providers, add a manually configured Codex instance.\n" +
            "Keep its current Codex binary and CODEX_HOME. Paste these Launch arguments.\n" +
            "Use this instance for threads. Add the local hub under Usage providers for pooled limits." }, 0, 0);
        var route = new TextBox { Multiline = true, ReadOnly = true, Dock = DockStyle.Fill, ScrollBars = ScrollBars.Vertical,
            BackColor = surface, ForeColor = ForeColor, BorderStyle = BorderStyle.FixedSingle, Font = new Font("Consolas", 10), Text = store.LaunchArguments };
        setupLayout.Controls.Add(route, 0, 1);
        var setupActions = new FlowLayoutPanel { Dock = DockStyle.Fill, Padding = new Padding(0, 12, 0, 0) };
        AddAction(setupActions, "Copy launch arguments", () => { Clipboard.SetText(store.LaunchArguments); return Task.CompletedTask; });
        AddAction(setupActions, "Copy hub URL", () => { Clipboard.SetText(store.Endpoint); return Task.CompletedTask; });
        AddAction(setupActions, "Copy management key", () => { Clipboard.SetText(store.Connection.ManagementKey); return Task.CompletedTask; });
        setupLayout.Controls.Add(setupActions, 0, 2);
        setupLayout.Controls.Add(new Label { Dock = DockStyle.Fill, ForeColor = muted, Text =
            "Launch arguments include a local client key. Keep them private. Account sign-in may open OpenAI in your browser." }, 0, 3);

        var compatibility = Page("Compatibility"); tabs.TabPages.Add(compatibility);
        var coverage = new ListView { Dock = DockStyle.Fill, View = View.Details, FullRowSelect = true,
            BackColor = surface, ForeColor = ForeColor, BorderStyle = BorderStyle.None,
            HeaderStyle = ColumnHeaderStyle.Nonclickable, ShowItemToolTips = true };
        coverage.Columns.Add("Feature", 270); coverage.Columns.Add("Automated evidence", 440); coverage.Columns.Add("Live T3", 115);
        using (var csv = new Microsoft.VisualBasic.FileIO.TextFieldParser(new StringReader(Store.Resource("compatibility.csv"))))
        {
            csv.SetDelimiters(","); csv.HasFieldsEnclosedInQuotes = true;
            csv.ReadFields();
            var groups = new Dictionary<string, ListViewGroup>();
            while (!csv.EndOfData)
            {
                var fields = csv.ReadFields(); if (fields is not { Length: >= 5 }) continue;
                if (!groups.TryGetValue(fields[0], out var group)) { group = new ListViewGroup(fields[0]); groups.Add(fields[0], group); coverage.Groups.Add(group); }
                coverage.Items.Add(new ListViewItem([fields[1], fields[4], fields[3]], group) { ToolTipText = fields[2] });
            }
        }
        compatibility.Controls.Add(coverage);
        compatibility.Controls.Add(new Label { Dock = DockStyle.Top, Height = 48, ForeColor = muted,
            Text = "Live T3 verification is pending. Automated checks are shown separately.\nHover over a feature to see its acceptance requirement." });
        var settings = new FlowLayoutPanel { Dock = DockStyle.Fill, Padding = new Padding(0, 15, 0, 0) };
        var startup = new CheckBox { Text = "Start daemon at Windows sign-in", AutoSize = true, Checked = store.Autostart, ForeColor = muted };
        startup.CheckedChanged += (_, _) => { try { store.SetAutostart(startup.Checked); } catch (Exception error) { ShowError(error); } };
        settings.Controls.Add(startup);
        var diagnostics = new LinkLabel { Text = "Open diagnostics", AutoSize = true, Margin = new Padding(30, 3, 0, 0), LinkColor = Color.FromArgb(117, 184, 243) };
        diagnostics.LinkClicked += (_, _) => Process.Start(new ProcessStartInfo("explorer.exe", store.Root) { UseShellExecute = true });
        settings.Controls.Add(diagnostics); layout.Controls.Add(settings, 0, 3);
        note.Dock = DockStyle.Fill; note.ForeColor = muted; note.Text = "Closing this window leaves the daemon running. This laptop can sleep normally.";
        layout.Controls.Add(note, 0, 4);
        timer.Tick += async (_, _) => { if (!busy && !polling) await PollStatus(); };
        Shown += async (_, _) => { timer.Start(); await Busy(RefreshAll); };
        FormClosed += (_, _) => timer.Dispose();
    }

    TabPage Page(string title) => new(title) { BackColor = background, ForeColor = ForeColor, Padding = new Padding(16) };

    void AddAction(Control parent, string label, Func<Task> action, bool primary = false)
    {
        var button = new ActionButton { Text = label, AutoSize = true, Height = 38, MinimumSize = new Size(110, 38),
            Padding = new Padding(12, 4, 12, 4), FlatStyle = FlatStyle.Flat, BackColor = primary ? Color.FromArgb(86, 165, 231) : surface,
            ForeColor = primary ? Color.FromArgb(12, 22, 32) : ForeColor, Margin = new Padding(0, 0, 10, 0), Cursor = Cursors.Hand };
        button.FlatAppearance.BorderSize = 0;
        button.Click += async (_, _) => await Busy(action);
        actions.Add(button); parent.Controls.Add(button);
    }

    async Task Busy(Func<Task> action)
    {
        if (busy) return;
        busy = true; actions.ForEach(button => button.Enabled = false);
        try { await action(); }
        catch (Exception error) { ShowError(error); }
        finally { if (!IsDisposed) { busy = false; actions.ForEach(button => button.Enabled = true); } }
    }

    void ShowError(Exception error) { note.Text = error.Message; }

    async Task PollStatus()
    {
        polling = true;
        try
        {
            var state = JsonSerializer.Deserialize<DaemonState>(await Supervisor.Send(store, "status"));
            if (!IsDisposed) status.Text = state?.Phase == "Ready" ? "●  Proxy running · localhost" : "●  " + state?.Phase;
        }
        catch (Exception) { if (!IsDisposed) status.Text = "○  Proxy stopped"; }
        finally { polling = false; }
    }

    sealed record Account(string Name, string Index, string AccountId, bool Disabled);
    Account? Selected => accounts.SelectedRows.Count == 1 ? accounts.SelectedRows[0].Tag as Account : null;

    async Task RefreshAll()
    {
        await PollStatus();
        using var api = new Api(store);
        JsonDocument data;
        try { data = await api.Get("/credentials"); }
        catch (HttpRequestException) { note.Text = "Start the proxy to add or view accounts."; return; }
        using (data)
        {
            if (IsDisposed) return;
            accounts.Rows.Clear();
            foreach (var entry in data.RootElement.GetProperty("files").EnumerateArray())
            {
                if (Api.Text(entry, "provider") != "codex" && Api.Text(entry, "type") != "codex") continue;
                var name = Api.Text(entry, "name");
                var email = Api.Text(entry, "email");
                var claims = entry.TryGetProperty("id_token", out var id) && id.ValueKind == JsonValueKind.Object ? id : default;
                var disabled = Api.Flag(entry, "disabled");
                var state = disabled ? "Disabled" : Api.Flag(entry, "requires_sign_in") ? "Sign in required" : Api.Text(entry, "status");
                var row = accounts.Rows[accounts.Rows.Add(email.Length > 0 ? email : name, state,
                    Api.Text(claims, "plan_type"), "Not checked", "Not checked", Api.Flag(entry, "inference_verified") ? "Yes" : "Not yet")];
                row.Tag = new Account(name, Api.Text(entry, "auth_index"), Api.Text(claims, "chatgpt_account_id"), disabled);
            }
            note.Text = accounts.Rows.Count == 0 ? "No Codex accounts yet. Add each ChatGPT Business account using OpenAI sign-in." :
                $"{accounts.Rows.Count} Codex account(s). Active sessions retain their binding until safe failover is possible.";
        }
    }

    async Task RefreshQuotas()
    {
        using var api = new Api(store);
        foreach (DataGridViewRow row in accounts.Rows)
        {
            if (row.Tag is not Account account || account.Disabled) continue;
            try
            {
                var headers = new Dictionary<string, string> { ["Authorization"] = "Bearer $TOKEN$", ["User-Agent"] = "codex_cli_rs" };
                if (account.AccountId.Length > 0) headers["Chatgpt-Account-Id"] = account.AccountId;
                using var response = await api.Post("/requests/api-call", new { auth_index = account.Index, method = "GET",
                    url = "https://chatgpt.com/backend-api/wham/usage", header = headers });
                if (Api.Text(response.RootElement, "status_code") != "200") throw new HttpRequestException("Usage unavailable");
                using var usage = JsonDocument.Parse(Api.Text(response.RootElement, "body"));
                var limits = usage.RootElement.GetProperty("rate_limit");
                row.Cells[3].Value = Window(limits, "primary_window");
                row.Cells[4].Value = Window(limits, "secondary_window");
                row.Cells[2].Value = Api.Text(usage.RootElement, "plan_type");
            }
            catch (Exception) { row.Cells[3].Value = "Unavailable"; row.Cells[4].Value = "Unavailable"; }
        }
        note.Text = "Quota checks query each account's usage endpoint. Business credits and spend limits are available in T3's usage view.";
    }

    static string Window(JsonElement limits, string name)
    {
        if (!limits.TryGetProperty(name, out var window) || window.ValueKind != JsonValueKind.Object) return "Not reported";
        var value = Api.Text(window, "used_percent") + "% used";
        if (window.TryGetProperty("reset_at", out var reset) && reset.TryGetInt64(out var seconds))
            value += "\n" + DateTimeOffset.FromUnixTimeSeconds(seconds).ToLocalTime().ToString("ddd HH:mm");
        return value;
    }

    async Task ToggleAccount()
    {
        if (Selected is not { } account) { note.Text = "Select an account first."; return; }
        if (!account.Disabled && MessageBox.Show(this, "Disabling an account can disconnect its active requests. Continue?", "Disable account", MessageBoxButtons.OKCancel) != DialogResult.OK) return;
        using var api = new Api(store);
        using var result = await api.Patch("/credentials/status", new { name = account.Name, disabled = !account.Disabled });
        await RefreshAll();
    }

    Task Login() => SignIn(null);
    Task Reauthenticate() => Selected is { } account ? SignIn(account) : Task.CompletedTask;
    async Task SignIn(Account? account)
    {
        using var api = new Api(store);
        var route = "/oauth/auth-url?provider=codex" + (account == null ? "" : "&name=" + Uri.EscapeDataString(account.Name));
        JsonDocument response;
        try { response = await api.Get(route + "&is_webui=true"); }
        catch (HttpRequestException) { response = await api.Get(route); }
        using var loginResponse = response;
        var url = Api.Text(response.RootElement, "url");
        var state = Api.Text(response.RootElement, "state");
        if (!Uri.TryCreate(url, UriKind.Absolute, out var authorization) || authorization.Scheme != "https" ||
            !new[] { "auth.openai.com", "auth0.openai.com" }.Contains(authorization.Host))
            throw new InvalidDataException("Proxy returned an unexpected OpenAI authorization address.");
        using var dialog = new LoginForm(store, authorization, state);
        dialog.ShowDialog(this);
        await RefreshAll();
    }
}

internal sealed class ActionButton : Button
{
    protected override void OnPaint(PaintEventArgs e)
    {
        e.Graphics.Clear(BackColor);
        TextRenderer.DrawText(e.Graphics, Text, Font, ClientRectangle,
            Enabled ? ForeColor : Color.FromArgb(132, 145, 160), TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
        if (Focused && ShowFocusCues) ControlPaint.DrawFocusRectangle(e.Graphics, Rectangle.Inflate(ClientRectangle, -4, -4));
    }
}

internal sealed class LoginForm : Form
{
    readonly System.Windows.Forms.Timer timer = new() { Interval = 2000 };
    bool polling;
    bool complete;
    internal LoginForm(Store store, Uri authorization, string state)
    {
        Text = "Connect ChatGPT account"; ClientSize = new Size(580, 270); StartPosition = FormStartPosition.CenterParent;
        Font = new Font("Segoe UI", 10); FormBorderStyle = FormBorderStyle.FixedDialog; MaximizeBox = false; MinimizeBox = false;
        var status = new Label { Text = "Sign in with the ChatGPT Business account you want to add.\nWaiting for OpenAI authorization…", Location = new Point(24, 22), Size = new Size(530, 48) };
        var open = new Button { Text = "Open OpenAI sign-in", Location = new Point(24, 86), Size = new Size(205, 36) };
        var callback = new TextBox { Location = new Point(24, 172), Width = 380, PlaceholderText = "Paste final localhost redirect URL if needed" };
        var submit = new Button { Text = "Finish sign-in", Location = new Point(416, 168), Size = new Size(136, 34) };
        Controls.AddRange([status, open, callback, submit, new Label { Text = "If the browser cannot return automatically:", AutoSize = true, Location = new Point(24, 143) }]);
        void Open() => Process.Start(new ProcessStartInfo(authorization.AbsoluteUri) { UseShellExecute = true });
        open.Click += (_, _) => Open();
        submit.Click += async (_, _) => {
            try
            {
                if (!Uri.TryCreate(callback.Text, UriKind.Absolute, out var redirect) || redirect.Scheme != "http" ||
                    !new[] { "localhost", "127.0.0.1", "::1" }.Contains(redirect.Host)) throw new InvalidDataException("Paste the localhost callback URL from OpenAI.");
                using var api = new Api(store); using var result = await api.Post("/oauth/callback", new { provider = "codex", redirect_url = callback.Text });
                callback.Clear(); status.Text = "Callback received. Waiting for account persistence…";
            }
            catch (Exception error) { status.Text = error.Message; }
        };
        timer.Tick += async (_, _) => {
            if (polling) return; polling = true;
            try
            {
                using var api = new Api(store); using var result = await api.Get("/oauth/status?state=" + Uri.EscapeDataString(state));
                var current = Api.Text(result.RootElement, "status");
                if (current == "ok") { complete = true; Close(); }
                else if (current == "error") { status.Text = "Sign-in failed or expired. Close and try again."; timer.Stop(); }
            }
            catch (Exception) { if (!IsDisposed) status.Text = "Waiting for the proxy to respond…"; }
            finally { polling = false; }
        };
        Shown += (_, _) => { timer.Start(); Open(); };
        FormClosed += async (_, _) => {
            timer.Stop(); timer.Dispose();
            if (!complete) { try { using var api = new Api(store); using var result = await api.Delete("/oauth/session?state=" + Uri.EscapeDataString(state)); } catch (Exception) { } }
        };
    }
}
