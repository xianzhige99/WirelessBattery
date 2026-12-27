using System;

namespace WirelessBattery
{
    /// <summary>低电量提醒方式（三档）：系统通知 / 仅托盘图标（不弹任何通知，靠图标变色与数字）/ 关闭。</summary>
    public enum AlertMode
    {
        Notify = 0,
        TrayOnly = 1,
        Off = 2
    }

    /// <summary>托盘图标左键单击行为：打开主界面 / 打开设置 / 立即刷新。</summary>
    public enum TrayClickAction
    {
        ShowMain = 0,
        OpenSettings = 1,
        RefreshNow = 2
    }

    /// <summary>
    /// 低电量提醒的纯逻辑：35% 起、每 5% 一档（35 / 30 / 25 / 20 / 15 / 10 / 5）。
    /// 规则（全部可单测，不碰硬件/界面）：
    ///   · 电量 ≥ 40%：重新上膛（state = 0）；
    ///   · 36% ~ 39%：不提醒、也不上膛（避免在 35 附近抖动时反复响）；
    ///   · ≤ 35%：归入所在 5% 档位（35..31→35，30..26→30，…，5..0→5），
    ///     已上膛（state=0）或档位比已提醒的更低 → 提醒一次，state 记为该档位；
    ///   · 充电中不提醒并重新上膛、未连接/没读数不评估：由调用方（TrayContext）处理。
    /// state 含义：0 = 已上膛；5..35 = 已经提醒到的最低档位。落盘在 Runtime.&lt;键&gt;.AlertStep。
    /// </summary>
    public static class LowBatteryAlert
    {
        public const int StartPercent = 35;
        public const int StepPercent = 5;

        /// <summary>把 ≤35 的电量归入所属的 5% 提醒档位（向上取整到 5 的倍数，范围 5..35）。</summary>
        public static int BucketOf(int level)
        {
            if (level < 0) level = 0;
            if (level > 100) level = 100;
            if (level >= StartPercent) return StartPercent;
            int bucket = ((level + StepPercent - 1) / StepPercent) * StepPercent;
            if (bucket < StepPercent) bucket = StepPercent;
            if (bucket > StartPercent) bucket = StartPercent;
            return bucket;
        }

        /// <summary>把每设备起始阈值夹到合法档位：5..35、向下取到 5 的倍数（如 33→30、7→5）。</summary>
        public static int NormalizeThreshold(int startPercent)
        {
            if (startPercent >= StartPercent) return StartPercent;
            if (startPercent <= StepPercent) return StepPercent;
            return (startPercent / StepPercent) * StepPercent;
        }

        /// <summary>
        /// 评估一次读数：返回 true 表示现在应当提醒，newState 是要写回的状态（0 或 5..35）。
        /// 纯函数：不读时间、不碰设置、不弹任何东西。默认起始阈值 35%。
        /// </summary>
        public static bool Evaluate(int level, int state, out int newState)
        {
            return Evaluate(level, state, StartPercent, out newState);
        }

        /// <summary>
        /// 按指定起始阈值评估（F9 每设备阈值：T = 35 → 35/30/…/5；T = 20 → 20/15/10/5）。
        /// 规则：≥ T+5 重新上膛；T &lt; 电量 &lt; T+5 不提醒也不上膛；≤ T 时归入 5% 档位，已上膛或低于已提醒档位则提醒。
        /// </summary>
        public static bool Evaluate(int level, int state, int startPercent, out int newState)
        {
            if (level < 0) level = 0;
            if (level > 100) level = 100;
            if (state < 0 || state > StartPercent) state = 0;
            int threshold = NormalizeThreshold(startPercent);

            if (level >= threshold + StepPercent)
            {
                newState = 0;                       // 回到阈值 +5 以上：重新上膛
                return false;
            }
            if (level > threshold)
            {
                newState = state;                   // 阈值与阈值+5 之间：不提醒也不上膛（防抖动）
                return false;
            }
            int bucket = BucketOf(level);
            if (bucket > threshold) bucket = threshold;
            if (state == 0 || bucket < state)
            {
                newState = bucket;
                return true;
            }
            newState = state;
            return false;
        }

        /// <summary>
        /// 命中一档时是否应该弹系统通知：仅「系统通知」档位且未触发全屏自动静默时才弹。
        /// 仅托盘图标 / 关闭 → 永远不弹。
        /// </summary>
        public static bool ShouldToast(AlertMode mode, bool silentFullscreen, bool foregroundFullscreen)
        {
            if (mode != AlertMode.Notify) return false;
            if (silentFullscreen && foregroundFullscreen) return false;
            return true;
        }

        public static string TitleOf(int level)
        {
            return level <= 10 ? "电量告急" : "电量偏低";
        }

        public static string MessageOf(string deviceTitle, int level)
        {
            string tail = level <= 10 ? "请立即充电。" : "建议尽快充电。";
            return string.Format("{0} 剩 {1}%，{2}", deviceTitle, level, tail);
        }
    }

    /// <summary>F3 设备事件类型：充电开始 / 充电结束 / 断开连接。</summary>
    public enum DeviceEventKind
    {
        None = 0,
        ChargeStart,
        ChargeStop,
        Disconnected
    }

    /// <summary>
    /// F3 设备事件通知的纯判定（默认关闭，设置里勾选后仅在「系统通知」档位生效，且遵守全屏自动静默）：
    /// 充电与连接状态都是三态：-1 未知（首次观察只记录不提醒）、0 否、1 是。
    /// 规则：断开优先；断开时把充电态重置为未知（重连后首次不误报“开始充电”）。
    /// </summary>
    public static class DeviceEventRules
    {
        public static DeviceEventKind Transition(int prevConnected, int prevCharging, bool connected, bool hasLevel, bool charging)
        {
            if (prevConnected == 1 && !connected) return DeviceEventKind.Disconnected;
            if (!connected || !hasLevel) return DeviceEventKind.None;
            if (prevCharging < 0) return DeviceEventKind.None;
            int now = charging ? 1 : 0;
            if (prevCharging == 0 && now == 1) return DeviceEventKind.ChargeStart;
            if (prevCharging == 1 && now == 0) return DeviceEventKind.ChargeStop;
            return DeviceEventKind.None;
        }

        /// <summary>把一次观察折算成要写回的状态（三态整数）。断开时充电态重置为 -1。</summary>
        public static void NextState(int prevConnected, int prevCharging, bool connected, bool hasLevel, bool charging, out int newConnected, out int newCharging)
        {
            newConnected = connected ? 1 : 0;
            if (!connected)
            {
                newCharging = -1;
                return;
            }
            if (!hasLevel)
            {
                newCharging = prevCharging;
                return;
            }
            newCharging = charging ? 1 : 0;
        }
    }
}
