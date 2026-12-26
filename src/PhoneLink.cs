using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Tasks;

public static class PhoneLink
{
    private static readonly object Gate = new object();
    private const string ConnectSuffix = "._adb-tls-connect._tcp";
    private const string HostPort = @"(?:[0-9]{1,3}\.){3}[0-9]{1,3}:[1-9][0-9]{0,4}";
    private const string MdnsId = @"adb-[a-zA-Z0-9_.-]{1,59}\._adb-tls-connect\._tcp\.?";
    private static readonly Regex Wireless = new Regex(
        @"^(?<id>" + MdnsId + "|" + HostPort +
        @")[ \t]+device(?=[ \t\r\n]|\z)(?<meta>[^\r\n]*)", RegexOptions.Multiline);
    private static readonly Regex Service = new Regex(
        @"^(?<name>[a-zA-Z0-9_.-]{1,63})[ \t]+_adb-tls-(?<type>connect|pairing)\._tcp\.?[ \t]+(?<ep>" +
        HostPort + @")[ \t]*\r?$", RegexOptions.Multiline);

    internal sealed class Device
    {
        internal string Serial, Label;
        internal string Endpoint;
        public override string ToString() { return Label; }
    }

    private static string Run(string args, string input, int timeout, Func<bool> expired = null)
    {
        try
        {
            var exe = Path.Combine(Program.Bin, "adb.exe");
            var info = new ProcessStartInfo(exe, args) {
                WorkingDirectory = Program.Bin,
                UseShellExecute = false, CreateNoWindow = true, WindowStyle = ProcessWindowStyle.Hidden,
                RedirectStandardInput = input != null, RedirectStandardOutput = true, RedirectStandardError = true,
                StandardOutputEncoding = Encoding.UTF8, StandardErrorEncoding = Encoding.UTF8
            };
            // Keep clients on this workstation's adb server.
            info.EnvironmentVariables.Remove("ADB_SERVER_SOCKET");
            info.EnvironmentVariables.Remove("ANDROID_ADB_SERVER_ADDRESS");
            info.EnvironmentVariables.Remove("ANDROID_ADB_SERVER_PORT");
            if (expired != null && expired()) return "ADB timeout";
            using (var p = Process.Start(info))
            {
                if (p == null) return "";
                var output = p.StandardOutput.ReadToEndAsync();
                var error = p.StandardError.ReadToEndAsync();
                if (input != null)
                {
                    p.StandardInput.Write(input + "\n");
                    p.StandardInput.Close();
                }
                if (expired != null)
                {
                    while (!expired() && !p.WaitForExit(50)) { }
                    timeout = 0;
                }
                if (!p.WaitForExit(timeout))
                {
                    try { p.Kill(); } catch { }
                    return "ADB timeout";
                }
                if (!Task.WaitAll(new Task[] { output, error }, 700)) return "ADB timeout";
                return (output.Result + "\n" + error.Result).Trim();
            }
        }
        catch (Exception ex) { return input == null ? "ADB: " + ex.Message : ""; }
    }

    // The viewer has its own ordered queue and deadline. Never wait on discovery.
    internal static string Navigate(string args, Func<bool> expired)
    {
        return Run(args, null, 0, expired);
    }

    public static string Adb(string args)
    {
        lock (Gate) return Run(args, null, 4500);
    }

    // ADB serials are later passed as one command-line argument. Only keep
    // recognized wireless transports, never a raw line from devices or mDNS.
    internal static bool IsEndpoint(string endpoint)
    {
        if (String.IsNullOrEmpty(endpoint) || !Regex.IsMatch(endpoint, @"\A" + HostPort + @"\z")) return false;
        string[] parts = endpoint.Split(':');
        IPAddress ip;
        if (!IPAddress.TryParse(parts[0], out ip) || ip.ToString() != parts[0]) return false;
        byte first = ip.GetAddressBytes()[0];
        return first != 0 && first != 127 && first < 224 && Int32.Parse(parts[1]) <= 65535;
    }

    // Addresses and ports can be reused by another device. Only a complete
    // wireless service instance can be used for unattended reconnection.
    internal static bool IsMdnsId(string serial)
    {
        return serial != null && Regex.IsMatch(serial, @"\A" + MdnsId + @"\z");
    }

    internal static List<Device> Devices(string list)
    {
        var found = new List<Device>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (Match match in Wireless.Matches(list))
        {
            string id = match.Groups["id"].Value;
            if ((!id.StartsWith("adb-", StringComparison.Ordinal) && !IsEndpoint(id)) || !seen.Add(id)) continue;
            var model = Regex.Match(match.Groups["meta"].Value, @"\bmodel:([a-zA-Z0-9_.-]{1,64})\b");
            string name = model.Success ? model.Groups[1].Value.Replace('_', ' ') : "Android";
            string detail = id.StartsWith("adb-", StringComparison.Ordinal)
                ? id.Substring(4, id.IndexOf(ConnectSuffix, StringComparison.Ordinal) - 4) : id;
            found.Add(new Device { Serial = id, Label = name + "  ·  " + detail });
        }
        return found;
    }

    internal static List<Device> Online()
    {
        // The ADB server discovers and reconnects previously paired phones.
        return MergeTransports(Devices(Adb("devices -l")),
            id => Run("-s " + id + " shell getprop ro.serialno", null, 1200));
    }

    // Resolve only mixed lists. A model, an IP address or an mDNS prefix
    // alone is not enough evidence for unattended selection. Never persist
    // identifiers, and keep ambiguous duplicates available for manual choice.
    internal static List<Device> MergeTransports(List<Device> devices, Func<string, string> identify)
    {
        if (!devices.Exists(d => IsEndpoint(d.Serial)) || !devices.Exists(d => IsMdnsId(d.Serial)))
            return devices;
        var serials = new string[devices.Count];
        Parallel.For(0, devices.Count, new ParallelOptions { MaxDegreeOfParallelism = 4 }, i => {
            string value = identify(devices[i].Serial);
            if (!String.IsNullOrEmpty(value) && Regex.IsMatch(value, @"\A[A-Za-z0-9_.-]{4,64}\z") &&
                !Regex.IsMatch(value, @"\A(?:unknown|null|none|0+|1234567890(?:abcdef)?|0123456789abcdef)\z",
                    RegexOptions.IgnoreCase | RegexOptions.CultureInvariant))
                serials[i] = value;
        });
        var merged = new List<Device>();
        for (int i = 0; i < devices.Count; i++)
        {
            var device = devices[i];
            int other = -1;
            if (serials[i] != null)
                for (int j = 0; j < devices.Count; j++)
                {
                    if (i == j || serials[i] != serials[j]) continue;
                    if (other >= 0) { other = -1; break; }
                    other = j;
                }
            if (other >= 0 && IsEndpoint(device.Serial) != IsEndpoint(devices[other].Serial))
            {
                if (IsEndpoint(device.Serial)) continue;
                device = new Device { Serial = device.Serial, Label = device.Label, Endpoint = devices[other].Serial };
            }
            merged.Add(device);
        }
        return merged;
    }

    public static string Find()
    {
        var devices = Online();
        return devices.Count == 1 ? devices[0].Serial : null;
    }

    internal static string PairAddress(string services, string instance)
    {
        string address = null;
        foreach (Match entry in Service.Matches(services))
        {
            if (entry.Groups["type"].Value != "pairing" || entry.Groups["name"].Value != instance) continue;
            string ep = entry.Groups["ep"].Value;
            if (!IsEndpoint(ep) || (address != null && address != ep)) return null;
            address = ep;
        }
        return address;
    }

    // Pairing and debugging use separate ports. Never guess by taking an
    // unrelated online phone while waiting for the chosen phone to appear.
    internal static string MatchDevice(List<Device> devices, string services, string endpoint, bool paired)
    {
        string host = endpoint.Split(':')[0] + ":";
        var ids = new HashSet<string>(StringComparer.Ordinal);
        foreach (Match entry in Service.Matches(services))
        {
            string ep = entry.Groups["ep"].Value;
            if (entry.Groups["type"].Value != "connect" || !IsEndpoint(ep)) continue;
            if (paired ? ep.StartsWith(host, StringComparison.Ordinal) : ep == endpoint)
                ids.Add(entry.Groups["name"].Value + ConnectSuffix);
        }
        string selected = null;
        foreach (var device in devices)
        {
            string id = device.Serial;
            string address = device.Endpoint ?? id;
            if (!(paired ? address.StartsWith(host, StringComparison.Ordinal) : address == endpoint)
                && !ids.Contains(id.TrimEnd('.'))) continue;
            if (selected != null && selected != id) return null;
            selected = id;
        }
        return selected;
    }

    internal static string Connect(string endpoint)
    {
        if (!IsEndpoint(endpoint)) return null;
        lock (Gate)
        {
            Run("connect " + endpoint, null, 4500);
            var devices = Online();
            var exact = devices.Find(d => d.Serial == endpoint || d.Endpoint == endpoint);
            if (exact != null) return exact.Serial;
            return MatchDevice(devices, Adb("mdns services"), endpoint, false);
        }
    }

    internal static string FindPaired(string endpoint)
    {
        if (!IsEndpoint(endpoint)) return null;
        lock (Gate) return MatchDevice(Online(), Adb("mdns services"), endpoint, true);
    }

    internal static bool Pair(string endpoint, string secret)
    {
        if (!IsEndpoint(endpoint) || secret == null ||
            !Regex.IsMatch(secret, @"\A(?:[0-9]{6}|[A-Za-z0-9]{16})\z")) return false;
        // Only stdin carries the pairing secret. Do not log it or persist it.
        lock (Gate)
            return Run("pair " + endpoint, secret, 9000)
                .IndexOf("Successfully paired to", StringComparison.OrdinalIgnoreCase) >= 0;
    }
}
