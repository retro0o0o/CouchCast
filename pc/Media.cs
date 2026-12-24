using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace CouchCast;

public sealed record Track(int Index, string Codec, string Label);
public sealed record Cue(long StartUs, long EndUs, string Text);

public sealed class MediaInfo
{
    public string Path = "", VideoCodec = "", PixFmt = "", Format = "";
    public int Width, Height;
    public double Duration;
    public List<Track> Audio = new(), Subs = new();
}

public static class Ff
{
    static string? dir;

    public static string Tool(string name)
    {
        dir ??= FindDir() ?? throw new LinkException("FFmpeg wasn't found. Put ffmpeg.exe and ffprobe.exe next to CouchCast.exe.");
        return Path.Combine(dir, name + ".exe");
    }

    static string? FindDir()
    {
        var dirs = new List<string> { AppContext.BaseDirectory };
        dirs.AddRange((Environment.GetEnvironmentVariable("PATH") ?? "").Split(';', StringSplitOptions.RemoveEmptyEntries));
        var winget = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), @"Microsoft\WinGet\Packages");
        try { if (Directory.Exists(winget)) foreach (var p in Directory.GetDirectories(winget, "*FFmpeg*")) dirs.AddRange(Directory.GetDirectories(p, "bin", SearchOption.AllDirectories)); } catch { }
        return dirs.FirstOrDefault(d => { try { return File.Exists(Path.Combine(d, "ffmpeg.exe")) && File.Exists(Path.Combine(d, "ffprobe.exe")); } catch { return false; } });
    }

    public static Process Start(string tool, IEnumerable<string> args)
    {
        var si = new ProcessStartInfo(Tool(tool)) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true, StandardErrorEncoding = Encoding.UTF8 };
        foreach (var a in args) si.ArgumentList.Add(a);
        return Process.Start(si)!;
    }

    public static string Run(string tool, IEnumerable<string> args, CancellationToken ct = default)
    {
        using var p = Start(tool, args);
        using var reg = ct.Register(() => Kill(p));
        p.ErrorDataReceived += (_, _) => { }; p.BeginErrorReadLine();
        using var r = new StreamReader(p.StandardOutput.BaseStream, Encoding.UTF8);
        var s = r.ReadToEnd(); p.WaitForExit(); return s;
    }

    public static void Kill(Process? p) { try { if (p is { HasExited: false }) p.Kill(); } catch { } }

    static bool? qsv;
    /// <summary>True if the Intel graphics can encode H.264 (much lighter than using the processor).</summary>
    public static bool HasQsv()
    {
        if (qsv == null)
        {
            using var p = Start("ffmpeg", ["-v", "error", "-f", "lavfi", "-i", "color=s=640x360:r=30:d=0.2,format=nv12", "-c:v", "h264_qsv", "-f", "null", "-"]);
            p.StandardError.ReadToEnd(); p.WaitForExit(); qsv = p.ExitCode == 0;
        }
        return qsv.Value;
    }

    public static MediaInfo Probe(string path)
    {
        var j = JsonNode.Parse(Run("ffprobe", ["-v", "error", "-show_streams", "-show_format", "-of", "json", path])) as JsonObject;
        if (j?["streams"] is not JsonArray streams) throw new LinkException("That file can't be opened as a video.");
        var m = new MediaInfo { Path = path, Format = (string?)j["format"]?["format_name"] ?? "" };
        double.TryParse((string?)j["format"]?["duration"], NumberStyles.Float, CultureInfo.InvariantCulture, out m.Duration);
        foreach (var s in streams)
        {
            var type = (string?)s!["codec_type"]; var codec = (string?)s["codec_name"] ?? "?";
            string lang = (string?)s["tags"]?["language"] ?? "", title = (string?)s["tags"]?["title"] ?? "";
            var label = string.Join(" - ", new[] { lang == "und" ? "" : lang, title }.Where(x => x != ""));
            if (type == "video" && m.VideoCodec == "" && (int?)s["disposition"]?["attached_pic"] != 1)
            {
                m.VideoCodec = codec; m.PixFmt = (string?)s["pix_fmt"] ?? ""; m.Width = (int?)s["width"] ?? 0; m.Height = (int?)s["height"] ?? 0;
            }
            else if (type == "audio") m.Audio.Add(new Track(m.Audio.Count, codec, label == "" ? $"Audio {m.Audio.Count + 1}" : label));
            else if (type == "subtitle") m.Subs.Add(new Track(m.Subs.Count, codec, label == "" ? $"Subtitles {m.Subs.Count + 1}" : label));
        }
        if (m.VideoCodec == "") throw new LinkException("There is no video in that file.");
        return m;
    }

    public static bool IsText(Track t) => t.Codec is "subrip" or "ass" or "ssa" or "mov_text" or "webvtt" or "text";

    public static List<Cue> LoadSubs(string path, int stream, CancellationToken ct) =>
        ParseSrt(Run("ffmpeg", ["-v", "error", "-nostdin", "-i", path, "-map", $"0:s:{stream}", "-f", "srt", "-"], ct));

    static readonly Regex Time = new(@"(\d+):(\d+):(\d+)[,.](\d+)\s*-->\s*(\d+):(\d+):(\d+)[,.](\d+)");

    public static List<Cue> ParseSrt(string s)
    {
        var cues = new List<Cue>();
        var lines = s.Replace("\r", "").Split('\n');
        for (int i = 0; i < lines.Length; i++)
        {
            var m = Time.Match(lines[i]); if (!m.Success) continue;
            long T(int g) => ((long.Parse(m.Groups[g].Value) * 60 + long.Parse(m.Groups[g + 1].Value)) * 60 + long.Parse(m.Groups[g + 2].Value)) * 1000000 + long.Parse(m.Groups[g + 3].Value.PadRight(3, '0')[..3]) * 1000;
            var text = new List<string>();
            while (++i < lines.Length && lines[i].Trim() != "") text.Add(lines[i]);
            var clean = Regex.Replace(string.Join("\n", text), @"<[^>]+>|\{\\[^}]*\}", "").Replace("\\N", "\n").Replace("\\h", " ").Trim();
            if (clean != "") cues.Add(new Cue(T(1), T(5), clean));
        }
        return cues.OrderBy(c => c.StartUs).ToList();
    }

    /// <summary>Can the TV decode this picture format directly? If so the original video is sent untouched.</summary>
    public static bool CanCopy(MediaInfo m, TvCaps c)
    {
        if (m.Format.Contains("avi") || Math.Max(m.Width, m.Height) > c.MaxWidth) return false;
        return m.VideoCodec switch
        {
            "h264" => m.PixFmt is "yuv420p" or "yuvj420p",
            "hevc" => m.PixFmt switch { "yuv420p" or "yuvj420p" => c.Hevc, "yuv420p10le" => c.Hevc10, _ => false },
            _ => false,
        };
    }

    public static List<string> MovieArgs(MediaInfo m, double start, int audio, bool copy)
    {
        // -copyts keeps the movie's own times, so the TV always knows its exact position.
        // -noaccurate_seek starts sound and picture together at the keyframe before the target; the TV skips to the exact spot.
        var a = new List<string> { "-v", "error", "-nostdin", "-noaccurate_seek", "-ss", start.ToString("0.###", CultureInfo.InvariantCulture), "-copyts", "-i", m.Path, "-map", "0:V:0" };
        if (m.Audio.Count > 0) a.AddRange(["-map", $"0:a:{audio}", "-c:a", "aac", "-b:a", "192k", "-ac", "2", "-ar", "48000", "-af", "aresample=async=1000"]);
        if (copy) a.AddRange(["-c:v", "copy"]);
        else
        {
            a.AddRange(["-vf", "scale=w='min(1920,iw)':h=-2,format=nv12", "-g", "50", "-bf", "0", "-b:v", "8M", "-maxrate", "12M", "-bufsize", "12M"]);
            a.AddRange(HasQsv() ? ["-c:v", "h264_qsv", "-preset", "veryfast"] : ["-c:v", "libx264", "-preset", "ultrafast"]);
        }
        a.AddRange(["-sn", "-dn", "-max_muxing_queue_size", "4096", "-flvflags", "no_duration_filesize", "-f", "flv", "pipe:1"]);
        return a;
    }

    /// <summary>Only for measuring: replaces the capture settings.</summary>
    public static List<string>? ScreenOverride;

    public static List<string> ScreenArgs()
    {
        if (ScreenOverride != null) return ScreenOverride;
        var a = new List<string> { "-v", "error", "-nostdin" };
        if (HasQsv()) // Going through normal memory costs a little processor time but keeps the delay steady at about 40 ms;
        // the all-in-graphics route kept queueing up to three extra frames.
        a.AddRange(["-filter_complex", "ddagrab=output_idx=0:framerate=60,hwdownload,format=bgra,format=nv12", "-c:v", "h264_qsv", "-preset", "veryfast", "-async_depth", "1"]);
        else a.AddRange(["-filter_complex", "ddagrab=output_idx=0:framerate=30,hwdownload,format=bgra,format=yuv420p", "-c:v", "libx264", "-preset", "ultrafast", "-tune", "zerolatency"]);
        a.AddRange(["-bf", "0", "-g", "60", "-b:v", "10M", "-maxrate", "14M", "-bufsize", "2M", "-flush_packets", "1", "-flvflags", "no_duration_filesize", "-f", "flv", "pipe:1"]);
        return a;
    }
}

public sealed record TvCaps(bool Hevc, bool Hevc10, int MaxWidth);