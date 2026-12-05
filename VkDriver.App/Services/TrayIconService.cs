using System.Runtime.InteropServices;

namespace VkDriver.App.Services;

internal sealed class TrayIconService : IDisposable
{
    private const uint NIM_ADD = 0;
    private const uint NIM_MODIFY = 1;
    private const uint NIM_DELETE = 2;
    private const uint NIF_MESSAGE = 0x00000001;
    private const uint NIF_ICON = 0x00000002;
    private const uint NIF_TIP = 0x00000004;
    private const uint NIF_INFO = 0x00000010;
    private const uint NIF_SHOWTIP = 0x00000080;
    private const uint NIIF_INFO = 0x00000001;
    private const uint WM_APP = 0x8000;
    private const uint WM_NULL = 0x0000;
    private const uint WM_COMMAND = 0x0111;
    private const uint WM_CONTEXTMENU = 0x007B;
    private const uint WM_LBUTTONUP = 0x0202;
    private const uint WM_LBUTTONDBLCLK = 0x0203;
    private const uint WM_RBUTTONUP = 0x0205;
    private const uint MF_STRING = 0x00000000;
    private const uint MF_SEPARATOR = 0x00000800;
    private const uint TPM_RIGHTBUTTON = 0x0002;
    private const uint TPM_NONOTIFY = 0x0080;
    private const uint TPM_RETURNCMD = 0x0100;
    private const int IDI_APPLICATION = 32512;

    private const uint ShowCommand = 1;
    private const uint ExitCommand = 2;

    private readonly IntPtr _windowHandle;
    private readonly uint _callbackMessage = WM_APP + 0x51;
    private readonly Action _show;
    private readonly Action _exit;
    private readonly IntPtr _icon;
    private readonly bool _ownsIcon;
    private readonly SubclassProc _subclassProc;
    private readonly UIntPtr _subclassId = new(0x564B4452);
    private GCHandle _selfHandle;
    private bool _disposed;

    public TrayIconService(
        IntPtr windowHandle,
        string tooltip,
        Action show,
        Action exit)
    {
        _windowHandle = windowHandle;
        _show = show;
        _exit = exit;
        _subclassProc = WindowSubclassProc;
        _selfHandle = GCHandle.Alloc(this);

        (_icon, _ownsIcon) = LoadApplicationIcon();
        if (_icon == IntPtr.Zero)
            _icon = LoadIcon(IntPtr.Zero, new IntPtr(IDI_APPLICATION));

        if (!SetWindowSubclass(
                _windowHandle,
                _subclassProc,
                _subclassId,
                GCHandle.ToIntPtr(_selfHandle)))
        {
            return;
        }

        var data = CreateData(NIF_MESSAGE | NIF_ICON | NIF_TIP | NIF_SHOWTIP);
        data.szTip = Truncate(tooltip, 127);
        if (!Shell_NotifyIcon(NIM_ADD, ref data))
        {
            RemoveWindowSubclass(_windowHandle, _subclassProc, _subclassId);
            return;
        }

        _subclassInstalled = true;
        _iconInstalled = true;
    }

    private bool _subclassInstalled;
    private bool _iconInstalled;

    public void ShowMinimizedNotification()
    {
        if (_disposed || !_iconInstalled) return;
        var data = CreateData(NIF_INFO);
        data.szInfoTitle = "VK Driver";
        data.szInfo = "已最小化到系统托盘，双击托盘图标可恢复窗口。";
        data.dwInfoFlags = NIIF_INFO;
        Shell_NotifyIcon(NIM_MODIFY, ref data);
    }

    private NotifyIconData CreateData(uint flags) => new()
    {
        cbSize = Marshal.SizeOf<NotifyIconData>(),
        hWnd = _windowHandle,
        uID = 1,
        uFlags = flags,
        uCallbackMessage = _callbackMessage,
        hIcon = _icon,
        szTip = "",
        szInfo = "",
        szInfoTitle = "",
    };

    private IntPtr WindowSubclassProc(
        IntPtr hWnd,
        uint message,
        IntPtr wParam,
        IntPtr lParam,
        UIntPtr subclassId,
        UIntPtr referenceData)
    {
        if (message == _callbackMessage)
        {
            var mouseMessage = unchecked((uint)lParam.ToInt64()) & 0xFFFF;
            if (mouseMessage is WM_LBUTTONUP or WM_LBUTTONDBLCLK)
            {
                _show();
                return IntPtr.Zero;
            }
            if (mouseMessage is WM_RBUTTONUP or WM_CONTEXTMENU)
            {
                ShowContextMenu();
                return IntPtr.Zero;
            }
        }
        else if (message == WM_COMMAND)
        {
            var command = unchecked((uint)wParam.ToInt64()) & 0xFFFF;
            if (command == ShowCommand)
            {
                _show();
                return IntPtr.Zero;
            }
            if (command == ExitCommand)
            {
                _exit();
                return IntPtr.Zero;
            }
        }

        return DefSubclassProc(hWnd, message, wParam, lParam);
    }

    private void ShowContextMenu()
    {
        var menu = CreatePopupMenu();
        if (menu == IntPtr.Zero) return;
        try
        {
            AppendMenu(menu, MF_STRING, ShowCommand, "显示 VK Driver");
            AppendMenu(menu, MF_SEPARATOR, 0, null);
            AppendMenu(menu, MF_STRING, ExitCommand, "退出");
            GetCursorPos(out var point);
            SetForegroundWindow(_windowHandle);
            var command = TrackPopupMenuEx(
                menu,
                TPM_RIGHTBUTTON | TPM_NONOTIFY | TPM_RETURNCMD,
                point.X,
                point.Y,
                _windowHandle,
                IntPtr.Zero);
            if (command == ShowCommand) _show();
            else if (command == ExitCommand) _exit();
            PostMessage(_windowHandle, WM_NULL, IntPtr.Zero, IntPtr.Zero);
        }
        finally
        {
            DestroyMenu(menu);
        }
    }

    private (IntPtr Icon, bool OwnsIcon) LoadApplicationIcon()
    {
        var path = Environment.ProcessPath;
        if (string.IsNullOrWhiteSpace(path)) return (IntPtr.Zero, false);
        try
        {
            var count = ExtractIconEx(path, 0, out var large, out var small, 1);
            if (count == 0) return (IntPtr.Zero, false);
            if (large != IntPtr.Zero)
            {
                if (small != IntPtr.Zero) DestroyIcon(small);
                return (large, true);
            }
            return (small, small != IntPtr.Zero);
        }
        catch
        {
            return (IntPtr.Zero, false);
        }
    }

    private static string Truncate(string value, int maximumLength) =>
        value.Length <= maximumLength ? value : value[..maximumLength];

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        if (_iconInstalled)
        {
            var data = CreateData(0);
            Shell_NotifyIcon(NIM_DELETE, ref data);
            _iconInstalled = false;
        }
        if (_subclassInstalled)
        {
            RemoveWindowSubclass(_windowHandle, _subclassProc, _subclassId);
            _subclassInstalled = false;
        }
        if (_ownsIcon && _icon != IntPtr.Zero)
            DestroyIcon(_icon);
        if (_selfHandle.IsAllocated)
            _selfHandle.Free();
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct NotifyIconData
    {
        public int cbSize;
        public IntPtr hWnd;
        public uint uID;
        public uint uFlags;
        public uint uCallbackMessage;
        public IntPtr hIcon;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)]
        public string szTip;
        public uint dwState;
        public uint dwStateMask;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)]
        public string szInfo;
        public uint uTimeoutOrVersion;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 64)]
        public string szInfoTitle;
        public uint dwInfoFlags;
        public Guid guidItem;
        public IntPtr hBalloonIcon;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Point
    {
        public int X;
        public int Y;
    }

    private delegate IntPtr SubclassProc(
        IntPtr hWnd,
        uint message,
        IntPtr wParam,
        IntPtr lParam,
        UIntPtr subclassId,
        UIntPtr referenceData);

    [DllImport("shell32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool Shell_NotifyIcon(uint message, ref NotifyIconData data);

    [DllImport("comctl32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetWindowSubclass(
        IntPtr hWnd,
        SubclassProc callback,
        UIntPtr subclassId,
        IntPtr referenceData);

    [DllImport("comctl32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool RemoveWindowSubclass(
        IntPtr hWnd,
        SubclassProc callback,
        UIntPtr subclassId);

    [DllImport("comctl32.dll")]
    private static extern IntPtr DefSubclassProc(
        IntPtr hWnd,
        uint message,
        IntPtr wParam,
        IntPtr lParam);

    [DllImport("user32.dll")]
    private static extern IntPtr CreatePopupMenu();

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool AppendMenu(
        IntPtr menu,
        uint flags,
        uint itemId,
        string? text);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DestroyMenu(IntPtr menu);

    [DllImport("user32.dll")]
    private static extern uint TrackPopupMenuEx(
        IntPtr menu,
        uint flags,
        int x,
        int y,
        IntPtr owner,
        IntPtr parameters);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetCursorPos(out Point point);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetForegroundWindow(IntPtr hWnd);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool PostMessage(
        IntPtr hWnd,
        uint message,
        IntPtr wParam,
        IntPtr lParam);

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern uint ExtractIconEx(
        string file,
        int iconIndex,
        out IntPtr largeIcon,
        out IntPtr smallIcon,
        uint iconCount);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DestroyIcon(IntPtr icon);

    [DllImport("user32.dll")]
    private static extern IntPtr LoadIcon(IntPtr instance, IntPtr iconName);
}
