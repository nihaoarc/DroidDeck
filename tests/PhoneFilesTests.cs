using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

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

    // Simulate a bin on the same volume, without adding anything to the user's bin.
    static bool Recycle(string path)
    {
        File.Move(path, path + ".recycled");
        return true;
    }

    internal static void Run()
    {
        var token = CancellationToken.None;
        var log = new List<string>();
        string move = "mv";
        byte[] data = new byte[] { 0, 255, 13, 10, 0, 128 };
        string answer = "-rw-rw---- 6 我的 照片.jpg\0drwxrwx--- 4096 相册 '一'\0" +
            "lrwxrwxrwx 7 link\0prw------- 0 pipe\0-rw-r--r-- 1 ../bad\0" +
            "-rw-r--r-- 6 bad\n-rw-r--r-- 9 forged\0-rw-r--r-- 9999999999 中文.txt\0";
        var phone = new PhoneFiles(Serial, delegate(string args, Stream stream, int timeout, CancellationToken t) {
            log.Add(args);
            if (stream != null) { stream.Write(data, 0, data.Length); stream.WriteByte((byte)'.'); }
            if (args.Contains("supports mv")) return move;
            return answer;
        }, Recycle);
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
        string sibling = Path.Combine(dir, ".DroidDeck-00000000000000000000000000000000.part");
        File.WriteAllText(sibling, "different transfer");
        Reject(delegate { phone.Receive(PhoneFiles.Root, item, dir, token); });
        Check(!File.Exists(Path.Combine(dir, item.Name)) && Directory.GetFiles(dir, "*.part").Length == 1 &&
            File.ReadAllText(sibling) == "different transfer" && Directory.GetFiles(dir, "*.recycled").Length == 1,
            "recycle only the failed transfer");
        Console.WriteLine("PASS binary download, collision, Windows names and interrupted transfer");

        var empty = new PhoneFiles.Entry { Name = "empty.txt", Size = 0 };
        int marker = -1;
        var emptyPhone = new PhoneFiles(Serial, delegate(string args, Stream stream, int timeout, CancellationToken t) {
            if (marker >= 0) stream.WriteByte((byte)marker);
            return "";
        }, Recycle);
        Reject(delegate { emptyPhone.Receive(PhoneFiles.Root, empty, dir, token); });
        marker = 'x';
        Reject(delegate { emptyPhone.Receive(PhoneFiles.Root, empty, dir, token); });
        marker = '.';
        string blank = emptyPhone.Receive(PhoneFiles.Root, empty, dir, token);
        Check(Path.GetFileName(blank) == empty.Name && new FileInfo(blank).Length == 0,
            "only a confirmed empty file can be published");
        Console.WriteLine("PASS empty download, absent or invalid completion marker");

        foreach (bool canRecycle in new[] { true, false })
        using (var cancel = new CancellationTokenSource())
        {
            string temp = null;
            var cancelled = new PhoneFiles(Serial, delegate(string args, Stream stream, int timeout, CancellationToken t) {
                temp = ((FileStream)stream).Name;
                stream.WriteByte(0);
                cancel.Cancel();
                return "";
            }, path => canRecycle && Recycle(path));
            try
            {
                Task.Run(() => cancelled.Receive(PhoneFiles.Root, item, dir, cancel.Token), cancel.Token)
                    .GetAwaiter().GetResult();
                throw new Exception("expected cancel");
            }
            catch (OperationCanceledException ex)
            {
                string warning = PhoneFiles.PartialWarning(ex);
                Check(temp != null && File.Exists(temp) != canRecycle && File.Exists(temp + ".recycled") == canRecycle &&
                    (canRecycle ? warning == "" : warning.Contains(temp)), "cancel with and without a bin");
            }
        }
        string replaced = null;
        var swapped = new PhoneFiles(Serial, delegate(string args, Stream stream, int timeout, CancellationToken t) {
            replaced = ((FileStream)stream).Name;
            stream.Dispose();
            File.Move(replaced, replaced + ".elsewhere");
            File.WriteAllText(replaced, "different file");
            throw new InvalidOperationException("offline");
        }, Recycle);
        try { swapped.Receive(PhoneFiles.Root, item, dir, token); throw new Exception("expected failure"); }
        catch (InvalidOperationException ex)
        {
            Check(ex.Message == "offline" && File.ReadAllText(replaced) == "different file" &&
                PhoneFiles.PartialWarning(ex).Contains(replaced), "never recycle a replaced path");
        }
        Console.WriteLine("PASS recycle cancelled downloads, warn on unavailable bin, protect replaced files");

        answer = "-rw-rw---- 5 .DroidDeck-123456789abcdef0123456789abcdef0.part\0-rw-rw---- 6 regular.part\0" +
            "-rw-rw---- 5 .trashed-1800720947-.DroidDeck-123456789abcdef0123456789abcdef0.part\0" +
            "drwxrwx--- 4096 .DroidDeck-incoming\0";
        var inbox = phone.List(PhoneFiles.Inbox, token);
        Check(inbox.Count == 1 && inbox[0].Name == "regular.part" && phone.List(PhoneFiles.Root, token).Count == 4,
            "only hide DroidDeck upload remnants in its own inbox");

        log.Clear();
        string local = Path.Combine(dir, "相册 '一' $(echo).txt");
        File.WriteAllBytes(local, data);
        answer = "相册 '一' $(echo) (1).txt";
        Check(phone.Send(local, token) == PhoneFiles.Inbox + "/" + answer &&
            log.Count == 3 && log[0].Contains("mkdir -p") && log[1].Contains("push \"" + local + "\" ") &&
            log[1].EndsWith(".part") && log[2].Contains("mv -n -T") && log[2].Contains("stat -c %s") &&
            log[2].Contains("s='相册 '\\''一'\\'' $(echo)'"), "staging and quoted upload");
        foreach (string line in log) Check(line.StartsWith("-s " + Serial + " "), "pinned to original device");
        try { phone.Send(local, new CancellationToken(true)); throw new Exception("expected cancel"); }
        catch (OperationCanceledException) { }
        Check(log.Count == 3, "cancel before invoking adb");
        Console.WriteLine("PASS staged upload, shell quoting, pinned device and cancellation");

        log.Clear();
        move = "toybox";
        Check(phone.Send(local, token) == PhoneFiles.Inbox + "/" + answer &&
            log[0].Contains("supports toybox mv") && log[2].Contains("toybox mv -n -T") &&
            log[2].Contains("absent $t") && log[2].Contains("[ -f ") && !log[2].Contains(".DroidDeck-incoming"),
            "safer alternate mv and final checks");
        foreach (string legacy in new[] { "legacy", "legacytoybox" })
        {
            log.Clear();
            move = legacy;
            string command = legacy == "legacy" ? "mv -n" : "toybox mv -n";
            Check(phone.Send(local, token) == PhoneFiles.Inbox + "/" + answer &&
                log.Count == 3 && log[0].Contains("supports mv -n;") && log[0].Contains("supports toybox mv -n;") &&
                log[0].Contains("d=./.DroidDeck-incoming") && log[0].Contains("[ ! -L \\\"$d\\\" ] && mkdir -p"),
                "preflight a non-link staging directory only for older mv");
            string script = log[2].Replace("\\\"", "\"");
            Check(script.Contains("while ! absent \"./$n\" || ! absent \"$d/$n\"") &&
                script.Contains(command + " $t \"$d/$n\" && absent $t") &&
                script.Contains("complete \"$d/$n\" && absent \"./$n\" && " + command + " \"$d/$n\" . &&") &&
                script.Contains("absent \"$d/$n\" && complete \"./$n\"") && !script.Contains(" -T $t"),
                "legacy mv must target the inbox, validate both moves and skip collisions in either directory");
        }
        Console.WriteLine("PASS two-stage no-clobber uploads on older mv without -T");
        foreach (string unavailable in new[] { "unsupported", "blocked", "mv; echo unknown", "" })
        {
            log.Clear();
            move = unavailable;
            try { phone.Send(local, token); throw new Exception("expected unsupported"); }
            catch (InvalidOperationException ex)
            {
                Check(ex.Message.Contains(unavailable == "blocked" ? ".DroidDeck-incoming" : "mv -n") &&
                    log.Count == 1 && !log[0].Contains(" push "),
                    "refuse unsafe or unknown move before upload");
            }
        }
        Console.WriteLine("PASS toybox fallback and no upload without safe rename support");

        log.Clear();
        var broken = new PhoneFiles(Serial, delegate(string args, Stream stream, int timeout, CancellationToken t) {
            log.Add(args);
            if (stream != null) stream.WriteByte(0);
            if (stream != null || args.Contains(" push ")) throw new IOException("offline");
            return "mv";
        }, Recycle);
        try { broken.Send(local, token); throw new Exception("broken push succeeded"); }
        catch (InvalidOperationException ex)
        {
            Check(PhoneFiles.PartialWarning(ex).Contains(PhoneFiles.Inbox + "/.DroidDeck-"),
                "recycle failure must report the exact upload path");
        }
        Check(log.Count == 3 && log[1].Contains(" push ") && log[2].Contains("is_trashed:i:1") &&
            !log[2].Contains("mv -n"), "no publication after failed push");
        item.Name = "unfinished.bin";
        Reject(delegate { broken.Receive(PhoneFiles.Root, item, dir, token); });
        Check(!File.Exists(Path.Combine(dir, item.Name)) && File.ReadAllText(original) == "original",
            "disconnect never exposes truncated download");
        Console.WriteLine("PASS disconnected transfers, partial file filtering and preservation of originals");

        foreach (string result in new[] { "trashed", "absent", "unsupported", "offline" })
        using (var stop = new CancellationTokenSource())
        {
            log.Clear();
            var cancelled = new PhoneFiles(Serial, delegate(string args, Stream stream, int timeout, CancellationToken t) {
                log.Add(args);
                if (args.Contains("supports mv")) return "mv";
                if (args.Contains(" push ")) { stop.Cancel(); t.ThrowIfCancellationRequested(); }
                Check(!t.IsCancellationRequested && timeout <= 8000, "independent, bounded cleanup");
                if (result == "offline") throw new IOException();
                return result;
            });
            try { cancelled.Send(local, stop.Token); throw new Exception("expected upload cancellation"); }
            catch (OperationCanceledException ex)
            {
                Check(log.Count == 3, "cancelled push cannot publish");
                string partial = log[1].Substring(log[1].LastIndexOf('/') + 1);
                string cleanup = log[2];
                Check(cleanup.Contains("t=" + partial + ";") && cleanup.Contains("identity") &&
                    cleanup.Contains("! -L $t") && cleanup.Contains("is_trashed:i:1") &&
                    cleanup.Contains("_data=") && !cleanup.Contains("rm ") && !cleanup.Contains("delete ") &&
                    !cleanup.Contains("相册") && !cleanup.Contains("mv -n"), "recycle this temporary upload only");
                bool warning = result != "trashed" && result != "absent";
                Check(PhoneFiles.PartialWarning(ex).Contains(partial) == warning, "warn on unconfirmed recycle only");
            }
        }
        Console.WriteLine("PASS cancelled uploads, scoped phone recycle, offline and unavailable trash");
    }
}
