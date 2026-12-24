// A pretend TV: speaks the same protocol as the Android app and checks everything it receives.
using System.Buffers.Binary; using System.Net; using System.Net.Sockets; using System.Security.Cryptography; using System.Text; using System.Text.Json.Nodes; using System.Diagnostics;
using CouchCast;

sealed class FakeTv
{
    public byte[]? Secret; public string Code = ""; public Channel? Ctl; public Socket? CtlSock;
    public List<Session> Sessions = new(); public List<JsonObject> Control = new();
    public sealed class Session { public JsonObject? Info; public List<(Kind k, bool key, long pts, int len, long at, byte[] d)> P = new(); public bool End; public byte[] Annex() { var m = new MemoryStream(); m.Write(Convert.FromBase64String((string)Info!["csd"]!)); foreach (var p in P.ToArray()) if (p.k == Kind.Video) m.Write(p.d); return m.ToArray(); } }
    static readonly Stopwatch sw = Stopwatch.StartNew(); public static long Now => (long)(Stopwatch.GetTimestamp() * (1e6 / Stopwatch.Frequency));
    public void Start() { var l = new TcpListener(IPAddress.Loopback, Link.Port); l.Start(); new Thread(() => { while (true) { var s = l.AcceptSocket(); new Thread(() => { try { Serve(s); } catch (Exception e) when (e is IOException or ObjectDisposedException or SocketException) { } catch (Exception e) { Console.WriteLine("fake tv: " + e); } }) { IsBackground = true }.Start(); } }) { IsBackground = true }.Start(); }
    static JsonObject RL(NetworkStream n) { var b = new List<byte>(); int c; while ((c = n.ReadByte()) != '\n') { if (c < 0) throw new IOException(); b.Add((byte)c); } return (JsonObject)JsonNode.Parse(b.ToArray())!; }
    static void WL(NetworkStream n, JsonObject o) => n.Write(Link.B(o.ToJsonString() + "\n"));
    void Serve(Socket s)
    {
        s.NoDelay = true; var n = new NetworkStream(s); var nT = RandomNumberGenerator.GetBytes(16); string S(byte[] b) => Convert.ToBase64String(b);
        WL(n, new() { ["app"] = "CouchCast", ["id"] = "fake", ["name"] = "Fake TV", ["n"] = S(nT) });
        var m = RL(n);
        if ((string)m["t"]! == "pair")
        {
            using var ec = ECDiffieHellman.Create(ECCurve.NamedCurves.nistP256); var pB = ec.ExportSubjectPublicKeyInfo(); WL(n, new() { ["t"] = "pub", ["pub"] = S(pB) });
            var r = RL(n); var pA = Convert.FromBase64String((string)r["pub"]!); var nA = Convert.FromBase64String((string)r["n"]!);
            if (S(SHA256.HashData(Link.Cat(pA, nA))) != (string)m["commit"]!) throw new Exception("commit mismatch");
            using var o = ECDiffieHellman.Create(); o.ImportSubjectPublicKeyInfo(pA, out _);
            Code = (BinaryPrimitives.ReadUInt32BigEndian(SHA256.HashData(Link.Cat(Link.B("CC-sas"), pA, pB, nA, nT))) % 1000000).ToString("000 000");
            Secret = SHA256.HashData(Link.Cat(Link.B("CC-key"), ec.DeriveRawSecretAgreement(o.PublicKey), pA, pB)); WL(n, new() { ["t"] = "paired" }); return;
        }
        var nP = Convert.FromBase64String((string)m["n"]!); var ch = (string)m["ch"]!;
        if (Secret == null || S(HMACSHA256.HashData(Secret, Link.Cat(Link.B("CC-auth|" + ch + "|"), nT, nP))) != (string)m["mac"]!) { WL(n, new() { ["t"] = "no" }); s.Close(); return; }
        WL(n, new() { ["t"] = "ok", ["mac"] = S(HMACSHA256.HashData(Secret, Link.Cat(Link.B("CC-ok|"), nP, nT))) });
        var c = new Channel(s, n, HMACSHA256.HashData(Secret, Link.Cat(Link.B("CC-t2p|"), nT, nP)), HMACSHA256.HashData(Secret, Link.Cat(Link.B("CC-p2t|"), nT, nP)));
        if (ch == "ctl") { Ctl = c; CtlSock = s; c.Send(new() { ["t"] = "caps", ["hevc"] = true, ["hevc10"] = true, ["maxW"] = 3840, ["vol"] = 5, ["volMax"] = 20 }); while (true) { var j = c.ReceiveJson(); lock (Control) Control.Add(j); } }
        var ses = new Session(); lock (Sessions) Sessions.Add(ses);
        while (true)
        {
            var b = c.Receive(); var k = (Kind)b[0];
            if (k == Kind.Info) ses.Info = (JsonObject)JsonNode.Parse(b.AsSpan(12))!;
            else if (k == Kind.End) ses.End = true;
            else lock (ses.P) ses.P.Add((k, b[1] == 1, BinaryPrimitives.ReadInt64BigEndian(b.AsSpan(4)), b.Length - 12, Now, b[12..]));
        }
    }
}
