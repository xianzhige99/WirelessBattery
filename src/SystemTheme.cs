using System;
using System.Drawing;
using System.Windows.Forms;
using Microsoft.Win32;

namespace WirelessBattery
{
    /// <summary>
    /// F13：系统“应用深浅色”读取（HKCU\...\Themes\Personalize\AppsUseLightTheme）。
    /// 只让<b>托盘右键菜单</b>跟随系统深色；主窗体/卡片保持浅色（全量深色要单独立项）。
    /// </summary>
    internal static class SystemTheme
    {
        private const string PersonalizeKey = @"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize";

        /// <summary>纯函数：AppsUseLightTheme = 0 表示深色；1 / 缺失 / 其它值都按浅色（不赌用户系统版本）。</summary>
        public static bool IsDarkFromValue(int? appsUseLightTheme)
        {
            return appsUseLightTheme.HasValue && appsUseLightTheme.Value == 0;
        }

        /// <summary>当前是否深色。读不到注册表（旧系统/策略限制）按浅色处理，绝不抛异常。</summary>
        public static bool IsDarkApps()
        {
            try
            {
                using (RegistryKey k = Registry.CurrentUser.OpenSubKey(PersonalizeKey))
                {
                    if (k == null) return false;
                    object v = k.GetValue("AppsUseLightTheme");
                    if (v == null) return false;
                    return IsDarkFromValue(Convert.ToInt32(v));
                }
            }
            catch { return false; }
        }
    }

    /// <summary>深色托盘菜单的 ProfessionalColorTable（只覆盖菜单用到的几项，其余沿用默认）。</summary>
    internal sealed class DarkMenuColorTable : ProfessionalColorTable
    {
        private static readonly Color Bg = Color.FromArgb(38, 40, 46);
        private static readonly Color BgBorder = Color.FromArgb(64, 68, 78);
        private static readonly Color Hover = Color.FromArgb(58, 62, 72);
        private static readonly Color Pressed = Color.FromArgb(70, 76, 90);
        private static readonly Color Margin = Color.FromArgb(30, 32, 37);
        private static readonly Color CheckBg = Color.FromArgb(52, 56, 66);

        public override Color ToolStripDropDownBackground { get { return Bg; } }
        public override Color ImageMarginGradientBegin { get { return Margin; } }
        public override Color ImageMarginGradientMiddle { get { return Margin; } }
        public override Color ImageMarginGradientEnd { get { return Margin; } }
        public override Color MenuBorder { get { return BgBorder; } }
        public override Color MenuItemBorder { get { return BgBorder; } }
        public override Color MenuItemSelected { get { return Hover; } }
        public override Color MenuItemSelectedGradientBegin { get { return Hover; } }
        public override Color MenuItemSelectedGradientEnd { get { return Hover; } }
        public override Color MenuItemPressedGradientBegin { get { return Pressed; } }
        public override Color MenuItemPressedGradientEnd { get { return Pressed; } }
        public override Color SeparatorDark { get { return BgBorder; } }
        public override Color SeparatorLight { get { return BgBorder; } }
        public override Color CheckBackground { get { return CheckBg; } }
        public override Color CheckSelectedBackground { get { return CheckBg; } }
        public override Color CheckPressedBackground { get { return CheckBg; } }
        public override Color ToolStripBorder { get { return BgBorder; } }
    }

    /// <summary>深色菜单渲染器：底色走 DarkMenuColorTable，文字强制浅色（否则默认渲染器会画成深字，深底看不清）。</summary>
    internal sealed class DarkMenuRenderer : ToolStripProfessionalRenderer
    {
        public DarkMenuRenderer()
            : base(new DarkMenuColorTable())
        {
            RoundedEdges = false;
        }

        protected override void OnRenderItemText(ToolStripItemTextRenderEventArgs e)
        {
            e.TextColor = e.Item.Enabled ? Color.FromArgb(229, 231, 235) : Color.FromArgb(120, 128, 140);
            base.OnRenderItemText(e);
        }
    }
}
