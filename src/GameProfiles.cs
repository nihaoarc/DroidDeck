using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

public sealed class GameProfile
{
    public string Id, Name;
    public override string ToString() { return Name; }
}

public static class GameProfiles
{
    private static string Root { get { return Program.Root; } }
    private const string Builtin = "egg";
    private const string EggName = "蛋仔派对";
    private static string Profiles { get { return Path.Combine(Root, "profiles"); } }
    private static string Last { get { return Path.Combine(Profiles, "current.txt"); } }
    private static readonly UTF8Encoding Utf8 = new UTF8Encoding(false, true);
    private static readonly object Gate = new object();
    private static GameProfile current;
    private static string currentRoot;
    private static bool temporaryFallback;

    private static GameProfile Egg()
    {
        return new GameProfile { Id = Builtin, Name = EggName };
    }

    private static bool IsId(string id)
    {
        Guid guid;
        return id != null && id.Length == 32 && Guid.TryParseExact(id, "N", out guid) &&
               guid != Guid.Empty && id == guid.ToString("N");
    }

    internal static void CheckPath(string path)
    {
        try
        {
            if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
                throw new IOException("方案路径无效。");
        }
        catch (FileNotFoundException) { }
        catch (DirectoryNotFoundException) { }
    }

    private static string Folder(string id)
    {
        if (id == Builtin) return Root;
        if (!IsId(id)) throw new InvalidOperationException("方案编号无效。");
        CheckPath(Profiles);
        string path = Path.Combine(Profiles, id);
        CheckPath(path);
        return path;
    }

    private static string CleanName(string name)
    {
        name = (name ?? "").Trim();
        if (name.Length == 0) throw new InvalidOperationException("请输入游戏名称。");
        if (name.Length > 64) throw new InvalidOperationException("游戏名称请控制在 64 个字符内。");
        try { name = name.Normalize(NormalizationForm.FormC); }
        catch (ArgumentException) { throw new InvalidOperationException("游戏名称无效。"); }
        if (name == "." || name == ".." || name.IndexOfAny(new [] { '/', '\\' }) >= 0)
            throw new InvalidOperationException("游戏名称不能包含路径。");
        foreach (char c in name)
        {
            if (Char.IsControl(c) || Char.GetUnicodeCategory(c) == System.Globalization.UnicodeCategory.Format)
                throw new InvalidOperationException("游戏名称含有不可见字符。");
        }
        return name;
    }

    private static string ReadText(string path)
    {
        if (!File.Exists(path)) return null;
        CheckPath(path);
        using (var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            if (file.Length > 1024) return null;
            using (var reader = new StreamReader(file, Utf8, true))
                return reader.ReadToEnd().Trim();
        }
    }

    private static GameProfile Resolve(string id)
    {
        if (id == Builtin) return Egg();
        if (!IsId(id)) return null;
        try
        {
            string text = ReadText(Path.Combine(Folder(id), "name.txt"));
            if (text == null) return null;
            return new GameProfile { Id = id, Name = CleanName(text) };
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
        catch (InvalidOperationException) { }
        catch (DecoderFallbackException) { }
        catch (System.Security.SecurityException) { }
        return null;
    }

    private static GameProfile Require(string id)
    {
        var p = Resolve(id);
        if (p == null) throw new InvalidOperationException("找不到该游戏方案。");
        return p;
    }

    private static GameProfile Current()
    {
        if (current == null || !String.Equals(currentRoot, Root, StringComparison.Ordinal))
        {
            currentRoot = Root;
            current = null;
            temporaryFallback = false;
            try
            {
                CheckPath(Profiles);
                string id = ReadText(Last);
                current = Resolve(id);
                temporaryFallback = current == null && IsId(id);
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
            catch (DecoderFallbackException) { }
            catch (System.Security.SecurityException) { }
            if (current == null) current = Egg();
        }
        return current;
    }

    public static string CurrentId { get { lock (Gate) return Current().Id; } }
    public static string CurrentName { get { lock (Gate) return Current().Name; } }

    public static List<GameProfile> All()
    {
        lock (Gate)
        {
            var list = new List<GameProfile>();
            try
            {
                CheckPath(Profiles);
                if (Directory.Exists(Profiles))
                {
                    foreach (var path in Directory.GetDirectories(Profiles))
                    {
                        var p = Resolve(Path.GetFileName(path));
                        if (p != null && p.Id != Builtin) list.Add(p);
                    }
                }
            }
            catch (IOException) { throw new InvalidOperationException("无法读取游戏方案。"); }
            catch (UnauthorizedAccessException) { throw new InvalidOperationException("无法读取游戏方案。"); }
            list.Sort(delegate(GameProfile a, GameProfile b) {
                return StringComparer.CurrentCultureIgnoreCase.Compare(a.Name, b.Name);
            });
            list.Insert(0, Egg());
            return list;
        }
    }

    // The temporary file is unique and in the destination directory. Flush it before publication.
    internal static void Publish(string path, byte[] bytes, string backup = null, Func<string, bool> recycle = null)
    {
        CheckPath(path);
        if (backup != null) CheckPath(backup);
        string temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        PartialRecycle pending = null;
        try
        {
            using (var output = new FileStream(temp, FileMode.CreateNew, FileAccess.Write,
                                              FileShare.None, 4096, FileOptions.WriteThrough))
            {
                pending = new PartialRecycle(output);
                output.Write(bytes, 0, bytes.Length);
                output.Flush(true);
            }
            if (File.Exists(path)) File.Replace(temp, path, backup);
            else File.Move(temp, path);
        }
        catch
        {
            if (pending != null) pending.TryMove(recycle ?? PartialRecycle.Move);
            throw;
        }
    }

    private static void Commit(Action action)
    {
        lock (Gate)
        {
            try { action(); }
            catch (IOException) { throw new InvalidOperationException("无法保存游戏方案，请检查磁盘空间。"); }
            catch (UnauthorizedAccessException) { throw new InvalidOperationException("没有权限保存游戏方案。"); }
            catch (System.Security.SecurityException) { throw new InvalidOperationException("没有权限保存游戏方案。"); }
        }
    }

    public static GameProfile Create(string name)
    {
        name = CleanName(name);
        string key = name.Normalize(NormalizationForm.FormKC);
        var p = new GameProfile { Id = Guid.NewGuid().ToString("N"), Name = name };
        Commit(delegate {
            foreach (GameProfile old in All())
                if (String.Equals(old.Name.Normalize(NormalizationForm.FormKC), key,
                                  StringComparison.OrdinalIgnoreCase))
                    throw new InvalidOperationException("这个游戏名称已存在。");
            string folder = Folder(p.Id);
            Directory.CreateDirectory(folder);
            CheckPath(folder);
            DefaultFor(p.Id, true).Write(folder, true);
            DefaultFor(p.Id, false).Write(folder, false);
            // The profile becomes visible only after both maps are complete.
            Publish(Path.Combine(folder, "name.txt"), Utf8.GetBytes(p.Name));
        });
        return p;
    }

    private static bool Close(double a, double b)
    {
        return Math.Abs(a - b) <= 1e-12;
    }

    // Compare the actual controls, ignoring XML formatting and sub-pixel arithmetic noise.
    public static bool Same(GameMap a, GameMap b)
    {
        if (Object.ReferenceEquals(a, b)) return true;
        if (a == null || b == null || !Close(a.X, b.X) || !Close(a.Y, b.Y) ||
            !Close(a.Radius, b.Radius) || a.Keys == null || b.Keys == null ||
            a.Keys.Length != b.Keys.Length || a.Actions == null || b.Actions == null ||
            a.Actions.Count != b.Actions.Count) return false;
        for (int i = 0; i < a.Keys.Length; ++i)
            if (GameMap.Normalize(a.Keys[i]) != GameMap.Normalize(b.Keys[i])) return false;
        for (int i = 0; i < a.Actions.Count; ++i)
        {
            GameBind x = a.Actions[i], y = b.Actions[i];
            if (x == null || y == null || GameMap.Normalize(x.Key) != GameMap.Normalize(y.Key) ||
                !Close(x.X, y.X) || !Close(x.Y, y.Y)) return false;
        }
        return true;
    }

    // Return a fresh draft for the profile being edited, which may not be active yet.
    internal static GameMap DefaultFor(string id, bool landscape)
    {
        var map = GameMap.Default(landscape);
        if (landscape && id == Builtin)
        {
            map.Actions.Add(new GameBind { Key = 'E', X = .889, Y = .506 });
            map.Actions.Add(new GameBind { Key = 'F', X = .787, Y = .761 });
            map.Actions.Add(new GameBind { Key = 'Q', X = .831, Y = .916 });
            map.Actions.Add(new GameBind { Key = 'R', X = .806, Y = .568 });
            map.Actions.Add(new GameBind { Key = 'C', X = .959, Y = .495 });
        }
        return map;
    }

    private static GameMap ReadMap(GameProfile profile, bool landscape)
    {
        var map = GameMap.Read(Folder(profile.Id), landscape) ?? DefaultFor(profile.Id, landscape);
        map.ProfileId = profile.Id;
        map.ProfileRoot = Root;
        return map;
    }

    // Only automatic loads may fall back. Never redirect a user's selection or save.
    internal static GameMap LoadCurrent(bool landscape)
    {
        lock (Gate)
        {
            var next = Resolve(Current().Id);
            GameMap map = null;
            if (next != null)
            {
                try { map = ReadMap(next, landscape); }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
                catch (System.Security.SecurityException) { }
            }
            if (map == null)
            {
                next = Egg();
                map = ReadMap(next, landscape);
                // Preserve current.txt in case the directory is only temporarily unavailable.
                temporaryFallback = true;
            }
            current = next;
            return map;
        }
    }

    public static GameMap Load(string id, bool landscape)
    {
        lock (Gate) return ReadMap(Require(id), landscape);
    }

    private static void Activate(GameProfile p)
    {
        if (Current().Id == p.Id && !temporaryFallback) { current = p; return; }
        CheckPath(Profiles);
        Directory.CreateDirectory(Profiles);
        Publish(Last, Utf8.GetBytes(p.Id));
        temporaryFallback = false;
        current = p;
    }

    public static void Select(string id)
    {
        Commit(delegate { Activate(Require(id)); });
    }

    private static void SaveMap(string id, bool landscape, GameMap map)
    {
        if (map.ProfileId != null && (map.ProfileId != id || map.ProfileRoot != Root))
            throw new InvalidOperationException("游戏方案已变更，请重新打开键位。");
        map.Write(Folder(id), landscape);
    }

    public static void Enable(string id, bool landscape, GameMap map)
    {
        if (map == null) throw new InvalidOperationException("请先设置按键布局。");
        Commit(delegate {
            var p = Require(id);
            SaveMap(p.Id, landscape, map);
            Activate(p);
        });
    }

    internal static void SaveCurrent(bool landscape, GameMap map)
    {
        Commit(delegate { SaveMap(Require(Current().Id).Id, landscape, map); });
    }
}
