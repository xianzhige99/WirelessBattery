using System;
using System.Collections.Generic;

namespace WirelessBattery
{
    internal static class LogitechReader
    {
        /// <summary>HID++ 2.0 中 0xFF 表示接收器自身/直连设备。</summary>
        public const byte DirectDeviceIndex = 0xFF;
        /// <summary>Solaar 公开特性表：0x1000 Battery Status（百分比）。</summary>
        public const int BatteryStatusFeature = 0x1000;
        /// <summary>Solaar 公开特性表：0x1001 Battery Voltage（毫伏）。</summary>
        public const int BatteryVoltageFeature = 0x1001;
        /// <summary>Solaar 公开特性表：0x1004 Unified Battery（百分比）。</summary>
        public const int UnifiedBatteryFeature = 0x1004;
        /// <summary>HID++ 2.0 的 Device Information（0x0003），function 0 返回 modelId（即设备 PID）。</summary>
        public const int DeviceInfoFeature = 0x0003;
        /// <summary>
        /// 单次探测最多发多少个请求，避免在无电池设备上探测风暴。
        /// 7 个槽位的在场确认 + 长/短两种报文上的特性查询都要算在内。
        /// </summary>
        private const int ProbeBudget = 24;

        public class Outcome
        {
            public BatteryResult Result;
            public ProtocolKind Protocol = ProtocolKind.Unknown;
            public ProbeValueKind Kind = ProbeValueKind.None;
            public int FeatureId;
            public int DeviceIndex = -1;
            /// <summary>是否收到过任何 HID++ 应答：用于区分“设备说没有”和“设备没理我”。</summary>
            public bool Answered;
        }

        /// <summary>完整探测链（调试入口与首次探测共用）。</summary>
        public static BatteryResult Read(HidGroup g, Action<string> log)
        {
            Outcome o = Probe(g, log);
            return o.Result;
        }

        /// <summary>
        /// 首次探测：先用根特征 0x0000 问出“哪些配对槽位真的有设备”，再只在在场槽位上
        /// 找百分比特征（0x1004 → 0x1000），全程无果才退电压特征 0x1001。
        /// 长/短报文各自按报文长度挑接口，避免写到 32 字节的厂商控制口上。
        /// </summary>
        public static Outcome Probe(HidGroup g, Action<string> log)
        {
            Outcome o = new Outcome();
            if (g == null || g.Vid != 0x046D) return o;

            byte[] rids = new byte[] { 0x11, 0x10 };
            int[] devices = new int[] { DirectDeviceIndex, 1, 2, 3, 4, 5, 6 };
            int[] pctFeatures = new int[] { UnifiedBatteryFeature, BatteryStatusFeature };

            int budget = ProbeBudget;
            HidInterfaceInfo presenceIface = null;
            byte presenceRid = 0x11;
            for (int ri = 0; ri < rids.Length && presenceIface == null; ri++)
            {
                HidInterfaceInfo it = PickInterface(g, rids[ri]);
                if (it != null)
                {
                    presenceIface = it;
                    presenceRid = rids[ri];
                }
            }
            if (presenceIface == null) return o;

            // 逐个槽位“先确认在场、再试特性”。只有“根特征正常应答”的槽位才算有设备：
            // 空槽位回错误码，接收器自身（0xFF）也回错误码。
            //
            // 这里按槽位推进而不是先把 7 个槽位扫一遍再统一试特性：空槽位每个要等一个读超时，
            // 先扫完 7 个会把首轮扫描拖到十秒。常见情况（接收器上只挂一只鼠标）只问 0xFF 和
            // 槽位 1 两次就能开始读值；万一槽位 1 上是键盘这种没有电池的设备，再继续往后问。
            int slot = 0;
            while (slot < devices.Length && budget > 0)
            {
                bool presentSlot = false;
                for (; slot < devices.Length; slot++)
                {
                    if (budget <= 0) break;
                    budget--;
                    if (RootPresent(presenceIface, presenceRid, (byte)devices[slot], log))
                    {
                        presentSlot = true;
                        break;
                    }
                }
                if (!presentSlot) break;

                byte deviceIndex = (byte)devices[slot];
                for (int ri = 0; ri < rids.Length; ri++)
                {
                    byte rid = rids[ri];
                    HidInterfaceInfo iface = PickInterface(g, rid);
                    if (iface == null) continue;
                    for (int fi = 0; fi < pctFeatures.Length; fi++)
                    {
                        if (budget <= 0) break;
                        budget--;
                        // Answered 只统计“针对电池特性的查询是否得到应答”。
                        // 在场确认的应答、以及其它无关报文都不能当成“设备说它没有电池”。
                        bool answeredFeature = false;
                        int featureIndex = GetFeatureIndex(iface, rid, deviceIndex, pctFeatures[fi], ref answeredFeature, log);
                        if (answeredFeature) o.Answered = true;
                        if (featureIndex <= 0) continue;
                        BatteryResult r = ReadPercentage(iface, rid, deviceIndex, featureIndex, pctFeatures[fi], log);
                        if (r != null && r.Ok)
                        {
                            o.Result = r;
                            o.Protocol = ProtocolKind.LogitechPercentage;
                            o.Kind = ProbeValueKind.Percentage;
                            o.FeatureId = pctFeatures[fi];
                            o.DeviceIndex = devices[slot];
                            return o;
                        }
                    }
                }

                for (int ri = 0; ri < rids.Length; ri++)
                {
                    byte rid = rids[ri];
                    HidInterfaceInfo iface = PickInterface(g, rid);
                    if (iface == null) continue;
                    if (budget <= 0) break;
                    budget--;
                    bool answeredVolt = false;
                    int featureIndex = GetFeatureIndex(iface, rid, deviceIndex, BatteryVoltageFeature, ref answeredVolt, log);
                    if (answeredVolt) o.Answered = true;
                    if (featureIndex <= 0) continue;
                    BatteryResult v = ReadVoltage(iface, rid, deviceIndex, featureIndex, log);
                    if (v != null && v.HasVoltage)
                    {
                        o.Result = v;
                        o.Protocol = ProtocolKind.LogitechVoltage;
                        o.Kind = ProbeValueKind.Voltage;
                        o.FeatureId = BatteryVoltageFeature;
                        o.DeviceIndex = devices[slot];
                        return o;
                    }
                }

                slot++;
            }

            log("罗技 HID++ 2.0 探测结束：没有找到电池特性");
            o.Result = BatteryResult.Fail("罗技 HID++", "没有找到电池特性", "");
            return o;
        }

        /// <summary>按缓存里的设备索引与特性号直读，不再遍历其它索引/特性。</summary>
        public static Outcome ReadFeature(HidGroup g, int deviceIndex, int featureId, Action<string> log)
        {
            Outcome o = new Outcome();
            if (g == null || g.Vid != 0x046D) return o;
            byte[] rids = new byte[] { 0x11, 0x10 };
            for (int ri = 0; ri < rids.Length; ri++)
            {
                HidInterfaceInfo iface = PickInterface(g, rids[ri]);
                if (iface == null) continue;
                int featureIndex = GetFeatureIndex(iface, rids[ri], (byte)deviceIndex, featureId, ref o.Answered, log);
                if (featureIndex <= 0) continue;
                BatteryResult r;
                if (featureId == BatteryVoltageFeature)
                    r = ReadVoltage(iface, rids[ri], (byte)deviceIndex, featureIndex, log);
                else
                    r = ReadPercentage(iface, rids[ri], (byte)deviceIndex, featureIndex, featureId, log);
                if (r == null) continue;
                if (r.Ok || r.HasVoltage)
                {
                    o.Result = r;
                    o.Protocol = featureId == BatteryVoltageFeature ? ProtocolKind.LogitechVoltage : ProtocolKind.LogitechPercentage;
                    o.Kind = featureId == BatteryVoltageFeature ? ProbeValueKind.Voltage : ProbeValueKind.Percentage;
                    o.FeatureId = featureId;
                    o.DeviceIndex = deviceIndex;
                    return o;
                }
                if (o.Result == null) o.Result = r;
            }
            if (o.Result == null) o.Result = BatteryResult.Fail("罗技 HID++", "没有找到电池特性", "");
            return o;
        }

        /// <summary>
        /// 轻量 ping：只问根特征 0x0000 是否正常应答，不查电池特性、更不读电量值。
        /// 根特征正常应答就认为该槽位上有设备且醒着；否则按未连接处理，
        /// 绝不升级成完整电量读取。
        /// </summary>
        public static bool Ping(HidGroup g, int deviceIndex, Action<string> log)
        {
            if (g == null || g.Vid != 0x046D) return false;
            byte[] rids = new byte[] { 0x11, 0x10 };
            int[] order = deviceIndex >= 0
                ? new int[] { deviceIndex, DirectDeviceIndex, 1, 2, 3, 4, 5, 6 }
                : new int[] { DirectDeviceIndex, 1, 2, 3, 4, 5, 6 };
            for (int ri = 0; ri < rids.Length; ri++)
            {
                HidInterfaceInfo iface = PickInterface(g, rids[ri]);
                if (iface == null) continue;
                for (int di = 0; di < order.Length; di++)
                {
                    if (order[di] < 0) continue;
                    if (RootPresent(iface, rids[ri], (byte)order[di], log)) return true;
                }
            }
            return false;
        }

        /// <summary>
        /// 找“有配对设备在应答”的槽位号。0xFF 是接收器自身，1..6 是配对槽位。
        /// 只问根特征 0x0000，不读电池；返回 -1 表示当前没有任何槽位应答。
        /// </summary>
        public static int FindPresentDevice(HidGroup g, Action<string> log)
        {
            if (g == null || g.Vid != 0x046D) return -1;
            byte[] rids = new byte[] { 0x11, 0x10 };
            for (int ri = 0; ri < rids.Length; ri++)
            {
                HidInterfaceInfo iface = PickInterface(g, rids[ri]);
                if (iface == null) continue;
                for (int di = 1; di <= 6; di++)
                {
                    if (RootPresent(iface, rids[ri], (byte)di, log)) return di;
                }
            }
            return -1;
        }

        /// <summary>
        /// 按报文长度挑接口：HID++ 长报文走 20 字节报告、短报文走 7 字节报告。
        /// 同一个接收器上还有 32 字节的厂商控制口（0xFF00 / usage 0x0004），往它写 20 字节
        /// 报文会被驱动直接拒绝，所以不能只取“第一个输出长度 >= 7”的接口。
        /// 找不到精确长度时只在 <= 20 的接口里退让，绝不落到 32 字节控制口。
        /// </summary>
        private static HidInterfaceInfo PickInterface(HidGroup g, byte rid)
        {
            int want = rid == 0x11 ? 20 : 7;
            HidInterfaceInfo fallback = null;
            for (int i = 0; i < g.Interfaces.Count; i++)
            {
                HidInterfaceInfo it = g.Interfaces[i];
                if (it.OutputLen == want) return it;
                if (it.OutputLen > want && it.OutputLen <= 20
                    && (fallback == null || it.OutputLen < fallback.OutputLen))
                    fallback = it;
            }
            return fallback;
        }

        /// <summary>
        /// 用根特征 0x0000 判断某个设备索引上是否真的有设备：
        /// 空槽位回错误码、接收器自身（0xFF）也回错误码，两者都不算“在场”。
        /// 这样既省查询预算，也不会把“鼠标休眠没人应答”误判成“设备说没有电池”。
        /// </summary>
        private static bool RootPresent(HidInterfaceInfo iface, byte rid, byte deviceIndex, Action<string> log)
        {
            // 在场探测要问 7 个槽位，多数槽位上是空的；用短超时，避免空槽位把首轮扫描拖到 10 秒。
            byte[] reply = Call(iface, rid, deviceIndex, 0x00, 0x00, log, new byte[] { 0x00, 0x00 }, 320);
            if (reply == null || reply.Length < 7) return false;
            if ((reply[3] & 0x80) != 0) return false;
            return true;
        }

        private static BatteryResult ReadPercentage(HidInterfaceInfo iface, byte rid, byte deviceIndex, int featureIndex, int featureId, Action<string> log)
        {
            byte[] reply = Call(iface, rid, deviceIndex, (byte)featureIndex, 0x00, log);
            if (reply == null || reply.Length < 6) return null;
            int level = reply[4];
            int status = reply[5];
            if (level < 0 || level > 100) return null;
            bool? charging = null;
            if (status == 1 || status == 2 || status == 4) charging = true;
            else if (status == 0) charging = false;
            return BatteryResult.Success(level, charging, "罗技 HID++ 2.0",
                string.Format("Feature 0x{0:X4} 电量={1}% 状态={2} 设备索引=0x{3:X2}", featureId, level, status, deviceIndex),
                HidNative.Hex(reply));
        }

        private static BatteryResult ReadVoltage(HidInterfaceInfo iface, byte rid, byte deviceIndex, int featureIndex, Action<string> log)
        {
            byte[] reply = Call(iface, rid, deviceIndex, (byte)featureIndex, 0x00, log);
            if (reply == null || reply.Length < 6) return null;
            // 0x1001 载荷：u16 大端毫伏 + 1 字节 flags。公开文档（OpenLogi 线格式、Linux hid-logitech-hidpp）
            // 都按大端给出，所以这里按大端解码；守卫收敛到锂电真实区间，超出即视为无效读数。
            int mv = (reply[4] << 8) + reply[5];
            if (mv < 1000 || mv > 6000) return null;
            bool? charging = null;
            if (reply.Length > 6)
            {
                // bit7 = 外部供电存在。只有它在位时，低位的充电状态才有意义。
                charging = (reply[6] & 0x80) != 0;
            }
            BatteryResult r = BatteryResult.Fail("罗技 HID++ 电压特征",
                string.Format("Feature 0x{0:X4} 电压={1}mV 设备索引=0x{2:X2}", BatteryVoltageFeature, mv, deviceIndex),
                HidNative.Hex(reply));
            r.HasVoltage = true;
            r.VoltageMv = mv;
            r.Charging = charging;
            return r;
        }

        private static int GetFeatureIndex(HidInterfaceInfo iface, byte rid, byte deviceIndex, int featureId, ref bool answered, Action<string> log)
        {
            byte[] reply = Call(iface, rid, deviceIndex, 0x00, 0x00, log, new byte[] { (byte)(featureId >> 8), (byte)(featureId & 0xFF) });
            if (reply == null) return -1;
            answered = true;
            if (reply.Length < 7) return -1;
            if ((reply[3] & 0x80) != 0) return -1;
            // HID++ 2.0 的 getFeature 应答固定是：
            //   byte4 = 特性索引（0 表示该设备没有这个特性）、byte5 = 特性类型、byte6 = 特性版本。
            // 索引只能取 byte4：byte6 是版本号，早先“从高位往低找第一个非零字节”会把版本号
            // 当成索引（0x1001 会被读成 2 而不是 6），电压特征因此永远定位不到。
            int index = reply[4];
            if (index <= 0) return -1;
            return index;
        }

        /// <summary>
        /// 读设备 PID（0x0003 的 function 0）。电池曲线是按 PID 索引的，
        /// 读不到就回落到通用曲线，所以这里失败不报错，只返回 -1。
        /// 应答参数从 byte4 起：entityCnt, unitId|transport, modelId(大端), extendedModelId(大端)。
        /// </summary>
        public static int ReadModelId(HidGroup g, byte deviceIndex, Action<string> log)
        {
            if (g == null) return -1;
            byte[] rids = new byte[] { 0x11, 0x10 };
            for (int i = 0; i < rids.Length; i++)
            {
                HidInterfaceInfo iface = PickInterface(g, rids[i]);
                if (iface == null) continue;
                int id = ReadModelId(iface, rids[i], deviceIndex, log);
                if (id > 0) return id;
            }
            return -1;
        }

        public static int ReadModelId(HidInterfaceInfo iface, byte rid, byte deviceIndex, Action<string> log)
        {
            if (iface == null) return -1;
            bool answered = false;
            int index = GetFeatureIndex(iface, rid, deviceIndex, DeviceInfoFeature, ref answered, log);
            if (index <= 0) return -1;
            byte[] reply = Call(iface, rid, deviceIndex, (byte)index, 0x00, log);
            if (reply == null || reply.Length < 8) return -1;

            // 规范位置（v0）：entityCnt, unitId|transport, modelId(大端), extendedModelId, capabilities
            int primary = (reply[6] << 8) + reply[7];
            if (LogitechBatteryModel.IsKnownModelPid(primary)) return primary;

            // 新固件（0x0003 v4）在 capabilities 之后追加了无线/有线 Product ID，
            // 规范位拿到的可能不是设备 PID（例如 GPW 给出 0x9490，真正的 0x4079 在后面）。
            for (int i = 4; i + 1 < reply.Length; i++)
            {
                int v = (reply[i] << 8) + reply[i + 1];
                if (LogitechBatteryModel.IsKnownModelPid(v)) return v;
            }
            // 都不在曲线表里时仍返回规范位，供日志排查；曲线会自然回落到通用曲线。
            return primary >= 0x1000 ? primary : -1;
        }

        private static byte[] Call(HidInterfaceInfo iface, byte rid, byte deviceIndex, byte featureIndex, byte function, Action<string> log)
        {
            return Call(iface, rid, deviceIndex, featureIndex, function, log, null);
        }
        /// <summary>HID++ 2.0 请求里的软件号，1..15 轮换，用来把“哪条请求的应答”对上。</summary>
        private static int _swId;

        private static byte[] Call(HidInterfaceInfo iface, byte rid, byte deviceIndex, byte featureIndex, byte function, Action<string> log, byte[] parameters) { return Call(iface, rid, deviceIndex, featureIndex, function, log, parameters, 400); }

        /// <summary>带读超时的版本：在场探测只需要很短的时间窗（有设备几十毫秒内就回），
        /// 用 400ms 等 7 个空槽位会把首轮扫描拖到 10 秒。</summary>
        private static byte[] Call(HidInterfaceInfo iface, byte rid, byte deviceIndex, byte featureIndex, byte function, Action<string> log, byte[] parameters, int readTimeoutMs)
        {
            // HID 报告的缓冲区长度必须等于该报告本身的长度：20 字节报文要发在 20 字节报告上，
            // 7 字节短报文发在 7 字节报告上。写错长度驱动会直接拒绝（WriteOutput 返回 false）。
            int len = iface.OutputLen > 0 ? iface.OutputLen : (rid == 0x11 ? 20 : 7);
            _swId++;
            if (_swId > 15) _swId = 1;
            byte address = (byte)(((function & 0x0F) << 4) | _swId);
            byte[] req = new byte[len];
            req[0] = rid;
            req[1] = deviceIndex;
            req[2] = featureIndex;
            req[3] = address;
            if (parameters != null)
            {
                for (int i = 0; i < parameters.Length && 4 + i < len; i++) req[4 + i] = parameters[i];
            }
            // 同一个接口上连续发请求时，上一轮的应答可能还在缓冲里；先清掉，
            // 否则会把旧报文当成本次结果（特性索引会整体错位一格）。
            // 被动监听线程也要让开：应答只会送到正在读的那个句柄，两边同时读会互相抢。
            BatteryService.LinkPauseUntilTicks = DateTime.UtcNow.AddMilliseconds(1500).Ticks;
            HidNative.ReadInputReports(iface, 30, 16);
            bool ok = HidNative.WriteOutput(iface, req, 500);
            if (!ok) return null;
            List<byte[]> reps = HidNative.ReadInputReports(iface, readTimeoutMs, 8);
            for (int i = 0; i < reps.Count; i++)
            {
                byte[] r = reps[i];
                log("HID++ RX: " + HidNative.Hex(r));
                // 软件号逐次轮换，所以地址字节一致就一定是本次请求的应答；
                // 错误应答的地址字节带 0x80 位，同样算“设备理我了”。
                if (r.Length >= 4 && r[0] == rid && r[1] == deviceIndex && r[2] == featureIndex
                    && (r[3] == address || (r[3] & 0x80) != 0))
                    return r;
            }
            return null;
        }
    }
}
