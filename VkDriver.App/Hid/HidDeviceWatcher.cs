using Windows.Devices.Enumeration;
using Windows.Devices.HumanInterfaceDevice;
using Windows.Storage;
using VkDriver.Core.Devices;

namespace VkDriver.App.Hid;

public sealed record HidDeviceFound(DeviceModel Model, string DeviceId);
public sealed record HidDeviceBusy(DeviceModel Model, string DeviceId);

/// <summary>
/// Polls HID interfaces on an interval and surfaces catalog devices.
/// FindAllAsync + polling is used instead of DeviceWatcher because the watcher
/// does not deliver Added events reliably in an unpackaged WinUI app.
/// </summary>
public sealed class HidDeviceWatcher : IDisposable
{
    private const string HidClassAqs =
        "System.Devices.InterfaceClassGuid:=\"{4D1E55B2-F16F-11CF-88CB-001111000030}\"";

    private readonly HashSet<string> _seen = new();
    private readonly HashSet<string> _busy = new();
    private Timer? _timer;
    private int _scanning;

    public event EventHandler<HidDeviceFound>? DeviceMatched;
    public event EventHandler<HidDeviceBusy>? DeviceBusy;
    public event EventHandler<string>? DeviceRemoved;

    public void Start()
    {
        _timer?.Dispose();
        _timer = new Timer(async _ => await ScanAsync(), null, 0, 3000);
    }

    public void Stop()
    {
        _timer?.Dispose();
        _timer = null;
    }

    private async Task ScanAsync()
    {
        if (Interlocked.Exchange(ref _scanning, 1) == 1) return;
        try
        {
            var all = await DeviceInformation.FindAllAsync(HidClassAqs);
            Log($"scan: {all.Count} interfaces");
            var now = new HashSet<string>();
            var nowBusy = new HashSet<string>();

            foreach (var d in all)
            {
                if (!d.Id.Contains("VID_374A", StringComparison.OrdinalIgnoreCase)) continue;
                // Only the vendor interface (MI_02) carries the config protocol.
                if (!d.Id.Contains("&MI_02", StringComparison.OrdinalIgnoreCase)) continue;

                var (vid, pid) = ParseVidPid(d.Id);
                var model = DeviceModel.FromIds(vid, pid);
                Log($"  MI_02 vid={vid:X4} pid={pid} model={model?.Id ?? "none"} | known={string.Join(",", DeviceModel.All.Select(m => $"{m.Id}:{m.ProductIds.Usb:X4}/{m.ProductIds.Wireless:X4}"))}");
                if (model == null) continue;

                // One entry per physical device: key by PID, not interface id.
                var key = $"{model.Id}:{pid:X4}";

                var open = await TryOpenAsync(d.Id);
                Log($"    open={open}");
                if (open)
                {
                    now.Add(key);
                    if (_seen.Add(key))
                        DeviceMatched?.Invoke(this, new HidDeviceFound(model, d.Id));
                    _busy.Remove(key);
                }
                else
                {
                    nowBusy.Add(key);
                    if (_busy.Add(key))
                        DeviceBusy?.Invoke(this, new HidDeviceBusy(model, d.Id));
                    _seen.Remove(key);
                }
            }

            foreach (var gone in _seen.Where(k => !now.Contains(k)).ToList())
            {
                _seen.Remove(gone);
                DeviceRemoved?.Invoke(this, gone.Split(':')[0]);
            }
            foreach (var gone in _busy.Where(k => !nowBusy.Contains(k)).ToList())
                _busy.Remove(gone);
        }
        catch (Exception ex) { Log("scan error: " + ex); }
        finally { Interlocked.Exchange(ref _scanning, 0); }
    }

    private static void Log(string s)
    {
        try { System.IO.File.AppendAllText(System.IO.Path.Combine(System.IO.Path.GetTempPath(), "vkdriver-scan.log"), $"{DateTime.Now:HH:mm:ss.fff} {s}\n"); } catch { }
    }

    private static async Task<bool> TryOpenAsync(string id)
    {
        try
        {
            var h = await HidDevice.FromIdAsync(id, FileAccessMode.ReadWrite);
            if (h == null) return false;
            h.Dispose();
            return true;
        }
        catch { return false; }
    }

    private static (ushort vid, ushort pid) ParseVidPid(string instanceId)
    {
        return (ParseTag(instanceId, "VID_"), ParseTag(instanceId, "PID_"));
    }

    private static ushort ParseTag(string s, string tag)
    {
        var i = s.IndexOf(tag, StringComparison.OrdinalIgnoreCase);
        if (i < 0) return 0;
        var start = i + tag.Length;
        var end = start;
        while (end < s.Length && Uri.IsHexDigit(s[end])) end++;
        return ushort.TryParse(s.AsSpan(start, end - start), System.Globalization.NumberStyles.HexNumber, null, out var v) ? v : (ushort)0;
    }

    public void Dispose() => Stop();
}
