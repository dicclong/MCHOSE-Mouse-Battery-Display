using System;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Windows.Forms;

// 1.2.0-beta.2：独立设置面板。常用操作集中呈现，进阶选项（刷新周期、诊断、详情、主题）按需展开。
internal sealed class SettingsForm : Form
{
    private readonly MainForm owner;
    private readonly Label lblTitle = new Label();
    private readonly Label lblGeneral = new Label();
    private readonly Label lblNotify = new Label();
    private readonly Label lblRefresh = new Label();
    private readonly Label lblHistory = new Label();
    internal readonly CheckBox cbHistory = new CheckBox();
    internal readonly Button btnHistory = new Button();
    internal readonly CheckBox cbStartup = new CheckBox();
    internal readonly CheckBox cbStartupHidden = new CheckBox();
    internal readonly CheckBox cbCloseToTray = new CheckBox();
    internal readonly CheckBox cbLow20 = new CheckBox();
    internal readonly CheckBox cbLow10 = new CheckBox();
    internal readonly CheckBox cbLow5 = new CheckBox();
    internal readonly CheckBox cbFull = new CheckBox();
    internal readonly CheckBox cbSmart = new CheckBox();
    internal readonly CheckBox cbRealtime = new CheckBox();
    internal readonly Button btnAdvanced = new Button();
    internal readonly Panel advancedPanel = new Panel();
    private readonly Label lblPeriod = new Label();
    internal readonly CheckBox cbCustom = new CheckBox();
    internal readonly NumericUpDown numSeconds = new NumericUpDown();
    private readonly Label lblSecondsHint = new Label();
    private readonly Label lblPeriodHint = new Label();
    private readonly Label lblDiag = new Label();
    internal readonly Button btnDetails = new Button();
    internal readonly Button btnLogs = new Button();
    internal readonly Button btnCopyDiag = new Button();
    private readonly Label lblTheme = new Label();
    internal readonly ComboBox cboTheme = new ComboBox();
    private readonly Label lblThemeHint = new Label();
    internal readonly Button btnReset = new Button();
    internal readonly Button btnCancel = new Button();
    internal readonly Button btnOk = new Button();
    private bool advancedExpanded;

    internal bool AdvancedExpanded { get { return advancedExpanded; } }

    public SettingsForm(MainForm owner)
    {
        this.owner = owner;
        Text = "设置 · " + BuildInfo.Number;
        StartPosition = FormStartPosition.CenterParent;
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = false;
        MinimizeBox = false;
        ShowInTaskbar = false;
        KeyPreview = true;
        AutoScaleDimensions = new SizeF(96, 96);
        AutoScaleMode = AutoScaleMode.Dpi;
        BackColor = Theme.Bg;
        ForeColor = Theme.TextMain;
        Font = MainForm.MakeFont(9F, FontStyle.Regular);

        lblTitle.Text = "设置";
        lblTitle.Font = MainForm.MakeFont(15F, FontStyle.Bold);
        lblTitle.ForeColor = Theme.TextMain;
        Controls.Add(lblTitle);

        StyleSection(lblGeneral, "常规");
        StyleSection(lblNotify, "通知");
        StyleSection(lblRefresh, "刷新");
        StyleSection(lblHistory, "电量历史");
        Controls.Add(lblGeneral);
        Controls.Add(lblNotify);
        Controls.Add(lblRefresh);
        Controls.Add(lblHistory);

        StyleCheck(cbStartup, "开机自动启动");
        StyleCheck(cbStartupHidden, "启动时隐藏主窗口");
        StyleCheck(cbCloseToTray, "关闭窗口时常驻托盘");
        StyleCheck(cbLow20, "20% 低电量提醒");
        StyleCheck(cbLow10, "10% 电量不足提醒");
        StyleCheck(cbLow5, "5% 紧急提醒");
        StyleCheck(cbFull, "充满电量提醒");
        StyleCheck(cbSmart, "智能自动刷新");
        StyleCheck(cbRealtime, "实时设备监听");
        StyleCheck(cbHistory, "记录电量历史（保留最近 7 天）");
        btnHistory.Text = "查看电量历史…";
        btnHistory.FlatStyle = FlatStyle.Flat;
        btnHistory.FlatAppearance.BorderSize = 1;
        btnHistory.FlatAppearance.BorderColor = Theme.Border;
        btnHistory.BackColor = Theme.Card;
        btnHistory.ForeColor = Theme.TextMain;
        btnHistory.Font = MainForm.MakeFont(9F, FontStyle.Regular);
        btnHistory.Cursor = Cursors.Hand;
        btnHistory.Click += (s, e) => owner.ShowHistory();
        Controls.Add(cbHistory);
        Controls.Add(btnHistory);
        Controls.Add(cbStartup);
        Controls.Add(cbStartupHidden);
        Controls.Add(cbCloseToTray);
        Controls.Add(cbLow20);
        Controls.Add(cbLow10);
        Controls.Add(cbLow5);
        Controls.Add(cbFull);
        Controls.Add(cbSmart);
        Controls.Add(cbRealtime);

        btnAdvanced.Text = "高级选项 ▾";
        btnAdvanced.FlatStyle = FlatStyle.Flat;
        btnAdvanced.FlatAppearance.BorderSize = 0;
        btnAdvanced.BackColor = Theme.Bg;
        btnAdvanced.ForeColor = Theme.Accent;
        btnAdvanced.Font = MainForm.MakeFont(9F, FontStyle.Bold);
        btnAdvanced.TextAlign = ContentAlignment.MiddleLeft;
        btnAdvanced.Cursor = Cursors.Hand;
        btnAdvanced.Click += OnAdvancedToggle;
        Controls.Add(btnAdvanced);

        advancedPanel.BackColor = Theme.Bg;
        advancedPanel.Visible = false;
        Controls.Add(advancedPanel);
        StyleSection(lblPeriod, "刷新周期");
        advancedPanel.Controls.Add(lblPeriod);
        StyleCheck(cbCustom, "自定义刷新周期");
        cbCustom.CheckedChanged += (s, e) => { numSeconds.Enabled = cbCustom.Checked; };
        advancedPanel.Controls.Add(cbCustom);
        numSeconds.Minimum = RefreshPolicy.MinCustomSeconds;
        numSeconds.Maximum = RefreshPolicy.MaxCustomSeconds;
        numSeconds.Value = 30;
        numSeconds.Enabled = false;
        numSeconds.BackColor = Theme.Card;
        numSeconds.ForeColor = Theme.TextMain;
        numSeconds.BorderStyle = BorderStyle.FixedSingle;
        advancedPanel.Controls.Add(numSeconds);
        StyleHint(lblSecondsHint, "秒（3–3600）");
        advancedPanel.Controls.Add(lblSecondsHint);
        StyleHint(lblPeriodHint, "关闭时使用智能间隔；自定义周期仍由统一调度器执行，保留单轮在途与失败退避。");
        advancedPanel.Controls.Add(lblPeriodHint);

        StyleSection(lblDiag, "诊断");
        advancedPanel.Controls.Add(lblDiag);
        StyleButton(btnDetails, "设备详情", false);
        btnDetails.Click += (s, e) => owner.ShowDetails();
        StyleButton(btnLogs, "打开日志目录", false);
        btnLogs.Click += OnOpenLogs;
        StyleButton(btnCopyDiag, "复制诊断信息", false);
        btnCopyDiag.Click += OnCopyDiagnostics;
        advancedPanel.Controls.Add(btnDetails);
        advancedPanel.Controls.Add(btnLogs);
        advancedPanel.Controls.Add(btnCopyDiag);

        StyleSection(lblTheme, "主题");
        advancedPanel.Controls.Add(lblTheme);
        cboTheme.DropDownStyle = ComboBoxStyle.DropDownList;
        cboTheme.FlatStyle = FlatStyle.Flat;
        cboTheme.BackColor = Theme.Card;
        cboTheme.ForeColor = Theme.TextMain;
        cboTheme.Items.Add("深色");
        cboTheme.Items.Add("浅色");
        advancedPanel.Controls.Add(cboTheme);
        StyleHint(lblThemeHint, "同时应用于主窗口与设置面板");
        advancedPanel.Controls.Add(lblThemeHint);

        StyleButton(btnReset, "恢复默认", false);
        btnReset.Click += OnResetDefaults;
        StyleButton(btnCancel, "取消", false);
        btnCancel.Click += (s, e) => { DialogResult = DialogResult.Cancel; Close(); };
        StyleButton(btnOk, "确定", true);
        btnOk.Click += OnOk;
        Controls.Add(btnReset);
        Controls.Add(btnCancel);
        Controls.Add(btnOk);
        AcceptButton = btnOk;
        CancelButton = btnCancel;

        LoadControlsFrom(owner.SettingsSnapshot(), owner.StartupEnabled());
        LayoutControls();
    }

    private void StyleSection(Label label, string text)
    {
        label.Text = text;
        label.Font = MainForm.MakeFont(8.5F, FontStyle.Bold);
        label.ForeColor = Theme.TextSub;
        label.AutoSize = false;
        label.BackColor = Theme.Bg;
    }

    private void StyleHint(Label label, string text)
    {
        label.Text = text;
        label.Font = MainForm.MakeFont(7.5F, FontStyle.Regular);
        label.ForeColor = Theme.TextSub;
        label.AutoSize = false;
        label.BackColor = Theme.Bg;
    }

    private void StyleCheck(CheckBox box, string text)
    {
        box.Text = text;
        box.AutoSize = false;
        box.BackColor = Theme.Bg;
        box.ForeColor = Theme.TextMain;
        box.Font = MainForm.MakeFont(9F, FontStyle.Regular);
    }

    private void StyleButton(Button button, string text, bool primary)
    {
        button.Text = text;
        button.FlatStyle = FlatStyle.Flat;
        button.FlatAppearance.BorderSize = primary ? 0 : 1;
        button.FlatAppearance.BorderColor = Theme.Border;
        button.BackColor = primary ? Theme.Accent : Theme.Card;
        button.ForeColor = primary ? Theme.AccentText : Theme.TextMain;
        button.Font = MainForm.MakeFont(9F, primary ? FontStyle.Bold : FontStyle.Regular);
        button.Cursor = Cursors.Hand;
    }

    internal void LoadControlsFrom(AppSettings s, bool startupEnabled)
    {
        cbStartup.Checked = startupEnabled;
        cbStartupHidden.Checked = s.startupHidden;
        cbCloseToTray.Checked = s.closeToTray;
        cbLow20.Checked = s.notifications.low20;
        cbLow10.Checked = s.notifications.low10;
        cbLow5.Checked = s.notifications.low5;
        cbFull.Checked = s.notifications.fullyCharged;
        cbSmart.Checked = s.smartRefresh;
        cbRealtime.Checked = s.realTimeListener;
        cbHistory.Checked = s.historyEnabled;
        cbCustom.Checked = s.customRefreshSeconds > 0;
        numSeconds.Enabled = cbCustom.Checked;
        int value = s.customRefreshSeconds > 0 ? s.customRefreshSeconds : 30;
        if (value < numSeconds.Minimum) value = (int)numSeconds.Minimum;
        if (value > numSeconds.Maximum) value = (int)numSeconds.Maximum;
        numSeconds.Value = value;
        cboTheme.SelectedIndex = string.Equals(s.theme, "light", StringComparison.OrdinalIgnoreCase) ? 1 : 0;
    }

    internal AppSettings ReadDraftFromControls()
    {
        AppSettings draft = owner.SettingsSnapshot();
        draft.startupHidden = cbStartupHidden.Checked;
        draft.closeToTray = cbCloseToTray.Checked;
        draft.smartRefresh = cbSmart.Checked;
        draft.realTimeListener = cbRealtime.Checked;
        draft.historyEnabled = cbHistory.Checked;
        draft.notifications.low20 = cbLow20.Checked;
        draft.notifications.low10 = cbLow10.Checked;
        draft.notifications.low5 = cbLow5.Checked;
        draft.notifications.fullyCharged = cbFull.Checked;
        draft.customRefreshSeconds = cbCustom.Checked ? (int)numSeconds.Value : 0;
        draft.theme = cboTheme.SelectedIndex == 1 ? "light" : "dark";
        return draft;
    }

    private void LayoutControls()
    {
        const int x = 24;
        const int width = 432;
        int y = 16;
        lblTitle.SetBounds(x, y, width, 34);
        y += 42;

        lblGeneral.SetBounds(x, y, width, 20);
        y += 26;
        int[] generalY = PlaceChecks(y, 28, cbStartup, cbStartupHidden, cbCloseToTray);
        y = generalY[generalY.Length - 1] + 28;

        lblNotify.SetBounds(x, y, width, 20);
        y += 26;
        int[] notifyY = PlaceChecks(y, 28, cbLow20, cbLow10, cbLow5, cbFull);
        y = notifyY[notifyY.Length - 1] + 28;

        lblRefresh.SetBounds(x, y, width, 20);
        y += 26;
        int[] refreshY = PlaceChecks(y, 28, cbSmart, cbRealtime);
        y = refreshY[refreshY.Length - 1] + 28;

        lblHistory.SetBounds(x, y, width, 20);
        y += 26;
        cbHistory.SetBounds(x, y, 300, 24);
        btnHistory.SetBounds(x + width - 116, y - 3, 116, 30);
        y += 34;

        btnAdvanced.SetBounds(x, y, 160, 28);
        y += 32;

        advancedPanel.Visible = advancedExpanded;
        if (advancedExpanded)
        {
            int panelHeight = LayoutAdvancedPanel();
            advancedPanel.SetBounds(x, y, width, panelHeight);
            y += panelHeight + 8;
        }

        int buttonY = y + 4;
        btnReset.SetBounds(x, buttonY, 110, 34);
        btnCancel.SetBounds(x + width - 96 - 10 - 96, buttonY, 96, 34);
        btnOk.SetBounds(x + width - 96, buttonY, 96, 34);
        ClientSize = new Size(width + x * 2, buttonY + 34 + 18);
    }

    private static int[] PlaceChecks(int startY, int step, params CheckBox[] boxes)
    {
        int[] placed = new int[boxes.Length];
        int y = startY;
        foreach (CheckBox box in boxes)
        {
            box.SetBounds(24, y, 432, 24);
            placed[Array.IndexOf(boxes, box)] = y;
            y += step;
        }
        return placed;
    }

    private int LayoutAdvancedPanel()
    {
        const int panelWidth = 432;
        int y = 0;
        lblPeriod.SetBounds(0, y, panelWidth, 20);
        y += 26;
        cbCustom.SetBounds(0, y + 2, 132, 24);
        numSeconds.SetBounds(138, y, 72, 24);
        lblSecondsHint.SetBounds(216, y + 2, 180, 20);
        y += 28;
        lblPeriodHint.SetBounds(0, y, panelWidth, 20);
        y += 28;

        lblDiag.SetBounds(0, y, panelWidth, 20);
        y += 26;
        btnDetails.SetBounds(0, y, 126, 30);
        btnLogs.SetBounds(134, y, 132, 30);
        btnCopyDiag.SetBounds(274, y, 144, 30);
        y += 42;

        lblTheme.SetBounds(0, y + 2, 52, 20);
        cboTheme.SetBounds(56, y, 120, 24);
        lblThemeHint.SetBounds(188, y + 2, 244, 20);
        y += 34;
        return y;
    }

    private void OnAdvancedToggle(object sender, EventArgs e)
    {
        advancedExpanded = !advancedExpanded;
        btnAdvanced.Text = advancedExpanded ? "收起高级选项 ▴" : "高级选项 ▾";
        LayoutControls();
    }

    private void OnResetDefaults(object sender, EventArgs e)
    {
        LoadControlsFrom(new AppSettings(), false);
    }

    private void OnOpenLogs(object sender, EventArgs e)
    {
        try
        {
            string dir = AppLog.DirectoryPath;
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
            Process.Start("explorer.exe", "\"" + dir + "\"");
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, ex.Message, "无法打开日志目录", MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
    }

    private void OnCopyDiagnostics(object sender, EventArgs e)
    {
        try
        {
            Clipboard.SetText(owner.BuildDiagnosticText());
            btnCopyDiag.Text = "已复制";
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, ex.Message, "无法复制诊断信息", MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
    }

    private void OnOk(object sender, EventArgs e)
    {
        AppSettings draft = ReadDraftFromControls();
        string error;
        if (!owner.ApplySettings(draft, cbStartup.Checked, out error))
        {
            MessageBox.Show(this, string.IsNullOrEmpty(error) ? "无法保存设置" : error, "设置", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return;
        }
        DialogResult = DialogResult.OK;
        Close();
    }
}