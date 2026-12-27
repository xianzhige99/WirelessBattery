using System;
using System.Runtime.InteropServices;

namespace WirelessBattery
{
    /// <summary>
    /// 前台窗口是否铺满所在显示器（全屏游戏 / 全屏视频）。仅用于低电量提醒的「自动静默」：
    /// 检测到全屏应用在前台时，到档也不弹系统通知（只靠托盘图标变色），避免打断游戏或被鼠标误点。
    /// 只在确实命中一档提醒的那一刻调用一次（一次放电最多 7 次），不做轮询、不加定时器。
    /// </summary>
    public static class FullscreenDetector
    {
        [StructLayout(LayoutKind.Sequential)]
        private struct RECT
        {
            public int Left;
            public int Top;
            public int Right;
            public int Bottom;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct MONITORINFO
        {
            public int cbSize;
            public RECT rcMonitor;
            public RECT rcWork;
            public uint dwFlags;
        }

        private const uint MONITOR_DEFAULTTONEAREST = 2;

        [DllImport("user32.dll")]
        private static extern IntPtr GetForegroundWindow();
        [DllImport("user32.dll")]
        private static extern bool GetWindowRect(IntPtr hWnd, out RECT rect);
        [DllImport("user32.dll")]
        private static extern IntPtr MonitorFromWindow(IntPtr hwnd, uint flags);
        [DllImport("user32.dll")]
        private static extern bool GetMonitorInfo(IntPtr hMonitor, ref MONITORINFO lpmi);
        [DllImport("user32.dll")]
        private static extern IntPtr GetDesktopWindow();
        [DllImport("user32.dll")]
        private static extern IntPtr GetShellWindow();

        /// <summary>纯函数：窗口矩形是否把显示器矩形四边都盖住（不留缝）。</summary>
        public static bool CoversMonitor(int wl, int wt, int wr, int wb, int ml, int mt, int mr, int mb)
        {
            if (wr <= wl || wb <= wt) return false;
            return wl <= ml && wt <= mt && wr >= mr && wb >= mb;
        }

        /// <summary>当前前台窗口是否全屏（桌面/任务栏本身不算）。任何异常都按“不是全屏”处理，宁可不静默也不误静默。</summary>
        public static bool IsForegroundFullscreen()
        {
            try
            {
                IntPtr h = GetForegroundWindow();
                if (h == IntPtr.Zero) return false;
                if (h == GetDesktopWindow() || h == GetShellWindow()) return false;

                RECT w;
                if (!GetWindowRect(h, out w)) return false;

                IntPtr mon = MonitorFromWindow(h, MONITOR_DEFAULTTONEAREST);
                if (mon == IntPtr.Zero) return false;
                MONITORINFO mi = new MONITORINFO();
                mi.cbSize = Marshal.SizeOf(typeof(MONITORINFO));
                if (!GetMonitorInfo(mon, ref mi)) return false;

                return CoversMonitor(w.Left, w.Top, w.Right, w.Bottom,
                    mi.rcMonitor.Left, mi.rcMonitor.Top, mi.rcMonitor.Right, mi.rcMonitor.Bottom);
            }
            catch { return false; }
        }
    }
}
