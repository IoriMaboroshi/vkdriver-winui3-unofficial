using System.ComponentModel;
using System.Runtime.InteropServices;

namespace VkDriver.App.Services;

public sealed record MacroInputEvent(
    string Type,
    string Key,
    bool IsDown,
    int DeltaX,
    int DeltaY,
    int DelayMs);

public sealed class MacroInputRecorder : IDisposable
{
    private const int WhKeyboardLl = 13;
    private const int WhMouseLl = 14;
    private const int WmKeyDown = 0x0100;
    private const int WmKeyUp = 0x0101;
    private const int WmSysKeyDown = 0x0104;
    private const int WmSysKeyUp = 0x0105;
    private const int WmMouseMove = 0x0200;
    private const int WmLButtonDown = 0x0201;
    private const int WmLButtonUp = 0x0202;
    private const int WmRButtonDown = 0x0204;
    private const int WmRButtonUp = 0x0205;
    private const int WmMButtonDown = 0x0207;
    private const int WmMButtonUp = 0x0208;
    private const int WmMouseWheel = 0x020A;
    private const int WmXButtonDown = 0x020B;
    private const int WmXButtonUp = 0x020C;
    private const int XButton1 = 0x0001;
    private const int XButton2 = 0x0002;

    private delegate IntPtr HookProc(int code, IntPtr wParam, IntPtr lParam);

    private readonly HookProc _keyboardProc;
    private readonly HookProc _mouseProc;
    private readonly HashSet<uint> _keysDown = [];
    private IntPtr _keyboardHook;
    private IntPtr _mouseHook;
    private DateTime _lastEventAt;
    private DateTime _ignoreMouseUntil;
    private Point _lastMousePoint;
    private bool _hasMousePoint;
    private bool _disposed;

    public MacroInputRecorder()
    {
        _keyboardProc = KeyboardHook;
        _mouseProc = MouseHook;
    }

    public event EventHandler<MacroInputEvent>? InputRecorded;
    public event EventHandler? CancelRequested;

    public bool IsRecording => _keyboardHook != IntPtr.Zero || _mouseHook != IntPtr.Zero;

    public void Start()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (IsRecording) return;

        var module = GetModuleHandle(null);
        _keyboardHook = SetWindowsHookEx(WhKeyboardLl, _keyboardProc, module, 0);
        _mouseHook = SetWindowsHookEx(WhMouseLl, _mouseProc, module, 0);
        if (_keyboardHook == IntPtr.Zero || _mouseHook == IntPtr.Zero)
        {
            Stop();
            throw new Win32Exception(Marshal.GetLastWin32Error(), "无法启动键鼠录制钩子。");
        }

        _keysDown.Clear();
        _hasMousePoint = false;
        _lastEventAt = DateTime.UtcNow;
        _ignoreMouseUntil = _lastEventAt.AddMilliseconds(250);
    }

    public void Stop()
    {
        if (_keyboardHook != IntPtr.Zero)
        {
            UnhookWindowsHookEx(_keyboardHook);
            _keyboardHook = IntPtr.Zero;
        }
        if (_mouseHook != IntPtr.Zero)
        {
            UnhookWindowsHookEx(_mouseHook);
            _mouseHook = IntPtr.Zero;
        }
        _keysDown.Clear();
        _hasMousePoint = false;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        Stop();
        GC.SuppressFinalize(this);
    }

    private IntPtr KeyboardHook(int code, IntPtr wParam, IntPtr lParam)
    {
        if (code >= 0)
        {
            var data = Marshal.PtrToStructure<KbdLlHookStruct>(lParam);
            var message = wParam.ToInt32();
            var isDown = message is WmKeyDown or WmSysKeyDown;
            var isUp = message is WmKeyUp or WmSysKeyUp;
            if (data.VirtualKeyCode == 0x1B && isDown)
            {
                CancelRequested?.Invoke(this, EventArgs.Empty);
            }
            else if (isDown && _keysDown.Add(data.VirtualKeyCode))
            {
                EmitKeyboard(data.VirtualKeyCode, true);
            }
            else if (isUp && _keysDown.Remove(data.VirtualKeyCode))
            {
                EmitKeyboard(data.VirtualKeyCode, false);
            }
        }
        return CallNextHookEx(_keyboardHook, code, wParam, lParam);
    }

    private IntPtr MouseHook(int code, IntPtr wParam, IntPtr lParam)
    {
        if (code >= 0 && DateTime.UtcNow >= _ignoreMouseUntil)
        {
            var data = Marshal.PtrToStructure<MsllHookStruct>(lParam);
            var message = wParam.ToInt32();
            var point = new Point { X = data.Point.X, Y = data.Point.Y };
            if (message == WmMouseMove)
            {
                if (_hasMousePoint)
                {
                    var dx = point.X - _lastMousePoint.X;
                    var dy = point.Y - _lastMousePoint.Y;
                    var now = DateTime.UtcNow;
                    if ((Math.Abs(dx) + Math.Abs(dy) >= 2) &&
                        (now - _lastEventAt).TotalMilliseconds >= 20)
                    {
                        Emit("鼠标移动", "", false, dx, dy);
                    }
                }
                _lastMousePoint = point;
                _hasMousePoint = true;
            }
            else
            {
                string? key = message switch
                {
                    WmLButtonDown or WmLButtonUp => "左键",
                    WmRButtonDown or WmRButtonUp => "右键",
                    WmMButtonDown or WmMButtonUp => "中键",
                    WmXButtonDown or WmXButtonUp when (data.MouseData >> 16) == XButton1 => "前进",
                    WmXButtonDown or WmXButtonUp when (data.MouseData >> 16) == XButton2 => "后退",
                    _ => null,
                };
                if (key != null)
                {
                    var isDown = message is WmLButtonDown or WmRButtonDown or WmMButtonDown or WmXButtonDown;
                    Emit(isDown ? "鼠标按下" : "鼠标松开", key, isDown, 0, 0);
                }
            }
        }
        return CallNextHookEx(_mouseHook, code, wParam, lParam);
    }

    private void EmitKeyboard(uint virtualKey, bool isDown)
    {
        var key = KeyName(virtualKey);
        if (!string.IsNullOrWhiteSpace(key))
            Emit(isDown ? "键盘按下" : "键盘松开", key, isDown, 0, 0);
    }

    private void Emit(string type, string key, bool isDown, int dx, int dy)
    {
        var now = DateTime.UtcNow;
        var delay = (int)Math.Clamp((now - _lastEventAt).TotalMilliseconds, 0, 60000);
        _lastEventAt = now;
        InputRecorded?.Invoke(this, new MacroInputEvent(type, key, isDown, dx, dy, delay));
    }

    private static string? KeyName(uint vk)
    {
        if (vk is >= 0x41 and <= 0x5A) return ((char)vk).ToString();
        if (vk is >= 0x30 and <= 0x39) return ((char)vk).ToString();
        if (vk is >= 0x70 and <= 0x87) return $"F{vk - 0x6F}";
        return vk switch
        {
            0x08 => "Backspace",
            0x09 => "Tab",
            0x0D => "Enter",
            0x10 or 0xA0 or 0xA1 => "Shift",
            0x11 or 0xA2 or 0xA3 => "Ctrl",
            0x12 or 0xA4 or 0xA5 => "Alt",
            0x13 => "Pause",
            0x14 => "CapsLock",
            0x1B => "Esc",
            0x20 => "Space",
            0x21 => "PageUp",
            0x22 => "PageDown",
            0x23 => "End",
            0x24 => "Home",
            0x25 => "Left",
            0x26 => "Up",
            0x27 => "Right",
            0x28 => "Down",
            0x2C => "PrintScreen",
            0x2D => "Insert",
            0x2E => "Delete",
            0x5B or 0x5C => "Win",
            0x5D => "Menu",
            0x6A => "Multiply",
            0x6B => "Add",
            0x6D => "Subtract",
            0x6E => "Decimal",
            0x6F => "Divide",
            0x90 => "NumLock",
            0xBA => ";",
            0xBB => "=",
            0xBC => ",",
            0xBD => "-",
            0xBE => ".",
            0xBF => "/",
            0xC0 => "`",
            0xDB => "[",
            0xDC => "\\",
            0xDD => "]",
            0xDE => "'",
            >= 0x60 and <= 0x69 => $"NumPad{vk - 0x60}",
            _ => null,
        };
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Point
    {
        public int X;
        public int Y;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct KbdLlHookStruct
    {
        public uint VirtualKeyCode;
        public uint ScanCode;
        public uint Flags;
        public uint Time;
        public UIntPtr ExtraInfo;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MsllHookStruct
    {
        public Point Point;
        public uint MouseData;
        public uint Flags;
        public uint Time;
        public UIntPtr ExtraInfo;
    }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern IntPtr SetWindowsHookEx(int hookId, HookProc callback, IntPtr module, uint threadId);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool UnhookWindowsHookEx(IntPtr hook);

    [DllImport("user32.dll")]
    private static extern IntPtr CallNextHookEx(IntPtr hook, int code, IntPtr wParam, IntPtr lParam);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr GetModuleHandle(string? moduleName);
}
