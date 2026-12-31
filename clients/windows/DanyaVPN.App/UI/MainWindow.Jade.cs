using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Shapes;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using System.Text.Json.Nodes;

namespace DanyaVPN.UI;

public partial class MainWindow
{
    string? _viewGroup;
    string? _tabKey;
    readonly DispatcherTimer _stars = new() { Interval = TimeSpan.FromMilliseconds(42) };
    void OnGlow(object? sender, RoutedEventArgs e)
    {
        _app.Settings.GlowEnabled = !_app.Settings.GlowEnabled;
        _app.Settings.Save();
        Push(_state);
    }

    void OnCursorHighlight(object? sender, RoutedEventArgs e)
    {
        bool enabled = _app.Settings.CursorHighlight = !_app.Settings.CursorHighlight;
        if (!enabled)
        {
            ConnReflection.Background = RoutingReflection.Background = MapReflection.Background = null;
            LensGlint.Opacity = .7;
            Canvas.SetLeft(LensGlint,13);
            Canvas.SetTop(LensGlint,7);
        }
        SetToggle(TgCursor,TgCursorKnob,enabled);
        _app.Settings.Save();
    }
    bool? _appliedGlow;
    void OnMotion(object? sender, RoutedEventArgs e)
    {
        _app.Settings.OrbitMotion = !_app.Settings.OrbitMotion;
        _app.Settings.Save();
        SyncOrbit();
    }
    void SyncOrbit()
    {
        bool glow = _app.Settings.GlowEnabled;
        if (_appliedGlow != glow)
        {
            _appliedGlow=glow;
            StarA.BoxShadow=StarB.BoxShadow=glow ? BoxShadows.Parse("0 0 7 1 #7054FFD3") : default;
            AtlasLight.BoxShadow=glow ? BoxShadows.Parse("0 0 9 3 #9062FFE1") : default;
            AtlasTarget.BoxShadow=glow ? BoxShadows.Parse("0 0 12 4 #6054F8BE") : default;
        }
        bool move = _app.Settings.OrbitMotion;
        SetToggle(TgGlow,TgGlowKnob,glow);
        SetToggle(TgCursor,TgCursorKnob,_app.Settings.CursorHighlight);
        SetToggle(TgMotion,TgMotionKnob,move);
        if (CanAnimate && move && _state?.State is "On" or "Connecting") _stars.Start();
        else _stars.Stop();
        PositionStars();
    }
    long _orbitTick;
    double _angle;
    void PositionStars()
    {
        static void Set(Control star, double t, double tilt, double rx, double ry)
        {
            double x = rx * Math.Cos(t), y = ry * Math.Sin(t); star.Opacity = 0.72 + 0.28 * Math.Sin(t);
            Canvas.SetLeft(star,113.5 + x*Math.Cos(tilt)-y*Math.Sin(tilt));
            Canvas.SetTop(star,67.5 + x*Math.Sin(tilt)+y*Math.Cos(tilt));
        }
        long now = Environment.TickCount64;
        if (_stars.IsEnabled) _angle += Math.Clamp(now - _orbitTick, 0, 80) * Math.PI / 1000 * (_state?.State=="Connecting" ? 7.5 : 1.85);
        _orbitTick=now;
        double phase=_angle;
        Set(StarA,phase/9+3.1,-Math.PI/10,109.5,42);
        Set(StarB,0.2-phase/12,Math.PI*24/180,100,44);
    }
    void OnDetails(object? sender, RoutedEventArgs e) => OpenDlg("stats");
    void OnMini(object? sender, RoutedEventArgs e) => ShowMini();
    Window? _mini;
    void OnSection(object? sender, RoutedEventArgs e)
    {
        if(sender is Button b && int.TryParse(b.Tag?.ToString(),out var i)) SelectSection(i);
    }
    void SelectSection(int index, bool recolorOnly=false)
    {
        StackPanel[] pages=[ProtectionPage,SystemPage,AppearancePage,UpdatesPage];
        Button[] nav=[ProtectionNav,SystemNav,AppearanceNav,UpdatesNav];
        string[] labels=["Защита","Система","Внешний вид","Обновления"];
        string[] symbols=["shield","gear","appearance","refresh"];
        for(int i=0;i<pages.Length;i++){
            nav[i].Content=IconLabel(symbols[i],labels[i],17,i==index?"AccTextBrush":"TextBrush");
            pages[i].IsVisible=i==index;
            nav[i].HorizontalAlignment=HorizontalAlignment.Stretch;
            nav[i].HorizontalContentAlignment=HorizontalAlignment.Left;
            nav[i].MinHeight=44;
            nav[i].Foreground=Res(i==index?"AccTextBrush":"TextBrush");
            nav[i].Background=i==index?Res("HoverBrush"):Brushes.Transparent;
        }
        if(recolorOnly)return;
        SectionScroll.Offset=default;
        if (DlgSettings.IsVisible) Reveal(pages[index]);
    }
    bool _compactMini;
    void OnCompact(object? sender,RoutedEventArgs e){
        _compactMini=!_compactMini;
        SetToggle(TgCompact,TgCompactKnob,_compactMini);
    }
    // Sample both counters from the same reading and never span a tunnel restart.
    sealed class MiniRates
    {
        public readonly Queue<(long At,double Down,double Up)> Values=new(32);
        public double Down {get;private set;}
        public double Up {get;private set;}
        long time,received,sent;
        DateTime? session;
        string? selected;
        public bool Add(long now,long rx,long tx,DateTime? since,string? link){
            long dt=now-time;
            bool valid=since.HasValue && rx>=0 && tx>=0;
            bool same=valid && session==since && selected==link && dt is >0 and <3000 && rx>=received && tx>=sent;
            if(same){
                Down=(rx-received)*.008/dt;
                Up=(tx-sent)*.008/dt;
                while(Values.Count>0 && now-Values.Peek().At>=30000)Values.Dequeue();
                Values.Enqueue((now,Down,Up));
            } else {
                Values.Clear();Down=Up=0;
            }
            time=now;received=rx;sent=tx;session=valid?since:null;selected=link;
            return same;
        }
    }

    public void ShowMini()
    {
        if(_mini!=null){_mini.Activate();return;}
        var mini=new Window { Width=354, SizeToContent=SizeToContent.Height, CanResize=false,
            SystemDecorations=SystemDecorations.None,Topmost=true,ShowInTaskbar=false,
            Title="DanyaVPN · Мини-панель",Background=Res("DlgBgBrush") };
        _mini=mini;
        var panel=new StackPanel{Spacing=12, Margin=new Thickness(16)};
        TextBlock Text(string text,double size,string brush="TextBrush")=>new(){
            Text=text,FontSize=size,Foreground=Res(brush),VerticalAlignment=VerticalAlignment.Center,
            TextTrimming=TextTrimming.CharacterEllipsis };
        Button Make(string text,Action act){
            var b=new Button{Content=text,MinHeight=34,HorizontalAlignment=HorizontalAlignment.Stretch};
            b.Classes.Add("dvBtn");b.Click+=(_,_)=>act();return b;
        }
        Grid Row(string cols,params Control[] children){
            var g=new Grid{ColumnDefinitions=new ColumnDefinitions(cols)};
            for(int i=0;i<children.Length;i++){Grid.SetColumn(children[i],i);g.Children.Add(children[i]);}
            return g;
        }
        var title=Text("DanyaVPN",17,"AccTextBrush");
        title.FontWeight=FontWeight.Bold;
        title.PointerPressed+=(_,e)=>{if(e.GetCurrentPoint(mini).Properties.IsLeftButtonPressed){e.Pointer.Capture(null);mini.BeginMoveDrag(e);}};
        var pin=Make("Поверх окон",()=>mini.Topmost=!mini.Topmost);
        var open=Make("↗",()=>{mini.Close();_app.ShowWindow();});
        var close=Make("×",mini.Close);
        ToolTip.SetTip(open,"Главный экран");ToolTip.SetTip(close,"Закрыть");
        panel.Children.Add(Row("28,*,Auto,43,38",Icons.Make("logo",22,3,"AccTextBrush"),title,pin,open,close));
        var power=Make("",()=>_app.Command("toggle"));
        power.Width=power.Height=59;power.CornerRadius=new CornerRadius(30);power.Padding=new Thickness(0);
        var status=Text("",17);status.FontWeight=FontWeight.SemiBold;
        var sub=Text("",12,"MutedBrush");
        var lines=new StackPanel{Spacing=5,VerticalAlignment=VerticalAlignment.Center};
        lines.Children.Add(status);lines.Children.Add(sub);
        var halo=new Grid{Width=92,Height=82};
        foreach(double angle in new[]{-25d,25d})
            halo.Children.Add(new Ellipse{Width=94,Height=36,Stroke=Res("AccBrush"),Opacity=.47,StrokeThickness=1,RenderTransform=new RotateTransform(angle),IsHitTestVisible=false});
        halo.Children.Add(power);
        var spark=new Ellipse{Width=4,Height=4,Fill=Res("AccBrush"),IsHitTestVisible=false};
        var shift=new TranslateTransform();
        spark.RenderTransform=shift;halo.Children.Add(spark);
        var orbitTimer=new DispatcherTimer{Interval=TimeSpan.FromMilliseconds(50)};
        orbitTimer.Tick+=(_,_)=>{
            double phase=Environment.TickCount64%8000*Math.PI/4000;
            shift.X=42.596*Math.Cos(phase)+7.607*Math.Sin(phase);
            shift.Y=-19.863*Math.Cos(phase)+16.314*Math.Sin(phase);
        };
        panel.Children.Add(Row("96,10,*",halo,new Border(),lines));
        var values=new List<TextBlock>();
        StackPanel Metric(string name){
            var stack=new StackPanel{Spacing=4,HorizontalAlignment=HorizontalAlignment.Center};
            var label=Text(name,12,"MutedBrush");var val=Text("—",15);val.FontWeight=FontWeight.SemiBold;
            stack.Children.Add(label);stack.Children.Add(val);values.Add(val);return stack;
        }
        var metrics=new Border{CornerRadius=new CornerRadius(14),Background=Res("HoverBrush"),Padding=new Thickness(4,11),
            Child=Row("*,*,*",Metric("Задержка"),Metric("↓ Приём"),Metric("↑ Отдача"))};
        bool expanded=!_compactMini;
        Button detail=null!;
        Action? refreshDetails=null;
        void Expand(Control view)
        {
            if(!_animationsEnabled || !_app.Settings.OrbitMotion || !mini.IsVisible)return;
            view.Transitions=null;
            view.Opacity=.55;
            view.Transitions=new Avalonia.Animation.Transitions {
                new Avalonia.Animation.DoubleTransition {Property=OpacityProperty,Duration=TimeSpan.FromMilliseconds(160)}
            };
            view.Opacity=1;
        }
        detail=Make(expanded?"Скрыть статистику":"Показать статистику",()=>{
            expanded=!expanded;
            detail.Content=expanded?"Скрыть статистику":"Показать статистику";
            metrics.IsVisible=expanded;
            if(expanded)Expand(metrics);
            refreshDetails?.Invoke();
        });
        panel.Children.Add(detail);
        panel.Children.Add(metrics);
        var downLine=new Polyline { Stroke=Res("AccTextBrush"), StrokeThickness=1.65, IsHitTestVisible=false };
        var upLine=new Polyline { Stroke=Res("UpBrush"), StrokeThickness=1.55, IsHitTestVisible=false };
        var chart=new Canvas { Height=38, ClipToBounds=true, Children={downLine,upLine} };
        var downText=Text("↓ —",12,"AccTextBrush");
        var upText=Text("↑ —",12,"UpBrush");
        var graph=new StackPanel { Spacing=4, Children={Row("*,*,Auto",downText,upText,Text("30 с",12,"MutedBrush")),chart} };
        ToolTip.SetTip(graph,"Входящий и исходящий трафик за последние 30 секунд");
        panel.Children.Add(graph);
        var rates=new MiniRates();
        bool hadSamples=false;
        void MiniTraffic(bool connected,string? link){
            bool opening=connected && expanded && !graph.IsVisible;
            graph.IsVisible=connected && expanded;
            if(opening)Expand(graph);
            bool visible=graph.IsVisible && mini.IsVisible && mini.WindowState!=WindowState.Minimized;
            var (rx,tx)=visible ? _app.Vpn.Traffic() : (0L,0L);
            long now=Environment.TickCount64;
            if(!rates.Add(now,rx,tx,visible ? _app.Vpn.Since : null,link)){
                if(hadSamples){
                    downLine.Points=new Points();upLine.Points=new Points();
                    downText.Text="↓ —";upText.Text="↑ —";hadSamples=false;
                }
                return;
            }
            hadSamples=true;
            var down=new Points();var up=new Points();
            double width=Math.Max(1,chart.Bounds.Width-2);
            double peak=.1;
            foreach(var p in rates.Values)peak=Math.Max(peak,Math.Max(p.Down,p.Up));
            foreach(var p in rates.Values){
                double x=1+width*(1-(now-p.At)/30000d);
                down.Add(new Point(x,36-34*p.Down/peak));
                up.Add(new Point(x,36-34*p.Up/peak));
            }
            downLine.Points=down;upLine.Points=up;
            downText.Text=$"↓ {rates.Down:0.0} Мбит/с";
            upText.Text=$"↑ {rates.Up:0.0} Мбит/с";
        }
        var choices=new StackPanel{Spacing=4};
        var picker=new ScrollViewer{MaxHeight=152,Content=choices,IsVisible=false};
        var server=Make("",()=>{
            if(picker.IsVisible){picker.IsVisible=false;return;}
            choices.Children.Clear();
            if(_state==null)return;
            foreach(var group in _state.Groups){
                choices.Children.Add(Text(group.Title,12,"MutedBrush"));
                foreach(var item in group.All){
                    var option=Make("",()=>{picker.IsVisible=false;_app.Command("select",new JsonObject{["link"]=item.Link});});
                    option.Content=Text((item.Connected?"Подключён · ":item.Sel?"Выбран · ":"")+item.Name,13);
                    option.HorizontalContentAlignment=HorizontalAlignment.Left;
                    choices.Children.Add(option);
                }
            }
            picker.IsVisible=true;Expand(picker);
        });
        panel.Children.Add(server);panel.Children.Add(picker);
        var mode=Make("",()=>{
            if(_state is not {} s||s.Modes.Count==0)return;
            int idx=s.Modes.ToList().FindIndex(m=>m.Key==s.Mode);
            _app.Command("mode",new JsonObject{["key"]=s.Modes[(idx+1)%s.Modes.Count].Key});
        });
        var settings=Make("Настройки",()=>{mini.Close();_app.ShowWindow();OpenDlg("settings");});
        panel.Children.Add(Row("*,10,*",mode,new Border(),settings));
        var retry = Make("Повторить проверку",()=>_app.Command("check", new JsonObject()));
        retry.IsVisible=false;
        panel.Children.Add(retry);
        string? last=null;
        void Update(){
            var s=_state??_app.StateForUi();bool on=s.State=="On";
            if(last!=s.State){
                last=s.State;power.Background=Res(on?"AccFillBrush":"HoverBrush");
                power.Content=Icons.Make("power",26,2.1,on?"PwOnIconBrush":"TextBrush");
                ToolTip.SetTip(power,on?"Отключить VPN":"Подключить VPN");
            }
            retry.IsVisible=on && s.Health.State=="Failed";
            status.Text=retry.IsVisible ? DescribeIssue(s.Health.Detail) : StatusText.Text??"DanyaVPN";
            status.Foreground=Res(retry.IsVisible?"ErrBrush":"TextBrush");
            var elapsed=on?_app.TickForUi().Uptime:""; sub.Text=(s.Current?.Name??s.ServerLabel)+(string.IsNullOrEmpty(elapsed)?"":"  ·  "+elapsed);
            pin.Content=mini.Topmost?"Закреплено":"Закрепить";pin.Foreground=Res(mini.Topmost?"AccTextBrush":"MutedBrush");
            spark.IsVisible=on && _animationsEnabled && _app.Settings.OrbitMotion && mini.IsVisible && mini.WindowState!=WindowState.Minimized;
            if(spark.IsVisible)orbitTimer.Start();else orbitTimer.Stop();
            metrics.IsVisible=expanded;
            MiniTraffic(on,_app.Settings.Selected);
            values[0].Text=on&&s.Check.Ms>0?$"{s.Check.Ms} мс":"—";
            values[1].Text=on&&s.Check.Down>0?$"{s.Check.Down:0.#} Мбит/с":"—";
            values[2].Text=on&&s.Check.Up>0?$"{s.Check.Up:0.#} Мбит/с":"—";
            server.Content=Text((s.Current?.Name??s.ServerLabel)+"  ·  "+(s.Current?.Desc??"Серверы")+"   ⌄",13);
            mode.Content=s.Modes.FirstOrDefault(m=>m.Key==s.Mode)?.Title??"Маршрут";
        }
        refreshDetails=Update;
        var timer=new DispatcherTimer{Interval=TimeSpan.FromSeconds(1)};
        timer.Tick+=(_,_)=>Update();
        mini.Content=new Border{Child=panel,BorderBrush=Res("Line2Brush"),BorderThickness=new Thickness(1),CornerRadius=new CornerRadius(16)};
        mini.Opened+=(_,_)=>{
            if((Screens.ScreenFromWindow(this)??Screens.Primary)is {} screen){
                var area=screen.WorkingArea;
                mini.Position=new PixelPoint(area.Right-(int)(370*screen.Scaling),area.Bottom-(int)((mini.Bounds.Height+16)*screen.Scaling));
            }
        };
        mini.SizeChanged+=(_,_)=>{
            if(mini.IsVisible&&Screens.ScreenFromWindow(mini) is {} screen){
                var y=screen.WorkingArea.Bottom-(int)((mini.Bounds.Height+16)*screen.Scaling);
                if(mini.Position.Y>y)mini.Position=new PixelPoint(mini.Position.X,y);
            }
        };
        mini.KeyDown+=(_,e)=>{if(e.Key==Avalonia.Input.Key.Escape)mini.Close();};
        mini.Closed+=(_,_)=>{timer.Stop();orbitTimer.Stop();_mini=null;};
        Update();timer.Start();mini.Show();
    }
    void Tabs(UiState s, bool search)
    {
        if(!s.Groups.Any(g=>g.Id==_viewGroup))
            _viewGroup=(s.Groups.FirstOrDefault(g=>g.All.Any(x=>x.Connected||x.Sel)) ?? s.Groups.FirstOrDefault())?.Id;
        GroupTabs.IsVisible=!search && s.Groups.Count>0;
        var checking=s.Groups.FirstOrDefault(g=>g.Pinging);
        bool busy=s.PingingAll || checking!=null;
        PingAllBtn.IsEnabled=s.Groups.Count>0;
        var caption=busy?$"Стоп · {s.Check.PingDone}/{s.Check.PingTotal}":search?"Проверить все":"Измерить задержку";
        PingAllBtn.Content=IconLabel(busy?"x":"gauge",caption,16,"TextBrush");
        ToolTip.SetTip(PingAllBtn,busy?"Остановить проверку":search?"Проверить все группы":"Проверить текущую группу");
        string key=_viewGroup+"|"+s.Dark+string.Join("|",s.Groups.Select(g=>g.Id+":"+g.Title+":"+g.All.Count));
        if(key==_tabKey)return;
        _tabKey=key;
        GroupTabs.Children.Clear();
        foreach(var g in s.Groups)
        {
            bool active=g.Id==_viewGroup;
            var t=new Button { Content=new TextBlock { Text=g.Title+"   "+g.All.Count, TextTrimming=TextTrimming.CharacterEllipsis,
                Foreground=Res(active?"TextBrush":"MutedBrush"), FontSize=14, FontWeight=FontWeight.SemiBold },
                Padding=new Thickness(12,9),MaxWidth=215, Background=Brushes.Transparent, BorderThickness=new Thickness(0) };
            ToolTip.SetTip(t,g.Title);
            t.Click+=(_,_)=>{if(_state==null || _viewGroup==g.Id)return;_viewGroup=g.Id;_focusIdx=-1;ListScroll.Offset=default;RenderGroups(_state);Reveal(ListScroll);};
            GroupTabs.Children.Add(new Border { Child=t, BorderThickness=new Thickness(0,0,0,2),
                BorderBrush=active?Res("AccBrush"):Brushes.Transparent });
        }
    }
    void CheckVisible()
    {
        if (_state is {} s && (s.PingingAll || s.Groups.Any(g=>g.Pinging))) { _app.Command("cancelPing"); return; }
        if(!string.IsNullOrWhiteSpace(SearchBox.Text)) _app.Command("pingAll");
        else if(_viewGroup!=null)_app.Command("pingGroup",new JsonObject { ["id"]=_viewGroup });
    }
}
