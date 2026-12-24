package app.couchcast;

import java.io.DataInputStream;
import java.io.IOException;
import java.io.InputStream;
import java.io.OutputStream;
import java.net.Socket;
import java.nio.ByteBuffer;
import java.nio.charset.StandardCharsets;
import java.security.MessageDigest;
import java.util.Base64;
import javax.crypto.Cipher;
import javax.crypto.Mac;
import javax.crypto.spec.GCMParameterSpec;
import javax.crypto.spec.SecretKeySpec;
import org.json.JSONException;
import org.json.JSONObject;

/** An encrypted, ordered connection to the laptop, matching Channel in the laptop app. */
final class Wire {
    final Socket sock;
    private final DataInputStream in;
    private final OutputStream out;
    private final SecretKeySpec txKey, rxKey;
    private final Cipher tx, rx;
    private long txN, rxN;
    private byte[] cbuf = new byte[1 << 16];

    Wire(Socket s, InputStream in, byte[] txKey, byte[] rxKey) throws Exception {
        sock = s; this.in = new DataInputStream(in); out = s.getOutputStream();
        this.txKey = new SecretKeySpec(txKey, "AES"); this.rxKey = new SecretKeySpec(rxKey, "AES");
        tx = Cipher.getInstance("AES/GCM/NoPadding"); rx = Cipher.getInstance("AES/GCM/NoPadding");
    }

    private static GCMParameterSpec iv(long n) { return new GCMParameterSpec(128, ByteBuffer.allocate(12).putInt(0).putLong(n).array()); }

    byte[] receive() throws IOException {
        int n = in.readInt();
        if (n < 16 || n > 32 << 20) throw new IOException("bad frame");
        if (cbuf.length < n) cbuf = new byte[n + n / 2];
        in.readFully(cbuf, 0, n);
        try { rx.init(Cipher.DECRYPT_MODE, rxKey, iv(rxN++)); return rx.doFinal(cbuf, 0, n); }
        catch (java.security.GeneralSecurityException e) { throw new IOException(e); }
    }

    synchronized void send(JSONObject o) throws IOException {
        try {
            tx.init(Cipher.ENCRYPT_MODE, txKey, iv(txN++));
            byte[] c = tx.doFinal(o.toString().getBytes(StandardCharsets.UTF_8));
            out.write(ByteBuffer.allocate(4 + c.length).putInt(c.length).put(c).array());
        } catch (java.security.GeneralSecurityException e) { throw new IOException(e); }
    }

    void close() { try { sock.close(); } catch (IOException ignored) { } }

    // ---- helpers for the plain-text start of a connection ----
    static JSONObject readLine(InputStream in) throws IOException, JSONException {
        java.io.ByteArrayOutputStream b = new java.io.ByteArrayOutputStream();
        for (int c; (c = in.read()) != '\n'; ) {
            if (c < 0 || b.size() > 16384) throw new IOException("closed");
            b.write(c);
        }
        return new JSONObject(new String(b.toByteArray(), StandardCharsets.UTF_8));
    }

    static void writeLine(Socket s, JSONObject o) throws IOException { s.getOutputStream().write((o + "\n").getBytes(StandardCharsets.UTF_8)); }

    static byte[] cat(byte[]... a) {
        int n = 0; for (byte[] x : a) n += x.length;
        ByteBuffer b = ByteBuffer.allocate(n); for (byte[] x : a) b.put(x); return b.array();
    }
    static byte[] b(String s) { return s.getBytes(StandardCharsets.UTF_8); }
    static String e64(byte[] x) { return Base64.getEncoder().encodeToString(x); }
    static byte[] d64(String s) { return Base64.getDecoder().decode(s); }
    static byte[] sha(byte[]... a) throws Exception { return MessageDigest.getInstance("SHA-256").digest(cat(a)); }
    static byte[] hmac(byte[] key, byte[]... a) throws Exception { Mac m = Mac.getInstance("HmacSHA256"); m.init(new SecretKeySpec(key, "HmacSHA256")); return m.doFinal(cat(a)); }
}
