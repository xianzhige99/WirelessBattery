using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading;
using System.Windows.Forms;

namespace WirelessBattery
{
    public class TrayContext : ApplicationContext
    {
        public readonly AppSettings Settings;
        private readonly BatteryService _service;
        private TrayManager _tray;
        private readonly Control _marshal = new Control();
        private readonly EventWaitHandle _showEvent;
        private readonly EventWaitHandle _settingsEvent;
        private readonly bool _singleInstanceOk;
        private readonly bool _startHidden;
        private System.Windows.Forms.Timer _timer;
        private System.Windows.Forms.Timer _trayRetry;
        private System.Windows.Forms.Timer _cleanupTimer;
        private System.Windows.Forms.Timer _recheckTimer;
        private System.Windows.Forms.Timer _modeTimer;
        private System.Windows.Forms.Timer _flushTimer;
        // 唤醒/解锁/设备插拔后的“防抖立即刷新”共用的一个一次性定时器（500ms）。
        private System.Windows.Forms.Timer _quickTimer;
        private MainForm _form;
        private ScanResult _lastResult;
        private bool _busy;
        private bool _settingsOpen;
        // 上次生效的勾选集合（型号级键），用于在设置保存后判断谁被取消/重新勾选。
        private HashSet<string> _enabledSnapshot = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        private int _trayAttempts;
        private string _autoStartText = "";
        private volatile bool _exit;

        public bool Exiting { get { return _exit; } }
        public bool TrayAvailable { get { return _tray != null; } }

        public string TrayStatusText
        {
            get
            {
                if (_tray != null) return "托盘图标已就绪";
                if (Elevation.NeedsElevation()) return "托盘需要管理员权限，请退出后以管理员身份运行";
                return "托盘暂不可用";
            }
        }

        /// <summary>
        /// 状态栏里除托盘状态之外的两段附加信息：单实例保护降级提示 + 自启入口审计结论。
        /// 两者都为空时返回空串，由界面决定是否拼接。
        /// </summary>
        public string StatusExtraText
        {
            get
            {
                string text = _autoStartText;
                if (!_singleInstanceOk)
                {
                    text = string.IsNullOrEmpty(text) ? "未启用单实例保护" : "未启用单实例保护 · " + text;
                }
                return text;
            }
        }

        public TrayContext(bool startHidden, EventWaitHandle showEvent, EventWaitHandle settingsEvent, bool openSettings, bool singleInstanceOk)
        {
            _marshal.CreateControl();
            _showEvent = showEvent;
            _settingsEvent = settingsEvent;
            _singleInstanceOk = singleInstanceOk;
            _startHidden = startHidden;
            if (_showEvent != null || _settingsEvent != null)
            {
                // 一个常驻线程同时等“显示窗口”和“打开设置”两个命名事件，
                // 收到后一律回界面线程处理（不在这里碰任何控件）。
                WaitHandle[] handles = BuildWaitHandles();
                Thread waiter = new Thread(delegate ()
                {
                    while (!_exit)
                    {
                        int index;
                        try { index = WaitHandle.WaitAny(handles, 1000); }
                        catch { break; }
                        if (index == WaitHandle.WaitTimeout) continue;
                        try
                        {
                            if (_settingsEvent != null && index < handles.Length && handles[index] == _settingsEvent)
                                _marshal.BeginInvoke(new Action(ShowSettingsFromIpc));
                            else
                                _marshal.BeginInvoke(new Action(ShowMain));
                        }
                        catch { }
                    }
                });
                waiter.IsBackground = true;
                waiter.Start();
            }
            Settings = AppSettings.Load();
            _service = new BatteryService(Settings);
            FillEnabledSnapshot();

            // F6：系统唤醒 / 解锁后立即刷新（不用等下一个刷新间隔）。
            // SystemEvents 的回调在它自己的隐藏窗口线程上，统一由 PostQuickRefresh 转回界面线程。
            try
            {
                Microsoft.Win32.SystemEvents.PowerModeChanged += OnPowerModeChanged;
                Microsoft.Win32.SystemEvents.SessionSwitch += OnSessionSwitch;
            }
            catch { }

            // 先用上次保存的电量把卡片/托盘画出来，避免首轮读取（尤其 MCHOSE
            // 休眠重试）期间卡片缺失。后台扫描完成后会原地刷新。
            _lastResult = Settings.BuildCachedResult();

            TrayProbe.CleanupStale();
            _cleanupTimer = new System.Windows.Forms.Timer();
            _cleanupTimer.Interval = 4000;
            _cleanupTimer.Tick += delegate
            {
                TrayProbe.CleanupStale();
                if (_cleanupTimer != null)
                {
                    _cleanupTimer.Stop();
                    _cleanupTimer.Dispose();
                    _cleanupTimer = null;
                }
            };
            _cleanupTimer.Start();

            TryInitTray();

            _timer = new System.Windows.Forms.Timer();
            _timer.Interval = Math.Max(30, Settings.IntervalSeconds) * 1000;
            _timer.Tick += delegate { Refresh(); };
            _timer.Start();

            // 运行时状态（最后电量、连接状态、双模快照）改了只标脏，
            // 由这个定时器合并成一次整文件写；退出时再冲一次，避免刷新一轮写几次 ini。
            _flushTimer = new System.Windows.Forms.Timer();
            _flushTimer.Interval = 20000;
            _flushTimer.Tick += delegate { Settings.Flush(); };
            _flushTimer.Start();

            // 每次启动都后台核对一遍自启入口（计划任务/启动文件夹/vbs/注册表）是否仍
            // 指向当前 exe，不匹配就按现有优先级顺序静默重写；结果只呈现到状态栏。
            ThreadPool.QueueUserWorkItem(delegate { AuditAutoStart(); });

            if (!startHidden) ShowMain();
            if (_tray == null) StartTrayRetry();

            if (openSettings) ScheduleOpenSettings();

            Refresh();
        }

        private bool TryInitTray()
        {
            if (_tray != null) return true;
            if (_exit) return false;
            bool probe = false;
            try { probe = TrayProbe.Test(_marshal.Handle); }
            catch { }
            if (!probe) return false;
            try
            {
                _tray = new TrayManager(Settings, OnTrayLeftClick, ShowMain, Refresh, ShowSettings, OpenReleasesPage, Exit);
                if (_lastResult != null) _tray.Update(_lastResult.Cards);
                return true;
            }
            catch
            {
                _tray = null;
                return false;
            }
        }

        private void StartTrayRetry()
        {
            if (_trayRetry != null || _exit) return;
            _trayAttempts = 0;
            _trayRetry = new System.Windows.Forms.Timer();
            _trayRetry.Interval = 1500;
            _trayRetry.Tick += delegate
            {
                _trayAttempts++;
                if (TryInitTray())
                {
                    _trayRetry.Stop();
                    _trayRetry.Dispose();
                    _trayRetry = null;
                    if (_lastResult != null && _tray != null) _tray.Update(_lastResult.Cards);
                    return;
                }
                if (_trayAttempts >= 20)
                {
                    _trayRetry.Stop();
                    _trayRetry.Dispose();
                    _trayRetry = null;
                    if (_startHidden && (_form == null || !_form.Visible))
                    {
                        ShowMain();
                        if (_form != null) _form.WindowState = FormWindowState.Minimized;
                    }
                    ShowStatus("系统托盘不可用，已最小化到任务栏；稍后会自动重试");
                }
            };
            _trayRetry.Start();
        }

        private WaitHandle[] BuildWaitHandles()
        {
            if (_showEvent != null && _settingsEvent != null)
                return new WaitHandle[] { _showEvent, _settingsEvent };
            if (_showEvent != null) return new WaitHandle[] { _showEvent };
            if (_settingsEvent != null) return new WaitHandle[] { _settingsEvent };
            return new WaitHandle[0];
        }

        /// <summary>
        /// 后台线程：核对自启入口是否仍指向当前 exe，必要时按现有优先级顺序静默重写。
        /// 异常一律吞掉（不得影响电量读取），结论回界面线程后再写进状态栏。
        /// </summary>
        private void AuditAutoStart()
        {
            AppSettings.AutoStartState state;
            try { state = Settings.AuditAutoStart(); }
            catch { state = AppSettings.AutoStartState.Failed; }
            try
            {
                if (_marshal.IsHandleCreated)
                    _marshal.BeginInvoke(new Action(delegate { ApplyAutoStartAudit(state); }));
            }
            catch { }
        }

        private void ApplyAutoStartAudit(AppSettings.AutoStartState state)
        {
            _autoStartText = DescribeAutoStart(state);
            if (_form != null && !_form.IsDisposed) _form.RefreshStatus();
        }

        private static string DescribeAutoStart(AppSettings.AutoStartState state)
        {
            switch (state)
            {
                case AppSettings.AutoStartState.Disabled: return "未开启开机自启";
                case AppSettings.AutoStartState.OkTask: return "自启正常（计划任务）";
                case AppSettings.AutoStartState.OkStartupFolder: return "自启正常（启动文件夹）";
                case AppSettings.AutoStartState.OkVbs: return "自启正常（VBS）";
                case AppSettings.AutoStartState.OkRun: return "自启正常（注册表）";
                case AppSettings.AutoStartState.RepairedTask: return "自启已修复（计划任务）";
                case AppSettings.AutoStartState.RepairedStartupFolder: return "自启已修复（启动文件夹）";
                case AppSettings.AutoStartState.RepairedVbs: return "自启已修复（VBS）";
                case AppSettings.AutoStartState.RepairedRun: return "自启已修复（注册表）";
                case AppSettings.AutoStartState.Failed: return "自启修复失败，可在设置里重试";
                default: return "";
            }
        }

        private void ScheduleOpenSettings()
        {
            System.Windows.Forms.Timer t = new System.Windows.Forms.Timer();
            t.Interval = 350;
            t.Tick += delegate
            {
                t.Stop();
                t.Dispose();
                if (!_exit) ShowSettings();
            };
            t.Start();
        }

        public void ShowMain()
        {
            if (_exit) return;
            bool created = false;
            if (_form == null || _form.IsDisposed)
            {
                _form = new MainForm(this, Settings);
                created = true;
            }
            _form.Show();
            if (_form.WindowState == FormWindowState.Minimized) _form.WindowState = FormWindowState.Normal;
            _form.Activate();
            _form.BringToFront();
            if (created && _lastResult != null) _form.UpdateCards(_lastResult);
        }

        /// <summary>
        /// 系统报告 HID/音频设备节点变化（插拔、配对）：清空型号级探测缓存（让下一次刷新重新探测，
        /// 而不是继续用旧的“未识别”结论），并防抖 500ms 后立即刷新一次（F6）。
        /// 由主窗体在界面线程调用；一次插拔会连发多条节点变化消息，由防抖合并成一次扫描。
        /// </summary>
        public void OnDeviceNodesChanged()
        {
            if (_exit) return;
            try { _service.InvalidateProbes(); }
            catch { }
            PostQuickRefresh();
        }

        // ---------------- F6：唤醒 / 解锁 / 插拔后立即刷新 ----------------

        private void OnPowerModeChanged(object sender, Microsoft.Win32.PowerModeChangedEventArgs e)
        {
            if (e.Mode == Microsoft.Win32.PowerModes.Resume) PostQuickRefresh();
        }

        private void OnSessionSwitch(object sender, Microsoft.Win32.SessionSwitchEventArgs e)
        {
            if (e.Reason == Microsoft.Win32.SessionSwitchReason.SessionUnlock) PostQuickRefresh();
        }

        /// <summary>把“立即刷新”请求转到界面线程（SystemEvents 回调不在界面线程）。</summary>
        private void PostQuickRefresh()
        {
            if (_exit) return;
            try
            {
                if (_marshal.InvokeRequired)
                {
                    _marshal.BeginInvoke(new Action(PostQuickRefresh));
                    return;
                }
                ScheduleQuickRefresh();
            }
            catch { }
        }

        /// <summary>
        /// 500ms 防抖后刷新：同一个 _quickTimer 被重复触发时只重新计时，不再新建；
        /// 触发后自己停掉并置空，不常驻、不轮询。
        /// </summary>
        private void ScheduleQuickRefresh()
        {
            if (_exit) return;
            if (_quickTimer == null)
            {
                _quickTimer = new System.Windows.Forms.Timer();
                _quickTimer.Interval = 500;
                _quickTimer.Tick += delegate
                {
                    if (_quickTimer != null)
                    {
                        _quickTimer.Stop();
                        _quickTimer.Dispose();
                        _quickTimer = null;
                    }
                    Refresh();
                };
            }
            else
            {
                _quickTimer.Stop();
            }
            _quickTimer.Start();
        }

        /// <summary>F23：用系统默认浏览器打开发布页；程序自身不联网（README「隐私」有说明）。</summary>
        private void OpenReleasesPage()
        {
            try { Process.Start(AppSettings.ReleasesUrl); }
            catch { }
        }

        /// <summary>托盘图标左键单击（含双击）：按设置 打开主界面 / 打开设置 / 立即刷新（F24）。</summary>
        private void OnTrayLeftClick()
        {
            if (_exit) return;
            switch (Settings.TrayLeftClick)
            {
                case TrayClickAction.OpenSettings:
                    ShowSettingsFromIpc();
                    break;
                case TrayClickAction.RefreshNow:
                    Refresh();
                    break;
                default:
                    ShowMain();
                    break;
            }
        }

        // ---------------- F1：低电量提醒（35% 起每 5% 一档；三档提醒方式 + 全屏自动静默） ----------------

        /// <summary>
        /// 每轮扫描结果出来后评估各设备的低电量提醒。只在“到档”的那一轮动作一次：
        ///   · 起始阈值默认 35%，可按设备覆盖（F9：跟随全局 / 静音 / 5..35；静音的设备直接跳过）；
        ///   · 充电中 → 重新上膛（state=0），不提醒；
        ///   · 未连接 / 没有电量 / 阶梯设置有误 / 电压异常 → 不评估；
        ///   · 命中一档：系统通知档且未全屏静默 → 弹一条系统气泡并记账；
        ///               仅托盘图标档 → 静默记账（靠图标颜色/数字），不弹；
        ///               全屏自动静默命中（或托盘不可用）→ 暂不记账，退出全屏后的下一轮刷新补发一条当前电量。
        /// </summary>
        private void EvaluateLowAlerts(List<DeviceCardModel> cards)
        {
            AlertMode mode = Settings.LowAlertMode;
            if (mode == AlertMode.Off || cards == null) return;
            for (int i = 0; i < cards.Count; i++)
            {
                DeviceCardModel c = cards[i];
                if (c == null || string.IsNullOrEmpty(c.DeviceKey)) continue;
                if (!c.Connected || !c.HasLevel || !c.Level.HasValue) continue;
                if (c.EstimateInvalid || c.IsError) continue;
                int level = c.Level.Value;
                int? perDevice = Settings.GetAlertThreshold(c.DeviceKey);
                if (perDevice.HasValue && perDevice.Value <= 0) continue;          // F9：该设备静音
                int threshold = perDevice.HasValue ? perDevice.Value : LowBatteryAlert.StartPercent;
                int fireLevel = -1;
                lock (Settings.SyncRoot)
                {
                    RuntimeState st = Settings.GetRuntime(c.DeviceKey);
                    if (c.Charging)
                    {
                        if (st.LowAlertStep != 0) { st.LowAlertStep = 0; Settings.SaveDeferred(); }
                        continue;
                    }
                    int newState;
                    if (!LowBatteryAlert.Evaluate(level, st.LowAlertStep, threshold, out newState))
                    {
                        if (newState != st.LowAlertStep) { st.LowAlertStep = newState; Settings.SaveDeferred(); }
                        continue;
                    }
                    bool fullscreen = mode == AlertMode.Notify && Settings.LowAlertSilentFullscreen
                        && FullscreenDetector.IsForegroundFullscreen();
                    bool willToast = _tray != null && LowBatteryAlert.ShouldToast(mode, Settings.LowAlertSilentFullscreen, fullscreen);
                    if (willToast)
                    {
                        st.LowAlertStep = newState;
                        Settings.SaveDeferred();
                        fireLevel = level;
                    }
                    else if (mode != AlertMode.Notify)
                    {
                        // 仅托盘图标：静默记账，切回系统通知后不补发旧档位。
                        st.LowAlertStep = newState;
                        Settings.SaveDeferred();
                    }
                }
                if (fireLevel >= 0 && _tray != null)
                {
                    try { _tray.ShowAlert(LowBatteryAlert.TitleOf(fireLevel), LowBatteryAlert.MessageOf(c.Title, fireLevel)); }
                    catch { }
                }
            }
        }

        // ---------------- F3：充电开始 / 充电结束 / 断开连接 事件提醒（默认关） ----------------

        /// <summary>
        /// 每轮扫描后顺手记录设备事件并（在设置打开时）提醒。默认关闭（NotifyDeviceEvents=false）；
        /// 只在「系统通知」档位且未触发全屏自动静默时弹；事件是瞬时的，静默/非通知档直接丢弃、不补发。
        /// XInput 手柄掉线后不再出现在卡片里，额外按“上次记录为已连接、这次卡片里没有”补一次断开事件。
        /// </summary>
        private void EvaluateDeviceEvents(List<DeviceCardModel> cards)
        {
            if (!Settings.NotifyDeviceEvents || cards == null) return;
            AlertMode mode = Settings.LowAlertMode;
            List<string[]> toasts = new List<string[]>();
            bool fullscreen = mode == AlertMode.Notify && Settings.LowAlertSilentFullscreen && FullscreenDetector.IsForegroundFullscreen();
            bool allowToast = _tray != null && LowBatteryAlert.ShouldToast(mode, Settings.LowAlertSilentFullscreen, fullscreen);

            for (int i = 0; i < cards.Count; i++)
            {
                DeviceCardModel c = cards[i];
                if (c == null || string.IsNullOrEmpty(c.DeviceKey)) continue;
                DeviceEventKind ev;
                lock (Settings.SyncRoot)
                {
                    RuntimeState st = Settings.GetRuntime(c.DeviceKey);
                    ev = DeviceEventRules.Transition(st.EventConnected, st.EventCharging, c.Connected, c.HasLevel, c.Charging);
                    int nc, nchg;
                    DeviceEventRules.NextState(st.EventConnected, st.EventCharging, c.Connected, c.HasLevel, c.Charging, out nc, out nchg);
                    if (nc != st.EventConnected || nchg != st.EventCharging)
                    {
                        st.EventConnected = nc;
                        st.EventCharging = nchg;
                        Settings.SaveDeferred();
                    }
                }
                if (!allowToast || ev == DeviceEventKind.None) continue;
                int level = c.HasLevel && c.Level.HasValue ? c.Level.Value : -1;
                toasts.Add(EventToast(c.Title, ev, level));
            }

            // XInput 手柄掉线后 API 直接不再返回该槽位、卡片随之消失：按上次记录补发“已断开”。
            List<string> vanished = new List<string>();
            lock (Settings.SyncRoot)
            {
                foreach (KeyValuePair<string, RuntimeState> kv in Settings.Runtime)
                {
                    if (!XInputReader.IsXInputKey(kv.Key)) continue;
                    if (kv.Value.EventConnected != 1) continue;
                    if (!Settings.IsDeviceEnabled(kv.Key)) continue;
                    bool stillThere = false;
                    for (int i = 0; i < cards.Count; i++)
                    {
                        if (cards[i] != null && string.Equals(cards[i].DeviceKey, kv.Key, StringComparison.OrdinalIgnoreCase)) { stillThere = true; break; }
                    }
                    if (stillThere) continue;
                    kv.Value.EventConnected = 0;
                    kv.Value.EventCharging = -1;
                    Settings.SaveDeferred();
                    vanished.Add(kv.Key);
                }
            }
            if (allowToast && vanished.Count > 0)
            {
                for (int i = 0; i < vanished.Count; i++)
                    toasts.Add(EventToast(Settings.TitleOf(vanished[i]), DeviceEventKind.Disconnected, -1));
            }

            if (!allowToast) return;
            for (int i = 0; i < toasts.Count; i++)
            {
                try { _tray.ShowAlert(toasts[i][0], toasts[i][1]); }
                catch { }
            }
        }

        private static string[] EventToast(string title, DeviceEventKind ev, int level)
        {
            string head;
            string tail;
            if (ev == DeviceEventKind.ChargeStart) { head = "开始充电"; tail = "正在充电"; }
            else if (ev == DeviceEventKind.ChargeStop) { head = "充电结束"; tail = "已停止充电"; }
            else { head = "设备已断开"; tail = "已断开连接"; }
            string text = level >= 0
                ? string.Format("{0} {1}，{2} {3}%。", title, tail, ev == DeviceEventKind.Disconnected ? "最后电量" : "当前", level)
                : string.Format("{0} {1}。", title, tail);
            return new string[] { head, text };
        }

        // ---------------- F10：设置页「导出诊断」 ----------------

        /// <summary>
        /// 用当前服务同步扫一轮（与 --once 的 scan.txt 同格式），写到 exe 同目录（不可写则临时目录），
        /// 并在资源管理器里选中该文件。返回导出的路径；正在刷新时返回 null（调用方提示稍后再试）。
        /// 不新建线程、不常驻，scan.txt 只在用户点按钮时生成。
        /// </summary>
        public string ExportDiagnostics()
        {
            if (_exit || _busy) return null;
            _busy = true;
            try
            {
                List<string> logs = new List<string>();
                Action<string> previous = _service.Log;
                _service.Log = delegate (string s) { logs.Add(s); };
                ScanResult result;
                try { result = _service.Scan(); }
                finally { _service.Log = previous; }
                string text = Program.ComposeScanReport(result, logs);
                string path = Program.WriteScanReport(text);
                try { Process.Start("explorer.exe", "/select,\"" + path + "\""); }
                catch { }
                return path;
            }
            finally
            {
                _busy = false;
            }
        }

        public void Refresh()
        {
            if (_busy || _exit) return;
            _busy = true;
            ThreadPool.QueueUserWorkItem(delegate
            {
                ScanResult result = null;
                string error = null;
                try { result = _service.Scan(); }
                catch (Exception ex) { error = ex.Message; }
                try
                {
                    if (_marshal.IsHandleCreated)
                        _marshal.BeginInvoke(new Action(delegate { Apply(result, error); }));
                    else
                        Apply(result, error);
                }
                catch { }
            });
        }

        private void Apply(ScanResult result, string error)
        {
            _busy = false;
            if (_exit) return;
            if (error != null)
            {
                if (_form != null && !_form.IsDisposed) _form.ShowStatus("读取失败: " + error);
                return;
            }
            if (result == null) return;
            // 竞态保护：扫描期间可能刚被取消勾选，这一轮结果里不能再出现它的卡片/托盘图标。
            List<DeviceCardModel> kept = new List<DeviceCardModel>();
            for (int i = 0; i < result.Cards.Count; i++)
            {
                DeviceCardModel c = result.Cards[i];
                if (c == null) continue;
                if (Settings.IsDeviceEnabled(c.DeviceKey)) kept.Add(c);
            }
            if (kept.Count != result.Cards.Count) result.Cards = kept;
            _lastResult = result;
            if (_tray != null)
            {
                try { _tray.Update(result.Cards); }
                catch { }
            }
            if (_form != null && !_form.IsDisposed) _form.UpdateCards(result);
            try { EvaluateLowAlerts(kept); }
            catch { }
            try { EvaluateDeviceEvents(kept); }
            catch { }
            if (result.PendingDisconnect) ScheduleRecheck();
            if (result.RecheckAfterMs > 0) ScheduleModeRecheck(result.RecheckAfterMs);
            SyncTimerInterval(result);
        }

        /// <summary>
        /// 把定时器对齐到用户设定的刷新间隔。
        /// 曾经在充电时强制缩到 30 秒（为了贴近 G HUB 的时间表步进），但那样会无视用户
        /// 选的 5/10 分钟——充电模型本身按经过分钟数插值，采样间隔多长都不会算错，只是更新粗一些。
        /// 所以这里只认设置值。
        /// </summary>
        private void SyncTimerInterval(ScanResult result)
        {
            if (_timer == null) return;
            int configured = Settings.IntervalSeconds;
            if (configured <= 0) return;
            if (configured < 30) configured = 30;
            int wantMs = configured * 1000;
            if (_timer.Interval != wantMs) _timer.Interval = wantMs;
        }

        private void ScheduleModeRecheck(int ms)
        {
            if (_modeTimer != null || _exit) return;
            _modeTimer = new System.Windows.Forms.Timer();
            _modeTimer.Interval = Math.Max(200, ms);
            _modeTimer.Tick += delegate
            {
                if (_modeTimer != null)
                {
                    _modeTimer.Stop();
                    _modeTimer.Dispose();
                    _modeTimer = null;
                }
                Refresh();
            };
            _modeTimer.Start();
        }

        private void ScheduleRecheck()
        {
            if (_recheckTimer != null || _exit) return;
            _recheckTimer = new System.Windows.Forms.Timer();
            _recheckTimer.Interval = 10500;
            _recheckTimer.Tick += delegate
            {
                if (_recheckTimer != null)
                {
                    _recheckTimer.Stop();
                    _recheckTimer.Dispose();
                    _recheckTimer = null;
                }
                Refresh();
            };
            _recheckTimer.Start();
        }

        /// <summary>
        /// 另一个实例带 --settings 启动时走这里：先回界面线程把主窗口显示出来，
        /// 再延后一帧打开设置页，避免和正在创建的窗口抢消息循环。
        /// </summary>
        private void ShowSettingsFromIpc()
        {
            if (_exit) return;
            ShowMain();
            ScheduleOpenSettings();
        }

        public void ShowSettings()
        {
            if (_settingsOpen) return;
            _settingsOpen = true;
            try
            {
                using (SettingsForm f = new SettingsForm(Settings, ApplySettings, ExportDiagnostics))
                {
                    if (_form != null && _form.Visible) f.ShowDialog(_form);
                    else f.ShowDialog();
                }
            }
            finally { _settingsOpen = false; }
        }

        public void ApplySettings()
        {
            if (_timer != null)
            {
                _timer.Stop();
                _timer.Interval = Math.Max(30, Settings.IntervalSeconds) * 1000;
                if (Settings.IntervalSeconds > 0) _timer.Start();
            }
            if (_form != null && !_form.IsDisposed) _form.ApplySettings();
            SyncDeviceGating();
            Refresh();
        }

        private void FillEnabledSnapshot()
        {
            HashSet<string> now = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            List<string> keys = Settings.GetDeviceKeys();
            for (int i = 0; i < keys.Count; i++)
            {
                if (Settings.IsDeviceEnabled(keys[i])) now.Add(keys[i]);
            }
            _enabledSnapshot = now;
        }

        /// <summary>
        /// 设置保存后立即生效：取消勾选马上裁剪卡片与托盘图标、暂停阶梯时钟；
        /// 重新勾选则把暂停时段补回计时基准，然后由 Refresh() 先定档再请求一次。
        /// </summary>
        private void SyncDeviceGating()
        {
            HashSet<string> now = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            List<string> keys = Settings.GetDeviceKeys();
            for (int i = 0; i < keys.Count; i++)
            {
                if (Settings.IsDeviceEnabled(keys[i])) now.Add(keys[i]);
            }

            bool changed = false;
            foreach (string key in _enabledSnapshot)
            {
                if (!now.Contains(key))
                {
                    Settings.PauseLadder(key);
                    changed = true;
                }
            }
            foreach (string key in now)
            {
                if (!_enabledSnapshot.Contains(key))
                {
                    Settings.ResumeLadder(key);
                    changed = true;
                }
            }
            if (!changed) return;
            _enabledSnapshot = now;
            PruneDisabledCards();
        }

        private void PruneDisabledCards()
        {
            if (_lastResult == null) return;
            bool removed = false;
            List<DeviceCardModel> kept = new List<DeviceCardModel>();
            for (int i = 0; i < _lastResult.Cards.Count; i++)
            {
                DeviceCardModel c = _lastResult.Cards[i];
                if (c == null) continue;
                if (Settings.IsDeviceEnabled(c.DeviceKey)) kept.Add(c);
                else removed = true;
            }
            if (!removed) return;
            ScanResult pruned = new ScanResult();
            pruned.Cards = kept;
            pruned.Interfaces = _lastResult.Interfaces;
            pruned.Time = _lastResult.Time;
            Apply(pruned, null);
        }

        public void SetEstimateEnabled(string key, bool enabled)
        {
            EstimateConfig cfg = Settings.GetEstimateConfig(key);
            cfg.Enabled = enabled;
            Settings.SetEstimateConfig(key, cfg);
            Settings.Save();
            Refresh();
        }

        public void ShowEstimateSettings(string key, string title)
        {
            using (EstimateSettingsForm f = new EstimateSettingsForm(Settings, key, title, ApplySettings))
            {
                if (_form != null && _form.Visible) f.ShowDialog(_form);
                else f.ShowDialog();
            }
        }

        public void ShowGpwSettings(string key, string title)
        {
            bool deviceCurve = false;
            if (_lastResult != null && _lastResult.Cards != null)
            {
                for (int i = 0; i < _lastResult.Cards.Count; i++)
                {
                    DeviceCardModel c = _lastResult.Cards[i];
                    if (c != null && string.Equals(c.DeviceKey, key, StringComparison.OrdinalIgnoreCase))
                    {
                        deviceCurve = c.UsesDeviceCurve;
                        break;
                    }
                }
            }
            using (GpwSettingsForm f = new GpwSettingsForm(Settings, key, title, ApplySettings, deviceCurve))
            {
                if (_form != null && _form.Visible) f.ShowDialog(_form);
                else f.ShowDialog();
            }
        }

        public void ShowDeviceName(string key, string detectedTitle)
        {
            // 已经改过名的设备，卡片标题就是自定义名；此时提示里的“默认名称”要回退到型号默认名。
            string fallback = Settings.GetDeviceName(key).Length > 0 ? AppSettings.DeviceTitle(key) : detectedTitle;
            using (DeviceNameForm f = new DeviceNameForm(Settings, key, fallback, OnDeviceRenamed))
            {
                if (_form != null && _form.Visible) f.ShowDialog(_form);
                else f.ShowDialog();
            }
        }

        private void OnDeviceRenamed()
        {
            // 设置页的勾选列表也要跟着改名：先刷列表，再重建卡片。
            try
            {
                if (_form != null && !_form.IsDisposed) _form.ApplySettings();
            }
            catch (Exception) { }
            Refresh();
        }

        /// <summary>「设备类型」小窗（卡片右下角「类型」）：用户自己选类型，只影响配色；保存后立刻重扫并按新类型重建卡片与托盘图标。</summary>
        public void ShowDeviceType(string key, string title)
        {
            using (DeviceTypeForm f = new DeviceTypeForm(Settings, key, title, OnDeviceTypeChanged))
            {
                if (_form != null && _form.Visible) f.ShowDialog(_form);
                else f.ShowDialog();
            }
        }

        private void OnDeviceTypeChanged()
        {
            // 类型只影响配色：重扫一轮（ScanCore 末尾 ApplyDeviceType）刷新卡片主题色与托盘图标颜色。
            Refresh();
        }

        public void OnMainFormClosed()
        {
            if (!_exit && !Settings.CloseToTray) Exit();
        }

        public void Exit()
        {
            if (_exit) return;
            _exit = true;
            try
            {
                Microsoft.Win32.SystemEvents.PowerModeChanged -= OnPowerModeChanged;
                Microsoft.Win32.SystemEvents.SessionSwitch -= OnSessionSwitch;
            }
            catch { }
            try { if (_showEvent != null) _showEvent.Set(); } catch { }
            try { if (_timer != null) { _timer.Stop(); _timer.Dispose(); _timer = null; } } catch { }
            try { if (_quickTimer != null) { _quickTimer.Stop(); _quickTimer.Dispose(); _quickTimer = null; } } catch { }
            try { if (_flushTimer != null) { _flushTimer.Stop(); _flushTimer.Dispose(); _flushTimer = null; } } catch { }
            try { Settings.Flush(); } catch { }
            try { if (_trayRetry != null) { _trayRetry.Stop(); _trayRetry.Dispose(); _trayRetry = null; } } catch { }
            try { if (_cleanupTimer != null) { _cleanupTimer.Stop(); _cleanupTimer.Dispose(); _cleanupTimer = null; } } catch { }
            try { if (_recheckTimer != null) { _recheckTimer.Stop(); _recheckTimer.Dispose(); _recheckTimer = null; } } catch { }
            try { if (_modeTimer != null) { _modeTimer.Stop(); _modeTimer.Dispose(); _modeTimer = null; } } catch { }
            try { if (_tray != null) _tray.Dispose(); } catch { }
            try { _service.StopLinkMonitor(); } catch { }
            try
            {
                if (_form != null && !_form.IsDisposed)
                {
                    _form.Close();
                    _form.Dispose();
                }
            }
            catch { }
            try { _marshal.Dispose(); } catch { }
            ExitThread();
        }

        public void ShowStatus(string text)
        {
            if (_form != null && !_form.IsDisposed) _form.ShowStatus(text);
        }
    }
}
