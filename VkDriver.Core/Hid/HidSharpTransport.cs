using HidSharp;
using VkDriver.Core.Devices;

namespace VkDriver.Core.Hid;

public sealed record HidDeviceFound(DeviceModel Model, string DevicePath);

/// <summary>
/// HID access via HidSharp, the same library the vendor's own common_hid_rs
/// service uses. WinRT HidDevice cannot write to M5 Pro vendor interfaces.
/// </summary>
public sealed class HidSharpTransport : IDisposable
{
    private readonly HidStream? _stream;
    private readonly HidDevice _device;
    private readonly HidStream? _ackStream;
    private readonly HidStream? _vendorInput;
    private readonly int _vendorInputReportLength;
    private readonly bool _rawFeatureReport;
    private readonly Legacy64FeatureChannel? _legacy64Feature;
    private readonly object _vendorIoLock = new();

    private HidSharpTransport(
        HidDevice device,
        HidStream? stream,
        HidStream? ackStream,
        HidStream? vendorInput,
        string? vendorInputPath,
        int vendorInputReportLength,
        bool rawFeatureReport,
        Legacy64FeatureChannel? legacy64Feature,
        ConnectionKind connection)
    {
        _device = device;
        _stream = stream;
        _ackStream = ackStream;
        _vendorInput = vendorInput;
        VendorInputPath = vendorInputPath;
        _vendorInputReportLength = vendorInputReportLength;
        _rawFeatureReport = rawFeatureReport;
        _legacy64Feature = legacy64Feature;
        DevicePath = device.DevicePath;
        VendorId = device.VendorID;
        ProductId = device.ProductID;
        Connection = connection;
    }

    public string DevicePath { get; }
    public int VendorId { get; }
    public int ProductId { get; }
    public ConnectionKind Connection { get; }
    public int FeatureReportLength => _device.GetMaxFeatureReportLength();
    public int InputReportLength => _device.GetMaxInputReportLength();
    public bool HasVendorInput => _vendorInput != null;
    public string? VendorInputPath { get; }
    public string? LastVendorInputError { get; private set; }
    public string? LastLegacy64FeatureError => _legacy64Feature?.LastError;

    public static HidSharpTransport? Open(
        DeviceModel model,
        ConnectionKind? preferredConnection = null)
    {
        var list = DeviceList.Local;
        var interfaces = model.Interfaces
            .GroupBy(item => (item.VendorId, item.ProductId, item.Connection))
            .Select(group => group.First())
            .ToList();
        // Prefer the usage-2 vendor collection (the config channel); fall back
        // to any vendor collection for devices that only expose usage 1.
        var candidates = list.GetHidDevices()
            .SelectMany(device => interfaces
                .Where(item => device.VendorID == item.VendorId && device.ProductID == item.ProductId)
                .Select(item => (Device: device, Interface: item)))
            .Where(item => IsVendorInterface(item.Device, model))
            .ToList();
        if (preferredConnection.HasValue)
            candidates = candidates
                .Where(item => item.Interface.Connection == preferredConnection.Value)
                .ToList();
        var selected = candidates.FirstOrDefault(item =>
            HasUsage(item.Device, 2) && HasFeatureReport(item.Device));
        if (selected.Device == null)
            selected = candidates.FirstOrDefault(item => HasFeatureReport(item.Device));
        if (selected.Device == null)
            selected = candidates.FirstOrDefault(item => HasUsage(item.Device, 2));
        if (selected.Device == null)
            selected = candidates.FirstOrDefault();
        var dev = selected.Device;
        if (dev == null) return null;
        HidStream? stream = null;
        Legacy64FeatureChannel? legacy64Feature = null;
        if (model.Protocol == "legacy64")
        {
            legacy64Feature = Legacy64FeatureChannel.Open(dev.DevicePath, out _);
            if (legacy64Feature == null) return null;
        }
        else if (!dev.TryOpen(out stream))
        {
            return null;
        }

        // Mice dongles ACK on a second vendor collection (usage 1 on interface 1).
        HidStream? ack = null;
        if (model.Protocol == "ry6608")
        {
            try
            {
                var wireless = interfaces.FirstOrDefault(item => item.Connection == ConnectionKind.Wireless24G);
                var ackDev = list.GetHidDevices().FirstOrDefault(d =>
                    d.VendorID == wireless.VendorId && d.ProductID == wireless.ProductId
                    && d.DevicePath.Contains("&mi_01&col04", StringComparison.OrdinalIgnoreCase));
                ackDev?.TryOpen(out ack);
            }
            catch { }
        }

        HidStream? vendorInput = null;
        string? vendorInputPath = null;
        var vendorInputReportLength = 0;
        try
        {
            var vendorDevices = list.GetHidDevices()
                .Where(d =>
                    d.VendorID == selected.Interface.VendorId &&
                    d.ProductID == selected.Interface.ProductId)
                .Where(d => d.GetMaxInputReportLength() > 1 && HasVendorUsage(d, 1))
                .ToList();
            var vendorDev = vendorDevices.FirstOrDefault(d =>
                    d.DevicePath.Contains("&col05", StringComparison.OrdinalIgnoreCase))
                ?? vendorDevices.FirstOrDefault();
            if (vendorDev?.TryOpen(out vendorInput) == true)
            {
                vendorInputPath = vendorDev.DevicePath;
                vendorInputReportLength = vendorDev.GetMaxInputReportLength();
            }
        }
        catch { }

        return new HidSharpTransport(
            dev,
            stream,
            ack,
            vendorInput,
            vendorInputPath,
            vendorInputReportLength,
            model.Protocol == "legacy64",
            legacy64Feature,
            selected.Interface.Connection);
    }

    public static IReadOnlyList<HidDevice> List() => DeviceList.Local.GetHidDevices().ToList();

    /// <summary>
    /// The config channel is the vendor collection with usagePage 0xFF00-0xFFFF
    /// and usage 2 (confirmed via WebHID on M5 Pro). The usage-1 collection on
    /// the same interface is a different channel and ignores config writes.
    /// </summary>
    public static bool IsVendorInterface(HidDevice d, DeviceModel model)
    {
        try
        {
            var desc = d.GetReportDescriptor();
            return desc.DeviceItems.Any(item =>
                item.Usages.GetAllValues().Any(v => (v >> 16) >= 0xFF00));
        }
        catch
        {
            return false;
        }
    }

    private static bool HasUsage(HidDevice d, int usage)
    {
        try
        {
            return d.GetReportDescriptor().DeviceItems
                .Any(i => i.Usages.GetAllValues().Any(v => (v & 0xFFFF) == usage));
        }
        catch { return false; }
    }

    private static bool HasFeatureReport(HidDevice d)
    {
        try
        {
            return d.GetMaxFeatureReportLength() > 1;
        }
        catch
        {
            return false;
        }
    }

    private static bool HasVendorUsage(HidDevice d, int usage)
    {
        try
        {
            return d.GetReportDescriptor().DeviceItems
                .Any(item => item.Usages.GetAllValues()
                    .Any(value => (value >> 16) >= 0xFF00 && (value & 0xFFFF) == usage));
        }
        catch { return false; }
    }

    public bool Write(byte[] report)
    {
        if (_stream == null) return false;
        try
        {
            _stream.Write(report);
            return true;
        }
        catch { return false; }
    }

    public byte[] Read()
    {
        if (_stream == null) return [];
        try
        {
            var buf = new byte[_device.GetMaxInputReportLength()];
            var n = _stream.Read(buf);
            return n > 0 ? buf[..n] : [];
        }
        catch { return []; }
    }

    /// <summary>Read one input report with a bounded wait; empty on timeout.</summary>
    public byte[] ReadInput(int timeoutMs = 500)
    {
        if (_stream == null) return [];
        try
        {
            _stream.ReadTimeout = timeoutMs;
            var buf = new byte[_device.GetMaxInputReportLength()];
            var n = _stream.Read(buf);
            return n > 0 ? buf[..n] : [];
        }
        catch { return []; }
        finally { try { _stream.ReadTimeout = -1; } catch { } }
    }

    public byte[] ReadVendorInput(int timeoutMs = 500)
    {
        if (_vendorInput == null) return [];
        LastVendorInputError = null;
        try
        {
            lock (_vendorIoLock)
            {
                _vendorInput.ReadTimeout = timeoutMs;
                var buf = new byte[Math.Max(1, _vendorInputReportLength)];
                var n = _vendorInput.Read(buf);
                return n > 0 ? buf[..n] : [];
            }
        }
        catch (Exception ex)
        {
            LastVendorInputError = $"{ex.GetType().Name}: {ex.Message}";
            return [];
        }
        finally { try { _vendorInput.ReadTimeout = -1; } catch { } }
    }

    public bool WriteOutputReport(byte[] report)
    {
        if (_vendorInput == null) return false;
        try
        {
            lock (_vendorIoLock)
                _vendorInput.Write(report);
            return true;
        }
        catch
        {
            return false;
        }
    }

    public byte[] ExchangeOutputReport(byte[] report, int timeoutMs = 500)
    {
        if (_vendorInput == null) return [];
        LastVendorInputError = null;
        try
        {
            lock (_vendorIoLock)
            {
                _vendorInput.Write(report);
                Thread.Sleep(30);
                _vendorInput.ReadTimeout = timeoutMs;
                var buffer = new byte[Math.Max(1, _vendorInputReportLength)];
                var count = _vendorInput.Read(buffer);
                return count > 0 ? buffer[..count] : [];
            }
        }
        catch (Exception ex)
        {
            LastVendorInputError = $"{ex.GetType().Name}: {ex.Message}";
            return [];
        }
        finally
        {
            try { _vendorInput.ReadTimeout = -1; } catch { }
        }
    }

    /// <summary>Read one ACK report from the paired-device collection.</summary>
    public byte[] ReadAck(int timeoutMs = 400, int maxReportLength = 16)
    {
        if (_ackStream == null) return [];
        try
        {
            _ackStream.ReadTimeout = timeoutMs;
            var buf = new byte[Math.Max(1, maxReportLength)];
            var n = _ackStream.Read(buf);
            return n > 0 ? buf[..n] : [];
        }
        catch { return []; }
        finally { try { _ackStream.ReadTimeout = -1; } catch { } }
    }

    public byte[] GetFeature(byte reportId)
    {
        if (_stream == null) return [];
        try
        {
            var buf = new byte[_device.GetMaxFeatureReportLength()];
            if (_rawFeatureReport)
            {
                // The official legacy64 driver passes the 64-byte report
                // directly and uses its first byte as the command/report byte.
                buf[0] = reportId;
                _stream.GetFeature(buf);
                return buf;
            }

            buf[0] = reportId;
            _stream.GetFeature(buf);
            return buf.Length > 0 ? buf[1..] : buf;
        }
        catch { return []; }
    }

    public bool SetFeature(byte[] report)
    {
        if (_stream == null) return false;
        var wire = new byte[_device.GetMaxFeatureReportLength()];
        if (_rawFeatureReport)
        {
            Array.Copy(report, wire, Math.Min(report.Length, wire.Length));
            try { _stream.SetFeature(wire); return true; }
            catch { return false; }
        }

        // Other RongYuan channels include a separate report id at [0].
        wire[0] = 0;
        Array.Copy(report, 0, wire, 1, Math.Min(report.Length, wire.Length - 1));
        try { _stream.SetFeature(wire); return true; }
        catch { return false; }
    }

    public bool ExchangeLegacy64Feature(byte[] report, out byte[] response)
    {
        response = [];
        lock (_vendorIoLock)
            return _legacy64Feature?.Exchange(report, out response) == true;
    }

    public bool SetLegacy64Feature(byte[] report)
    {
        lock (_vendorIoLock)
            return _legacy64Feature?.SetFeature(report) == true;
    }

    public bool GetLegacy64Feature(byte[] request, out byte[] response)
    {
        response = [];
        lock (_vendorIoLock)
            return _legacy64Feature?.GetFeature(request, out response) == true;
    }

    public void Dispose()
    {
        try { _stream?.Dispose(); } catch { }
        try { _ackStream?.Dispose(); } catch { }
        try { _vendorInput?.Dispose(); } catch { }
        try { _legacy64Feature?.Dispose(); } catch { }
    }
}
