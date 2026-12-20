using OverFieldOffline.Core;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace OverFieldOffline.UI;

public sealed class CollectedLibraryForm : Form
{
    readonly ServerHost _host;
    readonly TextBox _search=new(){Dock=DockStyle.Top,PlaceholderText="名前・本文・IDで検索"};
    readonly ComboBox _kind=new(){Dock=DockStyle.Top,DropDownStyle=ComboBoxStyle.DropDownList};
    readonly ListBox _list=new(){Dock=DockStyle.Fill,HorizontalScrollbar=true};
    readonly RichTextBox _text=new(){Dock=DockStyle.Fill,ReadOnly=true,BackColor=System.Drawing.Color.White};
    readonly RichTextBox _transcript=new(){Dock=DockStyle.Fill,ReadOnly=true,BackColor=System.Drawing.Color.White};
    readonly Label _status=new(){Dock=DockStyle.Top,Height=72,Padding=new Padding(6)};
    readonly Button _native=new(){Text="ゲーム内の原本を開く",AutoSize=true,Enabled=false};
    readonly System.Windows.Forms.Timer _timer=new(){Interval=250};
    List<CollectedEntry> _acquired=new();
    PlayerSave? _save;
    CollectedEntry? _entry;
    string _where="";
    public CollectedLibraryForm(ServerHost host,uint initial=0)
    {
        _host=host;Text="取得済みの資料・書籍・テープ";Font=new Font("Yu Gothic UI",10);ClientSize=new Size(1120,780);StartPosition=FormStartPosition.CenterParent;
        var split=new SplitContainer{Dock=DockStyle.Fill,FixedPanel=FixedPanel.Panel1};
        Shown+=(_,_)=>split.SplitterDistance=Math.Clamp(ClientSize.Width/3,220,420);
        _kind.Items.AddRange(new object[]{"すべて","資料","書籍","ファイル","テープ","収集品"});_kind.SelectedIndex=0;
        var refresh=new Button{Text="取得状態を読み直す",Dock=DockStyle.Top,AutoSize=true};
        split.Panel1.Controls.Add(_list);split.Panel1.Controls.Add(_search);split.Panel1.Controls.Add(_kind);split.Panel1.Controls.Add(refresh);
        var tabs=new TabControl{Dock=DockStyle.Fill};var body=new TabPage("本文");body.Controls.Add(_text);var sound=new TabPage("テープの字幕");sound.Controls.Add(_transcript);tabs.TabPages.Add(body);tabs.TabPages.Add(sound);
        _status.Height=125;
        var bar=new FlowLayoutPanel{Dock=DockStyle.Bottom,Height=52,AutoSize=true};bar.Controls.Add(_native);
        split.Panel2.Controls.Add(tabs);split.Panel2.Controls.Add(bar);split.Panel2.Controls.Add(_status);Controls.Add(split);
        _search.TextChanged+=(_,_)=>Filter();_kind.SelectedIndexChanged+=(_,_)=>Filter();refresh.Click+=(_,_)=>Reload();_list.SelectedIndexChanged+=(_,_)=>SelectEntry();
        _native.Click+=async(_,_)=>await OpenNative();
        _timer.Tick+=(_,_)=>UpdateNative();
        FormClosed+=(_,_)=>_timer.Dispose();_timer.Start();Reload();
        if(initial!=0){var found=_acquired.Find(e=>e.Id==initial);if(found!=null)_list.SelectedItem=found;}
    }
    internal static PlayerSave? ReadSave(ServerHost host)
    {
        if(host.Store is {} store)return store.Save;
        var path=Path.Combine(AppConfig.DataDir,"save.json");
        return File.Exists(path)?JsonSerializer.Deserialize<PlayerSave>(File.ReadAllText(path)):null;
    }
    void Reload()
    {
        
        try{_save=ReadSave(_host);_acquired=_save==null?new():CollectedLibrary.Acquired(_save);Filter();_status.Text=$"取得済み {_acquired.Count}件。取得状態・報酬・所持品は変更しません。";}
        catch(Exception e){_status.Text="取得状態を読み込めません："+e.Message;}
    }
    void Filter()
    {
        var keys=new[]{"","data","book","file","tape","collectible"};string kind=keys[Math.Max(0,_kind.SelectedIndex)],query=_search.Text.Trim();
        _list.BeginUpdate();_list.Items.Clear();
        foreach(var e in _acquired.Where(e=>(kind.Length==0||e.Kind==kind)&&(query.Length==0||$"{e.Title}\n{e.Text}\n{e.Transcript}\n{e.Id}".Contains(query,StringComparison.OrdinalIgnoreCase))))_list.Items.Add(e);
        _list.EndUpdate();if(_list.Items.Count>0)_list.SelectedIndex=0;else{_entry=null;_status.Text="";_text.Clear();_transcript.Clear();_native.Enabled=false;}
    }
    static string Plain(string text)=>Regex.Replace(text,@"<\/?(?:color|size|b|i|u|sprite|br)[^>]*>","",RegexOptions.IgnoreCase);
    void SelectEntry()
    {
        _entry=_list.SelectedItem as CollectedEntry;if(_entry==null)return;
        _text.Text=Plain(_entry.Text);_transcript.Text=Plain(_entry.Transcript.Length>0?_entry.Transcript:"字幕データはありません。");
        _status.Text=$"{_entry.Title}\n{FieldMapData.KindName(_entry.Kind)}｜ID {_entry.Id}｜{FieldMapData.SceneName(_entry.Scene)}\n取得済みの内容を表示しています。";
        _where=_status.Text;UpdateNative();
    }
    // the player walks between fields while this window is open
    void UpdateNative()
    {
        if(_entry==null)return;
        var play=_host.PlayingSave;var reason=play==null?"ゲーム内で開くには、「オフラインで遊ぶ」からゲームにログインしてください。":CollectionReader.Unavailable(play,_entry.Id);
        _native.Text=_entry.Kind=="tape"?"ゲーム内で再生する":"ゲーム内の原本を開く";_native.Enabled=reason==null;
        _status.Text=_where+"\n"+(reason??"ゲーム内の原本を開けます（フィールドの通常画面で使ってください）。");
    }
    async Task OpenNative()
    {
        if(_entry==null)return;
        try{await _host.OpenCollectionAsync(_entry.Id);GameWindow.BringToFront();}
        catch(Exception e){MessageBox.Show(this,e.Message,Text,MessageBoxButtons.OK,MessageBoxIcon.Information);}
    }
}
