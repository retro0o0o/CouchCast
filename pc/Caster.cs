using System.Buffers.Binary;
using System.Diagnostics;
using System.Text;
using System.Text.Json.Nodes;

namespace CouchCast;

public enum Mode { Idle, Movie, Screen }

/// <summary>Everything the laptop does with the TV: connecting, sending, and remote control.</summary>
public sealed class Caster(Config cfg) : IDisposable
{
    public Tv? Tv { get; private set; }
    public Mode Mode { get; private set; }
    public MediaInfo? Movie { get; private set; }
    public TvCaps Caps { get; private set; } = new(false, false, 1920);
    public bool Connected => ctl != null;
    public bool Paused { get; private set; }
    public bool Buffering { get; private set; }
    public double Position { get; private set; }
    public int Volume { get; private set; } = -1;
    public int VolumeMax { get; private set; } = 15;
    public int AudioTrack { get; private set; }
    public double DelayMs { get; private set; }
    public int Dropped { get; private set; }
    public bool SendingOriginal { get; private set; }

    public event Action? Changed;
    public event Action<string>? Message;
    public event Action<string>? RemoteKey;
    public event Action? Ended;

    Channel? ctl;
    int gen;
    Stream? stream;
    readonly object gate = new();
    static long NowUs => (long)(Stopwatch.GetTimestamp() * (1e6 / Stopwatch.Frequency));

    sealed class Stream
    {
        public required int Gen;
        public Process? Proc;
        public Channel? Media;
        public Loopback? Audio;
        public Thread? Pump;
        public volatile bool Stop;
        public void End()
        {
            Stop = true; Ff.Kill(Proc); Media?.Dispose(); Audio?.Dispose();
            if (Pump != null && Pump != Thread.CurrentThread) Pump.Join(3000);
        }
    }

    public void Connect(Tv tv)
    {
        var c = Link.Open(tv, cfg.PcId, "ctl");
        var h = c.ReceiveJson();
        Caps = new TvCaps((bool?)h["hevc"] ?? false, (bool?)h["hevc10"] ?? false, (int?)h["maxW"] ?? 1920);
        Volume = (int?)h["vol"] ?? -1; VolumeMax = Math.Max(1, (int?)h["volMax"] ?? 15);
        Tv = tv; ctl = c;
        new Thread(() => ReadControl(c)) { IsBackground = true, Name = "control" }.Start();
        Changed?.Invoke();
    }

    void ReadControl(Channel c)
    {
        try
        {
            while (true)
            {
                var m = c.ReceiveJson();
                switch ((string?)m["t"])
                {
                    case "state":
                        if ((int?)m["gen"] != gen) break;
                        if (Mode == Mode.Movie) Position = ((double?)m["pos"] ?? 0) / 1e6;
                        Paused = (bool?)m["paused"] ?? false; Buffering = (bool?)m["buffering"] ?? false;
                        Dropped = (int?)m["dropped"] ?? 0; DelayMs = (double?)m["delay"] ?? 0;
                        if ((bool?)m["ended"] == true && Mode == Mode.Movie)
                        {
                            cfg.Resume.Remove(Movie!.Path); cfg.Save(); Mode = Mode.Idle; Ended?.Invoke();
                        }
                        Changed?.Invoke(); break;
                    case "key": RemoteKey?.Invoke((string?)m["k"] ?? ""); break;
                    case "vol": Volume = (int?)m["v"] ?? Volume; Changed?.Invoke(); break;
                    case "err": Message?.Invoke((string?)m["msg"] ?? "The TV reported a problem."); break;
                }
            }
        }
        catch
        {
            c.Dispose();
            if (ctl != c) return;
            ctl = null; Changed?.Invoke();
            var mode = Mode;
            if (mode != Mode.Idle) { Message?.Invoke("Connection to the TV was lost. Reconnecting..."); Task.Run(() => Recover(mode)); }
        }
    }

    /// <summary>After a Wi-Fi drop: keep trying for a minute, then carry on from the same place.</summary>
    async Task Recover(Mode mode)
    {
        var tv = Tv!; var until = DateTime.UtcNow.AddMinutes(1);
        while (DateTime.UtcNow < until && Mode == mode && ctl == null)
        {
            try
            {
                Connect(tv);
                if (mode == Mode.Movie) { SendSubs(); Restart(Position); } else StartScreen(cfg.MuteLaptop);
                Message?.Invoke(""); return;
            }
            catch (LinkException e) when (e.Code != "") { break; }
            catch { }
            await Task.Delay(1500);
            foreach (var f in await Link.Discover([tv.Ip], 900)) if (f.Id == tv.Id) tv.Ip = f.Ip;
        }
        if (ctl == null && Mode == mode) { StopStream(); Mode = Mode.Idle; Message?.Invoke("The TV went away. Open CouchCast on it to connect again."); Changed?.Invoke(); }
    }

    public void Disconnect() { Stop(); var c = ctl; ctl = null; c?.Dispose(); Changed?.Invoke(); }

    void Tell(JsonObject o) { try { ctl?.Send(o); } catch { } }

    void StopStream() { Stream? s; lock (gate) { s = stream; stream = null; } s?.End(); }

    public void Stop()
    {
        if (Mode == Mode.Movie && Movie != null && Position > 30) { cfg.Resume[Movie.Path] = Position; cfg.Save(); }
        Mode = Mode.Idle; StopStream(); Tell(new() { ["t"] = "stop", ["gen"] = gen }); Changed?.Invoke();
    }

    public void PlayMovie(MediaInfo m, double start, int audio)
    {
        if (Mode != Mode.Idle) Stop();
        Movie = m; AudioTrack = audio; cues = []; SendSubs(); Mode = Mode.Movie; Restart(start);
    }

    public void SetAudio(int a) { AudioTrack = a; Restart(Position); }
    public void Seek(double s) { if (Mode == Mode.Movie) Restart(Math.Clamp(s, 0, Math.Max(0, Movie!.Duration - 2))); }
    public void SetPaused(bool p) { Paused = p; Tell(new() { ["t"] = "pause", ["on"] = p }); Changed?.Invoke(); }
    public void SetVolume(int v) { Volume = Math.Clamp(v, 0, VolumeMax); Tell(new() { ["t"] = "vol", ["v"] = Volume }); Changed?.Invoke(); }

    List<Cue> cues = [];
    public void SetSubs(List<Cue> c) { cues = c; SendSubs(); }
    void SendSubs()
    {
        var a = new JsonArray(); foreach (var c in cues) a.Add(new JsonArray(c.StartUs, c.EndUs, c.Text));
        Tell(new() { ["t"] = "subs", ["cues"] = a });
    }

    void Restart(double at)
    {
        lock (gate)
        {
            StopStream();
            Position = at; Buffering = true;
            var s = stream = new Stream { Gen = ++gen };
            var m = Movie!;
            SendingOriginal = Ff.CanCopy(m, Caps);
            s.Pump = new Thread(() => PumpMovie(s, m, at)) { IsBackground = true, Name = "movie" };
            s.Pump.Start();
        }
        Changed?.Invoke();
    }

    static void SendPacket(Channel c, Kind k, bool key, long pts, ReadOnlySpan<byte> d)
    {
        Span<byte> h = stackalloc byte[12]; h.Clear();
        h[0] = (byte)k; h[1] = (byte)(key ? 1 : 0); BinaryPrimitives.WriteInt64BigEndian(h[4..], pts);
        c.Send(h, d);
    }

    static JsonObject Info(Stream s, bool live, long start, Packet v, JsonObject? audio, MediaInfo? m, bool paused) => new()
    {
        ["gen"] = s.Gen, ["live"] = live, ["start"] = start, ["mime"] = v.Codec == "hevc" ? "video/hevc" : "video/avc",
        ["csd"] = Convert.ToBase64String(v.Data), ["audio"] = audio, ["duration"] = (long)((m?.Duration ?? 0) * 1e6),
        ["title"] = m == null ? "" : Path.GetFileNameWithoutExtension(m.Path), ["w"] = m?.Width ?? 1920, ["h"] = m?.Height ?? 1080, ["paused"] = paused,
    };

    void PumpMovie(Stream s, MediaInfo m, double at)
    {
        string err = "";
        try
        {
            s.Media = Link.Open(Tv!, cfg.PcId, "movie");
            if (s.Stop) return;
            s.Proc = Ff.Start("ffmpeg", Ff.MovieArgs(m, at, AudioTrack, SendingOriginal));
            s.Proc.ErrorDataReceived += (_, e) => { if (e.Data != null && err.Length < 400) err += e.Data + " "; }; s.Proc.BeginErrorReadLine();
            if (s.Stop) { Ff.Kill(s.Proc); return; }
            var flv = new FlvReader(s.Proc.StandardOutput.BaseStream);
            Packet? vc = null, ac = null; var early = new List<Packet>(); bool sent = false;
            while (!s.Stop && flv.Next() is { } p)
            {
                if (!sent)
                {
                    if (p.IsConfig) { if (p.Kind == Kind.Video) vc = p; else ac = p; }
                    else early.Add(p);
                    if (vc == null || (m.Audio.Count > 0 && ac == null && early.Count < 200)) continue;
                    var audio = ac == null ? null : new JsonObject { ["mime"] = "audio/mp4a-latm", ["rate"] = 48000, ["ch"] = 2, ["csd"] = Convert.ToBase64String(ac.Value.Data) };
                    SendPacket(s.Media, Kind.Info, false, 0, Encoding.UTF8.GetBytes(Info(s, false, (long)(at * 1e6), vc.Value, audio, m, Paused).ToJsonString()));
                    foreach (var e in early) SendPacket(s.Media, e.Kind, e.Key, e.PtsUs, e.Data);
                    sent = true; continue;
                }
                if (!p.IsConfig) SendPacket(s.Media, p.Kind, p.Key, p.PtsUs, p.Data);
            }
            if (s.Stop) return;
            if (!sent) throw new LinkException("This movie couldn't be read. " + err.Trim());
            SendPacket(s.Media, Kind.End, false, 0, default);
        }
        catch (LinkException e) { if (!s.Stop) Message?.Invoke(e.Message); }
        catch (Exception) when (s.Stop || ctl == null) { }
        catch (Exception e) { if (!s.Stop) Message?.Invoke("Sending stopped: " + e.Message); }
        finally { Ff.Kill(s.Proc); }
    }

    public void StartScreen(bool mute)
    {
        if (Mode == Mode.Movie) Stop();
        lock (gate)
        {
            StopStream(); Mode = Mode.Screen; Paused = false; Position = 0;
            var s = stream = new Stream { Gen = ++gen };
            s.Pump = new Thread(() => PumpScreen(s, mute)) { IsBackground = true, Name = "screen", Priority = ThreadPriority.AboveNormal };
            s.Pump.Start();
        }
        Changed?.Invoke();
    }

    void PumpScreen(Stream s, bool mute)
    {
        try
        {
            s.Media = Link.Open(Tv!, cfg.PcId, "live");
            if (s.Stop) return;
            var q = new LiveQueue(s.Media);
            var sender = new Thread(() => { try { q.Run(() => s.Stop); } catch { } }) { IsBackground = true, Priority = ThreadPriority.AboveNormal }; 
            JsonObject? audio = null;
            try { s.Audio = new Loopback(); audio = new JsonObject { ["mime"] = "pcm", ["rate"] = s.Audio.Rate, ["ch"] = 2 }; }
            catch { Message?.Invoke("The laptop has no sound output, so only the picture is sent."); }
            bool first = true; int failures = 0;
            // The capture stops when Windows shows a permission prompt or the lock screen, so start it again.
            while (!s.Stop && failures < 20)
            {
                s.Proc = Ff.Start("ffmpeg", Ff.ScreenArgs());
                s.Proc.ErrorDataReceived += (_, _) => { }; s.Proc.BeginErrorReadLine();
                if (s.Stop) { Ff.Kill(s.Proc); return; }
                var flv = new FlvReader(s.Proc.StandardOutput.BaseStream); long off = 0; int seen = 0;
                while (!s.Stop && flv.Next() is { } p)
                {
                    if (p.Kind != Kind.Video) continue;
                    if (p.IsConfig)
                    {
                        if (!first) continue;
                        first = false;
                        SendPacket(s.Media, Kind.Info, false, 0, Encoding.UTF8.GetBytes(Info(s, true, 0, p, audio, null, false).ToJsonString()));
                        sender.Start();
                        if (s.Audio != null) { HookAudio(s.Audio, q); s.Audio.Start(); s.Audio.Mute(mute); }
                        continue;
                    }
                    failures = 0;
                    // Work out when each frame was on screen, on this PC's clock. The fastest frames are the reference (the first
                    // few are not typical), and capturing plus encoding takes about 33 ms at best (measured on the target laptop).
                    long d = NowUs - p.PtsUs; off = seen++ < 20 ? d : Math.Min(off + 50, d);
                    q.Add(p with { PtsUs = p.PtsUs + off - 33000 });
                }
                Ff.Kill(s.Proc);
                if (!s.Stop) { failures++; Thread.Sleep(500); }
            }
            if (!s.Stop) throw new LinkException("The screen couldn't be captured.");
        }
        catch (LinkException e) { if (!s.Stop) { Message?.Invoke(e.Message); Task.Run(Stop); } }
        catch (Exception) when (s.Stop || ctl == null) { }
        catch (Exception e) { if (!s.Stop) { Message?.Invoke("Casting stopped: " + e.Message); Task.Run(Stop); } }
        finally { Ff.Kill(s.Proc); s.Audio?.Dispose(); }
    }

    static void HookAudio(Loopback a, LiveQueue q) => a.Data += (d, at) => q.Add(new Packet(Kind.Audio, true, false, at, d, "pcm"));

    /// <summary>Holds live packets for at most a moment. If Wi-Fi falls behind, old frames are thrown away rather than adding delay.</summary>
    sealed class LiveQueue(Channel c)
    {
        readonly Queue<Packet> q = new();
        bool waitKey;
        public void Add(Packet p)
        {
            lock (q)
            {
                if (q.Count > 0 && p.PtsUs - q.Peek().PtsUs > 300000) { q.Clear(); waitKey = true; }
                if (p.Kind == Kind.Video) { if (waitKey && !p.Key) return; waitKey = false; }
                q.Enqueue(p); Monitor.Pulse(q);
            }
        }
        public void Run(Func<bool> stop)
        {
            while (!stop())
            {
                Packet p;
                lock (q) { if (q.Count == 0 && !Monitor.Wait(q, 200)) continue; if (q.Count == 0) continue; p = q.Dequeue(); }
                SendPacket(c, p.Kind, p.Key, p.PtsUs, p.Data);
            }
        }
    }

    public void Dispose() { try { Stop(); } catch { } ctl?.Dispose(); }
}