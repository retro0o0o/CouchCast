package app.couchcast;

import android.media.MediaCodec;
import android.media.MediaCodecInfo;
import android.media.MediaCodecList;
import android.media.MediaFormat;
import android.os.Build;
import android.util.Log;
import android.view.Surface;
import java.nio.ByteBuffer;
import java.util.ArrayDeque;
import org.json.JSONObject;

/** Plays one stream. Movies are buffered for smoothness; the live screen is shown as soon as possible. */
final class Player {
    interface Listener { void size(int w, int h); void failed(String why); }

    private static final class Pkt { final byte[] d; final long pts; final boolean key; Pkt(byte[] d, long p, boolean k) { this.d = d; pts = p; key = k; } }

    /** A queue with a size in bytes and in stream time. */
    private static final class Q {
        final Player o; Q(Player o) { this.o = o; }   // static on purpose: d8 crashes on inner classes from new JDKs
        final ArrayDeque<Pkt> q = new ArrayDeque<>(); long bytes, last = Long.MIN_VALUE;
        synchronized void add(Pkt p) throws InterruptedException {
            while (!o.stop && !o.live && (bytes > 48L << 20 || (bytes > 2 << 20 && spanUs() > 20_000_000))) wait(200);
            q.add(p); bytes += p.d.length; last = Math.max(last, p.pts); notifyAll();
        }
        synchronized Pkt take() throws InterruptedException {
            while (q.isEmpty() && !o.stop && !o.end) wait(100);
            Pkt p = q.poll(); if (p != null) { bytes -= p.d.length; notifyAll(); } return p;
        }
        synchronized long spanUs() { return q.isEmpty() ? 0 : last - q.peek().pts; }
        synchronized int size() { return q.size(); }
        synchronized int dropToKey() {
            int n = 0; Pkt newest = null; for (Pkt p : q) if (p.key) newest = p;
            if (newest != null) while (q.peek() != newest) { bytes -= q.poll().d.length; n++; } return n;
        }
    }

    final int gen; final boolean live; final long start, duration; final String title;
    private final Listener on;
    private final Q vq = new Q(this), aq = new Q(this);
    private final MediaCodec vdec; private MediaCodec adec;
    private Sound sound;
    private volatile boolean stop, end, paused, running, videoDone, audioDone;
    private volatile boolean firstShown;
    private volatile long minOff = Long.MAX_VALUE; private int offSeen;
    // clock for movies without sound
    private long basePts, baseNano;
    volatile int dropped; volatile double delayMs; volatile long decodeUs;
    private final java.util.concurrent.ConcurrentHashMap<Long, Long> fed = new java.util.concurrent.ConcurrentHashMap<>();

    Player(JSONObject i, Surface s, boolean live, Listener on) throws Exception {
        this.on = on; this.live = live; gen = i.getInt("gen"); start = i.optLong("start"); duration = i.optLong("duration"); title = i.optString("title"); paused = i.optBoolean("paused");
        basePts = start;
        String mime = i.getString("mime"); int w = Math.max(16, i.optInt("w", 1920)), h = Math.max(16, i.optInt("h", 1080));
        MediaFormat f = MediaFormat.createVideoFormat(mime, w, h);
        f.setByteBuffer("csd-0", ByteBuffer.wrap(Wire.d64(i.getString("csd"))));
        f.setInteger(MediaFormat.KEY_MAX_INPUT_SIZE, live ? 2 << 20 : 8 << 20);
        f.setInteger(MediaFormat.KEY_PRIORITY, 0);
        MediaCodec c = MediaCodec.createDecoderByType(mime);
        if (live && Build.VERSION.SDK_INT >= 30 && c.getCodecInfo().getCapabilitiesForType(mime).isFeatureSupported(MediaCodecInfo.CodecCapabilities.FEATURE_LowLatency)) f.setInteger(MediaFormat.KEY_LOW_LATENCY, 1);
        try { c.configure(f, s, null, 0); c.start(); } catch (Exception e) { c.release(); throw e; }
        vdec = c; Log.i("CouchCast", "video decoder " + c.getName() + (f.containsKey(MediaFormat.KEY_LOW_LATENCY) ? " (low latency)" : ""));
        try {
            JSONObject a = i.optJSONObject("audio");
            if (a != null) {
                int rate = a.getInt("rate"), ch = a.getInt("ch");
                sound = new Sound(rate, ch, live); liveRate = rate;
                if (!live) {
                    MediaFormat af = MediaFormat.createAudioFormat(a.getString("mime"), rate, ch);
                    af.setByteBuffer("csd-0", ByteBuffer.wrap(Wire.d64(a.getString("csd"))));
                    adec = MediaCodec.createDecoderByType(a.getString("mime")); adec.configure(af, null, null, 0); adec.start();
                }
            } else audioDone = true;
        } catch (Exception e) { release(); throw e; }
        thread("video-in", this::feedVideo); thread("video-out", this::showVideo);
        if (sound != null) { if (live) thread("sound", this::liveSound); else { thread("sound-in", this::feedAudio); thread("sound-out", this::playAudio); } }
    }

    private interface Job { void run() throws Exception; }
    private final java.util.List<Thread> threads = new java.util.ArrayList<>();
    private void thread(String n, Job j) {
        Thread t = new Thread(() -> {
            if (live) android.os.Process.setThreadPriority(android.os.Process.THREAD_PRIORITY_URGENT_DISPLAY);
            try { j.run(); } catch (Exception e) { if (!stop) { Log.e("CouchCast", n, e); on.failed("The TV couldn't play this (" + n + ")."); } }
        }, n);
        threads.add(t); t.start();
    }

    void packet(byte kind, boolean key, long pts, byte[] d) throws InterruptedException {
        if (kind == 3) { end = true; return; }
        if (live) {
            long o = System.nanoTime() / 1000 - pts;
            minOff = offSeen++ < 20 ? o : Math.min(minOff + 1, o);
        }
        (kind == 1 ? vq : aq).add(new Pkt(d, pts, key));
        if (live && kind == 1 && vq.size() > 12) dropped += vq.dropToKey();
    }

    void close() {
        stop = true;
        for (Thread t : threads) if (t != Thread.currentThread()) try { t.join(1500); } catch (InterruptedException ignored) { }
        release();
    }

    private synchronized void release() {
        try { vdec.stop(); } catch (Exception ignored) { } vdec.release();
        if (adec != null) { try { adec.stop(); } catch (Exception ignored) { } adec.release(); adec = null; }
        if (sound != null) sound.release();
    }

    // ---- movie clock ----
    synchronized long position() {
        long now = System.nanoTime(), p;
        if (sound != null && !audioDone) { p = running ? sound.heardPts(now) : lastPos; if (p == Long.MIN_VALUE) p = lastPos; }
        else p = running ? basePts + (now - baseNano) / 1000 : basePts;
        if (p > lastPos || lastPos == Long.MIN_VALUE) lastPos = p;
        return Math.max(start, lastPos);
    }
    private long lastPos = Long.MIN_VALUE; private boolean everRan;

    private synchronized void run(boolean on) {
        if (on == running) return;
        if (!on) { basePts = position(); running = false; if (sound != null) sound.pause(); }
        else { everRan = true; basePts = position(); baseNano = System.nanoTime(); running = true; if (sound != null && !audioDone) sound.play(); }
    }

    /** Total time from the laptop screen to this one. With sound, packets start arriving about 5 ms after capture; without, a frame needs about 40 ms. */
    double totalDelay() { return delayMs == 0 ? 0 : delayMs + (sound != null ? 8 : 45); }

    boolean paused() { return paused; }
    boolean buffering() { return !live && !paused && !running && !ended(); }
    boolean ended() { return !live && end && videoDone && audioDone; }
    void setPaused(boolean p) { paused = p; tick(); }
    long bufferedUs() { return vq.spanUs(); }

    /** Called about ten times a second: starts, pauses and refills. */
    synchronized void tick() {
        if (live || stop) return;
        long have = sound == null || adec == null ? vq.spanUs() : Math.min(vq.spanUs(), aq.spanUs());
        boolean full = end || have > (everRan ? 1_500_000 : 500_000) || vq.bytes > 40 << 20;
        boolean starved = !end && vq.size() == 0;
        if (sound != null && !audioDone && end && aq.size() == 0 && soundFed && sound.pendingMs(System.nanoTime()) <= 5 && running) { basePts = position(); baseNano = System.nanoTime(); audioDone = true; }
        if (paused || starved) run(false); else if (running || (full && firstShown)) run(true);
    }

    // ---- video ----
    private void feedVideo() throws Exception {
        while (!stop) {
            Pkt p = vq.take(); if (p == null && !end) continue;
            int i; while ((i = vdec.dequeueInputBuffer(20000)) < 0) if (stop) return;
            if (p == null) { vdec.queueInputBuffer(i, 0, 0, 0, MediaCodec.BUFFER_FLAG_END_OF_STREAM); return; }
            ByteBuffer b = vdec.getInputBuffer(i); b.clear(); b.put(p.d);
            if (live) { if (fed.size() > 120) fed.clear(); fed.put(p.pts, System.nanoTime()); }
            vdec.queueInputBuffer(i, 0, p.d.length, p.pts, 0);
        }
    }

    private void showVideo() throws Exception {
        MediaCodec.BufferInfo bi = new MediaCodec.BufferInfo();
        while (!stop) {
            int i = vdec.dequeueOutputBuffer(bi, 10000);
            if (i == MediaCodec.INFO_OUTPUT_FORMAT_CHANGED) {
                MediaFormat f = vdec.getOutputFormat(); int w = f.getInteger("width"), h = f.getInteger("height");
                if (f.containsKey("crop-right")) { w = f.getInteger("crop-right") - f.getInteger("crop-left") + 1; h = f.getInteger("crop-bottom") - f.getInteger("crop-top") + 1; }
                on.size(w, h); continue;
            }
            if (i < 0) continue;
            if (live) showLive(i, bi.presentationTimeUs); else if (bi.size > 0) showMovie(i, bi.presentationTimeUs); else vdec.releaseOutputBuffer(i, false);
            if ((bi.flags & MediaCodec.BUFFER_FLAG_END_OF_STREAM) != 0) { videoDone = true; return; }
        }
    }

    private void showMovie(int i, long pts) throws InterruptedException {
        if (pts < start - 10000) { vdec.releaseOutputBuffer(i, false); return; }
        if (!firstShown) { vdec.releaseOutputBuffer(i, true); firstShown = true; return; }
        while (!stop) {
            if (running) {
                long wait = pts - position();
                if (wait < -60000) { vdec.releaseOutputBuffer(i, false); dropped++; return; }
                if (wait < 25000) { vdec.releaseOutputBuffer(i, System.nanoTime() + Math.max(0, wait) * 1000); return; }
                Thread.sleep(Math.min(10, wait / 2000));
            } else Thread.sleep(8);
        }
        vdec.releaseOutputBuffer(i, false);
    }

    private long lastRender;
    private void showLive(int i, long pts) throws InterruptedException {
        long now = System.nanoTime();
        Long t = fed.remove(pts); if (t != null) decodeUs = decodeUs == 0 ? (now - t) / 1000 : (decodeUs * 15 + (now - t) / 1000) / 16;
        // Show the picture when its sound is heard, but never hold it back for more than a quarter of a second.
        long heard = sound == null ? Long.MIN_VALUE : sound.heardPts(now), wait = 0;
        if (heard != Long.MIN_VALUE) wait = pts - heard;
        wait = Math.min(wait, Math.max(0, pts + minOff + 250000 - now / 1000));
        while (wait > 12000 && !stop) { Thread.sleep(Math.min(5, wait / 2000)); long n = System.nanoTime(); wait -= (n - now) / 1000; now = n; }
        long at = Math.max(now + Math.max(0, wait) * 1000, lastRender + 1_000_000); lastRender = at;
        vdec.releaseOutputBuffer(i, at);
        double d = (at / 1000 - pts - minOff) / 1000.0;
        delayMs = delayMs == 0 ? d : delayMs * 0.97 + d * 0.03; firstShown = true;
    }

    // ---- sound ----
    private volatile boolean soundFed;

    private void feedAudio() throws Exception {
        while (!stop) {
            Pkt p = aq.take(); if (p == null && !end) continue;
            int i; while ((i = adec.dequeueInputBuffer(20000)) < 0) if (stop) return;
            if (p == null) { adec.queueInputBuffer(i, 0, 0, 0, MediaCodec.BUFFER_FLAG_END_OF_STREAM); return; }
            ByteBuffer b = adec.getInputBuffer(i); b.clear(); b.put(p.d); adec.queueInputBuffer(i, 0, p.d.length, p.pts, 0);
        }
    }

    private void put(byte[] d, int off, int len, long pts, int bytesPerSec) throws InterruptedException {
        while (len > 0 && !stop) { int n = sound.write(d, off, len, pts); off += n; len -= n; pts += n * 1000000L / bytesPerSec; if (len > 0) Thread.sleep(5); }
    }

    private void playAudio() throws Exception {
        MediaCodec.BufferInfo bi = new MediaCodec.BufferInfo(); long next = start; int bps = 48000 * 4;
        while (!stop) {
            int i = adec.dequeueOutputBuffer(bi, 10000); if (i < 0) continue;
            byte[] d = new byte[bi.size]; ByteBuffer b = adec.getOutputBuffer(i); b.position(bi.offset); b.get(d); adec.releaseOutputBuffer(i, false);
            long gap = bi.presentationTimeUs - next; int off = 0;
            // Keep one unbroken timeline: fill missing sound with silence, skip sound from before the start point.
            if (d.length > 0 && gap > 30000) { byte[] z = new byte[bps / 20]; long need = gap * bps / 1000000 / 4 * 4; while (need > 0 && !stop) { int n = (int) Math.min(need, z.length); put(z, 0, n, next, bps); next += n * 1000000L / bps; need -= n; } }
            else if (gap < -30000) off = (int) Math.min(d.length, -gap * bps / 1000000 / 4 * 4);
            put(d, off, d.length - off, next, bps); next += (d.length - off) * 1000000L / bps;
            if ((bi.flags & MediaCodec.BUFFER_FLAG_END_OF_STREAM) != 0) { soundFed = true; return; }
        }
    }

    private void liveSound() throws Exception {
        int bps = 0; long lowest = Long.MAX_VALUE, windowEnd = 0; boolean begun = false;
        while (!stop) {
            Pkt p = aq.take(); if (p == null) continue;
            if (bps == 0) { bps = liveRate * 4; byte[] z = new byte[bps / 25 / 4 * 4]; put(z, 0, z.length, p.pts - 40000, bps); }
            long now = System.nanoTime(), queued = aq.spanUs() / 1000;
            // How much sound is waiting beyond what is needed? If the least amount in 2 seconds is high, skip a piece.
            long spare = sound.written() * 1000 / liveRate - headMs();
            lowest = Math.min(lowest, spare + queued);
            if (now > windowEnd) { spareMs = lowest; int u = sound.underruns(); if (windows > 5 && u > gaps) reserve = Math.min(70, reserve + 12); gaps = u;   // a gap was heard: keep a little more in hand
                if (begun && lowest > reserve + 18 && lowest != Long.MAX_VALUE) skip = (int) Math.min(20, (lowest - reserve) / 10); lowest = Long.MAX_VALUE; windowEnd = now + (++windows < 6 ? 500_000_000L : 2_000_000_000L); begun = true; }
            if (skip > 0) { skip--; continue; }
            put(p.d, 0, p.d.length, p.pts, bps);
            if (!running) { running = true; sound.play(); }
        }
    }
    private int skip, windows, gaps, reserve = 45; private volatile long spareMs; private volatile int liveRate;
    private long headMs() { return sound.head() * 1000 / liveRate; }
    String soundInfo() { return sound == null ? "none" : "buffer " + sound.bufferMs() + " ms, reserve " + reserve + " ms, spare " + spareMs + " ms, pending " + sound.pendingMs(System.nanoTime()) + " ms, underruns " + sound.underruns(); }

    // ---- what this TV can decode ----
    static JSONObject caps() throws Exception {
        boolean hevc = false, ten = false; int max = 1920;
        for (MediaCodecInfo ci : new MediaCodecList(MediaCodecList.REGULAR_CODECS).getCodecInfos()) {
            if (ci.isEncoder() || ci.getName().startsWith("OMX.google") || ci.getName().startsWith("c2.android")) continue;
            for (String t : ci.getSupportedTypes()) {
                boolean h = t.equalsIgnoreCase("video/hevc"); if (!h && !t.equalsIgnoreCase("video/avc")) continue;
                MediaCodecInfo.CodecCapabilities c = ci.getCapabilitiesForType(t);
                if (!h) max = Math.max(max, c.getVideoCapabilities().getSupportedWidths().getUpper());
                else { hevc = true; for (MediaCodecInfo.CodecProfileLevel l : c.profileLevels) if (l.profile == MediaCodecInfo.CodecProfileLevel.HEVCProfileMain10) ten = true; }
            }
        }
        return new JSONObject().put("t", "caps").put("hevc", hevc).put("hevc10", ten).put("maxW", max);
    }
}
