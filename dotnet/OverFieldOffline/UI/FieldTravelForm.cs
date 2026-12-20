using OverFieldOffline.Core;

namespace OverFieldOffline.UI;

/// <summary>Travel to the fields without a normal way in, 3D maps, and the collected reading material.</summary>
public sealed class FieldTravelForm : Form
{
    readonly ServerHost _host;
    readonly Dictionary<uint, FieldMap3DForm> _maps = new();
    readonly ComboBox _destination = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 230 };
    readonly ListView _points = new() { Dock = DockStyle.Fill, View = View.Details, FullRowSelect = true, MultiSelect = false, HideSelection = false, HeaderStyle = ColumnHeaderStyle.Nonclickable };
    readonly Label _unlocked = new() { Dock = DockStyle.Top, AutoSize = true, Padding = new Padding(0, 2, 0, 6) };
    readonly GroupBox _pointBox;
    readonly PlayerSave? _offlineSave;
    readonly Button _go = new() { Text = "移動する", AutoSize = true }, _back = new() { Text = "元のフィールドへ戻る", AutoSize = true };
    readonly Label _travelStatus = new() { AutoSize = true, MaximumSize = new Size(790, 0), Margin = new Padding(3, 6, 3, 3) };
    readonly ComboBox _field = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 230 };
    readonly System.Windows.Forms.Timer _timer = new() { Interval = 500 };

    public FieldTravelForm(ServerHost host)
    {
        _host = host;
        Text = "フィールド移動・立体地図・資料";
        Font = new Font("Yu Gothic UI", 10);
        ClientSize = new Size(850, 720);
        MinimumSize = new Size(700, 560);
        StartPosition = FormStartPosition.CenterParent;

        // ベハイムの世界・逆 has no mini-map: its points are chosen here (or on the 3D map), with their unlock state
        try { _offlineSave = CollectedLibraryForm.ReadSave(host); } catch { /* no state shown before the login */ }
        foreach (var (name, width) in new[] { ("種類", 150), ("番号", 60), ("名前", 250), ("高さ", 70), ("状態", 170) }) _points.Columns.Add(name, width);
        foreach (var p in FieldTravel.Points)
            _points.Items.Add(new ListViewItem(new[] { $"{FieldMapData.Symbol(p.Kind)} {FieldMapData.KindName(p.Kind)}", p.Kind == "spawn" ? "" : $"#{p.Number}", p.Kind is "landmark" or "dungeon" ? p.Name : "", $"{p.Y:0}", "" }) { Tag = p });
        _points.Items[0].Selected = true;
        _pointBox = new GroupBox { Text = "地点（ベハイムの世界・逆）", Dock = DockStyle.Fill, Padding = new Padding(8) };
        _pointBox.Controls.Add(_points);
        _pointBox.Controls.Add(_unlocked);
        _destination.Items.AddRange(FieldTravel.Destinations);
        _destination.SelectedIndex = 0;
        var travel = Box("通常の方法では行けないフィールドへの移動", DockStyle.Top, Row(_destination, _go, _back), _travelStatus,
            Hint("移動の前にセーブを自動でバックアップします。ログインし直すと通常のフィールドに戻ります。\n未公開のフィールドのため、場所によって地形やイベントが未完成のことがあります。"));

        _field.Items.AddRange(FieldMapData.Choices);
        _field.SelectedItem = FieldMapData.Choices.FirstOrDefault(c => c.Scene == _host.Store?.Save.SceneId) ?? FieldMapData.Choices[0];
        var map = new Button { Text = "立体地図を開く", AutoSize = true };
        var library = new Button { Text = "取得済みの資料・書籍・テープ...", AutoSize = true };
        var view = Box("立体地図・資料", DockStyle.Top, Row(_field, map, library));

        Padding = new Padding(8);
        Controls.Add(_pointBox);
        Controls.Add(view);
        Controls.Add(travel);

        _go.Click += async (_, _) => await Travel(Scene, Point);
        _back.Click += async (_, _) => await Travel(0);
        _destination.SelectedIndexChanged += (_, _) => RefreshTravel();
        _points.SelectedIndexChanged += (_, _) => RefreshTravel();
        map.Click += (_, _) => OpenMap();
        library.Click += (_, _) => new CollectedLibraryForm(host).Show(this);
        _timer.Tick += (_, _) => RefreshTravel();
        FormClosed += (_, _) => _timer.Dispose();
        _timer.Start();
        RefreshTravel();
    }

    static Label Hint(string text) => new() { Text = text, AutoSize = true, ForeColor = Color.DimGray, Margin = new Padding(3, 8, 3, 3) };
    static FlowLayoutPanel Row(params Control[] c) { var p = new FlowLayoutPanel { AutoSize = true, WrapContents = false, Margin = new Padding(0) }; p.Controls.AddRange(c); return p; }
    static GroupBox Box(string title, DockStyle dock, params Control[] c)
    {
        var flow = new FlowLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, FlowDirection = FlowDirection.TopDown, WrapContents = false };
        flow.Controls.AddRange(c);
        var g = new GroupBox { Text = title, Dock = dock, AutoSize = true, Padding = new Padding(8) };
        g.Controls.Add(flow);
        return g;
    }

    uint Scene => ((FieldTravel.Destination)_destination.SelectedItem!).Scene;
    FieldMapMarker? Point => Scene != FieldTravel.PointScene ? null
        : (FieldMapMarker)(_points.SelectedItems.Count > 0 ? _points.SelectedItems[0] : _points.Items[0]).Tag!;

    /// <summary>The 状態 column and the counts; only changed rows are written, the timer calls this twice a second.</summary>
    void RefreshPoints()
    {
        _pointBox.Visible = Scene == FieldTravel.PointScene;
        var s = _host.PlayingSave ?? _host.Store?.Save ?? _offlineSave;
        var count = new Dictionary<string, (int Open, int All)>();
        foreach (ListViewItem row in _points.Items)
        {
            var p = (FieldMapMarker)row.Tag!;
            bool open = p.Kind == "spawn";
            if (!open && s != null) lock (s) open = FieldMapData.Unlocked(s, p);
            if (p.Kind != "spawn") { var c = count.GetValueOrDefault(p.Kind); count[p.Kind] = (c.Open + (open ? 1 : 0), c.All + 1); }
            var text = p.Kind == "spawn" ? "いつでも可" : s == null ? "不明" : open ? "✓ 解放済み" : "未解放";
            if (row.SubItems[4].Text == text) continue;
            row.SubItems[4].Text = text;
            row.ForeColor = open ? SystemColors.WindowText : Color.Gray;
        }
        var summary = s == null ? "解放状況はログイン後に表示します。" : "解放済み：" + string.Join("　", count.Select(c => $"{FieldMapData.KindName(c.Key)} {c.Value.Open}/{c.Value.All}"));
        if (_unlocked.Text != summary) _unlocked.Text = summary;
    }

    void RefreshTravel()
    {
        RefreshPoints();
        if (_host.PlayingSave is not { } s)
        {
            _go.Enabled = _back.Enabled = false;
            _travelStatus.Text = "「オフラインで遊ぶ」からゲームを起動し、ログインすると使えます。";
            return;
        }
        var why = FieldTravel.Unavailable(s, Scene, Point);
        _go.Enabled = why == null;
        _back.Enabled = FieldTravel.Unavailable(s, 0) == null;
        _travelStatus.Text = $"現在地：{FieldMapData.SceneName(s.SceneId)}　｜　" + (FieldTravel.IsPending(s) ? "移動中…ゲームの画面が切り替わるのを待っています。同じフィールドの中では、ガーデン・ロータを経由します。" : why ?? "移動できます。");
    }

    async Task Travel(uint scene, FieldMapMarker? point = null)
    {
        try { await _host.TravelAsync(scene, point); }
        catch (Exception e) { Info(e); }
        RefreshTravel();
    }

    void OpenMap()
    {
        if (_field.SelectedItem is not FieldMapData.Choice choice) return;
        if (_maps.TryGetValue(choice.Scene, out var view) && !view.IsDisposed) { view.Activate(); return; }
        _maps[choice.Scene] = view = new FieldMap3DForm(_host, OpenMarker, choice.Scene);
        view.Show(this);
    }

    async Task OpenMarker(FieldMapMarker marker)
    {
        if (marker.Scene == FieldTravel.PointScene) { await Travel(marker.Scene, marker); return; }
        MessageBox.Show(this, $"{marker.Label}\nゲームの地図でこの地点を選択し、転送を実行してください。", Text);
        await OpenGameMap();
    }

    async Task OpenGameMap()
    {
        try { await GameWindow.OpenMap(); }
        catch (Exception e) { Info(e); }
    }

    void Info(Exception e) => MessageBox.Show(this, e.Message, Text, MessageBoxButtons.OK, MessageBoxIcon.Information);
}
