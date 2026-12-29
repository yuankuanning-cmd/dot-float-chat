// Compile only in a dedicated copy with DOT_ISOLATED_TEST. No real queue,
// foreground desktop, browser session, hotkeys, clipboard, or tray interaction.
#if DOT_ISOLATED_TEST
using System;
using System.IO;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Windows.Forms;
using System.Threading;
using System.Reflection;
using System.Web.Script.Serialization;
using Map=System.Collections.Generic.Dictionary<string,object>;
namespace DotFloatChat {
    public static class CenterTests {
        [DllImport("user32.dll")] static extern IntPtr GetThreadDesktop(uint thread);
        [DllImport("kernel32.dll")] static extern uint GetCurrentThreadId();
        [DllImport("user32.dll",CharSet=CharSet.Unicode)]static extern bool GetUserObjectInformation(IntPtr handle,int index,System.Text.StringBuilder text,int size,out int needed);
        internal static string Data,Output;
        [STAThread]
        public static int Main(string[] args){
            var buf=new System.Text.StringBuilder(256);int size;
            if(args.Length!=2||!args[1].StartsWith("DotTest-")||!GetUserObjectInformation(GetThreadDesktop(GetCurrentThreadId()),2,buf,512,out size)||buf.ToString()!=args[1])return 72;
            Output=Path.GetFullPath(args[0]);Directory.CreateDirectory(Output);
            Data=Path.Combine(Output,"private-"+Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(Data);
            try{EmbeddedRuntimeLoader.Initialize(); Run();File.WriteAllText(Path.Combine(Output,"verified-run.txt"),Data);return 0;}
            catch(Exception ex){File.WriteAllText(Path.Combine(Output,"ui-error.log"),ex.ToString());Console.Error.WriteLine(ex);return 1;}
        }
        [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
        static void Run(){
            NativeMethods.TryEnableDpiAwareness();
            Application.EnableVisualStyles();Application.SetCompatibleTextRenderingDefault(false);
            Application.SetUnhandledExceptionMode(UnhandledExceptionMode.ThrowException);
            ChatForm.CheckInterface();
        }
    }
    internal sealed partial class ChatForm {
        private static int assertions;
        static void Test(bool value,string title){if(!value)throw new Exception(title);assertions++;}
        static void Pump(int ms){
            DateTime end=DateTime.UtcNow.AddMilliseconds(ms);
            do{Application.DoEvents();Thread.Sleep(15);}while(DateTime.UtcNow<end);
        }
        static void CaptureForm(Form w,string name){
            Pump(120);
            using(var b=new Bitmap(w.ClientSize.Width,w.ClientSize.Height)){
                using(var g=Graphics.FromImage(b))g.Clear(w.BackColor);
                foreach(Control c in w.Controls) if(c.Visible)c.DrawToBitmap(b,c.Bounds);
                b.Save(Path.Combine(CenterTests.Output,name+".png"),System.Drawing.Imaging.ImageFormat.Png);
            }
        }
        static void Hit(Control button){
            Test(button!=null&&button.Enabled,"disabled control");
            typeof(Control).GetMethod("OnClick",BindingFlags.Instance|BindingFlags.NonPublic).Invoke(button,new object[]{EventArgs.Empty});
            Pump(90);
        }
        internal static void CheckInterface(){
            string root=Path.Combine(CenterTests.Data,"example"),rt=Path.Combine(root,"runtime");
            Directory.CreateDirectory(rt);
            var ser=new JavaScriptSerializer();
            long now=(long)(DateTime.UtcNow-new DateTime(1970,1,1)).TotalSeconds;
            File.WriteAllText(Path.Combine(rt,"status.json"),ser.Serialize(new {pid=23,updated=now,cpu_pct=52,available_mib=18432,free_d_mib=240000,hold_reason="commit",queued=1,waiting=1,delivered=24,ack=23,
                memory=new{available_for_jobs_mib=5000,commit_free_mib=8100,min_request_mib=8000},active=new[]{new{id="job1",slot=2,phase="compile",resident_mib=2500,commit_mib=3200,reserve_mib=8192,growth_mib=5692}}}));
            File.WriteAllText(Path.Combine(rt,"watch.json"),ser.Serialize(new {@checked=now,next=now+1540}));
            File.WriteAllText(Path.Combine(rt,"patrol.json"),ser.Serialize(new { @checked=now-2060}));
            File.WriteAllText(Path.Combine(rt,"ledger.json"),ser.Serialize(new{jobs=new object[]{
                new{id="job1",key="P10",started=now-125,target="engine/station",outcome="running"},
                new{id="job2",key="P11",queued_at=now-47,target="engine/dispatch",outcome="ready"},
                new{id="job3",key="P12",started=now-198,finished=now-48,target="engine/peak",outcome="fail",notice="unit log=[test failed]",sent=now-45,ack=now-34}}}));
            File.WriteAllText(MessageQueueStore.QueueFilePath,ser.Serialize(new {MaxParallel=6,MaxRustHeavy=1,ParallelReminder="【本机计算】云端最多6项，重编译和链接合计1路。LOCALRESULT1 P10 sample",
                InFlight=new[]{new{Id="a1",TaskKey="P10",Title="调度模块回归",SentUtcTicks=DateTime.UtcNow.AddMinutes(-16).Ticks}},
                Items=new[]{new{Id="a2",TaskKey="P11",Text="核对接口事件配置"}}}));
            File.WriteAllText(Path.Combine(CenterTests.Data,"auxiliary.json"),ser.Serialize(new {Title="本地 1 路 · 编译",Primary="1 排队",Secondary="✓ 23",Busy=true,Details=new[]{"CPU 52%    可用内存 18 GiB","待回传 1    已发 24    已确认 23","01   P10   station    编译 02:05"}}));
            var cfg=new AppConfig{OrbStyle="notch",AutoHideHeader=false};
            using(ChatForm app=new ChatForm(cfg,0)){
                app._compute.Root=root;app._compute.Message="本地计算已连接";
                app._compute.Project=ComputeLink.Decode("{\"repository\":\"demo/weather\",\"branch\":\"development\",\"defaults\":{\"reserve\":8192,\"gap\":30,\"cache\":8192,\"age\":120,\"patrol\":60,\"escalate\":true,\"hold\":false}}");
                Test(File.Exists(ComputeLink.Extract()),"extract");
                string fixture=Path.Combine(CenterTests.Output,"fixture");
                var probe=ComputeLink.Invoke(fixture,true);
                Test(ComputeLink.Text(probe,"repository")=="example-org/forecast","embedded profile");
                Test(ComputeLink.Text(ComputeLink.Invoke(fixture,false),"state")=="held","completed round restarted");
                Test(app._trayMenu.Items.Count<=11,"tray");
                Hit(app.Controls.Find("btnSettings",true)[0]);
                var w=app._preferences;
                Test(w.Visible,"settings");
                string[] pages={"常规","外观与悬浮栏","工作模式与快捷键","云端队列","本地计算","巡检与诊断"};
                for(int i=0;i<pages.Length;i++){
                    var b=(Button)w.Controls.Find(pages[i],true)[0];b.PerformClick();Pump(22);
                    Test(w.Controls.Find("page"+i,true)[0].Visible,"page"+i);
                    CaptureForm(w,"prefs"+i);
                }
                w.SelectPage(0);
                bool old=cfg.RememberLastUrl;
                Hit(w.Controls.Find("记住上次打开的对话",true)[0]);
                Test(old!=cfg.RememberLastUrl,"general toggle");
                w.SelectPage(1);
                old=cfg.DimWhenUnfocused;Hit(w.Controls.Find("失焦时降低透明度",true)[0]);
                Test(old!=cfg.DimWhenUnfocused,"appearance toggle");
                w.SelectPage(3);
                ((NumericUpDown)w.Controls.Find("parallel",true)[0]).Value=4;
                w.SelectPage(4);
                ((NumericUpDown)w.Controls.Find("reserve",true)[0]).Value=6656;
                Hit(w.Controls.Find("暂停本地接单，保留在跑任务",true)[0]);
                w.SelectPage(5);((NumericUpDown)w.Controls.Find("patrol",true)[0]).Value=90;
                ((Button)w.Controls.Find("应用调度设置",true)[0]).PerformClick();
                var after=new MessageQueueStore();var opt=after.ComputeOptions();
                Test(after.MaxParallel==4 && after.Count==1 && after.InFlightCount==1,"atomic apply");
                Test(ComputeLink.Number(opt,"reserve")==6656 && ComputeLink.Number(opt,"patrol")==90 && ComputeLink.Flag(opt,"hold"),"saved options");
                Test(after.ParallelReminder.Contains("LOCALRESULT1"),"receipt lost");
                w.Size=new Size(665,490);w.SelectPage(4);CaptureForm(w,"compact");
                w.Close();
                Hit(app.Controls.Find("btnActivity",true)[0]);
                var board=app._board;Pump(330);
                var grid=(DataGridView)board.Controls.Find("任务表",true)[0];
                CaptureForm(board,"board");
                Test(grid.Rows.Count==4,"task rows "+grid.Rows.Count);
                ((Button)board.Controls.Find("失败与异常",true)[0]).PerformClick();Pump(100);
                Test(grid.Rows.Count==1 && (string)grid.Rows[0].Cells[6].Value=="已确认","ack");
                ((Button)board.Controls.Find("设置",true)[0]).PerformClick();Pump(75);
                Test(app._preferences.Visible && app._preferences.Controls.Find("page4",true)[0].Visible,"board to settings");
                app._preferences.Close();board.Close();
                var flags=BindingFlags.Instance|BindingFlags.NonPublic;
                var orb=app._orbForm;
                Type orbType=orb.GetType();
                orbType.GetMethod("RefreshExtraLine",flags).Invoke(orb,null);
                Action<int,int> tap=delegate(int x,int y){
                    var evt=new MouseEventArgs(MouseButtons.Left,1,x,y,0);
                    orbType.GetMethod("OnOrbMouseDown",flags).Invoke(orb,new object[]{orb,evt});
                    orbType.GetMethod("OnOrbMouseUp",flags).Invoke(orb,new object[]{orb,evt});
                    Pump(80);
                };
                tap(app.S(47),app.S(38));
                Test((bool)orbType.GetField("_extraOpen",flags).GetValue(orb),"open notch");
                int foot=app.S(59+3*22+11);
                using (var image=(Bitmap)orbType.GetMethod("RenderDynamicNotchBitmap",flags).Invoke(orb,new object[]{orb.Width,orb.Height,0.5})){
                    image.Save(Path.Combine(CenterTests.Output,"notch.png"),System.Drawing.Imaging.ImageFormat.Png);
                }
                tap(orb.Width-31,foot);Test(app._preferences.Visible,"notch settings");app._preferences.Close();
                tap(31,foot);Test(app._board.Visible,"notch tasks");app._board.Close();
                var msg=new Message();
                Test(app.ProcessCmdKey(ref msg,Keys.Control|Keys.Oemcomma)&&app._preferences.Visible,"settings key");
                app._preferences.Close();
                File.WriteAllText(Path.Combine(CenterTests.Output,"assertions.txt"),assertions.ToString());
                Console.WriteLine("isolated UI assertions "+assertions);
            }
        }
    }
}
#endif
