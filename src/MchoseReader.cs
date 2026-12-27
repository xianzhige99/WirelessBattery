using System;
using System.Collections.Generic;
using System.Threading;

namespace WirelessBattery
{
    internal static class MchoseReader
    {
        /// <summary>完整探测链：Feature 0x11/0x06 优先，失败再退 V2。行为与改前一致。</summary>
        public static BatteryResult Read(HidGroup g, Action<string> log)
        {
            ProtocolKind used;
            return ReadProbe(g, log, out used);
        }

        /// <summary>跑探测链，并报告命中的是哪个变体，供路由层写缓存。</summary>
        public static BatteryResult ReadProbe(HidGroup g, Action<string> log, out ProtocolKind used)
        {
            HidInterfaceInfo iface = FindFeatureInterface(g);
            if (iface == null)
            {
                used = ProtocolKind.Unknown;
                return BatteryResult.Fail("MCHOSE 私有协议", "没有找到 Feature Report 配置接口（0xFF01）", "");
            }
            BatteryResult feature = ReadFeatureWith(g, iface, log);
            if (feature != null && feature.Ok) { used = ProtocolKind.MchoseFeature; return feature; }
            BatteryResult v2 = ReadV2(g, log);
            if (v2 != null && v2.Ok) { used = ProtocolKind.MchoseV2; return v2; }
            used = ProtocolKind.Unknown;
            if (v2 != null && v2.Unsupported) return v2;
            return feature;
        }

        /// <summary>按缓存里的命中变体直读，不再尝试另一个变体。</summary>
        public static BatteryResult ReadVariant(HidGroup g, ProtocolKind kind, Action<string> log)
        {
            if (kind == ProtocolKind.MchoseV2) return ReadV2(g, log);
            HidInterfaceInfo iface = FindFeatureInterface(g);
            if (iface == null)
                return BatteryResult.Fail("MCHOSE 私有协议", "没有找到 Feature Report 配置接口（0xFF01）", "");
            return ReadFeatureWith(g, iface, log);
        }

        public static BatteryResult ReadFeature(HidGroup g, Action<string> log)
        {
            HidInterfaceInfo iface = FindFeatureInterface(g);
            if (iface == null)
                return BatteryResult.Fail("MCHOSE 私有协议", "没有找到 Feature Report 配置接口（0xFF01）", "");
            return ReadFeatureWith(g, iface, log);
        }

        private static HidInterfaceInfo FindFeatureInterface(HidGroup g)
        {
            for (int i = 0; i < g.Interfaces.Count; i++)
            {
                HidInterfaceInfo it = g.Interfaces[i];
                if (it.UsagePage == 0xFF01 && it.FeatureLen >= 21) return it;
            }
            for (int i = 0; i < g.Interfaces.Count; i++)
            {
                if (g.Interfaces[i].FeatureLen >= 21) return g.Interfaces[i];
            }
            return null;
        }

        private static BatteryResult ReadFeatureWith(HidGroup g, HidInterfaceInfo iface, Action<string> log)
        {
            string rawText = "";
            for (int attempt = 0; attempt < 3; attempt++)
            {
                byte[] q = new byte[21];
                for (int i = 0; i < q.Length; i++) q[i] = 0xFF;
                q[0] = 0x11;
                q[1] = (byte)(0x06 ^ 0xFF);
                bool sent = HidNative.SetFeature(iface, q);
                log(string.Format("MCHOSE TX(0x11/0x06) attempt {0}: {1}", attempt + 1, sent ? "OK" : "FAIL"));
                if (!sent) { Thread.Sleep(80); continue; }
                Thread.Sleep(120);
                byte[] r = HidNative.GetFeature(iface, 0x11, 21);
                if (r == null) { log("MCHOSE RX: 无响应"); Thread.Sleep(80); continue; }

                byte[] d = new byte[r.Length - 1];
                for (int i = 1; i < r.Length; i++) d[i - 1] = (byte)(r[i] ^ 0xFF);
                rawText = HidNative.Hex(r);
                log("MCHOSE RX: " + rawText);
                log("MCHOSE 解码: " + HidNative.Hex(d));

                bool hasData = false;
                for (int di = 1; di < d.Length; di++) { if (d[di] != 0) { hasData = true; break; } }
                if (!hasData)
                {
                    log("MCHOSE 收到空应答（鼠标可能休眠）");
                    Thread.Sleep(160);
                    continue;
                }

                int bestOffset = -1;
                int bestLevel = 0;
                int bestCharge = 0;
                int[] offsets = new int[] { 10, 8, 12, 9, 7, 13, 6, 14 };
                for (int oi = 0; oi < offsets.Length; oi++)
                {
                    int off = offsets[oi];
                    if (off + 1 >= d.Length) continue;
                    int b = d[off];
                    int c = d[off + 1];
                    if (b >= 0 && b <= 100 && (c == 0 || c == 1))
                    {
                        if (off == 10) { bestOffset = off; bestLevel = b; bestCharge = c; break; }
                        if (bestOffset < 0) { bestOffset = off; bestLevel = b; bestCharge = c; }
                    }
                }
                if (bestOffset >= 0)
                {
                    if (bestLevel == 0 && attempt < 2)
                    {
                        log("MCHOSE 读到 0%，可能是休眠应答，重试...");
                        Thread.Sleep(180);
                        continue;
                    }
                    int level = bestLevel;
                    // A7 V2 Pro+（PID 100A）直接上报 0-100；老型号可能用 1-10 表示 10%-100%
                    if (level > 0 && level <= 10 && g.Pid != 0x100A) level *= 10;
                    string detail = string.Format("电量字节 @{0} = 0x{1:X2}，充电字节 @{2} = 0x{3:X2}", bestOffset, bestLevel, bestOffset + 1, bestCharge);
                    return BatteryResult.Success(level, bestCharge == 1, "MCHOSE 私有协议（Feature 0x11 / 0x06）", detail, rawText);
                }
                Thread.Sleep(80);
            }

            return BatteryResult.Fail("MCHOSE 私有协议",
                "设备没有返回有效电量。请动一下鼠标唤醒，或关闭 MCHOSE HUB 后重试。原始数据: " + rawText,
                rawText);
        }

        public static BatteryResult ReadV2(HidGroup g, Action<string> log)
        {
            HidInterfaceInfo iface = null;
            for (int i = 0; i < g.Interfaces.Count; i++)
            {
                if (g.Interfaces[i].OutputLen >= 64) { iface = g.Interfaces[i]; break; }
            }
            if (iface == null) return null;

            byte[] f = new byte[64];
            f[0] = 0x4D;
            f[1] = 0x01;
            f[2] = 0x01;
            f[3] = 0x00;
            f[4] = 0x00;
            f[5] = 0x09;
            f[6] = 0x00;
            f[7] = 0x00;
            byte chk = 0;
            for (int i = 2; i <= 7; i++) chk ^= f[i];
            f[8] = chk;

            log("MCHOSE 尝试 V2 协议: " + HidNative.Hex(f, 16));
            bool ok = HidNative.WriteOutput(iface, f, 800);
            if (!ok) { log("MCHOSE V2 写入失败"); return null; }
            List<byte[]> replies = HidNative.ReadInputReports(iface, 700, 8);
            for (int i = 0; i < replies.Count; i++)
            {
                byte[] r = replies[i];
                log("MCHOSE V2 RX: " + HidNative.Hex(r));
                if (r.Length >= 21 && r[0] == 0x4D)
                {
                    int level = r[20];
                    int charge = r[19];
                    if (level >= 0 && level <= 100)
                        return BatteryResult.Success(level, charge == 1, "MCHOSE 协议 V2（0x4D / 0x0900）", "电量字节 @20", HidNative.Hex(r));
                }
            }
            return null;
        }
    }
}
