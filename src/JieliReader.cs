using System;
using System.Collections.Generic;

namespace WirelessBattery
{
    internal static class JieliReader
    {
        public static BatteryResult Read(HidGroup g, Action<string> log)
        {
            HidInterfaceInfo iface = null;
            for (int i = 0; i < g.Interfaces.Count; i++)
            {
                HidInterfaceInfo it = g.Interfaces[i];
                if (it.UsagePage == 0xFF02 && it.OutputLen >= 65) { iface = it; break; }
            }
            if (iface == null)
            {
                for (int i = 0; i < g.Interfaces.Count; i++)
                {
                    if (g.Interfaces[i].UsagePage == 0xFF02) { iface = g.Interfaces[i]; break; }
                }
            }
            if (iface == null)
                return BatteryResult.Fail("杰理 JL_RCSP", "没有找到 0xFF02 厂商接口", "");

            byte[] frame = BuildFrame(0, 0x01);
            log("JIELI TX: " + HidNative.Hex(frame, 16));
            bool ok = HidNative.WriteOutput(iface, frame, 800);
            if (!ok) return BatteryResult.Fail("杰理 JL_RCSP", "发送查询失败", "");
            List<byte[]> replies = HidNative.ReadInputReports(iface, 700, 12);
            string lastRaw = "";
            for (int i = 0; i < replies.Count; i++)
            {
                byte[] r = replies[i];
                lastRaw = HidNative.Hex(r);
                log("JIELI RX: " + lastRaw);
                BatteryResult parsed = ParseBattery(r);
                if (parsed != null) return parsed;
            }
            return BatteryResult.Fail("杰理 JL_RCSP", "没有收到电量 TLV（耳机可能未开机/未连接）", lastRaw);
        }

        private static BatteryResult ParseBattery(byte[] r)
        {
            if (r.Length < 14) return null;
            int start = 0;
            if (r[0] == 0x00 && r.Length > 1 && r[1] == 0xFE) start = 0;
            else if (r[0] == 0xFE) start = 1;
            else return null;
            int baseIdx = start;
            if (r.Length <= baseIdx + 9) return null;
            int len = r[baseIdx + 8] | (r[baseIdx + 9] << 8);
            if (len < 0 || baseIdx + 10 + len + 2 > r.Length) return null;
            int p = baseIdx + 10;
            int end = p + len;
            while (p + 2 <= end)
            {
                int type = r[p];
                int l = r[p + 1];
                if (p + 2 + l > end) break;
                if (type == 0x01 && l >= 1)
                {
                    int level = r[p + 2];
                    if (level >= 0 && level <= 100)
                        return BatteryResult.Success(level, null, "杰理 JL_RCSP（TLV 0x01）", "电量 TLV 0x01", HidNative.Hex(r));
                }
                p += 2 + l;
            }
            return null;
        }

        private static ushort Crc16(byte[] data, int start, int len)
        {
            ushort crc = 0xFFFF;
            for (int i = start; i < start + len; i++)
            {
                crc ^= (ushort)(data[i] << 8);
                for (int b = 0; b < 8; b++)
                {
                    if ((crc & 0x8000) != 0) crc = (ushort)((crc << 1) ^ 0x1021);
                    else crc = (ushort)(crc << 1);
                }
            }
            return crc;
        }

        private static byte[] BuildFrame(byte seq, byte tlvType)
        {
            byte[] f = new byte[65];
            f[0] = 0x00;
            f[1] = 0xFE;
            f[2] = seq;
            f[3] = 0x10;
            f[4] = 0x00;
            f[5] = 0x02;
            f[6] = 0x00;
            f[7] = 0x00;
            f[8] = 0x02;
            f[9] = 0x00;
            f[10] = tlvType;
            f[11] = 0x00;
            ushort crc = Crc16(f, 1, 12);
            f[12] = (byte)(crc >> 8);
            f[13] = (byte)(crc & 0xFF);
            return f;
        }
    }
}
