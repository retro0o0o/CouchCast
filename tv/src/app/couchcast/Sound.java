package app.couchcast;

import android.media.AudioAttributes;
import android.media.AudioFormat;
import android.media.AudioTimestamp;
import android.media.AudioTrack;
import java.util.ArrayDeque;

/** Plays 16-bit sound and knows which moment of the stream is being heard right now. */
final class Sound {
    private final int rate, frameBytes, bufFrames;
    private final AudioTrack track;
    private final AudioTimestamp ts = new AudioTimestamp();
    private final ArrayDeque<long[]> anchors = new ArrayDeque<>();   // {frame, pts}
    private long written, lastPoll, refFrame = -1, refNano;
    private volatile boolean playing;

    Sound(int rate, int channels, boolean live) {
        this.rate = rate; frameBytes = channels * 2;
        int mask = channels == 1 ? AudioFormat.CHANNEL_OUT_MONO : AudioFormat.CHANNEL_OUT_STEREO;
        int min = AudioTrack.getMinBufferSize(rate, mask, AudioFormat.ENCODING_PCM_16BIT);
        AudioTrack.Builder b = new AudioTrack.Builder()
            .setAudioAttributes(new AudioAttributes.Builder().setUsage(AudioAttributes.USAGE_MEDIA).setContentType(AudioAttributes.CONTENT_TYPE_MOVIE).build())
            .setAudioFormat(new AudioFormat.Builder().setSampleRate(rate).setChannelMask(mask).setEncoding(AudioFormat.ENCODING_PCM_16BIT).build())
            .setTransferMode(AudioTrack.MODE_STREAM)
            .setBufferSizeInBytes(live ? Math.max(min, rate / 5 * frameBytes) : Math.max(min, rate / 2 * frameBytes));
        if (live) b.setPerformanceMode(AudioTrack.PERFORMANCE_MODE_LOW_LATENCY);
        track = b.build(); bufFrames = track.getBufferSizeInFrames();
    }

    int bufferMs() { return bufFrames * 1000 / rate; }
    synchronized long written() { return written; }

    void play() { track.play(); playing = true; synchronized (this) { refFrame = -1; } }
    void pause() { playing = false; track.pause(); synchronized (this) { refFrame = -1; } }

    /** Writes what fits right now, returns bytes taken. */
    int write(byte[] d, int off, int len, long pts) {
        synchronized (this) {
            long[] last = anchors.peekLast();
            if (last == null || Math.abs(last[1] + (written - last[0]) * 1000000 / rate - pts) > 1500) { anchors.add(new long[] {written, pts}); if (anchors.size() > 400) anchors.poll(); }
        }
        int n = track.write(d, off, len, AudioTrack.WRITE_NON_BLOCKING);
        if (n < 0) throw new IllegalStateException("sound output failed " + n);
        synchronized (this) { written += n / frameBytes; }
        return n;
    }

    /** Frame being heard at the given time, or -1 when nothing plays yet. */
    private long heardFrame(long nano) {
        if (!playing) return -1;
        if (refFrame < 0 || nano - lastPoll > 200_000_000L) {
            lastPoll = nano;
            if (track.getTimestamp(ts) && ts.framePosition > 0 && Math.abs(nano - ts.nanoTime) < 2_000_000_000L) { refFrame = ts.framePosition; refNano = ts.nanoTime; }
            else {
                long head = track.getPlaybackHeadPosition() & 0xffffffffL;
                if (head == 0) return -1;
                refFrame = Math.max(0, head - rate / 20); refNano = nano;   // no exact time from this TV: assume 50 ms
            }
        }
        return Math.min(written, refFrame + (nano - refNano) * rate / 1_000_000_000L);
    }

    /** Stream time (microseconds) being heard now, or Long.MIN_VALUE. */
    synchronized long heardPts(long nano) {
        long f = heardFrame(nano);
        if (f < 0 || anchors.isEmpty()) return Long.MIN_VALUE;
        while (anchors.size() > 1) { long[] a = anchors.poll(); if (anchors.peek()[0] > f) { anchors.addFirst(a); break; } }
        long[] a = anchors.peek();
        return a[1] + (f - a[0]) * 1000000 / rate;
    }

    /** Sound written but not heard yet, in milliseconds. */
    synchronized long pendingMs(long nano) { long f = heardFrame(nano); return f < 0 ? -1 : (written - f) * 1000 / rate; }
    long head() { return track.getPlaybackHeadPosition() & 0xffffffffL; }
    int underruns() { return track.getUnderrunCount(); }
    void release() { playing = false; try { track.pause(); track.flush(); } catch (Exception ignored) { } track.release(); }
}
