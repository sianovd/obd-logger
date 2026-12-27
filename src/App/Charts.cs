using System.Globalization;
using Android.Content;
using Android.Graphics;
using Android.Views;

namespace ObdLogger.App;

/// <summary>A stack of charts over one time axis; a touch shows the values of that moment in all of them.</summary>
sealed class ChartStack
{
    static readonly CultureInfo Czech = CultureInfo.GetCultureInfo("cs-CZ");
    readonly List<ChartView> views = [];
    readonly TextView moment;
    History? history;
    float from, to = 1;
    float? touched;

    public ChartStack(ViewGroup parent)
    {
        var c = parent.Context!;
        moment = Ui.Text(parent, 15, Ui.Soft);
        moment.SetPadding(0, 0, 0, c.Dp(10));
        foreach (var chart in Chart.All)
        {
            var view = new ChartView(c, chart, this);
            parent.AddView(view, new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, c.Dp(168)) { BottomMargin = c.Dp(12) });
            views.Add(view);
        }
    }

    /// <summary>Whether a finger or its last place holds the picture still.</summary>
    public bool Held => touched is not null;

    public void Show(History? values, float start, float end)
    {
        (history, from, to) = (values, start, Math.Max(end, start + 1));
        Redraw();
    }

    public void Release() { touched = null; Redraw(); }

    void Touch(float? at) { touched = at; Redraw(); }

    void Redraw()
    {
        moment.Text = touched is { } t ? $"Čas {Clock(t)}. Klepni znovu a grafy zase poběží." : "Dotkni se grafu a uvidíš hodnoty v tom okamžiku. Svislá čára: červená je vynechání, žlutá je tvoje poznámka.";
        foreach (var view in views)
        {
            view.Visibility = history is null || view.Chart.Lines.Any(l => history.At(l.Name, float.MaxValue, float.PositiveInfinity) is not null) ? ViewStates.Visible : ViewStates.Gone;
            view.Invalidate();
        }
    }

    static string Clock(float seconds) => $"{(int)seconds / 60}:{(int)seconds % 60:00}";

    sealed class ChartView : View
    {
        public readonly Chart Chart;
        readonly ChartStack stack;
        static Color ColorOf(int line) => line == 0 ? Ui.Blue : Ui.Orange;
        readonly Paint paint = new(PaintFlags.AntiAlias);
        float downX;
        bool sliding;

        public ChartView(Context c, Chart chart, ChartStack stack) : base(c)
        {
            (Chart, this.stack) = (chart, stack);
            Background = Ui.Fill(c, Ui.Card);
            ContentDescription = $"Graf: {chart.Title}";
        }

        float D(float v) => v * Resources!.DisplayMetrics!.Density;
        float PlotLeft => D(48);
        float PlotRight => Width - D(14);
        float PlotTop => D(54);
        float PlotBottom => Height - D(24);

        public override bool OnTouchEvent(MotionEvent? e)
        {
            if (e is null) return false;
            float Moment() => stack.from + Math.Clamp((e.GetX() - PlotLeft) / (PlotRight - PlotLeft), 0, 1) * (stack.to - stack.from);
            switch (e.Action)
            {
                case MotionEventActions.Down: (downX, sliding) = (e.GetX(), false); break;
                // Sideways reads the chart, up and down still scrolls the page.
                case MotionEventActions.Move when sliding || Math.Abs(e.GetX() - downX) > D(10):
                    sliding = true;
                    Parent?.RequestDisallowInterceptTouchEvent(true);
                    stack.Touch(Moment());
                    break;
                case MotionEventActions.Up when !sliding:
                    if (stack.Held) stack.Release(); else stack.Touch(Moment());
                    break;
            }
            return true;
        }

        void Write(Canvas canvas, string text, float x, float y, float size, Color color, Paint.Align align, bool bold = false)
        {
            paint.SetStyle(Paint.Style.Fill);
            paint.Color = color;
            paint.TextSize = D(size);
            paint.TextAlign = align;
            paint.SetTypeface(bold ? Typeface.DefaultBold : Typeface.Default);
            canvas.DrawText(text, x, y, paint);
        }

        protected override void OnDraw(Canvas canvas)
        {
            base.OnDraw(canvas);
            Write(canvas, Chart.Title, D(14), D(22), 14, Ui.Soft, Paint.Align.Left!);
            var (from, to, history) = (stack.from, stack.to, stack.history);
            var slots = Math.Max(1, (int)((PlotRight - PlotLeft) / 3));
            var lines = Chart.Lines.Select((l, i) => (Line: l, Color: ColorOf(i), Points: history?.Window(l.Name, from, to, slots) ?? [])).ToList();

            // The value now, or at the touched moment, beside the name of its line.
            var at = stack.touched ?? to;
            var x = D(14);
            foreach (var (line, color, _) in lines)
            {
                var value = history?.At(line.Name, at);
                var text = value is { } v ? $"{v.ToString(Chart.Format, Czech)} {Chart.Unit}" : "–";
                if (lines.Count > 1)
                {
                    paint.Color = color;
                    paint.SetStyle(Paint.Style.Fill);
                    canvas.DrawCircle(x + D(5), D(39), D(5), paint);
                    x += D(15);
                    Write(canvas, line.Label, x, D(44), 14, Ui.Soft, Paint.Align.Left!);
                    x += paint.MeasureText(line.Label) + D(6);
                }
                Write(canvas, text, x, D(44), 17, Ui.Ink, Paint.Align.Left!, true);
                x += paint.MeasureText(text) + D(18);
            }

            var all = lines.SelectMany(l => l.Points).Select(p => (double)p.Value).ToList();
            if (all.Count == 0) { Write(canvas, "Zatím žádné hodnoty", (PlotLeft + PlotRight) / 2, (PlotTop + PlotBottom) / 2, 14, Ui.Soft, Paint.Align.Center!); return; }
            var (low, high, step) = Chart.Scale(all.Min(), all.Max(), Chart.Least);
            float Y(double v) => (float)(PlotBottom - (v - low) / (high - low) * (PlotBottom - PlotTop));
            float X(float t) => PlotLeft + (t - from) / (to - from) * (PlotRight - PlotLeft);

            for (var v = low; v <= high + step / 2; v += step)
            {
                paint.Color = Ui.Grid;
                paint.StrokeWidth = D(1);
                canvas.DrawLine(PlotLeft, Y(v), PlotRight, Y(v), paint);
                Write(canvas, v.ToString(step < 0.1 ? "0.00" : step < 1 ? "0.0" : "0", Czech), PlotLeft - D(6), Y(v) + D(4), 12, Ui.Soft, Paint.Align.Right!);
            }
            Write(canvas, Clock(from), PlotLeft, Height - D(7), 12, Ui.Soft, Paint.Align.Left!);
            Write(canvas, Clock(to), PlotRight, Height - D(7), 12, Ui.Soft, Paint.Align.Right!);

            var (marks, misfires) = history!.Events(from, to);
            paint.StrokeWidth = D(1.5f);
            paint.Color = Ui.Critical;
            foreach (var m in misfires) canvas.DrawLine(X(m), PlotTop, X(m), PlotBottom, paint);
            paint.Color = Ui.Mark;
            foreach (var m in marks) canvas.DrawLine(X(m), PlotTop, X(m), PlotBottom, paint);

            paint.SetStyle(Paint.Style.Stroke);
            paint.StrokeWidth = D(2);
            paint.StrokeJoin = Paint.Join.Round;
            // A longer pause than usual is a gap in the data, not a straight line.
            var pause = Math.Max(15, (to - from) / slots * 3);
            foreach (var (_, color, points) in lines)
            {
                using var path = new Android.Graphics.Path();
                for (var i = 0; i < points.Count; i++)
                    if (i == 0 || points[i].At - points[i - 1].At > pause) path.MoveTo(X(points[i].At), Y(points[i].Value));
                    else path.LineTo(X(points[i].At), Y(points[i].Value));
                paint.Color = color;
                canvas.DrawPath(path, paint);
            }
            paint.SetStyle(Paint.Style.Fill);

            if (stack.touched is { } t && t >= from && t <= to)
            {
                paint.Color = Ui.Soft;
                paint.StrokeWidth = D(1);
                canvas.DrawLine(X(t), PlotTop, X(t), PlotBottom, paint);
                foreach (var (line, color, _) in lines)
                    if (history.At(line.Name, t) is { } v)
                    {
                        paint.Color = Ui.Card;
                        canvas.DrawCircle(X(t), Y(Math.Clamp(v, low, high)), D(6), paint);
                        paint.Color = color;
                        canvas.DrawCircle(X(t), Y(Math.Clamp(v, low, high)), D(4), paint);
                    }
            }
        }
    }
}

sealed class ChartsPage : IPage
{
    static readonly (string Name, float Seconds)[] Spans = [("30 s", 30), ("2 min", 120), ("10 min", 600), ("Celá jízda", float.MaxValue)];
    readonly ChartStack charts;
    readonly TextView title;
    float span = 120;

    public View View { get; }

    public ChartsPage(Context c)
    {
        var (scroll, body) = Ui.Scrolled(c);
        View = scroll;
        title = Ui.Text(body, 24, Ui.Ink, bold: true);
        title.SetPadding(0, 0, 0, c.Dp(10));
        Ui.Choices(body, [.. Spans.Select(s => s.Name)], 1, i => { span = Spans[i].Seconds; charts!.Release(); Draw(); });
        charts = new ChartStack(body);
        Reload();
    }

    public void Reload()
    {
        title.Text = RecordingService.Running && RecordingService.Check is null ? "Živé grafy" : RecordingService.History is null ? "Grafy" : "Grafy poslední jízdy";
        Draw();
    }

    public void Refresh() { if (!charts.Held) Draw(); }

    void Draw()
    {
        var history = RecordingService.History;
        var end = history?.End ?? 0;
        var length = Math.Min(span, Math.Max(end, 30));
        charts.Show(history, Math.Max(0, end - length), Math.Max(end, length));
    }
}
