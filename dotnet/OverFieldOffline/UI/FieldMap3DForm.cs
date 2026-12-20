using OverFieldOffline.Core;
using System.Windows.Forms.Integration;
using System.Windows.Media.Media3D;
using W=System.Windows;
using M=System.Windows.Media;
using WI=System.Windows.Input;
using WC=System.Windows.Controls;

namespace OverFieldOffline.UI;

/// <summary>External 3D map. Installed game assets and UI are never modified.</summary>
public sealed class FieldMap3DForm : Form,IMessageFilter
{
    readonly ServerHost _host;
    readonly Func<FieldMapMarker,Task>? _travel;
    readonly FieldMapData _data;
    readonly List<int> _heightBands=new();
    readonly PlayerSave? _offlineSave;
    readonly WC.Viewport3D _viewport=new();
    readonly PerspectiveCamera _camera=new() { FieldOfView=48,NearPlaneDistance=0.5,FarPlaneDistance=10000 };
    readonly Overlay _overlay=new();
    readonly Label _status=new() { Dock=DockStyle.Top,Height=48,Padding=new Padding(8),ForeColor=Color.FromArgb(30,41,59),BackColor=Color.FromArgb(214,223,233) };
    readonly Label _selection=new() { AutoSize=true,MaximumSize=new Size(228,0),Margin=new Padding(6,14,6,6) };
    readonly Button _move=new() { Text="ゲーム内マップで転送",AutoSize=true,Enabled=false };
    readonly Button _read=new(){Text="取得済みの内容を見る",AutoSize=true,Enabled=false};
    readonly CheckBox _follow=new() { Text="現在位置を追う",AutoSize=true };
    readonly CheckBox _hideDone=new() { Text="取得・解放済みを隠す",AutoSize=true };
    readonly ComboBox _height=new() { DropDownStyle=ComboBoxStyle.DropDownList,Width=215 };
    readonly CheckBox _labels=new() {Text="地図に記号・番号を表示",Checked=true,AutoSize=true};
    readonly ListBox _objects=new() {Width=280,Height=170,HorizontalScrollbar=true};
    FieldMapMarker? _hover;
    readonly Dictionary<string,CheckBox> _filters=new();
    readonly System.Windows.Forms.Timer _timer=new() { Interval=250 };
    readonly List<(FieldMapMarker Marker,W.Point Position,bool Done)> _screen=new();
    readonly HashSet<string> _done=new();
    readonly List<Point3D> _trail=new();
    readonly Model3DGroup _terrain=new();
    readonly List<(GeometryModel3D Model,int Band)> _bands=new();
    Point3D _target=new(0,435,0);
    double _yaw=35,_pitch=32,_distance=1650;
    Point3D? _player;
    double _playerYaw;
    W.Point _lastMouse,_pressPoint;
    bool _dragging;
    FieldMapMarker? _selected;
    public FieldMap3DForm(ServerHost host,Func<FieldMapMarker,Task>? travel=null,uint scene=4)
    {
        _host=host;_travel=travel;if(scene==FieldTravel.PointScene)_move.Text="この地点へ移動";_data=FieldMapData.ForScene(scene);try{_offlineSave=CollectedLibraryForm.ReadSave(host);}catch{}Text=_data.Name+" 立体地図";Font=new Font("Yu Gothic UI",10);
        ClientSize=new Size(1300,900);MinimumSize=new Size(850,560);StartPosition=FormStartPosition.CenterParent;
        var left=new FlowLayoutPanel { Dock=DockStyle.Left,Width=335,FlowDirection=FlowDirection.TopDown,WrapContents=false,AutoScroll=true,Padding=new Padding(10),BackColor=Color.FromArgb(242,245,249) };
        left.Controls.Add(new Label {Text=_data.Name,Font=new Font(Font,FontStyle.Bold),AutoSize=true});
        left.Controls.Add(new Label {Text="W A S D：前後左右へ移動\nE／Q：上昇／下降\nShift：速く移動\n左ドラッグ：平行移動\n右ドラッグ／Shift＋左：回転\n（移動中はその場で向きを変える）\nホイール：ズーム\n点をクリック：詳細\n点をダブルクリック：その場所へ",AutoSize=true,MaximumSize=new Size(280,0),Margin=new Padding(6,10,6,12)});
        var reset=new Button {Text="全体を表示",AutoSize=true};reset.Click+=(_,_)=>{_follow.Checked=false;_height.SelectedIndex=0;FitAll();};left.Controls.Add(reset);
        var center=new Button {Text="現在位置へ",AutoSize=true};center.Click+=(_,_)=>{if(_player is {} p){_target=ToView(p);_distance=170;UpdateCamera();}};left.Controls.Add(center);left.Controls.Add(_follow);
        _height.Items.AddRange(new object[]{"すべての高さ","現在高度の前後50"});for(int y=(int)Math.Floor(_data.MinY/50)*50;y<_data.MaxY;y+=50){_heightBands.Add(y);_height.Items.Add($"高度 {y} ～ {y+50}");}_height.SelectedIndex=0;left.Controls.Add(_height);
        left.Controls.Add(new Label {Text="表示するもの",AutoSize=true,Margin=new Padding(6,14,6,4)});
        var filterPanel=new FlowLayoutPanel {AutoSize=true,AutoSizeMode=AutoSizeMode.GrowAndShrink,FlowDirection=FlowDirection.TopDown,WrapContents=false,MaximumSize=new Size(280,0)};left.Controls.Add(filterPanel);
        foreach(var k in new[]{"portal","landmark","spawn","chest","crystal","gather","file","tape","book","collectible","data","dungeon"})
        {
            int n=_data.Markers.Count(m=>m.Kind==k);if(n==0)continue;
            var check=new CheckBox {Text=$"{FieldMapData.Symbol(k)} {FieldMapData.KindName(k)}（{n}）",ForeColor=System.Drawing.Color.FromArgb(ColorFor(k).R,ColorFor(k).G,ColorFor(k).B),AutoSize=true,Margin=new Padding(2),Checked=k is "portal" or "landmark" or "spawn"};_filters[k]=check;
            check.CheckedChanged+=(_,_)=>{UpdateObjects();_overlay.InvalidateVisual();};filterPanel.Controls.Add(check);
        }
        left.Controls.Add(_hideDone);left.Controls.Add(_labels);
        left.Controls.Add(new Label {Text="表示物一覧：選択するとその場所へ注目",AutoSize=true,MaximumSize=new Size(225,0)});left.Controls.Add(_objects);
        _objects.SelectedIndexChanged+=(_,_)=>{if(_objects.SelectedItem is FieldMapMarker m && !_picking){_selected=m;GoTo(m,170);UpdateSelection();}};
        _labels.CheckedChanged+=(_,_)=>_overlay.InvalidateVisual();
        left.Controls.Add(_selection);left.Controls.Add(_move);left.Controls.Add(_read);
        _read.Click+=(_,_)=>{if(_selected is {} entry)new CollectedLibraryForm(_host,entry.Id).Show(this);};
        left.Controls.Add(new Label {Text="色付きの記号：未取得・未解放\n✓ 灰色の記号：取得・解放済み\n一覧と地図は同じ記号・番号です。\n100地点超では重なり防止のため番号を省略。\nマウスを重ねると名前を表示。\n赤い矢印：現在位置\n地形の色：低い所は青緑、高い所は茶色\n地形はゲーム内の衝突面から作成。\n"+(scene==FieldTravel.PointScene?"開始地点と、解放済みのワープストップ・ランドマーク・異変フィールドは、選んで「この地点へ移動」で移動できます。":"解放済み地点はゲーム内の地図で選択して転送します。異変は入口で入場します。"),AutoSize=true,MaximumSize=new Size(225,0),Margin=new Padding(6,15,6,6)});
        _height.SelectedIndexChanged+=(_,_)=>{UpdateHeight();_overlay.InvalidateVisual();};_hideDone.CheckedChanged+=(_,_)=>{UpdateObjects();_overlay.InvalidateVisual();};
        var grid=new WC.Grid {Background=new M.SolidColorBrush(M.Color.FromRgb(228,234,241)),ClipToBounds=true};
        _viewport.Camera=_camera;_viewport.IsHitTestVisible=false;grid.Children.Add(_viewport);grid.Children.Add(_overlay);
        _overlay.Render=DrawOverlay;_overlay.IsHitTestVisible=false;
        grid.MouseDown+=(_,e)=>{if(e.ChangedButton is not (WI.MouseButton.Left or WI.MouseButton.Right))return;_lastMouse=_pressPoint=e.GetPosition(grid);if(e.ChangedButton==WI.MouseButton.Left && e.ClickCount==2 && _selected is {} hit && _screen.Any(x=>x.Marker==hit && (x.Position-_pressPoint).Length<=12)){GoTo(hit,60);return;}_dragging=true;grid.CaptureMouse();};
        grid.MouseMove+=(_,e)=>
        {
            var p=e.GetPosition(grid);if(!_dragging){_hover=_screen.Where(x=>(x.Position-p).Length<=12).OrderBy(x=>(x.Position-p).Length).Select(x=>x.Marker).FirstOrDefault();_overlay.InvalidateVisual();return;}double dx=p.X-_lastMouse.X,dy=p.Y-_lastMouse.Y;_lastMouse=p;
            if(e.RightButton!=WI.MouseButtonState.Pressed && (WI.Keyboard.Modifiers&WI.ModifierKeys.Shift)==0){_follow.Checked=false;Axes(out var right,out var up,out var unusedForward);_target+=(-right*dx+up*dy)*(2*_distance*Math.Tan(_camera.FieldOfView*Math.PI/360)/Math.Max(1,_overlay.ActualWidth));}
            else
            {
                var eye=_camera.Position;_yaw-=dx*.35;_pitch=Math.Clamp(_pitch-dy*.25,-80,85);
                if(_keys.Count>0)_target=eye-Offset(); // while flying: look around from where one is, not around the target
            }
            UpdateCamera();
        };
        grid.MouseUp+=(_,e)=>{if(e.ChangedButton is not (WI.MouseButton.Left or WI.MouseButton.Right))return;if(!_dragging)return;_dragging=false;grid.ReleaseMouseCapture();var p=e.GetPosition(grid);if(e.ChangedButton==WI.MouseButton.Left && (p-_pressPoint).Length<5)SelectAt(p);};
        grid.MouseWheel+=(_,e)=>{_distance=Math.Clamp(_distance*Math.Pow(.85,e.Delta/120.0),15,4000);UpdateCamera();};
        grid.SizeChanged+=(_,_)=>_overlay.InvalidateVisual();
        var hostControl=new ElementHost {Dock=DockStyle.Fill,Child=grid};var area=new Panel {Dock=DockStyle.Fill};area.Controls.Add(hostControl);area.Controls.Add(_status);Controls.Add(area);Controls.Add(left);
        _move.Click+=async(_,_)=>{if(_selected is not {} m || _travel==null)return;try{await _travel(m);}catch(Exception ex){MessageBox.Show(this,ex.Message,Text,MessageBoxButtons.OK,MessageBoxIcon.Warning);}};
        Shown+=async(_,_)=>await LoadTerrain();_timer.Tick+=(_,_)=>RefreshPlayer();FormClosed+=(_,_)=>{_timer.Dispose();StopFlying();hostControl.Dispose();};_timer.Start();UpdateObjects();FitAll();
    }
    string _terrainNote="";
    async Task LoadTerrain()
    {
        try
        {
            _terrainNote="ゲームのデータから地形を読み取っています…\n";RefreshPlayer();
            var models=await Task.Run(()=>
            {
                var v=TerrainReader.Read(_data.Scene);var points=new Dictionary<int,List<Point3D>>();
                // the colour follows the height of every corner; the palette spans the heights where things are placed
                // (2%..98%), so that far-off scenery does not squeeze the part one walks on into one colour
                var heights=_data.Markers.Select(m=>m.Y).Order().ToArray();
                double lo=heights[heights.Length/50]-5,span=Math.Max(20,heights[heights.Length-1-heights.Length/50]+10-lo);
                var stops=new M.GradientStopCollection(TerrainColors.Select((c,i)=>new M.GradientStop(c,i/(double)(TerrainColors.Length-1))));
                var brush=new M.LinearGradientBrush(stops,new W.Point(0,0),new W.Point(1,0)){MappingMode=M.BrushMappingMode.Absolute};brush.Freeze();
                var material=new DiffuseMaterial(brush);material.Freeze();
                for(int i=0;i<v.Length;i+=9)
                {
                    int band=(int)Math.Floor((v[i+1]+v[i+4]+v[i+7])/150.0);
                    if(!points.TryGetValue(band,out var p))points[band]=p=new List<Point3D>();
                    for(int k=0;k<9;k+=3)p.Add(ToView(new Point3D(v[i+k],v[i+k+1],v[i+k+2])));
                }
                var result=new List<(GeometryModel3D Model,int Band)>();
                foreach(var (band,p) in points)
                {
                    for(int start=0;start<p.Count;start+=18000)
                    {
                        int count=Math.Min(18000,p.Count-start);
                        var part=p.GetRange(start,count);
                        var mesh=new MeshGeometry3D { Positions=new Point3DCollection(part),TextureCoordinates=new M.PointCollection(part.Select(q=>new W.Point(Math.Clamp((q.Y-lo)/span,0.01,0.99),0.5))),TriangleIndices=new M.Int32Collection(Enumerable.Range(0,count)) };mesh.Freeze();
                        var model=new GeometryModel3D(mesh,material){BackMaterial=material};model.Freeze();result.Add((model,band));
                    }
                }
                return result;
            });
            if(IsDisposed)return;
            foreach(var pair in models){_bands.Add(pair);_terrain.Children.Add(pair.Model);}
            var group=new Model3DGroup();group.Children.Add(new AmbientLight(M.Color.FromRgb(112,114,120)));group.Children.Add(new DirectionalLight(M.Color.FromRgb(150,146,138),new Vector3D(-.5,-1,-.35)));group.Children.Add(new DirectionalLight(M.Color.FromRgb(44,50,62),new Vector3D(.7,-.25,.6)));group.Children.Add(_terrain);
            _viewport.Children.Add(new ModelVisual3D {Content=group});_terrainNote="";UpdateHeight();RefreshPlayer();
        }
        // the places and the player are shown without the terrain too
        catch(Exception e){Log.Info("立体地図: 地形を読み込めません: "+e.Message);if(IsDisposed)return;_terrainNote="地形を読み込めません："+e.Message+"\n";RefreshPlayer();}
    }
    void FitAll()
    {
        var markers=_data.Markers.Where(m=>m.Kind!="dungeon").ToArray();
        double loX=markers.Min(m=>m.X),hiX=markers.Max(m=>m.X),loZ=markers.Min(m=>m.Z),hiZ=markers.Max(m=>m.Z),loY=markers.Min(m=>m.Y),hiY=markers.Max(m=>m.Y);
        _target=ToView(new((loX+hiX)/2,(loY+hiY)/2,(loZ+hiZ)/2));_distance=Math.Clamp(Math.Max(hiY-loY,Math.Max(hiX-loX,hiZ-loZ))*1.9,100,4000);_yaw=35;_pitch=32;UpdateCamera();
    }
    static Point3D ToView(Point3D p)=>new(p.X,p.Y,-p.Z); // Unity left handed coordinates -> WPF right handed
    void UpdateObjects()
    {
        
        _objects.BeginUpdate();_objects.Items.Clear();
        foreach(var m in _data.Markers.Where(m=>_filters.TryGetValue(m.Kind,out var c)&&c.Checked&&(!_hideDone.Checked||!_done.Contains(m.Key))).OrderBy(m=>m.Kind).ThenBy(m=>m.Number))_objects.Items.Add(m);

        _objects.EndUpdate();
    }
    void Axes(out Vector3D right,out Vector3D up,out Vector3D forward)
    {
        forward=_target-_camera.Position;forward.Normalize();right=Vector3D.CrossProduct(forward,new Vector3D(0,1,0));right.Normalize();up=Vector3D.CrossProduct(right,forward);up.Normalize();
    }
    Vector3D Offset()
    {
        double y=_yaw*Math.PI/180,p=_pitch*Math.PI/180;
        return new Vector3D(Math.Sin(y)*Math.Cos(p),Math.Sin(p),Math.Cos(y)*Math.Cos(p))*_distance;
    }
    // W A S D / E Q by scan code: the same with the Japanese input on (the key code is then VK_PROCESSKEY) and wherever
    // the focus is in this window, so that the list at the left does not search for the letter
    const int ScanW=0x11,ScanA=0x1E,ScanS=0x1F,ScanD=0x20,ScanQ=0x10,ScanE=0x12;
    readonly HashSet<int> _keys=new();
    bool _flying; // one step per drawn frame, so that slow drawing does not lag behind the keys
    readonly System.Diagnostics.Stopwatch _flyClock=new();
    public bool PreFilterMessage(ref Message m)
    {
        if(m.Msg is not (0x100 or 0x101))return false; // WM_KEYDOWN / WM_KEYUP
        int scan=(int)(m.LParam.ToInt64()>>16&0xff);
        if(scan is not (ScanW or ScanA or ScanS or ScanD or ScanQ or ScanE))return false;
        if(m.Msg==0x101){_keys.Remove(scan);return false;}
        if((ModifierKeys&(Keys.Control|Keys.Alt))!=0 || Control.FromChildHandle(m.HWnd)?.FindForm()!=this)return false;
        if(_keys.Add(scan) && !_flying){_flying=true;_flyClock.Restart();M.CompositionTarget.Rendering+=Fly;}
        return true;
    }
    void StopFlying(){if(_flying)M.CompositionTarget.Rendering-=Fly;_flying=false;}
    void Fly(object? sender,EventArgs e)
    {
        double dt=Math.Min(.25,_flyClock.Elapsed.TotalSeconds);_flyClock.Restart();
        if(_keys.Count==0){StopFlying();return;}
        Axes(out var right,out _,out var forward);forward.Y=0;forward.Normalize();
        int Axis(int plus,int minus)=>(_keys.Contains(plus)?1:0)-(_keys.Contains(minus)?1:0);
        var v=forward*Axis(ScanW,ScanS)+right*Axis(ScanD,ScanA)+new Vector3D(0,1,0)*Axis(ScanE,ScanQ);
        if(v.Length<.01)return;
        v.Normalize();_follow.Checked=false;
        // in proportion to the zoom, as with dragging: fast in the overview, walking pace close up
        _target+=v*(Math.Clamp(_distance*.35,12,400)*((ModifierKeys&Keys.Shift)!=0?3:1)*dt);UpdateCamera();
    }
    protected override void OnHandleCreated(EventArgs e){base.OnHandleCreated(e);Application.AddMessageFilter(this);}
    protected override void OnHandleDestroyed(EventArgs e){Application.RemoveMessageFilter(this);base.OnHandleDestroyed(e);}
    protected override void OnDeactivate(EventArgs e){_keys.Clear();base.OnDeactivate(e);}
    bool _picking; // a click on the map selects without moving the view; the list and a double click go there
    void GoTo(FieldMapMarker m,double distance){_follow.Checked=false;_target=ToView(new(m.X,m.Y,m.Z));_distance=distance;UpdateCamera();}
    void UpdateCamera()
    {
        _camera.Position=_target+Offset();
        _camera.LookDirection=_target-_camera.Position;_camera.UpDirection=new(0,1,0);_overlay.InvalidateVisual();
    }
    (double Min,double Max) HeightRange()
    {
        int i=_height.SelectedIndex;if(i==0)return(double.NegativeInfinity,double.PositiveInfinity);
        if(i==1)return _player is {} p?(p.Y-50,p.Y+50):(double.NegativeInfinity,double.PositiveInfinity);
        return(_heightBands[i-2],_heightBands[i-2]+50);
    }
    void UpdateHeight()
    {
        var (lo,hi)=HeightRange();foreach(var (model,band) in _bands){bool show=(band+1)*50>lo && band*50<hi;bool has=_terrain.Children.Contains(model);if(show&&!has)_terrain.Children.Add(model);else if(!show&&has)_terrain.Children.Remove(model);}
    }
    bool Connected()
    {
        if(!_host.Running || _host.Mode!=ServerMode.Offline || _host.Gate==null || _host.Store==null)return false;
        lock(_host.Gate.Sessions)return _host.Gate.Sessions.Count(s=>s.InGame)==1;
    }
    void RefreshPlayer()
    {
        _player=null;_done.Clear();
        var saved=_host.Store?.Save??_offlineSave;
        if(saved!=null)lock(saved)foreach(var marker in _data.Markers)if(FieldMapData.Collected(saved,marker))_done.Add(marker.Key);string status="未接続：地形と配置物を表示中。現在位置はゲーム接続後に表示します。";
        if(Connected() && _host.Store is {} store)
        {
            var s=store.Save;lock(s)
            {
                foreach(var m in _data.Markers)if(FieldMapData.Collected(s,m))_done.Add(m.Key);
                if(s.SceneId==_data.Scene && s.DungeonId==0 && FieldMapPosition.Last(s)!=DateTime.MinValue && s.Pos is {} pos)
                {
                    _player=new(pos.X/100.0,pos.Y/100.0,pos.Z/100.0);_playerYaw=(s.Rot?.Y??0)/100.0;
                    var age=FieldMapPosition.Last(s);string timing=age==DateTime.MinValue?"位置通知待ち":$"更新 {(DateTime.UtcNow-age).TotalSeconds:0.0}秒前";
                    status=$"接続中　X {_player.Value.X:0.0}　高さ {_player.Value.Y:0.0}　Z {_player.Value.Z:0.0}　｜　{timing}";
                    if(_trail.Count==0 || (_trail[^1]-_player.Value).Length>1){_trail.Add(_player.Value);if(_trail.Count>500)_trail.RemoveAt(0);}
                    if(_follow.Checked){_target=ToView(_player.Value);UpdateCamera();}
                }
                else {status=$"現在はシーン {s.SceneId}。{_data.Name}へ移動すると現在位置が表示されます。";_trail.Clear();}
            }
        }
        _status.Text=_terrainNote+status;_move.Enabled=_data.Scene==FieldTravel.PointScene?_selected is {} pt && _travel!=null && Connected() && FieldTravel.Unavailable(_host.Store!.Save,pt.Scene,pt)==null:_selected is {} selected && CollectionReader.HasMiniMap(_data.Scene) && _travel!=null && Connected() && _host.Store!.Save.SceneId==_data.Scene && _host.Store.Save.DungeonId==0 && FieldMapData.IsUnlockedDestination(_host.Store.Save,selected);
        _read.Enabled=_selected is {} entry && _done.Contains(entry.Key) && entry.Kind is "file" or "book" or "tape" or "data" or "collectible";
        UpdateHeight();UpdateSelection();_overlay.InvalidateVisual();
    }
    bool Project(Point3D p,out W.Point screen)
    {
        Axes(out var right,out var up,out var forward);var d=ToView(p)-_camera.Position;double depth=Vector3D.DotProduct(d,forward);screen=default;if(depth<=.5)return false;
        double f=_overlay.ActualWidth/(2*Math.Tan(_camera.FieldOfView*Math.PI/360));screen=new(_overlay.ActualWidth/2+Vector3D.DotProduct(d,right)*f/depth,_overlay.ActualHeight/2-Vector3D.DotProduct(d,up)*f/depth);
        return double.IsFinite(screen.X)&&double.IsFinite(screen.Y)&&screen.X>=-20&&screen.Y>=-20&&screen.X<_overlay.ActualWidth+20&&screen.Y<_overlay.ActualHeight+20;
    }
    // low to high: blue-green, green, yellow, orange, brown. Light enough for the dark marker chips to stand out
    static readonly M.Color[] TerrainColors={M.Color.FromRgb(92,158,173),M.Color.FromRgb(126,188,142),M.Color.FromRgb(205,212,132),M.Color.FromRgb(232,190,112),M.Color.FromRgb(214,142,96),M.Color.FromRgb(168,108,92)};
    // dark, saturated: the chip with a white symbol, and the same colour on the light list at the left
    static M.Color ColorFor(string kind)=>kind switch {"portal"=>M.Color.FromRgb(0,92,185),"landmark"=>M.Color.FromRgb(196,30,30),"spawn"=>M.Color.FromRgb(60,60,70),"chest"=>M.Color.FromRgb(150,84,0),"crystal"=>M.Color.FromRgb(110,50,190),"gather"=>M.Color.FromRgb(20,110,45),"file"=>M.Color.FromRgb(185,25,115),"tape"=>M.Color.FromRgb(112,92,0),"book"=>M.Color.FromRgb(0,105,120),"data"=>M.Color.FromRgb(45,70,150),"collectible"=>M.Color.FromRgb(150,40,160),"dungeon"=>M.Color.FromRgb(120,20,60),_=>M.Color.FromRgb(70,80,95)};
    static readonly M.Color PlayerColor=M.Color.FromRgb(220,0,90),DoneColor=M.Color.FromRgb(128,138,150),Ink=M.Color.FromRgb(24,33,48);
    void DrawOverlay(M.DrawingContext dc)
    {
        _screen.Clear();var (lo,hi)=HeightRange();var trailPen=new M.Pen(new M.SolidColorBrush(M.Color.FromArgb(220,220,0,90)),2);W.Point? last=null;
        foreach(var p in _trail){if(Project(p,out var q)){if(last is {} l)dc.DrawLine(trailPen,l,q);last=q;}else last=null;}
        bool showNumbers=_labels.Checked && _data.Markers.Count(m=>_filters.TryGetValue(m.Kind,out var c)&&c.Checked&&m.Y>=lo&&m.Y<hi&&(!_hideDone.Checked||!_done.Contains(m.Key)))<=100;
        foreach(var marker in _data.Markers)
        {
            if(!_filters.TryGetValue(marker.Kind,out var c)||!c.Checked||marker.Y<lo||marker.Y>=hi)continue;
            bool done=_done.Contains(marker.Key);if(done&&_hideDone.Checked)continue;
            if(!Project(new(marker.X,marker.Y,marker.Z),out var p))continue;_screen.Add((marker,p,done));
            var color=done?DoneColor:ColorFor(marker.Kind);double opacity=done?0.75:1;
            dc.PushOpacity(opacity);DrawLabel(dc,(done?"✓":"")+FieldMapData.Symbol(marker.Kind)+(showNumbers?" "+marker.Number:""),p,color,center:true);dc.Pop();
            if(marker==_selected || marker==_hover){dc.DrawEllipse(null,new M.Pen(new M.SolidColorBrush(Ink),2.5),p,15,15);DrawLabel(dc,marker.Label,new(p.X+20,p.Y-10),Ink);}
        }
        if(_player is {} player && Project(player,out var pp))
        {
            double a=_playerYaw*Math.PI/180;Project(player+new Vector3D(Math.Sin(a)*8,0,Math.Cos(a)*8),out var tip);
            var dir=tip-pp;if(dir.Length<.01)dir=new W.Vector(0,-1);dir.Normalize();var side=new W.Vector(-dir.Y,dir.X);
            var shape=new M.StreamGeometry();using(var g=shape.Open()){g.BeginFigure(pp+dir*12,true,true);g.LineTo(pp-dir*8+side*7,true,false);g.LineTo(pp-dir*8-side*7,true,false);}
            dc.DrawGeometry(new M.SolidColorBrush(PlayerColor),new M.Pen(M.Brushes.White,2.5),shape);DrawLabel(dc,$"現在地　高さ {player.Y:0.0}",new(pp.X+16,pp.Y+10),PlayerColor);
        }
        DrawLabel(dc,$"立体地図　表示 {_screen.Count}地点　｜　北：+Z　東：+X",new(14,12),Ink);
    }
    void DrawLabel(M.DrawingContext dc,string text,W.Point p,M.Color back,bool center=false)
    {
        var ft=new M.FormattedText(text,System.Globalization.CultureInfo.CurrentCulture,W.FlowDirection.LeftToRight,LabelFont,13,M.Brushes.White,M.VisualTreeHelper.GetDpi(_overlay).PixelsPerDip);
        if(center)p=new(p.X-ft.Width/2,p.Y-ft.Height/2);
        dc.DrawRoundedRectangle(new M.SolidColorBrush(back),ChipEdge,new W.Rect(p.X-4,p.Y-1,ft.Width+8,ft.Height+2),4,4);dc.DrawText(ft,p);
    }
    static readonly M.Typeface LabelFont=new(new M.FontFamily("Yu Gothic UI"),W.FontStyles.Normal,W.FontWeights.Bold,W.FontStretches.Normal);
    static readonly M.Pen ChipEdge=new(M.Brushes.White,1.2);
    void SelectAt(W.Point p)
    {
        _selected=_screen.Where(x=>(x.Position-p).Length<=12).OrderBy(x=>(x.Position-p).Length).ThenBy(x=>x.Marker.Y).Select(x=>x.Marker).FirstOrDefault();_picking=true;if(_selected!=null)_objects.SelectedItem=_selected;_picking=false;UpdateSelection();_overlay.InvalidateVisual();
    }
    void UpdateSelection()
    {
        _selection.Text=_selected is {} m?$"{m.Label}\nX {m.X:0.0}　高さ {m.Y:0.0}\nZ {m.Z:0.0}\n{(m.Kind is "gather" or "spawn"?"配置地点":m.Kind is "portal" or "landmark" or "dungeon"?(_done.Contains(m.Key)?"解放済み":"未解放"):_done.Contains(m.Key)?"取得済み":"未取得")}{(_player is {} p?$"\n直線距離 {(p-new Point3D(m.X,m.Y,m.Z)).Length:0.0}":"")}{(m.Scene==FieldTravel.PointScene&&m.Kind is "portal" or "landmark" or "dungeon"&&(_host.Store?.Save??_offlineSave) is {} sv&&FieldTravel.PointUnavailable(sv,m) is {} no?"\n"+no:"")}":"点をクリックすると詳細を表示します。";
    }
    sealed class Overlay : W.FrameworkElement
    {
        public Action<M.DrawingContext>? Render;
        protected override void OnRender(M.DrawingContext dc){base.OnRender(dc);Render?.Invoke(dc);}
    }
}
