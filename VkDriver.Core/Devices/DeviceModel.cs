namespace VkDriver.Core.Devices;

public enum DeviceKind { Mouse, Keyboard, Dongle }

public enum ConnectionKind { Usb, Wireless24G, Bluetooth }

public enum ScreenMode { Clock, Image, Gif, Monitor, Canvas, Off }

/// <summary>Static catalog entry for a supported product.</summary>
public sealed record DeviceModel(
    string Id,
    string DisplayName,
    DeviceKind Kind,
    ushort VendorId,
    (ushort Usb, ushort Wireless) ProductIds,
    int DpiSlots,
    int[] ReportRates,
    bool HasScreen,
    (int W, int H)? ScreenSize,
    string Protocol)
{
    public int DeviceId { get; init; }
    public int Layers { get; init; } = 1;
    public bool Magnetic { get; init; }
    public bool HasKnob { get; init; }
    public int KeyCount { get; init; }
    public int MaxDpi { get; init; } = 26000;
    public string InternalName { get; init; } = "";
    public string ScreenRgb { get; init; } = "16";
    public int ScreenMemorySize { get; init; }
    public IReadOnlyList<(ushort VendorId, ushort ProductId, ConnectionKind Connection)> AdditionalInterfaces { get; init; } = [];

    public static readonly DeviceModel M5Pro = new(
        "m5pro", "M5 Pro", DeviceKind.Mouse, 0x374A, (0xA328, 0xA329),
        DpiSlots: 6, ReportRates: [125, 250, 500, 1000, 2000, 4000, 8000],
        HasScreen: true, ScreenSize: (160, 80), Protocol: "ry6608")
    {
        DeviceId = 3846,
        InternalName = "dangle_ry6608_g11yjzc68_3950_8k_8k",
        ScreenRgb = "16",
        ScreenMemorySize = 5,
        MaxDpi = 42000,
    };

    // MAG75 Max: 79-key magnetic keyboard behind the VALKYRIE 2.4G receiver.
    // The receiver exposes usagePage 0xFFFF/usage 2, the same vendor channel
    // as the M5 Pro dongle, so it uses the same forwarding protocol.
    public static readonly DeviceModel Mag75Max = new(
        "mag75max", "MAG75 Max", DeviceKind.Keyboard, 0x374A, (0x5030, 0xA223),
        DpiSlots: 0, ReportRates: [125, 250, 500, 1000, 2000, 4000, 8000],
        HasScreen: false, ScreenSize: null, Protocol: "ry5088")
    {
        DeviceId = 2398,
        Layers = 4,
        Magnetic = true,
        HasKnob = true,
        KeyCount = 79,
        InternalName = "ry5088_fq_x78_3m_8k_8k",
        AdditionalInterfaces = [(0x3151, 0x5030, ConnectionKind.Usb)],
    };

    public static readonly DeviceModel M2Pro = new(
        "m2pro", "M2 Pro", DeviceKind.Mouse, 0x374A, (0xA307, 0xA308),
        DpiSlots: 6, ReportRates: [125, 250, 500, 1000, 2000, 4000, 8000],
        HasScreen: true, ScreenSize: (128, 128), Protocol: "legacy64")
    {
        DeviceId = 101,
        InternalName = "mouse-g3",
        ScreenRgb = "16",
        ScreenMemorySize = 5,
        MaxDpi = 42000,
    };

    public static readonly DeviceModel M2 = new(
        "m2", "M2", DeviceKind.Mouse, 0x374A, (0xA304, 0xA305),
        DpiSlots: 8, ReportRates: [125, 250, 500, 1000],
        HasScreen: false, ScreenSize: null, Protocol: "legacy64");

    public static readonly DeviceModel M1Pro = new(
        "m1pro", "M1 Pro", DeviceKind.Mouse, 0x374A, (0xA301, 0xA302),
        DpiSlots: 8, ReportRates: [125, 250, 500, 1000],
        HasScreen: false, ScreenSize: null, Protocol: "legacy64");

    public static readonly DeviceModel M3 = new(
        "m3", "M3", DeviceKind.Mouse, 0x374A, (0xA312, 0xA313),
        DpiSlots: 8, ReportRates: [125, 250, 500, 1000],
        HasScreen: false, ScreenSize: null, Protocol: "legacy64");

    public static readonly DeviceModel M3Pro = new(
        "m3pro", "M3 Pro", DeviceKind.Mouse, 0x374A, (0xA315, 0xA316),
        DpiSlots: 8, ReportRates: [125, 250, 500, 1000],
        HasScreen: false, ScreenSize: null, Protocol: "legacy64");

    public static readonly IReadOnlyList<DeviceModel> All =
    [
        M5Pro, Mag75Max, M2Pro, M2, M1Pro, M3, M3Pro,
    ];

    public IEnumerable<(ushort VendorId, ushort ProductId, ConnectionKind Connection)> Interfaces
    {
        get
        {
            yield return (VendorId, ProductIds.Usb, ConnectionKind.Usb);
            yield return (VendorId, ProductIds.Wireless, ConnectionKind.Wireless24G);
            foreach (var additional in AdditionalInterfaces)
                yield return additional;
        }
    }

    public bool MatchesId(ushort vid, ushort pid) =>
        Interfaces.Any(item => item.VendorId == vid && item.ProductId == pid);

    public static DeviceModel? FromIds(ushort vid, ushort pid) =>
        All.FirstOrDefault(m => m.MatchesId(vid, pid));
}
