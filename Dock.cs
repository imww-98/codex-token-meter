using System;
using System.Text;
using System.Linq;
using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Threading;
using System.Windows.Media;
using System.Windows.Input;
using Microsoft.Win32;
using Forms=System.Windows.Forms;

namespace CodexMeter {
    sealed partial class Program {
        [StructLayout(LayoutKind.Sequential)]
        struct Frame {public int Left, Top, Right, Bottom;}
        delegate void EventSink(IntPtr hook,uint code,IntPtr window,int obj,int child,uint thread,uint time);
        [DllImport("user32.dll")] static extern IntPtr GetForegroundWindow();
        [DllImport("user32.dll")] static extern bool GetWindowRect(IntPtr window,out Frame rect);
        [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr window,out uint pid);
        [DllImport("user32.dll",CharSet=CharSet.Unicode)] static extern int GetClassName(IntPtr window,StringBuilder buf,int length);
        [DllImport("user32.dll")] static extern bool IsWindowVisible(IntPtr window);
        [DllImport("user32.dll")] static extern bool IsIconic(IntPtr window);
        [DllImport("user32.dll")] static extern bool IsZoomed(IntPtr window);
        [DllImport("user32.dll")] static extern uint GetDpiForWindow(IntPtr window);
        [DllImport("user32.dll")] static extern bool IsWindow(IntPtr window);
        [DllImport("user32.dll")] static extern short GetAsyncKeyState(int code);
        [DllImport("user32.dll")] static extern IntPtr SetWinEventHook(uint lo,uint hi,IntPtr dll,EventSink sink,uint process,uint thread,uint flags);
        [DllImport("user32.dll")] static extern bool UnhookWinEvent(IntPtr hook);
        [DllImport("dwmapi.dll")] static extern int DwmGetWindowAttribute(IntPtr window,int attr,out Frame frame,int bytes);
        [DllImport("dwmapi.dll",EntryPoint="DwmGetWindowAttribute")] static extern int GetCloak(IntPtr window,int attr,out int value,int bytes);
        IntPtr myHandle,host,focusHook,locationHook;
        IntPtr lastCandidate;
        uint lastPid;
        bool known,queued,inside,reposition,manualHidden,dragBar,following,freeMini,freeTop=true;
        bool preferFollow=true;
        volatile bool standby;
        double dockCenter=.5,dragOrigin;
        int band=-1;
        EventSink sink;
        DispatcherTimer outsideTimer;
        DateTime ignoreUntil;
        readonly System.Threading.AutoResetEvent resume=new System.Threading.AutoResetEvent(false);
        static bool TargetProcess(IntPtr hwnd,uint pid){
            var cl=new StringBuilder(64);
            if(GetClassName(hwnd,cl,cl.Capacity)<1||cl.ToString()!="Chrome_WidgetWin_1")return false;
            try{
                using(var proc=Process.GetProcessById((int)pid)){
                    if(proc.ProcessName.Equals("Codex",StringComparison.OrdinalIgnoreCase))return true;
                    if(!proc.ProcessName.Equals("ChatGPT",StringComparison.OrdinalIgnoreCase))return false;
                    var path=proc.MainModule.FileName;
                    return path.IndexOf(@"\OpenAI.Codex_",StringComparison.OrdinalIgnoreCase)>=0||
                        path.IndexOf(@"\Codex\",StringComparison.OrdinalIgnoreCase)>=0;
                }
            }catch{return false;}
        }
        bool Recognize(IntPtr hwnd){
            if(hwnd==IntPtr.Zero||hwnd==myHandle)return false;
            uint pid;GetWindowThreadProcessId(hwnd,out pid);
            if(lastCandidate!=hwnd||pid!=lastPid){
                lastCandidate=hwnd;lastPid=pid;known=TargetProcess(hwnd,pid);
            }
            return known;
        }
        static bool GetFrame(IntPtr target,out Frame f){
            f=new Frame();
            if(target==IntPtr.Zero||!IsWindow(target)||!IsWindowVisible(target)||IsIconic(target))return false;
            int flags;
            if(GetCloak(target,14,out flags,4)==0&&flags!=0)return false;
            if(DwmGetWindowAttribute(target,9,out f,16)!=0&&!GetWindowRect(target,out f))return false;
            return f.Right-f.Left>=320&&f.Bottom-f.Top>=140;
        }
        void InitializeFollow(){
            myHandle=new WindowInteropHelper(win).EnsureHandle();
            var source=HwndSource.FromHwnd(myHandle);
            source.AddHook(WindowMessage);
            sink=WindowEvent;
            outsideTimer=new DispatcherTimer{Interval=TimeSpan.FromMilliseconds(38)};
            outsideTimer.Tick+=delegate{
                if(!following||compact||!win.IsVisible){outsideTimer.Stop();return;}
                if((menu!=null&&menu.IsOpen)||moving||DateTime.UtcNow<ignoreUntil)return;
                if(!win.IsMouseOver&&(GetAsyncKeyState(1)<0||GetAsyncKeyState(2)<0))SetCompact(true);
            };
            if(following)Wire();
        }
        IntPtr WindowMessage(IntPtr h,int msg,IntPtr w,IntPtr l,ref bool handled){
            // MA_NOACTIVATE keeps text input and focus in the desktop client.
            if(following&&msg==0x0021){handled=true;return new IntPtr(3);}
            if(following&&(msg==0x02E0||msg==0x007E||msg==0x001A))QueueFollow();
            return IntPtr.Zero;
        }
        void Wire(){
            if(focusHook==IntPtr.Zero&&sink!=null)
                focusHook=SetWinEventHook(3,3,IntPtr.Zero,sink,0,0,2);
        }
        void BindHost(IntPtr h){
            if(h==host)return;
            if(locationHook!=IntPtr.Zero){UnhookWinEvent(locationHook);locationHook=IntPtr.Zero;}
            host=h;
            if(h!=IntPtr.Zero&&sink!=null){
                uint pid;GetWindowThreadProcessId(h,out pid);
                if(pid!=0)locationHook=SetWinEventHook(0x800B,0x800B,IntPtr.Zero,sink,pid,0,2);
            }
        }
        void Unwire(){
            BindHost(IntPtr.Zero);
            if(focusHook!=IntPtr.Zero){UnhookWinEvent(focusHook);focusHook=IntPtr.Zero;}
            if(outsideTimer!=null)outsideTimer.Stop();
        }
        void WindowEvent(IntPtr hook,uint code,IntPtr hwnd,int obj,int child,uint thread,uint time){
            if(!following||closing)return;
            if(code==3||(hwnd==host&&obj==0&&child==0))QueueFollow();
        }
        void QueueFollow(){
            if(queued||closing||headless||!following)return;
            queued=true;
            win.Dispatcher.BeginInvoke(DispatcherPriority.Render,new Action(delegate{
                queued=false;if(!closing)FollowTick();
            }));
        }
        void SleepReader(bool suspend){
            if(standby==suspend)return;
            standby=suspend;resume.Set();
        }
        void Withdraw(){
            if(inside)return;
            inside=true;
            try{
                if(win.IsVisible)win.Hide();
                if(!compact){compact=true;UpdateView();}
                if(outsideTimer!=null)outsideTimer.Stop();
                SleepReader(true);
            }finally{inside=false;}
        }
        void FollowTick(){
            if(!following||headless||closing||inside)return;
            FollowWindow(GetForegroundWindow());
        }
        void FollowWindow(IntPtr fg){
            if(manualHidden){Withdraw();return;}
            if(menu!=null&&menu.IsOpen){
                if(fg==myHandle||fg==host)return;
                uint pid;GetWindowThreadProcessId(fg,out pid);
                if(pid==(uint)Process.GetCurrentProcess().Id)return;
                menu.IsOpen=false;
            }
            if(fg!=myHandle){
                if(!Recognize(fg)){if(host!=IntPtr.Zero&&!IsWindow(host))BindHost(IntPtr.Zero);Withdraw();return;}
                if(fg!=host)BindHost(fg);
            }
            Frame f;
            if(!GetFrame(host,out f)){Withdraw();return;}
            inside=true;
            try{
                if(!win.IsVisible&&standby)Paint();
                SleepReader(false);
                Place(f);
                if(!win.IsVisible){
                    win.Show();
                    win.UpdateLayout();
                    Place(f);
                }
            }finally{inside=false;}
        }
        static int Band(double w){
            return w>=884?4:w>=784?3:w>=696?2:w>=610?1:0;
        }
        static int BandWidth(int b){return b==4?408:b==3?308:b==2?218:b==1?134:32;}
        void BarSize(int next){
            if(next==band)return;
            band=next;
            El("DockBar").Width=BandWidth(next);
            El("DockRateGroup").Visibility=next>=2?Visibility.Visible:Visibility.Collapsed;
            El("DockThreadGroup").Visibility=next>=1?Visibility.Visible:Visibility.Collapsed;
            El("DockThreadBreak").Visibility=next>=2?Visibility.Visible:Visibility.Collapsed;
            El("DockThreadName").Margin=new Thickness(next==1?6:0,0,5,0);
            El("DockLimitGroup").Visibility=next>=4?Visibility.Visible:Visibility.Collapsed;
            El("DockAmountGroup").Visibility=next>=3?Visibility.Visible:Visibility.Collapsed;
            El("DockArrow").Visibility=next>=1?Visibility.Visible:Visibility.Collapsed;
        }
        static double Anchor(double w,double bw,double ratio){
            if(w<510)return w-30;
            double lo=314+bw*.5,hi=w-156-bw*.5;
            return Math.Min(hi,Math.Max(lo,w*ratio));
        }
        void Place(Frame r){
            if(reposition||!following)return;
            reposition=true;
            try{
                var src=PresentationSource.FromVisual(win);
                double scale=src!=null&&src.CompositionTarget!=null?src.CompositionTarget.TransformToDevice.M11:1;
                if(scale<=0)scale=1;
                double x=r.Left/scale,y=r.Top/scale,w=(r.Right-r.Left)/scale;
                double titleScale=1;
                try{uint dpi=GetDpiForWindow(host);if(dpi>0)titleScale=dpi/(96*scale);}catch(EntryPointNotFoundException){}
                var work=WorkArea((r.Left+r.Right)/(2*scale),(r.Top+r.Bottom)/(2*scale));
                if(IsZoomed(host))y=Math.Max(work.Top,y);
                // Reserve menu and caption-button space. Use the content edge
                // only for windows too narrow to leave a title-bar opening.
                double useW=w-470*Math.Max(0,titleScale-1);
                BarSize(Band(useW));
                double bw=BandWidth(band),ww=compact?bw:Math.Max(bw,370);
                double center=Anchor(useW,bw,dockCenter)+314*Math.Max(0,titleScale-1);
                double target=x+center-ww/2;
                double left=Math.Max(work.Left,Math.Min(work.Right-ww,target));
                double top=y+(useW>=510?18*titleScale-13:41*titleScale);
                if(top<work.Top)top=work.Top+2;
                if(top+26>work.Bottom)top=work.Bottom-28;
                if(!compact&&top+Math.Max(425,win.ActualHeight)>work.Bottom)
                    top=Math.Max(work.Top,work.Bottom-Math.Max(425,win.ActualHeight));
                if(Math.Abs(win.Left-Math.Round(left))>.1||double.IsNaN(win.Left))win.Left=Math.Round(left);
                if(Math.Abs(win.Top-Math.Round(top))>.1||double.IsNaN(win.Top))win.Top=Math.Round(top);
            }finally{reposition=false;}
        }

        void DockTheme(){
            bool useLight=true;
            try{useLight=Convert.ToInt32(Registry.GetValue(@"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize","AppsUseLightTheme",1))!=0;}
            catch{}
            string[] names={"DockBg","DockRim","DockInk","DockMuted","DockAccent"};
            string[] colors=useLight?new[]{"F0F2F1","DAE1DF","24302D","51635F","00745E"}:
                new[]{"23302F","3A4847","F0F7F6","BED0CC","6CEACA"};
            for(int i=0;i<names.Length;i++)win.Resources[names[i]]=new SolidColorBrush((Color)ColorConverter.ConvertFromString("#"+colors[i]));
        }
        void UpdateView(){
            El("DockBar").Visibility=following?Visibility.Visible:Visibility.Collapsed;
            El("Shell").Visibility=following&&compact?Visibility.Collapsed:Visibility.Visible;
            El("Mini").Visibility=!following&&compact?Visibility.Visible:Visibility.Collapsed;
            El("Main").Visibility=compact?Visibility.Collapsed:Visibility.Visible;
            El("DockArrow").RenderTransform=new RotateTransform(compact?0:180);
            Tip("Fold",following?"收回标题栏":"收为迷你条");
            Tip("Header",following?"单击标题条收起，右键打开设置":"拖动面板可移动，双击标题收起，右键打开设置");
            El("Root").InvalidateMeasure();
            if(outsideTimer!=null){
                if(!compact&&following){ignoreUntil=DateTime.UtcNow.AddMilliseconds(180);outsideTimer.Start();}
                else outsideTimer.Stop();
            }
        }
        string Waiting(){
            if(!selection.Available)return "等待 Codex 提供当前对话编号";
            return selection.Id==""?"当前未选中本地对话":"本对话尚无可读取的用量";
        }
        void DockValues(Result current){
            Txt("DockRate").Text=Txt("TinySpeed").Text;
            string amount=current==null?"—":(current.IndexOnly?"≈":"")+Short(current.Session.Total);
            Txt("DockThreadValue").Text=amount;
            var currentTip=current==null?Waiting():
                "本对话累计 "+(current.IndexOnly?"≈":"")+Num(current.Session.Total)+" Token  ·  "+current.ShortId+
                (current.IndexOnly?"\n本地索引参考值，暂缺完整日志":
                 "\n输入 "+Num(current.Session.Input)+"（含缓存 "+Num(current.Session.Cached)+"）  ·  输出 "+Num(current.Session.Output));
            Tip("DockThreadGroup",currentTip+"\n单击查看当前对话明细");
            Txt("DockAmount").Text=Txt("TinyToday").Text;
            Txt("DockLeft").Text=Txt("TinyLimit").Text;
            Txt("DockQuota").Text=Txt("TinyName").Text.Replace("5h 剩余","5h余");
            var value=Txt("TinyLimit").Text.TrimEnd('%');
            double remaining;
            Txt("DockLeft").Foreground=double.TryParse(value,NumberStyles.Number,Inv,out remaining)&&remaining<=15?
                new SolidColorBrush(Color.FromRgb(210,103,40)):B("DockInk");
            Tip("DockBar",currentTip+"\n今日 "+(data!=null?Num(data.All.Today.Total):"—")+" Token    ·    "+Txt("TinyName").Text+" "+Txt("TinyLimit").Text+
                "\n"+El("SpeedBox").ToolTip+"\n单击展开或收起，左右拖动调整位置，右键设置");
        }
        void ToggleFollow(){
            bool next=!following;manualHidden=false;
            if(next){freeMini=compact;freeTop=win.Topmost;}
            following=next;preferFollow=next;
            if(next){compact=true;win.Topmost=true;Wire();}
            else{compact=freeMini;win.Topmost=freeTop;Unwire();SleepReader(false);}
            UpdateView();win.UpdateLayout();
            if(next)FollowTick();else{Position();if(!win.IsVisible)win.Show();win.UpdateLayout();Position();}
            Save();
        }
        void MoveDock(Vector offset){
            Frame r;
            if(!GetFrame(host,out r))return;
            dockCenter=Math.Max(.0,Math.Min(1.0,dragOrigin+offset.X/(r.Right-r.Left)));
            Place(r);
        }
        void ToggleTray(){
            if(!following){if(win.IsVisible)Hide();else Restore();return;}
            manualHidden=!manualHidden;
            if(manualHidden){Withdraw();return;}
            FollowTick();
        }
        void TrayMenu(){
            if(!following){if(!win.IsVisible)Restore();Options(null);return;}
            var pop=new Forms.ContextMenuStrip{ShowImageMargin=false,ShowCheckMargin=true};
            pop.Items.Add(manualHidden?"恢复标题条":"隐藏标题条",null,delegate{ToggleTray();});
            var follow=new Forms.ToolStripMenuItem("跟随 Codex 窗口"){Checked=true};
            follow.Click+=delegate{ToggleFollow();};pop.Items.Add(follow);
            var startup=new Forms.ToolStripMenuItem("登录时启动"){Checked=AutoRun()};
            startup.Click+=delegate{ChangeAuto();};pop.Items.Add(startup);
            pop.Items.Add("标题栏居中",null,delegate{dockCenter=.5;manualHidden=false;Save();QueueFollow();});
            pop.Items.Add(new Forms.ToolStripSeparator());
            pop.Items.Add("退出用量计",null,delegate{win.Close();});
            pop.Closed+=delegate{win.Dispatcher.BeginInvoke(new Action(delegate{pop.Dispose();}));};
            pop.Show(Forms.Cursor.Position);
        }
    }
}
