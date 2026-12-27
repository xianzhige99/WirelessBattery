using System;
using System.Collections.Generic;
using System.Drawing;
using System.Windows.Forms;

namespace WirelessBattery
{
    /// <summary>
    /// F9 按设备设置低电量提醒：每个设备一个下拉（跟随默认 / 静音 / 35%…5%）。
    /// 保存时只写 AlertThresholds（缺键 = 跟随默认），再调 onSaved，由调用方统一落盘与刷新。
    /// </summary>
    public class DeviceAlertForm : Form
    {
        private static readonly int[] Thresholds = new int[] { 35, 30, 25, 20, 15, 10, 5 };

        private readonly AppSettings _settings;
        private readonly List<string> _keys = new List<string>();
        private readonly List<ComboBox> _boxes = new List<ComboBox>();
        private readonly Action _onSaved;
        private RoundButton _cancel;
        private RoundButton _save;

        public DeviceAlertForm(AppSettings settings, Action onSaved)
        {
            _settings = settings;
            _onSaved = onSaved;

            List<string> keys = settings.GetDeviceKeys();
            if (keys.Count > 10) keys = keys.GetRange(0, 10);

            Text = "按设备设置低电量提醒";
            int rows = Math.Max(1, keys.Count);
            int height = 118 + rows * 36 + 66;
            if (height > 620) height = 620;
            ClientSize = new Size(460, height);
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = false;
            MinimizeBox = false;
            ShowInTaskbar = false;
            StartPosition = FormStartPosition.CenterParent;
            BackColor = Color.FromArgb(247, 248, 251);
            Font = Ui.Font(9f, FontStyle.Regular);
            Icon = AppIcon.Shared;

            Label hint = new Label();
            hint.Text = "跟随默认＝用设置页里的全局阈值（默认 35%）；静音＝该设备不提醒；选具体百分比＝降到该档及以下才开始提醒，之后仍每 5% 一档；电量回到「所选档位 + 5%」以上后重新生效。";
            hint.Location = new Point(22, 14);
            hint.Size = new Size(416, 46);
            hint.ForeColor = Ui.Muted;
            hint.Font = Ui.Font(8.4f, FontStyle.Regular);
            Controls.Add(hint);

            Label caption = new Label();
            caption.Text = "设备";
            caption.AutoSize = true;
            caption.Location = new Point(22, 66);
            caption.ForeColor = Ui.Muted;
            caption.Font = Ui.Font(8.4f, FontStyle.Regular);
            Controls.Add(caption);

            Label caption2 = new Label();
            caption2.Text = "低电量提醒";
            caption2.AutoSize = true;
            caption2.Location = new Point(270, 66);
            caption2.ForeColor = Ui.Muted;
            caption2.Font = Ui.Font(8.4f, FontStyle.Regular);
            Controls.Add(caption2);

            for (int i = 0; i < keys.Count; i++)
            {
                string key = keys[i];
                _keys.Add(key);
                int y = 90 + i * 36;
                Label t = new Label();
                t.Text = settings.TitleOf(key);
                t.AutoEllipsis = true;
                t.Location = new Point(22, y + 4);
                t.Size = new Size(240, 22);
                t.ForeColor = Ui.Text;
                Controls.Add(t);

                ComboBox cb = new ComboBox();
                cb.DropDownStyle = ComboBoxStyle.DropDownList;
                cb.Items.AddRange(BuildItems());
                cb.Location = new Point(270, y);
                cb.Width = 166;
                cb.SelectedIndex = IndexOfThreshold(settings.GetAlertThreshold(key));
                _boxes.Add(cb);
                Controls.Add(cb);
            }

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

        private static object[] BuildItems()
        {
            object[] items = new object[Thresholds.Length + 2];
            items[0] = "跟随默认";
            items[1] = "静音";
            for (int i = 0; i < Thresholds.Length; i++) items[i + 2] = Thresholds[i] + "%";
            return items;
        }

        /// <summary>下拉下标 → 阈值：0 = 跟随默认（null）、1 = 静音（0）、2..8 = 35..5。纯函数，可单测。</summary>
        internal static int? ThresholdOfIndex(int index)
        {
            if (index <= 0) return null;
            if (index == 1) return 0;
            int i = index - 2;
            if (i >= 0 && i < Thresholds.Length) return Thresholds[i];
            return null;
        }

        /// <summary>阈值 → 下拉下标。纯函数，可单测。</summary>
        internal static int IndexOfThreshold(int? threshold)
        {
            if (!threshold.HasValue) return 0;
            int v = threshold.Value;
            if (v <= 0) return 1;
            for (int i = 0; i < Thresholds.Length; i++)
                if (Thresholds[i] == v) return i + 2;
            return 0;
        }

        private void LayoutBottom(Panel bottom)
        {
            int y = (bottom.Height - 32) / 2;
            _save.Location = new Point(bottom.Width - 20 - _save.Width, y);
            _cancel.Location = new Point(_save.Left - 10 - _cancel.Width, y);
        }

        private void SaveAndClose()
        {
            for (int i = 0; i < _keys.Count && i < _boxes.Count; i++)
                _settings.SetAlertThreshold(_keys[i], ThresholdOfIndex(_boxes[i].SelectedIndex));
            try { _settings.Save(); } catch (Exception) { }
            if (_onSaved != null) _onSaved();
            DialogResult = DialogResult.OK;
            Close();
        }
    }
}
