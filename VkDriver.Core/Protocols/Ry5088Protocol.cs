using System.Buffers.Binary;

namespace VkDriver.Core.Protocols;

/// <summary>
/// Verified RY5088 keyboard protocol recovered from the shipped Valkyrie
/// Driver 3.2.19 implementation. Commands are 9-byte Feature Reports and may
/// grow to carry a 56-byte data block after the 8-byte command header.
/// </summary>
public static class Ry5088Protocol
{
    public const int CommandLength = 9;
    public const int DataBlockLength = 56;
    public const int MatrixBlockCount = 8;
    public const int MatrixBytes = MatrixBlockCount * 64;
    public const int MacroBlockCount = 5;
    public const int LightPictureBlockCount = 7;

    public enum ChecksumMode
    {
        Bit7 = 0,
        Bit8 = 1,
        None = 2,
    }

    public static class Command
    {
        public const byte Reset = 0x01;
        public const byte SetReportRate = 0x03;
        public const byte SetProfile = 0x04;
        public const byte SetDebounce = 0x06;
        public const byte SetLight = 0x07;
        public const byte SetSideLight = 0x08;
        public const byte SetKeyboardOptions = 0x09;
        public const byte SetKeyMatrix = 0x0A;
        public const byte SetMacro = 0x0B;
        public const byte SetUserPicture = 0x0C;
        public const byte SetFnMatrix = 0x10;
        public const byte SetSleepTime = 0x11;
        public const byte SetUserGif = 0x12;
        public const byte SetMagneticReport = 0x1B;
        public const byte SetMagneticCalibration = 0x1C;
        public const byte SetMaximumCalibration = 0x1E;
        public const byte SetMultiMagnetic = 0x65;

        public const byte GetRfVersion = 0x80;
        public const byte GetReportRate = 0x83;
        public const byte GetProfile = 0x84;
        public const byte GetLedOnOff = 0x85;
        public const byte GetDebounce = 0x86;
        public const byte GetLight = 0x87;
        public const byte GetSideLight = 0x88;
        public const byte GetKeyboardOptions = 0x89;
        public const byte GetKeyMatrix = 0x8A;
        public const byte GetMacro = 0x8B;
        public const byte GetUserPicture = 0x8C;
        public const byte GetUsbVersion = 0x8F;
        public const byte GetFnMatrix = 0x90;
        public const byte GetSleepTime = 0x91;
        public const byte GetMultiMagnetic = 0xE5;

        public const byte DongleStatus = 0xF7;
        public const byte DongleSelectDevice = 0xF6;
        public const byte DongleNoticeRead = 0xFC;
    }

    public static class MagneticOperation
    {
        public const byte Travel = 0;
        public const byte LiftTravel = 1;
        public const byte RapidPressTravel = 2;
        public const byte RapidReleaseTravel = 3;
        public const byte DynamicTravel = 4;
        public const byte MtTime = 5;
        public const byte BottomDeadZone = 6;
        public const byte Mode = 7;
        public const byte DksStage = 8;
        public const byte SnapTarget = 9;
        public const byte AllDksFlags = 10;
        public const byte TopDeadZone = 251;
        public const byte AxleType = 252;
        public const byte CalibrationTravel = 254;
    }

    public static byte[] Encode(ReadOnlySpan<byte> command, ChecksumMode checksum = ChecksumMode.Bit7)
    {
        var frame = new byte[Math.Max(CommandLength, command.Length)];
        command.CopyTo(frame);

        switch (checksum)
        {
            case ChecksumMode.Bit7:
            {
                var sum = 0;
                for (var i = 0; i < 7; i++) sum += frame[i];
                frame[7] = (byte)(255 - (sum & 0xFF));
                break;
            }
            case ChecksumMode.Bit8:
            {
                var sum = 0;
                for (var i = 0; i < 8; i++) sum += frame[i];
                frame[8] = (byte)(255 - (sum & 0xFF));
                break;
            }
        }

        return frame;
    }

    public static byte[] ReadDeviceId() =>
        Encode([Command.GetUsbVersion], ChecksumMode.Bit7);

    public static byte[] ReadRfVersion() =>
        Encode([Command.GetRfVersion], ChecksumMode.Bit7);

    public static byte[] ReadReportRate() =>
        Encode([Command.GetReportRate], ChecksumMode.Bit7);

    public static byte[] WriteReportRate(int rateHz)
    {
        var encoded = rateHz switch
        {
            8000 => 0,
            4000 => 1,
            2000 => 2,
            1000 => 3,
            500 => 4,
            250 => 5,
            125 => 6,
            _ => throw new ArgumentOutOfRangeException(nameof(rateHz), rateHz, "Unsupported report rate."),
        };
        return Encode([Command.SetReportRate, 0, (byte)encoded], ChecksumMode.Bit7);
    }

    public static int DecodeReportRate(byte value) => value switch
    {
        0 => 8000,
        1 => 4000,
        2 => 2000,
        3 => 1000,
        4 => 500,
        5 => 250,
        6 => 125,
        _ => 0,
    };

    public static byte[] ReadProfile() =>
        Encode([Command.GetProfile], ChecksumMode.Bit7);

    public static byte[] WriteProfile(int profile)
    {
        if (profile is < 0 or > 3)
            throw new ArgumentOutOfRangeException(nameof(profile));
        return Encode([Command.SetProfile, (byte)profile], ChecksumMode.Bit7);
    }

    public static byte[] ReadDebounce() =>
        Encode([Command.GetDebounce], ChecksumMode.Bit7);

    public static byte[] WriteDebounce(int debounce) =>
        Encode([Command.SetDebounce, (byte)Math.Clamp(debounce, 1, 10)], ChecksumMode.Bit7);

    public static byte[] ReadKeyboardOptions() =>
        Encode([Command.GetKeyboardOptions], ChecksumMode.Bit7);

    public static byte[] WriteKeyboardOptions(Ry5088KeyboardOptions options) =>
        Encode(
        [
            Command.SetKeyboardOptions,
            (byte)options.System,
            (byte)options.FnProfile,
            (byte)(options.AntiMistouch ? 1 : 0),
            (byte)Math.Clamp(options.RtStabPercent / 25, 0, 5),
            (byte)(options.WasdSwap ? 1 : 0),
            (byte)(options.LockWin ? 1 : 0),
        ],
        ChecksumMode.Bit7);

    public static byte[] ReadSleepTime() =>
        Encode([Command.GetSleepTime], ChecksumMode.Bit7);

    public static byte[] WriteSleepTime(Ry5088SleepTime sleep)
    {
        var payload = new byte[64];
        payload[0] = Command.SetSleepTime;
        var frame = Encode(payload, ChecksumMode.Bit7);
        var span = frame.AsSpan();
        BinaryPrimitives.WriteUInt16LittleEndian(span[8..10], (ushort)Math.Clamp(sleep.BluetoothMinutes, 0, ushort.MaxValue));
        BinaryPrimitives.WriteUInt16LittleEndian(span[10..12], (ushort)Math.Clamp(sleep.WirelessMinutes, 0, ushort.MaxValue));
        BinaryPrimitives.WriteUInt16LittleEndian(span[12..14], (ushort)Math.Clamp(sleep.DeepBluetoothMinutes, 0, ushort.MaxValue));
        BinaryPrimitives.WriteUInt16LittleEndian(span[14..16], (ushort)Math.Clamp(sleep.DeepWirelessMinutes, 0, ushort.MaxValue));
        return frame;
    }

    public static byte[] ReadKeyMatrixBlock(int profile, int sonProfile, int block) =>
        Encode(
        [
            Command.GetKeyMatrix,
            (byte)profile,
            0xFF,
            (byte)block,
            (byte)sonProfile,
        ],
        ChecksumMode.Bit7);

    public static byte[] WriteKeyMatrixSimple(int profile, int slot, int sonProfile, ReadOnlySpan<byte> matrix)
    {
        RequireMatrix(matrix, nameof(matrix));
        return Encode(
        [
            Command.SetKeyMatrix,
            (byte)profile,
            (byte)slot,
            0,
            0,
            1,
            (byte)sonProfile,
            0,
            matrix[0],
            matrix[1],
            matrix[2],
            matrix[3],
        ],
        ChecksumMode.Bit7);
    }

    public static byte[] WriteKeyMatrixBlock(
        int profile,
        int sonProfile,
        int block,
        int length,
        bool last,
        ReadOnlySpan<byte> data)
    {
        if (length is < 0 or > DataBlockLength)
            throw new ArgumentOutOfRangeException(nameof(length));
        return BuildDataBlock(
            [
                Command.SetKeyMatrix,
                (byte)profile,
                0xFF,
                (byte)block,
                (byte)length,
                (byte)(last ? 1 : 0),
                (byte)sonProfile,
                0,
            ],
            data[..Math.Min(length, data.Length)]);
    }

    public static byte[] ReadFnMatrixBlock(int system, int profile, int block) =>
        Encode(
        [
            Command.GetFnMatrix,
            (byte)system,
            (byte)profile,
            0xFF,
            (byte)block,
        ],
        ChecksumMode.Bit7);

    public static byte[] WriteFnMatrixSimple(int system, int profile, int slot, ReadOnlySpan<byte> matrix)
    {
        RequireMatrix(matrix, nameof(matrix));
        return Encode(
        [
            Command.SetFnMatrix,
            (byte)system,
            (byte)profile,
            (byte)slot,
            0,
            0,
            0,
            0,
            matrix[0],
            matrix[1],
            matrix[2],
            matrix[3],
        ],
        ChecksumMode.Bit7);
    }

    public static byte[] WriteFnMatrixBlock(
        int system,
        int profile,
        int block,
        int length,
        bool last,
        ReadOnlySpan<byte> data)
    {
        if (length is < 0 or > DataBlockLength)
            throw new ArgumentOutOfRangeException(nameof(length));
        return BuildDataBlock(
            [
                Command.SetFnMatrix,
                (byte)system,
                (byte)profile,
                0xFF,
                (byte)block,
                (byte)length,
                (byte)(last ? 1 : 0),
                0,
            ],
            data[..Math.Min(length, data.Length)]);
    }

    public static byte[] ReadLight() =>
        Encode([Command.GetLight], ChecksumMode.Bit7);

    public static byte[] WriteLight(Ry5088LightSetting light) =>
        Encode(
        [
            Command.SetLight,
            (byte)light.EffectIndex,
            (byte)Math.Clamp(4 - light.Speed, 0, 4),
            (byte)Math.Clamp(light.Brightness, 0, 4),
            (byte)((light.Option << 4) | light.Style),
            light.Red,
            light.Green,
            light.Blue,
        ],
        ChecksumMode.Bit8);

    public static byte[] ReadLightPicture(int layer, int block) =>
        Encode(
        [
            Command.GetUserPicture,
            (byte)layer,
            0xFF,
            (byte)block,
        ],
        ChecksumMode.Bit7);

    public static IEnumerable<byte[]> WriteLightPicture(int layer, ReadOnlyMemory<byte> rgb)
    {
        var source = rgb.ToArray();
        for (var block = 0; block < LightPictureBlockCount; block++)
        {
            var data = new byte[DataBlockLength];
            var start = block * DataBlockLength;
            if (start < source.Length)
                Array.Copy(source, start, data, 0, Math.Min(source.Length - start, data.Length));

            yield return BuildDataBlock(
                [
                    Command.SetUserPicture,
                    (byte)layer,
                    0xFF,
                    (byte)block,
                    (byte)(block == LightPictureBlockCount - 1 ? 42 : DataBlockLength),
                    (byte)(block == LightPictureBlockCount - 1 ? 1 : 0),
                    0,
                    0,
                ],
                data);
        }
    }

    public static byte[] ReadMacroBlock(int slot, int block) =>
        Encode(
        [
            Command.GetMacro,
            (byte)slot,
            (byte)block,
        ],
        ChecksumMode.Bit7);

    public static IEnumerable<byte[]> WriteMacro(int slot, ReadOnlyMemory<byte> macro)
    {
        var data = macro.ToArray();
        var meaningfulBlocks = 1;
        for (var block = 0; block < MacroBlockCount; block++)
        {
            var start = block * DataBlockLength;
            if (start >= data.Length) break;
            if (HasNonZero(data.AsSpan(start, Math.Min(DataBlockLength, data.Length - start))))
                meaningfulBlocks = block + 1;
        }

        for (var block = 0; block < meaningfulBlocks; block++)
        {
            var blockData = new byte[DataBlockLength];
            var start = block * DataBlockLength;
            if (start < data.Length)
                Array.Copy(data, start, blockData, 0, Math.Min(DataBlockLength, data.Length - start));

            yield return BuildDataBlock(
                [
                    Command.SetMacro,
                    (byte)slot,
                    (byte)block,
                    (byte)DataBlockLength,
                    (byte)(block == meaningfulBlocks - 1 ? 1 : 0),
                    0,
                    0,
                    0,
                ],
                blockData);
        }
    }

    public static byte[] ReadMultiMagnetic(byte operation, int block) =>
        Encode(
        [
            Command.GetMultiMagnetic,
            operation,
            1,
            (byte)block,
        ],
        ChecksumMode.Bit7);

    public static byte[] WriteMultiMagnetic(
        byte operation,
        int slot,
        bool last,
        ReadOnlySpan<byte> data)
    {
        return BuildDataBlock(
            [
                Command.SetMultiMagnetic,
                operation,
                0,
                (byte)slot,
                (byte)(last ? 1 : 0),
                0,
                0,
                0,
            ],
            data);
    }

    public static byte[] WriteMultiMagneticBlock(
        byte operation,
        int block,
        bool last,
        ReadOnlySpan<byte> data)
    {
        var blockData = new byte[DataBlockLength];
        data[..Math.Min(data.Length, DataBlockLength)]
            .CopyTo(blockData);
        return BuildDataBlock(
            [
                Command.SetMultiMagnetic,
                operation,
                1,
                (byte)block,
                (byte)(last ? 1 : 0),
                0,
                0,
                0,
            ],
            blockData);
    }

    public static IEnumerable<byte[]> WriteMultiMagneticChunks(
        byte operation,
        bool lastOperation,
        ReadOnlyMemory<byte> allData)
    {
        var source = allData.ToArray();
        var chunkCount = Math.Max(1, (source.Length + DataBlockLength - 1) / DataBlockLength);
        for (var chunk = 0; chunk < chunkCount; chunk++)
        {
            var start = chunk * DataBlockLength;
            var data = source.AsSpan(start, Math.Min(DataBlockLength, source.Length - start));
            var header = new byte[8];
            header[0] = Command.SetMultiMagnetic;
            header[1] = operation;
            header[2] = 1;
            header[3] = (byte)chunk;
            header[4] = (byte)(lastOperation && chunk == chunkCount - 1 ? 1 : 0);
            yield return BuildDataBlock(header, data);
        }
    }

    public static byte[] ReadDongleStatus() =>
        [Command.DongleStatus];

    public static byte[] SelectDongleKeyboard() =>
        [Command.DongleSelectDevice, 0x0A];

    public static byte[] NoticeDongleRead() =>
        [Command.DongleNoticeRead];

    public static byte[] CalibrationEnable(bool enabled) =>
        Encode([Command.SetMaximumCalibration, (byte)(enabled ? 1 : 0)], ChecksumMode.Bit7);

    public static byte[] CalibrationSampling(bool enabled) =>
        Encode([Command.SetMagneticCalibration, (byte)(enabled ? 1 : 0)], ChecksumMode.Bit7);

    public static byte[] SetMagneticReporting(bool enabled) =>
        Encode([Command.SetMagneticReport, (byte)(enabled ? 1 : 0)], ChecksumMode.Bit7);

    public static uint DecodeDeviceId(ReadOnlySpan<byte> reply)
    {
        if (reply.Length < 5 || reply[0] != Command.GetUsbVersion) return 0;
        return BinaryPrimitives.ReadUInt32LittleEndian(reply[1..5]);
    }

    public static int DecodeUsbVersion(ReadOnlySpan<byte> reply)
    {
        if (reply.Length < 9 || reply[0] != Command.GetUsbVersion) return 0;
        return reply[7] | reply[8] << 8;
    }

    public static int DecodeRfVersion(ReadOnlySpan<byte> reply)
    {
        if (reply.Length < 3 || reply[0] != Command.GetRfVersion) return 0;
        return reply[1] | reply[2] << 8;
    }

    public static int TravelScaleForFirmware(int firmwareVersion) =>
        firmwareVersion >= 1280 ? 200 : firmwareVersion >= 768 ? 100 : 10;

    public static bool TryDecodeMagneticTravelReport(
        ReadOnlySpan<byte> report,
        int travelScale,
        out double travelMm,
        out int keyIndex)
    {
        var scale = Math.Max(1, travelScale);
        var maxRawTravel = 10 * scale;
        for (var index = 0; index < report.Length; index++)
        {
            if (report[index] != Command.SetMagneticReport) continue;

            // Firmware 774 vendor input: [reportId, 0x1B, low, high, key, ...].
            // If a transport strips the report id, the same fields begin at
            // [0x1B, low, high, key].
            if (index + 2 < report.Length)
            {
                var low = report[index + 1];
                var high = report[index + 2];
                var rawTravel = scale <= 10 ? low : low | high << 8;
                if (rawTravel <= maxRawTravel)
                {
                    travelMm = rawTravel / (double)scale;
                    keyIndex = index + 3 < report.Length && report[index + 3] < 128
                        ? report[index + 3]
                        : -1;
                    return true;
                }
            }
        }

        travelMm = 0;
        keyIndex = -1;
        return false;
    }

    public static Ry5088DongleStatus DecodeDongleStatus(ReadOnlySpan<byte> reply)
    {
        if (reply.Length < 9)
            return default;
        var mode = reply[6];
        var keyboard = new Ry5088PairedStatus(
            CanRead: reply[0] == 1 && mode is 1 or 3,
            CanSend: reply[5] == 1 && mode is 1 or 3,
            Online: reply[3] == 0,
            Battery: reply[1],
            IsRfBoot: reply[8] == 1);
        var mouse = new Ry5088PairedStatus(
            CanRead: reply[0] == 1 && mode is 2 or 3,
            CanSend: reply[5] == 1 && mode is 2 or 3,
            Online: reply[4] == 0,
            Battery: reply[2],
            IsRfBoot: reply[8] == 1);
        return new Ry5088DongleStatus(mode, keyboard, mouse);
    }

    public static Ry5088KeyboardOptions DecodeKeyboardOptions(ReadOnlySpan<byte> reply)
    {
        if (reply.Length < 7 || reply[0] != Command.GetKeyboardOptions)
            return Ry5088KeyboardOptions.Default;
        return new Ry5088KeyboardOptions(
            System: reply[1] switch
            {
                1 => Ry5088System.Mac,
                2 => Ry5088System.Ios,
                3 => Ry5088System.Android,
                _ => Ry5088System.Windows,
            },
            FnProfile: reply[2],
            AntiMistouch: reply[3] != 0,
            RtStabPercent: reply[4] > 5 ? 0 : reply[4] * 25,
            WasdSwap: reply[5] == 1,
            LockWin: reply[6] != 0);
    }

    public static Ry5088SleepTime DecodeSleepTime(ReadOnlySpan<byte> reply)
    {
        if (reply.Length < 16 || reply[0] != Command.GetSleepTime)
            return Ry5088SleepTime.Default;
        return new Ry5088SleepTime(
            BluetoothMinutes: BinaryPrimitives.ReadUInt16LittleEndian(reply[8..10]),
            WirelessMinutes: BinaryPrimitives.ReadUInt16LittleEndian(reply[10..12]),
            DeepBluetoothMinutes: BinaryPrimitives.ReadUInt16LittleEndian(reply[12..14]),
            DeepWirelessMinutes: BinaryPrimitives.ReadUInt16LittleEndian(reply[14..16]));
    }

    public static bool IsReplyTo(ReadOnlySpan<byte> reply, byte command) =>
        reply.Length > 0 && reply[0] == command;

    private static byte[] BuildDataBlock(ReadOnlySpan<byte> header, ReadOnlySpan<byte> data)
    {
        if (header.Length != 8)
            throw new ArgumentException("RY5088 block header must be exactly 8 bytes.", nameof(header));
        var effectiveLength = Math.Min(data.Length, DataBlockLength);
        var frame = new byte[8 + effectiveLength];
        header.CopyTo(frame);
        data[..effectiveLength].CopyTo(frame.AsSpan(8));
        return Encode(frame, ChecksumMode.Bit7);
    }

    private static bool HasNonZero(ReadOnlySpan<byte> data)
    {
        foreach (var value in data)
            if (value != 0) return true;
        return false;
    }

    private static void RequireMatrix(ReadOnlySpan<byte> matrix, string parameterName)
    {
        if (matrix.Length < 4)
            throw new ArgumentException("A matrix binding requires four bytes.", parameterName);
    }
}

public enum Ry5088System
{
    Windows = 0,
    Mac = 1,
    Ios = 2,
    Android = 3,
}

public sealed record Ry5088KeyboardOptions(
    Ry5088System System,
    int FnProfile,
    bool AntiMistouch,
    int RtStabPercent,
    bool WasdSwap,
    bool LockWin)
{
    public static readonly Ry5088KeyboardOptions Default =
        new(Ry5088System.Windows, 0, false, 0, false, false);
}

public sealed record Ry5088SleepTime(
    int BluetoothMinutes,
    int WirelessMinutes,
    int DeepBluetoothMinutes,
    int DeepWirelessMinutes)
{
    public static readonly Ry5088SleepTime Default = new(180, 180, 1680, 1680);
}

public readonly record struct Ry5088PairedStatus(
    bool CanRead,
    bool CanSend,
    bool Online,
    int Battery,
    bool IsRfBoot);

public readonly record struct Ry5088DongleStatus(
    int Mode,
    Ry5088PairedStatus Keyboard,
    Ry5088PairedStatus Mouse);

public sealed record Ry5088LightSetting(
    int EffectIndex,
    int Speed,
    int Brightness,
    int Option,
    int Style,
    byte Red,
    byte Green,
    byte Blue);
