using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.IO;
using System.Text;
using System.Windows.Forms;
using Microsoft.Win32;

namespace DotFloatChat
{
    internal enum OrbVisualMode
    {
        Idle = 0,
        Busy = 1,
        Countdown = 2,
        Paused = 3,
        Attention = 4
    }

    internal sealed class OrbStatusSnapshot
    {
        public OrbVisualMode Mode = OrbVisualMode.Idle;
        public double Progress = 0.0;
        public int QueueCount = 0;
        public int PushedToday = 0;
        public string StatusLine = "Dot 空闲";
        public string NextTitle = "(队列为空)";
        public string LastCommit = "";
        public string LastReplySnippet = "";
        public bool NeedsAttention = false;
    }

    internal sealed class OrbHoverCardForm : Form
    {
        private OrbStatusSnapshot _snap = new OrbStatusSnapshot();
        private float _dpiScale;

        public OrbHoverCardForm(float dpiScale)
        {
            _dpiScale = dpiScale < 1.0f ? 1.0f : dpiScale;
            AutoScaleMode = AutoScaleMode.None;
            FormBorderStyle = FormBorderStyle.None;
            ShowInTaskbar = false;
            TopMost = true;
            StartPosition = FormStartPosition.Manual;
            DoubleBuffered = true;
            BackColor = Color.FromArgb(14, 18, 26);
            Opacity = 0.95;
            Size = new Size(S(292), S(124));
            UpdateRoundedRegion();
        }

        public void UpdateDpiScale(float dpiScale)
        {
            float clamped = Math.Max(1.0f, Math.Min(3.0f, dpiScale));
            if (Math.Abs(clamped - _dpiScale) < 0.02f) return;
            _dpiScale = clamped;
            Size = new Size(S(292), S(124));
            UpdateRoundedRegion();
            if (Visible) Invalidate();
        }

        private int S(int px)
        {
            return (int)Math.Round(px * _dpiScale);
        }

        private void UpdateRoundedRegion()
        {
            using (GraphicsPath gp = DotOrbForm.CreateRoundedRect(new RectangleF(0, 0, Width, Height), S(12)))
            {
                Region old = Region;
                Region = new Region(gp);
                if (old != null) old.Dispose();
            }
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing && Region != null)
            {
                Region r = Region;
                Region = null;
                r.Dispose();
            }
            base.Dispose(disposing);
        }

        protected override bool ShowWithoutActivation
        {
            get { return true; }
        }

        protected override CreateParams CreateParams
        {
            get
            {
                CreateParams cp = base.CreateParams;
                cp.ExStyle |= NativeMethods.WS_EX_TOOLWINDOW | NativeMethods.WS_EX_TOPMOST;
                return cp;
            }
        }

        public void UpdateSnapshot(OrbStatusSnapshot snap)
        {
            _snap = snap ?? new OrbStatusSnapshot();
            if (Visible)
            {
                Invalidate();
            }
        }

        public void ShowNearOrb(Rectangle orbBounds, bool orbOnLeft, bool isNotch)
        {
            Screen scr = Screen.FromRectangle(orbBounds);
            Rectangle wa = scr.WorkingArea;
            int gap = S(8);
            int x;
            int y;
            if (isNotch)
            {
                x = orbBounds.Left + (orbBounds.Width - Width) / 2;
                y = orbBounds.Bottom + S(6);
            }
            else
            {
                x = orbOnLeft ? (orbBounds.Right + gap) : (orbBounds.Left - Width - gap);
                y = orbBounds.Top + (orbBounds.Height - Height) / 2;
            }
            x = Math.Max(wa.Left + 6, Math.Min(x, wa.Right - Width - 6));
            y = Math.Max(wa.Top + 6, Math.Min(y, wa.Bottom - Height - 6));
            Location = new Point(x, y);
            if (!Visible)
            {
                Show();
            }
            NativeMethods.SetWindowPos(
                Handle, NativeMethods.HWND_TOPMOST, 0, 0, 0, 0,
                NativeMethods.SWP_NOMOVE | NativeMethods.SWP_NOSIZE | NativeMethods.SWP_NOACTIVATE);
            Invalidate();
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;

            RectangleF rc = new RectangleF(0.5f, 0.5f, Width - 1f, Height - 1f);
            Color accent = GetModeColor(_snap.Mode);

            using (GraphicsPath gp = DotOrbForm.CreateRoundedRect(rc, S(12)))
            {
                using (LinearGradientBrush bg = new LinearGradientBrush(
                    new Rectangle(0, 0, Width, Height),
                    Color.FromArgb(18, 23, 34),
                    Color.FromArgb(11, 14, 21),
                    90f))
                {
                    g.FillPath(bg, gp);
                }

                // Soft ambient top glow
                using (LinearGradientBrush glow = new LinearGradientBrush(
                    new Rectangle(0, 0, Width, S(32)),
                    Color.FromArgb(46, accent.R, accent.G, accent.B),
                    Color.FromArgb(0, accent.R, accent.G, accent.B),
                    90f))
                {
                    g.SetClip(gp);
                    g.FillRectangle(glow, 0, 0, Width, S(32));
                    g.ResetClip();
                }

                using (Pen border = new Pen(Color.FromArgb(72, accent.R, accent.G, accent.B), 1f))
                {
                    g.DrawPath(border, gp);
                }
            }

            int padX = S(13);
            int curY = S(11);

            // Row 1: glowing status dot + status line
            int dotD = S(8);
            using (SolidBrush halo = new SolidBrush(Color.FromArgb(70, accent.R, accent.G, accent.B)))
            {
                g.FillEllipse(halo, padX - S(2), curY + S(2), dotD + S(4), dotD + S(4));
            }
            using (SolidBrush db = new SolidBrush(accent))
            {
                g.FillEllipse(db, padX, curY + S(4), dotD, dotD);
            }
            using (Font fBold = new Font("Microsoft YaHei UI", S(12), FontStyle.Bold, GraphicsUnit.Pixel))
            {
                Rectangle r1 = new Rectangle(padX + dotD + S(8), curY, Width - padX * 2 - dotD - S(8), S(18));
                TextRenderer.DrawText(g, _snap.StatusLine ?? "Dot 空闲", fBold, r1, Color.FromArgb(240, 246, 252),
                    TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
            }

            curY += S(23);
            using (Font fReg = new Font("Microsoft YaHei UI", S(11), FontStyle.Regular, GraphicsUnit.Pixel))
            using (Font fSmall = new Font("Microsoft YaHei UI", S(10), FontStyle.Regular, GraphicsUnit.Pixel))
            {
                string stats = string.Format("待发队列：{0} 条   ·   今日完成：{1} 次", _snap.QueueCount, _snap.PushedToday);
                Rectangle r2 = new Rectangle(padX, curY, Width - padX * 2, S(18));
                TextRenderer.DrawText(g, stats, fReg, r2, Color.FromArgb(147, 197, 253),
                    TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);

                curY += S(20);
                string nextLine = "下一条：" + (string.IsNullOrEmpty(_snap.NextTitle) ? "(无)" : _snap.NextTitle);
                Rectangle r3 = new Rectangle(padX, curY, Width - padX * 2, S(18));
                TextRenderer.DrawText(g, nextLine, fReg, r3, Color.FromArgb(208, 218, 232),
                    TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);

                curY += S(20);
                string latest = !string.IsNullOrEmpty(_snap.LastCommit)
                    ? ("最新回执：" + _snap.LastCommit)
                    : (string.IsNullOrEmpty(_snap.LastReplySnippet) ? "最新回执：暂无" : ("最新回复：" + _snap.LastReplySnippet));
                Rectangle r4 = new Rectangle(padX, curY, Width - padX * 2, S(18));
                TextRenderer.DrawText(g, latest, fReg, r4,
                    !string.IsNullOrEmpty(_snap.LastCommit) ? Color.FromArgb(110, 231, 183) : Color.FromArgb(148, 163, 184),
                    TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);

                curY += S(22);
                Rectangle r5 = new Rectangle(padX, curY, Width - padX * 2, S(16));
                TextRenderer.DrawText(g, "左键展开/收起 · 中键暂停 · 拖文字入队 · 右键菜单", fSmall, r5, Color.FromArgb(106, 122, 144),
                    TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
            }
        }

        internal static Color GetModeColor(OrbVisualMode mode)
        {
            switch (mode)
            {
                case OrbVisualMode.Busy: return Color.FromArgb(72, 168, 255);
                case OrbVisualMode.Countdown: return Color.FromArgb(46, 213, 155);
                case OrbVisualMode.Paused: return Color.FromArgb(245, 166, 35);
                case OrbVisualMode.Attention: return Color.FromArgb(244, 72, 84);
                default: return Color.FromArgb(22, 196, 148);
            }
        }
    }

    internal sealed class DotOrbForm : Form
    {
        private const int BaseOrbSize = 48;
        private const int BasePillWidth = 16;
        private const int BasePillHeight = 64;
        private const int BaseNotchWidth = 344;
        private const int BaseNotchHeight = 40; // includes soft bottom glow bleed
        // Optional local status feed. Its producer owns the labels and counters.
        internal sealed class ExtraLine
        {
            public string Title { get; set; }
            public string Primary { get; set; }
            public string Secondary { get; set; }
            public string[] Details { get; set; }
            public bool Busy { get; set; }
        }
        private ExtraLine _extraLine;
        private bool _extraOpen;
        private DateTime _extraPoll, _extraWrite;
        private int ExtraCount
        {
            get { return _extraOpen && _extraLine != null && _extraLine.Details != null ? Math.Min(14, _extraLine.Details.Length) : 0; }
        }
        private int NotchHeight()
        {
            return BaseNotchHeight + (_extraLine == null ? 0 : 28 + 22 * ExtraCount + (ExtraCount>0?30:0));
        }
        private void RefreshExtraLine()
        {
            if (!UseNotchStyle) return;
            DateTime now = DateTime.UtcNow;
            if ((now - _extraPoll).TotalMilliseconds < 750) return;
            _extraPoll = now;
            try
            {
                FileInfo file = new FileInfo(Path.Combine(AppConfig.DataDir, "auxiliary.json"));
                if (!file.Exists || (now - file.LastWriteTimeUtc).TotalSeconds > 30 || file.Length > 16384)
                {
                    _extraLine = null;
                    _extraOpen = false;
                    _extraWrite = DateTime.MinValue;
                }
                else if (file.LastWriteTimeUtc != _extraWrite)
                {
                    var ser = new System.Web.Script.Serialization.JavaScriptSerializer();
                    ExtraLine row = ser.Deserialize<ExtraLine>(File.ReadAllText(file.FullName, Encoding.UTF8));
                    if (row != null && !String.IsNullOrWhiteSpace(row.Title))
                    {
                        _extraLine = row;
                        _extraWrite = file.LastWriteTimeUtc;
                    }
                }
                ResizeNotch();
            }
            catch (Exception) { /* Leave the last intact frame during a file swap. */ }
        }
        private void ResizeNotch()
        {
            int next = ScaleSize(NotchHeight());
            if (_notchH != next) { _notchH = next; Height = next; }
        }

        private readonly AppConfig _config;
        private readonly ContextMenuStrip _menu;
        private readonly Timer _snapTimer;
        private readonly Timer _hoverCardTimer;
        private readonly Timer _leaveTimer;
        private readonly Timer _pulseTimer;
        private readonly Timer _flashTimer;
        private readonly OrbHoverCardForm _hoverCard;

        private OrbStatusSnapshot _status = new OrbStatusSnapshot();
        private string _flashText = "";
        private Color _flashColor = Color.FromArgb(52, 211, 153);

        private bool _mouseDown;
        private bool _dragging;
        private bool _hovered;
        private bool _unreadAlert;
        private double _pulseAngle;
        private Point _dragStartCursor;
        private Point _dragStartForm;
        private int _snapTargetX;
        private int _snapTargetY;
        private int _orbSize;
        private int _pillW;
        private int _pillH;
        private int _notchW;
        private int _notchH;
        private float _dpiScale = 1.0f;

        public event EventHandler OrbClicked;
        public event Action OpenSettings,OpenTasks;
        public event EventHandler OrbHoverExpand;
        public event EventHandler OrbDragExpand;
        public event EventHandler OrbMiddleClicked;
        public event Action<string> OrbDroppedText;

        public DotOrbForm(AppConfig config, ContextMenuStrip menu)
        {
            _config = config;
            _menu = menu;

            FormBorderStyle = FormBorderStyle.None;
            ShowInTaskbar = false;
            TopMost = true;
            StartPosition = FormStartPosition.Manual;
            AllowDrop = true;

            _dpiScale = DetectDpiScale();
            _orbSize = ScaleSize(BaseOrbSize);
            _pillW = ScaleSize(BasePillWidth);
            _pillH = ScaleSize(BasePillHeight);
            _notchW = ScaleSize(BaseNotchWidth);
            _notchH = ScaleSize(BaseNotchHeight);
            ApplyStyleDimensions();

            _hoverCard = new OrbHoverCardForm(_dpiScale);

            _snapTimer = new Timer();
            _snapTimer.Interval = 15;
            _snapTimer.Tick += OnSnapTimerTick;

            _hoverCardTimer = new Timer();
            _hoverCardTimer.Interval = 280;
            _hoverCardTimer.Tick += OnHoverCardTimerTick;

            _leaveTimer = new Timer();
            _leaveTimer.Interval = 220;
            _leaveTimer.Tick += OnLeaveTimerTick;

            _pulseTimer = new Timer();
            _pulseTimer.Interval = 42;
            _pulseTimer.Tick += OnPulseTimerTick;

            _flashTimer = new Timer();
            _flashTimer.Interval = 2400;
            _flashTimer.Tick += OnFlashTimerTick;

            MouseEnter += OnOrbMouseEnter;
            MouseLeave += OnOrbMouseLeave;
            MouseDown += OnOrbMouseDown;
            MouseMove += OnOrbMouseMove;
            MouseUp += OnOrbMouseUp;
            DragEnter += OnOrbDragEnter;
            DragDrop += OnOrbDragDrop;
            VisibleChanged += OnOrbVisibleChanged;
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
                    RefreshForDpi(NativeMethods.GetDpiScaleForWindow(Handle));
                    PositionInitialOrRestore();
                    RedrawLayeredOrb();
                }));
            }
            catch { }
        }

        private void RefreshForDpi(float newScale)
        {
            float clamped = Math.Max(1.0f, Math.Min(3.0f, newScale));
            _dpiScale = clamped;
            _orbSize = Math.Max(24, ScaleSize(BaseOrbSize));
            _pillW = Math.Max(10, ScaleSize(BasePillWidth));
            _pillH = Math.Max(36, ScaleSize(BasePillHeight));
            Screen scr = Screen.FromPoint(new Point(Left + Math.Max(1, Width) / 2, Top + Math.Max(1, Height) / 2));
            Rectangle wa = scr.WorkingArea;
            _notchW = Math.Min(ScaleSize(BaseNotchWidth), Math.Max(ScaleSize(220), wa.Width - ScaleSize(24)));
            _notchH = Math.Max(26, ScaleSize(NotchHeight()));
            ApplyStyleDimensions();
            if (_hoverCard != null) _hoverCard.UpdateDpiScale(_dpiScale);
        }

        protected override void WndProc(ref Message m)
        {
            if (m.Msg == NativeMethods.WM_DPICHANGED)
            {
                try
                {
                    int newDpi = (int)(m.WParam.ToInt64() & 0xFFFF);
                    if (newDpi >= 96 && newDpi <= 480)
                    {
                        RefreshForDpi(newDpi / 96f);
                        PositionInitialOrRestore();
                        RedrawLayeredOrb();
                    }
                }
                catch { }
                return;
            }
            base.WndProc(ref m);
        }

        private bool UseNotchStyle
        {
            get { return string.Equals(_config.OrbStyle, "notch", StringComparison.OrdinalIgnoreCase); }
        }

        private bool UsePillStyle
        {
            get { return string.Equals(_config.OrbStyle, "pill", StringComparison.OrdinalIgnoreCase); }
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

        private int ScaleSize(int px)
        {
            return Math.Max(1, (int)Math.Round(px * _dpiScale));
        }

        private void ApplyStyleDimensions()
        {
            if (UseNotchStyle)
            {
                Screen scr = Screen.FromPoint(new Point(Left + Math.Max(1, Width) / 2, Top + Math.Max(1, Height) / 2));
                Rectangle wa = scr.WorkingArea;
                _notchW = Math.Min(ScaleSize(BaseNotchWidth), Math.Max(ScaleSize(220), wa.Width - ScaleSize(24)));
                Size = new Size(_notchW, _notchH);
            }
            else if (UsePillStyle)
            {
                Size = new Size(_pillW, _pillH);
            }
            else
            {
                Size = new Size(_orbSize, _orbSize);
            }
        }

        protected override bool ShowWithoutActivation
        {
            get { return true; }
        }

        protected override CreateParams CreateParams
        {
            get
            {
                CreateParams cp = base.CreateParams;
                cp.ExStyle |= NativeMethods.WS_EX_LAYERED
                            | NativeMethods.WS_EX_TOOLWINDOW
                            | NativeMethods.WS_EX_TOPMOST;
                return cp;
            }
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            SyncPulseTimer();
            RedrawLayeredOrb();
        }

        private void OnOrbVisibleChanged(object sender, EventArgs e)
        {
            if (!Visible)
            {
                _hoverCardTimer.Stop();
                _leaveTimer.Stop();
                _pulseTimer.Stop();
                if (_hoverCard != null && _hoverCard.Visible)
                {
                    _hoverCard.Hide();
                }
            }
            else
            {
                SyncPulseTimer();
                RedrawLayeredOrb();
            }
        }

        public void UpdateStatus(OrbStatusSnapshot snap)
        {
            _status = snap ?? new OrbStatusSnapshot();
            RefreshExtraLine();
            if (_hoverCard != null)
            {
                _hoverCard.UpdateSnapshot(_status);
            }
            SyncPulseTimer();
            if (Visible && IsHandleCreated)
            {
                RedrawLayeredOrb();
            }
        }

        public void FlashBadge(string text, Color color)
        {
            _flashText = text ?? "";
            _flashColor = color;
            _flashTimer.Stop();
            _flashTimer.Start();
            if (Visible && IsHandleCreated)
            {
                RedrawLayeredOrb();
            }
        }

        private void OnFlashTimerTick(object sender, EventArgs e)
        {
            _flashTimer.Stop();
            _flashText = "";
            if (Visible && IsHandleCreated)
            {
                RedrawLayeredOrb();
            }
        }

        private void SyncPulseTimer()
        {
            bool needAnim = Visible && (UseNotchStyle
                || _unreadAlert
                || _status.Mode == OrbVisualMode.Busy
                || _status.Mode == OrbVisualMode.Attention);
            if (needAnim)
            {
                int targetInterval = (_hovered || _unreadAlert
                    || _status.Mode == OrbVisualMode.Busy
                    || _status.Mode == OrbVisualMode.Attention)
                    ? 45
                    : (_status.Mode == OrbVisualMode.Countdown ? 110 : 180);
                if (_pulseTimer.Interval != targetInterval) _pulseTimer.Interval = targetInterval;
                if (!_pulseTimer.Enabled) _pulseTimer.Start();
            }
            else
            {
                if (_pulseTimer.Enabled) _pulseTimer.Stop();
            }
        }

        public void ApplySmartPeekSetting()
        {
            if (!Visible || UseNotchStyle) return;
            StartEdgeSnap();
        }

        private int GetDockedTargetX(Rectangle wa, bool onLeft, bool peeked)
        {
            if (UseNotchStyle)
            {
                return wa.Left + (wa.Width - Width) / 2;
            }
            if (UsePillStyle)
            {
                return onLeft ? wa.Left : (wa.Right - Width);
            }
            if (peeked && _config.OrbSmartPeek)
            {
                int hidePx = (int)Math.Round(Width * 0.20);
                return onLeft ? (wa.Left - hidePx) : (wa.Right - Width + hidePx);
            }
            int margin = 6;
            return onLeft ? (wa.Left + margin) : (wa.Right - Width - margin);
        }

        public void ApplyStyleAndSnap()
        {
            Screen scr = Screen.FromPoint(new Point(Left + Width / 2, Top + Height / 2));
            Rectangle wa = scr.WorkingArea;
            bool wasLeft = IsOnLeftHalf();
            int centerY = Top + Height / 2;

            ApplyStyleDimensions();

            if (UseNotchStyle)
            {
                int nx = wa.Left + (wa.Width - Width) / 2;
                int ny = wa.Top;
                Location = new Point(nx, ny);
            }
            else
            {
                int newX = GetDockedTargetX(wa, wasLeft, !_hovered);
                int newY = Math.Max(wa.Top + 10, Math.Min(centerY - Height / 2, wa.Bottom - Height - 10));
                Location = new Point(newX, newY);
            }
            _config.DotX = Location.X;
            _config.DotY = Location.Y;
            _config.Save();
            SyncPulseTimer();
            RedrawLayeredOrb();
        }

        public void PositionInitialOrRestore()
        {
            ApplyStyleDimensions();

            if (UseNotchStyle)
            {
                int savedX = _config.DotX;
                int savedY = _config.DotY;
                Screen targetScr = Screen.PrimaryScreen;
                if (IsPointOnAnyScreen(new Point(savedX + Width / 2, savedY + Height / 2)))
                {
                    targetScr = Screen.FromPoint(new Point(savedX + Width / 2, savedY + Height / 2));
                }
                Rectangle twa = targetScr.WorkingArea;
                int nx = IsPointOnAnyScreen(new Point(savedX + Width / 2, savedY + Height / 2))
                    ? Math.Max(twa.Left + 8, Math.Min(savedX, twa.Right - Width - 8))
                    : (twa.Left + (twa.Width - Width) / 2);
                int ny = twa.Top;
                Location = new Point(nx, ny);
                _config.DotX = Location.X;
                _config.DotY = Location.Y;
                return;
            }

            Rectangle wa = Screen.PrimaryScreen.WorkingArea;
            int x = _config.DotX;
            int y = _config.DotY;

            if ((x == -1 && y == -1) || !IsPointOnAnyScreen(new Point(x + Width / 2, y + Height / 2)))
            {
                x = GetDockedTargetX(wa, false, true);
                y = wa.Top + (wa.Height - Height) / 2;
            }

            Location = ClampToScreen(new Point(x, y));
            if (UsePillStyle || _config.OrbSmartPeek)
            {
                SnapFlushToNearestEdge();
            }
            _config.DotX = Location.X;
            _config.DotY = Location.Y;
        }

        private void SnapFlushToNearestEdge()
        {
            Screen scr = Screen.FromPoint(new Point(Left + Width / 2, Top + Height / 2));
            Rectangle wa = scr.WorkingArea;
            if (UseNotchStyle)
            {
                Location = new Point(wa.Left + (wa.Width - Width) / 2, wa.Top);
                return;
            }
            int x = GetDockedTargetX(wa, IsOnLeftHalf(), !_hovered);
            int y = Math.Max(wa.Top + 8, Math.Min(Top, wa.Bottom - Height - 8));
            Location = new Point(x, y);
        }

        public void SnapToEdgeOf(Rectangle windowBounds)
        {
            ApplyStyleDimensions();
            Screen scr = Screen.FromRectangle(windowBounds);
            Rectangle wa = scr.WorkingArea;

            if (UseNotchStyle)
            {
                Location = new Point(wa.Left + (wa.Width - Width) / 2, wa.Top);
                _config.DotX = Location.X;
                _config.DotY = Location.Y;
                _config.Save();
                RedrawLayeredOrb();
                return;
            }

            int centerX = windowBounds.Left + windowBounds.Width / 2;
            bool onLeft = centerX < wa.Left + wa.Width / 2;

            int targetX = GetDockedTargetX(wa, onLeft, true);
            int targetY = windowBounds.Top + Math.Min(windowBounds.Height / 3, 180);
            targetY = Math.Max(wa.Top + 12, Math.Min(targetY, wa.Bottom - Height - 12));

            Location = new Point(targetX, targetY);
            _config.DotX = Location.X;
            _config.DotY = Location.Y;
            _config.Save();
            RedrawLayeredOrb();
        }

        public bool IsOnLeftHalf()
        {
            Screen scr = Screen.FromPoint(new Point(Left + Width / 2, Top + Height / 2));
            Rectangle wa = scr.WorkingArea;
            return (Left + Width / 2) < (wa.Left + wa.Width / 2);
        }

        public void SetUnreadAlert(bool active)
        {
            if (!_config.UnreadPulse) active = false;
            if (_unreadAlert == active) return;

            _unreadAlert = active;
            _pulseAngle = 0.0;
            SyncPulseTimer();
            RedrawLayeredOrb();
        }

        private void OnPulseTimerTick(object sender, EventArgs e)
        {
            if (!Visible)
            {
                _pulseTimer.Stop();
                return;
            }
            double step = (_status.Mode == OrbVisualMode.Busy || _status.Mode == OrbVisualMode.Attention) ? 0.14 : 0.055;
            _pulseAngle += step;
            if (_pulseAngle > Math.PI * 2.0)
            {
                _pulseAngle -= Math.PI * 2.0;
            }
            RedrawLayeredOrb();
        }

        public void CancelHoverExpand()
        {
            _hoverCardTimer.Stop();
            _leaveTimer.Stop();
            _hovered = false;
            if (_hoverCard != null && _hoverCard.Visible)
            {
                _hoverCard.Hide();
            }
            RedrawLayeredOrb();
        }

        public void RefreshVisual()
        {
            if (IsHandleCreated)
            {
                RedrawLayeredOrb();
            }
        }

        public void EnsureTopMost()
        {
            if (!IsHandleCreated) return;
            NativeMethods.SetWindowPos(
                Handle,
                NativeMethods.HWND_TOPMOST,
                0, 0, 0, 0,
                NativeMethods.SWP_NOMOVE | NativeMethods.SWP_NOSIZE | NativeMethods.SWP_NOACTIVATE);
        }

        private void RedrawLayeredOrb()
        {
            if (!IsHandleCreated) return;

            double pulse = 0.5 + 0.5 * Math.Sin(_pulseAngle);

            Bitmap bmp;
            if (UseNotchStyle)
            {
                int w = _notchW > 0 ? _notchW : BaseNotchWidth;
                int h = _notchH > 0 ? _notchH : BaseNotchHeight;
                bmp = RenderDynamicNotchBitmap(w, h, pulse);
            }
            else if (UsePillStyle)
            {
                int w = _pillW > 0 ? _pillW : BasePillWidth;
                int h = _pillH > 0 ? _pillH : BasePillHeight;
                bmp = RenderStatusPillBitmap(w, h, IsOnLeftHalf(), (_unreadAlert || _status.Mode == OrbVisualMode.Attention) ? pulse : 0.0);
            }
            else
            {
                int sz = _orbSize > 0 ? _orbSize : BaseOrbSize;
                bmp = RenderStatusOrbBitmap(sz, (_unreadAlert || _status.Mode == OrbVisualMode.Attention) ? pulse : 0.0);
            }

            using (bmp)
            {
                IntPtr screenDc = NativeMethods.GetDC(IntPtr.Zero);
                IntPtr memDc = NativeMethods.CreateCompatibleDC(screenDc);
                IntPtr hBitmap = IntPtr.Zero;
                IntPtr oldBitmap = IntPtr.Zero;

                try
                {
                    hBitmap = bmp.GetHbitmap(Color.FromArgb(0));
                    oldBitmap = NativeMethods.SelectObject(memDc, hBitmap);

                    NativeMethods.SIZE size = new NativeMethods.SIZE(bmp.Width, bmp.Height);
                    NativeMethods.POINT pointSource = new NativeMethods.POINT(0, 0);
                    NativeMethods.POINT topPos = new NativeMethods.POINT(Left, Top);
                    NativeMethods.BLENDFUNCTION blend = new NativeMethods.BLENDFUNCTION();
                    blend.BlendOp = NativeMethods.AC_SRC_OVER;
                    blend.BlendFlags = 0;

                    byte baseAlpha;
                    if (UseNotchStyle)
                    {
                        baseAlpha = _hovered ? (byte)252 : (byte)242;
                    }
                    else
                    {
                        baseAlpha = _hovered
                            ? (byte)242
                            : ((_unreadAlert || _status.Mode == OrbVisualMode.Attention || !string.IsNullOrEmpty(_flashText))
                                ? (byte)(185 + (int)(pulse * 55))
                                : (byte)(UsePillStyle ? 165 : 155));
                    }
                    blend.SourceConstantAlpha = baseAlpha;
                    blend.AlphaFormat = NativeMethods.AC_SRC_ALPHA;

                    NativeMethods.UpdateLayeredWindow(
                        Handle, screenDc, ref topPos, ref size,
                        memDc, ref pointSource, 0, ref blend, NativeMethods.ULW_ALPHA);
                }
                finally
                {
                    NativeMethods.ReleaseDC(IntPtr.Zero, screenDc);
                    if (hBitmap != IntPtr.Zero)
                    {
                        NativeMethods.SelectObject(memDc, oldBitmap);
                        NativeMethods.DeleteObject(hBitmap);
                    }
                    NativeMethods.DeleteDC(memDc);
                }
            }
        }

        private static void GetModePalette(OrbVisualMode mode, out Color c1, out Color c2, out Color c3)
        {
            switch (mode)
            {
                case OrbVisualMode.Busy:
                    // Electric cyan -> sky blue -> aurora violet
                    c1 = Color.FromArgb(56, 189, 248);
                    c2 = Color.FromArgb(96, 165, 250);
                    c3 = Color.FromArgb(167, 139, 250);
                    break;
                case OrbVisualMode.Countdown:
                    // Emerald -> mint -> bright teal
                    c1 = Color.FromArgb(16, 185, 129);
                    c2 = Color.FromArgb(52, 211, 153);
                    c3 = Color.FromArgb(45, 212, 191);
                    break;
                case OrbVisualMode.Paused:
                    // Warm amber -> gold -> soft orange
                    c1 = Color.FromArgb(217, 119, 6);
                    c2 = Color.FromArgb(245, 158, 11);
                    c3 = Color.FromArgb(251, 191, 36);
                    break;
                case OrbVisualMode.Attention:
                    // Crimson -> coral rose -> bright red
                    c1 = Color.FromArgb(220, 38, 38);
                    c2 = Color.FromArgb(244, 63, 94);
                    c3 = Color.FromArgb(251, 113, 133);
                    break;
                default:
                    // Calm deep teal -> soft emerald
                    c1 = Color.FromArgb(13, 148, 136);
                    c2 = Color.FromArgb(20, 184, 166);
                    c3 = Color.FromArgb(52, 211, 153);
                    break;
            }
        }

        private static void GetModeBodyFlowColors(OrbVisualMode mode, out Color b1, out Color b2, out Color b3)
        {
            switch (mode)
            {
                case OrbVisualMode.Busy:
                    // Deep midnight navy -> luminous sapphire -> aurora indigo
                    b1 = Color.FromArgb(242, 13, 24, 46);
                    b2 = Color.FromArgb(242, 22, 48, 92);
                    b3 = Color.FromArgb(242, 42, 28, 86);
                    break;
                case OrbVisualMode.Countdown:
                    // Deep pine -> emerald glass -> ocean teal
                    b1 = Color.FromArgb(242, 11, 30, 28);
                    b2 = Color.FromArgb(242, 16, 62, 52);
                    b3 = Color.FromArgb(242, 15, 52, 68);
                    break;
                case OrbVisualMode.Paused:
                    // Deep bronze -> warm amber glass -> soft gold-brown
                    b1 = Color.FromArgb(242, 32, 22, 11);
                    b2 = Color.FromArgb(242, 64, 40, 14);
                    b3 = Color.FromArgb(242, 48, 30, 12);
                    break;
                case OrbVisualMode.Attention:
                    // Deep wine -> velvet crimson -> rose dark
                    b1 = Color.FromArgb(242, 40, 13, 20);
                    b2 = Color.FromArgb(242, 78, 20, 34);
                    b3 = Color.FromArgb(242, 54, 15, 28);
                    break;
                default:
                    // Tranquil obsidian -> deep teal-slate
                    b1 = Color.FromArgb(242, 12, 17, 25);
                    b2 = Color.FromArgb(242, 17, 32, 40);
                    b3 = Color.FromArgb(242, 14, 24, 34);
                    break;
            }
        }

        private Bitmap RenderDynamicNotchBitmap(int width, int height, double pulse)
        {
            Bitmap bmp = new Bitmap(width, height, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
            using (Graphics g = Graphics.FromImage(bmp))
            {
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
                g.Clear(Color.Transparent);

                Color c1, c2, c3;
                GetModePalette(_status.Mode, out c1, out c2, out c3);
                Color b1, b2, b3;
                GetModeBodyFlowColors(_status.Mode, out b1, out b2, out b3);
                Color accent = c2;

                float padX = ScaleSize(8);
                float bodyH = height - ScaleSize(8); // leave 8px at bottom for soft ambient glow
                float r = ScaleSize(14);
                RectangleF bodyRect = new RectangleF(padX, 0f, width - padX * 2f, bodyH);
                float flowFrac = (float)(_pulseAngle / (Math.PI * 2.0));

                // 1. Soft colored ambient outer halo underneath the notch
                for (int layer = 3; layer >= 1; layer--)
                {
                    float expand = layer * ScaleSize(2);
                    RectangleF glowRect = new RectangleF(
                        bodyRect.X - expand * 0.45f,
                        bodyRect.Y,
                        bodyRect.Width + expand * 0.9f,
                        bodyRect.Height + expand * 0.85f);
                    int gAlpha = (int)((_hovered ? 24 : 15) + pulse * 12) / layer;
                    Color gc = layer == 1 ? c2 : c1;
                    using (GraphicsPath ggp = CreateNotchPath(glowRect, r + expand * 0.35f))
                    using (SolidBrush gb = new SolidBrush(Color.FromArgb(Math.Min(50, gAlpha), gc.R, gc.G, gc.B)))
                    {
                        g.FillPath(gb, ggp);
                    }
                }

                // 2. Unified full-body liquid flowing glass background (NO separate bottom bar!)
                using (GraphicsPath notchPath = CreateNotchPath(bodyRect, r))
                {
                    float spanW = bodyRect.Width * 2.0f;
                    float shiftX = -bodyRect.Width + flowFrac * bodyRect.Width;
                    RectangleF flowRect = new RectangleF(bodyRect.X + shiftX, bodyRect.Y, spanW, bodyRect.Height);

                    using (LinearGradientBrush bgFlow = new LinearGradientBrush(flowRect, b1, b1, 12f))
                    {
                        ColorBlend bcb = new ColorBlend(5);
                        bcb.Colors = new Color[] { b1, b2, b3, b2, b1 };
                        bcb.Positions = new float[] { 0f, 0.25f, 0.50f, 0.75f, 1f };
                        bgFlow.InterpolationColors = bcb;
                        g.FillPath(bgFlow, notchPath);
                    }

                    g.SetClip(notchPath);

                    // For Countdown: subtle full-height liquid glass progress wash across the body
                    if (_status.Mode == OrbVisualMode.Countdown && _status.Progress > 0.01)
                    {
                        float fillW = (float)Math.Max(12.0, Math.Min(bodyRect.Width, bodyRect.Width * _status.Progress));
                        RectangleF washRect = new RectangleF(bodyRect.X, bodyRect.Y, fillW, bodyRect.Height);
                        using (LinearGradientBrush wash = new LinearGradientBrush(
                            washRect,
                            Color.FromArgb(24, c1.R, c1.G, c1.B),
                            Color.FromArgb(52, c3.R, c3.G, c3.B),
                            0f))
                        {
                            g.FillRectangle(wash, washRect);
                        }
                    }

                    // Subtle diagonal liquid glass sheen gliding smoothly across the whole body
                    float sheenW = bodyRect.Width * 0.42f;
                    float sheenX = bodyRect.X - sheenW + flowFrac * (bodyRect.Width + sheenW * 1.4f);
                    RectangleF sheenRect = new RectangleF(sheenX, bodyRect.Y, sheenW, bodyRect.Height);
                    int sheenA = _status.Mode == OrbVisualMode.Idle ? 14 : (_hovered ? 32 : 24);
                    using (LinearGradientBrush sheenFlow = new LinearGradientBrush(sheenRect, Color.Transparent, Color.Transparent, 15f))
                    {
                        ColorBlend scb = new ColorBlend(3);
                        scb.Colors = new Color[]
                        {
                            Color.FromArgb(0, c2.R, c2.G, c2.B),
                            Color.FromArgb(sheenA, 255, 255, 255),
                            Color.FromArgb(0, c3.R, c3.G, c3.B)
                        };
                        scb.Positions = new float[] { 0f, 0.5f, 1f };
                        sheenFlow.InterpolationColors = scb;
                        g.FillRectangle(sheenFlow, sheenRect);
                    }

                    // Soft top glass specular highlight
                    using (LinearGradientBrush topSheen = new LinearGradientBrush(
                        new RectangleF(bodyRect.X, 0, bodyRect.Width, bodyH * 0.36f),
                        Color.FromArgb(_hovered ? 22 : 13, 255, 255, 255),
                        Color.FromArgb(0, 255, 255, 255),
                        90f))
                    {
                        g.FillRectangle(topSheen, bodyRect.X, 0, bodyRect.Width, bodyH * 0.36f);
                    }

                    g.ResetClip();

                    // Unified flowing luminous hairline rim border
                    int rimPeak = _hovered ? 190 : (_status.Mode == OrbVisualMode.Idle ? 95 : 155);
                    int rimDim = _hovered ? 65 : 34;
                    using (LinearGradientBrush rimBrush = new LinearGradientBrush(flowRect, c1, c1, 0f))
                    {
                        ColorBlend rcb = new ColorBlend(5);
                        rcb.Colors = new Color[]
                        {
                            Color.FromArgb(rimDim, c1.R, c1.G, c1.B),
                            Color.FromArgb(rimPeak, c2.R, c2.G, c2.B),
                            Color.FromArgb(rimPeak, c3.R, c3.G, c3.B),
                            Color.FromArgb(rimPeak, c2.R, c2.G, c2.B),
                            Color.FromArgb(rimDim, c1.R, c1.G, c1.B)
                        };
                        rcb.Positions = new float[] { 0f, 0.25f, 0.50f, 0.75f, 1f };
                        rimBrush.InterpolationColors = rcb;
                        using (Pen rimPen = new Pen(rimBrush, 1.15f))
                        {
                            g.DrawPath(rimPen, notchPath);
                        }
                    }
                }

                // 3. Content Layout inside the notch
                int count = _extraLine == null ? 1 : 2;
                for (int rowIndex = 0; rowIndex < count; rowIndex++)
                {
                bool second = rowIndex == 1;
                float cy = count == 1 ? (bodyH - ScaleSize(2)) / 2f : ScaleSize(15 + rowIndex * 28);
                if (second)
                {
                    using (Pen sep = new Pen(Color.FromArgb(33, 205, 230, 250)))
                        g.DrawLine(sep, bodyRect.Left + ScaleSize(13), ScaleSize(29), bodyRect.Right - ScaleSize(13), ScaleSize(29));
                }
                float leftX = bodyRect.X + ScaleSize(14);

                // 3a. Left animated orbital status indicator
                float orbD = ScaleSize(14);
                RectangleF indRect = new RectangleF(leftX, cy - orbD / 2f, orbD, orbD);
                using (SolidBrush halo = new SolidBrush(Color.FromArgb((int)(45 + pulse * 55), accent.R, accent.G, accent.B)))
                {
                    g.FillEllipse(halo, indRect.X - 3f, indRect.Y - 3f, indRect.Width + 6f, indRect.Height + 6f);
                }
                if (second ? _extraLine.Busy : _status.Mode == OrbVisualMode.Busy)
                {
                    float startDeg = (float)(_pulseAngle * 180.0 / Math.PI) % 360f;
                    using (Pen pTrack = new Pen(Color.FromArgb(55, accent.R, accent.G, accent.B), 1.8f))
                    using (Pen pArc = new Pen(accent, 2.0f))
                    {
                        pArc.StartCap = LineCap.Round;
                        pArc.EndCap = LineCap.Round;
                        g.DrawEllipse(pTrack, indRect);
                        g.DrawArc(pArc, indRect, startDeg, 130f);
                    }
                }
                else
                {
                    using (Pen pRing = new Pen(Color.FromArgb((int)(110 + pulse * 100), accent.R, accent.G, accent.B), 1.5f))
                    {
                        g.DrawEllipse(pRing, indRect);
                    }
                }
                float coreD = orbD * 0.44f;
                using (SolidBrush cb = new SolidBrush(accent))
                {
                    g.FillEllipse(cb, indRect.X + (orbD - coreD) / 2f, indRect.Y + (orbD - coreD) / 2f, coreD, coreD);
                }

                // 3b. Right side pills: Queue count + Today pushed / Flash
                float rightEdge = bodyRect.Right - ScaleSize(12);
                string rightPillText;
                Color pillFill;
                Color pillTextColor;
                if (second)
                {
                    rightPillText = _extraLine.Primary ?? "";
                    pillFill = Color.FromArgb(46, accent.R, accent.G, accent.B);
                    pillTextColor = Color.FromArgb(232, 242, 252);
                }
                else if (!string.IsNullOrEmpty(_flashText))
                {
                    rightPillText = _flashText == "✓" ? "✓ 已完工" : (_flashText == "+1" ? "+1 已入队" : _flashText);
                    pillFill = Color.FromArgb(85, _flashColor.R, _flashColor.G, _flashColor.B);
                    pillTextColor = Color.FromArgb(240, 255, 248);
                }
                else
                {
                    rightPillText = _status.QueueCount > 0 ? (_status.QueueCount + " 待发") : "队列空";
                    pillFill = Color.FromArgb(46, accent.R, accent.G, accent.B);
                    pillTextColor = Color.FromArgb(232, 242, 252);
                }

                float rightSectionLeft = rightEdge;
                using (Font pillFont = new Font("Microsoft YaHei UI", ScaleSize(11), FontStyle.Bold, GraphicsUnit.Pixel))
                {
                    SizeF ps = g.MeasureString(rightPillText, pillFont);
                    float pw = ps.Width + ScaleSize(12);
                    float ph = ScaleSize(19);
                    float px = rightEdge - pw;
                    float py = cy - ph / 2f;
                    RectangleF pr = new RectangleF(px, py, pw, ph);
                    using (GraphicsPath pgp = CreateRoundedRect(pr, ph / 2f))
                    using (SolidBrush pbg = new SolidBrush(pillFill))
                    using (Pen pbd = new Pen(Color.FromArgb(90, accent.R, accent.G, accent.B), 0.9f))
                    {
                        g.FillPath(pbg, pgp);
                        g.DrawPath(pbd, pgp);
                    }
                    using (SolidBrush ptb = new SolidBrush(pillTextColor))
                    using (StringFormat sf = new StringFormat())
                    {
                        sf.Alignment = StringAlignment.Center;
                        sf.LineAlignment = StringAlignment.Center;
                        g.DrawString(rightPillText, pillFont, ptb, pr, sf);
                    }
                    rightSectionLeft = px - ScaleSize(6);

                    // Compact today-pushed badge if > 0
                    if (second ? !string.IsNullOrEmpty(_extraLine.Secondary) : (_status.PushedToday > 0 && string.IsNullOrEmpty(_flashText)))
                    {
                        string pToday = second ? _extraLine.Secondary : "✓" + _status.PushedToday;
                        SizeF ts2 = g.MeasureString(pToday, pillFont);
                        float pw2 = ts2.Width + ScaleSize(8);
                        float px2 = rightSectionLeft - pw2;
                        RectangleF pr2 = new RectangleF(px2, py, pw2, ph);
                        using (GraphicsPath pgp2 = CreateRoundedRect(pr2, ph / 2f))
                        using (SolidBrush pbg2 = new SolidBrush(Color.FromArgb(36, 52, 211, 153)))
                        {
                            g.FillPath(pbg2, pgp2);
                        }
                        using (SolidBrush ptb2 = new SolidBrush(Color.FromArgb(110, 231, 183)))
                        using (StringFormat sf2 = new StringFormat())
                        {
                            sf2.Alignment = StringAlignment.Center;
                            sf2.LineAlignment = StringAlignment.Center;
                            g.DrawString(pToday, pillFont, ptb2, pr2, sf2);
                        }
                        rightSectionLeft = px2 - ScaleSize(6);
                    }
                }

                // Subtle vertical hairline divider
                using (Pen divPen = new Pen(Color.FromArgb(32, 255, 255, 255), 1f))
                {
                    g.DrawLine(divPen, rightSectionLeft, cy - ScaleSize(7), rightSectionLeft, cy + ScaleSize(7));
                }

                // 3c. Center status text (rich live info)
                float textX = indRect.Right + ScaleSize(9);
                float textW = Math.Max(ScaleSize(40), rightSectionLeft - ScaleSize(8) - textX);
                RectangleF statusRect = new RectangleF(textX, cy - ScaleSize(10), textW, ScaleSize(20));
                string displayStatus = second ? _extraLine.Title : (_status.StatusLine ?? "Dot 空闲");
                using (Font stFont = new Font("Microsoft YaHei UI", ScaleSize(12), FontStyle.Regular, GraphicsUnit.Pixel))
                using (SolidBrush stBrush = new SolidBrush(Color.FromArgb(236, 242, 250)))
                using (StringFormat sf = new StringFormat())
                {
                    sf.Alignment = StringAlignment.Near;
                    sf.LineAlignment = StringAlignment.Center;
                    sf.Trimming = StringTrimming.EllipsisCharacter;
                    sf.FormatFlags = StringFormatFlags.NoWrap;
                    if (second)
                    {
                        float required = g.MeasureString(displayStatus, stFont).Width;
                        float ratio = Math.Max(0.84f, Math.Min(1f, textW / Math.Max(1f, required)));
                        GraphicsState saved = g.Save();
                        g.TranslateTransform(textX, 0f);
                        g.ScaleTransform(ratio, 1f);
                        g.DrawString(displayStatus, stFont, stBrush, new RectangleF(0, statusRect.Y, textW / ratio, statusRect.Height), sf);
                        g.Restore(saved);
                    }
                    else g.DrawString(displayStatus, stFont, stBrush, statusRect, sf);
                }
                }
                if (ExtraCount > 0)
                {
                    using (Pen sep = new Pen(Color.FromArgb(38, 205, 230, 250)))
                    using (Font f = new Font("Microsoft YaHei UI", ScaleSize(11), FontStyle.Regular, GraphicsUnit.Pixel))
                    using (SolidBrush fg = new SolidBrush(Color.FromArgb(218, 235, 247)))
                    using (StringFormat fmt = new StringFormat { LineAlignment = StringAlignment.Center,
                        Trimming = StringTrimming.EllipsisCharacter, FormatFlags = StringFormatFlags.NoWrap })
                    {
                        g.DrawLine(sep, bodyRect.Left + ScaleSize(13), ScaleSize(57), bodyRect.Right - ScaleSize(13), ScaleSize(57));
                        for (int i = 0; i < ExtraCount; i++)
                            g.DrawString(_extraLine.Details[i] ?? "", f, fg, new RectangleF(bodyRect.Left + ScaleSize(14),
                                ScaleSize(58 + 22 * i), bodyRect.Width - ScaleSize(28), ScaleSize(22)), fmt);
                        float foot=ScaleSize(59+22*ExtraCount);
                        g.DrawLine(sep,bodyRect.Left+ScaleSize(13),foot,bodyRect.Right-ScaleSize(13),foot);
                        fmt.Alignment=StringAlignment.Center;
                        fg.Color=Color.FromArgb(97,231,207);
                        g.DrawString("任务中心",f,fg,new RectangleF(0,foot,Width/2f,ScaleSize(28)),fmt);
                        g.DrawString("设置",f,fg,new RectangleF(Width/2f,foot,Width/2f,ScaleSize(28)),fmt);
                    }
                }
            }
            return bmp;
        }

        private static GraphicsPath CreateNotchPath(RectangleF bounds, float bottomRadius)
        {
            GraphicsPath path = new GraphicsPath();
            float r = Math.Min(bottomRadius, Math.Min(bounds.Width / 2f, bounds.Height));
            float d = r * 2f;
            // Flush flat top, smooth rounded bottom corners
            path.AddLine(bounds.Left, bounds.Top, bounds.Right, bounds.Top);
            path.AddLine(bounds.Right, bounds.Top, bounds.Right, bounds.Bottom - r);
            path.AddArc(bounds.Right - d, bounds.Bottom - d, d, d, 0, 90);
            path.AddLine(bounds.Right - r, bounds.Bottom, bounds.Left + r, bounds.Bottom);
            path.AddArc(bounds.Left, bounds.Bottom - d, d, d, 90, 90);
            path.CloseFigure();
            return path;
        }

        private Bitmap RenderStatusOrbBitmap(int size, double pulse)
        {
            Bitmap bmp = new Bitmap(size, size, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
            using (Graphics g = Graphics.FromImage(bmp))
            {
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
                g.Clear(Color.Transparent);

                int pad = Math.Max(4, size / 10);
                RectangleF ringRect = new RectangleF(pad, pad, size - pad * 2, size - pad * 2);
                RectangleF coreRect = new RectangleF(pad + 3.2f, pad + 3.2f, size - (pad + 3.2f) * 2f, size - (pad + 3.2f) * 2f);

                using (LinearGradientBrush bg = new LinearGradientBrush(
                    coreRect,
                    _hovered ? Color.FromArgb(245, 28, 36, 48) : Color.FromArgb(230, 18, 22, 30),
                    _hovered ? Color.FromArgb(245, 16, 22, 30) : Color.FromArgb(230, 12, 15, 22),
                    45f))
                {
                    g.FillEllipse(bg, coreRect);
                }

                using (Pen trackPen = new Pen(Color.FromArgb(72, 148, 163, 184), 2.4f))
                {
                    g.DrawEllipse(trackPen, ringRect);
                }

                Color accent = OrbHoverCardForm.GetModeColor(_status.Mode);
                if (_status.Mode == OrbVisualMode.Busy)
                {
                    float startDeg = (float)(_pulseAngle * 180.0 / Math.PI) % 360f;
                    using (Pen arcPen = new Pen(accent, 2.8f))
                    {
                        arcPen.StartCap = LineCap.Round;
                        arcPen.EndCap = LineCap.Round;
                        g.DrawArc(arcPen, ringRect, startDeg, 120f);
                    }
                }
                else if (_status.Mode == OrbVisualMode.Countdown)
                {
                    float sweep = (float)Math.Max(12.0, Math.Min(360.0, _status.Progress * 360.0));
                    using (Pen arcPen = new Pen(accent, 2.8f))
                    {
                        arcPen.StartCap = LineCap.Round;
                        arcPen.EndCap = LineCap.Round;
                        g.DrawArc(arcPen, ringRect, -90f, sweep);
                    }
                }
                else if (_status.Mode == OrbVisualMode.Attention)
                {
                    int alpha = 150 + (int)(pulse * 105);
                    using (Pen attPen = new Pen(Color.FromArgb(alpha, accent.R, accent.G, accent.B), 3.0f))
                    {
                        g.DrawEllipse(attPen, ringRect);
                    }
                }
                else if (_status.Mode == OrbVisualMode.Paused)
                {
                    using (Pen pPen = new Pen(accent, 2.6f))
                    {
                        g.DrawEllipse(pPen, ringRect);
                    }
                }
                else
                {
                    using (Pen idlePen = new Pen(Color.FromArgb(185, accent.R, accent.G, accent.B), 2.2f))
                    {
                        g.DrawEllipse(idlePen, ringRect);
                    }
                }

                float textShiftX = 0f;
                if (!_hovered && _config.OrbSmartPeek && !UsePillStyle)
                {
                    textShiftX = IsOnLeftHalf() ? (size * 0.05f) : (-size * 0.05f);
                }
                RectangleF textRect = new RectangleF(coreRect.X + textShiftX, coreRect.Y, coreRect.Width, coreRect.Height);

                if (!string.IsNullOrEmpty(_flashText))
                {
                    using (Font ff = new Font("Segoe UI", Math.Max(11f, size * 0.28f), FontStyle.Bold, GraphicsUnit.Pixel))
                    using (SolidBrush fb = new SolidBrush(Color.FromArgb(235, _flashColor.R, _flashColor.G, _flashColor.B)))
                    using (StringFormat sf = new StringFormat())
                    {
                        sf.Alignment = StringAlignment.Center;
                        sf.LineAlignment = StringAlignment.Center;
                        g.DrawString(_flashText, ff, fb, textRect, sf);
                    }
                }
                else if (_status.QueueCount > 0)
                {
                    string numStr = _status.QueueCount > 99 ? "99+" : _status.QueueCount.ToString();
                    float fontPx = numStr.Length >= 3 ? (size * 0.25f) : (size * 0.30f);
                    int textAlpha = _hovered ? 245 : 215;
                    using (Font nf = new Font("Segoe UI", Math.Max(10f, fontPx), FontStyle.Bold, GraphicsUnit.Pixel))
                    using (SolidBrush nb = new SolidBrush(Color.FromArgb(textAlpha, 236, 244, 252)))
                    using (StringFormat sf = new StringFormat())
                    {
                        sf.Alignment = StringAlignment.Center;
                        sf.LineAlignment = StringAlignment.Center;
                        g.DrawString(numStr, nf, nb, textRect, sf);
                    }
                }
                else
                {
                    float dotD = coreRect.Width * 0.28f;
                    float dx = textRect.X + (textRect.Width - dotD) / 2f;
                    float dy = textRect.Y + (textRect.Height - dotD) / 2f;
                    using (SolidBrush db = new SolidBrush(Color.FromArgb(215, accent.R, accent.G, accent.B)))
                    {
                        g.FillEllipse(db, dx, dy, dotD, dotD);
                    }
                }
            }
            return bmp;
        }

        private Bitmap RenderStatusPillBitmap(int width, int height, bool onLeft, double pulse)
        {
            Bitmap bmp = IconHelper.RenderEdgePillBitmap(width, height, onLeft, _hovered, _config.AlwaysOnTop, pulse);
            using (Graphics g = Graphics.FromImage(bmp))
            {
                g.SmoothingMode = SmoothingMode.AntiAlias;
                Color accent = OrbHoverCardForm.GetModeColor(_status.Mode);
                int barW = Math.Max(3, width / 4);
                int barX = onLeft ? (width - barW - 2) : 2;
                int barTop = 6;
                int barH = Math.Max(10, height - 12);

                using (SolidBrush track = new SolidBrush(Color.FromArgb(70, 148, 163, 184)))
                {
                    g.FillRectangle(track, barX, barTop, barW, barH);
                }

                if (_status.Mode == OrbVisualMode.Countdown)
                {
                    int fillH = Math.Max(3, (int)Math.Round(barH * _status.Progress));
                    using (SolidBrush fb = new SolidBrush(accent))
                    {
                        g.FillRectangle(fb, barX, barTop + (barH - fillH), barW, fillH);
                    }
                }
                else if (_status.Mode == OrbVisualMode.Busy)
                {
                    int segH = Math.Max(8, barH / 3);
                    double frac = 0.5 + 0.5 * Math.Sin(_pulseAngle);
                    int segY = barTop + (int)Math.Round((barH - segH) * frac);
                    using (SolidBrush fb = new SolidBrush(accent))
                    {
                        g.FillRectangle(fb, barX, segY, barW, segH);
                    }
                }
                else
                {
                    using (SolidBrush fb = new SolidBrush(accent))
                    {
                        g.FillRectangle(fb, barX, barTop, barW, barH);
                    }
                }
            }
            return bmp;
        }

        internal static GraphicsPath CreateRoundedRect(RectangleF bounds, float radius)
        {
            GraphicsPath path = new GraphicsPath();
            float d = radius * 2f;
            if (d > bounds.Width) d = bounds.Width;
            if (d > bounds.Height) d = bounds.Height;
            path.AddArc(bounds.X, bounds.Y, d, d, 180, 90);
            path.AddArc(bounds.Right - d, bounds.Y, d, d, 270, 90);
            path.AddArc(bounds.Right - d, bounds.Bottom - d, d, d, 0, 90);
            path.AddArc(bounds.X, bounds.Bottom - d, d, d, 90, 90);
            path.CloseFigure();
            return path;
        }

        private void OnOrbDragEnter(object sender, DragEventArgs e)
        {
            if (CanAcceptDropAsQueueText(e.Data))
            {
                e.Effect = DragDropEffects.Copy;
                _hoverCardTimer.Stop();
                return;
            }

            e.Effect = DragDropEffects.Copy;
            _hoverCardTimer.Stop();
            EventHandler handler = OrbDragExpand;
            if (handler != null)
            {
                handler(this, EventArgs.Empty);
            }
        }

        private void OnOrbDragDrop(object sender, DragEventArgs e)
        {
            string text = ExtractDroppedQueueText(e.Data);
            if (!string.IsNullOrWhiteSpace(text))
            {
                Action<string> h = OrbDroppedText;
                if (h != null) h(text);
            }
        }

        private static bool CanAcceptDropAsQueueText(IDataObject data)
        {
            if (data == null) return false;
            if (data.GetDataPresent(DataFormats.UnicodeText) || data.GetDataPresent(DataFormats.Text))
            {
                return true;
            }
            if (data.GetDataPresent(DataFormats.FileDrop))
            {
                string[] files = data.GetData(DataFormats.FileDrop) as string[];
                if (files != null && files.Length > 0)
                {
                    string ext = Path.GetExtension(files[0]) ?? "";
                    if (string.Equals(ext, ".txt", StringComparison.OrdinalIgnoreCase)
                        || string.Equals(ext, ".md", StringComparison.OrdinalIgnoreCase))
                    {
                        return true;
                    }
                }
            }
            return false;
        }

        private static string ExtractDroppedQueueText(IDataObject data)
        {
            if (data == null) return null;
            try
            {
                if (data.GetDataPresent(DataFormats.UnicodeText))
                {
                    return Convert.ToString(data.GetData(DataFormats.UnicodeText));
                }
                if (data.GetDataPresent(DataFormats.Text))
                {
                    return Convert.ToString(data.GetData(DataFormats.Text));
                }
                if (data.GetDataPresent(DataFormats.FileDrop))
                {
                    string[] files = data.GetData(DataFormats.FileDrop) as string[];
                    if (files != null && files.Length > 0 && File.Exists(files[0]))
                    {
                        string ext = Path.GetExtension(files[0]) ?? "";
                        if (string.Equals(ext, ".txt", StringComparison.OrdinalIgnoreCase)
                            || string.Equals(ext, ".md", StringComparison.OrdinalIgnoreCase))
                        {
                            string content = File.ReadAllText(files[0], Encoding.UTF8);
                            if (content.Length > 16000) content = content.Substring(0, 16000);
                            return content;
                        }
                    }
                }
            }
            catch { }
            return null;
        }

        private void OnOrbMouseEnter(object sender, EventArgs e)
        {
            _leaveTimer.Stop();
            _hovered = true;
            Cursor = Cursors.Hand;

            if (!UseNotchStyle && _config.OrbSmartPeek && !UsePillStyle && !_mouseDown && !_dragging)
            {
                Screen scr = Screen.FromPoint(new Point(Left + Width / 2, Top + Height / 2));
                Rectangle wa = scr.WorkingArea;
                _snapTargetX = GetDockedTargetX(wa, IsOnLeftHalf(), false);
                _snapTargetY = Top;
                _snapTimer.Start();
            }

            RedrawLayeredOrb();

            if (!_mouseDown && !_dragging && (_menu == null || !_menu.Visible))
            {
                _hoverCardTimer.Stop();
                _hoverCardTimer.Start();
            }
        }

        private void OnOrbMouseLeave(object sender, EventArgs e)
        {
            _hoverCardTimer.Stop();
            _leaveTimer.Stop();
            _leaveTimer.Start();
        }

        private void OnLeaveTimerTick(object sender, EventArgs e)
        {
            _leaveTimer.Stop();
            if (_mouseDown || _dragging) return;

            _hovered = false;
            if (_hoverCard != null && _hoverCard.Visible)
            {
                _hoverCard.Hide();
            }

            if (!UseNotchStyle && _config.OrbSmartPeek && !UsePillStyle && Visible)
            {
                Screen scr = Screen.FromPoint(new Point(Left + Width / 2, Top + Height / 2));
                Rectangle wa = scr.WorkingArea;
                _snapTargetX = GetDockedTargetX(wa, IsOnLeftHalf(), true);
                _snapTargetY = Top;
                _snapTimer.Start();
            }

            RedrawLayeredOrb();
        }

        private void OnHoverCardTimerTick(object sender, EventArgs e)
        {
            _hoverCardTimer.Stop();
            if (!_hovered || _mouseDown || _dragging || !Visible) return;
            if (_menu != null && _menu.Visible) return;

            if (_hoverCard != null)
            {
                _hoverCard.UpdateSnapshot(_status);
                _hoverCard.ShowNearOrb(Bounds, IsOnLeftHalf(), UseNotchStyle);
            }
        }

        private void OnOrbMouseDown(object sender, MouseEventArgs e)
        {
            _hoverCardTimer.Stop();
            if (_hoverCard != null && _hoverCard.Visible) _hoverCard.Hide();

            if (e.Button == MouseButtons.Left)
            {
                _snapTimer.Stop();
                _mouseDown = true;
                _dragging = false;
                _dragStartCursor = Cursor.Position;
                _dragStartForm = Location;
                Capture = true;
            }
        }

        private void OnOrbMouseMove(object sender, MouseEventArgs e)
        {
            if (!_mouseDown) return;

            Point cur = Cursor.Position;
            int dx = cur.X - _dragStartCursor.X;
            int dy = cur.Y - _dragStartCursor.Y;

            if (!_dragging && (Math.Abs(dx) > 4 || Math.Abs(dy) > 4))
            {
                _dragging = true;
                Cursor = Cursors.SizeAll;
            }

            if (_dragging)
            {
                if (UseNotchStyle)
                {
                    // Allow sliding seamlessly across ALL monitors, snapped to top bezel of cursor's monitor
                    Screen scr = Screen.FromPoint(cur);
                    Rectangle wa = scr.WorkingArea;
                    int nx = Math.Max(wa.Left + 8, Math.Min(_dragStartForm.X + dx, wa.Right - Width - 8));
                    Location = new Point(nx, wa.Top);
                }
                else
                {
                    Point next = new Point(_dragStartForm.X + dx, _dragStartForm.Y + dy);
                    Location = ClampToScreen(next);
                }
            }
        }

        private void OnOrbMouseUp(object sender, MouseEventArgs e)
        {
            _hoverCardTimer.Stop();
            if (_hoverCard != null && _hoverCard.Visible) _hoverCard.Hide();

            if (e.Button == MouseButtons.Middle)
            {
                EventHandler mh = OrbMiddleClicked;
                if (mh != null) mh(this, EventArgs.Empty);
                return;
            }

            if (e.Button == MouseButtons.Right)
            {
                if (_menu != null)
                {
                    _menu.Show(Cursor.Position);
                }
                return;
            }

            if (e.Button != MouseButtons.Left || !_mouseDown) return;

            _mouseDown = false;
            Capture = false;
            Cursor = Cursors.Hand;

            if (_dragging)
            {
                _dragging = false;
                if (UseNotchStyle)
                {
                    // Snap back to dead-center if released near center (within 70px)
                    Screen scr = Screen.FromPoint(new Point(Left + Width / 2, Top + Height / 2));
                    Rectangle wa = scr.WorkingArea;
                    int centerX = wa.Left + (wa.Width - Width) / 2;
                    if (Math.Abs(Left - centerX) < 70)
                    {
                        _snapTargetX = centerX;
                        _snapTargetY = wa.Top;
                        _snapTimer.Start();
                    }
                    else
                    {
                        SavePosition();
                    }
                }
                else if (_config.EdgeSnap || UsePillStyle || _config.OrbSmartPeek)
                {
                    StartEdgeSnap();
                }
                else
                {
                    SavePosition();
                }
            }
            else
            {
                if (UseNotchStyle && _extraLine != null && e.Y >= ScaleSize(29))
                {
                    if (ExtraCount>0 && e.Y>=ScaleSize(59+22*ExtraCount)){
                        Action open=e.X<Width/2 ? OpenTasks:OpenSettings;
                        if(open!=null)open();
                        return;
                    }
                    _extraOpen = !_extraOpen;
                    ResizeNotch();
                    RedrawLayeredOrb();
                    return;
                }
                EventHandler handler = OrbClicked;
                if (handler != null)
                {
                    handler(this, EventArgs.Empty);
                }
            }
        }

        private void StartEdgeSnap()
        {
            Screen scr = Screen.FromPoint(new Point(Left + Width / 2, Top + Height / 2));
            Rectangle wa = scr.WorkingArea;
            if (UseNotchStyle)
            {
                _snapTargetX = wa.Left + (wa.Width - Width) / 2;
                _snapTargetY = wa.Top;
                _snapTimer.Start();
                return;
            }
            bool onLeft = (Left + Width / 2) < (wa.Left + wa.Width / 2);
            _snapTargetX = GetDockedTargetX(wa, onLeft, !_hovered);
            _snapTargetY = Math.Max(wa.Top + 6, Math.Min(Top, wa.Bottom - Height - 6));
            _snapTimer.Start();
        }

        private void OnSnapTimerTick(object sender, EventArgs e)
        {
            int dx = _snapTargetX - Left;
            int dy = _snapTargetY - Top;

            if (Math.Abs(dx) <= 2 && Math.Abs(dy) <= 2)
            {
                Location = new Point(_snapTargetX, _snapTargetY);
                _snapTimer.Stop();
                if (!_hovered) SavePosition();
                RedrawLayeredOrb();
                return;
            }

            int stepX = dx == 0 ? 0 : (Math.Abs(dx) < 4 ? Math.Sign(dx) : dx / 3);
            int stepY = dy == 0 ? 0 : (Math.Abs(dy) < 4 ? Math.Sign(dy) : dy / 3);
            Location = new Point(Left + stepX, Top + stepY);
        }

        private void SavePosition()
        {
            _config.DotX = Left;
            _config.DotY = Top;
            _config.Save();
        }

        private Point ClampToScreen(Point pt)
        {
            Screen scr = Screen.FromPoint(new Point(pt.X + Width / 2, pt.Y + Height / 2));
            Rectangle wa = scr.WorkingArea;
            if (UseNotchStyle)
            {
                int nx = Math.Max(wa.Left + 8, Math.Min(pt.X, wa.Right - Width - 8));
                return new Point(nx, wa.Top);
            }
            int minX = _config.OrbSmartPeek ? (wa.Left - Width / 2) : (wa.Left + 2);
            int maxX = _config.OrbSmartPeek ? (wa.Right - Width / 2) : (wa.Right - Width - 2);
            int x = Math.Max(minX, Math.Min(pt.X, maxX));
            int y = Math.Max(wa.Top + 2, Math.Min(pt.Y, wa.Bottom - Height - 2));
            return new Point(x, y);
        }

        private static bool IsPointOnAnyScreen(Point pt)
        {
            foreach (Screen s in Screen.AllScreens)
            {
                if (s.WorkingArea.Contains(pt)) return true;
            }
            return false;
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                SystemEvents.DisplaySettingsChanged -= OnDisplaySettingsChanged;
                _snapTimer.Dispose();
                _hoverCardTimer.Dispose();
                _leaveTimer.Dispose();
                _pulseTimer.Dispose();
                _flashTimer.Dispose();
                if (_hoverCard != null) _hoverCard.Dispose();
            }
            base.Dispose(disposing);
        }
    }
}
