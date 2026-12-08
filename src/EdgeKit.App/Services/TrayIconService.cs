using System.Runtime.InteropServices;
using System.Windows;
using EdgeKit.Core;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Interop;
using System.Windows.Threading;

namespace edgeNotes.Services;

/// <summary>
/// Ultra-lightweight native Win32 System Tray (Shell_NotifyIconW) service.
/// Zero System.Windows.Forms or System.Drawing dependencies.
/// Handles early Windows startup (before taskbar is ready) and Explorer restarts via TaskbarCreated.
/// </summary>
public sealed class TrayIconService : IDisposable
{
    private const int WM_APP = 0x8000;
    private const int WM_TRAYCALLBACK = WM_APP + 1;
    private const int WM_LBUTTONDBLCLK = 0x0203;
    private const int WM_RBUTTONUP = 0x0205;
    private const int WM_CONTEXTMENU = 0x007B;
    private const int NIN_BALLOONUSERCLICK = 0x0405;

    private const uint NIM_ADD = 0x00000000;
    private const uint NIM_MODIFY = 0x00000001;
    private const uint NIM_DELETE = 0x00000002;
    private const uint NIF_MESSAGE = 0x00000001;
    private const uint NIF_ICON = 0x00000002;
    private const uint NIF_TIP = 0x00000004;
    private const uint NIF_INFO = 0x00000010;

    private const uint NIIF_INFO = 0x00000001;
    private const uint NIIF_USER = 0x00000004;
    private const uint NIIF_LARGE_ICON = 0x00000020;

    private static readonly IntPtr IDI_APPLICATION = new(32512);

    private readonly HwndSource _messageSink;
    private readonly ContextMenu _contextMenu;
    private readonly MenuItem _toggleVisibilityItem;
    private readonly MenuItem _toggleLockItem;
    private readonly MenuItem _historyItem;
    private readonly MenuItem _settingsItem;
    private readonly MenuItem _exitItem;
    private readonly uint _taskbarCreatedMessage;
    private DispatcherTimer? _retryTimer;
    private int _retryCount;
    private NOTIFYICONDATA _nid;
    private bool _lastIsVisible = true;
    private bool _lastIsLocked;
    private bool _disposed;

    public event EventHandler? ToggleVisibilityRequested;
    public event EventHandler? ToggleLockRequested;
    public event EventHandler? OpenHistoryRequested;
    public event EventHandler? OpenSettingsRequested;
    public event EventHandler? ExitRequested;
    public event EventHandler? NotificationClicked;

    public TrayIconService()
    {
        // Invisible top-level window (not HWND_MESSAGE) so we receive TaskbarCreated broadcasts
        var parameters = new HwndSourceParameters("edgeNotesTraySink")
        {
            Width = 0,
            Height = 0,
            WindowStyle = 0
        };
        _messageSink = new HwndSource(parameters);
        _messageSink.AddHook(WndProc);

        _taskbarCreatedMessage = RegisterWindowMessage("TaskbarCreated");

        _contextMenu = new ContextMenu
        {
            Placement = PlacementMode.MousePoint
        };

        _toggleVisibilityItem = new MenuItem { Header = Loc.Get("Str_MenuHideWidget", "Hide Widget") };
        _toggleVisibilityItem.Click += (_, _) => ToggleVisibilityRequested?.Invoke(this, EventArgs.Empty);

        _toggleLockItem = new MenuItem { Header = Loc.Get("Str_MenuLock", "Lock Position"), IsCheckable = false };
        _toggleLockItem.Click += (_, _) => ToggleLockRequested?.Invoke(this, EventArgs.Empty);

        _historyItem = new MenuItem { Header = Loc.Get("Str_MenuHistory", "History & Statistics") };
        _historyItem.Click += (_, _) => OpenHistoryRequested?.Invoke(this, EventArgs.Empty);

        _settingsItem = new MenuItem { Header = Loc.Get("Str_MenuSettings", "Settings") };
        _settingsItem.Click += (_, _) => OpenSettingsRequested?.Invoke(this, EventArgs.Empty);

        _exitItem = new MenuItem { Header = Loc.Get("Str_MenuExit", "Exit") };
        _exitItem.Click += (_, _) => ExitRequested?.Invoke(this, EventArgs.Empty);

        _contextMenu.Items.Add(_toggleVisibilityItem);
        _contextMenu.Items.Add(_toggleLockItem);
        _contextMenu.Items.Add(new Separator());
        _contextMenu.Items.Add(_historyItem);
        _contextMenu.Items.Add(_settingsItem);
        _contextMenu.Items.Add(new Separator());
        _contextMenu.Items.Add(_exitItem);

        // Load the embedded <ApplicationIcon> directly from the EXE module
        var hModule = GetModuleHandle(null);
        var hIcon = LoadIcon(hModule, IDI_APPLICATION);
        if (hIcon == IntPtr.Zero)
        {
            hIcon = LoadIcon(IntPtr.Zero, IDI_APPLICATION);
        }

        _nid = new NOTIFYICONDATA
        {
            cbSize = Marshal.SizeOf<NOTIFYICONDATA>(),
            hWnd = _messageSink.Handle,
            uID = 1,
            uFlags = NIF_MESSAGE | NIF_ICON | NIF_TIP,
            uCallbackMessage = WM_TRAYCALLBACK,
            hIcon = hIcon,
            szTip = Loc.Get("Str_TrayTooltip", "edgeNotes")
        };

        if (!Shell_NotifyIcon(NIM_ADD, ref _nid))
        {
            StartRetryTimer();
        }
    }

    private void StartRetryTimer()
    {
        if (_disposed) return;

        _retryTimer?.Stop();
        _retryCount = 0;
        _retryTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
        _retryTimer.Tick += (_, _) =>
        {
            if (_disposed)
            {
                _retryTimer?.Stop();
                return;
            }

            _retryCount++;
            if (Shell_NotifyIcon(NIM_ADD, ref _nid) || _retryCount >= 10)
            {
                _retryTimer?.Stop();
                _retryTimer = null;
            }
        };
        _retryTimer.Start();
    }

    public void UpdateState(bool isWidgetVisible, bool isLocked)
    {
        _lastIsVisible = isWidgetVisible;
        _lastIsLocked = isLocked;
        _toggleVisibilityItem.Header = isWidgetVisible
            ? Loc.Get("Str_MenuHideWidget", "Hide Widget")
            : Loc.Get("Str_MenuShowWidget", "Show Widget");
        _toggleLockItem.Header = isLocked
            ? Loc.Get("Str_MenuUnlock", "Unlock Position")
            : Loc.Get("Str_MenuLock", "Lock Position");
        _toggleLockItem.IsChecked = isLocked;
    }

    public void RefreshLocalization()
    {
        if (_disposed) return;

        UpdateState(_lastIsVisible, _lastIsLocked);
        _historyItem.Header = Loc.Get("Str_MenuHistory", "History & Statistics");
        _settingsItem.Header = Loc.Get("Str_MenuSettings", "Settings");
        _exitItem.Header = Loc.Get("Str_MenuExit", "Exit");

        _nid.szTip = Loc.Get("Str_TrayTooltip", "edgeNotes");
        var tipUpdate = _nid;
        tipUpdate.uFlags = NIF_TIP;
        Shell_NotifyIcon(NIM_MODIFY, ref tipUpdate);
    }

    public void ShowNotification(string title, string message)
    {
        if (_disposed) return;

        var safeTitle = title.Length > 63 ? title[..63] : title;
        var safeMessage = message.Length > 255 ? message[..252] + "..." : message;

        var balloon = _nid;
        balloon.cbSize = Marshal.SizeOf<NOTIFYICONDATA>();
        balloon.uFlags = NIF_INFO;
        balloon.szInfoTitle = safeTitle;
        balloon.szInfo = safeMessage;
        balloon.uTimeoutOrVersion = 10000;
        balloon.dwInfoFlags = _nid.hIcon != IntPtr.Zero
            ? NIIF_USER | NIIF_LARGE_ICON
            : NIIF_INFO;
        balloon.hBalloonIcon = _nid.hIcon;

        Shell_NotifyIcon(NIM_MODIFY, ref balloon);
    }

    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (_taskbarCreatedMessage != 0 && (uint)msg == _taskbarCreatedMessage)
        {
            _retryTimer?.Stop();
            _retryTimer = null;
            if (!Shell_NotifyIcon(NIM_ADD, ref _nid))
            {
                StartRetryTimer();
            }
            return IntPtr.Zero;
        }

        if (msg == WM_TRAYCALLBACK)
        {
            var eventId = lParam.ToInt32() & 0xFFFF;
            if (eventId == WM_LBUTTONDBLCLK)
            {
                ToggleVisibilityRequested?.Invoke(this, EventArgs.Empty);
                handled = true;
            }
            else if (eventId is WM_RBUTTONUP or WM_CONTEXTMENU)
            {
                SetForegroundWindow(_messageSink.Handle);
                _contextMenu.IsOpen = true;
                handled = true;
            }
            else if (eventId == NIN_BALLOONUSERCLICK)
            {
                NotificationClicked?.Invoke(this, EventArgs.Empty);
                handled = true;
            }
        }

        return IntPtr.Zero;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;

        _retryTimer?.Stop();
        _retryTimer = null;
        _contextMenu.IsOpen = false;
        Shell_NotifyIcon(NIM_DELETE, ref _nid);
        _messageSink.RemoveHook(WndProc);
        _messageSink.Dispose();
    }

    #region P/Invoke

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct NOTIFYICONDATA
    {
        public int cbSize;
        public IntPtr hWnd;
        public uint uID;
        public uint uFlags;
        public uint uCallbackMessage;
        public IntPtr hIcon;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)]
        public string szTip;
        public uint dwState;
        public uint dwStateMask;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)]
        public string szInfo;
        public uint uTimeoutOrVersion;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 64)]
        public string szInfoTitle;
        public uint dwInfoFlags;
        public Guid guidItem;
        public IntPtr hBalloonIcon;
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern bool Shell_NotifyIcon(uint dwMessage, ref NOTIFYICONDATA lpdata);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr GetModuleHandle(string? lpModuleName);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr LoadIcon(IntPtr hInstance, IntPtr lpIconName);

    [DllImport("user32.dll")]
    private static extern bool SetForegroundWindow(IntPtr hWnd);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern uint RegisterWindowMessage(string lpString);

    #endregion
}
