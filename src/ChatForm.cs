using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using System.Windows.Forms;
using Microsoft.Win32;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;

namespace DotFloatChat
{
    internal sealed class ChatForm : Form
    {
        private const int HotkeyToggleId = 0x444F;    // Toggle show/collapse
        private const int HotkeyQuickSendId = 0x4451; // Clipboard -> Dot input
        private const string AutoContinueMessageId = "__auto_continue__";
        private const string AutoWrapUpMessageId = "__auto_wrapup__";
        private const string ProgressHeartbeatMessageId = "__progress_heartbeat__";

        private readonly AppConfig _config;
        private readonly uint _wakeUpMessage;
        private readonly uint _currentPid;
        private readonly ToolTip _toolTip;
        private readonly Timer _interactionTimer;
        private readonly Timer _fullscreenTimer;
        private readonly Timer _animTimer;
        private readonly Timer _queueTimer;
        private readonly MessageQueueStore _queueStore;

        private Icon _appIcon;
        private Icon _trayIcon;
        private NotifyIcon _notifyIcon;
        private ContextMenuStrip _trayMenu;
        private DotOrbForm _orbForm;

        // UI chrome
        private Panel _outerBorderPanel;
        private GradientPanel _topTriggerStrip;
        private GradientPanel _titleBar;
        private PictureBox _brandDot;
        private Label _titleLabel;
        private FlowLayoutPanel _btnPanel;

        private TitleBarButton _btnBack;
        private TitleBarButton _btnReload;
        private TitleBarButton _btnHome;
        private TitleBarButton _btnUrl;
        private TitleBarButton _btnQueue;
        private TitleBarButton _btnLock;
        private TitleBarButton _btnPin;
        private TitleBarButton _btnOpacity;
        private TitleBarButton _btnCollapse;
        private TitleBarButton _btnClose;

        // Collapsible URL bar
        private Panel _urlBar;
        private TextBox _urlTextBox;
        private Button _btnGo;
        private Button _btnSetHome;

        // Collapsible Opacity bar
        private Panel _opacityBar;
        private Label _opacityLabel;
        private TrackBar _opacitySlider;

        // Collapsible Queue panel
        private QueuePanel _queuePanel;

        // Content host
        private Panel _contentHost;
        private Panel _loadingPanel;
        private Label _loadingLabel;
        private Button _retryButton;
        private WebView2 _webView;

        // Menu items synced with state
        private ToolStripMenuItem _miTopMost;
        private ToolStripMenuItem _miLockExpanded;
        private ToolStripMenuItem _miAutoHideHeader;
        private ToolStripMenuItem _miAutoEdgeHide;
        private ToolStripMenuItem _miStyleNotch;
        private ToolStripMenuItem _miStylePill;
        private ToolStripMenuItem _miStyleOrb;
        private ToolStripMenuItem _miDimUnfocused;
        private ToolStripMenuItem _miHideFullscreen;
        private ToolStripMenuItem _miUnreadPulse;
        private ToolStripMenuItem _miCompactCss;
        private ToolStripMenuItem _miEdgeSnap;
        private ToolStripMenuItem _miRememberUrl;
        private ToolStripMenuItem _miAutoStart;
        private ToolStripMenuItem _miOpacityRoot;
        private ToolStripMenuItem _miZoomRoot;
        private ToolStripMenuItem _miPauseResume;
        private ToolStripMenuItem _miSendNextNow;
        private ToolStripMenuItem _miToggleMode;
        private ToolStripMenuItem _miSmartPeek;
        private ToolStripMenuItem _miFastTrack;
        private ToolStripMenuItem _miAutoContinue;
        private ToolStripMenuItem _miStrictGate;
        private ToolStripMenuItem _miAutoPauseBlocked;
        private ToolStripMenuItem _miAutoWrapUp;
        private ToolStripMenuItem _miPreventSleep;
        private ToolStripMenuItem _miMaxAutoContinueRoot;
        private ToolStripMenuItem _miChatMirror;

        private bool _isExiting;
        private bool _shownTrayTipOnce;
        private bool _isCollapsed;
        private bool _hiddenForFullscreen;
        private bool _webViewReady;
        private bool _webViewInitializing;
        private bool _suppressOpacitySlider;
        private bool _expandedByHover;
        private bool _lockExpanded;
        private bool _isDraggingOrResizing;
        private int _headerLeaveTicks;
        private int _edgeLeaveTicks;
        private double _currentVisualOpacity;
        private float _dpiScale = 1.0f;
        private string _toggleHotkeyLabel = "Alt+Shift+D";
        private string _quickSendHotkeyLabel = "Alt+Shift+Q";

        // Smooth slide/fade animation state
        private bool _animActive;
        private bool _animCollapsing;
        private bool _animAlignOrbOnCollapse;
        private int _animStep;
        private int _animTotalSteps;
        private int _animStartX;
        private int _animEndX;
        private double _animStartOpacity;
        private double _animEndOpacity;

        // Queue & Dot activity tracking
        private bool _dotBusy;
        private string _dotBusyDetail = "";
        private bool _isQueueSending;
        private string _sendingMessageId;
        private DateTime _sendStartedUtc = DateTime.MinValue;
        private bool _waitingForDotReply;
        private bool _sawBusyAfterSend;
        private DateTime _lastQueueSendUtc = DateTime.MinValue;
        private DateTime _dotIdleSinceUtc = DateTime.UtcNow;
        private DateTime _dotBusySinceUtc = DateTime.MinValue;
        private DateTime _pendingBusySinceUtc = DateTime.MinValue;
        private DateTime _lastDotActivityUtc = DateTime.MinValue;
        private DateTime _webViewReadySinceUtc = DateTime.MinValue;
        private DateTime _lastOutboxWriteUtc = DateTime.MinValue;
        private DateTime _lastAutoReloadUtc = DateTime.MinValue;
        private string _lastReplySnippet = "";
        private string _lastPushedCommit = "";
        private string _pushedCommitForCurrentSend = "";
        private string _lastBadgeLabel = "";
        private bool _needsAttention;
        private string _attentionReason = "";
        private int _sendFailCount;
        private bool _currentTaskExpectsPush;
        private bool _currentTaskRequiresGitPush;
        private bool _lastReplySignalsIncomplete;
        private bool _lastReplySignalsActiveProgress;
        private bool _lastReplyWasTechBlocked;
        private bool _blockedForCurrentSend;
        private bool _wrapUpAttemptedForCurrentSend;
        private int _wrapUpAttemptCount;
        private int _autoContinueCount;
        private int _progressHeartbeatCount;
        private string _lastAutoPromptSent = "";
        private DateTime _autoContinuePostponeUntilUtc = DateTime.MinValue;
        private DateTime _pageReconnectSinceUtc = DateTime.MinValue;
        private readonly HashSet<string> _seenPushedCommits = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        public ChatForm(AppConfig config, uint wakeUpMessage)
        {
            _config = config;
            _wakeUpMessage = wakeUpMessage;
            _currentPid = (uint)Process.GetCurrentProcess().Id;
            _dpiScale = DetectDpiScale();
            _currentVisualOpacity = _config.Opacity;

            _toolTip = new ToolTip();
            _toolTip.InitialDelay = 350;
            _toolTip.ReshowDelay = 150;

            _interactionTimer = new Timer();
            _interactionTimer.Interval = 90;
            _interactionTimer.Tick += OnInteractionTimerTick;

            _fullscreenTimer = new Timer();
            _fullscreenTimer.Interval = 900;
            _fullscreenTimer.Tick += OnFullscreenTimerTick;

            _animTimer = new Timer();
            _animTimer.Interval = 15;
            _animTimer.Tick += OnAnimTimerTick;

            _queueStore = new MessageQueueStore();
            _queueStore.ResumeAfterRestart();
            _queueStore.IngestInbox();
            _queueStore.Changed += OnQueueStoreChanged;

            foreach (string seenHash in _queueStore.GetRecentPushedCommits(120))
            {
                _seenPushedCommits.Add(seenHash);
            }
            _lastPushedCommit = _queueStore.GetLatestPushedCommit();

            if (_queueStore.HasRecentUnpushedRunningTask(18))
            {
                SentHistoryEntry latestRun = _queueStore.GetLatestSentHistory();
                _waitingForDotReply = true;
                _currentTaskExpectsPush = true;
                _currentTaskRequiresGitPush = DetermineRequiresGitPush(latestRun != null ? latestRun.Text : "");
                _lastQueueSendUtc = (latestRun != null && latestRun.SentUtcTicks > 0)
                    ? new DateTime(latestRun.SentUtcTicks, DateTimeKind.Utc)
                    : DateTime.UtcNow;
            }

            _queueTimer = new Timer();
            _queueTimer.Interval = 1000;
            _queueTimer.Tick += OnQueueTimerTick;

            InitializeWindow();
            BuildContextMenu();
            BuildChrome();
            BuildTrayIcon();
            BuildOrb();

            Load += OnFormLoad;
            FormClosing += OnFormClosing;
            Move += OnFormBoundsChanged;
            Resize += OnFormBoundsChanged;
            ResizeBegin += OnFormResizeBegin;
            ResizeEnd += OnFormResizeEnd;
            KeyPreview = true;
            KeyDown += OnFormKeyDown;
            SystemEvents.DisplaySettingsChanged += OnDisplaySettingsChanged;
        }

        private void OnDisplaySettingsChanged(object sender, EventArgs e)
        {
            try
            {
                if (IsDisposed || !IsHandleCreated) return;
                BeginInvoke(new Action(delegate
                {
                    if (IsDisposed) return;
                    _dpiScale = NativeMethods.GetDpiScaleForWindow(Handle);
                    ApplyResponsiveMinSize();
                    Bounds = ClampRectToScreen(Bounds);
                    ClampQueuePanelHeight();
                }));
            }
            catch { }
        }

        private void ApplyResponsiveMinSize()
        {
            Screen scr = Screen.FromRectangle(Bounds.Width > 0 ? Bounds : Screen.PrimaryScreen.WorkingArea);
            Rectangle wa = scr.WorkingArea;
            int minW = Math.Min(S(340), Math.Max(260, wa.Width - 20));
            int minH = Math.Min(S(380), Math.Max(300, wa.Height - 20));
            MinimumSize = new Size(minW, minH);
        }

        private void ClampQueuePanelHeight()
        {
            if (_queuePanel == null || !_queuePanel.Visible) return;
            int maxAllowed = Math.Max(S(150), (int)(ClientSize.Height * 0.56));
            int desired = Math.Min(S(292), Math.Max(S(180), ClientSize.Height / 2));
            _queuePanel.Height = Math.Min(desired, maxAllowed);
        }

        private static float DetectDpiScale()
        {
            try
            {
                using (Graphics g = Graphics.FromHwnd(IntPtr.Zero))
                {
                    float s = g.DpiX / 96f;
                    return s < 1.0f ? 1.0f : s;
                }
            }
            catch
            {
                return 1.0f;
            }
        }

        private int S(int px)
        {
            return (int)Math.Round(px * _dpiScale);
        }

        protected override CreateParams CreateParams
        {
            get
            {
                CreateParams cp = base.CreateParams;
                cp.ClassStyle |= NativeMethods.CS_DROPSHADOW;
                return cp;
            }
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Rectangle rc = ClientRectangle;
            if (rc.Width > 0 && rc.Height > 0)
            {
                using (LinearGradientBrush grad = new LinearGradientBrush(
                    rc,
                    Color.FromArgb(30, 36, 46),
                    Color.FromArgb(14, 16, 21),
                    LinearGradientMode.Vertical))
                {
                    ColorBlend blend = new ColorBlend();
                    blend.Colors = new Color[]
                    {
                        Color.FromArgb(32, 40, 50),
                        Color.FromArgb(18, 22, 28),
                        Color.FromArgb(14, 16, 21)
                    };
                    blend.Positions = new float[] { 0.0f, 0.25f, 1.0f };
                    grad.InterpolationColors = blend;
                    e.Graphics.FillRectangle(grad, rc);
                }
            }
        }

        private void InitializeWindow()
        {
            Text = "Dot Chat";
            AutoScaleMode = AutoScaleMode.None;
            FormBorderStyle = FormBorderStyle.None;
            StartPosition = FormStartPosition.Manual;
            MinimumSize = new Size(S(340), S(380));
            BackColor = Color.FromArgb(16, 19, 25);
            DoubleBuffered = true;
            SetStyle(ControlStyles.ResizeRedraw, true);
            ShowInTaskbar = true;

            _appIcon = IconHelper.CreateIcon(64);
            _trayIcon = IconHelper.CreateIcon(32);
            Icon = _appIcon;

            TopMost = _config.AlwaysOnTop;
            Opacity = _config.Opacity;

            RestoreOrDefaultBounds();
        }

        private void RestoreOrDefaultBounds()
        {
            int x = _config.WindowX;
            int y = _config.WindowY;
            int savedW = _config.WindowW > 0 ? _config.WindowW : S(440);
            int savedH = _config.WindowH > 0 ? _config.WindowH : S(680);

            bool hasSavedPos = !(x == -1 && y == -1) && IsRectVisibleOnAnyScreen(new Rectangle(x, y, Math.Max(200, savedW), Math.Max(200, savedH)));
            Screen targetScreen = hasSavedPos
                ? Screen.FromRectangle(new Rectangle(x, y, Math.Max(200, savedW), Math.Max(200, savedH)))
                : Screen.PrimaryScreen;
            Rectangle wa = targetScreen.WorkingArea;

            int minW = Math.Min(S(340), Math.Max(260, wa.Width - 20));
            int minH = Math.Min(S(380), Math.Max(300, wa.Height - 20));
            MinimumSize = new Size(minW, minH);

            int w = Math.Max(minW, Math.Min(savedW, Math.Max(minW, wa.Width - 24)));
            int h = Math.Max(minH, Math.Min(savedH, Math.Max(minH, wa.Height - 24)));

            if (!hasSavedPos)
            {
                x = wa.Right - w - Math.Min(S(48), Math.Max(8, wa.Width / 25));
                y = wa.Bottom - h - Math.Min(S(36), Math.Max(8, wa.Height / 25));
            }

            Bounds = ClampRectToScreen(new Rectangle(x, y, w, h));
        }

        private void BuildChrome()
        {
            Padding = new Padding(2);

            _outerBorderPanel = new Panel();
            _outerBorderPanel.Dock = DockStyle.Fill;
            _outerBorderPanel.BackColor = Color.FromArgb(15, 17, 21);
            Controls.Add(_outerBorderPanel);

            // 0. Whisper-thin top trigger & drag handle when header is auto-hidden
            _topTriggerStrip = new GradientPanel(Color.FromArgb(26, 32, 42), Color.FromArgb(15, 17, 21));
            _topTriggerStrip.Dock = DockStyle.Top;
            _topTriggerStrip.Height = S(4);
            _topTriggerStrip.Cursor = Cursors.SizeAll;
            _topTriggerStrip.Paint += OnTopTriggerPaint;
            _topTriggerStrip.MouseDown += OnTitleBarMouseDown;
            _topTriggerStrip.DoubleClick += OnTitleBarDoubleClick;
            _topTriggerStrip.MouseUp += OnTitleBarMouseUp;
            _topTriggerStrip.Visible = _config.AutoHideHeader;

            // 1. Slim Gradient Title Bar
            _titleBar = new GradientPanel(Color.FromArgb(28, 34, 44), Color.FromArgb(15, 17, 21));
            _titleBar.Dock = DockStyle.Top;
            _titleBar.Height = S(30);
            _titleBar.Padding = new Padding(S(6), 0, S(6), 0);
            _titleBar.MouseDown += OnTitleBarMouseDown;
            _titleBar.DoubleClick += OnTitleBarDoubleClick;
            _titleBar.MouseUp += OnTitleBarMouseUp;
            _titleBar.Visible = !_config.AutoHideHeader;

            _brandDot = new PictureBox();
            _brandDot.Size = new Size(S(15), S(15));
            _brandDot.Location = new Point(S(7), S(7));
            _brandDot.BackColor = Color.Transparent;
            _brandDot.SizeMode = PictureBoxSizeMode.Zoom;
            _brandDot.Image = IconHelper.RenderDotBitmap(S(32), false, true, 0.0);
            _brandDot.MouseDown += OnTitleBarMouseDown;
            _brandDot.DoubleClick += OnTitleBarDoubleClick;
            _titleBar.Controls.Add(_brandDot);

            _titleLabel = new Label();
            _titleLabel.Text = "Dot";
            _titleLabel.ForeColor = Color.FromArgb(196, 206, 218);
            _titleLabel.Font = new Font("Microsoft YaHei UI", 8.5f, FontStyle.Regular);
            _titleLabel.AutoSize = true;
            _titleLabel.Location = new Point(S(26), S(7));
            _titleLabel.BackColor = Color.Transparent;
            _titleLabel.MouseDown += OnTitleBarMouseDown;
            _titleLabel.DoubleClick += OnTitleBarDoubleClick;
            _titleLabel.MouseUp += OnTitleBarMouseUp;
            _titleBar.Controls.Add(_titleLabel);

            _btnPanel = new FlowLayoutPanel();
            _btnPanel.Dock = DockStyle.Right;
            _btnPanel.AutoSize = true;
            _btnPanel.AutoSizeMode = AutoSizeMode.GrowAndShrink;
            _btnPanel.FlowDirection = FlowDirection.LeftToRight;
            _btnPanel.WrapContents = false;
            _btnPanel.BackColor = Color.Transparent;
            _btnPanel.Padding = new Padding(0, S(3), 0, 0);
            _titleBar.Controls.Add(_btnPanel);

            _btnBack = MakeTitleButton(IconKind.Back, "后退", OnBackClick);
            _btnReload = MakeTitleButton(IconKind.Reload, "刷新页面 (F5)", OnReloadClick);
            _btnHome = MakeTitleButton(IconKind.Home, "回到 Dot 首页", OnHomeClick);
            _btnUrl = MakeTitleButton(IconKind.Url, "网址栏 / 自定义首页 (Ctrl+L)", OnToggleUrlBarClick);
            _btnQueue = MakeTitleButton(IconKind.Queue, "发送队列 / 排队交互 (Ctrl+Q)", OnToggleQueuePanelClick);
            _btnQueue.BadgeCount = _queueStore.Count;
            _btnLock = MakeTitleButton(IconKind.Lock, "临时锁定展开（靠边时不自动缩回，方便对照抄代码）", OnToggleLockClick);
            _btnPin = MakeTitleButton(IconKind.Pin, "切换始终置顶", OnTogglePinClick);
            _btnOpacity = MakeTitleButton(IconKind.Opacity, "调节透明度（支持滚轮微调）", OnToggleOpacityBarClick);
            _btnCollapse = MakeTitleButton(IconKind.CollapseToDot, "收起为边缘悬浮态 (双击顶部)", OnCollapseClick);
            _btnClose = MakeTitleButton(IconKind.Close, "收起到系统托盘（右键托盘可退出）", OnHideToTrayClick);
            _btnClose.IsDanger = true;
            _btnOpacity.MouseWheel += OnOpacityButtonWheel;

            _btnPin.IsActive = _config.AlwaysOnTop;

            _btnPanel.Controls.Add(_btnBack);
            _btnPanel.Controls.Add(_btnReload);
            _btnPanel.Controls.Add(_btnHome);
            _btnPanel.Controls.Add(_btnUrl);
            _btnPanel.Controls.Add(_btnQueue);

            Panel divider = new Panel();
            divider.Size = new Size(1, S(14));
            divider.Margin = new Padding(S(2), S(5), S(3), 0);
            divider.BackColor = Color.FromArgb(46, 54, 66);
            _btnPanel.Controls.Add(divider);

            _btnPanel.Controls.Add(_btnLock);
            _btnPanel.Controls.Add(_btnPin);
            _btnPanel.Controls.Add(_btnOpacity);
            _btnPanel.Controls.Add(_btnCollapse);
            _btnPanel.Controls.Add(_btnClose);

            // 2. Collapsible URL Bar
            _urlBar = new Panel();
            _urlBar.Dock = DockStyle.Top;
            _urlBar.Height = S(34);
            _urlBar.BackColor = Color.FromArgb(22, 26, 33);
            _urlBar.Padding = new Padding(S(8), S(4), S(8), S(4));
            _urlBar.Visible = false;

            _btnSetHome = MakeSmallBarButton("设为首页", S(74));
            _btnSetHome.Dock = DockStyle.Right;
            _btnSetHome.AutoSize = true;
            _btnSetHome.AutoSizeMode = AutoSizeMode.GrowAndShrink;
            _btnSetHome.Padding = new Padding(S(6), 0, S(6), 0);
            _btnSetHome.Click += OnSetHomeClick;
            _toolTip.SetToolTip(_btnSetHome, "把当前输入的网址保存为默认首页");

            Panel urlSpacer = new Panel();
            urlSpacer.Dock = DockStyle.Right;
            urlSpacer.Width = S(5);

            _btnGo = MakeSmallBarButton("前往", S(48));
            _btnGo.Dock = DockStyle.Right;
            _btnGo.AutoSize = true;
            _btnGo.AutoSizeMode = AutoSizeMode.GrowAndShrink;
            _btnGo.Padding = new Padding(S(8), 0, S(8), 0);
            _btnGo.BackColor = Color.FromArgb(16, 163, 127);
            _btnGo.ForeColor = Color.White;
            _btnGo.Click += OnNavigateUrlBarClick;

            Panel urlSpacer2 = new Panel();
            urlSpacer2.Dock = DockStyle.Right;
            urlSpacer2.Width = S(5);

            _urlTextBox = new TextBox();
            _urlTextBox.Dock = DockStyle.Fill;
            _urlTextBox.BackColor = Color.FromArgb(14, 16, 21);
            _urlTextBox.ForeColor = Color.FromArgb(230, 237, 243);
            _urlTextBox.BorderStyle = BorderStyle.FixedSingle;
            _urlTextBox.Font = new Font("Segoe UI", 9f);
            _urlTextBox.Text = _config.HomeUrl;
            _urlTextBox.KeyDown += OnUrlTextBoxKeyDown;

            _urlBar.Controls.Add(_urlTextBox);
            _urlBar.Controls.Add(urlSpacer2);
            _urlBar.Controls.Add(_btnGo);
            _urlBar.Controls.Add(urlSpacer);
            _urlBar.Controls.Add(_btnSetHome);

            // 3. Collapsible Opacity Bar
            _opacityBar = new Panel();
            _opacityBar.Dock = DockStyle.Top;
            _opacityBar.Height = S(34);
            _opacityBar.BackColor = Color.FromArgb(22, 26, 33);
            _opacityBar.Padding = new Padding(S(10), S(4), S(10), S(4));
            _opacityBar.Visible = false;

            _opacityLabel = new Label();
            _opacityLabel.Dock = DockStyle.Left;
            _opacityLabel.Width = S(84);
            _opacityLabel.TextAlign = ContentAlignment.MiddleLeft;
            _opacityLabel.ForeColor = Color.FromArgb(210, 218, 228);
            _opacityLabel.Font = new Font("Microsoft YaHei UI", 8.5f);
            _opacityLabel.Text = FormatOpacityLabel(_config.Opacity);

            FlowLayoutPanel presetPanel = new FlowLayoutPanel();
            presetPanel.Dock = DockStyle.Right;
            presetPanel.AutoSize = true;
            presetPanel.AutoSizeMode = AutoSizeMode.GrowAndShrink;
            presetPanel.WrapContents = false;
            presetPanel.Padding = new Padding(S(4), S(1), 0, 0);

            int[] presets = new int[] { 100, 90, 75, 55 };
            for (int i = 0; i < presets.Length; i++)
            {
                int pct = presets[i];
                Button pb = MakeSmallBarButton(pct + "%", S(38));
                pb.Height = S(22);
                pb.Margin = new Padding(S(3), 0, 0, 0);
                pb.Click += delegate { ApplyOpacity(pct / 100.0); };
                presetPanel.Controls.Add(pb);
            }

            _opacitySlider = new TrackBar();
            _opacitySlider.Dock = DockStyle.Fill;
            _opacitySlider.Minimum = 35;
            _opacitySlider.Maximum = 100;
            _opacitySlider.TickStyle = TickStyle.None;
            _opacitySlider.BackColor = Color.FromArgb(22, 26, 33);
            _opacitySlider.Value = Math.Max(35, Math.Min(100, (int)Math.Round(_config.Opacity * 100)));
            _opacitySlider.ValueChanged += OnOpacitySliderChanged;

            _opacityBar.Controls.Add(_opacitySlider);
            _opacityBar.Controls.Add(presetPanel);
            _opacityBar.Controls.Add(_opacityLabel);

            // 4. Content Host + Loading Splash + WebView2
            _contentHost = new Panel();
            _contentHost.Dock = DockStyle.Fill;
            _contentHost.BackColor = Color.FromArgb(15, 17, 21);

            _webView = new WebView2();
            _webView.Dock = DockStyle.Fill;
            _webView.DefaultBackgroundColor = Color.FromArgb(255, 15, 17, 21);
            _webView.ZoomFactorChanged += OnWebViewZoomFactorChanged;

            _loadingPanel = new Panel();
            _loadingPanel.Dock = DockStyle.Fill;
            _loadingPanel.BackColor = Color.FromArgb(15, 17, 21);

            _loadingLabel = new Label();
            _loadingLabel.Dock = DockStyle.Fill;
            _loadingLabel.TextAlign = ContentAlignment.MiddleCenter;
            _loadingLabel.ForeColor = Color.FromArgb(148, 158, 174);
            _loadingLabel.Font = new Font("Microsoft YaHei UI", 9.5f);
            _loadingLabel.Text = "正在启动 Dot 悬浮窗...\n\n鼠标移到顶部边缘呼出控制栏\n拖靠屏幕边缘自动收成极细胶囊 / 悬浮球";
            _loadingPanel.Controls.Add(_loadingLabel);

            _retryButton = MakeSmallBarButton("重新加载", S(88));
            _retryButton.Height = S(30);
            _retryButton.Visible = false;
            _retryButton.Click += async delegate { await InitializeWebViewAsync(); };
            _loadingPanel.Controls.Add(_retryButton);

            _contentHost.Controls.Add(_webView);
            _contentHost.Controls.Add(_loadingPanel);
            _loadingPanel.BringToFront();

            _queuePanel = new QueuePanel(_queueStore, _config, _dpiScale);
            _queuePanel.SendNowRequested += OnQueueSendNowRequested;
            _queuePanel.CloseRequested += delegate { SetQueuePanelVisible(false); };

            _outerBorderPanel.Controls.Add(_contentHost);
            _outerBorderPanel.Controls.Add(_queuePanel);
            _outerBorderPanel.Controls.Add(_opacityBar);
            _outerBorderPanel.Controls.Add(_urlBar);
            _outerBorderPanel.Controls.Add(_titleBar);
            _outerBorderPanel.Controls.Add(_topTriggerStrip);
        }

        private void OnTopTriggerPaint(object sender, PaintEventArgs e)
        {
            Rectangle rc = _topTriggerStrip.ClientRectangle;
            if (rc.Width <= 0 || rc.Height <= 0) return;

            int pillW = S(32);
            int pillH = Math.Max(2, S(2));
            int x = (rc.Width - pillW) / 2;
            int y = Math.Max(0, (rc.Height - pillH) / 2);
            Color hint = _lockExpanded
                ? Color.FromArgb(130, 52, 211, 153)
                : Color.FromArgb(52, 180, 195, 215);
            using (SolidBrush b = new SolidBrush(hint))
            {
                e.Graphics.FillRectangle(b, x, y, pillW, pillH);
            }
        }

        private TitleBarButton MakeTitleButton(IconKind kind, string tip, EventHandler onClick)
        {
            TitleBarButton btn = new TitleBarButton(kind);
            btn.Size = new Size(S(24), S(24));
            btn.Margin = new Padding(S(1), 0, 0, 0);
            btn.Click += onClick;
            _toolTip.SetToolTip(btn, tip);
            return btn;
        }

        private static Button MakeSmallBarButton(string text, int width)
        {
            Button btn = new Button();
            btn.Text = text;
            btn.Width = width;
            btn.FlatStyle = FlatStyle.Flat;
            btn.FlatAppearance.BorderSize = 0;
            btn.BackColor = Color.FromArgb(40, 46, 58);
            btn.ForeColor = Color.FromArgb(228, 234, 242);
            btn.Font = new Font("Microsoft YaHei UI", 8.2f);
            btn.Cursor = Cursors.Hand;
            return btn;
        }

        private void BuildContextMenu()
        {
            _trayMenu = new ContextMenuStrip();
            _trayMenu.Renderer = new DarkMenuRenderer();
            _trayMenu.ForeColor = Color.FromArgb(230, 237, 243);
            _trayMenu.BackColor = Color.FromArgb(22, 26, 33);
            _trayMenu.ShowImageMargin = false;
            _trayMenu.ShowCheckMargin = true;
            _trayMenu.Font = new Font("Microsoft YaHei UI", 9f);

            ToolStripMenuItem miExpand = new ToolStripMenuItem("展开聊天窗");
            miExpand.Click += delegate { ExpandChatWindow(true, false, true); };

            ToolStripMenuItem miCollapse = new ToolStripMenuItem("折叠为边缘悬浮态");
            miCollapse.Click += delegate { CollapseToOrb(true, true); };

            ToolStripMenuItem miQuickSend = new ToolStripMenuItem("剪贴板直达 Dot");
            miQuickSend.Click += delegate { HandleQuickSendClipboard(); };

            ToolStripMenuItem miQueue = new ToolStripMenuItem("发送队列 / 排队交互 (Ctrl+Q)");
            miQueue.Click += delegate
            {
                ExpandChatWindow(true, false, false);
                SetQueuePanelVisible(true);
            };

            ToolStripMenuItem miHistory = new ToolStripMenuItem("查看已发历史");
            miHistory.Click += delegate
            {
                ExpandChatWindow(true, false, false);
                SetQueuePanelVisible(true);
                if (_queuePanel != null) _queuePanel.SwitchToHistoryTab();
            };

            _miPauseResume = new ToolStripMenuItem("暂停队列发送");
            _miPauseResume.Click += delegate { ToggleQueuePaused(); };

            _miSendNextNow = new ToolStripMenuItem("立即发送队首任务");
            _miSendNextNow.Click += delegate
            {
                QueuedMessage head = _queueStore.PeekFirst();
                if (head != null) OnQueueSendNowRequested(head.Id);
            };

            _miToggleMode = new ToolStripMenuItem("切换发送模式（智能/定时）");
            _miToggleMode.Click += delegate
            {
                _queueStore.SetSendMode(_queueStore.IsSmartMode ? "interval" : "smart");
            };

            ToolStripMenuItem miHome = new ToolStripMenuItem("打开 Dot 首页");
            miHome.Click += OnHomeClick;

            _miLockExpanded = new ToolStripMenuItem("临时锁定展开（靠边不自动收起）");
            _miLockExpanded.Checked = _lockExpanded;
            _miLockExpanded.Click += delegate { ToggleLockExpanded(); };

            _miTopMost = new ToolStripMenuItem("始终置顶");
            _miTopMost.Checked = _config.AlwaysOnTop;
            _miTopMost.Click += delegate { ToggleAlwaysOnTop(); };

            // Edge appearance submenu
            ToolStripMenuItem miOrbStyleRoot = new ToolStripMenuItem("悬浮态样式");
            StyleSubMenu(miOrbStyleRoot);
            _miStyleNotch = new ToolStripMenuItem("顶部居中灵动刘海（永远置顶）");
            _miStyleNotch.Click += delegate { SetOrbStyle("notch"); };
            _miStylePill = new ToolStripMenuItem("极细贴边胶囊（超低存在感）");
            _miStylePill.Click += delegate { SetOrbStyle("pill"); };
            _miStyleOrb = new ToolStripMenuItem("柔和渐变圆球");
            _miStyleOrb.Click += delegate { SetOrbStyle("orb"); };
            miOrbStyleRoot.DropDownItems.Add(_miStyleNotch);
            miOrbStyleRoot.DropDownItems.Add(_miStylePill);
            miOrbStyleRoot.DropDownItems.Add(_miStyleOrb);
            SyncOrbStyleChecks();

            // Behavior submenu
            ToolStripMenuItem miBehaviorRoot = new ToolStripMenuItem("外观与隐身设置");
            StyleSubMenu(miBehaviorRoot);

            _miAutoHideHeader = new ToolStripMenuItem("顶部控制栏自动隐藏");
            _miAutoHideHeader.Checked = _config.AutoHideHeader;
            _miAutoHideHeader.Click += delegate
            {
                _config.AutoHideHeader = !_config.AutoHideHeader;
                _miAutoHideHeader.Checked = _config.AutoHideHeader;
                ApplyHeaderVisibilityMode();
                _config.Save();
            };

            _miAutoEdgeHide = new ToolStripMenuItem("靠边自动折叠 / 悬停展开");
            _miAutoEdgeHide.Checked = _config.AutoEdgeHide;
            _miAutoEdgeHide.Click += delegate
            {
                _config.AutoEdgeHide = !_config.AutoEdgeHide;
                _miAutoEdgeHide.Checked = _config.AutoEdgeHide;
                _config.Save();
            };

            _miDimUnfocused = new ToolStripMenuItem("失焦自动降低存在感");
            _miDimUnfocused.Checked = _config.DimWhenUnfocused;
            _miDimUnfocused.Click += delegate
            {
                _config.DimWhenUnfocused = !_config.DimWhenUnfocused;
                _miDimUnfocused.Checked = _config.DimWhenUnfocused;
                if (!_config.DimWhenUnfocused)
                {
                    Opacity = _config.Opacity;
                    _currentVisualOpacity = _config.Opacity;
                }
                _config.Save();
            };

            _miHideFullscreen = new ToolStripMenuItem("全屏应用时自动隐藏");
            _miHideFullscreen.Checked = _config.HideInFullscreen;
            _miHideFullscreen.Click += delegate
            {
                _config.HideInFullscreen = !_config.HideInFullscreen;
                _miHideFullscreen.Checked = _config.HideInFullscreen;
                if (!_config.HideInFullscreen && _hiddenForFullscreen && _isCollapsed && _orbForm != null)
                {
                    _hiddenForFullscreen = false;
                    _orbForm.Show();
                    _orbForm.EnsureTopMost();
                }
                _config.Save();
            };

            _miUnreadPulse = new ToolStripMenuItem("Dot 回复完成时静默呼吸灯");
            _miUnreadPulse.Checked = _config.UnreadPulse;
            _miUnreadPulse.Click += delegate
            {
                _config.UnreadPulse = !_config.UnreadPulse;
                _miUnreadPulse.Checked = _config.UnreadPulse;
                if (!_config.UnreadPulse && _orbForm != null) _orbForm.SetUnreadAlert(false);
                _config.Save();
            };

            _miCompactCss = new ToolStripMenuItem("网页极简细滚动条美化");
            _miCompactCss.Checked = _config.CompactCss;
            _miCompactCss.Click += delegate
            {
                _config.CompactCss = !_config.CompactCss;
                _miCompactCss.Checked = _config.CompactCss;
                _config.Save();
                ApplyCompactCssLive();
            };

            _miEdgeSnap = new ToolStripMenuItem("拖动悬浮球自动贴边");
            _miEdgeSnap.Checked = _config.EdgeSnap;
            _miEdgeSnap.Click += delegate
            {
                _config.EdgeSnap = !_config.EdgeSnap;
                _miEdgeSnap.Checked = _config.EdgeSnap;
                _config.Save();
            };

            _miSmartPeek = new ToolStripMenuItem("悬浮球半隐贴边（悬停滑出）");
            _miSmartPeek.Checked = _config.OrbSmartPeek;
            _miSmartPeek.Click += delegate
            {
                _config.OrbSmartPeek = !_config.OrbSmartPeek;
                _miSmartPeek.Checked = _config.OrbSmartPeek;
                _config.Save();
                if (_orbForm != null) _orbForm.ApplySmartPeekSetting();
            };

            _miFastTrack = new ToolStripMenuItem("检测到完工回执 (DONE/PUSHED) 后 12s 加速发下一条");
            _miFastTrack.Checked = _config.FastTrackOnPushed;
            _miFastTrack.Click += delegate
            {
                _config.FastTrackOnPushed = !_config.FastTrackOnPushed;
                _miFastTrack.Checked = _config.FastTrackOnPushed;
                _config.Save();
            };

            _miAutoContinue = new ToolStripMenuItem("完工守门员：未见完工回执自动催更续跑");
            _miAutoContinue.Checked = _config.AutoContinueUntilPushed;
            _miAutoContinue.Click += delegate
            {
                _config.AutoContinueUntilPushed = !_config.AutoContinueUntilPushed;
                _miAutoContinue.Checked = _config.AutoContinueUntilPushed;
                _config.Save();
            };

            _miStrictGate = new ToolStripMenuItem("强完工门禁：未见回执绝不跳发下一条");
            _miStrictGate.Checked = _config.StrictCompletionGate;
            _miStrictGate.Click += delegate
            {
                _config.StrictCompletionGate = !_config.StrictCompletionGate;
                _miStrictGate.Checked = _config.StrictCompletionGate;
                _config.Save();
            };

            _miAutoPauseBlocked = new ToolStripMenuItem("遇到外部环境阻塞 (权限/脏文件/冲突) 自动暂停");
            _miAutoPauseBlocked.Checked = _config.AutoPauseOnBlocked;
            _miAutoPauseBlocked.Click += delegate
            {
                _config.AutoPauseOnBlocked = !_config.AutoPauseOnBlocked;
                _miAutoPauseBlocked.Checked = _config.AutoPauseOnBlocked;
                _config.Save();
            };

            _miAutoWrapUp = new ToolStripMenuItem("续跑达上限自动兜底收口 (不堵死后续队列)");
            _miAutoWrapUp.Checked = _config.AutoWrapUpOnContinueCap;
            _miAutoWrapUp.Click += delegate
            {
                _config.AutoWrapUpOnContinueCap = !_config.AutoWrapUpOnContinueCap;
                _miAutoWrapUp.Checked = _config.AutoWrapUpOnContinueCap;
                _config.Save();
            };

            _miPreventSleep = new ToolStripMenuItem("防系统休眠（队列运行时不断网，允许息屏）");
            _miPreventSleep.Checked = _config.PreventSleepWhileQueued;
            _miPreventSleep.Click += delegate
            {
                _config.PreventSleepWhileQueued = !_config.PreventSleepWhileQueued;
                _miPreventSleep.Checked = _config.PreventSleepWhileQueued;
                _config.Save();
                if (!_config.PreventSleepWhileQueued)
                {
                    NativeMethods.SetPreventSystemSleep(false);
                }
            };

            _miMaxAutoContinueRoot = new ToolStripMenuItem("单任务最大自动催更次数");
            StyleSubMenu(_miMaxAutoContinueRoot);
            int[] capLevels = new int[] { 3, 6, 10, 15 };
            for (int i = 0; i < capLevels.Length; i++)
            {
                int cap = capLevels[i];
                ToolStripMenuItem item = new ToolStripMenuItem(cap + " 次");
                item.Tag = cap;
                item.Click += delegate
                {
                    _config.MaxAutoContinuePerTask = cap;
                    _config.Save();
                    SyncMaxAutoContinueChecks();
                };
                _miMaxAutoContinueRoot.DropDownItems.Add(item);
            }
            SyncMaxAutoContinueChecks();

            _miChatMirror = new ToolStripMenuItem("本地保存对话镜像日志 (仅存本机)");
            _miChatMirror.Checked = _config.MirrorChatLog;
            _miChatMirror.Click += delegate
            {
                _config.MirrorChatLog = !_config.MirrorChatLog;
                _miChatMirror.Checked = _config.MirrorChatLog;
                _config.Save();
            };

            miBehaviorRoot.DropDownItems.Add(_miAutoHideHeader);
            miBehaviorRoot.DropDownItems.Add(_miAutoEdgeHide);
            miBehaviorRoot.DropDownItems.Add(_miDimUnfocused);
            miBehaviorRoot.DropDownItems.Add(_miHideFullscreen);
            miBehaviorRoot.DropDownItems.Add(_miUnreadPulse);
            miBehaviorRoot.DropDownItems.Add(_miCompactCss);
            miBehaviorRoot.DropDownItems.Add(_miEdgeSnap);
            miBehaviorRoot.DropDownItems.Add(new ToolStripSeparator());
            miBehaviorRoot.DropDownItems.Add(_miSmartPeek);
            miBehaviorRoot.DropDownItems.Add(_miFastTrack);
            miBehaviorRoot.DropDownItems.Add(_miStrictGate);
            miBehaviorRoot.DropDownItems.Add(_miAutoContinue);
            miBehaviorRoot.DropDownItems.Add(_miAutoPauseBlocked);
            miBehaviorRoot.DropDownItems.Add(_miAutoWrapUp);
            miBehaviorRoot.DropDownItems.Add(_miPreventSleep);
            miBehaviorRoot.DropDownItems.Add(_miMaxAutoContinueRoot);
            miBehaviorRoot.DropDownItems.Add(_miChatMirror);

            // Opacity submenu
            _miOpacityRoot = new ToolStripMenuItem("基础透明度");
            StyleSubMenu(_miOpacityRoot);
            int[] levels = new int[] { 100, 94, 85, 75, 65, 50 };
            for (int i = 0; i < levels.Length; i++)
            {
                int pct = levels[i];
                ToolStripMenuItem item = new ToolStripMenuItem(pct + "%");
                item.Tag = pct;
                item.Click += delegate { ApplyOpacity(pct / 100.0); };
                _miOpacityRoot.DropDownItems.Add(item);
            }

            // Zoom submenu
            _miZoomRoot = new ToolStripMenuItem("页面缩放比例");
            StyleSubMenu(_miZoomRoot);
            int[] zooms = new int[] { 80, 85, 90, 95, 100, 110 };
            for (int i = 0; i < zooms.Length; i++)
            {
                int z = zooms[i];
                ToolStripMenuItem item = new ToolStripMenuItem(z + "%");
                item.Tag = z;
                item.Click += delegate { ApplyZoom(z / 100.0); };
                _miZoomRoot.DropDownItems.Add(item);
            }

            ToolStripMenuItem miProjectSettings = new ToolStripMenuItem("工作模式与模板设置...");
            miProjectSettings.Click += delegate { ShowProjectSettingsDialog(); };

            ToolStripMenuItem miHotkeys = new ToolStripMenuItem("自定义快捷键...");
            miHotkeys.Click += delegate { ShowHotkeySettingsDialog(); };

            _miRememberUrl = new ToolStripMenuItem("记忆上次打开的对话页");
            _miRememberUrl.Checked = _config.RememberLastUrl;
            _miRememberUrl.Click += delegate
            {
                _config.RememberLastUrl = !_config.RememberLastUrl;
                _miRememberUrl.Checked = _config.RememberLastUrl;
                _config.Save();
            };

            _miAutoStart = new ToolStripMenuItem("开机自动启动");
            _miAutoStart.Checked = StartupHelper.IsEnabled();
            _miAutoStart.Click += delegate
            {
                bool next = !_miAutoStart.Checked;
                StartupHelper.SetEnabled(next);
                _miAutoStart.Checked = StartupHelper.IsEnabled();
            };

            ToolStripMenuItem miClearCache = new ToolStripMenuItem("清除缓存 / 重新登录");
            miClearCache.Click += async delegate { await ClearCacheAndReloadAsync(); };

            ToolStripMenuItem miResetPos = new ToolStripMenuItem("重置窗口与悬浮态位置");
            miResetPos.Click += delegate { ResetPositions(); };

            ToolStripMenuItem miExit = new ToolStripMenuItem("退出 Dot Chat");
            miExit.Click += delegate { ExitApplication(); };

            _trayMenu.Items.Add(miExpand);
            _trayMenu.Items.Add(miCollapse);
            _trayMenu.Items.Add(miQuickSend);
            _trayMenu.Items.Add(miQueue);
            _trayMenu.Items.Add(miHistory);
            _trayMenu.Items.Add(new ToolStripSeparator());
            _trayMenu.Items.Add(_miPauseResume);
            _trayMenu.Items.Add(_miSendNextNow);
            _trayMenu.Items.Add(_miToggleMode);
            _trayMenu.Items.Add(miHome);
            _trayMenu.Opening += OnTrayMenuOpening;
            _trayMenu.Items.Add(new ToolStripSeparator());
            _trayMenu.Items.Add(_miLockExpanded);
            _trayMenu.Items.Add(_miTopMost);
            _trayMenu.Items.Add(miOrbStyleRoot);
            _trayMenu.Items.Add(miBehaviorRoot);
            _trayMenu.Items.Add(_miOpacityRoot);
            _trayMenu.Items.Add(_miZoomRoot);
            _trayMenu.Items.Add(miProjectSettings);
            _trayMenu.Items.Add(miHotkeys);
            _trayMenu.Items.Add(_miRememberUrl);
            _trayMenu.Items.Add(_miAutoStart);
            _trayMenu.Items.Add(new ToolStripSeparator());
            _trayMenu.Items.Add(miClearCache);
            _trayMenu.Items.Add(miResetPos);
            _trayMenu.Items.Add(miExit);

            SyncOpacityMenuChecks();
            SyncZoomMenuChecks();
        }

        private static void StyleSubMenu(ToolStripMenuItem parent)
        {
            ToolStripDropDownMenu drop = parent.DropDown as ToolStripDropDownMenu;
            if (drop != null)
            {
                drop.ShowImageMargin = false;
                drop.ShowCheckMargin = true;
                drop.BackColor = Color.FromArgb(22, 26, 33);
            }
        }

        private bool IsNotchStyle
        {
            get { return string.Equals(_config.OrbStyle, "notch", StringComparison.OrdinalIgnoreCase); }
        }

        private void SyncOrbStyleChecks()
        {
            bool isNotch = IsNotchStyle;
            bool isPill = string.Equals(_config.OrbStyle, "pill", StringComparison.OrdinalIgnoreCase);
            if (_miStyleNotch != null) _miStyleNotch.Checked = isNotch;
            if (_miStylePill != null) _miStylePill.Checked = isPill;
            if (_miStyleOrb != null) _miStyleOrb.Checked = !isNotch && !isPill;
        }

        private void SetOrbStyle(string style)
        {
            _config.OrbStyle = style;
            _config.Save();
            SyncOrbStyleChecks();
            if (_orbForm != null)
            {
                _orbForm.ApplyStyleAndSnap();
                if (IsNotchStyle)
                {
                    if (!_orbForm.Visible) _orbForm.Show();
                    _orbForm.EnsureTopMost();
                }
                else if (!_isCollapsed && _orbForm.Visible)
                {
                    _orbForm.Hide();
                }
            }
        }

        private void BuildTrayIcon()
        {
            _notifyIcon = new NotifyIcon();
            _notifyIcon.Icon = _trayIcon;
            _notifyIcon.Text = "Dot Chat 悬浮窗";
            _notifyIcon.ContextMenuStrip = _trayMenu;
            _notifyIcon.Visible = true;
            _notifyIcon.MouseClick += OnTrayMouseClick;
        }

        private void OnTrayMenuOpening(object sender, System.ComponentModel.CancelEventArgs e)
        {
            if (_miPauseResume != null)
            {
                _miPauseResume.Text = _queueStore.IsPaused ? "恢复队列发送" : "暂停队列发送";
            }
            if (_miSendNextNow != null)
            {
                _miSendNextNow.Enabled = _queueStore.Count > 0 && !_isQueueSending;
                _miSendNextNow.Text = _queueStore.Count > 0
                    ? ("立即发送队首 (" + _queueStore.Count + " 条待发)")
                    : "立即发送队首（队列为空）";
            }
            if (_miToggleMode != null)
            {
                _miToggleMode.Text = _queueStore.IsSmartMode
                    ? "当前：空闲即发（点击切定时）"
                    : "当前：定时发送（点击切空闲即发）";
            }
            if (_miSmartPeek != null) _miSmartPeek.Checked = _config.OrbSmartPeek;
            if (_miFastTrack != null) _miFastTrack.Checked = _config.FastTrackOnPushed;
            if (_miStrictGate != null) _miStrictGate.Checked = _config.StrictCompletionGate;
            if (_miAutoContinue != null) _miAutoContinue.Checked = _config.AutoContinueUntilPushed;
            if (_miAutoPauseBlocked != null) _miAutoPauseBlocked.Checked = _config.AutoPauseOnBlocked;
            if (_miAutoWrapUp != null) _miAutoWrapUp.Checked = _config.AutoWrapUpOnContinueCap;
            if (_miPreventSleep != null) _miPreventSleep.Checked = _config.PreventSleepWhileQueued;
            if (_miChatMirror != null) _miChatMirror.Checked = _config.MirrorChatLog;
            SyncMaxAutoContinueChecks();
        }

        private void SyncMaxAutoContinueChecks()
        {
            if (_miMaxAutoContinueRoot == null) return;
            foreach (ToolStripItem item in _miMaxAutoContinueRoot.DropDownItems)
            {
                ToolStripMenuItem mi = item as ToolStripMenuItem;
                if (mi != null && mi.Tag is int)
                {
                    mi.Checked = ((int)mi.Tag == _config.MaxAutoContinuePerTask);
                }
            }
        }

        private void ToggleQueuePaused()
        {
            bool next = !_queueStore.IsPaused;
            if (!next)
            {
                // Resuming manually clears previous blocked / cap circuit breaker
                _blockedForCurrentSend = false;
                _lastReplyWasTechBlocked = false;
                _wrapUpAttemptedForCurrentSend = false;
                _wrapUpAttemptCount = 0;
                _progressHeartbeatCount = 0;
                _needsAttention = false;
                _attentionReason = "";
                _autoContinueCount = 0;
            }
            _queueStore.SetPaused(next);
            if (_orbForm != null)
            {
                _orbForm.FlashBadge(next ? "||" : ">", next ? Color.FromArgb(245, 158, 11) : Color.FromArgb(52, 211, 153));
            }
        }

        private void BuildOrb()
        {
            _orbForm = new DotOrbForm(_config, _trayMenu);
            _orbForm.PositionInitialOrRestore();
            _orbForm.OrbClicked += delegate
            {
                if (IsNotchStyle && Visible && !_isCollapsed)
                {
                    CollapseToOrb(true, false);
                }
                else
                {
                    ExpandFromOrb(false);
                }
            };
            _orbForm.OrbHoverExpand += delegate { ExpandFromOrb(true); };
            _orbForm.OrbDragExpand += delegate { ExpandFromOrb(false); };
            _orbForm.OrbMiddleClicked += delegate { ToggleQueuePaused(); };
            _orbForm.OrbDroppedText += delegate(string droppedText)
            {
                if (!string.IsNullOrWhiteSpace(droppedText))
                {
                    _queueStore.Enqueue(droppedText);
                    if (_orbForm != null)
                    {
                        _orbForm.FlashBadge("+1", Color.FromArgb(52, 211, 153));
                    }
                }
            };
            if (IsNotchStyle)
            {
                _orbForm.Show();
                _orbForm.EnsureTopMost();
            }
        }

        private async void OnFormLoad(object sender, EventArgs e)
        {
            NativeMethods.TryApplyWindows11Style(Handle);
            RegisterAllHotkeys();
            _interactionTimer.Start();
            _fullscreenTimer.Start();
            _queueTimer.Start();

            bool startCollapsed = _config.StartCollapsed;
            if (startCollapsed)
            {
                // Keep window realized & visible at 0 opacity during WebView2 init
                // so EnsureCoreWebView2Async never deadlocks on a hidden WinForms HWND.
                Opacity = 0.0;
                ShowInTaskbar = false;
            }

            await InitializeWebViewAsync();

            if (startCollapsed && !_isExiting)
            {
                FinishCollapseToOrb(false);
                Opacity = _config.Opacity;
            }

            if (!_config.ShownFirstRunTip && !_isExiting && _notifyIcon != null)
            {
                _config.ShownFirstRunTip = true;
                _config.Save();
                try
                {
                    _notifyIcon.ShowBalloonTip(
                        4000,
                        "DotFloatChat 已就绪",
                        "点击顶部刘海或按 " + _toggleHotkeyLabel + " 展开/收起；按 Ctrl+Q 打开排队面板，右键菜单可切换样式与工作模式。",
                        ToolTipIcon.Info);
                }
                catch { }
            }
        }

        private void ApplyHeaderVisibilityMode()
        {
            if (_config.AutoHideHeader)
            {
                _topTriggerStrip.Visible = true;
                if (!_urlBar.Visible && !_opacityBar.Visible)
                {
                    _titleBar.Visible = false;
                }
            }
            else
            {
                _topTriggerStrip.Visible = false;
                _titleBar.Visible = true;
            }
        }

        private void OnFullscreenTimerTick(object sender, EventArgs e)
        {
            if (_isExiting || !_config.HideInFullscreen || !_isCollapsed || _orbForm == null)
            {
                return;
            }

            bool fs = NativeMethods.IsAnotherAppFullscreen(_currentPid);
            if (fs && !_hiddenForFullscreen && _orbForm.Visible)
            {
                _hiddenForFullscreen = true;
                _orbForm.Hide();
            }
            else if (!fs && _hiddenForFullscreen)
            {
                _hiddenForFullscreen = false;
                if (_isCollapsed)
                {
                    _orbForm.Show();
                    _orbForm.EnsureTopMost();
                }
            }
        }

        private void OnInteractionTimerTick(object sender, EventArgs e)
        {
            if (_isExiting || _animActive || !Visible || _isCollapsed || WindowState == FormWindowState.Minimized)
            {
                return;
            }

            Point cur = Cursor.Position;
            bool insideWindow = Bounds.Contains(cur);
            bool menuOpen = _trayMenu != null && _trayMenu.Visible;
            bool subBarOpen = _urlBar.Visible || _opacityBar.Visible || (_queuePanel != null && _queuePanel.Visible);
            bool isForeground = IsWindowFocused();

            // 1. Auto-hide / reveal top control bar
            if (_config.AutoHideHeader)
            {
                bool inTopZone = cur.X >= Left && cur.X <= Right
                    && cur.Y >= Top - S(4)
                    && cur.Y <= Top + (_titleBar.Visible ? _titleBar.Height + S(10) : S(14));

                if (inTopZone || subBarOpen || menuOpen || _isDraggingOrResizing)
                {
                    _headerLeaveTicks = 0;
                    if (!_titleBar.Visible)
                    {
                        _titleBar.Visible = true;
                        _topTriggerStrip.Visible = false;
                    }
                }
                else if (_titleBar.Visible)
                {
                    _headerLeaveTicks++;
                    if (_headerLeaveTicks >= 5) // ~450ms
                    {
                        _headerLeaveTicks = 0;
                        _titleBar.Visible = false;
                        _topTriggerStrip.Visible = true;
                    }
                }
            }

            // 2. Clear hover flag once user clicks inside to focus/type
            if (_expandedByHover && isForeground)
            {
                _expandedByHover = false;
            }

            // 3. Edge-docked auto-collapse (never collapse before WebView2 finishes booting, or while locked)
            if (_webViewReady && _config.AutoEdgeHide && !_lockExpanded && !_isDraggingOrResizing && !menuOpen && !subBarOpen && IsNearScreenEdge())
            {
                Rectangle safeZone = Rectangle.Inflate(Bounds, S(18), S(18));
                bool outsideSafeZone = !safeZone.Contains(cur);

                if (outsideSafeZone && (_expandedByHover || !isForeground))
                {
                    _edgeLeaveTicks++;
                    if (_edgeLeaveTicks >= 5) // ~450ms
                    {
                        _edgeLeaveTicks = 0;
                        CollapseToOrb(true, true);
                        return;
                    }
                }
                else
                {
                    _edgeLeaveTicks = 0;
                }
            }
            else
            {
                _edgeLeaveTicks = 0;
            }

            // 4. Low-presence gentle opacity dimming when unfocused & cursor is away
            double targetOpacity = _config.Opacity;
            if (_config.DimWhenUnfocused && !insideWindow && !isForeground && !menuOpen && !subBarOpen)
            {
                targetOpacity = Math.Max(0.42, _config.Opacity * 0.78);
            }

            if (Math.Abs(_currentVisualOpacity - targetOpacity) > 0.01)
            {
                _currentVisualOpacity += (targetOpacity - _currentVisualOpacity) * 0.35;
                if (Math.Abs(_currentVisualOpacity - targetOpacity) <= 0.015)
                {
                    _currentVisualOpacity = targetOpacity;
                }
                Opacity = Math.Max(0.35, Math.Min(1.0, _currentVisualOpacity));
            }
        }

        private bool IsNearScreenEdge()
        {
            Screen scr = Screen.FromRectangle(Bounds);
            Rectangle wa = scr.WorkingArea;
            int threshold = S(12);
            return (Left <= wa.Left + threshold) || (Right >= wa.Right - threshold);
        }

        private bool IsWindowFocused()
        {
            IntPtr fg = NativeMethods.GetForegroundWindow();
            return fg == Handle || IsChildHandle(fg);
        }

        private void RegisterAllHotkeys()
        {
            NativeMethods.UnregisterHotKey(Handle, HotkeyToggleId);
            NativeMethods.UnregisterHotKey(Handle, HotkeyQuickSendId);

            bool okToggle = NativeMethods.RegisterHotKey(
                Handle,
                HotkeyToggleId,
                _config.ToggleHotkeyMod | NativeMethods.MOD_NOREPEAT,
                _config.ToggleHotkeyKey);

            if (okToggle)
            {
                _toggleHotkeyLabel = NativeMethods.FormatHotkey(_config.ToggleHotkeyMod, _config.ToggleHotkeyKey);
            }
            else
            {
                // Fallback if default conflicts
                okToggle = NativeMethods.RegisterHotKey(
                    Handle,
                    HotkeyToggleId,
                    NativeMethods.MOD_CONTROL | NativeMethods.MOD_ALT | NativeMethods.MOD_NOREPEAT,
                    (uint)Keys.D);
                _toggleHotkeyLabel = okToggle ? "Ctrl+Alt+D" : "冲突";
            }

            bool okQuick = NativeMethods.RegisterHotKey(
                Handle,
                HotkeyQuickSendId,
                _config.QuickSendHotkeyMod | NativeMethods.MOD_NOREPEAT,
                _config.QuickSendHotkeyKey);

            _quickSendHotkeyLabel = okQuick
                ? NativeMethods.FormatHotkey(_config.QuickSendHotkeyMod, _config.QuickSendHotkeyKey)
                : "冲突";

            string tip = "Dot Chat (" + _toggleHotkeyLabel + " 呼出 | " + _quickSendHotkeyLabel + " 贴板直达)";
            if (tip.Length > 63) tip = "Dot Chat (" + _toggleHotkeyLabel + ")";
            _notifyIcon.Text = tip;
            _toolTip.SetToolTip(_btnCollapse, "收起为边缘悬浮态 (双击顶部 / " + _toggleHotkeyLabel + ")");
        }

        private bool IsGitWorkflowMode
        {
            get { return string.Equals(_config.WorkflowProfile, "git", StringComparison.OrdinalIgnoreCase); }
        }

        private void ShowProjectSettingsDialog()
        {
            float dlgDpi = NativeMethods.GetDpiScaleForWindow(Handle);
            using (ProjectSettingsDialog dlg = new ProjectSettingsDialog(_config, dlgDpi))
            {
                if (dlg.ShowDialog(this) == DialogResult.OK)
                {
                    _config.WorkflowProfile = dlg.WorkflowProfile;
                    _config.ProjectWorkDir = dlg.ProjectWorkDir;
                    _config.ProjectBranch = dlg.ProjectBranch;
                    _config.ProjectNotesPath = dlg.ProjectNotesPath;
                    _config.ProjectOpenIssuesDir = dlg.ProjectOpenIssuesDir;
                    _config.CustomTemplate = dlg.CustomTemplate;
                    _config.Save();

                    string modeLabel = IsGitWorkflowMode ? "代码仓库模式 (PUSHED:)" : "通用协作模式 (DONE:)";
                    if (_queuePanel != null) _queuePanel.SetStatusNote("已切换为：" + modeLabel, 6);
                    if (_notifyIcon != null)
                    {
                        try
                        {
                            _notifyIcon.ShowBalloonTip(2000, "工作模式与模板已保存", "当前模式：" + modeLabel, ToolTipIcon.Info);
                        }
                        catch { }
                    }
                }
            }
        }

        private void ShowHotkeySettingsDialog()
        {
            float dlgDpi = NativeMethods.GetDpiScaleForWindow(Handle);
            using (HotkeyDialog dlg = new HotkeyDialog(
                _config.ToggleHotkeyMod, _config.ToggleHotkeyKey,
                _config.QuickSendHotkeyMod, _config.QuickSendHotkeyKey,
                dlgDpi))
            {
                if (dlg.ShowDialog(this) == DialogResult.OK)
                {
                    _config.ToggleHotkeyMod = dlg.ToggleMod;
                    _config.ToggleHotkeyKey = dlg.ToggleKey;
                    _config.QuickSendHotkeyMod = dlg.QuickMod;
                    _config.QuickSendHotkeyKey = dlg.QuickKey;
                    _config.Save();
                    RegisterAllHotkeys();

                    _notifyIcon.ShowBalloonTip(
                        1800,
                        "快捷键已更新",
                        "呼出/收起: " + _toggleHotkeyLabel + "\n剪贴板直达: " + _quickSendHotkeyLabel,
                        ToolTipIcon.Info);
                }
            }
        }

        private async Task InitializeWebViewAsync()
        {
            if (_webViewReady || _webViewInitializing) return;
            _webViewInitializing = true;

            try
            {
                _retryButton.Visible = false;
                _loadingLabel.Text = "正在启动 Dot 悬浮窗 (1/3 创建浏览器环境)...";
                _loadingPanel.Visible = true;
                _loadingPanel.BringToFront();

                Directory.CreateDirectory(AppConfig.WebViewDataDir);

                CoreWebView2Environment env = null;
                try
                {
                    CoreWebView2EnvironmentOptions options = new CoreWebView2EnvironmentOptions("--disable-quic");
                    env = await CoreWebView2Environment.CreateAsync(
                        null,
                        AppConfig.WebViewDataDir,
                        options);
                }
                catch
                {
                    env = null;
                }

                if (env == null)
                {
                    // Fallback in case an existing WebView2 process uses default env options
                    env = await CoreWebView2Environment.CreateAsync(
                        null,
                        AppConfig.WebViewDataDir,
                        null);
                }

                _loadingLabel.Text = "正在启动 Dot 悬浮窗 (2/3 初始化内核)...";
                await _webView.EnsureCoreWebView2Async(env);

                CoreWebView2 core = _webView.CoreWebView2;
                core.IsMuted = true;
                core.Settings.AreDefaultContextMenusEnabled = true;
                core.Settings.AreDevToolsEnabled = true;
                core.Settings.IsStatusBarEnabled = false;
                core.Settings.IsZoomControlEnabled = true;
                core.Settings.IsSwipeNavigationEnabled = true;
                core.Settings.IsWebMessageEnabled = true;

                try
                {
                    core.Profile.PreferredTrackingPreventionLevel = CoreWebView2TrackingPreventionLevel.None;
                    core.Profile.PreferredColorScheme = CoreWebView2PreferredColorScheme.Dark;
                }
                catch { }

                core.NewWindowRequested += OnWebViewNewWindowRequested;
                core.ContentLoading += OnWebViewContentLoading;
                core.NavigationCompleted += OnWebViewNavigationCompleted;
                core.SourceChanged += OnWebViewSourceChanged;
                core.DocumentTitleChanged += OnWebViewDocumentTitleChanged;
                core.WebMessageReceived += OnWebViewMessageReceived;

                await InjectHelperScriptAsync(core);

                _webViewReady = true;
                ApplyZoom(_config.ZoomFactor);

                _loadingLabel.Text = "正在连接 Dot 页面 (3/3)...";

                string targetUrl = _config.HomeUrl;
                if (_config.RememberLastUrl && !string.IsNullOrWhiteSpace(_config.LastUrl))
                {
                    targetUrl = _config.LastUrl;
                }

                NavigateTo(targetUrl);

                // Never let the splash overlay block the live WebView2 page for long
                await Task.Delay(800);
                if (_loadingPanel.Visible && !_retryButton.Visible)
                {
                    _loadingPanel.Visible = false;
                }
            }
            catch (Exception ex)
            {
                _loadingLabel.Text = "WebView2 初始化失败：\n" + ex.Message + "\n\n请确认已关闭旧版 DotChat 并安装 WebView2 Runtime。";
                _retryButton.Location = new Point((_loadingPanel.Width - _retryButton.Width) / 2, _loadingPanel.Height / 2 + S(56));
                _retryButton.Visible = true;
                _retryButton.BringToFront();
            }
            finally
            {
                _webViewInitializing = false;
            }
        }

        private async Task InjectHelperScriptAsync(CoreWebView2 core)
        {
            string compactFlag = _config.CompactCss ? "true" : "false";
            string script =
                "(function(){" +
                "  window.__dotCompactEnabled = " + compactFlag + ";" +
                "  window.__dotQueueCount = " + _queueStore.Count + ";" +
                "  function postMsg(obj){" +
                "    try{ window.chrome.webview.postMessage(typeof obj==='string'?obj:JSON.stringify(obj)); }catch(e){}" +
                "  }" +
                "  function applyCompactCss(enable){" +
                "    var id='dotfloatchat-compact-style';" +
                "    var el=document.getElementById(id);" +
                "    if(!enable){ if(el) el.remove(); return; }" +
                "    if(el) return;" +
                "    var st=document.createElement('style');" +
                "    st.id=id;" +
                "    st.textContent=" +
                "      '::-webkit-scrollbar{width:4px!important;height:4px!important;}'+" +
                "      '::-webkit-scrollbar-track{background:transparent!important;}'+" +
                "      '::-webkit-scrollbar-thumb{background:rgba(148,163,184,0.18)!important;border-radius:4px!important;}'+" +
                "      '::-webkit-scrollbar-thumb:hover{background:rgba(148,163,184,0.42)!important;}';" +
                "    (document.head||document.documentElement).appendChild(st);" +
                "  }" +
                "  window.__dotApplyCompactCss = applyCompactCss;" +
                "  function findComposer(){" +
                "    return document.querySelector('#prompt-textarea')" +
                "      || document.querySelector('div.ProseMirror[contenteditable=\"true\"]')" +
                "      || document.querySelector('[contenteditable=\"true\"][role=\"textbox\"]')" +
                "      || document.querySelector('textarea');" +
                "  }" +
                "  function getComposerText(el){" +
                "    if(!el) return '';" +
                "    if(el.tagName==='TEXTAREA'||el.tagName==='INPUT') return (el.value||'').trim();" +
                "    return (el.innerText||el.textContent||'').replace(/\\u200B/g,'').trim();" +
                "  }" +
                "  function setComposerText(el, text){" +
                "    if(!el) return false;" +
                "    el.focus();" +
                "    if(el.tagName==='TEXTAREA'||el.tagName==='INPUT'){" +
                "      var proto = el.tagName==='TEXTAREA'?window.HTMLTextAreaElement.prototype:window.HTMLInputElement.prototype;" +
                "      var desc = Object.getOwnPropertyDescriptor(proto,'value');" +
                "      if(desc && desc.set){ desc.set.call(el, text); } else { el.value = text; }" +
                "      el.dispatchEvent(new Event('input',{bubbles:true}));" +
                "      el.dispatchEvent(new Event('change',{bubbles:true}));" +
                "      return true;" +
                "    }" +
                "    try{" +
                "      var sel=window.getSelection();" +
                "      var range=document.createRange();" +
                "      range.selectNodeContents(el);" +
                "      sel.removeAllRanges();" +
                "      sel.addRange(range);" +
                "      if(text===''){" +
                "        document.execCommand('delete',false,null);" +
                "      } else {" +
                "        document.execCommand('insertText',false,text);" +
                "      }" +
                "    }catch(e){}" +
                "    if(text!=='' && getComposerText(el)===''){" +
                "      el.innerHTML='';" +
                "      var lines=text.split(/\\r?\\n/);" +
                "      for(var i=0;i<lines.length;i++){" +
                "        var p=document.createElement('p');" +
                "        if(lines[i].length>0){ p.textContent=lines[i]; } else { p.appendChild(document.createElement('br')); }" +
                "        el.appendChild(p);" +
                "      }" +
                "      el.dispatchEvent(new InputEvent('input',{bubbles:true,inputType:'insertText',data:text}));" +
                "    } else if(text==='' && getComposerText(el)!==''){" +
                "      el.innerHTML='<p><br></p>';" +
                "      el.dispatchEvent(new Event('input',{bubbles:true}));" +
                "    }" +
                "    return true;" +
                "  }" +
                "  function findSendButton(){" +
                "    var b=document.querySelector('button[data-testid=\"send-button\"]');" +
                "    if(b) return b;" +
                "    b=document.querySelector('button[aria-label*=\"Send\" i], button[aria-label*=\"发送\"]');" +
                "    if(b && b.id!=='dotfloatchat-enqueue-btn') return b;" +
                "    var comp=findComposer();" +
                "    var form=comp && comp.closest ? comp.closest('form') : null;" +
                "    if(form){" +
                "      var subs=form.querySelectorAll('button[type=\"submit\"]');" +
                "      for(var i=subs.length-1;i>=0;i--){ if(subs[i].id!=='dotfloatchat-enqueue-btn') return subs[i]; }" +
                "    }" +
                "    return null;" +
                "  }" +
                "  function isVisible(el){" +
                "    if(!el||!el.getBoundingClientRect) return false;" +
                "    var cs=window.getComputedStyle?window.getComputedStyle(el):null;" +
                "    if(cs&&(cs.display==='none'||cs.visibility==='hidden'||parseFloat(cs.opacity)===0)) return false;" +
                "    var r=el.getBoundingClientRect();" +
                "    return r.width>0&&r.height>0;" +
                "  }" +
                "  function anyVisible(sel){" +
                "    var list=document.querySelectorAll(sel);" +
                "    for(var k=0;k<list.length;k++){ if(isVisible(list[k])) return true; }" +
                "    return false;" +
                "  }" +
                "  function isInsideChatBody(el){" +
                "    return !!(el && el.closest && el.closest('article, [data-message-author-role], .markdown, [class*=\"prose\"], form, textarea'));" +
                "  }" +
                "  function inspectDotContainer(el, dotBottom, vw, vh){" +
                "    if(!isVisible(el) || isInsideChatBody(el)) return null;" +
                "    if(el.querySelector && el.querySelector('article, [data-message-author-role], form, textarea')) return null;" +
                "    var r=el.getBoundingClientRect();" +
                "    if(r.width>vw*0.92 || r.height>vh*0.45) return null;" +
                "    var raw=(el.innerText||'').trim();" +
                "    if(!raw || raw.length>100) return null;" +
                "    var lines=raw.split(/\\r?\\n/).map(function(s){return s.trim();}).filter(function(s){return s.length>0;});" +
                "    if(lines.length>=2 && lines.length<=4 && /^Dot(\\s*[›>❯»])?$/i.test(lines[0])){" +
                "      var st=lines.slice(1).join(' ');" +
                "      if(st && st.length<=60 && !/[。；！？]/.test(st) && !/PUSHED:/i.test(st)" +
                "        && !/^(idle|空闲|在线|online|ready)$/i.test(st)" +
                "        && !/(正在重连|重连中|reconnecting|connecting\\.{0,3}|offline|离线)/i.test(st)){" +
                "        return {busy:true,detail:st.slice(0,28)};" +
                "      }" +
                "    }" +
                "    if(lines.length===1 && /^Dot(\\s*[›>❯»])?$/i.test(lines[0]) && dotBottom>0){" +
                "      var icons=el.querySelectorAll('svg, img, [role=\"img\"]');" +
                "      for(var ik=0;ik<icons.length;ik++){" +
                "        if(!isVisible(icons[ik])) continue;" +
                "        var ir=icons[ik].getBoundingClientRect();" +
                "        if(ir.width>=8 && ir.height>=8 && ir.top>=dotBottom-2){" +
                "          return {busy:true,detail:'云电脑运行中'};" +
                "        }" +
                "      }" +
                "    }" +
                "    return null;" +
                "  }" +
                "  function detectDotState(){" +
                "    if(anyVisible('button[data-testid=\"stop-button\"]')) return {busy:true,detail:'生成中'};" +
                "    if(anyVisible('button[aria-label*=\"Stop generating\" i], button[aria-label*=\"Stop streaming\" i], button[aria-label*=\"停止生成\"], button[aria-label*=\"停止回答\"]')) return {busy:true,detail:'生成中'};" +
                "    if(anyVisible('.result-streaming')) return {busy:true,detail:'输出中'};" +
                "    var vw=window.innerWidth||440;" +
                "    var vh=window.innerHeight||680;" +
                "    if(document.body && document.createTreeWalker && document.createRange){" +
                "      var tw=document.createTreeWalker(document.body, 4, null);" +
                "      var tn;" +
                "      while((tn=tw.nextNode())){" +
                "        var nv=(tn.nodeValue||'').trim();" +
                "        if(!nv || nv.length>8 || !/^Dot(\\s*[›>❯»])?$/i.test(nv)) continue;" +
                "        var pe=tn.parentElement;" +
                "        if(!pe || isInsideChatBody(pe)) continue;" +
                "        var rng=document.createRange(); rng.selectNodeContents(tn);" +
                "        var tr=rng.getBoundingClientRect();" +
                "        if(tr.width<=0 || tr.height<=0) continue;" +
                "        if(tr.top<-10 || tr.top>vh*0.38) continue;" +
                "        var cx=tr.left+tr.width/2;" +
                "        if(Math.abs(cx-vw/2)>vw*0.42) continue;" +
                "        var cur=pe;" +
                "        for(var d=0; cur && d<5; d++, cur=cur.parentElement){" +
                "          var res=inspectDotContainer(cur, tr.bottom, vw, vh);" +
                "          if(res) return res;" +
                "        }" +
                "      }" +
                "    }" +
                "    return {busy:false,detail:''};" +
                "  }" +
                "  function updateQueueBtnLabel(btn, flash){" +
                "    if(!btn) return;" +
                "    if(flash){ btn.textContent='✓ 已入队'; return; }" +
                "    var lbl=window.__dotQueueLabel||'';" +
                "    if(lbl){ btn.textContent=lbl; return; }" +
                "    var c=window.__dotQueueCount||0;" +
                "    btn.textContent=c>0?('入队 '+c):'入队';" +
                "  }" +
                "  window.__dotUpdateQueueBadge = function(count, label){" +
                "    window.__dotQueueCount = count||0;" +
                "    window.__dotQueueLabel = label||'';" +
                "    var btn=document.getElementById('dotfloatchat-enqueue-btn');" +
                "    updateQueueBtnLabel(btn, false);" +
                "  };" +
                "  function ensureEnqueueButton(){" +
                "    var existing=document.getElementById('dotfloatchat-enqueue-btn');" +
                "    if(existing && document.body.contains(existing)) return;" +
                "    var anchor=document.querySelector('button[data-testid=\"send-button\"]')" +
                "      || document.querySelector('button[data-testid=\"composer-speech-button\"]')" +
                "      || document.querySelector('button[data-testid=\"stop-button\"]')" +
                "      || findSendButton();" +
                "    if(!anchor || !anchor.parentElement) return;" +
                "    var btn=document.createElement('button');" +
                "    btn.id='dotfloatchat-enqueue-btn';" +
                "    btn.type='button';" +
                "    btn.title='将输入框文字加入定时/智能发送队列（输入框为空时点击打开队列面板）';" +
                "    btn.style.cssText='height:30px;padding:0 9px;margin-right:6px;border-radius:15px;border:1px solid rgba(52,211,153,0.42);background:rgba(16,163,127,0.18);color:#6ee7b7;font-size:12px;font-weight:500;cursor:pointer;display:inline-flex;align-items:center;justify-content:center;white-space:nowrap;flex-shrink:0;transition:background .15s,border-color .15s;';" +
                "    updateQueueBtnLabel(btn, false);" +
                "    btn.addEventListener('mouseenter',function(){ btn.style.background='rgba(16,163,127,0.32)'; });" +
                "    btn.addEventListener('mouseleave',function(){ btn.style.background='rgba(16,163,127,0.18)'; });" +
                "    btn.addEventListener('click',function(ev){" +
                "      ev.preventDefault(); ev.stopPropagation();" +
                "      var comp=findComposer();" +
                "      var txt=getComposerText(comp);" +
                "      if(!txt){ postMsg({type:'queue_toggle'}); return; }" +
                "      postMsg({type:'queue_add',text:txt});" +
                "      setComposerText(comp,'');" +
                "      updateQueueBtnLabel(btn, true);" +
                "      setTimeout(function(){ updateQueueBtnLabel(btn, false); }, 900);" +
                "    });" +
                "    anchor.parentElement.insertBefore(btn, anchor);" +
                "  }" +
                "  window.__dotSendQueuedMessage = function(id, text){" +
                "    try{" +
                "      var comp=findComposer();" +
                "      if(!comp){ postMsg({type:'queue_send_result',id:id,ok:false,reason:'NO_INPUT'}); return 'NO_INPUT'; }" +
                "      var curDraft=getComposerText(comp);" +
                "      if(curDraft && curDraft.length>0){" +
                "        postMsg({type:'queue_send_result',id:id,ok:false,reason:'USER_TYPING'}); return 'USER_TYPING';" +
                "      }" +
                "      var origLen=text.trim().length;" +
                "      window.__dotLastSentUserText = text.trim();" +
                "      setComposerText(comp, text);" +
                "      setTimeout(function(){" +
                "        try{" +
                "          var sendBtn=findSendButton();" +
                "          if(sendBtn && !sendBtn.disabled){" +
                "            window.__dotInternalSending=true;" +
                "            sendBtn.click();" +
                "            setTimeout(function(){" +
                "              window.__dotInternalSending=false;" +
                "              var left=getComposerText(findComposer());" +
                "              var sentOk=(left.length===0 || (origLen>20 && left.length<origLen*0.15));" +
                "              postMsg({type:'queue_send_result',id:id,ok:sentOk,reason:sentOk?'OK':'NOT_CLEARED'});" +
                "            }, 320);" +
                "            return;" +
                "          }" +
                "          comp.focus();" +
                "          window.__dotInternalSending=true;" +
                "          var kd=new KeyboardEvent('keydown',{key:'Enter',code:'Enter',keyCode:13,which:13,bubbles:true,cancelable:true});" +
                "          comp.dispatchEvent(kd);" +
                "          setTimeout(function(){" +
                "            var b2=findSendButton();" +
                "            if(b2 && !b2.disabled){ b2.click(); }" +
                "            setTimeout(function(){" +
                "              window.__dotInternalSending=false;" +
                "              var left=getComposerText(findComposer());" +
                "              var sentOk=(left.length===0 || (origLen>20 && left.length<origLen*0.15));" +
                "              postMsg({type:'queue_send_result',id:id,ok:sentOk,reason:sentOk?'OK':'SEND_BLOCKED'});" +
                "            }, 320);" +
                "          }, 180);" +
                "        }catch(err){ window.__dotInternalSending=false; postMsg({type:'queue_send_result',id:id,ok:false,reason:'ERR_CLICK'}); }" +
                "      }, 150);" +
                "      return 'DISPATCHED';" +
                "    }catch(e){ window.__dotInternalSending=false; postMsg({type:'queue_send_result',id:id,ok:false,reason:'ERR'}); return 'ERR'; }" +
                "  };" +
                "  function isLikelyUserBubble(el, text){" +
                "    if(!el) return false;" +
                "    if(el.closest && el.closest('form, [data-message-author-role=\"user\"]')) return true;" +
                "    var lastSent=(window.__dotLastSentUserText||'').trim();" +
                "    if(lastSent.length>=16 && text && text.length>=16){" +
                "      if(text===lastSent || lastSent.indexOf(text)>=0 || (text.length>=40 && lastSent.indexOf(text.slice(0,40))>=0)) return true;" +
                "    }" +
                "    try{" +
                "      var cur=el;" +
                "      for(var d=0; cur && d<5; d++, cur=cur.parentElement){" +
                "        var cs=window.getComputedStyle?window.getComputedStyle(cur):null;" +
                "        if(cs && cs.backgroundColor){" +
                "          var m=cs.backgroundColor.match(/rgba?\\((\\d+)\\s*,\\s*(\\d+)\\s*,\\s*(\\d+)/i);" +
                "          if(m){" +
                "            var r=parseInt(m[1],10), g=parseInt(m[2],10), b=parseInt(m[3],10);" +
                "            if(b>=140 && b-r>=40 && b-g>=12) return true;" +
                "          }" +
                "        }" +
                "      }" +
                "      var box=el.getBoundingClientRect();" +
                "      var mainEl=document.querySelector('main') || document.body;" +
                "      var mb=mainEl?mainEl.getBoundingClientRect():{left:0,right:window.innerWidth||440,width:window.innerWidth||440};" +
                "      if(mb.width>120 && box.width>10 && box.width<mb.width*0.92){" +
                "        var leftGap=box.left-mb.left;" +
                "        var rightGap=mb.right-box.right;" +
                "        if(leftGap>mb.width*0.18 && rightGap<leftGap*0.65) return true;" +
                "      }" +
                "    }catch(e){}" +
                "    return false;" +
                "  }" +
                "  function getRecentAssistantInfo(){" +
                "    var sels=['[data-message-author-role=\"assistant\"]','main .markdown','main [class*=\"prose\"]','main article','[class*=\"markdown\"]'];" +
                "    var nodes=null;" +
                "    for(var s=0;s<sels.length;s++){" +
                "      var list=document.querySelectorAll(sels[s]);" +
                "      if(list && list.length>0){ nodes=list; break; }" +
                "    }" +
                "    if(!nodes || nodes.length===0) return {len:0, last:''};" +
                "    var valid=[];" +
                "    for(var i=Math.max(0,nodes.length-10);i<nodes.length;i++){" +
                "      var el=nodes[i];" +
                "      var t=(el.innerText||el.textContent||'').trim();" +
                "      if(t.length<4) continue;" +
                "      if(isLikelyUserBubble(el, t)) continue;" +
                "      if(t.indexOf('【前置基线自检')>=0 || t.indexOf('【任务内容')>=0 || t.indexOf('【验收标准】')>=0 || t.indexOf('【量化验收标准】')>=0 || t.indexOf('【强制验证')>=0 || t.indexOf('【强制收尾')>=0 || t.indexOf('【执行与收尾要求】')>=0 || t.indexOf('【高优插队')>=0 || t.indexOf('回复最后一行必须严格输出')>=0 || t.indexOf('【自动续跑')>=0 || t.indexOf('【自动攻关推进')>=0 || t.indexOf('【自动换思路')>=0 || t.indexOf('【自动兜底收口')>=0 || t.indexOf('【静默探活】')>=0 || t.indexOf('请继续完成当前任务，不要跳转下一条')>=0) continue;" +
                "      valid.push(t);" +
                "    }" +
                "    if(valid.length===0) return {len:0, last:''};" +
                "    var start=Math.max(0, valid.length-2);" +
                "    var total=0;" +
                "    for(var j=start;j<valid.length;j++){ total+=valid[j].length; }" +
                "    return {len:total, last:valid[valid.length-1]};" +
                "  }" +
                "  function boot(){" +
                "    applyCompactCss(window.__dotCompactEnabled);" +
                "    ensureEnqueueButton();" +
                "    var timer=null;" +
                "    var replyTimer=null;" +
                "    var lastLen=0;" +
                "    var lastReplyPosted='';" +
                "    var lastBusy=null;" +
                "    var lastDetail='';" +
                "    function reportStatus(force){" +
                "      var st=detectDotState();" +
                "      if(force || st.busy!==lastBusy || st.detail!==lastDetail){" +
                "        lastBusy=st.busy; lastDetail=st.detail;" +
                "        postMsg({type:'dot_status',busy:st.busy,detail:st.detail});" +
                "      }" +
                "    }" +
                "    function syncReply(isInit){" +
                "      var info=getRecentAssistantInfo();" +
                "      if(info.last && info.last.length>=4 && info.last!==lastReplyPosted){" +
                "        lastReplyPosted=info.last;" +
                "        var tail=info.last.length>3000?info.last.slice(-3000):info.last;" +
                "        postMsg({type:'dot_reply',text:tail,initial:!!isInit});" +
                "      }" +
                "    }" +
                "    function checkPageHealth(){" +
                "      var comp=findComposer();" +
                "      var bodyTxt=(document.body && document.body.innerText)?document.body.innerText.slice(0,500):'';" +
                "      var isReconn=/(正在重连|重连中|reconnecting|connecting\\.{2,3}|network error|离线)/i.test(bodyTxt);" +
                "      postMsg({type:'page_reconnecting',active:isReconn});" +
                "      if(!comp){" +
                "        if(/(something went wrong|session expired|log in|sign in|网络错误|请重新登录)/i.test(bodyTxt)){" +
                "          postMsg({type:'page_error',detail:'页面异常或登录已失效'});" +
                "        }" +
                "      }" +
                "    }" +
                "    document.addEventListener('click', function(ev){" +
                "      if(window.__dotInternalSending) return;" +
                "      var t=ev.target;" +
                "      if(t && t.closest && t.closest('button[data-testid=\"send-button\"]')){" +
                "        var txt=getComposerText(findComposer());" +
                "        if(txt) window.__dotLastSentUserText=txt;" +
                "        postMsg({type:'user_manual_send',text:txt});" +
                "      }" +
                "    }, true);" +
                "    document.addEventListener('keydown', function(ev){" +
                "      if(window.__dotInternalSending) return;" +
                "      if(ev.key==='Enter' && !ev.shiftKey){" +
                "        var comp=findComposer();" +
                "        var txt=getComposerText(comp);" +
                "        if(comp && (ev.target===comp || comp.contains(ev.target)) && txt.length>0){" +
                "          window.__dotLastSentUserText=txt;" +
                "          postMsg({type:'user_manual_send',text:txt});" +
                "        }" +
                "      }" +
                "    }, true);" +
                "    setInterval(function(){ ensureEnqueueButton(); reportStatus(false); }, 1000);" +
                "    setInterval(function(){ reportStatus(true); syncReply(lastReplyPosted===''); checkPageHealth(); }, 3000);" +
                "    setTimeout(function(){ syncReply(true); }, 2500);" +
                "    var obs=new MutationObserver(function(muts){" +
                "      ensureEnqueueButton();" +
                "      reportStatus(false);" +
                "      var meaningful=false;" +
                "      for(var i=0;i<muts.length;i++){" +
                "        if(muts[i].addedNodes && muts[i].addedNodes.length>0){ meaningful=true; break; }" +
                "      }" +
                "      if(!meaningful) return;" +
                "      clearTimeout(timer);" +
                "      timer=setTimeout(function(){" +
                "        var info=getRecentAssistantInfo();" +
                "        if(info.len!==lastLen && lastLen>0){" +
                "          postMsg('dot_activity');" +
                "        }" +
                "        lastLen=info.len;" +
                "        if(info.last && info.last.length>=4 && info.last!==lastReplyPosted){" +
                "          clearTimeout(replyTimer);" +
                "          replyTimer=setTimeout(function(){ syncReply(false); }, 1200);" +
                "        }" +
                "      }, 900);" +
                "    });" +
                "    if(document.body){" +
                "      var initInfo=getRecentAssistantInfo();" +
                "      lastLen=initInfo.len;" +
                "      obs.observe(document.body,{childList:true,subtree:true});" +
                "    }" +
                "    reportStatus(true);" +
                "  }" +
                "  if(document.readyState==='loading'){ document.addEventListener('DOMContentLoaded',boot); } else { boot(); }" +
                "})();";

            try
            {
                await core.AddScriptToExecuteOnDocumentCreatedAsync(script);
            }
            catch { }
        }

        private async void ApplyCompactCssLive()
        {
            if (!_webViewReady || _webView.CoreWebView2 == null) return;
            try
            {
                string val = _config.CompactCss ? "true" : "false";
                await _webView.CoreWebView2.ExecuteScriptAsync(
                    "window.__dotCompactEnabled=" + val + "; if(window.__dotApplyCompactCss) window.__dotApplyCompactCss(" + val + ");");
            }
            catch { }
        }

        private void OnWebViewMessageReceived(object sender, CoreWebView2WebMessageReceivedEventArgs e)
        {
            try
            {
                string msg = e.TryGetWebMessageAsString();
                if (string.IsNullOrEmpty(msg)) return;

                if (string.Equals(msg, "dot_activity", StringComparison.Ordinal))
                {
                    _lastDotActivityUtc = DateTime.UtcNow;
                    if (_isCollapsed && _config.UnreadPulse && _orbForm != null)
                    {
                        _orbForm.SetUnreadAlert(true);
                    }
                    return;
                }

                if (string.Equals(msg, "user_manual_send", StringComparison.Ordinal))
                {
                    HandleManualUserSend("");
                    return;
                }

                if (msg.StartsWith("{"))
                {
                    JavaScriptSerializer ser = new JavaScriptSerializer();
                    Dictionary<string, object> dict = ser.Deserialize<Dictionary<string, object>>(msg);
                    if (dict == null || !dict.ContainsKey("type")) return;
                    string type = Convert.ToString(dict["type"]);

                    if (string.Equals(type, "user_manual_send", StringComparison.Ordinal))
                    {
                        string manualText = dict.ContainsKey("text") ? Convert.ToString(dict["text"]) : "";
                        HandleManualUserSend(manualText);
                        return;
                    }

                    if (string.Equals(type, "dot_status", StringComparison.Ordinal))
                    {
                        bool busy = dict.ContainsKey("busy") && Convert.ToBoolean(dict["busy"]);
                        string detail = dict.ContainsKey("detail") ? Convert.ToString(dict["detail"]) : "";
                        UpdateDotBusyState(busy, detail);
                    }
                    else if (string.Equals(type, "queue_add", StringComparison.Ordinal))
                    {
                        string text = dict.ContainsKey("text") ? Convert.ToString(dict["text"]) : "";
                        if (!string.IsNullOrWhiteSpace(text))
                        {
                            _queueStore.Enqueue(text);
                            if (_queuePanel != null)
                            {
                                _queuePanel.SetStatusNote("");
                                _queuePanel.UpdateStatusText(_dotBusy, _isQueueSending, _dotBusyDetail);
                            }
                        }
                    }
                    else if (string.Equals(type, "queue_toggle", StringComparison.Ordinal))
                    {
                        SetQueuePanelVisible(_queuePanel != null && !_queuePanel.Visible);
                    }
                    else if (string.Equals(type, "queue_send_result", StringComparison.Ordinal))
                    {
                        string id = dict.ContainsKey("id") ? Convert.ToString(dict["id"]) : "";
                        bool ok = dict.ContainsKey("ok") && Convert.ToBoolean(dict["ok"]);
                        string reason = dict.ContainsKey("reason") ? Convert.ToString(dict["reason"]) : "";
                        HandleQueueSendResult(id, ok, reason);
                    }
                    else if (string.Equals(type, "dot_reply", StringComparison.Ordinal))
                    {
                        string replyText = dict.ContainsKey("text") ? Convert.ToString(dict["text"]) : "";
                        bool isInitial = dict.ContainsKey("initial") && Convert.ToBoolean(dict["initial"]);
                        HandleDotReplyText(replyText, isInitial);
                    }
                    else if (string.Equals(type, "page_reconnecting", StringComparison.Ordinal))
                    {
                        bool active = dict.ContainsKey("active") && Convert.ToBoolean(dict["active"]);
                        if (active)
                        {
                            if (_pageReconnectSinceUtc == DateTime.MinValue) _pageReconnectSinceUtc = DateTime.UtcNow;
                        }
                        else
                        {
                            _pageReconnectSinceUtc = DateTime.MinValue;
                        }
                    }
                    else if (string.Equals(type, "page_error", StringComparison.Ordinal))
                    {
                        string detail = dict.ContainsKey("detail") ? Convert.ToString(dict["detail"]) : "网页异常";
                        _needsAttention = true;
                        _attentionReason = detail;
                        if (_pageReconnectSinceUtc == DateTime.MinValue) _pageReconnectSinceUtc = DateTime.UtcNow;
                    }
                }
            }
            catch { }
        }

        private void HandleManualUserSend(string manualText)
        {
            DateTime nowManual = DateTime.UtcNow;
            _lastDotActivityUtc = nowManual;
            _dotIdleSinceUtc = nowManual;
            _waitingForDotReply = true;
            _sawBusyAfterSend = false;
            _lastQueueSendUtc = nowManual;
            _pushedCommitForCurrentSend = "";
            _lastReplySignalsIncomplete = false;
            _lastReplySignalsActiveProgress = false;
            _lastReplyWasTechBlocked = false;
            _blockedForCurrentSend = false;
            _wrapUpAttemptedForCurrentSend = false;
            _wrapUpAttemptCount = 0;
            _needsAttention = false;
            _attentionReason = "";
            _autoContinueCount = 0;
            _progressHeartbeatCount = 0;
            _autoContinuePostponeUntilUtc = DateTime.MinValue;
            _currentTaskExpectsPush = ShouldTaskExpectPush(manualText, _currentTaskExpectsPush);
            if (!string.IsNullOrWhiteSpace(manualText))
            {
                _currentTaskRequiresGitPush = DetermineRequiresGitPush(manualText);
            }
        }

        private bool DetermineRequiresGitPush(string text)
        {
            string t = (text ?? "").Trim();
            if (t.IndexOf("PUSHED:", StringComparison.OrdinalIgnoreCase) >= 0
                || t.IndexOf("git push", StringComparison.OrdinalIgnoreCase) >= 0
                || t.IndexOf("【前置基线自检", StringComparison.OrdinalIgnoreCase) >= 0
                || t.IndexOf("【高优插队", StringComparison.OrdinalIgnoreCase) >= 0
                || t.IndexOf("【Wave", StringComparison.OrdinalIgnoreCase) >= 0
                || t.IndexOf("【缺口", StringComparison.OrdinalIgnoreCase) >= 0
                || t.IndexOf("【去竖井", StringComparison.OrdinalIgnoreCase) >= 0
                || t.IndexOf("【工业级", StringComparison.OrdinalIgnoreCase) >= 0
                || t.IndexOf("【性能与稳定", StringComparison.OrdinalIgnoreCase) >= 0
                || t.IndexOf("【夯实收敛", StringComparison.OrdinalIgnoreCase) >= 0)
            {
                return true;
            }
            if (t.IndexOf("DONE:", StringComparison.OrdinalIgnoreCase) >= 0)
            {
                return false;
            }
            return IsGitWorkflowMode;
        }

        private bool ShouldTaskExpectPush(string text, bool inheritWhenContinuing)
        {
            string t = (text ?? "").Trim();
            if (string.IsNullOrEmpty(t)) return inheritWhenContinuing;

            if (DetermineRequiresGitPush(t))
            {
                return true;
            }

            if (t.IndexOf("DONE:", StringComparison.OrdinalIgnoreCase) >= 0
                || t.IndexOf("【执行与收尾要求】", StringComparison.OrdinalIgnoreCase) >= 0
                || t.IndexOf("【任务】", StringComparison.OrdinalIgnoreCase) >= 0
                || t.IndexOf("【开发任务】", StringComparison.OrdinalIgnoreCase) >= 0
                || t.IndexOf("【任务内容", StringComparison.OrdinalIgnoreCase) >= 0
                || t.IndexOf("【快速任务", StringComparison.OrdinalIgnoreCase) >= 0)
            {
                return true;
            }

            if (t.IndexOf("继续", StringComparison.Ordinal) >= 0
                || t.IndexOf("接着做", StringComparison.Ordinal) >= 0
                || t.IndexOf("推送", StringComparison.Ordinal) >= 0
                || Regex.IsMatch(t, @"\b\d+\.\d+[a-z]?\b"))
            {
                return true;
            }

            return false;
        }

        private static bool IsActiveProgressReply(string replyText)
        {
            if (string.IsNullOrWhiteSpace(replyText)) return false;

            if (Regex.IsMatch(replyText, @"(?:^|\n)\s*\d{1,2}:\d{2}\s*进度", RegexOptions.IgnoreCase)
                || Regex.IsMatch(replyText, @"(?:^|\n)\s*RUNNING\s*[:：]", RegexOptions.IgnoreCase))
            {
                return true;
            }

            string[] cues = new string[]
            {
                "进度：",
                "进度更新",
                "本分钟：",
                "编译仍持续",
                "仍在编译",
                "仍在主库",
                "还在Release优化",
                "正在编译",
                "正在构建",
                "正在链接",
                "正在全量",
                "正在执行",
                "正在复跑",
                "正在复验",
                "正在补",
                "正在跑",
                "还在编译",
                "还在跑",
                "仍在跑",
                "仍在继续",
                "等待区域主库",
                "等待主线完成",
                "优化结束",
                "尚未启动",
                "尚未生成",
                "还没开始",
                "当前原配置继续跑",
                "不停工",
                "开始只读定位",
                "也已排队",
                "已排队",
                "也收到",
                "收到。",
                "收到，",
                "先收尾",
                "先完整推送",
                "马上从干净基线",
                "接着处理",
                "继续构建",
                "继续增加",
                "开始写正式"
            };
            for (int i = 0; i < cues.Length; i++)
            {
                if (replyText.IndexOf(cues[i], StringComparison.Ordinal) >= 0)
                {
                    return true;
                }
            }
            return false;
        }

        private static bool IsIncompleteReply(string replyText)
        {
            if (string.IsNullOrWhiteSpace(replyText)) return false;
            if (IsActiveProgressReply(replyText)) return true;

            string[] cues = new string[]
            {
                "未推送",
                "尚未推送",
                "暂未推送",
                "仍未推送",
                "还没推送",
                "没有推送",
                "也不推送",
                "不推送",
                "暂不推送",
                "未提交",
                "还没验完",
                "还没做完",
                "还没跑完",
                "还没放开",
                "还要验证",
                "继续收敛",
                "先修正",
                "我继续做",
                "在继续",
                "接着做",
                "下一步",
                "暂无全量",
                "暂未通过",
                "还未进入",
                "未完成"
            };
            for (int i = 0; i < cues.Length; i++)
            {
                if (replyText.IndexOf(cues[i], StringComparison.Ordinal) >= 0)
                {
                    return true;
                }
            }
            return false;
        }

        private sealed class CompletionReceipt
        {
            public string Receipt;
            public bool IsGitCommit;
            public string TaskKey;
            public string ContextText;
        }

        private static List<CompletionReceipt> ExtractAllCompletionReceipts(string replyText, bool requireGitPush, bool parallelMode)
        {
            List<CompletionReceipt> results = new List<CompletionReceipt>();
            if (string.IsNullOrWhiteSpace(replyText)) return results;

            string[] rawLines = replyText.Replace("\r\n", "\n").Replace("\r", "\n").Split('\n');
            List<string> nonEmpty = new List<string>();
            for (int i = 0; i < rawLines.Length; i++)
            {
                string line = rawLines[i].Trim();
                if (line.Length > 0) nonEmpty.Add(line);
            }
            if (nonEmpty.Count == 0) return results;

            int tailStart = Math.Max(0, nonEmpty.Count - 4);
            string tailCombined = "";
            for (int i = tailStart; i < nonEmpty.Count; i++)
            {
                tailCombined += nonEmpty[i] + "\n";
            }

            // In serial mode, reject partial mid-task push notes; in parallel mode, "继续做剩余" often refers to other active worktrees.
            bool tailExplicitPartial = !parallelMode && (
                tailCombined.IndexOf("继续做剩余", StringComparison.Ordinal) >= 0
                || tailCombined.IndexOf("本条未完", StringComparison.Ordinal) >= 0
                || tailCombined.IndexOf("暂未全部完工", StringComparison.Ordinal) >= 0
                || tailCombined.IndexOf("部分推送", StringComparison.Ordinal) >= 0);

            HashSet<string> seenHashes = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < nonEmpty.Count; i++)
            {
                string line = nonEmpty[i].Trim().Trim('`', '*', '_', ' ');
                if (line.IndexOf("部分推送", StringComparison.Ordinal) >= 0
                    || line.IndexOf("本条未完", StringComparison.Ordinal) >= 0
                    || line.IndexOf("示例", StringComparison.Ordinal) >= 0
                    || line.IndexOf("<7位commit>", StringComparison.Ordinal) >= 0)
                {
                    continue;
                }

                Match pm = Regex.Match(line, @"^PUSHED\s*[:：]\s*([0-9a-fA-F]{7,40})(?:\s*\|\s*([^|\r\n]+))?(?:\s*\|\s*([A-Za-z0-9_-]{2,32}))?", RegexOptions.IgnoreCase);
                if (pm.Success)
                {
                    if (tailExplicitPartial && i >= tailStart) continue;
                    string hash = pm.Groups[1].Value;
                    if (hash.Length > 12) hash = hash.Substring(0, 12);
                    if (string.Equals(hash, "0000000", StringComparison.OrdinalIgnoreCase)
                        || string.Equals(hash, "1234567", StringComparison.OrdinalIgnoreCase)
                        || string.Equals(hash, "abcdef0", StringComparison.OrdinalIgnoreCase))
                    {
                        continue;
                    }
                    if (!seenHashes.Add(hash)) continue;

                    string explicitKey = pm.Groups[3].Success ? pm.Groups[3].Value.Trim() : "";
                    if (string.Equals(explicitKey, "TASK_ID", StringComparison.OrdinalIgnoreCase))
                    {
                        explicitKey = "";
                    }
                    // Build local context (2 lines before + current line) for accurate legacy keyword matching
                    int ctxStart = Math.Max(0, i - 2);
                    string ctx = "";
                    for (int c = ctxStart; c <= i; c++) ctx += nonEmpty[c] + "\n";

                    results.Add(new CompletionReceipt
                    {
                        Receipt = hash,
                        IsGitCommit = true,
                        TaskKey = explicitKey,
                        ContextText = ctx + "\n" + replyText
                    });
                }
            }

            if (results.Count == 0 && !requireGitPush && !tailExplicitPartial)
            {
                for (int i = nonEmpty.Count - 1; i >= tailStart; i--)
                {
                    string line = nonEmpty[i].Trim().Trim('`', '*', '_', ' ');
                    Match dm = Regex.Match(line, @"^DONE\s*[:：]\s*(.+)$", RegexOptions.IgnoreCase);
                    if (dm.Success)
                    {
                        string summary = dm.Groups[1].Value.Trim();
                        if (summary.Length >= 2 && summary.IndexOf("<一句话", StringComparison.Ordinal) < 0)
                        {
                            string rec = summary.Length > 24 ? ("DONE:" + summary.Substring(0, 24)) : ("DONE:" + summary);
                            results.Add(new CompletionReceipt
                            {
                                Receipt = rec,
                                IsGitCommit = false,
                                TaskKey = "",
                                ContextText = replyText
                            });
                            break;
                        }
                    }
                }
            }

            return results;
        }

        private static bool TryExtractCompletionReceipt(string replyText, bool requireGitPush, out string receipt, out bool isGitCommit)
        {
            receipt = "";
            isGitCommit = false;
            List<CompletionReceipt> list = ExtractAllCompletionReceipts(replyText, requireGitPush, false);
            if (list.Count == 0) return false;
            CompletionReceipt last = list[list.Count - 1];
            receipt = last.Receipt;
            isGitCommit = last.IsGitCommit;
            return true;
        }

        private static string StripBlockedInstructionQuotes(string replyText)
        {
            if (string.IsNullOrWhiteSpace(replyText)) return "";
            string s = Regex.Replace(replyText, @"输出[：:\s]*BLOCKED\s*[:：]?\s*(\[ENV\])?", "", RegexOptions.IgnoreCase);
            return s;
        }

        private static bool HasBlockedTag(string replyText)
        {
            string stripped = StripBlockedInstructionQuotes(replyText);
            return Regex.IsMatch(stripped, @"(?:^|\n|\s)BLOCKED\s*[:：]\s*\S+", RegexOptions.IgnoreCase);
        }

        private static string DetectHardExternalBlocker(string replyText)
        {
            if (string.IsNullOrWhiteSpace(replyText)) return "";

            string stripped = StripBlockedInstructionQuotes(replyText);

            // Explicit [ENV] marker always means hard external blocker
            Match envMatch = Regex.Match(stripped, @"(?:^|\n|\s)BLOCKED\s*[:：]\s*\[ENV\]\s*([^\r\n]+)", RegexOptions.IgnoreCase);
            if (envMatch.Success)
            {
                string detail = envMatch.Groups[1].Value.Trim();
                if (detail.Length > 48) detail = detail.Substring(0, 48) + "...";
                return "外部环境阻塞 [ENV]: " + detail;
            }

            // Strictly unrecoverable external/environment failures ONLY
            // (Do NOT pause overnight queue on soft engineering questions like "是否允许关闭fat-LTO")
            string[] hardKw = new string[]
            {
                "gh auth",
                "authentication failed",
                "permission denied",
                "http 401",
                "http 403",
                "登录失效",
                "鉴权失败",
                "无权推送",
                "token 过期",
                "磁盘满",
                "no space left",
                "磁盘空间不足",
                "意外脏文件",
                "分支分叉",
                "merge conflict",
                "rebase 冲突",
                "push rejected",
                "non-fast-forward",
                "停手汇报"
            };
            for (int i = 0; i < hardKw.Length; i++)
            {
                if (stripped.IndexOf(hardKw[i], StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    return "外部环境阻塞「" + hardKw[i] + "」";
                }
            }
            return "";
        }

        private string BuildAutoContinuePrompt(int nextAttempt, bool isWrapUp, bool isProgressHeartbeat)
        {
            int cap = _config.MaxAutoContinuePerTask;
            bool gitMode = _currentTaskRequiresGitPush || IsGitWorkflowMode;
            string branch = (_config.ProjectBranch ?? "").Trim();
            string pushCmd = string.IsNullOrEmpty(branch) ? "git push" : ("git push origin " + branch);
            string issuesDir = string.IsNullOrWhiteSpace(_config.ProjectOpenIssuesDir) ? "docs/open-issues" : _config.ProjectOpenIssuesDir.Trim();
            string doneMarker = gitMode
                ? (_queueStore.IsParallelDagMode ? "PUSHED: <7位commit> | <变更文件数> | <TASK_ID>" : "PUSHED: <7位commit> | <变更文件数>")
                : "DONE: <一句话完成摘要>";

            if (_queueStore.IsParallelDagMode && _queueStore.InFlightCount > 0 && isProgressHeartbeat)
            {
                string inflight = _queueStore.GetInFlightSummary();
                return string.Format(
                    "【并行槽静默探活】当前追踪在跑任务（{0}/{1}）：{2}。请简短同步各线当前编译/测试进度；若有任一 worktree 已验收通过，请立刻由主仓按序合入并 {3}，并在独立行严格输出：{4}（旧任务无 ID 可输出 PUSHED: <7位commit> | <变更文件数> 并注明对应任务编号，以便自动销账补发下一条）。",
                    _queueStore.InFlightCount, _queueStore.MaxParallel, inflight, pushCmd, doneMarker);
            }

            if (isProgressHeartbeat)
            {
                int mins = Math.Max(2, (int)Math.Round(_config.ProgressHeartbeatSeconds / 60.0));
                if (gitMode)
                {
                    return string.Format(
                        "【静默探活】距离上次进度播报已静默超过 {0} 分钟。如果后台编译或测试仍在运行，请不要中断，直接汇报一行最新进度继续跑；"
                        + "如果已经跑完或停住，请立刻推进验收、提交并执行 {1}，回复最后一行严格输出：{2}（遇到优化或策略选项无需等待人工回复，请按既定严格标准自主选择最稳妥、不降级验收的方案直接推进）。",
                        mins, pushCmd, doneMarker);
                }
                return string.Format(
                    "【静默探活】距离上次进度播报已静默超过 {0} 分钟。如果后台任务仍在运行请继续并汇报一行进度；"
                    + "如果已完成或停住，请继续完成收尾并在回复最后一行输出：{1}（无需等待人工确认）。",
                    mins, doneMarker);
            }

            if (isWrapUp)
            {
                if (gitMode)
                {
                    return "【自动兜底收口】当前难点已连续攻关多轮仍未完全突破，为避免阻塞后续长队列，请立刻执行安全兜底收口（绝不放宽任何判据，绝不合入未通过测试的代码）："
                        + "1）仅将本次已经独立验收全绿、且不破坏全量回归的子改动干净整理入库；"
                        + "2）将仍未攻克的精确根因、已排除假设及最小复现路径写入 " + issuesDir + "/YYYY-MM-DD-open-issue.md；"
                        + "3）跑完相关回归确认无退化后，立即 git add、git commit 并 " + pushCmd + "；"
                        + "4）最后一行必须严格输出：" + doneMarker + "（若确实零可合入代码，也务必提交推送该诊断文档并输出 PUSHED:）。";
                }
                return "【自动兜底收口】当前任务已多轮推进仍有局部未解决项，请先汇总已完成成果并清晰列出剩余阻塞点与后续建议，不要卡死后续排队任务，最后一行严格输出：" + doneMarker;
            }

            if (nextAttempt >= 4)
            {
                if (gitMode)
                {
                    return string.Format(
                        "【自动换思路破局 {0}/{1}】前面几轮仍未突破当前难点，请停止重复同类试错，立刻切换排查策略："
                        + "1）用最小单测把该失效精确隔离复现；"
                        + "2）重新核查核心方程、边界条件与隐含前提，换一条干净的实现路径；"
                        + "3）不准放宽判据、不准绕过正式入口，也不要只打包 zip 或输出 BLOCKED 停工，遇到策略选择请按严格标准自主决策无需等待人工确认；"
                        + "若已有独立全绿子模块可先干净 commit+push 落袋，再专攻该最小复现。攻克后立即推送并输出：{2}。",
                        nextAttempt, cap, doneMarker);
                }
                return string.Format(
                    "【自动换思路推进 {0}/{1}】前面几轮进展有限，请换一种更直接的拆解方法继续推进当前任务，不要停手，也不要等待人工确认。全部完成后在最后一行严格输出：{2}。",
                    nextAttempt, cap, doneMarker);
            }

            if (_lastReplyWasTechBlocked)
            {
                if (gitMode)
                {
                    return string.Format(
                        "【自动攻关推进 {0}/{1}】你刚才报告的 BLOCKED 属于技术实现或验收问题，无需人工确认，禁止停手，也不要只打包 zip 不推进。"
                        + "请直接分析根因并修改代码解决它；若已有独立验收全绿且无污染的子模块，允许先干净 git commit & push 落袋，再继续攻克剩余难点。"
                        + "全部通过后立即执行 {2} 并在最后一行严格输出：{3}（仅 Git 鉴权/意外脏文件/磁盘满等外部故障才允许输出 BLOCKED: [ENV] <原因>）。",
                        nextAttempt, cap, pushCmd, doneMarker);
                }
                return string.Format(
                    "【自动攻关推进 {0}/{1}】你刚才提到的困难属于可自行排查解决的技术/内容问题，无需人工确认，请直接想办法推进解决。全部完成后最后一行严格输出：{2}。",
                    nextAttempt, cap, doneMarker);
            }

            if (gitMode)
            {
                return string.Format(
                    "【自动续跑 {0}/{1}】请继续完成当前任务，不要跳转下一条，也不要中途仅做阶段汇报就停止（遇到可选优化或策略选择请按严格标准自主决定，无需等待人工回复）。"
                    + "全部验收通过后立即 git commit 并 {2}，最后一行严格输出：{3}（仅外部环境/权限/脏文件故障才允许输出 BLOCKED: [ENV] <原因>）。",
                    nextAttempt, cap, pushCmd, doneMarker);
            }
            return string.Format(
                "【自动续跑 {0}/{1}】请继续完成当前任务，不要中途仅做阶段汇报就停下，无需等待人工确认。全部完成后请在最后一行严格输出：{2}。",
                nextAttempt, cap, doneMarker);
        }

        private void HandleDotReplyText(string replyText, bool isInitial)
        {
            if (string.IsNullOrWhiteSpace(replyText)) return;

            string cleaned = replyText.Replace("\r", " ").Replace("\n", " ").Trim();
            _lastReplySnippet = cleaned.Length > 120 ? cleaned.Substring(cleaned.Length - 120) : cleaned;

            List<CompletionReceipt> receipts = ExtractAllCompletionReceipts(replyText, _currentTaskRequiresGitPush, _queueStore.IsParallelDagMode || _queueStore.InFlightCount > 0);
            bool hasReceipt = receipts.Count > 0;
            string commitForLog = "";

            if (hasReceipt)
            {
                bool anyNewReceipt = false;
                List<string> completedNow = new List<string>();

                for (int r = 0; r < receipts.Count; r++)
                {
                    CompletionReceipt item = receipts[r];
                    if (item.IsGitCommit) commitForLog = item.Receipt;

                    bool isNewReceipt = item.IsGitCommit
                        ? !_seenPushedCommits.Contains(item.Receipt)
                        : !string.Equals(item.Receipt, _lastPushedCommit, StringComparison.OrdinalIgnoreCase);

                    if (item.IsGitCommit) _seenPushedCommits.Add(item.Receipt);
                    _lastPushedCommit = item.Receipt;

                    if (!isInitial && isNewReceipt)
                    {
                        anyNewReceipt = true;
                        _pushedCommitForCurrentSend = item.Receipt;
                        if (_queueStore.IsParallelDagMode || _queueStore.InFlightCount > 0)
                        {
                            string doneKey = _queueStore.CompleteInFlightByReceipt(item.Receipt, item.TaskKey, item.ContextText);
                            if (!string.IsNullOrEmpty(doneKey)) completedNow.Add(doneKey);
                        }
                        else
                        {
                            _queueStore.UpdateLatestHistoryResult(item.Receipt, "done");
                        }
                    }
                }

                if (!isInitial && anyNewReceipt)
                {
                    _currentTaskExpectsPush = _queueStore.IsParallelDagMode && _queueStore.InFlightCount > 0;
                    _lastReplySignalsIncomplete = false;
                    _lastReplySignalsActiveProgress = _queueStore.IsParallelDagMode && _queueStore.InFlightCount > 0;
                    _lastReplyWasTechBlocked = false;
                    _blockedForCurrentSend = false;
                    _wrapUpAttemptedForCurrentSend = false;
                    _wrapUpAttemptCount = 0;
                    _autoContinueCount = 0;
                    _progressHeartbeatCount = 0;
                    _needsAttention = false;
                    _attentionReason = "";
                    if (_queuePanel != null && completedNow.Count > 0)
                    {
                        _queuePanel.SetStatusNote("已销账完成：" + string.Join(", ", completedNow.ToArray()) + "（在跑 " + _queueStore.InFlightCount + "/" + _queueStore.MaxParallel + "）", 10);
                    }
                    if (_orbForm != null)
                    {
                        _orbForm.FlashBadge("✓", Color.FromArgb(52, 211, 153));
                    }
                    if (_queuePanel != null && _queuePanel.Visible)
                    {
                        _queuePanel.RefreshHistory();
                    }
                }
            }
            else if (isInitial)
            {
                string hardReason = DetectHardExternalBlocker(replyText);
                bool techBlocked = string.IsNullOrEmpty(hardReason) && HasBlockedTag(replyText);
                bool activeProg = IsActiveProgressReply(replyText);
                if (techBlocked || activeProg || IsIncompleteReply(replyText))
                {
                    _lastReplySignalsIncomplete = true;
                    _lastReplySignalsActiveProgress = activeProg && !techBlocked;
                    _lastReplyWasTechBlocked = techBlocked;
                    _currentTaskExpectsPush = true;
                    _waitingForDotReply = true;
                    if (_lastQueueSendUtc == DateTime.MinValue)
                    {
                        _lastQueueSendUtc = DateTime.UtcNow;
                    }
                }
            }
            else if (!isInitial)
            {
                string hardReason = DetectHardExternalBlocker(replyText);
                if (!string.IsNullOrEmpty(hardReason))
                {
                    _blockedForCurrentSend = true;
                    _needsAttention = true;
                    _attentionReason = hardReason;
                    _queueStore.UpdateLatestHistoryResult("", "blocked");
                    if (_config.AutoPauseOnBlocked && !_queueStore.IsPaused)
                    {
                        _queueStore.SetPaused(true);
                        if (_queuePanel != null) _queuePanel.SetStatusNote("已熔断暂停：" + hardReason, 15);
                        if (_orbForm != null) _orbForm.FlashBadge("!", Color.FromArgb(245, 158, 11));
                        if (_notifyIcon != null)
                        {
                            try
                            {
                                _notifyIcon.ShowBalloonTip(3000, "Dot 遇到外部阻塞，已自动暂停", hardReason, ToolTipIcon.Warning);
                            }
                            catch { }
                        }
                    }
                }
                else if (HasBlockedTag(replyText))
                {
                    // Technical BLOCKED (coding/solver issue) -> DO NOT pause! Escalate auto-continue!
                    _lastReplySignalsIncomplete = true;
                    _lastReplySignalsActiveProgress = false;
                    _lastReplyWasTechBlocked = true;
                    _currentTaskExpectsPush = true;
                    _waitingForDotReply = true;
                    if (_lastQueueSendUtc == DateTime.MinValue)
                    {
                        _lastQueueSendUtc = DateTime.UtcNow;
                    }
                    if (_queuePanel != null)
                    {
                        _queuePanel.SetStatusNote("Dot 遇技术难点喊 BLOCKED，不暂停，空闲后自动推进攻关", 12);
                    }
                }
                else if (IsActiveProgressReply(replyText))
                {
                    // Healthy background build/test progress heartbeat -> lock queue, reset heartbeat counter, do NOT burn continue retries!
                    _lastDotActivityUtc = DateTime.UtcNow;
                    _lastReplySignalsIncomplete = true;
                    _lastReplySignalsActiveProgress = true;
                    _lastReplyWasTechBlocked = false;
                    _progressHeartbeatCount = 0;
                    _currentTaskExpectsPush = true;
                    _waitingForDotReply = true;
                    if (_lastQueueSendUtc == DateTime.MinValue)
                    {
                        _lastQueueSendUtc = DateTime.UtcNow;
                    }
                }
                else if (IsIncompleteReply(replyText))
                {
                    _lastReplySignalsIncomplete = true;
                    _lastReplySignalsActiveProgress = false;
                    _lastReplyWasTechBlocked = false;
                    _currentTaskExpectsPush = true;
                    _waitingForDotReply = true;
                    if (_lastQueueSendUtc == DateTime.MinValue)
                    {
                        _lastQueueSendUtc = DateTime.UtcNow;
                    }
                }
            }

            if (_config.MirrorChatLog && !isInitial)
            {
                _queueStore.AppendChatMirror("assistant", replyText, commitForLog);
            }
        }

        private void UpdateDotBusyState(bool busy, string detail)
        {
            string d = busy ? (detail ?? "") : "";
            DateTime now = DateTime.UtcNow;

            if (busy)
            {
                bool immediate = string.Equals(d, "生成中", StringComparison.Ordinal)
                    || string.Equals(d, "输出中", StringComparison.Ordinal)
                    || _dotBusy;
                if (!immediate)
                {
                    if (_pendingBusySinceUtc == DateTime.MinValue)
                    {
                        _pendingBusySinceUtc = now;
                        return;
                    }
                    if ((now - _pendingBusySinceUtc).TotalSeconds < 2.0)
                    {
                        return;
                    }
                }
                _pendingBusySinceUtc = DateTime.MinValue;
                if (!_dotBusy)
                {
                    _dotBusySinceUtc = now;
                }
                _dotBusy = true;
                _dotBusyDetail = d;
                if (_waitingForDotReply)
                {
                    _sawBusyAfterSend = true;
                }
            }
            else
            {
                _pendingBusySinceUtc = DateTime.MinValue;
                _dotBusyDetail = "";
                if (_dotBusy)
                {
                    _dotBusy = false;
                    _dotBusySinceUtc = DateTime.MinValue;
                    _dotIdleSinceUtc = now;
                }
            }

            if (_queuePanel != null && _queuePanel.Visible)
            {
                _queuePanel.UpdateStatusText(_dotBusy, _isQueueSending, _dotBusyDetail);
            }
        }

        private void OnQueueStoreChanged(object sender, EventArgs e)
        {
            if (_btnQueue != null)
            {
                _btnQueue.BadgeCount = _queueStore.Count;
            }
            if (_queuePanel != null)
            {
                _queuePanel.RefreshList();
                _queuePanel.UpdateStatusText(_dotBusy, _isQueueSending, _dotBusyDetail);
            }
            SyncWebQueueBadge();
        }

        private async void SyncWebQueueBadge(string compactLabel)
        {
            if (!_webViewReady || _webView.CoreWebView2 == null) return;
            try
            {
                string safeLbl = (compactLabel ?? "").Replace("\\", "\\\\").Replace("'", "\\'");
                await _webView.CoreWebView2.ExecuteScriptAsync(
                    "if(window.__dotUpdateQueueBadge) window.__dotUpdateQueueBadge(" + _queueStore.Count + ",'" + safeLbl + "');");
            }
            catch { }
        }

        private void SyncWebQueueBadge()
        {
            SyncWebQueueBadge(_lastBadgeLabel);
        }

        private void OnQueueTimerTick(object sender, EventArgs e)
        {
            if (_isExiting) return;

            int ingested = _queueStore.IngestInbox();
            if (ingested > 0 && _queuePanel != null)
            {
                _queuePanel.SetStatusNote("已外部入队 " + ingested + " 条消息");
            }

            if (_isQueueSending && (DateTime.UtcNow - _sendStartedUtc).TotalSeconds > 8.0)
            {
                // Timeout safety in case page navigated away during send
                bool wasAutoCont = string.Equals(_sendingMessageId, AutoContinueMessageId, StringComparison.Ordinal)
                    || string.Equals(_sendingMessageId, AutoWrapUpMessageId, StringComparison.Ordinal)
                    || string.Equals(_sendingMessageId, ProgressHeartbeatMessageId, StringComparison.Ordinal);
                _isQueueSending = false;
                _sendingMessageId = null;
                if (_queuePanel != null) _queuePanel.SetStatusNote("发送超时，15s 后重试");
                if (wasAutoCont) _autoContinuePostponeUntilUtc = DateTime.UtcNow.AddSeconds(15);
                else _queueStore.PostponeNextBySeconds(15);
            }

            bool needWakeLock = _config.PreventSleepWhileQueued && !_queueStore.IsPaused && (_queueStore.Count > 0 || _waitingForDotReply);
            NativeMethods.SetPreventSystemSleep(needWakeLock);

            // Auto-heal stuck reconnecting page (> 120s) during overnight runs
            if (_pageReconnectSinceUtc != DateTime.MinValue
                && (DateTime.UtcNow - _pageReconnectSinceUtc).TotalSeconds >= 120.0
                && (DateTime.UtcNow - _lastAutoReloadUtc).TotalMinutes >= 5.0
                && _webViewReady && _webView.CoreWebView2 != null)
            {
                _lastAutoReloadUtc = DateTime.UtcNow;
                _pageReconnectSinceUtc = DateTime.MinValue;
                if (_queuePanel != null) _queuePanel.SetStatusNote("检测到页面断联超 2 分钟，正在自动刷新恢复...", 12);
                try { _webView.CoreWebView2.Reload(); } catch { }
            }

            string dagHoldReason = "";
            QueuedMessage readyCandidate = _queueStore.PickNextReadyMessage(out dagHoldReason);

            try
            {
                DateTime nowDbg = DateTime.UtcNow;
                string dbg = string.Format(
                    "time={0} busy={1} detail={2} idleSec={3:F1} quietSec={4:F1} waiting={5} sawBusy={6} sending={7} ready={8} count={9} mode={10} buf={11} autoCont={12}/{13} expectPush={14} incomplete={15} bgProg={16} hb={17} blocked={18} techBlk={19} wrapUp={20} strict={21} sleepLock={22} parallel={23}/{24} inFlight=[{25}] doneCnt={26} nextReady={27} dagHold={28}",
                    DateTime.Now.ToString("HH:mm:ss"),
                    _dotBusy,
                    _dotBusyDetail,
                    (nowDbg - _dotIdleSinceUtc).TotalSeconds,
                    _lastDotActivityUtc == DateTime.MinValue ? -1.0 : (nowDbg - _lastDotActivityUtc).TotalSeconds,
                    _waitingForDotReply,
                    _sawBusyAfterSend,
                    _isQueueSending,
                    _webViewReady,
                    _queueStore.Count,
                    _queueStore.SendMode,
                    _queueStore.IdleBufferSeconds,
                    _autoContinueCount,
                    _config.MaxAutoContinuePerTask,
                    _currentTaskExpectsPush,
                    _lastReplySignalsIncomplete,
                    _lastReplySignalsActiveProgress,
                    _progressHeartbeatCount,
                    _blockedForCurrentSend,
                    _lastReplyWasTechBlocked,
                    _wrapUpAttemptCount,
                    _config.StrictCompletionGate,
                    needWakeLock,
                    _queueStore.InFlightCount,
                    _queueStore.MaxParallel,
                    _queueStore.GetInFlightSummary(),
                    _queueStore.CompletedTaskCount,
                    readyCandidate != null ? (readyCandidate.TaskKey ?? readyCandidate.Id) : "",
                    dagHoldReason);
                System.IO.File.WriteAllText(System.IO.Path.Combine(AppConfig.DataDir, "state.txt"), dbg);
            }
            catch { }

            DateTime now = DateTime.UtcNow;
            int baseBufferSec = _queueStore.IdleBufferSeconds;
            bool fastTracked = _config.FastTrackOnPushed && !string.IsNullOrEmpty(_pushedCommitForCurrentSend);
            int effectiveBufferSec = fastTracked ? Math.Min(baseBufferSec, 12) : baseBufferSec;
            double idleSec = (now - _dotIdleSinceUtc).TotalSeconds;
            double quietSec = _lastDotActivityUtc == DateTime.MinValue
                ? idleSec
                : (now - _lastDotActivityUtc).TotalSeconds;
            double stableIdle = Math.Min(idleSec, quietSec);
            int remainBuf = _dotBusy ? effectiveBufferSec : (int)Math.Ceiling(effectiveBufferSec - stableIdle);
            if (remainBuf < 0) remainBuf = 0;

            // Safety net: if Dot already pushed a real commit for the current send,
            // no stop-button/streaming is active, and DOM has been quiet >= 20s,
            // clear any glitched top-pill busy state so the queue never stalls.
            if (fastTracked && _dotBusy
                && !string.Equals(_dotBusyDetail, "生成中", StringComparison.Ordinal)
                && !string.Equals(_dotBusyDetail, "输出中", StringComparison.Ordinal)
                && quietSec >= 20.0)
            {
                _dotBusy = false;
                _dotBusyDetail = "";
                _dotBusySinceUtc = DateTime.MinValue;
                _dotIdleSinceUtc = now.AddSeconds(-effectiveBufferSec);
                _needsAttention = false;
                _attentionReason = "";
                idleSec = effectiveBufferSec;
                stableIdle = Math.Min(idleSec, quietSec);
                remainBuf = 0;
            }

            // Detect stalled busy (> 45 min)
            if (_dotBusy && _dotBusySinceUtc != DateTime.MinValue && (now - _dotBusySinceUtc).TotalMinutes >= 45.0)
            {
                _needsAttention = true;
                _attentionReason = "Dot 已持续忙碌超过 45 分钟，可能卡住";
            }

            // Single authoritative UI update for QueuePanel (no per-second flicker)
            if (_queuePanel != null && _queuePanel.Visible)
            {
                _queuePanel.UpdateStatusText(_dotBusy, _isQueueSending, _dotBusyDetail, remainBuf);
            }

            // Compute live compact badge, orb status, tray tooltip & outbox.json
            UpdateLiveStatusIndicators(now, effectiveBufferSec, remainBuf, fastTracked);

            if (_queueStore.IsPaused || _isQueueSending) return;
            if (!_webViewReady || _webView.CoreWebView2 == null) return;
            if (_webViewReadySinceUtc != DateTime.MinValue && (now - _webViewReadySinceUtc).TotalSeconds < 2.5)
            {
                return;
            }

            // Promote stale pending-busy debounce (JS only posts on transitions, so a single busy=true never sends a 2nd ping)
            if (_pendingBusySinceUtc != DateTime.MinValue)
            {
                if ((now - _pendingBusySinceUtc).TotalSeconds < 2.0)
                {
                    return;
                }
                _dotBusy = true;
                if (string.IsNullOrEmpty(_dotBusyDetail)) _dotBusyDetail = "云电脑运行中";
                if (_dotBusySinceUtc == DateTime.MinValue) _dotBusySinceUtc = _pendingBusySinceUtc;
                _pendingBusySinceUtc = DateTime.MinValue;
                if (_waitingForDotReply) _sawBusyAfterSend = true;
            }

            // Never auto-continue or advance to next task when current task is blocked
            if (_blockedForCurrentSend)
            {
                return;
            }

            // Parallel DAG Mode: if we have a free slot (< MaxParallel) AND a dependency-ready, non-conflicting task,
            // feed it once Dot finishes streaming its chat reply (allow feeding even while background cloud worktrees show "云电脑运行中"!).
            bool parallelReadyToFeed = _queueStore.IsParallelDagMode
                && readyCandidate != null
                && _queueStore.InFlightCount < _queueStore.MaxParallel;

            if (parallelReadyToFeed)
            {
                bool activelyStreaming = _dotBusy && (
                    string.Equals(_dotBusyDetail, "生成中", StringComparison.Ordinal)
                    || string.Equals(_dotBusyDetail, "输出中", StringComparison.Ordinal));
                if (activelyStreaming)
                {
                    if (_waitingForDotReply) _sawBusyAfterSend = true;
                    return;
                }
                int feedBuf = fastTracked ? Math.Min(baseBufferSec, 12) : Math.Min(baseBufferSec, 35);
                if (feedBuf < 10) feedBuf = 10;
                double quietForPar = _lastDotActivityUtc == DateTime.MinValue ? idleSec : quietSec;
                double sinceSendPar = _lastQueueSendUtc == DateTime.MinValue
                    ? quietForPar
                    : (now - _lastQueueSendUtc).TotalSeconds;
                bool settledForFeed = quietForPar >= feedBuf
                    && (!_waitingForDotReply
                        || _sawBusyAfterSend
                        || fastTracked
                        || (_lastDotActivityUtc > _lastQueueSendUtc && sinceSendPar >= feedBuf)
                        || sinceSendPar >= Math.Max(feedBuf, 60));
                if (settledForFeed)
                {
                    SendQueuedMessageAsync(readyCandidate);
                }
                return;
            }

            // Parallel DAG Mode with NO ready task (either 5/5 slots full or waiting on dependencies):
            // Use calm progress heartbeats (default 10 min) instead of aggressive 3-min AutoContinue spam!
            if (_queueStore.IsParallelDagMode && _queueStore.InFlightCount > 0 && readyCandidate == null)
            {
                if (_dotBusy)
                {
                    _sawBusyAfterSend = true;
                    return;
                }
                if (!_config.AutoContinueUntilPushed)
                {
                    return;
                }
                if (_autoContinuePostponeUntilUtc != DateTime.MinValue && now < _autoContinuePostponeUntilUtc)
                {
                    return;
                }
                int hbSec = Math.Max(180, _config.ProgressHeartbeatSeconds);
                if (stableIdle >= hbSec)
                {
                    if (_progressHeartbeatCount < 12)
                    {
                        SendAutoContinueNudgeAsync(false, true);
                    }
                    else if (_autoContinueCount < _config.MaxAutoContinuePerTask)
                    {
                        SendAutoContinueNudgeAsync(false, false);
                    }
                }
                return;
            }

            // Completion Gate & Auto-Continue check (serial mode, or when no parallel DAG slots are active)
            bool needsCompletionGate = (_config.StrictCompletionGate || _config.AutoContinueUntilPushed)
                && string.IsNullOrEmpty(_pushedCommitForCurrentSend)
                && (
                    _lastReplySignalsIncomplete
                    || _lastReplySignalsActiveProgress
                    || (_waitingForDotReply && _currentTaskExpectsPush)
                );

            if (needsCompletionGate)
            {
                if (_dotBusy)
                {
                    _sawBusyAfterSend = true;
                    return;
                }

                // Strict Gate ONLY (user disabled auto-continue nudges): lock queue until receipt arrives
                if (!_config.AutoContinueUntilPushed)
                {
                    return;
                }

                if (_autoContinuePostponeUntilUtc != DateTime.MinValue && now < _autoContinuePostponeUntilUtc)
                {
                    return;
                }

                // Channel A: Dot is actively running a long background compile/test & reporting progress
                // Wait long silence window (default 10 min) before gentle heartbeat; never burn continue retries!
                if (_lastReplySignalsActiveProgress && _progressHeartbeatCount < 6)
                {
                    int hbSec = Math.Max(120, _config.ProgressHeartbeatSeconds);
                    if (stableIdle < hbSec)
                    {
                        return;
                    }
                    SendAutoContinueNudgeAsync(false, true);
                    return;
                }

                // Channel B: Normal stall / soft-stop / technical BLOCKED
                double sinceSendGate = _lastQueueSendUtc == DateTime.MinValue
                    ? stableIdle
                    : (now - _lastQueueSendUtc).TotalSeconds;
                bool settledForGate = stableIdle >= effectiveBufferSec
                    && (_sawBusyAfterSend
                        || _lastReplySignalsIncomplete
                        || (_lastDotActivityUtc > _lastQueueSendUtc && sinceSendGate >= effectiveBufferSec)
                        || sinceSendGate >= Math.Max(effectiveBufferSec, 90));

                if (!settledForGate)
                {
                    return;
                }

                if (_autoContinueCount < _config.MaxAutoContinuePerTask)
                {
                    SendAutoContinueNudgeAsync(false, false);
                    return;
                }
                else if (_config.AutoWrapUpOnContinueCap && _wrapUpAttemptCount < 2)
                {
                    // Stage 3: Safe wrap-up (up to 2 tries) to commit passing parts + record open-issue so the rest of the queue keeps moving!
                    SendAutoContinueNudgeAsync(true, false);
                    return;
                }
                else
                {
                    // Final safety circuit breaker: pause only if even wrap-up failed to push
                    _blockedForCurrentSend = true;
                    _needsAttention = true;
                    _attentionReason = _wrapUpAttemptedForCurrentSend
                        ? ("自动续跑 " + _autoContinueCount + " 次及兜底收口后仍未见完工回执，已熔断暂停")
                        : ("已自动催更 " + _autoContinueCount + " 次仍未见完工回执，已熔断暂停");
                    _queueStore.UpdateLatestHistoryResult("", "stalled");
                    _queueStore.SetPaused(true);
                    if (_queuePanel != null) _queuePanel.SetStatusNote(_attentionReason, 20);
                    if (_orbForm != null) _orbForm.FlashBadge("!", Color.FromArgb(245, 158, 11));
                    if (_notifyIcon != null)
                    {
                        try
                        {
                            _notifyIcon.ShowBalloonTip(3500, "Dot 续跑已达上限，自动暂停", _attentionReason, ToolTipIcon.Warning);
                        }
                        catch { }
                    }
                    return;
                }
            }

            if (_queueStore.Count == 0) return;

            bool shouldSend = false;

            if (!_queueStore.IsSmartMode)
            {
                // Interval mode with comprehensive activity check:
                // When X minutes elapse, if Dot is still busy or had recent output activity,
                // postpone by another full X minutes instead of interrupting current work.
                if (_queueStore.IsDueNow())
                {
                    bool recentlyActive = _lastDotActivityUtc != DateTime.MinValue
                        && (now - _lastDotActivityUtc).TotalSeconds < 15.0;
                    bool recentlyBusy = (now - _dotIdleSinceUtc).TotalSeconds < 5.0;
                    if (_dotBusy || recentlyActive || recentlyBusy)
                    {
                        int mins = _queueStore.IntervalMinutes;
                        _queueStore.PostponeNextBySeconds(mins * 60);
                        if (_queuePanel != null)
                        {
                            string why = _dotBusy
                                ? (string.IsNullOrEmpty(_dotBusyDetail) ? "Dot 仍在活跃" : "Dot 活跃（" + _dotBusyDetail + "）")
                                : "检测到 Dot 刚有活动";
                            _queuePanel.SetStatusNote(why + "，已自动顺延 " + mins + " 分钟");
                        }
                        return;
                    }
                    shouldSend = true;
                }
            }
            else
            {
                // Smart mode: monitor Dot busy state and wait for effective idle buffer before sending
                if (_dotBusy)
                {
                    if (_waitingForDotReply) _sawBusyAfterSend = true;
                    return;
                }

                if (stableIdle < effectiveBufferSec)
                {
                    return;
                }

                if (_waitingForDotReply)
                {
                    double sinceSend = (now - _lastQueueSendUtc).TotalSeconds;
                    if (_sawBusyAfterSend && stableIdle >= effectiveBufferSec)
                    {
                        shouldSend = true;
                    }
                    else if (!_sawBusyAfterSend
                        && _lastDotActivityUtc > _lastQueueSendUtc
                        && stableIdle >= effectiveBufferSec
                        && sinceSend >= effectiveBufferSec)
                    {
                        // Reply finished too quickly for stop-button detection, detected via DOM activity settling
                        shouldSend = true;
                    }
                    else if (fastTracked && stableIdle >= effectiveBufferSec)
                    {
                        // Fast-track on PUSHED receipt
                        shouldSend = true;
                    }
                    else if (_queueStore.IsDueNow() && sinceSend >= effectiveBufferSec && stableIdle >= effectiveBufferSec)
                    {
                        // Fallback interval reached while Dot is stably idle
                        shouldSend = true;
                    }
                }
                else
                {
                    // First item queued, externally enqueued, or restored after restart:
                    // always auto-send once Dot has been stably idle for the full buffer duration.
                    if (stableIdle >= effectiveBufferSec)
                    {
                        shouldSend = true;
                    }
                }
            }

            if (shouldSend)
            {
                string ignoredHold;
                QueuedMessage nextToSend = _queueStore.IsParallelDagMode
                    ? _queueStore.PickNextReadyMessage(out ignoredHold)
                    : _queueStore.PeekFirst();
                if (nextToSend != null)
                {
                    SendQueuedMessageAsync(nextToSend);
                }
            }
        }

        private void UpdateLiveStatusIndicators(DateTime nowUtc, int effectiveBufferSec, int remainBuf, bool fastTracked)
        {
            int count = _queueStore.Count;
            QueuedMessage head = _queueStore.PeekFirst();
            string nextTitle = "(队列为空)";
            if (head != null && !string.IsNullOrEmpty(head.Text))
            {
                string first = head.Text.Replace("\r\n", "\n").Split('\n')[0].Trim();
                nextTitle = first.Length > 60 ? first.Substring(0, 60) + "..." : first;
            }

            OrbVisualMode orbMode = OrbVisualMode.Idle;
            double progress = 0.0;
            string statusLine = "空闲";
            string badgeLabel = count > 0 ? ("入队 " + count) : "入队";

            if (_needsAttention)
            {
                orbMode = OrbVisualMode.Attention;
                statusLine = string.IsNullOrEmpty(_attentionReason) ? "需要人工查看" : _attentionReason;
                badgeLabel = count > 0 ? ("注意 · " + count) : "注意";
            }
            else if (_queueStore.IsPaused)
            {
                orbMode = OrbVisualMode.Paused;
                statusLine = "队列已暂停";
                badgeLabel = count > 0 ? ("暂停 · " + count) : "已暂停";
            }
            else if (_dotBusy)
            {
                orbMode = OrbVisualMode.Busy;
                statusLine = string.IsNullOrEmpty(_dotBusyDetail) ? "Dot 运行中" : ("Dot · " + _dotBusyDetail);
                badgeLabel = count > 0 ? ("忙 · " + count) : "忙";
            }
            else if (!_dotBusy && string.IsNullOrEmpty(_pushedCommitForCurrentSend) && _lastReplySignalsActiveProgress)
            {
                orbMode = OrbVisualMode.Busy;
                int hbRem = Math.Max(0, (int)Math.Ceiling(_config.ProgressHeartbeatSeconds - Math.Min((nowUtc - _dotIdleSinceUtc).TotalSeconds, _lastDotActivityUtc == DateTime.MinValue ? (nowUtc - _dotIdleSinceUtc).TotalSeconds : (nowUtc - _lastDotActivityUtc).TotalSeconds)));
                statusLine = hbRem > 0
                    ? ("后台运行中 · 锁队等待 (" + (hbRem / 60) + "m" + (hbRem % 60) + "s)")
                    : "后台静默探活中...";
                badgeLabel = count > 0 ? ("后台 · " + count) : "后台";
            }
            else if (!_dotBusy && (_config.StrictCompletionGate || _config.AutoContinueUntilPushed)
                && string.IsNullOrEmpty(_pushedCommitForCurrentSend)
                && (_lastReplySignalsIncomplete || (_waitingForDotReply && _currentTaskExpectsPush)))
            {
                orbMode = OrbVisualMode.Countdown;
                if (!_config.AutoContinueUntilPushed)
                {
                    statusLine = "强门禁锁定 · 等待完工回执";
                    badgeLabel = count > 0 ? ("锁 · " + count) : "锁";
                }
                else
                {
                    progress = effectiveBufferSec > 0 ? Math.Max(0.0, Math.Min(1.0, (double)(effectiveBufferSec - remainBuf) / effectiveBufferSec)) : 1.0;
                    statusLine = "未见回执 · " + remainBuf + "s 后自动续跑 (" + (_autoContinueCount + 1) + "/" + _config.MaxAutoContinuePerTask + ")";
                    badgeLabel = "续" + remainBuf + "s · " + count;
                }
            }
            else if (count > 0 && _queueStore.IsSmartMode && remainBuf > 0)
            {
                orbMode = OrbVisualMode.Countdown;
                progress = effectiveBufferSec > 0 ? Math.Max(0.0, Math.Min(1.0, (double)(effectiveBufferSec - remainBuf) / effectiveBufferSec)) : 1.0;
                statusLine = (fastTracked ? "回执加速 · " : "空闲缓冲 · ") + remainBuf + "s 后发";
                badgeLabel = "等" + remainBuf + "s · " + count;
            }
            else if (count > 0 && !_queueStore.IsSmartMode)
            {
                int remSec = _queueStore.GetRemainingSeconds();
                orbMode = OrbVisualMode.Countdown;
                int totalSec = Math.Max(60, _queueStore.IntervalMinutes * 60);
                progress = Math.Max(0.0, Math.Min(1.0, 1.0 - (double)remSec / totalSec));
                int rm = remSec / 60;
                int rs = remSec % 60;
                statusLine = "定时 " + string.Format("{0:D2}:{1:D2}", rm, rs) + " 后发";
                badgeLabel = string.Format("{0:D2}:{1:D2} · {2}", rm, rs, count);
            }
            else
            {
                orbMode = OrbVisualMode.Idle;
                statusLine = count > 0 ? "就绪 · 即将发送" : "Dot 空闲";
                badgeLabel = count > 0 ? ("入队 " + count) : "入队";
            }

            if (_queueStore.IsParallelDagMode && _queueStore.InFlightCount > 0 && !_needsAttention && !_queueStore.IsPaused)
            {
                string parTag = "并行 " + _queueStore.InFlightCount + "/" + _queueStore.MaxParallel;
                if (!statusLine.Contains("并行"))
                {
                    statusLine = parTag + " · " + statusLine;
                }
                badgeLabel = _queueStore.InFlightCount + "/" + _queueStore.MaxParallel + " · " + count;
            }

            if (!string.Equals(badgeLabel, _lastBadgeLabel, StringComparison.Ordinal))
            {
                _lastBadgeLabel = badgeLabel;
                SyncWebQueueBadge(badgeLabel);
            }

            if (_orbForm != null)
            {
                OrbStatusSnapshot snap = new OrbStatusSnapshot();
                snap.Mode = orbMode;
                snap.Progress = progress;
                snap.QueueCount = count;
                snap.PushedToday = _queueStore.GetPushedCountToday();
                snap.StatusLine = statusLine;
                snap.NextTitle = nextTitle;
                snap.LastCommit = _lastPushedCommit;
                snap.LastReplySnippet = _lastReplySnippet;
                snap.NeedsAttention = _needsAttention;
                _orbForm.UpdateStatus(snap);
            }

            if (_notifyIcon != null)
            {
                string tip = "Dot · " + statusLine + " (待发 " + count + ")";
                if (tip.Length > 63) tip = tip.Substring(0, 63);
                if (!string.Equals(_notifyIcon.Text, tip, StringComparison.Ordinal))
                {
                    try { _notifyIcon.Text = tip; } catch { }
                }
            }

            if ((nowUtc - _lastOutboxWriteUtc).TotalSeconds >= 3.0)
            {
                _lastOutboxWriteUtc = nowUtc;
                _queueStore.WriteOutbox(
                    _dotBusy,
                    _dotBusyDetail,
                    remainBuf,
                    _lastReplySnippet,
                    _lastPushedCommit,
                    _needsAttention,
                    _attentionReason,
                    _autoContinueCount,
                    _config.MaxAutoContinuePerTask,
                    _currentTaskExpectsPush);
            }
        }

        private void OnQueueSendNowRequested(string id)
        {
            if (_isQueueSending) return;
            if (!_webViewReady || _webView.CoreWebView2 == null)
            {
                if (_queuePanel != null) _queuePanel.SetStatusNote("页面尚未就绪");
                return;
            }
            QueuedMessage item = _queueStore.GetById(id);
            if (item != null)
            {
                _blockedForCurrentSend = false;
                _lastReplyWasTechBlocked = false;
                _lastReplySignalsActiveProgress = false;
                _wrapUpAttemptedForCurrentSend = false;
                _wrapUpAttemptCount = 0;
                _progressHeartbeatCount = 0;
                _needsAttention = false;
                _attentionReason = "";
                _autoContinueCount = 0;
                SendQueuedMessageAsync(item);
            }
        }

        private async void SendAutoContinueNudgeAsync(bool isWrapUp, bool isProgressHeartbeat)
        {
            if (_isQueueSending || !_webViewReady || _webView.CoreWebView2 == null) return;

            string msgId = isProgressHeartbeat
                ? ProgressHeartbeatMessageId
                : (isWrapUp ? AutoWrapUpMessageId : AutoContinueMessageId);
            int nextAttempt = _autoContinueCount + 1;
            string promptText = BuildAutoContinuePrompt(nextAttempt, isWrapUp, isProgressHeartbeat);
            _lastAutoPromptSent = promptText;

            _isQueueSending = true;
            _sendingMessageId = msgId;
            _sendStartedUtc = DateTime.UtcNow;
            if (_queuePanel != null)
            {
                string note = isProgressHeartbeat
                    ? "后台静默超时，正在发送温和探活..."
                    : (isWrapUp ? "正在发送自动兜底收口指令..." : ("正在自动攻关续跑 (" + nextAttempt + "/" + _config.MaxAutoContinuePerTask + ")..."));
                _queuePanel.SetStatusNote(note, 6);
                _queuePanel.UpdateStatusText(_dotBusy, true, _dotBusyDetail);
            }

            try
            {
                JavaScriptSerializer ser = new JavaScriptSerializer();
                string jsId = ser.Serialize(msgId);
                string jsText = ser.Serialize(promptText);
                string call = "if(window.__dotSendQueuedMessage){ window.__dotSendQueuedMessage(" + jsId + "," + jsText + "); } else { window.chrome.webview.postMessage(JSON.stringify({type:'queue_send_result',id:" + jsId + ",ok:false,reason:'NO_HOOK'})); }";
                await _webView.CoreWebView2.ExecuteScriptAsync(call);
            }
            catch
            {
                HandleQueueSendResult(msgId, false, "EXEC_ERR");
            }
        }

        private async void SendQueuedMessageAsync(QueuedMessage item)
        {
            if (item == null || _isQueueSending || !_webViewReady || _webView.CoreWebView2 == null) return;

            _isQueueSending = true;
            _sendingMessageId = item.Id;
            _sendStartedUtc = DateTime.UtcNow;
            if (_queuePanel != null)
            {
                _queuePanel.SetStatusNote("");
                _queuePanel.UpdateStatusText(_dotBusy, true, _dotBusyDetail);
            }

            try
            {
                JavaScriptSerializer ser = new JavaScriptSerializer();
                string jsId = ser.Serialize(item.Id);
                string jsText = ser.Serialize(item.Text);
                string call = "if(window.__dotSendQueuedMessage){ window.__dotSendQueuedMessage(" + jsId + "," + jsText + "); } else { window.chrome.webview.postMessage(JSON.stringify({type:'queue_send_result',id:" + jsId + ",ok:false,reason:'NO_HOOK'})); }";
                await _webView.CoreWebView2.ExecuteScriptAsync(call);
            }
            catch
            {
                HandleQueueSendResult(item.Id, false, "EXEC_ERR");
            }
        }

        private void HandleQueueSendResult(string id, bool ok, string reason)
        {
            if (!_isQueueSending) return;
            if (!string.IsNullOrEmpty(_sendingMessageId) && !string.Equals(_sendingMessageId, id, StringComparison.Ordinal))
            {
                return;
            }

            _isQueueSending = false;
            _sendingMessageId = null;

            bool isAutoContinue = string.Equals(id, AutoContinueMessageId, StringComparison.Ordinal);
            bool isAutoWrapUp = string.Equals(id, AutoWrapUpMessageId, StringComparison.Ordinal);
            bool isHeartbeat = string.Equals(id, ProgressHeartbeatMessageId, StringComparison.Ordinal);
            bool isAutoNudge = isAutoContinue || isAutoWrapUp || isHeartbeat;

            if (ok)
            {
                DateTime nowSent = DateTime.UtcNow;
                _waitingForDotReply = true;
                _sawBusyAfterSend = false;
                _lastQueueSendUtc = nowSent;
                _dotIdleSinceUtc = nowSent;
                _sendFailCount = 0;
                _needsAttention = false;
                _attentionReason = "";
                _blockedForCurrentSend = false;
                if (!isHeartbeat)
                {
                    _lastReplySignalsIncomplete = false;
                    _lastReplySignalsActiveProgress = false;
                }
                _lastReplyWasTechBlocked = false;
                _autoContinuePostponeUntilUtc = DateTime.MinValue;

                if (isAutoNudge)
                {
                    if (isHeartbeat)
                    {
                        _progressHeartbeatCount++;
                        if (_queuePanel != null) _queuePanel.SetStatusNote("已发后台静默探活 (" + _progressHeartbeatCount + "/6)，继续锁队等待", 10);
                        if (_orbForm != null) _orbForm.FlashBadge("探" + _progressHeartbeatCount, Color.FromArgb(56, 189, 248));
                    }
                    else if (isAutoWrapUp)
                    {
                        _wrapUpAttemptedForCurrentSend = true;
                        _wrapUpAttemptCount++;
                        if (_queuePanel != null) _queuePanel.SetStatusNote("已发自动兜底收口指令 (" + _wrapUpAttemptCount + "/2)，完成后将放行下一条", 12);
                        if (_orbForm != null) _orbForm.FlashBadge("收", Color.FromArgb(245, 158, 11));
                    }
                    else
                    {
                        _autoContinueCount++;
                        string stageTag = _autoContinueCount >= 4 ? "换思路破局" : "自动攻关续跑";
                        string note = "未见完工回执，已触发" + stageTag + " (" + _autoContinueCount + "/" + _config.MaxAutoContinuePerTask + ")";
                        if (_queuePanel != null) _queuePanel.SetStatusNote(note, 10);
                        if (_orbForm != null) _orbForm.FlashBadge("续" + _autoContinueCount, Color.FromArgb(56, 189, 248));
                    }
                    if (_config.MirrorChatLog && !string.IsNullOrEmpty(_lastAutoPromptSent))
                    {
                        _queueStore.AppendChatMirror("user", _lastAutoPromptSent, "");
                    }
                }
                else
                {
                    QueuedMessage sentItem = _queueStore.GetById(id);
                    _pushedCommitForCurrentSend = "";
                    _autoContinueCount = 0;
                    _progressHeartbeatCount = 0;
                    _wrapUpAttemptedForCurrentSend = false;
                    _wrapUpAttemptCount = 0;
                    string sentText = sentItem != null ? sentItem.Text : "";
                    _currentTaskExpectsPush = ShouldTaskExpectPush(sentText, false);
                    _currentTaskRequiresGitPush = DetermineRequiresGitPush(sentText);
                    if (_queuePanel != null) _queuePanel.SetStatusNote("");
                    if (sentItem != null)
                    {
                        _queueStore.RecordSentHistory(sentItem);
                        if (_config.MirrorChatLog)
                        {
                            _queueStore.AppendChatMirror("user", sentItem.Text, "");
                        }
                    }
                    _queueStore.MarkSent(id);
                    if (_queuePanel != null && _queuePanel.Visible) _queuePanel.RefreshHistory();
                }
            }
            else
            {
                if (string.Equals(reason, "USER_TYPING", StringComparison.Ordinal))
                {
                    if (_queuePanel != null) _queuePanel.SetStatusNote("检测到你正在输入草稿，15s 后再试");
                    if (isAutoNudge) _autoContinuePostponeUntilUtc = DateTime.UtcNow.AddSeconds(15);
                    else _queueStore.PostponeNextBySeconds(15);
                }
                else
                {
                    _sendFailCount++;
                    int backoff = _sendFailCount == 1 ? 15 : (_sendFailCount == 2 ? 30 : 60);
                    string tip = (isAutoNudge ? "自动续跑发送受阻，" : "发送受阻，") + backoff + "s 后重试";
                    if (string.Equals(reason, "NO_INPUT", StringComparison.Ordinal))
                    {
                        tip = "未找到输入框，" + backoff + "s 后重试";
                    }
                    else if (string.Equals(reason, "SEND_BLOCKED", StringComparison.Ordinal))
                    {
                        tip = "Dot 暂不可发送，" + backoff + "s 后重试";
                    }
                    if (_sendFailCount >= 3)
                    {
                        _needsAttention = true;
                        _attentionReason = "连续 " + _sendFailCount + " 次发送受阻 (" + reason + ")";
                        // Self-heal once every 5 minutes if page lost composer
                        if (string.Equals(reason, "NO_INPUT", StringComparison.Ordinal)
                            && (DateTime.UtcNow - _lastAutoReloadUtc).TotalMinutes >= 5.0
                            && _webViewReady && _webView.CoreWebView2 != null)
                        {
                            _lastAutoReloadUtc = DateTime.UtcNow;
                            tip = "页面异常，正在自动刷新恢复...";
                            try { _webView.CoreWebView2.Reload(); } catch { }
                        }
                    }
                    if (_queuePanel != null) _queuePanel.SetStatusNote(tip);
                    if (isAutoNudge) _autoContinuePostponeUntilUtc = DateTime.UtcNow.AddSeconds(backoff);
                    else _queueStore.PostponeNextBySeconds(backoff);
                }
            }

            if (_queuePanel != null && _queuePanel.Visible)
            {
                _queuePanel.UpdateStatusText(_dotBusy, false, _dotBusyDetail);
            }
        }

        private void OnToggleQueuePanelClick(object sender, EventArgs e)
        {
            SetQueuePanelVisible(_queuePanel != null && !_queuePanel.Visible);
        }

        private void SetQueuePanelVisible(bool visible)
        {
            if (_queuePanel == null) return;
            _queuePanel.Visible = visible;
            if (visible)
            {
                ClampQueuePanelHeight();
            }
            if (_btnQueue != null) _btnQueue.IsActive = visible;
            if (visible)
            {
                _queuePanel.RefreshList();
                _queuePanel.UpdateStatusText(_dotBusy, _isQueueSending, _dotBusyDetail);
                _queuePanel.FocusQuickInput();
            }
        }

        private void OnWebViewZoomFactorChanged(object sender, EventArgs e)
        {
            if (!_webViewReady) return;
            double z = _webView.ZoomFactor;
            if (z >= 0.60 && z <= 1.50 && Math.Abs(z - _config.ZoomFactor) > 0.005)
            {
                _config.ZoomFactor = z;
                _config.Save();
                SyncZoomMenuChecks();
            }
        }

        private void ApplyZoom(double zoom)
        {
            if (zoom < 0.60) zoom = 0.60;
            if (zoom > 1.50) zoom = 1.50;
            _config.ZoomFactor = zoom;
            _config.Save();
            if (_webViewReady)
            {
                try { _webView.ZoomFactor = zoom; } catch { }
            }
            SyncZoomMenuChecks();
        }

        private void SyncZoomMenuChecks()
        {
            if (_miZoomRoot == null) return;
            int currentPct = (int)Math.Round(_config.ZoomFactor * 100);
            foreach (ToolStripItem item in _miZoomRoot.DropDownItems)
            {
                ToolStripMenuItem mi = item as ToolStripMenuItem;
                if (mi != null && mi.Tag is int)
                {
                    mi.Checked = Math.Abs((int)mi.Tag - currentPct) <= 2;
                }
            }
        }

        private async Task ClearCacheAndReloadAsync()
        {
            DialogResult res = MessageBox.Show(
                this,
                "确定要清除本地缓存和登录状态，并重新加载 Dot 首页吗？",
                "清除缓存 / 重新登录",
                MessageBoxButtons.YesNo,
                MessageBoxIcon.Question);

            if (res != DialogResult.Yes) return;

            try
            {
                if (_webViewReady && _webView.CoreWebView2 != null)
                {
                    await _webView.CoreWebView2.Profile.ClearBrowsingDataAsync();
                }
            }
            catch { }

            _config.LastUrl = "";
            _config.Save();
            ExpandChatWindow(true, false, false);
            NavigateTo(_config.HomeUrl);
        }

        private async void HandleQuickSendClipboard()
        {
            bool hasText = false;
            bool hasImage = false;
            try
            {
                hasText = Clipboard.ContainsText();
                hasImage = Clipboard.ContainsImage();
            }
            catch { }

            ExpandChatWindow(true, false, true);

            if (!_webViewReady || _webView.CoreWebView2 == null) return;
            if (!hasText && !hasImage) return;

            try
            {
                // Focus ChatGPT / Dot prompt composer
                await Task.Delay(130);
                string focusScript =
                    "(function(){" +
                    "  var el=document.querySelector('#prompt-textarea') " +
                    "    || document.querySelector('div.ProseMirror[contenteditable=\"true\"]') " +
                    "    || document.querySelector('[contenteditable=\"true\"][role=\"textbox\"]') " +
                    "    || document.querySelector('textarea');" +
                    "  if(el){ el.focus(); return true; }" +
                    "  return false;" +
                    "})();";
                await _webView.CoreWebView2.ExecuteScriptAsync(focusScript);
                await Task.Delay(70);
                NativeMethods.SendCtrlV();
            }
            catch { }
        }

        private void NavigateTo(string rawUrl)
        {
            if (!_webViewReady || _webView.CoreWebView2 == null) return;
            if (string.IsNullOrWhiteSpace(rawUrl)) return;

            string url = rawUrl.Trim();
            if (!url.StartsWith("http://", StringComparison.OrdinalIgnoreCase)
                && !url.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
            {
                url = "https://" + url;
            }

            try
            {
                _urlTextBox.Text = url;
                _webView.CoreWebView2.Navigate(url);
            }
            catch { }
        }

        private void OnWebViewNewWindowRequested(object sender, CoreWebView2NewWindowRequestedEventArgs e)
        {
            try
            {
                Uri uri = new Uri(e.Uri);
                string host = uri.Host.ToLowerInvariant();
                string path = uri.AbsolutePath.ToLowerInvariant();

                bool isAuthPopup =
                    host.EndsWith("openai.com")
                    || host.EndsWith("auth0.com")
                    || host.EndsWith("accounts.google.com")
                    || host.EndsWith("login.microsoftonline.com")
                    || host.EndsWith("login.live.com")
                    || host.EndsWith("appleid.apple.com")
                    || (host == "github.com" && (path.StartsWith("/login") || path.StartsWith("/session")));

                if (isAuthPopup)
                {
                    return;
                }

                if (host == "chatgpt.com" || host.EndsWith(".chatgpt.com"))
                {
                    e.Handled = true;
                    _webView.CoreWebView2.Navigate(e.Uri);
                    return;
                }

                e.Handled = true;
                Process.Start(new ProcessStartInfo(e.Uri) { UseShellExecute = true });
            }
            catch { }
        }

        private void OnWebViewContentLoading(object sender, CoreWebView2ContentLoadingEventArgs e)
        {
            if (_loadingPanel.Visible)
            {
                _loadingPanel.Visible = false;
            }
        }

        private void OnWebViewNavigationCompleted(object sender, CoreWebView2NavigationCompletedEventArgs e)
        {
            if (_loadingPanel.Visible)
            {
                _loadingPanel.Visible = false;
            }

            if (!e.IsSuccess && e.WebErrorStatus != CoreWebView2WebErrorStatus.OperationCanceled)
            {
                _titleLabel.Text = "加载异常: " + e.WebErrorStatus.ToString();
            }
            else if (e.IsSuccess)
            {
                _webViewReadySinceUtc = DateTime.UtcNow;
                SyncWebQueueBadge();
            }

            UpdateRememberedUrl();
        }

        private void OnWebViewSourceChanged(object sender, CoreWebView2SourceChangedEventArgs e)
        {
            if (_webView.CoreWebView2 != null)
            {
                string src = _webView.CoreWebView2.Source;
                if (!string.IsNullOrWhiteSpace(src))
                {
                    _urlTextBox.Text = src;
                    UpdateRememberedUrl();
                }
            }
        }

        private void OnWebViewDocumentTitleChanged(object sender, object e)
        {
            if (_webView.CoreWebView2 == null) return;
            string docTitle = _webView.CoreWebView2.DocumentTitle;
            if (!string.IsNullOrWhiteSpace(docTitle))
            {
                if (docTitle.Length > 18)
                {
                    docTitle = docTitle.Substring(0, 18) + "...";
                }
                _titleLabel.Text = docTitle;
            }
            else
            {
                _titleLabel.Text = "Dot";
            }
        }

        private void UpdateRememberedUrl()
        {
            if (!_config.RememberLastUrl || _webView.CoreWebView2 == null) return;
            try
            {
                string src = _webView.CoreWebView2.Source;
                if (string.IsNullOrWhiteSpace(src)) return;
                Uri uri = new Uri(src);
                string host = uri.Host.ToLowerInvariant();
                if ((host == "chatgpt.com" || host.EndsWith(".chatgpt.com"))
                    && !src.Contains("/auth/"))
                {
                    _config.LastUrl = src;
                    _config.Save();
                }
            }
            catch { }
        }

        // --- Window & Orb State Transitions + Smooth Slide/Fade Animation ---

        private void ExpandFromOrb(bool viaHover)
        {
            int finalX = Left;
            int finalY = Top;
            bool onLeft = false;

            if (_orbForm != null)
            {
                _orbForm.CancelHoverExpand();
                _orbForm.SetUnreadAlert(false);

                Screen scr = Screen.FromPoint(new Point(_orbForm.Left + _orbForm.Width / 2, _orbForm.Top + _orbForm.Height / 2));
                Rectangle wa = scr.WorkingArea;
                int margin = 6;
                if (IsNotchStyle)
                {
                    // Prefer opening on the same monitor where the notch currently lives
                    bool savedOnSameMonitor = _config.WindowX >= wa.Left && _config.WindowX + Width <= wa.Right
                        && _config.WindowY >= wa.Top && _config.WindowY < wa.Bottom;
                    if (savedOnSameMonitor)
                    {
                        finalX = _config.WindowX;
                        finalY = Math.Max(_orbForm.Bottom + 6, Math.Min(_config.WindowY, wa.Bottom - Height - margin));
                    }
                    else
                    {
                        finalX = Math.Max(wa.Left + margin, Math.Min(_orbForm.Left + (_orbForm.Width - Width) / 2, wa.Right - Width - margin));
                        finalY = Math.Max(_orbForm.Bottom + 8, wa.Top + 44);
                    }
                    Location = new Point(finalX, finalY);
                    ExpandChatWindow(!viaHover, viaHover, true);
                    return;
                }

                onLeft = _orbForm.IsOnLeftHalf();
                finalX = onLeft ? (wa.Left + margin) : (wa.Right - Width - margin);
                finalY = _orbForm.Top - Math.Min(Height / 3, 180);
                finalY = Math.Max(wa.Top + margin, Math.Min(finalY, wa.Bottom - Height - margin));
            }

            int offset = S(22);
            int startX = onLeft ? (finalX - offset) : (finalX + offset);
            Location = new Point(startX, finalY);

            ExpandChatWindow(!viaHover, viaHover, false);
            StartSlideAnimation(false, false, startX, finalX, 0.25, _config.Opacity, 7);
        }

        public void ExpandChatWindow(bool focusWindow, bool viaHover, bool animateFade)
        {
            _animTimer.Stop();
            _animActive = false;
            _isCollapsed = false;
            _hiddenForFullscreen = false;
            _expandedByHover = viaHover;
            _edgeLeaveTicks = 0;
            _headerLeaveTicks = 0;
            _config.StartCollapsed = false;
            _config.Save();

            if (_orbForm != null)
            {
                _orbForm.SetUnreadAlert(false);
                if (IsNotchStyle)
                {
                    if (!_orbForm.Visible) _orbForm.Show();
                    _orbForm.EnsureTopMost();
                }
                else if (_orbForm.Visible)
                {
                    _orbForm.Hide();
                }
            }

            _currentVisualOpacity = _config.Opacity;
            Opacity = animateFade ? 0.35 : _config.Opacity;

            ShowInTaskbar = true;
            if (!Visible)
            {
                Show();
            }
            if (WindowState == FormWindowState.Minimized)
            {
                NativeMethods.ShowWindow(Handle, NativeMethods.SW_RESTORE);
            }

            ApplyTopMostState(_config.AlwaysOnTop);

            if (focusWindow)
            {
                Activate();
                NativeMethods.SetForegroundWindow(Handle);
                if (_webView != null && _webView.CanFocus)
                {
                    _webView.Focus();
                }
            }

            if (animateFade)
            {
                StartSlideAnimation(false, false, Left, Left, 0.35, _config.Opacity, 6);
            }

            if (!_webViewReady && !_webViewInitializing)
            {
                BeginInvoke(new Action(async delegate { await InitializeWebViewAsync(); }));
            }
        }

        public void CollapseToOrb(bool alignOrbToCurrentEdge, bool animate)
        {
            if (_isCollapsed && !Visible) return;

            _animTimer.Stop();
            _animActive = false;

            if (animate && Visible && WindowState == FormWindowState.Normal)
            {
                Screen scr = Screen.FromRectangle(Bounds);
                Rectangle wa = scr.WorkingArea;
                bool onLeft = (Left + Width / 2) < (wa.Left + wa.Width / 2);
                int shift = S(18);
                int targetX = onLeft ? (Left - shift) : (Left + shift);
                StartSlideAnimation(true, alignOrbToCurrentEdge, Left, targetX, Opacity, 0.15, 6);
                return;
            }

            FinishCollapseToOrb(alignOrbToCurrentEdge);
        }

        private void FinishCollapseToOrb(bool alignOrbToCurrentEdge)
        {
            _isCollapsed = true;
            _expandedByHover = false;
            _edgeLeaveTicks = 0;
            _config.StartCollapsed = true;
            _config.Save();

            Rectangle lastBounds = Bounds;
            Hide();

            if (_orbForm != null)
            {
                if (alignOrbToCurrentEdge && lastBounds.Width > 0 && lastBounds.Height > 0)
                {
                    _orbForm.SnapToEdgeOf(lastBounds);
                }
                _orbForm.RefreshVisual();
                bool hideNow = _config.HideInFullscreen && NativeMethods.IsAnotherAppFullscreen(_currentPid);
                _hiddenForFullscreen = hideNow;
                if (!hideNow && !_orbForm.Visible)
                {
                    _orbForm.Show();
                }
                if (!hideNow)
                {
                    _orbForm.EnsureTopMost();
                }
            }
        }

        private void StartSlideAnimation(
            bool collapsing, bool alignOrbOnCollapse,
            int startX, int endX,
            double startOpacity, double endOpacity,
            int totalSteps)
        {
            _animCollapsing = collapsing;
            _animAlignOrbOnCollapse = alignOrbOnCollapse;
            _animStartX = startX;
            _animEndX = endX;
            _animStartOpacity = startOpacity;
            _animEndOpacity = endOpacity;
            _animStep = 0;
            _animTotalSteps = Math.Max(1, totalSteps);
            _animActive = true;
            _animTimer.Start();
        }

        private void OnAnimTimerTick(object sender, EventArgs e)
        {
            if (!_animActive)
            {
                _animTimer.Stop();
                return;
            }

            _animStep++;
            double t = (double)_animStep / _animTotalSteps;
            if (t > 1.0) t = 1.0;

            // Ease-out cubic
            double eased = 1.0 - Math.Pow(1.0 - t, 3.0);

            int nextX = _animStartX + (int)Math.Round((_animEndX - _animStartX) * eased);
            double nextOp = _animStartOpacity + (_animEndOpacity - _animStartOpacity) * eased;

            Left = nextX;
            Opacity = Math.Max(0.10, Math.Min(1.0, nextOp));

            if (_animStep >= _animTotalSteps)
            {
                _animTimer.Stop();
                _animActive = false;

                if (_animCollapsing)
                {
                    // Restore X before capturing bounds for orb alignment
                    Left = _animStartX;
                    Opacity = _config.Opacity;
                    FinishCollapseToOrb(_animAlignOrbOnCollapse);
                }
                else
                {
                    Left = _animEndX;
                    _currentVisualOpacity = _animEndOpacity;
                    Opacity = _animEndOpacity;
                }
            }
        }

        public void HideToTray()
        {
            _animTimer.Stop();
            _animActive = false;
            Hide();
            if (_orbForm != null && _orbForm.Visible)
            {
                _orbForm.Hide();
            }

            if (!_shownTrayTipOnce)
            {
                _shownTrayTipOnce = true;
                _notifyIcon.ShowBalloonTip(
                    2200,
                    "Dot Chat 已收起到托盘",
                    "随时按 " + _toggleHotkeyLabel + " 呼出，或按 " + _quickSendHotkeyLabel + " 剪贴板直达。",
                    ToolTipIcon.Info);
            }
        }

        private void HandleGlobalToggleHotkey()
        {
            if (!Visible || _isCollapsed || WindowState == FormWindowState.Minimized)
            {
                ExpandChatWindow(true, false, true);
                return;
            }

            if (IsWindowFocused())
            {
                CollapseToOrb(true, true);
            }
            else
            {
                ExpandChatWindow(true, false, false);
            }
        }

        private bool IsChildHandle(IntPtr hWnd)
        {
            if (hWnd == IntPtr.Zero) return false;
            Control ctl = Control.FromChildHandle(hWnd);
            return ctl != null && ctl.FindForm() == this;
        }

        private void ToggleLockExpanded()
        {
            _lockExpanded = !_lockExpanded;
            _btnLock.IsActive = _lockExpanded;
            if (_miLockExpanded != null) _miLockExpanded.Checked = _lockExpanded;
            _topTriggerStrip.Invalidate();
        }

        private void ToggleAlwaysOnTop()
        {
            _config.AlwaysOnTop = !_config.AlwaysOnTop;
            ApplyTopMostState(_config.AlwaysOnTop);
            _config.Save();
        }

        private void ApplyTopMostState(bool topMost)
        {
            TopMost = topMost;
            NativeMethods.SetWindowPos(
                Handle,
                topMost ? NativeMethods.HWND_TOPMOST : NativeMethods.HWND_NOTOPMOST,
                0, 0, 0, 0,
                NativeMethods.SWP_NOMOVE | NativeMethods.SWP_NOSIZE | NativeMethods.SWP_NOACTIVATE);

            _btnPin.IsActive = topMost;
            if (_miTopMost != null) _miTopMost.Checked = topMost;
            if (_orbForm != null) _orbForm.RefreshVisual();
        }

        private void ApplyOpacity(double value)
        {
            if (value < 0.35) value = 0.35;
            if (value > 1.0) value = 1.0;

            _config.Opacity = value;
            _currentVisualOpacity = value;
            Opacity = value;
            _config.Save();

            _opacityLabel.Text = FormatOpacityLabel(value);
            _suppressOpacitySlider = true;
            _opacitySlider.Value = Math.Max(35, Math.Min(100, (int)Math.Round(value * 100)));
            _suppressOpacitySlider = false;

            SyncOpacityMenuChecks();
        }

        private void SyncOpacityMenuChecks()
        {
            if (_miOpacityRoot == null) return;
            int currentPct = (int)Math.Round(_config.Opacity * 100);
            foreach (ToolStripItem item in _miOpacityRoot.DropDownItems)
            {
                ToolStripMenuItem mi = item as ToolStripMenuItem;
                if (mi != null && mi.Tag is int)
                {
                    mi.Checked = Math.Abs((int)mi.Tag - currentPct) <= 2;
                }
            }
        }

        private static string FormatOpacityLabel(double opacity)
        {
            return string.Format("透明度 {0}%", (int)Math.Round(opacity * 100));
        }

        private void ResetPositions()
        {
            Rectangle wa = Screen.PrimaryScreen.WorkingArea;
            _config.WindowW = S(440);
            _config.WindowH = S(680);
            _config.WindowX = wa.Right - _config.WindowW - 24;
            _config.WindowY = wa.Bottom - _config.WindowH - 24;
            _config.DotX = wa.Right - S(14);
            _config.DotY = wa.Top + (wa.Height - S(58)) / 2;
            _config.Save();

            Bounds = new Rectangle(_config.WindowX, _config.WindowY, _config.WindowW, _config.WindowH);
            if (_orbForm != null)
            {
                _orbForm.PositionInitialOrRestore();
            }
            ExpandChatWindow(true, false, true);
        }

        private void ExitApplication()
        {
            _isExiting = true;
            Close();
        }

        // --- Event Handlers ---

        private void OnTitleBarMouseDown(object sender, MouseEventArgs e)
        {
            if (e.Button == MouseButtons.Left && e.Clicks == 1)
            {
                NativeMethods.ReleaseCapture();
                NativeMethods.SendMessage(Handle, NativeMethods.WM_NCLBUTTONDOWN, new IntPtr(NativeMethods.HTCAPTION), IntPtr.Zero);
            }
        }

        private void OnTitleBarDoubleClick(object sender, EventArgs e)
        {
            CollapseToOrb(true, true);
        }

        private void OnTitleBarMouseUp(object sender, MouseEventArgs e)
        {
            if (e.Button == MouseButtons.Right)
            {
                _trayMenu.Show(Cursor.Position);
            }
        }

        private void OnFormResizeBegin(object sender, EventArgs e)
        {
            _isDraggingOrResizing = true;
            _edgeLeaveTicks = 0;
        }

        private void OnFormResizeEnd(object sender, EventArgs e)
        {
            _isDraggingOrResizing = false;
            _config.Save();

            if (_config.AutoEdgeHide && !_lockExpanded && Visible && !_isCollapsed)
            {
                Screen scr = Screen.FromRectangle(Bounds);
                Rectangle wa = scr.WorkingArea;
                int dockTrigger = S(10);
                if (Left <= wa.Left + dockTrigger || Right >= wa.Right - dockTrigger)
                {
                    CollapseToOrb(true, true);
                }
            }
        }

        private void OnBackClick(object sender, EventArgs e)
        {
            if (_webViewReady && _webView.CoreWebView2 != null && _webView.CoreWebView2.CanGoBack)
            {
                _webView.CoreWebView2.GoBack();
            }
        }

        private void OnReloadClick(object sender, EventArgs e)
        {
            if (_webViewReady && _webView.CoreWebView2 != null)
            {
                _webView.CoreWebView2.Reload();
            }
        }

        private void OnHomeClick(object sender, EventArgs e)
        {
            ExpandChatWindow(true, false, false);
            NavigateTo(_config.HomeUrl);
        }

        private void OnToggleUrlBarClick(object sender, EventArgs e)
        {
            bool next = !_urlBar.Visible;
            _urlBar.Visible = next;
            _btnUrl.IsActive = next;
            if (next)
            {
                _titleBar.Visible = true;
                _topTriggerStrip.Visible = false;
                _opacityBar.Visible = false;
                _btnOpacity.IsActive = false;
                _urlTextBox.Focus();
                _urlTextBox.SelectAll();
            }
        }

        private void OnNavigateUrlBarClick(object sender, EventArgs e)
        {
            NavigateTo(_urlTextBox.Text);
        }

        private void OnSetHomeClick(object sender, EventArgs e)
        {
            string url = _urlTextBox.Text.Trim();
            if (string.IsNullOrWhiteSpace(url)) return;
            if (!url.StartsWith("http://", StringComparison.OrdinalIgnoreCase)
                && !url.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
            {
                url = "https://" + url;
            }
            _config.HomeUrl = url;
            _config.Save();
            _notifyIcon.ShowBalloonTip(1800, "已更新首页", "默认首页已设置为：\n" + url, ToolTipIcon.Info);
        }

        private void OnUrlTextBoxKeyDown(object sender, KeyEventArgs e)
        {
            if (e.KeyCode == Keys.Enter)
            {
                e.SuppressKeyPress = true;
                NavigateTo(_urlTextBox.Text);
            }
            else if (e.KeyCode == Keys.Escape)
            {
                e.SuppressKeyPress = true;
                _urlBar.Visible = false;
                _btnUrl.IsActive = false;
            }
        }

        private void OnToggleLockClick(object sender, EventArgs e)
        {
            ToggleLockExpanded();
        }

        private void OnTogglePinClick(object sender, EventArgs e)
        {
            ToggleAlwaysOnTop();
        }

        private void OnToggleOpacityBarClick(object sender, EventArgs e)
        {
            bool next = !_opacityBar.Visible;
            _opacityBar.Visible = next;
            _btnOpacity.IsActive = next;
            if (next)
            {
                _titleBar.Visible = true;
                _topTriggerStrip.Visible = false;
                _urlBar.Visible = false;
                _btnUrl.IsActive = false;
            }
        }

        private void OnOpacitySliderChanged(object sender, EventArgs e)
        {
            if (_suppressOpacitySlider) return;
            ApplyOpacity(_opacitySlider.Value / 100.0);
        }

        private void OnOpacityButtonWheel(object sender, MouseEventArgs e)
        {
            double delta = e.Delta > 0 ? 0.05 : -0.05;
            ApplyOpacity(_config.Opacity + delta);
        }

        private void OnCollapseClick(object sender, EventArgs e)
        {
            CollapseToOrb(true, true);
        }

        private void OnHideToTrayClick(object sender, EventArgs e)
        {
            HideToTray();
        }

        private void OnTrayMouseClick(object sender, MouseEventArgs e)
        {
            if (e.Button == MouseButtons.Left)
            {
                if (!Visible || _isCollapsed)
                {
                    ExpandChatWindow(true, false, true);
                }
                else
                {
                    CollapseToOrb(true, true);
                }
            }
        }

        private void OnFormKeyDown(object sender, KeyEventArgs e)
        {
            if (e.Control && e.KeyCode == Keys.L)
            {
                OnToggleUrlBarClick(sender, EventArgs.Empty);
                e.Handled = true;
            }
            else if (e.Control && e.KeyCode == Keys.Q)
            {
                OnToggleQueuePanelClick(sender, EventArgs.Empty);
                e.Handled = true;
            }
            else if (e.KeyCode == Keys.F5)
            {
                OnReloadClick(sender, EventArgs.Empty);
                e.Handled = true;
            }
        }

        private void OnFormBoundsChanged(object sender, EventArgs e)
        {
            if (_animActive || !Visible || WindowState != FormWindowState.Normal) return;
            if (Width < S(260) || Height < S(300)) return;

            ClampQueuePanelHeight();
            _config.WindowX = Left;
            _config.WindowY = Top;
            _config.WindowW = Width;
            _config.WindowH = Height;
        }

        private void OnFormClosing(object sender, FormClosingEventArgs e)
        {
            if (!_isExiting && e.CloseReason == CloseReason.UserClosing)
            {
                e.Cancel = true;
                HideToTray();
                return;
            }

            SystemEvents.DisplaySettingsChanged -= OnDisplaySettingsChanged;
            NativeMethods.SetPreventSystemSleep(false);

            _interactionTimer.Stop();
            _interactionTimer.Dispose();
            _fullscreenTimer.Stop();
            _fullscreenTimer.Dispose();
            _animTimer.Stop();
            _animTimer.Dispose();
            _queueTimer.Stop();
            _queueTimer.Dispose();

            _queueStore.SaveToDisk();
            _config.Save();
            NativeMethods.UnregisterHotKey(Handle, HotkeyToggleId);
            NativeMethods.UnregisterHotKey(Handle, HotkeyQuickSendId);

            if (_notifyIcon != null)
            {
                _notifyIcon.Visible = false;
                _notifyIcon.Dispose();
            }
            if (_orbForm != null && !_orbForm.IsDisposed)
            {
                _orbForm.Close();
                _orbForm.Dispose();
            }
            if (_appIcon != null) _appIcon.Dispose();
            if (_trayIcon != null) _trayIcon.Dispose();
            _toolTip.Dispose();
        }

        // --- Win32 Message Loop: Global Hotkeys, Wake-up, 8-Edge Resizing ---

        protected override void WndProc(ref Message m)
        {
            if (m.Msg == NativeMethods.WM_HOTKEY)
            {
                int id = m.WParam.ToInt32();
                if (id == HotkeyToggleId)
                {
                    HandleGlobalToggleHotkey();
                    return;
                }
                if (id == HotkeyQuickSendId)
                {
                    HandleQuickSendClipboard();
                    return;
                }
            }

            if (_wakeUpMessage != 0 && (uint)m.Msg == _wakeUpMessage)
            {
                ExpandChatWindow(true, false, true);
                return;
            }

            if (m.Msg == NativeMethods.WM_DPICHANGED)
            {
                try
                {
                    int newDpi = (int)(m.WParam.ToInt64() & 0xFFFF);
                    if (newDpi >= 96 && newDpi <= 480)
                    {
                        _dpiScale = Math.Max(1.0f, Math.Min(3.0f, newDpi / 96f));
                        if (m.LParam != IntPtr.Zero)
                        {
                            NativeMethods.RECT suggested = (NativeMethods.RECT)System.Runtime.InteropServices.Marshal.PtrToStructure(m.LParam, typeof(NativeMethods.RECT));
                            Rectangle target = Rectangle.FromLTRB(suggested.Left, suggested.Top, suggested.Right, suggested.Bottom);
                            ApplyResponsiveMinSize();
                            Bounds = ClampRectToScreen(target);
                        }
                        else
                        {
                            ApplyResponsiveMinSize();
                            Bounds = ClampRectToScreen(Bounds);
                        }
                        ClampQueuePanelHeight();
                    }
                }
                catch { }
                return;
            }

            if (m.Msg == NativeMethods.WM_NCHITTEST)
            {
                base.WndProc(ref m);
                Point pt = PointToClient(NativeMethods.ExtractLParamPoint(m.LParam));
                int border = Math.Max(4, S(5));
                bool left = pt.X <= border;
                bool right = pt.X >= ClientSize.Width - border;
                bool top = pt.Y <= border;
                bool bottom = pt.Y >= ClientSize.Height - border;

                if (top && left) { m.Result = (IntPtr)NativeMethods.HTTOPLEFT; return; }
                if (top && right) { m.Result = (IntPtr)NativeMethods.HTTOPRIGHT; return; }
                if (bottom && left) { m.Result = (IntPtr)NativeMethods.HTBOTTOMLEFT; return; }
                if (bottom && right) { m.Result = (IntPtr)NativeMethods.HTBOTTOMRIGHT; return; }
                if (left) { m.Result = (IntPtr)NativeMethods.HTLEFT; return; }
                if (right) { m.Result = (IntPtr)NativeMethods.HTRIGHT; return; }
                if (top) { m.Result = (IntPtr)NativeMethods.HTTOP; return; }
                if (bottom) { m.Result = (IntPtr)NativeMethods.HTBOTTOM; return; }
                return;
            }

            base.WndProc(ref m);
        }

        private static bool IsRectVisibleOnAnyScreen(Rectangle rect)
        {
            foreach (Screen s in Screen.AllScreens)
            {
                Rectangle inter = Rectangle.Intersect(s.WorkingArea, rect);
                if (inter.Width >= 100 && inter.Height >= 100) return true;
            }
            return false;
        }

        private static Rectangle ClampRectToScreen(Rectangle rect)
        {
            Screen scr = Screen.FromRectangle(rect);
            Rectangle wa = scr.WorkingArea;
            int w = Math.Min(rect.Width, wa.Width);
            int h = Math.Min(rect.Height, wa.Height);
            int x = Math.Max(wa.Left, Math.Min(rect.X, wa.Right - w));
            int y = Math.Max(wa.Top, Math.Min(rect.Y, wa.Bottom - h));
            return new Rectangle(x, y, w, h);
        }
    }

    internal sealed class GradientPanel : Panel
    {
        private readonly Color _topColor;
        private readonly Color _bottomColor;

        public GradientPanel(Color topColor, Color bottomColor)
        {
            _topColor = topColor;
            _bottomColor = bottomColor;
            SetStyle(
                ControlStyles.AllPaintingInWmPaint
                | ControlStyles.OptimizedDoubleBuffer
                | ControlStyles.ResizeRedraw,
                true);
        }

        protected override void OnPaintBackground(PaintEventArgs e)
        {
            Rectangle rc = ClientRectangle;
            if (rc.Width <= 0 || rc.Height <= 0) return;
            using (LinearGradientBrush grad = new LinearGradientBrush(
                rc,
                _topColor,
                _bottomColor,
                LinearGradientMode.Vertical))
            {
                e.Graphics.FillRectangle(grad, rc);
            }
        }
    }

    internal sealed class DarkMenuRenderer : ToolStripProfessionalRenderer
    {
        public DarkMenuRenderer() : base(new DarkColorTable()) { }

        protected override void OnRenderItemText(ToolStripItemTextRenderEventArgs e)
        {
            e.TextColor = e.Item.Selected
                ? Color.White
                : Color.FromArgb(224, 230, 238);
            base.OnRenderItemText(e);
        }

        protected override void OnRenderSeparator(ToolStripSeparatorRenderEventArgs e)
        {
            int y = e.Item.Height / 2;
            using (Pen pen = new Pen(Color.FromArgb(46, 53, 66)))
            {
                e.Graphics.DrawLine(pen, 8, y, e.Item.Width - 8, y);
            }
        }

        protected override void OnRenderMenuItemBackground(ToolStripItemRenderEventArgs e)
        {
            Rectangle rc = new Rectangle(4, 1, e.Item.Width - 8, e.Item.Height - 2);
            if (e.Item.Selected)
            {
                using (SolidBrush brush = new SolidBrush(Color.FromArgb(28, 78, 66)))
                {
                    e.Graphics.FillRectangle(brush, rc);
                }
            }
            else
            {
                using (SolidBrush brush = new SolidBrush(Color.FromArgb(22, 26, 33)))
                {
                    e.Graphics.FillRectangle(brush, new Rectangle(Point.Empty, e.Item.Size));
                }
            }
        }

        protected override void OnRenderItemCheck(ToolStripItemImageRenderEventArgs e)
        {
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            using (SolidBrush b = new SolidBrush(Color.FromArgb(52, 211, 153)))
            {
                g.FillEllipse(b, e.ImageRectangle.X + 4, e.ImageRectangle.Y + 4, 7, 7);
            }
        }
    }

    internal sealed class DarkColorTable : ProfessionalColorTable
    {
        public override Color ToolStripDropDownBackground { get { return Color.FromArgb(22, 26, 33); } }
        public override Color MenuBorder { get { return Color.FromArgb(48, 56, 70); } }
        public override Color MenuItemBorder { get { return Color.Transparent; } }
        public override Color MenuItemSelected { get { return Color.FromArgb(28, 78, 66); } }
        public override Color ImageMarginGradientBegin { get { return Color.FromArgb(22, 26, 33); } }
        public override Color ImageMarginGradientMiddle { get { return Color.FromArgb(22, 26, 33); } }
        public override Color ImageMarginGradientEnd { get { return Color.FromArgb(22, 26, 33); } }
    }
}
