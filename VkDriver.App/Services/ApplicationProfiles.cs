using System.Diagnostics;
using System.Text.Json;
using VkDriver.App.Devices;
using VkDriver.Core.Devices;

namespace VkDriver.App.Services;

public sealed class DeviceApplicationProfile
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string DisplayName { get; set; } = "";
    public string ExecutablePath { get; set; } = "";
    public string ExecutableName { get; set; } = "";
    public DeviceConfigurationSnapshot Configuration { get; set; } = new();
}

public sealed class DeviceConfigurationSnapshot
{
    public int SchemaVersion { get; set; } = 1;
    public PerformancePreferences Performance { get; set; } = new();
    public KeyboardPreferences Keyboard { get; set; } = new();
    public MagneticPreferences MagneticDraft { get; set; } = new();
    public MouseTuning Mouse { get; set; } = MouseTuning.Default;
    public DpiPreferences Dpi { get; set; } = new();
    public ScreenDesignSettings Screen { get; set; } = new();
    public Dictionary<string, string> KeyBindings { get; set; } = [];
    public List<Macro> Macros { get; set; } = [];
    public List<byte[]> ScreenFrames { get; set; } = [];
    public int ScreenWidth { get; set; }
    public int ScreenHeight { get; set; }
    public int ScreenFrameDelayMs { get; set; } = 100;
    public LightState? Light { get; set; }
    public Dictionary<int, PerKeyLightLayerConfiguration> PerKeyLightLayers { get; set; } = [];
    public List<AdvancedKeyDefinition> AdvancedBindings { get; set; } = [];
    public DeviceState? CapturedState { get; set; }

    public static DeviceConfigurationSnapshot FromPreferences(DevicePreferences source) => new()
    {
        Performance = Clone(source.Performance),
        Keyboard = Clone(source.Keyboard),
        MagneticDraft = Clone(source.MagneticDraft),
        Mouse = source.Mouse,
        Dpi = Clone(source.Dpi),
        Screen = source.Screen.Clone(),
        ScreenFrames = Clone(source.ScreenFrames),
        ScreenWidth = source.ScreenWidth,
        ScreenHeight = source.ScreenHeight,
        ScreenFrameDelayMs = source.ScreenFrameDelayMs,
        Light = source.Light,
        KeyBindings = new Dictionary<string, string>(source.KeyBindings, StringComparer.Ordinal),
        Macros = Clone(source.Macros),
    };

    public DevicePreferences ToPreferences() => new()
    {
        Performance = Clone(Performance),
        Keyboard = Clone(Keyboard),
        MagneticDraft = Clone(MagneticDraft),
        Mouse = Mouse,
        Dpi = Clone(Dpi),
        Screen = Screen.Clone(),
        ScreenFrames = Clone(ScreenFrames),
        ScreenWidth = ScreenWidth,
        ScreenHeight = ScreenHeight,
        ScreenFrameDelayMs = ScreenFrameDelayMs,
        Light = Light,
        KeyBindings = new Dictionary<string, string>(KeyBindings, StringComparer.Ordinal),
        Macros = Clone(Macros),
    };

    private static T Clone<T>(T value) =>
        JsonSerializer.Deserialize<T>(JsonSerializer.Serialize(value))
        ?? Activator.CreateInstance<T>();
}

public sealed class PerKeyLightLayerConfiguration
{
    public Dictionary<string, RgbColorValue> Colors { get; set; } =
        new(StringComparer.Ordinal);
    public int BrightnessPercent { get; set; } = 100;
    public int Speed { get; set; } = 3;
}

public sealed class RgbColorValue
{
    public byte R { get; set; }
    public byte G { get; set; }
    public byte B { get; set; }
}

public sealed record ApplicationProfileChoice(string Id, string Name, string Detail);

public sealed record ApplicationProfileTriggeredEventArgs(
    string DeviceId,
    DeviceApplicationProfile? Profile);

public sealed class ApplicationProfileManager : IDisposable
{
    public const string GlobalProfileId = "global";

    private readonly DeviceRegistry _devices;
    private readonly object _gate = new();
    private readonly Dictionary<string, string> _selectedProfileIds = [];
    private readonly Dictionary<string, string> _runningProfileIds = [];
    private readonly HashSet<string> _forceReapplyDeviceIds =
        new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _pendingGlobalRestoreDeviceIds =
        new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _connectedDeviceIds =
        new(StringComparer.OrdinalIgnoreCase);
    private Timer? _processTimer;
    private int _checking;
    private int _disposed;

    public ApplicationProfileManager(DeviceRegistry devices) => _devices = devices;

    public event EventHandler<ApplicationProfileTriggeredEventArgs>? ProfileTriggered;

    public void Start()
    {
        _processTimer?.Dispose();
        _processTimer = new Timer(
            _ => _ = CheckRunningApplicationsAsync(),
            null,
            TimeSpan.FromSeconds(1),
            TimeSpan.FromSeconds(2));
    }

    public IReadOnlyList<DeviceApplicationProfile> GetProfiles(string deviceId)
    {
        lock (_gate)
            return DevicePreferencesStore.Get(deviceId).ApplicationProfiles
                .OrderBy(profile => profile.DisplayName, StringComparer.CurrentCultureIgnoreCase)
                .ToList();
    }

    public string GetSelectedProfileId(string deviceId)
    {
        var profiles = GetProfiles(deviceId);
        lock (_gate)
        {
            if (_selectedProfileIds.TryGetValue(deviceId, out var id) &&
                profiles.Any(profile => profile.Id == id))
            {
                return id;
            }
        }
        return GlobalProfileId;
    }

    public DeviceApplicationProfile? GetSelectedProfile(string deviceId)
    {
        var id = GetSelectedProfileId(deviceId);
        return id == GlobalProfileId
            ? null
            : GetProfiles(deviceId).FirstOrDefault(profile => profile.Id == id);
    }

    public bool IsApplicationProfileActive(string deviceId) =>
        GetSelectedProfileId(deviceId) != GlobalProfileId;

    public bool ShouldWriteToDevice(string deviceId) => !IsApplicationProfileActive(deviceId);

    public string WriteButtonText(string deviceId, string hardwareText) =>
        IsApplicationProfileActive(deviceId) ? "保存到配置" : hardwareText;

    public DevicePreferences GetPreferences(string deviceId)
    {
        var profile = GetSelectedProfile(deviceId);
        return profile?.Configuration.ToPreferences()
            ?? DevicePreferencesStore.Get(deviceId);
    }

    public DeviceState OverlayPreferences(string deviceId, DeviceState hardwareState)
    {
        var preferences = GetPreferences(deviceId);
        var dpi = preferences.Dpi.Slots.Select((slot, index) => new DpiSlot(
            index,
            slot.Value,
            slot.Color,
            index == preferences.Dpi.CurrentIndex)).ToList();
        var keys = hardwareState.Keys.Select(key =>
            preferences.KeyBindings.TryGetValue(key.KeyId, out var function)
                ? key with { Function = function }
                : key).ToList();
        var captured = GetSelectedProfile(deviceId)?.Configuration.CapturedState;
        return hardwareState with
        {
            CurrentDpiIndex = preferences.Dpi.CurrentIndex,
            Dpi = dpi,
            ReportRate = preferences.Performance.ReportRateHz,
            Mouse = preferences.Mouse,
            Keys = keys,
            Light = preferences.Light ?? captured?.Light ?? hardwareState.Light,
            Screen = captured?.Screen ?? hardwareState.Screen,
        };
    }

    public void SavePreferences(string deviceId, DevicePreferences preferences)
    {
        var profileId = GetSelectedProfileId(deviceId);
        if (profileId == GlobalProfileId)
        {
            DevicePreferencesStore.Save(deviceId, preferences);
            return;
        }

        lock (_gate)
        {
            var root = DevicePreferencesStore.Get(deviceId);
            var profile = root.ApplicationProfiles.FirstOrDefault(item => item.Id == profileId);
            if (profile == null)
            {
                _selectedProfileIds[deviceId] = GlobalProfileId;
                return;
            }
            var updated = DeviceConfigurationSnapshot.FromPreferences(preferences);
            updated.CapturedState = profile.Configuration.CapturedState;
            updated.ScreenFrames = profile.Configuration.ScreenFrames;
            updated.ScreenWidth = profile.Configuration.ScreenWidth;
            updated.ScreenHeight = profile.Configuration.ScreenHeight;
            updated.ScreenFrameDelayMs = profile.Configuration.ScreenFrameDelayMs;
            updated.Light = preferences.Light ?? profile.Configuration.Light;
            updated.PerKeyLightLayers = profile.Configuration.PerKeyLightLayers;
            updated.AdvancedBindings = profile.Configuration.AdvancedBindings;
            profile.Configuration = updated;
            DevicePreferencesStore.Save(deviceId, root);
        }
    }

    public void CaptureState(string deviceId, DeviceState state)
    {
        var profile = GetSelectedProfile(deviceId);
        if (profile == null)
        {
            CaptureGlobalState(deviceId, state);
            return;
        }
        lock (_gate)
        {
            var root = DevicePreferencesStore.Get(deviceId);
            var target = root.ApplicationProfiles.FirstOrDefault(item => item.Id == profile.Id);
            if (target == null) return;
            target.Configuration.CapturedState = state;
            target.Configuration.Light = state.Light;
            DevicePreferencesStore.Save(deviceId, root);
        }
    }

    public void CaptureGlobalState(string deviceId, DeviceState state)
    {
        var root = DevicePreferencesStore.Get(deviceId);
        root.GlobalCapturedState = state;
        root.Light = state.Light;
        DevicePreferencesStore.Save(deviceId, root);
    }

    public IReadOnlyList<AdvancedKeyDefinition> GetAdvancedBindings(string deviceId) =>
        GetSelectedProfile(deviceId)?.Configuration.AdvancedBindings.ToList() ?? [];

    public void CaptureAdvancedBindings(
        string deviceId,
        IReadOnlyList<AdvancedKeyDefinition> bindings)
    {
        var profile = GetSelectedProfile(deviceId);
        if (profile == null) return;
        lock (_gate)
        {
            var root = DevicePreferencesStore.Get(deviceId);
            var target = root.ApplicationProfiles.FirstOrDefault(item => item.Id == profile.Id);
            if (target == null) return;
            target.Configuration.AdvancedBindings = bindings.ToList();
            DevicePreferencesStore.Save(deviceId, root);
        }
    }

    public void CapturePerKeyLightLayer(
        string deviceId,
        int layer,
        IReadOnlyDictionary<string, (byte R, byte G, byte B)> colors,
        int brightnessPercent,
        int speed)
    {
        var profile = GetSelectedProfile(deviceId);
        if (profile == null) return;
        lock (_gate)
        {
            var root = DevicePreferencesStore.Get(deviceId);
            var target = root.ApplicationProfiles.FirstOrDefault(item => item.Id == profile.Id);
            if (target == null) return;
            target.Configuration.PerKeyLightLayers[Math.Clamp(layer, 0, 4)] =
                new PerKeyLightLayerConfiguration
                {
                    Colors = colors.ToDictionary(
                        pair => pair.Key,
                        pair => new RgbColorValue
                        {
                            R = pair.Value.R,
                            G = pair.Value.G,
                            B = pair.Value.B,
                        },
                        StringComparer.Ordinal),
                    BrightnessPercent = Math.Clamp(brightnessPercent, 0, 100),
                    Speed = Math.Clamp(speed, 0, 4),
                };
            DevicePreferencesStore.Save(deviceId, root);
        }
    }

    public PerKeyLightLayerConfiguration? GetPerKeyLightLayer(string deviceId, int layer) =>
        GetSelectedProfile(deviceId)?.Configuration.PerKeyLightLayers
            .GetValueOrDefault(Math.Clamp(layer, 0, 4));

    public void CaptureScreenFrames(
        string deviceId,
        IReadOnlyList<byte[]> frames,
        int width,
        int height,
        int frameDelayMs)
    {
        var profile = GetSelectedProfile(deviceId);
        if (profile == null) return;
        lock (_gate)
        {
            var root = DevicePreferencesStore.Get(deviceId);
            var target = root.ApplicationProfiles.FirstOrDefault(item => item.Id == profile.Id);
            if (target == null) return;
            target.Configuration.ScreenFrames = frames.Select(frame => frame.ToArray()).ToList();
            target.Configuration.ScreenWidth = width;
            target.Configuration.ScreenHeight = height;
            target.Configuration.ScreenFrameDelayMs = Math.Clamp(frameDelayMs, 10, 255);
            DevicePreferencesStore.Save(deviceId, root);
        }
    }

    public void SelectProfile(string deviceId, string profileId)
    {
        if (profileId != GlobalProfileId &&
            !GetProfiles(deviceId).Any(profile => profile.Id == profileId))
        {
            profileId = GlobalProfileId;
        }
        lock (_gate)
            _selectedProfileIds[deviceId] = profileId;
    }

    public void MarkApplyFailed(string deviceId, string profileId)
    {
        lock (_gate)
        {
            if (_runningProfileIds.TryGetValue(deviceId, out var active) &&
                string.Equals(active, profileId, StringComparison.Ordinal))
            {
                _runningProfileIds.Remove(deviceId);
            }
        }
    }

    public void MarkGlobalRestoreCompleted(string deviceId, bool succeeded)
    {
        if (!succeeded) return;
        lock (_gate)
            _pendingGlobalRestoreDeviceIds.Remove(deviceId);
    }

    public (bool Enabled, int IntervalMinutes) GetAutoClockSettingsForHardware(
        string deviceId)
    {
        lock (_gate)
        {
            if (_pendingGlobalRestoreDeviceIds.Contains(deviceId))
                return (false, 30);

            if (_runningProfileIds.TryGetValue(deviceId, out var profileId))
            {
                var profile = DevicePreferencesStore.Get(deviceId).ApplicationProfiles
                    .FirstOrDefault(item => item.Id == profileId);
                if (profile != null)
                {
                    var screen = profile.Configuration.Screen;
                    return (
                        screen.AutoSyncClockEnabled,
                        Math.Clamp(screen.AutoSyncClockIntervalMinutes, 1, 1440));
                }
            }

            var globalScreen = DevicePreferencesStore.Get(deviceId).Screen;
            return (
                globalScreen.AutoSyncClockEnabled,
                Math.Clamp(globalScreen.AutoSyncClockIntervalMinutes, 1, 1440));
        }
    }

    public (DeviceApplicationProfile Profile, bool Created) AddProfile(
        string deviceId,
        string executablePath)
    {
        var normalizedPath = Path.GetFullPath(executablePath);
        var executableName = Path.GetFileName(normalizedPath);
        var displayName = GetApplicationDisplayName(normalizedPath, executableName);
        lock (_gate)
        {
            var root = DevicePreferencesStore.Get(deviceId);
            var existing = root.ApplicationProfiles.FirstOrDefault(profile =>
                string.Equals(
                    Path.GetFullPath(profile.ExecutablePath),
                    normalizedPath,
                    StringComparison.OrdinalIgnoreCase));
            if (existing != null)
            {
                _selectedProfileIds[deviceId] = existing.Id;
                return (existing, false);
            }

            var profile = new DeviceApplicationProfile
            {
                DisplayName = displayName,
                ExecutablePath = normalizedPath,
                ExecutableName = executableName,
                Configuration = DeviceConfigurationSnapshot.FromPreferences(root),
            };
            root.ApplicationProfiles.Add(profile);
            DevicePreferencesStore.Save(deviceId, root);
            _selectedProfileIds[deviceId] = profile.Id;
            return (profile, true);
        }
    }

    public bool RemoveProfile(string deviceId, string profileId)
    {
        if (profileId == GlobalProfileId) return false;

        var restoreGlobal = false;
        lock (_gate)
        {
            var root = DevicePreferencesStore.Get(deviceId);
            var profile = root.ApplicationProfiles.FirstOrDefault(item => item.Id == profileId);
            if (profile == null)
            {
                _selectedProfileIds[deviceId] = GlobalProfileId;
                return false;
            }

            root.ApplicationProfiles.Remove(profile);
            DevicePreferencesStore.Save(deviceId, root);
            _forceReapplyDeviceIds.Remove(deviceId);
            if (_runningProfileIds.TryGetValue(deviceId, out var runningProfileId) &&
                string.Equals(runningProfileId, profileId, StringComparison.Ordinal))
            {
                _runningProfileIds.Remove(deviceId);
                _pendingGlobalRestoreDeviceIds.Add(deviceId);
                _selectedProfileIds[deviceId] = GlobalProfileId;
                restoreGlobal = true;
            }
            else
            {
                _selectedProfileIds[deviceId] =
                    _runningProfileIds.GetValueOrDefault(deviceId, GlobalProfileId);
            }
        }

        if (restoreGlobal)
        {
            ProfileTriggered?.Invoke(
                this,
                new ApplicationProfileTriggeredEventArgs(deviceId, null));
        }
        return true;
    }

    private async Task CheckRunningApplicationsAsync()
    {
        if (Interlocked.Exchange(ref _checking, 1) == 1) return;
        try
        {
            var running = await Task.Run(GetRunningApplications);
            var devices = _devices.Devices;
            var connectedIds = devices.Select(device => device.Model.Id)
                .ToHashSet(StringComparer.OrdinalIgnoreCase);
            lock (_gate)
            {
                foreach (var reconnectedId in connectedIds
                             .Where(id =>
                                 !_connectedDeviceIds.Contains(id) &&
                                 _runningProfileIds.ContainsKey(id)))
                {
                    _forceReapplyDeviceIds.Add(reconnectedId);
                }
                _connectedDeviceIds.Clear();
                _connectedDeviceIds.UnionWith(connectedIds);
            }

            foreach (var device in devices)
            {
                var matching = GetProfiles(device.Model.Id)
                    .FirstOrDefault(profile => IsRunningProfilesMatch(profile, running))
                    ?? GetProfiles(device.Model.Id).FirstOrDefault(profile =>
                        !string.IsNullOrWhiteSpace(profile.ExecutableName) &&
                        running.Any(item =>
                            string.Equals(
                                item.Name,
                                profile.ExecutableName,
                                StringComparison.OrdinalIgnoreCase)));
                var previousId = string.Empty;
                lock (_gate)
                    _runningProfileIds.TryGetValue(device.Model.Id, out previousId);

                if (matching == null)
                {
                    var needsGlobalRestore = false;
                    lock (_gate)
                    {
                        needsGlobalRestore =
                            !string.IsNullOrWhiteSpace(previousId) ||
                            _pendingGlobalRestoreDeviceIds.Contains(device.Model.Id);
                        if (needsGlobalRestore)
                        {
                            _runningProfileIds.Remove(device.Model.Id);
                            _forceReapplyDeviceIds.Remove(device.Model.Id);
                            _pendingGlobalRestoreDeviceIds.Add(device.Model.Id);
                            _selectedProfileIds[device.Model.Id] = GlobalProfileId;
                        }
                    }
                    if (needsGlobalRestore)
                    {
                        ProfileTriggered?.Invoke(
                            this,
                            new ApplicationProfileTriggeredEventArgs(device.Model.Id, null));
                    }
                    continue;
                }
                var selectedId = GetSelectedProfileId(device.Model.Id);
                var forceReapply = false;
                var restorePending = false;
                lock (_gate)
                {
                    forceReapply = _forceReapplyDeviceIds.Contains(device.Model.Id);
                    restorePending =
                        _pendingGlobalRestoreDeviceIds.Contains(device.Model.Id);
                }
                if (string.Equals(previousId, matching.Id, StringComparison.Ordinal) &&
                    string.Equals(selectedId, matching.Id, StringComparison.Ordinal) &&
                    !forceReapply &&
                    !restorePending)
                    continue;

                if (string.Equals(selectedId, GlobalProfileId, StringComparison.Ordinal) &&
                    string.IsNullOrWhiteSpace(previousId) &&
                    !restorePending)
                {
                    try
                    {
                        CaptureGlobalState(device.Model.Id, await device.ReadStateAsync());
                    }
                    catch
                    {
                    }
                }
                lock (_gate)
                {
                    _pendingGlobalRestoreDeviceIds.Remove(device.Model.Id);
                    _forceReapplyDeviceIds.Remove(device.Model.Id);
                    _runningProfileIds[device.Model.Id] = matching.Id;
                    _selectedProfileIds[device.Model.Id] = matching.Id;
                }
                ProfileTriggered?.Invoke(
                    this,
                    new ApplicationProfileTriggeredEventArgs(device.Model.Id, matching));
            }
        }
        catch
        {
        }
        finally
        {
            Interlocked.Exchange(ref _checking, 0);
        }
    }

    private static bool IsRunningProfilesMatch(
        DeviceApplicationProfile profile,
        IReadOnlyList<RunningApplication> running)
    {
        if (string.IsNullOrWhiteSpace(profile.ExecutablePath)) return false;
        var expectedPath = profile.ExecutablePath;
        return running.Any(item =>
            !string.IsNullOrWhiteSpace(item.Path) &&
            string.Equals(
                Path.GetFullPath(item.Path),
                Path.GetFullPath(expectedPath),
                StringComparison.OrdinalIgnoreCase));
    }

    private static IReadOnlyList<RunningApplication> GetRunningApplications()
    {
        var applications = new List<RunningApplication>();
        foreach (var process in Process.GetProcesses())
        {
            try
            {
                var name = string.IsNullOrWhiteSpace(process.ProcessName)
                    ? ""
                    : process.ProcessName + ".exe";
                var path = "";
                try
                {
                    path = process.MainModule?.FileName ?? "";
                }
                catch
                {
                }
                if (name.Length > 0 || path.Length > 0)
                    applications.Add(new RunningApplication(name, path));
            }
            finally
            {
                process.Dispose();
            }
        }
        return applications;
    }

    private sealed record RunningApplication(string Name, string Path);

    private static string GetApplicationDisplayName(string path, string fileName)
    {
        try
        {
            var description = FileVersionInfo.GetVersionInfo(path).FileDescription;
            if (!string.IsNullOrWhiteSpace(description)) return description.Trim();
        }
        catch
        {
        }
        return Path.GetFileNameWithoutExtension(fileName);
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
        _processTimer?.Dispose();
        _processTimer = null;
        lock (_gate)
        {
            _forceReapplyDeviceIds.Clear();
            _pendingGlobalRestoreDeviceIds.Clear();
            _connectedDeviceIds.Clear();
        }
    }
}

public sealed record ApplicationProfileApplyResult(
    IReadOnlyList<string> Applied,
    IReadOnlyList<string> Failed)
{
    public bool Succeeded => Failed.Count == 0;
}

public static class ApplicationProfileApplier
{
    private static readonly object ApplyLogGate = new();

    public static async Task<ApplicationProfileApplyResult> ApplyAsync(
        IDeviceProvider device,
        DeviceApplicationProfile profile,
        CancellationToken ct = default)
    {
        var currentState = device.CachedState ?? await device.ReadStateAsync(ct);
        var globalBackup = ClonePreferences(
            DevicePreferencesStore.Get(device.Model.Id));
        var globalConfiguration =
            DeviceConfigurationSnapshot.FromPreferences(globalBackup);
        globalConfiguration.CapturedState = globalBackup.GlobalCapturedState;
        var stopwatch = Stopwatch.StartNew();
        try
        {
            var result = await ApplyCoreAsync(
                device,
                profile,
                currentState,
                globalConfiguration,
                stopwatch,
                ct);
            return result;
        }
        finally
        {
            // Provider write APIs persist into the global preference store.
            // Re-apply the pre-profile global snapshot while preserving the
            // device's application-profile definitions.
            var latest = DevicePreferencesStore.Get(device.Model.Id);
            globalBackup.ApplicationProfiles = latest.ApplicationProfiles;
            DevicePreferencesStore.Save(device.Model.Id, globalBackup);
        }
    }

    private static async Task<ApplicationProfileApplyResult> ApplyCoreAsync(
        IDeviceProvider device,
        DeviceApplicationProfile profile,
        DeviceState? currentState,
        DeviceConfigurationSnapshot globalConfiguration,
        Stopwatch stopwatch,
        CancellationToken ct)
    {
        var configuration = profile.Configuration;
        var applied = new List<string>();
        var failed = new List<string>();
        var skipped = 0;

        async Task ApplyAsync(string name, Func<Task> action)
        {
            try
            {
                await action();
                applied.Add(name);
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                failed.Add($"{name}: {ex.Message}");
            }
        }

        foreach (var macro in configuration.Macros)
        {
            if (profile.Id != ApplicationProfileManager.GlobalProfileId &&
                globalConfiguration.Macros.Any(existing => JsonEquals(existing, macro)))
            {
                skipped++;
                continue;
            }
            await ApplyAsync($"宏 {macro.Name}", () => device.SaveMacroAsync(macro, ct));
        }

        if (configuration.Dpi.Slots.Count > 0 && device.Model.DpiSlots > 0)
        {
            var current = Math.Clamp(
                configuration.Dpi.CurrentIndex,
                0,
                Math.Max(0, configuration.Dpi.Slots.Count - 1));
            var desiredSlots = configuration.Dpi.Slots
                .Select((slot, index) => new DpiSlot(
                    index,
                    Math.Clamp(slot.Value, 50, device.Model.MaxDpi),
                    slot.Color,
                    index == current))
                .ToList();
            var currentDpi = currentState?.Dpi;
            var dpiChanged =
                currentDpi == null ||
                currentDpi.Count != desiredSlots.Count ||
                currentState!.CurrentDpiIndex != current ||
                desiredSlots.Any(slot =>
                    currentDpi.ElementAtOrDefault(slot.Index) is not { } actual ||
                    actual.Value != slot.Value ||
                    actual.Color != slot.Color);

            if (!dpiChanged)
            {
                skipped++;
            }
            else if (device is RongYuanProvider rongYuanDpi)
            {
                await ApplyAsync(
                    "DPI 配置",
                    () => rongYuanDpi.SetDpiConfigurationAsync(desiredSlots, current, ct));
            }
            else
            {
                for (var index = 0; index < desiredSlots.Count; index++)
                {
                    var slot = desiredSlots[index];
                    var actual = currentDpi?.ElementAtOrDefault(index);
                    if (actual == null || actual.Value != slot.Value)
                    {
                        await ApplyAsync(
                            $"DPI 档位 {index + 1}",
                            () => device.SetDpiAsync(index, slot.Value, ct));
                    }
                    if (actual == null || actual.Color != slot.Color)
                    {
                        await ApplyAsync(
                            $"DPI 颜色 {index + 1}",
                            () => device.SetDpiColorAsync(index, slot.Color, ct));
                    }
                }
                if (currentState?.CurrentDpiIndex != current)
                {
                    await ApplyAsync(
                        "当前 DPI 档位",
                        () => device.SetCurrentDpiAsync(current, ct));
                }
            }
        }

        if (device.Model.Kind == DeviceKind.Mouse)
        {
            if (currentState?.ReportRate != configuration.Performance.ReportRateHz)
            {
                await ApplyAsync(
                    "回报率",
                    () => device.SetReportRateAsync(configuration.Performance.ReportRateHz, ct));
            }
            else
            {
                skipped++;
            }

            if (!Equals(currentState?.Mouse, configuration.Mouse))
            {
                await ApplyAsync(
                    "鼠标参数",
                    () => device.SetMouseTuningAsync(configuration.Mouse, ct));
            }
            else
            {
                skipped++;
            }
        }

        var state = configuration.CapturedState;
        if (device.Model.Kind == DeviceKind.Mouse)
        {
            var bindings = state?.Keys
                .Where(key => !key.IsReadOnly)
                .ToDictionary(key => key.KeyId, key => key.Function, StringComparer.Ordinal)
                ?? configuration.KeyBindings;
            var currentBindings = currentState?.Keys
                .Where(key => !key.IsReadOnly)
                .GroupBy(key => key.KeyId, StringComparer.Ordinal)
                .ToDictionary(
                    group => group.Key,
                    group => group.Last().Function,
                    StringComparer.Ordinal);
            foreach (var binding in bindings)
            {
                if (currentBindings != null &&
                    currentBindings.TryGetValue(binding.Key, out var currentFunction) &&
                    string.Equals(currentFunction, binding.Value, StringComparison.Ordinal))
                {
                    skipped++;
                }
                else
                {
                    await ApplyAsync(
                        $"按键 {binding.Key}",
                        () => device.SetKeyBindingAsync(binding.Key, binding.Value, ct));
                }
            }
        }

        var light = configuration.Light ?? state?.Light;
        if (light != null)
        {
            if (Equals(currentState?.Light, light))
            {
                skipped++;
            }
            else
            {
                await ApplyAsync("灯光", () => device.SetLightAsync(light, ct));
            }
        }
        if (state != null && device.Model.HasScreen)
        {
            var screenMatches =
                currentState != null &&
                currentState.Screen.Mode == state.Screen.Mode &&
                (state.Screen.Mode == ScreenMode.Clock ||
                 currentState.Screen == state.Screen);
            if (screenMatches)
            {
                skipped++;
            }
            else if (state.Screen.Mode == ScreenMode.Clock &&
                     device is IScreenClockProvider clockProvider)
            {
                await ApplyAsync(
                    "屏幕时钟",
                    () => clockProvider.SyncScreenClockAsync(ct));
            }
            else
            {
                await ApplyAsync("屏幕", () => device.SetScreenAsync(state.Screen, ct));
            }
        }
        if (configuration.ScreenFrames.Count > 0 &&
            configuration.ScreenWidth > 0 &&
            configuration.ScreenHeight > 0 &&
            device is RongYuanProvider rongYuan)
        {
            await ApplyAsync(
                "屏幕画面",
                () => rongYuan.PushAnimationAsync(
                    configuration.ScreenFrames,
                    configuration.ScreenWidth,
                    configuration.ScreenHeight,
                    configuration.ScreenFrameDelayMs,
                    null,
                    ct));
            if (device.Model.Id == "m2pro")
            {
                await ApplyAsync(
                    "屏幕模式",
                    () => rongYuan.SetScreenModeAsync(1, ct));
            }
        }

        if (device is IKeyboardProvider keyboard)
        {
            foreach (var (layer, lightLayer) in configuration.PerKeyLightLayers)
            {
                if (profile.Id != ApplicationProfileManager.GlobalProfileId &&
                    globalConfiguration.PerKeyLightLayers.TryGetValue(layer, out var globalLayer) &&
                    JsonEquals(globalLayer, lightLayer))
                {
                    skipped++;
                    continue;
                }
                var colors = lightLayer.Colors.ToDictionary(
                    pair => pair.Key,
                    pair => (pair.Value.R, pair.Value.G, pair.Value.B));
                await ApplyAsync(
                    $"逐键灯光层 {layer + 1}",
                    () => keyboard.SetPerKeyLightAsync(
                        layer,
                        colors,
                        lightLayer.BrightnessPercent,
                        lightLayer.Speed,
                        ct));
            }
            if (configuration.Keyboard.PendingEdits.Count > 0)
            {
                if (profile.Id == ApplicationProfileManager.GlobalProfileId ||
                    !JsonEquals(
                        configuration.Keyboard.PendingEdits,
                        globalConfiguration.Keyboard.PendingEdits))
                {
                    var edits = configuration.Keyboard.PendingEdits
                        .Select(edit => new KeyBindingWrite(
                            edit.KeyId,
                            edit.Function,
                            edit.Layer,
                            edit.FnLayer,
                            string.IsNullOrWhiteSpace(edit.System) ? "win" : edit.System))
                        .ToList();
                    await ApplyAsync(
                        "键盘按键",
                        () => keyboard.ApplyKeyBindingsAsync(edits, ct: ct));
                }
                else
                {
                    skipped++;
                }
            }
            var keyboardState = currentState?.Keyboard;
            var antiMistouch = configuration.Keyboard.AntiMistouch;
            var rtStab = configuration.Keyboard.RtStab ? 100 : 0;
            var wasdSwap = state?.Keyboard.WasdSwap;
            var lockWin = state?.Keyboard.LockWin;
            var system = state?.Keyboard.System;
            var optionsChanged =
                keyboardState == null ||
                keyboardState.AntiMistouch != antiMistouch ||
                keyboardState.RtStabPercent != rtStab ||
                (wasdSwap.HasValue && keyboardState.WasdSwap != wasdSwap.Value) ||
                (lockWin.HasValue && keyboardState.LockWin != lockWin.Value) ||
                (system != null &&
                 !string.Equals(keyboardState.System, system, StringComparison.OrdinalIgnoreCase));
            if (optionsChanged)
            {
                await ApplyAsync(
                    "键盘参数",
                    () => keyboard.SetKeyboardOptionsAsync(
                        antiMistouch: antiMistouch,
                        rtStabPercent: rtStab,
                        wasdSwap: wasdSwap,
                        lockWin: lockWin,
                        system: system,
                        ct: ct));
            }
            else
            {
                skipped++;
            }

            var sleepChanged =
                keyboardState == null ||
                keyboardState.Sleep24GMinutes != configuration.Keyboard.Sleep24GMinutes ||
                keyboardState.SleepBluetoothMinutes != configuration.Keyboard.SleepBluetoothMinutes ||
                (state != null &&
                 (keyboardState.DeepSleep24GMinutes != state.Keyboard.DeepSleep24GMinutes ||
                  keyboardState.DeepSleepBluetoothMinutes != state.Keyboard.DeepSleepBluetoothMinutes));
            if (sleepChanged)
            {
                await ApplyAsync(
                    "休眠时间",
                    () => keyboard.SetSleepTimeAsync(
                        configuration.Keyboard.Sleep24GMinutes,
                        configuration.Keyboard.SleepBluetoothMinutes,
                        state?.Keyboard.DeepSleep24GMinutes,
                        state?.Keyboard.DeepSleepBluetoothMinutes,
                        ct: ct));
            }
            else
            {
                skipped++;
            }

            if (keyboardState?.Debounce != configuration.Keyboard.Debounce)
            {
                await ApplyAsync(
                    "消抖",
                    () => keyboard.SetDebounceAsync(configuration.Keyboard.Debounce, ct));
            }
            else
            {
                skipped++;
            }

            if (configuration.MagneticDraft.Keys.Count > 0)
            {
                var keys = configuration.MagneticDraft.Keys.Values.ToList();
                if (MagneticConfigurationMatches(keys, currentState?.MagneticKeys))
                {
                    skipped++;
                }
                else
                {
                    await ApplyAsync("磁轴参数", () => keyboard.SetMagneticConfigurationAsync(keys, ct));
                }
            }
            foreach (var definition in configuration.AdvancedBindings)
            {
                if (profile.Id != ApplicationProfileManager.GlobalProfileId &&
                    globalConfiguration.AdvancedBindings.Any(
                        existing => JsonEquals(existing, definition)))
                {
                    skipped++;
                    continue;
                }
                await ApplyAsync(
                    $"高级按键 {definition.KeyId}",
                    () => keyboard.SetAdvancedKeyAsync(definition, ct));
            }
        }

        LogApply(device, profile, stopwatch, applied.Count, failed.Count, skipped);
        return new ApplicationProfileApplyResult(applied, failed);
    }

    private static bool MagneticConfigurationMatches(
        IReadOnlyList<MagneticKeyState> desired,
        IReadOnlyList<MagneticKeyState>? current)
    {
        if (current == null || current.Count == 0) return false;
        var states = current
            .GroupBy(key => key.KeyId, StringComparer.Ordinal)
            .ToDictionary(group => group.Key, group => group.Last(), StringComparer.Ordinal);
        foreach (var item in desired)
        {
            if (!states.TryGetValue(item.KeyId, out var actual) ||
                actual with { DisplayName = item.DisplayName } != item)
            {
                return false;
            }
        }
        return true;
    }

    private static bool JsonEquals<T>(T? left, T? right) =>
        string.Equals(
            JsonSerializer.Serialize(left),
            JsonSerializer.Serialize(right),
            StringComparison.Ordinal);

    private static void LogApply(
        IDeviceProvider device,
        DeviceApplicationProfile profile,
        Stopwatch stopwatch,
        int applied,
        int failed,
        int skipped)
    {
        try
        {
            lock (ApplyLogGate)
            {
                File.AppendAllText(
                    Path.Combine(Path.GetTempPath(), "vkdriver-profile.log"),
                    $"{DateTimeOffset.Now:O} device={device.Model.Id} profile={profile.DisplayName} " +
                    $"elapsedMs={stopwatch.ElapsedMilliseconds} applied={applied} " +
                    $"skipped={skipped} failed={failed}{Environment.NewLine}");
            }
        }
        catch
        {
        }
    }

    private static DevicePreferences ClonePreferences(DevicePreferences source) =>
        JsonSerializer.Deserialize<DevicePreferences>(
            JsonSerializer.Serialize(source))
        ?? new DevicePreferences();
}
