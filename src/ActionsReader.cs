using System;
using System.Collections.Generic;

namespace WirelessBattery
{
    internal static class ActionsReader
    {
        public static BatteryResult Read(HidGroup g, Action<string> log)
        {
            HidInterfaceInfo iface = null;
            for (int i = 0; i < g.Interfaces.Count; i++)
            {
                if (g.Interfaces[i].UsagePage == 0xFF90 && g.Interfaces[i].InputLen >= 3) { iface = g.Interfaces[i]; break; }
            }
            if (iface == null)
                return BatteryResult.Fail("Actions 厂商接口", "没有找到 0xFF90 状态接口", "");

            byte[] r = HidNative.GetInputReport(iface, 0x55, iface.InputLen > 0 ? iface.InputLen : 64);
            string raw = r == null ? "" : HidNative.Hex(r);
            log("K02BS 0xFF90/0x55: " + (r == null ? "无响应" : raw));
            if (r == null)
                return BatteryResult.NotSupported("Actions 厂商接口",
                    "接收器没有返回状态报文。请确认耳机已开机并处于 2.4G 模式。", "");

            int b0 = r.Length > 0 ? r[0] : -1;
            int b1 = r.Length > 1 ? r[1] : -1;

            if (b0 >= 0 && b0 <= 100 && (b1 == 0 || b1 == 1))
            {
                return BatteryResult.Success(b0, b1 == 1, "Actions 状态报文（0xFF90 / 0x55）",
                    "电量字节 @0，充电字节 @1", raw);
            }

            if (b0 == 0xAC && b1 == 0xF8)
            {
                return BatteryResult.NotSupported("Actions 状态报文（0xFF90 / 0x55）",
                    "接收器只返回固定状态码 AC F8，未提供电量字段（开关机、充电均不变）。请用耳机语音播报，或切到蓝牙模式。",
                    raw);
            }

            return BatteryResult.NotSupported("Actions 状态报文（0xFF90 / 0x55）",
                "收到了厂商报文，但没有识别出电量字段。原始数据: " + raw, raw);
        }
    }
}
