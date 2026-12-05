using System.Drawing.Drawing2D;

namespace MProx;

internal sealed class QuotaCard : Control
{
    internal PoolView Pool = new("Session", 0, 0, 0, false, [], null, null, []);
    internal string Provider = "codex";
    internal DateTimeOffset ObservedAt;
    internal DateTimeOffset Now = DateTimeOffset.UtcNow;
    internal DateTimeOffset Start, End;
    internal int RangeDays = 1;
    internal int BurnHours = 3;
    internal bool Projection = true;
    internal bool DrainView;
    internal bool ShowAccounts;
    internal double Usage = 1;
    Rectangle plot;
    List<PoolPoint> visible = [];
    int? hoverX;
    (PoolView Pool, DateTimeOffset At, DateTimeOffset Horizon, DateTimeOffset End, DateTimeOffset Now, double Usage)? forecastKey;
    DateTimeOffset? cachedPoolEmpty, cachedChartEmpty, cachedFirstEmpty;
    List<(DateTimeOffset At, double Gain)> cachedGains = [];
    readonly Font title = Theme.Font(12, true), amount = Theme.Display(30), normal = Theme.Font(10), value = Theme.Font(11, true),
        small = Theme.Font(9), tiny = Theme.Font(8.5f);

    internal QuotaCard()
    {
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
        Height = 470; BackColor = Theme.Surface; ForeColor = Theme.Text; Margin = new Padding(0, 0, 0, 18);
        AccessibleRole = AccessibleRole.Chart;
    }

    // Narrow cards move the four stats below the headline figure instead of truncating them.
    bool Compact => Width < 1000;
    protected override void OnSizeChanged(EventArgs e) { base.OnSizeChanged(e); var h = Compact ? 524 : 470; if (Height != h) Height = h; }
    Color Accent => Pool.Kind == "Session" ? Theme.Blue : Theme.Coral;
    bool HasData => Pool.Total > 0 && Pool.Loaded == Pool.Total;
    internal bool Fresh => Pool.Fresh && ObservedAt > Now.AddMinutes(-15) && Pool.Windows.All(w => w.Window.ResetAt > Now.ToUnixTimeSeconds());
    internal bool CanForecast => Projection && Fresh && Pool.BurnPerHour.HasValue;
    DateTimeOffset Horizon => End > Now.AddDays(7) ? End : Now.AddDays(7);

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics; g.SmoothingMode = SmoothingMode.AntiAlias; g.Clear(Parent?.BackColor ?? Theme.Background);
        using (var shape = Theme.Round(new RectangleF(0, 0, Width - 1, Height - 1), 14))
        {
            using var fill = new SolidBrush(BackColor); g.FillPath(fill, shape);
            using var border = new Pen(Theme.Border); g.DrawPath(border, shape);
        }
        if (Start == default || End <= Start) { Start = Now.AddHours(-RangeDays * 24 * .3); End = Start.AddDays(RangeDays); }
        PaintHeader(g);
        plot = new Rectangle(70, Compact ? 204 : 150, Math.Max(60, Width - 98), Math.Max(80, Height - (Compact ? 282 : 228)));
        visible = Pool.History.Where(p => p.At >= Start && p.At <= End && p.At <= Now).ToList();
        var max = Math.Max(100, Pool.Total * 100);
        PaintAxes(g, max);
        if (visible.Count > 0 || (CanForecast && End > Now))
        {
            if (DrainView) PaintDrain(g);
            else PaintRemaining(g, max);
        }
        else
        {
            Draw(g, Pool.Total == 0 ? "Your quota history starts here" : "Waiting for quota observations", title, Theme.Text,
                plot.Left, plot.Top + plot.Height / 2 - 30, plot.Width, 28, TextFormatFlags.HorizontalCenter);
            Draw(g, Pool.Total == 0 ? $"Add a {(Provider == "claude" ? "Claude" : "ChatGPT")} account in Accounts to see its limits." : "Refresh credentials with the proxy running. Unavailable limits are never treated as zero.",
                normal, Theme.Muted, plot.Left, plot.Top + plot.Height / 2 + 4, plot.Width, 26, TextFormatFlags.HorizontalCenter);
        }
        if (Now >= Start && Now <= End)
        {
            var nowX = X(Now);
            using var nowPen = new Pen(Color.FromArgb(70, 70, 70)); g.DrawLine(nowPen, nowX, plot.Top - 6, nowX, plot.Bottom + 22);
            Draw(g, "Now", small, Theme.Muted, nowX - 30, plot.Top - 30, 60, 20, TextFormatFlags.HorizontalCenter);
        }
        PaintHover(g, max);
        PaintLegend(g);
        AccessibleName = $"{QuotaMath.ProviderName(Provider)} {Pool.Kind} quota history";
        AccessibleDescription = $"{Pool.Kind}, {Pool.Loaded} of {Pool.Total} accounts loaded. " + (HasData ? $"{Pool.Remaining:0.#} percentage points last reported remaining." : "No complete reading.");
    }

    void PaintHeader(Graphics g)
    {
        g.DrawImage(Theme.ProviderIcon(Provider), 26, 25);
        var name = QuotaMath.ProviderName(Provider);
        Draw(g, name, title, Theme.Text, 54, 22, 200, 26);
        var detail = $"{(Pool.Kind == "Session" ? "Session limit" : "Weekly limit")}  ·  {Pool.Total} account{(Pool.Total == 1 ? "" : "s")}";
        Draw(g, detail, normal, Theme.Muted, 54 + Theme.Measure(name, title) + 10, 25, 320, 24);

        var number = HasData ? $"{Pool.Remaining:0.#}%" : "—";
        Draw(g, number, amount, Theme.Text, 22, 54, 260, 60);
        var numberWidth = Theme.Measure(number, amount);
        Draw(g, HasData ? $"of {Pool.Total * 100}%" + (Fresh ? "" : "  ·  last reported") : $"{Pool.Loaded} of {Pool.Total} accounts loaded",
            normal, Theme.Muted, 30 + numberWidth, 82, 260, 24);

        var columns = new List<(string Label, string Value, bool Strong)>();
        var forecast = CanForecast;
        var key = (Pool, ObservedAt, Horizon, End, Now, Usage);
        if (forecast && forecastKey != key)
        {
            cachedPoolEmpty = QuotaMath.PoolEmpty(Pool, ObservedAt, Horizon, Usage);
            cachedChartEmpty = End == Horizon ? cachedPoolEmpty : QuotaMath.PoolEmpty(Pool, ObservedAt, End, Usage);
            cachedFirstEmpty = QuotaMath.FirstEmpty(Pool, ObservedAt, Horizon, Usage);
            cachedGains = QuotaMath.ResetGains(Pool, ObservedAt, End > Now.AddDays(30) ? End : Now.AddDays(30), Usage);
            forecastKey = key;
        }
        var poolEmpty = forecast ? cachedPoolEmpty : null;
        columns.Add(("Pool empty", !forecast ? "—" : poolEmpty is { } pe ? When(pe) : $"Not by {Horizon.ToLocalTime():MMM d}", poolEmpty != null));
        string first;
        if (HasData && Pool.Windows.Any(w => w.Window.Used >= 100)) first = "Now";
        else if (!forecast) first = "—";
        else first = cachedFirstEmpty is { } fe ? In(fe - Now) : $"Not by {Horizon.ToLocalTime():MMM d}";
        columns.Add(("First empty", first, first.StartsWith("in ") || first == "Now"));
        var gains = forecast ? cachedGains.Where(r => r.At > Now && r.Gain >= .5).ToList() : [];
        string reset;
        if (gains.Count > 0) reset = $"+{gains[0].Gain:0}%  {When(gains[0].At)}";
        else if (Pool.NextReset is { } next) reset = $"+{Pool.Windows.Where(w => w.Window.ResetAt == next.ToUnixTimeSeconds()).Sum(w => w.Window.Used):0}%  {When(next)}";
        else reset = "Not reported";
        columns.Add(("Next reset", reset, false));
        columns.Add(($"Burn, last {BurnHours}h", Pool.BurnPerHour is { } burn ? $"{burn:0.#}%/h" : "Collecting", false));

        // Columns shrink at narrow widths, never colliding with the headline figure.
        var columnWidth = Compact ? (Width - 52) / 4 : Math.Clamp((Width - 330) / 4, 112, 190);
        var x = Compact ? 26 : Width - 26 - columnWidth * 4;
        var top = Compact ? 118 : 58;
        foreach (var (label, text, strong) in columns)
        {
            Draw(g, label, small, Theme.Muted, x, top, columnWidth - 10, 20);
            Draw(g, text, value, strong ? Theme.Text : Color.FromArgb(222, 222, 222), x, top + 21, columnWidth - 10, 24);
            x += columnWidth;
        }
    }

    void PaintAxes(Graphics g, int max)
    {
        using var grid = new Pen(Theme.Grid);
        for (var i = 0; i <= 2; i++)
        {
            var y = plot.Top + plot.Height * i / 2;
            g.DrawLine(grid, plot.Left, y, plot.Right, y);
            if (!DrainView) Draw(g, $"{max * (2 - i) / 2}%", small, Theme.Muted, 6, y - 10, plot.Left - 16, 20, TextFormatFlags.Right);
        }
        var span = End - Start;
        if (span <= TimeSpan.FromDays(2))
        {
            var step = span <= TimeSpan.FromDays(1) ? 3 : 6;
            var tick = new DateTimeOffset(Start.ToLocalTime().Date, Start.ToLocalTime().Offset);
            while (tick < Start) tick = tick.AddHours(step);
            for (; tick <= End; tick = tick.AddHours(step))
            {
                var x = X(tick); g.DrawLine(grid, x, plot.Top, x, plot.Bottom);
                Draw(g, tick.ToLocalTime().ToString(tick.ToLocalTime().Hour == 0 ? "ddd d" : "h tt"), small, Theme.Muted, x - 40, plot.Bottom + 10, 80, 20, TextFormatFlags.HorizontalCenter);
            }
        }
        else
        {
            var local = Start.ToLocalTime();
            var day = new DateTimeOffset(local.Date, local.Offset);
            var every = Math.Max(1, (int)Math.Ceiling(span.TotalDays / Math.Max(1, plot.Width / 75)));
            for (var i = 0; day <= End; day = day.AddDays(1), i++)
            {
                if (day >= Start) { var x = X(day); g.DrawLine(grid, x, plot.Top, x, plot.Bottom); }
                var mid = day.AddHours(12);
                if (mid > Start && mid < End && i % every == 0)
                    Draw(g, mid.ToLocalTime().ToString("ddd d"), small, Theme.Muted, X(mid) - 40, plot.Bottom + 10, 80, 20, TextFormatFlags.HorizontalCenter);
            }
        }
        g.DrawLine(grid, plot.Left, plot.Bottom, plot.Right, plot.Bottom);
    }

    float Y(double v, int max) => plot.Bottom - (float)(Math.Clamp(v, 0, max) / max * plot.Height);

    void PaintRemaining(Graphics g, int max)
    {
        var color = Accent;
        var state = g.Save(); g.SetClip(Rectangle.Inflate(plot, 2, 30));
        if (ShowAccounts) PaintAccounts(g, max, color);
        // Gaps longer than a collection interval stay visible rather than being interpolated.
        var groups = new List<List<PointF>>();
        DateTimeOffset? previous = null;
        foreach (var p in visible)
        {
            if (previous is null || p.At - previous > TimeSpan.FromMinutes(15)) groups.Add([]);
            groups[^1].Add(new(X(p.At), Y(p.Remaining, max))); previous = p.At;
        }
        using var line = new Pen(color, 2f) { LineJoin = LineJoin.Round };
        foreach (var points in groups)
        {
            if (points.Count > 1)
            {
                FillUnder(g, points, color, 46);
                g.DrawLines(line, points.ToArray());
            }
            else { using var dot = new SolidBrush(color); g.FillEllipse(dot, points[0].X - 3, points[0].Y - 3, 6, 6); }
        }
        // Label recorded refills, such as resets, without crowding the line.
        var lastLabel = float.MinValue;
        for (var i = 1; i < visible.Count; i++)
        {
            var rise = visible[i].Remaining - visible[i - 1].Remaining;
            if (rise < 5 || visible[i].At - visible[i - 1].At > TimeSpan.FromMinutes(15)) continue;
            var x = X(visible[i].At); if (x - lastLabel < 46) continue;
            Draw(g, $"+{rise:0}%", tiny, Theme.Muted, x - 30, Y(visible[i].Remaining, max) - 22, 60, 18, TextFormatFlags.HorizontalCenter); lastLabel = x;
        }
        g.Restore(state);
        if (!CanForecast || End <= Now) return;

        var from = Now > Start ? Now : Start;
        var resets = Pool.Windows.SelectMany(w => QuotaMath.Resets(w.Window, from, End)).Distinct().ToList();
        var times = Enumerable.Range(0, 241).Select(i => from.AddTicks((End - from).Ticks * i / 240))
            .Concat(resets.SelectMany(at => new[] { at.AddMilliseconds(-1), at })).Where(t => t >= from && t <= End).OrderBy(t => t).ToList();
        var projected = times.Select(t => new PointF(X(t), Y(QuotaMath.Project(Pool, ObservedAt, t, Usage), max))).ToList();
        if (projected.Count > 1)
        {
            FillUnder(g, projected, color, 18);
            using var forecast = new Pen(Color.FromArgb(220, color), 1.7f) { DashPattern = [3.5f, 2.5f] };
            g.DrawLines(forecast, projected.ToArray());
        }
        var lastGain = float.MinValue;
        foreach (var (at, gain) in cachedGains.Where(r => r.At > from && r.At <= End && r.Gain >= .5))
        {
            var x = X(at); if (x - lastGain < 50 || Math.Abs(x - X(Now)) < 36) continue;
            Draw(g, $"+{gain:0}%", tiny, Theme.Muted, x - 30, Y(QuotaMath.Project(Pool, ObservedAt, at, Usage), max) - 22, 60, 18, TextFormatFlags.HorizontalCenter); lastGain = x;
        }
        if (cachedChartEmpty is { } empty && empty >= from)
        {
            var x = X(empty);
            using var ring = new Pen(Theme.Text, 2); using var hole = new SolidBrush(BackColor);
            g.FillEllipse(hole, x - 6, plot.Bottom - 6, 12, 12); g.DrawEllipse(ring, x - 6, plot.Bottom - 6, 12, 12);
            var label = "Empty " + When(empty); var w = Theme.Measure(label, small) + 8;
            Draw(g, label, small, Theme.Text, Math.Clamp(x - w / 2, plot.Left, plot.Right - w), plot.Bottom - 30, w, 20, TextFormatFlags.HorizontalCenter);
        }
        if (Now >= Start)
        {
            var nowY = Y(QuotaMath.Project(Pool, ObservedAt, Now, Usage), max);
            using var marker = new SolidBrush(color); using var halo = new Pen(BackColor, 2);
            g.FillEllipse(marker, X(Now) - 5, nowY - 5, 10, 10); g.DrawEllipse(halo, X(Now) - 5, nowY - 5, 10, 10);
        }
    }

    void PaintAccounts(Graphics g, int max, Color color)
    {
        using var pen = new Pen(Color.FromArgb(90, color), 1.2f);
        using var dashed = new Pen(Color.FromArgb(70, color), 1.1f) { DashPattern = [3, 3] };
        foreach (var (id, series) in Pool.Series)
        {
            var points = new List<PointF>();
            DateTimeOffset? previous = null;
            foreach (var point in series.Where(p => p.At >= Start && p.At <= End && p.At <= Now))
            {
                if (previous is { } before && point.At - before > TimeSpan.FromMinutes(15))
                { if (points.Count > 1) g.DrawLines(pen, points.ToArray()); points.Clear(); }
                points.Add(new(X(point.At), Y(point.Remaining, max))); previous = point.At;
            }
            if (points.Count > 1) g.DrawLines(pen, points.ToArray());
            if (CanForecast && Pool.AccountWindows.TryGetValue(id, out var accountWindow) && End > Now)
            {
                var (w, burn) = accountWindow;
                var from = Now > Start ? Now : Start;
                var times = Enumerable.Range(0, 121).Select(i => from.AddTicks((End - from).Ticks * i / 120))
                    .Concat(QuotaMath.Resets(w, from, End).SelectMany(at => new[] { at.AddMilliseconds(-1), at })).OrderBy(t => t);
                var projected = times.Select(t => new PointF(X(t), Y(QuotaMath.ProjectWindow(w, burn, ObservedAt, t, Usage), max))).ToArray();
                if (projected.Length > 1 && projected.All(p => float.IsFinite(p.Y))) g.DrawLines(dashed, projected);
            }
        }
    }

    void FillUnder(Graphics g, List<PointF> points, Color color, int alpha)
    {
        using var area = new GraphicsPath(); area.AddLines(points.ToArray());
        area.AddLine(points[^1], new PointF(points[^1].X, plot.Bottom)); area.AddLine(new PointF(points[^1].X, plot.Bottom), new PointF(points[0].X, plot.Bottom)); area.CloseFigure();
        using var gradient = new LinearGradientBrush(new Rectangle(plot.Left, plot.Top - 1, plot.Width, plot.Height + 2), Color.FromArgb(alpha, color), Color.FromArgb(0, color), 90);
        g.FillPath(gradient, area);
    }

    void PaintDrain(Graphics g)
    {
        var rates = visible.Where(p => p.DrainPerHour.HasValue).Select(p => (p.At, Rate: p.DrainPerHour!.Value)).ToList();
        var maxRate = Math.Max(1, rates.Count > 0 ? rates.Max(p => p.Rate) * 1.15 : 1);
        for (var i = 0; i <= 2; i++)
            Draw(g, $"{maxRate * (2 - i) / 2:0.#}%/h", small, Theme.Muted, 0, plot.Top + plot.Height * i / 2 - 10, plot.Left - 12, 20, TextFormatFlags.Right);
        using var bar = new SolidBrush(Color.FromArgb(170, Accent));
        var width = Math.Clamp(plot.Width / Math.Max(1f, (float)(End - Start).TotalMinutes / 5) - 1, 2, 8);
        foreach (var rate in rates) { var h = (float)(rate.Rate / maxRate * plot.Height); g.FillRectangle(bar, X(rate.At) - width / 2, plot.Bottom - h, width, h); }
    }

    void PaintHover(Graphics g, int max)
    {
        if (hoverX is not { } hx || DrainView) return;
        var at = Start.AddTicks((long)((End - Start).Ticks * (hx - plot.Left) / (double)plot.Width));
        double? remaining = null; var kind = "";
        if (at > Now && CanForecast) { remaining = QuotaMath.Project(Pool, ObservedAt, at, Usage); kind = "projected"; }
        else if (visible.MinBy(p => Math.Abs((p.At - at).TotalSeconds)) is { } closest && Math.Abs((closest.At - at).TotalMinutes) <= 15)
        { remaining = closest.Remaining; at = closest.At; kind = "recorded"; }
        using var guide = new Pen(Color.FromArgb(110, Accent)); g.DrawLine(guide, X(at), plot.Top, X(at), plot.Bottom);
        var text = remaining is { } r && double.IsFinite(r) ? $"{When(at)}  ·  {r:0.#}% left  ·  {kind}" : $"{When(at)}  ·  no reading";
        if (remaining is { } v && double.IsFinite(v))
        {
            using var dot = new SolidBrush(Accent); using var halo = new Pen(BackColor, 2); var y = Y(v, max);
            g.FillEllipse(dot, X(at) - 5, y - 5, 10, 10); g.DrawEllipse(halo, X(at) - 5, y - 5, 10, 10);
        }
        var w = Theme.Measure(text, small) + 24; var box = new Rectangle(plot.Right - w, plot.Top - 36, w, 28);
        using var shape = Theme.Round(box, 7); using var fill = new SolidBrush(Color.FromArgb(24, 24, 24)); using var border = new Pen(Color.FromArgb(48, 48, 48));
        g.FillPath(fill, shape); g.DrawPath(border, shape);
        Draw(g, text, small, Theme.Text, box.X + 12, box.Y, box.Width - 20, box.Height, TextFormatFlags.VerticalCenter);
    }

    void PaintLegend(Graphics g)
    {
        var y = Height - 34;
        Draw(g, "Pool", small, Theme.Muted, 26, y - 10, 60, 20);
        var color = Accent;
        if (DrainView)
        {
            using var swatch = new SolidBrush(Color.FromArgb(170, color)); g.FillRectangle(swatch, 84, y - 5, 10, 10);
            Draw(g, "Observed drain", small, Theme.Muted, 102, y - 10, 140, 20);
        }
        else
        {
            using var solid = new Pen(color, 2); g.DrawLine(solid, 84, y, 102, y);
            Draw(g, "Recorded", small, Theme.Muted, 110, y - 10, 90, 20);
            if (Projection)
            {
                using var dashed = new Pen(color, 2) { DashPattern = [2, 1.5f] }; g.DrawLine(dashed, 196, y, 214, y);
                Draw(g, Usage == 1 ? "Projected" : $"Projected at {Usage:0.#}× usage", small, Theme.Muted, 222, y - 10, 180, 20);
            }
        }
        var caption = !HasData ? "" : !Fresh ? "Last reading is stale or its reset has passed. Refresh to update." :
            DrainView ? "Reset boundaries and collection gaps are excluded." : !Projection ? "Projection hidden" :
            Pool.BurnPerHour is null ? "Projection needs a few minutes of recent observations." : "";
        if (caption.Length > 0) Draw(g, caption, small, Theme.Muted, 400, y - 10, Width - 426, 20, TextFormatFlags.Right);
    }

    float X(DateTimeOffset at) => plot.Left + (float)((at - Start).TotalSeconds / (End - Start).TotalSeconds * plot.Width);
    static string When(DateTimeOffset at)
    {
        var local = at.ToLocalTime(); var days = (local.Date - DateTime.Now.Date).TotalDays;
        return days is >= -6 and <= 6 ? local.ToString("ddd h:mm tt") : local.ToString("MMM d, h:mm tt");
    }
    static string In(TimeSpan span) => span.TotalMinutes < 1 ? "Now" : span.TotalHours < 1 ? $"in {span.Minutes}m" :
        span.TotalDays < 1 ? $"in {(int)span.TotalHours}h {span.Minutes}m" : $"in {(int)span.TotalDays}d {span.Hours}h";
    static void Draw(Graphics g, string text, Font f, Color color, float x, float y, float width, float height, TextFormatFlags flags = 0) =>
        Theme.TextAt(g, text, f, color, new Rectangle((int)x, (int)y, Math.Max(1, (int)width), (int)height), flags);

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        int? next = plot.Contains(e.Location) ? e.X : null;
        if (next != hoverX) { hoverX = next; Invalidate(); }
    }
    protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); if (hoverX != null) { hoverX = null; Invalidate(); } }
    protected override void Dispose(bool disposing)
    {
        if (disposing) { title.Dispose(); amount.Dispose(); normal.Dispose(); value.Dispose(); small.Dispose(); tiny.Dispose(); }
        base.Dispose(disposing);
    }
}
