using System;
using System.Collections.Generic;
using System.IO;

namespace CodexMeter {
    // Compiled by validate.ps1 only. No session or account data is read.
    sealed partial class Program {
        static Result DemoThread(string id, long now, Counts usage){
            var row=new Result{
                Id=id, Time=now, Model="gpt-5-codex", N=16,
                Session=usage, Today=usage,
                Turn=new Counts{Input=20800,Cached=17000,Output=952,Reason=336,Total=21752}
            };
            int[] speed={524,570,566,597,567,498,515,634,688,642,612,626,676,693,612,527,548,643,669,682};
            for(int i=0;i<speed.Length;i++){
                row.Push(new Sample{Time=now-20000*(speed.Length-i-1),Ms=10000,Tokens=speed[i],Model=row.Model});
            }
            return row;
        }
        static Data Demo(){
            long now=new DateTimeOffset(DateTime.Today.AddHours(10).AddMinutes(24).AddSeconds(36)).ToUnixTimeMilliseconds();
            var a=new Counts{Input=3210000,Cached=2760600,Output=38564,Reason=8120,Total=3248564};
            var b=new Counts{Input=5140400,Cached=4871280,Output=67320,Reason=12200,Total=5207720};
            var s=DemoThread("demo-session-a",now,a);
            var other=DemoThread("demo-session-b",now-450000,b);
            var d=new Data{Day=DateTime.Today,Exists=true,All=DemoThread("demo-day",now,a+b),LimitAt=now};
            d.Threads.Add(s);d.Threads.Add(other);d.All.N=32;
            d.Limits.Add(new Quota{Remaining=84,Minutes=10080,Reset=now/1000+4*86400});
            return d;
        }
        void RenderDemo(string directory){
            Directory.CreateDirectory(directory);
            data=Demo();
            selection=new Selected{Id=data.Threads[0].Id,Available=true};
            following=true;compact=true;light=false;scope=1;
            Theme();
            UpdateView();Paint();BarSize(4);
            Render(Path.Combine(directory,"titlebar.png"));
            SetCompact(false);Paint();
            Render(Path.Combine(directory,"details.png"));
            following=false;light=true;scope=0;Theme();UpdateView();Paint();
            Render(Path.Combine(directory,"today.png"));
        }
    }
}
