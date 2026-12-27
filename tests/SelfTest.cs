using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Text;
using System.Threading;
using System.Windows.Forms;

namespace WirelessBattery
{
    /// <summary>
    /// 不依赖硬件的自检：阶梯段时长、蓝牙阶梯估算、电压换算与滤波、配置读写、键名白名单。
    /// 由 tests\run-tests.ps1 编译成 bin\tests\SelfTest.exe 后运行，退出码 0 表示全部通过。
    /// 只读硬件之外的纯逻辑，因此可以在任何一台 Windows 上重复执行。
    /// </summary>
    internal static class SelfTestProgram
    {
        private static int _pass;
        private static int _fail;
        private static readonly List<string> _failures = new List<string>();

        private static int Main()
        {
            // 不强制改控制台编码：沿用宿主控制台的代码页，避免中文在 cmd / Windows Terminal 之间来回乱码。
            Console.WriteLine("WirelessBattery self test");
            Console.WriteLine("exe: " + Application.ExecutablePath);
            Console.WriteLine();

            TestSegmentHours();
            TestStageValidation();
            TestWeights();
            TestGpwCurve();
            TestGpwFeed();
            TestDeviceBatteryModel();
            TestGpwFeedWithModel();
            TestConfigRoundTrip();
            TestSafeDeviceId();
            TestEstimateBt();
            TestLadderPause();
            TestGpwValidation();
            TestSanitizeName();
            TestK02BSJudge();
            TestGpwDeviceKeys();
            TestMachineSwitch();
            TestDeviceModes();
            TestScanStateReset();
            TestSettingsConcurrency();
            TestLowBatteryAlert();
            TestFullscreenRect();
            TestNewSettingsRoundTrip();
            TestTrayFilter();
            TestLogitechModelTable();
            TestHidChargeFlags();
            TestTraySummary();
            TestXInputMapping();
            TestLowBatteryThreshold();
            TestDeviceEvents();
            TestBatch3Extras();
            TestDeviceTypeChoice();

            Console.WriteLine();
            Console.WriteLine("PASS " + _pass + "  FAIL " + _fail);
            if (_fail > 0)
            {
                Console.WriteLine("失败项：");
                for (int i = 0; i < _failures.Count; i++) Console.WriteLine("  - " + _failures[i]);
                return 1;
            }
            Console.WriteLine("ALL PASS");
            return 0;
        }

        // ---------------- 断言 ----------------

        private static void Check(bool ok, string name, string detail)
        {
            if (ok)
            {
                _pass++;
                Console.WriteLine("  PASS  " + name);
            }
            else
            {
                _fail++;
                _failures.Add(name + " -> " + detail);
                Console.WriteLine("  FAIL  " + name + "  (" + detail + ")");
            }
        }

        private static void Near(double actual, double expected, double tolerance, string name)
        {
            Check(Math.Abs(actual - expected) <= tolerance, name,
                string.Format(CultureInfo.InvariantCulture, "期望 {0:0.###}，实际 {1:0.###}", expected, actual));
        }

        private static void Equal(int actual, int expected, string name)
        {
            Check(actual == expected, name,
                string.Format(CultureInfo.InvariantCulture, "期望 {0}，实际 {1}", expected, actual));
        }

        // ---------------- 阶梯段时长 ----------------

        private static void TestSegmentHours()
        {
            Console.WriteLine("[阶梯段时长]");
            EstimateConfig cfg = new EstimateConfig();
            cfg.FullHours = 163;

            // 默认权重 8,40,40,8,4（总和 100），对应 100-80 / 80-60 / 60-40 / 40-20 / 20-0
            Near(AppSettings.SegmentHours(cfg, 100, 80), 163 * 0.08, 0.01, "100→80 占满电时间 8%");
            Near(AppSettings.SegmentHours(cfg, 80, 60), 163 * 0.40, 0.01, "80→60 占 40%");
            Near(AppSettings.SegmentHours(cfg, 60, 40), 163 * 0.40, 0.01, "60→40 占 40%");
            Near(AppSettings.SegmentHours(cfg, 40, 20), 163 * 0.08, 0.01, "40→20 占 8%");
            Near(AppSettings.SegmentHours(cfg, 20, 0), 163 * 0.04, 0.01, "20→0 占 4%");

            double sum = 0;
            int[] highs = new int[] { 100, 80, 60, 40, 20 };
            int[] lows = new int[] { 80, 60, 40, 20, 0 };
            for (int i = 0; i < highs.Length; i++) sum += AppSettings.SegmentHours(cfg, highs[i], lows[i]);
            Near(sum, 163, 0.05, "五段之和 = 满电小时数");

            // 非标准阶梯：权重默认（8,40,40,8,4）时中段 60-40 权重最高，
            // 因此 100,50,0 的“50%”并不在中点，上半程应占 68/100（8+40+20）。
            EstimateConfig odd = new EstimateConfig();
            odd.FullHours = 100;
            odd.Stages = new List<int>(new int[] { 100, 50, 0 });
            Near(AppSettings.SegmentHours(odd, 100, 50), 68, 0.01, "默认权重下 100→50 占 68 小时（重段在 60-40）");
            Near(AppSettings.SegmentHours(odd, 50, 0), 32, 0.01, "默认权重下 50→0 占 32 小时");

            // 权重均匀时，两个半程才各占一半——证明时长确实由权重决定，而不是简单对半分。
            EstimateConfig flat = new EstimateConfig();
            flat.FullHours = 100;
            flat.Stages = new List<int>(new int[] { 100, 50, 0 });
            flat.Weights = new List<double>(new double[] { 20, 20, 20, 20, 20 });
            Near(AppSettings.SegmentHours(flat, 100, 50), 50, 0.01, "均匀权重下 100→50 = 50 小时");
            Near(AppSettings.SegmentHours(flat, 50, 0), 50, 0.01, "均匀权重下 50→0 = 50 小时");

            // 非法输入不应崩、不应返回负数
            Near(AppSettings.SegmentHours(cfg, 40, 40), 0, 0.0001, "reported == next 返回 0");
            Near(AppSettings.SegmentHours(null, 100, 80), 0, 0.0001, "cfg 为空返回 0");
        }

        private static void TestStageValidation()
        {
            Console.WriteLine("[阶梯校验]");
            EstimateConfig ok = new EstimateConfig();
            string reason;
            Check(AppSettings.IsValidStageSet(ok, out reason), "默认阶梯 100,80,60,40,20,0 合法", reason);

            EstimateConfig ascending = new EstimateConfig();
            ascending.Stages = new List<int>(new int[] { 80, 100 });
            Check(!AppSettings.IsValidStageSet(ascending, out reason), "升序阶梯被拒", "应判为非法");

            EstimateConfig duplicate = new EstimateConfig();
            duplicate.Stages = new List<int>(new int[] { 100, 100 });
            Check(!AppSettings.IsValidStageSet(duplicate, out reason), "重复档位被拒", "应判为非法");

            EstimateConfig outOfRange = new EstimateConfig();
            outOfRange.Stages = new List<int>(new int[] { 120, 50 });
            Check(!AppSettings.IsValidStageSet(outOfRange, out reason), "超出 0~100 被拒", "应判为非法");

            EstimateConfig single = new EstimateConfig();
            single.Stages = new List<int>(new int[] { 100 });
            Check(!AppSettings.IsValidStageSet(single, out reason), "单档被拒", "应判为非法");
        }

        private static void TestWeights()
        {
            Console.WriteLine("[权重解析]");
            Check(AppSettings.ParseWeights("8,40,40,8,4") != null, "五项权重可解析", "返回 null");
            Check(AppSettings.ParseWeights("8,40,40,8") == null, "四项权重被拒", "应返回 null");
            Check(AppSettings.ParseWeights("8,0,40,8,4") == null, "含 0 的权重被拒", "应返回 null");
            Check(AppSettings.ParseWeights("8，40，40，8，4") != null, "全角逗号可解析", "返回 null");

            double[] shares = AppSettings.NormalizedShares(new List<double>(new double[] { 8, 40, 40, 8, 4 }));
            Near(shares[1], 0.4, 0.0001, "80-60 段占比 40%");
        }

        // ---------------- 电压换算与滤波 ----------------

        private static void TestGpwCurve()
        {
            Console.WriteLine("[电压→百分比]");
            GpwConfig cfg = new GpwConfig();
            Equal(GpwBattery.CurvePercent(cfg, 4200), 100, "满电锚点 4200mV = 100%");
            Equal(GpwBattery.CurvePercent(cfg, 3300), 0, "空电锚点 3300mV = 0%");
            Equal(GpwBattery.CurvePercent(cfg, 5000), 100, "超上限被夹到 100%");
            Equal(GpwBattery.CurvePercent(cfg, 2000), 0, "超下限被夹到 0%");

            bool monotonic = true;
            int prev = -1;
            for (int mv = 3300; mv <= 4200; mv += 10)
            {
                int pct = GpwBattery.CurvePercent(cfg, mv);
                if (pct < prev) { monotonic = false; break; }
                prev = pct;
            }
            Check(monotonic, "3300~4200mV 全程单调不减", "出现回落");

            GpwConfig offset = new GpwConfig();
            offset.MidOffset = 10;
            int mid = GpwBattery.CurvePercent(offset, 3750);
            int plain = GpwBattery.CurvePercent(cfg, 3750);
            Check(mid > plain, "中段 +10% 偏移抬高中段读数", "偏移未生效");
            Equal(GpwBattery.CurvePercent(offset, 4200), 100, "端点不受中段偏移影响");
        }

        private static void TestGpwFeed()
        {
            Console.WriteLine("[电压滤波]");
            GpwConfig cfg = new GpwConfig();
            DateTime now = DateTime.UtcNow;
            bool charging, anomaly;
            double smoothed;

            GpwFilterState st = new GpwFilterState();
            int first = GpwBattery.Feed(cfg, st, 4000, false, now, out charging, out anomaly, out smoothed);
            Check(first >= 0 && !charging && !anomaly, "首次采样给出百分比而非 -1", "first=" + first);

            int hold = GpwBattery.Feed(cfg, st, 4200, true, now, out charging, out anomaly, out smoothed);
            Check(charging, "外部供电标记为充电中", "charging=false");
            Equal(hold, first, "充电中沿用上次显示值");

            GpwFilterState low = new GpwFilterState();
            int zero = GpwBattery.Feed(cfg, low, 2900, false, now, out charging, out anomaly, out smoothed);
            Check(anomaly && zero == 0, "低于 3000mV 判异常并按 0%", "anomaly=" + anomaly + " level=" + zero);

            // 放电态：小幅回升不应让数字跳上去
            GpwFilterState rise = new GpwFilterState();
            for (int i = 0; i < 6; i++) GpwBattery.Feed(cfg, rise, 3800, false, now, out charging, out anomaly, out smoothed);
            int before = rise.Displayed;
            int after = GpwBattery.Feed(cfg, rise, 3810, false, now, out charging, out anomaly, out smoothed);
            Check(after >= before - cfg.Hysteresis, "小幅回升不产生向下跳变", "before=" + before + " after=" + after);

            GpwConfig empty = new GpwConfig();
            empty.FullMv = 4200;
            empty.EmptyMv = 3300;
            GpwFilterState s2 = new GpwFilterState();
            bool dropped = true;
            for (int i = 0; i < 40; i++)
            {
                int pct = GpwBattery.Feed(empty, s2, 4000 - i * 15, false, now, out charging, out anomaly, out smoothed);
                if (pct < 0) { dropped = false; break; }
            }
            Check(dropped, "连续放电 40 轮读数始终有效", "出现 -1");
        }

        // ---------------- 设备级电池模型（G HUB 同源曲线） ----------------

        private static void TestDeviceBatteryModel()
        {
            Console.WriteLine("[设备电池模型]");

            LogitechBatteryModel gpw = LogitechBatteryModel.For(0x4079);
            Check(gpw != null, "PRO WIRELESS(0x4079) 命中设备曲线", "model=null");
            if (gpw == null) return;

            // 参考值取自 G HUB 网页版同一份 battery.xml 的能量曲线（4.186V 满 / 3.479V 空）。
            Near(gpw.PercentFromDischarge(4186), 100.0, 0.6, "4186mV ≈ 100%");
            Near(gpw.PercentFromDischarge(4100), 93.6, 0.8, "4100mV ≈ 93.6%");
            Near(gpw.PercentFromDischarge(4000), 81.4, 0.8, "4000mV ≈ 81.4%");
            Near(gpw.PercentFromDischarge(3800), 47.0, 0.8, "3800mV ≈ 47%");
            Near(gpw.PercentFromDischarge(3700), 15.7, 0.8, "3700mV ≈ 15.7%");
            Near(gpw.PercentFromDischarge(3600), 2.9, 0.8, "3600mV ≈ 2.9%");
            Near(gpw.PercentFromDischarge(3480), 0.0, 0.6, "3480mV = 0%");

            // 与通用曲线的差异：低压区旧实现会高报近 20 个点，这正是本次要修的问题。
            GpwConfig cfg = new GpwConfig();
            int generic = GpwBattery.CurvePercent(cfg, 3700);
            int device = (int)Math.Round(gpw.PercentFromDischarge(3700));
            Check(generic - device >= 15,
                "低压区通用曲线比设备曲线高报 15 点以上（旧实现的偏差）",
                "generic=" + generic + " device=" + device);

            // 单调性：电压升高电量不能下降
            bool monotonic = true;
            double prev = -1;
            for (int mv = 3480; mv <= 4186; mv += 5)
            {
                double p = gpw.PercentFromDischarge(mv);
                if (p < prev - 0.001) { monotonic = false; break; }
                prev = p;
            }
            Check(monotonic, "设备曲线单调不降", "出现回落");

            Check(LogitechBatteryModel.For(0x1234) == null, "未收录的 PID 回落到通用曲线", "意外命中");
            Check(LogitechBatteryModel.For(-1) == null, "PID=-1 不查表", "意外命中");

            Check(gpw.HasChargeCurve, "带充电曲线", "缺充电曲线");
            Near(gpw.PercentFromCharge(3929), 10.0, 1.0, "充电曲线 3929mV ≈ 10%");
            Check(gpw.HasSlots, "带充电时间表", "缺时间表");
            Near(gpw.PercentFromSlots(30), 85.0, 1.5, "充电时间表 30 分钟 ≈ 85%");
            Near(gpw.StableMv, 4100, 0.5, "平台区阈值 4100mV");
        }

        private static void TestGpwFeedWithModel()
        {
            Console.WriteLine("[设备模型 + 滤波]");
            LogitechBatteryModel gpw = LogitechBatteryModel.For(0x4079);
            if (gpw == null) { Check(false, "设备模型可用", "model=null"); return; }
            GpwConfig cfg = new GpwConfig();
            DateTime t0 = new DateTime(2026, 11, 1, 8, 0, 0, DateTimeKind.Utc);
            bool charging, anomaly, deviceCurve;
            double smoothed;

            // 放电：走设备曲线，同电压下与通用曲线不同
            GpwFilterState st = new GpwFilterState();
            int lv = GpwBattery.Feed(cfg, gpw, st, 3700, false, t0, out charging, out anomaly, out smoothed, out deviceCurve);
            Check(deviceCurve, "放电时使用设备曲线", "deviceCurve=false");
            Equal(lv, 16, "3700mV 显示 16%（设备曲线）");

            // 充电：先有一个放电读数，再插线；进入平台区后按时间表推进
            GpwFilterState ch = new GpwFilterState();
            int start = GpwBattery.Feed(cfg, gpw, ch, 3800, false, t0, out charging, out anomaly, out smoothed, out deviceCurve);
            Equal(start, 47, "3800mV 放电显示 47%（设备曲线）");

            int a = GpwBattery.Feed(cfg, gpw, ch, 3900, true, t0.AddMinutes(1), out charging, out anomaly, out smoothed, out deviceCurve);
            Check(charging && deviceCurve, "充电态标记正确", "charging=" + charging);
            Check(Math.Abs(a - start) <= 2, "刚插线数字不跳变", "start=" + start + " a=" + a);

            int b = GpwBattery.Feed(cfg, gpw, ch, 4100, true, t0.AddMinutes(2), out charging, out anomaly, out smoothed, out deviceCurve);
            int c = GpwBattery.Feed(cfg, gpw, ch, 4200, true, t0.AddMinutes(32), out charging, out anomaly, out smoothed, out deviceCurve);
            Check(c >= 80, "平台区充 30 分钟后推进到 80% 以上（时间表）", "level=" + c);
            Check(c >= b, "充电过程中数字不回退", "b=" + b + " c=" + c);

            // 拔线：回到放电曲线口径（85% 起步，允许滞回，不该掉到 80 以下）
            int d = GpwBattery.Feed(cfg, gpw, ch, 4000, false, t0.AddMinutes(33), out charging, out anomaly, out smoothed, out deviceCurve);
            Check(!charging && d >= 80, "拔线后回到放电曲线口径", "charging=" + charging + " d=" + d);
        }

        // ---------------- 配置读写 ----------------

        private static void TestConfigRoundTrip()
        {
            Console.WriteLine("[配置读写]");
            string dir = Path.Combine(Path.GetTempPath(), "wb_selftest_" + System.Diagnostics.Process.GetCurrentProcess().Id);
            string path = Path.Combine(dir, "settings.ini");
            try
            {
                if (Directory.Exists(dir)) Directory.Delete(dir, true);
                Directory.CreateDirectory(dir);

                AppSettings a = new AppSettings();
                a.IntervalSeconds = 45;
                a.MachineTag = "deadbeef";
                a.CloseToTray = false;
                a.AutoStartWanted = false;
                a.SetDeviceEnabled("BT:TEST HEADSET", false);
                a.SetDeviceName("MCHOSE", "我的鼠标");
                a.GetEstimateConfig("K02BS").FullHours = 77;
                a.GetGpwConfig().FullMv = 4150;
                a.Probes["3837_100A"] = new ProbeRecord();
                a.Probes["3837_100A"].Protocol = ProtocolKind.MchoseFeature;
                a.Probes["3837_100A"].ValueKind = ProbeValueKind.Percentage;
                a.Probes["3837_100A"].Firmware = 5173;
                a.Probes["3837_100A"].StampUtc = DateTime.UtcNow;
                a.Probes["3837_100A"].UntilUtc = DateTime.UtcNow.AddDays(1);

                Check(ConfigStore.Save(path, a), "写盘成功", "Save 返回 false");
                Check(!File.Exists(path + ".tmp"), "不残留 .tmp 临时文件", "发现 .tmp");

                AppSettings b = new AppSettings();
                ConfigStore.Load(path, b);

                Equal(b.IntervalSeconds, 45, "Interval 往返一致");
                Check(!b.CloseToTray, "CloseToTray 往返一致", "实际为 true");
                Check(!b.AutoStartWanted, "AutoStartWanted 往返一致", "实际为 true");
                Check(!b.IsDeviceEnabled("BT:TEST HEADSET"), "未勾选状态往返一致", "实际为已勾选");
                Check(b.GetDeviceName("MCHOSE") == "我的鼠标", "自定义设备名往返一致", "实际为空或不同");
                Near(b.GetEstimateConfig("K02BS").FullHours, 77, 0.001, "满电小时往返一致");
                Near(b.GetGpwConfig().FullMv, 4150, 0.001, "电压锚点往返一致");

                ProbeRecord pr;
                Check(b.Probes.TryGetValue("3837_100A", out pr) && pr.Protocol == ProtocolKind.MchoseFeature,
                    "协议路由缓存往返一致", "缓存丢失或协议不同");
                Check(pr != null && pr.Firmware == 5173, "固件指纹往返一致", "指纹丢失");
                Check(b.MachineTag == "deadbeef", "机器指纹往返一致", "实际为 " + b.MachineTag);
            }
            catch (Exception ex)
            {
                Check(false, "配置读写不抛异常", ex.Message);
            }
            finally
            {
                try { if (Directory.Exists(dir)) Directory.Delete(dir, true); } catch { }
            }
        }

        private static void TestSafeDeviceId()
        {
            Console.WriteLine("[型号级键白名单]");
            Check(ConfigStore.IsSafeDeviceId("MCHOSE"), "MCHOSE 合法", "被拒");
            Check(ConfigStore.IsSafeDeviceId("K02BS"), "K02BS 合法", "被拒");
            Check(ConfigStore.IsSafeDeviceId("046D:C539"), "046D:C539 合法", "被拒");
            Check(ConfigStore.IsSafeDeviceId("BT:XIBERIA K02BS"), "BT:<名称> 合法", "被拒");

            Check(!ConfigStore.IsSafeDeviceId(@"HID\VID_046D&PID_C539&MI_02"), "实例路径被拒", "应被拒");
            Check(!ConfigStore.IsSafeDeviceId(@"USB\VID_046D&PID_C539"), "USB 实例路径被拒", "应被拒");
            Check(!ConfigStore.IsSafeDeviceId("BTHENUM#{0000}#7"), "BTHENUM 实例 ID 被拒", "应被拒");
            Check(!ConfigStore.IsSafeDeviceId("{a45c254e-df1c-4efd-8020-67d146a850e0}"), "GUID 键被拒", "应被拒");
            Check(!ConfigStore.IsSafeDeviceId(""), "空键被拒", "应被拒");
        }

        private static void TestEstimateBt()
        {
            Console.WriteLine("[蓝牙阶梯估算]");
            AppSettings s = new AppSettings();   // K02BS 默认开启估算、163 小时
            double used;
            int next;
            bool invalid;
            string reason;
            int projected;

            int shown = s.EstimateBt("K02BS", 80, out used, out next, out invalid, out reason, out projected);
            Check(!invalid, "上报 80% 属于阶梯，通过校验", reason);
            Check(shown >= next && shown <= 80, "推算值落在 [下一档, 上报值]", "shown=" + shown + " next=" + next);
            Equal(next, 60, "80% 的下一档是 60%");

            int bad = s.EstimateBt("K02BS", 45, out used, out next, out invalid, out reason, out projected);
            Check(invalid, "上报 45% 不在阶梯，判为设置有误", "未判为非法");
            Equal(bad, 45, "非法上报值原样显示");
            Check(!string.IsNullOrEmpty(reason), "非法时有原因文案", "原因为空");

            // 上报值跳档：锚点重置，已保持时间归零
            s.EstimateBt("K02BS", 60, out used, out next, out invalid, out reason, out projected);
            Near(used, 0, 0.001, "阶梯跳变后重新计时");
        }

        /// <summary>GPW 型号级键的两种写法（冒号/下划线）都要认出来。</summary>
        private static void TestGpwDeviceKeys()
        {
            Console.WriteLine("[GPW 设备键]");
            Check(AppSettings.IsGpwDeviceKey("046D:C539"), "046D:C539（冒号）识别为 GPW", "被漏判");
            Check(AppSettings.IsGpwDeviceKey("046D_C539"), "046D_C539（下划线）识别为 GPW", "被漏判");
            Check(AppSettings.IsGpwDeviceKey("046d:4079"), "小写也能识别", "被漏判");
            Check(AppSettings.IsGpwDeviceKey("046D:C088"), "有线键识别为 GPW", "被漏判");
            Check(!AppSettings.IsGpwDeviceKey("046D:C232"), "键盘 C232 不算 GPW", "被误判");
            Check(!AppSettings.IsGpwDeviceKey("K02BS"), "K02BS 不算 GPW", "被误判");
            Check(!AppSettings.IsGpwDeviceKey(""), "空键不算 GPW", "被误判");
        }

        /// <summary>
        /// 换电脑：settings.ini 拷到另一台机器后，不能把上一台机器的“最近见到”当成本机的，
        /// 否则会冒出一张永远“未连接”的设备卡。勾选状态必须保留。
        /// </summary>
        private static void TestMachineSwitch()
        {
            Console.WriteLine("[换机器]");
            string path = Path.Combine(Application.StartupPath, "settings.ini");
            string backup = path + ".selftest.bak";
            bool hadFile = File.Exists(path);
            try
            {
                if (hadFile) File.Copy(path, backup, true);

                AppSettings a = new AppSettings();
                a.MachineTag = "deadbeef";
                a.NoteSeen("MCHOSE");
                a.NoteSeen("K02BS");
                a.SetDeviceEnabled("MCHOSE", false);
                ConfigStore.Save(path, a);

                AppSettings b = AppSettings.Load();
                Check(b.GetLastSeenUtc("MCHOSE") == DateTime.MinValue,
                    "换机器后 GetLastSeenUtc 为空（占位卡的守卫条件）", "仍能取到旧时间");
                Check(b.DeviceLastSeen.Count == 0, "换机器后清空「最近见到」，不再复现别机的设备卡",
                    "仍残留 " + b.DeviceLastSeen.Count + " 条");
                Check(b.MachineTag == AppSettings.CurrentMachineTag(), "指纹改写为本机", "指纹未更新");
                Check(!b.IsDeviceEnabled("MCHOSE"), "勾选状态不受影响（仍为取消）", "勾选状态被重置");
                Check(b.IntervalSeconds == 60 || b.IntervalSeconds > 0, "其余配置保留", "配置丢失");
            }
            catch (Exception ex)
            {
                Check(false, "换机器处理不抛异常", ex.Message);
            }
            finally
            {
                try
                {
                    if (hadFile) File.Copy(backup, path, true);
                    else if (File.Exists(path)) File.Delete(path);
                    if (File.Exists(backup)) File.Delete(backup);
                }
                catch { }
            }
        }

        /// <summary>
        /// 阶梯计时暂停/恢复：关机或未确认期间不应让「已保持」继续增长。
        /// 锚点在 3 小时前、其中暂停了 2 小时 → 恢复后只应计入 1 小时。
        /// </summary>
        private static void TestLadderPause()
        {
            Console.WriteLine("[阶梯计时暂停]");
            AppSettings s = new AppSettings();
            const string key = "K02BS";
            RuntimeState st = s.GetRuntime(key);
            DateTime now = DateTime.UtcNow;
            st.HasBtStage = true;
            st.BtStage = 80;
            st.BtStageUtc = now.AddHours(-3);
            st.PausedUtc = now.AddHours(-2);

            s.ResumeLadder(key);
            double kept = (DateTime.UtcNow - st.BtStageUtc).TotalHours;
            Check(Math.Abs(kept - 1.0) < 0.05, "暂停 2 小时不计入已保持（应剩 1 小时）",
                "实际 " + kept.ToString("0.##", CultureInfo.InvariantCulture) + " 小时");
            Check(st.PausedUtc == DateTime.MinValue, "恢复后清空暂停标记", "未清空");

            s.PauseLadder(key);
            DateTime first = st.PausedUtc;
            s.PauseLadder(key);
            Check(st.PausedUtc == first, "重复暂停不推迟暂停时刻（幂等）", "暂停时刻被改动");

            s.ResumeLadder(key);
            Check(st.PausedUtc == DateTime.MinValue, "再次恢复清空标记", "未清空");
            s.ResumeLadder(key);
            Check(st.PausedUtc == DateTime.MinValue, "未暂停时恢复是空操作", "状态被改动");
        }

        private static void TestGpwValidation()
        {
            Console.WriteLine("[电压参数校验]");
            string reason;
            Check(AppSettings.IsValidGpw(new GpwConfig(), out reason), "默认参数合法", reason);

            GpwConfig bad = new GpwConfig();
            bad.EmptyMv = 4300;
            Check(!AppSettings.IsValidGpw(bad, out reason), "空电≥满电被拒", "应被拒");

            GpwConfig tooHigh = new GpwConfig();
            tooHigh.FullMv = 5000;
            Check(!AppSettings.IsValidGpw(tooHigh, out reason), "满电锚点超 4500mV 被拒", "应被拒");

            GpwConfig alpha = new GpwConfig();
            alpha.Alpha = 0.9;
            Check(!AppSettings.IsValidGpw(alpha, out reason), "EMA α 超 0.5 被拒", "应被拒");
        }

        private static void TestSanitizeName()
        {
            Console.WriteLine("[设备名清洗]");
            Check(ConfigStore.SanitizeName("  A\r\nB\tC  ") == "ABC", "剥离换行/制表符并去首尾空白", "结果不符合预期");
            Check(ConfigStore.SanitizeName("   ") == "", "纯空白视为空", "未清空");
            Check(ConfigStore.SanitizeName(null) == "", "null 视为空", "未返回空串");
            string longName = new string('长', 40);
            Check(ConfigStore.SanitizeName(longName).Length == ConfigStore.MaxDeviceNameLength,
                "超长名截断到 32 字", "长度不一致");
        }

        /// <summary>
        /// K02BS 链路判定真值表。两条硬约束：
        ///   1) 只有接收器在线（dongle=true、蓝牙=false）默认不能算「已连接」；
        ///   2) HFP 电量属性不算连接证据——关机后它仍会残留，不能进 Decide 的输入。
        /// </summary>
        private static void TestK02BSJudge()
        {
            Console.WriteLine("[K02BS 链路判定]");

            Equal((int)K02BSLinkJudge.Decide(false, false), (int)K02BSLinkState.None, "都没有 → None");
            Equal((int)K02BSLinkJudge.Decide(true, false), (int)K02BSLinkState.DongleOnly, "只有接收器 → DongleOnly");
            Equal((int)K02BSLinkJudge.Decide(false, true), (int)K02BSLinkState.Bluetooth, "蓝牙链路通 → Bluetooth");
            Equal((int)K02BSLinkJudge.Decide(true, true), (int)K02BSLinkState.Dual, "接收器 + 蓝牙 → Dual");

            Check(!K02BSLinkJudge.CountsAsConnected(K02BSLinkState.None), "None 不算已连接", "应为 true");
            Check(!K02BSLinkJudge.CountsAsConnected(K02BSLinkState.DongleOnly),
                "只有接收器不算已连接（耳机关机不骗人）", "应为 true");
            Check(K02BSLinkJudge.CountsAsConnected(K02BSLinkState.Bluetooth), "蓝牙连接算已连接", "应为 false");
            Check(K02BSLinkJudge.CountsAsConnected(K02BSLinkState.Dual), "双模算已连接", "应为 false");

            Check(K02BSLinkJudge.ModeText(K02BSLinkState.Dual) == "双模", "Dual 文案为双模", "文案不符");
            Check(K02BSLinkJudge.ModeText(K02BSLinkState.DongleOnly) == "2.4G", "DongleOnly 文案为 2.4G", "文案不符");
            Check(K02BSLinkJudge.ModeText(K02BSLinkState.None) == "未连接", "None 文案为未连接", "文案不符");
        }

        /// <summary>
        /// 模式枚举（P1-3）：文案↔枚举往返、K02BS 判定映射、徽标配色按枚举取色。
        /// 以后把「双模」改叫别的词，逻辑与配色都不受影响——因为再没有地方比较中文字符串。
        /// </summary>
        private static void TestDeviceModes()
        {
            Console.WriteLine("[模式枚举]");
            DeviceMode[] all = new DeviceMode[]
            {
                DeviceMode.Wireless24G, DeviceMode.Bluetooth, DeviceMode.Dual,
                DeviceMode.Transition, DeviceMode.Disconnected, DeviceMode.Hid, DeviceMode.XInput
            };
            bool roundTrip = true;
            for (int i = 0; i < all.Length; i++)
            {
                string text = DeviceModes.Text(all[i]);
                if (text.Length == 0 || DeviceModes.Parse(text, DeviceMode.Unknown) != all[i]) roundTrip = false;
            }
            Check(roundTrip, "七种模式 文案↔枚举 往返一致", "存在对不上的取值");
            Check(DeviceModes.Text(DeviceMode.XInput) == "XInput" && DeviceModes.Parse("xinput", DeviceMode.Unknown) == DeviceMode.XInput,
                "XInput 模式文案与解析（大小写不敏感）", "XInput 映射不符");
            Check(DeviceModes.Parse("", DeviceMode.Dual) == DeviceMode.Dual, "空文案回落 fallback", "未回落");
            Check(DeviceModes.Parse("不认识", DeviceMode.Bluetooth) == DeviceMode.Bluetooth, "未知文案回落 fallback", "未回落");
            Check(DeviceModes.Parse("hid", DeviceMode.Unknown) == DeviceMode.Hid, "HID 文案大小写不敏感", "未识别");
            Check(DeviceModes.Text(DeviceMode.Unknown) == "", "Unknown 无文案", "应返回空串");

            Check(DeviceModes.FromLinkState(K02BSLinkState.Dual) == DeviceMode.Dual, "Dual → 双模", "映射不符");
            Check(DeviceModes.FromLinkState(K02BSLinkState.Bluetooth) == DeviceMode.Bluetooth, "Bluetooth → 蓝牙", "映射不符");
            Check(DeviceModes.FromLinkState(K02BSLinkState.DongleOnly) == DeviceMode.Wireless24G, "DongleOnly → 2.4G", "映射不符");
            Check(DeviceModes.FromLinkState(K02BSLinkState.None) == DeviceMode.Disconnected, "None → 未连接", "映射不符");
            Check(DeviceModes.Text(DeviceModes.FromLinkState(K02BSLinkState.Dual)) == K02BSLinkJudge.ModeText(K02BSLinkState.Dual)
                && DeviceModes.Text(DeviceModes.FromLinkState(K02BSLinkState.Bluetooth)) == K02BSLinkJudge.ModeText(K02BSLinkState.Bluetooth)
                && DeviceModes.Text(DeviceModes.FromLinkState(K02BSLinkState.DongleOnly)) == K02BSLinkJudge.ModeText(K02BSLinkState.DongleOnly)
                && DeviceModes.Text(DeviceModes.FromLinkState(K02BSLinkState.None)) == K02BSLinkJudge.ModeText(K02BSLinkState.None),
                "链路判定→枚举→文案 与 K02BSLinkJudge.ModeText 完全一致", "文案出现漂移");

            DeviceCardModel card = new DeviceCardModel();
            card.ModeKind = DeviceMode.Dual;
            Check(card.Mode == "双模", "卡片 Mode 文案由 ModeKind 派生", "实际为 " + card.Mode);
            card.ModeKind = DeviceMode.Transition;
            Check(card.Mode == "连接中", "切换 ModeKind 后文案随之变化", "实际为 " + card.Mode);

            Check(DeviceCard.BadgeBack(DeviceMode.Dual) != DeviceCard.BadgeBack(DeviceMode.Wireless24G)
                && DeviceCard.BadgeBack(DeviceMode.Wireless24G) != DeviceCard.BadgeBack(DeviceMode.Bluetooth)
                && DeviceCard.BadgeBack(DeviceMode.Bluetooth) != DeviceCard.BadgeBack(DeviceMode.Transition)
                && DeviceCard.BadgeBack(DeviceMode.Transition) != DeviceCard.BadgeBack(DeviceMode.Disconnected),
                "徽标底色按枚举区分（双模/2.4G/蓝牙/连接中/未连接两两不同）", "枚举间配色串了");
            Check(DeviceCard.BadgeBack(DeviceMode.Disconnected) == DeviceCard.BadgeBack(DeviceMode.Unknown),
                "未知与未连接同色（与旧版一致）", "配色不一致");
        }

        /// <summary>
        /// 扫描异常复位（P1-1）：扫描体抛异常时，finally 必须复位 _scanActive（否则 GPW 被动监听线程
        /// 会永远让路）、清掉本轮未枚举到的路由缓存。用 ScanBodyEntered 在扫描一开始注入异常，
        /// 不触碰任何硬件；钩子在第一个语句就抛，所以扫描体后面的枚举/探测都不会执行。
        /// </summary>
        private static void TestScanStateReset()
        {
            Console.WriteLine("[扫描异常复位]");
            string dir = Path.Combine(Path.GetTempPath(), "wb_selftest_scan_" + System.Diagnostics.Process.GetCurrentProcess().Id);
            string path = Path.Combine(dir, "settings.ini");
            try
            {
                if (Directory.Exists(dir)) Directory.Delete(dir, true);
                Directory.CreateDirectory(dir);

                AppSettings s = new AppSettings(path);
                BatteryService svc = new BatteryService(s);
                ProtocolRouter router = new ProtocolRouter(s);
                // 先放一条旧缓存：扫描收尾的 EndScan 必须把它清掉（本轮还没 NotePresent 过任何型号）。
                router.RecordSuccess("3837_100A", ProtocolKind.MchoseFeature, ProbeValueKind.Percentage, 0, 1234, -1);
                Check(s.Probes.ContainsKey("3837_100A"), "注入前：探测缓存存在", "缓存未写入");

                bool threw = false;
                BatteryService.ScanBodyEntered = delegate { throw new InvalidOperationException("selftest: boom"); };
                try
                {
                    svc.Scan();
                }
                catch (InvalidOperationException)
                {
                    threw = true;
                }
                finally
                {
                    BatteryService.ScanBodyEntered = null;
                }
                Check(threw, "故障注入：异常从 Scan 抛出（不被吞）", "异常被吞掉");
                Check(!BatteryService.ScanInProgress, "异常后 _scanActive 已复位", "仍为 true：GPW 监听线程会永久让路");
                Check(!s.Probes.ContainsKey("3837_100A"), "异常后仍执行 EndScan 清掉过期缓存", "旧缓存残留");

                // 复位之后必须还能再次进入扫描体（没有留下“卡死”的状态）。
                int calls = 0;
                BatteryService.ScanBodyEntered = delegate { calls++; throw new InvalidOperationException("selftest: boom2"); };
                try { svc.Scan(); }
                catch (InvalidOperationException) { }
                finally { BatteryService.ScanBodyEntered = null; }
                Check(calls == 1 && !BatteryService.ScanInProgress, "复位后再次调用仍能进入扫描体并再次复位", "第二次调用未进入扫描体或未复位");
            }
            catch (Exception ex)
            {
                Check(false, "扫描复位测试不抛意外异常", ex.GetType().Name + ": " + ex.Message);
            }
            finally
            {
                BatteryService.ScanBodyEntered = null;
                try { if (Directory.Exists(dir)) Directory.Delete(dir, true); } catch { }
            }
        }

        private static volatile bool _stressStop;

        /// <summary>
        /// 配置并发与失败重试（P1-2）：
        ///   1) 写失败时待写状态不能丢（旧实现先把 dirty 清零 → 这次改动永远丢了）；
        ///   2) 只有写盘成功才清挂起标记，之后再有改动又变待写；
        ///   3) 一个线程像扫描线程那样狂改字典，另一个像界面线程那样狂保存：
        ///      不抛异常、不死锁、落盘文件始终可解析、不残留 .tmp。
        /// </summary>
        private static void TestSettingsConcurrency()
        {
            Console.WriteLine("[配置并发与失败重试]");
            string dir = Path.Combine(Path.GetTempPath(), "wb_selftest_cfg_" + System.Diagnostics.Process.GetCurrentProcess().Id);
            try
            {
                if (Directory.Exists(dir)) Directory.Delete(dir, true);
                Directory.CreateDirectory(dir);

                // ---- 1) 写失败不丢挂起标记 ----
                string blocked = Path.Combine(dir, "blocked.ini");
                Directory.CreateDirectory(blocked);     // 目标路径被目录占着：写盘必然失败
                AppSettings bad = new AppSettings(blocked);
                Check(!bad.HasPendingSave, "初始没有挂起改动", "初始即为待写");
                bad.SaveDeferred();
                Check(bad.HasPendingSave, "SaveDeferred 后标为待写", "未标待写");
                bad.Flush();
                Check(bad.HasPendingSave, "写盘失败后仍保持待写（下次 Flush 会重试）", "失败后把待写标记清掉了");
                bad.Save();
                Check(bad.HasPendingSave, "Save 写失败也不清待写标记", "失败后把待写标记清掉了");

                Directory.Delete(blocked);              // 解除阻塞
                bad.SetLastLevel("MCHOSE", 77);         // 再改一笔
                bad.Flush();
                Check(!bad.HasPendingSave, "解除阻塞后 Flush 成功并清掉待写标记", "仍标记为待写");
                Check(File.Exists(blocked), "重试后文件已写出", "文件不存在");
                AppSettings badRead = new AppSettings(Path.Combine(dir, "blocked.read.ini"));
                ConfigStore.Load(blocked, badRead);
                Check(badRead.GetLastLevel("MCHOSE") == 77, "重试落盘的内容可读回（最后电量 77）", "读回不一致");

                bad.SaveDeferred();
                Check(bad.HasPendingSave, "成功后再次 SaveDeferred 重新变为待写", "未标待写");
                bad.Flush();
                Check(!bad.HasPendingSave, "Flush 落盘后不再待写", "仍标记为待写");

                // ---- 2) 批量勾选：整批写入、不落盘 ----
                string bulkPath = Path.Combine(dir, "bulk.ini");
                AppSettings bulk = new AppSettings(bulkPath);
                bulk.SetDevicesEnabled(new List<string> { "MCHOSE", "K02BS", "BT:NEW" }, new List<bool> { false, true, false });
                Check(!bulk.IsDeviceEnabled("MCHOSE") && bulk.IsDeviceEnabled("K02BS") && !bulk.IsDeviceEnabled("BT:NEW"),
                    "批量勾选状态写入正确", "状态不符");
                Check(bulk.GetDeviceKeys().Contains("BT:NEW"), "批量勾选里的新键自动进入可勾选列表", "列表里没有新键");
                Check(!File.Exists(bulkPath), "批量勾选本身不落盘（由调用方统一 Save）", "提前写出了文件");

                // ---- 3) 跨线程压力：一边狂改字典，一边狂存 ----
                string cpath = Path.Combine(dir, "concurrent.ini");
                AppSettings cc = new AppSettings(cpath);
                _stressStop = false;
                Exception writerError = null;
                Thread writer = new Thread(delegate ()
                {
                    try
                    {
                        int i = 0;
                        while (!_stressStop)
                        {
                            string key = "DEV" + (i % 40);
                            bool pending;
                            cc.NoteSeen(key);
                            cc.SetLastLevel(key, i % 101);
                            cc.NoteDiscovered(key);
                            cc.UpdateLinkState(key, (i & 1) == 0, out pending);
                            if (i % 7 == 0) cc.GetEstimateConfig(key).FullHours = 50 + (i % 30);
                            if (i % 11 == 0) cc.Save();
                            i++;
                        }
                    }
                    catch (Exception ex) { writerError = ex; }
                });
                writer.IsBackground = true;
                writer.Start();

                Exception uiError = null;
                int rounds = 0;
                for (int r = 0; r < 220; r++)
                {
                    try
                    {
                        cc.SetEstimateConfig("K02BS", cc.GetEstimateConfig("K02BS"));
                        cc.GetDeviceKeys();
                        cc.SetDeviceEnabled("BT:STRESS", (r & 1) == 0);
                        cc.Flush();
                        if (r % 20 == 0) cc.Save();
                        rounds++;
                    }
                    catch (Exception ex) { uiError = ex; break; }
                }
                _stressStop = true;
                writer.Join(8000);

                Check(writerError == null, "并发修改线程不抛异常",
                    writerError == null ? "" : writerError.GetType().Name + ": " + writerError.Message);
                Check(uiError == null, "并发保存线程不抛异常",
                    uiError == null ? "" : uiError.GetType().Name + ": " + uiError.Message);
                Check(rounds == 220, "并发保存 220 轮全部完成（无死锁）", "只完成 " + rounds + " 轮");
                Check(!writer.IsAlive, "修改线程已退出", "修改线程卡死");

                cc.Flush();
                AppSettings cr = new AppSettings(Path.Combine(dir, "concurrent.read.ini"));
                ConfigStore.Load(cpath, cr);
                Check(cr.GetDeviceKeys().Count >= 2, "并发写入后的文件仍可解析", "文件损坏或为空");
                Check(!File.Exists(cpath + ".tmp"), "并发写后不残留 .tmp", "发现 .tmp");
            }
            catch (Exception ex)
            {
                Check(false, "配置并发测试不抛意外异常", ex.GetType().Name + ": " + ex.Message);
            }
            finally
            {
                _stressStop = true;
                try { if (Directory.Exists(dir)) Directory.Delete(dir, true); } catch { }
            }
        }

        /// <summary>
        /// F1 低电量提醒状态机（纯函数）：35% 起每 5% 一档；35..31→35、30..26→30 … 5..0→5；
        /// 回到 40% 以上重新上膛；36~39 不提醒也不上膛；同一档只提醒一次；首次读到低电也立即提醒。
        /// </summary>
        private static void TestLowBatteryAlert()
        {
            Console.WriteLine("[低电量提醒]");
            Equal(LowBatteryAlert.BucketOf(35), 35, "35 → 档位 35");
            Equal(LowBatteryAlert.BucketOf(34), 35, "34 → 档位 35");
            Equal(LowBatteryAlert.BucketOf(31), 35, "31 → 档位 35");
            Equal(LowBatteryAlert.BucketOf(30), 30, "30 → 档位 30");
            Equal(LowBatteryAlert.BucketOf(26), 30, "26 → 档位 30");
            Equal(LowBatteryAlert.BucketOf(25), 25, "25 → 档位 25");
            Equal(LowBatteryAlert.BucketOf(20), 20, "20 → 档位 20");
            Equal(LowBatteryAlert.BucketOf(5), 5, "5 → 档位 5");
            Equal(LowBatteryAlert.BucketOf(4), 5, "4 → 档位 5（最低档）");
            Equal(LowBatteryAlert.BucketOf(0), 5, "0 → 档位 5（最低档）");
            Equal(LowBatteryAlert.BucketOf(-3), 5, "负值按 0 处理 → 档位 5");
            Equal(LowBatteryAlert.BucketOf(80), 35, "高于 35 时 BucketOf 封顶 35");

            // 40% → 0% 逐 1% 下降：提醒点必须正好是 35/30/25/20/15/10/5
            int state = 0;
            List<int> fires = new List<int>();
            for (int lv = 40; lv >= 0; lv--)
            {
                int ns;
                if (LowBatteryAlert.Evaluate(lv, state, out ns)) fires.Add(lv);
                state = ns;
            }
            StringBuilder firedText = new StringBuilder();
            for (int i = 0; i < fires.Count; i++) { if (i > 0) firedText.Append(","); firedText.Append(fires[i]); }
            Check(firedText.ToString() == "35,30,25,20,15,10,5", "40→0 逐 1% 下降只在 35/30/25/20/15/10/5 各提醒一次",
                "实际提醒点：" + firedText + "（共 " + fires.Count + " 次）");

            int s1;
            Check(LowBatteryAlert.Evaluate(33, 0, out s1) && s1 == 35, "已上膛时首次读到 33% → 立即提醒并记到 35 档", "s1=" + s1);
            int s2;
            Check(!LowBatteryAlert.Evaluate(32, 35, out s2) && s2 == 35, "32% 同属 35 档，不重复提醒", "重复触发");
            Check(!LowBatteryAlert.Evaluate(35, 35, out s2) && s2 == 35, "35% 同档不重复提醒", "重复触发");
            Check(LowBatteryAlert.Evaluate(30, 35, out s2) && s2 == 30, "35 档后降到 30% → 再提醒一次并记到 30 档", "未触发");
            Check(!LowBatteryAlert.Evaluate(30, 30, out s2), "30% 再读一次不重复", "重复触发");
            Check(!LowBatteryAlert.Evaluate(38, 30, out s2) && s2 == 30, "回升到 38%（36~39）不上膛、不提醒", "状态被改动或误提醒");
            Check(!LowBatteryAlert.Evaluate(40, 30, out s2) && s2 == 0, "回到 40% → 重新上膛（state=0）", "state=" + s2);
            Check(LowBatteryAlert.Evaluate(35, 0, out s2) && s2 == 35, "重新上膛后再降到 35% → 再次提醒", "未重新触发");
            Check(LowBatteryAlert.Evaluate(18, 0, out s2) && s2 == 20, "已上膛时首次读到 18% → 立即提醒（20 档）", "s=" + s2);
            Check(LowBatteryAlert.Evaluate(25, 99, out s2) && s2 == 25, "异常历史状态(99) 按已上膛处理", "s=" + s2);
            Check(LowBatteryAlert.Evaluate(-5, 0, out s2) && s2 == 5, "负数电量按 0 → 5 档提醒", "s=" + s2);
            Check(!LowBatteryAlert.Evaluate(150, 35, out s2) && s2 == 0, "超过 100 的电量按 100 → 重新上膛", "s=" + s2);

            // 提醒方式 × 自动静默 矩阵
            Check(LowBatteryAlert.ShouldToast(AlertMode.Notify, false, true), "系统通知 + 不静默：全屏也弹", "被抑制");
            Check(!LowBatteryAlert.ShouldToast(AlertMode.Notify, true, true), "系统通知 + 自动静默 + 全屏：不弹", "应被静默");
            Check(LowBatteryAlert.ShouldToast(AlertMode.Notify, true, false), "系统通知 + 自动静默 + 非全屏：弹", "被抑制");
            Check(!LowBatteryAlert.ShouldToast(AlertMode.TrayOnly, false, false), "仅托盘图标：永不弹", "应不弹");
            Check(!LowBatteryAlert.ShouldToast(AlertMode.Off, false, false), "关闭：永不弹", "应不弹");
            Check(LowBatteryAlert.TitleOf(30) == "电量偏低" && LowBatteryAlert.TitleOf(11) == "电量偏低"
                && LowBatteryAlert.TitleOf(10) == "电量告急" && LowBatteryAlert.TitleOf(5) == "电量告急",
                "标题：≤10% 为电量告急，其余电量偏低", "标题不符");
            string msg = LowBatteryAlert.MessageOf("MCHOSE A7 V2 Pro+", 25);
            Check(msg.Contains("MCHOSE A7 V2 Pro+") && msg.Contains("25%"), "消息包含设备名与当前电量", "实际 " + msg);
        }

        /// <summary>F1 自动静默用到的全屏判定：只认“窗口矩形盖满所在显示器”，最大化普通窗口不算。</summary>
        private static void TestFullscreenRect()
        {
            Console.WriteLine("[全屏检测]");
            Check(FullscreenDetector.CoversMonitor(0, 0, 1920, 1080, 0, 0, 1920, 1080), "窗口与显示器完全重合 → 全屏", "应判为全屏");
            Check(FullscreenDetector.CoversMonitor(-8, -8, 1928, 1088, 0, 0, 1920, 1080), "窗口四边略超出 → 全屏", "应判为全屏");
            Check(!FullscreenDetector.CoversMonitor(0, 0, 1920, 1040, 0, 0, 1920, 1080), "最大化普通窗口（底部留任务栏）→ 不算全屏", "被误判为全屏");
            Check(!FullscreenDetector.CoversMonitor(0, 0, 1919, 1080, 0, 0, 1920, 1080), "缺 1 像素 → 不算全屏", "被误判为全屏");
            Check(!FullscreenDetector.CoversMonitor(0, 0, 0, 0, 0, 0, 1920, 1080), "空矩形 → 不算全屏", "被误判为全屏");
            Check(!FullscreenDetector.CoversMonitor(100, 100, 500, 400, 0, 0, 1920, 1080), "普通小窗口 → 不算全屏", "被误判为全屏");
            bool threw = false;
            try { FullscreenDetector.IsForegroundFullscreen(); } catch { threw = true; }
            Check(!threw, "IsForegroundFullscreen 调用不抛异常", "抛出异常");
        }

        /// <summary>v1.5.0 新配置键：四个全局键 + Runtime.*.AlertStep 往返；坏值/越界值回落默认。</summary>
        private static void TestNewSettingsRoundTrip()
        {
            Console.WriteLine("[提醒/托盘新配置键]");
            string dir = Path.Combine(Path.GetTempPath(), "wb_selftest_new_" + System.Diagnostics.Process.GetCurrentProcess().Id);
            string path = Path.Combine(dir, "settings.ini");
            try
            {
                if (Directory.Exists(dir)) Directory.Delete(dir, true);
                Directory.CreateDirectory(dir);

                AppSettings a = new AppSettings(path);
                Check(a.LowAlertMode == AlertMode.Notify && a.LowAlertSilentFullscreen
                    && a.TrayLeftClick == TrayClickAction.ShowMain && !a.TrayOnlyConnected,
                    "默认值：系统通知 + 自动静默开 + 左键打开主界面 + 托盘不过滤", "默认值不符");
                a.LowAlertMode = AlertMode.TrayOnly;
                a.LowAlertSilentFullscreen = false;
                a.TrayLeftClick = TrayClickAction.RefreshNow;
                a.TrayOnlyConnected = true;
                a.GetRuntime("MCHOSE").LowAlertStep = 25;
                Check(ConfigStore.Save(path, a), "新键能写盘", "Save 返回 false");

                AppSettings b = new AppSettings(Path.Combine(dir, "read.ini"));
                ConfigStore.Load(path, b);
                Check(b.LowAlertMode == AlertMode.TrayOnly, "AlertMode 往返一致（tray）", "实际 " + b.LowAlertMode);
                Check(!b.LowAlertSilentFullscreen, "AlertSilentFullscreen 往返一致（0）", "实际 true");
                Check(b.TrayLeftClick == TrayClickAction.RefreshNow, "TrayLeftClick 往返一致（refresh）", "实际 " + b.TrayLeftClick);
                Check(b.TrayOnlyConnected, "TrayOnlyConnected 往返一致（1）", "实际 false");
                Check(b.GetRuntime("MCHOSE").LowAlertStep == 25, "Runtime.AlertStep 往返一致（25）", "实际 " + b.GetRuntime("MCHOSE").LowAlertStep);

                Check(ConfigStore.AlertModeText(AlertMode.Notify) == "notify" && ConfigStore.AlertModeText(AlertMode.TrayOnly) == "tray"
                    && ConfigStore.AlertModeText(AlertMode.Off) == "off", "AlertMode 落盘文本为 notify/tray/off", "文本不符");
                Check(ConfigStore.ParseAlertMode("off") == AlertMode.Off && ConfigStore.ParseAlertMode("TRAY") == AlertMode.TrayOnly
                    && ConfigStore.ParseAlertMode("乱写") == AlertMode.Notify && ConfigStore.ParseAlertMode(null) == AlertMode.Notify,
                    "ParseAlertMode：大小写不敏感、坏值回落系统通知", "解析不符");
                Check(ConfigStore.TrayClickText(TrayClickAction.ShowMain) == "main" && ConfigStore.TrayClickText(TrayClickAction.OpenSettings) == "settings"
                    && ConfigStore.TrayClickText(TrayClickAction.RefreshNow) == "refresh", "TrayClickAction 落盘文本为 main/settings/refresh", "文本不符");
                Check(ConfigStore.ParseTrayClick("settings") == TrayClickAction.OpenSettings && ConfigStore.ParseTrayClick("nonsense") == TrayClickAction.ShowMain
                    && ConfigStore.ParseTrayClick(null) == TrayClickAction.ShowMain, "ParseTrayClick：坏值回落打开主界面", "解析不符");

                // 坏值 / 越界值：坏配置不能把程序带坏
                string badPath = Path.Combine(dir, "bad.ini");
                File.WriteAllText(badPath,
                    "AlertMode=whatever\r\nAlertSilentFullscreen=0\r\nTrayLeftClick=boom\r\nTrayOnlyConnected=0\r\n"
                    + "Runtime.MCHOSE.AlertStep=77\r\nRuntime.K02BS.AlertStep=abc\r\n",
                    new UTF8Encoding(false));
                AppSettings c = new AppSettings(Path.Combine(dir, "badread.ini"));
                ConfigStore.Load(badPath, c);
                Check(c.LowAlertMode == AlertMode.Notify && c.TrayLeftClick == TrayClickAction.ShowMain
                    && !c.LowAlertSilentFullscreen && !c.TrayOnlyConnected, "坏文本回落默认值", "未回落");
                Check(c.GetRuntime("MCHOSE").LowAlertStep == 0 && c.GetRuntime("K02BS").LowAlertStep == 0,
                    "越界/非数字 AlertStep 被忽略（保持 0）", "被写入脏值");
            }
            catch (Exception ex)
            {
                Check(false, "新配置键测试不抛异常", ex.GetType().Name + ": " + ex.Message);
            }
            finally
            {
                try { if (Directory.Exists(dir)) Directory.Delete(dir, true); } catch { }
            }
        }

        /// <summary>F14：托盘图标过滤（可隐藏“未连接但保留了最后电量”的图标）。</summary>
        private static void TestTrayFilter()
        {
            Console.WriteLine("[托盘过滤]");
            DeviceCardModel connected = new DeviceCardModel();
            connected.Connected = true; connected.HasLevel = true; connected.Level = 80;
            DeviceCardModel connectedNoLevel = new DeviceCardModel();
            connectedNoLevel.Connected = true; connectedNoLevel.HasLevel = false;
            DeviceCardModel sleeping = new DeviceCardModel();
            sleeping.Connected = false; sleeping.HasLevel = true; sleeping.Level = 60;   // 例如 K02BS 只有接收器在线：保留最后电量
            DeviceCardModel gone = new DeviceCardModel();
            gone.Connected = false; gone.HasLevel = false;

            Check(TrayManager.ShouldShowTray(connected, false) && TrayManager.ShouldShowTray(connected, true), "已连接设备：两种模式都显示", "被隐藏");
            Check(TrayManager.ShouldShowTray(connectedNoLevel, false) && TrayManager.ShouldShowTray(connectedNoLevel, true), "已连接但暂无电量：两种模式都显示", "被隐藏");
            Check(TrayManager.ShouldShowTray(sleeping, false), "默认模式：未连接但保留最后电量的设备仍显示（旧行为）", "被隐藏");
            Check(!TrayManager.ShouldShowTray(sleeping, true), "只显示已连接：隐藏未连接设备", "仍显示");
            Check(!TrayManager.ShouldShowTray(gone, false) && !TrayManager.ShouldShowTray(gone, true), "未连接且无电量：两种模式都不显示", "仍显示");
            Check(!TrayManager.ShouldShowTray(null, false) && !TrayManager.ShouldShowTray(null, true), "空卡片不显示", "仍显示");
        }

        // ---------------- 第 2 批（v1.6.0）：F16 / F17 / F5 / F18 / F9 / F3 ----------------

        /// <summary>F16：罗技曲线表扩容后的完整性（PID 不重复、新加的 G403 0x405D 命中、未知 PID 仍回落 null）。</summary>
        private static void TestLogitechModelTable()
        {
            Console.WriteLine("[罗技曲线表]");
            LogitechBatteryData.Model[] all = LogitechBatteryData.Models;
            Check(all.Length >= 7, "曲线表至少 7 个型号（原 6 + G403 0x405D）", "实际 " + all.Length + " 个");
            bool unique = true;
            for (int i = 0; i < all.Length; i++)
                for (int j = i + 1; j < all.Length; j++)
                    if (all[i].Pid == all[j].Pid) unique = false;
            Check(unique, "曲线表 PID 无重复", "存在重复 PID");
            bool probeOk = true;
            for (int i = 0; i < all.Length; i++)
            {
                if (string.IsNullOrEmpty(all[i].Discharge) || all[i].Discharge.IndexOf(':') < 0) probeOk = false;
            }
            Check(probeOk, "每个型号都有放电曲线数据", "存在空曲线");
            Check(LogitechBatteryModel.IsKnownModelPid(0x4079), "原 PRO WIRELESS(0x4079) 保留", "丢失");
            Check(LogitechBatteryModel.IsKnownModelPid(0x405D), "新增 G403(0x405D) 命中", "未收录");
            LogitechBatteryModel g403 = LogitechBatteryModel.For(0x405D);
            Check(g403 != null && !string.IsNullOrEmpty(g403.Name), "G403 能构建出模型（名称非空）", "model=null");
            Check(LogitechBatteryModel.For(0x1234) == null && !LogitechBatteryModel.IsKnownModelPid(0x1234), "未知 PID 仍回落通用曲线（null）", "未知 PID 被误收录");
        }

        /// <summary>F17：HID Battery System 页 0x85 的充电状态位识别 + 三态换算。</summary>
        private static void TestHidChargeFlags()
        {
            Console.WriteLine("[标准 HID 充电位]");
            ValueCap charging = new ValueCap();
            charging.UsagePage = 0x0085; charging.Usage = 0x002A;
            ValueCap discharging = new ValueCap();
            discharging.UsagePage = 0x0085; discharging.Usage = 0x002B;
            ValueCap notCharging = new ValueCap();
            notCharging.UsagePage = 0x0085; notCharging.Usage = 0x002C;
            ValueCap level85 = new ValueCap();
            level85.UsagePage = 0x0085; level85.Usage = 0x0065;
            ValueCap strength06 = new ValueCap();
            strength06.UsagePage = 0x0006; strength06.Usage = 0x0020;
            ValueCap strength0D = new ValueCap();
            strength0D.UsagePage = 0x000D; strength0D.Usage = 0x003B;
            ValueCap range06 = new ValueCap();
            range06.UsagePage = 0x0006; range06.IsRange = true; range06.UsageMin = 0x0010; range06.UsageMax = 0x0025;

            Check(charging.IsChargingUsage && charging.IsChargeStateUsage, "0x85/0x2A 识别为 Charging", "未识别");
            Check(discharging.IsDischargingUsage && discharging.IsChargeStateUsage, "0x85/0x2B 识别为 Discharging", "未识别");
            Check(notCharging.IsNotChargingUsage && notCharging.IsChargeStateUsage, "0x85/0x2C 识别为 NotCharging", "未识别");
            Check(!charging.IsBatteryUsage && !discharging.IsBatteryUsage && !notCharging.IsBatteryUsage,
                "充电状态位不再被当成电量百分比字段（旧实现 0x85 页全部放行）", "仍被当成电量字段");
            Check(level85.IsBatteryUsage && !level85.IsChargeStateUsage, "0x85 页的非充电用法仍可作电量字段", "被误排除");
            Check(strength06.IsBatteryUsage && strength0D.IsBatteryUsage && range06.IsBatteryUsage, "0x06/0x20、0x0D/0x3B 与范围用法保持原判定", "原判定被破坏");

            Check(GenericBatteryReader.InterpretChargeFlags(true, null) == true, "Charging=1 → 充电中", "不对");
            Check(GenericBatteryReader.InterpretChargeFlags(null, true) == false, "Discharging=1 → 放电中", "不对");
            Check(GenericBatteryReader.InterpretChargeFlags(true, true) == true, "两者都为 1 时充电优先", "不对");
            Check(GenericBatteryReader.InterpretChargeFlags(false, true) == false, "Charging=0 + Discharging=1 → 放电中", "不对");
            Check(GenericBatteryReader.InterpretChargeFlags(false, false) == null, "都为 0（可能只是 NotCharging）→ 未知", "被瞎猜");
            Check(GenericBatteryReader.InterpretChargeFlags(null, null) == null, "都没读到 → 未知", "被瞎猜");
            Check(GenericBatteryReader.InterpretChargeFlags(false, null) == null, "只有 Charging=0 → 未知", "被瞎猜");
        }

        private static DeviceCardModel TrayModel(string title, int? level)
        {
            DeviceCardModel m = new DeviceCardModel();
            m.Title = title;
            m.HasLevel = level.HasValue;
            m.Level = level;
            m.LevelText = level.HasValue ? level.Value + "%" : "—";
            return m;
        }

        /// <summary>F5：主图标悬停提示——全部设备、按电量升序、63 字符内、放不下用「共N台」收尾。</summary>
        private static void TestTraySummary()
        {
            Console.WriteLine("[托盘悬停汇总]");
            Check(TrayManager.FormatTraySummary(null, 63) == "设备电量 · 未发现设备", "null 列表 → 未发现设备", "结果不符");
            Check(TrayManager.FormatTraySummary(new List<DeviceCardModel>(), 63) == "设备电量 · 未发现设备", "空列表 → 未发现设备", "结果不符");
            List<DeviceCardModel> noLevel = new List<DeviceCardModel>();
            noLevel.Add(TrayModel("鼠标", null));
            Check(TrayManager.FormatTraySummary(noLevel, 63) == "设备电量 · 未发现设备", "都没有电量 → 未发现设备", "结果不符");

            List<DeviceCardModel> three = new List<DeviceCardModel>();
            three.Add(TrayModel("MCHOSE", 80));
            three.Add(TrayModel("K02BS", 20));
            three.Add(TrayModel("GPW", 50));
            string sorted = TrayManager.FormatTraySummary(three, 63);
            Check(sorted == "设备电量 · K02BS 20% · GPW 50% · MCHOSE 80%", "三台全部列出且按电量从低到高", "实际：" + sorted);
            Check(sorted.Length <= 63, "汇总不超过 63 字符", "长度 " + sorted.Length);

            // 混入无电量设备：不占位、不计入“共N台”
            three.Add(TrayModel("无电量设备", null));
            Check(TrayManager.FormatTraySummary(three, 63) == sorted, "未连接无电量的卡片不进汇总", "结果被无电量卡片影响");

            // 标题很长：放不下时用“共N台”收尾且不超 63
            List<DeviceCardModel> longOnes = new List<DeviceCardModel>();
            longOnes.Add(TrayModel("MCHOSE A7 V2 Pro+ 游戏鼠标", 72));
            longOnes.Add(TrayModel("西伯利亚 K02BS 双模游戏耳机", 41));
            longOnes.Add(TrayModel("罗技 G PRO Wireless 无线鼠标", 15));
            string cut = TrayManager.FormatTraySummary(longOnes, 63);
            Check(cut.Length <= 63, "长标题汇总不超过 63 字符", "长度 " + cut.Length);
            Check(cut.StartsWith("设备电量 · 罗技 G PRO Wireless 无线鼠标 15%"), "电量最低的设备排在最前", "实际：" + cut);
            Check(cut.EndsWith("共3台"), "放不下的设备用「共3台」收尾", "实际：" + cut);

            // 单台标题就放不下（80 个字的标题 → 远超 63）：截断并加“…”（仍不超过上限）
            List<DeviceCardModel> huge = new List<DeviceCardModel>();
            huge.Add(TrayModel(new string('长', 80), 66));
            string one = TrayManager.FormatTraySummary(huge, 63);
            Check(one.Length == 63 && one.EndsWith("…"), "单台超长标题被截断并加省略号（恰为上限长度）", "实际长度 " + one.Length + "：" + one);

            Check(TrayManager.FormatTraySummary(longOnes, 20).Length <= 20, "上限更小时也不超长", "超长");
        }

        /// <summary>F18：XInput 手柄四档映射、槽位键、标题/类别/卡片模型与配色。</summary>
        private static void TestXInputMapping()
        {
            Console.WriteLine("[XInput 手柄]");
            Check(XInputReader.EstimateLevel(2, 0) == 5, "ALKALINE 空 → 5%", "不对");
            Check(XInputReader.EstimateLevel(2, 1) == 25, "ALKALINE 低 → 25%", "不对");
            Check(XInputReader.EstimateLevel(3, 2) == 60, "NIMH 中 → 60%", "不对");
            Check(XInputReader.EstimateLevel(3, 3) == 100, "NIMH 满 → 100%", "不对");
            Check(XInputReader.EstimateLevel(0, 3) == null, "DISCONNECTED(0) 不出卡片", "不应映射");
            Check(XInputReader.EstimateLevel(1, 3) == null, "WIRED(1) 纯有线不出卡片", "不应映射");
            Check(XInputReader.EstimateLevel(255, 3) == null, "UNKNOWN(255) 不出卡片", "不应映射");
            Check(XInputReader.EstimateLevel(2, 7) == null, "越界档位 → 不出卡片", "不应映射");
            Check(XInputReader.EstimateLevel(2, 255) == null, "BatteryLevel=255(未知) → 不出卡片", "不应映射");

            Check(XInputReader.DeviceKeyForSlot(0) == "XINPUT:1" && XInputReader.DeviceKeyForSlot(3) == "XINPUT:4", "槽位 0..3 → 键 XINPUT:1..4", "键不符");
            Check(XInputReader.SlotOfKey("XINPUT:2") == 1 && XInputReader.SlotOfKey("xinput:4") == 3, "SlotOfKey 解析正确（大小写不敏感）", "解析不符");
            Check(XInputReader.SlotOfKey("XINPUT:5") == -1 && XInputReader.SlotOfKey("XINPUT:0") == -1 && XInputReader.SlotOfKey("XINPUT:x") == -1 && XInputReader.SlotOfKey("MCHOSE") == -1, "越界/非法键返回 -1", "误判为合法");
            Check(XInputReader.IsXInputKey("XINPUT:1") && !XInputReader.IsXInputKey("BT:HEADSET"), "IsXInputKey 正确", "误判");
            Check(AppSettings.DeviceTitle("XINPUT:2") == "游戏手柄 2 号位" && DeviceState.CategoryOf("XINPUT:2") == "手柄", "标题与类别", "不符");
            Check(ConfigStore.IsSafeDeviceId("XINPUT:1"), "XINPUT:1 通过型号级键白名单", "被拒");

            XInputPadInfo pad = new XInputPadInfo();
            pad.Slot = 1; pad.BatteryType = 3; pad.BatteryLevel = 2; pad.Level = 60;
            DeviceCardModel card = XInputReader.BuildCard(pad);
            Check(card.DeviceKey == "XINPUT:2" && card.Title == "游戏手柄 2 号位", "卡片键与标题", "不符");
            Check(card.ModeKind == DeviceMode.XInput && card.Mode == "XInput", "卡片模式为 XInput", "实际：" + card.Mode);
            Check(card.Connected && card.HasLevel && card.Level == 60 && card.LevelText == "60%" && card.IsEstimated && !card.Charging, "卡片状态：已连接/有电量/估算/非充电", "状态不符");
            Check(card.EstimateHint.Contains("四档") && card.Detail.Contains("BatteryType=NIMH"), "提示与详情标注档位估算", "文案缺失");
            Check(TrayColors.For(card) == TrayColors.Gamepad, "托盘配色：手柄紫", "配色不符");

            bool threw = false;
            List<XInputPadInfo> pads = null;
            try { pads = XInputReader.ReadConnectedPads(); } catch { threw = true; }
            Check(!threw && pads != null, "ReadConnectedPads 在无手柄/无 dll 环境下不抛异常", "抛出异常");
            bool allValid = true;
            if (pads != null)
            {
                for (int i = 0; i < pads.Count; i++)
                    if (pads[i].Slot < 0 || pads[i].Slot > 3 || pads[i].Level <= 0) allValid = false;
            }
            Check(allValid, "返回的槽位与电量都在合法范围", "存在脏数据");
        }

        /// <summary>F9：每设备提醒阈值（起始档位）+ 静音 + 配置往返 + 下拉下标映射。</summary>
        private static void TestLowBatteryThreshold()
        {
            Console.WriteLine("[每设备提醒阈值]");
            Equal(LowBatteryAlert.NormalizeThreshold(35), 35, "阈值 35 → 35");
            Equal(LowBatteryAlert.NormalizeThreshold(33), 30, "阈值 33 → 向下取 30");
            Equal(LowBatteryAlert.NormalizeThreshold(7), 5, "阈值 7 → 向下取 5");
            Equal(LowBatteryAlert.NormalizeThreshold(2), 5, "阈值 2 → 夹到 5");
            Equal(LowBatteryAlert.NormalizeThreshold(80), 35, "阈值 80 → 夹到 35");

            // 阈值 20：只在 20/15/10/5 提醒
            int st = 0;
            List<int> fires = new List<int>();
            for (int lv = 40; lv >= 0; lv--)
            {
                int ns;
                if (LowBatteryAlert.Evaluate(lv, st, 20, out ns)) fires.Add(lv);
                st = ns;
            }
            StringBuilder sb = new StringBuilder();
            for (int i = 0; i < fires.Count; i++) { if (i > 0) sb.Append(","); sb.Append(fires[i]); }
            Check(sb.ToString() == "20,15,10,5", "阈值 20：40→0 只在 20/15/10/5 提醒", "实际：" + sb);
            // 阈值 20：24% 不提醒也不上膛（已上膛 0 仍为 0）；25% 重新上膛
            int s20;
            Check(!LowBatteryAlert.Evaluate(24, 0, 20, out s20) && s20 == 0, "阈值 20：24%（阈值+5 以内）不提醒、保持已上膛", "s=" + s20);
            Check(LowBatteryAlert.Evaluate(20, 0, 20, out s20) && s20 == 20, "阈值 20：20% 提醒", "s=" + s20);
            Check(!LowBatteryAlert.Evaluate(25, 15, 20, out s20) && s20 == 0, "阈值 20：回升到 25% 重新上膛", "s=" + s20);

            // 阈值 5：只在 5 及以下提醒一次
            st = 0; fires.Clear();
            for (int lv = 40; lv >= 0; lv--)
            {
                int ns;
                if (LowBatteryAlert.Evaluate(lv, st, 5, out ns)) fires.Add(lv);
                st = ns;
            }
            Check(fires.Count >= 1 && fires[0] == 5 && fires[fires.Count - 1] == 5, "阈值 5：只在 ≤5% 提醒（5..0 同属 5 档只一次）", "次数 " + fires.Count);
            // 阈值 10 → 10,5
            st = 0; fires.Clear();
            for (int lv = 40; lv >= 0; lv--)
            {
                int ns;
                if (LowBatteryAlert.Evaluate(lv, st, 10, out ns)) fires.Add(lv);
                st = ns;
            }
            sb.Length = 0;
            for (int i = 0; i < fires.Count; i++) { if (i > 0) sb.Append(","); sb.Append(fires[i]); }
            Check(sb.ToString() == "10,5", "阈值 10：40→0 只在 10/5 提醒", "实际：" + sb);
            // 默认重载等价于阈值 35
            int ra, rb;
            bool fa = LowBatteryAlert.Evaluate(30, 35, out ra);
            bool fb = LowBatteryAlert.Evaluate(30, 35, 35, out rb);
            Check(fa == fb && ra == rb, "默认 Evaluate 等价于阈值 35", "不一致");

            // 每设备阈值存取与夹紧
            AppSettings s = new AppSettings();
            Check(!s.GetAlertThreshold("MCHOSE").HasValue, "默认缺键 → 跟随全局（null）", "不应有值");
            s.SetAlertThreshold("MCHOSE", 18);
            Check(s.GetAlertThreshold("MCHOSE") == 15, "写入 18 → 向下夹到 15", "实际：" + s.GetAlertThreshold("MCHOSE"));
            s.SetAlertThreshold("MCHOSE", 0);
            Check(s.GetAlertThreshold("MCHOSE") == 0, "0 → 静音", "不对");
            s.SetAlertThreshold("MCHOSE", 99);
            Check(s.GetAlertThreshold("MCHOSE") == 35, "99 → 夹到 35", "不对");
            s.SetAlertThreshold("MCHOSE", null);
            Check(!s.GetAlertThreshold("MCHOSE").HasValue, "写 null → 删除（回到跟随全局）", "未删除");

            // 注册表下拉下标 ↔ 阈值
            Check(DeviceAlertForm.IndexOfThreshold(null) == 0 && DeviceAlertForm.IndexOfThreshold(0) == 1
                && DeviceAlertForm.IndexOfThreshold(35) == 2 && DeviceAlertForm.IndexOfThreshold(5) == 8, "阈值 → 下拉下标", "映射不符");
            bool roundTrip = true;
            for (int idx = 0; idx <= 8; idx++)
            {
                int? th = DeviceAlertForm.ThresholdOfIndex(idx);
                if (DeviceAlertForm.IndexOfThreshold(th) != idx) roundTrip = false;
            }
            Check(roundTrip, "下拉下标 0..8 ↔ 阈值 往返一致", "存在对不上的下标");
            Check(DeviceAlertForm.ThresholdOfIndex(0) == null && DeviceAlertForm.ThresholdOfIndex(1) == 0 && DeviceAlertForm.ThresholdOfIndex(2) == 35
                && DeviceAlertForm.ThresholdOfIndex(8) == 5 && DeviceAlertForm.ThresholdOfIndex(99) == null, "下标 → 阈值（越界回落跟随默认）", "映射不符");

            // 配置往返 + 坏值忽略
            string dir = Path.Combine(Path.GetTempPath(), "wb_selftest_alert_" + System.Diagnostics.Process.GetCurrentProcess().Id);
            try
            {
                if (Directory.Exists(dir)) Directory.Delete(dir, true);
                Directory.CreateDirectory(dir);
                string path = Path.Combine(dir, "settings.ini");
                AppSettings w = new AppSettings(path);
                w.SetAlertThreshold("MCHOSE", 20);
                w.SetAlertThreshold("K02BS", 0);
                w.NotifyDeviceEvents = true;
                w.GetRuntime("MCHOSE").EventCharging = 1;
                w.GetRuntime("MCHOSE").EventConnected = 1;
                Check(ConfigStore.Save(path, w), "阈值/事件配置能写盘", "Save 返回 false");
                AppSettings r = new AppSettings(Path.Combine(dir, "read.ini"));
                ConfigStore.Load(path, r);
                Check(r.GetAlertThreshold("MCHOSE") == 20 && r.GetAlertThreshold("K02BS") == 0, "Alert.<键>.Threshold 往返一致（20 / 0）", "读回不一致");
                Check(!r.GetAlertThreshold("OTHER").HasValue, "未写入的设备仍为跟随默认", "多出脏条目");
                Check(r.NotifyDeviceEvents, "NotifyDeviceEvents 往返一致（1）", "实际 false");
                Check(r.GetRuntime("MCHOSE").EventCharging == 1 && r.GetRuntime("MCHOSE").EventConnected == 1, "Runtime.EvChg/EvConn 往返一致", "读回不一致");
                Check(r.GetRuntime("OTHER").EventCharging == -1 && r.GetRuntime("OTHER").EventConnected == -1, "未观察过的事件状态默认 -1", "默认值不符");

                string badPath = Path.Combine(dir, "bad.ini");
                File.WriteAllText(badPath, "Alert.MCHOSE.Threshold=7\r\nAlert.K02BS.Threshold=40\r\nAlert.BAD/KEY.Threshold=20\r\nNotifyDeviceEvents=0\r\nRuntime.MCHOSE.EvChg=9\r\n", new UTF8Encoding(false));
                AppSettings b = new AppSettings(Path.Combine(dir, "badread.ini"));
                ConfigStore.Load(badPath, b);
                Check(!b.GetAlertThreshold("MCHOSE").HasValue && !b.GetAlertThreshold("K02BS").HasValue && !b.GetAlertThreshold("BAD/KEY").HasValue,
                    "非法阈值（7 / 40）与非法键被忽略", "写入了脏阈值");
                Check(b.GetRuntime("MCHOSE").EventCharging == -1, "越界 EvChg=9 被忽略（保持 -1）", "写入了脏值");
            }
            catch (Exception ex)
            {
                Check(false, "每设备阈值测试不抛异常", ex.GetType().Name + ": " + ex.Message);
            }
            finally
            {
                try { if (Directory.Exists(dir)) Directory.Delete(dir, true); } catch { }
            }
        }

        /// <summary>F3：设备事件（充电开始 / 结束 / 断开）状态机。</summary>
        private static void TestDeviceEvents()
        {
            Console.WriteLine("[设备事件提醒]");
            int nc, nchg;
            // 首次观察：只记录不提醒
            Check(DeviceEventRules.Transition(-1, -1, true, true, true) == DeviceEventKind.None, "首次观察到正在充电 → 不提醒（只记录）", "误报");
            DeviceEventRules.NextState(-1, -1, true, true, true, out nc, out nchg);
            Check(nc == 1 && nchg == 1, "首次观察后状态记为 已连接+充电中", "状态不符");
            Check(DeviceEventRules.Transition(1, 1, true, true, true) == DeviceEventKind.None, "持续充电 → 不重复提醒", "重复");
            Check(DeviceEventRules.Transition(1, 1, true, true, false) == DeviceEventKind.ChargeStop, "充电中 → 停止充电：充电结束", "未识别");
            DeviceEventRules.NextState(1, 1, true, true, false, out nc, out nchg);
            Check(nc == 1 && nchg == 0, "停止充电后状态 已连接+未充电", "状态不符");
            Check(DeviceEventRules.Transition(1, 0, true, true, true) == DeviceEventKind.ChargeStart, "未充电 → 充电中：开始充电", "未识别");
            Check(DeviceEventRules.Transition(1, 0, false, true, false) == DeviceEventKind.Disconnected, "已连接 → 断开：设备断开", "未识别");
            Check(DeviceEventRules.Transition(1, 1, false, false, false) == DeviceEventKind.Disconnected, "充电中断开：仍报断开（断开优先）", "未识别");
            DeviceEventRules.NextState(1, 1, false, false, false, out nc, out nchg);
            Check(nc == 0 && nchg == -1, "断开后状态 未连接+充电未知", "状态不符");
            Check(DeviceEventRules.Transition(0, -1, false, false, false) == DeviceEventKind.None, "持续未连接 → 不重复提醒", "重复");
            Check(DeviceEventRules.Transition(0, -1, true, true, true) == DeviceEventKind.None, "重连后首次（状态未知）→ 不误报开始充电", "误报");
            DeviceEventRules.NextState(0, -1, true, true, true, out nc, out nchg);
            Check(nc == 1 && nchg == 1, "重连后状态记为 已连接+充电中", "状态不符");
            Check(DeviceEventRules.Transition(1, 1, true, true, false) == DeviceEventKind.ChargeStop, "重连后停止充电 → 充电结束", "未识别");
            DeviceEventRules.NextState(1, 0, true, false, true, out nc, out nchg);
            Check(DeviceEventRules.Transition(1, 0, true, false, true) == DeviceEventKind.None && nc == 1 && nchg == 0, "没有电量读数时不评估充电事件、不更新充电态", "误报");
            Check(DeviceEventRules.Transition(-1, -1, false, false, false) == DeviceEventKind.None, "首次观察到未连接 → 不提醒", "误报");
        }

        private static int CountOf(string s, string sub)
        {
            int n = 0, i = 0;
            while (!string.IsNullOrEmpty(s) && (i = s.IndexOf(sub, i, StringComparison.Ordinal)) >= 0) { n++; i += sub.Length; }
            return n;
        }

        /// <summary>第 3 批顺手项（v1.6.0）：F25 字体缓存、F21a JSON 输出、F13 深色判定、F23 发布页常量。</summary>
        private static void TestBatch3Extras()
        {
            Console.WriteLine("[字体缓存/JSON/主题]");
            // F25：Ui.Font 缓存复用（返回共享实例，调用方不得 Dispose）
            Font f1 = Ui.Font(9f, FontStyle.Regular);
            Font f2 = Ui.Font(9f, FontStyle.Regular);
            Font f3 = Ui.Font(10f, FontStyle.Regular);
            Font f4 = Ui.Font(9f, FontStyle.Bold);
            Check(ReferenceEquals(f1, f2), "F25 同字号同字形返回同一缓存实例", "每次都是新对象");
            Check(!ReferenceEquals(f1, f3) && !ReferenceEquals(f1, f4), "F25 不同字号/字形返回不同实例", "缓存键冲突");
            Check(Ui.FontCacheCount >= 3, "F25 缓存条目数随新字号增长", "count=" + Ui.FontCacheCount);

            // F21a：--json 的转义与结构
            Check(Program.JsonEscape("a\"b\\c\nd\te\rf") == "a\\\"b\\\\c\\nd\\te\\rf", "JsonEscape：引号/反斜杠/换行/制表/回车", "实际 " + Program.JsonEscape("a\"b\\c\nd\te\rf"));
            Check(Program.JsonEscape(null) == "" && Program.JsonEscape("中文") == "中文", "JsonEscape：null→空串、中文原样", "不对");
            Check(Program.JsonEscape("\u0001") == "\\u0001", "JsonEscape：其它控制字符转 \\uXXXX", "实际 " + Program.JsonEscape("\u0001"));

            ScanResult rs = new ScanResult();
            rs.Time = new DateTime(2026, 12, 27, 12, 0, 0);
            rs.Interfaces = new List<HidInterfaceInfo>();
            rs.Interfaces.Add(new HidInterfaceInfo());
            rs.Interfaces.Add(new HidInterfaceInfo());
            DeviceCardModel on = new DeviceCardModel();
            on.DeviceKey = "MCHOSE"; on.Title = "MCHOSE \"A7\""; on.ModeKind = DeviceMode.Dual; on.Connected = true; on.HasLevel = true;
            on.Level = 80; on.LevelText = "80%"; on.Charging = false; on.IsEstimated = true; on.StatusLine = "双模 · 已连接"; on.EstimateHint = "h"; on.Detail = "d";
            DeviceCardModel off = new DeviceCardModel();
            off.DeviceKey = "K02BS"; off.Title = "K02BS"; off.ModeKind = DeviceMode.Disconnected; off.Connected = false; off.HasLevel = false; off.LevelText = "—"; off.StatusText = "未连接";
            rs.Cards.Add(on);
            rs.Cards.Add(null);
            rs.Cards.Add(off);
            string js = Program.ComposeScanJson(rs);
            Check(js.StartsWith("{\"time\":\"2026-12-27 12:00:00\",\"interfaces\":2,\"pendingDisconnect\":false,\"cards\":["), "JSON 头部字段与顺序", "实际 " + js.Substring(0, Math.Min(80, js.Length)));
            Check(js.Contains("\"key\":\"MCHOSE\",\"title\":\"MCHOSE \\\"A7\\\"\",\"mode\":\"双模\",\"connected\":true,\"hasLevel\":true,\"level\":80,\"levelText\":\"80%\",\"charging\":false,\"estimated\":true,\"invalid\":false"), "JSON 卡片字段与引号转义", "实际 " + js);
            Check(js.Contains("\"level\":null,\"levelText\":\"—\""), "无电量卡片 level 为 null", "实际 " + js);
            Check(CountOf(js, "\"key\":") == 2, "null 卡片被跳过", "实际 " + js);
            Check(!js.Contains(",,") && !js.Contains("[,]"), "无连续逗号（null 卡片不留多余分隔符）", "实际 " + js);
            Check(CountOf(js, "{") == 3 && CountOf(js, "}") == 3 && js.EndsWith("]}"), "JSON 花括号配对且以 ]} 收尾", "不匹配");
            Check(Program.ComposeScanJson(null) == "{}", "null 结果 → {}", "不对");

            // F13：系统主题判定 + 不抛异常
            Check(SystemTheme.IsDarkFromValue(0), "AppsUseLightTheme=0 → 深色", "不对");
            Check(!SystemTheme.IsDarkFromValue(1) && !SystemTheme.IsDarkFromValue(null) && !SystemTheme.IsDarkFromValue(2), "1 / 缺失 / 其它值 → 浅色", "不对");
            bool themeThrew = false;
            try { SystemTheme.IsDarkApps(); } catch { themeThrew = true; }
            Check(!themeThrew, "SystemTheme.IsDarkApps 读取不抛异常", "抛出异常");

            // F23：发布页常量
            Check(AppSettings.ReleasesUrl == "https://github.com/xianzhige99/WirelessBattery/releases/latest", "发布页 URL 常量", "实际 " + AppSettings.ReleasesUrl);
        }

        /// <summary>设备类型由用户自己选：枚举映射、AppSettings 存取、卡片/托盘配色覆盖规则、配置往返。</summary>
        private static void TestDeviceTypeChoice()
        {
            Console.WriteLine("[设备类型选择]");
            Check(DeviceTypes.Text(DeviceType.Auto) == "自动识别" && DeviceTypes.Text(DeviceType.Mouse) == "鼠标" && DeviceTypes.Text(DeviceType.Headset) == "耳机"
                && DeviceTypes.Text(DeviceType.Gamepad) == "手柄" && DeviceTypes.Text(DeviceType.Keyboard) == "键盘" && DeviceTypes.Text(DeviceType.Other) == "其他",
                "六种类型的中文文案", "文案不符");
            Check(DeviceTypes.Key(DeviceType.Auto) == "" && DeviceTypes.Key(DeviceType.Mouse) == "mouse" && DeviceTypes.Key(DeviceType.Keyboard) == "keyboard",
                "落盘文本（Auto 为空）", "不符");
            bool round = true;
            for (int i = 1; i <= (int)DeviceType.Other; i++)
            {
                DeviceType t = (DeviceType)i;
                if (DeviceTypes.Parse(DeviceTypes.Key(t), DeviceType.Auto) != t) round = false;
            }
            Check(round, "五种显式类型 键↔枚举 往返一致", "往返不一致");
            Check(DeviceTypes.Parse("MOUSE", DeviceType.Auto) == DeviceType.Mouse && DeviceTypes.Parse("gamepad", DeviceType.Auto) == DeviceType.Gamepad, "解析大小写不敏感", "解析不符");
            Check(DeviceTypes.Parse("auto", DeviceType.Keyboard) == DeviceType.Auto && DeviceTypes.Parse("toaster", DeviceType.Auto) == DeviceType.Auto
                && DeviceTypes.Parse(null, DeviceType.Other) == DeviceType.Other, "auto/未知/空 → fallback", "解析不符");

            Color c;
            bool okAll = true;
            List<int> argbs = new List<int>();
            for (int i = 1; i <= (int)DeviceType.Other; i++)
            {
                if (!DeviceTypes.TryCardTheme((DeviceType)i, out c)) okAll = false;
                else { if (argbs.Contains(c.ToArgb())) okAll = false; argbs.Add(c.ToArgb()); }
            }
            Check(okAll && argbs.Count == 5, "五种显式类型各有唯一的卡片主题色", "颜色缺失或重复");
            Check(!DeviceTypes.TryCardTheme(DeviceType.Auto, out c), "Auto 不覆盖主题色", "Auto 竟返回颜色");

            AppSettings s = new AppSettings();
            Check(s.GetDeviceType("MCHOSE") == DeviceType.Auto && s.GetDeviceType(null) == DeviceType.Auto, "未选过/空键 → 自动识别", "默认值不符");
            s.SetDeviceType("MCHOSE", DeviceType.Keyboard);
            Check(s.GetDeviceType("MCHOSE") == DeviceType.Keyboard, "设置后读回为键盘", "不对");
            s.SetDeviceType("MCHOSE", DeviceType.Auto);
            Check(s.GetDeviceType("MCHOSE") == DeviceType.Auto, "设回 Auto 即删除条目（回到自动）", "未清除");

            // ApplyDeviceType：正常态 → 主题与强调色一起换；低电红/未知灰状态色保留
            s.SetDeviceType("MCHOSE", DeviceType.Keyboard);
            Color kb;
            DeviceTypes.TryCardTheme(DeviceType.Keyboard, out kb);
            DeviceCardModel normal = new DeviceCardModel();
            normal.DeviceKey = "MCHOSE"; normal.ThemeColor = Color.FromArgb(18, 183, 106); normal.Accent = normal.ThemeColor; normal.HasLevel = true; normal.Level = 80;
            s.ApplyDeviceType(normal);
            Check(normal.Kind == DeviceType.Keyboard && normal.ThemeColor.ToArgb() == kb.ToArgb() && normal.Accent.ToArgb() == kb.ToArgb(),
                "显式类型覆盖卡片主题色与正常态强调色", "未覆盖");

            DeviceCardModel low = new DeviceCardModel();
            low.DeviceKey = "MCHOSE"; low.ThemeColor = Color.FromArgb(18, 183, 106); low.Accent = Color.FromArgb(240, 68, 56); low.HasLevel = true; low.Level = 15;
            s.ApplyDeviceType(low);
            Check(low.ThemeColor.ToArgb() == kb.ToArgb() && low.Accent.ToArgb() == Color.FromArgb(240, 68, 56).ToArgb(), "低电红强调色不被类型覆盖（只换主题色）", "低电红被覆盖");

            DeviceCardModel gray = new DeviceCardModel();
            gray.DeviceKey = "MCHOSE"; gray.ThemeColor = Color.FromArgb(18, 183, 106); gray.Accent = Color.FromArgb(152, 162, 179);
            s.ApplyDeviceType(gray);
            Check(gray.Accent.ToArgb() == Color.FromArgb(152, 162, 179).ToArgb(), "未知灰强调色不被类型覆盖", "未知灰被覆盖");

            DeviceCardModel autoCard = new DeviceCardModel();
            autoCard.DeviceKey = "K02BS"; autoCard.ThemeColor = Color.FromArgb(46, 144, 250); autoCard.Accent = autoCard.ThemeColor;
            s.ApplyDeviceType(autoCard);
            Check(autoCard.Kind == DeviceType.Auto && autoCard.ThemeColor.ToArgb() == Color.FromArgb(46, 144, 250).ToArgb(), "未选类型的设备 Kind=Auto 且颜色不变", "Auto 改了颜色");

            // TrayColors.For：显式类型优先于旧关键词；状态色（低电红/充电黄/未知灰）优先于类型色
            DeviceCardModel pad = new DeviceCardModel();
            pad.Title = "游戏手柄 1 号位"; pad.Subtitle = "XInput · 四档电量（估算）"; pad.HasLevel = true; pad.Level = 60; pad.LevelText = "60%";
            pad.Kind = DeviceType.Auto;
            Check(TrayColors.For(pad) == TrayColors.Gamepad, "Auto：手柄仍按旧规则紫色", "不对");
            pad.Kind = DeviceType.Mouse;
            Check(TrayColors.For(pad) == TrayColors.Mouse, "显式选鼠标：即使标题像手柄也按鼠标绿", "显式类型未优先生效");
            pad.Kind = DeviceType.Keyboard;
            Check(TrayColors.For(pad) == TrayColors.Keyboard, "显式选键盘 → 键盘青", "不对");
            pad.Kind = DeviceType.Other;
            Check(TrayColors.For(pad) == TrayColors.Other, "显式选其他 → 其他靛蓝", "不对");
            pad.Kind = DeviceType.Headset;
            pad.Level = 20;
            Check(TrayColors.For(pad) == TrayColors.Low, "低电红优先于类型色", "低电红被覆盖");
            pad.Level = 60; pad.Charging = true;
            Check(TrayColors.For(pad) == TrayColors.Charging, "充电黄优先于类型色", "充电黄被覆盖");
            pad.Charging = false; pad.HasLevel = false;
            Check(TrayColors.For(pad) == TrayColors.Unknown, "无电量灰优先于类型色", "未知灰被覆盖");

            // 配置往返 + 启动缓存卡
            string dir = Path.Combine(Path.GetTempPath(), "wb_selftest_dtype_" + System.Diagnostics.Process.GetCurrentProcess().Id);
            try
            {
                if (Directory.Exists(dir)) Directory.Delete(dir, true);
                Directory.CreateDirectory(dir);
                string path = Path.Combine(dir, "settings.ini");
                AppSettings w = new AppSettings(path);
                w.NoteDiscovered("MCHOSE");
                w.NoteDiscovered("K02BS");
                w.NoteDiscovered("XINPUT:1");
                w.SetDeviceType("MCHOSE", DeviceType.Keyboard);
                w.SetDeviceType("K02BS", DeviceType.Other);
                w.SetDeviceType("XINPUT:1", DeviceType.Gamepad);
                Check(ConfigStore.Save(path, w), "设备类型能写盘", "Save 返回 false");
                AppSettings r = new AppSettings(Path.Combine(dir, "read.ini"));
                ConfigStore.Load(path, r);
                Check(r.GetDeviceType("MCHOSE") == DeviceType.Keyboard && r.GetDeviceType("K02BS") == DeviceType.Other && r.GetDeviceType("XINPUT:1") == DeviceType.Gamepad,
                    "Device.<键>.Type 往返一致（keyboard / other / gamepad）", "读回不一致");
                Check(r.GetDeviceType("046D:C539") == DeviceType.Auto, "未写入的设备保持自动识别", "读回不是 Auto");

                ScanResult cached = r.BuildCachedResult();
                DeviceCardModel mc = null;
                for (int i = 0; i < cached.Cards.Count; i++)
                    if (string.Equals(cached.Cards[i].DeviceKey, "MCHOSE", StringComparison.OrdinalIgnoreCase)) mc = cached.Cards[i];
                Check(mc != null && mc.Kind == DeviceType.Keyboard && mc.ThemeColor.ToArgb() == kb.ToArgb(),
                    "启动缓存卡也按显式类型着色", mc == null ? "无 MCHOSE 缓存卡" : "Kind 或颜色不符");

                string badPath = Path.Combine(dir, "bad.ini");
                File.WriteAllText(badPath, "Device.MCHOSE.Type=toaster\r\nDevice.K02BS.Type=auto\r\nDevice.BAD/KEY.Type=mouse\r\n", new UTF8Encoding(false));
                AppSettings b2 = new AppSettings(Path.Combine(dir, "badread.ini"));
                ConfigStore.Load(badPath, b2);
                Check(b2.GetDeviceType("MCHOSE") == DeviceType.Auto && b2.GetDeviceType("K02BS") == DeviceType.Auto && !b2.DeviceTypeOverrides.ContainsKey("BAD/KEY"),
                    "非法类型 / auto / 非法键都不入表（保持自动）", "写入了脏类型");
            }
            catch (Exception ex)
            {
                Check(false, "设备类型测试不抛异常", ex.GetType().Name + ": " + ex.Message);
            }
            finally
            {
                try { if (Directory.Exists(dir)) Directory.Delete(dir, true); } catch { }
            }
        }
    }
}
