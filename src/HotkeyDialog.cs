using System;
using System.Drawing;
using System.Windows.Forms;

namespace DotFloatChat
{
    internal sealed class HotkeyDialog : Form
    {
        private readonly float _dpiScale;
        private readonly TextBox _tbToggle;
        private readonly TextBox _tbQuick;

        public uint ToggleMod { get; private set; }
        public uint ToggleKey { get; private set; }
        public uint QuickMod { get; private set; }
        public uint QuickKey { get; private set; }

        public HotkeyDialog(uint toggleMod, uint toggleKey, uint quickMod, uint quickKey, float dpiScale)
        {
            _dpiScale = dpiScale < 1.0f ? 1.0f : dpiScale;
            ToggleMod = toggleMod;
            ToggleKey = toggleKey;
            QuickMod = quickMod;
            QuickKey = quickKey;

            Text = "自定义全局快捷键";
            AutoScaleMode = AutoScaleMode.None;
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = false;
            MinimizeBox = false;
            StartPosition = FormStartPosition.CenterParent;
            TopMost = true;
            BackColor = Color.FromArgb(22, 26, 33);
            ForeColor = Color.FromArgb(230, 237, 243);
            Font = new Font("Microsoft YaHei UI", 9f);

            Rectangle wa = Screen.FromPoint(Cursor.Position).WorkingArea;
            int targetW = Math.Min(S(380), Math.Max(S(300), wa.Width - S(40)));
            int targetH = Math.Min(S(204), Math.Max(S(180), wa.Height - S(60)));
            ClientSize = new Size(targetW, targetH);

            int pad = S(16);
            int lblW = S(132);
            int boxX = pad + lblW + S(4);
            int boxW = Math.Max(S(130), targetW - boxX - pad);

            Label lblHint = new Label();
            lblHint.Text = "点击输入框后，直接按下组合键（需含 Ctrl / Alt / Shift）：";
            lblHint.ForeColor = Color.FromArgb(160, 172, 188);
            lblHint.Location = new Point(pad, S(14));
            lblHint.Size = new Size(targetW - pad * 2, S(24));
            Controls.Add(lblHint);

            Label lbl1 = new Label();
            lbl1.Text = "呼出 / 收起窗口：";
            lbl1.Location = new Point(pad, S(54));
            lbl1.Size = new Size(lblW, S(24));
            lbl1.TextAlign = ContentAlignment.MiddleLeft;
            Controls.Add(lbl1);

            _tbToggle = MakeHotkeyBox(boxX, S(52), boxW, NativeMethods.FormatHotkey(ToggleMod, ToggleKey));
            _tbToggle.KeyDown += delegate(object s, KeyEventArgs e)
            {
                CaptureHotkey(e, true);
            };
            Controls.Add(_tbToggle);

            Label lbl2 = new Label();
            lbl2.Text = "剪贴板直达 Dot：";
            lbl2.Location = new Point(pad, S(96));
            lbl2.Size = new Size(lblW, S(24));
            lbl2.TextAlign = ContentAlignment.MiddleLeft;
            Controls.Add(lbl2);

            _tbQuick = MakeHotkeyBox(boxX, S(94), boxW, NativeMethods.FormatHotkey(QuickMod, QuickKey));
            _tbQuick.KeyDown += delegate(object s, KeyEventArgs e)
            {
                CaptureHotkey(e, false);
            };
            Controls.Add(_tbQuick);

            int btnY = targetH - S(48);
            Button btnReset = MakeDialogButton("恢复默认", pad, btnY, S(88), Color.FromArgb(40, 46, 58));
            btnReset.Click += delegate
            {
                ToggleMod = NativeMethods.MOD_ALT | NativeMethods.MOD_SHIFT;
                ToggleKey = (uint)Keys.D;
                QuickMod = NativeMethods.MOD_ALT | NativeMethods.MOD_SHIFT;
                QuickKey = (uint)Keys.Q;
                _tbToggle.Text = NativeMethods.FormatHotkey(ToggleMod, ToggleKey);
                _tbQuick.Text = NativeMethods.FormatHotkey(QuickMod, QuickKey);
            };
            Controls.Add(btnReset);

            int okW = S(78);
            int cancelW = S(74);
            int okX = targetW - pad - okW;
            int cancelX = okX - S(10) - cancelW;

            Button btnCancel = MakeDialogButton("取消", cancelX, btnY, cancelW, Color.FromArgb(40, 46, 58));
            btnCancel.DialogResult = DialogResult.Cancel;
            Controls.Add(btnCancel);

            Button btnOk = MakeDialogButton("保存", okX, btnY, okW, Color.FromArgb(16, 163, 127));
            btnOk.DialogResult = DialogResult.OK;
            Controls.Add(btnOk);

            AcceptButton = btnOk;
            CancelButton = btnCancel;
        }

        private int S(int px)
        {
            return (int)Math.Round(px * _dpiScale);
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            NativeMethods.TryApplyWindows11Style(Handle);
        }

        private TextBox MakeHotkeyBox(int x, int y, int w, string initialText)
        {
            TextBox tb = new TextBox();
            tb.Location = new Point(x, y);
            tb.Size = new Size(w, S(26));
            tb.ReadOnly = true;
            tb.BackColor = Color.FromArgb(14, 16, 21);
            tb.ForeColor = Color.FromArgb(82, 224, 175);
            tb.BorderStyle = BorderStyle.FixedSingle;
            tb.TextAlign = HorizontalAlignment.Center;
            tb.Text = initialText;
            return tb;
        }

        private Button MakeDialogButton(string text, int x, int y, int w, Color bg)
        {
            Button btn = new Button();
            btn.Text = text;
            btn.Location = new Point(x, y);
            btn.Size = new Size(w, S(30));
            btn.FlatStyle = FlatStyle.Flat;
            btn.FlatAppearance.BorderSize = 0;
            btn.BackColor = bg;
            btn.ForeColor = Color.White;
            btn.Cursor = Cursors.Hand;
            return btn;
        }

        private void CaptureHotkey(KeyEventArgs e, bool isToggle)
        {
            e.SuppressKeyPress = true;
            e.Handled = true;

            Keys key = e.KeyCode;
            if (key == Keys.ControlKey || key == Keys.ShiftKey || key == Keys.Menu
                || key == Keys.LWin || key == Keys.RWin || key == Keys.None)
            {
                return;
            }

            uint mods = 0;
            if (e.Control) mods |= NativeMethods.MOD_CONTROL;
            if (e.Alt) mods |= NativeMethods.MOD_ALT;
            if (e.Shift) mods |= NativeMethods.MOD_SHIFT;
            if (mods == 0)
            {
                return; // Require at least one modifier key so normal typing isn't hijacked
            }

            if (isToggle)
            {
                ToggleMod = mods;
                ToggleKey = (uint)key;
                _tbToggle.Text = NativeMethods.FormatHotkey(mods, (uint)key);
            }
            else
            {
                QuickMod = mods;
                QuickKey = (uint)key;
                _tbQuick.Text = NativeMethods.FormatHotkey(mods, (uint)key);
            }
        }
    }
}
