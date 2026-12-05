namespace VkDriver.Core.Devices;

/// <summary>
/// In-memory provider used to design and exercise the UI before real HID
/// transport lands. Simulates the device holding the last written values.
/// </summary>
public sealed class MockDeviceProvider(DeviceModel model, string serial) : IDeviceProvider
{
    private readonly Random _rng = new(serial.GetHashCode());
    private DeviceState? _state;

    public MockDeviceProvider(DeviceModel model) : this(model, $"SN-{model.ProductIds.Usb:X4}-{Random.Shared.Next(1000, 9999)}")
    {
        IsConnected = true;
    }

    public DeviceModel Model { get; } = model;
    public bool IsConnected { get; private set; }
    public DeviceState? CachedState => _state;
    public event EventHandler<DeviceState>? StateChanged;
    public event EventHandler<bool>? ConnectionChanged;

    private DeviceState Build()
    {
        var slots = Enumerable.Range(0, Model.DpiSlots).Select(i => new DpiSlot(
            i, 400 * (1 << i) > 26000 ? 26000 : 400 * (1 << i),
            ((byte)(80 + i * 25), (byte)(160 - i * 18), (byte)(200 - i * 20)),
            i == 1)).ToList();
        if (Model.Kind == DeviceKind.Mouse && slots.Count > 0 && slots[0].Value == 0) slots[0] = slots[0] with { Value = 400 };

        var keys = Model.Kind switch
        {
            DeviceKind.Mouse => new List<KeyBinding>
            {
                new("left", "左键", "左键", true),
                new("right", "右键", "右键", true),
                new("middle", "中键", "中键", false),
                new("side1", "侧键 1", "前进", false),
                new("side2", "侧键 2", "后退", false),
                new("dpi", "DPI 键", "循环切换", false),
            },
            _ => new List<KeyBinding>
            {
                new("esc", "Esc", "Esc", false),
                new("a", "A", "A", false),
                new("s", "S", "S", false),
                new("d", "D", "D", false),
                new("w", "W", "W", false),
                new("fn", "Fn", "Fn", true),
                new("space", "Space", "Space", false),
                new("f1", "F1", "F1", false),
            },
        };

        return new DeviceState
        {
            Serial = serial,
            Firmware = $"1.{_rng.Next(0, 9)}.{_rng.Next(0, 20)}",
            Connection = _rng.Next(0, 2) == 0 ? ConnectionKind.Wireless24G : ConnectionKind.Usb,
            Battery = _rng.Next(35, 100),
            ReportRate = Model.ReportRates.Last(),
            CurrentDpiIndex = 1,
            Dpi = slots,
            Keys = keys,
            Light = new LightState("波纹", (0, 212, 255), 60, 3),
            Screen = new ScreenState(Model.HasScreen ? ScreenMode.Clock : ScreenMode.Off, 70, true),
        };
    }

    private DeviceState State => _state ??= Build()!;

    public Task<DeviceState> ReadStateAsync(CancellationToken ct = default) => Task.FromResult(State);

    public Task SetDpiAsync(int index, int value, CancellationToken ct = default)
    {
        var dpi = State.Dpi.ToList();
        if (index >= 0 && index < dpi.Count)
        {
            dpi[index] = dpi[index] with { Value = value };
            var next = State with { Dpi = dpi };
            _state = next;
            StateChanged?.Invoke(this, next);
        }
        return Task.CompletedTask;
    }

    public Task SetDpiColorAsync(int index, (byte R, byte G, byte B) color, CancellationToken ct = default)
    {
        var dpi = State.Dpi.ToList();
        if (index >= 0 && index < dpi.Count)
        {
            dpi[index] = dpi[index] with { Color = color };
            var next = State with { Dpi = dpi };
            _state = next;
            StateChanged?.Invoke(this, next);
        }
        return Task.CompletedTask;
    }

    public Task SetCurrentDpiAsync(int index, CancellationToken ct = default)
    {
        var dpi = State.Dpi.Select(s => s with { IsCurrent = s.Index == index }).ToList();
        var next = State with { CurrentDpiIndex = index, Dpi = dpi };
        _state = next;
        StateChanged?.Invoke(this, next);
        return Task.CompletedTask;
    }

    public Task SetReportRateAsync(int rateHz, CancellationToken ct = default)
    {
        var next = State with { ReportRate = rateHz };
        _state = next;
        StateChanged?.Invoke(this, next);
        return Task.CompletedTask;
    }

    public Task SetMouseTuningAsync(MouseTuning tuning, CancellationToken ct = default)
    {
        var next = State with { Mouse = tuning };
        _state = next;
        StateChanged?.Invoke(this, next);
        return Task.CompletedTask;
    }

    public Task SetKeyBindingAsync(string keyId, string function, CancellationToken ct = default)
    {
        var keys = State.Keys.Select(k => k.KeyId == keyId ? k with { Function = function } : k).ToList();
        var next = State with { Keys = keys };
        _state = next;
        StateChanged?.Invoke(this, next);
        return Task.CompletedTask;
    }

    public Task SetLightAsync(LightState state, CancellationToken ct = default)
    {
        var next = State with { Light = state };
        _state = next;
        StateChanged?.Invoke(this, next);
        return Task.CompletedTask;
    }

    public Task SetScreenAsync(ScreenState state, CancellationToken ct = default)
    {
        var next = State with { Screen = state };
        _state = next;
        StateChanged?.Invoke(this, next);
        return Task.CompletedTask;
    }

    public Task PushFrameAsync(byte[] rgba, int width, int height, CancellationToken ct = default) => Task.CompletedTask;

    private readonly List<Macro> _macros =
    [
        new("m1", "压枪 AK", [new(1, "按下", "左键", 0, 0, 0), new(2, "停顿", "-", 50, 0, 0), new(3, "移动", "-", 0, 0, 3), new(4, "松开", "左键", 0, 0, 0)], "按住"),
        new("m2", "压枪 M4", [new(1, "按下", "左键", 0, 0, 0), new(2, "停顿", "-", 40, 0, 0)], "按住"),
        new("m3", "一键跳", [new(1, "按下", "Space", 0, 0, 0), new(2, "松开", "Space", 20, 0, 0)], "关"),
    ];

    public Task<IReadOnlyList<Macro>> GetMacrosAsync(CancellationToken ct = default) => Task.FromResult<IReadOnlyList<Macro>>(_macros);

    public Task SaveMacroAsync(Macro macro, CancellationToken ct = default)
    {
        var i = _macros.FindIndex(m => m.Id == macro.Id);
        if (i >= 0) _macros[i] = macro; else _macros.Add(macro);
        return Task.CompletedTask;
    }

    public Task DeleteMacroAsync(string macroId, CancellationToken ct = default)
    {
        _macros.RemoveAll(macro => macro.Id == macroId);
        return Task.CompletedTask;
    }

    public Task DisconnectAsync()
    {
        IsConnected = false;
        ConnectionChanged?.Invoke(this, false);
        return Task.CompletedTask;
    }
}
