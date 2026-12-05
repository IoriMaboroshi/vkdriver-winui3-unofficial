using System.Globalization;
using VkDriver.Core.Devices;

namespace VkDriver.Core.Protocols;

public sealed record Ry5088KeyDefinition(
    string KeyId,
    string DisplayName,
    string DefaultFunction,
    int Slot,
    uint HidCode,
    bool IsKnob = false);

public static class Ry5088KeyCodec
{
    public const string MacroPrefix = "宏:";
    public const int MaxComboKeys = 3;

    public const string Disabled = "禁用";
    public const string Dks = "动态键程 (DKS)";
    public const string Mt = "按住 / 单击 (MT)";
    public const string TglHold = "切换开关 (TGL)";
    public const string TglToggle = "切换开关 (TGL 连点)";
    public const string Snap = "SnapKey";

    private static readonly string[] LetterTokens =
    [
        "A", "B", "C", "D", "E", "F", "G", "H", "I", "J", "K", "L", "M",
        "N", "O", "P", "Q", "R", "S", "T", "U", "V", "W", "X", "Y", "Z",
    ];

    private static readonly string[] DigitTokens =
    [
        "1", "2", "3", "4", "5", "6", "7", "8", "9", "0",
    ];

    private static readonly HashSet<string> FnSystemKeys =
    [
        "esc", "k27", "k28", "k30", "k31", "k32", "k33", "k58",
        "k69", "k70", "k71", "k72", "k73", "k78", "k79", "k80", "k81",
        "ins",
    ];

    private static readonly Dictionary<string, Ry5088KeyDefinition> ById =
        BuildKeyDefinitions().ToDictionary(item => item.KeyId, StringComparer.Ordinal);

    private static readonly Dictionary<int, Ry5088KeyDefinition> BySlot =
        ById.Values.ToDictionary(item => item.Slot);

    private static readonly Dictionary<string, uint> HidByToken = BuildHidMap();
    private static readonly Dictionary<uint, string> TokenByHid =
        HidByToken.GroupBy(pair => pair.Value).ToDictionary(group => group.Key, group => group.First().Key);

    private static readonly Dictionary<string, byte[]> SpecialMatrices = new(StringComparer.Ordinal)
    {
        ["音量 +"] = [3, 0, 233, 0],
        ["音量 -"] = [3, 0, 234, 0],
        ["静音"] = [3, 0, 226, 0],
        ["播放/暂停"] = [3, 0, 205, 0],
        ["上一曲"] = [3, 0, 182, 0],
        ["下一曲"] = [3, 0, 181, 0],
        ["停止"] = [3, 0, 183, 0],
        ["计算器"] = [3, 0, 146, 1],
        ["邮件"] = [3, 0, 138, 1],
        ["主页"] = [3, 0, 35, 2],
        ["浏览器"] = [3, 0, 35, 2],
        ["播放器"] = [3, 0, 131, 1],
        ["亮度 +"] = [3, 0, 111, 0],
        ["亮度 -"] = [3, 0, 112, 0],
        ["鼠标左键"] = [1, 0, 240, 0],
        ["鼠标右键"] = [1, 0, 241, 0],
        ["鼠标中键"] = [1, 0, 242, 0],
        ["前进"] = [1, 0, 244, 0],
        ["后退"] = [1, 0, 243, 0],
        ["滚轮向上"] = [1, 0, 245, 1],
        ["滚轮向下"] = [1, 0, 245, 255],
        ["循环切换"] = [20, 0, 0, 0],
        ["dpi+"] = [20, 0, 1, 0],
        ["dpi-"] = [20, 0, 2, 0],
        ["PrintScreen"] = [0, 0, 70, 0],
        ["Win+D"] = [0, 0, 227, 7],
        ["锁屏"] = [0, 0, 227, 15],
    };

    private static readonly Dictionary<string, string> FunctionByMatrix =
        SpecialMatrices.GroupBy(pair => MatrixKey(pair.Value))
            .ToDictionary(group => group.Key, group => group.First().Key, StringComparer.Ordinal);

    private static readonly Dictionary<int, byte[]> DefaultMatrixGroups = new()
    {
        [0] = [0, 0, 41, 0],
        [1] = [0, 0, 53, 0],
        [2] = [0, 0, 43, 0],
        [3] = [0, 0, 57, 0],
        [4] = [0, 0, 225, 0],
        [5] = [0, 0, 224, 0],
        [6] = [0, 0, 58, 0],
        [7] = [0, 0, 30, 0],
        [8] = [0, 0, 20, 0],
        [9] = [0, 0, 4, 0],
        [12] = [0, 0, 59, 0],
        [13] = [0, 0, 31, 0],
        [14] = [0, 0, 26, 0],
        [15] = [0, 0, 22, 0],
        [16] = [0, 0, 29, 0],
        [17] = [0, 0, 227, 0],
        [18] = [0, 0, 60, 0],
        [19] = [0, 0, 32, 0],
        [20] = [0, 0, 8, 0],
        [21] = [0, 0, 7, 0],
        [22] = [0, 0, 27, 0],
        [23] = [0, 0, 226, 0],
        [24] = [0, 0, 61, 0],
        [25] = [0, 0, 33, 0],
        [26] = [0, 0, 21, 0],
        [27] = [0, 0, 9, 0],
        [28] = [0, 0, 6, 0],
        [30] = [0, 0, 62, 0],
        [31] = [0, 0, 34, 0],
        [32] = [0, 0, 23, 0],
        [33] = [0, 0, 10, 0],
        [34] = [0, 0, 25, 0],
        [36] = [0, 0, 63, 0],
        [37] = [0, 0, 35, 0],
        [38] = [0, 0, 28, 0],
        [39] = [0, 0, 11, 0],
        [40] = [0, 0, 5, 0],
        [41] = [0, 0, 44, 0],
        [42] = [0, 0, 64, 0],
        [43] = [0, 0, 36, 0],
        [44] = [0, 0, 24, 0],
        [45] = [0, 0, 13, 0],
        [46] = [0, 0, 17, 0],
        [48] = [0, 0, 65, 0],
        [49] = [0, 0, 37, 0],
        [50] = [0, 0, 12, 0],
        [51] = [0, 0, 14, 0],
        [52] = [0, 0, 16, 0],
        [54] = [0, 0, 66, 0],
        [55] = [0, 0, 38, 0],
        [56] = [0, 0, 18, 0],
        [57] = [0, 0, 15, 0],
        [58] = [0, 0, 54, 0],
        [59] = [10, 1, 0, 0],
        [60] = [0, 0, 67, 0],
        [61] = [0, 0, 39, 0],
        [62] = [0, 0, 19, 0],
        [63] = [0, 0, 51, 0],
        [64] = [0, 0, 55, 0],
        [65] = [0, 0, 228, 0],
        [66] = [0, 0, 68, 0],
        [67] = [0, 0, 45, 0],
        [68] = [0, 0, 47, 0],
        [69] = [0, 0, 52, 0],
        [70] = [0, 0, 56, 0],
        [72] = [0, 0, 69, 0],
        [73] = [0, 0, 46, 0],
        [74] = [0, 0, 48, 0],
        [76] = [0, 0, 229, 0],
        [77] = [0, 0, 80, 0],
        [78] = [0, 0, 73, 0],
        [79] = [0, 0, 42, 0],
        [80] = [0, 0, 49, 0],
        [81] = [0, 0, 40, 0],
        [82] = [0, 0, 82, 0],
        [83] = [0, 0, 81, 0],
        [85] = [0, 0, 76, 0],
        [86] = [0, 0, 75, 0],
        [87] = [0, 0, 78, 0],
        [89] = [0, 0, 79, 0],
        [90] = [3, 0, 234, 0],
        [91] = [3, 0, 233, 0],
        [92] = [3, 0, 226, 0],
    };

    private static readonly Dictionary<int, byte[]> DefaultFnMatrixGroups = new()
    {
        [0] = [10, 2, 0, 0],
        [6] = [3, 0, 112, 0],
        [8] = [14, 0, 5, 0],
        [12] = [3, 0, 111, 0],
        [14] = [14, 0, 0, 0],
        [17] = [10, 3, 0, 0],
        [18] = [0, 0, 227, 43],
        [20] = [14, 0, 1, 0],
        [24] = [0, 0, 227, 8],
        [26] = [14, 0, 2, 0],
        [30] = [3, 0, 138, 1],
        [36] = [3, 0, 35, 2],
        [41] = [10, 8, 0, 0],
        [42] = [3, 0, 182, 0],
        [48] = [3, 0, 205, 0],
        [54] = [3, 0, 181, 0],
        [60] = [3, 0, 226, 0],
        [62] = [0, 0, 70, 0],
        [63] = [0, 0, 73, 0],
        [66] = [3, 0, 234, 0],
        [68] = [0, 0, 71, 0],
        [69] = [0, 0, 77, 0],
        [72] = [3, 0, 233, 0],
        [74] = [0, 0, 72, 0],
        [77] = [13, 3, 1, 0],
        [79] = [13, 1, 0, 0],
        [82] = [13, 2, 1, 0],
        [83] = [13, 2, 2, 0],
        [85] = [13, 5, 1, 0],
        [86] = [10, 12, 0, 0],
        [89] = [13, 3, 2, 0],
    };

    public static IReadOnlyList<Ry5088KeyDefinition> Keys { get; } =
        ById.Values.OrderBy(item => item.Slot).ToList();

    public static IEnumerable<string> FnLockedKeyIds => FnSystemKeys;

    public static byte[] CreateDefaultMatrix()
    {
        var matrix = new byte[Ry5088Protocol.MatrixBytes];
        FillMatrix(matrix, DefaultMatrixGroups);
        return matrix;
    }

    public static byte[] CreateDefaultFnMatrix()
    {
        var matrix = new byte[Ry5088Protocol.MatrixBytes];
        FillMatrix(matrix, DefaultFnMatrixGroups);
        return matrix;
    }

    public static byte[]? GetDefaultMatrix(int slot) =>
        DefaultMatrixGroups.TryGetValue(slot, out var matrix) ? matrix.ToArray() : null;

    public static byte[]? GetDefaultFnMatrix(int slot) =>
        DefaultFnMatrixGroups.TryGetValue(slot, out var matrix) ? matrix.ToArray() : null;

    public static bool TryGetKey(string keyId, out Ry5088KeyDefinition key) =>
        ById.TryGetValue(keyId, out key!);

    public static bool TryGetKeyBySlot(int slot, out Ry5088KeyDefinition key) =>
        BySlot.TryGetValue(slot, out key!);

    public static uint MatrixToHid(ReadOnlySpan<byte> matrix)
    {
        if (matrix.Length < 4) return 0;
        if (matrix[0] == 0 && matrix[1] == 0 && matrix[3] == 0)
            return matrix[2];
        return (uint)(matrix[0] << 24 | matrix[1] << 16 | matrix[2] << 8 | matrix[3]);
    }

    public static byte[] HidToMatrix(uint hid)
    {
        if (hid <= byte.MaxValue)
            return [0, 0, (byte)hid, 0];
        return
        [
            (byte)(hid >> 24),
            (byte)(hid >> 16),
            (byte)(hid >> 8),
            (byte)hid,
        ];
    }

    public static byte[] DisabledMatrix() => [0, 0, 0, 0];

    public static byte[] MacroMatrix(int slot, string macroType = "repeat_times")
    {
        var type = macroType switch
        {
            "on_off" => 1,
            "touch_repeat" => 2,
            _ => 0,
        };
        return [9, (byte)type, (byte)slot, 0];
    }

    public static bool TryEncodeFunction(string function, out byte[] matrix)
    {
        matrix = [];
        if (string.IsNullOrWhiteSpace(function)) return false;
        if (string.Equals(function, Disabled, StringComparison.Ordinal))
        {
            matrix = DisabledMatrix();
            return true;
        }

        if (function.StartsWith(MacroPrefix, StringComparison.Ordinal) &&
            int.TryParse(function[MacroPrefix.Length..], NumberStyles.Integer, CultureInfo.InvariantCulture, out var macroSlot))
        {
            matrix = MacroMatrix(macroSlot);
            return true;
        }

        if (SpecialMatrices.TryGetValue(function, out var special))
        {
            matrix = special.ToArray();
            return true;
        }

        var tokens = function
            .Split('+', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .ToList();
        if (tokens.Count == 0 || tokens.Count > MaxComboKeys)
            return false;

        var codes = new List<byte>(MaxComboKeys);
        foreach (var token in tokens)
        {
            if (!HidByToken.TryGetValue(token, out var hid) || hid > byte.MaxValue)
                return false;
            codes.Add((byte)hid);
        }

        matrix = codes.Count switch
        {
            1 => [0, 0, codes[0], 0],
            2 => [0, codes[0], codes[1], 0],
            _ => [0, codes[0], codes[1], codes[2]],
        };
        return true;
    }

    public static string DecodeBinding(ReadOnlySpan<byte> matrix, string defaultFunction)
    {
        if (matrix.Length < 4) return defaultFunction;
        if (matrix[..4].SequenceEqual(DisabledMatrix())) return Disabled;

        if (matrix[0] == 9)
            return $"{MacroPrefix}{matrix[2]}";
        if (matrix[0] == 23) return Dks;
        if (matrix[0] == 24) return Mt;
        if (matrix[0] == 22 && matrix[1] is not (4 or 6 or 7)) return Snap;

        var matrixKey = MatrixKey(matrix);
        if (FunctionByMatrix.TryGetValue(matrixKey, out var special))
            return special;

        if (matrix[0] == 0)
        {
            var tokens = new List<string>(3);
            if (matrix[1] != 0) tokens.Add(TokenByHid.GetValueOrDefault(matrix[1], $"HID:{matrix[1]}"));
            if (matrix[2] != 0) tokens.Add(TokenByHid.GetValueOrDefault(matrix[2], $"HID:{matrix[2]}"));
            if (matrix[3] != 0) tokens.Add(TokenByHid.GetValueOrDefault(matrix[3], $"HID:{matrix[3]}"));
            if (tokens.Count > 0) return string.Join("+", tokens);
        }

        return $"0x{Convert.ToHexString(matrix[..4])}";
    }

    public static IReadOnlyList<byte> GetKeyMatrixSlice(ReadOnlySpan<byte> fullMatrix, int slot)
    {
        var offset = slot * 4;
        if (offset < 0 || offset + 4 > fullMatrix.Length)
            throw new ArgumentOutOfRangeException(nameof(slot));
        return fullMatrix.Slice(offset, 4).ToArray();
    }

    public static bool TryGetHidCode(string token, out uint hid) =>
        HidByToken.TryGetValue(token, out hid);

    public static bool IsFnSystemKey(string keyId) => FnSystemKeys.Contains(keyId);

    public static string DisplayToken(string token) => token switch
    {
        "ArrowUp" => "↑",
        "ArrowDown" => "↓",
        "ArrowLeft" => "←",
        "ArrowRight" => "→",
        "LCtrl" or "ControlLeft" => "左Ctrl",
        "RCtrl" or "ControlRight" => "右Ctrl",
        "LShift" or "ShiftLeft" => "左Shift",
        "RShift" or "ShiftRight" => "右Shift",
        "LAlt" or "AltLeft" => "左Alt",
        "RAlt" or "AltRight" => "右Alt",
        "Esc" => "Esc",
        "CapsLock" => "Caps",
        "Backspace" => "Backspace",
        "PrintScreen" => "PrtSc",
        "ScrollLock" => "ScrLk",
        "PageUp" => "PgUp",
        "PageDown" => "PgDn",
        "音量 +" => "音量+",
        "音量 -" => "音量-",
        _ => token,
    };

    public static string MatrixKey(ReadOnlySpan<byte> matrix) =>
        matrix.Length >= 4
            ? string.Create(CultureInfo.InvariantCulture, $"{matrix[0]},{matrix[1]},{matrix[2]},{matrix[3]}")
            : "";

    private static void FillMatrix(byte[] target, IReadOnlyDictionary<int, byte[]> groups)
    {
        foreach (var (slot, matrix) in groups)
            matrix.CopyTo(target, slot * 4);
    }

    private static IEnumerable<Ry5088KeyDefinition> BuildKeyDefinitions()
    {
        yield return new("k0", "Esc", "Esc", 0, 41);
        yield return new("k1", "F1", "F1", 6, 58);
        yield return new("k2", "F2", "F2", 12, 59);
        yield return new("k3", "F3", "F3", 18, 60);
        yield return new("k4", "F4", "F4", 24, 61);
        yield return new("k5", "F5", "F5", 30, 62);
        yield return new("k6", "F6", "F6", 36, 63);
        yield return new("k7", "F7", "F7", 42, 64);
        yield return new("k8", "F8", "F8", 48, 65);
        yield return new("k9", "F9", "F9", 54, 66);
        yield return new("k10", "F10", "F10", 60, 67);
        yield return new("k11", "F11", "F11", 66, 68);
        yield return new("k12", "F12", "F12", 72, 69);
        yield return new("ins", "Ins", "Insert", 78, 73);
        yield return new("k14", "`", "`", 1, 53);
        yield return new("k15", "1", "1", 7, 30);
        yield return new("k16", "2", "2", 13, 31);
        yield return new("k17", "3", "3", 19, 32);
        yield return new("k18", "4", "4", 25, 33);
        yield return new("k19", "5", "5", 31, 34);
        yield return new("k20", "6", "6", 37, 35);
        yield return new("k21", "7", "7", 43, 36);
        yield return new("k22", "8", "8", 49, 37);
        yield return new("k23", "9", "9", 55, 38);
        yield return new("k24", "0", "0", 61, 39);
        yield return new("k25", "-", "-", 67, 45);
        yield return new("k26", "=", "=", 73, 46);
        yield return new("k27", "Backspace", "Backspace", 79, 42);
        yield return new("k28", "Del", "Delete", 85, 76);
        yield return new("k29", "Tab", "Tab", 2, 43);
        yield return new("k30", "Q", "Q", 8, 20);
        yield return new("k31", "W", "W", 14, 26);
        yield return new("k32", "E", "E", 20, 8);
        yield return new("k33", "R", "R", 26, 21);
        yield return new("k34", "T", "T", 32, 23);
        yield return new("k35", "Y", "Y", 38, 28);
        yield return new("k36", "U", "U", 44, 24);
        yield return new("k37", "I", "I", 50, 12);
        yield return new("k38", "O", "O", 56, 18);
        yield return new("k39", "P", "P", 62, 19);
        yield return new("k40", "[", "[", 68, 47);
        yield return new("k41", "]", "]", 74, 48);
        yield return new("k42", "\\", "\\", 80, 49);
        yield return new("k43", "PgUp", "PageUp", 86, 75);
        yield return new("k44", "Caps", "CapsLock", 3, 57);
        yield return new("k45", "A", "A", 9, 4);
        yield return new("k46", "S", "S", 15, 22);
        yield return new("k47", "D", "D", 21, 7);
        yield return new("k48", "F", "F", 27, 9);
        yield return new("k49", "G", "G", 33, 10);
        yield return new("k50", "H", "H", 39, 11);
        yield return new("k51", "J", "J", 45, 13);
        yield return new("k52", "K", "K", 51, 14);
        yield return new("k53", "L", "L", 57, 15);
        yield return new("k54", ";", ";", 63, 51);
        yield return new("k55", "'", "'", 69, 52);
        yield return new("k56", "Enter", "Enter", 81, 40);
        yield return new("k57", "PgDn", "PageDown", 87, 78);
        yield return new("k58", "LShift", "ShiftLeft", 4, 225);
        yield return new("k59", "Z", "Z", 16, 29);
        yield return new("k60", "X", "X", 22, 27);
        yield return new("k61", "C", "C", 28, 6);
        yield return new("k62", "V", "V", 34, 25);
        yield return new("k63", "B", "B", 40, 5);
        yield return new("k64", "N", "N", 46, 17);
        yield return new("k65", "M", "M", 52, 16);
        yield return new("k66", ",", ",", 58, 54);
        yield return new("k67", ".", ".", 64, 55);
        yield return new("k68", "/", "/", 70, 56);
        yield return new("k69", "RShift", "ShiftRight", 76, 229);
        yield return new("k70", "↑", "ArrowUp", 82, 82);
        yield return new("k71", "LCtrl", "ControlLeft", 5, 224);
        yield return new("k72", "Win", "MetaLeft", 17, 227);
        yield return new("k73", "LAlt", "AltLeft", 23, 226);
        yield return new("k74", "Space", "Space", 41, 44);
        yield return new("k76", "Fn", "Fn", 59, 0x0A010000);
        yield return new("k78", "RCtrl", "ControlRight", 65, 228);
        yield return new("k79", "←", "ArrowLeft", 77, 80);
        yield return new("k80", "↓", "ArrowDown", 83, 81);
        yield return new("k81", "→", "ArrowRight", 89, 79);
        yield return new("knob-counterclockwise", "旋钮逆时针", "音量 -", 90, 0x0300EA00, IsKnob: true);
        yield return new("knob-clockwise", "旋钮顺时针", "音量 +", 91, 0x0300E900, IsKnob: true);
        yield return new("knob-press", "旋钮按下", "静音", 92, 0x0300E200, IsKnob: true);
    }

    private static Dictionary<string, uint> BuildHidMap()
    {
        var map = new Dictionary<string, uint>(StringComparer.OrdinalIgnoreCase);
        for (var i = 0; i < LetterTokens.Length; i++)
            map[LetterTokens[i]] = (uint)(0x04 + i);
        for (var i = 0; i < DigitTokens.Length; i++)
            map[DigitTokens[i]] = (uint)(0x1E + i);

        map["Enter"] = 40;
        map["Esc"] = 41;
        map["Backspace"] = 42;
        map["Tab"] = 43;
        map["Space"] = 44;
        map["-"] = 45;
        map["="] = 46;
        map["["] = 47;
        map["]"] = 48;
        map["\\"] = 49;
        map[";"] = 51;
        map["'"] = 52;
        map["`"] = 53;
        map[","] = 54;
        map["."] = 55;
        map["/"] = 56;
        map["CapsLock"] = 57;
        for (var i = 0; i < 12; i++)
            map[$"F{i + 1}"] = (uint)(58 + i);
        map["PrintScreen"] = 70;
        map["ScrollLock"] = 71;
        map["Pause"] = 72;
        map["Insert"] = 73;
        map["Home"] = 74;
        map["PageUp"] = 75;
        map["Delete"] = 76;
        map["End"] = 77;
        map["PageDown"] = 78;
        map["ArrowRight"] = 79;
        map["ArrowLeft"] = 80;
        map["ArrowDown"] = 81;
        map["ArrowUp"] = 82;
        map["NumLock"] = 83;
        map["LCtrl"] = 224;
        map["Ctrl"] = 224;
        map["ControlLeft"] = 224;
        map["LeftCtrl"] = 224;
        map["LShift"] = 225;
        map["Shift"] = 225;
        map["ShiftLeft"] = 225;
        map["LeftShift"] = 225;
        map["LAlt"] = 226;
        map["Alt"] = 226;
        map["AltLeft"] = 226;
        map["LeftAlt"] = 226;
        map["LWin"] = 227;
        map["Win"] = 227;
        map["MetaLeft"] = 227;
        map["LeftWin"] = 227;
        map["RCtrl"] = 228;
        map["ControlRight"] = 228;
        map["RightCtrl"] = 228;
        map["RShift"] = 229;
        map["ShiftRight"] = 229;
        map["RightShift"] = 229;
        map["RAlt"] = 230;
        map["AltRight"] = 230;
        map["RightAlt"] = 230;
        map["RWin"] = 231;
        map["MetaRight"] = 231;
        map["RightWin"] = 231;
        map["Fn"] = 0x0A010000;
        return map;
    }
}
