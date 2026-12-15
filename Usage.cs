using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Web.Script.Serialization;
using Map = System.Collections.Generic.Dictionary<string, object>;

namespace CodexMeter {
    internal struct Counts {
        public long Input, Cached, Output, Reason, Total;
        public long Uncached { get { return Math.Max(0,Input-Cached); } }
        public double Hit { get { return Input>0 ? 100.0*Cached/Input : 0; } }
        public static Counts operator+(Counts a,Counts b) {
            return new Counts {Input=a.Input+b.Input, Cached=a.Cached+b.Cached, Output=a.Output+b.Output,
                Reason=a.Reason+b.Reason, Total=a.Total+b.Total};
        }
        public static Counts Read(Map m) {
            Counts c=new Counts {Input=J.Long(m,"input_tokens"), Output=J.Long(m,"output_tokens"),
                Cached=J.Long(m,"cached_input_tokens"), Reason=J.Long(m,"reasoning_output_tokens"),
                Total=J.Long(m,"total_tokens")};
            if(c.Total==0)c.Total=c.Input+c.Output;
            return c;
        }
    }
    internal static class J {
        public static object Get(Map m,string k){object v;return m!=null&&m.TryGetValue(k,out v)?v:null;}
        public static Map Obj(Map m,string k){return Get(m,k) as Map;}
        public static string Str(Map m,string k){return Get(m,k) as string??"";}
        public static long Long(Map m,string k){object v=Get(m,k);return v is int?(int)v:v is long?(long)v:0;}
        public static double Number(Map m,string k){
            double n; return double.TryParse(Convert.ToString(Get(m,k),CultureInfo.InvariantCulture),
                NumberStyles.Float,CultureInfo.InvariantCulture,out n)?n:-1;
        }
        public static string Field(string s,string name,int from) {
            int i=s.IndexOf("\""+name+"\":",from,StringComparison.Ordinal);
            if(i<0)return "";
            i+=name.Length+3;
            while(i<s.Length&&(s[i]==' '||s[i]=='"'))i++;
            int j=i;
            while(j<s.Length&&s[j]!='"'&&s[j]!=','&&s[j]!='}'&&s[j]!='\r'&&s[j]!=' ')j++;
            return s.Substring(i,j-i);
        }
    }
    internal class Quota {
        public long Minutes, Reset;
        public double Remaining;
        public bool Expired {get{return Reset>0&&DateTimeOffset.UtcNow.ToUnixTimeSeconds()>=Reset;}}
        public DateTime ResetTime {get{return DateTimeOffset.FromUnixTimeSeconds(Reset).LocalDateTime;}}
        public string Label { get {
            if(Minutes==10080)return "周额度";
            if(Minutes==1440)return "每日额度";
            if(Minutes==0)return "账号额度";
            return Minutes%1440==0 ? (Minutes/1440)+" 天额度" :
                Minutes%60==0 ? (Minutes/60)+" 小时额度" : Minutes+" 分钟额度";
        }}
    }
    internal class Sample {
        public long Time, Tokens, Ms;
        public string Model;
        public double Rate {get{return Tokens*1000.0/Ms;}}
    }
    internal class Result {
        public string Id="",Model="",TurnId="";
        public bool IndexOnly;
        public long Time;
        public Counts Today,Session,Turn;
        public int N;
        public List<Sample> Samples=new List<Sample>();
        public string ShortId {get{return Id.Length>6?Id.Substring(Id.Length-6):Id;}}
        public void Push(Sample s){
            Samples.Add(s); if(Samples.Count>32)Samples.RemoveAt(0);
        }
    }
    internal class Data {
        public DateTime Day;
        public string Error="";
        public int Skips;
        public bool Exists;
        public Result All=new Result();
        public List<Result> Threads=new List<Result>();
        public long LimitAt;
        public List<Quota> Limits=new List<Quota>();
        public long Revision;
    }
    internal class FileState {
        public string Path, Id;
        public long Seek, FileSize, LastWrite, StartMs;
        public bool Modern, Ready;
        public string StartTurn="", OldTurn="";
        public long PrevTotal;
        public Result Stats;
        public long QuotaAt;
        public List<Quota> Limits=new List<Quota>();
        public FileState(string p) {
            Path=p;string name=System.IO.Path.GetFileNameWithoutExtension(p);
            Guid g;
            Id=name.Length>=36&&Guid.TryParse(name.Substring(name.Length-36),out g)?g.ToString():name;
            Stats=new Result{Id=Id};
        }
    }
    // One reader thread owns the file positions and publishes immutable snapshots.
    internal sealed class Reader {
        readonly string home;
        readonly Dictionary<string,FileState> files=new Dictionary<string,FileState>(StringComparer.OrdinalIgnoreCase);
        readonly HashSet<string> keys=new HashSet<string>(StringComparer.Ordinal);
        readonly JavaScriptSerializer json=new JavaScriptSerializer {MaxJsonLength=16384, RecursionLimit=24};
        readonly byte[] buf=new byte[131072], head=new byte[12288], tail=new byte[192];
        DateTime day, scanOn;
        long midnight,rev;
        int skipped;
        bool exists;
        string err="";
        bool invalidated;
        public Reader(string root){home=root;}
        public static string Folder(){
            string h=Environment.GetEnvironmentVariable("CODEX_HOME");
            if(String.IsNullOrWhiteSpace(h))h=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),".codex");
            return Path.GetFullPath(h);
        }
        static long TimeMs(string stamp){
            DateTimeOffset x;
            return DateTimeOffset.TryParse(stamp,CultureInfo.InvariantCulture,DateTimeStyles.AssumeUniversal,out x)?x.ToUnixTimeMilliseconds():0;
        }
        void Quotas(FileState f,Map lim,long now) {
            if(lim==null||now<=f.QuotaAt)return;
            string id=J.Str(lim,"limit_id");
            if(id!=""&&id!="codex")return;
            var items=new List<Quota>();
            foreach(string key in new[]{"primary","secondary"}){
                Map box=J.Obj(lim,key);
                if(box==null)continue;
                double used=J.Number(box,"used_percent");
                long r=J.Long(box,"resets_at");
                if(used<0||used>100||r<0||r>253402300799L)continue;
                items.Add(new Quota{Minutes=J.Long(box,"window_minutes"),Reset=r,Remaining=100-used});
            }
            if(items.Count>0){f.QuotaAt=now; f.Limits=items;rev++;}
        }
        void Record(FileState f,Map p,long now,bool legacy) {
            Result s=f.Stats;
            string turn=legacy?f.OldTurn:J.Str(p,"turn_id");
            Counts curr=Counts.Read(J.Obj(p,legacy?"last_token_usage":"usage"));
            Counts thread=Counts.Read(J.Obj(p,legacy?"total_token_usage":"thread_token_usage"));
            if(curr.Total<=0||curr.Input<0||curr.Output<0||curr.Cached>curr.Input)return;
            if(legacy&&thread.Total>0&&thread.Total==f.PrevTotal)return;
            f.PrevTotal=thread.Total;
            string id=J.Str(p,"response_id");
            if(id.Length==0)id=f.Id+"|"+turn+"|"+(thread.Total>0?thread.Total:now).ToString();
            bool here=now>=midnight;
            if(here&&!keys.Add(id))return;
            if(!legacy&&J.Str(p,"model")!="")s.Model=J.Str(p,"model");
            if(here){s.Today+=curr;s.N++;}
            if(now>=s.Time) {
                if(s.TurnId!=turn)s.Turn=new Counts();
                s.TurnId=turn;
                Counts t=Counts.Read(J.Obj(p,"turn_token_usage"));
                s.Turn=t.Total>0?t:s.Turn+curr;
                s.Session=thread.Total>0?thread:s.Session+curr;
                s.Time=now;
            }
            // Start with the first model output in this response. Never use the
            // previous request time or a tool completion as its generation time.
            long ms=now-f.StartMs;
            if(!legacy&&f.StartMs>0&&f.StartTurn==turn&&ms>=100&&ms<3600000&&curr.Output>0)
                s.Push(new Sample {Time=now,Tokens=curr.Output,Ms=ms,Model=s.Model});
            rev++;
        }

        // Buffer at most a fixed-size prefix and a very small suffix. Deserialize
        // only usage and limit events, never agent text, prompts or command output.
        void Line(FileState f,int n,int t,bool longLine){
            if(n<48||head[0]!=123)return;
            string h=Encoding.UTF8.GetString(head,0,Math.Min(n,430));
            string type=J.Field(h,"type",0);
            if(type!="event_msg"&&type!="token_usage_record")return;
            int px=h.IndexOf("\"payload\":",StringComparison.Ordinal);
            if(px<0)return;
            string ev=type=="event_msg"?J.Field(h,"type",px):type;
            if(ev=="task_started"||ev=="turn_aborted"||ev=="task_complete"){
                f.StartMs=0;
                if(ev=="task_started")f.OldTurn=J.Field(h,"turn_id",px);
                return;
            }
            if(ev=="item_completed"&&f.StartMs==0) {
                int ix=h.IndexOf("\"item\":",px,StringComparison.Ordinal);
                if(ix<0)return;
                string kind=J.Field(h,"type",ix);
                if(kind!="Reasoning"&&kind!="AgentMessage"&&kind!="Plan")return;
                string tid=J.Field(h,"thread_id",px);
                if(tid.Length>0&&tid!=f.Id)return;
                string end=longLine?Encoding.UTF8.GetString(tail,0,t):
                    Encoding.UTF8.GetString(head,Math.Max(0,n-192),Math.Min(192,n));
                long start;
                if(long.TryParse(J.Field(end,"started_at_ms",0),out start)&&start>0){
                    f.StartMs=start; f.StartTurn=J.Field(h,"turn_id",px);
                }
                return;
            }
            if(ev!="token_usage_record"&&ev!="token_count")return;
            if(longLine){skipped++;return;}
            try{
                var row=json.DeserializeObject(Encoding.UTF8.GetString(head,0,n)) as Map;
                var p=J.Obj(row,"payload");long now=TimeMs(J.Str(row,"timestamp"));
                if(p==null||now<=0)return;
                if(ev=="token_usage_record"){
                    f.Modern=true;
                    string tid=J.Str(p,"thread_id");
                    if(tid==""||tid==f.Id)Record(f,p,now,false);
                }else{
                    Quotas(f,J.Obj(p,"rate_limits"),now);
                    var info=J.Obj(p,"info");
                    if(!f.Modern&&info!=null)Record(f,info,now,true);
                }
            }catch(Exception){skipped++;}
            finally{f.StartMs=0;}
        }
        void Feed(FileState f,FileStream fs,long size) {
            long pos=f.Seek;
            fs.Position=pos;
            int n=0,t=0;
            bool over=false;
            while(pos<size){
                int have=fs.Read(buf,0,(int)Math.Min(buf.Length,size-pos));
                if(have<=0)break;
                int a=0;
                while(a<have){
                    int p=Array.IndexOf(buf,(byte)10,a,have-a);
                    int end=p<0?have:p;
                    int len=end-a, take=Math.Min(head.Length-n,len);
                    if(take>0){Buffer.BlockCopy(buf,a,head,n,take);n+=take;}
                    if(len>take||over){
                        over=true;
                        int nt=Math.Min(tail.Length,len);
                        int keep=Math.Min(t,tail.Length-nt);
                        if(keep>0)Buffer.BlockCopy(tail,t-keep,tail,0,keep);
                        if(nt>0)Buffer.BlockCopy(buf,end-nt,tail,keep,nt);
                        t=keep+nt;
                    }
                    if(p<0)break;
                    Line(f,n,t,over); n=t=0;over=false;
                    f.Seek=pos+p+1;a=p+1;
                }
                pos+=have;
            }
            // An incomplete line is re-read only after the next append.
        }
        void Check(FileState f,bool first,bool full,bool newest){
            using(var fs=new FileStream(f.Path,FileMode.Open,FileAccess.Read,FileShare.ReadWrite|FileShare.Delete,4096,FileOptions.SequentialScan)){
                long size=fs.Length;
                if(first&&!full&&size>0){
                    // An active session may have been opened before midnight and
                    // Windows might not update its last-write time until close.
                    long from=Math.Max(0,size-32768);
                    fs.Position=from;
                    int n=fs.Read(buf,0,(int)(size-from));
                    bool today=false;
                    for(int i=0;i<n-38;i++) {
                        if((i>0&&buf[i-1]!=10)||buf[i]!=123||buf[i+2]!=116)continue;
                        string line=Encoding.ASCII.GetString(buf,i,Math.Min(64,n-i));
                        if(TimeMs(J.Field(line,"timestamp",0))>=midnight){today=true;break;}
                    }
                    if(!today&&!newest){
                        int idx=Array.LastIndexOf(buf,(byte)10,n-1,n);
                        f.Seek=idx<0?from:from+idx+1;
                    } else if(!today&&size>524288)f.Seek=size-524288;
                }
                if(f.Ready&&(size<f.FileSize||size<f.Seek)){invalidated=true;return;}
                if((first||size!=f.FileSize)&&size>f.Seek)Feed(f,fs,size);
                f.Ready=true; f.FileSize=size;
            }
        }
        IEnumerable<FileInfo> Discover() {
            foreach(string name in new[]{"sessions","archived_sessions"}) {
                string folder=Path.Combine(home,name);
                if(!Directory.Exists(folder))continue;
                foreach(var f in new DirectoryInfo(folder).EnumerateFiles("rollout-*.jsonl",SearchOption.AllDirectories))
                    yield return f;
            }
        }
        void Scan(){
            exists=Directory.Exists(Path.Combine(home,"sessions"));
            var sorted=Discover().OrderByDescending(i=>i.LastWriteTimeUtc).ToList();
            var names=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            int order=0;
            foreach(var file in sorted){
                string path=file.FullName;
                names.Add(path);
                FileState f;
                if(!files.TryGetValue(path,out f)){f=new FileState(path);files.Add(path,f);}
                bool fresh=!f.Ready;
                bool full=file.LastWriteTime>=day||file.CreationTime>=day;
                bool newest=order++<3;
                try{
                    if(fresh||file.Length!=f.FileSize||f.Stats.Time>=midnight||newest||f.LastWrite!=file.LastWriteTimeUtc.Ticks)
                        Check(f,fresh,full,newest);
                    f.LastWrite=file.LastWriteTimeUtc.Ticks;
                }catch(IOException){err="部分文件稍后重试";}catch(UnauthorizedAccessException){err="部分文件不可读";}
            }
            foreach(string k in files.Keys.Where(k=>!names.Contains(k)).ToList()){
                if(files[k].Stats.N>0)invalidated=true;files.Remove(k);
            }
            scanOn=DateTime.UtcNow.AddSeconds(4);
        }
        static Result Copy(Result s){
            return new Result{Id=s.Id,Time=s.Time,Model=s.Model,Session=s.Session,Turn=s.Turn,Today=s.Today,TurnId=s.TurnId,
                N=s.N,Samples=new List<Sample>(s.Samples)};
        }
        // A historical selection can predate today's totals. Use a separate
        // parser so a switch never increments the live counters a second time.
        public Result Older(string id){
            var file=files.Values.FirstOrDefault(x=>x.Id==id);
            if(file==null)return null;
            try{
                var isolated=new Reader(home);
                isolated.midnight=long.MaxValue;
                using(var stream=new FileStream(file.Path,FileMode.Open,FileAccess.Read,FileShare.ReadWrite|FileShare.Delete)){
                    long size=stream.Length;
                    foreach(long span in new long[]{262144,2097152,16777216}){
                        var target=new FileState(file.Path){Seek=Math.Max(0,size-span)};
                        isolated.Feed(target,stream,size);
                        if(target.Stats.Time>0)return target.Stats;
                        if(size<=span)break;
                    }
                }
            }catch(IOException){}catch(UnauthorizedAccessException){}
            return null;
        }
        Data snapshot;
        public Data Poll(bool reset){
            if(day!=DateTime.Today||reset||invalidated){
                files.Clear();keys.Clear();day=DateTime.Today;
                midnight=new DateTimeOffset(day).ToUnixTimeMilliseconds();
                skipped=0;invalidated=false;scanOn=DateTime.MinValue;rev++;
            }
            string old=err;
            try{
                if(DateTime.UtcNow>=scanOn){err="";Scan();}
                else foreach(FileState f in files.Values){
                    if(f.Stats.Time<midnight&&f.LastWrite<day.ToUniversalTime().Ticks)continue;
                    try{Check(f,!f.Ready,true,false);}
                    catch(IOException){scanOn=DateTime.MinValue;}catch(UnauthorizedAccessException){err="部分文件不可读";}
                }
            }catch(IOException){err="正在重试";}catch(UnauthorizedAccessException){err="请检查读取权限";}
            if(snapshot!=null&&rev==snapshot.Revision&&old==err&&skipped==snapshot.Skips&&snapshot.Exists==exists)return snapshot;
            var d=new Data{Day=day,Error=err,Exists=exists,Skips=skipped,Revision=rev};
            foreach(var f in files.Values){
                if(f.Stats.Time>0)d.Threads.Add(Copy(f.Stats));
                if(f.QuotaAt>d.LimitAt){d.LimitAt=f.QuotaAt;d.Limits=f.Limits;}
            }
            d.Threads=d.Threads.OrderByDescending(s=>s.Time).ToList();
            foreach(var s in d.Threads){d.All.Today+=s.Today;d.All.N+=s.N;}
            if(d.Threads.Count>0){d.All.Time=d.Threads[0].Time;d.All.Model=d.Threads[0].Model;}
            d.All.Samples=d.Threads.SelectMany(f=>f.Samples).Where(s=>s.Time>=midnight)
                .OrderByDescending(s=>s.Time).Take(32).Reverse().ToList();
            snapshot=d;return d;
        }
    }
}
