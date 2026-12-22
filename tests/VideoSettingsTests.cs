using System;
using System.Globalization;
using System.IO;

internal static class VideoSettingsTests
{
    private static void Check(bool ok, string message)
    {
        if (!ok) throw new InvalidOperationException("Video settings: " + message);
    }

    private static bool IsDefault(VideoSettings settings)
    {
        return settings.QualityIndex == 1 && settings.Fps == 60 &&
               settings.Summary == "均衡 · 60 FPS" &&
               settings.Arguments == "--max-size=1920 --video-bit-rate=8M --max-fps=60";
    }

    private static void Reject(int quality, int fps)
    {
        try { new VideoSettings(quality, fps); }
        catch (ArgumentOutOfRangeException) { return; }
        throw new InvalidOperationException("Accepted invalid quality or frame rate");
    }

    internal static void Run()
    {
        string root = Path.Combine(Program.Root, "video-settings");
        string path = Path.Combine(root, "video.txt");
        Check(IsDefault(VideoSettings.Default) && IsDefault(VideoSettings.Load(root)) && !File.Exists(path),
            "missing preferences use original defaults without writing");

        string[] names = { "流畅", "均衡", "高清", "原分辨率" };
        string[] sizes = { "1280", "1920", "2560", null };
        string[] rates = { "4", "8", "16", "24" };
        int[] caps = { 30, 60, 90, 120 };
        Check(VideoSettings.QualityCount == names.Length && VideoSettings.FrameRates.Length == caps.Length,
            "available choices");
        for (int i = 0; i < names.Length; ++i)
        {
            for (int j = 0; j < caps.Length; ++j)
            {
                Check(VideoSettings.FrameRates[j] == caps[j], "frame rate order");
                var choice = new VideoSettings(i, caps[j]);
                string fps = caps[j].ToString(CultureInfo.InvariantCulture);
                string args = (sizes[i] == null ? "" : "--max-size=" + sizes[i] + " ") +
                              "--video-bit-rate=" + rates[i] + "M --max-fps=" + fps;
                Check(choice.QualityName == names[i] && choice.Summary == names[i] + " · " + fps + " FPS",
                    "quality and frame rate labels");
                Check(choice.Details.Contains(sizes[i] ?? "不限") && choice.Details.Contains(rates[i] + " Mbps"),
                    "size and bit rate labels");
                Check(choice.Arguments == args, "scrcpy options for " + choice.Summary);
                choice.Save(root);
                var loaded = VideoSettings.Load(root);
                Check(loaded.QualityIndex == i && loaded.Fps == caps[j] && loaded.Arguments == args,
                    "saved and reopened " + choice.Summary);
            }
        }
        Check(File.ReadAllText(path) == "quality=3\r\nfps=120\r\n" && Directory.GetFiles(root).Length == 1,
            "only the two selections persist");
        Console.WriteLine("PASS all 16 video settings, scrcpy arguments and portable preferences");

        Reject(-1, 60);
        Reject(4, 60);
        Reject(2, 0);
        Reject(3, 61);
        Reject(0, 144);
        using (File.Open(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
            Check(IsDefault(VideoSettings.Load(root)), "locked preferences");
        foreach (string invalid in new[] {
            "", "quality=2", "quality=2\nfps=45", "quality=4\nfps=90", "quality=-1\nfps=90",
            "quality=3\nfps=90 --record=x", "quality=3\nfps=90\nfps=120", "quality=3\nfps=90\0",
            "quality=3\nfps=90\n" + new string(' ', 2048)
        })
        {
            File.WriteAllText(path, invalid);
            Check(IsDefault(VideoSettings.Load(root)) && File.ReadAllText(path) == invalid,
                "invalid preferences ignored without rewriting");
        }
        string blocked = Path.Combine(root, "blocked");
        Directory.CreateDirectory(Path.Combine(blocked, "video.txt"));
        bool failed = false;
        try { new VideoSettings(0, 30).Save(blocked); }
        catch (InvalidOperationException) { failed = true; }
        Check(failed && IsDefault(VideoSettings.Load(blocked)) && Directory.GetFiles(blocked).Length == 0,
            "a directory cannot be replaced by a settings file");
        Console.WriteLine("PASS rejected invalid video choices and handled corrupt or unreadable settings");
    }
}
