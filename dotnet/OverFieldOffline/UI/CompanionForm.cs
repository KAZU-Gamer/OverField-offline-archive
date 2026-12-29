using OverFieldOffline.Core;

namespace OverFieldOffline.UI;

/// <summary>同行キャラ: bring characters into the game, move or steer them, let them sit and play one- and two-player actions (Companions).</summary>
public sealed class CompanionForm : Form
{
    sealed record Choice(uint Id, string Name) { public override string ToString() => Name; }
    [System.Runtime.InteropServices.DllImport("user32.dll")] static extern short GetAsyncKeyState(int key);

    readonly ServerHost _host;
    readonly ComboBox _character = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 200 };
    readonly Button _summon = new() { Text = "呼び出す", AutoSize = true }, _dismiss = new() { Text = "帰す", AutoSize = true }, _dismissAll = new() { Text = "全員帰す", AutoSize = true }, _dress = new() { Text = "服装・髪型...", AutoSize = true };
    readonly Label _status = new() { AutoSize = true, MaximumSize = new Size(620, 0), Margin = new Padding(3, 8, 3, 3) };
    readonly ListBox _out = new() { Width = 200, Height = 88, IntegralHeight = false }, _pairs = new() { Width = 200, Height = 150 }, _solo = new() { Width = 200, Height = 150 };
    readonly ComboBox _with = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 200 };
    readonly CheckBox _keys = new() { Text = "キーボードで操作する", AutoSize = true };
    readonly ComboBox _cars = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 260 };
    readonly GroupBox _move, _sit, _car, _pair, _single;
    readonly CheckBox _auto = new() { Text = "ゲーム内で自分から誘ったら、自動で参加する", AutoSize = true, Checked = true };
    readonly RadioButton _follow = new() { Text = "ついてくる", AutoSize = true, Checked = true }, _stay = new() { Text = "その場で待つ", AutoSize = true };
    readonly System.Windows.Forms.Timer _timer = new() { Interval = 400 }, _keyTimer = new() { Interval = 100 };
    bool _steering;
    PlayerSave? _listed; int _count;
    bool _showing;
    CompanionOutfitForm? _outfit;

    public CompanionForm(ServerHost host)
    {
        _host = host;
        Text = "同行キャラ・エモート";
        Font = new Font("Yu Gothic UI", 10);
        AutoSize = true; AutoSizeMode = AutoSizeMode.GrowAndShrink;
        FormBorderStyle = FormBorderStyle.FixedSingle; MaximizeBox = false;
        StartPosition = FormStartPosition.CenterParent;
        Padding = new Padding(8);

        Button B(string text, Action<Companion> act, int width = 0)
        {
            var b = new Button { Text = text, AutoSize = width == 0 };
            if (width > 0) b.Size = new Size(width, 34);
            b.Click += (_, _) => Do(act);
            return b;
        }
        _summon.Click += (_, _) => { if (_character.SelectedItem is Choice c) All(x => { uint id = x.Summon(c.Id); ShowState(); Select(id); }); };
        _dress.Click += (_, _) =>
        {
            if (_character.SelectedItem is not Choice c || _host.PlayingSave == null) return;
            if (_outfit is { IsDisposed: false }) { _outfit.Choose(c.Id); _outfit.Activate(); }
            else (_outfit = new CompanionOutfitForm(_host, c.Id)).Show(this);
        };
        _character.SelectedIndexChanged += (_, _) => { if (_outfit is { IsDisposed: false } && _character.SelectedItem is Choice c) _outfit.Choose(c.Id); };
        _dismiss.Click += (_, _) => { if (_out.SelectedItem is Choice c) All(x => x.Dismiss(c.Id)); };
        _dismissAll.Click += (_, _) => All(x => x.DismissAll());
        _out.SelectedIndexChanged += (_, _) => { if (!_showing) ShowState(); };
        var here = new FlowLayoutPanel { AutoSize = true, FlowDirection = FlowDirection.TopDown, WrapContents = false, Margin = new Padding(0) };
        here.Controls.AddRange(new Control[] { Row(_dismiss, _dismissAll), _status });
        var who = Box("キャラクター", Row(_character, _summon, _dress), Row(_out, here),
            Hint("持っているキャラクターを、何人でも出せます。下の操作は、一覧で選んだ 1 人に効きます。\nゲームからは、同じチャンネルにいる別のプレイヤーとして見えます。セーブは変わりません。\n人数が多いほど、ゲームの動作は重くなります。"));

        var pad = new TableLayoutPanel { AutoSize = true, ColumnCount = 3, Margin = new Padding(0, 0, 16, 0) };
        pad.Controls.Add(B("↑ 前", c => c.Move(0, 150), 84), 1, 0);
        pad.Controls.Add(B("← 左", c => c.Move(270, 150), 84), 0, 1);
        pad.Controls.Add(B("こちらを向く", c => c.Turn(360), 128), 1, 1);
        pad.Controls.Add(B("→ 右", c => c.Move(90, 150), 84), 2, 1);
        pad.Controls.Add(B("↓ 後", c => c.Move(180, 150), 84), 1, 2);
        foreach (Control c in pad.Controls) c.Anchor = AnchorStyles.None;
        _follow.CheckedChanged += (_, _) => { if (!_showing) Do(x => x.SetFollow(_follow.Checked)); };
        var side = new FlowLayoutPanel { AutoSize = true, FlowDirection = FlowDirection.TopDown, WrapContents = false, Margin = new Padding(0) };
        side.Controls.AddRange(new Control[]
        {
            Row(_follow, _stay), Row(B("ここに来る", c => c.Come()), B("⟲ 左を向く", c => c.Turn(315)), B("⟳ 右を向く", c => c.Turn(45))),
            Hint("前後左右は、ゲームで操作中のキャラクターの向きが基準です（1 回 1.5 m）。\n押すと「その場で待つ」に変わります。"),
        });
        _keys.CheckedChanged += (_, _) => { TopMost = _keys.Checked; if (_keys.Checked) _keyTimer.Start(); else { _keyTimer.Stop(); Steer(); } };
        _move = Box("移動", Row(pad, side), _keys,
            Hint("この画面を選んでいる間、W / ↑ で前へ、S / ↓ で振り返って進み、A・D / ←・→ で向きを変えます。Shift でダッシュ。\n向きは、操作するキャラクターから見た向きです。ゲームのカメラは動きません。"));

        var sitNear = new Button { Text = "近くの椅子に座る", AutoSize = true }; sitNear.Click += (_, _) => { if (_out.SelectedItem is Choice c) All(x => x.Sit(c.Id)); };
        var sitWith = new Button { Text = "相手の近くに座る", AutoSize = true };
        sitWith.Click += (_, _) => { if (_out.SelectedItem is Choice c && _with.SelectedItem is Choice w) All(x => x.Sit(c.Id, w.Id)); };
        _sit = Box("相手・椅子", Row(new Label { Text = "エモート・椅子・乗り物の相手:", AutoSize = true, Margin = new Padding(3, 8, 3, 3) }, _with), Row(sitNear, sitWith, B("立つ・降りる・やめる", c => c.Stop())),
            Hint("10 m 以内の、空いている椅子に座ります（フィールドの椅子、置いた家具、\nだれかが身に着けた「友情の重み」「サンドクッキークッション」）。"));

        var ride = new Button { Text = "相手の乗り物に乗る", AutoSize = true };
        ride.Click += (_, _) => { if (_out.SelectedItem is Choice c && _with.SelectedItem is Choice w) All(x => x.Ride(c.Id, w.Id)); };
        var drive = new Button { Text = "運転する", AutoSize = true };
        drive.Click += (_, _) => { if (_out.SelectedItem is Choice c && _cars.SelectedItem is Choice v) All(x => x.Drive(c.Id, v.Id)); };
        _car = Box("乗り物", Row(ride), Row(_cars, drive),
            Hint("「乗る」は、自分がゲームで乗り物に乗っているときや、相手が運転中のときに使えます。\n「運転する」は、持っている乗り物を出します。席のある乗り物には、ゲームから自分も乗れます。"));

        _pairs.Items.AddRange(Companion.Pairs.ToArray()); _pairs.SelectedIndex = 0;
        _solo.Items.AddRange(Companion.Solo.ToArray()); _solo.SelectedIndex = 0;
        void Invite() { if (_pairs.SelectedItem is Companion.Act a) All(x =>
        {
            if (_out.SelectedItem is not Choice c) return;
            x.Get(c.Id).Invite(a.ActionId, _with.SelectedItem is Choice { Id: not 0 } w ? x.Get(w.Id) : null);
        }); }
        void Emote() { if (_solo.SelectedItem is Companion.Act a) Do(c => c.Emote(a.ActionId)); }
        _pairs.DoubleClick += (_, _) => Invite(); _solo.DoubleClick += (_, _) => Emote();
        var invite = new Button { Text = "相手とする", AutoSize = true }; invite.Click += (_, _) => Invite();
        var emote = new Button { Text = "エモートをする", AutoSize = true }; emote.Click += (_, _) => Emote();
        _auto.CheckedChanged += (_, _) => { if (_host.Gate?.Companions is { } c) c.AutoJoin = _auto.Checked; };
        _pair = Box("2 人のエモート", _pairs, invite, _auto, Hint("相手が自分のときは、ゲーム内に参加のボタンが\n出ます（2 m 以内・60 秒以内）。ゲーム内の\nエモートの画面から誘うこともできます。"));
        _single = Box("1 人のエモート", _solo, emote);

        static FlowLayoutPanel Column(params Control[] c) { var p = new FlowLayoutPanel { AutoSize = true, FlowDirection = FlowDirection.TopDown, WrapContents = false, Margin = new Padding(0) }; p.Controls.AddRange(c); return p; }
        Controls.Add(Row(Column(who, _move), Column(_sit, _car, Row(_pair, _single))));

        _timer.Tick += (_, _) => ShowState();
        _keyTimer.Tick += (_, _) => Steer();
        FormClosed += (_, _) => { _timer.Dispose(); _keyTimer.Dispose(); };
        _timer.Start();
        ShowState();
    }

    static Label Hint(string text) => new() { Text = text, AutoSize = true, ForeColor = Color.DimGray, Margin = new Padding(3, 6, 3, 3) };
    static FlowLayoutPanel Row(params Control[] c) { var p = new FlowLayoutPanel { AutoSize = true, WrapContents = false, Margin = new Padding(0) }; p.Controls.AddRange(c); return p; }
    static GroupBox Box(string title, params Control[] c)
    {
        var flow = new FlowLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, FlowDirection = FlowDirection.TopDown, WrapContents = false };
        flow.Controls.AddRange(c);
        var g = new GroupBox { Text = title, AutoSize = true, Padding = new Padding(8), Margin = new Padding(3, 3, 8, 6) };
        g.Controls.Add(flow);
        return g;
    }

    void Select(uint id) => _out.SelectedItem = _out.Items.Cast<Choice>().FirstOrDefault(c => c.Id == id);

    /// <summary>Keys held down while this window is in front move the chosen companion.</summary>
    void Steer()
    {
        static bool Down(params Keys[] k) => k.Any(x => GetAsyncKeyState((int)x) < 0);
        bool on = _keys.Checked && ActiveForm == this;
        int f = !on ? 0 : (Down(Keys.W, Keys.Up) ? 1 : 0) - (Down(Keys.S, Keys.Down) ? 1 : 0), t = !on ? 0 : (Down(Keys.D, Keys.Right) ? 1 : 0) - (Down(Keys.A, Keys.Left) ? 1 : 0);
        if (f == 0 && t == 0 && !_steering) return;
        _steering = f != 0 || t != 0;
        if (_host.PlayingSave == null || _host.Gate?.Companions is not { } all || _out.SelectedItem is not Choice c) return;
        try { all.Get(c.Id).Steer(f, t, Down(Keys.ShiftKey)); }
        catch (InvalidOperationException) { } // between two scenes, or gone
    }

    /// <summary>While the keys steer, they do not type into the lists.</summary>
    protected override bool ProcessCmdKey(ref Message msg, Keys key) =>
        (_keys.Checked && (key & Keys.KeyCode) is (Keys.W or Keys.A or Keys.S or Keys.D or Keys.Up or Keys.Down or Keys.Left or Keys.Right)) || base.ProcessCmdKey(ref msg, key);

    /// <summary>With the companion chosen in the list.</summary>
    void Do(Action<Companion> act) { if (_out.SelectedItem is Choice o) All(x => act(x.Get(o.Id))); }

    void All(Action<Companions> act)
    {
        if (_host.PlayingSave == null || _host.Gate?.Companions is not { } c) return;
        try { act(c); }
        catch (InvalidOperationException e) { MessageBox.Show(this, e.Message, Text, MessageBoxButtons.OK, MessageBoxIcon.Information); }
        ShowState();
    }

    void ShowState()
    {
        var s = _host.PlayingSave;
        if (s != null && (s != _listed || s.Characters.Count != _count))
        {
            var before = (_character.SelectedItem as Choice)?.Id;
            Choice[] list;
            lock (s) { list = s.Characters.Select(c => new Choice(c.Id, GameData.ItemName((int)c.Id))).ToArray(); _count = s.Characters.Count; }
            _listed = s;
            _character.Items.Clear(); _character.Items.AddRange(list);
            _character.SelectedItem = list.FirstOrDefault(c => c.Id == before) ?? list.FirstOrDefault(c => c.Id != s.Team.FirstOrDefault()) ?? list.FirstOrDefault();
        }
        var cars = s == null ? new() : Companions.Vehicles(s).Select(v => new Choice(v, $"{GameData.ItemName((int)v)}（{(Companions.SeatsOf(v) is > 0 and var n ? $"ほかに {n} 人" : "1 人乗り")}）")).ToList();
        if (!_cars.DroppedDown && !_cars.Items.Cast<Choice>().SequenceEqual(cars))
        {
            uint? was = (_cars.SelectedItem as Choice)?.Id;
            _cars.Items.Clear(); _cars.Items.AddRange(cars.ToArray());
            _cars.SelectedItem = cars.FirstOrDefault(c => c.Id == was) ?? cars.FirstOrDefault(c => Companions.SeatsOf(c.Id) > 0) ?? cars.FirstOrDefault();
        }
        var x = s == null ? null : _host.Gate?.Companions;
        var here = x?.All ?? new();
        _showing = true;
        if (!_out.Items.Cast<Choice>().Select(c => c.Id).SequenceEqual(here.Select(c => c.Id)))
        {
            uint? was = (_out.SelectedItem as Choice)?.Id;
            // the same character twice: numbered
            string Label(int i) { var same = here.Where(c => c.CharId == here[i].CharId).ToList(); return same.Count == 1 ? here[i].Name : $"{here[i].Name} ({same.IndexOf(here[i]) + 1})"; }
            var list = here.Select((c, i) => new Choice(c.Id, Label(i))).ToArray();
            _out.Items.Clear(); _out.Items.AddRange(list);
            _out.SelectedItem = list.FirstOrDefault(c => c.Id == was) ?? list.LastOrDefault();
        }
        var one = here.FirstOrDefault(c => c.Id == (_out.SelectedItem as Choice)?.Id);
        var others = new List<Choice> { new(0, "自分（ゲーム内）") }; others.AddRange(_out.Items.Cast<Choice>().Where(c => c.Id != one?.Id));
        if (!_with.DroppedDown && !_with.Items.Cast<Choice>().SequenceEqual(others))
        {
            uint? was = (_with.SelectedItem as Choice)?.Id;
            _with.Items.Clear(); _with.Items.AddRange(others.ToArray());
            _with.SelectedItem = others.FirstOrDefault(c => c.Id == was) ?? others[0];
        }
        _showing = false;
        bool on = one != null;
        _dress.Enabled = _summon.Enabled = s != null && _character.Items.Count > 0;
        _dismiss.Enabled = _dismissAll.Enabled = _move.Enabled = _sit.Enabled = _car.Enabled = _pair.Enabled = _single.Enabled = on;
        var text = s == null ? "「オフラインで遊ぶ」からゲームを起動し、ログインすると使えます。" : one?.Status ?? "出ていません";
        if (_status.Text != text) _status.Text = text;
        if (x == null) return;
        x.AutoJoin = _auto.Checked;
        _showing = true;
        if (one != null) { bool f = one.Following; if (_follow.Checked != f) { _follow.Checked = f; _stay.Checked = !f; } }
        _showing = false;
    }
}
