using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using System.Windows.Interop;
using EdgeKit.Core;

namespace edgeNotes.Services;

/// <summary>
/// Handles Win32 integration for desktop-widget behavior:
/// - Hides from Taskbar and Alt+Tab (WS_EX_TOOLWINDOW)
/// - Keeps widget pinned beneath normal windows (HWND_BOTTOM) OR pinned above all windows (HWND_TOPMOST)
/// - Survives Win+D (Show Desktop) by tracking Progman/WorkerW foreground changes
/// - Applies Windows Acrylic / Blur-Behind effects on frameless transparent windows
/// </summary>
public sealed class DesktopWindowHelper : IDisposable
{
    private const int GWL_EXSTYLE = -20;
    private const int WS_EX_TOOLWINDOW = 0x00000080;
    private const int WS_EX_APPWINDOW = 0x00040000;

    private const int WM_WINDOWPOSCHANGING = 0x0046;
    private const int WM_SYSCOMMAND = 0x0112;
    private const int SC_MINIMIZE = 0xF020;

    private const uint SWP_NOSIZE = 0x0001;
    private const uint SWP_NOMOVE = 0x0002;
    private const uint SWP_NOZORDER = 0x0004;
    private const uint SWP_NOACTIVATE = 0x0010;

    private static readonly IntPtr HWND_TOPMOST = new(-1);
    private static readonly IntPtr HWND_NOTOPMOST = new(-2);
    private static readonly IntPtr HWND_TOP = IntPtr.Zero;
    private static readonly IntPtr HWND_BOTTOM = new(1);

    private const uint EVENT_SYSTEM_FOREGROUND = 0x0003;
    private const uint WINEVENT_OUTOFCONTEXT = 0x0000;

    private IntPtr _hwnd;
    private HwndSource? _hwndSource;
    private IntPtr _winEventHook;
    private WinEventDelegate? _winEventDelegate;
    private bool _allowTopForDesktop;
    private bool _isAlwaysOnTop;
    private bool _disposed;

    public bool IsAlwaysOnTop => _isAlwaysOnTop;

    public void Attach(Window window, bool startAlwaysOnTop = false)
    {
        var helper = new WindowInteropHelper(window);
        _hwnd = helper.Handle;
        if (_hwnd == IntPtr.Zero) return;

        ApplyToolWindowStyle(_hwnd);

        // Hook WndProc to manage Z-order and block minimize
        _hwndSource = HwndSource.FromHwnd(_hwnd);
        _hwndSource?.AddHook(WndProc);

        SetAlwaysOnTop(startAlwaysOnTop);

        // Listen for foreground window changes so Win+D (WorkerW / Progman) doesn't bury the widget
        _winEventDelegate = OnForegroundChanged;
        _winEventHook = SetWinEventHook(
            EVENT_SYSTEM_FOREGROUND,
            EVENT_SYSTEM_FOREGROUND,
            IntPtr.Zero,
            _winEventDelegate,
            0,
            0,
            WINEVENT_OUTOFCONTEXT);
    }

    /// <summary>
    /// Hides any auxiliary window (e.g. EdgeDockWindow) from Taskbar and Alt+Tab.
    /// </summary>
    public static void ApplyToolWindowStyle(Window window)
    {
        var hwnd = new WindowInteropHelper(window).Handle;
        if (hwnd != IntPtr.Zero)
        {
            ApplyToolWindowStyle(hwnd);
        }
    }

    private static void ApplyToolWindowStyle(IntPtr hwnd)
    {
        var exStyle = GetWindowLongPtr(hwnd, GWL_EXSTYLE).ToInt64();
        exStyle |= WS_EX_TOOLWINDOW;
        exStyle &= ~WS_EX_APPWINDOW;
        SetWindowLongPtr(hwnd, GWL_EXSTYLE, new IntPtr(exStyle));
    }

    public void SetAlwaysOnTop(bool alwaysOnTop)
    {
        _isAlwaysOnTop = alwaysOnTop;
        if (_hwnd == IntPtr.Zero) return;

        if (alwaysOnTop)
        {
            SetWindowPos(_hwnd, HWND_TOPMOST, 0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE);
        }
        else
        {
            SetWindowPos(_hwnd, HWND_NOTOPMOST, 0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE);
            SendToBottom();
        }
    }

    public void SendToBottom()
    {
        if (_hwnd == IntPtr.Zero || _isAlwaysOnTop) return;
        _allowTopForDesktop = false;
        SetWindowPos(_hwnd, HWND_BOTTOM, 0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE);
    }

    private void RaiseAboveDesktop()
    {
        if (_hwnd == IntPtr.Zero || _isAlwaysOnTop) return;
        _allowTopForDesktop = true;
        SetWindowPos(_hwnd, HWND_TOP, 0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE);
        _allowTopForDesktop = false;
    }

    private void OnForegroundChanged(
        IntPtr hWinEventHook,
        uint eventType,
        IntPtr hwnd,
        int idObject,
        int idChild,
        uint dwEventThread,
        uint dwmsEventTime)
    {
        if (_hwnd == IntPtr.Zero || hwnd == IntPtr.Zero || hwnd == _hwnd || _isAlwaysOnTop) return;

        var className = GetWindowClassName(hwnd);
        if (className is "WorkerW" or "Progman")
        {
            // User pressed Win+D or clicked desktop: keep widget visible right above desktop icons
            RaiseAboveDesktop();
        }
        else
        {
            // Normal app focused: keep widget below normal windows
            SendToBottom();
        }
    }

    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == WM_SYSCOMMAND && (wParam.ToInt32() & 0xFFF0) == SC_MINIMIZE)
        {
            handled = true;
            return IntPtr.Zero;
        }

        if (msg == WM_WINDOWPOSCHANGING && !_allowTopForDesktop && !_isAlwaysOnTop)
        {
            var wp = Marshal.PtrToStructure<WINDOWPOS>(lParam);
            if ((wp.flags & SWP_NOZORDER) == 0)
            {
                wp.hwndInsertAfter = HWND_BOTTOM;
                Marshal.StructureToPtr(wp, lParam, false);
            }
        }

        return IntPtr.Zero;
    }

    public static Point GetCursorScreenPosition(Window referenceWindow)
    {
        GetCursorPos(out var pt);
        var source = PresentationSource.FromVisual(referenceWindow);
        if (source?.CompositionTarget != null)
        {
            var transform = source.CompositionTarget.TransformFromDevice;
            return transform.Transform(new Point(pt.X, pt.Y));
        }
        return new Point(pt.X, pt.Y);
    }

    public static void ApplyBackdrop(
        Window window,
        BackdropEffect effect,
        AppTheme theme,
        double opacity,
        System.Windows.Media.Color? customBaseColor = null)
    {
        var hwnd = new WindowInteropHelper(window).Handle;
        if (hwnd == IntPtr.Zero) return;

        var accent = new AccentPolicy();

        switch (effect)
        {
            case BackdropEffect.Acrylic:
                accent.AccentState = AccentState.ACCENT_ENABLE_ACRYLICBLURBEHIND;
                accent.AccentFlags = 2;
                accent.GradientColor = BuildAbgrTint(theme, opacity, customBaseColor);
                break;

            case BackdropEffect.Mica:
                accent.AccentState = AccentState.ACCENT_ENABLE_BLURBEHIND;
                accent.AccentFlags = 2;
                accent.GradientColor = BuildAbgrTint(theme, opacity * 0.7, customBaseColor);
                break;

            case BackdropEffect.None:
            default:
                accent.AccentState = AccentState.ACCENT_DISABLED;
                accent.AccentFlags = 0;
                accent.GradientColor = 0;
                break;
        }

        var size = Marshal.SizeOf(accent);
        var ptr = Marshal.AllocHGlobal(size);
        try
        {
            Marshal.StructureToPtr(accent, ptr, false);
            var data = new WindowCompositionAttributeData
            {
                Attribute = WindowCompositionAttribute.WCA_ACCENT_POLICY,
                SizeOfData = size,
                Data = ptr
            };
            SetWindowCompositionAttribute(hwnd, ref data);
        }
        finally
        {
            Marshal.FreeHGlobal(ptr);
        }
    }

    private static uint BuildAbgrTint(AppTheme theme, double opacity, System.Windows.Media.Color? customBaseColor = null)
    {
        var alpha = (byte)Math.Clamp((int)(opacity * 145), 18, 215);
        byte r, g, b;
        if (customBaseColor.HasValue)
        {
            r = customBaseColor.Value.R;
            g = customBaseColor.Value.G;
            b = customBaseColor.Value.B;
        }
        else if (theme == AppTheme.Dark)
        {
            r = 16; g = 25; b = 53;    // #101935 (Deep Navy)
        }
        else
        {
            r = 255; g = 249; b = 216; // #FFF9D8
        }

        return ((uint)alpha << 24) | ((uint)b << 16) | ((uint)g << 8) | r;
    }

    private static string GetWindowClassName(IntPtr hwnd)
    {
        var sb = new StringBuilder(64);
        var len = GetClassName(hwnd, sb, sb.Capacity);
        return len > 0 ? sb.ToString() : string.Empty;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;

        if (_winEventHook != IntPtr.Zero)
        {
            UnhookWinEvent(_winEventHook);
            _winEventHook = IntPtr.Zero;
        }

        _hwndSource?.RemoveHook(WndProc);
        _hwndSource = null;
        _winEventDelegate = null;
    }

    #region P/Invoke

    private delegate void WinEventDelegate(
        IntPtr hWinEventHook, uint eventType, IntPtr hwnd,
        int idObject, int idChild, uint dwEventThread, uint dwmsEventTime);

    [StructLayout(LayoutKind.Sequential)]
    private struct POINT
    {
        public int X;
        public int Y;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct WINDOWPOS
    {
        public IntPtr hwnd;
        public IntPtr hwndInsertAfter;
        public int x;
        public int y;
        public int cx;
        public int cy;
        public uint flags;
    }

    private enum AccentState
    {
        ACCENT_DISABLED = 0,
        ACCENT_ENABLE_BLURBEHIND = 3,
        ACCENT_ENABLE_ACRYLICBLURBEHIND = 4
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct AccentPolicy
    {
        public AccentState AccentState;
        public int AccentFlags;
        public uint GradientColor;
        public int AnimationId;
    }

    private enum WindowCompositionAttribute
    {
        WCA_ACCENT_POLICY = 19
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct WindowCompositionAttributeData
    {
        public WindowCompositionAttribute Attribute;
        public IntPtr Data;
        public int SizeOfData;
    }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool SetWindowPos(
        IntPtr hWnd, IntPtr hWndInsertAfter, int X, int Y, int cx, int cy, uint uFlags);

    private static IntPtr GetWindowLongPtr(IntPtr hWnd, int nIndex)
        => IntPtr.Size == 8 ? GetWindowLongPtr64(hWnd, nIndex) : new IntPtr(GetWindowLong32(hWnd, nIndex));

    private static IntPtr SetWindowLongPtr(IntPtr hWnd, int nIndex, IntPtr dwNewLong)
        => IntPtr.Size == 8 ? SetWindowLongPtr64(hWnd, nIndex, dwNewLong) : new IntPtr(SetWindowLong32(hWnd, nIndex, dwNewLong.ToInt32()));

    [DllImport("user32.dll", EntryPoint = "GetWindowLong")]
    private static extern int GetWindowLong32(IntPtr hWnd, int nIndex);

    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtr")]
    private static extern IntPtr GetWindowLongPtr64(IntPtr hWnd, int nIndex);

    [DllImport("user32.dll", EntryPoint = "SetWindowLong")]
    private static extern int SetWindowLong32(IntPtr hWnd, int nIndex, int dwNewLong);

    [DllImport("user32.dll", EntryPoint = "SetWindowLongPtr")]
    private static extern IntPtr SetWindowLongPtr64(IntPtr hWnd, int nIndex, IntPtr dwNewLong);

    [DllImport("user32.dll")]
    private static extern IntPtr SetWinEventHook(
        uint eventMin, uint eventMax, IntPtr hmodWinEventProc,
        WinEventDelegate lpfnWinEventProc, uint idProcess, uint idThread, uint dwFlags);

    [DllImport("user32.dll")]
    private static extern bool UnhookWinEvent(IntPtr hWinEventHook);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetClassName(IntPtr hWnd, StringBuilder lpClassName, int nMaxCount);

    [DllImport("user32.dll")]
    private static extern int SetWindowCompositionAttribute(IntPtr hwnd, ref WindowCompositionAttributeData data);

    [DllImport("user32.dll")]
    private static extern bool GetCursorPos(out POINT lpPoint);

    #endregion
}
