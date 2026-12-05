using System.Runtime.InteropServices;

namespace VkDriver.App.Services;

public sealed record WindowsMouseSettingsState(
    int PointerSpeed,
    bool EnhancePrecision,
    int ScrollLines,
    int DoubleClickMs);

/// <summary>
/// Applies the Windows pointer settings exposed by the original mouse driver.
/// These values belong to Windows rather than the receiver firmware.
/// </summary>
public static class WindowsMouseSettings
{
    private const uint SpiGetMouse = 0x0003;
    private const uint SpiSetMouse = 0x0004;
    private const uint SpiGetDoubleClickTime = 0x0020;
    private const uint SpiSetDoubleClickTime = 0x0021;
    private const uint SpiGetWheelScrollLines = 0x0068;
    private const uint SpiSetWheelScrollLines = 0x0069;
    private const uint SpiGetMouseSpeed = 0x0070;
    private const uint SpiSetMouseSpeed = 0x0071;
    private const uint SpifUpdateIniFile = 0x01;
    private const uint SpifSendChange = 0x02;

    public static WindowsMouseSettingsState Read()
    {
        var speed = 10u;
        SystemParametersInfoUInt(SpiGetMouseSpeed, 0, out speed, 0);

        var scrollLines = 3u;
        SystemParametersInfoUInt(SpiGetWheelScrollLines, 0, out scrollLines, 0);

        var doubleClick = 500u;
        SystemParametersInfoUInt(SpiGetDoubleClickTime, 0, out doubleClick, 0);

        var mouse = new int[3];
        SystemParametersInfoIntArray(SpiGetMouse, 0, mouse, 0);
        return new WindowsMouseSettingsState(
            Math.Clamp((int)speed, 1, 20),
            mouse[2] != 0,
            scrollLines == uint.MaxValue ? 10 : Math.Clamp((int)scrollLines, 1, 10),
            Math.Clamp((int)doubleClick, 200, 900));
    }

    public static void Apply(WindowsMouseSettingsState settings)
    {
        var flags = SpifUpdateIniFile | SpifSendChange;
        var speed = (uint)Math.Clamp(settings.PointerSpeed, 1, 20);
        var scrollLines = (uint)Math.Clamp(settings.ScrollLines, 1, 10);
        var doubleClick = (uint)Math.Clamp(settings.DoubleClickMs, 200, 900);
        var mouse = new int[3];
        SystemParametersInfoIntArray(SpiGetMouse, 0, mouse, 0);
        mouse[2] = settings.EnhancePrecision ? 1 : 0;

        SystemParametersInfoUInt(SpiSetMouseSpeed, speed, IntPtr.Zero, flags);
        SystemParametersInfoUInt(SpiSetWheelScrollLines, scrollLines, IntPtr.Zero, flags);
        SystemParametersInfoUInt(SpiSetDoubleClickTime, doubleClick, IntPtr.Zero, flags);
        SystemParametersInfoIntArray(SpiSetMouse, 0, mouse, flags);
    }

    [DllImport("user32.dll", EntryPoint = "SystemParametersInfoW", SetLastError = true)]
    private static extern bool SystemParametersInfoUInt(
        uint action,
        uint parameter,
        out uint value,
        uint flags);

    [DllImport("user32.dll", EntryPoint = "SystemParametersInfoW", SetLastError = true)]
    private static extern bool SystemParametersInfoUInt(
        uint action,
        uint parameter,
        IntPtr value,
        uint flags);

    [DllImport("user32.dll", EntryPoint = "SystemParametersInfoW", SetLastError = true)]
    private static extern bool SystemParametersInfoIntArray(
        uint action,
        uint parameter,
        int[] value,
        uint flags);
}
