using System.Diagnostics; using CouchCast;
int fail = 0; void Check(string n, bool ok, string extra = "") { Console.WriteLine($"{(ok ? "PASS" : "FAIL")} {n} {extra}"); if (!ok) fail++; }
bool Wait(Func<bool> f, int ms = 8000) { var s = Stopwatch.StartNew(); while (s.ElapsedMilliseconds < ms) { if (f()) return true; Thread.Sleep(20); } return f(); }
var dir = args[0]; Config.Dir = Path.Combine(dir, "cfg");
int Decode(byte[] d, string fmt) { var f = Path.Combine(dir, "x." + fmt); File.WriteAllBytes(f, d); using var p = Ff.Start("ffprobe", ["-v", "error", "-f", fmt, "-count_frames", "-show_entries", "stream=nb_read_frames", "-of", "csv=p=0", f]); var e = p.StandardError.ReadToEndAsync(); var o = p.StandardOutput.ReadToEnd(); p.WaitForExit(); if (e.Result.Trim() != "") Console.WriteLine("  decoder: " + e.Result.Trim().Split('\n')[0]); int.TryParse(o.Trim().Trim(','), out int n); return n; }
if (args.Length > 1 && args[1] == "mute")
{
    using var en = new NAudio.CoreAudioApi.MMDeviceEnumerator(); var dev = en.GetDefaultAudioEndpoint(NAudio.CoreAudioApi.DataFlow.Render, NAudio.CoreAudioApi.Role.Multimedia);
    bool before = dev.AudioEndpointVolume.Mute; Console.WriteLine($"device {dev.FriendlyName}, muted before: {before}, hardware support {dev.AudioEndpointVolume.HardwareSupport}");
    int peak = 0; var lb = new Loopback(); lb.Data += (d, _) => { foreach (var v in System.Runtime.InteropServices.MemoryMarshal.Cast<byte, short>(d)) peak = Math.Max(peak, Math.Abs((int)v)); }; lb.Start();
    using var sp = new System.Media.SoundPlayer(Path.Combine(dir, "tone.wav")); sp.PlayLooping(); Thread.Sleep(1000); peak = 0; Thread.Sleep(500); int open = peak;
    lb.Mute(true); Thread.Sleep(600); peak = 0; Thread.Sleep(1200); int muted = peak; bool isMuted = dev.AudioEndpointVolume.Mute; sp.Stop(); lb.Dispose();
    Check("laptop is silent while casting", isMuted); Check("TV still gets the sound", open > 100 && muted > open * 0.8, $"level {open} unmuted, {muted} muted"); Check("laptop sound comes back", dev.AudioEndpointVolume.Mute == before); return fail;
}
if (args.Length > 2 && args[1] == "tv")
{
    var rc = Config.Load(); var real = rc.Tvs.FirstOrDefault();
    if (real == null) { real = Link.Pair(args[2], rc.PcId, "CouchCast test", c => { Console.WriteLine("CODE " + c); Console.Out.Flush(); }, default); rc.Tvs.Add(real); rc.Save(); Console.WriteLine("paired"); }
    var rt = new Caster(rc); rt.Message += m => Console.WriteLine("  msg: " + m); rt.Connect(real); Console.WriteLine($"connected: {rt.Caps} volume {rt.Volume}/{rt.VolumeMax}");
    void Show(string n) => Console.WriteLine($"{n}: pos {rt.Position:0.00} buffering {rt.Buffering} paused {rt.Paused} dropped {rt.Dropped} delay {rt.DelayMs:0}");
    if (args.Contains("movie")) foreach (var file in args.Contains("heavy") ? new[] { "heavy.mkv" } : new[] { "h264.mkv", "hevc10.mkv", "mpeg4.avi" })
    {
        var m = Ff.Probe(Path.Combine(dir, file)); var w = Stopwatch.StartNew(); rt.PlayMovie(m, 0, 0); Wait(() => rt.Position > 0.2 && !rt.Buffering); Console.WriteLine($"{file} (original {rt.SendingOriginal}) playing after {w.ElapsedMilliseconds} ms");
        var p0 = rt.Position; w.Restart(); Thread.Sleep(3000); Show("  after 3 s"); w.Restart(); rt.Seek(12.3); Wait(() => !rt.Buffering && rt.Position > 12.35); Console.WriteLine($"  skip took {w.ElapsedMilliseconds} ms"); Show("  skipped");
        rt.SetPaused(true); Thread.Sleep(700); var a = rt.Position; Thread.Sleep(1000); Check("  pause holds", rt.Paused && Math.Abs(rt.Position - a) < 0.05); rt.SetPaused(false); bool fin = false; rt.Ended += () => fin = true; Check("  plays to the end", Wait(() => fin, 12000)); Show("  end"); Thread.Sleep(300);
    }
    string[] X(params string[] e) { var l = Ff.ScreenArgs(); l.InsertRange(l.IndexOf("-bf"), e); return l.ToArray(); }
    if (args.Contains("live")) foreach (var (n, a) in new[] { ("base", X()), ("dpb1", X("-refs", "1", "-max_dec_frame_buffering", "1")), ("baseline", X("-profile:v", "baseline", "-refs", "1")) })
    { if (args.Length > 4 && !args.Contains(n)) continue; Ff.ScreenOverride = a.ToList(); Console.WriteLine(n); rt.StartScreen(false); for (int i = 0; i < 11; i++) { Thread.Sleep(3500); Show("live"); } }
    rt.Dispose(); return fail;
}
if (args.Length > 1 && args[1] == "ui")
{
    Config.Dir = Path.Combine(dir, "uicfg"); if (Directory.Exists(Config.Dir)) Directory.Delete(Config.Dir, true); var ft = new FakeTv(); ft.Start(); MainForm? w = null;
    var th = new Thread(() => { Application.SetHighDpiMode(HighDpiMode.PerMonitorV2); Application.EnableVisualStyles(); w = new MainForm(null); Application.Run(w); }); th.SetApartmentState(ApartmentState.STA); th.Start(); Wait(() => w is { IsHandleCreated: true }); Thread.Sleep(600);
    void Shot(string n) { Thread.Sleep(400); w!.Invoke(() => { using var b = new Bitmap(w.ClientSize.Width, w.ClientSize.Height); w.Controls[0].DrawToBitmap(b, new Rectangle(Point.Empty, b.Size)); b.Save(Path.Combine(dir, "ui-" + n + ".png")); }); Console.WriteLine("shot " + n); }
    object? F(string n) => typeof(MainForm).GetField(n, System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!.GetValue(w);
    Shot("1-search");
    var c0 = (Config)F("cfg")!; var t0 = Link.Pair("127.0.0.1", c0.PcId, "x", _ => { }, default); t0.Name = "Smart TV"; c0.Tvs.Add(t0); var cs = (Caster)F("cast")!; if (!Wait(() => cs.Connected, 15000)) Console.WriteLine("did not connect"); Shot("2-connected");
    w!.Invoke(() => typeof(MainForm).GetMethod("Play", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!.Invoke(w, [Path.Combine(dir, "h264.mkv")])); Wait(() => ft.Sessions.Count > 0 && ft.Sessions[^1].Info != null);
    void St(double pos, bool paused, double delay) => ft.Ctl!.Send(new() { ["t"] = "state", ["gen"] = (int)ft.Sessions[^1].Info!["gen"]!, ["pos"] = (long)(pos * 1e6), ["paused"] = paused, ["buffering"] = false, ["dropped"] = 0, ["delay"] = delay });
    St(7.4, false, 0); Shot("3-movie"); w.Invoke(() => ((Button)F("play")!).PerformClick()); Check("pause button reaches the TV", Wait(() => { lock (ft.Control) return ft.Control.Any(j => (string?)j["t"] == "pause" && (bool)j["on"]!); }, 2000)); St(7.4, true, 0); Shot("4-paused");
    int n0 = ft.Sessions.Count; w.Invoke(() => ((Button)F("fwd")!).PerformClick()); Check("skip button", Wait(() => ft.Sessions.Count > n0 && ft.Sessions[^1].Info != null && Math.Abs((long)ft.Sessions[^1].Info!["start"]! - 17400000) < 300000, 4000));
    w.Invoke(() => { ((Pick)F("subs")!).SetIndex(1); typeof(MainForm).GetMethod("LoadSubs", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!.Invoke(w, [cs.Movie!, ((Pick)F("subs")!).SelectedItem!]); }); Check("subtitles reach the TV", Wait(() => { lock (ft.Control) return ft.Control.Any(j => (string?)j["t"] == "subs" && ((System.Text.Json.Nodes.JsonArray)j["cues"]!).Count == 2); }, 5000));
    // A subtitle file with another name in another folder, through the real menu entry and the real Windows file dialog.
    int CueMsgs(int n) { lock (ft.Control) return ft.Control.Count(j => (string?)j["t"] == "subs" && ((System.Text.Json.Nodes.JsonArray)j["cues"]!).Count == n); }
    var other = Path.GetFullPath(Path.Combine(dir, "other folder")); Directory.CreateDirectory(other); var ext = Path.Combine(other, "Totally different & name.srt");
    File.WriteAllText(ext, string.Concat(Enumerable.Range(0, 2500).Select(i => $"{i + 1}\r\n{i / 1200:00}:{i / 20 % 60:00}:{i * 3 % 60:00},000 --> {i / 1200:00}:{i / 20 % 60:00}:{i * 3 % 60 + 2:00},500\r\nLine {i}, caf\u00e9 \u0633\u0644\u0627\u0645\r\n\r\n")));
    var sb = (Pick)F("subs")!; var menu = (ContextMenuStrip)typeof(Pick).GetField("menu", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!.GetValue(sb)!;
    int had = sb.Items.Count; w.Invoke(() => sb.PerformClick()); Thread.Sleep(300); w.Invoke(() => { using var b = new Bitmap(menu.Width, menu.Height); menu.DrawToBitmap(b, new Rectangle(Point.Empty, b.Size)); b.Save(Path.Combine(dir, "ui-6-menu.png")); });
    w.BeginInvoke(() => { var x = menu.Items[^1]; menu.Close(); x.PerformClick(); });
    nint dlg = 0; Check("subtitle dialog opens", Wait(() => (dlg = W32.FindWindow("#32770", "Choose a subtitle file")) != 0, 8000)); Thread.Sleep(1200);
    W32.SendMessage(W32.GetDlgItem(dlg, 1148), 0x000C, 0, ext); W32.PostMessage(dlg, 0x0111, 1, 0);
    Check("separate subtitle file reaches the TV", Wait(() => CueMsgs(2500) == 1, 8000), sb.Text); Shot("7-attached");
    var sent = ft.Control.Last(j => (string?)j["t"] == "subs")["cues"]![1]!; Check("its text and time are right", (string?)sent[2] == "Line 1, caf\u00e9 \u0633\u0644\u0627\u0645" && (long)sent[0]! == 3000000, sent.ToJsonString());
    void Attach(string f) => w!.Invoke(() => typeof(MainForm).GetMethod("AttachSubs", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!.Invoke(w, [f]));
    Attach(ext); Check("same file again isn't listed twice", Wait(() => CueMsgs(2500) == 2, 4000) && sb.Items.Count == had + 1);
    var junk = Path.Combine(other, "junk.srt"); File.WriteAllText(junk, "not subtitles"); Attach(junk); Check("a wrong file is explained", Wait(() => ((Label)F("status")!).Text.StartsWith("No subtitles"), 4000) && cs.Mode == Mode.Movie);
    n0 = ft.Sessions.Count; w.Invoke(() => { ((CheckBox)F("mute")!).Checked = false; ((Button)F("screen")!).PerformClick(); }); Check("screen button", Wait(() => ft.Sessions.Count > n0 && ft.Sessions[^1].Info != null, 6000)); St(0, false, 190); Shot("5-screen");
    w.Invoke(() => ((Button)F("stopScreen")!).PerformClick()); Check("stop button", Wait(() => cs.Mode == Mode.Idle, 5000)); w.Invoke(w.Close); Check("closes", th.Join(6000)); return fail;
}
var tv = new FakeTv(); tv.Start(); var cfg = Config.Load(); string shown = "";
var t = Link.Pair("127.0.0.1", cfg.PcId, "test", c => shown = c, default); Check("pairing shows the same code on both", shown == tv.Code && shown.Length == 7, shown);
var cast = new Caster(cfg); cast.Message += m => Console.WriteLine("  msg: " + m); cast.Connect(t); Check("connect", cast.Connected && cast.Caps.Hevc10 && cast.VolumeMax == 20);
var bad = new Tv { Id = "fake", Ip = "127.0.0.1" }; bad.SetSecret(new byte[32]); try { Link.Open(bad, "x", "ctl"); Check("wrong key refused", false); } catch (LinkException e) { Check("wrong key refused", e.Code == "unpaired"); }
bool only = args.Length > 1;
if (only && args[1] == "delay")
{
    string[] tail = ["-bf", "0", "-g", "60", "-b:v", "10M", "-maxrate", "14M", "-bufsize", "2M", "-flush_packets", "1", "-flvflags", "no_duration_filesize", "-f", "flv", "pipe:1"];
    string[] hw = ["-v", "error", "-nostdin", "-init_hw_device", "d3d11va=dx"];
    string F(string x) => "ddagrab=output_idx=0:framerate=60" + x + ",hwmap=derive_device=qsv,format=qsv";
    var sets = new (string, string[]?)[] { ("current", null),
        ("qsv, normal memory", [.. hw, "-filter_complex", "ddagrab=output_idx=0:framerate=60,hwdownload,format=bgra,format=nv12", "-c:v", "h264_qsv", "-preset", "veryfast", "-async_depth", "1", .. tail]),
        ("qsv, no rate ceiling", [.. hw, "-filter_complex", F(""), "-c:v", "h264_qsv", "-preset", "veryfast", "-async_depth", "1", "-look_ahead", "0", "-bf", "0", "-g", "60", "-global_quality", "24", "-flush_packets", "1", "-flvflags", "no_duration_filesize", "-f", "flv", "pipe:1"]),
        ("qsv, low power", [.. hw, "-filter_complex", F(""), "-c:v", "h264_qsv", "-preset", "veryfast", "-low_power", "1", "-async_depth", "1", .. tail]),
        ("windows encoder", ["-v", "error", "-nostdin", "-filter_complex", "ddagrab=output_idx=0:framerate=60,hwdownload,format=bgra,format=nv12", "-c:v", "h264_mf", "-hw_encoding", "1", "-scenario", "display_remoting", "-rate_control", "ld_vbr", .. tail]),
        ("software", ["-v", "error", "-nostdin", "-filter_complex", "ddagrab=output_idx=0:framerate=60,hwdownload,format=bgra,format=yuv420p", "-c:v", "libx264", "-preset", "ultrafast", "-tune", "zerolatency", .. tail]) };
    Form? fm = null; new Thread(() => { fm = new Form { FormBorderStyle = FormBorderStyle.None, TopMost = true, ShowInTaskbar = false, BackColor = Color.Black, StartPosition = FormStartPosition.Manual, Location = new Point(0, 0), Size = new Size(200, 200) }; Application.Run(fm); }) { IsBackground = true }.Start(); Thread.Sleep(800);
    foreach (var (name, a) in sets.Take(args.Length > 2 ? sets.Length : 1))
    {
        Ff.ScreenOverride = a?.ToList(); int c0 = tv.Sessions.Count; cast.StartScreen(false); Wait(() => tv.Sessions.Count > c0 && tv.Sessions[^1].P.Count > 0); Thread.Sleep(1500);
        var flips = new List<long>(); for (int i = 0; i < 12; i++) { bool w = i % 2 == 0; fm!.Invoke(() => { fm.BackColor = w ? Color.White : Color.Black; fm.Refresh(); }); flips.Add(FakeTv.Now); Thread.Sleep(410 + i * 7); }
        double cpu = Process.GetProcessesByName("ffmpeg").Select(x => x.TotalProcessorTime.TotalSeconds / (DateTime.Now - x.StartTime).TotalSeconds).DefaultIfEmpty(0).Max() * 100 / Environment.ProcessorCount; var ses = tv.Sessions[^1]; cast.Stop(); if (ses.Info == null) { Console.WriteLine(name + ": did not start"); continue; } var vv = ses.P.Where(p => p.k == Kind.Video).ToList();
        File.WriteAllBytes(Path.Combine(dir, "d.h264"), ses.Annex());
        using var p = Ff.Start("ffmpeg", ["-v", "error", "-f", "h264", "-i", Path.Combine(dir, "d.h264"), "-vf", "crop=100:100:50:50,scale=1:1,format=gray", "-fps_mode", "passthrough", "-f", "rawvideo", "-"]); p.BeginErrorReadLine(); var ms = new MemoryStream(); p.StandardOutput.BaseStream.CopyTo(ms); var lum = ms.ToArray();
        var d = new List<double>(); int j = 0; for (int i = 0; i < flips.Count; i++) { bool w = i % 2 == 0; while (j < lum.Length && j < vv.Count && (vv[j].at < flips[i] || (lum[j] > 128) != w)) j++; if (j < Math.Min(lum.Length, vv.Count)) d.Add((vv[j].at - flips[i]) / 1000.0); }
        d.Sort(); Console.WriteLine($"{name}: {vv.Count} frames, {lum.Length} decoded, screen-to-TV-input delay " + (d.Count == 0 ? "?" : $"median {d[d.Count / 2]:0} ms, range {d[0]:0}..{d[^1]:0} ({d.Count}), processor {cpu:0}%"));
        var au = ses.P.Where(q => q.k == Kind.Audio).ToList(); if (au.Count > 20) Console.WriteLine($"   assumed capture time error: {vv.Skip(30).Average(q => (q.at - q.pts) / 1000.0) - d.Average():0} ms"); if (au.Count > 20) Console.WriteLine("   sound at-pts ms: " + string.Join(" ", au.Where((_, i) => i % 25 == 0).Select(q => (q.at - q.pts) / 1000)) + $" | real rate {au.Skip(1).Sum(q => q.len) / 4.0 / ((au[^1].at - au[0].at) / 1e6):0} Hz of {ses.Info!["audio"]!["rate"]}");
    }
    cast.Dispose(); return 0;
}
if (!only) foreach (var (file, fmt, copy) in new[] { ("h264.mkv", "h264", true), ("hevc10.mkv", "hevc", true), ("mpeg4.avi", "h264", false) })
{
    var m = Ff.Probe(Path.Combine(dir, file)); int before = tv.Sessions.Count; cast.PlayMovie(m, 0, 0);
    bool done = Wait(() => tv.Sessions.Count > before && tv.Sessions[^1].End, 25000); var s = tv.Sessions[^1];
    var v = s.P.Where(p => p.k == Kind.Video).ToList(); var a = s.P.Where(p => p.k == Kind.Audio).ToList();
    int n = done ? Decode(s.Annex(), fmt) : 0;
    Check(file, done && cast.SendingOriginal == copy && n == 500 && v.Count == 500 && v[0].key, $"frames {n}, video {v.Min(p => p.pts) / 1000}..{v.Max(p => p.pts) / 1000} ms, audio {(a.Count > 0 ? a[0].pts / 1000 : -1)}..{(a.Count > 0 ? a[^1].pts / 1000 : -1)} ms");
    before = tv.Sessions.Count; var sw = Stopwatch.StartNew(); cast.Seek(12.3); Wait(() => tv.Sessions.Count > before && tv.Sessions[^1].P.Count > 20); s = tv.Sessions[^1]; var first = sw.ElapsedMilliseconds;
    Wait(() => s.End); v = s.P.Where(p => p.k == Kind.Video).ToList(); a = s.P.Where(p => p.k == Kind.Audio).ToList();
    Check("  seek to 12.3", v.Count > 0 && v[0].key && v[0].pts <= 12300000 && v[0].pts > 6000000 && Math.Abs(v.Max(p => p.pts) - 19960000) < 60000 && a[0].pts <= 12300000, $"in {first} ms, video from {v[0].pts / 1000}, audio from {a[0].pts / 1000}, target {s.Info!["start"]}");
}
var subs = Ff.LoadSubs(Path.Combine(dir, "h264.mkv"), 0, default); Check("subtitles", subs.Count == 2 && subs[1].Text == "Second\nline" && subs[1].StartUs == 5500000, string.Join("|", subs.Select(x => x.Text.Replace("\n", "/"))));
if (only) { cast.PlayMovie(Ff.Probe(Path.Combine(dir, "h264.mkv")), 0, 0); Wait(() => tv.Sessions.Count > 0); }
var oldCtl = tv.Ctl; int ses0 = tv.Sessions.Count; tv.CtlSock!.Close(); Check("reconnects by itself after a drop", Wait(() => tv.Ctl != oldCtl && cast.Connected && tv.Sessions.Count > ses0, 12000)); Thread.Sleep(500); cast.Stop();
int b4 = tv.Sessions.Count; cast.StartScreen(false); Wait(() => tv.Sessions.Count > b4 && tv.Sessions[^1].P.Count > 0); Thread.Sleep(6000); int idx = tv.Sessions.Count - 1; cast.Stop();
var L = tv.Sessions[idx]; var lv = L.P.Where(p => p.k == Kind.Video).ToList(); var la = L.P.Where(p => p.k == Kind.Audio).ToList();
if (lv.Count > 0) { double fps = (lv.Count - 1) / ((lv[^1].at - lv[0].at) / 1e6); var lag = lv.Skip(30).Select(p => (p.at - p.pts) / 1000.0).OrderBy(x => x).ToList(); double mn = lag[0], md = lag[lag.Count / 2] - mn, hi = lag[lag.Count * 95 / 100] - mn;
  int n = Decode(L.Annex(), "h264"); Check("live screen", fps > 45 && n >= lv.Count - 1, $"{fps:0} fps, {n}/{lv.Count} decode, jitter median {md:0} ms, 95% {hi:0} ms"); } else Check("live screen", false);
if (la.Count > 1) { var span = (la[^1].pts - la[0].pts) / 1e6; var got = la.Take(la.Count - 1).Sum(p => p.len) / 4.0 / (int)L.Info!["audio"]!["rate"]!; var gap = la.Zip(la.Skip(1), (x, y) => y.at - x.at).Max() / 1000; Check("live sound", Math.Abs(span - got) < 0.05, $"{got:0.00} s of sound over {span:0.00} s, pieces of {la[5].len / 192.0:0} ms, longest gap {gap} ms, sound vs picture lag {((la.Skip(10).Average(p => (double)(p.at - p.pts)) - lv.Skip(30).Average(p => (double)(p.at - p.pts))) / 1000):0} ms"); } else Check("live sound", false);
if (lv.Count > 0) { Console.WriteLine("  lag ms each 12th: " + string.Join(" ", lv.Where((_, i) => i % 12 == 0).Select(p => (p.at - p.pts) / 1000))); Console.WriteLine("  frame pts steps ms: " + string.Join(" ", lv.Skip(100).Take(30).Zip(lv.Skip(101), (x, y) => (y.pts - x.pts) / 1000))); }
for (int i = 1; i < la.Count; i++) { long e = la[i - 1].pts + la[i - 1].len * 250000L / (int)L.Info!["audio"]!["rate"]!; if (Math.Abs(la[i].pts - e) > 2000) Console.WriteLine($"  sound jump at piece {i}: {(la[i].pts - e) / 1000} ms"); }
cast.Dispose(); Console.WriteLine(fail == 0 ? "ALL PASSED" : $"{fail} FAILED"); return fail;

static class W32
{
    [System.Runtime.InteropServices.DllImport("user32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode)] public static extern nint FindWindow(string c, string t);
    [System.Runtime.InteropServices.DllImport("user32.dll")] public static extern nint GetDlgItem(nint h, int id);
    [System.Runtime.InteropServices.DllImport("user32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode)] public static extern nint SendMessage(nint h, uint m, nint w, string l);
    [System.Runtime.InteropServices.DllImport("user32.dll")] public static extern bool PostMessage(nint h, uint m, nint w, nint l);
}
