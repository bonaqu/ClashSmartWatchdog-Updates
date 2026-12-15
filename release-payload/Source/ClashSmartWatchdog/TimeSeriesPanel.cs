using System.ComponentModel;
using System.Drawing.Drawing2D;

namespace ClashSmartWatchdog;

internal sealed class TimeSeriesPanel : Panel
{
    private List<ChartPoint> _points = new();
    private IReadOnlyList<HistorySwitch> _switches = [];
    private readonly List<(float X, HistorySwitch Marker)> _markers = [];
    private PointF[] _positions = [];
    private DateTime _start, _end;
    private TimeSpan _gap, _fleetGap;
    private bool _dots;
    private bool _archive;

    private readonly Font _titleFont = new("Segoe UI", 9.25f, FontStyle.Bold);
    private readonly Font _valueFont = new("Segoe UI", 9.25f, FontStyle.Bold);
    private readonly Font _smallFont = new("Segoe UI", 7.5f);
    private readonly Pen _gridPen = new(Color.FromArgb(31, 53, 82), 1f);

    [Browsable(false)]
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public string Caption { get; set; } = "";

    [Browsable(false)]
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public string Unit { get; set; } = "";

    [Browsable(false)]
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public Color LineColor { get; set; } = Color.DeepSkyBlue;

    public TimeSeriesPanel()
    {
        DoubleBuffered = true;
        BackColor = Color.FromArgb(14, 25, 43);
        ForeColor = Color.FromArgb(235, 239, 245);
        Padding = new Padding(10);
        Margin = new Padding(4);
        MinimumSize = new Size(150, 78);
    }

    internal void SetPoints(IEnumerable<ChartPoint> points, HistorySeries? series = null,
        int sampleInterval = 10, int fleetInterval = 300, bool dots = false, bool archive = false)
    {
        _points = points.Where(x => double.IsFinite(x.Value)).OrderBy(x => x.Time).ToList();
        _switches = series?.Switches ?? [];
        _start = series?.Start ?? _points.FirstOrDefault().Time;
        _end = series?.End ?? _points.LastOrDefault().Time;
        _gap = TimeSpan.FromSeconds(Math.Max(1, sampleInterval) * 3d);
        _fleetGap = TimeSpan.FromSeconds(Math.Max(1, fleetInterval) * 3d);
        _dots = dots;
        _archive = archive;
        _positions = [];
        _markers.Clear();
        Invalidate();
    }

    private bool BreakBefore(int index)
    {
        var last = _points[index - 1];
        var point = _points[index];
        return (point.BucketStart == default ? point.Time : point.BucketStart) - last.Time >
            (last.Fleet || point.Fleet ? _fleetGap : _gap);
    }

    internal string HintAt(Point mouse)
    {
        var closest = -1;
        double distance = 10 * 10;
        for (int i = 0; i < _positions.Length; ++i)
        {
            var dx = _positions[i].X - mouse.X;
            var dy = _positions[i].Y - mouse.Y;
            if (dx * dx + dy * dy > distance) continue;
            closest = i;
            distance = dx * dx + dy * dy;
        }
        var lines = new List<string>();
        if (closest >= 0)
        {
            var p = _points[closest];
            var mark = p.Approximate ? "≈ " : "";
            lines.Add($"{p.Time.ToLocalTime():dd.MM HH:mm:ss} · {mark}{p.Value:0.##}{Unit}");
            if (!string.IsNullOrEmpty(p.Detail)) lines.Add(p.Detail);
            if (_dots)
            {
                var pixel = Point.Round(_positions[closest]);
                var n = _positions.Count(pos => Point.Round(pos) == pixel);
                if (n > 1) lines.Add($"Совпадающих точек на этом масштабе — {n}");
            }
        }
        foreach (var item in _markers.Where(m => Math.Abs(mouse.X - m.X) <= 5).Take(3))
            lines.Add($"{item.Marker.Time.ToLocalTime():dd.MM HH:mm:ss} · {item.Marker.Detail}");
        return string.Join(Environment.NewLine, lines);
    }

    // Real GDI/WinForms rendering check on the Windows CI STA thread.
    // Data ranges and viewport sizes emulate narrow laptop and large UI.
    // Does not display a form or depend on a network connection.
    internal static bool ExerciseRenderingForSelfTest()
    {
        using var panel = new TimeSeriesPanel
        {
            Caption = "Проверка продолжительной истории",
            Unit = " Mbps",
            LineColor = Color.FromArgb(89, 166, 244)
        };
        var start = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        panel.SetPoints(Enumerable.Range(0, 900).Select(i =>
            new ChartPoint(start.AddMinutes(i * 40),
                20000 + Math.Sin(i / 8.0) * 18000)));

        foreach (var size in new[]
        {
            new Size(150, 78),
            new Size(190, 108),
            new Size(300, 150),
            new Size(640, 220)
        })
        {
            panel.Size = size;
            using var bitmap = new Bitmap(size.Width, size.Height);
            panel.DrawToBitmap(bitmap, new Rectangle(Point.Empty, size));
            // Verify the custom painter actually drew the frame and graph:
            // an empty bitmap would pass a mere "did not throw" test.
            if (bitmap.GetPixel(0, 0).ToArgb() == Color.Empty.ToArgb() ||
                bitmap.GetPixel(size.Width / 2, size.Height / 2).A == 0)
                return false;
        }
        var series = new HistorySeries(start, start.AddHours(2));
        series.Switches.Add(new(start.AddHours(1), "A → B"));
        panel.SetPoints([new(start, 100), new(start.AddHours(1), 20)], series);
        if (!panel.BreakBefore(1)) return false;
        panel.SetPoints([new(start.AddMinutes(1), 100, Approximate: true, Detail: "fixture")], series, dots: true);
        using (var one = new Bitmap(panel.Width, panel.Height))
            panel.DrawToBitmap(one, new Rectangle(Point.Empty, panel.Size));
        if (panel._positions.Length != 1 || panel._markers.Count != 1 ||
            !panel.HintAt(Point.Round(panel._positions[0])).Contains("fixture") ||
            !panel.HintAt(new Point((int)panel._markers[0].X, 40)).Contains("A → B")) return false;
        // Also paint the genuinely empty graph on a narrow viewport; in
        // particular, its placeholder must not trigger rendering exceptions.
        panel.SetPoints(Array.Empty<ChartPoint>());
        panel.Size = new Size(190, 108);
        using (var emptyBitmap = new Bitmap(190, 108))
            panel.DrawToBitmap(emptyBitmap, new Rectangle(Point.Empty, panel.Size));
        return true;
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _gridPen.Dispose();
            _smallFont.Dispose();
            _valueFont.Dispose();
            _titleFont.Dispose();
        }
        base.Dispose(disposing);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);

        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.ClearTypeGridFit;

        using var linePen = new Pen(LineColor, 2.0f);

        g.Clear(Parent?.BackColor ?? DarkUiPalette.Bg);
        UiCorners.Draw(g, ClientRectangle, LogicalToDeviceUnits(9), BackColor, DarkUiPalette.Border);

        const int left = 10;
        const int right = 10;
        var titleRect = new Rectangle(left, 6, Math.Max(30, Width - left - right), 22);
        var currentText = _points.Count > 0
            ? (_points[^1].Approximate ? "≈ " : "") + _points[^1].Value.ToString("0.#") + Unit : "";
        var currentWidth = string.IsNullOrEmpty(currentText) ? 0 : TextRenderer.MeasureText(currentText, _valueFont).Width;
        var captionWidth = TextRenderer.MeasureText(Caption, _titleFont).Width;
        var canShareHeader = !string.IsNullOrEmpty(currentText) && captionWidth + currentWidth + 28 <= titleRect.Width;

        var captionRect = titleRect;
        if (canShareHeader)
            captionRect.Width = Math.Max(20, titleRect.Width - currentWidth - 14);

        TextRenderer.DrawText(
            g, Caption, _titleFont, captionRect, Color.FromArgb(220, 226, 236),
            TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);

        if (canShareHeader)
        {
            var valueRect = new Rectangle(titleRect.Right - currentWidth - 2, titleRect.Top, currentWidth + 2, titleRect.Height);
            TextRenderer.DrawText(
                g, currentText, _valueFont, valueRect, Color.FromArgb(220, 226, 236),
                TextFormatFlags.Right | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix);
        }

        // Tiny overview charts already have metric cards above them. If title + value do not fit
        // on one line, omit the duplicate current value instead of drawing text over text.
        var chartTop = 31f;
        var chartBottomReserve = 22f;
        // Long values ("12345.6 Mbps") used to collide with the plot when the
        // y-axis was hard-coded to 38 or 46px. Measure labels instead.
        var min = _points.Count > 0 ? _points.Min(x => x.Value) : 0;
        var max = _points.Count > 0 ? _points.Max(x => x.Value) : 0;
        if (Math.Abs(max - min) < 0.001)
        {
            var pad = Math.Max(1, Math.Abs(max) * .05);
            min -= pad;
            max += pad;
        }
        else
        {
            var pad = (max - min) * .08;
            min -= pad;
            max += pad;
        }
        // Measure the ACTUAL padded y-axis labels, not the raw samples:
        // a boundary like 999 -> 1079 needs an additional digit of space.
        var axisLabelWidth = Math.Max(
            TextRenderer.MeasureText(max.ToString("0.#") + Unit, _smallFont).Width,
            TextRenderer.MeasureText(min.ToString("0.#") + Unit, _smallFont).Width);
        var axisLeft = Math.Clamp(axisLabelWidth + 10, 38, Math.Max(38, Width / 3));
        var rect = new RectangleF(
            axisLeft,
            chartTop,
            Math.Max(10, Width - axisLeft - 12),
            Math.Max(10, Height - chartTop - chartBottomReserve));

        _markers.Clear();
        var firstTicks = _start.Ticks;
        var durationTicks = _end.Ticks - firstTicks;
        if (_switches.Count > 0 && durationTicks > 0)
        {
            using var switchPen = new Pen(Color.FromArgb(180, 193, 172, 246), 1f) { DashStyle = DashStyle.Dash };
            foreach (var marker in _switches)
            {
                var x = rect.Left + rect.Width * (float)((marker.Time.Ticks - firstTicks) / (double)durationTicks);
                _markers.Add((x, marker));
                g.DrawLine(switchPen, x, rect.Top, x, rect.Bottom);
            }
        }

        if (_points.Count == 0)
        {
            // A no-data state should be readable at 150-220px, not truncated
            // to "Пока недостаточно исто..." with grid lines through its text.
            var emptyLabel = _dots ? "Нет замеров" : _archive ? "Нет старых снимков" : rect.Width < 225 ? "Нет данных" : "Пока недостаточно истории";
            TextRenderer.DrawText(
                g, emptyLabel, _smallFont,
                Rectangle.Round(new RectangleF(rect.Left + 4, rect.Top, Math.Max(20, rect.Width - 8),
                    Math.Max(20, rect.Height))),
                Color.FromArgb(138, 153, 174),
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter |
                TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
            return;
        }

        for (var i = 0; i <= 3; i++)
        {
            var y = rect.Top + rect.Height * i / 3f;
            g.DrawLine(_gridPen, rect.Left, y, rect.Right, y);
        }

        // X represents elapsed time, not row index. Missing measurements
        // produce a real gap in the timeline rather than appearing uniformly
        // spaced, which used to misrepresent long history ranges.
        var points = _positions = new PointF[_points.Count];
        for (var i = 0; i < _points.Count; i++)
        {
            var fraction = durationTicks <= 0
                ? i / (double)Math.Max(1, _points.Count - 1)
                : (_points[i].Time.Ticks - firstTicks) / (double)durationTicks;
            var x = rect.Left + rect.Width * (float)Math.Clamp(fraction, 0, 1);
            var y = rect.Bottom - (float)((_points[i].Value - min) / (max - min)) * rect.Height;
            points[i] = new PointF(x, y);
        }

        using var solid = new SolidBrush(LineColor);
        using var approximate = new Pen(Color.FromArgb(255, 202, 97), 2f);
        for (var i = 0; i < points.Length; ++i)
        {
            var point = points[i];
            if (_dots)
            {
                if (_points[i].Approximate)
                    g.DrawEllipse(approximate, point.X - 3, point.Y - 3, 6, 6);
                else
                    g.FillEllipse(solid, point.X - 3, point.Y - 3, 6, 6);
            }
            else if (i > 0 && !BreakBefore(i))
                g.DrawLine(linePen, points[i - 1], point);
            else
                g.FillEllipse(solid, point.X - 2, point.Y - 2, 4, 4);
        }

        var maxText = max.ToString("0.#") + Unit;
        var minText = min.ToString("0.#") + Unit;
        TextRenderer.DrawText(g, maxText, _smallFont, new Rectangle(3, (int)rect.Top - 2, Math.Max(30, (int)axisLeft - 6), 18),
            Color.FromArgb(150, 158, 171), TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
        // At the minimum supported chart height both labels would overlap.
        // Omit the lower duplicate until there is enough vertical space.
        if (rect.Height >= 38)
            TextRenderer.DrawText(g, minText, _smallFont, new Rectangle(3, (int)rect.Bottom - 14, Math.Max(30, (int)axisLeft - 6), 18),
                Color.FromArgb(150, 158, 171), TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);

        var showDay = _end - _start >= TimeSpan.FromHours(24);
        var format = showDay ? "dd.MM" : "HH:mm";
        var start = _start.ToLocalTime().ToString(format);
        var end = _end.ToLocalTime().ToString(format);
        // At the minimum chart width, the start/end rectangles overlap.
        // Keep the latest timestamp visible rather than painting both atop
        // each other. Wider charts show the full range.
        if (rect.Width >= 120)
            TextRenderer.DrawText(g, start, _smallFont, new Rectangle((int)rect.Left, (int)rect.Bottom + 2, 52, 18),
                Color.FromArgb(150, 158, 171), TextFormatFlags.Left | TextFormatFlags.NoPrefix);
        TextRenderer.DrawText(g, end, _smallFont, new Rectangle(Math.Max((int)rect.Left, (int)rect.Right - 52), (int)rect.Bottom + 2, 52, 18),
            Color.FromArgb(150, 158, 171), TextFormatFlags.Right | TextFormatFlags.NoPrefix);
    }
}
