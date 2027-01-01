using System.Collections.Concurrent;
using System.Runtime.InteropServices;

namespace CouchCast;

public sealed class MainForm : Form
{
    readonly Config cfg = Config.Load();
    readonly Caster cast;
    readonly BlockingCollection<Action> work = new();
    readonly System.Windows.Forms.Timer tick = new() { Interval = 250 };

    readonly Pick tvs = new("", Look.Screen), audio = new("Sound", Look.Note), subs = new("Subtitles", Look.Subs) { Extra = "Choose a subtitle file..." };
    readonly Btn connect = new("Connect"), open = new("Play a movie", Look.Movie, Shape.Tile) { Sub = "In original quality" }, screen = new("Show laptop screen", Look.Screen, Shape.Tile) { Sub = "Mirror everything" };
    readonly Btn back = new("10 s", Look.Rewind) { AccessibleName = "Back 10 seconds" }, play = new("Pause", Look.Pause, Shape.Round), fwd = new("10 s", Look.Forward) { AccessibleName = "Forward 10 seconds" };
    readonly Btn stop = new("Stop", Look.Stop), stopScreen = new("Stop showing", Look.Stop);
    readonly Label title = Look.Label("", Look.Title, Color.White), info = Look.Label("", Look.Small, Look.Dim), time = Look.Label("0:00", Look.Small, Look.Dim, ContentAlignment.BottomLeft), total = Look.Label("0:00", Look.Small, Look.Dim, ContentAlignment.BottomRight);
    readonly Label bigIcon = Look.Label(Look.Movie, Look.Icon(40), Look.Line, ContentAlignment.BottomCenter), bigText = Look.Label("", Look.Title, Color.White, ContentAlignment.MiddleCenter), bigSub = Look.Label("", Look.Small, Look.Dim, ContentAlignment.TopCenter);
    readonly Label status = Look.Label("", Look.Small, Look.Dim), volText = Look.Label("", Look.Small, Look.Dim, ContentAlignment.MiddleRight);
    readonly Bar seek = new(), vol = new() { Live = true };
    readonly Switch mute = new("Mute the laptop while showing its screen");
    readonly CardPanel now = new();
    readonly TableLayoutPanel moviePage, plainPage;

    List<Found> found = [];
    bool finding, busy, filling;
    double? pendingSeek;
    DateTime lastSave = DateTime.UtcNow, lastFind = DateTime.MinValue;
    string? openAtStart;
    string note = "";

    static TableLayoutPanel Grid(float[] cols, float[] rows)   // positive: pixels, negative: share of the rest
    {
        var p = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = cols.Length, RowCount = rows.Length, Margin = Padding.Empty };
        foreach (var c in cols) p.ColumnStyles.Add(new ColumnStyle(c < 0 ? SizeType.Percent : SizeType.Absolute, Math.Abs(c)));
        foreach (var r in rows) p.RowStyles.Add(new RowStyle(r < 0 ? SizeType.Percent : SizeType.Absolute, Math.Abs(r)));
        return p;
    }
    static TableLayoutPanel Row(float[] cols, params Control[] cells) { var p = Grid(cols, [-100]); for (int i = 0; i < cells.Length; i++) p.Controls.Add(cells[i], i, 0); return p; }

    public MainForm(string? file)
    {
        openAtStart = file;
        cast = new Caster(cfg);
        SuspendLayout();
        AutoScaleDimensions = new SizeF(96, 96); AutoScaleMode = AutoScaleMode.Dpi;
        Icon = Icon.ExtractAssociatedIcon(Environment.ProcessPath!); Text = "CouchCast"; Font = new Font("Segoe UI", 10); BackColor = Look.Back; ForeColor = Color.White;
        ClientSize = new Size(580, 510); MinimumSize = new Size(520, 540); StartPosition = FormStartPosition.CenterScreen;
        AllowDrop = true; KeyPreview = true; DoubleBuffered = true;
        mute.Checked = cfg.MuteLaptop; seek.Hint = v => T(v * (cast.Movie?.Duration ?? 0));

        moviePage = Grid([-100], [28, 20, 34, 20, -100, 44]); moviePage.Padding = new Padding(8, 4, 8, 4);
        moviePage.Controls.Add(title); moviePage.Controls.Add(info); moviePage.Controls.Add(seek); moviePage.Controls.Add(Row([-50, -50], time, total));
        moviePage.Controls.Add(Row([-50, 84, 76, 84, -50], new Panel { Size = Size.Empty }, Mid(back), play, Mid(fwd), new Panel { Size = Size.Empty }));
        moviePage.Controls.Add(Row([-37, -37, -26], audio, subs, stop));
        plainPage = Grid([-100], [-56, 32, 24, 48, -44]); plainPage.Padding = new Padding(18, 6, 18, 6);
        plainPage.Controls.Add(bigIcon); plainPage.Controls.Add(bigText); plainPage.Controls.Add(bigSub); plainPage.Controls.Add(Row([-50, 150, -50], new Panel { Size = Size.Empty }, stopScreen, new Panel { Size = Size.Empty }));
        moviePage.Visible = false; now.Controls.Add(moviePage); now.Controls.Add(plainPage);

        var g = Grid([-100], [48, 88, -100, 34, 30, 34]); g.Padding = new Padding(16, 14, 16, 8);
        g.Controls.Add(Row([-100, 124], tvs, connect));
        g.Controls.Add(Row([-50, -50], open, screen));
        g.Controls.Add(now);
        g.Controls.Add(Row([28, -100, 48], Look.Label(Look.Volume, Look.Icon(17), Look.Dim, ContentAlignment.MiddleCenter), vol, volText));
        g.Controls.Add(mute); g.Controls.Add(status);
        now.Margin = new Padding(4, 6, 4, 8); mute.Margin = new Padding(6, 0, 0, 0); status.Margin = new Padding(5, 0, 0, 0);
        Controls.Add(g);
        ResumeLayout(true);

        connect.Click += (_, _) => { if (cast.Connected) { userDisconnected = true; Do(cast.Disconnect); } else ConnectSelected(); };
        open.Click += (_, _) => PickMovie();
        screen.Click += (_, _) => { note = ""; Do(() => cast.StartScreen(cfg.MuteLaptop)); };
        play.Click += (_, _) => Toggle(); back.Click += (_, _) => Skip(-10); fwd.Click += (_, _) => Skip(10); stop.Click += (_, _) => Do(cast.Stop); stopScreen.Click += (_, _) => Do(cast.Stop);
        seek.Picked += v => SeekTo(v * (cast.Movie?.Duration ?? 0));
        vol.Picked += v => { int x = (int)Math.Round(v * cast.VolumeMax); if (x != cast.Volume) cast.SetVolume(x); };
        mute.CheckedChanged += (_, _) => { cfg.MuteLaptop = mute.Checked; cfg.Save(); };
        audio.Picked += () => { int i = audio.GetIndex(); if (!filling && i >= 0 && cast.Mode == Mode.Movie) Do(() => cast.SetAudio(i)); };
        subs.Picked += () => { if (!filling && cast.Movie != null) LoadSubs(cast.Movie, subs.SelectedItem as SubChoice); };
        subs.ExtraPicked += PickSubs;
        DragEnter += (_, e) => { bool ok = cast.Connected && e.Data!.GetDataPresent(DataFormats.FileDrop); e.Effect = ok ? DragDropEffects.Copy : DragDropEffects.None; Glow(ok); };
        DragLeave += (_, _) => Glow(false);
        DragDrop += (_, e) => { Glow(false); if (e.Data!.GetData(DataFormats.FileDrop) is string[] { Length: > 0 } f) { if (IsSrt(f[0])) AttachSubs(f[0]); else Play(f[0]); } };

        cast.Changed += () => Ui(Sync);
        cast.Message += m => Ui(() => { note = m; Sync(); });
        cast.Ended += () => Ui(() => { note = "The movie finished."; Sync(); });
        cast.RemoteKey += k => Ui(() => { switch (k) { case "toggle": Toggle(); break; case "back": Skip(-10); break; case "fwd": Skip(10); break; case "stop": Do(cast.Stop); break; } });
        tick.Tick += (_, _) => Tick();
        Shown += (_, _) => { ActiveControl = null; tick.Start(); Tick(); Sync(); };
        FormClosing += (_, _) => { tick.Stop(); work.CompleteAdding(); cast.Dispose(); Awake(Mode.Idle); };
        new Thread(() => { foreach (var a in work.GetConsumingEnumerable()) { try { a(); } catch (Exception e) { Ui(() => { note = e.Message; Sync(); }); } } }) { IsBackground = true }.Start();
    }

    /// <summary>Centres a button of normal height next to the bigger play button.</summary>
    static Control Mid(Btn b) { var p = Grid([-100], [-50, 42, -50]); b.Margin = new Padding(2); p.Controls.Add(b, 0, 1); return p; }
    void Glow(bool on) { if (now.Glow != on) { now.Glow = on; now.Invalidate(); } }

    void Ui(Action a) { try { if (IsHandleCreated && !IsDisposed) BeginInvoke(a); } catch (InvalidOperationException) { } }
    void Do(Action a) { if (!work.IsAddingCompleted) work.Add(a); }

    // ---- TV ----
    sealed record TvChoice(Found F, bool Known) { public override string ToString() => F.Name + (Known ? "" : "  -  new"); }

    async void Tick()
    {
        if (cast.Mode == Mode.Movie && !seek.Dragging) ShowTime(cast.Position);
        if (cast.Mode == Mode.Movie && cast.Position > 30 && DateTime.UtcNow - lastSave > TimeSpan.FromSeconds(30))
        {
            lastSave = DateTime.UtcNow; cfg.Resume[cast.Movie!.Path] = cast.Position; Do(cfg.Save);
        }
        if (cast.Connected || busy || finding || cast.Mode != Mode.Idle || DateTime.UtcNow - lastFind < TimeSpan.FromSeconds(1.5)) return;
        finding = true;
        try
        {
            var f = await Link.Discover(cfg.Tvs.Select(t => t.Ip), 1500);
            if (IsDisposed || cast.Connected || busy) return;
            if (!f.Select(x => x.Id).SequenceEqual(found.Select(x => x.Id)) || f.Count != tvs.Items.Count)
            {
                tvs.Items.Clear(); foreach (var x in f) tvs.Items.Add(new TvChoice(x, cfg.Tvs.Any(t => t.Id == x.Id)));
                if (f.Count > 0) tvs.SetIndex(Math.Max(0, f.FindIndex(x => cfg.Tvs.Any(t => t.Id == x.Id))));
            }
            found = f; Sync();
            if (!userDisconnected && tvs.SelectedItem is TvChoice { Known: true }) ConnectSelected();
        }
        catch (Exception e) { note = e.Message; Sync(); }
        finally { finding = false; lastFind = DateTime.UtcNow; }
    }

    bool userDisconnected;

    async void ConnectSelected()
    {
        if (busy || tvs.SelectedItem is not TvChoice ch) return;
        busy = true; note = "Connecting..."; Sync();
        try
        {
            var tv = cfg.Tvs.FirstOrDefault(t => t.Id == ch.F.Id);
            if (tv != null)
            {
                tv.Ip = ch.F.Ip;
                try { await Task.Run(() => cast.Connect(tv)); }
                catch (LinkException e) when (e.Code == "unpaired") { cfg.Tvs.Remove(tv); tv = null; }
            }
            if (tv == null)
            {
                tv = await PairDialog(ch.F);
                cfg.Tvs.RemoveAll(t => t.Id == tv.Id); cfg.Tvs.Add(tv);
                await Task.Run(() => cast.Connect(tv));
            }
            cfg.Save(); note = ""; userDisconnected = false;
            if (openAtStart is { } f) { openAtStart = null; Play(f); }
        }
        catch (Exception e) { note = e.Message; userDisconnected = true; }
        finally { busy = false; Sync(); }
    }

    async Task<Tv> PairDialog(Found f)
    {
        using var cts = new CancellationTokenSource();
        using var d = new Form { Text = "Connect to " + f.Name, ClientSize = new Size(400, 200), FormBorderStyle = FormBorderStyle.FixedDialog, StartPosition = FormStartPosition.CenterParent, MaximizeBox = false, MinimizeBox = false, BackColor = Look.Back, ForeColor = Color.White, Font = Font };
        var code = new Label { Text = "...", Font = new Font("Segoe UI Semibold", 30), ForeColor = Look.Accent, Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleCenter };
        d.Controls.Add(code);
        d.Controls.Add(new Label { Text = "If the TV shows the same number,\nchoose \"Yes, connect\" with the TV remote.", Dock = DockStyle.Bottom, Height = 70, TextAlign = ContentAlignment.MiddleCenter });
        d.FormClosed += (_, _) => cts.Cancel();
        d.Show(this); Enabled = false;
        try { return await Task.Run(() => Link.Pair(f.Ip, cfg.PcId, Environment.MachineName, s => Ui(() => { if (!code.IsDisposed) code.Text = s; }), cts.Token)); }
        catch (Exception) when (cts.IsCancellationRequested) { throw new LinkException("Pairing was cancelled."); }
        catch (IOException) { throw new LinkException("Pairing didn't finish. Try again."); }
        finally { Enabled = true; d.Close(); Activate(); }
    }

    // ---- movie ----
    sealed record SubChoice(string Name, string? File, int Stream) { public override string ToString() => Name; }

    void PickMovie()
    {
        using var d = new OpenFileDialog { Title = "Choose a movie", Filter = "Videos|*.mkv;*.mp4;*.avi;*.mov;*.m4v;*.webm;*.wmv;*.ts;*.m2ts;*.mpg;*.mpeg;*.flv|All files|*.*", InitialDirectory = Directory.Exists(cfg.LastFolder) ? cfg.LastFolder : "" };
        if (d.ShowDialog(this) == DialogResult.OK) Play(d.FileName);
    }

    async void Play(string file)
    {
        if (!cast.Connected) { note = "Connect to the TV first."; Sync(); return; }
        note = "Opening..."; Sync();
        try
        {
            var m = await Task.Run(() => Ff.Probe(file));
            cfg.LastFolder = Path.GetDirectoryName(file) ?? "";
            double at = 0;
            if (cfg.Resume.TryGetValue(file, out var r) && r > 30 && r < m.Duration - 60 &&
                MessageBox.Show(this, $"Continue from {T(r)}?", "CouchCast", MessageBoxButtons.YesNo, MessageBoxIcon.Question) == DialogResult.Yes) at = r;
            filling = true;
            audio.Items.Clear(); foreach (var t in m.Audio) audio.Items.Add(t.Label); audio.SetIndex(m.Audio.Count > 0 ? 0 : -1);
            subs.Items.Clear(); subs.Items.Add(new SubChoice("Off", null, -1));
            var dir = Path.GetDirectoryName(file)!; var stem = Path.GetFileNameWithoutExtension(file);
            foreach (var s in Directory.GetFiles(dir, "*.srt").Where(s => Path.GetFileName(s).StartsWith(stem, StringComparison.OrdinalIgnoreCase))) subs.Items.Add(new SubChoice(Path.GetFileName(s), s, 0));
            foreach (var t in m.Subs.Where(Ff.IsText)) subs.Items.Add(new SubChoice(t.Label, null, t.Index));
            subs.SetIndex(0); filling = false; note = "";
            Do(() => cast.PlayMovie(m, at, 0));
        }
        catch (Exception e) { note = e.Message; }
        finally { filling = false; Sync(); }
    }

    static bool IsSrt(string f) => f.EndsWith(".srt", StringComparison.OrdinalIgnoreCase);

    void PickSubs()
    {
        if (cast.Movie is not { } m) return;
        using var d = new OpenFileDialog { Title = "Choose a subtitle file", Filter = "Subtitles (*.srt)|*.srt", InitialDirectory = Path.GetDirectoryName(m.Path) ?? "" };
        if (d.ShowDialog(this) == DialogResult.OK && cast.Movie == m) AttachSubs(d.FileName);
    }

    /// <summary>Uses a subtitle file from anywhere, whatever its name, for the movie that is playing.</summary>
    void AttachSubs(string file)
    {
        if (cast.Mode != Mode.Movie) { note = "Play the movie first, then add its subtitles."; Sync(); return; }
        int i = subs.Items.FindIndex(x => string.Equals((x as SubChoice)?.File, file, StringComparison.OrdinalIgnoreCase));
        if (i < 0) { i = subs.Items.Count; subs.Items.Add(new SubChoice(Path.GetFileName(file), file, 0)); }
        subs.SetIndex(i); LoadSubs(cast.Movie!, (SubChoice)subs.Items[i]);
    }

    CancellationTokenSource? subJob;
    async void LoadSubs(MediaInfo m, SubChoice? c)
    {
        subJob?.Cancel(); var job = subJob = new CancellationTokenSource();
        if (c == null || (c.File == null && c.Stream < 0)) { Do(() => cast.SetSubs([])); return; }
        note = c.File == null ? "Reading the subtitles from the movie. This can take a minute..." : ""; Sync();
        try
        {
            var cues = await Task.Run(() => c.File != null ? Ff.ParseSrt(ReadText(c.File)) : Ff.LoadSubs(m.Path, c.Stream, job.Token));
            if (job.IsCancellationRequested || cast.Movie != m) return;
            note = cues.Count == 0 ? "No subtitles were found in there." : ""; Do(() => cast.SetSubs(cues));
        }
        catch (Exception e) { note = e.Message; }
        Sync();
    }

    static string ReadText(string f)
    {
        var b = File.ReadAllBytes(f);
        if (b.Length > 1 && (b[0] == 0xFF && b[1] == 0xFE || b[0] == 0xFE && b[1] == 0xFF)) return File.ReadAllText(f);
        try { return new System.Text.UTF8Encoding(false, true).GetString(b); } catch { return System.Text.Encoding.Latin1.GetString(b); }
    }

    void Toggle() { if (cast.Mode == Mode.Movie) cast.SetPaused(!cast.Paused); }
    void Skip(double s) => SeekTo((pendingSeek ?? cast.Position) + s);

    /// <summary>Quick repeated presses add up, and only the last target is actually opened.</summary>
    void SeekTo(double s)
    {
        if (cast.Mode != Mode.Movie) return;
        pendingSeek = Math.Clamp(s, 0, Math.Max(0, cast.Movie!.Duration - 2)); ShowTime(pendingSeek.Value);
        var t = pendingSeek.Value;
        Task.Delay(200).ContinueWith(_ => Ui(() => { if (pendingSeek == t) Do(() => { cast.Seek(t); Ui(() => { if (pendingSeek == t) pendingSeek = null; }); }); }));
    }

    static string T(double s) { var t = TimeSpan.FromSeconds(Math.Max(0, s)); return t.TotalHours >= 1 ? $"{(int)t.TotalHours}:{t.Minutes:00}:{t.Seconds:00}" : $"{t.Minutes}:{t.Seconds:00}"; }

    void ShowTime(double p)
    {
        p = pendingSeek ?? p; double d = cast.Movie?.Duration ?? 0;
        Say(time, T(p)); Say(total, T(d)); seek.SetValue(d > 0 ? p / d : 0);
    }

    static void Say(Control c, string s) { if (c.Text != s) c.Text = s; }

    void Sync()
    {
        if (IsDisposed) return;
        bool c = cast.Connected, mv = cast.Mode == Mode.Movie, sc = cast.Mode == Mode.Screen;
        connect.Set(c ? "Disconnect" : busy ? "Connecting" : "Connect", ""); connect.Enabled = !busy && (c || tvs.Items.Count > 0);
        tvs.Enabled = !c && !busy && tvs.Items.Count > 1;
        string tv = c ? cast.Tv!.Name + "  -  connected" : tvs.SelectedItem?.ToString() ?? "Looking for your TV...";
        if (tvs.Good != c) { tvs.Good = c; tvs.Invalidate(); }
        tvs.Set(tv, Look.Screen);
        open.Enabled = c; screen.Enabled = c && !sc; open.Set(open.Text, open.Glyph, open.Sub, mv); screen.Set(screen.Text, screen.Glyph, screen.Sub, sc);
        if (moviePage.Visible != mv) { now.SuspendLayout(); moviePage.Visible = mv; plainPage.Visible = !mv; now.ResumeLayout(); }
        if (mv)
        {
            Say(title, Path.GetFileNameWithoutExtension(cast.Movie!.Path));
            Say(info, cast.Buffering ? "Loading..." : (cast.Paused ? "Paused  -  " : "") + (cast.SendingOriginal ? "Original quality" : "Converted for the TV") + (cast.Movie.Height > 0 ? $"  -  {cast.Movie.Width}x{cast.Movie.Height}" : ""));
            audio.Enabled = audio.Items.Count > 1; subs.Enabled = true; audio.Refill(); subs.Refill();
            play.Set(cast.Paused ? "Play" : "Pause", cast.Paused ? Look.Play : Look.Pause); ShowTime(cast.Position);
        }
        else
        {
            Say(bigIcon, sc ? Look.Screen : Look.Movie); bigIcon.ForeColor = sc ? Look.Accent : Look.Line; stopScreen.Visible = sc;
            Say(bigText, sc ? "Your laptop screen is on the TV" : c ? "Drop a movie here" : tvs.Items.Count > 0 ? "Ready to connect" : "Open CouchCast on the TV");
            Say(bigSub, sc ? cast.DelayMs > 0 ? $"About {cast.DelayMs / 1000:0.0#} seconds behind" : "Starting..." : c ? "or press Play a movie" : tvs.Items.Count > 0 ? "Press Connect to use this TV" : "The TV and laptop must be on the same Wi-Fi");
        }
        vol.Enabled = c && cast.Volume >= 0; if (cast.Volume >= 0) vol.SetValue(cast.Volume / (double)cast.VolumeMax); Say(volText, vol.Enabled ? $"{cast.Volume * 100 / cast.VolumeMax}%" : "");
        Say(status, note != "" ? note : mv ? "Space: pause     Left / Right: skip     Up / Down: volume" : ""); status.ForeColor = note != "" ? Look.Hot : Look.Off;
        Awake(cast.Mode);
    }

    protected override bool ProcessCmdKey(ref Message msg, Keys k)
    {
        if (cast.Mode == Mode.Movie && !tvs.DroppedDown && !audio.DroppedDown && !subs.DroppedDown)
            switch (k)
            {
                case Keys.Space: Toggle(); return true;
                case Keys.Left: Skip(-10); return true;
                case Keys.Right: Skip(10); return true;
                case Keys.Up: cast.SetVolume(cast.Volume + 1); return true;
                case Keys.Down: cast.SetVolume(cast.Volume - 1); return true;
            }
        return base.ProcessCmdKey(ref msg, k);
    }

    [DllImport("kernel32.dll")] static extern uint SetThreadExecutionState(uint f);
    /// <summary>Stops the laptop from sleeping while it is sending.</summary>
    static void Awake(Mode m) => SetThreadExecutionState(0x80000000 | (m == Mode.Idle ? 0u : 1u) | (m == Mode.Screen ? 2u : 0u));
}
