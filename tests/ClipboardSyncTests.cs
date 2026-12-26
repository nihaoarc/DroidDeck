using System;
using System.Collections.Generic;
using System.Text;
using System.Windows.Threading;

internal static class ClipboardSyncTests
{
    sealed class FakeClipboard : IClipboardPort
    {
        internal string Value = "existing";
        internal bool Busy, Own, Started;
        internal int Writes, Reads;
        public uint Sequence {get; private set;}
        public bool Start() { return Started = true; }
        public void Stop() { Started = false; }
        public void Copy(string value) { Sequence++; Value = value; Own = false; }
        public bool TryRead(uint expected, out string text)
        {
            Reads++;
            text = Busy || Own || expected != Sequence ? null : Value;
            return !Busy;
        }
        public bool TryWrite(uint expected, string value)
        {
            if (Busy) return false;
            if (Sequence == expected) { Writes++; Copy(value); Own = true; }
            return true;
        }
    }

    static void Check(bool ok, string why)
    {
        if (!ok) throw new Exception("Clipboard: " + why);
    }
    static void Flush()
    {
        Dispatcher.CurrentDispatcher.Invoke(DispatcherPriority.ApplicationIdle, new Action(delegate {}));
    }
    internal static void Run()
    {
        string id = "adb-one-test._adb-tls-connect._tcp", peer = "adb-other-test._adb-tls-connect._tcp";
        string ip = "192.168.30.50:39564";
        Check(!ClipboardSettings.Load(Program.Root,id) && ClipboardSettings.Save(Program.Root,id,true) &&
            ClipboardSettings.Load(Program.Root,id+".") && !ClipboardSettings.Load(Program.Root,peer) &&
            ClipboardSettings.Save(Program.Root,ip,true) && !ClipboardSettings.Load(Program.Root,ip) &&
            ClipboardSettings.Save(Program.Root,id,false) && !ClipboardSettings.Load(Program.Root,id), "per-device opt-in");
        Console.WriteLine("PASS clipboard disabled by default, preference isolated per device, never keyed to an IP");

        var port = new FakeClipboard();
        var sent = new List<string>();
        bool connected = true, reject = false;
        var sync = new ClipboardSync(port, frame => {
            if (reject) return false;
            sent.Add(Encoding.UTF8.GetString(frame,14,frame.Length-14)); return true;
        }, () => connected);
        try
        {
            Check(sync.Start() && port.Started, "listener");
            sync.LocalChanged(); sync.Pump();
            Check(sent.Count == 0 && port.Reads == 0 && port.Writes == 0, "no initial sync");
            port.Copy("电脑\r\n🙂"); sync.LocalChanged(); sync.Pump();
            Check(sent.Count == 1 && sent[0] == "电脑\n🙂", "Unicode normalization");
            sync.PhoneChanged(sent[0]); Flush(); sync.Pump();
            Check(port.Writes == 0, "Android echo");
            sync.PhoneChanged("旧"); sync.PhoneChanged("手机\n文本"); Flush();
            port.Busy = true; sync.Pump(); port.Busy = false; sync.Pump();
            Check(port.Writes == 1 && port.Value == "手机\r\n文本", "phone copy and retry");
            sync.LocalChanged(); sync.Pump();
            Check(sent.Count == 1, "Windows echo");
            sync.PhoneChanged("延迟");
            port.Copy("later"); sync.LocalChanged(); Flush(); sync.Pump();
            Check(port.Value == "later" && sent.Count == 2 && sent[1] == "later", "newer local copy wins");
            port.Copy("stale"); sync.LocalChanged(); port.Busy = true; sync.Pump();
            port.Copy("fresh"); sync.LocalChanged(); port.Busy = false; sync.Pump();
            Check(sent.Count == 3 && sent[2] == "fresh", "busy clipboard coalesces");
            port.Copy(null); sync.LocalChanged(); sync.Pump();
            port.Copy(new string('x', 262131)); sync.LocalChanged(); sync.Pump();
            Check(sent.Count == 3, "no private or oversized text");
            reject = true;
            port.Copy("retry"); sync.LocalChanged();
            for (int i = 0; i < 15; i++) sync.Pump();
            reject = false; sync.Pump(); sync.Pump();
            Check(sent.Count == 4 && sent[3] == "retry", "failed send retried exactly once");
            reject = true; port.Copy("obsolete"); sync.LocalChanged(); sync.Pump();
            reject = false; port.Copy("replacement"); sync.LocalChanged(); sync.Pump();
            Check(sent.Count == 5 && sent[4] == "replacement", "stale retry superseded");
            Console.WriteLine("PASS failed send retained, latest copy supersedes pending retry");
            port.Copy("disconnect"); sync.LocalChanged(); connected = false; sync.Pump();
            sync.PhoneChanged("offline"); Flush(); sync.Pump();
            Check(sent.Count == 5 && port.Writes == 1, "no transfer when disconnected");
            connected = true; sync.PhoneChanged("pending");
        }
        finally { sync.Dispose(); }
        Flush(); sync.Pump();
        Check(!port.Started && port.Writes == 1, "queued change after close");
        Console.WriteLine("PASS clipboard start, concurrent edits, busy retries, CRLF, echo suppression and shutdown");
    }
}
