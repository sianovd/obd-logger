using Android.Content;
using Android.Graphics;
using Android.Graphics.Drawables;
using Android.Views;

namespace ObdLogger.App;

/// <summary>Colours and the few building blocks all pages share.</summary>
static class Ui
{
    public static readonly Color Page = Color.ParseColor("#0B0B0B"), Card = Color.ParseColor("#191919"), Raised = Color.ParseColor("#303030"),
        Ink = Color.ParseColor("#EFEFEF"), Soft = Color.ParseColor("#9C9C9C"), Grid = Color.ParseColor("#303030"),
        Blue = Color.ParseColor("#338CED"), Orange = Color.ParseColor("#E76624"), Critical = Color.ParseColor("#DC3C3D"),
        Go = Color.ParseColor("#1F7A3D"), Halt = Color.ParseColor("#B3261E"), Mark = Color.ParseColor("#FBB315");

    public static int Dp(this Context c, float value) => (int)(value * c.Resources!.DisplayMetrics!.Density);

    public static LinearLayout Column(Context c) => new(c) { Orientation = Orientation.Vertical };

    public static TextView Text(ViewGroup parent, float size, Color color, string text = "", bool bold = false)
    {
        var view = new TextView(parent.Context) { TextSize = size, Text = text };
        view.SetTextColor(color);
        if (bold) view.SetTypeface(null, TypefaceStyle.Bold);
        parent.AddView(view);
        return view;
    }

    public static Drawable Fill(Context c, Color color, float radius = 14)
    {
        var shape = new GradientDrawable();
        shape.SetColor(color);
        shape.SetCornerRadius(c.Dp(radius));
        return new RippleDrawable(Android.Content.Res.ColorStateList.ValueOf(Color.Argb(60, 255, 255, 255)), shape, null);
    }

    public static LinearLayout CardIn(ViewGroup parent)
    {
        var c = parent.Context!;
        var card = Column(c);
        card.Background = Fill(c, Card);
        card.SetPadding(c.Dp(16), c.Dp(14), c.Dp(16), c.Dp(14));
        parent.AddView(card, new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.WrapContent) { BottomMargin = c.Dp(12) });
        return card;
    }

    public static Button Button(ViewGroup parent, string text, float size, Color color, int height, Action click)
    {
        var c = parent.Context!;
        var button = new Button(c) { Text = text, TextSize = size };
        button.SetAllCaps(false);
        button.SetTextColor(Color.White);
        button.Background = Fill(c, color);
        button.Click += (_, _) => click();
        parent.AddView(button, new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, c.Dp(height)) { BottomMargin = c.Dp(12) });
        return button;
    }

    /// <summary>A row of choices of which one holds.</summary>
    public static void Choices(ViewGroup parent, string[] names, int chosen, Action<int> pick)
    {
        var c = parent.Context!;
        var row = new LinearLayout(c);
        var all = new List<TextView>();
        void Show(int now)
        {
            for (var i = 0; i < all.Count; i++)
            {
                all[i].Background = Fill(c, i == now ? Blue : Raised, 20);
                all[i].Selected = i == now;
            }
        }
        for (var i = 0; i < names.Length; i++)
        {
            var at = i;
            var one = new TextView(c) { Text = names[i], TextSize = 15, Gravity = GravityFlags.Center, Clickable = true, Focusable = true };
            one.SetTextColor(Color.White);
            one.SetPadding(c.Dp(14), 0, c.Dp(14), 0);
            one.Click += (_, _) => { Show(at); pick(at); };
            row.AddView(one, new LinearLayout.LayoutParams(ViewGroup.LayoutParams.WrapContent, c.Dp(42)) { RightMargin = c.Dp(8), BottomMargin = c.Dp(12) });
            all.Add(one);
        }
        Show(chosen);
        var scroll = new HorizontalScrollView(c) { HorizontalScrollBarEnabled = false };
        scroll.AddView(row);
        parent.AddView(scroll);
    }

    /// <summary>A page that scrolls.</summary>
    public static (ScrollView Scroll, LinearLayout Body) Scrolled(Context c)
    {
        var body = Column(c);
        body.SetPadding(c.Dp(16), c.Dp(16), c.Dp(16), c.Dp(16));
        var scroll = new ScrollView(c) { FillViewport = true };
        scroll.AddView(body);
        return (scroll, body);
    }
}

/// <summary>One of the tabs.</summary>
interface IPage
{
    View View { get; }
    /// <summary>Called a few times a second while the page is shown.</summary>
    void Refresh();
    /// <summary>Called when the page is opened and when a recording or a check begins or ends.</summary>
    void Reload();
}
