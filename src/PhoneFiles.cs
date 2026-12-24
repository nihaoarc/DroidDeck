using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

// One instance per mirror session. File I/O never holds PhoneLink's discovery lock.
internal sealed class PhoneFiles
{
    internal const string Root = "/sdcard";
    internal const string Inbox = Root + "/Download/DroidDeck";
    const string Incoming = ".DroidDeck-incoming";
    const string CheckIncoming = "[ ! -L \"$d\" ] && [ -d \"$d\" ]";
    const int ControlTimeout = 20000, FileTimeout = 1800000;
    const string ConnectionError = "文件操作失败，请检查手机连接、存储权限和剩余空间。";
    const string PartialPath = "DroidDeck.PartialPath";
    const int TrashTimeout = 7500;
    readonly string target;
    readonly Func<string, Stream, int, CancellationToken, string> run;
    readonly Func<string, bool> recycle;

    internal sealed class Entry
    {
        internal string Name;
        internal bool IsDirectory;
        internal long Size;
    }

    internal PhoneFiles(string serial) : this(serial, Run) { }

    internal PhoneFiles(string serial, Func<string, Stream, int, CancellationToken, string> runner,
        Func<string, bool> recycler = null)
    {
        if (!PhoneLink.IsEndpoint(serial) && !PhoneLink.IsMdnsId(serial))
            throw new InvalidOperationException("请先连接手机。");
        target = "-s " + serial + " ";
        run = runner;
        recycle = recycler ?? PartialRecycle.Move;
    }

    static string Run(string args, Stream destination, int timeout, CancellationToken token)
    {
        var info = new ProcessStartInfo(Path.Combine(Program.Bin, "adb.exe"), args) {
            WorkingDirectory = Program.Bin, UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardOutput = true, RedirectStandardError = true
        };
        foreach (var key in new[] { "ADB_SERVER_SOCKET", "ANDROID_ADB_SERVER_ADDRESS",
            "ANDROID_ADB_SERVER_PORT", "ANDROID_SERIAL", "ADB_TRACE" })
            info.EnvironmentVariables.Remove(key);

        token.ThrowIfCancellationRequested();
        using (var p = Process.Start(info))
        using (var text = new MemoryStream())
        {
            var clock = Stopwatch.StartNew();
            // Copy the raw stdout pipe for downloads. Never decode media as text.
            var output = p.StandardOutput.BaseStream.CopyToAsync(destination ?? text);
            var error = p.StandardError.BaseStream.CopyToAsync(Stream.Null);
            var tasks = new[] { output, error };
            try
            {
                while (!p.WaitForExit(100))
                {
                    token.ThrowIfCancellationRequested();
                    if (output.IsFaulted || error.IsFaulted) throw new IOException();
                    if (clock.ElapsedMilliseconds > timeout)
                        throw new InvalidOperationException("文件操作超时，请检查手机连接后重试。");
                }
                if (!Task.WaitAll(tasks, 3000, token) || p.ExitCode != 0) throw new IOException();
                return Encoding.UTF8.GetString(text.GetBuffer(), 0, (int)text.Length);
            }
            finally
            {
                // Terminate only this operation's client. Leave the shared server and mirror alone.
                if (!p.HasExited)
                {
                    try { p.Kill(); p.WaitForExit(1000); } catch (InvalidOperationException) { }
                    try { Task.WaitAll(tasks, 1000); } catch (AggregateException) { }
                }
            }
        }
    }

    string Execute(string args, CancellationToken token, Stream destination = null, bool transfer = false)
    {
        token.ThrowIfCancellationRequested();
        try { return run(target + args, destination, transfer ? FileTimeout : ControlTimeout, token); }
        catch (OperationCanceledException) { throw; }
        catch (InvalidOperationException) { throw; }
        catch (Exception) { token.ThrowIfCancellationRequested(); throw new InvalidOperationException(ConnectionError); }
    }

    // Remote /system/bin/sh and the local Windows argv parser use different quoting rules.
    static string Quote(string value) { return "'" + value.Replace("'", "'\\''") + "'"; }
    static string Shell(string script) { return "shell -T -n \"" + script.Replace("\"", "\\\"") + "\""; }

    static bool Valid(string name)
    {
        if (String.IsNullOrEmpty(name) || name == "." || name == "..") return false;
        foreach (char c in name)
            if (c == '/' || c == '\\' || c == '\uFFFD' || Char.IsControl(c) ||
                (c >= '\u202A' && c <= '\u202E') || (c >= '\u2066' && c <= '\u2069')) return false;
        return true;
    }

    static bool IsPartial(string name)
    {
        return Regex.IsMatch(name, @"\A\.DroidDeck-[a-f0-9]{32}\.part\z", RegexOptions.CultureInvariant);
    }

    // /sdcard itself is an Android alias. Do not follow links under it.
    static string Enter(string folder, bool create = false)
    {
        if (folder == Root) return "cd /sdcard || exit 1; ";
        if (folder == null || !folder.StartsWith(Root + "/", StringComparison.Ordinal))
            throw new InvalidOperationException("请在手机共享存储中选择文件夹。");
        var script = new StringBuilder("cd /sdcard");
        foreach (string part in folder.Substring(Root.Length + 1).Split('/'))
        {
            if (!Valid(part)) throw new InvalidOperationException("手机文件夹路径无效。");
            string dir = Quote("./" + part);
            script.Append(" && [ ! -L " + dir + " ]");
            if (create) script.Append(" && mkdir -p " + dir);
            script.Append(" && cd " + dir);
        }
        return script.Append(" || exit 1; ").ToString();
    }

    internal List<Entry> List(string folder, CancellationToken token)
    {
        // A NUL terminator keeps names with embedded newlines from injecting more rows.
        // Some Android builds don't ship find -printf. Probe it in the same
        // shell, and keep the fallback nonrecursive with identical delimiters.
        string body = Execute(Shell(Enter(folder) +
            @"if find . -maxdepth 0 -printf '' 2>/dev/null; then " +
            @"find . -mindepth 1 -maxdepth 1 -printf '%M %s %f\000'; " +
            @"else for f in ./* ./.[!.]* ./..?*; do " +
            "[ -L \"$f\" ] && continue; " +
            "if [ -d \"$f\" ]; then m=d---------; s=0; " +
            "elif [ -f \"$f\" ]; then m=----------; s=$(stat -c %s \"$f\") || continue; " +
            "else continue; fi; printf '%s %s %s\\000' \"$m\" \"$s\" \"${f#./}\"; done; fi"), token);
        var entries = new List<Entry>();
        foreach (string row in body.Split('\0'))
        {
            token.ThrowIfCancellationRequested();
            string[] parts = row.Split(new[] { ' ' }, 3);
            long size;
            if (parts.Length != 3 || parts[0].Length != 10 || (row[0] != 'd' && row[0] != '-') ||
                !Int64.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out size) ||
                !Valid(parts[2])) continue;
            bool directory = row[0] == 'd';
            if (folder == Inbox && (directory ? parts[2] == Incoming : IsPartial(parts[2]) ||
                Regex.IsMatch(parts[2], @"\A\.trashed-[0-9]+-\.DroidDeck-[a-f0-9]{32}\.part\z"))) continue;
            entries.Add(new Entry { Name = parts[2], IsDirectory = directory, Size = directory ? 0 : size });
        }
        entries.Sort(delegate(Entry a, Entry b) {
            if (a.IsDirectory != b.IsDirectory) return a.IsDirectory ? -1 : 1;
            return StringComparer.CurrentCultureIgnoreCase.Compare(a.Name, b.Name);
        });
        return entries;
    }

    static string WindowsName(string name)
    {
        foreach (char ch in Path.GetInvalidFileNameChars()) name = name.Replace(ch, '_');
        name = name.TrimEnd('.', ' ');
        if (name.Length == 0) return "文件";
        if (Regex.IsMatch(name.Split('.')[0].TrimEnd(), @"\A(CON|PRN|AUX|NUL|CONIN\$|CONOUT\$|(?:COM|LPT)[0-9¹²³])\z",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)) name = "_" + name;
        return name;
    }

    static string Stem(string name, int limit, bool android, out string ext)
    {
        int dot = name.LastIndexOf('.');
        ext = dot > 0 && name.Length - dot <= 24 ? name.Substring(dot) : "";
        string stem = name.Substring(0, name.Length - ext.Length);
        while ((android ? Encoding.UTF8.GetByteCount(stem + ext) : stem.Length + ext.Length) > limit)
        {
            int n = stem.Length;
            if (n < 2) throw new InvalidOperationException("文件路径太长，请选择更短的名称或目录。");
            stem = stem.Substring(0, n - (Char.IsLowSurrogate(stem[n - 1]) ? 2 : 1));
        }
        return stem;
    }

    static string PartialName() { return ".DroidDeck-" + Guid.NewGuid().ToString("N") + ".part"; }

    internal static string PartialWarning(Exception error)
    {
        string path = error.Data[PartialPath] as string;
        return path == null ? "" : "\n未能确认临时文件已回收，请检查 " + path;
    }

    // Only the random, preflighted staging name of this upload is eligible.
    // MediaStore trash is reversible. Never fall back to unlink or sweep a directory.
    void RecycleUpload(string temp, long limit, Exception error)
    {
        try
        {
            if (!IsPartial(temp)) return;
            string script = Enter(Inbox) + "t=" + temp + "; " +
                "[ ! -L $t ] || exit 1; if [ ! -e $t ]; then printf absent; exit 0; fi; " +
                "identity() { [ ! -L $t ] && [ -f $t ] && stat -c '%d:%i:%s' $t; }; " +
                "before=$(identity) || exit 1; [ \"$(stat -c %s $t)\" -le " +
                limit.ToString(CultureInfo.InvariantCulture) + " ] || exit 1; " +
                "p=$(readlink -f $t) || exit 1; " +
                "printf '%s\\n' \"$p\" | grep -qE '^/storage/emulated/[0-9]+/Download/DroidDeck/\\.DroidDeck-[0-9a-f]{32}\\.part$' || exit 1; " +
                "u=content://media/external_primary/file; " +
                "content call --uri content://media --method scan_file --arg \"$p\" >/dev/null 2>&1; " +
                "filter=\"_data='$p' AND is_trashed=0\"; " +
                "row=$(content query --uri $u --projection _id --where \"$filter\" 2>/dev/null); " +
                "id=$(printf '%s' \"$row\" | sed -n 's/^Row: 0 _id=\\([0-9][0-9]*\\)$/\\1/p'); " +
                "[ -n \"$id\" ] && [ \"$row\" = \"Row: 0 _id=$id\" ] && [ \"$(identity)\" = \"$before\" ] || exit 1; " +
                "content update --uri $u/$id --bind is_trashed:i:1 --where \"$filter\" >/dev/null 2>&1; " +
                "[ ! -e $t ] && [ ! -L $t ] && " +
                "content query --uri $u/$id --projection is_trashed 2>/dev/null | grep -q '^Row: 0 is_trashed=1$' && printf trashed";
            string result = run(target + Shell(script), null, TrashTimeout, CancellationToken.None);
            if (result == "trashed" || result == "absent") return;
        }
        catch (Exception) { } // Keep the original cancellation or transfer failure.
        error.Data[PartialPath] = Inbox + "/" + temp;
    }

    string SelectMove(string temp, CancellationToken token, out bool staged)
    {
        // Probe both parsers without touching a file. A child of /dev/null cannot
        // exist. Only an option-aware mv reaches the operand and reports its name.
        string result = Execute(Shell(Enter(Inbox, true) + "t=" + temp + "; " +
            "[ ! -e $t ] && [ ! -L $t ] || exit 1; " +
            "supports() { case $(\"$@\" /dev/null/$t /dev/null/$t 2>&1) in " +
            "*$t*) return 0;; *) return 1;; esac; }; " +
            "if supports mv -n -T; then printf mv; elif supports toybox mv -n -T; then printf toybox; " +
            "else if supports mv -n; then m=legacy; elif supports toybox mv -n; then m=legacytoybox; " +
            "else printf unsupported; exit 0; fi; d=./" + Incoming + "; " +
            "if [ ! -L \"$d\" ] && mkdir -p \"$d\" && " + CheckIncoming + "; " +
            "then printf '%s' \"$m\"; else printf blocked; fi; fi"), token);
        staged = result == "legacy" || result == "legacytoybox";
        if (result == "mv") return "mv -n -T";
        if (result == "toybox") return "toybox mv -n -T";
        if (staged) return result == "legacy" ? "mv -n" : "toybox mv -n";
        if (result == "blocked")
            throw new InvalidOperationException("手机中转目录不可用，请检查 " + Inbox + "/" + Incoming + "。");
        throw new InvalidOperationException("手机不支持防覆盖重命名（mv -n），已停止发送。");
    }

    static string Publish(string temp, string stem, string ext, long size, string move, bool staged)
    {
        // Older mv lacks -T. Assign the basename under our own directory, then
        // pass the inbox itself as the destination so mv never interprets a
        // newly-created same-name directory in the inbox as a destination.
        string rename = staged ?
            CheckIncoming + " && " + move + " $t \"$d/$n\" && absent $t && " +
            CheckIncoming + " && complete \"$d/$n\" && absent \"./$n\" && " +
            move + " \"$d/$n\" . && " + CheckIncoming + " && absent \"$d/$n\"" :
            move + " $t \"./$n\" && absent $t";
        return Enter(Inbox) + "t=" + temp + "; s=" + Quote(stem) + "; e=" + Quote(ext) +
            "; absent() { [ ! -e \"$1\" ] && [ ! -L \"$1\" ]; }; " +
            "complete() { [ ! -L \"$1\" ] && [ -f \"$1\" ] && [ \"$(stat -c %s \"$1\")\" = " +
            size.ToString(CultureInfo.InvariantCulture) + " ]; }; complete $t || exit 1; " +
            (staged ? "d=./" + Incoming + "; " + CheckIncoming + " || exit 1; " : "") +
            "i=0; n=\"$s$e\"; while ! absent \"./$n\"" + (staged ? " || ! absent \"$d/$n\"" : "") +
            "; do i=$((i+1)); [ $i -le 9999 ] || exit 1; n=\"$s ($i)$e\"; done; " +
            rename + " && complete \"./$n\" && printf '%s' \"$n\"";
    }

    internal string Send(string localPath, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        try
        {
            var file = new FileInfo(localPath);
            if (!file.Exists || (file.Attributes & (FileAttributes.Directory | FileAttributes.ReparsePoint)) != 0 ||
                !Valid(file.Name)) throw new InvalidOperationException("请选择电脑上的普通文件。");
            string temp = PartialName(), ext;
            string stem = Stem(file.Name, 248, true, out ext);
            if (IsPartial(file.Name)) stem += " (1)";
            using (var source = file.Open(FileMode.Open, FileAccess.Read, FileShare.Read))
            {
                bool staged;
                string move = SelectMove(temp, token, out staged);
                long size = source.Length;
                try
                {
                    Execute("push \"" + file.FullName + "\" " + Inbox + "/" + temp, token, null, true);
                    // Publish only a complete upload. Do the collision loop on the phone in one round trip.
                    string publish = Publish(temp, stem, ext, size, move, staged);
                    string name = Execute(Shell(publish), token);
                    if (!Valid(name)) throw new InvalidOperationException("无法确认手机上的文件名，请刷新接收目录。");
                    return Inbox + "/" + name;
                }
                catch (Exception ex) { RecycleUpload(temp, size, ex); throw; }
            }
        }
        catch (OperationCanceledException) { throw; }
        catch (InvalidOperationException) { throw; }
        catch (Exception) { throw new InvalidOperationException("无法读取电脑文件，请检查文件是否被占用。"); }
    }

    internal string Receive(string folder, Entry file, string localFolder, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (file == null || file.IsDirectory || file.Size < 0 || !Valid(file.Name))
            throw new InvalidOperationException("请选择手机上的普通文件。");
        // Re-check at transfer time. A directory substituted after listing must never be pulled recursively.
        // Windows adb shell can translate LF to CRLF even with -T. exec-out
        // keeps binary data intact but doesn't report the remote exit status.
        // Require a final marker after successful cat, even for empty files.
        string script = "{ " + Enter(folder) + "f=" + Quote("./" + file.Name) +
            "; [ ! -L \"$f\" ] && [ -f \"$f\" ] && cat \"$f\" && printf .; } 2>/dev/null";
        PartialRecycle partial = null;
        try
        {
            string dir = Path.GetFullPath(localFolder);
            if (!Directory.Exists(dir)) throw new InvalidOperationException("请选择电脑上的保存目录。");
            string temp = Path.Combine(dir, PartialName()), ext;
            if (temp.Length >= 260)
                temp = Path.Combine(dir, ".dd-" + Guid.NewGuid().ToString("N").Substring(0, 12) + ".part");
            if (temp.Length >= 260)
                throw new InvalidOperationException("保存目录路径太长，请选择层级更浅的文件夹。");
            string stem = Stem(WindowsName(file.Name), 251 - dir.Length, false, out ext);
            using (var stream = new FileStream(temp, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None))
            {
                partial = new PartialRecycle(stream);
                Execute("exec-out \"" + script.Replace("\"", "\\\"") + "\"", token, stream, true);
                token.ThrowIfCancellationRequested();
                if (stream.Length - 1 != file.Size || stream.Seek(-1, SeekOrigin.End) != file.Size ||
                    stream.ReadByte() != '.')
                    throw new InvalidOperationException("文件未完整接收，请刷新手机目录后重试。");
                stream.SetLength(file.Size);
            }
            for (int i = 0; i <= 9999; i++)
            {
                token.ThrowIfCancellationRequested();
                string suffix = i == 0 ? "" : " (" + i.ToString(CultureInfo.InvariantCulture) + ")";
                string path = Path.Combine(dir, stem + suffix + ext);
                if (File.Exists(path) || Directory.Exists(path)) continue;
                try { File.Move(temp, path); return path; }
                catch (IOException) { if (!File.Exists(path) && !Directory.Exists(path)) throw; }
            }
            throw new InvalidOperationException("同名文件过多，请更换保存目录。");
        }
        catch (Exception ex)
        {
            Exception error = ex is OperationCanceledException || ex is InvalidOperationException ? ex :
                new InvalidOperationException("无法写入电脑，请检查保存目录、权限和剩余空间。", ex);
            if (partial != null && !partial.TryMove(recycle)) error.Data[PartialPath] = partial.PathName;
            if (error == ex) throw;
            throw error;
        }
    }
}
