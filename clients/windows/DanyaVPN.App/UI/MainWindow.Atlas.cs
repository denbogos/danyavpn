using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Threading;

namespace DanyaVPN.UI;

public partial class MainWindow
{
    // Natural Earth land (world-atlas 2.0.2), orthographic view centred on 20°E / 6°N.
    // Moscow is a fixed illustration origin, not a device location.
    sealed record City(string Name,string Country,double Lon,double Lat);
    static readonly City[] Locations = [
        new("Амстердам","Нидерланды",4.90,52.37), new("Рига","Латвия",24.11,56.95),
        new("Стокгольм","Швеция",18.07,59.33), new("Франкфурт","Германия",8.68,50.11),
        new("Вена","Австрия",16.37,48.21), new("Париж","Франция",2.35,48.86),
        new("Хельсинки","Финляндия",24.94,60.17),new("Лондон","Великобритания",-.13,51.51),
        new("Дублин","Ирландия",-6.26,53.35),new("Копенгаген","Дания",12.57,55.68),
        new("Прага","Чехия",14.44,50.08),new("Стамбул","Турция",28.98,41.01),
        new("Варшава","Польша",21.01,52.23),new("Берлин","Германия",13.41,52.52),
        new("Лос Анджелес","США",-118.24,34.05),new("Хабаровск","Россия",135.07,48.48)
    ];
    readonly record struct Reading(long At,double Value);
    readonly List<Reading> _rates=[], _delays=[];
    bool _receive, _probing;
    long _lastRate,_rxBytes,_lastProbe;
    DateTime? _session,_seenCheck;
    CancellationTokenSource? _pendingProbe;
    string _mapKey="";
    Point _from,_dest,_pin;
    long _routeStart;
    static readonly Point Moscow=new(262.1,88.6);
    static Point Project(City city)
    {
        double d=Math.PI/180,lon=(city.Lon-20)*d,lat=city.Lat*d;
        return new Point(210+306*Math.Cos(lat)*Math.Sin(lon),
           323-306*(Math.Cos(6*d)*Math.Sin(lat)-Math.Sin(6*d)*Math.Cos(lat)*Math.Cos(lon)));
    }
    void AttachReflection(Border card, Border layer)
    {
        var glow = new RadialGradientBrush {
            RadiusX = new RelativeScalar(180, RelativeUnit.Absolute),
            RadiusY = new RelativeScalar(155, RelativeUnit.Absolute),
            GradientStops = new GradientStops {
                new GradientStop(Color.FromArgb(21,190,244,249),0),
                new GradientStop(Color.FromArgb(0,190,244,249),1)
            }
        };
        card.PointerMoved += (_,e) => {
            if (!CanAnimate || !_app.Settings.OrbitMotion) { layer.Background=null; return; }
            var p=e.GetPosition(card);
            glow.Center=glow.GradientOrigin=new RelativePoint(p.X,p.Y,RelativeUnit.Absolute);
            layer.Background=glow;
        };
        card.PointerExited += (_,_) => layer.Background=null;
    }
    void InitAtlas()
    {
        SizeChanged+=(_,_)=>Avalonia.Threading.Dispatcher.UIThread.Post(()=>{if(_state is {} current)FitAtlas(current);});
        AttachReflection(ConnCard,ConnReflection);
        AttachReflection(RoutingCard,RoutingReflection);
        AttachReflection(PlotCard,MapReflection);
        Plot.SizeChanged+=(_,_)=>DrawSeries();
        Plot.PointerMoved+=(_,e)=>DrawSeries(e.GetPosition(Plot).X);
        Plot.PointerExited+=(_,_)=>DrawSeries();
        _stars.Tick+=(_,_)=>AnimateRoute();
        _tickTimer.Tick+=(_,_)=>{if(AtlasGraph.IsVisible) DrawSeries();};
        Closed+=(_,_)=>_pendingProbe?.Cancel();
    }
    void FitAtlas(UiState s){
        var group = s.Groups.FirstOrDefault(g=>g.Id==_viewGroup) ?? s.Groups.FirstOrDefault();
        bool fewServers = group?.All.Count is 1 or 2 && string.IsNullOrWhiteSpace(SearchBox.Text);
        PlotCard.Height = fewServers ? Math.Clamp(Math.Min(Bounds.Height - (group?.All.Count==1 ? 347 : 406), Bounds.Width < 990 ? 171 : 380), 171, 380) : Bounds.Height>610 && Bounds.Width>=990 ? 207 : 171;
    }
    void RenderAtlas(UiState s)
    {
        bool on=s.State=="On", live=on && s.Health.State=="Ok";
        if(!on || _session!=_app.Vpn.Since){
            _session=_app.Vpn.Since;_seenCheck=null;_lastRate=_lastProbe=0;
            _rates.Clear();_delays.Clear();_pendingProbe?.Cancel();
            if(AtlasGraph.IsVisible)SetGraph(false);
        }
        if(live && s.Check.Ms>0 && _app.Vpn.CheckedAt is DateTime check && check!=_seenCheck){
            _seenCheck=check;
            var age=(long)Math.Max(0,(DateTime.Now-check).TotalMilliseconds);
            if(age<60000)_delays.Add(new(Environment.TickCount64-age,s.Check.Ms));
        }
        AtlasCaption.Text=live?"Выход через VPN":on?s.Health.Title:s.State=="Connecting"?"Подключение…":"Выбранный сервер";
        string key=s.ServerFlag+"|"+s.ServerLabel+"|"+s.Current?.Desc;
        if(key!=_mapKey){
            _mapKey=key;
            string label=s.ServerLabel.Replace('-',' ');
            City? city=Locations.FirstOrDefault(c=>label.Contains(c.Name,StringComparison.OrdinalIgnoreCase));
            bool approximate=city==null && (s.ServerFlag=="🇳🇱" || label.Contains("HostSailor",StringComparison.OrdinalIgnoreCase));
            if(approximate)city=Locations[0];
            Point p=city==null?default:Project(city);
            bool visible=city!=null && p.X>95 && p.X<370 && p.Y<154 && Math.Abs(city.Lon-20)<90;
            AtlasName.Text=city?.Country ?? (string.IsNullOrEmpty(s.ServerLabel)?"Сервер":s.ServerLabel);
            PlaceFlag.IsVisible=!string.IsNullOrEmpty(s.ServerFlag);
            PlaceFlag.Content=PlaceFlag.IsVisible?new FlagBadge(s.ServerFlag,25,17):null;
            CityName.Text=approximate?"≈ Амстердам":city?.Name??"";
            ToolTip.SetTip(AtlasButton,(approximate?"Точка в Нидерландах ориентировочная. ":visible?"Схема по названию профиля. ":"Город вне карты или неизвестен. ")+"Москва — условная точка отправления. Нажмите для графика.");
            AtlasTarget.IsVisible=CityName.IsVisible=visible;
            _from=_pin==default || !visible?p:_pin;
            _dest=visible?p:default;
            _routeStart=Environment.TickCount64;
            AtlasArc.Data=null;
            if(visible)PlacePin(_from);
            else _pin=default;
        }
        AtlasProto.Text=(s.Current?.Desc??"")+(live && s.Check.Ms>0?$"  ·  {s.Check.Ms} мс":"");
        AtlasOrigin.IsVisible=OriginText.IsVisible=AtlasArc.IsVisible=live && AtlasTarget.IsVisible;
        AtlasGlow.IsVisible=AtlasArc.IsVisible; AtlasLight.IsVisible=AtlasArc.IsVisible && _stars.IsEnabled;
        AnimateRoute();
    }
    void PlacePin(Point p)
    {
        _pin=p;
        Canvas.SetLeft(AtlasTarget,p.X-7.5);Canvas.SetTop(AtlasTarget,p.Y-7.5);
        Canvas.SetLeft(CityName,p.X-155);Canvas.SetTop(CityName,p.Y-9);
        var path=new StreamGeometry();
        using(var g=path.Open()){
            g.BeginFigure(Moscow,false);g.QuadraticBezierTo(Bend(p),p);g.EndFigure(false);
        }
        AtlasArc.Data=path; AtlasGlow.Data=path;
    }
    static Point Bend(Point end)=>new((Moscow.X+end.X)/2,Math.Max(12,Math.Min(Moscow.Y,end.Y)-42-.48*Math.Abs(Moscow.X-end.X)));
    void AnimateRoute()
    {
        if(!AtlasButton.IsVisible || !AtlasTarget.IsVisible || !PlotCard.IsVisible)return;
        long now=Environment.TickCount64;
        double f=_stars.IsEnabled?Math.Clamp((now-_routeStart)/820d,0,1):1;
        double k=f*f*(3-2*f);
        if(_pin!=_dest)PlacePin(f>=1?_dest:new Point(_from.X+(_dest.X-_from.X)*k,_from.Y+(_dest.Y-_from.Y)*k));
        if(!AtlasLight.IsVisible)return;
        double t=(now%3800)/3800d,u=1-t;
        AtlasLight.Opacity=Math.Min(1,Math.Min(t,u)*10);
        Point m=Bend(_pin);
        Canvas.SetLeft(AtlasLight,u*u*Moscow.X+2*t*u*m.X+t*t*_pin.X-3);
        Canvas.SetTop(AtlasLight,u*u*Moscow.Y+2*t*u*m.Y+t*t*_pin.Y-3);
    }
    void OnAtlasPlot(object? sender,RoutedEventArgs e)=>SetGraph(true);
    void OnAtlasBack(object? sender,RoutedEventArgs e)=>SetGraph(false);
    void OnLatencyChart(object? sender,RoutedEventArgs e){_receive=false;SetGraph(true);}
    void OnReceiveChart(object? sender,RoutedEventArgs e){_receive=true;SetGraph(true);}
    void SetGraph(bool open)
    {
        bool changed=AtlasGraph.IsVisible!=open;
        AtlasGraph.IsVisible=open;AtlasButton.IsVisible=!open;
        if(changed && CanAnimate && _app.Settings.OrbitMotion){
            Control target=open?AtlasGraph:AtlasButton;
            target.Transitions=null;
            target.Opacity=.16;
            target.RenderTransform=new Avalonia.Media.TranslateTransform(0,5);
            long start=Environment.TickCount64;
            var fade=new Avalonia.Threading.DispatcherTimer{Interval=TimeSpan.FromMilliseconds(16)};
            fade.Tick+=(_,_)=>{
                double f=Math.Clamp((Environment.TickCount64-start)/245d,0d,1d);
                double tail=Math.Pow(1-f,3);
                target.Opacity=1-.84*tail;
                if(target.RenderTransform is Avalonia.Media.TranslateTransform move)move.Y=5*tail;
                if(f>=1 || !target.IsVisible){fade.Stop();target.Opacity=1;target.RenderTransform=null;}
            };
            fade.Start();
        }
        if(!open || _receive)_pendingProbe?.Cancel();
        if(!open)return;
        LatencyChoice.Background=Res(_receive?"TileBrush":"SegActiveBgBrush");
        ReceiveChoice.Background=Res(!_receive?"TileBrush":"SegActiveBgBrush");
        DrawSeries();
        if(!_receive)PollDelay();
    }
    async void PollDelay()
    {
        if(_probing || _receive || !AtlasGraph.IsVisible || !IsVisible || WindowState==WindowState.Minimized ||
           _app.Vpn.TestSocksPort!=0 || _app.Vpn.State!=VpnState.On || _state?.Check.Speeding!=false ||
           Environment.TickCount64-_lastProbe<5000)return;
        _lastProbe=Environment.TickCount64;_probing=true;
        using var cancel=new CancellationTokenSource(TimeSpan.FromSeconds(5));
        _pendingProbe=cancel;
        try{
            var at=_app.Vpn.Since;
            var result=await Probe.LinkHealth(XrayConfig.SpdPort,cancel.Token);
            if(!cancel.IsCancellationRequested && at!=null && at==_app.Vpn.Since && _app.Vpn.State==VpnState.On)
                _delays.Add(new(Environment.TickCount64,result.Ms>0?result.Ms:double.NaN));
        }catch(OperationCanceledException){}catch(Exception ex){System.Diagnostics.Debug.WriteLine(ex.Message);}
        finally{_pendingProbe=null;_probing=false;}
    }
    void Sample()
    {
        if(_session==null || !PlotCard.IsVisible || _app.Vpn.State!=VpnState.On)return;
        long now=Environment.TickCount64;
        var (rx,_)=_app.Vpn.Traffic();
        long dt=now-_lastRate;
        if(dt>0 && dt<3500 && _lastRate>0 && rx>=_rxBytes)
            _rates.Add(new(now,(rx-_rxBytes)*0.008/dt));
        _rxBytes=rx;_lastRate=now;
        _rates.RemoveAll(x=>now-x.At>60000);
        _delays.RemoveAll(x=>now-x.At>60000);
        PollDelay();
    }
    void DrawSeries(double? hover=null)
    {
        if(!AtlasGraph.IsVisible)return;
        long now=Environment.TickCount64;
        double w=Plot.Bounds.Width-10;
        if(w<10)return;
        var series=(_receive?_rates:_delays).Where(x=>now-x.At<=60000).OrderBy(x=>x.At).ToList();
        var valid=series.Where(x=>double.IsFinite(x.Value)).ToList();
        Guide.IsVisible=false;TipDot.IsVisible=false;
        Trace.Data=Wash.Data=null;
        if(valid.Count==0){
            Rate.Text="—";Peak.Text=series.Count>0?"Нет ответа":_session==null?"Нет данных":"Собираю данные…";return;
        }
        double maximum=valid.Max(x=>x.Value),minimum=valid.Min(x=>x.Value);
        double bottom=_receive?0:Math.Max(0,minimum-5);
        double range=Math.Max(_receive ? 0.1 : 15,maximum-bottom);
        double X(Reading v)=>5+w*(1-(now-v.At)/60000d);
        double Y(Reading v)=>67-(v.Value-bottom)/range*58;
        string FmtValue(double v)=>double.IsNaN(v)?"—":_receive?$"{v:0.##} Мбит/с":$"{v:0} мс";
        var chosen=hover.HasValue?series.MinBy(x=>Math.Abs(X(x)-hover.Value)):series[^1];
        Rate.Text=FmtValue(chosen.Value);
        Peak.Text=hover.HasValue?$"{(now-chosen.At)/1000} с назад":double.IsNaN(chosen.Value)?"Нет ответа":"Пик "+FmtValue(maximum);
        if(hover.HasValue){Guide.IsVisible=true;Canvas.SetLeft(Guide,X(chosen));}
        var tint=_receive?Color.Parse("#82B9FF"):Color.Parse("#56D6B0");
        Trace.Stroke=TipDot.Fill=new SolidColorBrush(tint);
        Wash.Fill=new LinearGradientBrush{StartPoint=new RelativePoint(0,0,RelativeUnit.Relative),EndPoint=new RelativePoint(0,1,RelativeUnit.Relative),
            GradientStops=new GradientStops{new(Color.FromArgb(95,tint.R,tint.G,tint.B),0),new(Color.FromArgb(0,tint.R,tint.G,tint.B),1)}};
        var stroke=new StreamGeometry();var fill=new StreamGeometry();
        using(var line=stroke.Open())using(var area=fill.Open()){
            Point last=default;long prev=0;double start=0;
            void End(){
                if(prev==0)return;
                line.EndFigure(false);area.LineTo(new Point(last.X,76));area.LineTo(new Point(start,76));area.EndFigure(true);prev=0;
            }
            foreach(var sample in series){
                if(!double.IsFinite(sample.Value)){End();continue;}
                if(sample.At-prev>(_receive?3500:11000))End();
                Point p=new(X(sample),Y(sample));
                if(prev==0){line.BeginFigure(p,false);area.BeginFigure(p,true);start=p.X;}
                else{
                    double mid=(last.X+p.X)/2;
                    var a=new Point(mid,last.Y);var b=new Point(mid,p.Y);
                    line.CubicBezierTo(a,b,p);area.CubicBezierTo(a,b,p);
                }
                last=p;prev=sample.At;
            }
            End();
        }
        Trace.Data=stroke;Wash.Data=fill;
        if(double.IsFinite(chosen.Value)){
            TipDot.IsVisible=true;Canvas.SetLeft(TipDot,X(chosen)-3.5);Canvas.SetTop(TipDot,Y(chosen)-3.5);
        }
    }
}
