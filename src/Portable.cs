using System;
using System.IO;
using System.IO.Compression;
using System.Reflection;
using System.Security.Cryptography;

internal static class Portable
{
    internal const string RuntimeName = "scrcpy-win64-v5.1";
    private const string RuntimeDigest = "c605b06a5875f54dcceecc499dcee0eca0e3102ecfacf738660c12dbcbdc78d4";
    private static readonly Assembly App = typeof(Portable).Assembly;

    public static string DataPath()
    {
        string beside = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "DroidDeck.Data");
        try
        {
            // Creating the runtime on first run also checks a read-only parent.
            CheckFolder(beside);
            CheckFolder(Path.Combine(beside, RuntimeName));
            return beside;
        }
        catch (UnauthorizedAccessException)
        {
            string local = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "DroidDeck");
            CheckFolder(local);
            return local;
        }
    }

    private static void CheckFolder(string path)
    {
        var dir = Directory.CreateDirectory(path);
        if ((dir.Attributes & FileAttributes.ReparsePoint) != 0)
            throw new IOException("请选择不含目录链接的数据文件夹。");
    }

    private static string Digest(Stream data)
    {
        using (var alg = SHA256.Create())
            return BitConverter.ToString(alg.ComputeHash(data)).Replace("-", "").ToLowerInvariant();
    }

    public static Assembly Resolve(object sender, ResolveEventArgs args)
    {
        if (!args.Name.StartsWith("QRCoder,", StringComparison.Ordinal)) return null;
        using (var dll = App.GetManifestResourceStream("QRCoder.dll"))
        using (var mem = new MemoryStream())
        {
            if (dll == null) throw new InvalidDataException("缺少内置二维码组件，请重新下载 DroidDeck。");
            dll.CopyTo(mem);
            return Assembly.Load(mem.ToArray());
        }
    }

    public static void Install(string root)
    {
        InstallArchive("runtime.zip", root, true);
        InstallArchive("notices.zip", root, false);
    }

    private static void InstallArchive(string name, string root, bool runtime)
    {
        using (var zip = App.GetManifestResourceStream(name))
        {
            if (zip == null || (runtime && Digest(zip) != RuntimeDigest))
                throw new InvalidDataException("内置组件校验失败，请重新下载 DroidDeck。");
            zip.Position = 0;
            using (var archive = new ZipArchive(zip, ZipArchiveMode.Read))
            {
                foreach (var item in archive.Entries)
                {
                    if (String.IsNullOrEmpty(item.Name)) continue;
                    var parts = item.FullName.Replace('\\','/').Split('/');
                    var filename = parts[parts.Length - 1];
                    if (parts.Length > 2 || filename == "." || filename == ".." ||
                        filename.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 ||
                        (runtime && (parts.Length != 2 || parts[0] != RuntimeName)) ||
                        (!runtime && parts.Length == 2 && parts[0] != "notices"))
                        throw new InvalidDataException("内置文件路径无效。");
                    string dir = parts.Length == 1 ? root : Path.Combine(root, parts[0]);
                    CheckFolder(dir);
                    string path = Path.Combine(dir, filename);
                    if (File.Exists(path))
                    {
                        if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
                            throw new IOException("组件路径包含文件链接，无法启动。");
                        using (var file = File.OpenRead(path))
                        using (var source = item.Open())
                            if (file.Length == item.Length && Digest(file) == Digest(source)) continue;
                    }
                    string tmp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
                    PartialRecycle pending = null;
                    try
                    {
                        using (var src = item.Open())
                        using (var dst = new FileStream(tmp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                        {
                            pending = new PartialRecycle(dst);
                            src.CopyTo(dst);
                        }
                        if (File.Exists(path)) File.Replace(tmp, path, null);
                        else File.Move(tmp, path);
                    }
                    catch
                    {
                        if (pending != null) pending.TryMove(PartialRecycle.Move);
                        throw;
                    }
                }
            }
        }
    }
}
