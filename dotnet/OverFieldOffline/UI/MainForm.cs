using System.Diagnostics;
using OverFieldOffline.Core;

namespace OverFieldOffline.UI;

public sealed class MainForm : Form
{
    readonly AppConfig _cfg = AppConfig.Load();
    readonly ServerHost _host = new();
    ChecklistForm? _checklistForm;
    readonly TextBox _gameDir = new() { Width = 600 };
    readonly TextBox _playerName = new() { Width = 200 };
    readonly ComboBox _slot = new() { Width = 160, DropDownStyle = ComboBoxStyle.DropDownList };
    readonly Label _slotInfo = new() { AutoSize = true, ForeColor = Color.DimGray, Margin = new Padding(6, 8, 3, 3) };
    readonly CheckBox _logPackets = new() { Text = "全パケットをログに記録", AutoSize = true };
    readonly Label _stHosts = new() { AutoSize = true }, _stSdk = new() { AutoSize = true }, _stData = new() { AutoSize = true }, _stPatch = new() { AutoSize = true }, _stServer = new() { AutoSize = true };
    /// <summary>Red line at the top while the progress is not being saved.</summary>
    readonly Label _saveWarn = new() { AutoSize = true, MaximumSize = new Size(960, 0), Visible = false, ForeColor = Color.White, BackColor = Color.FromArgb(198, 40, 40), Font = new Font("Yu Gothic UI", 10.5f, FontStyle.Bold), Padding = new Padding(8, 6, 8, 6), Margin = new Padding(6, 2, 3, 6) };
    readonly Button _btnPlay = Big("▶ オフラインで遊ぶ", Color.FromArgb(46, 125, 50));
    readonly Button _btnCapture = Big("● 記録を開始", Color.FromArgb(198, 40, 40));
    readonly Button _btnStop = new() { Text = "■ サーバー停止", Width = 150, Height = 34, Enabled = false };
    readonly TextBox _log = new() { Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Vertical, Dock = DockStyle.Fill, Font = new Font("Consolas", 9f), BackColor = Color.FromArgb(30, 30, 30), ForeColor = Color.Gainsboro };

    static Button Big(string text, Color c) => new()
    {
        Text = text, Width = 230, Height = 48, BackColor = c, ForeColor = Color.White, FlatStyle = FlatStyle.Flat,
        Font = new Font("Yu Gothic UI", 11f, FontStyle.Bold),
    };

    public MainForm()
    {
        Text = $"OverField Offline Toolkit v{UpdateCheck.Label}";
        Font = new Font("Yu Gothic UI", 9.5f);
        // default fits every row and a usable log (user's adjusted size 2026-12-05: about 1032 x 1206), never larger
        // than the screen's work area
        var wa = Screen.PrimaryScreen?.WorkingArea ?? new Rectangle(0, 0, 1040, 1210);
        Size = new Size(Math.Min(1040, wa.Width), Math.Min(1210, wa.Height));
        MinimumSize = new Size(760, 560);
        StartPosition = FormStartPosition.CenterScreen;

        Log.OpenFile(Path.Combine(AppConfig.LogDir, "server.log"));
        Log.Line += AppendLog;
        Store.SaveProblemChanged += OnSaveProblem;

        _gameDir.Text = _cfg.GameDir;
        _playerName.Text = _cfg.PlayerName;
        _logPackets.Checked = _cfg.LogPackets;

        var browse = new Button { Text = "参照...", AutoSize = true };
        browse.Click += (_, _) =>
        {
            using var d = new FolderBrowserDialog { SelectedPath = _gameDir.Text, Description = "OverField のインストールフォルダ（launcher.exe がある場所）" };
            if (d.ShowDialog(this) == DialogResult.OK) _gameDir.Text = d.SelectedPath;
        };

        var settings = Group("設定", Row(new Label { Text = "ゲームフォルダ", AutoSize = true, Margin = new Padding(3, 8, 3, 3) }, _gameDir, browse),
                                     Row(new Label { Text = "プレイヤー名（新規時）", AutoSize = true, Margin = new Padding(3, 8, 3, 3) }, _playerName, _logPackets),
                                     BuildSlotRow());
        var status = Group("状態", Row(_stHosts), Row(_stSdk), Row(_stPatch), Row(_stData), Row(_stServer));

        var btnCompanion = new Button { Text = "同行キャラ...", AutoSize = true, Height = 34 };
        CompanionForm? companion = null;
        btnCompanion.Click += (_, _) => { if (companion is { IsDisposed: false }) companion.Activate(); else (companion = new CompanionForm(_host)).Show(this); };
        var play = Group("サービス終了後：オフラインで遊ぶ",
            Row(_btnPlay, Hint("ローカルサーバーを起動し、このツールからゲームを起動します。\n※ Steam の「プレイ」ではなく、必ずこのボタンから起動してください。"), btnCompanion));
        var cap = Group("サービス終了前：自分のアカウントを記録する（推奨）",
            Row(_btnCapture, Hint("実サーバーとの通信を中継しながら記録します。ゲーム内で各メニューを\n一通り開いた後、ゲームを終了して「サーバー停止」を押すと取り込まれます。")));

        var btnRestore = new Button { Text = "元に戻す", AutoSize = true, Height = 34 };
        new ToolTip().SetToolTip(btnRestore, "オフライン用に変更したコードパッチ（有償商品の購入）を公式のものに戻します。\n旧バージョンの hosts 方式で変更した hosts と PCSDKUI.exe も元に戻します（管理者確認が表示されます）");
        var btnFolder = new Button { Text = "データフォルダを開く", AutoSize = true, Height = 34 };
        var btnImport = new Button { Text = "記録を取り込み直す", AutoSize = true, Height = 34 };
        var btnGame = new Button { Text = "ゲームのみ起動", AutoSize = true, Height = 34 };
        var btnField = new Button { Text = "フィールド移動・地図...", AutoSize = true, Height = 34 };
        btnField.Click += (_, _) => new FieldTravelForm(_host).Show(this);
        var tools = Row(_btnStop, btnGame, btnImport, btnFolder, btnRestore, btnField);
        var account = BuildAccountPanel();

        var top = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true, FlowDirection = FlowDirection.TopDown, WrapContents = false, Padding = new Padding(8) };
        top.Controls.AddRange(new Control[] { settings, status, account, play, cap, tools });
        var logBox = new GroupBox { Text = "ログ", Dock = DockStyle.Fill, Padding = new Padding(6) };
        logBox.Controls.Add(_log);
        Controls.Add(logBox);
        Controls.Add(top);

        _btnPlay.Click += async (_, _) => await StartFlow(ServerMode.Offline);
        _btnCapture.Click += async (_, _) => await StartFlow(ServerMode.Capture);
        _btnStop.Click += (_, _) => StopServer();
        btnRestore.Click += async (_, _) => await RestoreFlow();
        btnFolder.Click += (_, _) => Process.Start(new ProcessStartInfo(AppConfig.BaseDir) { UseShellExecute = true });
        btnImport.Click += (_, _) => DoImport(Directory.Exists(AppConfig.CaptureDir) ? Directory.GetDirectories(AppConfig.CaptureDir) : Array.Empty<string>());
        btnGame.Click += (_, _) => LaunchGame();
        FormClosing += (_, _) => { StopServer(); SaveSettings(); };

        Log.Info($"OverField Offline Toolkit v{UpdateCheck.Label} 起動");
        RefreshStatus();
        _update.LinkClicked += (_, _) => { if (_update.Tag is string u) Process.Start(new ProcessStartInfo(u) { UseShellExecute = true }); };
        top.Controls.Add(_update);
        top.Controls.SetChildIndex(_update, 0);
        top.Controls.Add(_saveWarn);
        top.Controls.SetChildIndex(_saveWarn, 0);
        if (_cfg.CheckUpdate) Shown += async (_, _) => ShowUpdate(await UpdateCheck.NewerAsync());
    }

    // shown only when GitHub has a newer release (UpdateCheck)
    readonly LinkLabel _update = new() { AutoSize = true, Visible = false, Font = new Font("Yu Gothic UI", 10.5f, FontStyle.Bold), Margin = new Padding(6, 2, 3, 6) };

    void ShowUpdate(UpdateCheck.Release? r)
    {
        if (r == null || IsDisposed) return;
        _update.Text = $"新しいバージョン {r.Tag} が公開されています（現在 v{UpdateCheck.Label}）。ここを押すとダウンロードページを開きます";
        _update.Tag = r.Url;
        _update.Visible = true;
        Log.Info($"新しいバージョン {r.Tag} が公開されています: {r.Url}");
    }

    readonly Label _uid = new() { AutoSize = true, Font = new Font("Yu Gothic UI", 10f, FontStyle.Bold), Margin = new Padding(3, 8, 12, 3) };
    readonly Label _periodInfo = new() { AutoSize = true, MaximumSize = new Size(1150, 0), ForeColor = Color.DarkSlateBlue, Margin = new Padding(3, 4, 3, 6) };
    readonly ComboBox _banner = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 430 };
    readonly ComboBox _chara = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 200 };
    readonly ComboBox _pass = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 300 };
    readonly ComboBox _bless = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 430 };
    readonly ComboBox _event = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 560 };
    readonly NumericUpDown _passLv = new() { Width = 60, Minimum = 1, Maximum = 70, Value = 70 };
    readonly TextBox _itemId = new() { Width = 80, PlaceholderText = "アイテムID" };
    readonly NumericUpDown _itemNum = new() { Width = 80, Minimum = 1, Maximum = 999999, Value = 1 };
    readonly NumericUpDown _rotaNum = new() { Width = 100, Minimum = 1, Maximum = 99999999, Value = 6000, ThousandsSeparator = true };

    const int OutfitKeep = -4000, OutfitPeriodBase = 1_000_000;

    sealed record Choice(int Id, string Text) { public override string ToString() => Text; }

    Control BuildAccountPanel()
    {
        _banner.Items.Add(new Choice(0, "現在の日時（常設ガチャのみ）"));
        foreach (var g in GameData.LimitedGachas.Where(g => g.ID < 900000))
        {
            var who = g.CharacterID1 != 0 ? GameData.ItemName(g.CharacterID1) : "";
            _banner.Items.Add(new Choice(g.ID, $"[{g.ID}] {g.OpeningTime[..10]} ～ {g.ClosingTime[..10]}  {who}"));
        }
        // 衣装ガチャ（ストアロータ 4000）: 常設は今のゲーム内日時のまま（時計を PC の日時に戻すと通行証・イベント・ロータの季節も変わるため）。
        // 期間限定の衣装はその期間に時計を合わせる（キャラガチャと同じ）
        _banner.Items.Add(new Choice(OutfitKeep, "[4000] 衣装ガチャ（常設）: ゲーム内の日時はそのまま"));
        var outfitPeriods = Commerce.OutfitPeriods();
        for (int i = 0; i < outfitPeriods.Count; i++)
        {
            var (open, close, items) = outfitPeriods[i];
            var names = string.Join("・", items.Take(3).Select(GameData.ItemName)) + (items.Count > 3 ? " ほか" : "");
            _banner.Items.Add(new Choice(OutfitPeriodBase + i, $"[4000] 衣装ガチャ ウィッシュリスト期間 {open:yyyy-MM-dd} ～ {close:yyyy-MM-dd}  {names}"));
        }
        // the characters the game hands out (Character.IsShow left out レモン・リコ・ミリア and is not the release, 2.32)
        foreach (var c in GameData.Characters.Values.Where(c => GameData.ReleasedCharacter(c.ID)).OrderBy(c => c.ID))
            _chara.Items.Add(new Choice(c.ID, $"{GameData.ItemName(c.ID)} ({c.ID})"));
        if (_chara.Items.Count > 0) _chara.SelectedIndex = 0;
        var btnBanner = new Button { Text = "この期間にする", AutoSize = true };
        btnBanner.Click += (_, _) => WithSave(sv =>
        {
            var id = (_banner.SelectedItem as Choice)?.Id ?? 0;
            if (id == OutfitKeep)
            {
                Log.Info($"ガチャ期間: 衣装ガチャ（常設）はいつでも引けます。ゲーム内の日時（{Commerce.Now(sv):yyyy-MM-dd HH:mm}）は変えません");
                return null;
            }
            if (id >= OutfitPeriodBase)
            {
                var (open, close, _) = Commerce.OutfitPeriods()[id - OutfitPeriodBase];
                Commerce.SetClockTo(sv, open);
                Log.Info($"ガチャ期間: 衣装ガチャの {open:yyyy-MM-dd} ～ {close:yyyy-MM-dd} の期間限定品が出るよう、サーバー時刻を合わせました（ログインし直すと反映）");
                return new List<OutMsg> { Handlers.ClockUpdate(sv) };
            }
            Commerce.SetBannerPeriod(sv, id);
            Log.Info(id == 0 ? "ガチャ期間: 現在の日時に戻しました" : $"ガチャ期間: {_banner.SelectedItem} の期間にサーバー時刻を合わせました（ガチャの一覧はログイン時に読み込まれるため、タイトルに戻ってログインし直すと反映。ロータのチャンネルの装飾より優先します）");
            return new List<OutMsg> { Handlers.ClockUpdate(sv) };
        });
        foreach (var p in BattlePass.Seasons.Value)
            _pass.Items.Add(new Choice((int)p.ActivityId, $"{p.Open:yyyy-MM-dd} ～ {p.Close:MM-dd}  {p.Label}"));
        var btnPass = new Button { Text = "この期間にする", AutoSize = true };
        btnPass.Click += (_, _) => WithSave(sv =>
        {
            if (_pass.SelectedItem is not Choice c) return null;
            BattlePass.SetPeriod(sv, (uint)c.Id);
            Log.Info($"通行証: {_pass.SelectedItem} の期間にサーバー時刻を合わせました（ガチャ期間の設定は上書きされます）");
            return new List<OutMsg> { Handlers.ClockUpdate(sv), OutMsg.Of(BattlePass.InfoNotice(_cfg, sv)) };
        });
        foreach (var t in Bless.Trees.Value) _bless.Items.Add(new Choice((int)t.Id, t.Label));
        var btnBless = new Button { Text = "この期間にする", AutoSize = true };
        btnBless.Click += (_, _) => WithSave(sv =>
        {
            if (_bless.SelectedItem is not Choice c) return null;
            Bless.SetPeriod(sv, (uint)c.Id);
            Log.Info($"祈願の木: {_bless.SelectedItem} の期間にサーバー時刻を合わせました（ガチャ・通行証の期間の設定は上書きされます）");
            return new List<OutMsg> { Handlers.ClockUpdate(sv), OutMsg.Of(Bless.Notice(sv)) };
        });
        foreach (var e in EventField.Events.Value) _event.Items.Add(new Choice((int)e.Npc, e.Label));
        var btnEvent = new Button { Text = "この期間にする", AutoSize = true };
        btnEvent.Click += (_, _) => WithSave(sv =>
        {
            if (_event.SelectedItem is not Choice c || EventField.Find((uint)c.Id) is not { } ev) return null;
            EventField.SetPeriod(sv, ev.Npc);
            Log.Info($"イベント: {_event.SelectedItem} の期間にサーバー時刻を合わせました（イベントNPCから入場。入場チケットは「チケット +5」で追加）");
            var o = new List<OutMsg> { Handlers.ClockUpdate(sv) };
            if (ev.Bless != 0) o.Add(OutMsg.Of(Bless.Notice(sv)));
            return o;
        });
        var btnTicket = new Button { Text = "チケット +5", AutoSize = true };
        btnTicket.Click += (_, _) => { if (_event.SelectedItem is Choice c && EventField.Find((uint)c.Id) is { } ev) Grant(ev.Ticket, 5); };
        var btnPassLv = new Button { Text = "Lvにする", AutoSize = true };
        btnPassLv.Click += (_, _) => WithSave(sv =>
        {
            if (_pass.SelectedItem is not Choice c || BattlePass.Find((uint)c.Id) is not { } season) return null;
            var msgs = BattlePass.SetLevel(_cfg, sv, season, (int)_passLv.Value);
            Log.Info($"通行証 {season.Label}: Lv{_passLv.Value} にしました");
            return msgs.Select(OutMsg.Of).ToList();
        });
        var btnChara = new Button { Text = "キャラを付与", AutoSize = true };
        btnChara.Click += (_, _) => { if (_chara.SelectedItem is Choice c) Grant((uint)c.Id, 1); };
        var btnItem = new Button { Text = "アイテムを付与", AutoSize = true };
        btnItem.Click += (_, _) =>
        {
            if (uint.TryParse(_itemId.Text.Trim(), out var id) && GameData.Items.ContainsKey((int)id)) Grant(id, (long)_itemNum.Value);
            else Log.Warn("アイテムIDが不正です");
        };
        // 品を選んで付与する画面（調査報告 §8 の設計案）
        var btnFind = new Button { Text = "アイテムを探す…", AutoSize = true };
        btnFind.Click += (_, _) =>
        {
            // stopped: the saved save is read once per dialog (each call read save.json again) and again after a grant
            PlayerSave? stopped = null;
            using var f = new ItemGrantForm(
                () => _host.Running && _host.Mode == ServerMode.Offline && _host.Store != null ? _host.Store.Save : stopped ??= new Store().Save,
                l => { GrantMany(l); stopped = null; });
            f.ShowDialog(this);
        };
        // ROTAポイント (item 119): the currency of ROTAポイントショップ; a charge gives price × 10 (6.00 -> 6000, shown as 60)
        var btnRota = new Button { Text = "ROTAポイントを付与", AutoSize = true };
        btnRota.Click += (_, _) => Grant(Commerce.RotaPointItem, (long)_rotaNum.Value);
        var quick = new List<Control>();
        foreach (var (id, n) in new (uint, long)[] { (108, 1000), (102, 1000), (110, 10), (104, 10) })
        {
            var b = new Button { Text = $"{GameData.ItemName((int)id)} +{n}", AutoSize = true };
            b.Click += (_, _) => Grant(id, n);
            quick.Add(b);
        }
        var btnChannels = new Button { Text = "チャンネルの装飾一覧", AutoSize = true };
        btnChannels.Click += (_, _) =>
        {
            var lines = new List<string> { "ガーデン・ロータのオープンチャンネル（config.json の OpenChannelTheme / OpenChannelDecor で変更可）", "" };
            for (uint ch = 1; ch <= _cfg.OpenChannelCount; ch++)
            {
                var th = Garden.ThemeFor(_cfg, ch);
                var deco = Garden.OfficialDecor(_cfg, ch).Select(d => d.DecorId).Distinct().ToList();
                lines.Add($"チャンネル {Garden.NoFurnitureBase + ch}:{(th == null ? "現在の日付（公式の予定どおり）" : th.Label + $"（{th.At:yyyy/MM/dd}）")}{(deco.Count > 0 ? "  ＋公式装飾 " + string.Join(",", deco) + "（そのイベントの期間のみ）" : "")}");
            }
            lines.Add(""); lines.Add($"オープンチャンネルは {Garden.NoFurnitureBase + 1}～{Garden.NoFurnitureBase + _cfg.OpenChannelCount}（1～{_cfg.OpenChannelCount} を指定しても同じ）。ロータの常設のイベント家具（ハロウィンの飾りなど）は出ない");
            lines.Add("チャンネル（自分のUID）: マイチャンネル（家具・装飾を自由に配置）");
            MessageBox.Show(this, string.Join(Environment.NewLine, lines), "チャンネルの装飾", MessageBoxButtons.OK, MessageBoxIcon.Information);
        };
        quick.Add(btnChannels);
        // ガーデン・ロータの環境 (GardenEnv): the date sets the season / event look, the hour and the weather are pushed live
        var envDate = new DateTimePicker { Format = DateTimePickerFormat.Custom, CustomFormat = "yyyy-MM-dd HH:mm", Width = 140 };
        var btnDate = new Button { Text = "この日時にする", AutoSize = true };
        btnDate.Click += (_, _) => WithSave(sv =>
        {
            var off = (long)(envDate.Value - DateTime.Now).TotalMilliseconds;
            sv.ClockOffsetMs = Math.Abs(off) < 120_000 ? 0 : off; // the picker starts at "now": that means the real date
            Log.Info($"ロータの日時: {envDate.Value:yyyy-MM-dd HH:mm} にしました（季節・イベントの舞台が切り替わります。ガチャ等の期間もこの日時になります。イベント装飾のあるオープンチャンネルでは、そのチャンネルの日時の見た目になります）→ {GardenEnv.Describe(sv)}");
            return new List<OutMsg> { Handlers.ClockUpdate(sv) };
        });
        var btnNow = new Button { Text = "現在に戻す", AutoSize = true };
        btnNow.Click += (_, _) => WithSave(sv =>
        {
            sv.ClockOffsetMs = 0;
            Log.Info($"ロータの日時: 現在の日時に戻しました → {GardenEnv.Describe(sv)}");
            return new List<OutMsg> { Handlers.ClockUpdate(sv) };
        });
        var envHour = new NumericUpDown { Minimum = 0, Maximum = 23, Width = 50 };
        var btnHour = new Button { Text = "時にする", AutoSize = true };
        btnHour.Click += (_, _) => WithSave(sv =>
        {
            GardenEnv.SetHour(sv, (int)envHour.Value);
            Log.Info($"ロータの時間帯: ゲーム内 {envHour.Value}:00 にしました（そこから進みます）→ {GardenEnv.Describe(sv)}");
            return new List<OutMsg> { OutMsg.Of(GardenEnv.TodNotice(sv)) };
        });
        var envWeather = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 80 };
        envWeather.Items.AddRange(new object[] { "自動", "晴れ", "雨" });
        envWeather.SelectedIndex = 0;
        var btnWeather = new Button { Text = "天気にする", AutoSize = true };
        btnWeather.Click += (_, _) => WithSave(sv =>
        {
            sv.WeatherMode = envWeather.SelectedIndex;
            Log.Info($"ロータの天気: {envWeather.SelectedItem}（予報もこれに合わせます）→ {GardenEnv.Describe(sv)}");
            return new List<OutMsg> { OutMsg.Of(GardenEnv.WeatherNotice(sv)) };
        });
        // 花火大会 (0.5.1): ロータで花火を始める（ゲーム内を夜にしてから）
        var fwShow = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 110 };
        fwShow.Items.AddRange(Fireworks.Shows.Select(x => (object)x.Label).ToArray());
        fwShow.SelectedIndex = 0;
        var btnFw = new Button { Text = "花火を開始", AutoSize = true };
        btnFw.Click += (_, _) => WithSave(sv => Fireworks.Start(sv, Fireworks.Shows[fwShow.SelectedIndex].Id,
            _host.Running && _host.Mode == ServerMode.Offline && _host.Gate != null ? _host.Gate.PushAsync : null));
        return Group("アカウント（新規生成アカウント用）",
            Row(_uid, new Label { Text = "ガチャ期間", AutoSize = true, Margin = new Padding(3, 8, 3, 3) }, _banner, btnBanner),
            Row(new Label { Text = "通行証", AutoSize = true, Margin = new Padding(3, 8, 3, 3) }, _pass, btnPass, _passLv, btnPassLv),
            Row(new Label { Text = "祈願の木", AutoSize = true, Margin = new Padding(3, 8, 3, 3) }, _bless, btnBless),
            Row(new Label { Text = "イベント", AutoSize = true, Margin = new Padding(3, 8, 3, 3) }, _event, btnEvent, btnTicket),
            Row(_periodInfo),
            Row(new Label { Text = "付与", AutoSize = true, Margin = new Padding(3, 8, 3, 3) }, _chara, btnChara, _itemId, _itemNum, btnItem, btnFind),
            Row(quick.ToArray()),
            Row(new Label { Text = "ROTAポイント", AutoSize = true, Margin = new Padding(3, 8, 3, 3) }, _rotaNum, btnRota,
                Hint("ROTAポイントショップの価格と同じ単位。擬似課金でも 1 回ごとに価格×10 が入る（例：6 元の商品で 6000）")),
            Row(new Label { Text = "ロータ環境", AutoSize = true, Margin = new Padding(3, 8, 3, 3) }, envDate, btnDate, btnNow, envHour, btnHour, envWeather, btnWeather),
            Row(new Label { Text = "花火大会", AutoSize = true, Margin = new Padding(3, 8, 3, 3) }, fwShow, btnFw,
                Hint("ロータにいるときに、ゲーム内を夜（20 時）にして花火を始め、終わるまで夜のまま（" + Fireworks.Length + "）。クリスマスは最後の花火だけ、午年は花火の並びと前半の BGM も違う。クリスマス・午年は起動時に表を追加できたときだけ")));
    }

    /// <summary>Edit the account save (live store when the server runs, else the file).</summary>
    void WithSave(Func<PlayerSave, List<OutMsg>?> f)
    {
        var store = _host.Running && _host.Mode == ServerMode.Offline && _host.Store != null ? _host.Store : new Store();
        if (store.ReplayOnly) { Log.Warn("記録（キャプチャ）アカウントでは使えません。data/replay.json を退避すると新規アカウントになります"); return; }
        var push = f(store.Save);
        store.Persist();
        if (push != null && _host.Gate != null && _host.Running) _ = _host.Gate.PushAsync(push);
        RefreshStatus();
    }

    void Grant(uint id, long n) => WithSave(sv =>
    {
        var msgs = Handlers.GrantFromTool(sv, id, n);
        if (msgs.Count == 0) return msgs; // refused (a character not in the game)
        Log.Info($"付与: {GameData.ItemName((int)id)} x{n}{(_host.Running ? "（ゲームに即時反映）" : "（次回ログイン時に反映）")}");
        return msgs;
    });

    void GrantMany(List<(uint Id, long Num)> items) => WithSave(sv =>
    {
        var msgs = new List<OutMsg>();
        foreach (var (id, n) in items)
        {
            msgs.AddRange(Handlers.GrantFromTool(sv, id, n));
            Log.Info($"付与: {GameData.ItemName((int)id)} x{n}");
        }
        Log.Info($"{items.Count} 品を付与しました{(_host.Running ? "（ゲームに即時反映）" : "（次回ログイン時に反映）")}");
        return msgs;
    });

    static Label Hint(string t) => new() { Text = t, AutoSize = true, ForeColor = Color.DimGray, Margin = new Padding(12, 6, 3, 3) };

    static FlowLayoutPanel Row(params Control[] c)
    {
        var p = new FlowLayoutPanel { AutoSize = true, WrapContents = false, Margin = new Padding(0) };
        p.Controls.AddRange(c);
        return p;
    }

    static GroupBox Group(string title, params Control[] rows)
    {
        var g = new GroupBox { Text = title, AutoSize = true, MinimumSize = new Size(860, 0), Padding = new Padding(8) };
        var f = new FlowLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, FlowDirection = FlowDirection.TopDown, WrapContents = false };
        f.Controls.AddRange(rows);
        g.Controls.Add(f);
        return g;
    }

    /// <summary>A write of save.json failed or works again (raised by the server's threads, which must not wait here).</summary>
    void OnSaveProblem(Store st)
    {
        if (IsDisposed || !IsHandleCreated) return;
        BeginInvoke(() =>
        {
            ShowSaveWarning(st);
            if (st.SaveProblem is { } why)
                MessageBox.Show(this, $"{why}\n\n" + (st.AutoRetry
                    ? "書き込めるまで自動で再試行します。赤い表示が消えるまで、このツールを閉じないでください。\n"
                    : "この操作は保存されていません。\n")
                    + "ディスクの空き容量と、data フォルダの save.json をほかのソフト（同期・バックアップ・セキュリティソフトなど）が使っていないかを確認してください。",
                    "セーブできません", MessageBoxButtons.OK, MessageBoxIcon.Warning);
        });
    }

    void ShowSaveWarning(Store st)
    {
        _saveWarn.Text = st.SaveLocked ? "⚠ セーブ（save.json）を読み込めないため、進行は保存されません。save.json を直すか別の場所に移してから、起動し直してください"
            : st.SaveProblem is { } why ? $"⚠ {why}{(st.AutoRetry ? "。自動で再試行しています。この表示が消えるまで閉じないでください" : "")}" : "";
        _saveWarn.Visible = _saveWarn.Text != "";
    }

    void AppendLog(string line)
    {
        if (IsDisposed) return;
        if (InvokeRequired) { BeginInvoke(() => AppendLog(line)); return; }
        if (_log.TextLength > 400_000) _log.Text = _log.Text[^200_000..];
        _log.AppendText(line + Environment.NewLine);
    }

    /// <summary>セーブデータ（スロット）の選択。切り替えはサーバー停止中のみ。</summary>
    Control BuildSlotRow()
    {
        var use = new Button { Text = "切り替え", AutoSize = true };
        var add = new Button { Text = "新規", AutoSize = true };
        var copy = new Button { Text = "複製", AutoSize = true };
        var del = new Button { Text = "削除", AutoSize = true };
        var tip = new ToolTip();
        tip.SetToolTip(use, "選んだセーブデータを使います（次に「オフラインで遊ぶ」で起動したときから）");
        tip.SetToolTip(add, "空のセーブデータを作って切り替えます（ゲームデータから新しいアカウントが作られます）");
        tip.SetToolTip(copy, "使用中のセーブデータを別名で複製します（切り替えはしません）");
        tip.SetToolTip(del, "使用中でないセーブデータをごみ箱へ移します");
        _slot.SelectedIndexChanged += (_, _) => _slotInfo.Text = _slot.SelectedItem is string n ? (n == SaveSlots.Active ? "使用中: " : "") + SaveSlots.Describe(n) : "";
        bool Stopped()
        {
            if (!_host.Running) return true;
            MessageBox.Show(this, "サーバーの稼働中はセーブデータを変更できません。ゲームを終了して「サーバー停止」を押してから操作してください。", Text, MessageBoxButtons.OK, MessageBoxIcon.Information);
            return false;
        }
        void Do(Action a)
        {
            try { a(); }
            catch (Exception e) { MessageBox.Show(this, e.Message, Text, MessageBoxButtons.OK, MessageBoxIcon.Warning); }
            RefreshSlots(); RefreshStatus();
        }
        use.Click += (_, _) => { if (Stopped() && _slot.SelectedItem is string n) Do(() => SaveSlots.Switch(n)); };
        add.Click += (_, _) =>
        {
            if (!Stopped()) return;
            var name = Prompt("新しいセーブデータの名前", "");
            if (name != null) Do(() =>
            {
                if (SaveSlots.List().Contains(name)) throw new ArgumentException($"「{name}」は既にあります");
                SaveSlots.Switch(name);
            });
        };
        copy.Click += (_, _) =>
        {
            if (!Stopped()) return;
            var name = Prompt("複製先の名前", SaveSlots.Active + "のコピー");
            if (name != null) Do(() => SaveSlots.CopyCurrent(name));
        };
        del.Click += (_, _) =>
        {
            if (!Stopped() || _slot.SelectedItem is not string n) return;
            if (n == SaveSlots.Active) { MessageBox.Show(this, "使用中のセーブデータは削除できません。先に別のセーブデータへ切り替えてください。", Text); return; }
            if (MessageBox.Show(this, $"セーブデータ「{n}」（{SaveSlots.Describe(n)}）をごみ箱へ移しますか？", Text,
                    MessageBoxButtons.YesNo, MessageBoxIcon.Question) == DialogResult.Yes) Do(() => SaveSlots.Delete(n));
        };
        RefreshSlots();
        return Row(new Label { Text = "セーブデータ", AutoSize = true, Margin = new Padding(3, 8, 3, 3) }, _slot, use, add, copy, del, _slotInfo);
    }

    void RefreshSlots()
    {
        _slot.Items.Clear();
        foreach (var n in SaveSlots.List()) _slot.Items.Add(n);
        if (_slot.Items.Count > 0) _slot.SelectedIndex = 0;
    }

    string? Prompt(string title, string init)
    {
        using var f = new Form { Text = title, FormBorderStyle = FormBorderStyle.FixedDialog, StartPosition = FormStartPosition.CenterParent,
            MinimizeBox = false, MaximizeBox = false, ClientSize = new Size(360, 80), Font = Font };
        var tb = new TextBox { Text = init, Left = 12, Top = 12, Width = 336 };
        var ok = new Button { Text = "OK", DialogResult = DialogResult.OK, Left = 192, Top = 44, Width = 75 };
        var cancel = new Button { Text = "キャンセル", DialogResult = DialogResult.Cancel, Left = 273, Top = 44, Width = 75 };
        f.Controls.AddRange(new Control[] { tb, ok, cancel });
        f.AcceptButton = ok; f.CancelButton = cancel;
        if (f.ShowDialog(this) != DialogResult.OK) return null;
        var name = tb.Text.Trim();
        if (SaveSlots.ValidName(name)) return name;
        MessageBox.Show(this, $"「{name}」は名前に使えません（空欄・記号 \\ / : * ? \" < > | は不可）。", Text);
        return null;
    }

    void SaveSettings()
    {
        _cfg.GameDir = _gameDir.Text.Trim();
        _cfg.PlayerName = string.IsNullOrWhiteSpace(_playerName.Text) ? "旅人" : _playerName.Text.Trim();
        _cfg.LogPackets = _logPackets.Checked;
        _cfg.Save();
    }

    void RefreshStatus()
    {
        try { var st0 = _host.Running && _host.Store != null ? _host.Store : new Store(); ShowSaveWarning(st0); _uid.Text = $"UID {st0.Save.Label}"; _periodInfo.Text = string.Join(Environment.NewLine, Commerce.PeriodSummary(st0.Save)); } catch { }
        _stHosts.Text = $"接続方式: プロキシ（環境変数でゲームを起動）{(SystemOps.HostsInstalled() ? " ※ hosts に旧バージョンの設定が残っています →「元に戻す」" : "")}";
        _stSdk.Text = $"ログインSDK: {SystemOps.SdkState(_gameDir.Text)}（変更しません）";
        _stPatch.Text = $"コードパッチ: {PayPatch.State(_gameDir.Text)}（遊ぶ間だけ解除・停止で公式に戻す）／花火の表: {FireworksPatch.State(_gameDir.Text)}";
        var st = new Store();
        _stData.Text = st.HasCapture
            ? $"アカウントデータ: 記録あり（{st.Replay.Sequences.Count} 種類のリクエスト）"
            : "アカウントデータ: 記録なし（ゲームデータから新規アカウントを生成）";
        _stServer.Text = _host.Running ? $"サーバー: 稼働中（{(_host.Mode == ServerMode.Offline ? "オフライン" : "記録中")}）" : "サーバー: 停止";
        _btnStop.Enabled = _host.Running;
        _btnPlay.Enabled = _btnCapture.Enabled = !_host.Running;
    }

    bool CheckGameDir()
    {
        if (SystemOps.LauncherExe(_gameDir.Text) != null) return true;
        MessageBox.Show(this, "ゲームフォルダに launcher.exe が見つかりません。", Text, MessageBoxButtons.OK, MessageBoxIcon.Warning);
        return false;
    }

    async Task StartFlow(ServerMode mode)
    {
        SaveSettings();
        if (!CheckGameDir()) return;
        // leftovers of the old hosts method (removed in 0.3) would make the proxy loop back to itself
        if (SystemOps.HostsInstalled() || SystemOps.SdkState(_cfg.GameDir) == "自動ログイン版")
        {
            if (MessageBox.Show(this, "旧バージョンの hosts 方式の設定が残っています。元に戻しますか？（管理者確認が表示されます）",
                    Text, MessageBoxButtons.OKCancel, MessageBoxIcon.Question) != DialogResult.OK) return;
            await RestoreFlow();
            if (SystemOps.HostsInstalled()) return;
        }
        try { _host.Start(_cfg, mode); }
        catch (Exception e) { MessageBox.Show(this, e.Message, Text, MessageBoxButtons.OK, MessageBoxIcon.Error); RefreshStatus(); return; }
        if (mode == ServerMode.Capture && _host.Checklist != null)
        {
            _checklistForm?.Close();
            _checklistForm = new ChecklistForm(_host.Checklist);
            _checklistForm.Show();
        }
        RefreshStatus();
        if (mode == ServerMode.Offline && _host.Store is { SaveLocked: true } && MessageBox.Show(this, "セーブ（save.json）を読み込めませんでした。\nこのまま遊ぶと新しいアカウントになり、進行は保存されません（元のファイルはそのまま残ります）。\n\nこのまま始めますか？",
                "セーブを読み込めません", MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) != DialogResult.Yes) { StopServer(); return; }
        LaunchGame();
    }

    void StopServer()
    {
        if (!_host.Running) return;
        var mode = _host.Mode; var dir = _host.CaptureDir;
        _host.Stop();
        if (_host.UnsavedMessage is { } unsaved) MessageBox.Show(this, unsaved, "最後の進行を保存できません", MessageBoxButtons.OK, MessageBoxIcon.Warning);
        if (mode == ServerMode.Capture && dir != null) DoImport(new[] { dir });
        RefreshStatus();
    }

    void DoImport(IEnumerable<string> dirs)
    {
        try
        {
            var r = Importer.Import(dirs, _cfg.GatePort);
            Log.Info($"記録を取り込みました: 通信 {r.Packets} 件 / リクエスト {r.Requests} 種類 / プレイヤー {r.PlayerName ?? "?"}");
        }
        catch (Exception e)
        {
            Log.Warn($"取り込み: {e.Message}");
            MessageBox.Show(this, e.Message, "記録の取り込み", MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
        RefreshStatus();
    }

    void LaunchGame()
    {
        SaveSettings();
        try { GameLauncher.Launch(_cfg, viaProxy: true); }
        catch (Exception e) { Log.Error($"ゲーム起動失敗: {e.Message}"); }
    }

    async Task RestoreFlow()
    {
        SaveSettings();
        StopServer();
        // the code patch needs no admin rights: put it back here
        bool patched = false;
        try { patched = PayPatch.Restore(_cfg.GameDir); Log.Info(patched ? "コードパッチを公式のものに戻しました" : "コードパッチ: 変更なし（公式のまま）"); }
        catch (Exception e) { Log.Warn("コードパッチを公式に戻せません（ゲームを終了してから再度お試しください）: " + e.Message); }
        if (!SystemOps.HostsInstalled() && SystemOps.SdkState(_cfg.GameDir) != "自動ログイン版")
        {
            if (!patched) Log.Info("hosts・PCSDKUI.exe: 元に戻す必要のある変更はありません");
            RefreshStatus();
            return;
        }
        int rc = SystemOps.IsAdmin() ? Program.Restore(_cfg) : await Task.Run(() => SystemOps.RunElevated("restore"));
        Log.Info(rc == 0 ? "hosts と PCSDKUI.exe を元に戻しました" : rc == -1 ? "キャンセルされました" : $"復元に失敗 (code {rc})");
        RefreshStatus();
    }
}
