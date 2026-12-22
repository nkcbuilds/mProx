using System.Drawing.Drawing2D;
using System.Drawing.Imaging;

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
    int max = 100;
    List<PoolPoint> visible = [];
    List<(DateTimeOffset Start, DateTimeOffset End, double Rate)> drainBars = [];
    TimeSpan drainBucket = TimeSpan.FromMinutes(5);
    double drainMax = 1;
    int? hoverX;
    Bitmap? layer;
    object? layerKey;
    (PoolView Pool, DateTimeOffset At, DateTimeOffset Horizon, DateTimeOffset End, double Usage)? forecastKey;
    DateTimeOffset? cachedPoolEmpty, cachedChartEmpty, cachedFirstEmpty;
    List<(DateTimeOffset At, double Gain)> cachedGains = [];
    readonly Font title = Theme.Font(12, true), amount = Theme.Display(30), normal = Theme.Font(10), value = Theme.Font(11, true),
        small = Theme.Font(9), tiny = Theme.Font(8.5f);
    static readonly TimeSpan[] Buckets = [TimeSpan.FromMinutes(5), TimeSpan.FromMinutes(10), TimeSpan.FromMinutes(15), TimeSpan.FromMinutes(30),
        TimeSpan.FromHours(1), TimeSpan.FromHours(2), TimeSpan.FromHours(3), TimeSpan.FromHours(6), TimeSpan.FromHours(12), TimeSpan.FromDays(1)];

    internal QuotaCard()
    {
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
        SetStyle(ControlStyles.Selectable, false); TabStop = false;
        Height = 470; BackColor = Theme.Surface; ForeColor = Theme.Text; Margin = new Padding(0, 0, 0, 18);
        AccessibleRole = AccessibleRole.Chart;
    }

    // Narrow cards move the four stats below the headline figure instead of truncating them.
    bool Compact => Width < 1000;
    protected override void OnSizeChanged(EventArgs e) { base.OnSizeChanged(e); var h = Compact ? 524 : 470; if (Height != h) Height = h; }
    internal Color Accent => Theme.ProviderColor(Provider);
    Color ProjectedColor => Theme.Shade(Accent, .3);
    bool HasData => Pool.Total > 0 && Pool.Loaded == Pool.Total;
    internal bool Fresh => Pool.Fresh && ObservedAt > Now.AddMinutes(-15) && Pool.Windows.All(w => w.Window.ResetAt > Now.ToUnixTimeSeconds());
    internal bool CanForecast => Projection && Fresh && Pool.BurnPerHour.HasValue;
    DateTimeOffset Horizon => End > ObservedAt.AddDays(7) ? End : ObservedAt.AddDays(7);

    internal int LayerRenders { get; private set; }
    internal Rectangle PlotBounds => plot;
    internal int HistorySegments { get; private set; }
    internal string EmptyMessage { get; private set; } = "";
    internal IReadOnlyList<PoolPoint> VisibleHistory => visible;
    internal IReadOnlyList<(DateTimeOffset Start, DateTimeOffset End, double Rate)> DrainBars => drainBars;
    internal TimeSpan DrainBucket => drainBucket;

    object LayerKey() => (Pool, Provider, ObservedAt, Now.UtcTicks / TimeSpan.TicksPerMinute, Start, End,
        (RangeDays, BurnHours, Projection, DrainView, ShowAccounts, Usage, Size, Fresh));

    protected override void OnPaint(PaintEventArgs e)
    {
        if (Width <= 0 || Height <= 0) return;
        if (layer is null || layer.Size != Size || !Equals(LayerKey(), layerKey))
        {
            if (layer is null || layer.Size != Size) { layer?.Dispose(); layer = new Bitmap(Width, Height, PixelFormat.Format32bppRgb); }
            using (var g = Graphics.FromImage(layer)) RenderLayer(g);
            layerKey = LayerKey(); LayerRenders++;
        }
        e.Graphics.CompositingMode = CompositingMode.SourceCopy;
        e.Graphics.DrawImage(layer, ClientRectangle, ClientRectangle, GraphicsUnit.Pixel);
        e.Graphics.CompositingMode = CompositingMode.SourceOver;
        e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
        PaintHover(e.Graphics);
    }

    void RenderLayer(Graphics g)
    {
        g.SmoothingMode = SmoothingMode.AntiAlias; g.Clear(Parent?.BackColor ?? Theme.Background);
        using (var shape = Theme.Round(new RectangleF(0, 0, Width - 1, Height - 1), 14))
        {
            using var fill = new SolidBrush(BackColor); g.FillPath(fill, shape);
            using var border = new Pen(Theme.Border); g.DrawPath(border, shape);
        }
        if (Start == default || End <= Start) { Start = Now.AddHours(-RangeDays * 24 * .3); End = Start.AddDays(RangeDays); }
        PaintHeader(g);
        plot = new Rectangle(70, Compact ? 204 : 150, Math.Max(60, Width - 98), Math.Max(80, Height - (Compact ? 282 : 228)));
        visible = InRange(Pool.History);
        max = Math.Max(100, Pool.Total * 100);
        drainBars = DrainView ? Bin() : [];
        PaintAxes(g);
        EmptyMessage = "";
        HistorySegments = 0;
        if (Now >= Start && Now <= End)
        {
            var nowX = X(Now);
            using var nowPen = new Pen(Color.FromArgb(70, 70, 70)); g.DrawLine(nowPen, nowX, plot.Top - 6, nowX, plot.Bottom + 22);
            Draw(g, "Now", small, Theme.Muted, nowX - 30, plot.Top - 30, 60, 20, TextFormatFlags.HorizontalCenter);
        }
        var hasHistory = visible.Any(p => p.At >= Start && p.At <= End);
        if (DrainView && drainBars.Count > 0) PaintDrain(g);
        else if (!DrainView && (hasHistory || (CanForecast && End > Now))) PaintRemaining(g);
        else PaintEmpty(g);
        PaintLegend(g);
        AccessibleName = $"{QuotaMath.ProviderName(Provider)} {Pool.Kind} quota history";
        AccessibleDescription = $"{Pool.Kind}, {Pool.Loaded} of {Pool.Total} accounts loaded. " + (HasData ? $"{Pool.Remaining:0.#} percentage points last reported remaining." : "No complete reading.");
    }

    List<PoolPoint> InRange(List<PoolPoint> points)
    {
        var limit = End < Now ? End : Now;
        var lo = points.FindIndex(p => p.At >= Start);
        var hi = points.FindLastIndex(p => p.At <= limit);
        if (lo < 0 || hi < lo) return [];
        if (lo > 0) lo--;
        if (hi + 1 < points.Count && points[hi + 1].At <= Now) hi++;
        return points.GetRange(lo, hi - lo + 1);
    }

    void PaintEmpty(Graphics g)
    {
        var (heading, detail) = Pool.Total == 0 ? ("Your quota history starts here", $"Add a {(Provider == "claude" ? "Claude" : "ChatGPT")} account in Accounts to see its limits.")
            : DrainView && visible.Count > 0 ? ("No measurable drain in this range", "Drain needs consecutive readings within one reset window.")
            : Pool.History.Count > 0 ? ("No readings in this date range", "Use Today to return to recent observations.")
            : HasData ? ("Collecting pool history", "The chart starts once every account in this pool has a complete reading. Adding an account starts a new pool history.")
            : ("Waiting for quota observations", "Refresh credentials with the proxy running. Unavailable limits are never treated as zero.");
        EmptyMessage = heading;
        var width = Math.Min(plot.Width, Math.Max(Theme.Measure(heading, title), Theme.Measure(detail, normal)) + 32);
        using (var backing = new SolidBrush(BackColor)) g.FillRectangle(backing, plot.Left + (plot.Width - width) / 2, plot.Top + plot.Height / 2 - 36, width, 72);
        Draw(g, heading, title, Theme.Text, plot.Left, plot.Top + plot.Height / 2 - 30, plot.Width, 28, TextFormatFlags.HorizontalCenter);
        Draw(g, detail, normal, Theme.Muted, plot.Left, plot.Top + plot.Height / 2 + 4, plot.Width, 26, TextFormatFlags.HorizontalCenter);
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
        var key = (Pool, ObservedAt, Horizon, End, Usage);
        if (forecast && forecastKey != key)
        {
            cachedPoolEmpty = QuotaMath.PoolEmpty(Pool, ObservedAt, Horizon, Usage);
            cachedChartEmpty = End == Horizon ? cachedPoolEmpty : QuotaMath.PoolEmpty(Pool, ObservedAt, End, Usage);
            cachedFirstEmpty = QuotaMath.FirstEmpty(Pool, ObservedAt, Horizon, Usage);
            cachedGains = QuotaMath.ResetGains(Pool, ObservedAt, End > ObservedAt.AddDays(30) ? End : ObservedAt.AddDays(30), Usage);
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
        var (resetLabel, reset) = gains.Count > 0 ? ($"Next reset  +{gains[0].Gain:0}%", When(gains[0].At))
            : Pool.NextReset is { } next && next > Now ? ($"Next reset  +{Pool.Windows.Where(w => w.Window.ResetAt == next.ToUnixTimeSeconds()).Sum(w => w.Window.Used):0}%", When(next))
            : ("Next reset", "Not reported");
        columns.Add((resetLabel, reset, false));
        columns.Add(($"Burn, last {BurnHours}h", Pool.BurnPerHour is { } burn && Fresh ? $"{burn:0.#}%/h" : Fresh ? "Collecting" : "—", false));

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

    void PaintAxes(Graphics g)
    {
        using var grid = new Pen(Theme.Grid);
        for (var i = 0; i <= 2; i++)
        {
            var y = plot.Top + plot.Height * i / 2;
            g.DrawLine(grid, plot.Left, y, plot.Right, y);
            var label = DrainView ? $"{drainMax * (2 - i) / 2:0.#}%/h" : $"{max * (2 - i) / 2}%";
            Draw(g, label, small, Theme.Muted, 0, y - 10, plot.Left - 12, 20, TextFormatFlags.Right);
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

    float Y(double v) => plot.Bottom - (float)(Math.Clamp(v, 0, max) / max * plot.Height);

    // Gaps longer than a collection interval stay visible rather than being interpolated.
    static List<List<T>> Segments<T>(IEnumerable<T> items, Func<T, DateTimeOffset> at)
    {
        var groups = new List<List<T>>(); DateTimeOffset? previous = null;
        foreach (var item in items)
        {
            if (previous is null || at(item) - previous > TimeSpan.FromMinutes(15)) groups.Add([]);
            groups[^1].Add(item); previous = at(item);
        }
        return groups;
    }

    double LabelThreshold => Math.Max(5, max * .1);
    const int MaxLabels = 6;

    void PaintRemaining(Graphics g)
    {
        var color = Accent;
        var state = g.Save(); g.SetClip(Rectangle.Inflate(plot, 0, 30));
        var segments = Segments(visible, p => p.At);
        HistorySegments = segments.Count;
        if (ShowAccounts) PaintAccountHistory(g);
        using var line = new Pen(color, 2f) { LineJoin = LineJoin.Round };
        foreach (var segment in segments)
        {
            var points = segment.Select(p => new PointF(X(p.At), Y(p.Remaining))).ToList();
            if (points.Count > 1)
            {
                if (!ShowAccounts) FillUnder(g, points, color, 46);
                g.DrawLines(line, points.ToArray());
            }
            else { using var dot = new SolidBrush(color); g.FillEllipse(dot, points[0].X - 3, points[0].Y - 3, 6, 6); }
        }
        var rises = Enumerable.Range(1, Math.Max(0, visible.Count - 1))
            .Select(i => (Point: visible[i], Rise: visible[i].Remaining - visible[i - 1].Remaining, Gap: visible[i].At - visible[i - 1].At))
            .Where(r => r.Rise >= LabelThreshold && r.Gap <= TimeSpan.FromMinutes(15) && X(r.Point.At) >= plot.Left && X(r.Point.At) <= plot.Right).ToList();
        var lastLabel = float.MinValue;
        foreach (var (point, rise, _) in rises.Count <= MaxLabels ? rises : [])
        {
            var x = X(point.At); if (x - lastLabel < 46) continue;
            Draw(g, $"+{rise:0}%", tiny, Theme.Muted, x - 30, Y(point.Remaining) - 22, 60, 18, TextFormatFlags.HorizontalCenter); lastLabel = x;
        }
        g.Restore(state);
        if (!CanForecast || End <= Now) return;

        var from = Now > Start ? Now : Start;
        var times = ProjectionTimes(from, Pool.Windows.Select(w => w.Window));
        var projected = times.Select(t => new PointF(X(t), Y(QuotaMath.Project(Pool, ObservedAt, t, Usage)))).ToList();
        if (ShowAccounts) PaintAccountProjection(g, times);
        if (projected.Count > 1)
        {
            if (!ShowAccounts) FillUnder(g, projected, color, 18);
            using var forecast = new Pen(ProjectedColor, 1.7f) { DashPattern = [3.5f, 2.5f] };
            g.DrawLines(forecast, projected.ToArray());
        }
        var lastGain = float.MinValue;
        var labeled = cachedGains.Where(r => r.At > from && r.At <= End && r.Gain >= LabelThreshold).ToList();
        foreach (var (at, gain) in labeled.Count <= MaxLabels ? labeled : labeled.Take(1))
        {
            var x = X(at); if (x - lastGain < 50 || Math.Abs(x - X(Now)) < 36) continue;
            Draw(g, $"+{gain:0}%", tiny, Theme.Muted, x - 30, Y(QuotaMath.Project(Pool, ObservedAt, at, Usage)) - 22, 60, 18, TextFormatFlags.HorizontalCenter); lastGain = x;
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
            var nowY = Y(QuotaMath.Project(Pool, ObservedAt, Now, Usage));
            using var marker = new SolidBrush(color); using var halo = new Pen(BackColor, 2);
            g.FillEllipse(marker, X(Now) - 5, nowY - 5, 10, 10); g.DrawEllipse(halo, X(Now) - 5, nowY - 5, 10, 10);
        }
    }

    List<DateTimeOffset> ProjectionTimes(DateTimeOffset from, IEnumerable<QuotaWindow> windows)
    {
        var resets = windows.SelectMany(w => QuotaMath.Resets(w, from, End)).Distinct();
        return Enumerable.Range(0, 241).Select(i => from.AddTicks((End - from).Ticks * i / 240))
            .Concat(resets.SelectMany(at => new[] { at.AddMilliseconds(-1), at })).Where(t => t >= from && t <= End).Distinct().OrderBy(t => t).ToList();
    }

    internal Color AccountShade(int index, int count) => count <= 1 ? Theme.Shade(Accent, -.2) : Theme.Shade(Accent, -.55 + .8 * index / (count - 1));

    internal static List<(DateTimeOffset At, double[] Cumulative)> StackHistory(PoolView pool, IEnumerable<PoolPoint> times)
    {
        var lookups = pool.Series.Values.Select(s => s.GroupBy(p => p.At).ToDictionary(g => g.Key, g => g.Last().Remaining)).ToList();
        var result = new List<(DateTimeOffset, double[])>();
        foreach (var point in times)
        {
            if (lookups.Count == 0 || lookups.Any(l => !l.ContainsKey(point.At))) continue;
            var sums = new double[lookups.Count]; double total = 0;
            for (var i = 0; i < lookups.Count; i++) { total += lookups[i][point.At]; sums[i] = total; }
            result.Add((point.At, sums));
        }
        return result;
    }

    void PaintAccountHistory(Graphics g)
    {
        var stacks = StackHistory(Pool, visible);
        var count = Pool.Series.Count;
        foreach (var segment in Segments(stacks, s => s.At).Where(s => s.Count > 1))
            PaintBands(g, segment.Select(s => (X(s.At), s.Cumulative)).ToList(), count, 200, false);
    }

    void PaintAccountProjection(Graphics g, List<DateTimeOffset> times)
    {
        var windows = Pool.Series.Keys.Select(id => Pool.AccountWindows.TryGetValue(id, out var w) ? w : ((QuotaWindow, double?)?)null).ToList();
        if (windows.Any(w => w is null)) return;
        var stacks = times.Select(t =>
        {
            var sums = new double[windows.Count]; double total = 0;
            for (var i = 0; i < windows.Count; i++) { total += QuotaMath.ProjectWindow(windows[i]!.Value.Item1, windows[i]!.Value.Item2, ObservedAt, t, Usage); sums[i] = total; }
            return (X(t), sums);
        }).ToList();
        if (stacks.Count > 1 && stacks.All(s => s.sums.All(double.IsFinite))) PaintBands(g, stacks, windows.Count, 60, true);
    }

    void PaintBands(Graphics g, List<(float X, double[] Cumulative)> stack, int count, int alpha, bool projected)
    {
        for (var i = count - 1; i >= 0; i--)
        {
            var upper = stack.Select(s => new PointF(s.X, Y(s.Cumulative[i]))).ToList();
            var lower = stack.Select(s => new PointF(s.X, i == 0 ? plot.Bottom : Y(s.Cumulative[i - 1]))).Reverse().ToList();
            using var band = new GraphicsPath(); band.AddLines(upper.Concat(lower).ToArray()); band.CloseFigure();
            var shade = AccountShade(i, count);
            using var fill = new SolidBrush(Color.FromArgb(alpha, shade)); g.FillPath(fill, band);
            using var edge = new Pen(Color.FromArgb(projected ? 110 : 170, BackColor), 1f);
            g.DrawLines(edge, upper.ToArray());
        }
    }

    void FillUnder(Graphics g, List<PointF> points, Color color, int alpha)
    {
        using var area = new GraphicsPath(); area.AddLines(points.ToArray());
        area.AddLine(points[^1], new PointF(points[^1].X, plot.Bottom)); area.AddLine(new PointF(points[^1].X, plot.Bottom), new PointF(points[0].X, plot.Bottom)); area.CloseFigure();
        using var gradient = new LinearGradientBrush(new Rectangle(plot.Left, plot.Top - 1, plot.Width, plot.Height + 2), Color.FromArgb(alpha, color), Color.FromArgb(0, color), 90);
        g.FillPath(gradient, area);
    }

    List<(DateTimeOffset Start, DateTimeOffset End, double Rate)> Bin()
    {
        var span = End - Start;
        drainBucket = Buckets.FirstOrDefault(b => plot.Width * (double)b.Ticks / span.Ticks >= 6, Buckets[^1]);
        var bucket = drainBucket;
        var localDay = Start.ToLocalTime().Date;
        var origin = new DateTimeOffset(localDay, TimeZoneInfo.Local.GetUtcOffset(localDay));
        DateTimeOffset BucketStart(DateTimeOffset at)
        {
            return origin.AddTicks((at - origin).Ticks / bucket.Ticks * bucket.Ticks);
        }
        var totals = new Dictionary<DateTimeOffset, (double Used, double Hours)>();
        for (var index = 1; index < visible.Count; index++)
        {
            var previous = visible[index - 1]; var current = visible[index];
            var duration = current.At - previous.At;
            if (duration <= TimeSpan.Zero || duration > TimeSpan.FromMinutes(15) ||
                current.DrainPerHour is not { } rate || !double.IsFinite(rate) || rate < 0) continue;
            var cursor = previous.At > Start ? previous.At : Start;
            var until = current.At < End ? current.At : End;
            if (until > Now) until = Now;
            while (cursor < until)
            {
                var start = BucketStart(cursor);
                var end = start + bucket < until ? start + bucket : until;
                var hours = (end - cursor).TotalHours;
                totals.TryGetValue(start, out var total);
                totals[start] = (total.Used + rate * hours, total.Hours + hours);
                cursor = end;
            }
        }
        var bars = totals.OrderBy(pair => pair.Key)
            .Select(pair => (Start: pair.Key, End: pair.Key + bucket, Rate: pair.Value.Used / pair.Value.Hours)).ToList();
        drainMax = Nice(Math.Max(1, bars.Count > 0 ? bars.Max(b => b.Rate) * 1.1 : 1));
        return bars;
    }
    static double Nice(double value)
    {
        var power = Math.Pow(10, Math.Floor(Math.Log10(value)));
        foreach (var step in new[] { 1, 2, 2.5, 5, 10 }) if (step * power >= value) return step * power;
        return 10 * power;
    }

    RectangleF BarBounds((DateTimeOffset Start, DateTimeOffset End, double Rate) bar)
    {
        var left = Math.Max(plot.Left, X(bar.Start) + .5f); var right = Math.Min(plot.Right, X(bar.End) - .5f);
        var h = (float)(Math.Clamp(bar.Rate, 0, drainMax) / drainMax * plot.Height);
        return new RectangleF(left, plot.Bottom - h, Math.Max(1, right - left), h);
    }

    void PaintDrain(Graphics g)
    {
        using var brush = new SolidBrush(Color.FromArgb(190, Accent));
        foreach (var bar in drainBars) g.FillRectangle(brush, BarBounds(bar));
    }

    DateTimeOffset TimeAt(int x) => Start.AddTicks((long)((End - Start).Ticks * (x - plot.Left) / (double)plot.Width));

    void PaintHover(Graphics g)
    {
        if (hoverX is not { } hx) return;
        var at = TimeAt(hx);
        string text;
        if (DrainView)
        {
            var match = drainBars.FirstOrDefault(b => b.Start <= at && at < b.End);
            if (match.End == default) text = $"{When(at)}  ·  no drain reading";
            else
            {
                using var highlight = new SolidBrush(Theme.Shade(Accent, .3)); g.FillRectangle(highlight, BarBounds(match));
                text = $"{When(match.Start)}  ·  {match.Rate:0.#}%/h average drain"; at = match.Start;
            }
        }
        else
        {
            double? remaining = null; var kind = "";
            if (at > Now && CanForecast) { remaining = QuotaMath.Project(Pool, ObservedAt, at, Usage); kind = "projected"; }
            else if (visible.Where(p => p.At >= Start && p.At <= End).MinBy(p => Math.Abs((p.At - at).TotalSeconds)) is { } closest && Math.Abs((closest.At - at).TotalMinutes) <= 15)
            { remaining = closest.Remaining; at = closest.At; kind = "recorded"; }
            using var guide = new Pen(Color.FromArgb(110, Accent)); g.DrawLine(guide, X(at), plot.Top, X(at), plot.Bottom);
            text = remaining is { } r && double.IsFinite(r) ? $"{When(at)}  ·  {r:0.#}% left  ·  {kind}" : $"{When(at)}  ·  no reading";
            if (remaining is { } v && double.IsFinite(v))
            {
                using var dot = new SolidBrush(kind == "projected" ? ProjectedColor : Accent); using var halo = new Pen(BackColor, 2); var y = Y(v);
                g.FillEllipse(dot, X(at) - 5, y - 5, 10, 10); g.DrawEllipse(halo, X(at) - 5, y - 5, 10, 10);
            }
        }
        var w = Theme.Measure(text, small) + 24; var anchor = X(at);
        var left = anchor + 12 + w <= plot.Right ? anchor + 12 : anchor - 12 - w;
        var box = new Rectangle((int)Math.Max(plot.Left, left), plot.Top + 6, w, 28);
        using var shape = Theme.Round(box, 7); using var fill = new SolidBrush(Color.FromArgb(24, 24, 24)); using var border = new Pen(Color.FromArgb(48, 48, 48));
        g.FillPath(fill, shape); g.DrawPath(border, shape);
        Draw(g, text, small, Theme.Text, box.X + 12, box.Y, box.Width - 20, box.Height, TextFormatFlags.VerticalCenter);
    }

    void PaintLegend(Graphics g)
    {
        var y = Height - 34; var x = 26;
        Draw(g, "Pool", small, Theme.Muted, x, y - 10, 60, 20); x += 58;
        void Label(string text) { Draw(g, text, small, Theme.Muted, x, y - 10, Theme.Measure(text, small) + 4, 20); x += Theme.Measure(text, small) + 22; }
        if (DrainView)
        {
            using var swatch = new SolidBrush(Color.FromArgb(190, Accent)); g.FillRectangle(swatch, x, y - 5, 10, 10); x += 18;
            Label(drainBucket.TotalHours >= 1 ? $"Observed drain, {drainBucket.TotalHours:0}h average" : $"Observed drain, {drainBucket.TotalMinutes:0}m average");
        }
        else
        {
            using var solid = new Pen(Accent, 2); g.DrawLine(solid, x, y, x + 18, y); x += 26;
            Label("Recorded");
            if (Projection)
            {
                using var dashed = new Pen(ProjectedColor, 2) { DashPattern = [2, 1.5f] }; g.DrawLine(dashed, x, y, x + 18, y); x += 26;
                Label(Usage == 1 ? "Projected" : $"Projected at {Usage:0.#}× usage");
            }
            if (ShowAccounts)
            {
                var count = Math.Max(1, Pool.Series.Count);
                for (var i = 0; i < Math.Min(count, 3); i++)
                {
                    using var swatch = new SolidBrush(AccountShade(count <= 3 ? i : i * (count - 1) / 2, count)); g.FillRectangle(swatch, x, y - 5, 8, 10); x += 9;
                }
                x += 7; Label("Accounts, stacked");
            }
        }
        var caption = !HasData ? "" : !Fresh ? "Last reading is stale or its reset has passed. Refresh to update." :
            DrainView ? "Reset boundaries and collection gaps are excluded." : !Projection ? "Projection hidden" :
            Pool.BurnPerHour is null ? "Projection needs a few minutes of recent observations." : "";
        if (caption.Length > 0 && Width - 26 - x > 80) Draw(g, caption, small, Theme.Muted, x, y - 10, Width - 26 - x, 20, TextFormatFlags.Right);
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
        if (disposing) { layer?.Dispose(); title.Dispose(); amount.Dispose(); normal.Dispose(); value.Dispose(); small.Dispose(); tiny.Dispose(); }
        base.Dispose(disposing);
    }
}
