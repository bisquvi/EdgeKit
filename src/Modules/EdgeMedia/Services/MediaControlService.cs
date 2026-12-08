using System.Runtime.InteropServices;
using System.Windows.Threading;

namespace edgeNotes.Services;

public sealed class MediaStateSnapshot
{
    public bool HasSession { get; init; }
    public string Title { get; init; } = string.Empty;
    public string Artist { get; init; } = string.Empty;
    public string SourceApp { get; init; } = string.Empty;
    public bool IsPlaying { get; init; }
    public TimeSpan Position { get; init; }
    public TimeSpan Duration { get; init; }
    public bool CanSeek { get; init; }
    public int VolumePercent { get; init; } = 100;
    public bool IsMuted { get; init; }
}

/// <summary>
/// Ultra-lightweight Windows Media (SMTC) + Core Audio Volume service.
/// Uses direct WinRT ABI COM interop (zero external NuGet/WinRT runtime bloat).
/// Polling runs ONLY when the Media module is both enabled and actively visible.
/// </summary>
public sealed class MediaControlService : IDisposable
{
    private readonly DispatcherTimer _pollTimer;
    private readonly object _comLock = new();

    private IntPtr _sessionManager;
    private string _lastActiveAumid = string.Empty;
    private bool _comInitialized;
    private bool _isEnabled = true;
    private bool _isViewActive;
    private bool _pollInFlight;
    private bool _disposed;

    public MediaStateSnapshot CurrentState { get; private set; } = new();
    public bool IsEnabled => _isEnabled;

    public event EventHandler<MediaStateSnapshot>? StateUpdated;

    private static readonly TimeSpan ActivePollInterval = TimeSpan.FromMilliseconds(1150);
    private static readonly TimeSpan IdlePollInterval = TimeSpan.FromMilliseconds(2500);

    public MediaControlService()
    {
        _pollTimer = new DispatcherTimer { Interval = ActivePollInterval };
        _pollTimer.Tick += async (_, _) => await RefreshNowAsync();
    }

    public void SetEnabled(bool enabled)
    {
        if (_isEnabled == enabled) return;
        _isEnabled = enabled;

        if (!_isEnabled)
        {
            _pollTimer.Stop();
            ReleaseSessionManager();
            CoreAudioHelper.ReleaseCachedEndpoint();
            CurrentState = new MediaStateSnapshot();
            StateUpdated?.Invoke(this, CurrentState);
        }
        else if (_isViewActive)
        {
            _pollTimer.Start();
            _ = RefreshNowAsync();
        }
    }

    /// <summary>
    /// Starts or stops lightweight polling depending on whether the Media card is currently visible.
    /// When the user is viewing Notes/Pomodoro or docked idle, zero polling and zero COM handles remain!
    /// </summary>
    public void SetViewActive(bool active)
    {
        _isViewActive = active;
        if (!_isEnabled || _disposed)
        {
            _pollTimer.Stop();
            return;
        }

        if (_isViewActive)
        {
            if (!_pollTimer.IsEnabled)
            {
                _pollTimer.Start();
            }
            _ = RefreshNowAsync();
        }
        else
        {
            _pollTimer.Stop();
            ReleaseSessionManager();
            CoreAudioHelper.ReleaseCachedEndpoint();
        }
    }

    public async Task RefreshNowAsync()
    {
        if (!_isEnabled || _disposed || _pollInFlight) return;
        _pollInFlight = true;

        try
        {
            var snapshot = await Task.Run(QueryCurrentMediaState);
            if (_disposed || !_isEnabled) return;

            // Adaptive polling: snappy 1.15s while playing, relaxed 2.5s when paused or no media session
            var targetInterval = (snapshot.HasSession && snapshot.IsPlaying)
                ? ActivePollInterval
                : IdlePollInterval;
            if (_pollTimer.Interval != targetInterval)
            {
                _pollTimer.Interval = targetInterval;
            }

            if (!SnapshotsVisuallyEqual(CurrentState, snapshot))
            {
                CurrentState = snapshot;
                StateUpdated?.Invoke(this, snapshot);
            }
        }
        catch
        {
            // Keep UI resilient if media host restarts
        }
        finally
        {
            _pollInFlight = false;
        }
    }

    private static bool SnapshotsVisuallyEqual(MediaStateSnapshot a, MediaStateSnapshot b) =>
        a.HasSession == b.HasSession &&
        a.IsPlaying == b.IsPlaying &&
        a.IsMuted == b.IsMuted &&
        a.VolumePercent == b.VolumePercent &&
        (int)a.Position.TotalSeconds == (int)b.Position.TotalSeconds &&
        (int)a.Duration.TotalSeconds == (int)b.Duration.TotalSeconds &&
        string.Equals(a.Title, b.Title, StringComparison.Ordinal) &&
        string.Equals(a.Artist, b.Artist, StringComparison.Ordinal) &&
        string.Equals(a.SourceApp, b.SourceApp, StringComparison.Ordinal);

    public async Task TogglePlayPauseAsync()
    {
        if (!_isEnabled || _disposed) return;
        await Task.Run(() => ExecuteSessionCommand(SessionCommand.TogglePlayPause, 0));
        await Task.Delay(150);
        await RefreshNowAsync();
        // Second lightweight refresh catches background browser tabs that take 200-400ms to update SMTC status
        await Task.Delay(300);
        await RefreshNowAsync();
    }

    public async Task NextAsync()
    {
        if (!_isEnabled || _disposed) return;
        await Task.Run(() => ExecuteSessionCommand(SessionCommand.Next, 0));
        await Task.Delay(180);
        await RefreshNowAsync();
    }

    public async Task PreviousAsync()
    {
        if (!_isEnabled || _disposed) return;
        await Task.Run(() => ExecuteSessionCommand(SessionCommand.Previous, 0));
        await Task.Delay(180);
        await RefreshNowAsync();
    }

    public async Task SeekBySecondsAsync(int deltaSeconds)
    {
        if (!_isEnabled || _disposed) return;
        await Task.Run(() => ExecuteSessionCommand(SessionCommand.SeekDelta, deltaSeconds));
        await Task.Delay(120);
        await RefreshNowAsync();
    }

    public void SetVolume(int percent)
    {
        if (!_isEnabled || _disposed) return;
        var clamped = Math.Clamp(percent, 0, 100);
        CoreAudioHelper.SetMasterVolume(clamped / 100f);

        CurrentState = new MediaStateSnapshot
        {
            HasSession = CurrentState.HasSession,
            Title = CurrentState.Title,
            Artist = CurrentState.Artist,
            SourceApp = CurrentState.SourceApp,
            IsPlaying = CurrentState.IsPlaying,
            Position = CurrentState.Position,
            Duration = CurrentState.Duration,
            CanSeek = CurrentState.CanSeek,
            VolumePercent = clamped,
            IsMuted = clamped == 0
        };
        StateUpdated?.Invoke(this, CurrentState);
    }

    public void ToggleMute()
    {
        if (!_isEnabled || _disposed) return;
        var muted = CoreAudioHelper.ToggleMute();
        var (vol, _) = CoreAudioHelper.GetMasterVolume();

        CurrentState = new MediaStateSnapshot
        {
            HasSession = CurrentState.HasSession,
            Title = CurrentState.Title,
            Artist = CurrentState.Artist,
            SourceApp = CurrentState.SourceApp,
            IsPlaying = CurrentState.IsPlaying,
            Position = CurrentState.Position,
            Duration = CurrentState.Duration,
            CanSeek = CurrentState.CanSeek,
            VolumePercent = (int)Math.Round(vol * 100f),
            IsMuted = muted
        };
        StateUpdated?.Invoke(this, CurrentState);
    }

    private enum SessionCommand
    {
        TogglePlayPause,
        Next,
        Previous,
        SeekDelta
    }

    private MediaStateSnapshot QueryCurrentMediaState()
    {
        var (volScalar, isMuted) = CoreAudioHelper.GetMasterVolume();
        var volPercent = (int)Math.Round(volScalar * 100f);

        lock (_comLock)
        {
            if (!EnsureSessionManager())
            {
                return new MediaStateSnapshot { VolumePercent = volPercent, IsMuted = isMuted };
            }

            var session = PickBestSession(_sessionManager);
            if (session == IntPtr.Zero)
            {
                return new MediaStateSnapshot { VolumePercent = volPercent, IsMuted = isMuted };
            }

            try
            {
                var aumid = WinRtSmtc.GetSourceAppUserModelId(session);
                var status = WinRtSmtc.GetPlaybackStatus(session);
                var isPlaying = status == 4; // Playing
                if (!string.IsNullOrWhiteSpace(aumid) && (isPlaying || string.IsNullOrWhiteSpace(_lastActiveAumid)))
                {
                    _lastActiveAumid = aumid;
                }

                var (title, artist) = WinRtSmtc.GetMediaProperties(session);
                var (startTicks, endTicks, posTicks, lastUpdatedFileTime) = WinRtSmtc.GetTimeline(session);

                var duration = endTicks > startTicks ? TimeSpan.FromTicks(endTicks - startTicks) : TimeSpan.Zero;
                var position = posTicks > startTicks ? TimeSpan.FromTicks(posTicks - startTicks) : TimeSpan.Zero;

                if (isPlaying && lastUpdatedFileTime > 0 && duration > TimeSpan.Zero)
                {
                    try
                    {
                        var updatedUtc = DateTimeOffset.FromFileTime(lastUpdatedFileTime);
                        var elapsed = DateTimeOffset.UtcNow - updatedUtc;
                        if (elapsed > TimeSpan.Zero && elapsed < TimeSpan.FromHours(6))
                        {
                            position += elapsed;
                            if (position > duration) position = duration;
                        }
                    }
                    catch
                    {
                        // Ignore invalid file time
                    }
                }

                var hasInfo = !string.IsNullOrWhiteSpace(title) || !string.IsNullOrWhiteSpace(aumid);
                return new MediaStateSnapshot
                {
                    HasSession = hasInfo,
                    Title = string.IsNullOrWhiteSpace(title) ? aumid : title.Trim(),
                    Artist = artist.Trim(),
                    SourceApp = FormatSourceAppName(aumid, title, artist),
                    IsPlaying = isPlaying,
                    Position = position,
                    Duration = duration,
                    CanSeek = duration > TimeSpan.Zero,
                    VolumePercent = volPercent,
                    IsMuted = isMuted
                };
            }
            finally
            {
                Marshal.Release(session);
            }
        }
    }

    private void ExecuteSessionCommand(SessionCommand cmd, int seekDeltaSeconds)
    {
        lock (_comLock)
        {
            if (!EnsureSessionManager())
            {
                if (cmd == SessionCommand.TogglePlayPause)
                    SendMediaPlayPauseKey();
                return;
            }

            var session = PickBestSession(_sessionManager);
            if (session == IntPtr.Zero)
            {
                if (cmd == SessionCommand.TogglePlayPause)
                    SendMediaPlayPauseKey();
                return;
            }

            try
            {
                switch (cmd)
                {
                    case SessionCommand.TogglePlayPause:
                        var wasPlaying = WinRtSmtc.GetPlaybackStatus(session) == 4;
                        if (wasPlaying)
                        {
                            if (!WinRtSmtc.TryPause(session))
                                WinRtSmtc.TryTogglePlayPause(session);
                        }
                        else
                        {
                            var aumid = WinRtSmtc.GetSourceAppUserModelId(session);
                            var (canPlay, canToggle) = WinRtSmtc.GetPlayCapabilities(session);

                            // Stage 1: Try explicit Play (or TogglePlayPause if session only advertises toggle)
                            if (canPlay || !canToggle)
                            {
                                WinRtSmtc.TryPlay(session);
                            }
                            else
                            {
                                WinRtSmtc.TryTogglePlayPause(session);
                            }

                            var becamePlaying = WaitForPlayingStatus(session, maxWaitMs: 320);

                            // Stage 2: If explicit TryPlay didn't start playback, try TryTogglePlayPause
                            if (!becamePlaying && canPlay && canToggle)
                            {
                                WinRtSmtc.TryTogglePlayPause(session);
                                becamePlaying = WaitForPlayingStatus(session, maxWaitMs: 280);
                            }

                            // Stage 3: Send play-only WM_APPCOMMAND (APPCOMMAND_MEDIA_PLAY = 46, never pauses!)
                            // directly to the media app's top-level window to wake occluded/throttled browser loops.
                            if (!becamePlaying)
                            {
                                SendAppCommandPlayToMediaWindows(aumid);
                                WaitForPlayingStatus(session, maxWaitMs: 250);
                            }
                        }
                        break;
                    case SessionCommand.Next:
                        WinRtSmtc.TrySkipNext(session);
                        break;
                    case SessionCommand.Previous:
                        WinRtSmtc.TrySkipPrevious(session);
                        break;
                    case SessionCommand.SeekDelta:
                        var status = WinRtSmtc.GetPlaybackStatus(session);
                        var isPlaying = status == 4;
                        var (startTicks, endTicks, posTicks, lastUpdatedFileTime) = WinRtSmtc.GetTimeline(session);
                        var currentTicks = posTicks;
                        if (isPlaying && lastUpdatedFileTime > 0)
                        {
                            try
                            {
                                var elapsed = DateTimeOffset.UtcNow - DateTimeOffset.FromFileTime(lastUpdatedFileTime);
                                if (elapsed > TimeSpan.Zero && elapsed < TimeSpan.FromHours(6))
                                {
                                    currentTicks += elapsed.Ticks;
                                }
                            }
                            catch { /* ignore */ }
                        }

                        var targetTicks = currentTicks + TimeSpan.FromSeconds(seekDeltaSeconds).Ticks;
                        if (targetTicks < startTicks) targetTicks = startTicks;
                        if (endTicks > startTicks && targetTicks > endTicks) targetTicks = endTicks;

                        WinRtSmtc.TryChangePlaybackPosition(session, targetTicks);
                        break;
                }
            }
            finally
            {
                Marshal.Release(session);
            }
        }
    }

    private bool EnsureSessionManager()
    {
        if (_sessionManager != IntPtr.Zero) return true;

        if (!_comInitialized)
        {
            WinRtSmtc.EnsureWinRtInitialized();
            _comInitialized = true;
        }

        _sessionManager = WinRtSmtc.RequestSessionManager();
        return _sessionManager != IntPtr.Zero;
    }

    private void ReleaseSessionManager()
    {
        lock (_comLock)
        {
            if (_sessionManager != IntPtr.Zero)
            {
                Marshal.Release(_sessionManager);
                _sessionManager = IntPtr.Zero;
            }
        }
    }

    private IntPtr PickBestSession(IntPtr manager)
    {
        var current = WinRtSmtc.GetCurrentSession(manager);
        if (current != IntPtr.Zero && WinRtSmtc.GetPlaybackStatus(current) == 4)
        {
            return current;
        }

        IntPtr lastMatched = IntPtr.Zero;
        var sessions = WinRtSmtc.GetSessions(manager);
        if (sessions != IntPtr.Zero)
        {
            try
            {
                var count = WinRtSmtc.GetVectorSize(sessions);
                for (uint i = 0; i < count; i++)
                {
                    var s = WinRtSmtc.GetVectorAt(sessions, i);
                    if (s == IntPtr.Zero) continue;

                    if (WinRtSmtc.GetPlaybackStatus(s) == 4)
                    {
                        if (current != IntPtr.Zero) Marshal.Release(current);
                        if (lastMatched != IntPtr.Zero) Marshal.Release(lastMatched);
                        return s;
                    }

                    if (lastMatched == IntPtr.Zero && !string.IsNullOrWhiteSpace(_lastActiveAumid))
                    {
                        var aumid = WinRtSmtc.GetSourceAppUserModelId(s);
                        if (string.Equals(aumid, _lastActiveAumid, StringComparison.OrdinalIgnoreCase))
                        {
                            lastMatched = s;
                            continue;
                        }
                    }

                    if (current == IntPtr.Zero)
                    {
                        current = s;
                    }
                    else
                    {
                        Marshal.Release(s);
                    }
                }
            }
            finally
            {
                Marshal.Release(sessions);
            }
        }

        if (lastMatched != IntPtr.Zero)
        {
            if (current != IntPtr.Zero) Marshal.Release(current);
            return lastMatched;
        }

        return current;
    }

    private static bool WaitForPlayingStatus(IntPtr session, int maxWaitMs)
    {
        var steps = Math.Max(1, maxWaitMs / 45);
        for (var i = 0; i < steps; i++)
        {
            Thread.Sleep(45);
            if (WinRtSmtc.GetPlaybackStatus(session) == 4)
            {
                return true;
            }
        }
        return false;
    }

    private static void SendAppCommandPlayToMediaWindows(string aumid)
    {
        const uint WM_APPCOMMAND = 0x0319;
        const int APPCOMMAND_MEDIA_PLAY = 46; // Play-only (never pauses!)
        var lParam = new IntPtr(APPCOMMAND_MEDIA_PLAY << 16);

        var lower = aumid.ToLowerInvariant();
        string targetProcHint = string.Empty;
        if (lower.Contains("chrome")) targetProcHint = "chrome";
        else if (lower.Contains("msedge") || lower.Contains("edge")) targetProcHint = "msedge";
        else if (lower.Contains("brave")) targetProcHint = "brave";
        else if (lower.Contains("opera")) targetProcHint = "opera";
        else if (lower.Contains("firefox")) targetProcHint = "firefox";
        else if (lower.Contains("spotify")) targetProcHint = "spotify";

        EnumWindows((hwnd, _) =>
        {
            if (!IsWindowVisible(hwnd) || GetWindowTextLength(hwnd) == 0) return true;

            GetWindowThreadProcessId(hwnd, out var pid);
            if (pid == 0) return true;

            var pName = GetProcessExecutableLower(pid);
            if (string.IsNullOrEmpty(pName)) return true;

            var matches = !string.IsNullOrEmpty(targetProcHint)
                ? pName.Contains(targetProcHint)
                : (pName is "chrome.exe" or "msedge.exe" or "spotify.exe" or "brave.exe" or "opera.exe" or "firefox.exe");

            if (matches)
            {
                PostMessage(hwnd, WM_APPCOMMAND, hwnd, lParam);
            }

            return true;
        }, IntPtr.Zero);
    }

    private static string GetProcessExecutableLower(uint pid)
    {
        const uint PROCESS_QUERY_LIMITED_INFORMATION = 0x1000;
        var hProc = OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION, false, pid);
        if (hProc == IntPtr.Zero) return string.Empty;

        try
        {
            var sb = new System.Text.StringBuilder(260);
            var size = (uint)sb.Capacity;
            if (!QueryFullProcessImageName(hProc, 0, sb, ref size) || size == 0)
                return string.Empty;

            var full = sb.ToString();
            var slash = full.LastIndexOf('\\');
            return (slash >= 0 ? full[(slash + 1)..] : full).ToLowerInvariant();
        }
        finally
        {
            CloseHandle(hProc);
        }
    }

    private static void SendMediaPlayPauseKey()
    {
        const byte VK_MEDIA_PLAY_PAUSE = 0xB3;
        const uint KEYEVENTF_EXTENDEDKEY = 0x0001;
        const uint KEYEVENTF_KEYUP = 0x0002;
        keybd_event(VK_MEDIA_PLAY_PAUSE, 0, KEYEVENTF_EXTENDEDKEY, UIntPtr.Zero);
        keybd_event(VK_MEDIA_PLAY_PAUSE, 0, KEYEVENTF_EXTENDEDKEY | KEYEVENTF_KEYUP, UIntPtr.Zero);
    }

    private delegate bool EnumWindowsProc(IntPtr hWnd, IntPtr lParam);

    [DllImport("user32.dll")]
    private static extern bool EnumWindows(EnumWindowsProc lpEnumFunc, IntPtr lParam);

    [DllImport("user32.dll")]
    private static extern bool IsWindowVisible(IntPtr hWnd);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetWindowTextLength(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint lpdwProcessId);

    [DllImport("user32.dll")]
    private static extern bool PostMessage(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);

    [DllImport("kernel32.dll")]
    private static extern IntPtr OpenProcess(uint dwDesiredAccess, bool bInheritHandle, uint dwProcessId);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    private static extern bool QueryFullProcessImageName(IntPtr hProcess, uint dwFlags, System.Text.StringBuilder lpExeName, ref uint lpdwSize);

    [DllImport("kernel32.dll")]
    private static extern bool CloseHandle(IntPtr hObject);

    [DllImport("user32.dll")]
    private static extern void keybd_event(byte bVk, byte bScan, uint dwFlags, UIntPtr dwExtraInfo);

    private static string FormatSourceAppName(string aumid, string title, string artist)
    {
        var lower = aumid.ToLowerInvariant();
        if (lower.Contains("spotify")) return "Spotify";
        if (lower.Contains("youtube") && lower.Contains("music")) return "YouTube Music";
        if (lower.Contains("youtube")) return "YouTube";
        if (lower.Contains("chrome")) return "Chrome";
        if (lower.Contains("msedge") || lower.Contains("edge")) return "Edge";
        if (lower.Contains("firefox")) return "Firefox";
        if (lower.Contains("brave")) return "Brave";
        if (lower.Contains("opera")) return "Opera";
        if (lower.Contains("vlc")) return "VLC";

        if (string.IsNullOrWhiteSpace(aumid)) return "Media";
        var bang = aumid.LastIndexOf('!');
        var clean = bang >= 0 && bang + 1 < aumid.Length ? aumid[(bang + 1)..] : aumid;
        var dot = clean.IndexOf('.');
        if (dot > 0 && clean.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
        {
            clean = clean[..^4];
        }
        return clean.Length > 18 ? clean[..18] : clean;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _pollTimer.Stop();
        ReleaseSessionManager();
        CoreAudioHelper.ReleaseCachedEndpoint();
    }

    #region Direct WinRT ABI Interop for Windows.Media.Control (Zero Dependencies)

    private static unsafe class WinRtSmtc
    {
        private static readonly Guid IID_Statics = new("2050c4ee-11a0-57de-aed7-c97c70338245");
        private static readonly Guid IID_IAsyncInfo = new("00000036-0000-0000-C000-000000000046");

        private const int RO_INIT_MULTITHREADED = 1;

        public static void EnsureWinRtInitialized()
        {
            RoInitialize(RO_INIT_MULTITHREADED);
        }

        public static IntPtr RequestSessionManager()
        {
            const string className = "Windows.Media.Control.GlobalSystemMediaTransportControlsSessionManager";
            if (WindowsCreateString(className, (uint)className.Length, out var hstr) != 0)
                return IntPtr.Zero;

            IntPtr factory = IntPtr.Zero;
            IntPtr asyncOp = IntPtr.Zero;
            try
            {
                var iid = IID_Statics;
                if (RoGetActivationFactory(hstr, ref iid, out factory) != 0 || factory == IntPtr.Zero)
                    return IntPtr.Zero;

                var vtbl = *(IntPtr**)factory;
                var requestAsync = (delegate* unmanaged[Stdcall]<IntPtr, out IntPtr, int>)vtbl[6];
                if (requestAsync(factory, out asyncOp) != 0 || asyncOp == IntPtr.Zero)
                    return IntPtr.Zero;

                return WaitForAsyncObjectResult(asyncOp);
            }
            finally
            {
                if (asyncOp != IntPtr.Zero) Marshal.Release(asyncOp);
                if (factory != IntPtr.Zero) Marshal.Release(factory);
                WindowsDeleteString(hstr);
            }
        }

        public static IntPtr GetCurrentSession(IntPtr manager)
        {
            var vtbl = *(IntPtr**)manager;
            var fn = (delegate* unmanaged[Stdcall]<IntPtr, out IntPtr, int>)vtbl[6];
            return fn(manager, out var session) == 0 ? session : IntPtr.Zero;
        }

        public static IntPtr GetSessions(IntPtr manager)
        {
            var vtbl = *(IntPtr**)manager;
            var fn = (delegate* unmanaged[Stdcall]<IntPtr, out IntPtr, int>)vtbl[7];
            return fn(manager, out var vec) == 0 ? vec : IntPtr.Zero;
        }

        public static uint GetVectorSize(IntPtr vectorView)
        {
            var vtbl = *(IntPtr**)vectorView;
            var fn = (delegate* unmanaged[Stdcall]<IntPtr, out uint, int>)vtbl[7];
            return fn(vectorView, out var size) == 0 ? size : 0;
        }

        public static IntPtr GetVectorAt(IntPtr vectorView, uint index)
        {
            var vtbl = *(IntPtr**)vectorView;
            var fn = (delegate* unmanaged[Stdcall]<IntPtr, uint, out IntPtr, int>)vtbl[6];
            return fn(vectorView, index, out var item) == 0 ? item : IntPtr.Zero;
        }

        public static string GetSourceAppUserModelId(IntPtr session)
        {
            var vtbl = *(IntPtr**)session;
            var fn = (delegate* unmanaged[Stdcall]<IntPtr, out IntPtr, int>)vtbl[6];
            if (fn(session, out var hstr) != 0 || hstr == IntPtr.Zero) return string.Empty;
            try
            {
                return HStringToManaged(hstr);
            }
            finally
            {
                WindowsDeleteString(hstr);
            }
        }

        public static (bool CanPlay, bool CanToggle) GetPlayCapabilities(IntPtr session)
        {
            var vtbl = *(IntPtr**)session;
            var getInfo = (delegate* unmanaged[Stdcall]<IntPtr, out IntPtr, int>)vtbl[9];
            if (getInfo(session, out var info) != 0 || info == IntPtr.Zero) return (true, true);

            IntPtr controls = IntPtr.Zero;
            try
            {
                var infoVtbl = *(IntPtr**)info;
                var getControls = (delegate* unmanaged[Stdcall]<IntPtr, out IntPtr, int>)infoVtbl[6];
                if (getControls(info, out controls) != 0 || controls == IntPtr.Zero) return (true, true);

                var ctrlVtbl = *(IntPtr**)controls;
                var getIsPlayEnabled = (delegate* unmanaged[Stdcall]<IntPtr, out byte, int>)ctrlVtbl[6];
                var getIsToggleEnabled = (delegate* unmanaged[Stdcall]<IntPtr, out byte, int>)ctrlVtbl[15];

                getIsPlayEnabled(controls, out var canPlay);
                getIsToggleEnabled(controls, out var canToggle);
                return (canPlay != 0, canToggle != 0);
            }
            finally
            {
                if (controls != IntPtr.Zero) Marshal.Release(controls);
                Marshal.Release(info);
            }
        }

        public static int GetPlaybackStatus(IntPtr session)
        {
            var vtbl = *(IntPtr**)session;
            var getInfo = (delegate* unmanaged[Stdcall]<IntPtr, out IntPtr, int>)vtbl[9];
            if (getInfo(session, out var info) != 0 || info == IntPtr.Zero) return 0;

            try
            {
                var infoVtbl = *(IntPtr**)info;
                var getStatus = (delegate* unmanaged[Stdcall]<IntPtr, out int, int>)infoVtbl[7];
                return getStatus(info, out var status) == 0 ? status : 0;
            }
            finally
            {
                Marshal.Release(info);
            }
        }

        public static (string Title, string Artist) GetMediaProperties(IntPtr session)
        {
            var vtbl = *(IntPtr**)session;
            var tryGetProps = (delegate* unmanaged[Stdcall]<IntPtr, out IntPtr, int>)vtbl[7];
            if (tryGetProps(session, out var asyncOp) != 0 || asyncOp == IntPtr.Zero)
                return (string.Empty, string.Empty);

            IntPtr props = IntPtr.Zero;
            try
            {
                props = WaitForAsyncObjectResult(asyncOp);
                if (props == IntPtr.Zero) return (string.Empty, string.Empty);

                var pVtbl = *(IntPtr**)props;
                var getTitle = (delegate* unmanaged[Stdcall]<IntPtr, out IntPtr, int>)pVtbl[6];
                var getArtist = (delegate* unmanaged[Stdcall]<IntPtr, out IntPtr, int>)pVtbl[9];

                var title = string.Empty;
                if (getTitle(props, out var hTitle) == 0 && hTitle != IntPtr.Zero)
                {
                    title = HStringToManaged(hTitle);
                    WindowsDeleteString(hTitle);
                }

                var artist = string.Empty;
                if (getArtist(props, out var hArtist) == 0 && hArtist != IntPtr.Zero)
                {
                    artist = HStringToManaged(hArtist);
                    WindowsDeleteString(hArtist);
                }

                return (title, artist);
            }
            finally
            {
                if (props != IntPtr.Zero) Marshal.Release(props);
                Marshal.Release(asyncOp);
            }
        }

        public static (long StartTicks, long EndTicks, long PositionTicks, long LastUpdatedFileTime) GetTimeline(IntPtr session)
        {
            var vtbl = *(IntPtr**)session;
            var getTimeline = (delegate* unmanaged[Stdcall]<IntPtr, out IntPtr, int>)vtbl[8];
            if (getTimeline(session, out var tl) != 0 || tl == IntPtr.Zero)
                return (0, 0, 0, 0);

            try
            {
                var tVtbl = *(IntPtr**)tl;
                var getStart = (delegate* unmanaged[Stdcall]<IntPtr, out long, int>)tVtbl[6];
                var getEnd = (delegate* unmanaged[Stdcall]<IntPtr, out long, int>)tVtbl[7];
                var getPos = (delegate* unmanaged[Stdcall]<IntPtr, out long, int>)tVtbl[10];
                var getLastUpd = (delegate* unmanaged[Stdcall]<IntPtr, out long, int>)tVtbl[11];

                getStart(tl, out var start);
                getEnd(tl, out var end);
                getPos(tl, out var pos);
                getLastUpd(tl, out var lastUpd);
                return (start, end, pos, lastUpd);
            }
            finally
            {
                Marshal.Release(tl);
            }
        }

        public static bool TryPlay(IntPtr session) => InvokeBoolAsync(session, 10);
        public static bool TryPause(IntPtr session) => InvokeBoolAsync(session, 11);
        public static bool TryTogglePlayPause(IntPtr session) => InvokeBoolAsync(session, 20);
        public static void TrySkipNext(IntPtr session) => InvokeBoolAsync(session, 16);
        public static void TrySkipPrevious(IntPtr session) => InvokeBoolAsync(session, 17);

        public static void TryChangePlaybackPosition(IntPtr session, long ticks)
        {
            var vtbl = *(IntPtr**)session;
            var fn = (delegate* unmanaged[Stdcall]<IntPtr, long, out IntPtr, int>)vtbl[24];
            if (fn(session, ticks, out var asyncOp) == 0 && asyncOp != IntPtr.Zero)
            {
                try { WaitForAsyncBoolResult(asyncOp); }
                finally { Marshal.Release(asyncOp); }
            }
        }

        private static bool InvokeBoolAsync(IntPtr session, int vtableIndex)
        {
            var vtbl = *(IntPtr**)session;
            var fn = (delegate* unmanaged[Stdcall]<IntPtr, out IntPtr, int>)vtbl[vtableIndex];
            if (fn(session, out var asyncOp) == 0 && asyncOp != IntPtr.Zero)
            {
                try { return WaitForAsyncBoolResult(asyncOp); }
                finally { Marshal.Release(asyncOp); }
            }
            return false;
        }

        private static IntPtr WaitForAsyncObjectResult(IntPtr asyncOp)
        {
            if (!WaitUntilCompleted(asyncOp)) return IntPtr.Zero;
            var vtbl = *(IntPtr**)asyncOp;
            var getResults = (delegate* unmanaged[Stdcall]<IntPtr, out IntPtr, int>)vtbl[8];
            return getResults(asyncOp, out var result) == 0 ? result : IntPtr.Zero;
        }

        private static bool WaitForAsyncBoolResult(IntPtr asyncOp)
        {
            if (!WaitUntilCompleted(asyncOp)) return false;
            var vtbl = *(IntPtr**)asyncOp;
            var getResults = (delegate* unmanaged[Stdcall]<IntPtr, out byte, int>)vtbl[8];
            return getResults(asyncOp, out var result) == 0 && result != 0;
        }

        private static bool WaitUntilCompleted(IntPtr asyncOp)
        {
            var iid = IID_IAsyncInfo;
            if (Marshal.QueryInterface(asyncOp, in iid, out var asyncInfo) != 0 || asyncInfo == IntPtr.Zero)
                return false;

            try
            {
                var infoVtbl = *(IntPtr**)asyncInfo;
                var getStatus = (delegate* unmanaged[Stdcall]<IntPtr, out int, int>)infoVtbl[7];

                for (var attempt = 0; attempt < 80; attempt++) // up to ~1.2s
                {
                    if (getStatus(asyncInfo, out var status) != 0) return false;
                    if (status == 1) return true;  // Completed
                    if (status != 0) return false; // Canceled or Error
                    Thread.Sleep(15);
                }
                return false;
            }
            finally
            {
                Marshal.Release(asyncInfo);
            }
        }

        private static string HStringToManaged(IntPtr hstr)
        {
            var ptr = WindowsGetStringRawBuffer(hstr, out var len);
            return ptr == IntPtr.Zero || len == 0 ? string.Empty : Marshal.PtrToStringUni(ptr, (int)len) ?? string.Empty;
        }

        [DllImport("combase.dll")]
        private static extern int RoInitialize(int initType);

        [DllImport("combase.dll")]
        private static extern int RoGetActivationFactory(IntPtr activatableClassId, ref Guid iid, out IntPtr factory);

        [DllImport("combase.dll", CharSet = CharSet.Unicode)]
        private static extern int WindowsCreateString(string sourceString, uint length, out IntPtr hstring);

        [DllImport("combase.dll")]
        private static extern int WindowsDeleteString(IntPtr hstring);

        [DllImport("combase.dll")]
        private static extern IntPtr WindowsGetStringRawBuffer(IntPtr hstring, out uint length);
    }

    #endregion

    #region Native Core Audio Volume Control (Zero Dependencies)

    private static class CoreAudioHelper
    {
        private static readonly Guid CLSID_MMDeviceEnumerator = new("BCDE0395-E52F-467C-8E3D-C4579291692E");
        private static readonly Guid IID_IAudioEndpointVolume = new("5CDF2C82-841E-4546-9722-0CF74078229A");
        private static readonly object _audioLock = new();
        private static IAudioEndpointVolume? _cachedVolume;
        private static Type? _enumeratorType;

        public static void ReleaseCachedEndpoint()
        {
            lock (_audioLock)
            {
                if (_cachedVolume != null)
                {
                    try { Marshal.ReleaseComObject(_cachedVolume); } catch { }
                    _cachedVolume = null;
                }
            }
        }

        public static (float Volume, bool Muted) GetMasterVolume()
        {
            lock (_audioLock)
            {
                for (var attempt = 0; attempt < 2; attempt++)
                {
                    try
                    {
                        var vol = EnsureEndpointVolume();
                        if (vol == null) return (1f, false);
                        if (vol.GetMasterVolumeLevelScalar(out var level) == 0 &&
                            vol.GetMute(out var muted) == 0)
                        {
                            return (Math.Clamp(level, 0f, 1f), muted);
                        }
                        ReleaseCachedEndpoint();
                    }
                    catch
                    {
                        ReleaseCachedEndpoint();
                    }
                }
                return (1f, false);
            }
        }

        public static void SetMasterVolume(float scalar)
        {
            lock (_audioLock)
            {
                try
                {
                    var vol = EnsureEndpointVolume();
                    if (vol == null) return;
                    var clamped = Math.Clamp(scalar, 0f, 1f);
                    if (vol.SetMasterVolumeLevelScalar(clamped, Guid.Empty) != 0)
                    {
                        ReleaseCachedEndpoint();
                        vol = EnsureEndpointVolume();
                        vol?.SetMasterVolumeLevelScalar(clamped, Guid.Empty);
                    }
                    if (clamped > 0f)
                    {
                        vol?.SetMute(false, Guid.Empty);
                    }
                }
                catch
                {
                    ReleaseCachedEndpoint();
                }
            }
        }

        public static bool ToggleMute()
        {
            lock (_audioLock)
            {
                try
                {
                    var vol = EnsureEndpointVolume();
                    if (vol == null) return false;
                    vol.GetMute(out var muted);
                    var next = !muted;
                    vol.SetMute(next, Guid.Empty);
                    return next;
                }
                catch
                {
                    ReleaseCachedEndpoint();
                    return false;
                }
            }
        }

        private static IAudioEndpointVolume? EnsureEndpointVolume()
        {
            if (_cachedVolume != null) return _cachedVolume;

            _enumeratorType ??= Type.GetTypeFromCLSID(CLSID_MMDeviceEnumerator);
            if (_enumeratorType == null) return null;

            var enumerator = Activator.CreateInstance(_enumeratorType) as IMMDeviceEnumerator;
            if (enumerator == null) return null;

            IMMDevice? device = null;
            try
            {
                if (enumerator.GetDefaultAudioEndpoint(0, 1, out device) != 0 || device == null)
                    return null;

                var iid = IID_IAudioEndpointVolume;
                if (device.Activate(ref iid, 23, IntPtr.Zero, out var obj) != 0)
                    return null;

                _cachedVolume = obj as IAudioEndpointVolume;
                return _cachedVolume;
            }
            finally
            {
                if (device != null) Marshal.ReleaseComObject(device);
                Marshal.ReleaseComObject(enumerator);
            }
        }

        [ComImport, Guid("A95664D2-9614-4F35-A746-DE8DB63617E6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IMMDeviceEnumerator
        {
            int EnumAudioEndpoints(int dataFlow, int dwStateMask, out IntPtr ppDevices);
            int GetDefaultAudioEndpoint(int dataFlow, int role, out IMMDevice ppEndpoint);
        }

        [ComImport, Guid("D666063F-1587-4E43-81F1-B948E807363F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IMMDevice
        {
            int Activate(ref Guid iid, int dwClsCtx, IntPtr pActivationParams, [MarshalAs(UnmanagedType.IUnknown)] out object ppInterface);
        }

        [ComImport, Guid("5CDF2C82-841E-4546-9722-0CF74078229A"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IAudioEndpointVolume
        {
            int RegisterControlChangeNotify(IntPtr pNotify);
            int UnregisterControlChangeNotify(IntPtr pNotify);
            int GetChannelCount(out uint pnChannelCount);
            int SetMasterVolumeLevel(float fLevelDB, Guid pguidEventContext);
            int SetMasterVolumeLevelScalar(float fLevel, Guid pguidEventContext);
            int GetMasterVolumeLevel(out float pfLevelDB);
            int GetMasterVolumeLevelScalar(out float pfLevel);
            int SetChannelVolumeLevel(uint nChannel, float fLevelDB, Guid pguidEventContext);
            int SetChannelVolumeLevelScalar(uint nChannel, float fLevel, Guid pguidEventContext);
            int GetChannelVolumeLevel(uint nChannel, out float pfLevelDB);
            int GetChannelVolumeLevelScalar(uint nChannel, out float pfLevel);
            int SetMute([MarshalAs(UnmanagedType.Bool)] bool bMute, Guid pguidEventContext);
            int GetMute([MarshalAs(UnmanagedType.Bool)] out bool pbMute);
        }
    }

    #endregion
}
