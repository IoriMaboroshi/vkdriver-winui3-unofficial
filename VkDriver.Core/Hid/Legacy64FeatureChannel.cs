using System.Runtime.InteropServices;
using System.ComponentModel;
using Microsoft.Win32.SafeHandles;

namespace VkDriver.Core.Hid;

/// <summary>
/// Raw HID feature channel used by the legacy64 receiver. The official driver
/// follows every feature write with HIDD_SET_FEATURE DeviceIoControl because the
/// returned 64-byte buffer is the MCU acknowledgement, not a normal HID value.
/// </summary>
internal sealed class Legacy64FeatureChannel : IDisposable
{
    private const uint GenericRead = 0x80000000;
    private const uint GenericWrite = 0x40000000;
    private const uint FileShareRead = 0x00000001;
    private const uint FileShareWrite = 0x00000002;
    private const uint OpenExisting = 3;
    private const uint FileFlagOverlapped = 0x40000000;
    private const uint HidSetFeature = 0x000B0192;
    private const int ErrorIoPending = 997;

    private readonly SafeFileHandle _handle;
    private readonly SafeWaitHandle _event;

    private Legacy64FeatureChannel(SafeFileHandle handle, SafeWaitHandle waitEvent)
    {
        _handle = handle;
        _event = waitEvent;
    }

    public string? LastError { get; private set; }

    public static Legacy64FeatureChannel? Open(string path, out string? error)
    {
        var handle = CreateFile(
            path,
            GenericRead | GenericWrite,
            FileShareRead | FileShareWrite,
            IntPtr.Zero,
            OpenExisting,
            FileFlagOverlapped,
            IntPtr.Zero);
        if (handle.IsInvalid)
        {
            error = new Win32Exception(Marshal.GetLastWin32Error()).Message;
            return null;
        }

        var waitEvent = CreateEvent(IntPtr.Zero, false, false, null);
        if (waitEvent.IsInvalid)
        {
            error = new Win32Exception(Marshal.GetLastWin32Error()).Message;
            handle.Dispose();
            return null;
        }

        error = null;
        return new Legacy64FeatureChannel(handle, waitEvent);
    }

    public bool Exchange(ReadOnlySpan<byte> report, out byte[] response)
    {
        if (!SetFeature(report))
        {
            response = [];
            return false;
        }

        return GetFeature(report, out response);
    }

    public bool SetFeature(ReadOnlySpan<byte> report)
    {
        LastError = null;
        if (report.Length != 64 || _handle.IsInvalid || _handle.IsClosed)
            return false;

        var buffer = report.ToArray();
        if (!HidD_SetFeature(_handle, buffer, buffer.Length))
        {
            LastError = $"HidD_SetFeature: {new Win32Exception(Marshal.GetLastWin32Error()).Message}";
            return false;
        }

        return true;
    }

    public bool GetFeature(ReadOnlySpan<byte> request, out byte[] response)
    {
        response = [];
        LastError = null;
        if (request.Length != 64 || _handle.IsInvalid || _handle.IsClosed)
            return false;

        var buffer = request.ToArray();
        var reply = new byte[64];
        var overlapped = new NativeOverlapped
        {
            EventHandle = _event.DangerousGetHandle(),
        };
        var nativeBuffer = Marshal.AllocHGlobal(buffer.Length);
        try
        {
            Marshal.Copy(buffer, 0, nativeBuffer, buffer.Length);
            if (!DeviceIoControl(
                    _handle,
                    HidSetFeature,
                    nativeBuffer,
                    buffer.Length,
                    nativeBuffer,
                    reply.Length,
                    out var bytesReturned,
                    ref overlapped))
            {
                var error = Marshal.GetLastWin32Error();
                if (error != ErrorIoPending ||
                    !GetOverlappedResult(_handle, ref overlapped, out bytesReturned, true))
                {
                    LastError =
                        $"DeviceIoControl: {new Win32Exception(error == ErrorIoPending ? Marshal.GetLastWin32Error() : error).Message}";
                    return false;
                }
            }
            if (bytesReturned <= 0)
            {
                LastError = "DeviceIoControl: empty response";
                return false;
            }

            Marshal.Copy(nativeBuffer, reply, 0, reply.Length);
            response = reply[..Math.Min(bytesReturned, reply.Length)];
            return true;
        }
        finally
        {
            Marshal.FreeHGlobal(nativeBuffer);
        }
    }

    public void Dispose()
    {
        _event.Dispose();
        _handle.Dispose();
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern SafeFileHandle CreateFile(
        string fileName,
        uint desiredAccess,
        uint shareMode,
        IntPtr securityAttributes,
        uint creationDisposition,
        uint flagsAndAttributes,
        IntPtr templateFile);

    [DllImport("hid.dll", SetLastError = true)]
    private static extern bool HidD_SetFeature(
        SafeFileHandle device,
        byte[] reportBuffer,
        int reportBufferLength);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool DeviceIoControl(
        SafeFileHandle device,
        uint ioControlCode,
        IntPtr inBuffer,
        int inBufferSize,
        IntPtr outBuffer,
        int outBufferSize,
        out int bytesReturned,
        ref NativeOverlapped overlapped);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GetOverlappedResult(
        SafeFileHandle device,
        ref NativeOverlapped overlapped,
        out int bytesTransferred,
        bool wait);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern SafeWaitHandle CreateEvent(
        IntPtr eventAttributes,
        bool manualReset,
        bool initialState,
        string? name);
}
