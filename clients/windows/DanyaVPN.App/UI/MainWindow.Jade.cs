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
    void OnMotion(object? sender, RoutedEventArgs e)
    {
        _app.Settings.OrbitMotion = !_app.Settings.OrbitMotion;
        _app.Settings.Save();
        SyncOrbit();
    }
    void SyncOrbit()
    {
        bool move = _app.Settings.OrbitMotion;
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
    void SelectSection(int index)
    {
        StackPanel[] pages=[ProtectionPage,SystemPage,AppearancePage,UpdatesPage];
        Button[] nav=[ProtectionNav,SystemNav,AppearanceNav,UpdatesNav];
        string[] labels=["Защита","Система","Внешний вид","Обновления"];
        string[] symbols=["shield","gear","winExpand","refresh"];
        for(int i=0;i<pages.Length;i++){
            nav[i].Content=IconLabel(symbols[i],labels[i],17,i==index?"AccTextBrush":"MutedBrush");
            pages[i].IsVisible=i==index;
            nav[i].HorizontalAlignment=HorizontalAlignment.Stretch;
            nav[i].HorizontalContentAlignment=HorizontalAlignment.Left;
            nav[i].MinHeight=44;
            nav[i].Foreground=Res(i==index?"AccTextBrush":"MutedBrush");
            nav[i].Background=i==index?Res("HoverBrush"):Brushes.Transparent;
        }
        SectionScroll.Offset=default;
    }
    bool _compactMini;
    void OnCompact(object? sender,RoutedEventArgs e){
        _compactMini=!_compactMini;
        SetToggle(TgCompact,TgCompactKnob,_compactMini);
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
        panel.Children.Add(metrics);
        var trend = new Polyline { Stroke=Res("AccTextBrush"), StrokeThickness=1.65, IsHitTestVisible=false };
        var chart = new Canvas { Height=36, ClipToBounds=true };
        chart.Children.Add(trend);
        var rateLabel=Text("Приём · 30 с",12,"MutedBrush");
        var history=new Queue<double>();
        var graph=new StackPanel { Spacing=3, Children={rateLabel,chart} };
        panel.Children.Add(graph);
        long prevTime=0,prevBytes=0;
        string? measuredLink=null;
        void MiniTraffic(bool connected,string? link){
            graph.IsVisible=connected && !_compactMini;
            if(!graph.IsVisible || link!=measuredLink){
                history.Clear();prevTime=0;measuredLink=link;trend.Points=new Points();
                rateLabel.Text="Приём · 30 с";
            }
            if(!graph.IsVisible || !mini.IsVisible || mini.WindowState==WindowState.Minimized)return;
            var (rx,_)=_app.Vpn.Traffic();
            long now=Environment.TickCount64,dt=now-prevTime;
            if(prevTime>0 && dt is >0 and <3000 && rx>=prevBytes){
                double rate=(rx-prevBytes)*.008/dt;
                history.Enqueue(rate);
                while(history.Count>30)history.Dequeue();
                double peak=Math.Max(.1,history.Max());
                var pts=new Points();
                int n=30-history.Count;
                foreach(double v in history)pts.Add(new Point(1+n++*Math.Max(1,chart.Bounds.Width-2)/29,34-32*v/peak));
                trend.Points=pts;
                rateLabel.Text=$"↓ {rate:0.0} Мбит/с  ·  30 с";
            } else { history.Clear();trend.Points=new Points();rateLabel.Text="Приём · 30 с"; }
            prevTime=now;prevBytes=rx;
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
            picker.IsVisible=true;
        });
        panel.Children.Add(server);panel.Children.Add(picker);
        var mode=Make("",()=>{
            if(_state is not {} s||s.Modes.Count==0)return;
            int idx=s.Modes.ToList().FindIndex(m=>m.Key==s.Mode);
            _app.Command("mode",new JsonObject{["key"]=s.Modes[(idx+1)%s.Modes.Count].Key});
        });
        var settings=Make("Настройки",()=>{mini.Close();_app.ShowWindow();OpenDlg("settings");});
        panel.Children.Add(Row("*,10,*",mode,new Border(),settings));
        string? last=null;
        void Update(){
            var s=_state??_app.StateForUi();bool on=s.State=="On";
            if(last!=s.State){
                last=s.State;power.Background=Res(on?"AccFillBrush":"HoverBrush");
                power.Content=Icons.Make("power",26,2.1,on?"PwOnIconBrush":"TextBrush");
                ToolTip.SetTip(power,on?"Отключить VPN":"Подключить VPN");
            }
            status.Text=StatusText.Text??"DanyaVPN";
            var elapsed=on?_app.TickForUi().Uptime:""; sub.Text=(s.Current?.Name??s.ServerLabel)+(string.IsNullOrEmpty(elapsed)?"":"  ·  "+elapsed);
            pin.Content=mini.Topmost?"Закреплено":"Закрепить";pin.Foreground=Res(mini.Topmost?"AccTextBrush":"MutedBrush");
            spark.IsVisible=on && _animationsEnabled && _app.Settings.OrbitMotion && mini.IsVisible;
            if(spark.IsVisible)orbitTimer.Start();else orbitTimer.Stop();
            metrics.IsVisible=!_compactMini;
            MiniTraffic(on,_app.Settings.Selected);
            values[0].Text=on&&s.Check.Ms>0?$"{s.Check.Ms} мс":"—";
            values[1].Text=on&&s.Check.Down>0?$"{s.Check.Down:0.#} Мбит/с":"—";
            values[2].Text=on&&s.Check.Up>0?$"{s.Check.Up:0.#} Мбит/с":"—";
            server.Content=Text((s.Current?.Name??s.ServerLabel)+"  ·  "+(s.Current?.Desc??"Серверы")+"   ⌄",13);
            mode.Content=s.Modes.FirstOrDefault(m=>m.Key==s.Mode)?.Title??"Маршрут";
        }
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
        PingAllBtn.IsEnabled=s.Groups.Count>0 && !s.PingingAll && checking==null;
        string caption=s.PingingAll?"Проверяю все…":checking!=null?"Проверка · "+(checking.Title.Length>12?checking.Title[..11]+"…":checking.Title):search?"Проверить все":"Измерить задержку";
        PingAllBtn.Content=IconLabel("gauge",caption,16,"TextBrush");
        ToolTip.SetTip(PingAllBtn,checking?.Title ?? (search?"Проверить все группы":"Проверить текущую группу"));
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
            t.Click+=(_,_)=>{if(_state==null)return;_viewGroup=g.Id;_focusIdx=-1;ListScroll.Offset=default;RenderGroups(_state);};
            GroupTabs.Children.Add(new Border { Child=t, BorderThickness=new Thickness(0,0,0,2),
                BorderBrush=active?Res("AccBrush"):Brushes.Transparent });
        }
    }
    void CheckVisible()
    {
        if(!string.IsNullOrWhiteSpace(SearchBox.Text)) _app.Command("pingAll");
        else if(_viewGroup!=null)_app.Command("pingGroup",new JsonObject { ["id"]=_viewGroup });
    }
}
