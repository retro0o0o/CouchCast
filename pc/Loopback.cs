using System.Diagnostics;
using System.Runtime.InteropServices;
using NAudio.CoreAudioApi;
using NAudio.Wave;

namespace CouchCast;

/// <summary>
/// Records whatever the laptop is playing, as 16-bit stereo in very short pieces. Windows keeps up to 0.3 s for us,
/// so nothing is lost when the laptop is busy, and every piece carries the exact time it was played.
/// </summary>
public sealed class Loopback : IDisposable
{
    readonly MMDevice dev;
    readonly AudioClient client;
    readonly WaveFormat fmt;
    readonly WasapiOut keepAlive;
    readonly Thread thread;
    volatile bool stop;
    bool mutedByUs;
    public int Rate => fmt.SampleRate;

    /// <summary>Sound data and its time in microseconds on the Stopwatch clock.</summary>
    public event Action<byte[], long>? Data;

    [DllImport("winmm.dll")] static extern uint timeBeginPeriod(uint ms);
    [DllImport("winmm.dll")] static extern uint timeEndPeriod(uint ms);

    public Loopback()
    {
        using var en = new MMDeviceEnumerator();
        dev = en.GetDefaultAudioEndpoint(DataFlow.Render, Role.Multimedia);
        client = dev.AudioClient;
        fmt = client.MixFormat;
        client.Initialize(AudioClientShareMode.Shared, AudioClientStreamFlags.Loopback, 3000000, 0, fmt, Guid.Empty);
        // Windows sends nothing while no app plays sound. Playing silence keeps the timing continuous.
        keepAlive = new WasapiOut(dev, AudioClientShareMode.Shared, false, 200);
        keepAlive.Init(new SilenceProvider(fmt));
        thread = new Thread(Run) { IsBackground = true, Name = "sound", Priority = ThreadPriority.Highest };
    }

    public void Start() { keepAlive.Play(); thread.Start(); }

    void Run()
    {
        timeBeginPeriod(1);
        try
        {
            var cap = client.AudioCaptureClient; client.Start();
            while (!stop)
            {
                Thread.Sleep(5);
                while (!stop && cap.GetNextPacketSize() > 0)
                {
                    var p = cap.GetBuffer(out int frames, out var flags, out _, out long qpc);
                    var o = Convert(p, frames, (flags & AudioClientBufferFlags.Silent) != 0);
                    cap.ReleaseBuffer(frames);
                    if (frames > 0) Data?.Invoke(o, qpc / 10);
                }
            }
        }
        catch { /* the sound device was removed: the picture carries on */ }
        finally { try { client.Stop(); } catch { } timeEndPeriod(1); }
    }

    byte[] Convert(IntPtr src, int frames, bool silent)
    {
        var o = new byte[frames * 4]; if (silent) return o;
        int ch = fmt.Channels, bytes = fmt.BitsPerSample / 8, n = frames * ch;
        var dst = MemoryMarshal.Cast<byte, short>(o);
        unsafe
        {
            for (int i = 0; i < frames; i++)
                for (int c = 0; c < 2; c++)
                {
                    int k = i * ch + Math.Min(c, ch - 1);
                    float v = bytes == 4 ? ((float*)src)[k] : ((short*)src)[k] / 32768f;
                    dst[i * 2 + c] = (short)Math.Clamp(v * 32767f, -32768, 32767);
                }
        }
        return o;
    }

    public void Mute(bool on)
    {
        try
        {
            var v = dev.AudioEndpointVolume;
            if (on && !v.Mute) { v.Mute = true; mutedByUs = true; }
            else if (!on && mutedByUs) { v.Mute = false; mutedByUs = false; }
        }
        catch { }
    }

    public void Dispose()
    {
        Mute(false); stop = true;
        if (thread.IsAlive) thread.Join(1000);
        try { client.Dispose(); keepAlive.Dispose(); } catch { }
    }
}
