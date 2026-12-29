using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using System.Windows.Forms;
using Map=System.Collections.Generic.Dictionary<string,object>;

namespace DotFloatChat
{
    // The engine is shipped as a resource in this application. No install
    // directory, customer project or credentials are embedded in the package.
    internal sealed class ComputeLink : IDisposable
    {
#if DOT_ISOLATED_TEST
        internal static readonly string BaseDir = Path.Combine(CenterTests.Data,"engine-home");
#else
        internal static readonly string BaseDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"DotFloatChat");
#endif
        internal static readonly string Binding = Path.Combine(BaseDir,"workspace.txt");
        private readonly Timer check = new Timer();
        internal string Root="", Message="尚未连接本机计算目录", Image="";
        internal Map Project;
        internal bool Connecting;
        private bool closing;
        internal event Action Updated;

        internal static string Text(Map data,string field)
        {
            object v;
            return data!=null && data.TryGetValue(field,out v) ? Convert.ToString(v)??"" : "";
        }
        internal static long Number(Map data,string key)
        {
            long v; return long.TryParse(Text(data,key),out v) ? v : 0;
        }
        internal static bool Flag(Map data,string key) {return String.Equals(Text(data,key),"true",StringComparison.OrdinalIgnoreCase);}
        internal static Map Decode(string text)
        {
            return new JavaScriptSerializer {MaxJsonLength=32*1024*1024}.Deserialize<Map>(text);
        }
        internal static Map Read(string path)
        {
            using (var f=new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite|FileShare.Delete))
            using (var r=new StreamReader(f,Encoding.UTF8,true)) {
                if(f.Length>32*1024*1024)throw new IOException("状态记录过大");
                return Decode(r.ReadToEnd());
            }
        }
        internal static string Hash(byte[] bytes)
        {
            using (SHA256 sha=SHA256.Create())
                return BitConverter.ToString(sha.ComputeHash(bytes)).Replace("-","").ToLowerInvariant();
        }
        internal static void Store(string path,byte[] bytes)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            string temp=path+"."+Guid.NewGuid().ToString("N")+".tmp";
            try {
                File.WriteAllBytes(temp,bytes);
                if (File.Exists(path)) File.Replace(temp,path,null); else File.Move(temp,path);
            }finally{ if (File.Exists(temp))File.Delete(temp); }
        }
        internal static string Extract()
        {
            byte[] data;
            using (var input=Assembly.GetExecutingAssembly().GetManifestResourceStream("DotFloatChat.Compute"))
            using (var output=new MemoryStream()){
                if(input==null)throw new InvalidDataException("缺少内置计算组件");
                input.CopyTo(output); data=output.ToArray();
            }
            string hash=Hash(data), path=Path.Combine(BaseDir,"engine",hash,"DotEngine.exe");
            if (!File.Exists(path)||Hash(File.ReadAllBytes(path))!=hash) Store(path,data);
            if(Hash(File.ReadAllBytes(path))!=hash)throw new IOException("计算组件校验失败");
            return path;
        }
        internal static Map Invoke(string root,bool validate)
        {
            string path=Path.GetFullPath(root);
            if(!Directory.Exists(path)||path.IndexOf('"')>=0 || path.TrimEnd('\\')==Path.GetPathRoot(path).TrimEnd('\\'))
                throw new IOException("请选择已有项目计算目录");
            var si=new ProcessStartInfo(Extract(), (validate?"validate-workspace":"attach")+" \""+path.TrimEnd('\\')+"\""){
                UseShellExecute=false,CreateNoWindow=true,WorkingDirectory=BaseDir,RedirectStandardOutput=true,
                StandardOutputEncoding=Encoding.UTF8,WindowStyle=ProcessWindowStyle.Hidden
            };
            using (var child=Process.Start(si)) {
                // The response is a single JSON line. A child starting a watcher
                // must not wait for that long-lived process to close its handles.
                Task<string> result=child.StandardOutput.ReadLineAsync();
                if (!child.WaitForExit(50000) || !result.Wait(2000)) throw new IOException("等待计算组件响应，稍后自动复查");
                Map info=Decode(result.Result);
                if(!Flag(info,"ok")) throw new IOException(Text(info,"error"));
                return info;
            }
        }
        internal void Start()
        {
            check.Interval=60000;
            check.Tick+=delegate{ Connect(null,false); };
            check.Start();
            Connect(null,true);
        }
        internal static string BoundRoot()
        {
            return File.Exists(Binding)?File.ReadAllText(Binding,Encoding.UTF8).Trim():"";
        }
        internal async void Connect(string selected,bool force)
        {
            if (closing || Connecting)return;
            Connecting=true;
            try {
                string root=selected??BoundRoot();
                if (root.Length==0) return;
                if (Root.Length>0 && !String.Equals(root,Root,StringComparison.OrdinalIgnoreCase)
                    && !File.Exists(Path.Combine(Root,"round-complete")))
                    throw new IOException("请先结束当前轮次，再切换计算目录。");
                Map data=await Task.Run(delegate{
                    if(!force && Project!=null) {
                        try{
                            var file=Path.Combine(root,"runtime","watch.json");
                            var w=Read(file);
                            if(Text(w,"image")==Image && DateTime.UtcNow-File.GetLastWriteTimeUtc(file)<TimeSpan.FromSeconds(60)
                                && !Flag(w,"upgrade_waiting") && Message=="本地计算已连接") return null;
                        }catch(IOException){}
                    }
                    var v=Invoke(root,false);
                    if(selected!=null) Store(Binding,Encoding.UTF8.GetBytes(root));
                    return v;
                });
                if (closing || data==null)return;
                Project=data;Root=root;Image=Text(data,"image");
                string state=Text(data,"state");
                Message=state=="upgrading"?"等待在途任务完成后自动更新":state=="held"?"后台已暂停或本轮已结束":
                    state=="starting"?"正在启动计算后台":"本地计算已连接";
            }catch(Exception ex){Message=ex.Message;}
            finally{
                Connecting=false;
                if(!closing && Updated!=null)Updated();
            }
        }
        public void Dispose(){closing=true;check.Stop();check.Dispose();}
    }
}
