using System.Diagnostics;

namespace MProx;

internal sealed class LoginForm : Form
{
    readonly System.Windows.Forms.Timer timer = new() { Interval = 2000 };
    bool polling;
    bool complete;
    readonly CancellationTokenSource lifetime = new();
    internal LoginForm(Store store, AccountProvider provider, Uri authorization, string state, bool openBrowser = true)
    {
        Text = $"Connect {provider.Label} account"; ClientSize = new Size(580, 270); StartPosition = FormStartPosition.CenterParent;
        using (var icon = typeof(LoginForm).Assembly.GetManifestResourceStream("mprox.ico")) Icon = new Icon(icon!);
        Font = Theme.Font(); BackColor = Theme.Background; ForeColor = Theme.Text;
        FormBorderStyle = FormBorderStyle.FixedDialog; MaximizeBox = false; MinimizeBox = false;
        var status = new Label { Text = $"Sign in with the {provider.Label} account you want to add.\nWaiting for {provider.Vendor} authorization…", Location = new Point(24, 22), Size = new Size(530, 48) };
        var open = new ActionButton { Text = $"Open {provider.Vendor} sign-in", BackColor = Theme.Text, ForeColor = Color.Black, Location = new Point(24, 86), Size = new Size(205, 36) };
        var callback = new TextBox { Location = new Point(24, 172), Width = 380, PlaceholderText = "Paste final localhost redirect URL if needed", BackColor = Theme.Raised, ForeColor = Theme.Text };
        var submit = new ActionButton { Text = "Finish sign-in", Location = new Point(416, 168), Size = new Size(136, 34) };
        Controls.AddRange([status, open, callback, submit, new Label { Text = "If the browser cannot return automatically:", AutoSize = true, Location = new Point(24, 143) }]);
        void Open() { try { Process.Start(new ProcessStartInfo(authorization.AbsoluteUri) { UseShellExecute = true }); } catch (Exception) { status.Text = "Could not open the browser. Try opening sign-in again."; } }
        open.Click += (_, _) => Open();
        submit.Click += async (_, _) => {
            try
            {
                submit.Enabled = false;
                using var api = new Api(store, lifetime.Token); using var result = await api.Post("/oauth/callback", provider.Callback(callback.Text, state));
                if (IsDisposed) return;
                callback.Clear(); status.Text = "Callback received. Waiting for account persistence…";
            }
            catch (Exception error) { if (!IsDisposed) status.Text = error.Message; }
            finally { if (!IsDisposed) submit.Enabled = true; }
        };
        timer.Tick += async (_, _) => {
            if (polling) return; polling = true;
            try
            {
                using var api = new Api(store, lifetime.Token); using var result = await api.Get("/oauth/status?state=" + Uri.EscapeDataString(state));
                if (IsDisposed) return;
                var current = Api.Text(result.RootElement, "status");
                if (current == "ok") { complete = true; Close(); }
                else if (current == "error") { status.Text = "Sign-in failed or expired. Close and try again."; timer.Stop(); }
            }
            catch (Exception) { if (!IsDisposed) status.Text = "Waiting for the proxy to respond…"; }
            finally { polling = false; }
        };
        Shown += (_, _) => { timer.Start(); if (openBrowser) Open(); };
        FormClosed += async (_, _) => {
            timer.Stop(); timer.Dispose(); lifetime.Cancel();
            if (!complete) { try { using var api = new Api(store); using var result = await api.Delete("/oauth/session?state=" + Uri.EscapeDataString(state)); } catch (Exception) { } }
        };
    }
    protected override void OnHandleCreated(EventArgs e) { base.OnHandleCreated(e); NativeTheme.Apply(this); }
}
