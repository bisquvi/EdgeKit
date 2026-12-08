using System.IO;
using System.Runtime.InteropServices;

namespace edgeNotes.Services;

/// <summary>
/// Ultra-lightweight in-memory WAV chime generator & player via Win32 PlaySound.
/// Zero external audio files and zero System.Media dependencies.
/// </summary>
public static class SoundHelper
{
    private const uint SND_ASYNC = 0x0001;
    private const uint SND_MEMORY = 0x0004;
    private const uint SND_NODEFAULT = 0x0002;

    private static byte[]? _workDoneChime;
    private static byte[]? _breakDoneChime;
    private static byte[]? _allSetsDoneChime;

    public static void PlayWorkCompleted()
    {
        _workDoneChime ??= BuildChimeWav([523.25, 659.25, 783.99], noteDurationSec: 0.16, gapSec: 0.04); // C5-E5-G5
        PlayWavBytes(_workDoneChime);
    }

    public static void PlayBreakCompleted()
    {
        _breakDoneChime ??= BuildChimeWav([659.25, 783.99], noteDurationSec: 0.15, gapSec: 0.04); // E5-G5
        PlayWavBytes(_breakDoneChime);
    }

    public static void PlayAllSetsCompleted()
    {
        _allSetsDoneChime ??= BuildChimeWav([523.25, 659.25, 783.99, 1046.50], noteDurationSec: 0.17, gapSec: 0.04); // C5-E5-G5-C6
        PlayWavBytes(_allSetsDoneChime);
    }

    private static void PlayWavBytes(byte[] wav)
    {
        try
        {
            PlaySound(wav, IntPtr.Zero, SND_MEMORY | SND_ASYNC | SND_NODEFAULT);
        }
        catch
        {
            // Ignore audio playback errors on headless / muted systems
        }
    }

    private static byte[] BuildChimeWav(double[] frequencies, double noteDurationSec, double gapSec)
    {
        const int sampleRate = 22050;
        const short bitsPerSample = 16;
        const short channels = 1;

        var noteSamples = (int)(sampleRate * noteDurationSec);
        var gapSamples = (int)(sampleRate * gapSec);
        var totalSamples = frequencies.Length * noteSamples + Math.Max(0, frequencies.Length - 1) * gapSamples;
        var dataSize = totalSamples * (bitsPerSample / 8) * channels;

        using var ms = new MemoryStream(44 + dataSize);
        using var bw = new BinaryWriter(ms);

        // RIFF WAV header
        bw.Write("RIFF"u8);
        bw.Write(36 + dataSize);
        bw.Write("WAVE"u8);
        bw.Write("fmt "u8);
        bw.Write(16);
        bw.Write((short)1); // PCM
        bw.Write(channels);
        bw.Write(sampleRate);
        bw.Write(sampleRate * channels * (bitsPerSample / 8));
        bw.Write((short)(channels * (bitsPerSample / 8)));
        bw.Write(bitsPerSample);
        bw.Write("data"u8);
        bw.Write(dataSize);

        for (var n = 0; n < frequencies.Length; n++)
        {
            var freq = frequencies[n];
            for (var i = 0; i < noteSamples; i++)
            {
                var t = (double)i / sampleRate;
                // Smooth attack + exponential decay envelope for a warm bell-like chime
                var attack = Math.Min(1.0, t / 0.012);
                var decay = Math.Exp(-t * 6.5);
                var env = attack * decay;

                var sample = Math.Sin(2.0 * Math.PI * freq * t) * 0.75
                           + Math.Sin(2.0 * Math.PI * freq * 2.0 * t) * 0.18;

                var pcm = (short)Math.Clamp(sample * env * 13000.0, short.MinValue, short.MaxValue);
                bw.Write(pcm);
            }

            if (n < frequencies.Length - 1)
            {
                for (var g = 0; g < gapSamples; g++)
                {
                    bw.Write((short)0);
                }
            }
        }

        return ms.ToArray();
    }

    [DllImport("winmm.dll", SetLastError = true)]
    private static extern bool PlaySound(byte[] pszSound, IntPtr hmod, uint fdwSound);
}
