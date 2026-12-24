using System.Buffers.Binary;

namespace CouchCast;

public enum Kind : byte { Info = 0, Video = 1, Audio = 2, End = 3 }

/// <summary>One picture or piece of sound. Codec setup data arrives as IsConfig.</summary>
public readonly record struct Packet(Kind Kind, bool Key, bool IsConfig, long PtsUs, byte[] Data, string Codec);

/// <summary>
/// Reads FLV from ffmpeg. FLV is used because every packet carries its size up front, so a frame can be
/// passed on the moment it is complete instead of waiting for the next one.
/// </summary>
public sealed class FlvReader(Stream s)
{
    int nalLen = 4;
    byte[] videoCfg = [];
    bool started;

    public Packet? Next()
    {
        if (!started) { var h = new byte[13]; if (!Fill(h)) return null; if (h[0] != 'F' || h[1] != 'L') throw new IOException("not FLV"); started = true; }
        var t = new byte[11];
        while (Fill(t))
        {
            int type = t[0] & 31, size = t[1] << 16 | t[2] << 8 | t[3];
            int ts = t[7] << 24 | t[4] << 16 | t[5] << 8 | t[6];
            var d = new byte[size + 4];
            if (!Fill(d)) return null;
            var p = type == 9 ? Video(d.AsSpan(0, size), ts) : type == 8 ? Audio(d.AsSpan(0, size), ts) : null;
            if (p != null) return p;
        }
        return null;
    }

    bool Fill(byte[] b) { int n = 0; while (n < b.Length) { int r = s.Read(b, n, b.Length - n); if (r <= 0) return false; n += r; } return true; }

    static int S24(ReadOnlySpan<byte> b) => (b[0] << 24 | b[1] << 16 | b[2] << 8) >> 8;

    Packet? Video(ReadOnlySpan<byte> d, int ts)
    {
        if (d.Length < 5) return null;
        string codec; int kind, cts = 0; ReadOnlySpan<byte> body; bool key;
        if ((d[0] & 0x80) != 0)   // newer FLV layout, used for HEVC
        {
            key = (d[0] >> 4 & 7) == 1; int pt = d[0] & 15;
            codec = System.Text.Encoding.ASCII.GetString(d.Slice(1, 4)) switch { "hvc1" => "hevc", "avc1" => "h264", _ => "?" };
            if (pt == 0) { kind = 0; body = d[5..]; }
            else if (pt == 1) { kind = 1; cts = S24(d[5..]); body = d[8..]; }
            else if (pt == 3) { kind = 1; body = d[5..]; }
            else return null;
        }
        else
        {
            if ((d[0] & 15) != 7) throw new IOException("unexpected video codec");
            key = d[0] >> 4 == 1; codec = "h264"; kind = d[1]; cts = S24(d[2..]); body = d[5..];
            if (kind > 1) return null;
        }
        if (kind == 0)
        {
            videoCfg = codec == "hevc" ? HevcConfig(body) : AvcConfig(body);
            return new Packet(Kind.Video, false, true, 0, videoCfg, codec);
        }
        return new Packet(Kind.Video, key, false, (ts + (long)cts) * 1000, ToAnnexB(body), codec);
    }

    static Packet? Audio(ReadOnlySpan<byte> d, int ts)
    {
        if (d.Length < 3 || d[0] >> 4 != 10) return null;
        return new Packet(Kind.Audio, true, d[1] == 0, ts * 1000L, d[2..].ToArray(), "aac");
    }

    static readonly byte[] Start = [0, 0, 0, 1];

    byte[] ToAnnexB(ReadOnlySpan<byte> d)
    {
        var o = new MemoryStream(d.Length + 32);
        while (d.Length > nalLen)
        {
            int n = 0; for (int i = 0; i < nalLen; i++) n = n << 8 | d[i];
            if (n < 0 || n > d.Length - nalLen) break;
            o.Write(Start); o.Write(d.Slice(nalLen, n)); d = d[(nalLen + n)..];
        }
        return o.ToArray();
    }

    byte[] AvcConfig(ReadOnlySpan<byte> c)
    {
        nalLen = (c[4] & 3) + 1;
        var o = new MemoryStream(); int p = 5;
        for (int pass = 0; pass < 2; pass++)
        {
            int count = c[p++] & (pass == 0 ? 31 : 255);
            while (count-- > 0) { int n = BinaryPrimitives.ReadUInt16BigEndian(c[p..]); o.Write(Start); o.Write(c.Slice(p + 2, n)); p += 2 + n; }
        }
        return o.ToArray();
    }

    byte[] HevcConfig(ReadOnlySpan<byte> c)
    {
        nalLen = (c[21] & 3) + 1;
        var o = new MemoryStream(); int p = 23;
        for (int a = c[22]; a > 0; a--)
        {
            int count = BinaryPrimitives.ReadUInt16BigEndian(c[(p + 1)..]); p += 3;
            while (count-- > 0) { int n = BinaryPrimitives.ReadUInt16BigEndian(c[p..]); o.Write(Start); o.Write(c.Slice(p + 2, n)); p += 2 + n; }
        }
        return o.ToArray();
    }
}