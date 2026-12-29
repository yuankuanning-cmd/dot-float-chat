using System;
using System.Collections;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Threading.Tasks;
using System.Windows.Forms;
using Map=System.Collections.Generic.Dictionary<string,object>;

namespace DotFloatChat
{
    internal sealed partial class ChatForm
    {
        private sealed class TaskBoard:ToolWindow
        {
            private sealed class Snapshot
            {
                internal Map Status,Ledger,Watch,Patrol;
                internal static Snapshot Read(string root)
                {
                    var path=Path.Combine(root,"runtime");
                    var snap=new Snapshot();
                    snap.Status=ComputeLink.Read(Path.Combine(path,"status.json"));
                    snap.Ledger=ComputeLink.Read(Path.Combine(path,"ledger.json"));
                    try{snap.Watch=ComputeLink.Read(Path.Combine(path,"watch.json"));}catch(IOException){}
                    try{snap.Patrol=ComputeLink.Read(Path.Combine(path,"patrol.json"));}catch(IOException){}
                    return snap;
                }
            }
            private sealed class Item
            {
                internal string Key,Detail;
                internal string[] Cells;
                internal Item(string key,string detail,params string[] cells){Key=key;Detail=detail;Cells=cells;}
            }
            private readonly Timer timer=new Timer{Interval=3000};
            private readonly DataGridView table;
            private readonly Label cloud,local,metrics,clock;
            private readonly TextBox detail;
            private readonly List<Button> filters=new List<Button>();
            private readonly Button pauseQueue;
            private Snapshot snapshot;
            private int filter;
            private bool reading,updating;
            private string warning="";
            private static string S(Map m,string k){return ComputeLink.Text(m,k);}
            private static long N(Map m,string k){return ComputeLink.Number(m,k);}
            private static long Now{get{return (long)(DateTime.UtcNow-new DateTime(1970,1,1)).TotalSeconds;}}
            private static string First(string s){return (s??"").Trim().Split('\n')[0].Trim();}
            private static string Duration(long t)
            {
                if(t<0)return "—";return String.Format("{0:00}:{1:00}:{2:00}",t/3600,t/60%60,t%60);
            }
            private static string Gib(long n){return (n/1024.0).ToString("0.0")+" GiB";}
            private static string When(long n){return n<=0?"—":new DateTime(1970,1,1,0,0,0,DateTimeKind.Utc).AddSeconds(n).ToLocalTime().ToString("HH:mm");}
            private static string Phase(string p){
                switch(p){
                    case "compile":return "编译";case "fetch":return "取回代码";case "prepare":return "准备";case "test":return "测试";
                    case "ready":case "":return "排队";case "fast_ok":return "快测通过";case "pass":return "通过";
                    case "fail":return "失败";case "error":return "异常";case "retry":return "待重试";case "running":return "执行中";
                    case "superseded":return "已替换"; case "draining":return "收尾";default:return p;
                }
            }
            private static string Hold(string p){
                switch(p){case "memory":return "等待物理内存";case "commit":return "等待系统提交额度";case "cpu":return "等待 CPU";
                    case "spacing":return "编译错峰";case "disk":return "等待磁盘";case "paused":return "已暂停";
                    case "local_hold":return "本地暂停接单";case "same_build":return "等待同源构建";case "cache":return "等待缓存";
                    case "policy":return "请核对项目与并发配置";default:return "";}
            }
            private static IEnumerable<Map> Children(Map root,string name){
                object rows;
                if(root!=null&&root.TryGetValue(name,out rows)&& rows is IEnumerable)
                    foreach(var item in (IEnumerable)rows)if(item is Map)yield return (Map)item;
            }
            internal TaskBoard(ChatForm app):base(app,"任务中心",926,605)
            {
                var banner=new Panel{Height=D(172),Dock=DockStyle.Top};
                var bottom=new Panel{Height=D(121),Dock=DockStyle.Bottom,BackColor=Rail};
                table=new DataGridView{Name="任务表",Dock=DockStyle.Fill,ReadOnly=true,AllowUserToAddRows=false,
                    AllowUserToDeleteRows=false,AllowUserToResizeRows=false,AutoGenerateColumns=false,MultiSelect=false,
                    SelectionMode=DataGridViewSelectionMode.FullRowSelect,RowHeadersVisible=false,BorderStyle=BorderStyle.None,
                    BackgroundColor=Surface,GridColor=Row,CellBorderStyle=DataGridViewCellBorderStyle.SingleHorizontal,
                    ColumnHeadersBorderStyle=DataGridViewHeaderBorderStyle.None,EnableHeadersVisualStyles=false};
                table.DefaultCellStyle=new DataGridViewCellStyle{BackColor=Surface,ForeColor=Ink,SelectionBackColor=SelectBg,SelectionForeColor=Ink,
                    Padding=new Padding(D(6),0,D(2),0),Font=Font};
                table.AlternatingRowsDefaultCellStyle.BackColor=Color.FromArgb(26,31,40);
                table.ColumnHeadersDefaultCellStyle=new DataGridViewCellStyle{ForeColor=Muted,BackColor=Row,Padding=new Padding(D(6),0,0,0)};
                table.RowTemplate.Height=D(34);table.ColumnHeadersHeight=D(33);
                string[] names={"位置","任务","目标 / 内容","阶段","耗时","内存","回传"};
                int[] widths={76,98,190,102,97,102,110};
                for(int i=0;i<names.Length;i++){
                    var c=new DataGridViewTextBoxColumn{HeaderText=names[i],Name=names[i],SortMode=DataGridViewColumnSortMode.NotSortable,Width=D(widths[i])};
                    if(i==2){c.AutoSizeMode=DataGridViewAutoSizeColumnMode.Fill;c.MinimumWidth=D(146);}
                    table.Columns.Add(c);
                }
                Controls.Add(table);Controls.Add(bottom);Controls.Add(banner);
                LabelAt(banner,"任务中心",19,9,148,38,Ink,15);
                var settings=ActionAt(banner,"设置",74,delegate{App.ShowPreferences(4);});PlaceRight(settings,16,12);
                var queue=ActionAt(banner,"发送队列",92,App.ShowCenterQueue);PlaceRight(queue,99,12);
                pauseQueue=ActionAt(banner,"暂停队列",94,delegate{App.ToggleQueuePaused();Render();});PlaceRight(pauseQueue,199,12);
                cloud=LabelAt(banner,"",20,49,315,32,Accent,11);
                local=LabelAt(banner,"",340,49,486,32,Ink,11);
                local.Width=banner.Width-D(357);local.Anchor=AnchorStyles.Left|AnchorStyles.Top|AnchorStyles.Right;
                metrics=LabelAt(banner,"",20,82,800,31,Muted,9);
                metrics.Width=banner.Width-D(36);metrics.Anchor=AnchorStyles.Left|AnchorStyles.Top|AnchorStyles.Right;
                var labels=new string[]{"执行与排队","云端","本地","已结束","失败与异常"};
                for(int i=0;i<labels.Length;i++){
                    int index=i;var b=ActionAt(banner,labels[i],104,delegate{filter=index;Render();});
                    b.Location=new Point(D(16+i*111),D(127));filters.Add(b);
                }
                detail=new TextBox {Multiline=true,ReadOnly=true,ScrollBars=ScrollBars.Vertical,BorderStyle=BorderStyle.None,BackColor=Rail,ForeColor=Ink,AccessibleName="选中任务的详细信息"};
                detail.SetBounds(D(19),D(12),bottom.Width-D(37),D(68));
                detail.Anchor=AnchorStyles.Left|AnchorStyles.Top|AnchorStyles.Right;
                bottom.Controls.Add(detail);clock=LabelAt(bottom,"",18,84,818,31,Accent,9);
                clock.Width=bottom.Width-D(36);clock.Anchor=AnchorStyles.Left|AnchorStyles.Right|AnchorStyles.Top;
                table.SelectionChanged+=delegate{if(!updating)DisplaySelected();};
                timer.Tick+=delegate{RefreshData();};
                Shown+=delegate{timer.Start();RefreshData();};
                FormClosed+=delegate{timer.Stop();timer.Dispose();};
            }
            private async void RefreshData()
            {
                if(reading||IsDisposed)return;
                reading=true;
                try{
                    string root=App._compute.Root;
                    if(root.Length>0)snapshot=await Task.Run(delegate{return Snapshot.Read(root);});
                    warning="";
                }catch(Exception){warning="状态更新中，保留上次读数";}finally{reading=false;}
                if(!IsDisposed)Render();
            }
            private void DisplaySelected(){
                Item row=table.CurrentRow==null?null:table.CurrentRow.Tag as Item;
                var v=row==null?"此视图中暂无任务":row.Detail;
                if(detail.Text!=v)detail.Text=v;
            }
            private void Render(){
                if(IsDisposed)return;
                var store=App._queueStore;
                for(int i=0;i<filters.Count;i++){filters[i].BackColor=filter==i?SelectBg:Row;filters[i].ForeColor=filter==i?Accent:Ink;}
                cloud.Text="云端   "+store.InFlightCount+" / "+store.MaxParallel+"   ·   "+store.Count+" 待发";
                pauseQueue.Text=store.IsPaused?"恢复队列":"暂停队列";
                var all=new List<Item>();var ended=new List<Item>();
                var active=new Dictionary<string,Map>();
                var s=snapshot==null?null:snapshot.Status;
                var w=snapshot==null?null:snapshot.Watch;
                foreach(var job in Children(s,"active"))active[S(job,"id")]=job;
                if(s==null){local.Text=App._compute.Message;metrics.Text=warning;clock.Text="本地计算目录可在设置中连接";}
                else{
                    Map mem=s.ContainsKey("memory")?s["memory"] as Map:null;
                    var wait=Hold(S(s,"hold_reason"));
                    long req=N(mem,"min_request_mib");
                    var stale=Now-N(s,"updated")>45;
                    local.Text="本地   "+active.Count+" 路   ·   "+N(s,"queued")+" 排队"+(stale?"   ·   状态延迟":wait==""?"":"   ·   "+wait);
                    metrics.Text="CPU "+N(s,"cpu_pct")+"%    物理可用 "+Gib(N(s,"available_mib"))+"    提交剩余 "+Gib(N(mem,"commit_free_mib"))+
                        "    可调度 "+Gib(N(mem,"available_for_jobs_mib"))+(req>0?"    需 "+Gib(req):"")+"    工作盘 "+N(s,"free_d_mib")/1024+" GiB";
                    string problem=warning.Length>0?warning:S(w,"error");
                    if(ComputeLink.Flag(w,"upgrade_waiting"))problem="等待在途任务完成后更新";
                    else if(Now-N(w,"checked")>65)problem="巡检状态延迟";
                    clock.Text="待回传 "+N(s,"waiting")+"   已发 "+N(s,"delivered")+"   已确认 "+N(s,"ack")+"    上次巡检 "+When(N(snapshot.Patrol,"checked"))+"   下次 "+When(N(w,"next"))+"    "+problem;
                }
                var cloudRows=new List<Item>();var pending=new List<Item>();var localPending=new List<Item>();
                if(filter<2){
                    foreach(var t in store.CenterTasks()){
                        bool waiting=t.WaitingReason=="EXTERNAL";
                        string elapsed=t.SentUtcTicks>0?Duration((DateTime.UtcNow.Ticks-t.SentUtcTicks)/10000000):"—";
                        cloudRows.Add(new Item("c"+t.Id,t.Title+"\r\n"+t.Lane+"    "+t.WriteScope,"云端",t.TaskKey,First(t.Title),waiting?"等外部证据":"在途",elapsed,"—","—"));
                    }
                    foreach(var t in store.GetSnapshot())
                        pending.Add(new Item("q"+t.Id,t.Text,"云端",t.TaskKey,First(t.Text),"待发","—","—","—"));
                }
                all.AddRange(cloudRows);
                if(filter!=1&&snapshot!=null){
                    foreach(var j in Children(snapshot.Ledger,"jobs")){
                        string id=S(j,"id"), outcome=S(j,"outcome");
                        bool done=N(j,"finished")!=0;
                        bool failed=outcome=="fail"||outcome=="error";
                        if(filter==0&&done || filter==3&&!done || filter==4&&(!done||!failed))continue;
                        Map a;active.TryGetValue(id,out a);
                        string state=Phase(a!=null?S(a,"phase"):outcome);
                        string receive=N(j,"ack")>0?"已确认":N(j,"sent")>0?"已发待确认":done&&S(j,"notice").Length>0?"待回传":"—";
                        string elapsed=N(j,"started")>0?Duration((done?N(j,"finished"):Now)-N(j,"started")):"—";
                        long peak=Math.Max(N(j,"build_peak_mib"),N(j,"test_peak_mib"));
                        string usage=a!=null&&S(a,"resident_mib")!=""?Gib(N(a,"resident_mib")):peak>0?"峰 "+Gib(peak):"—";
                        string msg=S(j,"notice");int log=msg.IndexOf("log=[",StringComparison.Ordinal);
                        if(log>=0)msg=msg.Substring(log+5).TrimEnd(']');
                        string desc=S(j,"key")+"    "+S(j,"target")+"    "+id+"    "+receive+"\r\n";
                        if(a!=null)desc+="预计峰值 "+Gib(N(a,"reserve_mib"))+"    待增长 "+Gib(N(a,"growth_mib"))+"    已提交 "+Gib(N(a,"commit_mib"));
                        else if(done)desc+=msg;
                        else desc+="已排队 "+Duration(Now-N(j,"queued_at"))+"    "+Hold(S(s,"hold_reason"));
                        var item=new Item("l"+id,desc,a==null?"本地":"本地 "+S(a,"slot"),S(j,"key"),S(j,"target"),state,elapsed,usage,receive);
                        if(done)ended.Add(item);else if(a!=null)all.Add(item);else localPending.Add(item);
                    }
                }
                ended.Reverse();all.AddRange(localPending);all.AddRange(pending);all.AddRange(ended);
                if(filter==1||filter==3||filter==4){
                    foreach(var job in store.GetHistorySnapshot()){
                        if(job==null || job.Status!="done" && job.Status!="stalled")continue;
                        if(filter==4 && job.Status!="stalled")continue;
                        string receipt=String.IsNullOrEmpty(job.PushedCommit)?"—":job.PushedCommit;
                        var title=First(job.Title);
                        var match=System.Text.RegularExpressions.Regex.Match(job.Text??"",@"\[TASK_ID:\s*([A-Za-z0-9_\-]+)\]");
                        all.Add(new Item("h"+job.Id,job.SentLocalTime+"    "+receipt+"\r\n"+job.Text,
                            "云端",match.Success?match.Groups[1].Value:"—",title,job.Status=="done"?"已完成":"曾停滞",Duration(job.DurationSeconds),"—",receipt));
                    }
                }
                Item old=table.CurrentRow==null?null:table.CurrentRow.Tag as Item;
                int first=table.FirstDisplayedScrollingRowIndex,chosen=-1;
                updating=true;table.SuspendLayout();
                try{
                    while(table.Rows.Count>all.Count)table.Rows.RemoveAt(table.Rows.Count-1);
                    for(int i=0;i<all.Count;i++){
                        if(i>=table.Rows.Count)table.Rows.Add();
                        var row=table.Rows[i];row.Tag=all[i];
                        for(int k=0;k<all[i].Cells.Length;k++)if(!Object.Equals(row.Cells[k].Value,all[i].Cells[k]))row.Cells[k].Value=all[i].Cells[k];
                        row.Cells[3].Style.ForeColor=all[i].Cells[3]=="失败"||all[i].Cells[3]=="异常"?Color.Salmon:all[i].Cells[3]=="通过"?Accent:Ink;
                        if(old!=null&&old.Key==all[i].Key)chosen=i;
                    }
                    if(chosen>=0 && (table.CurrentRow==null || table.CurrentRow.Index!=chosen))table.CurrentCell=table.Rows[chosen].Cells[0];
                    if(first>=0&&first<table.Rows.Count && first!=table.FirstDisplayedScrollingRowIndex)table.FirstDisplayedScrollingRowIndex=first;
                }finally{table.ResumeLayout();updating=false;}
                DisplaySelected();
            }
        }
    }
}
