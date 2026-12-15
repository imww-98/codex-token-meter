using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using System.Windows.Threading;
using Microsoft.Win32;
using Path=System.IO.Path;
using Point=System.Windows.Point;
using Color=System.Windows.Media.Color;
using Forms=System.Windows.Forms;
using Drawing=System.Drawing;

[assembly: AssemblyTitle("Codex 用量计")]
[assembly: AssemblyDescription("本机 Codex 输出速度和 Token 用量浮窗")]
[assembly: AssemblyProduct("Codex 用量计")]
[assembly: AssemblyVersion("1.2.0.0")]
[assembly: AssemblyFileVersion("1.2.0.0")]

namespace CodexMeter {
    sealed partial class Program {
        const string AppName="Codex 用量计";
        const string Key=@"Local\CodexMeter_2C89D4C1_v1";
        const string RunKey=@"Software\Microsoft\Windows\CurrentVersion\Run";
        static readonly CultureInfo Inv=CultureInfo.InvariantCulture;
        static readonly string Settings=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"CodexMeter","options.ini");
        static readonly string Exe=Assembly.GetExecutingAssembly().Location;
        static readonly string[] Palette={"Ink","Sub","Teal","Blue","Orange","Card","Rim","Track","Base","Picked","Roll","Logo"};
        static readonly string[] DayColors={"19222B","526270","008465","356FCC","BA5B1C","FDFEFF","D3DEE3","E4EAEE","EBF0F3","FFFFFF","DBE6EC","D5F6EC"};
        readonly Dictionary<string,Brush> dark=new Dictionary<string,Brush>();
        Window win;
        Forms.NotifyIcon tray;
        EventWaitHandle show,quit;
        AutoResetEvent reload=new AutoResetEvent(false);
        volatile bool closing;
        bool compact,light,headless,started;
        bool moving,moved;
        int scope;
        string locked="";
        double xRight=double.NaN,yBottom=double.NaN;
        Point down,winStart;
        DateTime lastPaint;
        Data data;
        Selected selection=new Selected();
        ContextMenu menu;
        DispatcherTimer timer;
        static void Signal(string channel){
            try{using(var evt=EventWaitHandle.OpenExisting(Key+channel)){evt.Set();}}catch(WaitHandleCannotBeOpenedException){}
        }
        [STAThread]
        public static int Main(string[] args){
            bool test=args.Length>=2&&args[0]=="--render";
            bool stop=args.Contains("--exit");
            if(stop){Signal("_Quit");return 0;}
            bool first;
            using(var single=new Mutex(true,test?null:Key,out first)){
                if(!test&&!first){Signal("_Show");return 0;}
                try{
                    var app=new Application{ShutdownMode=ShutdownMode.OnMainWindowClose};
                    Program p=new Program();
                    p.headless=test;
                    p.Build();
                    if(test){p.Preview(args[1]);return 0;}
                    p.Start(app);
                    return 0;
                }catch(Exception e){
                    string error=e.ToString();
                    if(test){File.WriteAllText(Path.Combine(args[1],"error.txt"),error);return 1;}
                    MessageBox.Show("启动遇到问题，请重新打开用量计。\n"+e.GetBaseException().Message,AppName,MessageBoxButton.OK,MessageBoxImage.Warning);
                    return 1;
                }finally{if(first)single.ReleaseMutex();}
            }
        }
        T E<T>(string name)where T:class{return (T)win.FindName(name);}
        FrameworkElement El(string name){return E<FrameworkElement>(name);}
        TextBlock Txt(string name){return E<TextBlock>(name);}
        Brush B(string key){return (Brush)win.Resources[key];}
        void Tip(string name,string tip){El(name).ToolTip=tip;}
        void Build(){
            using(var stream=Assembly.GetExecutingAssembly().GetManifestResourceStream("Panel.xaml"))
                win=(Window)XamlReader.Load(stream);
            foreach(string key in Palette)dark[key]=B(key);
            if(!headless)Load();
            freeMini=compact;freeTop=win.Topmost;
            following=preferFollow&&!headless;
            if(following){compact=true;win.Topmost=true;standby=true;}
            Theme();DockTheme();UpdateView();
            E<Button>("Fold").Click+=delegate{SetCompact(true);};
            E<Button>("More").Click+=delegate{Options(El("More"));};
            E<Button>("Choose").Click+=delegate{Sessions();};
            E<Button>("Tray").Click+=delegate{Hide();};
            for(int i=0;i<3;i++){
                int tab=i;
                E<Button>("Tab"+i).Click+=delegate{scope=tab;Paint();Save();};
            }
            win.MouseRightButtonUp+=delegate(object s,MouseButtonEventArgs a){Options(null);a.Handled=true;};
            win.MouseLeftButtonDown+=BeginMove;
            win.MouseMove+=Moving;
            win.MouseLeftButtonUp+=EndMove;
            win.LostMouseCapture+=delegate{moving=false;};
            win.PreviewKeyDown+=delegate(object sender,KeyEventArgs a){
                if(a.Key==System.Windows.Input.Key.Escape){Hide();a.Handled=true;}
            };
            win.Closing+=delegate{closing=true;Save();Unwire();if(tray!=null){tray.Visible=false;tray.Dispose();}reload.Set();resume.Set();};
            win.SizeChanged+=delegate{if(started&&!headless)Position();};
            win.Loaded+=delegate{if(!headless){started=true;Position();}};
            Tip("SpeedLabel","最近一次可计时的输出，含推理和工具调用生成的 Token。\n依据本机日志估算，生成结束后更新。");
            Paint();
        }
        void Start(Application app){
            show=new EventWaitHandle(false,EventResetMode.AutoReset,Key+"_Show");
            quit=new EventWaitHandle(false,EventResetMode.AutoReset,Key+"_Quit");
            tray=new Forms.NotifyIcon{Icon=Drawing.Icon.ExtractAssociatedIcon(Exe),Visible=true,Text=AppName};
            tray.MouseClick+=delegate(object sender,Forms.MouseEventArgs a){
                if(a.Button==Forms.MouseButtons.Left)ToggleTray();
                if(a.Button==Forms.MouseButtons.Right)TrayMenu();
            };
            if(!Fits(xRight,yBottom)){
                Rect wa=SystemParameters.WorkArea;xRight=wa.Right-10;yBottom=wa.Bottom-10;
            }
            win.Left=xRight-(compact?301:372);win.Top=yBottom-(compact?72:376);
            app.MainWindow=win;
            InitializeFollow();
            started=true;
            timer=new DispatcherTimer{Interval=TimeSpan.FromMilliseconds(260)};
            timer.Tick+=delegate{
                if(quit.WaitOne(0)){win.Close();return;}
                if(show.WaitOne(0)){Restore();return;}
                if(following)FollowTick();
                if(win.IsVisible&&DateTime.Now.Subtract(lastPaint).TotalSeconds>12)Paint();
            };
            timer.Start();
            var worker=new Thread(ReadLoop){IsBackground=true,Name="Local usage reader",Priority=ThreadPriority.BelowNormal};
            worker.Start();
            if(following)FollowTick();else win.Show();
            app.Run();
            timer.Stop();show.Dispose();quit.Dispose();
        }
        void ReadLoop(){
            string root=Reader.Folder();
            var r=new Reader(root);Data last=null;
            var tracker=new SelectionTracker(root);Selected oldSelection=null;
            DateTime pollAt=DateTime.MinValue;
            var signals=new System.Threading.WaitHandle[]{reload,resume};
            bool reset=false;
            while(!closing){
                if(standby){resume.WaitOne();pollAt=DateTime.MinValue;continue;}
                try{
                    var d=last;
                    if(reset||d==null||DateTime.UtcNow>=pollAt){
                        d=r.Poll(reset);pollAt=DateTime.UtcNow.AddMilliseconds(980);
                    }
                    var current=tracker.Poll(r,d,reset);
                    if(!Object.ReferenceEquals(d,last)||!Object.ReferenceEquals(current,oldSelection)){
                        last=d;oldSelection=current;
                        win.Dispatcher.BeginInvoke(new Action(delegate{
                            if(closing)return;
                            if(selection.Id!=current.Id)locked="";
                            selection=current;
                            data=d;Paint();
                        }));
                    }
                }catch(Exception){
                    if(closing)break;
                    win.Dispatcher.BeginInvoke(new Action(delegate{
                        Txt("Warning").Text="读取用量遇到问题，正在自动重试";El("Warning").Visibility=Visibility.Visible;
                    }));
                    last=null;
                }
                int signaled=System.Threading.WaitHandle.WaitAny(signals,265);
                reset=signaled==0;
                if(signaled==1)pollAt=DateTime.MinValue;
            }
        }
        void Hide(){if(following){manualHidden=true;Withdraw();}else win.Hide();}
        void Restore(){
            if(following){manualHidden=false;FollowTick();return;}
            Position();win.Show();win.Activate();Paint();
        }
        static bool Fits(double right,double bottom){
            if(double.IsNaN(right)||double.IsNaN(bottom))return false;
            return right>SystemParameters.VirtualScreenLeft+30&&bottom>SystemParameters.VirtualScreenTop+30&&
                right<=SystemParameters.VirtualScreenLeft+SystemParameters.VirtualScreenWidth+5&&
                bottom<=SystemParameters.VirtualScreenTop+SystemParameters.VirtualScreenHeight+5;
        }
        Rect WorkArea(double x,double y){
            if(!win.IsLoaded)return SystemParameters.WorkArea;
            var src=PresentationSource.FromVisual(win);
            if(src==null||src.CompositionTarget==null)return SystemParameters.WorkArea;
            Matrix m=src.CompositionTarget.TransformToDevice;
            Drawing.Rectangle r=Forms.Screen.FromPoint(new Drawing.Point((int)(x*m.M11),(int)(y*m.M22))).WorkingArea;
            return new Rect(r.Left/m.M11,r.Top/m.M22,r.Width/m.M11,r.Height/m.M22);
        }
        void Position(){
            if(following){if(!inside)QueueFollow();return;}
            if(headless||moving||win.ActualWidth<=0)return;
            if(!Fits(xRight,yBottom)){xRight=SystemParameters.WorkArea.Right-10;yBottom=SystemParameters.WorkArea.Bottom-10;}
            double w=win.ActualWidth,h=win.ActualHeight;
            var wa=WorkArea(xRight-15,yBottom-15);
            win.Left=Math.Round(Math.Max(wa.Left-4,Math.Min(wa.Right-w+4,xRight-w)));
            win.Top=Math.Round(Math.Max(wa.Top-4,Math.Min(wa.Bottom-h+4,yBottom-h)));
        }
        void SetCompact(bool yes){
            compact=yes;
            if(!following)freeMini=yes;
            UpdateView();
            if(!headless){win.UpdateLayout();if(following)FollowTick();else Position();Save();}
        }
        void BeginMove(object sender,MouseButtonEventArgs a){
            var dep=a.OriginalSource as DependencyObject;
            while(dep!=null&&dep!=win){
                if(dep is ButtonBase)return;
                if(!(dep is Visual))return;
                dep=VisualTreeHelper.GetParent(dep);
            }
            if(!compact&&a.ClickCount==2&&El("Header").IsMouseOver){SetCompact(true);return;}
            dragBar=following&&El("DockBar").IsMouseOver;
            if(following&&!dragBar)return;
            if(dragBar)dragOrigin=dockCenter;
            down=win.PointToScreen(a.GetPosition(win));winStart=new Point(win.Left,win.Top);
            moved=false;moving=win.CaptureMouse();a.Handled=true;
        }
        void Moving(object sender,MouseEventArgs a){
            if(!moving||a.LeftButton!=MouseButtonState.Pressed)return;
            Vector delta=win.PointToScreen(a.GetPosition(win))-down;
            if(!moved&&delta.Length<4)return;
            moved=true;
            if(dragBar){MoveDock(delta);return;}
            var src=PresentationSource.FromVisual(win);
            if(src!=null)delta=src.CompositionTarget.TransformFromDevice.Transform(delta);
            win.Left=Math.Round(winStart.X+delta.X);win.Top=Math.Round(winStart.Y+delta.Y);
        }
        void EndMove(object sender,MouseButtonEventArgs a){
            if(!moving)return;moving=false;
            win.ReleaseMouseCapture();
            if(dragBar){
                dragBar=false;
                if(moved)Save();
                else if(El("DockThreadGroup").IsMouseOver&&(compact||scope!=1||locked!="")){
                    locked="";scope=1;Paint();SetCompact(false);
                }else SetCompact(!compact);
                a.Handled=true;return;
            }
            if(moved){xRight=win.Left+win.ActualWidth;yBottom=win.Top+win.ActualHeight;Position();
                xRight=win.Left+win.ActualWidth;yBottom=win.Top+win.ActualHeight;Save();}
            else if(compact)SetCompact(false);
            a.Handled=true;
        }
        void Theme(){
            for(int i=0;i<Palette.Length;i++){
                var key=Palette[i];win.Resources[key]=light?new SolidColorBrush((Color)ColorConverter.ConvertFromString("#"+DayColors[i])):dark[key];
            }
        }
        void Load(){
            try{
                if(!File.Exists(Settings))return;
                var p=File.ReadAllLines(Settings);
                if(p.Length<6)return;
                xRight=double.Parse(p[0],Inv);yBottom=double.Parse(p[1],Inv);
                compact=p[2]=="1";light=p[3]=="1";win.Topmost=p[4]!="0";scope=Math.Max(0,Math.Min(2,int.Parse(p[5],Inv)));
                if(p.Length>6)preferFollow=p[6]!="0";
                double ratio;
                if(p.Length>7&&double.TryParse(p[7],NumberStyles.Float,Inv,out ratio)&&ratio>=0&&ratio<=1)dockCenter=ratio;
            }catch{scope=0;xRight=yBottom=Double.NaN;}
        }
        void Save(){
            if(headless||!started)return;
            try{
                Directory.CreateDirectory(Path.GetDirectoryName(Settings));
                File.WriteAllLines(Settings,new[]{xRight.ToString(Inv),yBottom.ToString(Inv),(following?freeMini:compact)?"1":"0",
                    light?"1":"0",(following?freeTop:win.Topmost)?"1":"0",scope.ToString(Inv),following?"1":"0",dockCenter.ToString(Inv)});
            }catch(IOException){}catch(UnauthorizedAccessException){}
        }
        static bool AutoRun(){
            using(var k=Registry.CurrentUser.OpenSubKey(RunKey))return k!=null&&k.GetValue("CodexMeter")!=null;
        }
        void ChangeAuto(){
            try{
                bool was=AutoRun();
                using(var k=Registry.CurrentUser.CreateSubKey(RunKey)){
                    if(was)k.DeleteValue("CodexMeter",false);else k.SetValue("CodexMeter","\""+Exe+"\"");
                }
            }catch(Exception){MessageBox.Show("无法修改当前账号的启动项。",AppName);}
        }

        ContextMenu Popup(FrameworkElement anchor) {
            if(menu!=null)menu.IsOpen=false;
            var cm=new ContextMenu{PlacementTarget=anchor??win, Placement=anchor==null?PlacementMode.MousePoint:PlacementMode.Bottom,
                HasDropShadow=true,FontFamily=win.FontFamily,FontSize=12.5, MinWidth=176};
            cm.Template=(ControlTemplate)XamlReader.Parse(
                "<ControlTemplate xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation' TargetType='ContextMenu'>"+
                "<Border Background='{TemplateBinding Background}' BorderBrush='{TemplateBinding BorderBrush}' CornerRadius='11' BorderThickness='1' Padding='5'><ItemsPresenter/></Border></ControlTemplate>");
            cm.Background=B("Card");cm.BorderBrush=B("Rim");
            cm.Resources["Roll"]=B("Roll");cm.Resources["Teal"]=B("Teal");
            cm.Resources["Item"]=(ControlTemplate)XamlReader.Parse(
                "<ControlTemplate xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation' xmlns:x='http://schemas.microsoft.com/winfx/2006/xaml' TargetType='MenuItem'>"+
                "<Border x:Name='row' Background='Transparent' CornerRadius='6' Padding='9,7,16,7'><DockPanel>"+
                "<TextBlock x:Name='check' Text='✓' Width='20' Foreground='{DynamicResource Teal}' Visibility='Hidden'/>"+
                "<ContentPresenter ContentSource='Header'/></DockPanel></Border><ControlTemplate.Triggers>"+
                "<Trigger Property='IsHighlighted' Value='True'><Setter TargetName='row' Property='Background' Value='{DynamicResource Roll}'/></Trigger>"+
                "<Trigger Property='IsChecked' Value='True'><Setter TargetName='check' Property='Visibility' Value='Visible'/></Trigger>"+
                "</ControlTemplate.Triggers></ControlTemplate>");
            menu=cm;
            return cm;
        }
        void Option(ContextMenu cm,string label,bool check,Action act){
            var m=new MenuItem{Header=label,Foreground=B("Ink"),IsChecked=check,Cursor=Cursors.Hand,Template=(ControlTemplate)cm.Resources["Item"]};
            m.Click+=delegate{cm.IsOpen=false;win.Dispatcher.BeginInvoke(act);};cm.Items.Add(m);
        }
        void Split(ContextMenu cm){
            var b=new Border{Height=1,Background=B("Track"),Margin=new Thickness(7,4,7,4)};
            var m=new MenuItem{Header=b,IsEnabled=false,Height=9,Template=(ControlTemplate)XamlReader.Parse(
                "<ControlTemplate xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation' TargetType='MenuItem'><ContentPresenter ContentSource='Header'/></ControlTemplate>")};
            cm.Items.Add(m);
        }
        void Options(FrameworkElement anchor){
            var cm=Popup(anchor);
            Option(cm,compact?"展开面板":(following?"收回标题栏":"收为迷你条"),false,delegate{SetCompact(!compact);});
            Option(cm,"隐藏至托盘",false,Hide);
            Split(cm);
            Option(cm,"跟随 Codex 窗口",following,ToggleFollow);
            if(following)Option(cm,"标题栏居中",false,delegate{dockCenter=.5;FollowTick();Save();});
            else Option(cm,"窗口置顶",win.Topmost,delegate{win.Topmost=!win.Topmost;Save();});
            Option(cm,"浅色外观",light,delegate{light=!light;Theme();Paint();Save();});
            Option(cm,"登录时启动",AutoRun(),ChangeAuto);
            Split(cm);
            Option(cm,"选择会话",locked!="",delegate{if(compact)SetCompact(false);Sessions();});
            Option(cm,"重新读取用量",false,delegate{Txt("When").Text="同步中";reload.Set();});
            Option(cm,"退出用量计",false,delegate{win.Close();});
            cm.IsOpen=true;
        }
        void Sessions(){
            var cm=Popup(El("Choose"));
            Option(cm,"自动跟随当前对话",locked=="",delegate{locked="";Paint();});
            if(data!=null&&data.Threads.Count>0){
                Split(cm);
                foreach(var s in data.Threads.Take(12)){
                    var id=s.Id;
                    string text=Local(s.Time).ToString("HH:mm:ss")+"    "+s.ShortId+"    "+Short(s.Session.Total)+" Token"+(s.Id==selection.Id?"   当前":"");
                    Option(cm,text,locked==id,delegate{locked=id;if(scope==0)scope=1;Paint();});
                }
            }
            cm.IsOpen=true;
        }
        static string Num(long n){return n.ToString("N0",Inv);}
        static string Short(long n){
            string[] units={"","K","M","B","T"};
            int i=0;double v=n;
            while(v>=999.95&&i<4){v/=1000.0;i++;}
            return v.ToString(i==0?"0":(v<10?"0.##":"0.#"),Inv)+units[i];
        }
        static DateTime Local(long ms){return DateTimeOffset.FromUnixTimeMilliseconds(ms).LocalDateTime;}
        static string Stamp(long ms){return ms<=0?"—":Local(ms).ToString("MM/dd HH:mm:ss",Inv);}
        static string ModelName(string s){
            if(String.IsNullOrWhiteSpace(s))return "选择会话";
            var a=s.Split('-');
            return String.Join(" ",a.Select((v,i)=>i==0?v.ToUpperInvariant():CultureInfo.InvariantCulture.TextInfo.ToTitleCase(v)));
        }
        static string Percent(double x){return x.ToString("0.#",Inv)+"%";}
        void Value(string name,long value,bool available,int max){
            var t=Txt(name);
            var pretty=Num(value);
            t.Text=!available?"—":(pretty.Length>max?Short(value):pretty);
        }


        void Paint(){
            lastPaint=DateTime.Now;
            var d=data??new Data();
            var selected=selection.Resolve(d);
            var focus=d.Threads.FirstOrDefault(x=>x.Id==locked)??selected;
            if(focus==null||focus.Id!=locked)locked="";
            var row=focus??new Result();
            var speedSource=scope==0&&locked==""?d.All:row;
            Counts c=scope==0?d.All.Today:(scope==1?row.Session:row.Turn);
            bool summary=scope!=0&&row.IndexOnly;
            bool available=data!=null&&d.Exists&&(scope==0||focus!=null)&&(!summary||scope==1);
            E<Button>("Tab1").Content=locked!=""?"已选会话":"当前对话";
            Tip("Tab1",locked!=""?"临时查看所选会话，切换 Codex 对话后恢复自动跟随":"Codex 当前打开的本地对话，含历史累计用量");
            string time=speedSource.Time>0?Local(speedSource.Time).ToString(Local(speedSource.Time).Date==DateTime.Today?"HH:mm:ss":"MM/dd HH:mm",Inv):
                data==null?"同步中":"等待中";
            Txt("When").Text=time;
            bool active=speedSource.Time>0&&(DateTime.Now-Local(speedSource.Time)).TotalSeconds<65;
            E<Ellipse>("Dot").Fill=B(active?"Teal":"Sub");
            Tip("Live","用量记录更新于 "+Stamp(speedSource.Time)+"\n每秒检查新增记录，空闲时保留上次读数");
            Txt("Model").Text=(locked!=""?"锁定 · "+row.ShortId+"   ":"")+ModelName(row.Model);
            Tip("Choose",focus==null?"等待选中本地对话":(locked!=""?"临时查看":"当前对话")+"  ·  "+row.ShortId+"\n"+ModelName(row.Model)+"  ·  "+Num(row.Session.Total)+" Token\n点击可临时查看其他会话");
            var samples=speedSource.Samples;
            Sample sample=samples.LastOrDefault();
            Txt("SpeedLabel").Text=sample!=null&&speedSource.Time-sample.Time>1500?
                "上次测速  "+Local(sample.Time).ToString("HH:mm:ss",Inv):"最近输出速度";
            string rate=sample==null?"—":sample.Rate.ToString(sample.Rate>=100?"0":"0.0",Inv);
            Txt("Speed").Text=rate;Txt("TinySpeed").Text=rate;
            Txt("Speed").FontSize=rate.Length>4?31:39;
            string speedTip=sample==null?"等待带有起止时间的输出记录":Stamp(sample.Time)+"  ·  "+ModelName(sample.Model)+
                "\n"+Num(sample.Tokens)+" 输出 Token ÷ "+(sample.Ms/1000.0).ToString("0.000",Inv)+" 秒"+
                "\n含推理，按最近一次可计时的生成估算，完成后更新";
            Tip("SpeedBox",speedTip);
            Tip("SpeedLabel",speedTip);
            for(int i=0;i<3;i++){
                Button b=E<Button>("Tab"+i);
                b.Background=i==scope?B("Picked"):Brushes.Transparent;b.Foreground=B(i==scope?"Ink":"Sub");
                b.FontWeight=i==scope?FontWeights.SemiBold:FontWeights.Normal;
            }
            Value("Total",c.Total,available,13);
            if(available&&summary)Txt("Total").Text="≈"+Txt("Total").Text;
            Value("Cached",c.Cached,available&&!summary,12);Value("Input",c.Uncached,available&&!summary,12);Value("Output",c.Output,available&&!summary,10);
            Txt("Hit").Text="命中率 "+(available&&c.Input>0?Percent(c.Hit):"—");
            string detail=scope==0?d.Day.ToString("MM/dd",Inv)+"  全部会话  ·  "+Num(d.All.N)+" 次请求":
                ((scope==1?"会话累计":"最近一轮")+"  ·  "+row.ShortId);
            detail+="\n"+Num(c.Input)+" 输入 ＋ "+Num(c.Output)+" 输出 ＝ "+Num(c.Total)+" Token\n输入包含缓存命中，统计值不等于账单金额";
            Tip("TotalBox",available?detail:"等待本机用量记录");
            Tip("Hit","命中率 = 缓存命中 ÷ 全部输入\n"+Num(c.Cached)+" / "+Num(c.Input));
            Tip("CacheBox","缓存命中  "+Num(c.Cached)+" Token");
            Tip("InBox","未缓存输入  "+Num(c.Uncached)+" Token");
            Tip("OutBox","输出  "+Num(c.Output)+" Token，其中推理 "+Num(c.Reason)+" Token");
            DrawBars(c);DrawPlot(samples);DrawLimits(d);
            if(!available||summary){
                string why=summary?"会话索引参考值，暂无完整的输入、输出和本轮明细":Waiting();
                foreach(var id in new[]{"TotalBox","InBox","OutBox","CacheBox","Hit","Bar"})Tip(id,why);
            }
            Txt("TinyToday").Text=d.Exists?Short(d.All.Today.Total):"—";
            DockValues(selected);
            Tip("Mini","今日 "+Num(d.All.Today.Total)+" Token  ·  "+time+"\n"+speedTip+"\n单击展开，拖动移动，右键设置");
            if(tray!=null){
                string tx=AppName+"   "+rate+" tok/s\n今日 "+Short(d.All.Today.Total)+"   "+Txt("TinyName").Text+" "+Txt("TinyLimit").Text;
                if(tx.Length<63)tray.Text=tx;
            }
            string warning=d.Error;
            if(data!=null&&!d.Exists)warning="等待本机 Codex 会话目录";
            if(d.Skips>0)warning="有 "+d.Skips+" 条记录无法解析，统计可能不完整";
            Txt("Warning").Text=warning;
            El("Warning").Visibility=warning.Length>0?Visibility.Visible:Visibility.Collapsed;
        }
        void DrawBars(Counts c){
            var b=E<Canvas>("Bar");
            b.Children.Clear();long[] values={c.Cached,c.Uncached,c.Output};
            string[] names={"Teal","Blue","Orange"};
            if(c.Total<=0)return;
            double x=0;
            int remain=values.Count(v=>v>0);
            long left=values.Sum();
            for(int i=0;i<3;i++){
                if(values[i]<=0)continue;
                remain--;
                double dx=Math.Max(3,Math.Min(312-x-5*remain,(312-x)*values[i]/left));
                var seg=new Border{Width=dx,Height=6,CornerRadius=new CornerRadius(Math.Min(dx/2,3)),Background=B(names[i])};
                Canvas.SetLeft(seg,x);b.Children.Add(seg);x+=dx+2;left-=values[i];
            }
            b.ToolTip="缓存命中 "+Percent(100.0*c.Cached/c.Total)+"   ·   未缓存输入 "+Percent(100.0*c.Uncached/c.Total)+
                "   ·   输出 "+Percent(100.0*c.Output/c.Total)+"\n极小分段保留最小可见宽度";
        }
        void DrawPlot(List<Sample> list){
            var cv=E<Canvas>("Plot");cv.Children.Clear();
            var series=list.Skip(Math.Max(0,list.Count-20)).ToArray();
            var axis=new Line{X1=3,X2=147,Y1=43,Y2=43,Stroke=B("Rim"),StrokeDashArray=new DoubleCollection{2,3}};
            cv.Children.Add(axis);
            if(series.Length==0){cv.ToolTip="等待带时间记录的输出";return;}
            double lo=series.Min(s=>s.Rate),hi=series.Max(s=>s.Rate);
            double pad=Math.Max(1.5,(hi-lo)*.18);
            lo=Math.Max(0,lo-pad);hi+=pad;
            var pts=new List<Point>();
            for(int i=0;i<series.Length;i++)
                pts.Add(new Point(146-(series.Length-1-i)*142.0/19,42-(series[i].Rate-lo)*39/(hi-lo)));
            var path=new PathFigure{StartPoint=pts[0]};
            for(int i=1;i<pts.Count;i++){
                var a=pts[i-1];var b=pts[i];var half=(a.X+b.X)/2;
                path.Segments.Add(new BezierSegment(new Point(half,a.Y),new Point(half,b.Y),b,true));
            }
            var fill=path.Clone();var to=pts.Last();
            fill.Segments.Add(new LineSegment(new Point(to.X,47),true));fill.Segments.Add(new LineSegment(new Point(pts[0].X,47),true));fill.IsClosed=true;
            Color color=((SolidColorBrush)B("Teal")).Color;
            var grad=new LinearGradientBrush(Color.FromArgb(88,color.R,color.G,color.B),Color.FromArgb(0,color.R,color.G,color.B),90);
            cv.Children.Add(new System.Windows.Shapes.Path{Data=new PathGeometry(new[]{fill}),Fill=grad});
            cv.Children.Add(new System.Windows.Shapes.Path{Data=new PathGeometry(new[]{path}),Stroke=B("Teal"),StrokeThickness=1.8,StrokeLineJoin=PenLineJoin.Round,StrokeStartLineCap=PenLineCap.Round});
            foreach(int size in new[]{12,6}){
                var p=new Ellipse{Width=size,Height=size,Fill=B("Teal"),Opacity=size==6?1:.22};
                Canvas.SetLeft(p,to.X-size*.5);Canvas.SetTop(p,to.Y-size*.5);cv.Children.Add(p);
            }
            double avg=series.Sum(s=>s.Tokens)*1000.0/series.Sum(s=>s.Ms);
            string summary="近 "+series.Length+" 次可计时输出  ·  均速 "+avg.ToString("0.0",Inv)+" tok/s";
            cv.ToolTip=summary;
            for(int i=0;i<pts.Count;i++){
                var s=series[i];var hover=new Border{Width=7.5,Height=50,Background=Brushes.Transparent};
                hover.ToolTip=Stamp(s.Time)+"  ·  "+s.Rate.ToString("0.0",Inv)+" tok/s\n"+summary;
                ToolTipService.SetInitialShowDelay(hover,130);
                Canvas.SetLeft(hover,pts[i].X-3.75);cv.Children.Add(hover);
            }
        }
        void DrawLimits(Data d){
            var box=E<StackPanel>("Quotas");box.Children.Clear();
            var limits=d.Limits.OrderBy(x=>x.Minutes).ToList();
            var mini=limits.FirstOrDefault(q=>!q.Expired&&q.Minutes==10080)??limits.FirstOrDefault(q=>!q.Expired);
            Txt("TinyLimit").Text=mini==null?"—":Percent(mini.Remaining);
            Txt("TinyName").Text=mini==null?"剩余":mini.Minutes==10080?"周剩余":mini.Minutes==300?"5h 剩余":"剩余";
            if(limits.Count==0)limits.Add(null);
            foreach(var limit in limits){
                bool ok=limit!=null&&!limit.Expired;
                var grid=new Grid{Height=21,Margin=new Thickness(0,box.Children.Count>0?10:0,0,0),Background=Brushes.Transparent};
                var left=new StackPanel{Orientation=Orientation.Horizontal,HorizontalAlignment=HorizontalAlignment.Left,VerticalAlignment=VerticalAlignment.Center};
                string label=limit==null?"额度剩余":limit.Label+"剩余";
                left.Children.Add(new TextBlock{Text=label,VerticalAlignment=VerticalAlignment.Center,FontSize=12.5});
                Brush color=B(ok&&limit.Remaining<=15?"Orange":"Teal");
                left.Children.Add(new TextBlock{Text=ok?Percent(limit.Remaining):"—",FontSize=15.5,
                    FontFamily=new FontFamily("Segoe UI Semibold"),Foreground=color,Margin=new Thickness(7,-1,0,0),VerticalAlignment=VerticalAlignment.Center});
                string reset=limit==null?(data==null?"正在读取本机记录":"等待额度记录"):
                    (limit.Expired?"已到重置时间，等待更新":(limit.Reset>0?limit.ResetTime.ToString("MM/dd HH:mm",Inv)+" 重置":""));
                grid.Children.Add(left);
                grid.Children.Add(new TextBlock{Text=reset,Foreground=B("Sub"),VerticalAlignment=VerticalAlignment.Center,HorizontalAlignment=HorizontalAlignment.Right,FontSize=11.5});
                box.Children.Add(grid);
                var track=new Grid{Height=5,Margin=new Thickness(0,8,0,0)};
                track.Children.Add(new Border{CornerRadius=new CornerRadius(2.5),Background=B("Track")});
                if(ok)track.Children.Add(new Border{CornerRadius=new CornerRadius(2.5),Width=312*limit.Remaining/100,
                    Background=color,HorizontalAlignment=HorizontalAlignment.Left});
                box.Children.Add(track);
                string tip="Codex 账号额度快照  ·  "+Stamp(d.LimitAt)+"\n来自本机最近一次额度记录，实际剩余额度以官方显示为准";
                grid.ToolTip=track.ToolTip=tip;
            }
        }
        void Render(string file){
            var root=(FrameworkElement)win.Content;
            root.InvalidateMeasure();
            foreach(var node in new[]{"Shell","Main","Mini"})El(node).InvalidateMeasure();
            ((Grid)E<Border>("Shell").Child).InvalidateMeasure();
            root.Measure(new Size(double.PositiveInfinity,double.PositiveInfinity));
            var size=root.DesiredSize;root.Arrange(new Rect(size));
            root.UpdateLayout();
            root.InvalidateMeasure();
            root.Measure(new Size(double.PositiveInfinity,double.PositiveInfinity));
            size=root.DesiredSize;root.Arrange(new Rect(size));
            var bmp=new RenderTargetBitmap((int)Math.Ceiling(size.Width*2),(int)Math.Ceiling(size.Height*2),192,192,PixelFormats.Pbgra32);
            bmp.Render(root);
            var enc=new PngBitmapEncoder();enc.Frames.Add(BitmapFrame.Create(bmp));
            using(var stream=File.Create(file))enc.Save(stream);
        }
        void Preview(string dir){
            string root=Reader.Folder();var reader=new Reader(root);
            data=reader.Poll(false);var actual=data;
            selection=new SelectionTracker(root).Poll(reader,data,true);
            Paint();Render(Path.Combine(dir,"panel.png"));
            scope=1;light=true;Theme();Paint();Render(Path.Combine(dir,"day.png"));
            scope=0;light=false;Theme();Paint();SetCompact(true);Render(Path.Combine(dir,"mini.png"));
            SetCompact(false);data=new Data{Exists=true,Day=DateTime.Today};Paint();Render(Path.Combine(dir,"empty.png"));
            data=actual;following=true;compact=true;UpdateView();Paint();
            BarSize(4);Render(Path.Combine(dir,"bar.png"));
            BarSize(2);Render(Path.Combine(dir,"narrow.png"));
            BarSize(4);SetCompact(false);scope=1;Paint();Render(Path.Combine(dir,"details.png"));
            var cm=Popup(null);Option(cm,"测试",true,delegate{});Split(cm);
        }
    }
}
