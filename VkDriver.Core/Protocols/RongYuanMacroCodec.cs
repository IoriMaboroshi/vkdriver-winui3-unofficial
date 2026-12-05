using VkDriver.Core.Devices;

namespace VkDriver.Core.Protocols;

/// <summary>
/// Encodes the UI macro steps into the 256-byte CommonMSCH585 macro payload.
/// </summary>
public static class RongYuanMacroCodec
{
    public const int PayloadLength = 256;
    public const int ChunkLength = 56;

    private static readonly Dictionary<string, byte> MouseButtonCodes = new(StringComparer.OrdinalIgnoreCase)
    {
        ["左键"] = 240,
        ["右键"] = 241,
        ["中键"] = 242,
        ["后退"] = 243,
        ["前进"] = 244,
    };

    public static byte[] Encode(Macro macro)
    {
        var payload = new byte[PayloadLength];
        var repeatCount = macro.Loop switch
        {
            "按住" or "切换" => 0,
            "次数" => Math.Clamp(macro.LoopCount, 1, ushort.MaxValue),
            _ => 1,
        };
        payload[0] = (byte)(repeatCount & 0xFF);
        payload[1] = (byte)((repeatCount >> 8) & 0xFF);
        var offset = 2;

        var steps = macro.Steps.OrderBy(item => item.Order).ToList();
        for (var index = 0; index < steps.Count; index++)
        {
            var step = steps[index];
            var delay = macro.DelayMode switch
            {
                "没有延时" => 0,
                "统一延时" => Math.Clamp(macro.UniformDelayMs, 0, 65535),
                _ => Math.Clamp(step.DelayMs, 0, 65535),
            };
            if (index == steps.Count - 1 && (repeatCount == 0 || repeatCount > 1))
                delay = Math.Clamp(delay + Math.Max(0, macro.LoopIntervalMs), 0, 65535);
            step = step with { DelayMs = delay };

            var type = step.Type ?? "";
            if (type.Contains("移动", StringComparison.Ordinal))
            {
                EmitMove(ref payload, ref offset, step.DeltaX, step.DeltaY, step.DelayMs);
                continue;
            }

            var isRelease = type.Contains("松开", StringComparison.Ordinal);
            var isPressOnly = type.Contains("按下", StringComparison.Ordinal);
            var isKeyboard = type.Contains("键盘", StringComparison.Ordinal) ||
                             type.Contains("按键", StringComparison.Ordinal) ||
                             type.Contains("组合键", StringComparison.Ordinal);
            var isMouse = type.Contains("鼠标", StringComparison.Ordinal);
            if (!isKeyboard && !isMouse && !isPressOnly && !isRelease) continue;

            if (isPressOnly || isRelease)
            {
                if (!TryResolveKey(step.Key, out var code, out var isMouseCode))
                    throw new InvalidOperationException($"宏步骤 {step.Order} 包含不支持的按键“{step.Key}”。");
                    EmitEvent(ref payload, ref offset, code, !isRelease, delay, isMouseCode);
                continue;
            }

            EmitChord(ref payload, ref offset, step);
        }

        return payload;
    }

    public static int GetChunkCount(ReadOnlySpan<byte> payload)
    {
        var used = Math.Min(payload.Length, PayloadLength);
        var found = false;
        for (var i = used - 1; i >= 0; i--)
        {
            if (payload[i] == 0) continue;
            used = i + 1;
            found = true;
            break;
        }
        if (!found) return 1;
        return Math.Max(1, (used + ChunkLength - 1) / ChunkLength);
    }

    private static void EmitChord(ref byte[] payload, ref int offset, MacroStep step)
    {
        var tokens = (step.Key ?? "")
            .Split('+', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .ToList();
        if (tokens.Count == 0)
            throw new InvalidOperationException($"宏步骤 {step.Order} 没有按键。");
        if (tokens.Count > RongYuanBindingCodec.MaxComboKeys)
            throw new InvalidOperationException(
                $"宏步骤 {step.Order} 超过 {RongYuanBindingCodec.MaxComboKeys} 个按键。");

        var keys = new List<(byte Code, bool Mouse)>(tokens.Count);
        foreach (var token in tokens)
        {
            if (!TryResolveKey(token, out var code, out var mouse))
                throw new InvalidOperationException($"宏步骤 {step.Order} 包含不支持的按键“{token}”。");
            keys.Add((code, mouse));
        }

        var pendingDelay = Math.Clamp(step.DelayMs, 0, 60000);
        foreach (var key in keys)
        {
            EmitEvent(ref payload, ref offset, key.Code, true, pendingDelay, key.Mouse);
            pendingDelay = 0;
        }

        for (var i = keys.Count - 1; i >= 0; i--)
            EmitEvent(ref payload, ref offset, keys[i].Code, false, i == keys.Count - 1 ? 40 : 0, keys[i].Mouse);
    }

    private static void EmitEvent(
        ref byte[] payload,
        ref int offset,
        byte code,
        bool down,
        int delay,
        bool mouse)
    {
        EnsureCapacity(ref payload, offset, 4);
        payload[offset++] = code;

        delay = Math.Clamp(delay, 0, 65535);
        if (delay <= 127)
        {
            payload[offset++] = (byte)(down ? delay + 128 : delay);
            return;
        }

        payload[offset++] = down ? (byte)128 : (byte)0;
        payload[offset++] = (byte)(delay & 0xFF);
        payload[offset++] = (byte)((delay >> 8) & 0xFF);
    }

    private static void EmitMove(ref byte[] payload, ref int offset, int dx, int dy, int delay)
    {
        EnsureCapacity(ref payload, offset, 7);
        delay = Math.Clamp(delay, 0, 65535);
        payload[offset++] = 249;
        payload[offset++] = delay <= 127 ? (byte)delay : (byte)0;
        payload[offset++] = unchecked((byte)dx);
        payload[offset++] = unchecked((byte)dy);
        if (delay > 127)
        {
            payload[offset++] = (byte)(delay & 0xFF);
            payload[offset++] = (byte)((delay >> 8) & 0xFF);
        }
    }

    private static bool TryResolveKey(string key, out byte code, out bool mouse)
    {
        if (MouseButtonCodes.TryGetValue(key, out code))
        {
            mouse = true;
            return true;
        }
        mouse = false;
        return RongYuanBindingCodec.TryGetHidUsage(key, out code);
    }

    private static void EnsureCapacity(ref byte[] payload, int offset, int required)
    {
        if (offset + required <= PayloadLength) return;
        throw new InvalidOperationException("宏数据超过设备可保存的 256 字节上限。");
    }

}
