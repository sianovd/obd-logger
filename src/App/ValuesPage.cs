using Android.Graphics;
using Android.Views;

namespace ObdLogger.App;

/// <summary>The table of every value the car should have: whether it can be read and whether it is recorded.</summary>
sealed class ValuesPage : IPage
{
    static readonly string[] Filters = ["Všechny", "Čtu", "Umí, nečtu", "Neumí", "Nezkoušeno"];

    readonly MainActivity activity;
    readonly TextView title, counts, step, empty;
    CarProfile car = null!;
    readonly ProgressBar progress;
    readonly Button check, send;
    readonly Rows rows;
    readonly ListView list;
    IReadOnlyDictionary<string, Checked> results = null!;
    Dictionary<string, bool> decisions = null!;
    int filter;

    public View View { get; }

    public ValuesPage(MainActivity activity)
    {
        this.activity = activity;
        var page = Ui.Column(activity);
        page.SetPadding(activity.Dp(16), activity.Dp(16), activity.Dp(16), 0);
        View = page;
        title = Ui.Text(page, 24, Ui.Ink, "", true);
        counts = Ui.Text(page, 15, Ui.Soft);
        counts.SetPadding(0, activity.Dp(2), 0, activity.Dp(10));
        check = Ui.Button(page, "Zjistit, co auto umí", 18, Ui.Blue, 56, () => { if (RecordingService.Running) activity.Stop(); else activity.Start(false, true); });
        step = Ui.Text(page, 15, Ui.Ink);
        step.SetPadding(0, 0, 0, activity.Dp(12));
        progress = new ProgressBar(activity, null, Android.Resource.Attribute.ProgressBarStyleHorizontal);
        page.AddView(progress, new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.WrapContent) { BottomMargin = activity.Dp(10) });
        send = Ui.Button(page, "Poslat výsledek", 16, Ui.Raised, 48, () => activity.Send(ValueStore.File(car)));
        Ui.Choices(page, Filters, filter, i => { filter = i; Fill(); list!.SetSelection(0); });
        empty = Ui.Text(page, 16, Ui.Soft, "Tady zatím nic není.");
        rows = new Rows(this);
        list = new ListView(activity) { Adapter = rows, DividerHeight = 0, Divider = null };
        list.ItemClick += (_, e) => Toggle(e.Position);
        page.AddView(list, new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, 0, 1));
        Reload();
    }

    public void Reload()
    {
        car = CarStore.Current(activity);
        title.Text = $"Hodnoty: {car.Name}";
        results = ValueStore.Results(activity, car);
        decisions = ValueStore.Decisions(activity, car);
        Fill();
        Refresh();
    }

    public void Refresh()
    {
        var running = RecordingService.Running;
        var now = running ? RecordingService.Check : null;
        check.Text = now is not null ? "Zastavit zjišťování" : results.Count > 0 ? "Zjistit znovu, co auto umí" : "Zjistit, co auto umí";
        check.Enabled = !running || now is not null;
        check.Alpha = check.Enabled ? 1 : 0.4f;
        step.Visibility = now is null && RecordingService.Problem.Length == 0 && results.Count > 0 ? ViewStates.Gone : ViewStates.Visible;
        progress.Visibility = now is null ? ViewStates.Gone : ViewStates.Visible;
        send.Visibility = now is null && results.Count > 0 ? ViewStates.Visible : ViewStates.Gone;
        if (now is not null)
        {
            progress.Max = now.Total;
            progress.Progress = now.Done;
            step.Text = now.Done == 0 ? $"{now.Step}. {(RecordingService.Problem.Length > 0 ? RecordingService.Problem : RecordingService.Trying)}".Trim() : $"{now.Step}: {now.Done} z {now.Total}";
        }
        else step.Text = running ? "Během záznamu zjišťovat nejde." : RecordingService.Problem.Length > 0 ? RecordingService.Problem : "Zastrč adaptér, zapni zapalování a nech motor i auto stát. Nic se do auta nezapisuje.";
        if (running && now is null) { step.Visibility = ViewStates.Visible; rows.NotifyDataSetChanged(); }
    }

    bool Reads(CarValue v) => Choice.Wanted(v, decisions) && Of(v) is not (Ability.No or Ability.NoAnswer or Ability.RawOnly);
    Ability Of(CarValue v) => results.GetValueOrDefault(v.Id)?.Ability ?? Ability.Untried;

    void Fill()
    {
        rows.Items.Clear();
        string? group = null;
        foreach (var v in car.Values)
        {
            var ability = Of(v);
            var fits = filter switch
            {
                1 => Reads(v),
                2 => ability is Ability.Yes or Ability.RawOnly && !Reads(v),
                3 => ability is Ability.No or Ability.NoAnswer,
                4 => v.Safe && ability == Ability.Untried,
                _ => true,
            };
            if (!fits) continue;
            if (v.Group != group) rows.Items.Add((group = v.Group, null));
            rows.Items.Add((v.Name, v));
        }
        rows.NotifyDataSetChanged();
        empty.Visibility = rows.Items.Count == 0 ? ViewStates.Visible : ViewStates.Gone;
        var safe = car.Values.Where(v => v.Safe).ToList();
        counts.Text = results.Count == 0
            ? $"Znám {car.Values.Count} hodnot. Které z nich tvoje auto umí, zatím nevím."
            : $"Auto umí {safe.Count(v => Of(v) is Ability.Yes or Ability.RawOnly)}, neumí {safe.Count(v => Of(v) is Ability.No or Ability.NoAnswer)}, čtu {safe.Count(Reads)}, z bezpečnosti nečtu {car.Values.Count - safe.Count}.";
    }

    void Toggle(int at)
    {
        if (rows.Items[at].Value is not { } v) return;
        if (v.Id == CarProfile.EngineSpeed) { Say("Otáčky čtu vždycky, záznam se podle nich řídí."); return; }
        if (v.Private) { Say("Imobilizér a čísla auta nečtu nikdy."); return; }
        if (!v.Safe) { Say("Kdyby se v adaptéru ztratil začátek tohoto dotazu, zbytek by mohl být příkaz ke změně v autě. Proto ho neposílám."); return; }
        if (Of(v) is Ability.No or Ability.NoAnswer) { Say("Tuhle hodnotu auto nedalo."); return; }
        if (!v.HasNumber || Of(v) == Ability.RawOnly) { Say("Auto něco vrátilo, ale neumím to přeložit na číslo."); return; }
        decisions[v.Id] = !Choice.Wanted(v, decisions);
        ValueStore.Decide(activity, car, v.Id, decisions[v.Id]);
        rows.NotifyDataSetChanged();
        if (RecordingService.Running) Say("Platí od příštího záznamu.");
    }

    void Say(string text) => Toast.MakeText(activity, text, ToastLength.Long)!.Show();

    string State(CarValue v)
    {
        if (v.Private) return "Nečtu nikdy, soukromé";
        if (!v.Safe) return "Nečtu z bezpečnosti";
        // While recording, the table is alive.
        if (RecordingService.Running && RecordingService.Latest is { } p && Name(v) is { } name && p.Latest.TryGetValue(name, out var live)) return $"Umí: {v.Show(live)}";
        var r = results.GetValueOrDefault(v.Id);
        return r?.Ability switch
        {
            Ability.Yes => $"Umí: {v.Show(r.Value!.Value)}",
            Ability.RawOnly => "Umí, ale nevím, co znamená",
            Ability.No => "Neumí",
            Ability.NoAnswer => "Neodpovědělo",
            _ => "Nezkoušeno",
        };
    }

    static string? Name(CarValue v) => v.IsMain || v.HasNumber ? v.RecordedAs : null;

    sealed class Rows(ValuesPage page) : BaseAdapter
    {
        public readonly List<(string Text, CarValue? Value)> Items = [];
        public override int Count => Items.Count;
        public override Java.Lang.Object? GetItem(int position) => null;
        public override long GetItemId(int position) => position;
        public override int ViewTypeCount => 2;
        public override int GetItemViewType(int position) => Items[position].Value is null ? 0 : 1;
        public override bool IsEnabled(int position) => Items[position].Value is not null;

        public override View GetView(int position, View? old, ViewGroup? parent)
        {
            var c = page.activity;
            var (text, value) = Items[position];
            if (value is null)
            {
                var title = old as TextView ?? new TextView(c) { TextSize = 15 };
                title.SetTextColor(Ui.Blue);
                title.SetTypeface(null, TypefaceStyle.Bold);
                title.SetPadding(0, c.Dp(16), 0, c.Dp(4));
                title.Text = text;
                return title;
            }
            var row = old as LinearLayout;
            if (row is null)
            {
                row = new LinearLayout(c);
                row.SetGravity(GravityFlags.CenterVertical);
                row.SetPadding(0, c.Dp(8), 0, c.Dp(8));
                var left = Ui.Column(c);
                Ui.Text(left, 17, Ui.Ink);
                Ui.Text(left, 14, Ui.Soft);
                row.AddView(left, new LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.WrapContent, 1));
                var mark = Ui.Text(row, 15, Ui.Ink);
                mark.Gravity = GravityFlags.Center;
                mark.LayoutParameters = new LinearLayout.LayoutParams(c.Dp(92), c.Dp(36)) { LeftMargin = c.Dp(10) };
            }
            var words = (LinearLayout)row.GetChildAt(0)!;
            ((TextView)words.GetChildAt(0)!).Text = text;
            ((TextView)words.GetChildAt(1)!).Text = page.State(value);
            var decision = (TextView)row.GetChildAt(1)!;
            var able = value.Safe && value.HasNumber && page.Of(value) is Ability.Yes or Ability.Untried && value.Safe && value.HasNumber;
            var reads = page.Reads(value);
            decision.Text = !able ? "–" : reads ? "✓ Číst" : "Vynechat";
            decision.SetTextColor(reads ? Color.White : Ui.Soft);
            decision.Background = !able ? null : Ui.Fill(c, reads ? Ui.Go : Ui.Raised, 18);
            return row;
        }
    }
}
