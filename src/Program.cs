using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Windows.Forms;

namespace WirelessBattery
{
    static class Program
    {
        private const string MutexName = "WirelessBattery_SingleInstance_v2";
        private const string ShowEventName = "WirelessBattery_Show_v2";
        private const string SettingsEventName = "WirelessBattery_Settings_v2";

        private static Mutex _mutex;
        private static EventWaitHandle _showEvent;
        private static EventWaitHandle _settingsEvent;

        // 命名互斥对象创建/打开失败（权限倒挂、访问控制）时置 false：
        // 不崩溃、也不当成“已有实例”，照常启动并在状态栏提示未启用单实例保护。
        private static bool _singleInstanceOk = true;

        [DllImport("user32.dll")]
        private static extern bool SetProcessDPIAware();

        [STAThread]
        static void Main(string[] args)
        {
            try { SetProcessDPIAware(); }
            catch { }

            // 必须在创建任何窗口/控件句柄之前完成 WinForms 初始化，
            // 否则 SetUnhandledExceptionMode 会抛异常，进程会静默退出。
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);
            AppDomain.CurrentDomain.UnhandledException += delegate (object s, UnhandledExceptionEventArgs e)
            {
                Exception ex = e.ExceptionObject as Exception;
                WriteCrash(ex == null ? "unknown" : ex.GetType().FullName + " " + ex.Message + "\r\n" + ex.StackTrace);
            };
            Application.ThreadException += delegate (object s, ThreadExceptionEventArgs e)
            {
                WriteCrash("UI " + e.Exception.GetType().FullName + " " + e.Exception.Message + "\r\n" + e.Exception.StackTrace);
            };

            bool once = HasArg(args, "--once");
            if (once)
            {
                RunOnce();
                return;
            }
            // F21a：--json 输出单行 JSON（scan.json + 标准输出），供脚本 / 桌面组件读取；不开界面。
            if (HasArg(args, "--json"))
            {
                RunJson();
                return;
            }

            bool startHidden = HasArg(args, "--tray") || HasArg(args, "--minimized");
            bool openSettings = HasArg(args, "--settings");
            bool created = false;
            try
            {
                _mutex = new Mutex(true, MutexName, out created);
            }
            catch (Exception)
            {
                // 无法创建/打开命名互斥对象：放弃单实例保护继续启动，
                // 由状态栏提示“未启用单实例保护”，不弹窗、不崩溃。
                _mutex = null;
                created = true;
                _singleInstanceOk = false;
            }
            if (_mutex != null && !created)
            {
                // 已有实例（可能是旧版普通权限实例）：把这次的命令行意图转发过去，
                // 由它在界面线程显示窗口或打开设置页。不弹 UAC，也不按窗口标题找窗口。
                try { _mutex.Dispose(); } catch { }
                _mutex = null;
                ForwardToExistingInstance(openSettings);
                return;
            }
            _showEvent = OpenOrCreateEvent(ShowEventName);
            _settingsEvent = OpenOrCreateEvent(SettingsEventName);

            // Explorer 若以管理员权限运行，而本程序是普通权限，UIPI 会阻止
            // Shell_NotifyIcon 注册托盘图标。此时释放单实例锁，用 runas 启动
            // 管理员实例；取消 UAC 则重新拿回锁，继续以普通权限运行。
            if (!HasArg(args, "--elevated"))
            {
                bool trayWorks = false;
                try
                {
                    using (Control probe = new Control())
                    {
                        probe.CreateControl();
                        trayWorks = TrayProbe.Test(probe.Handle);
                    }
                }
                catch { }
                if (!trayWorks && Elevation.NeedsElevation())
                {
                    try { _mutex.ReleaseMutex(); } catch { }
                    try { _mutex.Dispose(); } catch { }
                    _mutex = null;
                    if (Elevation.RelaunchElevated(args))
                    {
                        CloseInstanceHandles();
                        return;
                    }

                    created = false;
                    try { _mutex = new Mutex(true, MutexName, out created); }
                    catch { _mutex = null; created = true; _singleInstanceOk = false; }
                    if (_mutex != null && !created)
                    {
                        ForwardToExistingInstance(openSettings);
                        return;
                    }
                }
            }

            // 不再按进程名强杀同名进程：多开已由上面的 v2 命名互斥挡住，
            // 强杀会误伤用户另存的调试副本，且违背“不粗暴终止进程”。

            try
            {
                AppSettings.EnsureLauncher();
                string link = Path.Combine(Application.StartupPath, "打开设备电量.lnk");
                AppSettings.CreateOpenShortcut(link);
            }
            catch { }

            try
            {
                Application.Run(new TrayContext(startHidden, _showEvent, _settingsEvent, openSettings, _singleInstanceOk));
            }
            catch (Exception ex)
            {
                WriteCrash("RUN " + ex.GetType().FullName + " " + ex.Message + "\r\n" + ex.StackTrace);
            }
            finally
            {
                try { if (_mutex != null) _mutex.ReleaseMutex(); } catch { }
                try { if (_mutex != null) _mutex.Dispose(); } catch { }
                CloseInstanceHandles();
            }
        }

        private static EventWaitHandle OpenOrCreateEvent(string name)
        {
            try { return new EventWaitHandle(false, EventResetMode.AutoReset, name); }
            catch { return null; }
        }

        /// <summary>
        /// 把本次启动的命令行意图交给已有实例：--settings 通知它打开设置页，
        /// 其余情况只唤醒窗口。进程间协作只靠命名事件，不按窗口标题找窗口。
        /// </summary>
        private static void ForwardToExistingInstance(bool openSettings)
        {
            if (openSettings && SignalEvent(SettingsEventName)) return;
            if (SignalEvent(ShowEventName)) return;

            // 两个事件都发不出去（典型场景：主实例以管理员运行、本实例是普通权限，
            // 或事件对象被策略挡住）。此时不再静默退出，否则用户看到的是“双击没反应”。
            try
            {
                MessageBox.Show(
                    "设备电量已经在运行，但无法唤出它的窗口。\r\n\r\n" +
                    "如果它是以管理员身份运行的，请从任务栏托盘图标打开；或先退出它再启动。",
                    "设备电量", MessageBoxButtons.OK, MessageBoxIcon.Information);
            }
            catch { }
        }

        private static bool SignalEvent(string name)
        {
            try
            {
                using (EventWaitHandle ev = EventWaitHandle.OpenExisting(name))
                {
                    ev.Set();
                    return true;
                }
            }
            catch { return false; }
        }

        private static void CloseInstanceHandles()
        {
            try { if (_showEvent != null) _showEvent.Dispose(); } catch { }
            try { if (_settingsEvent != null) _settingsEvent.Dispose(); } catch { }
            _showEvent = null;
            _settingsEvent = null;
        }

        private static bool HasArg(string[] args, string name)
        {
            for (int i = 0; i < args.Length; i++)
                if (string.Equals(args[i], name, StringComparison.OrdinalIgnoreCase)) return true;
            return false;
        }

        /// <summary>
        /// 崩溃转储仅用于定位问题：写在 exe 同目录，超过 64KB 先清空再写，
        /// 避免长期运行时无限增长（README 的“不写日志”指的是不写行为日志）。
        /// </summary>
        private static void WriteCrash(string text)
        {
            try
            {
                string path = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "crash.txt");
                FileInfo fi = new FileInfo(path);
                if (fi.Exists && fi.Length > 64 * 1024)
                {
                    try { fi.Delete(); } catch { }
                }
                File.AppendAllText(path, DateTime.Now + " " + text + "\r\n");
            }
            catch { }
        }

        /// <summary>
        /// --once：独立扫一轮并把 scan.txt 写到 exe 同目录（诊断/验收用，不开界面、不弹任何东西）。
        /// </summary>
        private static void RunOnce()
        {
            AppSettings settings = AppSettings.Load();
            string text = BuildScanReport(settings);
            WriteScanReport(text);
        }

        /// <summary>
        /// 用一份新的服务扫一轮并拼成 scan.txt 文本。只给 --once 用（进程随即退出）；
        /// 设置页「导出诊断」复用运行中的服务与 ComposeScanReport，不另开句柄。
        /// </summary>
        internal static string BuildScanReport(AppSettings settings)
        {
            List<string> logs = new List<string>();
            BatteryService service = new BatteryService(settings);
            service.Log = delegate (string s) { logs.Add(s); };
            ScanResult result;
            try { result = service.Scan(); }
            finally { try { service.StopLinkMonitor(); } catch { } }
            return ComposeScanReport(result, logs);
        }

        /// <summary>把扫描结果与采集到的日志拼成可读文本：--once 与设置页「导出诊断」共用同一格式。</summary>
        internal static string ComposeScanReport(ScanResult result, List<string> logs)
        {
            if (logs == null) logs = new List<string>();
            StringBuilder sb = new StringBuilder();
            sb.AppendLine("SCAN " + result.Time.ToString("yyyy-MM-dd HH:mm:ss"));
            sb.AppendLine("INTERFACES " + result.Interfaces.Count);
            sb.AppendLine("CARDS " + result.Cards.Count);
            for (int i = 0; i < result.Cards.Count; i++)
            {
                DeviceCardModel c = result.Cards[i];
                sb.AppendLine(string.Format("CARD {0} | mode={1} | connected={2} | estimated={3} | {4} | {5} | invalid={6} | hint={7} | {8}",
                    c.Title, c.Mode, c.Connected, c.IsEstimated, c.LevelText, c.StatusLine, c.EstimateInvalid, c.EstimateHint, c.Detail));
            }
            sb.AppendLine("BT");
            try
            {
                List<BtBatteryInfo> bt = BluetoothBattery.Scan();
                for (int i = 0; i < bt.Count; i++)
                {
                    BtBatteryInfo b = bt[i];
                    sb.AppendLine(string.Format("BT {0} | hasProperty={1} | level={2} | {3}", b.Name, b.HasProperty, b.Level.HasValue ? b.Level.Value.ToString() : "-", b.Detail));
                }
            }
            catch (Exception ex) { sb.AppendLine("BT error " + ex.Message); }
            sb.AppendLine("LOG");
            for (int i = 0; i < logs.Count; i++) sb.AppendLine(logs[i]);
            return sb.ToString();
        }

        /// <summary>--json：扫一轮把卡片输出为单行 JSON（写 exe 同目录 scan.json，并尽力写到标准输出供管道使用）。</summary>
        private static void RunJson()
        {
            AppSettings settings = AppSettings.Load();
            BatteryService service = new BatteryService(settings);
            ScanResult result;
            try { result = service.Scan(); }
            finally { try { service.StopLinkMonitor(); } catch { } }
            string json = ComposeScanJson(result);
            try { File.WriteAllText(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "scan.json"), json, new UTF8Encoding(false)); } catch { }
            try
            {
                // GUI 子系统进程没有控制台时 Console.Out 会按系统代码页转码（中文变 ?）；
                // 这里直接往标准输出句柄写 UTF-8 字节，配合 `WirelessBattery.exe --json > out.json` 管道使用。
                byte[] bytes = new UTF8Encoding(false).GetBytes(json);
                using (Stream stdout = Console.OpenStandardOutput())
                {
                    stdout.Write(bytes, 0, bytes.Length);
                    stdout.Flush();
                }
            }
            catch { }
        }

        /// <summary>
        /// 把扫描结果拼成单行 JSON（F21a，供脚本 / 桌面小组件读取）。纯函数、固定键序、不依赖序列化库。
        /// 字段：time / interfaces / pendingDisconnect / cards[{key,title,mode,connected,hasLevel,level,levelText,charging,estimated,invalid,status,hint,detail}]。
        /// </summary>
        internal static string ComposeScanJson(ScanResult result)
        {
            if (result == null) return "{}";
            StringBuilder sb = new StringBuilder();
            sb.Append("{");
            sb.Append("\"time\":\"").Append(JsonEscape(result.Time.ToString("yyyy-MM-dd HH:mm:ss"))).Append("\",");
            sb.Append("\"interfaces\":").Append(result.Interfaces.Count.ToString(CultureInfo.InvariantCulture)).Append(",");
            sb.Append("\"pendingDisconnect\":").Append(result.PendingDisconnect ? "true" : "false").Append(",");
            sb.Append("\"cards\":[");
            bool first = true;
            for (int i = 0; i < result.Cards.Count; i++)
            {
                DeviceCardModel c = result.Cards[i];
                if (c == null) continue;
                if (!first) sb.Append(",");
                first = false;
                sb.Append("{");
                sb.Append("\"key\":\"").Append(JsonEscape(c.DeviceKey)).Append("\",");
                sb.Append("\"title\":\"").Append(JsonEscape(c.Title)).Append("\",");
                sb.Append("\"mode\":\"").Append(JsonEscape(c.Mode)).Append("\",");
                sb.Append("\"connected\":").Append(c.Connected ? "true" : "false").Append(",");
                sb.Append("\"hasLevel\":").Append(c.HasLevel ? "true" : "false").Append(",");
                sb.Append("\"level\":");
                if (c.HasLevel && c.Level.HasValue) sb.Append(c.Level.Value.ToString(CultureInfo.InvariantCulture));
                else sb.Append("null");
                sb.Append(",\"levelText\":\"").Append(JsonEscape(c.LevelText)).Append("\",");
                sb.Append("\"charging\":").Append(c.Charging ? "true" : "false").Append(",");
                sb.Append("\"estimated\":").Append(c.IsEstimated ? "true" : "false").Append(",");
                sb.Append("\"invalid\":").Append(c.EstimateInvalid ? "true" : "false").Append(",");
                sb.Append("\"status\":\"").Append(JsonEscape(string.IsNullOrEmpty(c.StatusLine) ? c.StatusText : c.StatusLine)).Append("\",");
                sb.Append("\"hint\":\"").Append(JsonEscape(c.EstimateHint)).Append("\",");
                sb.Append("\"detail\":\"").Append(JsonEscape(c.Detail)).Append("\"");
                sb.Append("}");
            }
            sb.Append("]}");
            return sb.ToString();
        }

        /// <summary>JSON 字符串转义：引号、反斜杠、换行/回车/制表，其余控制字符转 \uXXXX。null 视为空串。</summary>
        internal static string JsonEscape(string s)
        {
            if (string.IsNullOrEmpty(s)) return "";
            StringBuilder sb = new StringBuilder(s.Length + 8);
            for (int i = 0; i < s.Length; i++)
            {
                char ch = s[i];
                if (ch == '"') sb.Append("\\\"");
                else if (ch == '\\') sb.Append("\\\\");
                else if (ch == '\n') sb.Append("\\n");
                else if (ch == '\r') sb.Append("\\r");
                else if (ch == '\t') sb.Append("\\t");
                else if (ch < ' ') sb.Append("\\u").Append(((int)ch).ToString("x4", CultureInfo.InvariantCulture));
                else sb.Append(ch);
            }
            return sb.ToString();
        }

        /// <summary>
        /// 写 scan.txt：优先 exe 同目录（便携布局，--once 的老位置），不可写（如装在 Program Files）时退回临时目录。
        /// 只在 --once 或用户点「导出诊断」时调用，不是行为日志。
        /// </summary>
        internal static string WriteScanReport(string text)
        {
            string path = Path.Combine(Application.StartupPath, "scan.txt");
            try
            {
                File.WriteAllText(path, text, Encoding.UTF8);
                return path;
            }
            catch { }
            path = Path.Combine(Path.GetTempPath(), "WirelessBattery-scan.txt");
            File.WriteAllText(path, text, Encoding.UTF8);
            return path;
        }
    }
}
