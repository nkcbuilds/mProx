using System.Drawing.Drawing2D;

namespace T3Proxy;

internal sealed class QuotaCard : Control
{
    internal PoolView Pool = new("Session", 0, 0, 0, false, [], null, null, []);
    internal DateTimeOffset ObservedAt;
    internal DateTimeOffset Now = DateTimeOffset.UtcNow;
    internal int RangeDays = 1;
    internal int BurnHours = 3;
    internal bool Projection = true;
    internal bool DrainView;
    readonly ToolTip tooltip = new() { InitialDelay = 100, ReshowDelay = 50, AutoPopDelay = 12000 };
    Rectangle plot;
    DateTimeOffset start, end;
    List<PoolPoint> visible = [];
    readonly Font title = Theme.Font(12, true), amount = Theme.Font(30, true), normal = Theme.Font(10), small = Theme.Font(9);
    internal QuotaCard()
    {
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
        Height = 348; BackColor = Theme.Surface; ForeColor = Theme.Text; Margin = new Padding(0, 0, 0, 18);
        AccessibleName = "Codex quota history"; AccessibleRole = AccessibleRole.Chart;
    }
    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics; g.SmoothingMode = SmoothingMode.AntiAlias; g.Clear(Parent?.BackColor ?? Theme.Background);
        using var shape = Theme.Round(new RectangleF(0, 0, Width - 1, Height - 1)); using var fill = new SolidBrush(BackColor); g.FillPath(fill, shape);
        var color = Pool.Kind == "Session" ? Theme.Blue : Theme.Coral;
        using var indicator = new SolidBrush(color); g.FillEllipse(indicator, 26, 29, 13, 13);
        Draw(g, "Codex", title, Theme.Text, 49, 23, 90, 28);
        Draw(g, $"{Pool.Kind} limits  ·  {Pool.Total} active account{(Pool.Total == 1 ? "" : "s")}", normal, Theme.Muted, 135, 27, 400, 24);
        var hasData = Pool.Total > 0 && Pool.Loaded == Pool.Total;
        var value = hasData ? $"{Pool.Remaining:0.#}%" : "—";
        Draw(g, value, amount, Theme.Text, 24, 59, 190, 58);
        Draw(g, hasData ? $"of {Pool.Total * 100}%  ·  {(Pool.Fresh ? "remaining" : "last reported")}" : "No complete quota reading", normal, Theme.Muted, 215, 87, 235, 24);
        // Metrics remain readable at the minimum supported window width.
        var metricX = Math.Max(450, Width - 440);
        var metricWidth = Math.Max(130, (Width - metricX - 38) / 2);
        Metric(g, "Next reported reset", Pool.NextReset?.ToLocalTime().ToString("ddd h:mm tt") ?? "Not reported", metricX, 64, metricWidth);
        Metric(g, $"Burn, last {BurnHours}h", Pool.BurnPerHour is { } burn ? $"{burn:0.#} pp/h" : "Collecting history", metricX + metricWidth + 16, 64, metricWidth);
        plot = new Rectangle(72, 154, Math.Max(40, Width - 100), Height - 214);
        start = Now.AddDays(-RangeDays * .75); end = Now.AddDays(RangeDays * .25);
        visible = Pool.History.Where(p => p.At >= start && p.At <= Now).ToList();
        var max = Math.Max(100, Pool.Total * 100);
        using var grid = new Pen(Color.FromArgb(29, 29, 29));
        for (var i = 0; i < 3; i++)
        {
            var y = plot.Top + plot.Height * i / 2;
            g.DrawLine(grid, plot.Left, y, plot.Right, y);
            Draw(g, DrainView ? (i == 2 ? "0" : "") : $"{max * (2 - i) / 2}%", small, Theme.Muted, 10, y - 9, 52, 20, TextFormatFlags.Right);
        }
        for (var i = 0; i <= 6; i++)
        {
            var at = start.AddTicks((end - start).Ticks * i / 6); var x = X(at);
            g.DrawLine(grid, x, plot.Top, x, plot.Bottom);
            Draw(g, at.ToLocalTime().ToString(RangeDays == 1 ? "HH:mm" : "ddd d"), small, Theme.Muted, x - 32, plot.Bottom + 8, 64, 22, TextFormatFlags.HorizontalCenter);
        }
        if (visible.Count > 0)
        {
            if (DrainView) PaintDrain(g, color);
            else PaintRemaining(g, color, max);
        }
        else
        {
            Draw(g, Pool.Total == 0 ? "Your quota history starts here" : "Waiting for quota observations", title, Theme.Text,
                plot.Left, plot.Top + plot.Height / 2 - 28, plot.Width, 28, TextFormatFlags.HorizontalCenter);
            Draw(g, Pool.Total == 0 ? "Add a ChatGPT account in Accounts to see its limits." : "Refresh credentials with the proxy running. Unavailable limits are never treated as zero.",
                normal, Theme.Muted, plot.Left, plot.Top + plot.Height / 2 + 5, plot.Width, 28, TextFormatFlags.HorizontalCenter);
        }
        var nowX = X(Now);
        using var nowPen = new Pen(Color.FromArgb(100, 100, 100)); g.DrawLine(nowPen, nowX, plot.Top - 12, nowX, plot.Bottom + 3);
        Draw(g, "Now", small, Theme.Muted, nowX - 30, plot.Top - 33, 60, 22, TextFormatFlags.HorizontalCenter);
        using var recorded = new Pen(color, 2); g.DrawLine(recorded, 27, Height - 23, 43, Height - 23);
        Draw(g, DrainView ? "Observed drain (pp/h)" : "Recorded", small, Theme.Muted, 52, Height - 34, DrainView ? 180 : 85, 25);
        if (!DrainView)
        {
            using var dashed = new Pen(color, 2) { DashStyle = DashStyle.Dash }; g.DrawLine(dashed, 151, Height - 23, 168, Height - 23);
            Draw(g, "Estimated", small, Theme.Muted, 178, Height - 34, 100, 25);
        }
        var caption = !hasData ? $"{Pool.Loaded}/{Pool.Total} accounts loaded" : !Pool.Fresh ? "Last reading is stale or its reset has passed · refresh to update" :
            DrainView ? "Observed consumption · reset boundaries and collection gaps excluded" : !Projection ? "Projection hidden" :
            Pool.BurnPerHour is null ? "Projection needs at least two minutes of recent observations" : "Estimates use recent burn and the next reported reset";
        Draw(g, caption, small, Theme.Muted, 310, Height - 34, Width - 337, 25, TextFormatFlags.Right);
        AccessibleDescription = $"{Pool.Kind}, {Pool.Loaded} of {Pool.Total} accounts loaded. " + (hasData ? $"{Pool.Remaining:0.#} percentage points last reported remaining." : "No complete reading.");
    }
    void PaintRemaining(Graphics g, Color color, int max)
    {
        float Y(double value) => plot.Bottom - (float)(Math.Clamp(value, 0, max) / max * plot.Height);
        using var line = new Pen(color, 2.2f);
        // Gaps longer than a collection interval are visible, rather than silently interpolated.
        var groups = new List<List<PointF>>();
        DateTimeOffset? previous = null;
        foreach (var p in visible)
        {
            if (previous is null || p.At - previous > TimeSpan.FromMinutes(15)) groups.Add([]);
            groups[^1].Add(new(X(p.At), Y(p.Remaining))); previous = p.At;
        }
        foreach (var points in groups)
        {
            if (points.Count > 1)
            {
                using var area = new GraphicsPath(); area.AddLines(points.ToArray()); area.AddLine(points[^1], new PointF(points[^1].X, plot.Bottom));
                area.AddLine(new PointF(points[^1].X, plot.Bottom), new PointF(points[0].X, plot.Bottom)); area.CloseFigure();
                using var gradient = new LinearGradientBrush(plot, Color.FromArgb(42, color), Color.FromArgb(0, color), 90); g.FillPath(gradient, area);
                g.DrawLines(line, points.ToArray());
            }
            else { using var dot = new SolidBrush(color); g.FillEllipse(dot, points[0].X - 3, points[0].Y - 3, 6, 6); }
        }
        if (!Projection || !Pool.Fresh || Pool.BurnPerHour is null) return;
        using var forecast = new Pen(color, 2) { DashPattern = [4, 3] };
        var times = Enumerable.Range(0, 81).Select(i => Now.AddTicks((end - Now).Ticks * i / 80))
            .Concat(Pool.Windows.Where(w => w.Window.ResetAt > Now.ToUnixTimeSeconds()).SelectMany(w => {
                var at = DateTimeOffset.FromUnixTimeSeconds(w.Window.ResetAt); return new[] { at.AddMilliseconds(-1), at }; }))
            .Where(t => t >= Now && t <= end).OrderBy(t => t).ToList();
        var projected = times.Select(t => new PointF(X(t), Y(QuotaMath.Project(Pool, ObservedAt, t)))).ToArray();
        if (projected.Length > 1) g.DrawLines(forecast, projected);
        using var marker = new SolidBrush(color); g.FillEllipse(marker, X(Now) - 4, Y(QuotaMath.Project(Pool, ObservedAt, Now)) - 4, 8, 8);
    }
    void PaintDrain(Graphics g, Color color)
    {
        var rates = visible.Where(p => p.DrainPerHour.HasValue).Select(p => (p.At, Rate: p.DrainPerHour!.Value)).ToList();
        var maxRate = Math.Max(1, rates.Count > 0 ? rates.Max(p => p.Rate) * 1.1 : 1);
        using var bar = new SolidBrush(Color.FromArgb(160, color));
        foreach (var rate in rates) { var h = (float)(rate.Rate / maxRate * plot.Height); g.FillRectangle(bar, X(rate.At) - 2, plot.Bottom - h, 4, h); }
        Draw(g, $"{maxRate:0.#}", small, Theme.Muted, 10, plot.Top - 9, 52, 20, TextFormatFlags.Right);
    }
    float X(DateTimeOffset at) => plot.Left + (float)((at - start).TotalSeconds / (end - start).TotalSeconds * plot.Width);
    void Metric(Graphics g, string label, string value, int x, int y, int width) { Draw(g, label, small, Theme.Muted, x, y, width, 23); Draw(g, value, normal, Theme.Text, x, y + 23, width, 26); }
    static void Draw(Graphics g, string text, Font f, Color color, float x, float y, float width, float height, TextFormatFlags flags = 0) =>
        Theme.TextAt(g, text, f, color, new Rectangle((int)x, (int)y, Math.Max(1, (int)width), (int)height), flags);
    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        if (!plot.Contains(e.Location) || DrainView) { tooltip.SetToolTip(this, ""); return; }
        var at = start.AddTicks((long)((end - start).Ticks * (e.X - plot.Left) / (double)plot.Width));
        string text;
        if (at > Now && Projection && Pool.Fresh && Pool.BurnPerHour.HasValue)
            text = $"{at.ToLocalTime():ddd d MMM, h:mm tt} · {QuotaMath.Project(Pool, ObservedAt, at):0.#}% left · estimated";
        else
        {
            var closest = visible.MinBy(p => Math.Abs((p.At - at).TotalSeconds));
            text = closest is null ? "No observation" : $"{closest.At.ToLocalTime():ddd d MMM, h:mm tt} · {closest.Remaining:0.#}% left · recorded";
        }
        if (tooltip.GetToolTip(this) != text) tooltip.SetToolTip(this, text);
    }
    protected override void Dispose(bool disposing) { if (disposing) { tooltip.Dispose(); title.Dispose(); amount.Dispose(); normal.Dispose(); small.Dispose(); } base.Dispose(disposing); }
}
