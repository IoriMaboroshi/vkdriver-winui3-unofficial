using VkDriver.Core.Devices;

namespace VkDriver.Core.Protocols;

/// <summary>
/// Converts the user-facing binding values into CommonMSCH585 four-byte
/// matrices used by the M5 Pro mouse configuration frame.
/// </summary>
public static class RongYuanBindingCodec
{
    public const int MaxComboKeys = 3;
    public const string MacroPrefix = "宏:";

    private static readonly Dictionary<string, byte[]> MouseBindings = new(StringComparer.OrdinalIgnoreCase)
    {
        ["左键"] = [1, 0, 240, 0],
        ["右键"] = [1, 0, 241, 0],
        ["中键"] = [1, 0, 242, 0],
        ["前进"] = [1, 0, 244, 0],
        ["后退"] = [1, 0, 243, 0],
        ["滚轮向上"] = [1, 0, 245, 1],
        ["滚轮向下"] = [1, 0, 245, 255],
        ["滚轮上"] = [1, 0, 245, 1],
        ["滚轮下"] = [1, 0, 245, 255],
    };

    private static readonly Dictionary<string, byte[]> Legacy64MouseBindings = new(StringComparer.OrdinalIgnoreCase)
    {
        ["左键"] = [1, 1, 1, 0],
        ["右键"] = [1, 2, 1, 0],
        ["中键"] = [1, 3, 1, 0],
        ["前进"] = [1, 4, 1, 0],
        ["后退"] = [1, 5, 1, 0],
    };

    private static readonly Dictionary<string, byte[]> FunctionBindings = new(StringComparer.OrdinalIgnoreCase)
    {
        ["循环切换"] = [20, 0, 0, 0],
        ["dpi_loop"] = [20, 0, 0, 0],
        ["dpi+"] = [20, 0, 1, 0],
        ["dpi-"] = [20, 0, 2, 0],
        ["音量 +"] = [3, 0, 233, 0],
        ["音量 -"] = [3, 0, 234, 0],
        ["静音"] = [3, 0, 226, 0],
        ["播放/暂停"] = [3, 0, 205, 0],
        ["上一曲"] = [3, 0, 182, 0],
        ["下一曲"] = [3, 0, 181, 0],
        ["计算器"] = [3, 0, 146, 1],
        ["邮件"] = [3, 0, 138, 1],
    };

    private static readonly Dictionary<string, byte[]> Legacy64FunctionBindings = new(StringComparer.OrdinalIgnoreCase)
    {
        ["循环切换"] = [5, 4, 0, 0],
        ["dpi_loop"] = [5, 4, 0, 0],
        ["dpi+"] = [5, 1, 0, 0],
        ["dpi-"] = [5, 2, 0, 0],
        ["音量 +"] = [2, 0, 0, 233],
        ["音量 -"] = [2, 0, 0, 234],
        ["静音"] = [2, 0, 0, 226],
        ["播放/暂停"] = [2, 0, 0, 205],
        ["上一曲"] = [2, 0, 0, 182],
        ["下一曲"] = [2, 0, 0, 181],
        ["计算器"] = [2, 0, 1, 146],
        ["邮件"] = [2, 0, 1, 138],
    };

    private static readonly Dictionary<string, byte> HidByName = new(StringComparer.OrdinalIgnoreCase)
    {
        ["Ctrl"] = 224,
        ["LeftCtrl"] = 224,
        ["RightCtrl"] = 228,
        ["Shift"] = 225,
        ["LeftShift"] = 225,
        ["RightShift"] = 229,
        ["Alt"] = 226,
        ["LeftAlt"] = 226,
        ["RightAlt"] = 230,
        ["Win"] = 227,
        ["LeftWin"] = 227,
        ["RightWin"] = 231,
        ["Enter"] = 40,
        ["Esc"] = 41,
        ["Backspace"] = 42,
        ["Tab"] = 43,
        ["Space"] = 44,
        ["-"] = 45,
        ["="] = 46,
        ["["] = 47,
        ["]"] = 48,
        ["\\"] = 49,
        [";"] = 51,
        ["'"] = 52,
        ["`"] = 53,
        [","] = 54,
        ["."] = 55,
        ["/"] = 56,
        ["CapsLock"] = 57,
        ["PrintScreen"] = 70,
        ["ScrollLock"] = 71,
        ["Pause"] = 72,
        ["Insert"] = 73,
        ["Home"] = 74,
        ["PageUp"] = 75,
        ["Delete"] = 76,
        ["End"] = 77,
        ["PageDown"] = 78,
        ["Right"] = 79,
        ["ArrowRight"] = 79,
        ["Left"] = 80,
        ["ArrowLeft"] = 80,
        ["Down"] = 81,
        ["ArrowDown"] = 81,
        ["Up"] = 82,
        ["ArrowUp"] = 82,
        ["NumLock"] = 83,
        ["Divide"] = 84,
        ["Multiply"] = 85,
        ["Subtract"] = 86,
        ["Add"] = 87,
        ["Decimal"] = 99,
        ["NumPad1"] = 89,
        ["NumPad2"] = 90,
        ["NumPad3"] = 91,
        ["NumPad4"] = 92,
        ["NumPad5"] = 93,
        ["NumPad6"] = 94,
        ["NumPad7"] = 95,
        ["NumPad8"] = 96,
        ["NumPad9"] = 97,
        ["NumPad0"] = 98,
        ["Menu"] = 101,
    };

    public static bool TryEncode(
        string function,
        IReadOnlyList<Macro> macros,
        out byte[] matrix,
        out string error)
    {
        matrix = [0, 0, 0, 0];
        error = "";

        if (string.IsNullOrWhiteSpace(function))
        {
            error = "请先选择或录制按键功能。";
            return false;
        }

        if (function == "禁用")
        {
            matrix = [0, 0, 0, 0];
            return true;
        }

        if (MouseBindings.TryGetValue(function, out var mouse))
        {
            matrix = mouse.ToArray();
            return true;
        }

        if (FunctionBindings.TryGetValue(function, out var special))
        {
            matrix = special.ToArray();
            return true;
        }

        if (function.StartsWith(MacroPrefix, StringComparison.Ordinal))
        {
            var macroId = function[MacroPrefix.Length..];
            var macro = macros.FirstOrDefault(item => item.Id == macroId);
            if (macro == null)
            {
                error = "选择的宏已不存在，请重新选择。";
                return false;
            }
            if (macro.Slot is < 0 or >= 50)
            {
                error = "请先点击“写入设备”保存该宏。";
                return false;
            }

            var macroType = macro.Loop switch
            {
                "按住" => 2,
                "切换" => 1,
                _ => 0,
            };
            matrix = [9, (byte)macroType, (byte)macro.Slot, 0];
            return true;
        }

        var tokens = function
            .Split('+', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .ToList();
        if (tokens.Count == 0)
        {
            error = "组合键为空。";
            return false;
        }
        if (tokens.Count > MaxComboKeys)
        {
            error = $"设备最多支持 {MaxComboKeys} 个同时按下的按键。";
            return false;
        }

        var keys = new byte[MaxComboKeys];
        for (var i = 0; i < tokens.Count; i++)
        {
            if (!TryGetHidUsage(tokens[i], out keys[i]))
            {
                error = $"暂不支持按键“{tokens[i]}”。";
                return false;
            }
        }
        matrix = [0, keys[0], keys[1], keys[2]];
        return true;
    }

    /// <summary>
    /// Encodes the four-byte target used by the M2 Pro legacy64 key frame.
    /// This format is different from the M5 Pro CommonMSCH585 matrix.
    /// </summary>
    public static bool TryEncodeLegacy64(
        string function,
        IReadOnlyList<Macro> macros,
        out byte[] matrix,
        out string error)
    {
        matrix = [0, 0, 0, 0];
        error = "";

        if (string.IsNullOrWhiteSpace(function))
        {
            error = "请先选择或录制按键功能。";
            return false;
        }

        if (function == "禁用")
            return true;

        if (Legacy64MouseBindings.TryGetValue(function, out var mouse))
        {
            matrix = mouse.ToArray();
            return true;
        }

        if (Legacy64FunctionBindings.TryGetValue(function, out var special))
        {
            matrix = special.ToArray();
            return true;
        }

        if (function.StartsWith(MacroPrefix, StringComparison.Ordinal))
        {
            var macroId = function[MacroPrefix.Length..];
            var macro = macros.FirstOrDefault(item => item.Id == macroId);
            if (macro == null)
            {
                error = "选择的宏已不存在，请重新选择。";
                return false;
            }
            if (macro.Slot is < 0 or >= 50)
            {
                error = "请先点击“写入设备”保存该宏。";
                return false;
            }

            var macroMode = macro.Loop switch
            {
                "按住" => (byte)2,
                "切换" => (byte)4,
                _ => (byte)1,
            };
            matrix = [3, macroMode, 1, (byte)macro.Slot];
            return true;
        }

        var tokens = function
            .Split('+', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (tokens.Length == 0)
        {
            error = "组合键为空。";
            return false;
        }

        var modifiers = new List<byte>(2);
        var keys = new List<byte>(2);
        foreach (var token in tokens)
        {
            if (!TryGetHidUsage(token, out var usage))
            {
                error = $"暂不支持按键“{token}”。";
                return false;
            }

            if (IsModifierUsage(usage))
                modifiers.Add(usage);
            else
                keys.Add(usage);
        }

        if (keys.Count == 0)
        {
            if (modifiers.Count == 0)
            {
                error = "组合键为空。";
                return false;
            }

            matrix = [0x00, modifiers[0], 0, 0];
            return true;
        }

        if (keys.Count > 2)
        {
            error = "M2 Pro 的键盘组合键最多支持两个主键和修饰键。";
            return false;
        }

        var modifierMask = 0;
        foreach (var modifier in modifiers)
        {
            modifierMask |= modifier switch
            {
                0xE0 or 0xE4 => 0x01,
                0xE1 or 0xE5 => 0x02,
                0xE2 or 0xE6 => 0x04,
                0xE3 or 0xE7 => 0x08,
                _ => 0,
            };
        }

        matrix =
        [
            0x00,
            (byte)modifierMask,
            keys.Count > 1 ? keys[1] : (byte)0,
            keys[0],
        ];
        return true;
    }

    private static bool IsModifierUsage(byte usage) => usage is >= 0xE0 and <= 0xE7;

    public static bool TryGetMatrixIndex(string keyId, out int matrixIndex)
    {
        matrixIndex = keyId switch
        {
            "left" => 0,
            "right" => 1,
            "middle" => 2,
            "side1" => 3,
            "side2" => 4,
            "dpi" => 5,
            "wheelup" => 14,
            "wheeldown" => 15,
            _ => -1,
        };
        return matrixIndex >= 0;
    }

    public static bool TryGetLegacy64MatrixIndex(string keyId, out int matrixIndex)
    {
        // The physical side-button order is reversed in the M2 Pro firmware.
        matrixIndex = keyId switch
        {
            "side1" => 4,
            "side2" => 3,
            _ => -1,
        };
        return matrixIndex >= 0 || TryGetMatrixIndex(keyId, out matrixIndex);
    }

    public static string FormatMacro(Macro macro) => $"{MacroPrefix}{macro.Id}";

    public static string DisplayFunction(string function, IReadOnlyList<Macro> macros)
    {
        if (!function.StartsWith(MacroPrefix, StringComparison.Ordinal)) return function;
        var macroId = function[MacroPrefix.Length..];
        return macros.FirstOrDefault(item => item.Id == macroId)?.Name ?? "已删除的宏";
    }

    public static bool TryGetDefaultMouseMatrix(string keyId, out byte[] matrix)
    {
        matrix = keyId switch
        {
            "left" => [1, 0, 240, 0],
            "right" => [1, 0, 241, 0],
            "middle" => [1, 0, 242, 0],
            "side1" => [1, 0, 244, 0],
            "side2" => [1, 0, 243, 0],
            "dpi" => [20, 0, 0, 0],
            "wheelup" => [1, 0, 245, 1],
            "wheeldown" => [1, 0, 245, 255],
            _ => [],
        };
        return matrix.Length == 4;
    }

    /// <summary>
    /// Decodes an M2 Pro legacy64 key target read back from the receiver.
    /// Returns the same user-facing label the encoder accepts, so a readback
    /// can be compared with the value the UI is showing.
    /// </summary>
    public static bool TryDecodeLegacy64(
        ReadOnlySpan<byte> target,
        IReadOnlyList<Macro> macros,
        out string function)
    {
        function = "";
        if (target.Length < 4) return false;

        var value = target[..4].ToArray();

        foreach (var (label, encoded) in Legacy64MouseBindings)
        {
            if (encoded.AsSpan().SequenceEqual(value))
            {
                function = label;
                return true;
            }
        }

        foreach (var (label, encoded) in Legacy64FunctionBindings)
        {
            if (encoded.AsSpan().SequenceEqual(value))
            {
                function = label;
                return true;
            }
        }

        if (value[0] == 3)
        {
            var slot = value[3];
            var macro = macros.FirstOrDefault(item => item.Slot == slot);
            if (macro != null)
            {
                function = $"{MacroPrefix}{macro.Id}";
                return true;
            }
        }

        if (value.All(item => item == 0))
        {
            function = "禁用";
            return true;
        }

        // Keyboard shortcut: [0, modifierMask, secondKey, mainKey].
        if (value[0] == 0)
        {
            var modifiers = DecodeLegacy64Modifiers(value[1]);
            var keys = new List<string>();
            if (value[3] != 0 && TryGetNameByHidUsage(value[3], out var main))
                keys.Add(main);
            if (value[2] != 0 && TryGetNameByHidUsage(value[2], out var second))
                keys.Add(second);
            if (modifiers.Count == 0 && keys.Count == 0) return false;
            function = string.Join("+", modifiers.Concat(keys));
            return true;
        }

        return false;
    }

    private static List<string> DecodeLegacy64Modifiers(byte mask)
    {
        var modifiers = new List<string>(4);
        if ((mask & 0x01) != 0) modifiers.Add("Ctrl");
        if ((mask & 0x02) != 0) modifiers.Add("Shift");
        if ((mask & 0x04) != 0) modifiers.Add("Alt");
        if ((mask & 0x08) != 0) modifiers.Add("Win");
        return modifiers;
    }

    private static bool TryGetNameByHidUsage(byte usage, out string name)
    {
        foreach (var (candidate, value) in HidByName)
        {
            if (value != usage) continue;
            name = candidate;
            return true;
        }

        if (usage is >= 4 and <= 29)
        {
            name = ((char)('A' + usage - 4)).ToString();
            return true;
        }
        if (usage is >= 30 and <= 38)
        {
            name = ((char)('1' + usage - 30)).ToString();
            return true;
        }
        if (usage == 39)
        {
            name = "0";
            return true;
        }
        if (usage is >= 58 and <= 69)
        {
            name = $"F{usage - 57}";
            return true;
        }

        name = "";
        return false;
    }

    public static bool TryGetHidUsage(string name, out byte usage)
    {
        if (HidByName.TryGetValue(name, out usage)) return true;

        if (name.Length == 1)
        {
            var c = char.ToUpperInvariant(name[0]);
            if (c is >= 'A' and <= 'Z')
            {
                usage = (byte)(4 + c - 'A');
                return true;
            }
            if (c is >= '0' and <= '9')
            {
                usage = c == '0' ? (byte)39 : (byte)(30 + c - '1');
                return true;
            }
        }

        if (name.Length is 2 or 3 &&
            name[0] == 'F' &&
            int.TryParse(name.AsSpan(1), out var functionKey) &&
            functionKey is >= 1 and <= 24)
        {
            usage = (byte)(57 + functionKey);
            return true;
        }

        usage = 0;
        return false;
    }
}
