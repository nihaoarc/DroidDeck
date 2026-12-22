using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;

// Replace the transport, never launch adb. All local files stay under DeckTests' isolated root.
internal static class PhoneFilesTests
{
    const string Serial = "adb-test-files._adb-tls-connect._tcp";
    static void Check(bool ok, string name)
    {
        if (!ok) throw new InvalidOperationException("PhoneFiles: " + name);
    }

    static void Reject(Action action)
    {
        try { action(); } catch (InvalidOperationException) { return; }
        throw new InvalidOperationException("PhoneFiles accepted invalid input");
    }

    internal static void Run()
    {
        var token = CancellationToken.None;
        var log = new List<string>();
        byte[] data = new byte[] { 0, 255, 13, 10, 0, 128 };
        string answer = "-rw-rw---- 6 我的 照片.jpg\0drwxrwx--- 4096 相册 '一'\0" +
            "lrwxrwxrwx 7 link\0prw------- 0 pipe\0-rw-r--r-- 1 ../bad\0" +
            "-rw-r--r-- 6 bad\n-rw-r--r-- 9 forged\0-rw-r--r-- 9999999999 中文.txt\0";
        var phone = new PhoneFiles(Serial, delegate(string args, Stream stream, int timeout, CancellationToken t) {
            log.Add(args);
            if (stream != null) { stream.Write(data, 0, data.Length); stream.WriteByte((byte)'.'); }
            return answer;
        });
        Reject(delegate { new PhoneFiles(Serial + " -s other"); });
        foreach (var bad in new[] { null, "/sdcard2", "/sdcard/..", "/sdcard//test", "/sdcard/a\\b", "/sdcard/x\n" })
            Reject(delegate { phone.List(bad, token); });
        Check(log.Count == 0, "reject unsafe paths before I/O");
        var list = phone.List(PhoneFiles.Root, token);
        Check(log[0].Contains("-maxdepth 1") && list.Count == 3 && list[0].IsDirectory &&
            list[0].Name == "相册 '一'" && list.Exists(f => f.Size == 9999999999L), "single folder, UTF-8 and types");
        var item = list.Find(f => f.Name == "我的 照片.jpg");
        Check(item != null && item.Size == data.Length, "file name and size");
        Console.WriteLine("PASS shared storage scope, regular files, Unicode and large sizes");

        string dir = Directory.CreateDirectory(Path.Combine(Program.Root, "文件 互传")).FullName;
        string original = Path.Combine(dir, item.Name);
        File.WriteAllText(original, "original");
        Directory.CreateDirectory(Path.Combine(dir, "我的 照片 (1).jpg"));
        string saved = phone.Receive("/sdcard/" + list[0].Name, item, dir, token);
        Check(Path.GetFileName(saved) == "我的 照片 (2).jpg" && File.ReadAllText(original) == "original" &&
            BitConverter.ToString(File.ReadAllBytes(saved)) == BitConverter.ToString(data), "non-destructive binary download");
        Check(log[1].Contains("'\\''") && log[1].Contains("! -L") && log[1].Contains("cat ") &&
            log[1].Contains(" exec-out ") && log[1].Contains("&& printf ."), "binary-safe download and completion marker");
        Reject(delegate { phone.Receive(PhoneFiles.Root, list[0], dir, token); });
        item.Name = "CON.txt";
        Check(Path.GetFileName(phone.Receive(PhoneFiles.Root, item, dir, token)) == "_CON.txt", "device name");
        item.Name = "a:b?.jpg. ";
        Check(Path.GetFileName(phone.Receive(PhoneFiles.Root, item, dir, token)) == "a_b_.jpg", "Windows characters");
        item.Name = "broken.jpg";
        item.Size++;
        Reject(delegate { phone.Receive(PhoneFiles.Root, item, dir, token); });
        Check(!File.Exists(Path.Combine(dir, item.Name)) && Directory.GetFiles(dir, "*.part").Length == 1,
            "short transfer kept separate");
        Console.WriteLine("PASS binary download, collision, Windows names and interrupted transfer");

        var empty = new PhoneFiles.Entry { Name = "empty.txt", Size = 0 };
        int marker = -1;
        var emptyPhone = new PhoneFiles(Serial, delegate(string args, Stream stream, int timeout, CancellationToken t) {
            if (marker >= 0) stream.WriteByte((byte)marker);
            return "";
        });
        Reject(delegate { emptyPhone.Receive(PhoneFiles.Root, empty, dir, token); });
        marker = 'x';
        Reject(delegate { emptyPhone.Receive(PhoneFiles.Root, empty, dir, token); });
        marker = '.';
        string blank = emptyPhone.Receive(PhoneFiles.Root, empty, dir, token);
        Check(Path.GetFileName(blank) == empty.Name && new FileInfo(blank).Length == 0,
            "only a confirmed empty file can be published");
        Console.WriteLine("PASS empty download, absent or invalid completion marker");

        answer = "-rw-rw---- 5 .DroidDeck-123456789abcdef0123456789abcdef0.part\0-rw-rw---- 6 regular.part\0";
        var inbox = phone.List(PhoneFiles.Inbox, token);
        Check(inbox.Count == 1 && inbox[0].Name == "regular.part" && phone.List(PhoneFiles.Root, token).Count == 2,
            "only hide DroidDeck upload remnants in its own inbox");

        log.Clear();
        string local = Path.Combine(dir, "相册 '一' $(echo).txt");
        File.WriteAllBytes(local, data);
        answer = "相册 '一' $(echo) (1).txt";
        Check(phone.Send(local, token) == PhoneFiles.Inbox + "/" + answer &&
            log.Count == 3 && log[0].Contains("mkdir -p") && log[1].Contains("push \"" + local + "\" ") &&
            log[1].EndsWith(".part") && log[2].Contains("mv -nT") && log[2].Contains("stat -c %s") &&
            log[2].Contains("s='相册 '\\''一'\\'' $(echo)'"), "staging and quoted upload");
        foreach (string line in log) Check(line.StartsWith("-s " + Serial + " "), "pinned to original device");
        try { phone.Send(local, new CancellationToken(true)); throw new Exception("expected cancel"); }
        catch (OperationCanceledException) { }
        Check(log.Count == 3, "cancel before invoking adb");
        Console.WriteLine("PASS staged upload, shell quoting, pinned device and cancellation");

        log.Clear();
        var broken = new PhoneFiles(Serial, delegate(string args, Stream stream, int timeout, CancellationToken t) {
            log.Add(args);
            if (stream != null) stream.WriteByte(0);
            if (stream != null || args.Contains(" push ")) throw new IOException("offline");
            return "";
        });
        Reject(delegate { broken.Send(local, token); });
        Check(log.Count == 2 && log[1].Contains(" push "), "no publication after failed push");
        item.Name = "unfinished.bin";
        Reject(delegate { broken.Receive(PhoneFiles.Root, item, dir, token); });
        Check(!File.Exists(Path.Combine(dir, item.Name)) && File.ReadAllText(original) == "original",
            "disconnect never exposes truncated download");
        Console.WriteLine("PASS disconnected transfers, partial file filtering and preservation of originals");
    }
}
