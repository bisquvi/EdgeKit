using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using EdgeKit.Core;

namespace edgeNotes.Services;

public sealed record AmbientSoundTrack(
    string Id,
    string FileName,
    string LocKey,
    string FallbackName)
{
    public string DisplayName => Loc.Get(LocKey, FallbackName);
}

/// <summary>
/// Ultra-lightweight, zero-dependency, gapless ambient audio looper built on Win32 waveOut.
/// Mixes natively in Windows WASAPI alongside any other background audio (Spotify, YouTube, etc.)
/// and independently of SoundHelper's completion chimes.
/// </summary>
public sealed class AmbientSoundService : IDisposable
{
    public static readonly IReadOnlyList<AmbientSoundTrack> Tracks =
    [
        new("white_noise", "white_noise.wav", "Str_PomoSoundWhiteNoise", "White Noise"),
        new("brown_noise", "brown_noise.wav", "Str_PomoSoundBrownNoise", "Brown Noise"),
        new("cafe_sound",  "cafe_sound.wav",  "Str_PomoSoundCafe",       "Cafe Sound"),
        new("lofi_hiphop", "lofi_hiphop.wav", "Str_PomoSoundLofi",       "Lofi Hiphop"),
        new("fireplace",   "fireplace.wav",   "Str_PomoSoundFireplace",  "Şömine Sesi"),
        new("rain",        "rain.wav",        "Str_PomoSoundRain",       "Yağmur Sesi"),
    ];

    private const int SampleRate = 22050;
    private const short Channels = 1;
    private const short BitsPerSample = 16;
    private const int BufferCount = 3;
    private const int BufferSamples = 4096; // ~185 ms per buffer
    private const double DefaultVolume = 0.70;
    private const float GainRampStep = 1.0f / (SampleRate * 0.025f); // ~25ms click-free fade

    private readonly object _sync = new();
    private volatile short[]? _activePcm;
    private volatile int _pcmPosition;
    private volatile float _targetGain = (float)Math.Pow(DefaultVolume, 1.4);
    private volatile bool _stopRequested;
    private volatile bool _disposed;

    private Thread? _playbackThread;
    private AutoResetEvent? _wakeEvent;

    public string? ActiveTrackId { get; private set; }
    public bool IsPlaying { get; private set; }
    public bool IsMuted { get; private set; }
    public double Volume { get; private set; } = DefaultVolume;

    public event EventHandler? StateChanged;

    private float ComputeEffectiveGainLocked() =>
        IsMuted || Volume <= 0.001 ? 0f : (float)Math.Pow(Volume, 1.4);

    public void Play(string trackId)
    {
        if (_disposed) return;

        var track = Tracks.FirstOrDefault(t => string.Equals(t.Id, trackId, StringComparison.OrdinalIgnoreCase));
        if (track == null) return;

        var pcm = LoadEmbeddedWavPcm(track.FileName);
        if (pcm == null || pcm.Length == 0) return;

        lock (_sync)
        {
            if (_disposed) return;

            ActiveTrackId = track.Id;
            IsPlaying = true;
            _activePcm = pcm;
            _pcmPosition = 0;
            _targetGain = ComputeEffectiveGainLocked();

            EnsurePlaybackThreadStartedLocked();
        }

        StateChanged?.Invoke(this, EventArgs.Empty);
    }

    public void ToggleMute()
    {
        SetMuted(!IsMuted);
    }

    public void SetMuted(bool muted)
    {
        lock (_sync)
        {
            if (!muted && Volume <= 0.001)
            {
                Volume = 0.50;
            }
            if (IsMuted == muted && _targetGain == ComputeEffectiveGainLocked()) return;
            IsMuted = muted;
            _targetGain = ComputeEffectiveGainLocked();
        }

        StateChanged?.Invoke(this, EventArgs.Empty);
    }

    public void SetVolume(double volume)
    {
        var clamped = Math.Clamp(volume, 0.0, 1.0);
        lock (_sync)
        {
            Volume = clamped;
            IsMuted = clamped <= 0.001;
            _targetGain = ComputeEffectiveGainLocked();
        }

        StateChanged?.Invoke(this, EventArgs.Empty);
    }

    public void Stop()
    {
        Thread? threadToJoin;
        AutoResetEvent? wakeToSignal;

        lock (_sync)
        {
            if (!IsPlaying && _playbackThread == null)
            {
                if (ActiveTrackId != null)
                {
                    ActiveTrackId = null;
                    StateChanged?.Invoke(this, EventArgs.Empty);
                }
                return;
            }

            IsPlaying = false;
            ActiveTrackId = null;
            _targetGain = 0f;
            _stopRequested = true;
            _activePcm = null;

            threadToJoin = _playbackThread;
            wakeToSignal = _wakeEvent;
            _playbackThread = null;
        }

        try { wakeToSignal?.Set(); } catch { }

        if (threadToJoin != null && threadToJoin != Thread.CurrentThread)
        {
            threadToJoin.Join(millisecondsTimeout: 600);
        }

        StateChanged?.Invoke(this, EventArgs.Empty);
    }

    private void EnsurePlaybackThreadStartedLocked()
    {
        if (_playbackThread != null && _playbackThread.IsAlive && !_stopRequested)
        {
            return;
        }

        _stopRequested = false;
        _wakeEvent?.Dispose();
        _wakeEvent = new AutoResetEvent(false);

        var wake = _wakeEvent;
        var thread = new Thread(() => PlaybackLoop(wake))
        {
            IsBackground = true,
            Name = "EdgePomodoro.AmbientAudio",
            Priority = ThreadPriority.AboveNormal
        };
        _playbackThread = thread;
        thread.Start();
    }

    private void PlaybackLoop(AutoResetEvent wakeEvent)
    {
        IntPtr hWaveOut = IntPtr.Zero;
        var buffers = new short[BufferCount][];
        var bufferHandles = new GCHandle[BufferCount];
        var headerPtrs = new IntPtr[BufferCount];
        var headerPrepared = new bool[BufferCount];

        try
        {
            var fmt = new WAVEFORMATEX
            {
                wFormatTag = WAVE_FORMAT_PCM,
                nChannels = Channels,
                nSamplesPerSec = SampleRate,
                wBitsPerSample = BitsPerSample,
                nBlockAlign = (short)(Channels * (BitsPerSample / 8)),
                nAvgBytesPerSec = SampleRate * Channels * (BitsPerSample / 8),
                cbSize = 0
            };

            var eventHandle = wakeEvent.SafeWaitHandle.DangerousGetHandle();
            var openResult = waveOutOpen(out hWaveOut, WAVE_MAPPER, ref fmt, eventHandle, IntPtr.Zero, CALLBACK_EVENT);
            if (openResult != 0 || hWaveOut == IntPtr.Zero)
            {
                return;
            }

            var headerSize = Marshal.SizeOf<WAVEHDR>();
            float currentGain = 0f; // Smooth fade-in from silence
            short[]? lastPcmRef = _activePcm;

            for (var i = 0; i < BufferCount; i++)
            {
                buffers[i] = new short[BufferSamples];
                bufferHandles[i] = GCHandle.Alloc(buffers[i], GCHandleType.Pinned);
                headerPtrs[i] = Marshal.AllocHGlobal(headerSize);

                var hdr = new WAVEHDR
                {
                    lpData = bufferHandles[i].AddrOfPinnedObject(),
                    dwBufferLength = (uint)(BufferSamples * sizeof(short)),
                    dwFlags = 0,
                    dwLoops = 0
                };
                Marshal.StructureToPtr(hdr, headerPtrs[i], false);

                if (waveOutPrepareHeader(hWaveOut, headerPtrs[i], (uint)headerSize) == 0)
                {
                    headerPrepared[i] = true;
                    FillBuffer(buffers[i], ref currentGain, ref lastPcmRef);
                    waveOutWrite(hWaveOut, headerPtrs[i], (uint)headerSize);
                }
            }

            while (!_stopRequested)
            {
                wakeEvent.WaitOne(120);
                if (_stopRequested) break;

                for (var i = 0; i < BufferCount; i++)
                {
                    if (!headerPrepared[i]) continue;
                    var flags = (uint)Marshal.ReadInt32(headerPtrs[i], WaveHdrFlagsOffset);
                    if ((flags & WHDR_DONE) != 0)
                    {
                        FillBuffer(buffers[i], ref currentGain, ref lastPcmRef);
                        waveOutWrite(hWaveOut, headerPtrs[i], (uint)headerSize);
                    }
                }
            }
        }
        catch
        {
            // Keep playback resilient on headless or audio-device-changed systems
        }
        finally
        {
            var headerSize = Marshal.SizeOf<WAVEHDR>();
            if (hWaveOut != IntPtr.Zero)
            {
                try { waveOutReset(hWaveOut); } catch { }
            }

            for (var i = 0; i < BufferCount; i++)
            {
                if (headerPrepared[i] && hWaveOut != IntPtr.Zero && headerPtrs[i] != IntPtr.Zero)
                {
                    try { waveOutUnprepareHeader(hWaveOut, headerPtrs[i], (uint)headerSize); } catch { }
                }
                if (headerPtrs[i] != IntPtr.Zero)
                {
                    Marshal.FreeHGlobal(headerPtrs[i]);
                }
                if (bufferHandles[i].IsAllocated)
                {
                    bufferHandles[i].Free();
                }
            }

            if (hWaveOut != IntPtr.Zero)
            {
                try { waveOutClose(hWaveOut); } catch { }
            }
        }
    }

    private void FillBuffer(short[] dst, ref float currentGain, ref short[]? lastPcmRef)
    {
        var pcm = _activePcm;
        if (pcm == null || pcm.Length == 0)
        {
            Array.Clear(dst, 0, dst.Length);
            currentGain = 0f;
            return;
        }

        if (!ReferenceEquals(pcm, lastPcmRef))
        {
            // Track switched: fade in cleanly from 0 to avoid any discontinuity click
            lastPcmRef = pcm;
            currentGain = 0f;
            _pcmPosition = 0;
        }

        var target = _targetGain;
        var pos = _pcmPosition;
        var len = pcm.Length;

        for (var i = 0; i < dst.Length; i++)
        {
            if (currentGain < target)
            {
                currentGain = Math.Min(target, currentGain + GainRampStep);
            }
            else if (currentGain > target)
            {
                currentGain = Math.Max(target, currentGain - GainRampStep);
            }

            var sample = pcm[pos] * currentGain;
            dst[i] = (short)Math.Clamp((int)sample, short.MinValue, short.MaxValue);

            pos++;
            if (pos >= len) pos = 0;
        }

        _pcmPosition = pos;
    }

    private static short[]? LoadEmbeddedWavPcm(string fileName)
    {
        try
        {
            var asm = Assembly.GetExecutingAssembly();
            var suffix = $".Assets.Audio.{fileName}";
            var resName = asm.GetManifestResourceNames()
                .FirstOrDefault(n => n.EndsWith(suffix, StringComparison.OrdinalIgnoreCase));
            if (resName == null) return null;

            using var stream = asm.GetManifestResourceStream(resName);
            if (stream == null) return null;

            using var br = new BinaryReader(stream, Encoding.ASCII);
            if (stream.Length < 44) return null;

            // RIFF header
            var riff = new string(br.ReadChars(4));
            if (riff != "RIFF") return null;
            br.ReadInt32(); // file size
            var wave = new string(br.ReadChars(4));
            if (wave != "WAVE") return null;

            // Walk chunks until "data"
            while (stream.Position + 8 <= stream.Length)
            {
                var chunkId = new string(br.ReadChars(4));
                var chunkSize = br.ReadInt32();
                if (chunkSize < 0 || stream.Position + chunkSize > stream.Length) break;

                if (chunkId == "data")
                {
                    var sampleCount = chunkSize / 2;
                    var rawBytes = br.ReadBytes(sampleCount * 2);
                    var samples = new short[sampleCount];
                    Buffer.BlockCopy(rawBytes, 0, samples, 0, rawBytes.Length);
                    return samples;
                }

                stream.Seek(chunkSize + (chunkSize & 1), SeekOrigin.Current);
            }
        }
        catch
        {
            // Resilient fallback
        }

        return null;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        Stop();
        _wakeEvent?.Dispose();
        _wakeEvent = null;
    }

    #region Win32 waveOut Interop

    private const uint WAVE_MAPPER = 0xFFFFFFFF;
    private const ushort WAVE_FORMAT_PCM = 1;
    private const uint CALLBACK_EVENT = 0x00050000;
    private const uint WHDR_DONE = 0x00000001;

    private static readonly int WaveHdrFlagsOffset = (int)Marshal.OffsetOf<WAVEHDR>(nameof(WAVEHDR.dwFlags));

    [StructLayout(LayoutKind.Sequential)]
    private struct WAVEFORMATEX
    {
        public ushort wFormatTag;
        public short nChannels;
        public int nSamplesPerSec;
        public int nAvgBytesPerSec;
        public short nBlockAlign;
        public short wBitsPerSample;
        public short cbSize;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct WAVEHDR
    {
        public IntPtr lpData;
        public uint dwBufferLength;
        public uint dwBytesRecorded;
        public IntPtr dwUser;
        public uint dwFlags;
        public uint dwLoops;
        public IntPtr lpNext;
        public IntPtr reserved;
    }

    [DllImport("winmm.dll")]
    private static extern int waveOutOpen(
        out IntPtr hWaveOut,
        uint uDeviceID,
        ref WAVEFORMATEX lpFormat,
        IntPtr dwCallback,
        IntPtr dwInstance,
        uint fdwOpen);

    [DllImport("winmm.dll")]
    private static extern int waveOutPrepareHeader(IntPtr hWaveOut, IntPtr lpWaveOutHdr, uint uSize);

    [DllImport("winmm.dll")]
    private static extern int waveOutUnprepareHeader(IntPtr hWaveOut, IntPtr lpWaveOutHdr, uint uSize);

    [DllImport("winmm.dll")]
    private static extern int waveOutWrite(IntPtr hWaveOut, IntPtr lpWaveOutHdr, uint uSize);

    [DllImport("winmm.dll")]
    private static extern int waveOutReset(IntPtr hWaveOut);

    [DllImport("winmm.dll")]
    private static extern int waveOutClose(IntPtr hWaveOut);

    #endregion
}
