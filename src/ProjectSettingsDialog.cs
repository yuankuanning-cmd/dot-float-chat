using System;
using System.Drawing;
using System.Windows.Forms;

namespace DotFloatChat
{
    internal sealed class ProjectSettingsDialog : Form
    {
        private readonly float _dpiScale;
        private readonly ComboBox _cbProfile;
        private readonly TextBox _tbWorkDir;
        private readonly TextBox _tbBranch;
        private readonly TextBox _tbNotesPath;
        private readonly TextBox _tbOpenIssuesDir;
        private readonly TextBox _tbCustomTemplate;

        public string WorkflowProfile { get; private set; }
        public string ProjectWorkDir { get; private set; }
        public string ProjectBranch { get; private set; }
        public string ProjectNotesPath { get; private set; }
        public string ProjectOpenIssuesDir { get; private set; }
        public string CustomTemplate { get; private set; }

        public ProjectSettingsDialog(AppConfig config, float dpiScale)
        {
            _dpiScale = dpiScale < 1.0f ? 1.0f : dpiScale;
            WorkflowProfile = config.WorkflowProfile;
            ProjectWorkDir = config.ProjectWorkDir;
            ProjectBranch = config.ProjectBranch;
            ProjectNotesPath = config.ProjectNotesPath;
            ProjectOpenIssuesDir = config.ProjectOpenIssuesDir;
            CustomTemplate = config.CustomTemplate;

            Text = "工作模式与模板设置";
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
            int targetW = Math.Min(S(480), Math.Max(S(340), wa.Width - S(40)));
            int targetH = Math.Min(S(444), Math.Max(S(320), wa.Height - S(60)));
            ClientSize = new Size(targetW, targetH);
            AutoScroll = true;

            int pad = S(16);
            int labelW = S(104);
            int boxX = pad + labelW + S(4);
            int boxW = Math.Max(S(180), targetW - boxX - pad);
            int fullW = targetW - pad * 2;
            int y = S(14);

            Controls.Add(MakeLabel("工作模式：", pad, y + S(3), labelW));

            _cbProfile = new ComboBox();
            _cbProfile.DropDownStyle = ComboBoxStyle.DropDownList;
            _cbProfile.Location = new Point(boxX, y);
            _cbProfile.Size = new Size(boxW, S(26));
            _cbProfile.BackColor = Color.FromArgb(14, 16, 21);
            _cbProfile.ForeColor = Color.FromArgb(230, 237, 243);
            _cbProfile.FlatStyle = FlatStyle.Flat;
            _cbProfile.Items.Add("通用协作模式（文档 / 调研 / 通用任务，完工标记 DONE:）");
            _cbProfile.Items.Add("代码仓库模式（Git 自动提交推送，完工标记 PUSHED:）");
            _cbProfile.SelectedIndex = string.Equals(WorkflowProfile, "git", StringComparison.OrdinalIgnoreCase) ? 1 : 0;
            _cbProfile.SelectedIndexChanged += delegate { SyncGitFieldStates(); };
            Controls.Add(_cbProfile);

            y += S(38);
            Label lblGitHint = new Label();
            lblGitHint.Text = "以下 4 项仅在「代码仓库模式」下生效（留空则使用通用表述）：";
            lblGitHint.ForeColor = Color.FromArgb(148, 163, 184);
            lblGitHint.Location = new Point(pad, y);
            lblGitHint.Size = new Size(fullW, S(20));
            Controls.Add(lblGitHint);

            y += S(24);
            Controls.Add(MakeLabel("工作目录：", pad, y + S(3), labelW));
            _tbWorkDir = MakeBox(boxX, y, boxW, ProjectWorkDir ?? "");
            Controls.Add(_tbWorkDir);

            y += S(32);
            Controls.Add(MakeLabel("Git 分支名：", pad, y + S(3), labelW));
            _tbBranch = MakeBox(boxX, y, boxW, ProjectBranch ?? "");
            Controls.Add(_tbBranch);

            y += S(32);
            Controls.Add(MakeLabel("工作记录路径：", pad, y + S(3), labelW));
            _tbNotesPath = MakeBox(boxX, y, boxW, ProjectNotesPath ?? "");
            Controls.Add(_tbNotesPath);

            y += S(32);
            Controls.Add(MakeLabel("遗留问题目录：", pad, y + S(3), labelW));
            _tbOpenIssuesDir = MakeBox(boxX, y, boxW, string.IsNullOrWhiteSpace(ProjectOpenIssuesDir) ? "docs/open-issues" : ProjectOpenIssuesDir);
            Controls.Add(_tbOpenIssuesDir);

            y += S(38);
            Label lblTpl = new Label();
            lblTpl.Text = "自定义「套模板」正文（选填；留空按模式自动生成，可用 {TITLE} / {BODY}）：";
            lblTpl.ForeColor = Color.FromArgb(148, 163, 184);
            lblTpl.Location = new Point(pad, y);
            lblTpl.Size = new Size(fullW, S(20));
            Controls.Add(lblTpl);

            y += S(22);
            int tplH = Math.Max(S(80), targetH - y - S(58));
            _tbCustomTemplate = new TextBox();
            _tbCustomTemplate.Multiline = true;
            _tbCustomTemplate.ScrollBars = ScrollBars.Vertical;
            _tbCustomTemplate.Location = new Point(pad, y);
            _tbCustomTemplate.Size = new Size(fullW, tplH);
            _tbCustomTemplate.BackColor = Color.FromArgb(14, 16, 21);
            _tbCustomTemplate.ForeColor = Color.FromArgb(228, 236, 246);
            _tbCustomTemplate.BorderStyle = BorderStyle.FixedSingle;
            _tbCustomTemplate.Font = new Font("Microsoft YaHei UI", 8.5f);
            _tbCustomTemplate.Text = CustomTemplate ?? "";
            Controls.Add(_tbCustomTemplate);

            y += tplH + S(14);
            Button btnReset = MakeDialogButton("恢复通用默认", pad, y, S(112), Color.FromArgb(40, 46, 58));
            btnReset.Click += delegate
            {
                _cbProfile.SelectedIndex = 0;
                _tbWorkDir.Text = "";
                _tbBranch.Text = "";
                _tbNotesPath.Text = "";
                _tbOpenIssuesDir.Text = "docs/open-issues";
                _tbCustomTemplate.Text = "";
                SyncGitFieldStates();
            };
            Controls.Add(btnReset);

            int okW = S(82);
            int cancelW = S(78);
            int okX = targetW - pad - okW;
            int cancelX = okX - S(10) - cancelW;

            Button btnCancel = MakeDialogButton("取消", cancelX, y, cancelW, Color.FromArgb(40, 46, 58));
            btnCancel.DialogResult = DialogResult.Cancel;
            Controls.Add(btnCancel);

            Button btnOk = MakeDialogButton("保存", okX, y, okW, Color.FromArgb(16, 163, 127));
            btnOk.Click += delegate
            {
                WorkflowProfile = _cbProfile.SelectedIndex == 1 ? "git" : "general";
                ProjectWorkDir = (_tbWorkDir.Text ?? "").Trim();
                ProjectBranch = (_tbBranch.Text ?? "").Trim();
                ProjectNotesPath = (_tbNotesPath.Text ?? "").Trim();
                ProjectOpenIssuesDir = (_tbOpenIssuesDir.Text ?? "").Trim();
                if (string.IsNullOrWhiteSpace(ProjectOpenIssuesDir)) ProjectOpenIssuesDir = "docs/open-issues";
                CustomTemplate = (_tbCustomTemplate.Text ?? "").Trim();
                DialogResult = DialogResult.OK;
                Close();
            };
            Controls.Add(btnOk);

            CancelButton = btnCancel;
            SyncGitFieldStates();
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

        private void SyncGitFieldStates()
        {
            bool isGit = _cbProfile.SelectedIndex == 1;
            _tbWorkDir.Enabled = isGit;
            _tbBranch.Enabled = isGit;
            _tbNotesPath.Enabled = isGit;
            _tbOpenIssuesDir.Enabled = isGit;
        }

        private Label MakeLabel(string text, int x, int y, int w)
        {
            Label lbl = new Label();
            lbl.Text = text;
            lbl.Location = new Point(x, y);
            lbl.Size = new Size(w, S(22));
            lbl.ForeColor = Color.FromArgb(214, 224, 236);
            return lbl;
        }

        private TextBox MakeBox(int x, int y, int w, string value)
        {
            TextBox tb = new TextBox();
            tb.Location = new Point(x, y);
            tb.Size = new Size(w, S(24));
            tb.BackColor = Color.FromArgb(14, 16, 21);
            tb.ForeColor = Color.FromArgb(230, 237, 243);
            tb.BorderStyle = BorderStyle.FixedSingle;
            tb.Text = value;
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
    }
}
