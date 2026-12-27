using System;
using System.Collections.Generic;

namespace WirelessBattery
{
    internal static class GenericBatteryReader
    {
        public static BatteryResult Read(HidGroup g, Action<string> log)
        {
            for (int i = 0; i < g.Interfaces.Count; i++)
            {
                BatteryResult r = ReadInterface(g.Interfaces[i], log);
                if (r != null && r.Ok) return r;
            }
            return BatteryResult.Fail("标准 HID 电量", "没有找到 Battery Strength 字段", "");
        }

        public static BatteryResult ReadInterface(HidInterfaceInfo info, Action<string> log)
        {
            List<ValueCap> caps = HidNative.GetValueCaps(info);
            ValueCap featureCap = null;
            ValueCap inputCap = null;
            for (int i = 0; i < caps.Count; i++)
            {
                if (!caps[i].IsBatteryUsage) continue;
                if (caps[i].ReportType == 2 && featureCap == null) featureCap = caps[i];
                if (caps[i].ReportType == 0 && inputCap == null) inputCap = caps[i];
            }

            if (featureCap != null && info.FeatureLen > 0)
            {
                byte[] rep = HidNative.GetFeature(info, featureCap.ReportId, info.FeatureLen);
                if (rep != null)
                {
                    int? v = HidNative.GetUsageValue(info, featureCap, rep);
                    log(string.Format("标准电量 Feature 0x{0:X2}: {1} -> {2}", featureCap.ReportId, HidNative.Hex(rep), v));
                    if (v.HasValue)
                        return Success(info, featureCap, caps, rep, null, v.Value, log);
                }
            }

            if (inputCap != null && info.InputLen > 0)
            {
                List<byte[]> reps = HidNative.ReadInputReports(info, 600, 8);
                for (int i = 0; i < reps.Count; i++)
                {
                    byte[] rep = reps[i];
                    if (rep.Length == 0) continue;
                    int? v = HidNative.GetUsageValue(info, inputCap, rep);
                    if (v.HasValue)
                    {
                        log(string.Format("标准电量 Input 0x{0:X2}: {1} -> {2}", inputCap.ReportId, HidNative.Hex(rep), v));
                        return Success(info, inputCap, caps, null, reps, v.Value, log);
                    }
                }
            }

            return BatteryResult.Fail("标准 HID 电量", "接口没有 Battery Strength 字段", "");
        }

        /// <summary>
        /// 把 Battery System 页（0x85）的充电状态位翻成三态（F17）：
        /// Charging=1 → 充电中；Discharging=1 → 放电中；只有 NotCharging 或都没读到 → 未知（null），不瞎猜。
        /// </summary>
        public static bool? InterpretChargeFlags(bool? charging, bool? discharging)
        {
            if (charging == true) return true;
            if (discharging == true) return false;
            return null;
        }

        /// <summary>读一个布尔状态位：Feature 报告优先复用已取到的同一 ReportId 报文，Input 报告在已读到的报文里找。</summary>
        private static bool? ReadFlag(HidInterfaceInfo info, ValueCap cap, byte[] featureRep, List<byte[]> inputReps)
        {
            try
            {
                if (cap.ReportType == 2)
                {
                    if (info.FeatureLen <= 0) return null;
                    byte[] rep = featureRep;
                    if (rep == null || rep.Length == 0 || rep[0] != cap.ReportId)
                        rep = HidNative.GetFeature(info, cap.ReportId, info.FeatureLen);
                    if (rep == null || rep.Length == 0) return null;
                    int? v = HidNative.GetUsageValue(info, cap, rep);
                    return v.HasValue ? (bool?)(v.Value != 0) : null;
                }
                if (cap.ReportType == 0 && inputReps != null)
                {
                    for (int i = 0; i < inputReps.Count; i++)
                    {
                        byte[] rep = inputReps[i];
                        if (rep == null || rep.Length == 0) continue;
                        int? v = HidNative.GetUsageValue(info, cap, rep);
                        if (v.HasValue) return v.Value != 0;
                    }
                }
            }
            catch { }
            return null;
        }

        private static string FlagText(bool? flag)
        {
            if (!flag.HasValue) return "?";
            return flag.Value ? "1" : "0";
        }

        private static BatteryResult Success(HidInterfaceInfo info, ValueCap cap, List<ValueCap> caps, byte[] featureRep, List<byte[]> inputReps, int value, Action<string> log)
        {
            int level = value;
            int max = cap.LogicalMax;
            if (max > 0 && max != 100 && max != 255) level = (int)Math.Round(value * 100.0 / max);
            else if (max == 255 && value > 100) level = (int)Math.Round(value * 100.0 / 255);
            if (level < 0) level = 0;
            if (level > 100) level = 100;

            // F17：顺手读同一接口上的充电状态位（Battery System 页 0x85 的 Charging / Discharging）。
            // 固件没暴露这些用法就保持三态未知（null），与改前行为一致。
            bool? charging = null;
            bool? chgFlag = null;
            bool? disFlag = null;
            try
            {
                for (int i = 0; i < caps.Count; i++)
                {
                    ValueCap c = caps[i];
                    if (c.IsChargingUsage && chgFlag == null) chgFlag = ReadFlag(info, c, featureRep, inputReps);
                    else if (c.IsDischargingUsage && disFlag == null) disFlag = ReadFlag(info, c, featureRep, inputReps);
                }
                charging = InterpretChargeFlags(chgFlag, disFlag);
                if (chgFlag.HasValue || disFlag.HasValue)
                {
                    if (log != null)
                        log(string.Format("标准电量 充电位: Charging={0} Discharging={1} -> {2}", FlagText(chgFlag), FlagText(disFlag),
                            charging.HasValue ? (charging.Value ? "充电中" : "放电中") : "未知"));
                }
            }
            catch { charging = null; }

            string detail = string.Format("UsagePage=0x{0:X4} Usage=0x{1:X4} ReportID=0x{2:X2} 原始值={3} 上限={4}",
                cap.UsagePage, cap.Usage, cap.ReportId, value, cap.LogicalMax);
            if (charging.HasValue) detail += charging.Value ? " · Charging=1" : " · Discharging=1";
            byte[] raw = featureRep != null ? featureRep : (inputReps != null && inputReps.Count > 0 ? inputReps[0] : new byte[0]);
            return BatteryResult.Success(level, charging, "标准 HID 电量字段（" + cap.Name + "）", detail, HidNative.Hex(raw));
        }
    }
}
