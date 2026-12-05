using VkDriver.App.Devices;
using VkDriver.Core.Devices;

namespace VkDriver.App.Services;

public sealed record ScreenClockSyncStatus(
    string DeviceId,
    bool Enabled,
    int IntervalMinutes,
    bool IsSynchronizing,
    DateTimeOffset? LastAttemptAt,
    DateTimeOffset? LastSuccessAt,
    DateTimeOffset? NextSyncAt,
    string? LastTrigger,
    string? LastError);

/// <summary>
/// Keeps the selected screen clock synchronized while the application is open.
/// The service is independent of page lifetime and keeps the existing provider
/// screen-command gate as the transport-level serialization point.
/// </summary>
public sealed class ScreenClockAutoSyncService : IDisposable
{
    private static readonly TimeSpan PollInterval = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan DueTolerance = TimeSpan.FromSeconds(2);
    private const long MaximumLogBytes = 2 * 1024 * 1024;

    private readonly DeviceRegistry _devices;
    private readonly ApplicationProfileManager? _applicationProfiles;
    private readonly object _gate = new();
    private readonly Dictionary<string, DateTimeOffset> _lastAttempts = [];
    private readonly Dictionary<string, ScreenClockSyncStatus> _statuses = [];
    private Timer? _timer;
    private int _tickActive;
    private int _disposed;

    public ScreenClockAutoSyncService(
        DeviceRegistry devices,
        ApplicationProfileManager? applicationProfiles = null)
    {
        _devices = devices;
        _applicationProfiles = applicationProfiles;
    }

    public event EventHandler<ScreenClockSyncStatus>? StatusChanged;

    public void Start()
    {
        if (Volatile.Read(ref _disposed) != 0 || _timer != null) return;
        _devices.CurrentChanged += Devices_CurrentChanged;
        if (_applicationProfiles != null)
            _applicationProfiles.ProfileTriggered += ApplicationProfiles_ProfileTriggered;
        AppendLog("service started");
        _timer = new Timer(_ => _ = TickAsync(), null, TimeSpan.Zero, PollInterval);
    }

    public void RefreshSchedule(bool syncImmediately = false)
    {
        if (Volatile.Read(ref _disposed) != 0) return;
        var deviceId = _devices.Current?.Model.Id;
        if (syncImmediately && deviceId != null)
        {
            lock (_gate)
                _lastAttempts.Remove(deviceId);
        }
        AppendLog(
            $"schedule refresh device={deviceId ?? "none"} " +
            $"syncImmediately={syncImmediately}");
        _ = TickAsync();
    }

    public void RecordManualSync(string deviceId)
    {
        if (Volatile.Read(ref _disposed) != 0 || string.IsNullOrWhiteSpace(deviceId))
            return;

        var settings = GetSettings(deviceId);
        var interval = Math.Clamp(settings.IntervalMinutes, 1, 1440);
        var now = DateTimeOffset.Now;
        ScreenClockSyncStatus status;
        lock (_gate)
        {
            _lastAttempts[deviceId] = now;
            var previous = GetStatusLocked(deviceId, settings.Enabled, interval);
            status = previous with
            {
                Enabled = settings.Enabled,
                IntervalMinutes = interval,
                IsSynchronizing = false,
                LastAttemptAt = now,
                LastSuccessAt = now,
                NextSyncAt = now.AddMinutes(interval),
                LastTrigger = "手动",
                LastError = null,
            };
            _statuses[deviceId] = status;
        }
        AppendLog(
            $"sync device={deviceId} trigger=manual result=success " +
            $"intervalMinutes={interval} next={status.NextSyncAt:O}");
        RaiseStatusChanged(status);
    }

    public ScreenClockSyncStatus GetStatus(string deviceId)
    {
        var settings = GetSettings(deviceId);
        lock (_gate)
        {
            return GetStatusLocked(
                deviceId,
                settings.Enabled,
                Math.Clamp(settings.IntervalMinutes, 1, 1440));
        }
    }

    private void ApplicationProfiles_ProfileTriggered(
        object? sender,
        ApplicationProfileTriggeredEventArgs e)
    {
        if (Volatile.Read(ref _disposed) != 0) return;
        lock (_gate)
            _lastAttempts.Remove(e.DeviceId);
        AppendLog($"schedule refresh device={e.DeviceId} reason=application-profile");
        _ = TickAsync();
    }

    private void Devices_CurrentChanged(object? sender, EventArgs e) => _ = TickAsync();

    private async Task TickAsync()
    {
        if (Volatile.Read(ref _disposed) != 0) return;
        if (Interlocked.Exchange(ref _tickActive, 1) == 1) return;
        try
        {
            var tickDetails = new List<string>();
            foreach (var device in _devices.Devices)
            {
                if (device.Model.HasScreen != true ||
                    device is not IScreenClockProvider clockProvider)
                {
                    continue;
                }

                var deviceId = device.Model.Id;
                var settings = GetSettings(deviceId);
                var intervalMinutes = Math.Clamp(settings.IntervalMinutes, 1, 1440);
                var interval = TimeSpan.FromMinutes(intervalMinutes);
                var now = DateTimeOffset.Now;
                var shouldSynchronize = false;
                ScreenClockSyncStatus status;

                lock (_gate)
                {
                    var previous = GetStatusLocked(
                        deviceId,
                        settings.Enabled,
                        intervalMinutes);
                    if (!settings.Enabled)
                    {
                        status = previous with
                        {
                            Enabled = false,
                            IntervalMinutes = intervalMinutes,
                            IsSynchronizing = false,
                            NextSyncAt = null,
                        };
                        _statuses[deviceId] = status;
                        tickDetails.Add($"{deviceId}:disabled");
                    }
                    else if (_lastAttempts.TryGetValue(deviceId, out var lastAttempt) &&
                             now + DueTolerance < lastAttempt.Add(interval))
                    {
                        status = previous with
                        {
                            Enabled = true,
                            IntervalMinutes = intervalMinutes,
                            IsSynchronizing = false,
                            NextSyncAt = lastAttempt.AddMinutes(intervalMinutes),
                        };
                        _statuses[deviceId] = status;
                        tickDetails.Add(
                            $"{deviceId}:wait next={status.NextSyncAt:HH:mm:ss}");
                    }
                    else
                    {
                        _lastAttempts[deviceId] = now;
                        status = previous with
                        {
                            Enabled = true,
                            IntervalMinutes = intervalMinutes,
                            IsSynchronizing = true,
                            LastAttemptAt = now,
                            NextSyncAt = null,
                            LastTrigger = "自动",
                            LastError = null,
                        };
                        _statuses[deviceId] = status;
                        shouldSynchronize = true;
                        tickDetails.Add(
                            $"{deviceId}:sync-due interval={intervalMinutes}m");
                    }
                }

                RaiseStatusChanged(status);
                if (!shouldSynchronize) continue;

                AppendLog(
                    $"sync device={deviceId} trigger=automatic result=start " +
                    $"intervalMinutes={intervalMinutes}");
                var startedAt = DateTimeOffset.Now;
                try
                {
                    await clockProvider.SyncScreenClockAsync();
                    var completedAt = DateTimeOffset.Now;
                    lock (_gate)
                    {
                        status = status with
                        {
                            IsSynchronizing = false,
                            LastSuccessAt = completedAt,
                            NextSyncAt = completedAt.AddMinutes(intervalMinutes),
                            LastError = null,
                        };
                        _statuses[deviceId] = status;
                    }
                    AppendLog(
                        $"sync device={deviceId} trigger=automatic result=success " +
                        $"elapsedMs={(completedAt - startedAt).TotalMilliseconds:F0} " +
                        $"next={status.NextSyncAt:O}");
                }
                catch (Exception ex)
                {
                    var completedAt = DateTimeOffset.Now;
                    lock (_gate)
                    {
                        status = status with
                        {
                            IsSynchronizing = false,
                            NextSyncAt = completedAt.AddMinutes(intervalMinutes),
                            LastError = ex.Message,
                        };
                        _statuses[deviceId] = status;
                    }
                    AppendLog(
                        $"sync device={deviceId} trigger=automatic result=failed " +
                        $"next={status.NextSyncAt:O} error={ex}");
                }
                RaiseStatusChanged(status);
            }

            if (tickDetails.Count > 0)
                AppendLog($"tick {string.Join(" | ", tickDetails)}");
        }
        finally
        {
            Interlocked.Exchange(ref _tickActive, 0);
        }
    }

    private (bool Enabled, int IntervalMinutes) GetSettings(string deviceId) =>
        _applicationProfiles?.GetAutoClockSettingsForHardware(deviceId)
        ?? DevicePreferencesStore.GetAutoClockSettings(deviceId);

    private ScreenClockSyncStatus GetStatusLocked(
        string deviceId,
        bool enabled,
        int intervalMinutes)
    {
        if (_statuses.TryGetValue(deviceId, out var status))
        {
            return status with
            {
                Enabled = enabled,
                IntervalMinutes = intervalMinutes,
            };
        }
        return new ScreenClockSyncStatus(
            deviceId,
            enabled,
            intervalMinutes,
            IsSynchronizing: false,
            LastAttemptAt: null,
            LastSuccessAt: null,
            NextSyncAt: null,
            LastTrigger: null,
            LastError: null);
    }

    private void RaiseStatusChanged(ScreenClockSyncStatus status) =>
        StatusChanged?.Invoke(this, status);

    private static void AppendLog(string message)
    {
        try
        {
            var path = Path.Combine(Path.GetTempPath(), "vkdriver-clock-sync.log");
            if (File.Exists(path) && new FileInfo(path).Length > MaximumLogBytes)
                File.Move(path, path + ".1", overwrite: true);
            File.AppendAllText(
                path,
                $"{DateTimeOffset.Now:O} {message}{Environment.NewLine}");
        }
        catch
        {
        }
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
        _devices.CurrentChanged -= Devices_CurrentChanged;
        if (_applicationProfiles != null)
            _applicationProfiles.ProfileTriggered -= ApplicationProfiles_ProfileTriggered;
        _timer?.Dispose();
        _timer = null;
        AppendLog("service disposed");
        lock (_gate)
        {
            _lastAttempts.Clear();
            _statuses.Clear();
        }
    }
}
