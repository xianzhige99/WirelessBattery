using System;
using System.Collections.Generic;
using System.Drawing;
using System.Runtime.InteropServices;

namespace WirelessBattery
{
    /// <summary>一个 XInput 槽位的无线手柄读数（四档估算）。</summary>
    public class XInputPadInfo
    {
        public int Slot;             // 0..3
        public byte BatteryType;     // 2 = ALKALINE, 3 = NIMH
        public byte BatteryLevel;    // 0 空 / 1 低 / 2 中 / 3 满
        public int Level;            // 0..100 的估算百分比
    }

    /// <summary>
    /// Xbox / XInput 兼容手柄的电量（F18）。XInput 只给四档（空 / 低 / 中 / 满），
    /// 所以卡片明确标注「档位估算」。零依赖：直接 P/Invoke 系统自带的 xinput1_4.dll（Win8+ 自带）。
    ///
    /// 只有电池类型为 ALKALINE / NIMH 的槽位才出卡片：
    /// DISCONNECTED(0) 是没插；WIRED(1) 是纯有线（没有电池可报）；UNKNOWN(255) 是读不到档位。
    /// 四个槽位各查一次，都是瞬时 API 调用：不起线程、不开 HID 句柄、不轮询（只在既有的每轮扫描里顺手读一次）。
    /// </summary>
    public static class XInputReader
    {
        private const byte BatteryDevTypeGamepad = 0x00;
        private const byte TypeAlkaline = 0x02;
        private const byte TypeNiMh = 0x03;

        [StructLayout(LayoutKind.Sequential)]
        private struct XINPUT_BATTERY_INFORMATION
        {
            public byte BatteryType;
            public byte BatteryLevel;
        }

        [DllImport("xinput1_4.dll", EntryPoint = "XInputGetBatteryInformation")]
        private static extern int XInputGetBatteryInformation(int dwUserIndex, byte devType, out XINPUT_BATTERY_INFORMATION info);

        /// <summary>槽位键：XINPUT:1 .. XINPUT:4（XInput API 不提供型号/名称，只能按槽位建档，见 docs/02 D24）。</summary>
        public static string DeviceKeyForSlot(int slotIndex)
        {
            return "XINPUT:" + (slotIndex + 1).ToString();
        }

        /// <summary>槽位号（0..3）从键里解析；不是合法 XINPUT 键返回 -1。</summary>
        public static int SlotOfKey(string key)
        {
            if (string.IsNullOrEmpty(key)) return -1;
            if (!key.StartsWith("XINPUT:", StringComparison.OrdinalIgnoreCase)) return -1;
            int n;
            if (!int.TryParse(key.Substring(7), out n)) return -1;
            if (n < 1 || n > 4) return -1;
            return n - 1;
        }

        public static bool IsXInputKey(string key)
        {
            return SlotOfKey(key) >= 0;
        }

        /// <summary>
        /// 电池类型 + 档位 → 百分比估算。不是无线电池（断开 / 有线 / 未知）或档位越界返回 null（不出卡片）。
        /// 四档按常见口径映射：空 5%、低 25%、中 60%、满 100%。
        /// </summary>
        public static int? EstimateLevel(byte batteryType, byte batteryLevel)
        {
            if (batteryType != TypeAlkaline && batteryType != TypeNiMh) return null;
            switch (batteryLevel)
            {
                case 0: return 5;
                case 1: return 25;
                case 2: return 60;
                case 3: return 100;
                default: return null;
            }
        }

        public static string BatteryTypeName(byte batteryType)
        {
            if (batteryType == TypeAlkaline) return "ALKALINE";
            if (batteryType == TypeNiMh) return "NIMH";
            return batteryType.ToString();
        }

        public static string LevelName(byte batteryLevel)
        {
            switch (batteryLevel)
            {
                case 0: return "空";
                case 1: return "低";
                case 2: return "中";
                case 3: return "满";
                default: return "未知";
            }
        }

        /// <summary>
        /// 读四个槽位：只返回「无线电池且档位可映射」的手柄。API 不可用（缺 dll / 入口点不存在）时返回已读到的部分，绝不抛异常。
        /// </summary>
        public static List<XInputPadInfo> ReadConnectedPads()
        {
            List<XInputPadInfo> list = new List<XInputPadInfo>();
            for (int slot = 0; slot < 4; slot++)
            {
                try
                {
                    XINPUT_BATTERY_INFORMATION info;
                    int rc = XInputGetBatteryInformation(slot, BatteryDevTypeGamepad, out info);
                    if (rc != 0) continue;                 // 1167 = ERROR_DEVICE_NOT_CONNECTED
                    int? level = EstimateLevel(info.BatteryType, info.BatteryLevel);
                    if (!level.HasValue) continue;
                    XInputPadInfo pad = new XInputPadInfo();
                    pad.Slot = slot;
                    pad.BatteryType = info.BatteryType;
                    pad.BatteryLevel = info.BatteryLevel;
                    pad.Level = level.Value;
                    list.Add(pad);
                }
                catch { break; }                       // dll 缺失：直接放弃，不影响其它设备
            }
            return list;
        }

        /// <summary>把 XInput 读数做成设备卡片模型（gating 由调用方在进这里之前做）。</summary>
        public static DeviceCardModel BuildCard(XInputPadInfo pad)
        {
            string key = DeviceKeyForSlot(pad.Slot);
            DeviceCardModel card = new DeviceCardModel();
            card.DeviceKey = key;
            card.Title = AppSettings.DeviceTitle(key);
            card.Subtitle = "XInput · 四档电量（估算）";
            card.ModeKind = DeviceMode.XInput;
            card.ThemeColor = Color.FromArgb(139, 92, 246);       // 手柄紫：与鼠标绿 / 耳机蓝 / 蓝牙靛蓝区分
            card.Connected = true;
            card.HasLevel = true;
            card.Level = pad.Level;
            card.LevelText = pad.Level + "%";
            card.Charging = false;
            card.IsEstimated = true;
            card.StatusText = "已连接";
            card.StatusLine = "XInput 档位估算 · 空/低/中/满 四档";
            card.EstimateHint = string.Format("XInput 四档估算（{0}），只能精确到四档", LevelName(pad.BatteryLevel));
            card.Detail = string.Format("XInputGetBatteryInformation · 槽位 {0} · BatteryType={1} BatteryLevel={2}",
                pad.Slot + 1, BatteryTypeName(pad.BatteryType), pad.BatteryLevel);
            card.Source = "XInput 档位估算";
            card.Accent = pad.Level < 30 ? Color.FromArgb(240, 68, 56) : card.ThemeColor;
            return card;
        }
    }
}
