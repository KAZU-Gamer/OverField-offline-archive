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
    readonly CheckBox _logPackets = new() { Text = "全パケットをログに記録", AutoSize = true };
    readonly RadioButton _modeProxy = new() { Text = "プロキシ方式（推奨：hosts・ゲームファイルを変更しない／管理者権限不要）", AutoSize = true };
    readonly RadioButton _modeHosts = new() { Text = "hosts 方式（従来：プロキシ方式で接続できない場合）", AutoSize = true };
    readonly Label _stHosts = new() { AutoSize = true }, _stSdk = new() { AutoSize = true }, _stData = new() { AutoSize = true }, _stServer = new() { AutoSize = true };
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
        Text = "OverField Offline Toolkit v0.3";
        Font = new Font("Yu Gothic UI", 9.5f);
        Size = new Size(920, 780);
        MinimumSize = new Size(760, 560);
        StartPosition = FormStartPosition.CenterScreen;

        Log.OpenFile(Path.Combine(AppConfig.LogDir, "server.log"));
        Log.Line += AppendLog;

        _gameDir.Text = _cfg.GameDir;
        _playerName.Text = _cfg.PlayerName;
        _logPackets.Checked = _cfg.LogPackets;
        _modeProxy.Checked = !_cfg.UseHosts;
        _modeHosts.Checked = _cfg.UseHosts;
        _modeProxy.CheckedChanged += (_, _) => { SaveSettings(); RefreshStatus(); };

        var browse = new Button { Text = "参照...", AutoSize = true };
        browse.Click += (_, _) =>
        {
            using var d = new FolderBrowserDialog { SelectedPath = _gameDir.Text, Description = "OverField のインストールフォルダ（launcher.exe がある場所）" };
            if (d.ShowDialog(this) == DialogResult.OK) _gameDir.Text = d.SelectedPath;
        };

        var settings = Group("設定", Row(new Label { Text = "ゲームフォルダ", AutoSize = true, Margin = new Padding(3, 8, 3, 3) }, _gameDir, browse),
                                     Row(new Label { Text = "プレイヤー名（新規時）", AutoSize = true, Margin = new Padding(3, 8, 3, 3) }, _playerName, _logPackets),
                                     Row(new Label { Text = "接続方式", AutoSize = true, Margin = new Padding(3, 6, 3, 3) }, _modeProxy),
                                     Row(new Label { Text = "", Width = 60 }, _modeHosts));
        var status = Group("状態", Row(_stHosts), Row(_stSdk), Row(_stData), Row(_stServer));

        var play = Group("サービス終了後：オフラインで遊ぶ",
            Row(_btnPlay, Hint("ローカルサーバーを起動し、このツールからゲームを起動します。\n※ Steam の「プレイ」ではなく、必ずこのボタンから起動してください。")));
        var cap = Group("サービス終了前：自分のアカウントを記録する（推奨）",
            Row(_btnCapture, Hint("実サーバーとの通信を中継しながら記録します。ゲーム内で各メニューを\n一通り開いた後、ゲームを終了して「サーバー停止」を押すと取り込まれます。")));

        var btnRestore = new Button { Text = "元に戻す", AutoSize = true, Height = 34 };
        new ToolTip().SetToolTip(btnRestore, "hosts の転送設定と PCSDKUI.exe を元に戻します");
        var btnFolder = new Button { Text = "データフォルダを開く", AutoSize = true, Height = 34 };
        var btnImport = new Button { Text = "記録を取り込み直す", AutoSize = true, Height = 34 };
        var btnGame = new Button { Text = "ゲームのみ起動", AutoSize = true, Height = 34 };
        var tools = Row(_btnStop, btnGame, btnImport, btnFolder, btnRestore);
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

        Log.Info("OverField Offline Toolkit v0.3 起動");
        RefreshStatus();
    }

    readonly Label _uid = new() { AutoSize = true, Font = new Font("Yu Gothic UI", 10f, FontStyle.Bold), Margin = new Padding(3, 8, 12, 3) };
    readonly ComboBox _banner = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 430 };
    readonly ComboBox _chara = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 200 };
    readonly ComboBox _pass = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 300 };
    readonly NumericUpDown _passLv = new() { Width = 60, Minimum = 1, Maximum = 70, Value = 70 };
    readonly TextBox _itemId = new() { Width = 80, PlaceholderText = "アイテムID" };
    readonly NumericUpDown _itemNum = new() { Width = 80, Minimum = 1, Maximum = 999999, Value = 1 };

    sealed record Choice(int Id, string Text) { public override string ToString() => Text; }

    Control BuildAccountPanel()
    {
        _banner.Items.Add(new Choice(0, "現在の日時（常設ガチャのみ）"));
        foreach (var g in GameData.LimitedGachas.Where(g => g.ID < 900000))
        {
            var who = g.CharacterID1 != 0 ? GameData.ItemName(g.CharacterID1) : "";
            _banner.Items.Add(new Choice(g.ID, $"[{g.ID}] {g.OpeningTime[..10]} ～ {g.ClosingTime[..10]}  {who}"));
        }
        foreach (var c in GameData.Characters.Values.Where(c => c.IsShow).OrderBy(c => c.ID))
            _chara.Items.Add(new Choice(c.ID, $"{GameData.ItemName(c.ID)} ({c.ID})"));
        if (_chara.Items.Count > 0) _chara.SelectedIndex = 0;
        var btnBanner = new Button { Text = "この期間にする", AutoSize = true };
        btnBanner.Click += (_, _) => WithSave(sv =>
        {
            var id = (_banner.SelectedItem as Choice)?.Id ?? 0;
            Commerce.SetBannerPeriod(sv, id);
            Log.Info(id == 0 ? "ガチャ期間: 現在の日時に戻しました" : $"ガチャ期間: {_banner.SelectedItem} の期間にサーバー時刻を合わせました（ガチャ画面を開き直すと反映）");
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
                lines.Add($"チャンネル {ch,2}: {(th == null ? "現在の日付（公式の予定どおり）" : th.Label + $"（{th.At:yyyy/MM/dd}）")}{(deco.Count > 0 ? "  ＋公式装飾 " + string.Join(",", deco) : "")}");
            }
            lines.Add(""); lines.Add("チャンネル（自分のUID）: マイチャンネル（家具・装飾を自由に配置）");
            MessageBox.Show(this, string.Join(Environment.NewLine, lines), "チャンネルの装飾", MessageBoxButtons.OK, MessageBoxIcon.Information);
        };
        quick.Add(btnChannels);
        return Group("アカウント（新規生成アカウント用）",
            Row(_uid, new Label { Text = "ガチャ期間", AutoSize = true, Margin = new Padding(3, 8, 3, 3) }, _banner, btnBanner),
            Row(new Label { Text = "通行証", AutoSize = true, Margin = new Padding(3, 8, 3, 3) }, _pass, btnPass, _passLv, btnPassLv),
            Row(new Label { Text = "付与", AutoSize = true, Margin = new Padding(3, 8, 3, 3) }, _chara, btnChara, _itemId, _itemNum, btnItem),
            Row(quick.ToArray()));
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
        Log.Info($"付与: {GameData.ItemName((int)id)} x{n}{(_host.Running ? "（ゲームに即時反映）" : "（次回ログイン時に反映）")}");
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

    void AppendLog(string line)
    {
        if (IsDisposed) return;
        if (InvokeRequired) { BeginInvoke(() => AppendLog(line)); return; }
        if (_log.TextLength > 400_000) _log.Text = _log.Text[^200_000..];
        _log.AppendText(line + Environment.NewLine);
    }

    void SaveSettings()
    {
        _cfg.GameDir = _gameDir.Text.Trim();
        _cfg.PlayerName = string.IsNullOrWhiteSpace(_playerName.Text) ? "旅人" : _playerName.Text.Trim();
        _cfg.LogPackets = _logPackets.Checked;
        _cfg.UseHosts = _modeHosts.Checked;
        _cfg.Save();
    }

    void RefreshStatus()
    {
        try { var st0 = _host.Running && _host.Store != null ? _host.Store : new Store(); _uid.Text = $"UID {st0.Save.UserId}"; } catch { }
        _stHosts.Text = _cfg.UseHosts
            ? $"接続方式: hosts（hosts 転送: {(SystemOps.HostsInstalled() ? "有効" : "未設定")}）"
            : $"接続方式: プロキシ（環境変数でゲームを起動）{(SystemOps.HostsInstalled() ? " ※ hosts に旧設定が残っています →「元に戻す」" : "")}";
        _stSdk.Text = $"ログインSDK: {SystemOps.SdkState(_gameDir.Text)}{(_cfg.UseHosts ? "" : "（プロキシ方式では変更しません）")}";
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
        var wantSdk = mode == ServerMode.Offline ? "自動ログイン版" : "オリジナル";
        if (!_cfg.UseHosts)
        {
            // proxy mode: nothing to set up, but leftovers of hosts mode would break it
            if (SystemOps.HostsInstalled() || SystemOps.SdkState(_cfg.GameDir) == "自動ログイン版")
            {
                if (MessageBox.Show(this, "hosts 方式の設定が残っています。プロキシ方式で使うために元に戻しますか？（管理者確認が表示されます）",
                        Text, MessageBoxButtons.OKCancel, MessageBoxIcon.Question) != DialogResult.OK) return;
                await RestoreFlow();
                if (SystemOps.HostsInstalled()) return;
            }
        }
        else if (!SystemOps.HostsInstalled() || SystemOps.SdkState(_cfg.GameDir) != wantSdk)
        {
            Log.Info("hosts / ログインSDK を設定します（管理者権限の確認が表示されます）");
            var arg = mode == ServerMode.Offline ? "setup offline" : "setup capture";
            int rc = SystemOps.IsAdmin() ? Program.Setup(_cfg, arg.Split(' ')[1]) : await Task.Run(() => SystemOps.RunElevated(arg));
            if (rc != 0) { Log.Error(rc == -1 ? "管理者権限の確認がキャンセルされました" : $"設定に失敗しました (code {rc})。logs/server.log を確認してください"); RefreshStatus(); return; }
            var reloaded = AppConfig.Load(); _cfg.UpstreamDispatchIp = reloaded.UpstreamDispatchIp;
            Log.Info("設定完了");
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
        LaunchGame();
    }

    void StopServer()
    {
        if (!_host.Running) return;
        var mode = _host.Mode; var dir = _host.CaptureDir;
        _host.Stop();
        if (mode == ServerMode.Capture && dir != null) DoImport(new[] { dir });
        RefreshStatus();
    }

    void DoImport(IEnumerable<string> dirs)
    {
        try
        {
            var r = Importer.Import(dirs, _cfg.GatePort);
            Log.Info($"記録を取り込みました: リクエスト {r.Requests} 種類 / プレイヤー {r.PlayerName ?? "?"}");
        }
        catch (Exception e) { Log.Warn($"取り込み: {e.Message}"); }
        RefreshStatus();
    }

    void LaunchGame()
    {
        SaveSettings();
        try { GameLauncher.Launch(_cfg, viaProxy: !_cfg.UseHosts); }
        catch (Exception e) { Log.Error($"ゲーム起動失敗: {e.Message}"); }
    }

    async Task RestoreFlow()
    {
        SaveSettings();
        StopServer();
        if (!SystemOps.HostsInstalled() && SystemOps.SdkState(_cfg.GameDir) != "自動ログイン版")
        {
            Log.Info("元に戻す必要のある変更はありません");
            RefreshStatus();
            return;
        }
        int rc = SystemOps.IsAdmin() ? Program.Restore(_cfg) : await Task.Run(() => SystemOps.RunElevated("restore"));
        Log.Info(rc == 0 ? "hosts と PCSDKUI.exe を元に戻しました" : rc == -1 ? "キャンセルされました" : $"復元に失敗 (code {rc})");
        RefreshStatus();
    }
}
