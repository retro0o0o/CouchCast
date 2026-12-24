package app.couchcast;

import android.app.Activity;
import android.app.AlertDialog;
import android.content.Context;
import android.graphics.Color;
import android.graphics.Typeface;
import android.media.AudioManager;
import android.net.wifi.WifiManager;
import android.os.Bundle;
import android.os.Handler;
import android.os.Looper;
import android.provider.Settings;
import android.util.Log;
import android.util.TypedValue;
import android.view.Gravity;
import android.view.KeyEvent;
import android.view.SurfaceHolder;
import android.view.SurfaceView;
import android.view.View;
import android.view.WindowManager;
import android.widget.FrameLayout;
import android.widget.LinearLayout;
import android.widget.ProgressBar;
import android.widget.TextView;
import java.nio.ByteBuffer;
import java.nio.charset.StandardCharsets;
import java.util.concurrent.BlockingQueue;
import java.util.concurrent.LinkedBlockingQueue;
import java.util.concurrent.SynchronousQueue;
import java.util.concurrent.TimeUnit;
import org.json.JSONArray;
import org.json.JSONObject;

public final class MainActivity extends Activity implements Server.Host, SurfaceHolder.Callback, Player.Listener {
    private final Handler ui = new Handler(Looper.getMainLooper());
    private FrameLayout root; private SurfaceView video;
    private LinearLayout home, bar; private TextView homeText, homeState, subs, barTitle, barIcon, barPos, barLen, wait; private ProgressBar progress;
    private Server server; private AudioManager am; private WifiManager.WifiLock wifi;
    private volatile Wire ctl; private volatile Player player; private volatile boolean surfaceReady, visible;
    private volatile long[] cueStart = {}, cueEnd = {}; private volatile String[] cueText = {};
    private long barUntil, idleSince; private int vw = 16, vh = 9, lastVol = -1, ticks;
    private final BlockingQueue<JSONObject> outbox = new LinkedBlockingQueue<>(200);
    private Boolean homeOn;
    private final Object playerGate = new Object();

    private int dp(float v) { return (int) TypedValue.applyDimension(TypedValue.COMPLEX_UNIT_DIP, v, getResources().getDisplayMetrics()); }
    private static android.graphics.drawable.GradientDrawable box(int color, float r) { android.graphics.drawable.GradientDrawable d = new android.graphics.drawable.GradientDrawable(); d.setColor(color); d.setCornerRadius(r); return d; }
    private TextView text(float sp, int color) { TextView t = new TextView(this); t.setTextSize(sp); t.setTextColor(color); return t; }

    @Override protected void onCreate(Bundle b) {
        super.onCreate(b);
        getWindow().addFlags(WindowManager.LayoutParams.FLAG_KEEP_SCREEN_ON);
        am = (AudioManager) getSystemService(Context.AUDIO_SERVICE);
        wifi = ((WifiManager) getApplicationContext().getSystemService(Context.WIFI_SERVICE)).createWifiLock(android.os.Build.VERSION.SDK_INT >= 29 ? WifiManager.WIFI_MODE_FULL_LOW_LATENCY : WifiManager.WIFI_MODE_FULL_HIGH_PERF, "CouchCast");
        wifi.setReferenceCounted(false);
        root = new FrameLayout(this); root.setBackgroundColor(Color.BLACK);
        video = new SurfaceView(this); video.getHolder().addCallback(this);
        root.addView(video, new FrameLayout.LayoutParams(-1, -1, Gravity.CENTER));
        root.addOnLayoutChangeListener((v, l, t, r, bt, ol, ot, or, ob) -> { if (r - l != or - ol || bt - t != ob - ot) ui.post(this::fit); });

        subs = text(26, Color.WHITE); subs.setGravity(Gravity.CENTER); subs.setShadowLayer(dp(3), 0, dp(1), Color.BLACK); subs.setTypeface(Typeface.DEFAULT_BOLD);
        FrameLayout.LayoutParams sp = new FrameLayout.LayoutParams(-1, -2, Gravity.BOTTOM); sp.setMargins(dp(60), 0, dp(60), dp(36)); root.addView(subs, sp);
        wait = text(18, Color.WHITE); wait.setBackground(box(0xC81F2129, dp(24))); wait.setPadding(dp(18), dp(8), dp(18), dp(8)); wait.setVisibility(View.GONE);
        root.addView(wait, new FrameLayout.LayoutParams(-2, -2, Gravity.CENTER));

        bar = new LinearLayout(this); bar.setOrientation(LinearLayout.VERTICAL); bar.setPadding(dp(48), dp(56), dp(48), dp(32));
        bar.setBackground(new android.graphics.drawable.GradientDrawable(android.graphics.drawable.GradientDrawable.Orientation.BOTTOM_TOP, new int[] {0xF0101116, 0xB0101116, 0x00101116})); bar.setVisibility(View.GONE);
        barTitle = text(22, Color.WHITE); barTitle.setSingleLine(true); barTitle.setEllipsize(android.text.TextUtils.TruncateAt.END); barTitle.setTypeface(Typeface.create("sans-serif-medium", Typeface.NORMAL));
        barIcon = text(20, 0xFFFF9F43); barPos = text(16, Color.WHITE); barLen = text(16, 0xFFA0A5B2);
        LinearLayout top = new LinearLayout(this), low = new LinearLayout(this); top.setGravity(Gravity.CENTER_VERTICAL); low.setGravity(Gravity.CENTER_VERTICAL); low.setPadding(0, dp(8), 0, 0);
        top.addView(barIcon, new LinearLayout.LayoutParams(dp(34), -2)); top.addView(barTitle, new LinearLayout.LayoutParams(0, -2, 1));
        progress = new ProgressBar(this, null, android.R.attr.progressBarStyleHorizontal); progress.setMax(1000); progress.setProgressTintList(android.content.res.ColorStateList.valueOf(0xFFFF9F43)); progress.setProgressBackgroundTintList(android.content.res.ColorStateList.valueOf(0xFF6A6F80));
        LinearLayout.LayoutParams mid = new LinearLayout.LayoutParams(0, dp(18), 1); mid.setMargins(dp(14), 0, dp(14), 0);
        low.addView(barPos); low.addView(progress, mid); low.addView(barLen); bar.addView(top); bar.addView(low);
        root.addView(bar, new FrameLayout.LayoutParams(-1, -2, Gravity.BOTTOM));

        home = new LinearLayout(this); home.setOrientation(LinearLayout.VERTICAL); home.setGravity(Gravity.CENTER); home.setBackground(new android.graphics.drawable.GradientDrawable(android.graphics.drawable.GradientDrawable.Orientation.TL_BR, new int[] {0xFF262833, 0xFF14151A}));
        android.widget.ImageView logo = new android.widget.ImageView(this); logo.setImageResource(R.drawable.icon); home.addView(logo, new LinearLayout.LayoutParams(dp(112), dp(112)));
        TextView t = text(38, Color.WHITE); t.setPadding(0, dp(12), 0, dp(18)); t.setText("CouchCast"); t.setGravity(Gravity.CENTER); t.setTypeface(Typeface.DEFAULT_BOLD);
        homeState = text(18, Color.WHITE); homeState.setBackground(box(0xFF2D303B, dp(22))); homeState.setPadding(dp(22), dp(9), dp(22), dp(10));
        homeText = text(18, 0xFFA0A5B2); homeText.setGravity(Gravity.CENTER); homeText.setPadding(dp(40), dp(18), dp(40), 0);
        home.addView(t); home.addView(homeState, new LinearLayout.LayoutParams(-2, -2)); home.addView(homeText); root.addView(home, new FrameLayout.LayoutParams(-1, -1));
        setContentView(root);
        Thread s = new Thread(this::sendLoop, "outbox"); s.setDaemon(true); s.start();
    }

    @Override protected void onStart() {
        super.onStart(); visible = true; wifi.acquire();
        String name = Settings.Global.getString(getContentResolver(), "device_name"); if (name == null || name.isEmpty()) name = android.os.Build.MODEL;
        server = new Server(getSharedPreferences("couchcast", MODE_PRIVATE), name, this); server.start();
        ui.post(tick);
    }

    @Override protected void onStop() {
        super.onStop(); visible = false; ui.removeCallbacks(tick); server.stop(); wifi.release();
        Wire c = ctl; ctl = null; if (c != null) new Thread(c::close).start();
        swap(null, Integer.MAX_VALUE);
    }

    // ---- laptop connection ----
    private void sendLoop() {
        while (true) try { JSONObject o = outbox.take(); Wire c = ctl; if (c != null) try { c.send(o); } catch (Exception e) { c.close(); } } catch (InterruptedException e) { return; }
    }
    private void tell(JSONObject o) { if (ctl != null) outbox.offer(o); }

    @Override public void control(Wire w) throws Exception {
        Wire old = ctl; if (old != null) old.close();
        outbox.clear();
        w.send(Player.caps().put("vol", am.getStreamVolume(AudioManager.STREAM_MUSIC)).put("volMax", am.getStreamMaxVolume(AudioManager.STREAM_MUSIC)));
        ctl = w; if (!visible) { w.close(); return; }
        try {
            while (true) {
                JSONObject m = new JSONObject(new String(w.receive(), StandardCharsets.UTF_8));
                switch (m.getString("t")) {
                    case "pause": { Player p = player; if (p != null) p.setPaused(m.getBoolean("on")); showBar(); sendState(); break; }
                    case "stop": swap(null, m.optInt("gen", Integer.MAX_VALUE)); break;
                    case "vol": am.setStreamVolume(AudioManager.STREAM_MUSIC, m.getInt("v"), AudioManager.FLAG_SHOW_UI); break;
                    case "subs": setSubs(m.getJSONArray("cues")); break;
                }
            }
        } finally { if (ctl == w) ctl = null; w.close(); }
    }

    private void setSubs(JSONArray a) throws Exception {
        int n = a.length(); long[] s = new long[n], e = new long[n]; String[] t = new String[n];
        for (int i = 0; i < n; i++) { JSONArray c = a.getJSONArray(i); s[i] = c.getLong(0); e[i] = c.getLong(1); t[i] = c.getString(2); }
        cueText = new String[0]; cueStart = s; cueEnd = e; cueText = t;
    }

    @Override public void media(Wire w, boolean live) throws Exception {
        byte[] b = w.receive(); if (b[0] != 0) return;
        JSONObject i = new JSONObject(new String(b, 12, b.length - 12, StandardCharsets.UTF_8));
        for (int k = 0; k < 100 && !surfaceReady; k++) Thread.sleep(50);
        Player p;
        synchronized (playerGate) {
            Player old = player; player = null; if (old != null) old.close();
            if (!visible || !surfaceReady) return;
            try { p = new Player(i, video.getHolder().getSurface(), live, this); }
            catch (Exception e) { Log.e("CouchCast", "player", e); failed("The TV can't play this video format."); return; }
            player = p;
        }
        ui.post(() -> { home.setVisibility(View.GONE); if (!live) showBar(); });
        while (player == p) {
            b = w.receive(); ByteBuffer h = ByteBuffer.wrap(b, 4, 8);
            p.packet(b[0], b[1] == 1, h.getLong(), b[0] == 3 ? new byte[0] : java.util.Arrays.copyOfRange(b, 12, b.length));
        }
    }

    /** Ends the current player if it isn't newer than maxGen. */
    private void swap(Player next, int maxGen) {
        new Thread(() -> { synchronized (playerGate) { Player p = player; if (p != null && p.gen <= maxGen) { player = next; p.close(); } } }).start();
    }

    @Override public boolean approve(String pc, String code) {
        SynchronousQueue<Boolean> answer = new SynchronousQueue<>(); AlertDialog[] d = new AlertDialog[1];
        ui.post(() -> {
            if (!visible) return;
            TextView c = text(48, 0xFFFF9F43); c.setText(code); c.setGravity(Gravity.CENTER); c.setPadding(0, dp(16), 0, dp(8)); c.setTypeface(Typeface.DEFAULT_BOLD);
            d[0] = new AlertDialog.Builder(this).setTitle("Connect " + pc + "?").setMessage("Only say yes if the laptop shows this same number.").setView(c)
                .setPositiveButton("Yes, connect", (x, y) -> put(answer, true)).setNegativeButton("No", (x, y) -> put(answer, false)).setOnCancelListener(x -> put(answer, false)).show();
            d[0].getButton(AlertDialog.BUTTON_NEGATIVE).requestFocus();
        });
        try { Boolean r = answer.poll(110, TimeUnit.SECONDS); ui.post(() -> { if (d[0] != null && d[0].isShowing()) d[0].dismiss(); }); return r != null && r; }
        catch (InterruptedException e) { return false; }
    }
    private static void put(SynchronousQueue<Boolean> q, boolean v) { new Thread(() -> { try { q.offer(v, 2, TimeUnit.SECONDS); } catch (InterruptedException ignored) { } }).start(); }

    // ---- screen ----
    @Override public void size(int w, int h) { ui.post(() -> { vw = w; vh = h; fit(); }); }
    private void fit() {
        int W = root.getWidth(), H = root.getHeight(); if (W == 0 || vw == 0 || vh == 0) return;
        int w = W, h = (int) ((long) W * vh / vw); if (h > H) { h = H; w = (int) ((long) H * vw / vh); }
        if (Math.abs(w - W) <= W / 160) w = W; if (Math.abs(h - H) <= H / 160) h = H;
        FrameLayout.LayoutParams p = (FrameLayout.LayoutParams) video.getLayoutParams(); if (p.width != w || p.height != h) { p.width = w; p.height = h; video.setLayoutParams(p); }
    }
    @Override public void failed(String why) { try { tell(new JSONObject().put("t", "err").put("msg", why)); } catch (Exception ignored) { } }
    @Override public void surfaceCreated(SurfaceHolder h) { surfaceReady = true; }
    @Override public void surfaceChanged(SurfaceHolder h, int f, int w, int hh) { }
    @Override public void surfaceDestroyed(SurfaceHolder h) { surfaceReady = false; synchronized (playerGate) { Player p = player; player = null; if (p != null) p.close(); } }

    private void showBar() { barUntil = System.currentTimeMillis() + 3500; }
    private static String t(long us) { long s = Math.max(0, us / 1000000); return s >= 3600 ? String.format(java.util.Locale.ROOT, "%d:%02d:%02d", s / 3600, s / 60 % 60, s % 60) : String.format(java.util.Locale.ROOT, "%d:%02d", s / 60, s % 60); }

    private void sendState() {
        Player p = player; if (p == null || ctl == null) return;
        try { tell(new JSONObject().put("t", "state").put("gen", p.gen).put("pos", p.live ? 0 : p.position()).put("paused", p.paused()).put("buffering", p.buffering()).put("dropped", p.dropped).put("delay", p.live ? p.totalDelay() : 0).put("ended", p.ended())); } catch (Exception ignored) { }
    }

    private final Runnable tick = this::onTick;
    private void onTick() {
            ui.postDelayed(tick, 100); ticks++;
            Player p = player; long now = System.currentTimeMillis(); String s = "";
            if (p != null) {
                idleSince = 0; p.tick();
                if (!p.live) {
                    long pos = p.position(); long[] a = cueStart, e = cueEnd; String[] x = cueText;
                    if (x.length == a.length && x.length == e.length) { StringBuilder sb = new StringBuilder(); for (int i = 0; i < x.length && a[i] <= pos; i++) if (pos < e[i]) { if (sb.length() > 0) sb.append('\n'); sb.append(x[i]); } s = sb.toString(); }
                    boolean show = now < barUntil || p.paused(); bar.setVisibility(show ? View.VISIBLE : View.GONE);
                    if (show) { barTitle.setText(p.title); barIcon.setText(p.paused() ? "\u275A\u275A" : "\u25B6\uFE0E"); barPos.setText(t(pos)); barLen.setText(t(p.duration)); if (p.duration > 0) progress.setProgress((int) (pos * 1000 / p.duration)); }
                    boolean w = p.buffering(); wait.setText("Loading..."); wait.setVisibility(w ? View.VISIBLE : View.GONE);
                } else { bar.setVisibility(View.GONE); wait.setVisibility(View.GONE); }
                if (ticks % 5 == 0) sendState();
                if (ticks % 50 == 0) Log.i("CouchCast", (p.live ? "live delay " + Math.round(p.totalDelay()) + " ms, decode " + p.decodeUs / 1000 + " ms" : "movie at " + t(p.position()) + ", buffered " + p.bufferedUs() / 1000 + " ms") + ", dropped " + p.dropped + ", sound " + p.soundInfo());
                if (p.ended()) { sendState(); swap(null, p.gen); }
            } else {
                bar.setVisibility(View.GONE); wait.setVisibility(View.GONE);
                if (idleSince == 0) idleSince = now;
                if (now - idleSince > 900) home.setVisibility(View.VISIBLE);
                boolean on = ctl != null;
                if (homeOn == null || homeOn != on) {
                    homeOn = on; android.text.SpannableString st = new android.text.SpannableString("\u25CF  " + (on ? "Laptop connected" : "Waiting for the laptop"));
                    st.setSpan(new android.text.style.ForegroundColorSpan(on ? 0xFF5CC980 : 0xFFFF9F43), 0, 1, 0); homeState.setText(st);
                    homeText.setText(on ? "Choose a movie on the laptop, or show its screen" : "Open CouchCast on the laptop, on the same Wi-Fi");
                }
            }
            if (!s.contentEquals(subs.getText())) subs.setText(s);
            int v = am.getStreamVolume(AudioManager.STREAM_MUSIC);
            if (v != lastVol) { lastVol = v; try { tell(new JSONObject().put("t", "vol").put("v", v)); } catch (Exception ignored) { } }
    }

    // ---- TV remote ----
    private void key(String k) { showBar(); try { tell(new JSONObject().put("t", "key").put("k", k)); } catch (Exception ignored) { } }
    @Override public boolean onKeyDown(int c, KeyEvent e) {
        if (player == null) return super.onKeyDown(c, e);
        switch (c) {
            case KeyEvent.KEYCODE_DPAD_CENTER: case KeyEvent.KEYCODE_ENTER: case KeyEvent.KEYCODE_MEDIA_PLAY_PAUSE: case KeyEvent.KEYCODE_MEDIA_PLAY: case KeyEvent.KEYCODE_MEDIA_PAUSE: if (e.getRepeatCount() == 0) key("toggle"); return true;
            case KeyEvent.KEYCODE_DPAD_LEFT: case KeyEvent.KEYCODE_MEDIA_REWIND: key("back"); return true;
            case KeyEvent.KEYCODE_DPAD_RIGHT: case KeyEvent.KEYCODE_MEDIA_FAST_FORWARD: key("fwd"); return true;
            case KeyEvent.KEYCODE_BACK: case KeyEvent.KEYCODE_MEDIA_STOP: key("stop"); if (ctl == null) swap(null, Integer.MAX_VALUE); return true;
        }
        return super.onKeyDown(c, e);
    }
}
