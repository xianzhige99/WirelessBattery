using System;

namespace WirelessBattery
{
    /// <summary>
    /// 设备卡片的「连接 / 传输模式」。卡片徽标文案与配色、K02BS 的模式切换判断、托盘 tooltip
    /// 一律看这个枚举（或由它派生的文案），不再比较中文字符串——以后改文案不会再把逻辑带坏。
    ///
    /// 落盘格式（Runtime.*.LastMode）仍是中文文案，旧配置原样可读；读取时用 DeviceModes.Parse 解析。
    /// </summary>
    public enum DeviceMode
    {
        Unknown = 0,
        /// <summary>2.4G 私有协议 / 接收器链路。</summary>
        Wireless24G,
        /// <summary>蓝牙链路（含系统 HFP 电量属性）。</summary>
        Bluetooth,
        /// <summary>2.4G 接收器与蓝牙链路同时在线（K02BS 双模）。</summary>
        Dual,
        /// <summary>短暂断连后的冗余观察窗口（「连接中 / 连接波动」）。</summary>
        Transition,
        /// <summary>未连接。</summary>
        Disconnected,
        /// <summary>标准 HID 电量设备（走 USB HID Battery Strength）。</summary>
        Hid,
        /// <summary>XInput 手柄（xinput1_4.dll 四档电量估算）。</summary>
        XInput
    }

    public static class DeviceModes
    {
        /// <summary>枚举 → 界面文案（同时也是 settings.ini 里 LastMode 的落盘写法）。</summary>
        public static string Text(DeviceMode mode)
        {
            switch (mode)
            {
                case DeviceMode.Wireless24G: return "2.4G";
                case DeviceMode.Bluetooth: return "蓝牙";
                case DeviceMode.Dual: return "双模";
                case DeviceMode.Transition: return "连接中";
                case DeviceMode.Disconnected: return "未连接";
                case DeviceMode.Hid: return "HID";
                case DeviceMode.XInput: return "XInput";
                default: return "";
            }
        }

        /// <summary>
        /// 文案 → 枚举（用于读回 settings.ini 的 LastMode）。空值或不认识的值返回 fallback，
        /// 绝不抛异常：旧配置里出现什么写法都不该影响启动卡片。
        /// </summary>
        public static DeviceMode Parse(string text, DeviceMode fallback)
        {
            if (string.IsNullOrEmpty(text)) return fallback;
            string s = text.Trim();
            if (s == "2.4G") return DeviceMode.Wireless24G;
            if (s == "蓝牙") return DeviceMode.Bluetooth;
            if (s == "双模") return DeviceMode.Dual;
            if (s == "连接中") return DeviceMode.Transition;
            if (s == "未连接") return DeviceMode.Disconnected;
            if (s.Equals("HID", StringComparison.OrdinalIgnoreCase)) return DeviceMode.Hid;
            if (s.Equals("XInput", StringComparison.OrdinalIgnoreCase)) return DeviceMode.XInput;
            return fallback;
        }

        /// <summary>K02BS 链路判定 → 卡片模式。文案口径与 K02BSLinkJudge.ModeText 一致。</summary>
        public static DeviceMode FromLinkState(K02BSLinkState state)
        {
            switch (state)
            {
                case K02BSLinkState.Dual: return DeviceMode.Dual;
                case K02BSLinkState.Bluetooth: return DeviceMode.Bluetooth;
                case K02BSLinkState.DongleOnly: return DeviceMode.Wireless24G;
                default: return DeviceMode.Disconnected;
            }
        }
    }
}
