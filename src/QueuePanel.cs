using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.Windows.Forms;

namespace DotFloatChat
{
    internal sealed class ModernRoundButton : Control
    {
        private bool _hovered;
        private bool _pressed;
        private int _radius = 6;
        private Color _fillNormal = Color.FromArgb(30, 36, 48);
        private Color _fillHover = Color.FromArgb(42, 50, 66);
        private Color _borderColor = Color.FromArgb(52, 62, 80);

        public int CornerRadius
        {
            get { return _radius; }
            set { _radius = value; Invalidate(); }
        }

        public Color FillNormal
        {
            get { return _fillNormal; }
            set { _fillNormal = value; Invalidate(); }
        }

        public Color FillHover
        {
            get { return _fillHover; }
            set { _fillHover = value; Invalidate(); }
        }

        public Color BorderColor
        {
            get { return _borderColor; }
            set { _borderColor = value; Invalidate(); }
        }

        public ModernRoundButton()
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer
                | ControlStyles.UserPaint | ControlStyles.ResizeRedraw | ControlStyles.SupportsTransparentBackColor, true);
            BackColor = Color.Transparent;
            ForeColor = Color.FromArgb(224, 232, 242);
            Font = new Font("Microsoft YaHei UI", 8.2f);
            Cursor = Cursors.Hand;
        }

        protected override void OnMouseEnter(EventArgs e) { _hovered = true; Invalidate(); base.OnMouseEnter(e); }
        protected override void OnMouseLeave(EventArgs e) { _hovered = false; _pressed = false; Invalidate(); base.OnMouseLeave(e); }
        protected override void OnMouseDown(MouseEventArgs e) { if (e.Button == MouseButtons.Left) { _pressed = true; Invalidate(); } base.OnMouseDown(e); }
        protected override void OnMouseUp(MouseEventArgs e) { _pressed = false; Invalidate(); base.OnMouseUp(e); }
        protected override void OnEnabledChanged(EventArgs e) { Cursor = Enabled ? Cursors.Hand : Cursors.Default; Invalidate(); base.OnEnabledChanged(e); }
        protected override void OnTextChanged(EventArgs e) { Invalidate(); base.OnTextChanged(e); }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;

            RectangleF rc = new RectangleF(0.5f, 0.5f, Width - 1.5f, Height - 1.5f);
            Color fill = !Enabled
                ? Color.FromArgb(24, 28, 38)
                : (_pressed ? Darken(_fillHover, 0.88f) : (_hovered ? _fillHover : _fillNormal));
            Color border = !Enabled ? Color.FromArgb(36, 42, 54) : _borderColor;
            Color fg = !Enabled ? Color.FromArgb(92, 102, 118) : ForeColor;

            using (GraphicsPath gp = DotOrbForm.CreateRoundedRect(rc, _radius))
            using (SolidBrush sb = new SolidBrush(fill))
            using (Pen bp = new Pen(border, 1f))
            {
                g.FillPath(sb, gp);
                if (border.A > 0) g.DrawPath(bp, gp);
            }

            TextRenderer.DrawText(
                g,
                Text ?? "",
                Font,
                ClientRectangle,
                fg,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
        }

        private static Color Darken(Color c, float factor)
        {
            return Color.FromArgb(c.A, (int)(c.R * factor), (int)(c.G * factor), (int)(c.B * factor));
        }
    }

    internal sealed class DarkStepperPill : Control
    {
        private int _value = 60;
        private int _min = 1;
        private int _max = 3600;
        private int _step = 10;
        private string _prefix = "";
        private string _suffix = "s";
        private int _hoverZone; // 0=none, 1=minus, 2=plus

        public event EventHandler ValueChanged;

        public int Value
        {
            get { return _value; }
            set
            {
                int clamped = Math.Max(_min, Math.Min(_max, value));
                if (_value != clamped)
                {
                    _value = clamped;
                    Invalidate();
                }
            }
        }

        public int Minimum { get { return _min; } set { _min = value; } }
        public int Maximum { get { return _max; } set { _max = value; } }
        public int Step { get { return _step; } set { _step = Math.Max(1, value); } }
        public string Prefix { get { return _prefix; } set { _prefix = value ?? ""; Invalidate(); } }
        public string Suffix { get { return _suffix; } set { _suffix = value ?? ""; Invalidate(); } }

        public DarkStepperPill()
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer
                | ControlStyles.UserPaint | ControlStyles.ResizeRedraw
                | ControlStyles.SupportsTransparentBackColor | ControlStyles.Selectable, true);
            TabStop = false;
            BackColor = Color.Transparent;
            Font = new Font("Microsoft YaHei UI", 8.0f);
            Cursor = Cursors.Hand;
        }

        private int BtnWidth { get { return Math.Max(18, Height - 2); } }

        protected override void OnMouseEnter(EventArgs e)
        {
            if (CanFocus && !Focused) Focus();
            base.OnMouseEnter(e);
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            int z = 0;
            if (e.X <= BtnWidth) z = 1;
            else if (e.X >= Width - BtnWidth) z = 2;
            if (z != _hoverZone) { _hoverZone = z; Invalidate(); }
            base.OnMouseMove(e);
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            if (_hoverZone != 0) { _hoverZone = 0; Invalidate(); }
            base.OnMouseLeave(e);
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            if (e.Button == MouseButtons.Left)
            {
                if (CanFocus) Focus();
                int mult = (Control.ModifierKeys & Keys.Shift) == Keys.Shift ? 5 : 1;
                if (e.X <= BtnWidth) Adjust(-_step * mult);
                else if (e.X >= Width - BtnWidth) Adjust(_step * mult);
            }
            base.OnMouseDown(e);
        }

        protected override void OnMouseWheel(MouseEventArgs e)
        {
            Adjust(e.Delta > 0 ? _step : -_step);
            base.OnMouseWheel(e);
        }

        private void Adjust(int delta)
        {
            int next = Math.Max(_min, Math.Min(_max, _value + delta));
            if (next != _value)
            {
                _value = next;
                Invalidate();
                EventHandler h = ValueChanged;
                if (h != null) h(this, EventArgs.Empty);
            }
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;

            RectangleF rc = new RectangleF(0.5f, 0.5f, Width - 1.5f, Height - 1.5f);
            float rad = Math.Max(4f, Height * 0.25f);
            using (GraphicsPath gp = DotOrbForm.CreateRoundedRect(rc, rad))
            using (SolidBrush bg = new SolidBrush(Color.FromArgb(16, 20, 29)))
            using (Pen bd = new Pen(Color.FromArgb(44, 53, 70), 1f))
            {
                g.FillPath(bg, gp);
                g.SetClip(gp);

                int bw = BtnWidth;
                if (_hoverZone == 1)
                {
                    using (SolidBrush hb = new SolidBrush(Color.FromArgb(42, 52, 70)))
                        g.FillRectangle(hb, 0, 0, bw, Height);
                }
                else if (_hoverZone == 2)
                {
                    using (SolidBrush hb = new SolidBrush(Color.FromArgb(42, 52, 70)))
                        g.FillRectangle(hb, Width - bw, 0, bw, Height);
                }

                g.ResetClip();
                g.DrawPath(bd, gp);
            }

            int bw2 = BtnWidth;
            Rectangle minusRc = new Rectangle(0, 0, bw2, Height);
            Rectangle plusRc = new Rectangle(Width - bw2, 0, bw2, Height);
            Rectangle midRc = new Rectangle(bw2, 0, Width - bw2 * 2, Height);

            TextRenderer.DrawText(g, "−", Font, minusRc,
                _hoverZone == 1 ? Color.White : Color.FromArgb(148, 163, 184),
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix);
            TextRenderer.DrawText(g, "+", Font, plusRc,
                _hoverZone == 2 ? Color.White : Color.FromArgb(148, 163, 184),
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix);

            string valStr = _prefix + _value + _suffix;
            TextRenderer.DrawText(g, valStr, Font, midRc, Color.FromArgb(224, 234, 246),
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix);
        }
    }

    internal sealed class RoundedInputBox : Panel
    {
        private readonly TextBox _tb;
        private string _placeholder = "";
        private bool _focused;

        public TextBox InnerTextBox { get { return _tb; } }
        public string Placeholder
        {
            get { return _placeholder; }
            set
            {
                _placeholder = value ?? "";
                if (_tb.IsHandleCreated) NativeMethods.SetCueBanner(_tb.Handle, _placeholder);
                Invalidate();
            }
        }
        public override string Text { get { return _tb.Text; } set { _tb.Text = value; } }

        public RoundedInputBox(float dpiScale = 1.0f)
        {
            float ds = dpiScale < 1.0f ? 1.0f : dpiScale;
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer
                | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
            BackColor = Color.FromArgb(18, 22, 31);
            Padding = new Padding(
                (int)Math.Round(8 * ds),
                (int)Math.Round(5 * ds),
                (int)Math.Round(8 * ds),
                (int)Math.Round(4 * ds));

            _tb = new TextBox();
            _tb.BorderStyle = BorderStyle.None;
            _tb.Dock = DockStyle.Fill;
            _tb.BackColor = Color.FromArgb(13, 17, 24);
            _tb.ForeColor = Color.FromArgb(232, 240, 248);
            _tb.Font = new Font("Microsoft YaHei UI", 8.4f);
            _tb.HandleCreated += delegate { if (!string.IsNullOrEmpty(_placeholder)) NativeMethods.SetCueBanner(_tb.Handle, _placeholder); };
            _tb.GotFocus += delegate { _focused = true; Invalidate(); };
            _tb.LostFocus += delegate { _focused = false; Invalidate(); };
            _tb.TextChanged += delegate { Invalidate(); };
            Controls.Add(_tb);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            RectangleF rc = new RectangleF(0.5f, 0.5f, Width - 1.5f, Height - 1.5f);
            float rad = Math.Max(4f, Height * 0.25f);
            using (GraphicsPath gp = DotOrbForm.CreateRoundedRect(rc, rad))
            using (SolidBrush bg = new SolidBrush(Color.FromArgb(13, 17, 24)))
            using (Pen bd = new Pen(_focused ? Color.FromArgb(16, 163, 127) : Color.FromArgb(40, 48, 64), 1f))
            {
                g.FillPath(bg, gp);
                g.DrawPath(bd, gp);
            }
        }
    }

    internal sealed class QueuePanel : Panel
    {
        private readonly MessageQueueStore _store;
        private readonly AppConfig _config;
        private readonly float _dpiScale;

        private Panel _statusDotBox;
        private Color _statusAccent = Color.FromArgb(52, 211, 153);
        private Label _statusLabel;
        private ModernRoundButton _btnMode;
        private DarkStepperPill _stepInterval;
        private DarkStepperPill _stepIdleBuffer;
        private ModernRoundButton _btnPauseResume;
        private ModernRoundButton _btnClear;
        private ModernRoundButton _btnClosePanel;

        private ListBox _listBox;
        private ListBox _historyListBox;
        private Label _emptyHintLabel;

        private ModernRoundButton _btnTabQueue;
        private ModernRoundButton _btnTabHistory;
        private RoundedInputBox _searchBox;
        private Panel _queueActionRow;
        private Panel _historyActionRow;

        private ModernRoundButton _btnSendNow;
        private ModernRoundButton _btnEdit;
        private ModernRoundButton _btnMoveTop;
        private ModernRoundButton _btnMoveUp;
        private ModernRoundButton _btnMoveDown;
        private ModernRoundButton _btnDelete;
        private ModernRoundButton _btnRequeueHistory;

        private RoundedInputBox _quickInput;
        private ModernRoundButton _btnTemplateEnqueue;
        private ModernRoundButton _btnEnqueue;

        private bool _suppressIntervalEvent;
        private bool _showingHistory;
        private string _searchFilter = "";
        private int _dragStartIndex = -1;
        private string _lastStatusNote = "";
        private DateTime _statusNoteExpireUtc = DateTime.MinValue;
        private List<QueuedMessage> _items = new List<QueuedMessage>();
        private List<SentHistoryEntry> _historyItems = new List<SentHistoryEntry>();

        public event Action<string> SendNowRequested;
        public event EventHandler CloseRequested;

        public QueuePanel(MessageQueueStore store, AppConfig config, float dpiScale)
        {
            _store = store;
            _config = config;
            _dpiScale = dpiScale < 1.0f ? 1.0f : dpiScale;

            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            Dock = DockStyle.Bottom;
            Height = S(286);
            BackColor = Color.FromArgb(18, 22, 31);
            Padding = new Padding(S(10), S(8), S(10), S(9));
            Visible = false;

            BuildUi();
            RefreshList();
            UpdateStatusText(false, false, "");
        }

        private int S(int px)
        {
            return (int)Math.Round(px * _dpiScale);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            using (Pen p = new Pen(Color.FromArgb(42, 52, 68), 1f))
            {
                e.Graphics.DrawLine(p, 0, 0, Width, 0);
            }
        }

        private void BuildUi()
        {
            // 1. Header row: glowing status dot + status text + pause/clear/close
            Panel headerRow = new Panel();
            headerRow.Dock = DockStyle.Top;
            headerRow.Height = S(26);
            headerRow.BackColor = Color.Transparent;

            _btnClosePanel = MakeBtn("×", S(26));
            _btnClosePanel.Dock = DockStyle.Right;
            _btnClosePanel.Font = new Font("Segoe UI", 9.5f, FontStyle.Bold);
            _btnClosePanel.FillNormal = Color.FromArgb(26, 32, 44);
            _btnClosePanel.Click += delegate
            {
                EventHandler h = CloseRequested;
                if (h != null) h(this, EventArgs.Empty);
            };

            _btnClear = MakeBtn("清空", S(44));
            _btnClear.Dock = DockStyle.Right;
            _btnClear.Click += OnClearClick;

            _btnPauseResume = MakeBtn("暂停", S(46));
            _btnPauseResume.Dock = DockStyle.Right;
            _btnPauseResume.Click += OnPauseResumeClick;

            _statusDotBox = new Panel();
            _statusDotBox.Dock = DockStyle.Left;
            _statusDotBox.Width = S(14);
            _statusDotBox.BackColor = Color.Transparent;
            _statusDotBox.Paint += delegate(object s, PaintEventArgs pe)
            {
                pe.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
                int d = S(7);
                int y = (_statusDotBox.Height - d) / 2;
                using (SolidBrush halo = new SolidBrush(Color.FromArgb(65, _statusAccent.R, _statusAccent.G, _statusAccent.B)))
                    pe.Graphics.FillEllipse(halo, 0, y - S(2), d + S(4), d + S(4));
                using (SolidBrush core = new SolidBrush(_statusAccent))
                    pe.Graphics.FillEllipse(core, S(2), y, d, d);
            };

            _statusLabel = new Label();
            _statusLabel.Dock = DockStyle.Fill;
            _statusLabel.ForeColor = Color.FromArgb(224, 234, 246);
            _statusLabel.Font = new Font("Microsoft YaHei UI", 8.5f, FontStyle.Bold);
            _statusLabel.TextAlign = ContentAlignment.MiddleLeft;
            _statusLabel.AutoEllipsis = true;
            _statusLabel.Text = "发送队列 (0)";

            headerRow.Controls.Add(_statusLabel);
            headerRow.Controls.Add(_statusDotBox);
            headerRow.Controls.Add(MakeSpacer(DockStyle.Right, S(5)));
            headerRow.Controls.Add(_btnPauseResume);
            headerRow.Controls.Add(MakeSpacer(DockStyle.Right, S(5)));
            headerRow.Controls.Add(_btnClear);
            headerRow.Controls.Add(MakeSpacer(DockStyle.Right, S(5)));
            headerRow.Controls.Add(_btnClosePanel);

            // 2. Mode & Steppers row (clean dark pills, zero white Windows spinboxes)
            Panel modeRow = new Panel();
            modeRow.Dock = DockStyle.Top;
            modeRow.Height = S(30);
            modeRow.Padding = new Padding(0, S(5), 0, S(1));
            modeRow.BackColor = Color.Transparent;

            _btnMode = MakeBtn("空闲即发", S(84));
            _btnMode.Dock = DockStyle.Left;
            _btnMode.FillNormal = Color.FromArgb(20, 58, 52);
            _btnMode.FillHover = Color.FromArgb(26, 74, 66);
            _btnMode.BorderColor = Color.FromArgb(38, 108, 94);
            _btnMode.ForeColor = Color.FromArgb(110, 231, 183);
            _btnMode.Click += OnToggleModeClick;

            _stepInterval = new DarkStepperPill();
            _stepInterval.Dock = DockStyle.Left;
            _stepInterval.Width = S(96);
            _stepInterval.Minimum = 1;
            _stepInterval.Maximum = 1440;
            _stepInterval.Step = 1;
            _stepInterval.Prefix = "兜底 ";
            _stepInterval.Suffix = "m";
            _suppressIntervalEvent = true;
            _stepInterval.Value = Math.Max(1, Math.Min(1440, _store.IntervalMinutes));
            _suppressIntervalEvent = false;
            _stepInterval.ValueChanged += OnIntervalChanged;

            _stepIdleBuffer = new DarkStepperPill();
            _stepIdleBuffer.Dock = DockStyle.Left;
            _stepIdleBuffer.Width = S(96);
            _stepIdleBuffer.Minimum = 5;
            _stepIdleBuffer.Maximum = 3600;
            _stepIdleBuffer.Step = 10;
            _stepIdleBuffer.Prefix = "缓冲 ";
            _stepIdleBuffer.Suffix = "s";
            _suppressIntervalEvent = true;
            _stepIdleBuffer.Value = Math.Max(5, Math.Min(3600, _store.IdleBufferSeconds));
            _suppressIntervalEvent = false;
            _stepIdleBuffer.ValueChanged += OnIdleBufferChanged;

            modeRow.Controls.Add(_stepIdleBuffer);
            modeRow.Controls.Add(MakeSpacer(DockStyle.Left, S(6)));
            modeRow.Controls.Add(_stepInterval);
            modeRow.Controls.Add(MakeSpacer(DockStyle.Left, S(6)));
            modeRow.Controls.Add(_btnMode);

            // 2b. Segmented Tabs + Rounded Search Row
            Panel tabRow = new Panel();
            tabRow.Dock = DockStyle.Top;
            tabRow.Height = S(30);
            tabRow.Padding = new Padding(0, S(5), 0, S(1));
            tabRow.BackColor = Color.Transparent;

            _btnTabQueue = MakeBtn("待发队列", S(74));
            _btnTabQueue.Dock = DockStyle.Left;
            _btnTabQueue.Click += delegate { SetActiveTab(false); };

            _btnTabHistory = MakeBtn("已发历史", S(74));
            _btnTabHistory.Dock = DockStyle.Left;
            _btnTabHistory.Click += delegate { SetActiveTab(true); };

            _searchBox = new RoundedInputBox(_dpiScale);
            _searchBox.Dock = DockStyle.Fill;
            _searchBox.Placeholder = "筛选任务或完成标记...";
            _searchBox.InnerTextBox.TextChanged += delegate
            {
                _searchFilter = (_searchBox.InnerTextBox.Text ?? "").Trim();
                if (_showingHistory) RefreshHistory(); else RefreshList();
            };

            tabRow.Controls.Add(_searchBox);
            tabRow.Controls.Add(MakeSpacer(DockStyle.Left, S(8)));
            tabRow.Controls.Add(_btnTabHistory);
            tabRow.Controls.Add(MakeSpacer(DockStyle.Left, S(4)));
            tabRow.Controls.Add(_btnTabQueue);

            // 3. Bottom quick-enqueue bar
            Panel inputRow = new Panel();
            inputRow.Dock = DockStyle.Bottom;
            inputRow.Height = S(34);
            inputRow.Padding = new Padding(0, S(6), 0, 0);
            inputRow.BackColor = Color.Transparent;

            _btnEnqueue = MakeBtn("加入队列", S(68));
            _btnEnqueue.Dock = DockStyle.Right;
            _btnEnqueue.FillNormal = Color.FromArgb(16, 152, 118);
            _btnEnqueue.FillHover = Color.FromArgb(20, 178, 138);
            _btnEnqueue.BorderColor = Color.FromArgb(32, 186, 146);
            _btnEnqueue.ForeColor = Color.White;
            _btnEnqueue.Click += OnQuickEnqueueClick;

            _btnTemplateEnqueue = MakeBtn("套模板", S(56));
            _btnTemplateEnqueue.Dock = DockStyle.Right;
            _btnTemplateEnqueue.FillNormal = Color.FromArgb(28, 48, 78);
            _btnTemplateEnqueue.FillHover = Color.FromArgb(38, 64, 102);
            _btnTemplateEnqueue.BorderColor = Color.FromArgb(56, 88, 136);
            _btnTemplateEnqueue.ForeColor = Color.FromArgb(147, 197, 253);
            _btnTemplateEnqueue.Click += OnTemplateEnqueueClick;

            _quickInput = new RoundedInputBox(_dpiScale);
            _quickInput.Dock = DockStyle.Fill;
            _quickInput.Placeholder = "输入任务，回车入队（或点右侧套模板）...";
            _quickInput.InnerTextBox.KeyDown += OnQuickInputKeyDown;

            inputRow.Controls.Add(_quickInput);
            inputRow.Controls.Add(MakeSpacer(DockStyle.Right, S(5)));
            inputRow.Controls.Add(_btnTemplateEnqueue);
            inputRow.Controls.Add(MakeSpacer(DockStyle.Right, S(5)));
            inputRow.Controls.Add(_btnEnqueue);

            // 4. Item action toolbar
            _queueActionRow = new Panel();
            _queueActionRow.Dock = DockStyle.Bottom;
            _queueActionRow.Height = S(30);
            _queueActionRow.Padding = new Padding(0, S(6), 0, 0);
            _queueActionRow.BackColor = Color.Transparent;

            _btnSendNow = MakeBtn("立即发送", S(66));
            _btnSendNow.Dock = DockStyle.Left;
            _btnSendNow.FillNormal = Color.FromArgb(22, 68, 58);
            _btnSendNow.FillHover = Color.FromArgb(28, 86, 74);
            _btnSendNow.BorderColor = Color.FromArgb(42, 114, 98);
            _btnSendNow.ForeColor = Color.FromArgb(167, 243, 208);
            _btnSendNow.Click += OnSendNowClick;

            _btnEdit = MakeBtn("编辑", S(44));
            _btnEdit.Dock = DockStyle.Left;
            _btnEdit.Click += OnEditClick;

            _btnMoveTop = MakeBtn("置顶", S(44));
            _btnMoveTop.Dock = DockStyle.Left;
            _btnMoveTop.Click += OnMoveTopClick;

            _btnMoveUp = MakeBtn("上移", S(44));
            _btnMoveUp.Dock = DockStyle.Left;
            _btnMoveUp.Click += OnMoveUpClick;

            _btnMoveDown = MakeBtn("下移", S(44));
            _btnMoveDown.Dock = DockStyle.Left;
            _btnMoveDown.Click += OnMoveDownClick;

            _btnDelete = MakeBtn("删除", S(46));
            _btnDelete.Dock = DockStyle.Right;
            _btnDelete.FillNormal = Color.FromArgb(48, 26, 32);
            _btnDelete.FillHover = Color.FromArgb(68, 34, 42);
            _btnDelete.BorderColor = Color.FromArgb(92, 46, 56);
            _btnDelete.ForeColor = Color.FromArgb(252, 165, 165);
            _btnDelete.Click += OnDeleteClick;

            _queueActionRow.Controls.Add(_btnDelete);
            _queueActionRow.Controls.Add(_btnMoveDown);
            _queueActionRow.Controls.Add(MakeSpacer(DockStyle.Left, S(4)));
            _queueActionRow.Controls.Add(_btnMoveUp);
            _queueActionRow.Controls.Add(MakeSpacer(DockStyle.Left, S(4)));
            _queueActionRow.Controls.Add(_btnMoveTop);
            _queueActionRow.Controls.Add(MakeSpacer(DockStyle.Left, S(4)));
            _queueActionRow.Controls.Add(_btnEdit);
            _queueActionRow.Controls.Add(MakeSpacer(DockStyle.Left, S(4)));
            _queueActionRow.Controls.Add(_btnSendNow);

            // 4b. History action toolbar
            _historyActionRow = new Panel();
            _historyActionRow.Dock = DockStyle.Bottom;
            _historyActionRow.Height = S(30);
            _historyActionRow.Padding = new Padding(0, S(6), 0, 0);
            _historyActionRow.BackColor = Color.Transparent;
            _historyActionRow.Visible = false;

            _btnRequeueHistory = MakeBtn("重新入队", S(74));
            _btnRequeueHistory.Dock = DockStyle.Left;
            _btnRequeueHistory.FillNormal = Color.FromArgb(22, 68, 58);
            _btnRequeueHistory.FillHover = Color.FromArgb(28, 86, 74);
            _btnRequeueHistory.BorderColor = Color.FromArgb(42, 114, 98);
            _btnRequeueHistory.ForeColor = Color.FromArgb(167, 243, 208);
            _btnRequeueHistory.Click += OnRequeueHistoryClick;

            _historyActionRow.Controls.Add(_btnRequeueHistory);

            // 5. Recessed sleek list container (no harsh blue Windows border)
            Panel listHost = new Panel();
            listHost.Dock = DockStyle.Fill;
            listHost.Padding = new Padding(1, S(7), 1, 1);
            listHost.BackColor = Color.Transparent;

            Panel listBorderWrap = new Panel();
            listBorderWrap.Dock = DockStyle.Fill;
            listBorderWrap.BackColor = Color.FromArgb(13, 17, 24);
            listBorderWrap.Padding = new Padding(1);
            listBorderWrap.Paint += delegate(object s, PaintEventArgs pe)
            {
                using (Pen bp = new Pen(Color.FromArgb(38, 46, 62), 1f))
                {
                    pe.Graphics.DrawRectangle(bp, 0, 0, listBorderWrap.Width - 1, listBorderWrap.Height - 1);
                }
            };

            _listBox = new ListBox();
            _listBox.Dock = DockStyle.Fill;
            _listBox.BackColor = Color.FromArgb(13, 17, 24);
            _listBox.ForeColor = Color.FromArgb(224, 232, 240);
            _listBox.BorderStyle = BorderStyle.None;
            _listBox.Font = new Font("Microsoft YaHei UI", 8.3f);
            _listBox.DrawMode = DrawMode.OwnerDrawFixed;
            _listBox.ItemHeight = S(30);
            _listBox.IntegralHeight = false;
            _listBox.DrawItem += OnListDrawItem;
            _listBox.SelectedIndexChanged += delegate { SyncActionButtons(); };
            _listBox.DoubleClick += OnEditClick;
            _listBox.MouseDown += OnListMouseDown;
            _listBox.MouseUp += OnListMouseUp;
            _listBox.HandleCreated += delegate { NativeMethods.ApplyDarkScrollbar(_listBox.Handle); };

            _historyListBox = new ListBox();
            _historyListBox.Dock = DockStyle.Fill;
            _historyListBox.BackColor = Color.FromArgb(13, 17, 24);
            _historyListBox.ForeColor = Color.FromArgb(224, 232, 240);
            _historyListBox.BorderStyle = BorderStyle.None;
            _historyListBox.Font = new Font("Microsoft YaHei UI", 8.1f);
            _historyListBox.DrawMode = DrawMode.OwnerDrawFixed;
            _historyListBox.ItemHeight = S(30);
            _historyListBox.IntegralHeight = false;
            _historyListBox.Visible = false;
            _historyListBox.DrawItem += OnHistoryDrawItem;
            _historyListBox.SelectedIndexChanged += delegate { SyncActionButtons(); };
            _historyListBox.DoubleClick += OnRequeueHistoryClick;
            _historyListBox.HandleCreated += delegate { NativeMethods.ApplyDarkScrollbar(_historyListBox.Handle); };

            _emptyHintLabel = new Label();
            _emptyHintLabel.Dock = DockStyle.Fill;
            _emptyHintLabel.TextAlign = ContentAlignment.MiddleCenter;
            _emptyHintLabel.ForeColor = Color.FromArgb(110, 124, 144);
            _emptyHintLabel.BackColor = Color.FromArgb(13, 17, 24);
            _emptyHintLabel.Font = new Font("Microsoft YaHei UI", 8.3f);
            _emptyHintLabel.Text = "队列为空\n在下方输入回车入队，或直接拖文字到顶部刘海";

            listBorderWrap.Controls.Add(_listBox);
            listBorderWrap.Controls.Add(_historyListBox);
            listBorderWrap.Controls.Add(_emptyHintLabel);
            _emptyHintLabel.BringToFront();

            listHost.Controls.Add(listBorderWrap);

            Controls.Add(listHost);
            Controls.Add(_historyActionRow);
            Controls.Add(_queueActionRow);
            Controls.Add(inputRow);
            Controls.Add(tabRow);
            Controls.Add(modeRow);
            Controls.Add(headerRow);
            UpdateTabStyles();
        }

        private ModernRoundButton MakeBtn(string text, int width)
        {
            ModernRoundButton btn = new ModernRoundButton();
            btn.Text = text;
            btn.Width = width;
            btn.CornerRadius = S(6);
            return btn;
        }

        private static Panel MakeSpacer(DockStyle dock, int width)
        {
            Panel p = new Panel();
            p.Dock = dock;
            p.Width = width;
            p.BackColor = Color.Transparent;
            return p;
        }

        public void FocusQuickInput()
        {
            if (_quickInput != null && _quickInput.InnerTextBox.CanFocus)
            {
                _quickInput.InnerTextBox.Focus();
            }
        }

        public void SetStatusNote(string note, int ttlSeconds = 5)
        {
            _lastStatusNote = note ?? "";
            if (string.IsNullOrEmpty(_lastStatusNote))
            {
                _statusNoteExpireUtc = DateTime.MinValue;
            }
            else
            {
                _statusNoteExpireUtc = DateTime.UtcNow.AddSeconds(ttlSeconds > 0 ? ttlSeconds : 5);
            }
        }

        public void SwitchToHistoryTab()
        {
            SetActiveTab(true);
        }

        private void SetActiveTab(bool history)
        {
            _showingHistory = history;
            _listBox.Visible = !history;
            _historyListBox.Visible = history;
            _queueActionRow.Visible = !history;
            _historyActionRow.Visible = history;
            UpdateTabStyles();
            if (history) RefreshHistory(); else RefreshList();
        }

        private void UpdateTabStyles()
        {
            if (_btnTabQueue == null || _btnTabHistory == null) return;
            _btnTabQueue.FillNormal = !_showingHistory ? Color.FromArgb(20, 58, 52) : Color.FromArgb(24, 29, 40);
            _btnTabQueue.FillHover = !_showingHistory ? Color.FromArgb(26, 72, 64) : Color.FromArgb(34, 42, 56);
            _btnTabQueue.BorderColor = !_showingHistory ? Color.FromArgb(38, 108, 94) : Color.FromArgb(40, 48, 64);
            _btnTabQueue.ForeColor = !_showingHistory ? Color.FromArgb(110, 231, 183) : Color.FromArgb(148, 163, 184);

            _btnTabHistory.FillNormal = _showingHistory ? Color.FromArgb(20, 58, 52) : Color.FromArgb(24, 29, 40);
            _btnTabHistory.FillHover = _showingHistory ? Color.FromArgb(26, 72, 64) : Color.FromArgb(34, 42, 56);
            _btnTabHistory.BorderColor = _showingHistory ? Color.FromArgb(38, 108, 94) : Color.FromArgb(40, 48, 64);
            _btnTabHistory.ForeColor = _showingHistory ? Color.FromArgb(110, 231, 183) : Color.FromArgb(148, 163, 184);
        }

        public void RefreshList()
        {
            string selectedId = GetSelectedId();
            List<QueuedMessage> all = _store.GetSnapshot();
            if (string.IsNullOrEmpty(_searchFilter))
            {
                _items = all;
            }
            else
            {
                _items = new List<QueuedMessage>();
                for (int i = 0; i < all.Count; i++)
                {
                    if ((all[i].Text ?? "").IndexOf(_searchFilter, StringComparison.OrdinalIgnoreCase) >= 0)
                    {
                        _items.Add(all[i]);
                    }
                }
            }

            _listBox.BeginUpdate();
            _listBox.Items.Clear();
            for (int i = 0; i < _items.Count; i++)
            {
                _listBox.Items.Add(_items[i]);
            }
            _listBox.EndUpdate();

            if (!string.IsNullOrEmpty(selectedId))
            {
                for (int i = 0; i < _items.Count; i++)
                {
                    if (string.Equals(_items[i].Id, selectedId, StringComparison.Ordinal))
                    {
                        _listBox.SelectedIndex = i;
                        break;
                    }
                }
            }

            if (_listBox.SelectedIndex < 0 && _items.Count > 0)
            {
                _listBox.SelectedIndex = 0;
            }

            if (!_showingHistory)
            {
                _emptyHintLabel.Text = string.IsNullOrEmpty(_searchFilter)
                    ? "队列为空\n在下方输入回车入队，或直接拖文字到顶部刘海"
                    : "无匹配的队列任务";
                _emptyHintLabel.Visible = _items.Count == 0;
                if (_emptyHintLabel.Visible) _emptyHintLabel.BringToFront();
            }

            SyncModeControls();
            SyncActionButtons();
        }

        public void RefreshHistory()
        {
            List<SentHistoryEntry> all = _store.GetHistorySnapshot();
            if (string.IsNullOrEmpty(_searchFilter))
            {
                _historyItems = all;
            }
            else
            {
                _historyItems = new List<SentHistoryEntry>();
                for (int i = 0; i < all.Count; i++)
                {
                    if ((all[i].Title ?? "").IndexOf(_searchFilter, StringComparison.OrdinalIgnoreCase) >= 0
                        || (all[i].PushedCommit ?? "").IndexOf(_searchFilter, StringComparison.OrdinalIgnoreCase) >= 0
                        || (all[i].Text ?? "").IndexOf(_searchFilter, StringComparison.OrdinalIgnoreCase) >= 0)
                    {
                        _historyItems.Add(all[i]);
                    }
                }
            }

            _historyListBox.BeginUpdate();
            _historyListBox.Items.Clear();
            for (int i = 0; i < _historyItems.Count; i++)
            {
                _historyListBox.Items.Add(_historyItems[i]);
            }
            _historyListBox.EndUpdate();

            if (_historyListBox.SelectedIndex < 0 && _historyItems.Count > 0)
            {
                _historyListBox.SelectedIndex = 0;
            }

            if (_showingHistory)
            {
                _emptyHintLabel.Text = "暂无已发送历史记录";
                _emptyHintLabel.Visible = _historyItems.Count == 0;
                if (_emptyHintLabel.Visible) _emptyHintLabel.BringToFront();
            }
            SyncActionButtons();
        }

        private void SetStatusAccent(Color c)
        {
            if (_statusAccent != c)
            {
                _statusAccent = c;
                if (_statusDotBox != null) _statusDotBox.Invalidate();
            }
        }

        public void UpdateStatusText(bool dotBusy, bool isSending, string dotDetail, int idleCountdownSec = -1)
        {
            int count = _store.Count;
            if (isSending)
            {
                _statusLabel.Text = string.Format("队列 ({0}) · 正在发送...", count);
                _statusLabel.ForeColor = Color.FromArgb(110, 231, 183);
                SetStatusAccent(Color.FromArgb(52, 211, 153));
                return;
            }

            if (count == 0)
            {
                _statusLabel.Text = dotBusy
                    ? (string.IsNullOrEmpty(dotDetail) ? "队列 (0) · Dot 工作中" : ("队列 (0) · " + dotDetail))
                    : "队列 (0) · Dot 空闲";
                _statusLabel.ForeColor = Color.FromArgb(164, 178, 196);
                SetStatusAccent(dotBusy ? Color.FromArgb(72, 168, 255) : Color.FromArgb(22, 196, 148));
                return;
            }

            if (_store.IsPaused)
            {
                int rem = _store.GetRemainingSeconds();
                _statusLabel.Text = string.Format("队列 ({0}) · 已暂停 ({1})", count, FormatSeconds(rem));
                _statusLabel.ForeColor = Color.FromArgb(251, 191, 36);
                SetStatusAccent(Color.FromArgb(245, 166, 35));
                return;
            }

            if (!string.IsNullOrEmpty(_lastStatusNote))
            {
                if (_statusNoteExpireUtc != DateTime.MinValue && DateTime.UtcNow >= _statusNoteExpireUtc)
                {
                    _lastStatusNote = "";
                    _statusNoteExpireUtc = DateTime.MinValue;
                }
                else
                {
                    _statusLabel.Text = string.Format("队列 ({0}) · {1}", count, _lastStatusNote);
                    _statusLabel.ForeColor = Color.FromArgb(251, 191, 36);
                    SetStatusAccent(Color.FromArgb(245, 166, 35));
                    return;
                }
            }

            if (_store.IsSmartMode)
            {
                if (dotBusy)
                {
                    _statusLabel.Text = string.IsNullOrEmpty(dotDetail)
                        ? string.Format("队列 ({0}) · Dot 工作中", count)
                        : string.Format("队列 ({0}) · {1}", count, dotDetail);
                    _statusLabel.ForeColor = Color.FromArgb(125, 188, 255);
                    SetStatusAccent(Color.FromArgb(72, 168, 255));
                }
                else
                {
                    if (idleCountdownSec > 0)
                    {
                        _statusLabel.Text = string.Format("队列 ({0}) · 空闲缓冲 {1} 后发送", count, FormatSeconds(idleCountdownSec));
                    }
                    else
                    {
                        _statusLabel.Text = string.Format("队列 ({0}) · 空闲就绪，即将发送", count);
                    }
                    _statusLabel.ForeColor = Color.FromArgb(110, 231, 183);
                    SetStatusAccent(Color.FromArgb(46, 213, 155));
                }
            }
            else
            {
                int rem = _store.GetRemainingSeconds();
                _statusLabel.Text = string.Format("队列 ({0}) · 定时 {1} 后发送", count, FormatSeconds(rem));
                _statusLabel.ForeColor = Color.FromArgb(110, 231, 183);
                SetStatusAccent(Color.FromArgb(46, 213, 155));
            }
        }

        private void SyncModeControls()
        {
            if (_store.IsSmartMode)
            {
                _btnMode.Text = "空闲即发";
                _btnMode.FillNormal = Color.FromArgb(20, 58, 52);
                _btnMode.FillHover = Color.FromArgb(26, 74, 66);
                _btnMode.BorderColor = Color.FromArgb(38, 108, 94);
                _btnMode.ForeColor = Color.FromArgb(110, 231, 183);
                _stepInterval.Prefix = "兜底 ";
            }
            else
            {
                _btnMode.Text = "固定间隔";
                _btnMode.FillNormal = Color.FromArgb(28, 46, 74);
                _btnMode.FillHover = Color.FromArgb(36, 60, 96);
                _btnMode.BorderColor = Color.FromArgb(56, 88, 134);
                _btnMode.ForeColor = Color.FromArgb(147, 197, 253);
                _stepInterval.Prefix = "每隔 ";
            }

            _suppressIntervalEvent = true;
            _stepInterval.Value = _store.IntervalMinutes;
            _stepIdleBuffer.Value = _store.IdleBufferSeconds;
            _suppressIntervalEvent = false;

            _stepIdleBuffer.Visible = _store.IsSmartMode;

            _btnPauseResume.Text = _store.IsPaused ? "继续" : "暂停";
            if (_store.IsPaused)
            {
                _btnPauseResume.FillNormal = Color.FromArgb(16, 152, 118);
                _btnPauseResume.FillHover = Color.FromArgb(20, 178, 138);
                _btnPauseResume.BorderColor = Color.FromArgb(32, 186, 146);
                _btnPauseResume.ForeColor = Color.White;
            }
            else
            {
                _btnPauseResume.FillNormal = Color.FromArgb(30, 36, 48);
                _btnPauseResume.FillHover = Color.FromArgb(42, 50, 66);
                _btnPauseResume.BorderColor = Color.FromArgb(52, 62, 80);
                _btnPauseResume.ForeColor = Color.FromArgb(224, 232, 242);
            }
        }

        private void SyncActionButtons()
        {
            int idx = _listBox.SelectedIndex;
            bool hasSel = idx >= 0 && idx < _items.Count;
            _btnSendNow.Enabled = hasSel;
            _btnEdit.Enabled = hasSel;
            _btnDelete.Enabled = hasSel;
            _btnMoveTop.Enabled = hasSel && idx > 0;
            _btnMoveUp.Enabled = hasSel && idx > 0;
            _btnMoveDown.Enabled = hasSel && idx < _items.Count - 1;
            _btnClear.Enabled = _store.Count > 0;
            if (_btnRequeueHistory != null)
            {
                _btnRequeueHistory.Enabled = _historyListBox.SelectedIndex >= 0 && _historyListBox.SelectedIndex < _historyItems.Count;
            }
        }

        private string GetSelectedId()
        {
            int idx = _listBox.SelectedIndex;
            if (idx >= 0 && idx < _items.Count)
            {
                return _items[idx].Id;
            }
            return null;
        }

        private void OnListDrawItem(object sender, DrawItemEventArgs e)
        {
            if (e.Index < 0 || e.Index >= _items.Count) return;

            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            bool selected = (e.State & DrawItemState.Selected) == DrawItemState.Selected;
            Color bg = selected ? Color.FromArgb(22, 42, 46) : Color.FromArgb(13, 17, 24);
            using (SolidBrush b = new SolidBrush(bg))
            {
                g.FillRectangle(b, e.Bounds);
            }

            // Left emerald accent bar for selected item
            if (selected)
            {
                using (SolidBrush bar = new SolidBrush(Color.FromArgb(52, 211, 153)))
                {
                    g.FillRectangle(bar, e.Bounds.X, e.Bounds.Y + S(4), S(3), e.Bounds.Height - S(8));
                }
            }

            // Sleek index pill
            string idxStr = (e.Index + 1).ToString();
            RectangleF pillRect = new RectangleF(e.Bounds.X + S(9), e.Bounds.Y + S(6), S(24), e.Bounds.Height - S(12));
            using (GraphicsPath gp = DotOrbForm.CreateRoundedRect(pillRect, S(4)))
            using (SolidBrush pbg = new SolidBrush(selected ? Color.FromArgb(34, 86, 78) : Color.FromArgb(24, 30, 42)))
            {
                g.FillPath(pbg, gp);
            }
            TextRenderer.DrawText(
                g,
                idxStr,
                _listBox.Font,
                Rectangle.Round(pillRect),
                selected ? Color.FromArgb(110, 231, 183) : Color.FromArgb(138, 152, 172),
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix);

            QueuedMessage item = _items[e.Index];
            string preview = (item.Text ?? "").Replace("\r\n", " ").Replace("\n", " ").Replace("\r", " ").Trim();
            Color fg = selected ? Color.FromArgb(242, 248, 252) : Color.FromArgb(204, 214, 228);
            Rectangle textRect = new Rectangle(e.Bounds.X + S(39), e.Bounds.Y, e.Bounds.Width - S(46), e.Bounds.Height);
            TextRenderer.DrawText(
                g,
                preview,
                _listBox.Font,
                textRect,
                fg,
                TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);

            using (Pen sep = new Pen(Color.FromArgb(23, 29, 40), 1f))
            {
                g.DrawLine(sep, e.Bounds.Left + S(8), e.Bounds.Bottom - 1, e.Bounds.Right - S(8), e.Bounds.Bottom - 1);
            }
        }

        private void OnHistoryDrawItem(object sender, DrawItemEventArgs e)
        {
            if (e.Index < 0 || e.Index >= _historyItems.Count) return;

            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            bool selected = (e.State & DrawItemState.Selected) == DrawItemState.Selected;
            Color bg = selected ? Color.FromArgb(22, 42, 46) : Color.FromArgb(13, 17, 24);
            using (SolidBrush b = new SolidBrush(bg))
            {
                g.FillRectangle(b, e.Bounds);
            }
            if (selected)
            {
                using (SolidBrush bar = new SolidBrush(Color.FromArgb(52, 211, 153)))
                    g.FillRectangle(bar, e.Bounds.X, e.Bounds.Y + S(4), S(3), e.Bounds.Height - S(8));
            }

            SentHistoryEntry h = _historyItems[e.Index];
            string tStr = "";
            if (!string.IsNullOrEmpty(h.SentLocalTime))
            {
                tStr = h.SentLocalTime.Length >= 16 ? h.SentLocalTime.Substring(11, 5) : h.SentLocalTime;
            }
            string commitTag = !string.IsNullOrEmpty(h.PushedCommit) ? ("  ✓ " + h.PushedCommit) : "";
            string durTag = h.DurationSeconds > 0 ? (" · " + FormatSeconds(h.DurationSeconds)) : "";
            string line = string.Format("{0}  {1}{2}{3}", tStr, h.Title ?? "", commitTag, durTag);

            Color fg = !string.IsNullOrEmpty(h.PushedCommit)
                ? Color.FromArgb(110, 231, 183)
                : (selected ? Color.FromArgb(240, 248, 252) : Color.FromArgb(196, 208, 224));
            Rectangle textRect = new Rectangle(e.Bounds.X + S(10), e.Bounds.Y, e.Bounds.Width - S(18), e.Bounds.Height);
            TextRenderer.DrawText(
                g,
                line,
                _historyListBox.Font,
                textRect,
                fg,
                TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);

            using (Pen sep = new Pen(Color.FromArgb(23, 29, 40), 1f))
            {
                g.DrawLine(sep, e.Bounds.Left + S(8), e.Bounds.Bottom - 1, e.Bounds.Right - S(8), e.Bounds.Bottom - 1);
            }
        }

        private void OnListMouseDown(object sender, MouseEventArgs e)
        {
            if (e.Button != MouseButtons.Left || !string.IsNullOrEmpty(_searchFilter))
            {
                _dragStartIndex = -1;
                return;
            }
            _dragStartIndex = _listBox.IndexFromPoint(e.Location);
        }

        private void OnListMouseUp(object sender, MouseEventArgs e)
        {
            if (e.Button != MouseButtons.Left || _dragStartIndex < 0 || !string.IsNullOrEmpty(_searchFilter))
            {
                _dragStartIndex = -1;
                return;
            }
            int targetIdx = _listBox.IndexFromPoint(e.Location);
            int from = _dragStartIndex;
            _dragStartIndex = -1;
            if (targetIdx >= 0 && targetIdx != from && targetIdx < _items.Count)
            {
                _store.MoveItem(from, targetIdx);
            }
        }

        private void OnToggleModeClick(object sender, EventArgs e)
        {
            _lastStatusNote = "";
            _store.SetSendMode(_store.IsSmartMode ? "interval" : "smart");
        }

        private void OnIntervalChanged(object sender, EventArgs e)
        {
            if (_suppressIntervalEvent) return;
            _store.SetIntervalMinutes(_stepInterval.Value);
        }

        private void OnIdleBufferChanged(object sender, EventArgs e)
        {
            if (_suppressIntervalEvent) return;
            _store.SetIdleBufferSeconds(_stepIdleBuffer.Value);
        }

        private void OnPauseResumeClick(object sender, EventArgs e)
        {
            _lastStatusNote = "";
            _store.SetPaused(!_store.IsPaused);
        }

        private void OnClearClick(object sender, EventArgs e)
        {
            if (_store.Count == 0) return;
            DialogResult r = MessageBox.Show(
                FindForm(),
                string.Format("确定清空全部 {0} 条待发消息吗？", _store.Count),
                "清空发送队列",
                MessageBoxButtons.YesNo,
                MessageBoxIcon.Question);
            if (r == DialogResult.Yes)
            {
                _lastStatusNote = "";
                _store.ClearAll();
            }
        }

        private void OnQuickEnqueueClick(object sender, EventArgs e) { SubmitQuickInput(false); }
        private void OnTemplateEnqueueClick(object sender, EventArgs e) { SubmitQuickInput(true); }

        private void OnQuickInputKeyDown(object sender, KeyEventArgs e)
        {
            if (e.KeyCode == Keys.Enter && !e.Shift)
            {
                e.SuppressKeyPress = true;
                SubmitQuickInput(false);
            }
        }

        private void SubmitQuickInput(bool useTemplate)
        {
            string txt = _quickInput.InnerTextBox.Text;
            if (string.IsNullOrWhiteSpace(txt)) return;
            _lastStatusNote = "";
            if (useTemplate)
            {
                txt = MessageQueueStore.WrapWithSafeTemplate(txt, _config);
            }
            _store.Enqueue(txt);
            _quickInput.InnerTextBox.Clear();
            _quickInput.InnerTextBox.Focus();
            if (_showingHistory) SetActiveTab(false);
        }

        private void OnMoveTopClick(object sender, EventArgs e)
        {
            string id = GetSelectedId();
            if (!string.IsNullOrEmpty(id)) _store.MoveToTop(id);
        }

        private void OnRequeueHistoryClick(object sender, EventArgs e)
        {
            int idx = _historyListBox.SelectedIndex;
            if (idx < 0 || idx >= _historyItems.Count) return;
            SentHistoryEntry h = _historyItems[idx];
            if (!string.IsNullOrWhiteSpace(h.Text))
            {
                _store.Enqueue(h.Text);
                SetStatusNote("已重新入队：" + (h.Title ?? ""));
                SetActiveTab(false);
            }
        }

        private void OnSendNowClick(object sender, EventArgs e)
        {
            string id = GetSelectedId();
            if (string.IsNullOrEmpty(id)) return;
            _lastStatusNote = "";
            Action<string> handler = SendNowRequested;
            if (handler != null) handler(id);
        }

        private void OnEditClick(object sender, EventArgs e)
        {
            string id = GetSelectedId();
            if (string.IsNullOrEmpty(id)) return;
            QueuedMessage item = _store.GetById(id);
            if (item == null) return;

            string edited = ShowEditDialog(item.Text);
            if (edited != null)
            {
                _store.UpdateText(id, edited);
            }
        }

        private void OnMoveUpClick(object sender, EventArgs e)
        {
            string id = GetSelectedId();
            if (!string.IsNullOrEmpty(id)) _store.MoveUp(id);
        }

        private void OnMoveDownClick(object sender, EventArgs e)
        {
            string id = GetSelectedId();
            if (!string.IsNullOrEmpty(id)) _store.MoveDown(id);
        }

        private void OnDeleteClick(object sender, EventArgs e)
        {
            string id = GetSelectedId();
            if (!string.IsNullOrEmpty(id)) _store.RemoveById(id);
        }

        private string ShowEditDialog(string currentText)
        {
            using (Form dlg = new Form())
            {
                dlg.Text = "编辑队列消息";
                dlg.AutoScaleMode = AutoScaleMode.None;
                dlg.FormBorderStyle = FormBorderStyle.FixedDialog;
                dlg.StartPosition = FormStartPosition.CenterParent;
                dlg.MaximizeBox = false;
                dlg.MinimizeBox = false;
                dlg.ShowInTaskbar = false;
                Rectangle wa = Screen.FromPoint(Cursor.Position).WorkingArea;
                int dw = Math.Min(S(440), Math.Max(S(300), wa.Width - S(40)));
                int dh = Math.Min(S(240), Math.Max(S(180), wa.Height - S(60)));
                dlg.ClientSize = new Size(dw, dh);
                dlg.BackColor = Color.FromArgb(18, 22, 31);
                dlg.ForeColor = Color.FromArgb(230, 237, 243);
                dlg.TopMost = true;
                dlg.HandleCreated += delegate { NativeMethods.TryApplyWindows11Style(dlg.Handle); };

                TextBox tb = new TextBox();
                tb.Multiline = true;
                tb.ScrollBars = ScrollBars.Vertical;
                tb.AcceptsReturn = true;
                tb.Dock = DockStyle.Fill;
                tb.BackColor = Color.FromArgb(13, 17, 24);
                tb.ForeColor = Color.FromArgb(230, 237, 243);
                tb.BorderStyle = BorderStyle.FixedSingle;
                tb.Font = new Font("Microsoft YaHei UI", 9f);
                tb.Text = currentText ?? "";

                Panel wrap = new Panel();
                wrap.Dock = DockStyle.Fill;
                wrap.Padding = new Padding(S(12), S(12), S(12), S(6));
                wrap.Controls.Add(tb);

                Panel bottom = new Panel();
                bottom.Dock = DockStyle.Bottom;
                bottom.Height = S(42);
                bottom.Padding = new Padding(S(12), S(4), S(12), S(10));

                ModernRoundButton btnOk = MakeBtn("保存", S(72));
                btnOk.Dock = DockStyle.Right;
                btnOk.FillNormal = Color.FromArgb(16, 152, 118);
                btnOk.FillHover = Color.FromArgb(20, 178, 138);
                btnOk.ForeColor = Color.White;
                btnOk.Click += delegate
                {
                    if (string.IsNullOrWhiteSpace(tb.Text)) return;
                    dlg.DialogResult = DialogResult.OK;
                    dlg.Close();
                };

                ModernRoundButton btnCancel = MakeBtn("取消", S(62));
                btnCancel.Dock = DockStyle.Right;
                btnCancel.Click += delegate
                {
                    dlg.DialogResult = DialogResult.Cancel;
                    dlg.Close();
                };

                bottom.Controls.Add(btnCancel);
                bottom.Controls.Add(MakeSpacer(DockStyle.Right, S(6)));
                bottom.Controls.Add(btnOk);

                dlg.Controls.Add(wrap);
                dlg.Controls.Add(bottom);

                if (dlg.ShowDialog(FindForm()) == DialogResult.OK)
                {
                    return tb.Text.Trim();
                }
            }
            return null;
        }

        private static string FormatSeconds(int totalSeconds)
        {
            if (totalSeconds < 0) totalSeconds = 0;
            int m = totalSeconds / 60;
            int s = totalSeconds % 60;
            if (m >= 60)
            {
                int h = m / 60;
                m = m % 60;
                return string.Format("{0:D2}:{1:D2}:{2:D2}", h, m, s);
            }
            return string.Format("{0:D2}:{1:D2}", m, s);
        }
    }
}
