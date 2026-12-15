using System;
using System.Linq;
using System.Text;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using System.Threading;
using System.Diagnostics;
using System.Web.Script.Serialization;
using Path=System.IO.Path;

namespace CodexMeter {
    sealed partial class Program {
        static Action<string> log;
        static bool live;
        static string fixtures;
        static void Check(bool ok,string result){
            if(!ok)throw new Exception("FAIL: "+result);
            log("OK "+result);
        }
        static void ReaderChecks(string dir){
            var sessions=Path.Combine(dir,"sessions");
            Directory.CreateDirectory(sessions);
            string id=Guid.NewGuid().ToString();
            string f=Path.Combine(sessions,"rollout-test-"+id+".jsonl");
            var json=new JavaScriptSerializer{MaxJsonLength=1024000};
            var today=new DateTimeOffset(DateTime.Today.AddHours(1));
            Func<int,string,object,string> line=(i,k,p)=>json.Serialize(new{timestamp=today.AddSeconds(i).UtcDateTime.ToString("o"),ordinal=i,type=k,payload=p})+"\n";
            var u=new {input_tokens=140,cached_input_tokens=112,output_tokens=60,total_tokens=200,reasoning_output_tokens=12};
            Func<int,string,string> usage=(n,tid)=>line(n,"token_usage_record",new {thread_id=tid,turn_id="one",model="test",response_id="rsp"+n,usage=u,thread_token_usage=u,turn_token_usage=u});
            Func<int,string> start=n=>line(n,"event_msg",new{type="item_completed",thread_id=id,turn_id="one",item=new{type="Reasoning",segments=new string('x',400000)},started_at_ms=today.AddSeconds(n-1).ToUnixTimeMilliseconds(),completed_at_ms=today.AddSeconds(n).ToUnixTimeMilliseconds()});
            string limits=line(4,"event_msg",new{type="token_count",info=new{total_token_usage=u,last_token_usage=u},rate_limits=new{limit_id="codex",primary=new{window_minutes=10080,used_percent=7,resets_at=today.AddDays(2).ToUnixTimeSeconds()},secondary=new{window_minutes=300,used_percent=13,resets_at=today.AddDays(-1).ToUnixTimeSeconds()}}});
            string partial=usage(6,id);
            var enc=new UTF8Encoding(false);
            File.WriteAllText(f,usage(-86400,id)+start(2)+usage(3,id)+usage(3,id)+limits+usage(5,"other")+partial.Substring(0,20),enc);
            var reader=new Reader(dir);
            var d=reader.Poll(false);
            Check(d.All.N==1&&d.All.Today.Total==200&&d.All.Today.Uncached==28,"midnight boundary, cached input, duplicate, inherited and partial records");
            Check(d.All.Samples.Single().Rate==30,"stream timing from 400 KB record across buffers");
            Check(d.Limits.Count==2&&d.Limits[0].Remaining==93&&d.Limits[1].Expired,"live quota and expired snapshot");
            File.AppendAllText(f,partial.Substring(20)+limits,enc);
            d=reader.Poll(false);
            Check(d.All.N==2&&d.All.Today.Total==400&&d.All.Samples.Count==1,"partial append picked up once and no invented rate");
            Check(reader.Poll(false).All.Today.Total==400&&reader.Poll(true).All.N==2,"no drift on refresh and rebuild");
            File.WriteAllText(f,usage(9,id),enc);
            reader.Poll(false);
            Check(reader.Poll(false).All.N==1,"log truncation");
            File.WriteAllText(f,limits+limits,enc);
            Check(reader.Poll(true).All.N==1,"legacy counter de-duplication");
        }
        static void Pump(int ms){
            var stop=DateTime.UtcNow.AddMilliseconds(ms);
            do{Dispatcher.CurrentDispatcher.Invoke(DispatcherPriority.Background,new Action(delegate{}));Thread.Sleep(10);}
            while(DateTime.UtcNow<stop);
        }
        void Click(string name){E<Button>(name).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));Pump(110);}
        void VerifyFollow(){
            var client=live?Process.GetProcessesByName("ChatGPT").FirstOrDefault(p=>p.MainWindowHandle!=IntPtr.Zero):null;
            if(client!=null){
                var h=client.MainWindowHandle;
                Check(Recognize(h),"client window and executable path recognized");
                Frame rect;
                if(GetFrame(h,out rect))log("Client size "+(rect.Right-rect.Left)+" x "+(rect.Bottom-rect.Top));
            }
            var test=new Window{Left=50,Top=42,Width=1160,Height=660,WindowStyle=WindowStyle.None,AllowsTransparency=true,
                ShowInTaskbar=false,ShowActivated=false,Opacity=0};
            test.Show();Pump(80);
            var hw=new System.Windows.Interop.WindowInteropHelper(test).Handle;
            myHandle=new System.Windows.Interop.WindowInteropHelper(win).Handle;
            following=true;compact=true;UpdateView();Paint();
            Action follow=delegate{
                lastCandidate=hw;GetWindowThreadProcessId(hw,out lastPid);known=true;
                FollowWindow(hw);Pump(85);
            };
            follow();
            Check(win.IsVisible&&win.ActualHeight==26&&win.ActualWidth==408,"horizontal title strip "+win.ActualWidth+" x "+win.ActualHeight);
            var start=win.Left;var startTop=win.Top;
            test.Left+=127;test.Top+=50;Pump(80);follow();
            Check(Math.Abs(win.Left-start-127)<3&&Math.Abs(win.Top-startTop-50)<3,"moving host moves strip with same offset");
            test.Width=720;Pump(80);follow();
            Check(win.ActualWidth==218&&El("DockThreadGroup").IsVisible,"narrow title strip retains conversation counter");
            test.Width=630;Pump(75);follow();
            Check(win.ActualWidth==134&&El("DockThreadGroup").IsVisible&&!El("DockRateGroup").IsVisible,"conversation stays on small title bar");
            test.Width=580;Pump(80);follow();
            Check(win.ActualWidth==32,"very narrow icon");
            test.Width=1240;Pump(80);follow();
            var middle=win.Left+win.ActualWidth*.5;
            SetCompact(false);follow();
            Check(win.ActualHeight>380&&Math.Abs(win.Left+win.ActualWidth*.5-middle)<3&&Txt("Total").Text==Num(data.All.Today.Total),"detail flyout anchored with fresh readings");
            FollowWindow(IntPtr.Zero);Pump(50);
            Check(!win.IsVisible&&standby&&compact,"focus loss hides, folds and suspends reads");
            follow();Check(win.IsVisible&&!standby&&win.ActualHeight==26,"refocus restores only strip");
            test.WindowState=WindowState.Minimized;Pump(130);follow();
            Check(!win.IsVisible,"minimize hides strip");
            test.WindowState=WindowState.Normal;Pump(120);follow();
            Check(win.IsVisible,"restore reattaches strip");
            test.Close();Pump(70);FollowWindow(hw);Pump(60);
            Check(!win.IsVisible,"closing client leaves tray only");
            following=false;Unwire();
        }
        void VerifySelection(){
            string root=live?Reader.Folder():fixtures;
            var reader=new Reader(root);data=live?reader.Poll(false):Demo();
            string a=Guid.NewGuid().ToString(),b=Guid.NewGuid().ToString();
            Check(LocalIndex.Parse("{\"route\":\"/local/"+a+"?focused=x\"}",null)==a,"route resolved without using a conversation title");
            Check(LocalIndex.Parse("{\"route\":\"/local/client-new-thread:test\"}",key=>b)==b,"mapped desktop thread ID");
            Check(LocalIndex.Parse("{\"route\":\"/new\"}",null)=="","not on a conversation");
            var actual=data;
            var tracker=new SelectionTracker(root);
            data=new Data{Exists=true,Day=DateTime.Today};
            var busy=new Result{Id=a,Session=new Counts{Total=20200},Time=1200};
            var idle=new Result{Id=b,Session=new Counts{Total=58600},Time=1000};
            data.Threads.Add(busy);data.Threads.Add(idle);data.All.Today=new Counts{Total=78800};
            scope=1;selection=tracker.Apply(a,reader,data,true);Paint();
            Check(Txt("DockThreadValue").Text=="20.2K"&&Txt("Total").Text=="20,200","conversation A");
            selection=tracker.Apply(b,reader,data,false);Paint();
            Check(Txt("DockThreadValue").Text=="58.6K"&&Txt("Total").Text=="58,600","switch to idle B");
            busy.Session=new Counts{Total=40400};busy.Time=8000;data.All.Today=new Counts{Total=99000};Paint();
            Check(Txt("DockThreadValue").Text=="58.6K"&&Txt("DockAmount").Text=="99K","background update affects only the daily counter");
            selection=tracker.Apply(a,reader,data,false);Paint();
            Check(Txt("DockThreadValue").Text=="40.4K","return to A");
            selection=tracker.Apply("",reader,data,false);Paint();
            Check(Txt("DockThreadValue").Text=="—"&&Txt("Total").Text=="—","clear previous thread on navigation");
            data=actual;scope=0;
            if(!live){
                selection=new Selected{Id=data.Threads[0].Id,Available=true};
                Paint();return;
            }
            selection=new SelectionTracker(root).Poll(reader,data,true);
            var picked=selection.Resolve(data);
            if(picked!=null)Check(Txt("DockThreadValue").Text=="—"&&picked.Id==selection.Id,"local index points to selected thread");
            Paint();
            if(picked!=null)Check(Txt("DockThreadValue").Text==(picked.IndexOnly?"≈":"")+Short(picked.Session.Total),"matches real selected total");
            if(data.Threads.Count>0){
                var row=data.Threads[0];
                var idx=LocalIndex.Counter(root,row.Id);
                Check(idx!=null&&idx.IndexOnly,"historical counter available as fallback");
                var old=reader.Older(row.Id);
                Check(old!=null&&old.Session.Total>0&&old.Id==row.Id,"on-demand independent history read");
            }
        }
        internal void Verify(){
            var app=new Application{ShutdownMode=ShutdownMode.OnExplicitShutdown};
            headless=true;Build();VerifySelection();
            Check(data.All.N>0,live?"live usage loaded":"sample usage loaded");
            selection=new Selected{Available=true,Id=data.Threads[0].Id};
            Paint();
            win.Opacity=0;win.Topmost=false;win.ShowActivated=false;win.Show();Pump(180);
            double w=win.ActualWidth,h=win.ActualHeight;
            Check(w<390&&h>=330&&h<480,"window measured "+w+" x "+h);
            Click("Tab1");Check(scope==1&&Txt("Total").Text==Num(data.Threads[0].Session.Total),"session button");
            Click("Tab2");Check(scope==2&&Txt("Total").Text==Num(data.Threads[0].Turn.Total),"turn button");
            Click("Tab0");Check(scope==0&&Txt("Total").Text==Num(data.All.Today.Total),"today button");
            Click("Fold");Check(compact&&win.ActualHeight<84&&win.ActualWidth<=310,"mini measured "+win.ActualWidth+" x "+win.ActualHeight);
            SetCompact(false);Pump(100);Check(Math.Abs(win.ActualHeight-h)<2,"expand");
            var context=Popup(El("More"));Option(context,"Hello",true,delegate{});Split(context);
            var item=(MenuItem)context.Items[0];item.ApplyTemplate();
            Check(item.IsChecked&&context.Items.Count==2,"context menu template and separator");
            light=true;Theme();Paint();Pump(50);Check(Txt("Total").Text==Num(data.All.Today.Total),"light theme");
            Click("Tray");Check(!win.IsVisible,"tray hide");
            win.Show();Pump(80);Check(win.IsVisible,"show window again");
            VerifyFollow();
            win.Close();app.Shutdown();
        }
        internal static int TestMain(string dir,bool readLive,bool demo){
            live=readLive;fixtures=dir;
            Directory.CreateDirectory(dir);
            using(var w=new StreamWriter(Path.Combine(dir,"tests.txt"))){
                w.AutoFlush=true;log=s=>w.WriteLine(s);
                try{
                    if(demo){
                        var app=new Application{ShutdownMode=ShutdownMode.OnExplicitShutdown};
                        var p=new Program{headless=true};
                        p.Build();p.RenderDemo(dir);app.Shutdown();w.WriteLine("Rendered sample data");return 0;
                    }
                    ReaderChecks(dir);new Program().Verify();w.WriteLine("ALL PASSED");return 0;
                }
                catch(Exception ex){w.WriteLine(ex.ToString());return 1;}
            }
        }
    }
    class TestEntry {
        [STAThread] public static int Main(string[] args){return Program.TestMain(args[0],args.Contains("--live"),args.Contains("--demo"));}
    }
}
