using System.IO;
using System.Text;
using System.Text.Json;
using VkDriver.Core.Devices;
using VkDriver.Core.Protocols;

namespace VkDriver.App.Services;

public static class M2ProSafeKeyPolicy
{
    public static bool TryEncode(
        string function,
        IReadOnlyList<Macro> macros,
        out byte[] target,
        out string error)
    {
        if (!RongYuanBindingCodec.TryEncodeLegacy64(
                function,
                macros,
                out target,
                out error))
            return false;

        if (function.StartsWith(
                RongYuanBindingCodec.MacroPrefix,
                StringComparison.Ordinal))
        {
            error = "为避免执行未经验证的宏槽位，M2 Pro 安全模式暂不支持宏。";
            return false;
        }

        if (target[0] == 1)
        {
            if (target[1] is not (4 or 5))
            {
                error = "M2 Pro 安全模式只允许把侧键映射为“前进”或“后退”。";
                return false;
            }
        }
        else if (target[0] == 0)
        {
            if (target[1] != 0 && target[2] == 0 && target[3] == 0)
            {
                error = "M2 Pro 安全模式暂不支持只绑定修饰键。";
                return false;
            }
        }
        else if (target[0] is not (2 or 5))
        {
            error = "M2 Pro 安全模式不支持该功能类型。";
            return false;
        }

        return true;
    }
}

public sealed class M2ProKeyWriteJournal
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
    };

    private M2ProKeyWriteJournal(
        string path,
        M2ProKeyWriteJournalEntry entry)
    {
        Path = path;
        Entry = entry;
    }

    public string Path { get; }
    internal M2ProKeyWriteJournalEntry Entry { get; }
    public string FileName => System.IO.Path.GetFileName(Path);

    public static string DirectoryPath => System.IO.Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "VkDriver",
        "key-write-backups");

    public static M2ProKeyWriteJournal Create(
        string deviceId,
        string keyId,
        string function,
        string previousFunction,
        byte[] target,
        byte[] beginFrame,
        byte[] keyFrame)
    {
        Directory.CreateDirectory(DirectoryPath);
        var stamp = DateTimeOffset.Now.ToString("yyyyMMdd-HHmmssfff");
        var path = System.IO.Path.Combine(
            DirectoryPath,
            $"{stamp}-{deviceId}-{keyId}.json");
        var entry = new M2ProKeyWriteJournalEntry
        {
            CreatedAt = DateTimeOffset.Now,
            DeviceId = deviceId,
            KeyId = keyId,
            PreviousFunction = previousFunction,
            Function = function,
            TargetHex = Convert.ToHexString(target),
            BeginFrameHex = Convert.ToHexString(beginFrame),
            KeyFrameHex = Convert.ToHexString(keyFrame),
            State = "prepared",
        };
        var journal = new M2ProKeyWriteJournal(path, entry);
        journal.Save();
        return journal;
    }

    public void Advance(string state, string? error = null)
    {
        Entry.State = state;
        Entry.UpdatedAt = DateTimeOffset.Now;
        Entry.Error = error;
        Save();
    }

    public static bool HasUnresolvedAttempt(string deviceId)
    {
        try
        {
            if (!Directory.Exists(DirectoryPath))
                return false;
            foreach (var file in Directory.EnumerateFiles(DirectoryPath, "*.json"))
            {
                if (!TryLoadEntry(file, out var entry))
                    return true;
                if (entry == null)
                    return true;
                if (string.Equals(entry.DeviceId, deviceId, StringComparison.Ordinal) &&
                    !IsClosedState(entry.State))
                    return true;
            }
            return false;
        }
        catch
        {
            return true;
        }
    }

    public static bool AbandonUnresolved(string deviceId, string reason)
    {
        try
        {
            Directory.CreateDirectory(DirectoryPath);
            foreach (var file in Directory.EnumerateFiles(DirectoryPath, "*.json"))
            {
                if (!TryLoadEntry(file, out var entry) || entry == null)
                {
                    File.Move(
                        file,
                        $"{file}.invalid-{DateTimeOffset.Now:yyyyMMddHHmmssfff}",
                        overwrite: false);
                    continue;
                }
                if (!string.Equals(entry.DeviceId, deviceId, StringComparison.Ordinal) ||
                    IsClosedState(entry.State))
                    continue;
                entry.State = "abandoned";
                entry.UpdatedAt = DateTimeOffset.Now;
                entry.Error = reason;
                SaveEntry(file, entry);
            }
            return true;
        }
        catch
        {
            return false;
        }
    }

    private void Save() => SaveEntry(Path, Entry);

    private static void SaveEntry(
        string path,
        M2ProKeyWriteJournalEntry entry)
    {
        Directory.CreateDirectory(DirectoryPath);
        var temp = path + ".tmp";
        var json = JsonSerializer.Serialize(entry, JsonOptions);
        using (var stream = new FileStream(
                   temp,
                   FileMode.Create,
                   FileAccess.Write,
                   FileShare.None))
        using (var writer = new StreamWriter(
                   stream,
                   new UTF8Encoding(encoderShouldEmitUTF8Identifier: false)))
        {
            writer.Write(json);
            writer.Flush();
            stream.Flush(flushToDisk: true);
        }
        File.Move(temp, path, overwrite: true);
    }

    private static bool TryLoadEntry(
        string path,
        out M2ProKeyWriteJournalEntry? entry)
    {
        try
        {
            entry = JsonSerializer.Deserialize<M2ProKeyWriteJournalEntry>(
                File.ReadAllText(path),
                JsonOptions);
            return entry != null;
        }
        catch
        {
            entry = null;
            return false;
        }
    }

    private static bool IsClosedState(string state) =>
        state is "completed" or "aborted" or "abandoned";
}

public sealed class M2ProKeyWriteJournalEntry
{
    public int Version { get; set; } = 1;
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
    public string DeviceId { get; set; } = "";
    public string KeyId { get; set; } = "";
    public string PreviousFunction { get; set; } = "";
    public string Function { get; set; } = "";
    public string TargetHex { get; set; } = "";
    public string BeginFrameHex { get; set; } = "";
    public string KeyFrameHex { get; set; } = "";
    public string State { get; set; } = "prepared";
    public string? Error { get; set; }
}
