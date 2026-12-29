using OverFieldOffline.Core;
using Pb;

namespace OverFieldOffline.UI;

/// <summary>同行キャラの服装・髪型: 初期 or ユーザー設定, with the item and dye number of every part (CompanionLook).</summary>
public sealed class CompanionOutfitForm : Form
{
    sealed record Item(uint Id, string Name) { public override string ToString() => Name; }
    sealed record Dye(uint Index, List<PosColor> Colors) { public override string ToString() => $"染色 {Index + 1}{(Colors.Count == 0 ? "（元の色）" : "")}"; }
    sealed class Line { public required CompanionLook.Part Part; public required ComboBox Item, Dye; public required Panel Colors; }

    readonly ServerHost _host;
    readonly List<Line> _lines = new();
    readonly RadioButton _initial = new() { Text = "初期の服装", AutoSize = true }, _user = new() { Text = "ユーザー設定", AutoSize = true };
    readonly Button _reload = new() { Text = "ゲームの今の服装を読み込む", AutoSize = true };
    readonly CheckBox _hideOrn = new() { Text = "髪飾りを隠す", AutoSize = true }, _hideBraid = new() { Text = "編み込みを隠す", AutoSize = true };
    readonly Label _state = new() { AutoSize = true, ForeColor = Color.DimGray, Margin = new Padding(3, 6, 3, 6) };
    readonly TableLayoutPanel _table = new() { AutoSize = true, ColumnCount = 4 };
    readonly System.Windows.Forms.Timer _timer = new() { Interval = 1000 };
    uint _char;
    bool _filling;
    string _shown = "";

    public CompanionOutfitForm(ServerHost host, uint charId)
    {
        _host = host; _char = charId;
        Font = new Font("Yu Gothic UI", 10);
        AutoSize = true; AutoSizeMode = AutoSizeMode.GrowAndShrink;
        FormBorderStyle = FormBorderStyle.FixedSingle; MaximizeBox = false;
        StartPosition = FormStartPosition.CenterParent;
        Padding = new Padding(8);

        foreach (var part in CompanionLook.Parts)
        {
            var item = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 240, MaxDropDownItems = 20 };
            var dye = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 200 };
            var colors = new Panel { Width = 110, Height = 22, Margin = new Padding(6, 5, 3, 3) };
            var line = new Line { Part = part, Item = item, Dye = dye, Colors = colors };
            // another item starts with its first dye scheme
            item.SelectedIndexChanged += (_, _) => { if (!_filling && item.SelectedItem is Item i) Do(s => CompanionLook.Wear(s, _char, part.Key, i.Id, 0)); };
            dye.SelectedIndexChanged += (_, _) => { if (!_filling && item.SelectedItem is Item i && dye.SelectedItem is Dye d) Do(s => CompanionLook.Wear(s, _char, part.Key, i.Id, d.Index)); };
            colors.Paint += (_, e) =>
            {
                if (dye.SelectedItem is not Dye d) return;
                int x = 0;
                foreach (var c in d.Colors)
                {
                    using var b = new SolidBrush(Color.FromArgb((int)Math.Min(c.Red, 255), (int)Math.Min(c.Green, 255), (int)Math.Min(c.Blue, 255)));
                    int w = colors.Height - 4; e.Graphics.FillRectangle(b, x, 1, w, w); e.Graphics.DrawRectangle(Pens.Gray, x, 1, w, w); x += w + 4;
                }
            };
            int row = _lines.Count;
            _table.Controls.Add(new Label { Text = part.Name, AutoSize = true, Anchor = AnchorStyles.Left }, 0, row);
            _table.Controls.Add(item, 1, row); _table.Controls.Add(dye, 2, row); _table.Controls.Add(colors, 3, row);
            _lines.Add(line);
        }
        _initial.CheckedChanged += (_, _) => { if (!_filling) Do(s => CompanionLook.SetDefault(s, _char, _initial.Checked)); };
        _reload.Click += (_, _) => Do(s => CompanionLook.Reload(s, _char));
        void Hide(object? o, EventArgs e) { if (!_filling) Do(s => CompanionLook.Hide(s, _char, _hideOrn.Checked, _hideBraid.Checked)); }
        _hideOrn.CheckedChanged += Hide; _hideBraid.CheckedChanged += Hide;

        static FlowLayoutPanel Row(params Control[] c) { var p = new FlowLayoutPanel { AutoSize = true, WrapContents = false, Margin = new Padding(0) }; p.Controls.AddRange(c); return p; }
        var all = new FlowLayoutPanel { AutoSize = true, FlowDirection = FlowDirection.TopDown, WrapContents = false };
        all.Controls.AddRange(new Control[]
        {
            Row(_initial, _user, _reload), _state, _table, Row(_hideOrn, _hideBraid),
            new Label { AutoSize = true, ForeColor = Color.DimGray, Margin = new Padding(3, 6, 3, 3), Text =
                "選べるのは、持っていて、このキャラクターが着られる物です。染色番号は、ゲームで開放した染色プランです。\n変更は、出ている同行キャラにすぐ反映します。ゲーム内の服装とセーブは変わりません。" },
        });
        Controls.Add(all);
        _timer.Tick += (_, _) => Fill();
        FormClosed += (_, _) => _timer.Dispose();
        _timer.Start();
        Fill();
    }

    public void Choose(uint charId) { if (_char != charId) { _char = charId; Fill(); } }

    void Do(Action<PlayerSave> change)
    {
        if (_host.PlayingSave == null || _host.Gate?.Companions is not { } c) return;
        try { c.Dress(_char, change); }
        catch (InvalidOperationException e) { MessageBox.Show(this, e.Message, Text, MessageBoxButtons.OK, MessageBoxIcon.Information); _shown = ""; }
        Fill();
    }

    /// <summary>Show the look; built again only when something changed, also in the game (new outfits, dyes, the worn clothes).</summary>
    void Fill()
    {
        var s = _host.PlayingSave;
        if (s == null || s.Characters.All(c => c.Id != _char)) { _shown = ""; _table.Enabled = _initial.Enabled = _user.Enabled = _reload.Enabled = _hideOrn.Enabled = _hideBraid.Enabled = false; return; }
        if (_lines.Any(l => l.Item.DroppedDown || l.Dye.DroppedDown)) return;
        bool initial, edited; OutfitPreset p; var rows = new List<(uint Id, uint Dye, List<Item> Items, List<Dye> Dyes)>();
        lock (s)
        {
            initial = CompanionLook.IsDefault(s, _char); edited = CompanionLook.IsEdited(s, _char); p = CompanionLook.Current(s, _char);
            foreach (var l in _lines)
            {
                var (id, dye) = l.Part.Get(p);
                var items = CompanionLook.Items(s, _char, l.Part).Select(i => new Item(i, GameData.ItemName((int)i))).ToList();
                if (!l.Part.Required || id == 0) items.Insert(0, new(0, "（なし）"));
                if (items.All(i => i.Id != id)) items.Add(new(id, GameData.ItemName((int)id)));
                var dyes = id == 0 ? new() : initial ? new List<Dye> { new(0, new()) } : CompanionLook.Dyes(s, id).Select(d => new Dye(d.Index, d.Colors)).ToList();
                rows.Add((id, dye, items, dyes));
            }
        }
        var now = $"{_char}|{initial}|{edited}|{p}|" + string.Join("|", rows.Select(r => $"{r.Items.Count},{string.Join(",", r.Dyes.Select(d => d.Index + ":" + string.Join("/", d.Colors)))}"));
        if (now == _shown) return;
        _shown = now; _filling = true;
        try
        {
            Text = $"{GameData.ItemName((int)_char)} の服装・髪型（同行キャラ）";
            _initial.Enabled = _user.Enabled = _reload.Enabled = true;
            _initial.Checked = initial; _user.Checked = !initial;
            _table.Enabled = _hideOrn.Enabled = _hideBraid.Enabled = !initial;
            _hideOrn.Checked = p.OutfitHideInfo?.HideOrn == true; _hideBraid.Checked = p.OutfitHideInfo?.HideBraid == true;
            _state.Text = initial ? "このキャラクターの初期の服装です（染色なし）。" : edited ? "ツールで選んだ服装です。" : "ゲームで今着ている服装です。何か変えると、ツールで選んだ服装になります。";
            for (int k = 0; k < _lines.Count; k++)
            {
                var (l, r) = (_lines[k], rows[k]);
                l.Item.BeginUpdate(); l.Item.Items.Clear(); l.Item.Items.AddRange(r.Items.ToArray()); l.Item.SelectedItem = r.Items.First(i => i.Id == r.Id); l.Item.EndUpdate();
                l.Dye.Items.Clear(); l.Dye.Items.AddRange(r.Dyes.ToArray()); l.Dye.SelectedItem = r.Dyes.FirstOrDefault(d => d.Index == r.Dye) ?? r.Dyes.FirstOrDefault();
                l.Dye.Enabled = r.Dyes.Count > 0; l.Colors.Invalidate();
            }
        }
        finally { _filling = false; }
    }
}
