using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using System.Xml;
using System.Xml.Serialization;

public sealed class GameBind
{
    public int Key;
    public double X = Double.NaN;
    public double Y = Double.NaN;
    public GameBind() { }
}

public sealed class GameMap
{
    private static readonly XmlSerializer Serializer = new XmlSerializer(typeof(GameMap));
    // Runtime ownership survives Copy(), but never goes into the layout XML.
    internal string ProfileId, ProfileRoot;
    // Missing XML coordinates must not turn into a valid zero after FitStick.
    public double X = Double.NaN, Y = Double.NaN, Radius;
    public int[] Keys = new int[4];
    public List<GameBind> Actions = new List<GameBind>();

    // Re-fit the stick when a profile is opened on a display of another shape.
    // Never discard the other bindings merely because a larger inset is now needed.
    internal void FitStick(bool landscape, double x, double y)
    {
        double dx = landscape ? Radius * DeviceScreen.Aspect : Radius;
        double dy = landscape ? Radius : Radius * DeviceScreen.Aspect;
        X = Math.Max(dx, Math.Min(1.0 - dx, x));
        Y = Math.Max(dy, Math.Min(1.0 - dy, y));
    }

    public static GameMap Default(bool landscape)
    {
        var map = new GameMap {
            X = landscape ? 0.146 : 0.211,
            Y = landscape ? 0.752 : 0.822,
            Radius = landscape ? 0.127 : 0.145,
            Keys = new[] { 0x57, 0x41, 0x53, 0x44 }
        };
        map.Actions.Add(new GameBind {
            Key = 0x20, X = landscape ? 0.887 : 0.836, Y = landscape ? 0.748 : 0.818
        });
        return map;
    }

    public GameMap Copy()
    {
        var other = (GameMap)MemberwiseClone();
        if (Keys != null) other.Keys = (int[])Keys.Clone();
        if (Actions != null)
        {
            other.Actions = new List<GameBind>(Actions.Count);
            foreach (GameBind b in Actions)
                other.Actions.Add(b == null ? null : new GameBind { Key = b.Key, X = b.X, Y = b.Y });
        }
        return other;
    }

    public static int Normalize(int vk)
    {
        return vk == 0xA0 || vk == 0xA1 ? 0x10 : vk;
    }

    // Win32 reports A..Z regardless of case. 0x60..0x69 are keypad digits.
    private static string Name(int vk)
    {
        vk = Normalize(vk);
        if ((vk >= 0x41 && vk <= 0x5A) || (vk >= 0x30 && vk <= 0x39))
            return ((char)vk).ToString();
        if (vk >= 0x60 && vk <= 0x69)
            return "小键盘 " + (vk - 0x60).ToString(CultureInfo.InvariantCulture);
        switch (vk)
        {
            case 0x08: return "退格";
            case 0x09: return "Tab";
            case 0x0C: return "Clear";
            case 0x0D: return "Enter";
            case 0x10: return "Shift";
            case 0x20: return "空格";
            case 0x21: return "PgUp";
            case 0x22: return "PgDn";
            case 0x23: return "End";
            case 0x24: return "Home";
            case 0x25: return "←";
            case 0x26: return "↑";
            case 0x27: return "→";
            case 0x28: return "↓";
            case 0x2D: return "Ins";
            case 0x2E: return "Del";
            case 0x6A: return "小键盘 *";
            case 0x6B: return "小键盘 +";
            case 0x6C: return "小键盘 ,";
            case 0x6D: return "小键盘 -";
            case 0x6E: return "小键盘 .";
            case 0x6F: return "小键盘 /";
            case 0xBA: return ";";
            case 0xBB: return "=";
            case 0xBC: return ",";
            case 0xBD: return "-";
            case 0xBE: return ".";
            case 0xBF: return "/";
            case 0xC0: return ((char)96).ToString();
            case 0xDB: return "[";
            case 0xDC: return "\\";
            case 0xDD: return "]";
            case 0xDE: return "'";
            case 0xE2: return "OEM 102";
            default: return null;
        }
    }

    public static bool Allowed(int vk) { return Name(vk) != null; }
    public static string KeyName(int vk) { return Name(vk) ?? "未设置"; }

    private static bool Between(double value, double min, double max)
    {
        // Both comparisons fail for NaN. The finite bounds also reject infinities.
        return value >= min && value <= max;
    }

    private static string CheckKey(int key, string label, HashSet<int> used)
    {
        key = Normalize(key);
        if (!Allowed(key)) return label + "的按键不可用，请重新设置。";
        if (!used.Add(key)) return "按键「" + KeyName(key) + "」已使用，请换一个键。";
        return null;
    }

    public string Error(bool landscape)
    {
        if (!Between(Radius, 0.035, 0.24)) return "摇杆半径须为屏幕短边的 3.5% 到 24%。";
        double dx = landscape ? Radius * DeviceScreen.Aspect : Radius;
        double dy = landscape ? Radius : Radius * DeviceScreen.Aspect;
        if (!Between(X, dx, 1.0 - dx) || !Between(Y, dy, 1.0 - dy))
            return "摇杆超出了屏幕，请将它向内移动或缩小半径。";
        if (Keys == null || Keys.Length != 4) return "请设置摇杆的上、左、下、右四个方向键。";
        if (Actions == null || Actions.Count < 1 || Actions.Count > 8)
            return "请保留 1 到 8 个动作键。";
        string[] labels = { "向上", "向左", "向下", "向右" };
        var used = new HashSet<int>();
        for (int i = 0; i < 4; ++i)
        {
            string error = CheckKey(Keys[i], labels[i], used);
            if (error != null) return error;
        }
        for (int i = 0; i < Actions.Count; ++i)
        {
            GameBind b = Actions[i];
            string label = "动作 " + (i + 1);
            if (b == null || !Between(b.X, 0.0, 1.0) || !Between(b.Y, 0.0, 1.0))
                return label + "的位置无效，请在屏幕内重新定位。";
            string error = CheckKey(b.Key, label, used);
            if (error != null) return error;
        }
        return null;
    }

    private void NormalizeKeys()
    {
        for (int i = 0; i < Keys.Length; ++i) Keys[i] = Normalize(Keys[i]);
        foreach (var b in Actions) b.Key = Normalize(b.Key);
    }

    public static GameMap Load(bool landscape)
    {
        return GameProfiles.LoadCurrent(landscape);
    }

    public void Save(bool landscape)
    {
        GameProfiles.SaveCurrent(landscape, this);
    }

    private static string FileName(string folder, bool landscape)
    {
        return Path.Combine(folder, landscape ? "game-landscape.xml" : "game-portrait.xml");
    }

    // Read and Write are called under the profile store lock.
    internal static GameMap Read(string folder, bool landscape)
    {
        string path = FileName(folder, landscape);
        return TryRead(path, landscape) ?? TryRead(path + ".bak", landscape);
    }

    private static GameMap TryRead(string path, bool landscape)
    {
        if (!File.Exists(path)) return null;
        try
        {
            GameProfiles.CheckPath(path);
            var options = new XmlReaderSettings {
                DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null, MaxCharactersInDocument = 65536
            };
            using (var input = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read))
            {
                if (input.Length > 65536) return null;
                using (var reader = XmlReader.Create(input, options))
                {
                    var map = (GameMap)Serializer.Deserialize(reader);
                    if (map == null || !Between(map.X, 0, 1) || !Between(map.Y, 0, 1))
                        return null;
                    map.FitStick(landscape, map.X, map.Y);
                    if (map.Error(landscape) != null) return null;
                    map.NormalizeKeys();
                    return map;
                }
            }
        }
        catch (InvalidOperationException) { }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
        catch (XmlException) { }
        catch (System.Security.SecurityException) { }
        return null;
    }

    internal void Write(string folder, bool landscape)
    {
        GameMap snapshot = Copy();
        string error = snapshot.Error(landscape);
        if (error != null) throw new InvalidOperationException(error);
        snapshot.NormalizeKeys();
        string path = FileName(folder, landscape);
        var previous = TryRead(path, landscape);
        if (GameProfiles.Same(snapshot, previous)) return;
        byte[] bytes;
        using (var buffer = new MemoryStream())
        {
            var settings = new XmlWriterSettings { Encoding = new UTF8Encoding(false), Indent = true };
            using (var writer = XmlWriter.Create(buffer, settings))
                Serializer.Serialize(writer, snapshot);
            bytes = buffer.ToArray();
        }
        // Rotate a valid primary atomically. Never replace a good backup with unreadable XML.
        string backup = path + ".bak";
        if (previous == null && !File.Exists(backup)) GameProfiles.Publish(backup, bytes);
        GameProfiles.Publish(path, bytes, previous == null ? null : backup);
    }
}
