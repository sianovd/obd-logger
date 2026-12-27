using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace ObdLogger.Desktop;

/// <summary>A stack of charts over one time axis. The mouse shows the values of its moment in all of them, dragging
/// zooms into a stretch and a double click brings the whole back.</summary>
sealed class ChartStack
{
    readonly List<ChartView> views = [];
    readonly StackPanel body = new();
    readonly TextBlock moment;
    readonly ComboBox more;
    readonly CarProfile car;
    readonly bool live;
    History? history;
    double from, to = 1;
    (double From, double To)? zoom;
    /// <summary>Where the mouse is, and where it was pressed, as parts of the width.</summary>
    double? pointed, pressed;
    int known;

    /// <param name="car">Knows the names of the values that have no chart of their own.</param>
    /// <param name="live">Without the mouse the newest values are shown.</param>
    public ChartStack(Panel parent, CarProfile car, bool live)
    {
        (this.car, this.live) = (car, live);
        moment = Ui.Text(parent, 14, Ui.Soft, below: 8);
        more = new ComboBox { Width = 340, HorizontalAlignment = HorizontalAlignment.Left, Margin = new(0, 0, 0, 12), IsEditable = false, FontSize = 14 };
        System.Windows.Automation.AutomationProperties.SetName(more, Say.It("Add a chart of another value"));
        more.SelectionChanged += (_, _) => { if (more.SelectedItem is Other { Chart: not null } other) more.Dispatcher.BeginInvoke(() => Add(other)); };
        parent.Children.Add(more);
        parent.Children.Add(body);
        foreach (var chart in Chart.All) Put(new ChartView(chart, this));
    }

    sealed record Other(string Text, Chart? Chart) { public override string ToString() => Text; }

    double From => zoom?.From ?? from;
    double To => zoom?.To ?? to;

    public void Show(History? values, double start, double end)
    {
        if (history != values) { zoom = null; known = 0; }
        (history, from, to) = (values, start, Math.Max(end, start + 1));
        Offer();
        Redraw();
    }

    public void Whole() { zoom = null; Redraw(); }

    void Put(ChartView view, int at = -1)
    {
        views.Add(view);
        if (at < 0) body.Children.Add(view); else body.Children.Insert(at, view);
    }

    void Add(Other other)
    {
        // Walking the closed list with the keyboard may ask for the same one again.
        if (other.Chart is not { } chart || views.Any(v => v.Chart == chart)) return;
        more.IsDropDownOpen = false;
        Put(new ChartView(chart, this), 0);
        known = 0;
        Offer();
        Redraw();
    }

    /// <summary>Everything else that was read can be drawn too.</summary>
    void Offer()
    {
        var names = history?.Names ?? [];
        if (names.Count == known || more.IsDropDownOpen) return;
        known = names.Count;
        var drawn = views.SelectMany(v => v.Chart.Lines).Select(l => l.Name).ToHashSet();
        var byName = car.Values.GroupBy(v => v.RecordedAs).ToDictionary(g => g.Key, g => g.First());
        var others = names.Where(n => !drawn.Contains(n)).Select(n =>
        {
            var value = byName.GetValueOrDefault(n);
            var title = value?.Title ?? Say.It(n.Replace('_', ' '));
            return new Other(title, new Chart(title, Say.It(value?.Unit ?? ""), "0.##", 1, new Line(n, title)));
        }).OrderBy(o => o.Text, StringComparer.Create(Say.Culture, true)).ToList();
        more.Items.Clear();
        more.Items.Add(new Other(Say.With($"Add a chart of another value ({others.Count})"), null));
        foreach (var other in others) more.Items.Add(other);
        more.SelectedIndex = 0;
        more.Show(others.Count > 0);
    }

    void Point(double? at, bool? down = null)
    {
        pointed = at;
        if (down == true) pressed = at;
        if (down == false && pressed is { } start && at is { } end)
        {
            pressed = null;
            // A shorter move is only a click.
            if (Math.Abs(end - start) > 0.01 && (To - From) * Math.Abs(end - start) > 0.5)
                zoom = (Time(Math.Min(start, end)), Time(Math.Max(start, end)));
        }
        Redraw();
    }

    double Time(double part) => From + part * (To - From);

    void Redraw()
    {
        moment.Text = pointed is { } p ? Say.With($"Time {Clock(Time(p))}") + (zoom is null ? "" : Say.It(". A double click shows the whole recording again."))
            : zoom is not null ? Say.It("A double click on a chart shows the whole recording again.") : Say.It("Move the mouse over a chart to see the values at that moment. Drag to zoom in. Vertical line: red is a misfire, yellow is your note.");
        foreach (var view in views)
        {
            view.Show(history is null || view.Chart.Lines.Any(l => history.At(l.Name, float.MaxValue, float.PositiveInfinity) is not null));
            view.InvalidateVisual();
        }
    }

    static string Clock(double seconds) => seconds >= 3600 ? $"{(int)seconds / 3600}:{(int)seconds / 60 % 60:00}:{(int)seconds % 60:00}" : $"{(int)seconds / 60}:{(int)seconds % 60:00}";

    sealed class ChartView : FrameworkElement
    {
        static readonly Typeface Plain = new("Segoe UI"), Bold = new(new FontFamily("Segoe UI"), FontStyles.Normal, FontWeights.SemiBold, FontStretches.Normal);
        const double Left = 56, RightEdge = 16, Top = 62, BottomEdge = 26;
        public readonly Chart Chart;
        readonly ChartStack stack;

        public ChartView(Chart chart, ChartStack stack)
        {
            (Chart, this.stack) = (chart, stack);
            Height = 190;
            Margin = new(0, 0, 0, 12);
            Cursor = Cursors.Cross;
            ClipToBounds = true;
            System.Windows.Automation.AutomationProperties.SetName(this, Say.With($"Chart: {chart.Title}"));
        }

        double PlotRight => Math.Max(Left + 1, ActualWidth - RightEdge);
        double PlotBottom => ActualHeight - BottomEdge;
        double Part(MouseEventArgs e) => Math.Clamp((e.GetPosition(this).X - Left) / (PlotRight - Left), 0, 1);

        protected override void OnMouseMove(MouseEventArgs e) => stack.Point(Part(e));
        protected override void OnMouseLeave(MouseEventArgs e) { if (!IsMouseCaptured) stack.Point(null); }
        protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
        {
            if (e.ClickCount == 2) { stack.Whole(); return; }
            CaptureMouse();
            stack.Point(Part(e), true);
        }
        protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
        {
            if (!IsMouseCaptured) return;
            stack.Point(Part(e), false);
            ReleaseMouseCapture();
        }
        protected override void OnLostMouseCapture(MouseEventArgs e) { stack.pressed = null; if (!IsMouseOver) stack.Point(null); }

        static Brush ColorOf(int line) => line == 0 ? Ui.Blue : Ui.Orange;

        double Write(DrawingContext canvas, string text, double x, double y, double size, Brush color, TextAlignment align = TextAlignment.Left, bool bold = false)
        {
            var words = new FormattedText(text, Say.Culture, FlowDirection.LeftToRight, bold ? Bold : Plain, size, color, VisualTreeHelper.GetDpi(this).PixelsPerDip);
            canvas.DrawText(words, new(align switch { TextAlignment.Right => x - words.Width, TextAlignment.Center => x - words.Width / 2, _ => x }, y - words.Height / 2));
            return words.WidthIncludingTrailingWhitespace;
        }

        protected override void OnRender(DrawingContext canvas)
        {
            canvas.DrawRoundedRectangle(Ui.CardFill, null, new(0, 0, ActualWidth, ActualHeight), 12, 12);
            var (from, to, history) = (stack.From, stack.To, stack.history);
            var (right, bottom) = (PlotRight, PlotBottom);
            var slots = Math.Max(1, (int)((right - Left) / 2));
            var lines = Chart.Lines.Select((l, i) => (Line: l, Color: ColorOf(i), Points: history?.Window(l.Name, (float)from, (float)to, slots) ?? [])).ToList();
            double? pointed = stack.pointed is { } part ? from + part * (to - from) : null;

            // The value now, or at the pointed moment, beside the name of its line.
            Write(canvas, Chart.Title, 16, 18, 14, Ui.Soft);
            var x = 16.0;
            foreach (var (line, color, _) in lines)
            {
                if (lines.Count > 1)
                {
                    canvas.DrawEllipse(color, null, new(x + 5, 38), 5, 5);
                    x += 16 + Write(canvas, line.Label, x + 16, 38, 14, Ui.Soft) + 6;
                }
                if (pointed is null && !stack.live) continue;
                x += Write(canvas, history?.At(line.Name, (float)(pointed ?? to)) is { } v ? $"{v.ToString(Chart.Format, Say.Culture)} {Chart.Unit}" : "–", x, 38, 16, Ui.Ink, bold: true) + 20;
            }

            var all = lines.SelectMany(l => l.Points).Select(p => (double)p.Value).ToList();
            if (all.Count == 0) { Write(canvas, Say.It("There are no values here"), (Left + right) / 2, (Top + bottom) / 2, 14, Ui.Soft, TextAlignment.Center); return; }
            var (low, high, step) = Chart.Scale(all.Min(), all.Max(), Chart.Least);
            double Y(double v) => bottom - (v - low) / (high - low) * (bottom - Top);
            double X(double t) => Left + (t - from) / (to - from) * (right - Left);
            Pen Of(Brush brush, double width) { var pen = new Pen(brush, width) { LineJoin = PenLineJoin.Round }; pen.Freeze(); return pen; }

            for (var v = low; v <= high + step / 2; v += step)
            {
                canvas.DrawLine(Of(Ui.Grid, 1), new(Left, Y(v)), new(right, Y(v)));
                Write(canvas, v.ToString(step < 0.1 ? "0.00" : step < 1 ? "0.0" : "0", Say.Culture), Left - 8, Y(v), 12, Ui.Soft, TextAlignment.Right);
            }
            Write(canvas, Clock(from), Left, bottom + 14, 12, Ui.Soft);
            Write(canvas, Clock(to), right, bottom + 14, 12, Ui.Soft, TextAlignment.Right);

            canvas.PushClip(new RectangleGeometry(new(Left, 0, right - Left, ActualHeight)));
            var (marks, misfires) = history!.Events((float)from, (float)to);
            foreach (var m in misfires) canvas.DrawLine(Of(Ui.Critical, 1.5), new(X(m), Top), new(X(m), bottom));
            foreach (var m in marks) canvas.DrawLine(Of(Ui.Mark, 1.5), new(X(m), Top), new(X(m), bottom));

            // A longer pause than usual is a gap in the data, not a straight line.
            var pause = Math.Max(15, (to - from) / slots * 3);
            foreach (var (_, color, points) in lines)
            {
                var shape = new StreamGeometry();
                using (var path = shape.Open())
                    for (var i = 0; i < points.Count; i++)
                        if (i == 0 || points[i].At - points[i - 1].At > pause) path.BeginFigure(new(X(points[i].At), Y(points[i].Value)), false, false);
                        else path.LineTo(new(X(points[i].At), Y(points[i].Value)), true, true);
                shape.Freeze();
                canvas.DrawGeometry(null, Of(color, 1.8), shape);
            }

            if (stack.pressed is { } start && stack.pointed is { } end)
            {
                var chosen = new SolidColorBrush(Color.FromArgb(50, 255, 255, 255));
                canvas.DrawRectangle(chosen, null, new(new Point(Left + start * (right - Left), Top), new Point(Left + end * (right - Left), bottom)));
            }
            if (pointed is { } t)
            {
                canvas.DrawLine(Of(Ui.Soft, 1), new(X(t), Top), new(X(t), bottom));
                foreach (var (line, color, _) in lines)
                    if (history.At(line.Name, (float)t) is { } v) canvas.DrawEllipse(color, Of(Ui.CardFill, 2), new(X(t), Y(Math.Clamp(v, low, high))), 5, 5);
            }
            canvas.Pop();
        }
    }
}

sealed class ChartsPage : IPage
{
    static (string Name, double Seconds)[] Spans => [("30 s", 30), ("2 min", 120), ("10 min", 600), (Say.It("Whole drive"), double.MaxValue)];
    readonly Session session;
    readonly Library library;
    readonly StackPanel place = new();
    readonly TextBlock title;
    ChartStack? charts;
    CarProfile? car;
    double span = 120;

    public FrameworkElement View { get; }

    public ChartsPage(Session session, Library library)
    {
        (this.session, this.library) = (session, library);
        var (scroll, body) = Ui.Scrolled(1600);
        View = scroll;
        title = Ui.Text(body, 24, Ui.Ink, bold: true, below: 10);
        Ui.Choices(body, [.. Spans.Select(s => s.Name)], 1, i => { span = Spans[i].Seconds; charts?.Whole(); Refresh(); });
        body.Children.Add(place);
    }

    public void Reload()
    {
        title.Text = session.Running && !session.Checking ? Say.It("Live charts") : session.History is null ? Say.It("Charts") : Say.It("Charts of the last drive");
        Refresh();
    }

    public void Refresh()
    {
        if (charts is null || car != library.Car)
        {
            place.Children.Clear();
            charts = new ChartStack(place, car = library.Car, true);
        }
        double end = session.History?.End ?? 0, length = Math.Min(span, Math.Max(end, 30));
        charts.Show(session.History, Math.Max(0, end - length), Math.Max(end, length));
    }
}
