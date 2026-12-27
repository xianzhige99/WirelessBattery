using System;
using System.Collections.Generic;
using System.Drawing;
using System.Text;
using System.Threading;

namespace WirelessBattery
{
    public enum DeviceKind
    {
        Mchose,
        K02BS,
        Jieli,
        Logitech,
        Generic,
        Unknown
    }

    public class HidGroup
    {
        public DeviceKind Kind;
        public ushort Vid;
        public ushort Pid;
        public string Product = "";
        public string Manufacturer = "";
        public List<HidInterfaceInfo> Interfaces = new List<HidInterfaceInfo>();

        public string Key
        {
            get { return string.Format("{0:X4}:{1:X4}|{2}", Vid, Pid, Product); }
        }
    }

    public class BatteryResult
    {
        public bool Ok;
        public int? Level;
        public bool? Charging;
        public string Source = "";
        public string Detail = "";
        public string Raw = "";
        public bool Unsupported;
        // 电压特征命中：只保留原始毫伏，换算不在本模块做。
        public bool HasVoltage;
        public int VoltageMv;
        /// <summary>HID++ 报告的设备 PID（0x0003 modelId）；-1 表示没读到。用于选设备级电池曲线。</summary>
        public int ModelId = -1;

        public static BatteryResult Success(int level, bool? charging, string source, string detail, string raw)
        {
            BatteryResult r = new BatteryResult();
            r.Ok = true;
            r.Level = level;
            r.Charging = charging;
            r.Source = source;
            r.Detail = detail;
            r.Raw = raw;
            return r;
        }

        public static BatteryResult Fail(string source, string detail, string raw)
        {
            BatteryResult r = new BatteryResult();
            r.Ok = false;
            r.Source = source;
            r.Detail = detail;
            r.Raw = raw;
            return r;
        }

        public static BatteryResult NotSupported(string source, string detail, string raw)
        {
            BatteryResult r = Fail(source, detail, raw);
            r.Unsupported = true;
            return r;
        }
    }

    public class DeviceCardModel
    {
        public string Title = "";
        public string Subtitle = "";
        public string LevelText = "—";
        public int? Level;
        public string StatusText = "";
        public string Detail = "";
        public string Source = "";
        public Color Accent = Color.FromArgb(79, 70, 229);
        public Color ThemeColor = Color.FromArgb(79, 70, 229);
        public bool HasLevel;
        public bool Charging;
        public bool IsError;
        public string Raw = "";
        public HidGroup Group;

        public string DeviceKey = "";
        // 连接/传输模式：逻辑判断只看 ModeKind（枚举），界面文案由 Mode 派生，
        // 不再让任何地方去比较 "双模" / "未连接" 这类中文字符串。
        public DeviceMode ModeKind = DeviceMode.Unknown;
        public string Mode
        {
            get { return DeviceModes.Text(ModeKind); }
        }
        public bool Connected;
        public bool LinkPending;
        public bool IsEstimated;
        public bool CanEstimate;
        public bool EstimateEnabled;
        public bool EstimateInvalid;
        public string EstimateWarning = "";
        public string EstimateHint = "";
        public string StatusLine = "";
        // 路由层判断为“该型号明确没有电池特性”（不是超时）：用于保持改前的“不显示无电量设备”。
        public bool RouteUnsupported;
        // 设备类型：Auto = 沿用旧的颜色判定；其余为用户在「类型」里显式选定的类型（配色按它走，见 DeviceTypes）。
        public DeviceType Kind = DeviceType.Auto;
        // 罗技（HID++ 电压路径）设备：卡片上提供“电压设置”入口。
        public bool CanGpwSetup;
        // 命中设备级曲线（G HUB 同源）：锚点/自动校准不参与换算，设置窗口据此精简。
        public bool UsesDeviceCurve;
    }

    public class ScanResult
    {
        public List<DeviceCardModel> Cards = new List<DeviceCardModel>();
        public List<HidInterfaceInfo> Interfaces = new List<HidInterfaceInfo>();
        public DateTime Time = DateTime.Now;
        public bool PendingDisconnect;
        public int RecheckAfterMs;
    }

    public class BatteryService
    {
        public Action<string> Log;
        public AppSettings Settings;
        private int _recheckMs;
        private readonly ProtocolRouter _router;
        private bool _discoveredChanged;
        // GPW 滤波状态：按设备键存内存，重启后从新采样重新积累。
        private readonly Dictionary<string, GpwFilterState> _gpwStates = new Dictionary<string, GpwFilterState>(StringComparer.OrdinalIgnoreCase);
        private bool _gpwPersistPending;
        private bool _linkMonitorPending;
        private static volatile bool _scanActive;
        private HidGroup _linkGroup;

        // ---- 罗技接收器被动监听 ----
        // 这颗接收器会主动推帧：鼠标活动时推状态帧，电压变化时推 0x1001 通知。
        // 监听线程只读不写，用来回答两件事：链路最近有没有活动、有没有顺带送来的电压。
        private readonly object _linkSync = new object();
        private HidInterfaceInfo _linkIface;
        private int _linkFeatureIndex;
        private DateTime _linkLastTrafficUtc = DateTime.MinValue;
        private int _linkPassiveMv;
        private bool? _linkPassiveCharging;
        private bool? _linkPassiveChargingLogged;
        private DateTime _linkPassiveUtc = DateTime.MinValue;
        private Thread _linkThread;
        private volatile bool _linkStop;

        /// <summary>
        /// 主动请求期间让监听线程暂停读的时间点（UTC ticks）。HID++ 应答只会送到正在读的那个句柄，
        /// 两边同时读就会互相抢应答；请求方在发报文前把这里推到 1.5 秒后，监听让开。
        /// </summary>
        internal static long LinkPauseUntilTicks;

        /// <summary>最近一次收到该接收器任何 HID++ 帧的时间（UTC）。</summary>
        public DateTime LinkLastActivityUtc
        {
            get { lock (_linkSync) { return _linkLastTrafficUtc; } }
        }

        /// <summary>退出前调用：通知监听线程收工（不强制中止）。</summary>
        public void StopLinkMonitor()
        {
            _linkStop = true;
        }

        /// <summary>
        /// 取设备主动推送的电压（90 秒内有效）。命中时本轮完全不发请求。
        /// 0x1001 通知格式：序号 2 = 特征索引、3 = 0x02、4..5 = 毫伏（大端）。
        /// </summary>
        public bool TryGetPassiveVoltage(out int mv)
        {
            bool? charging;
            return TryGetPassiveVoltage(out mv, out charging);
        }

        /// <summary>设备主动推来的电压；同时带出帧里的充电标志（取不到则为 null）。</summary>
        public bool TryGetPassiveVoltage(out int mv, out bool? charging)
        {
            lock (_linkSync)
            {
                if (_linkPassiveMv > 0 && (DateTime.UtcNow - _linkPassiveUtc).TotalSeconds <= 90.0)
                {
                    mv = _linkPassiveMv;
                    charging = _linkPassiveCharging;
                    return true;
                }
            }
            mv = 0;
            charging = null;
            return false;
        }

        private void EnsureLinkMonitor(HidGroup g)
        {
            HidInterfaceInfo best = null;
            for (int i = 0; i < g.Interfaces.Count; i++)
            {
                HidInterfaceInfo it = g.Interfaces[i];
                if (it.OutputLen == 20) { best = it; break; }
                if (best == null && it.OutputLen >= 7) best = it;
            }
            if (best == null) return;

            int featureIndex = -1;
            ProbeRecord rec = _router.Find(ProtocolRouter.ModelKeyOf(g));
            if (rec != null && rec.Protocol == ProtocolKind.LogitechVoltage) featureIndex = rec.FeatureId;

            lock (_linkSync)
            {
                _linkIface = best;
                if (featureIndex > 0) _linkFeatureIndex = featureIndex;
                if (_linkThread != null) return;
                // 还不知道 0x1001 的特性索引时先不读：这时监听拿到的帧只会被丢掉，
                // 但会把探测请求的应答一起抢走（应答只送到正在读的那个句柄）。
                if (_linkFeatureIndex <= 0) return;
                _linkStop = false;
                _linkThread = new Thread(LinkLoop);
                _linkThread.IsBackground = true;
                _linkThread.Name = "GpwLinkMonitor";
                _linkThread.Start();
            }
        }

        private void LinkLoop()
        {
            while (!_linkStop)
            {
                HidInterfaceInfo iface;
                int featureIndex;
                lock (_linkSync) { iface = _linkIface; featureIndex = _linkFeatureIndex; }
                if (iface == null) { Thread.Sleep(500); continue; }

                // HID++ 的应答只会被“同时读着这个设备的那一个句柄”拿到：
                // 主动请求期间必须把监听的读让开，否则监听会把应答抢走，请求方只能超时。
                if (_scanActive || DateTime.UtcNow.Ticks < LinkPauseUntilTicks)
                {
                    Thread.Sleep(40);
                    continue;
                }

                List<byte[]> frames = HidNative.ReadInputReports(iface, 150, 4);
                if (frames.Count == 0) continue;

                DateTime now = DateTime.UtcNow;
                string flagLog = null;
                lock (_linkSync)
                {
                    _linkLastTrafficUtc = now;
                    for (int i = 0; i < frames.Count; i++)
                    {
                        byte[] f = frames[i];
                        if (f.Length < 6) continue;
                        if (f[1] != 0x01) continue;
                        if (featureIndex <= 0 || f[2] != featureIndex || f[3] != 0x02) continue;
                        int mv = (f[4] << 8) + f[5];
                        if (mv < 1000 || mv > 6000) continue;
                        bool? chg = f.Length >= 7 ? (bool?)((f[6] & 0x80) != 0) : null;
                        _linkPassiveMv = mv;
                        _linkPassiveCharging = chg;
                        _linkPassiveUtc = now;
                        // 只在充电状态翻转时记一行，便于排查“插着电却显示放电”的情况。
                        if (chg != _linkPassiveChargingLogged)
                        {
                            _linkPassiveChargingLogged = chg;
                            flagLog = string.Format("设备推送电压帧 {0} mV，状态位 0x{1:X2}，判定 {2}",
                                mv, f.Length > 6 ? f[6] : 0,
                                chg.HasValue ? (chg.Value ? "充电中" : "放电中") : "未知");
                        }
                    }
                }

                if (flagLog != null) WriteLog(flagLog);
            }
        }

        public BatteryService(AppSettings settings)
        {
            Settings = settings ?? new AppSettings();
            _router = new ProtocolRouter(Settings);
        }

        /// <summary>
        /// 系统报告设备到达/移除时调用：清空型号级探测缓存，下一次刷新重新探测。
        /// 可能在界面线程调用。
        /// </summary>
        public void InvalidateProbes()
        {
            try { _router.InvalidateAll(); }
            catch { }
        }

        private void WriteLog(string message)
        {
            Action<string> handler = Log;
            if (handler != null)
            {
                try { handler(message); }
                catch { }
            }
        }

        /// <summary>自检用：当前是否有一轮扫描在进行。Scan 的 finally 必须保证它回到 false。</summary>
        internal static bool ScanInProgress
        {
            get { return _scanActive; }
        }

        /// <summary>
        /// 仅供自检注入故障：扫描体一开始就回调一次，用来验证「扫描体抛异常时 finally 仍会
        /// 复位 _scanActive、清理路由缓存、冲掉挂起的 GPW 观测值」。生产路径永远为 null。
        /// </summary>
        internal static Action ScanBodyEntered = null;

        public ScanResult Scan()
        {
            _scanActive = true;
            ScanResult result = new ScanResult();
            _recheckMs = 0;
            try
            {
                Action entered = ScanBodyEntered;
                if (entered != null) entered();
                return ScanCore(result);
            }
            finally
            {
                FinishScan();
            }
        }

        /// <summary>
        /// 无论扫描体正常返回还是中途抛异常都必须执行的收尾。
        /// 早先这段直接写在 Scan 末尾，一旦中途抛异常 _scanActive 永远是 true，
        /// GPW 被动监听线程会一直让路（LinkLoop 看到 _scanActive 就 continue），
        /// 路由缓存也不再清理、挂起的 GPW 观测值不再落盘。每一步各自 try/catch，互不拖累。
        /// </summary>
        private void FinishScan()
        {
            try { _router.EndScan(); } catch { }

            // 本轮所有读取（含探测）都结束了，现在才启动长连接监听线程：
            // 它一旦开始就常驻读输入报告，会和探测抢同一个应答。
            if (_linkMonitorPending)
            {
                _linkMonitorPending = false;
                try
                {
                    if (_linkGroup != null && _linkFeatureIndex > 0) EnsureLinkMonitor(_linkGroup);
                }
                catch { }
            }

            // GPW 的观测最高电压/自动下调：攒到有实际变化时再落盘，避免每轮刷新都写 ini。
            if (_gpwPersistPending)
            {
                _gpwPersistPending = false;
                try { Settings.SaveGpwRuntime(); } catch { }
            }

            _scanActive = false;
        }

        private ScanResult ScanCore(ScanResult result)
        {
            _router.BeginScan();
            List<HidInterfaceInfo> all = HidNative.Enumerate();
            result.Interfaces = all;
            WriteLog(string.Format("枚举到 {0} 个 HID 接口", all.Count));
            List<BtBatteryInfo> bt = BluetoothBattery.Scan();

            Dictionary<string, HidGroup> groups = new Dictionary<string, HidGroup>();
            for (int i = 0; i < all.Count; i++)
            {
                HidInterfaceInfo info = all[i];
                if (info.Vid == 0x3837 && info.Pid == 0x1012) continue; // MCHOSE MagDock
                // 分组键只用 VID/PID：同一型号的不同个体、不同端口合并成同一台设备，
                // 不再把产品名字符串拼进来（换电脑/换驱动导致名字变化会把同型号拆成两张卡）。
                string key = string.Format("{0:X4}:{1:X4}", info.Vid, info.Pid);
                HidGroup g;
                if (!groups.TryGetValue(key, out g))
                {
                    g = new HidGroup();
                    g.Vid = info.Vid;
                    g.Pid = info.Pid;
                    g.Product = info.Product;
                    g.Manufacturer = info.Manufacturer;
                    groups[key] = g;
                }
                g.Interfaces.Add(info);
            }

            List<HidGroup> groupList = new List<HidGroup>(groups.Values);
            for (int i = 0; i < groupList.Count; i++) groupList[i].Kind = DetectKind(groupList[i]);
            groupList.Sort(delegate (HidGroup a, HidGroup b)
            {
                int ka = KindOrder(a.Kind);
                int kb = KindOrder(b.Kind);
                if (ka != kb) return ka.CompareTo(kb);
                return string.Compare(a.Product, b.Product, StringComparison.OrdinalIgnoreCase);
            });

            for (int i = 0; i < groupList.Count; i++)
            {
                HidGroup g = groupList[i];
                if (g.Kind == DeviceKind.Unknown) continue;
                _router.NotePresent(ProtocolRouter.ModelKeyOf(g));
                if (g.Kind == DeviceKind.Logitech && !HasHidppCandidate(g)) continue;

                // 勾选门控（只在入口）：未勾选的型号不读电量、不查状态、不开句柄、不跑阶梯、不探测，也不出卡片。
                // 枚举本身仍会把它记成“已发现”，设置页据此列出供勾选。
                string gateKey = DeviceKeyFor(g);
                if (Settings.NoteDiscovered(gateKey)) _discoveredChanged = true;
                Settings.NoteSeen(gateKey);
                if (!Settings.IsDeviceEnabled(gateKey)) continue;

                // 罗技接收器：开一个只读监听线程，靠它主动推来的帧判断链路是否活着（G HUB 的做法）。
                // 监听线程不在这里启动：它会一直挂着读输入报告，和本轮探测抢同一个应答。
            // 等本轮扫描全部结束、路由也定下来之后再启动（见 Scan 末尾）。

                // 已勾选但上次是“未连接”：只查状态。罗技用一次轻量 ping 判断是否醒着，醒着才在同一轮继续读电量；
                // MCHOSE 只能靠试读判连接（与读数同价，读到即采信）；K02BS 走音频端点 + 蓝牙列表，本来就不开 HID。
                bool lastConnected = Settings.GetRuntime(gateKey).Connected;
                if (!lastConnected && g.Kind == DeviceKind.Logitech && !LogitechPing(g))
                {
                    DeviceCardModel offline = BaseCard(g);
                    offline.CanGpwSetup = true;
                    ApplyMeasured(offline, BatteryResult.Fail("罗技 HID++ 2.0", "设备未响应（轻量 ping 未应答），本轮不读电量", ""), DeviceMode.Wireless24G, "罗技 HID++ 2.0", true);
                    result.Cards.Add(offline);
                    WriteLog("罗技 " + gateKey + " 未连接：轻量 ping 未应答，跳过电量读取");
                    continue;
                }
                try
                {
                    DeviceCardModel card = ReadGroup(g, bt);
                    if (card != null)
                    {
                        if (g.Kind == DeviceKind.Logitech) card.CanGpwSetup = true;
                        // 只要这台设备对我们“可见”，卡片就不能凭空消失：负缓存只决定还发不发包，
                        // 不决定显不显示。仍隐藏的情形只有：明确没有电池特性、没有历史电量、
                        // 没有自定义名，且不是我们支持的 GPW 型号（避免凭空多出键盘卡片）。
                        bool hide = card.RouteUnsupported
                            && !Settings.GetLastLevel(card.DeviceKey).HasValue
                            && string.IsNullOrEmpty(Settings.GetDeviceName(card.DeviceKey))
                            && !IsSupportedGpwModel(g);
                        if (!hide)
                        {
                            NoteRouteDecided(card, g);
                            result.Cards.Add(card);
                        }
                    }
                }
                catch (Exception ex)
                {
                    DeviceCardModel card = BaseCard(g);
                    card.LevelText = "—";
                    card.StatusText = "读取失败";
                    card.Detail = ex.Message;
                    card.IsError = true;
                    card.Accent = Color.FromArgb(240, 68, 56);
                    result.Cards.Add(card);
                    WriteLog("读取 " + g.Product + " 失败: " + ex.Message);
                }
            }

            HashSet<string> seenBt = new HashSet<string>();
            for (int i = 0; i < bt.Count; i++)
            {
                BtBatteryInfo b = bt[i];
                if (!b.Level.HasValue) continue;
                string title = CleanBtName(b.Name);
                if (string.IsNullOrEmpty(title)) continue;
                if (title.IndexOf("K02BS", StringComparison.OrdinalIgnoreCase) >= 0) continue; // 已在 K02BS 卡片中处理
                string key = title.ToLowerInvariant();
                if (!seenBt.Add(key)) continue;
                // 型号级键：用设备名（同型号在不同电脑一致），不再用 BTHENUM 实例 ID（每台机器、每次配对都不同）。
                string btKey = "BT:" + title.Trim().ToUpperInvariant();
                Settings.MigrateKey("BT:" + b.InstanceId, btKey);
                if (Settings.NoteDiscovered(btKey)) _discoveredChanged = true;
                Settings.NoteSeen(btKey);
                if (!Settings.IsDeviceEnabled(btKey)) continue;
                DeviceCardModel card = new DeviceCardModel();
                card.Title = title;
                string customBt = Settings.GetDeviceName(btKey);
                if (customBt.Length > 0) card.Title = customBt;
                card.Subtitle = "蓝牙设备";
                card.DeviceKey = btKey;
                card.ModeKind = DeviceMode.Bluetooth;
                card.Connected = true;
                card.HasLevel = true;
                card.Charging = false;
                card.ThemeColor = IsHeadsetName(title) ? Color.FromArgb(46, 144, 250) : Color.FromArgb(79, 70, 229);

                EstimateConfig cfg = Settings.GetEstimateConfig(card.DeviceKey);
                ApplyBtEstimate(card, b.Level.Value, cfg, DeviceMode.Bluetooth, "Windows 蓝牙 HFP 电量属性");
                result.Cards.Add(card);
                WriteLog("蓝牙电量: " + b.Name + " = " + b.Level.Value + "% (显示 " + card.LevelText + ")");
            }

            // XInput 手柄（F18）：四个槽位各查一次系统 API（瞬时、不开 HID 句柄、不轮询）。
            // 只有 BatteryType 为 ALKALINE / NIMH 的槽位才出卡片；键按槽位 XINPUT:1..4（XInput 不提供型号，见 D24）。
            List<XInputPadInfo> xpads = XInputReader.ReadConnectedPads();
            for (int i = 0; i < xpads.Count; i++)
            {
                XInputPadInfo pad = xpads[i];
                string padKey = XInputReader.DeviceKeyForSlot(pad.Slot);
                if (Settings.NoteDiscovered(padKey)) _discoveredChanged = true;
                Settings.NoteSeen(padKey);
                if (!Settings.IsDeviceEnabled(padKey)) continue;
                DeviceCardModel padCard = XInputReader.BuildCard(pad);
                string customPad = Settings.GetDeviceName(padKey);
                if (customPad.Length > 0) padCard.Title = customPad;
                bool padPending;
                Settings.UpdateLinkState(padKey, true, out padPending);
                Settings.SetLastLevel(padKey, pad.Level);
                result.Cards.Add(padCard);
                WriteLog("XInput 手柄: 槽位 " + (pad.Slot + 1) + " = " + pad.Level + "% (BatteryType=" + XInputReader.BatteryTypeName(pad.BatteryType)
                    + " BatteryLevel=" + pad.BatteryLevel + ")");
            }

            for (int k = 0; k < AppSettings.KnownDeviceKeys.Length; k++)
            {
                string key = AppSettings.KnownDeviceKeys[k];
                int existing = -1;
                for (int i = 0; i < result.Cards.Count; i++)
                {
                    if (string.Equals(result.Cards[i].DeviceKey, key, StringComparison.OrdinalIgnoreCase))
                    {
                        existing = i;
                        break;
                    }
                }
                if (!Settings.IsDeviceEnabled(key))
                {
                    if (existing >= 0) result.Cards.RemoveAt(existing);
                    continue;
                }
                // 只给“本机真的见过”的型号出占位卡。否则把 settings.ini 拷到另一台电脑后，
                // 会凭空多出一张永远“未连接”的卡片（换机器时 LastSeen 已在 AppSettings 里清空）。
                if (existing < 0 && Settings.GetLastSeenUtc(key) != DateTime.MinValue)
                    result.Cards.Add(Settings.CreatePlaceholderCard(key));
            }

            // 只有“第一次发现新型号”时才落盘一次，正常刷新不写 settings.ini。
            if (_discoveredChanged)
            {
                _discoveredChanged = false;
                try { Settings.Save(); }
                catch { }
            }

            for (int i = 0; i < result.Cards.Count; i++)
            {
                if (result.Cards[i].LinkPending)
                {
                    result.PendingDisconnect = true;
                    break;
                }
            }

            result.RecheckAfterMs = _recheckMs;

            // 用户在卡片「类型」里显式选定过类型的设备：统一在这里覆盖主题色（Auto 不改任何东西）。
            for (int i = 0; i < result.Cards.Count; i++)
            {
                try { Settings.ApplyDeviceType(result.Cards[i]); }
                catch { }
            }

            if (result.Cards.Count == 0)
            {
                WriteLog("没有发现可读取电量的设备");
            }
            return result;
        }

        private static int KindOrder(DeviceKind kind)
        {
            switch (kind)
            {
                case DeviceKind.Mchose: return 0;
                case DeviceKind.K02BS: return 1;
                case DeviceKind.Jieli: return 2;
                case DeviceKind.Logitech: return 3;
                case DeviceKind.Generic: return 4;
                default: return 9;
            }
        }

        private DeviceKind DetectKind(HidGroup g)
        {
            if (g.Vid == 0x3837) return DeviceKind.Mchose;
            if (g.Vid == 0x10D6 && g.Pid == 0x4801) return DeviceKind.K02BS;
            if ((g.Vid == 0x3654 || g.Vid == 0x4C4A) && HasUsagePage(g, 0xFF02)) return DeviceKind.Jieli;
            if (g.Vid == 0x046D) return DeviceKind.Logitech;
            if (HasBatteryCap(g)) return DeviceKind.Generic;
            return DeviceKind.Unknown;
        }

        private static bool HasUsagePage(HidGroup g, ushort page)
        {
            for (int i = 0; i < g.Interfaces.Count; i++)
                if (g.Interfaces[i].UsagePage == page) return true;
            return false;
        }

        private bool HasBatteryCap(HidGroup g)
        {
            for (int i = 0; i < g.Interfaces.Count; i++)
            {
                List<ValueCap> caps = HidNative.GetValueCaps(g.Interfaces[i]);
                for (int k = 0; k < caps.Count; k++)
                    if (caps[k].IsBatteryUsage) return true;
            }
            return false;
        }

        private static bool HasHidppCandidate(HidGroup g)
        {
            for (int i = 0; i < g.Interfaces.Count; i++)
            {
                if (g.Interfaces[i].OutputLen >= 7) return true;
            }
            return false;
        }

        /// <summary>
        /// GPW 的三个型号级 PID：接收器 046D:C539、本体 046D:4079、有线 046D:C088。
        /// 这三个 PID 来自任务段给定的公开型号标识；这几个型号即使一时读不到电量也保卡，
        /// 只在状态行说明，避免卡片整张消失让用户以为设备被丢了。
        /// </summary>
        private static bool IsSupportedGpwModel(HidGroup g)
        {
            if (g == null || g.Vid != 0x046D) return false;
            return g.Pid == 0xC539 || g.Pid == 0x4079 || g.Pid == 0xC088;
        }

        /// <summary>卡片键 = 勾选/配置用的型号级键（不看实例路径、端口、序列号）。</summary>
        private static string DeviceKeyFor(HidGroup g)
        {
            if (g.Vid == 0x10D6 && g.Pid == 0x4801) return "K02BS";
            if (g.Vid == 0x3837) return "MCHOSE";
            return g.Vid.ToString("X4") + ":" + g.Pid.ToString("X4");
        }

        /// <summary>
        /// 罗技“只查状态”：对缓存里的设备索引问一次特性索引（不读电量值）。
        /// 复用现有 GetFeatureIndex（400ms 超时），不新增任何特征号。
        /// </summary>
        private bool LogitechPing(HidGroup g)
        {
            int cached = _router.GetCachedDeviceIndex(ProtocolRouter.ModelKeyOf(g));
            if (cached < 0) cached = LogitechReader.DirectDeviceIndex;
            return LogitechReader.Ping(g, cached, WriteLog);
        }

        /// <summary>
        /// 首次成功读到时补一条型号级路由记录，让缓存表覆盖全部单变体协议。
        /// 命中变体的读取路径自己已写过记录（EnsureRecord 遇到已有记录直接返回）。
        /// </summary>
        private void NoteRouteDecided(DeviceCardModel card, HidGroup g)
        {
            if (card == null || !card.HasLevel || card.IsEstimated) return;
            ProtocolKind kind = ProtocolKind.Unknown;
            switch (g.Kind)
            {
                case DeviceKind.Mchose: kind = ProtocolKind.MchoseFeature; break;
                case DeviceKind.K02BS: kind = ProtocolKind.HidActions; break;
                case DeviceKind.Jieli: kind = ProtocolKind.Jieli; break;
                case DeviceKind.Logitech: return; // 罗技有百分比/电压两条路，路由只能由探测写入
                case DeviceKind.Generic: kind = ProtocolKind.GenericHid; break;
            }
            if (kind == ProtocolKind.Unknown) return;
            _router.EnsureRecord(ProtocolRouter.ModelKeyOf(g), kind, ProbeValueKind.Percentage, ProtocolRouter.FirmwareHint(g));
        }

        private static bool HasVendorInterface(HidGroup g, ushort vid)
        {
            return g.Vid == vid;
        }

        private DeviceCardModel BaseCard(HidGroup g)
        {
            DeviceCardModel card = new DeviceCardModel();
            card.Group = g;
            card.DeviceKey = DeviceKeyFor(g);
            if (g.Kind == DeviceKind.Mchose)
            {
                card.Title = string.IsNullOrEmpty(g.Product) ? "MCHOSE 无线鼠标" : g.Product;
                card.Subtitle = string.Format("VID {0:X4} · PID {1:X4} · 迈从 2.4G 鼠标", g.Vid, g.Pid);
                card.ThemeColor = Color.FromArgb(18, 183, 106);
            }
            else if (g.Kind == DeviceKind.K02BS)
            {
                card.Title = "西伯利亚 K02BS";
                card.Subtitle = string.Format("VID {0:X4} · PID {1:X4} · 2.4G / 蓝牙 游戏耳机", g.Vid, g.Pid);
                card.ThemeColor = Color.FromArgb(46, 144, 250);
            }
            else if (g.Kind == DeviceKind.Jieli)
            {
                card.Title = string.IsNullOrEmpty(g.Product) ? "杰理方案无线耳机" : g.Product;
                card.Subtitle = string.Format("VID {0:X4} · PID {1:X4} · 2.4G 耳机接收器", g.Vid, g.Pid);
                card.ThemeColor = Color.FromArgb(46, 144, 250);
            }
            else if (g.Kind == DeviceKind.Logitech)
            {
                card.Title = string.IsNullOrEmpty(g.Product) ? "罗技无线设备" : g.Product;
                card.Subtitle = string.Format("VID {0:X4} · PID {1:X4} · Logitech HID++", g.Vid, g.Pid);
                card.ThemeColor = IsHeadsetName(g.Product) ? Color.FromArgb(46, 144, 250) : Color.FromArgb(18, 183, 106);
            }
            else
            {
                card.Title = string.IsNullOrEmpty(g.Product) ? "HID 设备" : g.Product;
                card.Subtitle = string.Format("VID {0:X4} · PID {1:X4} · 标准 HID 电量", g.Vid, g.Pid);
                card.ThemeColor = IsHeadsetName(g.Product) ? Color.FromArgb(46, 144, 250) : Color.FromArgb(18, 183, 106);
            }
            // 自定义显示名优先；没改过名就保持上面识别出的默认名。
            string customTitle = Settings.GetDeviceName(card.DeviceKey);
            if (customTitle.Length > 0) card.Title = customTitle;
            return card;
        }

        private static bool IsHeadsetName(string name)
        {
            if (string.IsNullOrEmpty(name)) return false;
            string s = name.ToLowerInvariant();
            return s.Contains("耳机") || s.Contains("headset") || s.Contains("headphone") || s.Contains("earphone")
                || s.Contains("k02") || s.Contains("k03") || s.Contains("xiberia") || s.Contains("西伯利亚")
                || s.Contains("jieli") || s.Contains("杰理") || s.Contains("hands-free");
        }

        private static BtBatteryInfo FindBt(List<BtBatteryInfo> bt, string namePart)
        {
            BtBatteryInfo fallback = null;
            for (int i = 0; i < bt.Count; i++)
            {
                if (string.IsNullOrEmpty(bt[i].Name) || bt[i].Name.IndexOf(namePart, StringComparison.OrdinalIgnoreCase) < 0)
                    continue;
                if (bt[i].HasProperty || bt[i].Level.HasValue) return bt[i];
                if (fallback == null) fallback = bt[i];
            }
            return fallback;
        }

        private DeviceCardModel ReadGroup(HidGroup g, List<BtBatteryInfo> bt)
        {
            DeviceCardModel card = BaseCard(g);
            if (g.Kind == DeviceKind.K02BS)
                return ReadK02BS(g, card, bt);

            BatteryResult r = null;
            DeviceMode mode = DeviceMode.Wireless24G;
            string detail = "";
            switch (g.Kind)
            {
                case DeviceKind.Mchose:
                    r = ReadMchoseRouted(g);
                    detail = "MCHOSE 私有协议 · Feature 0x11 / 0x06";
                    break;
                case DeviceKind.Jieli:
                    r = JieliReader.Read(g, WriteLog);
                    detail = "杰理 JL_RCSP · TLV 0x01";
                    break;
                case DeviceKind.Logitech:
                    r = ReadLogitechRouted(g, card);
                    detail = "罗技 HID++ 2.0";
                    break;
                case DeviceKind.Generic:
                    r = GenericBatteryReader.Read(g, WriteLog);
                    mode = DeviceMode.Hid;
                    detail = "标准 HID Battery Strength";
                    break;
            }
            if (r == null) r = BatteryResult.Fail("未知", "没有可用的读取方式", "");
            // 「是不是罗技」由设备类别显式传入，不再比较 detail 文案。
            ApplyMeasured(card, r, mode, detail, g.Kind == DeviceKind.Logitech);
            return card;
        }

        /// <summary>
        /// MCHOSE 路由：命中缓存就只跑命中的那个变体（Feature / V2），未命中才跑完整探测链。
        /// 判定只看 VID/PID；超时不做负缓存，保留原有的快速重试。
        /// </summary>
        private BatteryResult ReadMchoseRouted(HidGroup g)
        {
            string modelKey = ProtocolRouter.ModelKeyOf(g);
            int firmware = ProtocolRouter.FirmwareHint(g);
            ProbeRecord rec = _router.Find(modelKey);

            if (_router.IsBlocked(modelKey, firmware))
                return BatteryResult.NotSupported("MCHOSE 私有协议", "该型号已探测为不支持（缓存有效期内不再探测）", "");

            if (_router.IsUsable(rec, firmware))
            {
                BatteryResult cached = MchoseReader.ReadVariant(g, rec.Protocol, WriteLog);
                if (cached != null && cached.Ok) { _router.NoteHealthy(modelKey); return cached; }
                _router.NoteTimeout(modelKey);
                if (!_router.CanProbe(modelKey))
                    return cached != null ? cached : BatteryResult.Fail("MCHOSE 私有协议", "读取失败", "");
            }
            else if (rec != null && !_router.CanProbe(modelKey))
            {
                return BatteryResult.Fail("MCHOSE 私有协议", "探测间隔未到，稍后重试", "");
            }

            _router.NoteProbeAttempt(modelKey);
            ProtocolKind used;
            BatteryResult r = MchoseReader.ReadProbe(g, WriteLog, out used);
            if (r != null && r.Ok) _router.RecordSuccess(modelKey, used, ProbeValueKind.Percentage, 0, firmware, -1);
            else if (r != null && r.Unsupported) _router.RecordUnsupported(modelKey, firmware);
            else _router.NoteTimeout(modelKey);
            return r;
        }

        /// <summary>取（或建）某台设备的 GPW 滤波状态；只存内存。</summary>
        private GpwFilterState GetGpwState(string key)
        {
            GpwFilterState st;
            if (!_gpwStates.TryGetValue(key, out st))
            {
                st = new GpwFilterState();
                _gpwStates[key] = st;
            }
            return st;
        }

        /// <summary>
        /// 罗技路由：按 VID=0x046D + 接口长度选路；缓存记录命中类型（百分比/电压）与设备索引。
        /// 设备索引只存内存，不落盘（它是本次连接里的寻址方式，不是身份）。
        /// </summary>
        private BatteryResult ReadLogitechRouted(HidGroup g, DeviceCardModel card)
        {
            string modelKey = ProtocolRouter.ModelKeyOf(g);
            int firmware = ProtocolRouter.FirmwareHint(g);
            ProbeRecord rec = _router.Find(modelKey);

            // 设备自己推来的电压（0x1001 通知）优先：命中时本轮一个请求都不发。
            int passiveMv;
            bool? passiveCharging;
            if (TryGetPassiveVoltage(out passiveMv, out passiveCharging))
            {
                BatteryResult pushed = BatteryResult.Fail("罗技 HID++ 2.0（设备推送）", "设备主动上报电压，本轮未发请求", "");
                pushed.HasVoltage = true;
                pushed.VoltageMv = passiveMv;
                // 充电标志来自帧里的状态位：缺了它就只能在放电口径下换算，插着电会算出错值。
                pushed.Charging = passiveCharging;
                // 被动帧里没有 PID：优先用本会话已读到的；一次都没有过时补读一次，
                // 否则充电期间全靠推送、永远读不到 PID，会一直退回通用曲线。
                int modelId = _router.GetCachedModelId(modelKey);
                if (modelId <= 0)
                {
                    int idx = rec != null && rec.DeviceIndex > 0 ? rec.DeviceIndex : _router.GetCachedDeviceIndex(modelKey);
                    if (idx > 0 && idx <= 6) modelId = ResolveModelId(g, idx, modelKey);
                }
                pushed.ModelId = modelId;
                _router.NoteHealthy(modelKey);
                return pushed;
            }

            if (_router.IsBlocked(modelKey, firmware))
            {
                card.RouteUnsupported = true;
                return BatteryResult.NotSupported("罗技 HID++ 2.0", "该型号已探测为不支持（缓存有效期内不再探测）", "");
            }

            if (_router.IsUsable(rec, firmware))
            {
                // 设备槽位优先用探测记录里持久化的那个：只存在内存里的槽位重启后就没有了，
                // 退回 0xFF（接收器自身）只会读到“有人应答但没有电量”，两轮之后就翻成未连接。
                int deviceIndex = rec.DeviceIndex > 0 ? rec.DeviceIndex : _router.GetCachedDeviceIndex(modelKey);
                if (deviceIndex < 0) deviceIndex = LogitechReader.FindPresentDevice(g, WriteLog);
                if (deviceIndex < 0)
                {
                    deviceIndex = LogitechReader.DirectDeviceIndex;
                }
                else
                {
                    _router.SetCachedDeviceIndex(modelKey, deviceIndex);
                }
                // 特性号必须来自探测记录：IsUsable 已保证 FeatureId > 0。
                int featureId = rec.FeatureId;
                LogitechReader.Outcome cached = LogitechReader.ReadFeature(g, deviceIndex, featureId, WriteLog);
                if (cached != null && cached.Result != null && (cached.Result.Ok || cached.Result.HasVoltage))
                {
                    // 放在读电池成功之后：设备刚应答过，说明醒着，问 PID 不会额外吃一个超时。
                    cached.Result.ModelId = ResolveModelId(g, deviceIndex, modelKey);
                    _router.NoteHealthy(modelKey);
                    if (cached.Result.HasVoltage)
                    {
                        lock (_linkSync) { _linkGroup = g; }
                        _linkMonitorPending = true;
                    }
                    _router.RememberDeviceIndex(modelKey, deviceIndex);
                    return cached.Result;
                }
                _router.NoteTimeout(modelKey);
                if (!_router.CanProbe(modelKey))
                    return cached != null ? cached.Result : BatteryResult.Fail("罗技 HID++ 2.0", "读取失败", "");
            }
            else if (!_router.CanProbe(modelKey))
            {
                return BatteryResult.Fail("罗技 HID++ 2.0", "探测间隔未到，稍后重试", "");
            }
            else if (_router.ProbeCount(modelKey) >= ProtocolRouter.MaxProbesPerSession)
            {
                // 一次会话内只探测有限次数：接收器没配对、鼠标没插上时不发包，也不再拖慢刷新。
                return BatteryResult.Fail("罗技 HID++ 2.0", "探测次数已达上限，等待设备重新接入", "");
            }

            _router.NoteProbeAttempt(modelKey);
            LogitechReader.Outcome outcome = LogitechReader.Probe(g, WriteLog);
            if (outcome == null || outcome.Result == null)
                return BatteryResult.Fail("罗技 HID++ 2.0", "没有可用的 HID++ 接口", "");

            if (outcome.Result.Ok || outcome.Result.HasVoltage)
            {
                outcome.Result.ModelId = ResolveModelId(g, outcome.DeviceIndex, modelKey);
                _router.SetCachedDeviceIndex(modelKey, outcome.DeviceIndex);
                _router.ResetNoBatteryStrike(modelKey);
                _router.RecordSuccess(modelKey, outcome.Protocol, outcome.Kind, outcome.FeatureId, firmware, outcome.DeviceIndex);
                if (outcome.Protocol == ProtocolKind.LogitechVoltage)
                {
                    // 记住电压特征索引，监听线程据此认出设备主动推来的电压通知。
                    lock (_linkSync) { _linkFeatureIndex = outcome.FeatureId; _linkGroup = g; }
                    _linkMonitorPending = true;
                }
                return outcome.Result;
            }
            if (outcome.Answered)
            {
                // 设备明确回答“没有这些电池特性”。要连续两轮都这样才写负缓存：
                // 冷启动/有线切换的那几秒里，接收器会正常应答但特性表还没准备好。
                card.RouteUnsupported = true;
                int strikes = _router.BumpNoBatteryStrike(modelKey);
                if (strikes >= 2)
                {
                    _router.RecordUnsupported(modelKey, firmware);
                    WriteLog("罗技 " + modelKey + " 连续 " + strikes + " 轮确认没有电池特性，写入负缓存");
                }
            }
            else
            {
                _router.NoteTimeout(modelKey);
            }
            return outcome.Result;
        }

        /// <summary>
        /// 取设备 PID：优先用本会话已读到的，其次现读一次（每个会话每型号只读一次）。
        /// 0xFF 是接收器自身，读到的不是鼠标的 PID，直接跳过。
        /// </summary>
        private int ResolveModelId(HidGroup g, int deviceIndex, string modelKey)
        {
            int modelId = _router.GetCachedModelId(modelKey);
            if (modelId > 0) return modelId;
            if (deviceIndex <= 0 || deviceIndex > 6) return -1;
            modelId = LogitechReader.ReadModelId(g, (byte)deviceIndex, WriteLog);
            if (modelId > 0)
            {
                _router.SetCachedModelId(modelKey, modelId);
                WriteLog("罗技 " + modelKey + " 设备 PID = 0x" + modelId.ToString("X4"));
            }
            return modelId;
        }

        private void ApplyMeasured(DeviceCardModel card, BatteryResult r, DeviceMode mode, string detail, bool isLogitech)
        {
            string modeText = DeviceModes.Text(mode);
            card.Source = r.Source;
            card.Raw = r.Raw;
            card.ModeKind = mode;
            card.UsesDeviceCurve = false;
            if (r != null && r.HasVoltage && !r.Level.HasValue)
            {
                // 电压特征（0x1001）：换算成百分比，再走“已连接 + 有电量”的统一显示。
                // 充电时不再冻结数字：有设备模型就按 G HUB 的充电模型推进（见 GpwBattery.ChargeStep）。
                bool pendingVolt = false;
                if (!string.IsNullOrEmpty(card.DeviceKey))
                    Settings.UpdateLinkState(card.DeviceKey, true, out pendingVolt);
                card.Connected = true;
                card.LinkPending = false;
                card.CanGpwSetup = true;

                // 设备级曲线（G HUB 同源）：读到 PID 就用它标定的曲线，否则沿用通用锂电曲线。
                LogitechBatteryModel model = LogitechBatteryModel.For(r.ModelId);

                GpwConfig cfg;
                GpwFilterState st = GetGpwState(string.IsNullOrEmpty(card.DeviceKey) ? "GPW" : card.DeviceKey);
                bool charging;
                bool anomaly;
                bool deviceCurve;
                double smoothed;
                int level;
                string autoAdjustLog = null;
                // GPW 参数对象是共享引用：扫描线程改观测值/周期计数，写盘线程在 SyncRoot 里读它们。
                // 整段放在配置锁内执行，保证落盘看到的是自洽的一组值。
                lock (Settings.SyncRoot)
                {
                    cfg = Settings.GetGpwConfig();
                    level = GpwBattery.Feed(cfg, model, st, r.VoltageMv, r.Charging == true, DateTime.UtcNow,
                        out charging, out anomaly, out smoothed, out deviceCurve);

                    // 有设备曲线时锚点/自动校准都失去意义（曲线本身按这颗电池标定过），只保留观测值做诊断。
                    if (!deviceCurve)
                    {
                        double beforeMax = cfg.ObservedMaxMv;
                        int beforeSamples = cfg.Samples;
                        GpwBattery.Observe(cfg, st, r.VoltageMv, r.Charging == true, DateTime.UtcNow);
                        bool autoAdjusted = GpwBattery.TryAutoAdjust(cfg);
                        if (autoAdjusted)
                            autoAdjustLog = string.Format("GPW 满电锚点自动下调到 {0:0} mV（观测最高 {1:0} mV）", cfg.FullMv, cfg.ObservedMaxMv);
                        // 只在观测值真的变化、样本凑整、或发生自动下调时落盘，避免每次刷新都写 ini。
                        if (cfg.ObservedMaxMv > beforeMax || autoAdjusted || (cfg.Samples > beforeSamples && cfg.Samples % 10 == 0))
                            _gpwPersistPending = true;
                    }
                }
                if (autoAdjustLog != null) WriteLog(autoAdjustLog);
                card.UsesDeviceCurve = deviceCurve;
                string curveName = deviceCurve ? "设备曲线" : "通用曲线";

                card.Charging = charging;
                if (charging)
                {
                    // 充电时保留主数字并让它继续涨：有设备模型就走 G HUB 的充电模型
                    // （充电曲线 → 平台区时间表），没有模型仍维持旧行为（显示上次估算值）。
                    bool had = st != null && st.Displayed >= 0;
                    card.HasLevel = had;
                    card.Level = had ? (int?)st.Displayed : null;
                    card.LevelText = had ? st.Displayed + "%" : "—";
                    card.IsError = false;
                    card.StatusText = "充电中";
                    card.StatusLine = string.Format("HID++ 电压特征 · {0:0} mV · {1} · 充电模型", r.VoltageMv, curveName);
                    card.EstimateHint = had
                        ? (deviceCurve ? "充电中 · 按充电曲线推进" : "充电中 · 显示上次估算值")
                        : "充电中 · 等待充电读数";
                    card.Accent = had && st.Displayed < 30 ? Color.FromArgb(240, 68, 56) : card.ThemeColor;
                }
                else if (anomaly)
                {
                    card.HasLevel = true;
                    card.Level = 0;
                    card.LevelText = "0%";
                    card.IsError = true;
                    card.StatusText = "电压异常";
                    card.StatusLine = string.Format("HID++ 电压特征 · {0:0} mV 低于 3000 mV 下限", r.VoltageMv);
                    card.EstimateHint = "读数低于绝对下限，按 0% 显示";
                    card.Accent = Color.FromArgb(247, 144, 9);
                }
                else
                {
                    int shown = level < 0 ? 0 : level;
                    card.HasLevel = true;
                    card.Level = shown;
                    card.LevelText = shown + "%";
                    card.IsError = false;
                    card.StatusText = "已连接";
                    card.StatusLine = string.Format("HID++ 电压特征 · {0:0} mV · 平滑 {1:0} mV · {2}", r.VoltageMv, smoothed, curveName);
                    card.Accent = shown < 30 ? Color.FromArgb(240, 68, 56) : card.ThemeColor;
                    // 卡面上只留“电压”，校准建议只在真的可调时才提示一次；
                    // 观测最高/样本数这类诊断信息留给「电压设置」窗口。
                    int suggest = deviceCurve ? 0 : GpwBattery.SuggestFullMv(cfg);
                    card.EstimateHint = suggest > 0
                        ? string.Format("电压 {0:0} mV · 锚点可调到 {1} mV", r.VoltageMv, suggest)
                        : string.Format("电压 {0:0} mV", r.VoltageMv);
                    if (!string.IsNullOrEmpty(card.DeviceKey)) Settings.SetLastLevel(card.DeviceKey, shown);
                }
                card.Detail = detail + (string.IsNullOrEmpty(r.Detail) ? "" : " · " + r.Detail);
                return;
            }
            if (r != null && r.Ok && r.Level.HasValue)
            {
                if (!string.IsNullOrEmpty(card.DeviceKey))
                {
                    bool pending;
                    Settings.UpdateLinkState(card.DeviceKey, true, out pending);
                }
                card.Connected = true;
                card.LinkPending = false;
                card.HasLevel = true;
                card.Level = r.Level;
                card.LevelText = r.Level.Value + "%";
                card.Charging = r.Charging == true;
                card.StatusText = r.Charging == true ? "充电中" : (r.Charging == false ? "放电中" : "已读取");
                card.StatusLine = modeText + " 实测 · 刚刚";
                card.Detail = detail;
                card.Accent = r.Level.Value < 30 ? Color.FromArgb(240, 68, 56) : card.ThemeColor;
                if (!string.IsNullOrEmpty(card.DeviceKey)) Settings.SetLastLevel(card.DeviceKey, r.Level.Value);
            }
            else
            {
                int? last = string.IsNullOrEmpty(card.DeviceKey) ? null : Settings.GetLastLevel(card.DeviceKey);
                bool effective = false;
                bool pending = false;
                if (!string.IsNullOrEmpty(card.DeviceKey))
                    effective = Settings.UpdateLinkState(card.DeviceKey, false, out pending);

                // 罗技：接收器还在枚举里，就说明链路没被拔掉；鼠标休眠/关机只是没有数据。
                // 用被动监听得到的“最近活动”来判断是刚睡下还是彻底没动静，永远不标红色“未连接”。
                // 是否罗技由调用方按设备类别显式传入（isLogitech），不再比较 detail 文案。
                bool logitech = isLogitech;
                if (logitech)
                {
                    effective = true;
                    pending = false;
                }
                card.Connected = effective;
                card.LinkPending = pending;

                if (last.HasValue)
                {
                    card.HasLevel = true;
                    card.Level = last;
                    card.LevelText = last.Value + "%";
                    card.StatusText = logitech ? "休眠" : (effective ? "连接波动" : "未连接");
                    card.StatusLine = logitech ? LinkIdleText() : (effective ? "读取超时 · 10秒内自动重试" : "未连接 · 最后电量");
                    card.EstimateHint = "最后电量";
                    card.Detail = detail + (logitech ? " · 接收器在线，设备暂无数据" : " · 设备暂时无响应，显示最后读数");
                    card.IsError = false;
                    card.Accent = last.Value < 30 ? Color.FromArgb(240, 68, 56) : card.ThemeColor;
                }
                else
                {
                    card.HasLevel = false;
                    card.LevelText = "—";
                    card.StatusText = logitech ? "休眠" : (effective ? "读取中" : (r != null && r.Unsupported ? "未提供电量" : "未连接"));
                    card.StatusLine = logitech ? LinkIdleText() : (effective ? "读取超时 · 10秒内自动重试" : modeText + " 未连接");
                    card.Detail = detail + (r == null || string.IsNullOrEmpty(r.Detail) ? "" : " · " + r.Detail);
                    card.IsError = !effective && !logitech;
                    card.Accent = effective || logitech ? Color.FromArgb(247, 144, 9) : Color.FromArgb(152, 162, 179);
                }
            }
        }

        /// <summary>罗技“休眠”状态行：说明最后一次收到帧/读数是多久以前。</summary>
        private string LinkIdleText()
        {
            DateTime last = LinkLastActivityUtc;
            if (last == DateTime.MinValue) return "接收器在线 · 尚未收到设备数据";
            double minutes = (DateTime.UtcNow - last).TotalMinutes;
            if (minutes < 1.0) return "接收器在线 · 刚刚有数据";
            return string.Format("接收器在线 · 最后活动 {0:0} 分钟前", minutes);
        }

        /// <summary>
        /// 统一的蓝牙阶梯逻辑：校验上报值是否属于配置阶梯；主数字锁定蓝牙实测档位。
        /// </summary>
        private void ApplyBtEstimate(DeviceCardModel card, int reported, EstimateConfig cfg, DeviceMode modeKind, string detail)
        {
            string mode = DeviceModes.Text(modeKind);
            card.CanEstimate = true;
            card.EstimateEnabled = cfg.Enabled;
            card.ModeKind = modeKind;
            card.Detail = detail;
            card.Connected = true;
            card.LinkPending = false;
            card.HasLevel = true;
            card.Charging = false;
            card.EstimateInvalid = false;
            card.EstimateWarning = "";

            int level = reported;
            double used = 0;
            int next = 0;
            bool invalid = false;
            string reason = "";
            int projected = reported;

            if (cfg.Enabled)
                level = Settings.EstimateBt(card.DeviceKey, reported, out used, out next, out invalid, out reason, out projected);
            else
                Settings.SetLastLevel(card.DeviceKey, reported);

            card.Level = level;
            card.LevelText = level + "%";
            card.IsEstimated = cfg.Enabled && !invalid;
            card.EstimateInvalid = invalid;
            card.EstimateWarning = reason;

            if (invalid)
            {
                card.StatusText = "设置有误";
                card.StatusLine = string.Format("{0} · 蓝牙阶段 {1}% · 阶梯设置有误", mode, reported);
                card.EstimateHint = reason + "，请点右侧“设置”修正";
                card.Source = "蓝牙实测（阶梯校验失败）";
                card.Accent = level < 30 ? Color.FromArgb(240, 68, 56) : Color.FromArgb(247, 144, 9);
                return;
            }

            card.StatusText = "估算";
            card.StatusLine = string.Format("{0} · 蓝牙反馈 {1}%", mode, reported);

            if (cfg.Enabled)
            {
                card.EstimateHint = string.Format("蓝牙反馈电量{0}% · 已保持{1:0.#}小时", reported, used);
                RuntimeState hintState = Settings.GetRuntime(card.DeviceKey);
                if (modeKind == DeviceMode.Bluetooth && hintState.HoldFrozen)
                    card.EstimateHint += "（蓝牙模式下已冻结）";
                card.Source = "蓝牙阶梯时间推算";
                card.Accent = level < 30 ? Color.FromArgb(240, 68, 56) : card.ThemeColor;

                if (modeKind == DeviceMode.Dual)
                {
                    RuntimeState st = Settings.GetRuntime(card.DeviceKey);
                    st.HasLastDual = true;
                    st.LastDualLevel = level;
                    st.LastDualReported = reported;
                    st.LastDualHeldHours = used;
                    st.Frozen = false;
                    // 双模下每次刷新都会更新快照：只在内存改，由合并写统一落盘。
                    Settings.SaveDeferred();
                }
            }
            else
            {
                card.EstimateHint = "蓝牙阶梯电量（估算已关闭）";
                card.Source = "Windows 蓝牙";
                card.Accent = level < 30 ? Color.FromArgb(240, 68, 56) : card.ThemeColor;
            }
        }

        private void RequestRecheck(int ms)
        {
            if (ms < 200) ms = 200;
            if (_recheckMs == 0 || ms < _recheckMs) _recheckMs = ms;
        }

        /// <summary>
        /// 重新进入双模后的 3 秒等待期间，先显示上一次双模/最后读数。
        /// </summary>
        private DeviceCardModel ShowK02BSSnapshot(DeviceCardModel card, EstimateConfig cfg, RuntimeState st,
            DeviceMode modeKind, bool connected, bool pending)
        {
            string mode = DeviceModes.Text(modeKind);
            int? last = Settings.GetLastLevel("K02BS");
            bool has = false;
            int level = 0;
            int reported = 0;
            double hours = 0;
            if (st.HasLastDual)
            {
                has = true; level = st.LastDualLevel; reported = st.LastDualReported; hours = st.LastDualHeldHours;
            }
            else if (last.HasValue)
            {
                has = true; level = last.Value; reported = last.Value; hours = 0;
            }

            card.CanEstimate = true;
            card.EstimateEnabled = cfg.Enabled;
            card.HasLevel = has;
            card.Level = has ? (int?)level : null;
            card.LevelText = has ? level + "%" : "—";
            card.Charging = false;
            card.IsEstimated = false;
            card.EstimateInvalid = false;
            card.EstimateWarning = "";
            card.Connected = connected;
            card.LinkPending = pending;
            card.ModeKind = modeKind;
            card.StatusText = "等待蓝牙";
            card.StatusLine = mode + " · 3秒后更新蓝牙";
            card.EstimateHint = has
                ? string.Format("蓝牙反馈电量{0}% · 已保持{1:0.#}小时", reported, hours)
                : "等待蓝牙反馈";
            if (st.HoldFrozen && has) card.EstimateHint += "（蓝牙模式下已冻结）";
            card.Detail = "模式切换，3秒后读取一次蓝牙电量";
            card.Source = "等待蓝牙反馈";
            card.Accent = has ? (level < 30 ? Color.FromArgb(240, 68, 56) : card.ThemeColor) : Color.FromArgb(152, 162, 179);
            return card;
        }

        private DeviceCardModel ReadK02BS(HidGroup g, DeviceCardModel card, List<BtBatteryInfo> bt)
        {
            BtBatteryInfo b = FindBt(bt, "K02BS");
            // HFP 电量只在“已经确认连着”时用来显示数值；它本身不是连接证据
            // （设备断开后 Windows 仍会保留旧的电量属性，实测关机状态下照样读到 80%）。
            bool hasBtLevel = b != null && b.Level.HasValue && b.Level.Value > 0;
            AudioLinkInfo link = AudioLink.IsK02BSLinked();

            // 蓝牙侧两路独立证据：ff=3/5 端点激活，或 bthprops 的 fConnected。
            int api = BluetoothLink.QueryConnected("K02BS");
            bool btLinked = link.BluetoothLinked || (api == 1);
            K02BSLinkState state = K02BSLinkJudge.Decide(link.DonglePresent, btLinked);
            WriteLog("K02BS 端点: " + link.Detail
                + " ; 蓝牙API=" + (api < 0 ? "不可用" : (api == 1 ? "已连接" : "未连接"))
                + " ; HFP电量=" + (hasBtLevel ? b.Level.Value + "%" : "-")
                + " ; 判定=" + K02BSLinkJudge.ModeText(state));

            EstimateConfig cfg = Settings.GetEstimateConfig("K02BS");
            card.CanEstimate = true;
            card.EstimateEnabled = cfg.Enabled;

            // 阶梯计时只在“确认蓝牙连着”时走：关机/未确认期间暂停，重连时把暂停时长补回去。
            // 否则关机一夜后再开机，主数字会按墙钟白白掉几格（实测 11.7 小时掉 4%）。
            if (state == K02BSLinkState.Dual || state == K02BSLinkState.Bluetooth)
                Settings.ResumeLadder("K02BS");
            else
                Settings.PauseLadder("K02BS");

            // 只有接收器在线时是否算“已连接”，取决于用户的取舍（默认不算，见 K02BSLinkJudge）。
            bool physical = K02BSLinkJudge.CountsAsConnected(state);
            bool pending;
            bool effective = Settings.UpdateLinkState("K02BS", physical, out pending);

            string mode = K02BSLinkJudge.ModeText(state);
            DeviceMode modeKind = DeviceModes.FromLinkState(state);
            RuntimeState st = Settings.GetRuntime("K02BS");
            // 落盘仍是中文文案（旧配置可读）；是否“换了模式”按枚举判断，不再比中文字符串。
            if (DeviceModes.Parse(st.LastMode, DeviceMode.Unknown) != modeKind)
            {
                st.LastMode = mode;
                st.ModeSinceUtc = DateTime.UtcNow;
                st.ModeCheckDone = false;
                Settings.SaveDeferred();
            }
            double modeElapsed = (DateTime.UtcNow - st.ModeSinceUtc).TotalSeconds;
            if (modeElapsed < 0) modeElapsed = 0;

            // 只有重新进入“双模”时才做 3 秒补读；仅蓝牙模式不再补读/不再冻结显示。
            bool trackMode = cfg.Enabled && modeKind == DeviceMode.Dual;
            bool waiting3s = trackMode && !st.ModeCheckDone && modeElapsed < 3.0;
            if (waiting3s)
            {
                RequestRecheck((int)Math.Max(200, (3.0 - modeElapsed) * 1000.0));
                return ShowK02BSSnapshot(card, cfg, st, modeKind, effective, pending);
            }
            if (trackMode && !st.ModeCheckDone && modeElapsed >= 3.0)
            {
                st.ModeCheckDone = true;
                Settings.SaveDeferred();
            }

            if (cfg.Enabled && modeKind == DeviceMode.Bluetooth)
            {
                if (!st.HoldFrozen)
                {
                    double held = 0;
                    if (st.HasBtStage && st.BtStageUtc != DateTime.MinValue)
                    {
                        held = (DateTime.UtcNow - st.BtStageUtc).TotalHours;
                        if (held < 0) held = 0;
                    }
                    st.HoldFrozen = true;
                    st.FrozenHeldHours = held;
                    Settings.SaveDeferred();
                }
                st.ModeCheckDone = true;
            }

            // 只有蓝牙链路确实通（端点激活或 fConnected）时才采用 HFP 电量；
            // 否则那只是断开后残留的旧属性。
            if (hasBtLevel && (state == K02BSLinkState.Dual || state == K02BSLinkState.Bluetooth))
            {
                if (modeKind == DeviceMode.Dual && st.HoldFrozen)
                {
                    if (st.HasBtStage && st.BtStage == b.Level.Value)
                    {
                        // 双模恢复且阶梯未变：从冻结的保持时间继续，而不是把
                        // 蓝牙模式经过的时间也算进去。
                        st.BtStageUtc = DateTime.UtcNow.AddHours(-Math.Max(0, st.FrozenHeldHours));
                    }
                    st.HoldFrozen = false;
                    Settings.SaveDeferred();
                }
                st.Frozen = false;
                string detail = "Windows 蓝牙 HFP" + (link.DonglePresent ? " · 2.4G 接收器在线" : "");
                ApplyBtEstimate(card, b.Level.Value, cfg, modeKind, detail);
                card.Connected = effective;
                card.LinkPending = pending;
                return card;
            }

            if (state == K02BSLinkState.DongleOnly)
            {
                // 先尝试厂商报文（当前固件没有电量，但保留未来兼容）
                BatteryResult r = ActionsReader.Read(g, WriteLog);
                if (r != null && r.Ok && r.Level.HasValue)
                {
                    ApplyMeasured(card, r, DeviceMode.Wireless24G, "Actions 厂商报文", false);
                    return card;
                }

                int? lastDongle = Settings.GetLastLevel("K02BS");
                card.ModeKind = DeviceMode.Wireless24G;
                card.HasLevel = lastDongle.HasValue;
                if (lastDongle.HasValue) { card.Level = lastDongle; card.LevelText = lastDongle.Value + "%"; }
                else card.LevelText = "—";

                // 这一档“没有任何正向连接证据”，不走 90 秒断开宽限
                // （那段宽限是给“刚刚还在、现在读不到”用的；这里从一开始就没读到）。
                card.Connected = false;
                card.LinkPending = false;
                if (effective) Settings.MarkDisconnected("K02BS");
                card.StatusText = "未确认";
                card.StatusLine = "接收器在线 · 耳机状态未确认";
                card.EstimateHint = lastDongle.HasValue ? "最后电量" : "";
                card.Detail = "2.4G 链路不回报连接状态；蓝牙连上后才能确认真实电量";
                card.IsError = false;
                card.Accent = lastDongle.HasValue
                    ? (lastDongle.Value < 30 ? Color.FromArgb(240, 68, 56) : Color.FromArgb(152, 162, 179))
                    : Color.FromArgb(152, 162, 179);
                card.Source = "2.4G 音频端点（接收器在线）";
                return card;
            }

            int? last = Settings.GetLastLevel("K02BS");
            if (state == K02BSLinkState.Bluetooth || state == K02BSLinkState.Dual)
            {
                card.ModeKind = DeviceMode.Bluetooth;
                card.Connected = effective;
                card.LinkPending = pending;
                card.HasLevel = last.HasValue;
                if (last.HasValue) { card.Level = last; card.LevelText = last.Value + "%"; }
                else card.LevelText = "—";
                card.StatusText = "蓝牙已连接";
                card.StatusLine = "蓝牙已连接 · 未上报电量";
                card.EstimateHint = last.HasValue ? "最后电量" : "等待蓝牙反馈";
                if (st.HoldFrozen) card.EstimateHint += "（蓝牙模式下已冻结）";
                card.Detail = "耳机已通过蓝牙连接，但 Windows 没有收到 HFP 电量";
                card.Source = "Windows 蓝牙";
                card.Accent = last.HasValue ? (last.Value < 30 ? Color.FromArgb(240, 68, 56) : card.ThemeColor) : Color.FromArgb(152, 162, 179);
                return card;
            }

            if (effective)
            {
                // 10 秒冗余窗口：短暂断连时先保持“已连接”，等重连或超时确认。
                card.ModeKind = DeviceMode.Transition;
                card.Connected = true;
                card.LinkPending = true;
                card.HasLevel = last.HasValue;
                if (last.HasValue) { card.Level = last; card.LevelText = last.Value + "%"; }
                else card.LevelText = "—";
                card.StatusText = "连接波动";
                card.StatusLine = "连接中断 · 10秒内自动重试";
                card.EstimateHint = last.HasValue ? "最后电量" : "";
                card.Detail = "短暂断连，超过10秒才会正式标记未连接";
                card.Source = "2.4G / 蓝牙链路检测";
                card.Accent = last.HasValue ? (last.Value < 30 ? Color.FromArgb(240, 68, 56) : card.ThemeColor) : Color.FromArgb(247, 144, 9);
                return card;
            }

            card.ModeKind = DeviceMode.Disconnected;
            card.Connected = false;
            card.LinkPending = false;
            card.HasLevel = last.HasValue;
            if (last.HasValue) { card.Level = last; card.LevelText = last.Value + "%"; }
            else card.LevelText = "—";
            card.StatusText = "未连接";
            card.StatusLine = last.HasValue ? "未连接 · 最后电量" : "接收器未检测到，蓝牙也未连接";
            card.EstimateHint = last.HasValue ? "最后电量" : "";
            card.Detail = "耳机可能关机、接收器被拔掉，或蓝牙已断开";
            card.Source = "音频端点 / 蓝牙链路检测";
            card.Accent = last.HasValue ? (last.Value < 30 ? Color.FromArgb(240, 68, 56) : card.ThemeColor) : Color.FromArgb(152, 162, 179);
            return card;
        }

        private static string CleanBtName(string name)
        {
            if (string.IsNullOrEmpty(name)) return "";
            string s = name;
            string[] cuts = new string[] {
                " Hands-Free AG Audio", " Hands-Free", " Stereo", " 免提", " 立体声",
                " (Hands-Free)", "（免提）", " (Stereo)", "（立体声）"
            };
            for (int i = 0; i < cuts.Length; i++)
            {
                int p = s.IndexOf(cuts[i], StringComparison.OrdinalIgnoreCase);
                if (p > 0) s = s.Substring(0, p);
            }
            int paren = s.IndexOf(" (");
            if (paren > 0) s = s.Substring(0, paren);
            return s.Trim();
        }

        public static Color ColorForLevel(int level)
        {
            if (level >= 60) return Color.FromArgb(18, 183, 106);
            if (level >= 30) return Color.FromArgb(247, 144, 9);
            return Color.FromArgb(240, 68, 56);
        }

        public BatteryResult ReadInterface(HidInterfaceInfo info)
        {
            WriteLog(string.Format("调试读取: {0} {1} UP=0x{2:X4} {3}", info.Product, info.VidPid, info.UsagePage, info.ReportText));
            HidGroup g = new HidGroup();
            g.Vid = info.Vid; g.Pid = info.Pid; g.Product = info.Product; g.Manufacturer = info.Manufacturer;
            g.Interfaces.Add(info);
            if (info.Vid == 0x3837) { g.Kind = DeviceKind.Mchose; return MchoseReader.Read(g, WriteLog); }
            if (info.Vid == 0x10D6 && info.Pid == 0x4801) { g.Kind = DeviceKind.K02BS; return ActionsReader.Read(g, WriteLog); }
            if (info.Vid == 0x3654 || info.Vid == 0x4C4A) { g.Kind = DeviceKind.Jieli; return JieliReader.Read(g, WriteLog); }
            BatteryResult r = GenericBatteryReader.ReadInterface(info, WriteLog);
            if (r != null && r.Ok) return r;
            BatteryResult logi = LogitechReader.Read(g, WriteLog);
            if (logi != null && logi.Ok) return logi;
            return r != null ? r : BatteryResult.Fail("调试", "该接口没有匹配的读取方式", "");
        }
    }
}
