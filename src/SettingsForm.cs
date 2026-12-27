using System;
using System.Collections.Generic;
using System.Drawing;
using System.Windows.Forms;

namespace WirelessBattery
{
    public class SettingsForm : Form
    {
        private readonly AppSettings _settings;
        private readonly Action _onSaved;
        private readonly Func<string> _exportDiagnostic;
        private CheckBox _autoStart;
        private CheckBox _closeToTray;
        private ComboBox _interval;
        private ComboBox _alertMode;
        private CheckBox _alertSilent;
        private CheckBox _notifyEvents;
        private CheckedListBox _devices;
        private readonly List<string> _deviceKeys = new List<string>();

        public SettingsForm(AppSettings settings, Action onSaved, Func<string> exportDiagnostic)
        {
            _settings = settings;
            _onSaved = onSaved;
            _exportDiagnostic = exportDiagnostic;
            Text = "设置";
            ClientSize = new Size(520, 640);
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = false;
            MinimizeBox = false;
            ShowInTaskbar = false;
            StartPosition = FormStartPosition.CenterParent;
            BackColor = Color.FromArgb(247, 248, 251);
            Font = Ui.Font(9f, FontStyle.Regular);
            Icon = AppIcon.Shared;

            TableLayoutPanel table = new TableLayoutPanel();
            table.Dock = DockStyle.Fill;
            table.Padding = new Padding(20, 16, 20, 12);
            table.ColumnCount = 3;
            table.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 46f));
            table.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 33f));
            table.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 21f));
            table.RowCount = 10;
            table.RowStyles.Add(new RowStyle(SizeType.Absolute, 42f));   // 0 标题
            table.RowStyles.Add(new RowStyle(SizeType.Absolute, 32f));   // 1 开机自启
            table.RowStyles.Add(new RowStyle(SizeType.Absolute, 32f));   // 2 关闭到托盘
            table.RowStyles.Add(new RowStyle(SizeType.Absolute, 36f));   // 3 自动刷新间隔
            table.RowStyles.Add(new RowStyle(SizeType.Absolute, 36f));   // 4 低电量提醒方式 + 按设备按钮
            table.RowStyles.Add(new RowStyle(SizeType.Absolute, 30f));   // 5 全屏自动静默
            table.RowStyles.Add(new RowStyle(SizeType.Absolute, 30f));   // 6 F3 设备事件提醒
            table.RowStyles.Add(new RowStyle(SizeType.Absolute, 26f));   // 7 设备列表标题
            table.RowStyles.Add(new RowStyle(SizeType.Absolute, 76f));   // 8 设备列表
            table.RowStyles.Add(new RowStyle(SizeType.Percent, 100f));   // 9 说明
            Controls.Add(table);

            Label general = Header("常规");
            table.Controls.Add(general, 0, 0);
            table.SetColumnSpan(general, 3);

            _autoStart = new CheckBox();
            _autoStart.Text = "开机自动启动（登录后隐藏到托盘）";
            _autoStart.Checked = _settings.AutoStartWanted;
            _autoStart.Dock = DockStyle.Fill;
            _autoStart.Margin = new Padding(2, 2, 2, 2);
            table.Controls.Add(_autoStart, 0, 1);
            table.SetColumnSpan(_autoStart, 3);

            _closeToTray = new CheckBox();
            _closeToTray.Text = "关闭窗口时隐藏到托盘（不退出程序）";
            _closeToTray.Checked = _settings.CloseToTray;
            _closeToTray.Dock = DockStyle.Fill;
            _closeToTray.Margin = new Padding(2, 2, 2, 2);
            table.Controls.Add(_closeToTray, 0, 2);
            table.SetColumnSpan(_closeToTray, 3);

            Label refreshLabel = new Label();
            refreshLabel.Text = "自动刷新间隔";
            refreshLabel.TextAlign = ContentAlignment.MiddleLeft;
            refreshLabel.Dock = DockStyle.Fill;
            table.Controls.Add(refreshLabel, 0, 3);

            _interval = new ComboBox();
            _interval.DropDownStyle = ComboBoxStyle.DropDownList;
            _interval.Items.AddRange(new object[] { "30 秒", "1 分钟", "5 分钟", "10 分钟" });
            _interval.Dock = DockStyle.Fill;
            _interval.Margin = new Padding(3, 5, 3, 5);
            if (_settings.IntervalSeconds <= 30) _interval.SelectedIndex = 0;
            else if (_settings.IntervalSeconds <= 60) _interval.SelectedIndex = 1;
            else if (_settings.IntervalSeconds <= 300) _interval.SelectedIndex = 2;
            else _interval.SelectedIndex = 3;
            table.Controls.Add(_interval, 1, 3);

            // ---- F1：低电量提醒（三档方式 + 全屏自动静默）----
            Label alertLabel = new Label();
            alertLabel.Text = "低电量提醒";
            alertLabel.TextAlign = ContentAlignment.MiddleLeft;
            alertLabel.Dock = DockStyle.Fill;
            table.Controls.Add(alertLabel, 0, 4);

            _alertMode = new ComboBox();
            _alertMode.DropDownStyle = ComboBoxStyle.DropDownList;
            _alertMode.Items.AddRange(new object[] { "系统通知", "仅托盘图标", "关闭" });
            _alertMode.Dock = DockStyle.Fill;
            _alertMode.Margin = new Padding(3, 5, 3, 5);
            _alertMode.SelectedIndex = AlertModeIndex(_settings.LowAlertMode);
            table.Controls.Add(_alertMode, 1, 4);

            // F9：按设备覆盖阈值/静音（打开 DeviceAlertForm）。
            RoundButton perDevice = new RoundButton();
            perDevice.Text = "按设备…";
            perDevice.Font = Ui.Font(8.6f, FontStyle.Regular);
            perDevice.Dock = DockStyle.Fill;
            // 与左侧下拉框同高同中心（下拉框 Y=行顶+5、高 25；按钮 36-5-5=26，中心对齐到 175.5 附近）
            perDevice.Margin = new Padding(6, 5, 0, 5);
            perDevice.FillColor = Color.White;
            perDevice.HoverColor = Color.FromArgb(242, 244, 247);
            perDevice.TextColor = Ui.Text;
            perDevice.BorderColor = Ui.Line;
            perDevice.Click += delegate { ShowDeviceAlertForm(); };
            table.Controls.Add(perDevice, 2, 4);

            _alertSilent = new CheckBox();
            _alertSilent.Text = "全屏应用（游戏/视频）运行时自动静默：到档不弹通知，退出全屏后补一条";
            _alertSilent.Checked = _settings.LowAlertSilentFullscreen;
            _alertSilent.Dock = DockStyle.Fill;
            _alertSilent.Margin = new Padding(2, 2, 2, 2);
            table.Controls.Add(_alertSilent, 0, 5);
            table.SetColumnSpan(_alertSilent, 3);

            // F3：充电开始/结束、设备断开时也提醒（默认关，只在「系统通知」档位生效）。
            _notifyEvents = new CheckBox();
            _notifyEvents.Text = "充电开始 / 充电结束 / 设备断开时也提醒（默认关，仅系统通知档生效）";
            _notifyEvents.Checked = _settings.NotifyDeviceEvents;
            _notifyEvents.Dock = DockStyle.Fill;
            _notifyEvents.Margin = new Padding(2, 2, 2, 2);
            table.Controls.Add(_notifyEvents, 0, 6);
            table.SetColumnSpan(_notifyEvents, 3);

            Label deviceLabel = new Label();
            deviceLabel.Text = "设备（勾选后才会读取电量并显示卡片）";
            deviceLabel.Dock = DockStyle.Fill;
            deviceLabel.TextAlign = ContentAlignment.BottomLeft;
            table.Controls.Add(deviceLabel, 0, 7);
            table.SetColumnSpan(deviceLabel, 3);

            _devices = new CheckedListBox();
            _devices.CheckOnClick = true;
            _devices.BorderStyle = BorderStyle.FixedSingle;
            _devices.IntegralHeight = false;
            _devices.Dock = DockStyle.Fill;
            _devices.Font = Ui.Font(9f, FontStyle.Regular);
            _devices.Margin = new Padding(3, 3, 3, 5);
            // 列表按“上一次扫描发现的型号”动态生成（MCHOSE、K02BS、046D:C539、BT:<名称>…），
            // 新型号默认勾选；勾选状态就是门控开关：不勾选就完全不请求该设备。
            List<string> keys = _settings.GetDeviceKeys();
            for (int i = 0; i < keys.Count; i++)
            {
                string key = keys[i];
                _deviceKeys.Add(key);
                _devices.Items.Add(_settings.TitleOf(key), _settings.IsDeviceEnabled(key));
            }
            table.Controls.Add(_devices, 0, 8);
            table.SetColumnSpan(_devices, 3);

            Label hint = new Label();
            hint.Text =
                "勾选后才会向该设备请求电量并显示卡片与托盘图标；不勾选则完全不请求、不显示，蓝牙阶梯计时暂停，重新勾选从暂停处继续。\r\n" +
                "低电量提醒：从 35% 起每降 5% 提醒一次（35/30/25/20/15/10/5）；充电中、未连接不提醒；电量回到 40% 以上后重新生效。「按设备…」可给单个设备设 静音 或 更低/更高的起始档位。\r\n" +
                "系统通知＝右下角系统气泡，不抢焦点，点了也只关闭、不会打开窗口；仅托盘图标＝不弹任何通知，靠图标颜色与数字；关闭＝不提醒。\r\n" +
                "自动静默：全屏应用（游戏/视频）在前台时到档也不弹，退出全屏后的下一次刷新补发一条当前电量。\r\n" +
                "设备事件：勾选后额外提醒 充电开始 / 充电结束 / 设备断开（瞬时事件，静默或非系统通知档直接丢弃、不补发）。\r\n" +
                "蓝牙阶梯估算在卡片右下角设置；开机自启优先用“任务计划程序”（登录后隐藏启动）。";
            hint.Dock = DockStyle.Fill;
            hint.ForeColor = Ui.Muted;
            hint.Font = Ui.Font(8.4f, FontStyle.Regular);
            hint.Margin = new Padding(4, 6, 4, 2);
            table.Controls.Add(hint, 0, 9);
            table.SetColumnSpan(hint, 3);

            Panel bottom = new Panel();
            bottom.Dock = DockStyle.Bottom;
            bottom.Height = 58;
            bottom.BackColor = Color.White;
            bottom.Paint += delegate (object s, PaintEventArgs e)
            {
                using (Pen p = new Pen(Ui.Line)) e.Graphics.DrawLine(p, 0, 0, bottom.Width, 0);
            };

            // F10：一键导出诊断（与 --once 同格式的 scan.txt），不用再教用户敲命令行。
            RoundButton export = new RoundButton();
            export.Text = "导出诊断";
            export.Size = new Size(104, 34);
            export.Location = new Point(20, 12);
            export.FillColor = Color.White;
            export.HoverColor = Color.FromArgb(242, 244, 247);
            export.TextColor = Ui.Text;
            export.BorderColor = Ui.Line;
            export.Click += delegate { ExportDiagnostic(); };
            bottom.Controls.Add(export);

            RoundButton cancel = new RoundButton();
            cancel.Text = "取消";
            cancel.Size = new Size(88, 34);
            cancel.Location = new Point(bottom.Width - 196, 12);
            cancel.Anchor = AnchorStyles.Top | AnchorStyles.Right;
            cancel.FillColor = Color.White;
            cancel.HoverColor = Color.FromArgb(242, 244, 247);
            cancel.TextColor = Ui.Text;
            cancel.BorderColor = Ui.Line;
            cancel.Click += delegate { Close(); };
            bottom.Controls.Add(cancel);

            RoundButton save = new RoundButton();
            save.Text = "保存";
            save.Size = new Size(88, 34);
            save.Location = new Point(bottom.Width - 100, 12);
            save.Anchor = AnchorStyles.Top | AnchorStyles.Right;
            save.FillColor = Ui.Accent;
            save.HoverColor = Color.FromArgb(67, 56, 202);
            save.TextColor = Color.White;
            save.Click += delegate { SaveAndClose(); };
            bottom.Controls.Add(save);
            bottom.Resize += delegate
            {
                cancel.Left = bottom.Width - 196;
                save.Left = bottom.Width - 100;
            };
            Controls.Add(bottom);
        }

        private static Label Header(string text)
        {
            Label l = new Label();
            l.Text = text;
            l.Font = Ui.Font(11.5f, FontStyle.Bold);
            l.ForeColor = Ui.Text;
            l.TextAlign = ContentAlignment.BottomLeft;
            l.Dock = DockStyle.Fill;
            return l;
        }

        private static int AlertModeIndex(AlertMode mode)
        {
            if (mode == AlertMode.TrayOnly) return 1;
            if (mode == AlertMode.Off) return 2;
            return 0;
        }

        private static AlertMode AlertModeFromIndex(int index)
        {
            if (index == 1) return AlertMode.TrayOnly;
            if (index == 2) return AlertMode.Off;
            return AlertMode.Notify;
        }

        private void ExportDiagnostic()
        {
            if (_exportDiagnostic == null) return;
            string path = null;
            string error = null;
            Cursor previous = Cursor;
            try
            {
                Cursor = Cursors.WaitCursor;
                path = _exportDiagnostic();
            }
            catch (Exception ex) { error = ex.Message; }
            finally { Cursor = previous; }

            if (error != null)
            {
                MessageBox.Show(this, "导出诊断失败：" + error, "导出诊断", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }
            if (string.IsNullOrEmpty(path))
            {
                MessageBox.Show(this, "正在刷新设备，请等一两秒再点一次“导出诊断”。", "导出诊断", MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }
            MessageBox.Show(this,
                "已导出到：\r\n" + path + "\r\n\r\n已在资源管理器里选中该文件。把它发给开发者，可帮助定位设备为什么识别不到。",
                "导出诊断", MessageBoxButtons.OK, MessageBoxIcon.Information);
        }

        /// <summary>F9：打开“按设备设置低电量提醒”小窗；它自己负责写阈值并落盘，保存后通知外层刷新。</summary>
        private void ShowDeviceAlertForm()
        {
            using (DeviceAlertForm f = new DeviceAlertForm(_settings, delegate
            {
                if (_onSaved != null) _onSaved();
            }))
            {
                f.ShowDialog(this);
            }
        }

        private void SaveAndClose()
        {
            int interval = 60;
            switch (_interval.SelectedIndex)
            {
                case 0: interval = 30; break;
                case 1: interval = 60; break;
                case 2: interval = 300; break;
                case 3: interval = 600; break;
            }
            _settings.IntervalSeconds = interval;
            _settings.CloseToTray = _closeToTray.Checked;
            _settings.LowAlertMode = AlertModeFromIndex(_alertMode.SelectedIndex);
            _settings.LowAlertSilentFullscreen = _alertSilent.Checked;
            _settings.NotifyDeviceEvents = _notifyEvents.Checked;
            // 整批勾选状态交给 AppSettings 在配置锁里写入，不再直接改字典字段。
            List<bool> checkedStates = new List<bool>();
            for (int i = 0; i < _deviceKeys.Count && i < _devices.Items.Count; i++)
                checkedStates.Add(_devices.GetItemChecked(i));
            _settings.SetDevicesEnabled(_deviceKeys, checkedStates);
            bool ok = _settings.ApplyAutoStart(_autoStart.Checked);
            if (!ok)
            {
                MessageBox.Show(this,
                    "开机自启设置失败：计划任务、启动文件夹和注册表都没有写入成功。\n" +
                    "请手动把 WirelessBattery.exe 的快捷方式放进“启动”文件夹（Win+R 输入 shell:startup）。",
                    "提示", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
            _settings.Save();
            if (_onSaved != null) _onSaved();
            DialogResult = DialogResult.OK;
            Close();
        }
    }
}
