using System;
using System.Globalization;
using System.Text.RegularExpressions;

// One active display per session. Configure before constructing TouchBridge.
// The Android touch axes stay in the display's natural orientation during rotation.
public static class DeviceScreen
{
    public static int Width { get; private set; }
    public static int Height { get; private set; }

    public static bool Configure(string wmSizeOutput)
    {
        Width = Height = 0;
        if (String.IsNullOrWhiteSpace(wmSizeOutput)) return false;
        var sizes = Regex.Matches(wmSizeOutput,
            @"^[ \t]*(Physical|Override) size:[ \t]*(\d{2,4})[xX](\d{2,4})[ \t\r]*$",
            RegexOptions.Multiline | RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        if (sizes.Count == 0) return false;
        Match selected = sizes[0];
        foreach (Match m in sizes)
            if (m.Groups[1].Value.Equals("Override", StringComparison.OrdinalIgnoreCase))
                selected = m;
        int width, height;
        if (!Int32.TryParse(selected.Groups[2].Value, NumberStyles.None, CultureInfo.InvariantCulture, out width)
            || !Int32.TryParse(selected.Groups[3].Value, NumberStyles.None, CultureInfo.InvariantCulture, out height)
            || width < 64 || height < 64) return false;
        Width = width;
        Height = height;
        return true;
    }

    // Ratio of short to long edge. The joystick radius is specified in short-edge units.
    internal static double Aspect
    {
        get { return Width == 0 ? 1.0 : (double)Math.Min(Width, Height) / Math.Max(Width, Height); }
    }

    internal static bool Landscape(int angle)
    {
        return (angle & 1) == 0 ? Width > Height : Height > Width;
    }

    // A changed texture size may arrive slightly before the new Android rotation.
    // Preserve the reported angle when a square texture cannot resolve orientation.
    internal static int ResolveRotation(int rotation, int video)
    {
        if (rotation < 0 || rotation > 3) rotation = 0;
        int w = video / 10000, h = video % 10000;
        if (w == h || Width == Height || Landscape(rotation) == (w > h)) return rotation;
        return Landscape(0) == (w > h) ? 0 : 1;
    }
}
