using System;
using System.Globalization;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;

internal sealed class VideoSettings
{
    internal const int QualityCount = 4;
    internal static readonly int[] FrameRates = { 30, 60, 90, 120 };
    private const string FileName = "video.txt";

    private sealed class Quality
    {
        internal readonly string Name;
        internal readonly int LongEdge, Mbps;

        internal Quality(string name, int longEdge, int mbps)
        {
            Name = name;
            LongEdge = longEdge;
            Mbps = mbps;
        }
    }

    // These indices are persisted. A zero long edge leaves the native size uncapped.
    private static readonly Quality[] Qualities = new Quality[QualityCount] {
        new Quality("流畅", 1280, 4),
        new Quality("均衡", 1920, 8),
        new Quality("高清", 2560, 16),
        new Quality("原分辨率", 0, 24)
    };

    internal int QualityIndex { get; private set; }
    internal int Fps { get; private set; }
    // At high refresh rates, pace decoded frames by their timestamps instead
    // of holding arbitrary TCP reads when frames arrive together.
    internal int BufferMs { get { return Fps >= 90 ? 16 : 0; } }
    internal int MoveIntervalMs { get { return Math.Min(7, 500 / Fps); } }
    internal string QualityName { get { return Qualities[QualityIndex].Name; } }
    internal string Summary { get { return QualityName + " · " + Fps.ToString(CultureInfo.InvariantCulture) + " FPS"; } }
    internal string Details { get; private set; }
    internal string Arguments { get; private set; }
    internal static VideoSettings Default { get { return new VideoSettings(1, 60); } }

    internal VideoSettings(int qualityIndex, int fps)
    {
        if (qualityIndex < 0 || qualityIndex >= QualityCount)
            throw new ArgumentOutOfRangeException("qualityIndex");
        if (Array.IndexOf(FrameRates, fps) < 0)
            throw new ArgumentOutOfRangeException("fps");

        QualityIndex = qualityIndex;
        Fps = fps;
        var preset = Qualities[qualityIndex];
        string edge = preset.LongEdge.ToString(CultureInfo.InvariantCulture);
        string rate = preset.Mbps.ToString(CultureInfo.InvariantCulture);
        Details = (preset.LongEdge == 0 ? "长边不限" : "长边上限 " + edge + " 像素") + " · " + rate + " Mbps";
        Arguments = (preset.LongEdge == 0 ? "" : "--max-size=" + edge + " ") +
                    "--video-bit-rate=" + rate + "M --max-fps=" + fps.ToString(CultureInfo.InvariantCulture);
    }

    internal static VideoSettings Load(string root)
    {
        try
        {
            GameProfiles.CheckPath(root);
            string path = Path.Combine(root, FileName);
            if (!File.Exists(path)) return Default;
            GameProfiles.CheckPath(path);
            using (var input = File.OpenRead(path))
            {
                if (input.Length > 64) return Default;
                using (var reader = new StreamReader(input, Encoding.ASCII, false))
                {
                    var match = Regex.Match(reader.ReadToEnd(), @"\Aquality=([0-9])\r?\nfps=([1-9][0-9]{1,2})(?:\r?\n)?\z");
                    if (!match.Success) return Default;
                    return new VideoSettings(Int32.Parse(match.Groups[1].Value, CultureInfo.InvariantCulture),
                                             Int32.Parse(match.Groups[2].Value, CultureInfo.InvariantCulture));
                }
            }
        }
        catch (ArgumentException) { }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
        catch (System.Security.SecurityException) { }
        return Default;
    }

    internal void Save(string root)
    {
        string data = String.Format(CultureInfo.InvariantCulture, "quality={0}\r\nfps={1}\r\n", QualityIndex, Fps);
        try
        {
            GameProfiles.CheckPath(root);
            Directory.CreateDirectory(root);
            string path = Path.Combine(root, FileName);
            if (Directory.Exists(path)) throw new IOException("画面设置路径是文件夹。");
            GameProfiles.Publish(path, Encoding.ASCII.GetBytes(data));
        }
        catch (IOException ex) { throw new InvalidOperationException("无法保存画面设置，请检查数据目录和磁盘空间。", ex); }
        catch (UnauthorizedAccessException ex) { throw new InvalidOperationException("没有权限保存画面设置。", ex); }
        catch (System.Security.SecurityException ex) { throw new InvalidOperationException("没有权限保存画面设置。", ex); }
    }
}
