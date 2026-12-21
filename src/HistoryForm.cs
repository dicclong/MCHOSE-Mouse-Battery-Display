using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Globalization;
using System.Windows.Forms;

// 1.2.0-beta.3：电量历史查看器——七日趋势、上次充满、可记录使用时长、日均耗电与续航估算范围。
internal sealed class HistoryForm : Form
{
    private readonly MainForm owner;
    private readonly ComboBox cboDevice = new ComboBox();
    private readonly Label lblSummary = new Label();
    private readonly Panel chartPanel = new Panel();
    private readonly Label lblEmpty = new Label();
    private readonly Label lblHint = new Label();
    private readonly Button btnClose = new Button();
    private readonly List<BatteryHistoryEntry> entries;
    private readonly List<string> deviceIds = new List<string>();
    private readonly List<string> deviceNames = new List<string>();
    private BatteryHistoryStats stats = new BatteryHistoryStats();

    public HistoryForm(MainForm owner)
    {
        this.owner = owner;
        entries = owner.HistoryEntriesSnapshot() ?? new List<BatteryHistoryEntry>();
        BuildDeviceList();

        Text = "电量历史 · " + BuildInfo.Number;
        StartPosition = FormStartPosition.CenterParent;
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = false;
        MinimizeBox = false;
        ShowInTaskbar = false;
        AutoScaleDimensions = new SizeF(96, 96);
        AutoScaleMode = AutoScaleMode.Dpi;
        ClientSize = new Size(540, 520);
        BackColor = Theme.Bg;
        ForeColor = Theme.TextMain;
        Font = MainForm.MakeFont(9F, FontStyle.Regular);

        var lblTitle = new Label();
        lblTitle.Text = "电量历史";
        lblTitle.Font = MainForm.MakeFont(15F, FontStyle.Bold);
        lblTitle.ForeColor = Theme.TextMain;
        lblTitle.SetBounds(24, 16, 200, 34);
        Controls.Add(lblTitle);

        var lblDevice = new Label();
        lblDevice.Text = "设备：";
        lblDevice.ForeColor = Theme.TextSub;
        lblDevice.BackColor = Theme.Bg;
        lblDevice.SetBounds(250, 24, 50, 22);
        Controls.Add(lblDevice);

        cboDevice.DropDownStyle = ComboBoxStyle.DropDownList;
        cboDevice.FlatStyle = FlatStyle.Flat;
        cboDevice.BackColor = Theme.Card;
        cboDevice.ForeColor = Theme.TextMain;
        cboDevice.SetBounds(300, 21, 216, 26);
        for (int i = 0; i < deviceIds.Count; i++) cboDevice.Items.Add(deviceNames[i]);
        cboDevice.SelectedIndexChanged += (s, e) => RefreshStats();
        Controls.Add(cboDevice);

        lblSummary.AutoSize = false;
        lblSummary.SetBounds(24, 62, 492, 96);
        lblSummary.BackColor = Theme.Card;
        lblSummary.ForeColor = Theme.TextMain;
        lblSummary.Font = MainForm.MakeFont(9.5F, FontStyle.Regular);
        lblSummary.Padding = new Padding(12, 8, 12, 8);
        Controls.Add(lblSummary);

        chartPanel.SetBounds(24, 170, 492, 240);
        chartPanel.BackColor = Theme.Card;
        chartPanel.Paint += OnChartPaint;
        Controls.Add(chartPanel);

        lblEmpty.AutoSize = false;
        lblEmpty.TextAlign = ContentAlignment.MiddleCenter;
        lblEmpty.Text = "暂无电量历史记录\r\n开启设置中的“记录电量历史”后，有效电量变化与充电事件会显示在这里。";
        lblEmpty.ForeColor = Theme.TextSub;
        lblEmpty.BackColor = Theme.Card;
        lblEmpty.SetBounds(24, 170, 492, 240);
        Controls.Add(lblEmpty);
        lblEmpty.BringToFront();

        lblHint.Text = "仅保留最近 7 天；超过 90 分钟的无记录间隔（休眠/离线）与充电阶段不计入使用时长；续航为估算值。";
        lblHint.AutoSize = false;
        lblHint.ForeColor = Theme.TextSub;
        lblHint.BackColor = Theme.Bg;
        lblHint.Font = MainForm.MakeFont(7.5F, FontStyle.Regular);
        lblHint.SetBounds(24, 418, 492, 34);
        Controls.Add(lblHint);

        btnClose.Text = "关闭";
        btnClose.FlatStyle = FlatStyle.Flat;
        btnClose.FlatAppearance.BorderSize = 0;
        btnClose.BackColor = Theme.Accent;
        btnClose.ForeColor = Theme.AccentText;
        btnClose.Font = MainForm.MakeFont(9F, FontStyle.Bold);
        btnClose.Cursor = Cursors.Hand;
        btnClose.SetBounds(428, 466, 88, 34);
        btnClose.Click += (s, e) => Close();
        Controls.Add(btnClose);
        CancelButton = btnClose;
        AcceptButton = btnClose;

        if (deviceIds.Count > 0)
        {
            string preferred = owner.HistorySelectedDeviceId();
            int index = 0;
            for (int i = 0; i < deviceIds.Count; i++)
                if (string.Equals(deviceIds[i], preferred, StringComparison.OrdinalIgnoreCase)) { index = i; break; }
            cboDevice.SelectedIndex = index;
            cboDevice.Enabled = deviceIds.Count > 1;
        }
        else cboDevice.Enabled = false;
        RefreshStats();
    }

    private void BuildDeviceList()
    {
        var order = new List<string>();
        var names = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (BatteryHistoryEntry e in entries)
        {
            if (string.IsNullOrEmpty(e.DeviceId)) continue;
            if (!names.ContainsKey(e.DeviceId)) { names[e.DeviceId] = e.DeviceName; order.Add(e.DeviceId); }
            else if (!string.IsNullOrEmpty(e.DeviceName)) names[e.DeviceId] = e.DeviceName;
        }
        foreach (string id in order) { deviceIds.Add(id); deviceNames.Add(string.IsNullOrEmpty(names[id]) ? id : names[id]); }
    }

    private void RefreshStats()
    {
        string deviceId = cboDevice.SelectedIndex >= 0 && cboDevice.SelectedIndex < deviceIds.Count ? deviceIds[cboDevice.SelectedIndex] : null;
        int current = string.IsNullOrEmpty(deviceId) ? -1 : owner.HistoryCurrentBattery(deviceId);
        stats = BatteryHistoryStats.Compute(entries, deviceId, current, DateTime.Now);
        lblSummary.Text = string.IsNullOrEmpty(deviceId)
            ? "暂无电量历史记录"
            : BatteryHistoryFormatter.SummaryLines(stats);
        lblEmpty.Visible = !stats.HasData;
        chartPanel.Visible = stats.HasData;
        chartPanel.Invalidate();
    }

    private void OnChartPaint(object sender, PaintEventArgs e)
    {
        Graphics g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.Clear(Theme.Card);
        Rectangle area = new Rectangle(42, 14, chartPanel.Width - 56, chartPanel.Height - 42);
        using (var gridPen = new Pen(Theme.Border))
        using (var labelBrush = new SolidBrush(Theme.TextSub))
        using (var font = MainForm.MakeFont(7.5F, FontStyle.Regular))
        {
            for (int p = 0; p <= 100; p += 25)
            {
                int y = area.Bottom - (int)Math.Round(area.Height * p / 100.0);
                g.DrawLine(gridPen, area.Left, y, area.Right, y);
                g.DrawString(p + "%", font, labelBrush, 2, y - 8);
            }
        }
        DateTime nowLocal = DateTime.Now;
        DateTime startLocal = nowLocal.Date.AddDays(-6);
        DateTime endLocal = nowLocal;
        TimeSpan total = endLocal - startLocal;
        using (var labelBrush = new SolidBrush(Theme.TextSub))
        using (var font = MainForm.MakeFont(7.5F, FontStyle.Regular))
        {
            for (int i = 0; i < 7; i++)
            {
                DateTime day = startLocal.AddDays(i);
                int x = area.Left + (int)Math.Round(area.Width * ((day - startLocal).TotalSeconds / Math.Max(1, total.TotalSeconds)));
                using (var gridPen = new Pen(Theme.Border)) { gridPen.DashStyle = DashStyle.Dot; g.DrawLine(gridPen, x, area.Top, x, area.Bottom); }
                if (i % 2 == 0 || i == 6)
                    g.DrawString(day.ToString("MM-dd", CultureInfo.InvariantCulture), font, labelBrush, x - 14, area.Bottom + 6);
            }
        }
        if (stats == null || stats.Series.Count == 0) return;
        using (var linePen = new Pen(Theme.Accent, 2f))
        using (var pointBrush = new SolidBrush(Theme.Accent))
        using (var chargeBrush = new SolidBrush(Color.FromArgb(34, 197, 94)))
        {
            PointF? previous = null;
            DateTime previousUtc = DateTime.MinValue;
            foreach (BatteryHistoryEntry entry in stats.Series)
            {
                DateTime utc = entry.TimestampUtc.Kind == DateTimeKind.Utc ? entry.TimestampUtc : entry.TimestampUtc.ToUniversalTime();
                double xRatio = (utc - startLocal.ToUniversalTime()).TotalSeconds / Math.Max(1, total.TotalSeconds);
                xRatio = Math.Max(0, Math.Min(1, xRatio));
                float x = area.Left + (float)(area.Width * xRatio);
                float y = area.Bottom - (float)(area.Height * Math.Max(0, Math.Min(100, entry.Battery)) / 100.0);
                var point = new PointF(x, y);
                if (previous.HasValue && (utc - previousUtc).TotalHours <= 6)
                    g.DrawLine(linePen, previous.Value, point);
                bool boundary = entry.Kind == "charge_start" || entry.Kind == "full" || entry.Kind == "charge_end";
                float r = boundary ? 4f : 3f;
                g.FillEllipse(boundary ? chargeBrush : pointBrush, x - r, y - r, r * 2, r * 2);
                previous = point;
                previousUtc = utc;
            }
        }
    }
}