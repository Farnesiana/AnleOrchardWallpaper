using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32;

namespace AnleOrchardWallpaper;

internal readonly record struct DesktopAttachTarget(
    IntPtr ParentHandle,
    IntPtr InsertAfterHandle,
    bool IsRaisedDesktop);

internal static class Win32Desktop
{
    private const uint WM_SPAWN_WORKER = 0x052C;
    private const uint SMTO_NORMAL = 0x0000;
    private const int GWL_STYLE = -16;
    private const int GWL_EXSTYLE = -20;

    private const uint WS_CHILD = 0x40000000;
    private const uint WS_POPUP = 0x80000000;
    private const uint WS_OVERLAPPEDWINDOW = 0x00CF0000;
    private const uint WS_VISIBLE = 0x10000000;
    private const uint WS_CLIPCHILDREN = 0x02000000;
    private const uint WS_CLIPSIBLINGS = 0x04000000;

    private const uint WS_EX_TOOLWINDOW = 0x00000080;
    private const uint WS_EX_APPWINDOW = 0x00040000;
    private const uint WS_EX_LAYERED = 0x00080000;
    private const uint WS_EX_NOACTIVATE = 0x08000000;

    private const uint LWA_ALPHA = 0x00000002;

    private const uint SWP_NOSIZE = 0x0001;
    private const uint SWP_NOZORDER = 0x0004;
    private const uint SWP_NOACTIVATE = 0x0010;
    private const uint SWP_FRAMECHANGED = 0x0020;
    private const uint SWP_SHOWWINDOW = 0x0040;
    private const uint SWP_HIDEWINDOW = 0x0080;
    private const int SW_HIDE = 0;

    private static readonly IntPtr HWND_NOTOPMOST = new(-2);
    private static readonly IntPtr HWND_TOPMOST = new(-1);

    private const int DWMWA_CLOAKED = 14;
    private const uint SPI_SETDESKWALLPAPER = 0x0014;
    private const uint SPI_GETDESKWALLPAPER = 0x0073;
    private const uint SPIF_SENDCHANGE = 0x02;
    private const uint MONITOR_DEFAULTTONEAREST = 2;
    private const int MDT_EFFECTIVE_DPI = 0;

    private const int VK_SHIFT = 0x10;
    private const int VK_CONTROL = 0x11;
    private const int VK_MENU = 0x12;

    private const string RunRegistryPath = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string RunValueName = "AnleOrchardWallpaper";

    [StructLayout(LayoutKind.Sequential)]
    public struct RECT
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
        public int Width => Right - Left;
        public int Height => Bottom - Top;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct POINT
    {
        public int X;
        public int Y;
    }

    private delegate bool EnumWindowsProc(IntPtr hwnd, IntPtr lParam);

    [DllImport("user32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern IntPtr FindWindow(string? lpClassName, string? lpWindowName);

    [DllImport("user32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern IntPtr FindWindowEx(IntPtr hwndParent, IntPtr hwndChildAfter, string? lpszClass, string? lpszWindow);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern IntPtr SendMessageTimeout(
        IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam,
        uint fuFlags, uint uTimeout, out IntPtr lpdwResult);

    [DllImport("user32.dll")]
    private static extern bool EnumWindows(EnumWindowsProc lpEnumFunc, IntPtr lParam);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern IntPtr SetParent(IntPtr hWndChild, IntPtr hWndNewParent);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool SetWindowPos(IntPtr hWnd, IntPtr hWndInsertAfter, int X, int Y, int cx, int cy, uint uFlags);

    [DllImport("user32.dll")]
    private static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);

    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")]
    private static extern IntPtr GetWindowLongPtr(IntPtr hWnd, int nIndex);

    [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW")]
    private static extern IntPtr SetWindowLongPtr(IntPtr hWnd, int nIndex, IntPtr dwNewLong);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool SetLayeredWindowAttributes(IntPtr hwnd, uint crKey, byte bAlpha, uint dwFlags);

    [DllImport("user32.dll")]
    private static extern int MapWindowPoints(IntPtr hWndFrom, IntPtr hWndTo, ref POINT lpPoints, uint cPoints);

    [DllImport("user32.dll")]
    private static extern IntPtr GetForegroundWindow();

    [DllImport("user32.dll")]
    private static extern bool IsWindowVisible(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern bool IsIconic(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern bool IsZoomed(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern bool GetWindowRect(IntPtr hWnd, out RECT lpRect);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetClassName(IntPtr hWnd, StringBuilder lpClassName, int nMaxCount);

    [DllImport("user32.dll")]
    private static extern IntPtr WindowFromPoint(POINT pt);

    [DllImport("user32.dll")]
    private static extern short GetAsyncKeyState(int vKey);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern uint RegisterWindowMessage(string lpString);

    [DllImport("user32.dll")]
    private static extern bool InvalidateRect(IntPtr hWnd, IntPtr lpRect, bool bErase);

    [DllImport("user32.dll")]
    private static extern bool UpdateWindow(IntPtr hWnd);

    [DllImport("user32.dll", SetLastError = true)]
    public static extern bool DestroyIcon(IntPtr hIcon);

    [DllImport("dwmapi.dll")]
    private static extern int DwmGetWindowAttribute(IntPtr hwnd, int dwAttribute, out int pvAttribute, int cbAttribute);

    [DllImport("user32.dll")]
    private static extern IntPtr MonitorFromPoint(POINT pt, uint dwFlags);

    [DllImport("shcore.dll")]
    private static extern int GetDpiForMonitor(IntPtr hmonitor, int dpiType, out uint dpiX, out uint dpiY);

    [DllImport("user32.dll")]
    private static extern bool IsWindow(IntPtr hWnd);

    [DllImport("user32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern bool SystemParametersInfo(uint uiAction, uint uiParam, string? pvParam, uint fWinIni);

    [DllImport("user32.dll", EntryPoint = "SystemParametersInfoW", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern bool SystemParametersInfoGet(uint uiAction, uint uiParam, StringBuilder pvParam, uint fWinIni);

    public static uint RegisterTaskbarCreatedMessage() => RegisterWindowMessage("TaskbarCreated");

    public static bool IsWindowValid(IntPtr hwnd) => hwnd != IntPtr.Zero && IsWindow(hwnd);

    /// <summary>
    /// Queries the exact effective DPI scale of a specific monitor via shcore.dll (Win8.1/10/11).
    /// Avoids coordinate drift on heterogeneous multi-DPI setups where a WS_CHILD form reports the primary monitor's DPI.
    /// </summary>
    public static double GetMonitorScaleFactor(Screen screen)
    {
        try
        {
            var center = new POINT
            {
                X = screen.Bounds.Left + screen.Bounds.Width / 2,
                Y = screen.Bounds.Top + screen.Bounds.Height / 2
            };
            IntPtr hMon = MonitorFromPoint(center, MONITOR_DEFAULTTONEAREST);
            if (hMon != IntPtr.Zero && GetDpiForMonitor(hMon, MDT_EFFECTIVE_DPI, out uint dpiX, out _) == 0 && dpiX >= 72)
            {
                return dpiX / 96.0;
            }
        }
        catch
        {
            // Fall back cleanly if shcore.dll is unavailable.
        }
        return 1.0;
    }

    /// <summary>
    /// Locates the Windows desktop wallpaper layer behind desktop icons.
    /// Explicitly distinguishes Windows 11 24H2+ Raised Desktop (SHELLDLL_DefView + WorkerW as direct children of Progman)
    /// from classic Windows 10 / Win11 23H2 (top-level WorkerW sibling after the WorkerW hosting SHELLDLL_DefView).
    /// </summary>
    public static DesktopAttachTarget GetDesktopAttachTarget()
    {
        IntPtr progman = FindWindow("Progman", null);
        if (progman == IntPtr.Zero) return default;

        // Ask Explorer to ensure the WorkerW wallpaper surface exists.
        SendMessageTimeout(progman, WM_SPAWN_WORKER, new IntPtr(0xD), new IntPtr(0x1), SMTO_NORMAL, 1000, out _);
        SendMessageTimeout(progman, WM_SPAWN_WORKER, IntPtr.Zero, IntPtr.Zero, SMTO_NORMAL, 1000, out _);

        // 1. Check Windows 11 24H2+ Raised Desktop FIRST:
        //    When SHELLDLL_DefView stays a direct child of Progman (alongside a child WorkerW),
        //    enumerating top-level WorkerW siblings would mistakenly pick an unrelated shell WorkerW.
        IntPtr progmanDefView = FindWindowEx(progman, IntPtr.Zero, "SHELLDLL_DefView", null);
        if (progmanDefView != IntPtr.Zero)
        {
            // Place our surface as a direct child of Progman immediately behind SHELLDLL_DefView
            // (above the static wallpaper WorkerW, below desktop icons).
            return new DesktopAttachTarget(progman, progmanDefView, IsRaisedDesktop: true);
        }

        // 2. Classic Windows 10 / Win11 <= 23H2 hierarchy:
        //    SHELLDLL_DefView has moved into a top-level WorkerW, and the wallpaper WorkerW is the next top-level sibling.
        IntPtr siblingWorkerW = IntPtr.Zero;
        EnumWindows((topHandle, _) =>
        {
            if (topHandle == progman) return true;
            IntPtr defView = FindWindowEx(topHandle, IntPtr.Zero, "SHELLDLL_DefView", null);
            if (defView != IntPtr.Zero)
            {
                siblingWorkerW = FindWindowEx(IntPtr.Zero, topHandle, "WorkerW", null);
                return false;
            }
            return true;
        }, IntPtr.Zero);

        if (siblingWorkerW != IntPtr.Zero)
            return new DesktopAttachTarget(siblingWorkerW, IntPtr.Zero, IsRaisedDesktop: false);

        // Fallback: direct child WorkerW under Progman, or Progman itself.
        IntPtr childWorker = FindWindowEx(progman, IntPtr.Zero, "WorkerW", null);
        return new DesktopAttachTarget(childWorker != IntPtr.Zero ? childWorker : progman, IntPtr.Zero, IsRaisedDesktop: false);
    }

    public static bool AttachToDesktop(IntPtr windowHandle, Rectangle screenBounds, bool keepHiddenUntilReveal = false)
    {
        DesktopAttachTarget target = GetDesktopAttachTarget();
        if (target.ParentHandle == IntPtr.Zero) return false;

        // Mutate Win32 styles directly without touching WinForms properties that trigger RecreateHandle().
        long style = GetWindowLongPtr(windowHandle, GWL_STYLE).ToInt64();
        style &= ~(long)(WS_OVERLAPPEDWINDOW | WS_POPUP);
        style |= (long)(WS_CHILD | WS_VISIBLE | WS_CLIPCHILDREN | WS_CLIPSIBLINGS);
        SetWindowLongPtr(windowHandle, GWL_STYLE, new IntPtr(style));

        long exStyle = GetWindowLongPtr(windowHandle, GWL_EXSTYLE).ToInt64();
        exStyle &= ~(long)WS_EX_APPWINDOW;
        exStyle |= (long)(WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE);
        if (target.IsRaisedDesktop || keepHiddenUntilReveal)
        {
            // Required on Win11 24H2+ Raised Desktop so DWM composites the child HWND above WorkerW and below icons.
            exStyle |= (long)WS_EX_LAYERED;
        }
        else
        {
            exStyle &= ~(long)WS_EX_LAYERED;
        }
        SetWindowLongPtr(windowHandle, GWL_EXSTYLE, new IntPtr(exStyle));

        if (target.IsRaisedDesktop || keepHiddenUntilReveal)
        {
            SetLayeredWindowAttributes(windowHandle, 0, keepHiddenUntilReveal ? (byte)0 : (byte)255, LWA_ALPHA);
        }

        SetParent(windowHandle, target.ParentHandle);

        // Map global virtual-screen bounds into parent's local client coordinates (handles negative secondary monitor coords).
        var topLeft = new POINT { X = screenBounds.Left, Y = screenBounds.Top };
        MapWindowPoints(IntPtr.Zero, target.ParentHandle, ref topLeft, 1);

        uint flags = SWP_NOACTIVATE | SWP_FRAMECHANGED | SWP_SHOWWINDOW;
        if (target.InsertAfterHandle == IntPtr.Zero)
        {
            flags |= SWP_NOZORDER;
        }

        SetWindowPos(
            windowHandle,
            target.InsertAfterHandle,
            topLeft.X,
            topLeft.Y,
            screenBounds.Width,
            screenBounds.Height,
            flags);

        return true;
    }

    public static void RevealAttachedWindow(IntPtr windowHandle)
    {
        long exStyle = GetWindowLongPtr(windowHandle, GWL_EXSTYLE).ToInt64();
        if ((exStyle & (long)WS_EX_LAYERED) != 0)
        {
            SetLayeredWindowAttributes(windowHandle, 0, 255, LWA_ALPHA);
        }
    }

    /// <summary>
    /// Hides and detaches a wallpaper window silently during application shutdown to prevent a white-screen flash.
    /// </summary>
    public static void DetachSilentlyForExit(IntPtr windowHandle)
    {
        if (windowHandle == IntPtr.Zero) return;
        ShowWindow(windowHandle, SW_HIDE);
        SetWindowPos(windowHandle, IntPtr.Zero, 0, 0, 0, 0,
            SWP_HIDEWINDOW | SWP_NOACTIVATE | SWP_NOZORDER);
        SetParent(windowHandle, IntPtr.Zero);
        RefreshDesktopWallpaper();
    }

    public static void DetachToInteractiveOverlay(
        IntPtr windowHandle,
        Rectangle targetBounds,
        Rectangle fullScreenBounds,
        bool coverTaskbar = false)
    {
        SetParent(windowHandle, IntPtr.Zero);

        Rectangle rect = coverTaskbar ? fullScreenBounds : targetBounds;
        // If user has auto-hide taskbar (WorkingArea == Bounds), keep 1px gap so Windows Shell
        // doesn't treat the popup as exclusive fullscreen when coverTaskbar=false.
        int height = !coverTaskbar && rect == fullScreenBounds
            ? Math.Max(200, rect.Height - 1)
            : rect.Height;

        long style = GetWindowLongPtr(windowHandle, GWL_STYLE).ToInt64();
        style &= ~(long)(WS_CHILD | WS_OVERLAPPEDWINDOW);
        style |= (long)(WS_POPUP | WS_VISIBLE | WS_CLIPCHILDREN);
        SetWindowLongPtr(windowHandle, GWL_STYLE, new IntPtr(style));

        // Keep WS_EX_TOOLWINDOW (and strip WS_EX_APPWINDOW) so interactive desktop mode does NOT
        // add a stray application icon on the taskbar or pollute Alt+Tab.
        long exStyle = GetWindowLongPtr(windowHandle, GWL_EXSTYLE).ToInt64();
        exStyle &= ~(long)(WS_EX_APPWINDOW | WS_EX_NOACTIVATE | WS_EX_LAYERED);
        exStyle |= (long)WS_EX_TOOLWINDOW;
        SetWindowLongPtr(windowHandle, GWL_EXSTYLE, new IntPtr(exStyle));

        SetWindowPos(
            windowHandle,
            HWND_NOTOPMOST,
            rect.Left,
            rect.Top,
            rect.Width,
            height,
            SWP_FRAMECHANGED | SWP_SHOWWINDOW);

        RefreshDesktopWallpaper();
    }

    public static void HideWindowSilently(IntPtr windowHandle)
    {
        if (windowHandle == IntPtr.Zero) return;
        ShowWindow(windowHandle, SW_HIDE);
    }

    public static bool TryGetWindowBounds(IntPtr hwnd, out Rectangle bounds)
    {
        if (hwnd != IntPtr.Zero && GetWindowRect(hwnd, out RECT r))
        {
            bounds = Rectangle.FromLTRB(r.Left, r.Top, r.Right, r.Bottom);
            return true;
        }
        bounds = Rectangle.Empty;
        return false;
    }

    public static void MovePopupWindow(IntPtr hwnd, int x, int y)
    {
        if (hwnd == IntPtr.Zero) return;
        SetWindowPos(hwnd, IntPtr.Zero, x, y, 0, 0, SWP_NOSIZE | SWP_NOZORDER | SWP_NOACTIVATE);
    }

    public static void SetOnboardingWindowStyle(IntPtr windowHandle, Rectangle bounds)
    {
        SetParent(windowHandle, IntPtr.Zero);

        long style = GetWindowLongPtr(windowHandle, GWL_STYLE).ToInt64();
        style &= ~(long)(WS_CHILD | WS_POPUP);
        style |= (long)(WS_OVERLAPPEDWINDOW | WS_VISIBLE | WS_CLIPCHILDREN);
        SetWindowLongPtr(windowHandle, GWL_STYLE, new IntPtr(style));

        long exStyle = GetWindowLongPtr(windowHandle, GWL_EXSTYLE).ToInt64();
        exStyle &= ~(long)(WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE | WS_EX_LAYERED);
        exStyle |= (long)WS_EX_APPWINDOW;
        SetWindowLongPtr(windowHandle, GWL_EXSTYLE, new IntPtr(exStyle));

        SetWindowPos(
            windowHandle,
            HWND_NOTOPMOST,
            bounds.Left,
            bounds.Top,
            bounds.Width,
            bounds.Height,
            SWP_FRAMECHANGED | SWP_SHOWWINDOW);
    }

    public static void DetachFromDesktop(
        IntPtr windowHandle,
        Rectangle targetBounds,
        bool borderlessFullscreen = false,
        bool topMost = false)
    {
        SetParent(windowHandle, IntPtr.Zero);

        long style = GetWindowLongPtr(windowHandle, GWL_STYLE).ToInt64();
        style &= ~(long)(WS_CHILD | WS_POPUP | WS_OVERLAPPEDWINDOW);
        style |= (long)((borderlessFullscreen ? WS_POPUP : WS_OVERLAPPEDWINDOW) | WS_VISIBLE | WS_CLIPCHILDREN);
        SetWindowLongPtr(windowHandle, GWL_STYLE, new IntPtr(style));

        long exStyle = GetWindowLongPtr(windowHandle, GWL_EXSTYLE).ToInt64();
        exStyle &= ~(long)(WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE | WS_EX_LAYERED);
        exStyle |= (long)WS_EX_APPWINDOW;
        SetWindowLongPtr(windowHandle, GWL_EXSTYLE, new IntPtr(exStyle));

        SetWindowPos(
            windowHandle,
            topMost ? HWND_TOPMOST : HWND_NOTOPMOST,
            targetBounds.Left,
            targetBounds.Top,
            targetBounds.Width,
            targetBounds.Height,
            SWP_FRAMECHANGED | SWP_SHOWWINDOW);

        RefreshDesktopWallpaper();
    }

    /// <summary>
    /// Safely repaints the user's static desktop wallpaper without risking wiping it via a null SPI_SETDESKWALLPAPER call.
    /// </summary>
    public static void RefreshDesktopWallpaper()
    {
        try
        {
            var sb = new StringBuilder(520);
            if (SystemParametersInfoGet(SPI_GETDESKWALLPAPER, (uint)sb.Capacity, sb, 0))
            {
                string currentWallpaper = sb.ToString().TrimEnd('\0');
                if (!string.IsNullOrWhiteSpace(currentWallpaper) && File.Exists(currentWallpaper))
                {
                    SystemParametersInfo(SPI_SETDESKWALLPAPER, 0, currentWallpaper, SPIF_SENDCHANGE);
                }
            }

            IntPtr progman = FindWindow("Progman", null);
            if (progman != IntPtr.Zero)
            {
                InvalidateRect(progman, IntPtr.Zero, true);
                UpdateWindow(progman);
            }
        }
        catch
        {
            // Safe to ignore if policy blocks wallpaper refresh.
        }
    }

    public static bool IsScreenOccluded(
        Screen targetScreen,
        IntPtr selfHandle,
        bool pauseOnFullscreen,
        bool pauseOnMaximized)
    {
        if (!pauseOnFullscreen && !pauseOnMaximized) return false;

        IntPtr fg = GetForegroundWindow();
        if (fg == IntPtr.Zero || fg == selfHandle) return false;
        if (!IsWindowVisible(fg) || IsIconic(fg)) return false;

        // Ignore cloaked/suspended UWP windows.
        if (DwmGetWindowAttribute(fg, DWMWA_CLOAKED, out int cloaked, sizeof(int)) == 0 && cloaked != 0)
            return false;

        string cls = GetWindowClassName(fg);
        if (cls is "Progman" or "WorkerW" or "Shell_TrayWnd" or "Shell_SecondaryTrayWnd" or "NotifyIconOverflowWindow")
            return false;

        if (!GetWindowRect(fg, out RECT rect)) return false;
        var winRect = Rectangle.FromLTRB(rect.Left, rect.Top, rect.Right, rect.Bottom);
        Rectangle monitorArea = targetScreen.WorkingArea;
        var intersection = Rectangle.Intersect(monitorArea, winRect);
        if (intersection.IsEmpty) return false;

        double screenArea = Math.Max(1.0, (double)monitorArea.Width * monitorArea.Height);
        double coverRatio = ((double)intersection.Width * intersection.Height) / screenArea;

        if (pauseOnFullscreen && coverRatio >= 0.95)
            return true;

        if (pauseOnMaximized && IsZoomed(fg) && coverRatio >= 0.80)
            return true;

        return false;
    }

    public static bool IsPointOnDesktopSurface(POINT pt)
    {
        IntPtr hwnd = WindowFromPoint(pt);
        if (hwnd == IntPtr.Zero) return false;
        string cls = GetWindowClassName(hwnd);
        return cls is "SysListView32" or "SHELLDLL_DefView" or "Progman" or "WorkerW";
    }

    public static bool IsAnyModifierKeyDown()
    {
        return (GetAsyncKeyState(VK_CONTROL) & 0x8000) != 0 ||
               (GetAsyncKeyState(VK_SHIFT) & 0x8000) != 0 ||
               (GetAsyncKeyState(VK_MENU) & 0x8000) != 0;
    }

    private static string GetWindowClassName(IntPtr hwnd)
    {
        var sb = new StringBuilder(128);
        int len = GetClassName(hwnd, sb, sb.Capacity);
        return len > 0 ? sb.ToString() : string.Empty;
    }

    public static void SetAutoStart(bool enabled)
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunRegistryPath, writable: true);
            if (key is null) return;

            if (enabled)
            {
                string exePath = Environment.ProcessPath ?? Application.ExecutablePath;
                key.SetValue(RunValueName, $"\"{exePath}\"");
            }
            else
            {
                key.DeleteValue(RunValueName, throwOnMissingValue: false);
            }
        }
        catch
        {
            // Ignore registry permission errors in restricted environments.
        }
    }
}

/// <summary>
/// Low-level mouse hook that forwards pointer & wheel events when the cursor is over the desktop surface,
/// enabling full interactive mode while keeping the wallpaper strictly behind desktop shortcuts.
/// </summary>
internal sealed class DesktopMouseForwarder : IDisposable
{
    private const int WH_MOUSE_LL = 14;
    private const int WM_MOUSEMOVE = 0x0200;
    private const int WM_LBUTTONDOWN = 0x0201;
    private const int WM_LBUTTONUP = 0x0202;
    private const int WM_MOUSEWHEEL = 0x020A;

    private delegate IntPtr LowLevelMouseProc(int nCode, IntPtr wParam, IntPtr lParam);

    [StructLayout(LayoutKind.Sequential)]
    private struct MSLLHOOKSTRUCT
    {
        public Win32Desktop.POINT pt;
        public uint mouseData;
        public uint flags;
        public uint time;
        public IntPtr dwExtraInfo;
    }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern IntPtr SetWindowsHookEx(int idHook, LowLevelMouseProc lpfn, IntPtr hMod, uint dwThreadId);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool UnhookWindowsHookEx(IntPtr hhk);

    [DllImport("user32.dll")]
    private static extern IntPtr CallNextHookEx(IntPtr hhk, int nCode, IntPtr wParam, IntPtr lParam);

    private readonly LowLevelMouseProc _proc;
    // (kind: "move"|"down"|"up"|"wheel", localPxX, localPxY, buttonsMask, wheelDeltaY)
    private readonly Action<string, int, int, int, int> _onPointer;
    private Rectangle _cachedBounds;
    private IntPtr _hookId = IntPtr.Zero;
    private long _lastMoveTicks;
    private bool _desiredEnabled;
    private bool _allowDragAndWheel;
    private bool _pointerDownOnDesktop;
    private Win32Desktop.POINT _downPoint;

    public DesktopMouseForwarder(Rectangle initialBounds, Action<string, int, int, int, int> onPointer)
    {
        _cachedBounds = initialBounds;
        _onPointer = onPointer;
        _proc = HookCallback;
    }

    public void UpdateBounds(Rectangle bounds)
    {
        _cachedBounds = bounds;
    }

    public void SetEnabled(bool enabled, bool allowDragAndWheel = false)
    {
        _desiredEnabled = enabled;
        _allowDragAndWheel = allowDragAndWheel;
        if (enabled && _hookId == IntPtr.Zero)
        {
            InstallHook();
        }
        else if (!enabled && _hookId != IntPtr.Zero)
        {
            UninstallHook();
        }
    }

    /// <summary>
    /// Re-installs the WH_MOUSE_LL hook if currently enabled, recovering cleanly if Windows silently
    /// unhooked it during sleep/hibernate or a transient UI freeze.
    /// </summary>
    public void ReinstallIfEnabled()
    {
        if (!_desiredEnabled) return;
        UninstallHook();
        InstallHook();
    }

    private void InstallHook()
    {
        if (_hookId != IntPtr.Zero) return;
        // For WH_MOUSE_LL, hMod may be IntPtr.Zero (safer and cleaner in single-file deployments).
        _hookId = SetWindowsHookEx(WH_MOUSE_LL, _proc, IntPtr.Zero, 0);
    }

    private void UninstallHook()
    {
        if (_hookId != IntPtr.Zero)
        {
            UnhookWindowsHookEx(_hookId);
            _hookId = IntPtr.Zero;
        }
        _pointerDownOnDesktop = false;
    }

    private IntPtr HookCallback(int nCode, IntPtr wParam, IntPtr lParam)
    {
        if (nCode >= 0)
        {
            int msg = wParam.ToInt32();
            if (msg is WM_MOUSEMOVE or WM_LBUTTONDOWN or WM_LBUTTONUP or WM_MOUSEWHEEL)
            {
                var info = Marshal.PtrToStructure<MSLLHOOKSTRUCT>(lParam);
                Rectangle bounds = _cachedBounds;
                int localX = info.pt.X - bounds.Left;
                int localY = info.pt.Y - bounds.Top;

                if (msg == WM_MOUSEMOVE)
                {
                    long now = Environment.TickCount64;
                    int minInterval = _allowDragAndWheel ? 16 : 33;
                    if (now - _lastMoveTicks < minInterval)
                        return CallNextHookEx(_hookId, nCode, wParam, lParam);
                    _lastMoveTicks = now;

                    // In wallpaper click-only mode, suppress forwarding while dragging a desktop marquee.
                    if (!_allowDragAndWheel && _pointerDownOnDesktop)
                    {
                        int dx = Math.Abs(info.pt.X - _downPoint.X);
                        int dy = Math.Abs(info.pt.Y - _downPoint.Y);
                        if (dx > 6 || dy > 6)
                            return CallNextHookEx(_hookId, nCode, wParam, lParam);
                    }
                }

                if (msg == WM_MOUSEWHEEL)
                {
                    if (_allowDragAndWheel &&
                        bounds.Contains(info.pt.X, info.pt.Y) &&
                        Win32Desktop.IsPointOnDesktopSurface(info.pt))
                    {
                        short rawDelta = unchecked((short)((info.mouseData >> 16) & 0xFFFF));
                        // Chromium CDP mouseWheel uses negative deltaY for scrolling up (zoom in).
                        _onPointer("wheel", localX, localY, _pointerDownOnDesktop ? 1 : 0, -rawDelta);
                    }
                    return CallNextHookEx(_hookId, nCode, wParam, lParam);
                }

                bool onDesktop = bounds.Contains(info.pt.X, info.pt.Y) &&
                    !Win32Desktop.IsAnyModifierKeyDown() &&
                    Win32Desktop.IsPointOnDesktopSurface(info.pt);

                if (onDesktop)
                {
                    if (msg == WM_LBUTTONDOWN)
                    {
                        _pointerDownOnDesktop = true;
                        _downPoint = info.pt;
                        _onPointer("down", localX, localY, 1, 0);
                    }
                    else if (msg == WM_LBUTTONUP)
                    {
                        bool wasDrag = _pointerDownOnDesktop &&
                            (Math.Abs(info.pt.X - _downPoint.X) > 6 || Math.Abs(info.pt.Y - _downPoint.Y) > 6);
                        _pointerDownOnDesktop = false;
                        if (!_allowDragAndWheel && wasDrag)
                            return CallNextHookEx(_hookId, nCode, wParam, lParam);
                        _onPointer("up", localX, localY, 0, 0);
                    }
                    else
                    {
                        _onPointer("move", localX, localY, _pointerDownOnDesktop ? 1 : 0, 0);
                    }
                }
                else if (msg == WM_LBUTTONUP && _pointerDownOnDesktop)
                {
                    // Always release mouse button state if pointer was released outside the desktop surface.
                    _pointerDownOnDesktop = false;
                    int clampedX = Math.Clamp(localX, 0, Math.Max(0, bounds.Width - 1));
                    int clampedY = Math.Clamp(localY, 0, Math.Max(0, bounds.Height - 1));
                    _onPointer("up", clampedX, clampedY, 0, 0);
                }
            }
        }
        return CallNextHookEx(_hookId, nCode, wParam, lParam);
    }

    public void Dispose()
    {
        SetEnabled(false);
    }
}
