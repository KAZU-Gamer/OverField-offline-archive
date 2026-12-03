using OverFieldOffline.Core;

namespace OverFieldOffline.UI;

/// <summary>Always-on-top checklist shown while recording: "これからやること" -> "完了".</summary>
public sealed class ChecklistForm : Form
{
    readonly CaptureChecklist _list;
    readonly ListView _todo = NewList();
    readonly ListView _done = NewList();
    readonly Label _progress = new() { Dock = DockStyle.Top, Height = 34, Font = new Font("Yu Gothic UI", 11f, FontStyle.Bold), Padding = new Padding(6, 6, 0, 0) };

    static ListView NewList() => new()
    {
        Dock = DockStyle.Fill, View = View.Details, FullRowSelect = true, HeaderStyle = ColumnHeaderStyle.Nonclickable,
        Font = new Font("Yu Gothic UI", 10f), MultiSelect = false,
    };

    public ChecklistForm(CaptureChecklist list)
    {
        _list = list;
        Text = "記録チェックリスト";
        Font = new Font("Yu Gothic UI", 9.5f);
        Size = new Size(640, 840);
        TopMost = true;
        StartPosition = FormStartPosition.Manual;
        var wa = Screen.PrimaryScreen?.WorkingArea ?? new Rectangle(0, 0, 1280, 800);
        Location = new Point(wa.Right - Width - 10, wa.Top + 40);

        _todo.Columns.Add("これからやること", 210);
        _todo.Columns.Add("やり方", 320);
        _done.Columns.Add("完了", 300);
        _done.Columns.Add("時刻", 100);

        var split = new SplitContainer { Dock = DockStyle.Fill, Orientation = Orientation.Horizontal, SplitterDistance = 430 };
        split.Panel1.Controls.Add(_todo);
        split.Panel2.Controls.Add(_done);
        var top = new CheckBox { Text = "常に手前に表示", Checked = true, Dock = DockStyle.Bottom, Height = 26 };
        top.CheckedChanged += (_, _) => TopMost = top.Checked;
        var help = new Label
        {
            Dock = DockStyle.Bottom, Height = 58, ForeColor = Color.DimGray,
            Text = "ゲームで上から順に操作すると自動で「完了」へ移動します。\nできない項目（素材・条件がない）は飛ばして構いません。ダブルクリックで手動移動できます。\n（任意）は他のプレイヤー・有償・イベントが必要なもので、できる範囲で構いません。",
        };
        Controls.Add(split);
        Controls.Add(help);
        Controls.Add(top);
        Controls.Add(_progress);

        _todo.DoubleClick += (_, _) => { if (_todo.SelectedItems.Count > 0) _list.Toggle((string)_todo.SelectedItems[0].Tag!); };
        _done.DoubleClick += (_, _) => { if (_done.SelectedItems.Count > 0) _list.Toggle((string)_done.SelectedItems[0].Tag!); };
        _list.Changed += OnChanged;
        FormClosed += (_, _) => _list.Changed -= OnChanged;
        Render();
    }

    void OnChanged()
    {
        if (IsDisposed) return;
        if (InvokeRequired) { BeginInvoke(Render); return; }
        Render();
    }

    void Render()
    {
        _todo.BeginUpdate(); _done.BeginUpdate();
        _todo.Items.Clear(); _done.Items.Clear();
        // required items first, then optional ones (other players, paid, events), "ゲームを終了する" last
        foreach (var it in _list.Items.OrderBy(i => i.Id == "logout" ? 2 : i.Optional ? 1 : 0))
        {
            var title = (it.Optional ? "（任意）" : "") + it.Title;
            if (it.Done)
                _done.Items.Add(new ListViewItem(new[] { "✓ " + title, it.DoneAt?.ToString("HH:mm:ss") ?? "" }) { Tag = it.Id, ForeColor = Color.ForestGreen });
            else
                _todo.Items.Add(new ListViewItem(new[] { "□ " + title + it.Progress + (it.DoneBefore ? "（前回記録済）" : ""), it.Hint })
                    { Tag = it.Id, ForeColor = it.DoneBefore || it.Optional ? Color.Gray : SystemColors.WindowText });
        }
        _todo.EndUpdate(); _done.EndUpdate();
        var req = _list.Items.Where(i => !i.Optional).ToList();
        int n = req.Count, d = req.Count(i => i.Done);
        int on = _list.Items.Count - n, od = _list.Items.Count(i => i.Optional && i.Done);
        _progress.Text = $"記録の進み具合: {d} / {n}（任意 {od} / {on}）" + (d == n ? "　すべて完了！ゲームを終了して「サーバー停止」を押してください" : "");
    }
}
