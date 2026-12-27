using System;
using System.Drawing;
using System.Globalization;
using System.Windows.Forms;

namespace WirelessBattery
{
    /// <summary>
    /// GPW（罗技 HID++ 电压特征）的换算与滤波参数小窗。
    /// 电压→百分比用内置归一化锂电曲线，本窗口只调整上下限/曲线中段偏移/滤波/防抖参数；
    /// 任一项不合法时拒绝保存且不自动修正。
    /// </summary>
    public class GpwSettingsForm : Form
    {
        private readonly AppSettings _settings;
        private readonly Action _onSaved;

        private TextBox _fullMv;
        private TextBox _emptyMv;
        private TextBox _midOffset;
        private TextBox _window;
        private TextBox _alpha;
        private TextBox _hysteresis;
        private TextBox _rise;
        private CheckBox _autoAdjust;
        // 设备曲线模式下用三档预设替代 4 个原始滤波参数。
        private ComboBox _preset;
        private bool _deviceCurve;
        private Label _observed;
        private RoundButton _adopt;
        private Label _status;

        private readonly double _originalFullMv;
        private readonly double _originalEmptyMv;

        /// <summary>三档预设对应的 {中值窗口, EMA α, 滞回死区, 回升容差}。</summary>
        private static readonly double[][] PresetValues = new double[][]
        {
            new double[] { 5, 0.15, 3, 80 },
            new double[] { 3, 0.25, 2, 50 },
            new double[] { 1, 0.5, 1, 30 }
        };
        private static readonly string[] PresetNames = new string[] { "稳定", "标准", "灵敏" };

        public GpwSettingsForm(AppSettings settings, string key, string title, Action onSaved, bool deviceCurve)
        {
            _settings = settings;
            _onSaved = onSaved;
            _deviceCurve = deviceCurve;

            GpwConfig cfg = settings.GetGpwConfig();
            _originalFullMv = cfg.FullMv;
            _originalEmptyMv = cfg.EmptyMv;

            Text = string.IsNullOrEmpty(title) ? "GPW 电压设置" : "GPW 电压设置 · " + title;
            ClientSize = new Size(560, 520);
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
            table.Padding = new Padding(22, 14, 22, 8);
            table.ColumnCount = 2;
            table.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 42f));
            table.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 58f));
            Controls.Add(table);

            int row = 0;
            Label header = new Label();
            header.Dock = DockStyle.Fill;
            header.TextAlign = ContentAlignment.MiddleLeft;
            table.RowStyles.Add(new RowStyle(SizeType.Absolute, 34f));
            table.Controls.Add(header, 0, row);
            table.SetColumnSpan(header, 2);
            row++;

            if (!deviceCurve)
            {
                ClientSize = new Size(560, 664);
                header.Text = "电压换算参数（默认按锂电归一化曲线；中段偏移只上下平移曲线中段）";

                table.RowStyles.Add(new RowStyle(SizeType.Absolute, 34f));
                _fullMv = AddRow(table, row++, "满电锚点（mV）", cfg.FullMv.ToString("0.###", CultureInfo.InvariantCulture), "3300~4500");
                table.RowStyles.Add(new RowStyle(SizeType.Absolute, 34f));
                _emptyMv = AddRow(table, row++, "空电锚点（mV）", cfg.EmptyMv.ToString("0.###", CultureInfo.InvariantCulture), "3000~4500");

                // 红框里这 5 个参数：每项下方各带一行说明，写清「调大/调高」与「调小/调低」分别起什么作用（含默认值）。
                table.RowStyles.Add(new RowStyle(SizeType.Absolute, 34f));
                _midOffset = AddRow(table, row++, "中段偏移（%）", cfg.MidOffset.ToString("0.###", CultureInfo.InvariantCulture), "-10 ~ +10");
                table.RowStyles.Add(new RowStyle(SizeType.Absolute, 40f));
                AddExplainRow(table, row++, "平移曲线中段：近满/近空两端几乎不受影响。调高→读数偏高（偏乐观、更耐用，50% 附近最多 +10 个百分点）；调低→偏低（更早显示低电、偏保守）。默认 0。");

                table.RowStyles.Add(new RowStyle(SizeType.Absolute, 34f));
                _window = AddRow(table, row++, "中值窗口（点）", cfg.MedianWindow.ToString(CultureInfo.InvariantCulture), "1~7");
                table.RowStyles.Add(new RowStyle(SizeType.Absolute, 40f));
                AddExplainRow(table, row++, "取最近 N 个电压的中值滤掉单次尖峰。调大（→7）：更平滑、抗抖动，但响应更慢；调小（→1）：跟得更快更灵敏，但更容易被尖峰带偏。1=不用中值，默认 3。");

                table.RowStyles.Add(new RowStyle(SizeType.Absolute, 34f));
                _alpha = AddRow(table, row++, "EMA α", cfg.Alpha.ToString("0.###", CultureInfo.InvariantCulture), "0.1~0.5");
                table.RowStyles.Add(new RowStyle(SizeType.Absolute, 40f));
                AddExplainRow(table, row++, "新电压在平滑值里占的权重。调大（→0.5）：掉电跟得更快，但数字更爱跳；调小（→0.1）：更平稳，但掉电后数字变化明显滞后。默认 0.25。");

                table.RowStyles.Add(new RowStyle(SizeType.Absolute, 34f));
                _hysteresis = AddRow(table, row++, "滞回死区（%）", cfg.Hysteresis.ToString("0.###", CultureInfo.InvariantCulture), "0~20");
                table.RowStyles.Add(new RowStyle(SizeType.Absolute, 40f));
                AddExplainRow(table, row++, "换算值与当前显示差值小于它就不更新。调大（如 3~5）：数字更稳、不易来回跳，但小幅掉电会晚点显示；调小（如 1）：更跟手，但一抖就容易变。默认 2。");

                table.RowStyles.Add(new RowStyle(SizeType.Absolute, 34f));
                _rise = AddRow(table, row++, "回升容差（mV）", cfg.RiseTolerance.ToString("0.###", CultureInfo.InvariantCulture), "0~500");
                table.RowStyles.Add(new RowStyle(SizeType.Absolute, 40f));
                AddExplainRow(table, row++, "放电时电压从最低点回升不到它，数字不会上涨。调大：更不易被甩动/表面电压回升骗到，但真回升时更迟钝；调小：真回升跟涨更快，但更易被短暂回升误触发。默认 50。");

                table.RowStyles.Add(new RowStyle(SizeType.Absolute, 34f));
                _autoAdjust = new CheckBox();
                _autoAdjust.Text = "全自动调整满电锚点（只下调，每次 50 mV，至少间隔一个充电周期）";
                _autoAdjust.Font = Ui.Font(8.8f, FontStyle.Regular);
                _autoAdjust.ForeColor = Ui.Text;
                _autoAdjust.BackColor = Color.Transparent;
                _autoAdjust.AutoSize = true;
                _autoAdjust.Checked = cfg.AutoAdjust;
                _autoAdjust.Dock = DockStyle.Fill;
                table.Controls.Add(_autoAdjust, 0, row);
                table.SetColumnSpan(_autoAdjust, 2);
                row++;

                table.RowStyles.Add(new RowStyle(SizeType.Absolute, 46f));
                Panel observedRow = new Panel();
                observedRow.Dock = DockStyle.Fill;
                table.Controls.Add(observedRow, 0, row);
                table.SetColumnSpan(observedRow, 2);
                row++;

                _observed = new Label();
                _observed.Location = new Point(0, 4);
                _observed.Size = new Size(360, 38);
                _observed.TextAlign = ContentAlignment.MiddleLeft;
                _observed.Font = Ui.Font(8.8f, FontStyle.Regular);
                _observed.ForeColor = Ui.Muted;
                observedRow.Controls.Add(_observed);

                _adopt = new RoundButton();
                _adopt.Text = "采用建议值";
                _adopt.Size = new Size(104, 30);
                _adopt.Location = new Point(370, 6);
                _adopt.Anchor = AnchorStyles.Top | AnchorStyles.Right;
                _adopt.FillColor = Color.White;
                _adopt.HoverColor = Color.FromArgb(242, 244, 247);
                _adopt.TextColor = Ui.Text;
                _adopt.BorderColor = Ui.Line;
                _adopt.Visible = false;
                _adopt.Click += delegate { AdoptSuggestion(); };
                observedRow.Controls.Add(_adopt);

                table.RowStyles.Add(new RowStyle(SizeType.Absolute, 26f));
                _status = CreateStatusLabel();
                table.Controls.Add(_status, 0, row);
                table.SetColumnSpan(_status, 2);
                row++;
                table.RowStyles.Add(new RowStyle(SizeType.Percent, 100f));
            }
            else
            {
                // 设备曲线模式：只保留「显示灵敏度」预设，其余锚点/滤波原始参数整块不创建（不再是建了再藏）。
                ClientSize = new Size(560, 240);
                header.Text = "该型号使用设备曲线（与 G HUB 同源），电量早按曲线算好，这里只调数字怎么显示。";
                Text = string.IsNullOrEmpty(title) ? "GPW 显示设置" : "GPW 显示设置 · " + title;

                table.RowStyles.Add(new RowStyle(SizeType.Absolute, 40f));
                Label presetLabel = new Label();
                presetLabel.Text = "显示灵敏度";
                presetLabel.TextAlign = ContentAlignment.MiddleLeft;
                presetLabel.Dock = DockStyle.Fill;
                table.Controls.Add(presetLabel, 0, row);
                _preset = new ComboBox();
                _preset.DropDownStyle = ComboBoxStyle.DropDownList;
                _preset.Font = Ui.Font(9f, FontStyle.Regular);
                _preset.Dock = DockStyle.Fill;
                _preset.Margin = new Padding(0, 5, 0, 5);
                for (int i = 0; i < PresetNames.Length; i++) _preset.Items.Add(PresetNames[i]);
                _preset.SelectedIndex = MatchPreset(cfg);
                table.Controls.Add(_preset, 1, row);
                row++;

                table.RowStyles.Add(new RowStyle(SizeType.Absolute, 46f));
                Label explain = new Label();
                explain.Text = "显示灵敏度决定数字更新的快慢与稳定程度：数字老跳选「稳定」，"
                    + "觉得掉电后更新太慢选「灵敏」，拿不准用「标准」。";
                explain.Dock = DockStyle.Fill;
                explain.Font = Ui.Font(8.4f, FontStyle.Regular);
                explain.ForeColor = Ui.Muted;
                explain.TextAlign = ContentAlignment.TopLeft;
                table.Controls.Add(explain, 0, row);
                table.SetColumnSpan(explain, 2);
                row++;

                table.RowStyles.Add(new RowStyle(SizeType.Absolute, 28f));
                _status = CreateStatusLabel();
                table.Controls.Add(_status, 0, row);
                table.SetColumnSpan(_status, 2);
                row++;
                table.RowStyles.Add(new RowStyle(SizeType.Percent, 100f));
            }

            Panel bottom = new Panel();
            bottom.Dock = DockStyle.Bottom;
            bottom.Height = 58;
            bottom.BackColor = Color.White;
            bottom.Paint += delegate (object s, PaintEventArgs e)
            {
                using (Pen p = new Pen(Ui.Line)) e.Graphics.DrawLine(p, 0, 0, bottom.Width, 0);
            };
            RoundButton defaults = new RoundButton();
            defaults.Text = "恢复默认";
            defaults.Size = new Size(90, 34);
            defaults.Location = new Point(16, 12);
            defaults.FillColor = Color.White;
            defaults.HoverColor = Color.FromArgb(242, 244, 247);
            defaults.TextColor = Ui.Text;
            defaults.BorderColor = Ui.Line;
            defaults.Click += delegate { ResetDefaults(); };
            bottom.Controls.Add(defaults);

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

            RefreshObserved();
        }

        private static Label CreateStatusLabel()
        {
            Label s = new Label();
            s.Dock = DockStyle.Fill;
            s.Font = Ui.Font(8.4f, FontStyle.Regular);
            s.ForeColor = Ui.Muted;
            s.TextAlign = ContentAlignment.MiddleLeft;
            return s;
        }

        /// <summary>参数下方的一行说明（跨两列）：写清楚调大/调小分别会怎样、默认值是多少。</summary>
        private static void AddExplainRow(TableLayoutPanel table, int row, string text)
        {
            Label l = new Label();
            l.Text = text;
            l.Dock = DockStyle.Fill;
            l.ForeColor = Ui.Muted;
            l.Font = Ui.Font(8.2f, FontStyle.Regular);
            l.TextAlign = ContentAlignment.TopLeft;
            l.Margin = new Padding(22, 0, 0, 4);
            table.Controls.Add(l, 0, row);
            table.SetColumnSpan(l, 2);
        }

        private TextBox AddRow(TableLayoutPanel table, int row, string label, string value, string note)
        {
            Label l = new Label();
            l.Text = label;
            l.TextAlign = ContentAlignment.MiddleLeft;
            l.Dock = DockStyle.Fill;
            table.Controls.Add(l, 0, row);

            Panel host = new Panel();
            host.Dock = DockStyle.Fill;
            table.Controls.Add(host, 1, row);

            TextBox box = new TextBox();
            box.Text = value;
            box.TextAlign = HorizontalAlignment.Right;
            box.Font = Ui.Mono(10f, FontStyle.Regular);
            box.Location = new Point(0, 4);
            box.Size = new Size(110, 24);
            host.Controls.Add(box);

            Label hint = new Label();
            hint.Text = note;
            hint.AutoSize = true;
            hint.ForeColor = Ui.Muted;
            hint.Font = Ui.Font(8.2f, FontStyle.Regular);
            hint.Location = new Point(120, 8);
            host.Controls.Add(hint);
            return box;
        }

        /// <summary>把观测最高非充电电压、样本数与建议锚点画到只读行上（设备曲线模式没有这两行，跳过）。</summary>
        private void RefreshObserved()
        {
            GpwConfig cfg = _settings.GetGpwConfig();
            if (!_deviceCurve)
            {
                int suggest = GpwBattery.SuggestFullMv(cfg);
                if (_observed != null)
                {
                    if (cfg.Samples <= 0)
                    {
                        _observed.Text = "观测最高非充电电压：尚无样本（需在非充电、拔线 5 分钟后读数）";
                    }
                    else
                    {
                        _observed.Text = string.Format("观测最高非充电电压 {0:0} mV · 样本 {1}{2}",
                            cfg.ObservedMaxMv, cfg.Samples,
                            suggest > 0 ? "\n建议把满电锚点调整为 " + suggest.ToString(CultureInfo.InvariantCulture) + " mV" : "");
                    }
                }
                if (_adopt != null) _adopt.Visible = suggest > 0;
            }
            if (_status != null)
            {
                _status.Text = _deviceCurve
                    ? "已按设备曲线换算：锚点与自动调整不参与运算，改完灵敏度点「保存」即生效。"
                    : (cfg.AutoAdjust
                        ? "自动调整已开启：只下调、每次 50 mV、下限 4000 mV；手动改过锚点后停止。"
                        : "自动调整已关闭：满电锚点只在点击“保存”或“采用建议值”时改变。");
                _status.ForeColor = Ui.Muted;
            }
        }

        /// <summary>当前配置落在哪一档；都不匹配就返回「自定义」，避免静默改写用户已有的调参。</summary>
        private static int MatchPreset(GpwConfig cfg)
        {
            for (int i = 0; i < PresetValues.Length; i++)
            {
                double[] v = PresetValues[i];
                if (Math.Abs(cfg.MedianWindow - v[0]) < 0.001
                    && Math.Abs(cfg.Alpha - v[1]) < 0.001
                    && Math.Abs(cfg.Hysteresis - v[2]) < 0.001
                    && Math.Abs(cfg.RiseTolerance - v[3]) < 0.001)
                    return i;
            }
            return 1;   // 都不匹配（多半是 1.4.0 留下的手调值）时按「标准」显示，保存前不会改写配置
        }

        private double? ReadNumber(TextBox box)
        {
            string text = box.Text.Trim();
            double v;
            if (!double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out v)
                && !double.TryParse(text, NumberStyles.Float, CultureInfo.CurrentCulture, out v))
                return null;
            return v;
        }

        /// <summary>把当前输入框读成一份配置（保留未在界面上编辑的运行时字段）。</summary>
        private GpwConfig ReadConfig(out string error)
        {
            error = "";
            GpwConfig cfg = _settings.GetGpwConfig().Clone();

            if (_deviceCurve)
            {
                // 锚点类参数不参与设备曲线换算，保持原值不动；只把「显示灵敏度」档位写回 4 个滤波参数。
                int idx = _preset == null ? 1 : _preset.SelectedIndex;
                if (idx >= 0 && idx < PresetValues.Length)
                {
                    double[] v = PresetValues[idx];
                    cfg.MedianWindow = (int)Math.Round(v[0]);
                    cfg.Alpha = v[1];
                    cfg.Hysteresis = v[2];
                    cfg.RiseTolerance = v[3];
                }
                string why;
                if (!AppSettings.IsValidGpw(cfg, out why))
                {
                    error = why + "。";
                    return null;
                }
                return cfg;
            }

            double? full = ReadNumber(_fullMv);
            double? empty = ReadNumber(_emptyMv);
            double? mid = ReadNumber(_midOffset);
            double? win = ReadNumber(_window);
            double? alpha = ReadNumber(_alpha);
            double? hyst = ReadNumber(_hysteresis);
            double? rise = ReadNumber(_rise);
            if (!full.HasValue || !empty.HasValue || !mid.HasValue || !win.HasValue || !alpha.HasValue
                || !hyst.HasValue || !rise.HasValue)
            {
                error = "所有输入框都必须是数字。";
                return null;
            }
            cfg.FullMv = full.Value;
            cfg.EmptyMv = empty.Value;
            cfg.MidOffset = mid.Value;
            cfg.MedianWindow = (int)Math.Round(win.Value);
            cfg.Alpha = alpha.Value;
            cfg.Hysteresis = hyst.Value;
            cfg.RiseTolerance = rise.Value;
            cfg.AutoAdjust = _autoAdjust.Checked;

            string reason;
            if (!AppSettings.IsValidGpw(cfg, out reason))
            {
                error = reason + "。";
                return null;
            }
            return cfg;
        }

        private void ResetDefaults()
        {
            GpwConfig d = new GpwConfig();
            if (_deviceCurve)
            {
                // 设备曲线模式只建了「显示灵敏度」下拉，锚点/滤波输入框根本不存在，不能去碰。
                if (_preset != null) _preset.SelectedIndex = 1;
                return;
            }
            _fullMv.Text = d.FullMv.ToString("0.###", CultureInfo.InvariantCulture);
            _emptyMv.Text = d.EmptyMv.ToString("0.###", CultureInfo.InvariantCulture);
            _midOffset.Text = d.MidOffset.ToString("0.###", CultureInfo.InvariantCulture);
            _window.Text = d.MedianWindow.ToString(CultureInfo.InvariantCulture);
            _alpha.Text = d.Alpha.ToString("0.###", CultureInfo.InvariantCulture);
            _hysteresis.Text = d.Hysteresis.ToString("0.###", CultureInfo.InvariantCulture);
            _rise.Text = d.RiseTolerance.ToString("0.###", CultureInfo.InvariantCulture);
            _autoAdjust.Checked = d.AutoAdjust;
        }

        private void AdoptSuggestion()
        {
            GpwConfig cfg = _settings.GetGpwConfig();
            int suggest = GpwBattery.SuggestFullMv(cfg);
            if (suggest <= 0) return;

            DialogResult answer = MessageBox.Show(this,
                string.Format("把满电锚点从 {0:0} mV 调整为 {1} mV 并保存？\n观测最高非充电电压 {2:0} mV，样本 {3} 次。",
                    cfg.FullMv, suggest, cfg.ObservedMaxMv, cfg.Samples),
                "采用建议锚点", MessageBoxButtons.YesNo, MessageBoxIcon.Question);
            if (answer != DialogResult.Yes) return;

            string error;
            GpwConfig edited = ReadConfig(out error);
            if (edited == null)
            {
                MessageBox.Show(this, error, "参数无效", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }
            edited.FullMv = suggest;
            edited.ManualEdited = true;
            string reason;
            if (!_settings.SetGpwConfig(edited, out reason))
            {
                MessageBox.Show(this, reason + "。\n请修改后再保存（不会自动修正）。", "参数无效",
                    MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }
            _fullMv.Text = suggest.ToString("0.###", CultureInfo.InvariantCulture);
            if (_onSaved != null) _onSaved();
            RefreshObserved();
        }

        private void SaveAndClose()
        {
            string error;
            GpwConfig cfg = ReadConfig(out error);
            if (cfg == null)
            {
                MessageBox.Show(this, error + "\n请修改后再保存（不会自动修正）。", "参数无效",
                    MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }
            // 只有手动改过锚点才置 ManualEdited，避免调一下滤波参数就把自动调整永久关掉。
            // 直接用不等比较：值要么来自文本框解析，要么来自原配置，不需要浮点容差。
            if (cfg.FullMv != _originalFullMv || cfg.EmptyMv != _originalEmptyMv)
                cfg.ManualEdited = true;

            string reason;
            if (!_settings.SetGpwConfig(cfg, out reason))
            {
                MessageBox.Show(this, reason + "。\n请修改后再保存（不会自动修正）。", "参数无效",
                    MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }
            if (_onSaved != null) _onSaved();
            DialogResult = DialogResult.OK;
            Close();
        }
    }
}
