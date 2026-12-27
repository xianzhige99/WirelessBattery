using System;
using System.Drawing;

namespace WirelessBattery
{
    /// <summary>
    /// 设备类型（只影响配色与展示，不影响读数、协议与任何估算）。
    /// Auto（默认）＝沿用原有按设备名 / 来源的自动判定；用户在卡片右下角「类型」里显式选定后，
    /// 卡片主题色与托盘图标颜色始终按所选类型走（低电红 / 充电黄 / 未知灰 / 琥珀告警这些状态色不变）。
    /// </summary>
    public enum DeviceType
    {
        Auto = 0,
        Mouse,
        Headset,
        Gamepad,
        Keyboard,
        Other
    }

    public static class DeviceTypes
    {
        /// <summary>界面文案（下拉框按枚举顺序列出即可）。</summary>
        public static string Text(DeviceType t)
        {
            switch (t)
            {
                case DeviceType.Mouse: return "鼠标";
                case DeviceType.Headset: return "耳机";
                case DeviceType.Gamepad: return "手柄";
                case DeviceType.Keyboard: return "键盘";
                case DeviceType.Other: return "其他";
                default: return "自动识别";
            }
        }

        /// <summary>落盘文本（Device.&lt;键&gt;.Type）；Auto 返回空串，表示不写这一行（删除条目即回到自动）。</summary>
        public static string Key(DeviceType t)
        {
            switch (t)
            {
                case DeviceType.Mouse: return "mouse";
                case DeviceType.Headset: return "headset";
                case DeviceType.Gamepad: return "gamepad";
                case DeviceType.Keyboard: return "keyboard";
                case DeviceType.Other: return "other";
                default: return "";
            }
        }

        /// <summary>落盘文本 → 枚举（大小写不敏感）；空 / auto / 不认识的值返回 fallback（调用方传 Auto）。</summary>
        public static DeviceType Parse(string text, DeviceType fallback)
        {
            if (string.IsNullOrEmpty(text)) return fallback;
            string s = text.Trim();
            if (s.Equals("mouse", StringComparison.OrdinalIgnoreCase)) return DeviceType.Mouse;
            if (s.Equals("headset", StringComparison.OrdinalIgnoreCase)) return DeviceType.Headset;
            if (s.Equals("gamepad", StringComparison.OrdinalIgnoreCase)) return DeviceType.Gamepad;
            if (s.Equals("keyboard", StringComparison.OrdinalIgnoreCase)) return DeviceType.Keyboard;
            if (s.Equals("other", StringComparison.OrdinalIgnoreCase)) return DeviceType.Other;
            if (s.Equals("auto", StringComparison.OrdinalIgnoreCase)) return DeviceType.Auto;
            return fallback;
        }

        /// <summary>显式类型对应的卡片主题色；Auto 返回 false（不覆盖任何颜色）。</summary>
        public static bool TryCardTheme(DeviceType t, out Color color)
        {
            switch (t)
            {
                case DeviceType.Mouse: color = Color.FromArgb(18, 183, 106); return true;     // 鼠标绿
                case DeviceType.Headset: color = Color.FromArgb(46, 144, 250); return true;   // 耳机蓝
                case DeviceType.Gamepad: color = Color.FromArgb(139, 92, 246); return true;   // 手柄紫
                case DeviceType.Keyboard: color = Color.FromArgb(13, 148, 136); return true;  // 键盘青
                case DeviceType.Other: color = Color.FromArgb(79, 70, 229); return true;      // 其他靛蓝
                default: color = Color.Empty; return false;
            }
        }
    }
}
