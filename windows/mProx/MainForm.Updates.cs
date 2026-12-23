using System.Diagnostics;

namespace MProx;

internal sealed partial class MainForm
{
    UpdateRelease? availableUpdate;
    CancellationTokenSource? updateCancellation;
    Label? updateLabel;
    ActionButton? updateCheck, updateInstall, updateCancel;
    string updateStatus = "Check GitHub for a newer version, including development releases. Updates preserve your accounts, settings and history.";
    bool updateWorking, updateHandoff;

    SurfacePanel BuildUpdates()
    {
        var card = new SurfacePanel { Name = "updates", Height = 220 };
        var title = Title("App updates", 22, 16);
        var version = new Label { Text = "Installed version " + AppUpdates.CurrentVersion, ForeColor = Theme.Text, Location = new Point(25, 57), Height = 24 };
        var details = new Label { Name = "updateStatus", Text = updateStatus, ForeColor = Theme.Muted, Location = new Point(25, 88), Height = 46 };
        updateLabel = details;
        updateCheck = new ActionButton { Name = "checkUpdates", Text = "Check for updates", Width = 168, BackColor = Theme.Raised };
        updateInstall = new ActionButton { Name = "installUpdate", Text = "Download and install", Width = 184, BackColor = Theme.Text, ForeColor = Color.Black };
        updateCancel = new ActionButton { Name = "cancelUpdate", Text = "Cancel", Width = 90, BackColor = Theme.Raised };
        var buttons = new FlowLayoutPanel { AutoSize = true, WrapContents = true, Location = new Point(24, 148) };
        buttons.Controls.AddRange([updateCheck, updateInstall, updateCancel]);
        updateCheck.Click += async (_, _) => await CheckUpdates();
        updateInstall.Click += async (_, _) => await InstallUpdate();
        updateCancel.Click += (_, _) => updateCancellation?.Cancel();
        card.Controls.AddRange([title, version, updateLabel, buttons]);
        void LayoutUpdate()
        {
            var width = Math.Max(200, card.Width - 50); title.Width = width; version.Width = width;
            details.Width = width;
            details.Height = Math.Max(44, TextRenderer.MeasureText(details.Text, details.Font, new Size(width, int.MaxValue), TextFormatFlags.WordBreak).Height + 4);
            buttons.Top = details.Bottom + 14;
            buttons.Width = width; card.Height = Math.Max(208, buttons.Bottom + 22);
        }
        card.Resize += (_, _) => LayoutUpdate(); details.TextChanged += (_, _) => LayoutUpdate(); buttons.SizeChanged += (_, _) => LayoutUpdate();
        UpdateControls();
        return card;
    }

    void UpdateControls()
    {
        if (IsDisposed) return;
        if (updateLabel is { IsDisposed: false }) { updateLabel.Text = updateStatus; updateLabel.Parent?.PerformLayout(); }
        if (updateCheck is { IsDisposed: false }) updateCheck.Enabled = !updateWorking && !busy;
        if (updateInstall is { IsDisposed: false }) { updateInstall.Visible = availableUpdate is not null; updateInstall.Enabled = !updateWorking && !busy; }
        if (updateCancel is { IsDisposed: false }) { updateCancel.Visible = updateWorking; updateCancel.Enabled = !updateHandoff; }
    }

    async Task CheckUpdates()
    {
        if (updateWorking || busy) return;
        updateWorking = true;
        using var cancel = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token); updateCancellation = cancel;
        updateStatus = "Checking GitHub releases…"; UpdateControls();
        try
        {
            using var http = AppUpdates.CreateClient();
            availableUpdate = await new AppUpdates(http).Check(cancel.Token);
            updateStatus = availableUpdate is { } release ? $"Version {release.Version} is available. Downloading does not interrupt the proxy. Installation restarts mProx and any running proxy after your confirmation." : "You're up to date.";
        }
        catch (OperationCanceledException) { updateStatus = "Update check canceled."; }
        catch (Exception error) { availableUpdate = null; updateStatus = "Could not check for updates: " + error.Message; }
        finally { updateCancellation = null; updateWorking = false; UpdateControls(); }
    }

    async Task InstallUpdate()
    {
        if (updateWorking || busy || availableUpdate is not { } release) return;
        if (MessageBox.Show(this, $"Download and install mProx {release.Version}?\n\nAfter verification, mProx and its running proxy will restart. Active model requests will disconnect. Wait for your agents to finish first.\n\nYour accounts, settings and history will be preserved.",
            "Update mProx", MessageBoxButtons.OKCancel, MessageBoxIcon.Information) != DialogResult.OK) return;
        updateWorking = true;
        using var cancel = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token); updateCancellation = cancel;
        string? stage = null;
        try
        {
            using var http = AppUpdates.CreateClient(); var updater = new AppUpdates(http);
            updateStatus = "Downloading update…"; UpdateControls();
            var progress = new Progress<long>(bytes => { if (!updateHandoff && updateWorking) { updateStatus = $"Downloading update… {bytes / (1024 * 1024)} / {release.Size / (1024 * 1024)} MB"; UpdateControls(); } });
            var executable = Environment.ProcessPath ?? throw new IOException("Cannot locate mProx.");
            var plan = await updater.Download(release, Path.GetDirectoryName(executable)!, store.Root, progress, cancel.Token);
            stage = updater.CurrentStage!;
            cancel.Token.ThrowIfCancellationRequested();
            if (busy) throw new IOException("An account or proxy operation is still running. Wait for it to finish and try again.");
            busy = true; actions.ForEach(b => b.Enabled = false); ShowStatus();
            updateHandoff = true; updateStatus = "Verified. Preparing to restart mProx…"; UpdateControls();
            await UpdateInstaller.Launch(stage, plan, cancel.Token);
            Close();
        }
        catch (OperationCanceledException) { updateStatus = "Update canceled. Your running proxy was not changed."; }
        catch (Exception error) { updateStatus = "Could not install the update: " + error.Message; }
        finally
        {
            if (updateHandoff && !IsDisposed) { busy = false; actions.ForEach(b => b.Enabled = true); ShowStatus(); }
            updateCancellation = null; updateWorking = false; updateHandoff = false; UpdateControls();
            if (stage is not null && !File.Exists(Path.Combine(stage, "ready")))
                try { Directory.Delete(stage, true); } catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
        }
    }

    internal void ShowUpdateResult(string result)
    {
        var path = Path.GetFullPath(result);
        var stage = Path.GetDirectoryName(path)!;
        if (Path.GetFileName(path) != "result.txt" || !string.Equals(Path.GetDirectoryName(stage), Path.TrimEndingDirectorySeparator(AppContext.BaseDirectory), StringComparison.OrdinalIgnoreCase) ||
            !Path.GetFileName(stage).StartsWith(".mprox-update-", StringComparison.Ordinal) || !File.Exists(path) || new FileInfo(path).Length > 16 * 1024) return;
        updateStatus = File.ReadAllText(path);
        if (updateStatus.Length > 2000) updateStatus = updateStatus[..2000];
        Shown += (_, _) => Navigate("Settings");
    }
}
