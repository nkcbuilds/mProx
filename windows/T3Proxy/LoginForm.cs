using System.Diagnostics;

namespace T3Proxy;

internal sealed class LoginForm : Form
{
    readonly System.Windows.Forms.Timer timer = new() { Interval = 2000 };
    bool polling;
    bool complete;
    internal LoginForm(Store store, Uri authorization, string state)
    {
        Text = "Connect ChatGPT account"; ClientSize = new Size(580, 270); StartPosition = FormStartPosition.CenterParent;
        using (var icon = typeof(LoginForm).Assembly.GetManifestResourceStream("t3proxy.ico")) Icon = new Icon(icon!);
        Font = Theme.Font(); BackColor = Theme.Background; ForeColor = Theme.Text;
        FormBorderStyle = FormBorderStyle.FixedDialog; MaximizeBox = false; MinimizeBox = false;
        var status = new Label { Text = "Sign in with the ChatGPT Business account you want to add.\nWaiting for OpenAI authorization…", Location = new Point(24, 22), Size = new Size(530, 48) };
        var open = new ActionButton { Text = "Open OpenAI sign-in", BackColor = Theme.Text, ForeColor = Color.Black, Location = new Point(24, 86), Size = new Size(205, 36) };
        var callback = new TextBox { Location = new Point(24, 172), Width = 380, PlaceholderText = "Paste final localhost redirect URL if needed", BackColor = Theme.Raised, ForeColor = Theme.Text };
        var submit = new ActionButton { Text = "Finish sign-in", Location = new Point(416, 168), Size = new Size(136, 34) };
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
    protected override void OnHandleCreated(EventArgs e) { base.OnHandleCreated(e); NativeTheme.Apply(this); }
}
