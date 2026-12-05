using VkDriver.Core.Devices;
using VkDriver.Core.Hid;

namespace VkDriver.App.Devices;

/// <summary>
/// Owns connected device providers. Surfaces only what is physically
/// present; no placeholder devices. Uses HidSharp for enumeration.
/// </summary>
public sealed class DeviceRegistry : IDisposable
{
    private readonly object _gate = new();
    private readonly Dictionary<string, IDeviceProvider> _devices = new();
    private readonly Dictionary<string, ConnectionKind> _connections = new();
    private readonly Dictionary<string, string> _busy = new();
    private IDeviceProvider? _current;
    private string? _restoreCurrentId;
    private Timer? _timer;
    private int _scanning;
    private int _disposed;

    public bool RequireExplicitSelection { get; set; } = true;

    public event EventHandler? DevicesChanged;
    public event EventHandler? CurrentChanged;

    public IReadOnlyList<IDeviceProvider> Devices
    {
        get
        {
            lock (_gate) return _devices.Values.ToList();
        }
    }

    public IReadOnlyList<(string Id, string Name)> BusyDevices
    {
        get
        {
            lock (_gate) return _busy.Select(kv => (kv.Key, kv.Value)).ToList();
        }
    }

    public IDeviceProvider? Current
    {
        get
        {
            lock (_gate) return _current;
        }
    }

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
        await Task.CompletedTask;
        if (Volatile.Read(ref _disposed) != 0) return;
        if (Interlocked.Exchange(ref _scanning, 1) == 1) return;
        try
        {
            var now = new HashSet<string>();
            var hidDevices = HidSharpTransport.List();
            foreach (var model in DeviceModel.All)
            {
                if (Volatile.Read(ref _disposed) != 0) return;
                IDeviceProvider? existing = null;
                lock (_gate)
                    _devices.TryGetValue(model.Id, out existing);

                var availableConnections = model.Interfaces
                    .Where(iface => hidDevices.Any(device =>
                        device.VendorID == iface.VendorId &&
                        device.ProductID == iface.ProductId &&
                        HidSharpTransport.IsVendorInterface(device, model)))
                    .Select(iface => iface.Connection)
                    .Distinct()
                    .ToList();
                var desiredConnection = ChoosePreferredConnection(availableConnections);

                if (existing != null)
                {
                    ConnectionKind? currentConnection;
                    bool wasCurrent;
                    lock (_gate)
                    {
                        _connections.TryGetValue(model.Id, out var value);
                        currentConnection = value;
                        wasCurrent = ReferenceEquals(_current, existing);
                    }

                    if (desiredConnection.HasValue && currentConnection == desiredConnection)
                    {
                        now.Add(model.Id);
                        lock (_gate) _busy.Remove(model.Id);
                        continue;
                    }

                    await RemoveAsync(model.Id);
                    if (wasCurrent && desiredConnection.HasValue)
                    {
                        lock (_gate) _restoreCurrentId = model.Id;
                    }
                }

                if (!desiredConnection.HasValue)
                {
                    lock (_gate)
                    {
                        if (_restoreCurrentId == model.Id) _restoreCurrentId = null;
                        _busy.Remove(model.Id);
                    }
                    continue;
                }

                var t = HidSharpTransport.Open(model, desiredConnection);
                if (t == null)
                {
                    // Distinguish "busy" (device present, in use) from "absent".
                    lock (_gate)
                        _busy[model.Id] = model.DisplayName;
                    continue;
                }

                IDeviceProvider? added = null;
                lock (_gate)
                {
                    now.Add(model.Id);
                    _busy.Remove(model.Id);

                    IDeviceProvider provider = model.Kind == DeviceKind.Keyboard
                        ? new Ry5088Provider(model, t)
                        : model.Protocol is "ry6608" or "legacy64"
                            ? new RongYuanProvider(model, t)
                            : new Ry5088Provider(model, t);
                    _devices[model.Id] = provider;
                    _connections[model.Id] = t.Connection;
                    if (!RequireExplicitSelection &&
                        (_current == null || _restoreCurrentId == model.Id))
                    {
                        _current = provider;
                        _restoreCurrentId = null;
                    }
                    // Prefer the device whose screen protocol is actually implemented.
                    if (!RequireExplicitSelection &&
                        provider is RongYuanProvider rp &&
                        rp.Model.HasScreen)
                        _current = provider;
                    added = provider;
                }

                if (Volatile.Read(ref _disposed) != 0)
                {
                    if (added != null)
                        added.DisconnectAsync().GetAwaiter().GetResult();
                    return;
                }
                if (added == null) continue;
                DevicesChanged?.Invoke(this, EventArgs.Empty);
                CurrentChanged?.Invoke(this, EventArgs.Empty);
            }

            List<string> gone;
            lock (_gate)
                gone = _devices.Keys.Where(k => !now.Contains(k)).ToList();
            foreach (var id in gone)
                Remove(id);
        }
        catch { }
        finally { Interlocked.Exchange(ref _scanning, 0); }
    }

    public void Select(string id)
    {
        var changed = false;
        lock (_gate)
        {
            _restoreCurrentId = null;
            if (_devices.TryGetValue(id, out var device) && !ReferenceEquals(device, _current))
            {
                _current = device;
                changed = true;
            }
        }
        if (changed)
        {
            if (Devices.FirstOrDefault(device => device.Model.Id == id) is { } selected)
                _ = WarmDeviceAsync(selected);
            CurrentChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    public void Remove(string id)
    {
        _ = RemoveAsync(id);
    }

    private async Task RemoveAsync(string id)
    {
        IDeviceProvider? provider = null;
        var removed = false;
        lock (_gate)
        {
            if (_devices.Remove(id, out provider))
            {
                removed = true;
                _connections.Remove(id);
                if (_current?.Model.Id == id) _current = _devices.Values.FirstOrDefault();
            }
        }
        if (removed)
        {
            if (provider != null) await provider.DisconnectAsync();
            DevicesChanged?.Invoke(this, EventArgs.Empty);
            CurrentChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    private static ConnectionKind? ChoosePreferredConnection(
        IReadOnlyCollection<ConnectionKind> available)
    {
        if (available.Contains(ConnectionKind.Usb)) return ConnectionKind.Usb;
        if (available.Contains(ConnectionKind.Wireless24G)) return ConnectionKind.Wireless24G;
        if (available.Contains(ConnectionKind.Bluetooth)) return ConnectionKind.Bluetooth;
        return null;
    }

    private static async Task WarmDeviceAsync(IDeviceProvider provider)
    {
        try
        {
            await Task.Yield();
            if (provider is IDeviceSummaryProvider summary)
                await summary.ReadSummaryAsync();
            else
                await provider.ReadStateAsync();
        }
        catch
        {
            // A preload is opportunistic. The owning page will surface a
            // retryable read failure if the device is asleep or busy.
        }
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
        Stop();
        IDeviceProvider[] providers;
        lock (_gate)
        {
            providers = _devices.Values.Distinct().ToArray();
            _devices.Clear();
            _connections.Clear();
            _busy.Clear();
            _current = null;
        }
        foreach (var provider in providers)
        {
            try { provider.DisconnectAsync().GetAwaiter().GetResult(); }
            catch { }
        }
    }
}
