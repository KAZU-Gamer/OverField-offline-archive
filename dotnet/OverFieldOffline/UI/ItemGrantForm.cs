using OverFieldOffline.Core;
using Pb;

namespace OverFieldOffline.UI;

/// <summary>
/// 品を選んで付与する画面（2026-12-06 調査報告 §8 の設計案、ユーザー指定 2026-12-07）。
/// 種類ごとのタブ（各タブに名前・ID の検索、品質・所持のフィルター。タブを切り替えても検索語・選択は残る）、
/// 選んだ品と数量の一覧（全タブ共通・数量は行ごとに変更可）、選んだ品の詳細（種類・品質・所持数・付与後）、
/// 「確認」で一覧を示し、了承で既存の付与処理（Handlers.GrantFromTool）へ渡す。
/// アイコン画像はゲームのアセットとの対応付けがないため出さない。
/// </summary>
public sealed class ItemGrantForm : Form
{
    sealed record Entry(uint Id, string Name, EBagItemTag Tag, int Quality);

    static readonly (string Title, EBagItemTag[]? Tags)[] Sheets =
    {
        ("すべて", null),
        ("キャラクター", new[] { EBagItemTag.Card }),
        ("衣装・外観", new[] { EBagItemTag.Fashion, EBagItemTag.Head, EBagItemTag.Umbrella, EBagItemTag.Badge, EBagItemTag.CharacterBadge, EBagItemTag.WallPaper,
            EBagItemTag.Expression, EBagItemTag.PhoneCase, EBagItemTag.Pendant, EBagItemTag.AvatarFrame, EBagItemTag.Vehicle }),
        ("武器・防具・モジュール", new[] { EBagItemTag.Weapon, EBagItemTag.Armor, EBagItemTag.ShowWeapon, EBagItemTag.ShowArmor, EBagItemTag.Inscription,
            EBagItemTag.StrengthStone, EBagItemTag.SpellCard }),
        ("家具・装飾", new[] { EBagItemTag.Furniture, EBagItemTag.Poster, EBagItemTag.Collection }),
        ("素材・採取物", new[] { EBagItemTag.Material, EBagItemTag.Fish, EBagItemTag.Fragment, EBagItemTag.PetMmaterials }),
        ("消耗品・道具", new[] { EBagItemTag.Food, EBagItemTag.Item, EBagItemTag.Recipe, EBagItemTag.Baitbox, EBagItemTag.ExpBook, EBagItemTag.Agentia,
            EBagItemTag.Vitality, EBagItemTag.Energy, EBagItemTag.DyeStuff, EBagItemTag.Gift, EBagItemTag.IntimacyGift, EBagItemTag.TreasureMap,
            EBagItemTag.TreasureMapFrag, EBagItemTag.Catcher }),
        ("通貨・募集券・チケット", new[] { EBagItemTag.Currency, EBagItemTag.MoonCard, EBagItemTag.MoonStone, EBagItemTag.MonthlyCard,
            EBagItemTag.BattlePassCard, EBagItemTag.MonthlyGiftCard, EBagItemTag.BattlePassGiftCard }),
        ("その他", Array.Empty<EBagItemTag>()),
    };
    static readonly HashSet<EBagItemTag> Sorted = Sheets.Where(s => s.Tags is { Length: > 0 }).SelectMany(s => s.Tags!).ToHashSet();

    static readonly Dictionary<EBagItemTag, string> TagNames = new()
    {
        [EBagItemTag.Card] = "キャラ", [EBagItemTag.Fashion] = "衣装", [EBagItemTag.Head] = "アイコン", [EBagItemTag.Umbrella] = "傘", [EBagItemTag.Badge] = "バッジ",
        [EBagItemTag.CharacterBadge] = "キャラバッジ", [EBagItemTag.WallPaper] = "壁紙", [EBagItemTag.Expression] = "表情", [EBagItemTag.PhoneCase] = "スマホケース",
        [EBagItemTag.Pendant] = "ペンダント", [EBagItemTag.AvatarFrame] = "アイコン枠", [EBagItemTag.Vehicle] = "乗り物", [EBagItemTag.Weapon] = "武器",
        [EBagItemTag.Armor] = "モジュール", [EBagItemTag.Inscription] = "刻印", [EBagItemTag.StrengthStone] = "強化石", [EBagItemTag.SpellCard] = "スキルカード",
        [EBagItemTag.Furniture] = "家具", [EBagItemTag.Poster] = "ポスター", [EBagItemTag.Collection] = "収集品", [EBagItemTag.Material] = "素材", [EBagItemTag.Fish] = "魚",
        [EBagItemTag.Fragment] = "かけら", [EBagItemTag.Food] = "料理", [EBagItemTag.Item] = "道具", [EBagItemTag.Recipe] = "レシピ", [EBagItemTag.Baitbox] = "餌箱",
        [EBagItemTag.ExpBook] = "経験値", [EBagItemTag.Agentia] = "薬剤", [EBagItemTag.Vitality] = "スタミナ", [EBagItemTag.Energy] = "エネルギー",
        [EBagItemTag.DyeStuff] = "染色剤", [EBagItemTag.Gift] = "ギフト", [EBagItemTag.Currency] = "通貨", [EBagItemTag.MoonCard] = "募集券",
    };

    readonly Func<PlayerSave?> _save;
    readonly Action<List<(uint Id, long Num)>> _grant;
    readonly List<Entry> _all;
    readonly Dictionary<uint, long> _picked = new();
    readonly DataGridView _sel = new()
    {
        Dock = DockStyle.Fill, AllowUserToAddRows = false, AllowUserToDeleteRows = false, RowHeadersVisible = false,
        SelectionMode = DataGridViewSelectionMode.FullRowSelect, AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill,
    };
    readonly Label _detail = new() { Dock = DockStyle.Top, Height = 96, Padding = new Padding(4), BorderStyle = BorderStyle.FixedSingle };
    readonly NumericUpDown _num = new() { Minimum = 1, Maximum = 999999, Value = 1, Width = 90 };
    readonly List<ListView> _lists = new();
    bool _sync;

    public ItemGrantForm(Func<PlayerSave?> save, Action<List<(uint Id, long Num)>> grant)
    {
        _save = save; _grant = grant;
        Text = "アイテムを探して付与";
        Font = new Font("Yu Gothic UI", 9.5f);
        Size = new Size(1180, 760);
        StartPosition = FormStartPosition.CenterParent;
        _all = BuildEntries();

        var tabs = new TabControl { Dock = DockStyle.Fill };
        foreach (var (title, tags) in Sheets) tabs.TabPages.Add(BuildSheet(title, tags));

        _sel.Columns.Add(new DataGridViewTextBoxColumn { Name = "name", HeaderText = "品名", ReadOnly = true, FillWeight = 50 });
        _sel.Columns.Add(new DataGridViewTextBoxColumn { Name = "id", HeaderText = "ID", ReadOnly = true, FillWeight = 20 });
        _sel.Columns.Add(new DataGridViewTextBoxColumn { Name = "num", HeaderText = "数量", FillWeight = 15 });
        _sel.Columns.Add(new DataGridViewTextBoxColumn { Name = "after", HeaderText = "付与後", ReadOnly = true, FillWeight = 15 });
        _sel.CellEndEdit += (_, e) =>
        {
            var row = _sel.Rows[e.RowIndex];
            var id = (uint)row.Tag!;
            _picked[id] = long.TryParse(row.Cells["num"].Value?.ToString(), out var n) && n > 0 ? Math.Min(n, 999999) : 1;
            RefreshSelection();
        };
        _sel.SelectionChanged += (_, _) => { if (_sel.CurrentRow?.Tag is uint id) ShowDetail(id); };

        var remove = new Button { Text = "選択から外す", AutoSize = true };
        remove.Click += (_, _) => { if (_sel.CurrentRow?.Tag is uint id) Unpick(id); };
        var clear = new Button { Text = "すべて外す", AutoSize = true };
        clear.Click += (_, _) => { foreach (var id in _picked.Keys.ToList()) Unpick(id); };
        var confirm = new Button { Text = "確認して付与…", AutoSize = true, Font = new Font(Font, FontStyle.Bold) };
        confirm.Click += (_, _) => Confirm();

        var right = new Panel { Dock = DockStyle.Right, Width = 430, Padding = new Padding(6, 0, 0, 0) };
        var selBox = new GroupBox { Text = "選んだ品（全タブ共通。数量は行ごとに変更可）", Dock = DockStyle.Fill };
        selBox.Controls.Add(_sel);
        var btns = new FlowLayoutPanel { Dock = DockStyle.Bottom, AutoSize = true };
        btns.Controls.AddRange(new Control[] { remove, clear, confirm });
        right.Controls.Add(selBox);
        right.Controls.Add(btns);
        right.Controls.Add(_detail);

        var top = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true };
        top.Controls.Add(new Label { Text = "チェックしたときの数量", AutoSize = true, Margin = new Padding(3, 7, 3, 3) });
        top.Controls.Add(_num);
        top.Controls.Add(new Label
        {
            Text = "品をチェックすると右の一覧に入ります。「確認して付与…」で一覧を確認してから付与します。",
            AutoSize = true, ForeColor = Color.DimGray, Margin = new Padding(12, 7, 3, 3),
        });

        Controls.Add(tabs);
        Controls.Add(right);
        Controls.Add(top);
        ShowDetail(null);
    }

    static List<Entry> BuildEntries()
    {
        // characters: only the ones the game hands out (the item table lists all 36, 7 of them not in the game; 2.32)
        var ids = GameData.Items.Keys.Where(i => !GameData.Characters.ContainsKey(i) || GameData.ReleasedCharacter(i)).Select(i => (uint)i).ToHashSet();
        foreach (var c in GameData.ReleasedCharacters.Value) ids.Add((uint)c);
        return ids.Select(id =>
        {
            var tag = GameData.Characters.ContainsKey((int)id) && !GameData.Items.ContainsKey((int)id) ? EBagItemTag.Card : (EBagItemTag)GameData.Tag((int)id);
            return new Entry(id, GameData.ItemName((int)id), tag, GameData.Quality((int)id));
        }).OrderBy(e => e.Name == e.Id.ToString() ? 1 : 0).ThenBy(e => e.Name, StringComparer.Ordinal).ThenBy(e => e.Id).ToList();
    }

    TabPage BuildSheet(string title, EBagItemTag[]? tags)
    {
        var page = new TabPage(title);
        var items = tags == null ? _all : tags.Length == 0 ? _all.Where(e => !Sorted.Contains(e.Tag)).ToList() : _all.Where(e => tags.Contains(e.Tag)).ToList();
        var search = new TextBox { Width = 240, PlaceholderText = "品名・ID で検索" };
        var quality = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 110 };
        quality.Items.Add("品質：すべて");
        foreach (var q in items.Select(e => e.Quality).Distinct().Order()) quality.Items.Add($"品質 {q}");
        quality.SelectedIndex = 0;
        var owned = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 110 };
        owned.Items.AddRange(new object[] { "所持：すべて", "所持している", "所持していない" });
        owned.SelectedIndex = 0;
        var count = new Label { AutoSize = true, ForeColor = Color.DimGray, Margin = new Padding(12, 7, 3, 3) };
        var list = new ListView { Dock = DockStyle.Fill, View = View.Details, CheckBoxes = true, FullRowSelect = true, MultiSelect = false, HideSelection = false };
        list.Columns.Add("品名", 300); list.Columns.Add("ID", 100); list.Columns.Add("種類", 110); list.Columns.Add("品質", 50); list.Columns.Add("所持数", 80);
        _lists.Add(list);

        void Fill()
        {
            var sv = _save();
            var text = search.Text.Trim();
            var q = quality.SelectedIndex <= 0 ? (int?)null : int.Parse(((string)quality.SelectedItem!)[3..]);
            var rows = items.Where(e => (text.Length == 0 || e.Name.Contains(text, StringComparison.OrdinalIgnoreCase) || e.Id.ToString().Contains(text))
                && (q == null || e.Quality == q)
                && (owned.SelectedIndex == 0 || (Owned(sv, e.Id) > 0) == (owned.SelectedIndex == 1))).Take(3000).ToList();
            _sync = true;
            list.BeginUpdate();
            list.Items.Clear();
            foreach (var e in rows)
            {
                var it = new ListViewItem(new[] { e.Name, e.Id.ToString(), TagNames.GetValueOrDefault(e.Tag, e.Tag.ToString()), e.Quality.ToString(), Owned(sv, e.Id).ToString() })
                    { Tag = e.Id, Checked = _picked.ContainsKey(e.Id) };
                list.Items.Add(it);
            }
            list.EndUpdate();
            _sync = false;
            count.Text = $"{rows.Count} 件" + (rows.Count == 3000 ? "（先頭 3000 件。検索で絞り込んでください）" : "");
        }
        search.TextChanged += (_, _) => Fill();
        quality.SelectedIndexChanged += (_, _) => Fill();
        owned.SelectedIndexChanged += (_, _) => Fill();
        list.ItemChecked += (_, e) =>
        {
            // the ListView also raises ItemChecked for every row when its window is created (3000 rows, all
            // unchecked): only a real change of the selection counts. Each of those used to reload the save and re-check
            // every list, which froze the window on opening (不具合 2026-12-08)
            if (_sync || e.Item.Tag is not uint id || e.Item.Checked == _picked.ContainsKey(id)) return;
            if (e.Item.Checked) Pick(id, (long)_num.Value); else Unpick(id);
        };
        list.SelectedIndexChanged += (_, _) => { if (list.SelectedItems.Count > 0 && list.SelectedItems[0].Tag is uint id) ShowDetail(id); };
        page.Enter += (_, _) => { if (list.Items.Count == 0 && items.Count > 0) Fill(); else RecheckList(list); };

        var bar = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true };
        bar.Controls.AddRange(new Control[] { search, quality, owned, count });
        page.Controls.Add(list);
        page.Controls.Add(bar);
        if (tags == null) Fill();
        return page;
    }

    /// <summary>What the account has: stacked items, characters, weapons / modules (instances), outfits.</summary>
    static long Owned(PlayerSave? s, uint id)
    {
        if (s == null) return 0;
        if (s.Items.TryGetValue(id, out var n) && n > 0) return n;
        if (s.Characters.Any(c => c.Id == id)) return 1;
        var w = s.Weapons.Count(x => x.WeaponId == id);
        if (w > 0) return w;
        var a = s.Armors.Count(x => x.ArmorId == id);
        if (a > 0) return a;
        return s.Outfits.Contains(id) ? 1 : 0;
    }

    void Pick(uint id, long n) { _picked[id] = n; RefreshSelection(); ShowDetail(id); }

    void Unpick(uint id)
    {
        _picked.Remove(id);
        RefreshSelection();
        // the lists are re-checked after the current ListView notification: changing the items inside ItemChecked
        // (unchecking a row) gave null items in the enumeration and a NullReferenceException (不具合 2026-12-07)
        if (!IsHandleCreated) { foreach (var l in _lists) RecheckList(l); return; }
        if (_recheckQueued) return; // one re-check for several unpicks (すべて外す)
        _recheckQueued = true;
        BeginInvoke(() => { _recheckQueued = false; foreach (var l in _lists) RecheckList(l); });
    }
    bool _recheckQueued;

    void RecheckList(ListView l)
    {
        if (l.IsDisposed) return;
        _sync = true;
        l.BeginUpdate();
        try
        {
            for (int i = 0; i < l.Items.Count; i++)
            {
                var it = l.Items[i];
                if (it?.Tag is uint id && it.Checked != _picked.ContainsKey(id)) it.Checked = _picked.ContainsKey(id);
            }
        }
        finally { l.EndUpdate(); _sync = false; }
    }

    void RefreshSelection()
    {
        var sv = _save();
        _sel.Rows.Clear();
        foreach (var (id, n) in _picked)
        {
            var i = _sel.Rows.Add(GameData.ItemName((int)id), id, n, Owned(sv, id) + n);
            _sel.Rows[i].Tag = id;
        }
    }

    void ShowDetail(uint? id)
    {
        if (id is not { } x) { _detail.Text = "品を選ぶと、ここに詳細が出ます。"; return; }
        var e = _all.FirstOrDefault(a => a.Id == x);
        var have = Owned(_save(), x);
        var add = _picked.GetValueOrDefault(x);
        _detail.Text = $"{GameData.ItemName((int)x)}（ID {x}）\n種類：{(e == null ? "-" : TagNames.GetValueOrDefault(e.Tag, e.Tag.ToString()))}　品質：{e?.Quality}\n"
            + $"所持数：{have}" + (add > 0 ? $"　→　付与後：{have + add}（+{add}）" : "");
    }

    void Confirm()
    {
        if (_picked.Count == 0) { MessageBox.Show(this, "品が選ばれていません。", Text); return; }
        var lines = _picked.Select(p => $"・{GameData.ItemName((int)p.Key)}（{p.Key}）× {p.Value}").ToList();
        var msg = "次の品を付与します。よろしいですか？\n\n" + string.Join("\n", lines.Take(40)) + (lines.Count > 40 ? $"\n…ほか {lines.Count - 40} 件" : "");
        if (MessageBox.Show(this, msg, "付与の確認", MessageBoxButtons.OKCancel, MessageBoxIcon.Question) != DialogResult.OK) return;
        _grant(_picked.Select(p => (p.Key, p.Value)).ToList());
        foreach (var id in _picked.Keys.ToList()) Unpick(id);
        foreach (var l in _lists)
        {
            var sv = _save();
            for (int i = 0; i < l.Items.Count; i++) if (l.Items[i] is { Tag: uint id } it) it.SubItems[4].Text = Owned(sv, id).ToString();
        }
    }
}
