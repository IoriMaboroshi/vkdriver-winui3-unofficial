namespace VkDriver.Core.Protocols;

/// <summary>
/// RongYuan dongle protocol, captured from the VK HUB web driver on an M5 Pro.
/// Every frame is a 64-byte feature report with report id 0.
///
/// Frame layout (observed):
///   [0]  command   0xF7 = poll status, 0xFE = unlock, 0x10 = write config
///   [1]  sub       0x00 for poll/write; 0x40 for unlock
///   [2]  payload   for write: current dpi index
///   [3]  0x06      payload kind (dpi table)
///   [7..] data
///
/// Status reply to 0xF7:
///   00 00 4C 01 00 01 02 00 00 01 00 ...
/// </summary>
public static class RongYuanProtocol
{
    public const int ReportLength = 64;
    public const int ScreenPayloadLength = 56;

    public const byte ScreenQueryCommand = 0xA5;
    public const byte ScreenWriteCommand = 0x25;
    public const byte OledClockCommand = 0x28;
    public const byte ScreenMenuCommand = 0x2F;
    public const byte FlashChipEraseCommand = 0xAC;

    /// <summary>
    /// 0xFE tells the dongle how many bytes the next forwarded frame carries
    /// (web driver: ___dongleNoticeSendLenByFe). 0x40 = 64 bytes.
    /// </summary>
    public static byte[] NotifySendLength(byte length = 0x40)
    {
        var f = new byte[ReportLength];
        f[0] = 0xFE;
        f[1] = length;
        return f;
    }

    /// <summary>
    /// 0xFC asks the dongle to read back the paired device's reply
    /// (web driver: ___dongleNoticeReadByFc).
    /// </summary>
    public static byte[] NotifyRead()
    {
        var f = new byte[ReportLength];
        f[0] = 0xFC;
        return f;
    }

    /// <summary>
    /// 0xF6 selects which paired device the dongle talks to
    /// (5 = mouse, 10 = keyboard, 13 = dongle itself).
    /// </summary>
    public static byte[] SelectDongleTarget(byte target)
    {
        var f = new byte[ReportLength];
        f[0] = 0xF6;
        f[1] = target;
        return f;
    }

    /// <summary>0xF7 poll: device answers with its current status.</summary>
    public static byte[] Poll()
    {
        var f = new byte[ReportLength];
        f[0] = 0xF7;
        return f;
    }

    public static byte[] Legacy64Poll()
    {
        var f = new byte[ReportLength];
        f[0] = 0x09;
        f[1] = 0xB1;
        return f;
    }

    // --- screen ------------------------------------------------------------
    /// <summary>
    /// Query whether the receiver is ready to accept a screen image.
    /// Captured from the web driver's CommonDongle.getTFTLCDDataRGBImg:
    /// 0xA5, frame metadata, 32-bit payload length, region and direction.
    /// </summary>
    public static byte[] ScreenQuery(
        int frameCount,
        int currentFrame,
        int frameDelayMs,
        int left,
        int top,
        int right,
        int bottom,
        int dataLength,
        byte dataDirection = 0)
    {
        var f = new byte[ReportLength];
        f[0] = ScreenQueryCommand;
        f[1] = (byte)currentFrame;
        f[2] = (byte)frameCount;
        f[3] = (byte)frameDelayMs;

        // The web protocol splits the 32-bit length into low 16 bits at [4..5]
        // and high 16 bits at [16..17], leaving [7] for the checksum.
        f[4] = (byte)(dataLength & 0xFF);
        f[5] = (byte)((dataLength >> 8) & 0xFF);
        f[8] = (byte)left;
        f[9] = (byte)top;
        f[10] = (byte)right;
        f[11] = (byte)bottom;
        f[12] = (byte)(left >> 8);
        f[13] = (byte)(top >> 8);
        f[14] = (byte)(right >> 8);
        f[15] = (byte)(bottom >> 8);
        f[16] = (byte)((dataLength >> 16) & 0xFF);
        f[17] = (byte)((dataLength >> 24) & 0xFF);
        f[18] = dataDirection;
        ApplyBit7Checksum(f);
        return f;
    }

    /// <summary>
    /// One 56-byte chunk of RGB565 screen data. The complete feature report is
    /// 64 bytes: eight header bytes followed by the payload.
    /// </summary>
    public static byte[] ScreenChunk(
        int frameCount,
        int currentFrame,
        int frameDelayMs,
        int chunkIndex,
        ReadOnlySpan<byte> data)
    {
        var f = new byte[ReportLength];
        f[0] = ScreenWriteCommand;
        f[1] = (byte)currentFrame;
        f[2] = (byte)frameCount;
        f[3] = (byte)frameDelayMs;
        f[4] = (byte)(chunkIndex & 0xFF);
        f[5] = (byte)((chunkIndex >> 8) & 0xFF);

        var n = Math.Min(ScreenPayloadLength, data.Length);
        f[6] = (byte)n;
        data[..n].CopyTo(f.AsSpan(8));
        ApplyBit7Checksum(f);
        return f;
    }

    public static byte[] ScreenChunk(
        int frameCount,
        int currentFrame,
        int frameDelayMs,
        int chunkIndex,
        byte[] data) =>
        ScreenChunk(frameCount, currentFrame, frameDelayMs, chunkIndex, data.AsSpan());

    public static bool IsScreenReady(ReadOnlySpan<byte> reply) =>
        reply.Length > 1 && reply[1] == 1;

    /// <summary>Synchronize the receiver's built-in clock (0x28).</summary>
    public static byte[] OledClock(DateTime time)
    {
        var f = new byte[ReportLength];
        f[0] = OledClockCommand;
        f[8] = (byte)(time.Year >> 8);
        f[9] = (byte)time.Year;
        f[10] = (byte)time.Month;
        f[11] = (byte)time.Day;
        f[12] = (byte)time.Hour;
        f[13] = (byte)time.Minute;
        f[14] = (byte)time.Second;
        ApplyBit7Checksum(f);
        return f;
    }

    public static byte[] Legacy64Clock(DateTime time)
    {
        var f = new byte[ReportLength];
        f[0] = 0x09;
        f[1] = 0x50;
        f[3] = 0x3A;
        f[4] = 0xB1;
        f[7] = (byte)(time.Year % 100);
        f[8] = (byte)time.Month;
        f[9] = (byte)time.Day;
        f[10] = (byte)time.Hour;
        f[11] = (byte)time.Minute;
        f[12] = (byte)time.Second;
        f[13] = (byte)time.DayOfWeek;
        f[2] = SumBytes(f, 3);
        return f;
    }

    public static byte[] Legacy64BeginConfig()
    {
        var f = new byte[ReportLength];
        f[0] = 0x03;
        f[2] = 0x50;
        f[3] = 0x00;
        f[4] = 0x01;
        f[5] = 0x47;
        f[1] = SumBytes(f, 2);
        return f;
    }

    public static byte[] Legacy64Dpi(int dpiCount, int currentIndex, int dpi)
    {
        var f = new byte[ReportLength];
        f[0] = 0x03;
        f[2] = 0x50;
        f[3] = (byte)Math.Clamp(dpiCount, 1, 15);
        f[4] = 0x50;
        f[5] = 0x3A;
        f[7] = (byte)(((Math.Clamp(currentIndex, 0, 7) + 1) << 4) |
                      Math.Clamp(dpiCount, 1, 15));

        var encodedDpi = dpi > 30000 ? dpi : Math.Max(1, (dpi * 2 / 100) - 1);
        f[8] = (byte)encodedDpi;
        f[9] = (byte)(encodedDpi >> 8);
        f[10] = 0xFF;
        f[11] = 0xFF;
        f[1] = SumBytes(f, 2);
        return f;
    }

    public static byte[] Legacy64ReportRate(int rateHz)
    {
        var code = rateHz switch
        {
            1000 => 0,
            500 => 1,
            250 => 2,
            125 => 3,
            2000 => 4,
            4000 => 5,
            8000 => 6,
            _ => throw new ArgumentOutOfRangeException(nameof(rateHz), rateHz, "不支持的回报率。"),
        };
        var f = new byte[ReportLength];
        f[0] = 0x03;
        f[2] = 0x50;
        f[3] = 0x01;
        f[4] = 0x31;
        f[5] = 0x35;
        f[6] = 0x01;
        f[7] = (byte)(code << 4 | code);
        f[1] = SumBytes(f, 2);
        return f;
    }

    public static byte[] Legacy64MouseOptions(
        int liftOffDistanceIndex,
        int debounce,
        int sensorFlags,
        int sensorMode)
    {
        var f = new byte[ReportLength];
        f[0] = 0x03;
        f[2] = 0x50;
        f[3] = 0x03;
        f[4] = 0x32;
        f[5] = 0x35;
        f[6] = 0x03;
        f[7] = (byte)Math.Clamp(liftOffDistanceIndex, 0, byte.MaxValue);
        f[8] = (byte)Math.Clamp(debounce, 0, byte.MaxValue);
        f[9] = (byte)((sensorFlags & 0x3F) | ((sensorMode & 0x03) << 6));
        f[1] = SumBytes(f, 2);
        return f;
    }

    public static byte[] Legacy64Sleep(int seconds)
    {
        var minutes = seconds <= 0 ? 0 : Math.Clamp((seconds + 59) / 60, 1, byte.MaxValue);
        var f = new byte[ReportLength];
        f[0] = 0x03;
        f[2] = 0x50;
        f[3] = 0x01;
        f[4] = 0x31;
        f[5] = 0x35;
        f[6] = 0x08;
        f[7] = (byte)minutes;
        f[1] = SumBytes(f, 2);
        return f;
    }

    public static byte[] Legacy64ScreenStart(int frameCount, int frameDelayMs) =>
        Legacy64ScreenControl(0xA0, frameCount, frameDelayMs);

    public static byte[] Legacy64ScreenFinish(int frameCount, int frameDelayMs) =>
        Legacy64ScreenControl(0xA1, frameCount, frameDelayMs);

    public static byte[] Legacy64ScreenCancel(int frameCount, int frameDelayMs) =>
        Legacy64ScreenControl(0xA2, frameCount, frameDelayMs);

    public static byte[] Legacy64ScreenChunk(
        int frameIndex,
        int chunkIndex,
        ReadOnlySpan<byte> data)
    {
        var f = new byte[ReportLength];
        f[0] = 0x09;
        f[1] = 0x50;
        f[3] = 0x3A;
        f[4] = 0xA3;
        f[5] = (byte)frameIndex;
        f[6] = (byte)(chunkIndex >> 8);
        f[7] = (byte)chunkIndex;
        var count = Math.Min(56, data.Length);
        data[..count].CopyTo(f.AsSpan(8));
        f[2] = SumBytes(f, 3);
        return f;
    }

    public static byte[] Legacy64ScreenSwitch(byte mode)
    {
        var f = new byte[ReportLength];
        f[0] = 0x09;
        f[1] = 0x50;
        f[3] = 0x3A;
        f[4] = 0xB2;
        f[5] = (byte)Math.Clamp((int)mode, 0, 5);
        f[2] = SumBytes(f, 3);
        return f;
    }

    public static byte[] Legacy64KeyBinding(int matrixIndex, ReadOnlySpan<byte> target)
    {
        var f = new byte[ReportLength];
        f[0] = 0x03;
        f[2] = 0x50;
        f[3] = 0x04;
        f[4] = 0x20;
        f[5] = 0x30;
        f[6] = (byte)Math.Clamp(matrixIndex * 4, 0, byte.MaxValue);
        for (var index = 0; index < Math.Min(4, target.Length); index++)
            f[7 + index] = target[index];
        f[1] = SumBytes(f, 2);
        return f;
    }

    /// <summary>
    /// Official legacy64 configuration read frame.
    /// <para>
    /// Captured verbatim from the vendor driver startup transaction:
    /// <c>03 &lt;sum&gt; 50 00 &lt;type&gt; 4F &lt;probe&gt;</c>. The vendor driver
    /// sweeps <c>type</c>/<c>probe</c> pairs and reads the reply that
    /// <c>DeviceIoControl(HIDD_SET_FEATURE)</c> returns in the same buffer.
    /// </para>
    /// </summary>
    public static byte[] Legacy64ConfigRead(byte type, byte probe)
    {
        var f = new byte[ReportLength];
        f[0] = 0x03;
        f[2] = 0x50;
        f[3] = 0x00;
        f[4] = type;
        f[5] = 0x4F;
        f[6] = probe;
        f[1] = SumBytes(f, 2);
        return f;
    }

    /// <summary>
    /// Configuration read that starts the key-matrix stream at slot 0.
    /// </summary>
    public const byte Legacy64KeyBlock0Type = 0x05;

    /// <summary>
    /// Configuration read that continues the key-matrix stream at slot 2.
    /// </summary>
    public const byte Legacy64KeyBlock1Type = 0x06;

    /// <summary>Offset of the configuration payload inside a read reply.</summary>
    public const int Legacy64ConfigPayloadOffset = 6;

    /// <summary>Number of payload bytes one configuration read returns.</summary>
    public const int Legacy64ConfigWindowLength = 10;

    /// <summary>
    /// Validates the reply of a configuration read. A read echoes its
    /// <c>type</c> in byte 4 and its <c>probe</c> in byte 5, so it cannot use the
    /// key-write ACK validator.
    /// </summary>
    public static bool TryValidateLegacy64ConfigReadAck(
        ReadOnlySpan<byte> request,
        ReadOnlySpan<byte> response,
        out string error)
    {
        error = "";
        if (request.Length < 7)
        {
            error = "读取帧长度不足，无法核对 ACK。";
            return false;
        }
        if (response.Length < Legacy64ConfigPayloadOffset + Legacy64ConfigWindowLength)
        {
            error = $"回读长度不足：收到 {response.Length} 字节，需要 " +
                $"{Legacy64ConfigPayloadOffset + Legacy64ConfigWindowLength} 字节。";
            return false;
        }
        if (response[0] != 0x03 || response[1] != 0x50 || response[3] != 0x0B)
        {
            error = "回读头部不匹配：" +
                $"{Convert.ToHexString(response[..Math.Min(6, response.Length)])}。";
            return false;
        }
        if (response[2] != 0)
        {
            error = $"接收器返回状态 {response[2]}（忙、休眠或暂未就绪）。";
            return false;
        }
        if (response[4] != request[4])
        {
            error = $"回读类型不匹配：期望 0x{request[4]:X2}，实际 0x{response[4]:X2}。";
            return false;
        }
        if (response[5] != request[6])
        {
            error = $"回读探针不匹配：期望 0x{request[6]:X2}，实际 0x{response[5]:X2}。";
            return false;
        }
        return true;
    }

    public static bool TryGetLegacy64AckStatus(
        ReadOnlySpan<byte> response,
        out byte status)
    {
        status = 0;
        if (response.Length < 4 ||
            response[0] != 0x03 ||
            response[1] != 0x50)
            return false;
        status = response[2];
        return true;
    }

    public static bool TryValidateLegacy64CommandAck(
        ReadOnlySpan<byte> request,
        ReadOnlySpan<byte> response,
        out string error)
    {
        error = "";
        if (request.Length < 6)
        {
            error = "请求帧长度不足，无法核对 ACK。";
            return false;
        }
        if (response.Length < 6)
        {
            error = $"ACK 长度不足：收到 {response.Length} 字节，至少需要 6 字节。";
            return false;
        }
        if (response[0] != 0x03 || response[1] != 0x50 || response[3] != 0x0B)
        {
            error =
                $"ACK 头部不匹配：实际 " +
                $"{Convert.ToHexString(response[..Math.Min(6, response.Length)])}。";
            return false;
        }
        if (response[2] != 0)
        {
            error = response[2] switch
            {
                1 => "接收器返回状态 1（忙、休眠或暂未就绪）。",
                2 => "接收器返回状态 2（忙、休眠或暂未就绪）。",
                _ => $"接收器返回未知状态 {response[2]}。",
            };
            return false;
        }
        if (response[4] != request[4])
        {
            error =
                $"ACK 命令类型不匹配：期望 0x{request[4]:X2}，" +
                $"实际 0x{response[4]:X2}。";
            return false;
        }
        if (response[5] != request[5])
        {
            error =
                $"ACK 子命令不匹配：期望 0x{request[5]:X2}，" +
                $"实际 0x{response[5]:X2}。";
            return false;
        }
        return true;
    }

    /// <summary>Enable or disable automatic screen-menu cycling (0x2F).</summary>
    public static byte[] ScreenMenu(bool enabled, byte interval)
    {
        var f = new byte[ReportLength];
        f[0] = ScreenMenuCommand;
        f[1] = enabled ? (byte)1 : (byte)0;
        f[2] = interval;
        ApplyBit7Checksum(f);
        return f;
    }

    /// <summary>Erase the receiver's image flash (0xAC).</summary>
    public static byte[] FlashChipErase()
    {
        var f = new byte[ReportLength];
        f[0] = FlashChipEraseCommand;
        ApplyBit7Checksum(f);
        return f;
    }

    // --- mouse tuning (CommonMSCH585, commands are 9-byte reports) ---------
    public static byte[] SetDebounce(byte value) => DeviceCommand(0x04, value);
    public static byte[] SetSleep24G(int seconds) => DeviceCommand(0x06, (byte)seconds, (byte)(seconds >> 8));
    public static byte[] SetSleepBluetooth(int seconds) => DeviceCommand(0x07, (byte)seconds, (byte)(seconds >> 8));
    public static byte[] SetReportRate(int rateHz) => DeviceCommand(0x08, EncodeReportRate(rateHz));
    public static byte[] SetFastTap(bool enabled) => DeviceCommand(0x0C, enabled ? (byte)1 : (byte)0);
    public static byte[] SetLiftOffDistance(byte index) => DeviceCommand(0x11, index);
    public static byte[] SetAngleSnap(bool enabled) => DeviceCommand(0x12, enabled ? (byte)1 : (byte)0);
    public static byte[] SetRippleCorrection(bool enabled) => DeviceCommand(0x13, enabled ? (byte)1 : (byte)0);
    public static byte[] SetMotionSync(bool enabled) => DeviceCommand(0x14, enabled ? (byte)1 : (byte)0);
    public static byte[] SetSensorFps20000(bool enabled) => DeviceCommand(0x15, enabled ? (byte)1 : (byte)0);
    public static byte[] SetSensorScanBoost(bool enabled) => SetSensorFps20000(enabled);
    public static byte[] SetSensorAngle(int degrees) =>
        DeviceCommand(0x18, (byte)(degrees < 0 ? 256 + Math.Clamp(degrees, -128, -1) : Math.Clamp(degrees, 0, 127)));

    public static byte EncodeReportRate(int rateHz) => rateHz switch
    {
        8000 => 0x81,
        4000 => 0x82,
        2000 => 0x84,
        1000 => 0x01,
        500 => 0x02,
        250 => 0x04,
        125 => 0x08,
        _ => throw new ArgumentOutOfRangeException(nameof(rateHz), rateHz, "不支持的回报率。"),
    };

    private static byte[] DeviceCommand(params byte[] command) => Ry5088Protocol.Encode(command);

    private static void ApplyBit7Checksum(byte[] frame)
    {
        var sum = 0;
        for (var i = 0; i < 7; i++) sum += frame[i];
        frame[7] = (byte)(255 - (sum & 0xFF));
    }

    /// <summary>
    /// 0xF1 reads the dongle device id. The web driver calls this once on
    /// connect (dongleWhoAmI) before any config traffic is accepted.
    /// </summary>
    public static byte[] ReadDongleId()
    {
        var f = new byte[ReportLength];
        f[0] = 0xF1;
        return f;
    }

    /// <summary>
    /// 0x8F reads the paired device id over the currently selected 2.4G
    /// channel. Must be preceded by 0xF6 target selection.
    /// </summary>
    public static byte[] ReadNormalId()
    {
        var f = new byte[ReportLength];
        f[0] = 0x8F;
        // Bit7 checksum over bytes 0..6, stored at [7].
        var sum = 0;
        for (var i = 0; i < 7; i++) sum += f[i];
        f[7] = (byte)(255 - (sum & 0xFF));
        return f;
    }

    public static byte[] MouseQuery(byte command, byte parameter = 0)
    {
        var f = new byte[ReportLength];
        f[0] = command;
        f[1] = parameter;
        ApplyBit7Checksum(f);
        return f;
    }

    /// <summary>
    /// Write the DPI table and active slot using CommonMSCH585.setDPI.
    /// </summary>
    public static byte[] WriteDpi(
        ReadOnlySpan<ushort> dpi,
        int currentIndex,
        byte profile = 0,
        ReadOnlySpan<byte> colors = default)
    {
        var f = new byte[ReportLength];
        f[0] = 0x10;
        f[1] = profile > 7 ? (byte)0 : profile;
        f[2] = (byte)Math.Clamp(currentIndex, 0, 7);
        f[3] = (byte)Math.Min(dpi.Length, 8);

        byte[] defaultColors =
        [
            0xFF, 0x00, 0x00,
            0x00, 0xFF, 0x00,
            0x00, 0x00, 0xFF,
            0xFF, 0xFF, 0x00,
            0x00, 0xFF, 0xFF,
            0xFF, 0x00, 0xFF,
            0xFF, 0xFF, 0xFF,
            0x00, 0x00, 0x00,
        ];
        for (var i = 0; i < 8; i++)
        {
            var v = i < dpi.Length ? dpi[i] : (ushort)0;
            f[8 + i * 2] = (byte)(v & 0xFF);
            f[9 + i * 2] = (byte)(v >> 8);
            f[24 + i * 2] = (byte)(v & 0xFF);
            f[25 + i * 2] = (byte)(v >> 8);
            var colorIndex = i * 3;
            f[40 + colorIndex] = colors.Length >= 24 ? colors[colorIndex] : defaultColors[colorIndex];
            f[41 + colorIndex] = colors.Length >= 24 ? colors[colorIndex + 1] : defaultColors[colorIndex + 1];
            f[42 + colorIndex] = colors.Length >= 24 ? colors[colorIndex + 2] : defaultColors[colorIndex + 2];
        }
        ApplyBit7Checksum(f);
        return f;
    }

    public static byte[] WriteDpi(ushort[] dpi, int currentIndex, byte profile = 0) =>
        WriteDpi(dpi.AsSpan(), currentIndex, profile);

    /// <summary>
    /// Write one M5 Pro key mapping. The four target bytes are the same
    /// matrix used by the web driver's setKeyConfigSimple command.
    /// </summary>
    public static byte[] SetKeyBinding(int matrixIndex, ReadOnlySpan<byte> target)
    {
        var f = new byte[ReportLength];
        f[0] = 0x00;
        f[1] = (byte)Math.Clamp(matrixIndex, 0, byte.MaxValue);
        for (var i = 0; i < Math.Min(4, target.Length); i++) f[8 + i] = target[i];
        ApplyBit7Checksum(f);
        return f;
    }

    /// <summary>Write one 56-byte chunk of a 256-byte macro payload.</summary>
    public static byte[] SetMacroChunk(int macroSlot, int chunkIndex, bool isLast, ReadOnlySpan<byte> data)
    {
        var f = new byte[ReportLength];
        f[0] = 0x03;
        f[1] = (byte)Math.Clamp(macroSlot, 0, 49);
        f[2] = (byte)Math.Clamp(chunkIndex, 0, 4);
        f[3] = (byte)Math.Min(56, data.Length);
        f[4] = isLast ? (byte)1 : (byte)0;
        var count = Math.Min(56, data.Length);
        data[..count].CopyTo(f.AsSpan(8));
        ApplyBit7Checksum(f);
        return f;
    }

    public static byte[] SetAllMouseParams0(
        byte profile,
        byte debounce,
        byte scrollUpTime,
        int sleep24GSeconds,
        int sleepBluetoothSeconds,
        int reportRateHz,
        byte liftOffDistanceIndex,
        bool angleSnap,
        bool rippleCorrection,
        bool motionSync,
        ReadOnlySpan<int> reportRates,
        byte lowLatency = 0)
    {
        var f = new byte[ReportLength];
        f[0] = 0x1F;
        f[8] = profile;
        f[9] = debounce;
        f[10] = scrollUpTime;
        f[11] = (byte)sleep24GSeconds;
        f[12] = (byte)(sleep24GSeconds >> 8);
        f[13] = (byte)sleepBluetoothSeconds;
        f[14] = (byte)(sleepBluetoothSeconds >> 8);
        f[15] = EncodeReportRate(reportRateHz);
        f[16] = liftOffDistanceIndex;
        f[17] = angleSnap ? (byte)1 : (byte)0;
        f[18] = rippleCorrection ? (byte)1 : (byte)0;
        f[19] = motionSync ? (byte)1 : (byte)0;
        for (var index = 0; index < Math.Min(8, reportRates.Length); index++)
            f[20 + index] = EncodeReportRate(reportRates[index]);
        f[40] = lowLatency;
        ApplyBit7Checksum(f);
        return f;
    }

    /// <summary>Parse the 0xF7 status reply.</summary>
    public static RongYuanStatus ParseStatus(ReadOnlySpan<byte> reply)
    {
        if (reply.Length < 10) return default;
        var mode = reply[6];
        return new RongYuanStatus
        {
            IsValid = mode is 1 or 2 or 3,
            Mode = mode,
            KeyboardBattery = reply[1],
            MouseBattery = reply[2],
            Count = reply[7],
            IsKeyboardOnline = reply[3] == 0,
            IsMouseOnline = reply[4] == 0,
            MouseCanSend = reply[5] == 1,
            IsRFBoot = reply[8] == 1,
            Raw = reply.ToArray(),
        };
    }

    public static RongYuanStatus ParseLegacy64Status(ReadOnlySpan<byte> reply)
    {
        if (reply.Length < 4 || reply[0] != 0x09) return default;
        var battery = reply[3] is > 0 and <= 100 ? reply[3] : (byte)0;
        return new RongYuanStatus
        {
            IsValid = true,
            Mode = 2,
            MouseBattery = battery,
            IsMouseOnline = true,
            MouseCanSend = reply[1] == 0,
            Raw = reply.ToArray(),
        };
    }

    private static byte SumBytes(byte[] data, int start)
    {
        var sum = 0;
        for (var index = start; index < data.Length; index++)
            sum += data[index];
        return (byte)sum;
    }

    private static byte[] Legacy64ScreenControl(
        byte operation,
        int frameCount,
        int frameDelayMs)
    {
        var f = new byte[ReportLength];
        f[0] = 0x09;
        f[1] = 0x50;
        f[3] = 0x3A;
        f[4] = operation;
        f[5] = 0x00;
        f[6] = (byte)Math.Clamp(frameCount, 0, byte.MaxValue);
        f[7] = 0x00;
        f[8] = (byte)Math.Clamp(frameDelayMs, 0, byte.MaxValue);
        f[2] = SumBytes(f, 3);
        return f;
    }
}

public readonly record struct RongYuanStatus
{
    public bool IsValid { get; init; }
    public byte Mode { get; init; }
    public byte KeyboardBattery { get; init; }
    public byte MouseBattery { get; init; }
    public byte Count { get; init; }
    public bool IsKeyboardOnline { get; init; }
    public bool IsMouseOnline { get; init; }
    public bool MouseCanSend { get; init; }
    public bool IsRFBoot { get; init; }
    public byte[] Raw { get; init; }
}
