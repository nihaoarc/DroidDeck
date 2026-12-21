using System;

// No adb processes or LAN access. All addresses are documentation examples.
internal static class PhoneLinkTests
{
    private static void Check(bool value, string name)
    {
        if (!value) throw new InvalidOperationException("Failed: " + name);
    }

    internal static void Run()
    {
        string id = "adb-demo-random._adb-tls-connect._tcp";
        string ep = "192.0.2.5:37121";
        string list = "List of devices attached\r\n" +
            "USB12345 device product:usb model:Phone\r\nemulator-5554 device model:Emulator\r\n" +
            "adb-other._adb-tls-connect._tcp offline\r\n192.0.2.2:40000 unauthorized\r\n" +
            "127.0.0.1:5555 device model:Local\r\n" +
            id + "\tdevice product:test model:Test_Phone transport_id:3\r\n" +
            id + "\tdevice model:Test_Phone\r\n" +
            "adb-bad;other._adb-tls-connect._tcp device model:Example\r\n";
        var phones = PhoneLink.Devices(list);
        Check(phones.Count == 1 && phones[0].Serial == id && phones[0].Label.Contains("Test Phone"),
            "only distinct online wireless devices");
        phones = PhoneLink.Devices(list + ep + " device model:Other");
        Check(phones.Count == 2, "multiple phones");
        Check(PhoneLink.IsEndpoint(ep), "IPv4 and port");
        foreach (string invalid in new[] { null, "", "host:80", "192.0.2.5:0", "192.0.2.5:65536",
            "300.0.0.1:111", "127.0.0.1:444", "192.0.2.5:123 -s foo", "192.0.2.5:123\n" })
            Check(!PhoneLink.IsEndpoint(invalid), "invalid endpoint");
        string instance = "studio-DemoName12";
        string pair = "192.0.2.3:43000";
        string services = "List of discovered mdns services\n" +
            "studio-other\t_adb-tls-pairing._tcp.\t192.0.2.8:44001\r\n" +
            instance + "\t_adb-tls-pairing._tcp.\t" + pair + "\r\n" +
            "adb-demo-random   _adb-tls-connect._tcp   192.0.2.3:32123\n";
        Check(PhoneLink.PairAddress(services, instance) == pair, "exact QR service");
        Check(PhoneLink.PairAddress(services + instance + " _adb-tls-pairing._tcp 192.0.2.4:43000",
            instance) == null, "conflicting QR service");
        Check(PhoneLink.MatchDevice(phones, services, pair, true) == id, "different pairing port");
        Check(PhoneLink.MatchDevice(phones, services, pair, false) == null, "manual connect checks port");
        Check(PhoneLink.MatchDevice(phones, services, ep, false) == ep, "manual exact match");
        Check(PhoneLink.MatchDevice(phones, services, "192.0.2.8:44001", true) == null, "no unrelated phone");
        Check(PhoneLink.MatchDevice(phones, "", pair, true) == null, "do not guess without discovery");
    }
}
