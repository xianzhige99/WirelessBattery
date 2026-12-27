using System;
using System.Drawing;
using System.Windows.Forms;

namespace WirelessBattery
{
    /// <summary>
    /// 「设备类型」小窗：让用户自己为某台设备指定类型（鼠标 / 耳机 / 手柄 / 键盘 / 其他），
    /// 只影响卡片主题色与托盘图标颜色，不影响读数、协议与任何估算。
    /// 默认「自动识别」= 沿用原有规则；点「恢复默认」即回到自动识别。
    /// </summary>
    public class DeviceTypeForm : Form
    {
        private readonly AppSettings _settings;
        private readonly string _key;
        private readonly Action _onSaved;
        private ComboBox _type;
        private RoundButton _reset;
        private RoundButton _cancel;
        private RoundButton _save;

        public DeviceTypeForm(AppSettings settings, string key, string title, Action onSaved)
        {
            _settings = settings;
            _key = key;
            _onSaved = onSaved;

            // 设备名放到窗口标题里，画布内只留一行短说明（标题栏不受 396px 宽度限制）。
            Text = "设备类型 · " + (string.IsNullOrEmpty(title) ? AppSettings.DeviceTitle(key) : title);
            ClientSize = new Size(440, 236);
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = false;
            MinimizeBox = false;
            ShowInTaskbar = false;
            StartPosition = FormStartPosition.CenterParent;
            BackColor = Color.FromArgb(247, 248, 251);
            Font = Ui.Font(9f, FontStyle.Regular);
            Icon = AppIcon.Shared;

            Label caption = new Label();
            caption.Text = "设备类型";
            caption.AutoSize = true;
            caption.Location = new Point(22, 18);
            caption.ForeColor = Ui.Text;
            Controls.Add(caption);

            Label subtitle = new Label();
            subtitle.Text = "只影响卡片与托盘图标的配色，不影响电量读数";
            subtitle.AutoEllipsis = true;
            subtitle.Location = new Point(22, 42);
            subtitle.Size = new Size(396, 20);
            subtitle.ForeColor = Ui.Muted;
            subtitle.Font = Ui.Font(8.4f, FontStyle.Regular);
            Controls.Add(subtitle);

            _type = new ComboBox();
            _type.DropDownStyle = ComboBoxStyle.DropDownList;
            for (int i = 0; i <= (int)DeviceType.Other; i++) _type.Items.Add(DeviceTypes.Text((DeviceType)i));
            _type.Location = new Point(22, 68);
            _type.Width = 396;
            _type.SelectedIndex = (int)settings.GetDeviceType(key);
            Controls.Add(_type);

            Label hint = new Label();
            hint.Text = "自动识别（默认）：沿用原规则——手柄紫、耳机蓝、其余鼠标绿（蓝牙非耳机为靛蓝）。\r\n" +
                        "手动选择后：卡片主题色与托盘图标颜色始终按所选类型显示；低电红 / 充电黄 / 未知灰等状态色不变。";
            hint.Location = new Point(22, 104);
            hint.Size = new Size(396, 48);
            hint.ForeColor = Ui.Muted;
            hint.Font = Ui.Font(8.4f, FontStyle.Regular);
            Controls.Add(hint);

            Panel bottom = new Panel();
            bottom.Dock = DockStyle.Bottom;
            bottom.Height = 58;
            bottom.BackColor = Color.White;
            bottom.Paint += delegate (object s, PaintEventArgs e)
            {
                using (Pen pen = new Pen(Color.FromArgb(233, 236, 242)))
                    e.Graphics.DrawLine(pen, 0, 0, bottom.Width, 0);
            };
            Controls.Add(bottom);

            _reset = new RoundButton();
            _reset.Text = "恢复默认";
            _reset.Size = new Size(96, 32);
            _reset.FillColor = Color.White;
            _reset.TextColor = Ui.Text;
            _reset.BorderColor = Color.FromArgb(214, 220, 231);
            _reset.Click += delegate { _type.SelectedIndex = (int)DeviceType.Auto; };
            bottom.Controls.Add(_reset);

            _cancel = new RoundButton();
            _cancel.Text = "取消";
            _cancel.Size = new Size(84, 32);
            _cancel.FillColor = Color.White;
            _cancel.TextColor = Ui.Text;
            _cancel.BorderColor = Color.FromArgb(214, 220, 231);
            _cancel.Click += delegate { DialogResult = DialogResult.Cancel; Close(); };
            bottom.Controls.Add(_cancel);

            _save = new RoundButton();
            _save.Text = "保存";
            _save.Size = new Size(84, 32);
            _save.FillColor = Ui.Accent;
            _save.TextColor = Color.White;
            _save.Click += delegate { SaveAndClose(); };
            bottom.Controls.Add(_save);

            bottom.Resize += delegate { LayoutBottom(bottom); };
            LayoutBottom(bottom);
        }

        private void LayoutBottom(Panel bottom)
        {
            int y = (bottom.Height - 32) / 2;
            _reset.Location = new Point(20, y);
            _save.Location = new Point(bottom.Width - 20 - _save.Width, y);
            _cancel.Location = new Point(_save.Left - 10 - _cancel.Width, y);
        }

        private void SaveAndClose()
        {
            int idx = _type.SelectedIndex;
            if (idx < 0 || idx > (int)DeviceType.Other) idx = (int)DeviceType.Auto;
            _settings.SetDeviceType(_key, (DeviceType)idx);
            try { _settings.Save(); } catch (Exception) { }
            if (_onSaved != null) _onSaved();
            DialogResult = DialogResult.OK;
            Close();
        }
    }
}
