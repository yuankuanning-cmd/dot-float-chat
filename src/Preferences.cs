using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Windows.Forms;
using Map=System.Collections.Generic.Dictionary<string,object>;

namespace DotFloatChat
{
    internal sealed partial class ChatForm
    {
        readonly ComputeLink _compute=new ComputeLink();
        private Preferences _preferences;
        private TaskBoard _board;
        private IWin32Window SettingsOwner
        {
            get {return _preferences!=null && !_preferences.IsDisposed && _preferences.Visible?(IWin32Window)_preferences:this;}
        }

        private void ShowPreferences(int category)
        {
            if (_preferences==null || _preferences.IsDisposed) _preferences=new Preferences(this);
            if(category>=0)_preferences.SelectPage(category);
            if(!_preferences.Visible)_preferences.Show();
            if(_preferences.WindowState==FormWindowState.Minimized)_preferences.WindowState=FormWindowState.Normal;
            _preferences.BringToFront();_preferences.Activate();
        }
        private void ShowTasks()
        {
            if(_board==null || _board.IsDisposed)_board=new TaskBoard(this);
            if(!_board.Visible)_board.Show();
            if(_board.WindowState==FormWindowState.Minimized)_board.WindowState=FormWindowState.Normal;
            _board.BringToFront();_board.Activate();
        }
        private void ShowCenterQueue()
        {
            ExpandChatWindow(true,false,false);
            SetQueuePanelVisible(true);
        }
        private static readonly Color Surface=Color.FromArgb(22,26,33), Rail=Color.FromArgb(16,20,27),
            Row=Color.FromArgb(31,38,48), Ink=Color.FromArgb(232,239,246), Muted=Color.FromArgb(164,179,198),
            Accent=Color.FromArgb(87,224,194), SelectBg=Color.FromArgb(23,65,65);
        private abstract class ToolWindow:Form
        {
            protected readonly ChatForm App;
            protected int D(int v){return App.S(v);}
            protected ToolWindow(ChatForm app,string label,int w,int h)
            {
                App=app;
                AutoScaleMode=AutoScaleMode.None;
                Font=new Font("Microsoft YaHei UI",9f);
                ForeColor=Ink; BackColor=Surface; Text=label+"  ·  DotFloatChat";
                Name=label; Icon=app._appIcon;
                TopMost=app._config.AlwaysOnTop;
                StartPosition=FormStartPosition.CenterScreen;
                var area=Screen.FromPoint(Cursor.Position).WorkingArea;
                ClientSize=new Size(Math.Min(D(w),area.Width-D(32)),Math.Min(D(h),area.Height-D(60)));
                MinimumSize=new Size(Math.Min(D(640),Width),Math.Min(D(445),Height));
                KeyPreview=true;
                KeyDown+=delegate(object sender,KeyEventArgs e){
                    if(e.KeyCode==Keys.Escape){Close();e.Handled=true;}
                    if(e.Control && e.KeyCode==Keys.Oemcomma){App.ShowPreferences(-1);e.Handled=true;}
                };
            }
            protected Label LabelAt(Control p,string text,int x,int y,int w,int h,Color ink, float size)
            {
                var val=new Label{Text=text,ForeColor=ink,BackColor=Color.Transparent,TextAlign=ContentAlignment.MiddleLeft,
                    AutoEllipsis=true,Font=new Font("Microsoft YaHei UI",size,size>=12?FontStyle.Bold:FontStyle.Regular)};
                val.SetBounds(D(x),D(y),D(w),D(h));p.Controls.Add(val);return val;
            }
            protected Button ActionAt(Control p,string title,int width,Action action)
            {
                var b=new Button{Text=title,AccessibleName=title,Name=title,Width=D(width),Height=D(31),FlatStyle=FlatStyle.Flat,
                    BackColor=Row,ForeColor=Ink,Cursor=Cursors.Hand,UseVisualStyleBackColor=false};
                b.FlatAppearance.BorderSize=0;b.FlatAppearance.MouseOverBackColor=Color.FromArgb(42,74,83);
                b.Click+=delegate{action();};p.Controls.Add(b);return b;
            }
            protected void PlaceRight(Control b,int right,int y)
            {
                b.Left=b.Parent.ClientSize.Width-b.Width-D(right);b.Top=D(y);
                b.Anchor=AnchorStyles.Right|AnchorStyles.Top;
            }
        }

        private sealed class Preferences:ToolWindow
        {
            readonly string[] headings={"常规","外观与悬浮栏","工作模式与快捷键","云端队列","本地计算","巡检与诊断"};
            readonly List<Button> tabs=new List<Button>();
            readonly List<Panel> views=new List<Panel>();
            readonly Dictionary<string,NumericUpDown> numbers=new Dictionary<string,NumericUpDown>();
            readonly Panel sidebar,content,footer;
            readonly Label title,notice;
            Label project;
            CheckBox hold,diagnose;
            Button save,reset,bind;
            int page,top,originalCloud,originalHeavy;
            bool loading,dirty;
            public Preferences(ChatForm app):base(app,"设置",788,586)
            {
                sidebar=new Panel{Dock=DockStyle.Left,Width=D(179),BackColor=Rail};
                content=new Panel{Dock=DockStyle.Fill};
                Controls.Add(content);Controls.Add(sidebar);
                var header=new Panel{Dock=DockStyle.Top,Height=D(64)};
                footer=new Panel{Dock=DockStyle.Bottom,Height=D(58),BackColor=Rail};
                content.Controls.Add(header);content.Controls.Add(footer);
                LabelAt(sidebar,"设置",22,12,138,39,Ink,15);
                LabelAt(sidebar,"偏好设置",22,61,135,22,Muted,8.75f);
                LabelAt(sidebar,"任务调度",22,232,135,22,Muted,8.75f);
                title=LabelAt(header,"",22,10,410,46,Ink,14);
                var jobs=ActionAt(header,"任务中心",92,App.ShowTasks);PlaceRight(jobs,22,17);
                title.Width=jobs.Left-D(36);title.Anchor=AnchorStyles.Top|AnchorStyles.Left|AnchorStyles.Right;
                for(int i=0;i<headings.Length;i++){
                    int index=i;
                    var b=ActionAt(sidebar,headings[i],155,delegate{SelectPage(index);});
                    b.Padding=new Padding(D(10),0,0,0);b.TextAlign=ContentAlignment.MiddleLeft;
                    b.SetBounds(D(12),D(i<3?91+43*i:261+43*(i-3)),D(155),D(38));
                    b.FlatAppearance.MouseDownBackColor=SelectBg;tabs.Add(b);
                    var panel=new Panel{Dock=DockStyle.Fill,Visible=false,AutoScroll=true,Name="page"+i};
                    content.Controls.Add(panel);panel.BringToFront();views.Add(panel);
                }
                save=ActionAt(footer,"应用调度设置",120,ApplyChanges);PlaceRight(save,18,13);
                save.BackColor=SelectBg;save.ForeColor=Accent;
                reset=ActionAt(footer,"重新载入",85,delegate{LoadOptions();});
                PlaceRight(reset,146,13);
                notice=LabelAt(footer,"",22,5,300,48,Muted,8.75f);
                notice.Width=reset.Left-D(30);notice.Anchor=AnchorStyles.Left|AnchorStyles.Right|AnchorStyles.Top;
                BuildGeneral();BuildAppearance();BuildWorkflow();BuildCloud();BuildLocal();BuildPatrol();
                LoadOptions();
                App._compute.Updated+=ConnectionChanged;
                FormClosed+=delegate{App._compute.Updated-=ConnectionChanged;};
                FormClosing+=delegate(object sender,FormClosingEventArgs e) {
                    if(dirty && !App._isExiting && e.CloseReason==CloseReason.UserClosing){
                        var answer=MessageBox.Show(this,"保存本次调度设置吗？","调度设置",MessageBoxButtons.YesNoCancel,MessageBoxIcon.Question);
                        if(answer==DialogResult.Cancel)e.Cancel=true;
                        if(answer==DialogResult.Yes){ApplyChanges();e.Cancel=dirty;}
                    }
                };
                SelectPage(0);
            }
            internal void SelectPage(int n)
            {
                page=n;
                for(int i=0;i<tabs.Count;i++){
                    tabs[i].BackColor=i==n?SelectBg:Rail;tabs[i].ForeColor=i==n?Accent:Ink;
                    views[i].Visible=i==n;
                }
                title.Text=headings[n];
                views[n].BringToFront();
                save.Visible=reset.Visible=n>=3||dirty;
                RefreshNotice();
            }
            private void RefreshNotice()
            {
                notice.ForeColor=dirty?Accent:Muted;
                notice.Text=dirty?"调度设置尚未应用":page<3?"更改后自动保存":App._compute.Message;
            }
            private void MarkDirty(object sender,EventArgs e){
                if(loading)return;dirty=true;save.Visible=reset.Visible=true;RefreshNotice();
            }
            private void Begin(int n){page=n;top=0;}
            private void Group(string text){
                LabelAt(views[page],text,23,top,380,29,Accent,9f);top+=31;
            }
            private Panel Line(string caption)
            {
                Panel parent=views[page];
                var p=new Panel {BackColor=Row,Name="row_"+caption,Height=D(42),Top=D(top),Left=D(20),Width=parent.ClientSize.Width-D(43)};
                parent.Controls.Add(p);p.Anchor=AnchorStyles.Left|AnchorStyles.Right|AnchorStyles.Top;
                // Hidden docked panels have not always been laid out on the first pass.
                EventHandler fit=delegate{p.Width=Math.Max(D(318),parent.ClientSize.Width-D(43));};
                parent.ClientSizeChanged+=fit;fit(null,null);
                var l=LabelAt(p,caption,13,0,235,42,Ink,9f);
                l.Width=Math.Max(D(120),p.Width-D(184));l.Anchor=AnchorStyles.Left|AnchorStyles.Top|AnchorStyles.Right;
                top+=45;
                return p;
            }
            private CheckBox Toggle(string name, bool on, Action<bool> change)
            {
                var p=Line(name);
                var b=new CheckBox{AccessibleName=name,Name=name,Checked=on,AutoSize=false,CheckAlign=ContentAlignment.MiddleRight,
                    ForeColor=Accent,Width=D(44),Height=D(28),FlatStyle=FlatStyle.Standard,Cursor=Cursors.Hand};
                p.Controls.Add(b);PlaceRight(b,16,7);
                var field=p.Controls[0];field.Cursor=Cursors.Hand;
                field.Width=p.Width-D(74);
                field.Click+=delegate{ if(b.Enabled)b.Checked=!b.Checked; };
                if(change==null) b.CheckedChanged+=MarkDirty;
                else b.CheckedChanged+=delegate{
                    if(loading)return;
                    change(b.Checked);
                    App._config.Save();
                };
                return b;
            }
            private NumericUpDown NumberBox(string caption,string key,long min,long max,int step)
            {
                var p=Line(caption);
                var box=new NumericUpDown {AccessibleName=caption,Name=key,Minimum=min,Maximum=max,Increment=step,
                    BackColor=Rail,ForeColor=Ink,BorderStyle=BorderStyle.FixedSingle,Width=D(130),TextAlign=HorizontalAlignment.Right};
                p.Controls.Add(box);PlaceRight(box,13,9);numbers[key]=box;box.ValueChanged+=MarkDirty;return box;
            }
            private void Choice(string caption,string[] entries,int index,Action<int> change)
            {
                var p=Line(caption);
                var cb=new ComboBox{DropDownStyle=ComboBoxStyle.DropDownList,AccessibleName=caption,Name=caption,Width=D(151),
                    FlatStyle=FlatStyle.Flat,BackColor=Rail,ForeColor=Ink};
                cb.DrawMode=DrawMode.OwnerDrawFixed;cb.ItemHeight=D(21);
                cb.DrawItem+=delegate(object sender,DrawItemEventArgs e){
                    bool picked=(e.State&DrawItemState.Selected)!=0;
                    using(var brush=new SolidBrush(picked?SelectBg:Rail))e.Graphics.FillRectangle(brush,e.Bounds);
                    if(e.Index>=0)TextRenderer.DrawText(e.Graphics,cb.Items[e.Index].ToString(),cb.Font,e.Bounds,picked?Accent:Ink,
                        TextFormatFlags.VerticalCenter|TextFormatFlags.EndEllipsis|TextFormatFlags.NoPrefix);
                    if((e.State&DrawItemState.Focus)!=0)e.DrawFocusRectangle();
                };
                cb.Items.AddRange(entries);cb.SelectedIndex=index;
                cb.SelectionChangeCommitted+=delegate{change(cb.SelectedIndex);};
                p.Controls.Add(cb);PlaceRight(cb,13,8);
            }
            private void ChoiceNumbers(string name,int[] values,int value,string suffix,Action<int> apply)
            {
                var list=new List<int>(values);
                if(!list.Contains(value)){list.Add(value);list.Sort();}
                Choice(name,list.ConvertAll(delegate(int v){return v+suffix;}).ToArray(),list.IndexOf(value),delegate(int i){apply(list[i]);});
            }
            private Button Link(string key,string label,Action action)
            {
                Panel p=Line(key);
                Button btn=ActionAt(p,label,132,action);btn.BackColor=Rail;btn.ForeColor=Accent;PlaceRight(btn,12,5);return btn;
            }
            private void BuildGeneral()
            {
                Begin(0);Group("启动与会话");
                Toggle("开机自动启动",StartupHelper.IsEnabled(),delegate(bool value){StartupHelper.SetEnabled(value);if(StartupHelper.IsEnabled()!=value)notice.Text="无法更新开机启动项";});
                Toggle("记住上次打开的对话",App._config.RememberLastUrl,delegate(bool value){App._config.RememberLastUrl=value;});
                Toggle("在本机保存聊天镜像",App._config.MirrorChatLog,delegate(bool value){App._config.MirrorChatLog=value;if(!value&&App._compute.Project!=null){notice.ForeColor=Color.Salmon;notice.Text="镜像已关闭，本机无法接收新任务";}});
                Toggle("队列运行时阻止系统休眠",App._config.PreventSleepWhileQueued,delegate(bool value){App._config.PreventSleepWhileQueued=value;if(!value)NativeMethods.SetPreventSystemSleep(false);});
                top+=10;Group("维护");
                Link("聊天登录状态","清除缓存并重登",async delegate{await App.ClearCacheAndReloadAsync();});
                Link("窗口与悬浮栏位置","重置位置",App.ResetPositions);
                Link("聊天首页","编辑首页",delegate{App.ExpandChatWindow(true,false,false);if(!App._urlBar.Visible)App.OnToggleUrlBarClick(this,EventArgs.Empty);Close();});
            }
            private void BuildAppearance()
            {
                Begin(1);Group("聊天窗口");
                Toggle("始终置顶",App._config.AlwaysOnTop,delegate(bool value){App._config.AlwaysOnTop=value;App.ApplyTopMostState(value); TopMost=value;});
                ChoiceNumbers("窗口透明度",new int[]{35,50,65,75,85,94,100},(int)Math.Round(App._config.Opacity*100),"%",delegate(int x){App.ApplyOpacity(x/100.0);});
                ChoiceNumbers("页面缩放",new int[]{60,75,80,85,90,95,100,110,125,150},(int)Math.Round(App._config.ZoomFactor*100),"%",delegate(int x){App.ApplyZoom(x/100.0);});
                Toggle("自动隐藏标题栏",App._config.AutoHideHeader,delegate(bool value){App._config.AutoHideHeader=value;App.ApplyHeaderVisibilityMode();});
                Toggle("失焦时降低透明度",App._config.DimWhenUnfocused,delegate(bool value){App._config.DimWhenUnfocused=value;if(!value){App.Opacity=App._config.Opacity;App._currentVisualOpacity=App._config.Opacity;}});
                Toggle("使用细滚动条",App._config.CompactCss,delegate(bool value){App._config.CompactCss=value;App.ApplyCompactCssLive();});
                top+=10;Group("悬浮栏");
                string[] styles={"notch","pill","orb"};
                Choice("收起时的样式",new string[]{"顶部悬浮栏","贴边胶囊","悬浮球"},Array.IndexOf(styles,App._config.OrbStyle),delegate(int i){App.SetOrbStyle(styles[i]);});
                Toggle("靠边折叠，悬停展开",App._config.AutoEdgeHide,delegate(bool value){App._config.AutoEdgeHide=value;});
                Toggle("拖动时自动贴边",App._config.EdgeSnap,delegate(bool value){App._config.EdgeSnap=value;});
                Toggle("悬浮球贴边半隐藏",App._config.OrbSmartPeek,delegate(bool value){App._config.OrbSmartPeek=value;if(App._orbForm!=null)App._orbForm.ApplySmartPeekSetting();});
                Toggle("全屏应用中隐藏悬浮栏",App._config.HideInFullscreen,delegate(bool value){App._config.HideInFullscreen=value;if(!value&&App._hiddenForFullscreen&&App._isCollapsed&&App._orbForm!=null){App._hiddenForFullscreen=false;App._orbForm.Show();App._orbForm.EnsureTopMost();}});
                Toggle("回复完成时亮起提示灯",App._config.UnreadPulse,delegate(bool value){App._config.UnreadPulse=value;if(!value&&App._orbForm!=null)App._orbForm.SetUnreadAlert(false);});
            }
            private void BuildWorkflow()
            {
                Begin(2);Group("项目与输入");
                Link("工作模式与消息模板","编辑工作模式",App.ShowProjectSettingsDialog);
                Link("唤起窗口与快捷发送","编辑快捷键",App.ShowHotkeySettingsDialog);
                top+=10;Group("自动续跑");
                Toggle("收到完工回执后加快派发",App._config.FastTrackOnPushed,delegate(bool value){App._config.FastTrackOnPushed=value;});
                Toggle("等待完工回执再派发",App._config.StrictCompletionGate,delegate(bool value){App._config.StrictCompletionGate=value;});
                Toggle("未完成时自动续跑",App._config.AutoContinueUntilPushed,delegate(bool value){App._config.AutoContinueUntilPushed=value;});
                ChoiceNumbers("每项最多续跑",new int[]{3,6,10,15},App._config.MaxAutoContinuePerTask," 次",delegate(int n){App._config.MaxAutoContinuePerTask=n;App._config.Save();});
                Toggle("遇到外部阻塞时暂停",App._config.AutoPauseOnBlocked,delegate(bool value){App._config.AutoPauseOnBlocked=value;});
                Toggle("续跑达上限后自动收尾",App._config.AutoWrapUpOnContinueCap,delegate(bool value){App._config.AutoWrapUpOnContinueCap=value;});
            }
            private void BuildCloud()
            {
                Begin(3);Group("云端并发");
                NumberBox("并行任务数","parallel",1,8,1);
                NumberBox("同时重编译与链接数","heavy",1,8,1);
                top+=10;Group("消息派发   ·   自动保存");
                Choice("发送方式",new string[]{"空闲即发","定时发送"},App._queueStore.IsSmartMode?0:1,delegate(int i){App._queueStore.SetSendMode(i==0?"smart":"interval");});
                DeliveryNumber("空闲缓冲 (秒)",5,3600,App._queueStore.IdleBufferSeconds,App._queueStore.SetIdleBufferSeconds);
                DeliveryNumber("定时发送间隔 (分钟)",1,1440,App._queueStore.IntervalMinutes,App._queueStore.SetIntervalMinutes);
                Link("待发任务与历史","打开发送队列",delegate{App.ShowCenterQueue();Close();});
            }
            private void DeliveryNumber(string caption,int min,int max,int current,Action<int> update)
            {
                var p=Line(caption);
                var box=new NumericUpDown{AccessibleName=caption,Name=caption,Minimum=min,Maximum=max,Value=Math.Min(max,Math.Max(min,current)),
                    BackColor=Rail,ForeColor=Ink,BorderStyle=BorderStyle.FixedSingle,Width=D(130),TextAlign=HorizontalAlignment.Right};
                p.Controls.Add(box);PlaceRight(box,13,9);
                box.ValueChanged+=delegate{update((int)box.Value);};
            }
            private void BuildLocal()
            {
                Begin(4);Group("计算目录");
                project=LabelAt(views[4],"",24,top,395,44,Ink,9);
                project.Width=views[4].ClientSize.Width-D(45);project.Anchor=AnchorStyles.Left|AnchorStyles.Top|AnchorStyles.Right;top+=51;
                bind=Link("本机后台","连接已有目录",ChooseFolder);
                top+=8;Group("资源与缓存");
                hold=Toggle("暂停本地接单，保留在跑任务",false,null);
                NumberBox("系统预留内存 (MiB)","reserve",4096,1048576,512);
                NumberBox("重编译启动间隔 (秒)","gap",0,3600,5);
                NumberBox("空闲缓存总额 (MiB)","cache",0,1048576,512);
                NumberBox("空闲缓存保留 (分钟)","age",0,43200,15);
            }
            private void BuildPatrol()
            {
                Begin(5);Group("自动巡检");
                NumberBox("巡检间隔 (分钟)","patrol",1,1440,5);
                diagnose=Toggle("持续异常时允许模型诊断",false,null);
                var p=Line("模型诊断最短间隔");var l=LabelAt(p,"60 分钟",0,0,138,42,Muted,9);l.TextAlign=ContentAlignment.MiddleRight;PlaceRight(l,14,0);
                p=Line("相同异常");l=LabelAt(p,"本轮只诊断一次",0,0,145,42,Muted,9);l.TextAlign=ContentAlignment.MiddleRight;PlaceRight(l,14,0);
                top+=10;Group("运行状态");
                Link("本次巡检与回传","查看任务中心",App.ShowTasks);
            }
            private void ChooseFolder()
            {
                if(App._compute.Root.Length!=0 && !File.Exists(Path.Combine(App._compute.Root,"round-complete"))){App._compute.Connect(null,true);return;}
                if(App._compute.Root.Length>0 && (App._queueStore.Count>0 || App._queueStore.CenterTasks().Count>0)) {
                    notice.Text="旧队列仍有任务，尚未切换";return;
                }
                using(var d=new FolderBrowserDialog {Description="选择包含 project.conf 和 source.git 的计算目录",ShowNewFolderButton=false}){
                    if(d.ShowDialog(this)==DialogResult.OK){notice.Text="正在校验目录…";App._compute.Connect(d.SelectedPath,true);}
                }
            }
            private void ConnectionChanged(){if(!dirty)LoadOptions();}
            private void LoadOptions()
            {
                loading=true;
                try {
                    ComputeLink link=App._compute;
                    var store=App._queueStore;
                    originalCloud=store.MaxParallel;originalHeavy=store.MaxRustHeavy;
                    bool connected=link.Project!=null;
                    bind.Text=connected?(File.Exists(Path.Combine(link.Root,"round-complete"))?"更换计算目录":"重新连接"):"连接已有目录"; bind.Enabled=!link.Connecting;
                    project.Text=connected?ComputeLink.Text(link.Project,"repository")+"   ·   "+ComputeLink.Text(link.Project,"branch")+"\n"+link.Root:link.Message;
                    Map defaults=connected?link.Project["defaults"] as Map:null;
                    Map options=store.ComputeOptions();
                    if(options==null||ComputeLink.Text(options,"repository")!=ComputeLink.Text(link.Project,"repository")
                       || ComputeLink.Text(options,"branch")!=ComputeLink.Text(link.Project,"branch")) options=defaults;
                    foreach(var kv in numbers){
                        decimal v=kv.Key=="parallel"?originalCloud:kv.Key=="heavy"?originalHeavy:ComputeLink.Number(options,kv.Key);
                        kv.Value.Value=Math.Min(kv.Value.Maximum,Math.Max(kv.Value.Minimum,v));
                        kv.Value.Enabled=connected;
                    }
                    hold.Checked=ComputeLink.Flag(options,"hold"); hold.Enabled=connected;
                    diagnose.Enabled=connected&&ComputeLink.Flag(defaults,"escalate");
                    diagnose.Checked=diagnose.Enabled&&ComputeLink.Flag(options,"escalate");
                    save.Enabled=connected;
                    dirty=false;RefreshNotice();
                }finally{loading=false;}
            }
            private void ApplyChanges()
            {
                try{
                    if (App._compute.Project==null)throw new InvalidOperationException("请先连接本地计算目录。");
                    var link=App._compute;
                    var fields=new Map{{"version",1},{"repository",ComputeLink.Text(link.Project,"repository")},{"branch",ComputeLink.Text(link.Project,"branch")},
                        {"hold",hold.Checked},{"escalate",diagnose.Checked}};
                    foreach(var kv in numbers)fields[kv.Key]=(int)kv.Value.Value;
                    App._queueStore.ConfigureCompute(fields,originalCloud,originalHeavy);
                    originalCloud=App._queueStore.MaxParallel;originalHeavy=App._queueStore.MaxRustHeavy;
                    dirty=false;notice.ForeColor=Accent;notice.Text="已保存，正在执行的任务不受影响";
                }catch(Exception ex){notice.ForeColor=Color.Salmon;notice.Text=ex.Message;}
            }
        }
    }
}
