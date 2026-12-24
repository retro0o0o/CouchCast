using System.Buffers.Binary;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;

namespace CouchCast;

public sealed class LinkException(string msg, string code = "") : Exception(msg) { public string Code { get; } = code; }

public sealed record Found(string Id, string Name, string Ip);

/// <summary>An encrypted, ordered connection to the TV (AES-GCM, a separate key for each direction).</summary>
public sealed class Channel : IDisposable
{
    readonly Socket sock;
    readonly NetworkStream net;
    readonly AesGcm tx, rx;
    ulong txN, rxN;
    byte[] buf = new byte[64 * 1024];
    readonly object txGate = new();

    public Channel(Socket s, NetworkStream n, byte[] txKey, byte[] rxKey) { sock = s; net = n; tx = new AesGcm(txKey, 16); rx = new AesGcm(rxKey, 16); }

    public void Send(ReadOnlySpan<byte> head, ReadOnlySpan<byte> body)
    {
        lock (txGate)
        {
            int n = head.Length + body.Length;
            if (buf.Length < n * 2 + 32) buf = new byte[n * 2 + 32];
            var plain = buf.AsSpan(0, n);
            head.CopyTo(plain); body.CopyTo(plain[head.Length..]);
            var frame = buf.AsSpan(n, n + 20);
            BinaryPrimitives.WriteInt32BigEndian(frame, n + 16);
            Span<byte> iv = stackalloc byte[12]; iv.Clear();
            BinaryPrimitives.WriteUInt64BigEndian(iv[4..], txN++);
            tx.Encrypt(iv, plain, frame.Slice(4, n), frame.Slice(4 + n, 16));
            net.Write(frame);
        }
    }

    public void Send(JsonObject o) => Send(Encoding.UTF8.GetBytes(o.ToJsonString()), default);

    public byte[] Receive()
    {
        Span<byte> h = stackalloc byte[4];
        net.ReadExactly(h);
        int n = BinaryPrimitives.ReadInt32BigEndian(h);
        if (n < 16 || n > 32 << 20) throw new IOException("bad frame");
        var c = new byte[n]; net.ReadExactly(c);
        var p = new byte[n - 16];
        Span<byte> iv = stackalloc byte[12]; iv.Clear();
        BinaryPrimitives.WriteUInt64BigEndian(iv[4..], rxN++);
        rx.Decrypt(iv, c.AsSpan(0, n - 16), c.AsSpan(n - 16), p);
        return p;
    }

    public JsonObject ReceiveJson() => (JsonObject)JsonNode.Parse(Receive())!;
    public void Dispose() { try { sock.Close(); } catch { } }
}

public static class Link
{
    public const int Port = 47920, UdpPort = 47921;

    public static byte[] Cat(params byte[][] a) => a.SelectMany(x => x).ToArray();
    public static byte[] B(string s) => Encoding.UTF8.GetBytes(s);
    static byte[] B64(JsonNode? n) => Convert.FromBase64String((string?)n ?? "");

    static JsonObject ReadLine(NetworkStream s)
    {
        var b = new List<byte>();
        while (true)
        {
            int c = s.ReadByte();
            if (c < 0) throw new IOException("The TV closed the connection.");
            if (c == '\n') break;
            if (b.Count > 16384) throw new IOException("line too long");
            b.Add((byte)c);
        }
        return (JsonObject)JsonNode.Parse(b.ToArray())!;
    }

    static void WriteLine(NetworkStream s, JsonObject o) => s.Write(B(o.ToJsonString() + "\n"));

    static (Socket, NetworkStream, JsonObject) Dial(string ip, int timeoutMs)
    {
        var s = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };
        try
        {
            var ar = s.BeginConnect(IPAddress.Parse(ip), Port, null, null);
            if (!ar.AsyncWaitHandle.WaitOne(timeoutMs)) throw new LinkException("The TV isn't answering. Open CouchCast on the TV.");
            s.EndConnect(ar);
            var n = new NetworkStream(s) { ReadTimeout = 8000 };
            var hello = ReadLine(n);
            if ((string?)hello["app"] != "CouchCast") throw new LinkException("That device isn't running CouchCast.");
            return (s, n, hello);
        }
        catch (SocketException) { s.Close(); throw new LinkException("The TV isn't answering. Open CouchCast on the TV."); }
        catch { s.Close(); throw; }
    }

    /// <summary>Pairs using a key exchange. Both screens show the same 6 digits; the person confirms on the TV.</summary>
    public static Tv Pair(string ip, string pcId, string pcName, Action<string> showCode, CancellationToken ct)
    {
        var (s, n, hello) = Dial(ip, 4000);
        using var reg = ct.Register(() => s.Close());
        try
        {
            using var ec = ECDiffieHellman.Create(ECCurve.NamedCurves.nistP256);
            var pubA = ec.ExportSubjectPublicKeyInfo();
            var nA = RandomNumberGenerator.GetBytes(16);
            var nTv = B64(hello["n"]);
            WriteLine(n, new JsonObject { ["t"] = "pair", ["pc"] = pcId, ["name"] = pcName, ["commit"] = Convert.ToBase64String(SHA256.HashData(Cat(pubA, nA))) });
            var r = ReadLine(n);
            if ((string?)r["t"] != "pub") throw new LinkException((string?)r["msg"] ?? "The TV refused to pair.");
            var pubB = B64(r["pub"]);
            WriteLine(n, new JsonObject { ["t"] = "reveal", ["pub"] = Convert.ToBase64String(pubA), ["n"] = Convert.ToBase64String(nA) });
            using var other = ECDiffieHellman.Create();
            other.ImportSubjectPublicKeyInfo(pubB, out _);
            var z = ec.DeriveRawSecretAgreement(other.PublicKey);
            uint code = BinaryPrimitives.ReadUInt32BigEndian(SHA256.HashData(Cat(B("CC-sas"), pubA, pubB, nA, nTv))) % 1000000;
            showCode(code.ToString("000 000"));
            n.ReadTimeout = 120000;
            r = ReadLine(n);
            if ((string?)r["t"] != "paired") throw new LinkException("Pairing was declined on the TV.");
            var tv = new Tv { Id = (string)hello["id"]!, Name = (string?)hello["name"] ?? "TV", Ip = ip };
            tv.SetSecret(SHA256.HashData(Cat(B("CC-key"), z, pubA, pubB)));
            return tv;
        }
        finally { s.Close(); }
    }

    public static Channel Open(Tv tv, string pcId, string kind, int timeoutMs = 4000)
    {
        var (s, n, hello) = Dial(tv.Ip, timeoutMs);
        try
        {
            if ((string?)hello["id"] != tv.Id) throw new LinkException("A different TV answered at that address.", "other");
            var secret = tv.GetSecret();
            var nTv = B64(hello["n"]); var nPc = RandomNumberGenerator.GetBytes(16);
            WriteLine(n, new JsonObject
            {
                ["t"] = "auth", ["pc"] = pcId, ["ch"] = kind, ["n"] = Convert.ToBase64String(nPc),
                ["mac"] = Convert.ToBase64String(HMACSHA256.HashData(secret, Cat(B("CC-auth|" + kind + "|"), nTv, nPc))),
            });
            var r = ReadLine(n);
            if ((string?)r["t"] != "ok") throw new LinkException("This TV needs to be paired again.", "unpaired");
            if (!CryptographicOperations.FixedTimeEquals(B64(r["mac"]), HMACSHA256.HashData(secret, Cat(B("CC-ok|"), nPc, nTv)))) throw new LinkException("The TV couldn't prove its identity.");
            n.ReadTimeout = Timeout.Infinite;
            // Small send buffer for live video: data waiting inside Windows is delay we can't take back.
            s.SendBufferSize = kind == "live" ? 64 * 1024 : 512 * 1024;
            return new Channel(s, n, HMACSHA256.HashData(secret, Cat(B("CC-p2t|"), nTv, nPc)), HMACSHA256.HashData(secret, Cat(B("CC-t2p|"), nTv, nPc)));
        }
        catch { s.Close(); throw; }
    }

    /// <summary>Finds TVs: asks for CouchCast directly, and also checks every Google Cast device that answers.</summary>
    public static async Task<List<Found>> Discover(IEnumerable<string> knownIps, int ms)
    {
        var hosts = new HashSet<string>(knownIps);
        var socks = new List<UdpClient>();
        foreach (var nic in NetworkInterface.GetAllNetworkInterfaces())
        {
            if (nic.OperationalStatus != OperationalStatus.Up || nic.NetworkInterfaceType == NetworkInterfaceType.Loopback) continue;
            if (nic.GetIPProperties().GatewayAddresses.Count == 0) continue;
            foreach (var a in nic.GetIPProperties().UnicastAddresses.Where(a => a.Address.AddressFamily == AddressFamily.InterNetwork))
            {
                try
                {
                    var u = new UdpClient(new IPEndPoint(a.Address, 0)) { EnableBroadcast = true };
                    socks.Add(u);
                    _ = Task.Run(async () => { try { while (true) { var r = await u.ReceiveAsync(); lock (hosts) hosts.Add(r.RemoteEndPoint.Address.ToString()); } } catch { } });
                }
                catch (SocketException) { }
            }
        }
        var ask = B("CCQ1?");
        var mdns = Cat([0, 0, 0, 0, 0, 1, 0, 0, 0, 0, 0, 0, 11], B("_googlecast"), [4], B("_tcp"), [5], B("local"), [0, 0, 12, 128, 1]);
        for (int i = 0; i < 3; i++)
        {
            foreach (var u in socks)
            {
                try { u.Send(ask, new IPEndPoint(IPAddress.Broadcast, UdpPort)); } catch { }
                try { u.Send(mdns, new IPEndPoint(IPAddress.Parse("224.0.0.251"), 5353)); } catch { }
            }
            await Task.Delay(ms / 3);
        }
        foreach (var u in socks) u.Dispose();
        string[] list; lock (hosts) list = hosts.ToArray();
        var hits = await Task.WhenAll(list.Select(ip => Task.Run(() =>
        {
            try { var (s, _, h) = Dial(ip, 2500); s.Close(); return new Found((string)h["id"]!, (string?)h["name"] ?? "TV", ip); } catch { return null; }
        })));
        return hits.Where(h => h != null).Select(h => h!).DistinctBy(h => h.Id).ToList();
    }
}