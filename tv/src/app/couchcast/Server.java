package app.couchcast;

import android.content.SharedPreferences;
import java.io.BufferedInputStream;
import java.net.DatagramPacket;
import java.net.DatagramSocket;
import java.net.InetSocketAddress;
import java.net.ServerSocket;
import java.net.Socket;
import java.nio.ByteBuffer;
import java.security.KeyFactory;
import java.security.KeyPair;
import java.security.KeyPairGenerator;
import java.security.MessageDigest;
import java.security.SecureRandom;
import java.security.interfaces.ECPublicKey;
import java.security.spec.ECGenParameterSpec;
import java.security.spec.X509EncodedKeySpec;
import java.util.concurrent.atomic.AtomicBoolean;
import java.util.concurrent.atomic.AtomicInteger;
import javax.crypto.KeyAgreement;
import org.json.JSONObject;

/** Waits for the laptop. Only laptops that were approved on the TV screen can connect. */
final class Server {
    static final int PORT = 47920, UDP = 47921;

    interface Host {
        /** Shows the code and blocks until the person answers. */
        boolean approve(String pcName, String code);
        void control(Wire w) throws Exception;
        void media(Wire w, boolean live) throws Exception;
    }

    private final SharedPreferences prefs;
    private final Host host;
    private final String id, name;
    private final AtomicInteger open = new AtomicInteger();
    private final AtomicBoolean pairing = new AtomicBoolean();
    private volatile boolean stop;
    private ServerSocket tcp;
    private DatagramSocket udp;

    Server(SharedPreferences p, String name, Host host) {
        prefs = p; this.host = host; this.name = name;
        String i = p.getString("id", null);
        if (i == null) { byte[] r = new byte[8]; new SecureRandom().nextBytes(r); i = new java.math.BigInteger(1, r).toString(16); p.edit().putString("id", i).apply(); }
        id = i;
    }

    void start() {
        new Thread(this::accept, "accept").start();
        new Thread(this::answer, "discovery").start();
    }

    void stop() {
        stop = true;
        try { if (tcp != null) tcp.close(); } catch (Exception ignored) { }
        if (udp != null) udp.close();
    }

    private void answer() {
        while (!stop) {
            try (DatagramSocket u = new DatagramSocket(null)) {
                udp = u; u.setReuseAddress(true); u.bind(new InetSocketAddress(UDP));
                byte[] b = new byte[64], hi = Wire.b("CCQ1!");
                while (!stop) {
                    DatagramPacket p = new DatagramPacket(b, b.length); u.receive(p);
                    if (new String(b, 0, p.getLength(), "UTF-8").equals("CCQ1?")) u.send(new DatagramPacket(hi, hi.length, p.getSocketAddress()));
                }
            } catch (Exception e) { pause(); }
        }
    }

    private void pause() { if (!stop) try { Thread.sleep(1000); } catch (InterruptedException ignored) { } }

    private void accept() {
        while (!stop) {
            try (ServerSocket s = new ServerSocket()) {
                tcp = s; s.setReuseAddress(true); s.setReceiveBufferSize(512 * 1024); s.bind(new InetSocketAddress(PORT));
                while (!stop) {
                    Socket c = s.accept();
                    if (open.get() > 16) { c.close(); continue; }
                    open.incrementAndGet();
                    new Thread(() -> { try { serve(c); } catch (Exception e) { android.util.Log.i("CouchCast", "connection ended: " + e); } finally { open.decrementAndGet(); try { c.close(); } catch (Exception ignored) { } } }, "client").start();
                }
            } catch (Exception e) { pause(); }
        }
    }

    private static JSONObject msg(String t) throws Exception { return new JSONObject().put("t", t); }

    private void serve(Socket s) throws Exception {
        s.setTcpNoDelay(true); s.setSoTimeout(8000);
        BufferedInputStream in = new BufferedInputStream(s.getInputStream(), 64 * 1024);
        byte[] nT = new byte[16]; new SecureRandom().nextBytes(nT);
        Wire.writeLine(s, new JSONObject().put("app", "CouchCast").put("id", id).put("name", name).put("n", Wire.e64(nT)));
        JSONObject m = Wire.readLine(in);
        String pc = m.getString("pc");
        if (m.getString("t").equals("pair")) { pair(s, in, nT, m, pc); return; }
        if (!m.getString("t").equals("auth")) return;
        String ch = m.getString("ch"), k = prefs.getString("pc_" + pc, null);
        byte[] nP = Wire.d64(m.getString("n")), secret = k == null ? new byte[32] : Wire.d64(k);
        boolean ok = MessageDigest.isEqual(Wire.hmac(secret, Wire.b("CC-auth|" + ch + "|"), nT, nP), Wire.d64(m.getString("mac")));
        if (k == null || !ok) { Wire.writeLine(s, msg("no")); return; }
        Wire.writeLine(s, msg("ok").put("mac", Wire.e64(Wire.hmac(secret, Wire.b("CC-ok|"), nP, nT))));
        s.setSoTimeout(0);
        Wire w = new Wire(s, in, Wire.hmac(secret, Wire.b("CC-t2p|"), nT, nP), Wire.hmac(secret, Wire.b("CC-p2t|"), nT, nP));
        if (ch.equals("ctl")) host.control(w); else host.media(w, ch.equals("live"));
    }

    private void pair(Socket s, BufferedInputStream in, byte[] nT, JSONObject m, String pc) throws Exception {
        if (!pairing.compareAndSet(false, true)) { Wire.writeLine(s, msg("no").put("msg", "The TV is already pairing with a laptop.")); return; }
        try {
            KeyPairGenerator g = KeyPairGenerator.getInstance("EC"); g.initialize(new ECGenParameterSpec("secp256r1"));
            KeyPair kp = g.generateKeyPair(); byte[] pB = kp.getPublic().getEncoded();
            Wire.writeLine(s, msg("pub").put("pub", Wire.e64(pB)));
            JSONObject r = Wire.readLine(in);
            byte[] pA = Wire.d64(r.getString("pub")), nA = Wire.d64(r.getString("n"));
            if (!MessageDigest.isEqual(Wire.sha(pA, nA), Wire.d64(m.getString("commit")))) return;
            ECPublicKey other = (ECPublicKey) KeyFactory.getInstance("EC").generatePublic(new X509EncodedKeySpec(pA));
            KeyAgreement ka = KeyAgreement.getInstance("ECDH"); ka.init(kp.getPrivate()); ka.doPhase(other, true);
            byte[] z = ka.generateSecret();
            long c = (ByteBuffer.wrap(Wire.sha(Wire.b("CC-sas"), pA, pB, nA, nT)).getInt() & 0xffffffffL) % 1000000;
            String code = String.format(java.util.Locale.ROOT, "%03d %03d", c / 1000, c % 1000);
            String who = m.optString("name", "A laptop"); if (who.length() > 40) who = who.substring(0, 40);
            if (host.approve(who, code)) {
                prefs.edit().putString("pc_" + pc, Wire.e64(Wire.sha(Wire.b("CC-key"), z, pA, pB))).commit();
                Wire.writeLine(s, msg("paired"));
            } else Wire.writeLine(s, msg("no"));
        } finally { pairing.set(false); }
    }
}
