using System;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Web.Script.Serialization;
using Map=System.Collections.Generic.Dictionary<string,object>;

namespace CodexMeter {
    // Use the OS SQLite library with SQLITE_OPEN_READONLY. Query only route,
    // local ID aliases, and the token counter for a selected historical thread.
    internal static class LocalIndex {
        const string dll="winsqlite3.dll";
        [DllImport(dll,CallingConvention=CallingConvention.Cdecl)] static extern int sqlite3_open_v2(byte[] name,out IntPtr db,int flags,IntPtr vfs);
        [DllImport(dll,CallingConvention=CallingConvention.Cdecl)] static extern int sqlite3_close(IntPtr db);
        [DllImport(dll,CallingConvention=CallingConvention.Cdecl)] static extern int sqlite3_busy_timeout(IntPtr db,int milliseconds);
        [DllImport(dll,CallingConvention=CallingConvention.Cdecl,CharSet=CharSet.Unicode,ExactSpelling=true)] static extern int sqlite3_prepare16_v2(IntPtr db,string sql,int n,out IntPtr stmt,IntPtr tail);
        [DllImport(dll,CallingConvention=CallingConvention.Cdecl,CharSet=CharSet.Unicode,ExactSpelling=true)] static extern int sqlite3_bind_text16(IntPtr stmt,int index,string text,int length,IntPtr destructor);
        [DllImport(dll,CallingConvention=CallingConvention.Cdecl)] static extern int sqlite3_step(IntPtr stmt);
        [DllImport(dll,CallingConvention=CallingConvention.Cdecl)] static extern IntPtr sqlite3_column_text16(IntPtr stmt,int col);
        [DllImport(dll,CallingConvention=CallingConvention.Cdecl)] static extern int sqlite3_finalize(IntPtr stmt);
        static bool Scalar(string path,string sql,string value,out string text) {
            text=null;
            if(!File.Exists(path))return false;
            IntPtr db=IntPtr.Zero,st=IntPtr.Zero;
            try{
                if(sqlite3_open_v2(Encoding.UTF8.GetBytes(path+"\0"),out db,1|0x8000|0x40000,IntPtr.Zero)!=0)return false;
                sqlite3_busy_timeout(db,24);
                if(sqlite3_prepare16_v2(db,sql,-1,out st,IntPtr.Zero)!=0)return false;
                if(sqlite3_bind_text16(st,1,value,-1,new IntPtr(-1))!=0)return false;
                int step=sqlite3_step(st);
                if(step==101)return true;
                if(step!=100)return false;
                text=Marshal.PtrToStringUni(sqlite3_column_text16(st,0));return true;
            }finally{
                if(st!=IntPtr.Zero)sqlite3_finalize(st);
                if(db!=IntPtr.Zero)sqlite3_close(db);
            }
        }
        const string Item="SELECT CAST(value AS TEXT) FROM settings WHERE scope='electron-owner-atoms:'||"+
            "trim((SELECT CAST(value AS TEXT) FROM settings WHERE scope='global' AND key='electron-renderer-content-owner'),'\"') AND key=?1";
        internal static string Parse(string json,Func<string,string> alias) {
            if(string.IsNullOrWhiteSpace(json))return "";
            var ser=new JavaScriptSerializer{MaxJsonLength=262144,RecursionLimit=16};
            var obj=ser.DeserializeObject(json) as Map;
            string route=J.Str(obj,"route").Split('?','#')[0];
            string[] parts=route.Split(new[]{'/'},StringSplitOptions.RemoveEmptyEntries);
            if(parts.Length<2||parts[0]!="local")return "";
            var raw=Uri.UnescapeDataString(parts[1]);
            Guid id;
            if(Guid.TryParseExact(raw,"D",out id))return id.ToString();
            if(raw.StartsWith("client-new-thread:",StringComparison.Ordinal)&&alias!=null){
                var value=alias(raw);
                if(Guid.TryParseExact(value,"D",out id))return id.ToString();
            }
            return "";
        }
        public static bool Current(string home,out string id){
            id="";
            try{
                string path=Path.Combine(home,".codex-global-state.sqlite"),json;
                if(!Scalar(path,Item,"desktop-last-route-v1",out json))return false;
                id=Parse(json,delegate(string key){
                    string bindings;
                    if(!Scalar(path,Item,"client-thread-bindings-v1",out bindings)||String.IsNullOrEmpty(bindings))return "";
                    var m=new JavaScriptSerializer{MaxJsonLength=524288,RecursionLimit=12}.DeserializeObject(bindings) as Map;
                    return J.Str(m,key);
                });
                return true;
            }catch{return false;}
        }
        public static Result Counter(string home,string id){
            try{
                string value;
                long total;
                if(Scalar(Path.Combine(home,"state_5.sqlite"),"SELECT tokens_used FROM threads WHERE id=?1",id,out value)&&
                    long.TryParse(value,NumberStyles.None,CultureInfo.InvariantCulture,out total)){
                    return new Result{Id=id,IndexOnly=true,Session=new Counts{Total=total}};
                }
            }catch{}
            return null;
        }
    }

    internal class Selected {
        public string Id="";
        public Result Extra;
        public bool Available;
        public Result Resolve(Data d){
            if(!Available||Id=="")return null;
            var live=d==null?null:d.Threads.FirstOrDefault(s=>s.Id==Id);
            if(live!=null&&(Extra==null||Extra.IndexOnly||live.Time>=Extra.Time))return live;
            return Extra;
        }
    }
    internal class SelectionTracker {
        readonly string home;
        Selected last=new Selected();
        DateTime nextRead,failedAt;
        public SelectionTracker(string path){home=path;}
        public Selected Poll(Reader reader,Data data,bool force){
            var now=DateTime.UtcNow;
            string id;
            if(!LocalIndex.Current(home,out id)){
                if(failedAt==DateTime.MinValue)failedAt=now;
                // Let a short write lock clear, but never keep the previous
                // thread on the title bar indefinitely if route reads fail.
                if(last.Available&&(now-failedAt).TotalMilliseconds>=650)last=new Selected();
                return last;
            }
            failedAt=DateTime.MinValue;
            return Apply(id,reader,data,force);
        }
        internal Selected Apply(string id,Reader reader,Data data,bool force){
            bool changed=!last.Available||last.Id!=id;
            if(changed)last=new Selected{Available=true,Id=id};
            if(id.Length==0||(!force&&!changed&&DateTime.UtcNow<nextRead))return last;
            nextRead=DateTime.UtcNow.AddSeconds(3);
            if(data!=null&&data.Threads.Any(s=>s.Id==id))return last;
            Result ext=reader.Older(id)??LocalIndex.Counter(home,id);
            if(ext!=null&&(last.Extra==null||ext.Time!=last.Extra.Time||
                ext.Session.Total!=last.Extra.Session.Total||ext.IndexOnly!=last.Extra.IndexOnly)){
                last=new Selected{Id=id,Available=true,Extra=ext};
            }
            return last;
        }
    }
}
