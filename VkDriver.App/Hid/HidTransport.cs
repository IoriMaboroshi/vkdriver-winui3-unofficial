using System.IO;
using System.Runtime.InteropServices.WindowsRuntime;
using Windows.Devices.Enumeration;
using Windows.Devices.HumanInterfaceDevice;
using Windows.Storage;
using Windows.Storage.Streams;

namespace VkDriver.App.Hid;

/// <summary>
/// Thin wrapper over WinRT HidDevice. One transport per HID interface; a
/// physical device may expose several collections.
/// </summary>
public sealed class HidTransport : IDisposable
{
    private readonly HidDevice _device;

    private HidTransport(HidDevice device, string id)
    {
        _device = device;
        Id = id;
        VendorId = device.VendorId;
        ProductId = device.ProductId;
        UsagePage = device.UsagePage;
    }

    public string Id { get; }
    public ushort VendorId { get; }
    public ushort ProductId { get; }
    public ushort UsagePage { get; }

    public static async Task<HidTransport?> OpenAsync(string deviceId)
    {
        var d = await HidDevice.FromIdAsync(deviceId, FileAccessMode.ReadWrite);
        return d == null ? null : new HidTransport(d, deviceId);
    }

    public async Task<bool> SendFeatureAsync(byte[] report, CancellationToken ct = default)
    {
        var r = _device.CreateFeatureReport();
        r.Data = ToBuffer(report, (int)r.Data.Length);
        var written = await _device.SendFeatureReportAsync(r).AsTask(ct);
        return written > 0;
    }

    public async Task<byte[]> GetFeatureAsync(byte reportId, CancellationToken ct = default)
    {
        var r = await _device.GetFeatureReportAsync(reportId).AsTask(ct);
        return CopyFrom(r.Data);
    }

    public async Task<bool> SendOutputAsync(byte[] report, CancellationToken ct = default)
    {
        var r = _device.CreateOutputReport();
        r.Data = ToBuffer(report, (int)r.Data.Length);
        var written = await _device.SendOutputReportAsync(r).AsTask(ct);
        return written > 0;
    }

    public bool WriteOutput(byte[] report)
    {
        try
        {
            var r = _device.CreateOutputReport();
            r.Data = ToBuffer(report, (int)r.Data.Length);
            var written = _device.SendOutputReportAsync(r).AsTask().GetAwaiter().GetResult();
            return written > 0;
        }
        catch { return false; }
    }

    public void Dispose() => _device.Dispose();

    private static IBuffer ToBuffer(byte[] src, int len)
    {
        var arr = new byte[len];
        Array.Copy(src, arr, Math.Min(src.Length, len));
        return arr.AsBuffer();
    }

    private static byte[] CopyFrom(IBuffer src)
    {
        var arr = new byte[src.Length];
        using var r = DataReader.FromBuffer(src);
        r.ReadBytes(arr);
        return arr;
    }
}
