// ============================================================================
// DueDone / Rixu · 文件职责与维护注释
// 运行维护说明（与 `运行维护说明.md` 配套）：
// 本地 JSON 持久化：Load 读取 rixu-data.json 并规范化；文件缺失用默认值，损坏时重命名备份并回退；
// Save 通过临时文件 + 原子替换落盘，写失败向上抛出。它是领域层唯一直接做文件 IO 的类。
// 维护要点：不要在页面直接写文件；新增持久化字段必须有默认值/兼容旧文件，避免破坏用户数据。
// ============================================================================
using System.Globalization;
using System.Text;
using System.Text.Json;

namespace Rixu.Core;

public sealed class PlanRepository
{
    private static readonly JsonSerializerOptions SerializerOptions = new()
    {
        PropertyNameCaseInsensitive = true,
        WriteIndented = true
    };

    public PlanRepository(string filePath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(filePath);
        FilePath = Path.GetFullPath(filePath);
        HistoryArchive = new HistoryArchiveStore(
            Path.Combine(Path.GetDirectoryName(FilePath) ?? ".", "history"));
        Data = CreateDefaultData();
    }

    public string FilePath { get; }
    public HistoryArchiveStore HistoryArchive { get; }
    public string? LastHistorySaveError { get; private set; }

    public PlannerData Data { get; private set; }

    /// <summary>
    /// Loads the plan file. A missing file yields clean defaults. A syntactically or structurally
    /// broken JSON document is moved aside to a backup and replaced in memory by clean defaults.
    /// I/O errors (as opposed to data corruption) are allowed to reach the caller.
    /// </summary>
    public void Load()
    {
        if (!File.Exists(FilePath))
        {
            Data = CreateDefaultData();
            return;
        }

        PlannerData? loaded;
        try
        {
            // ReadAllText detects a UTF-8/UTF-16 byte-order mark, unlike reading the stream as
            // raw UTF-8 JSON bytes.
            var json = File.ReadAllText(FilePath, Encoding.UTF8);
            loaded = JsonSerializer.Deserialize<PlannerData>(json, SerializerOptions);
            if (loaded is null)
            {
                throw new JsonException("计划文件的根节点为空。");
            }

            PlannerRules.Normalize(loaded);
        }
        catch (Exception ex) when (ex is JsonException or NotSupportedException or FormatException
                                       or InvalidOperationException or ArgumentException or OverflowException)
        {
            BackupCorruptFile();
            Data = CreateDefaultData();
            return;
        }

        Data = loaded;
    }

    /// <summary>
    /// Serializes to a uniquely named temporary file in the destination directory, flushes it to
    /// disk, and then replaces the destination with a single move operation on the same volume.
    /// Any failure is propagated to the caller; the previous destination file is left untouched
    /// unless the final replace itself succeeded.
    /// </summary>
    public void Save()
    {
        var directory = Path.GetDirectoryName(FilePath)
                        ?? throw new InvalidOperationException("计划文件路径没有父目录。");
        Directory.CreateDirectory(directory);

        var tempPath = Path.Combine(
            directory,
            "." + Path.GetFileName(FilePath) + "." + Guid.NewGuid().ToString("N") + ".tmp");

        try
        {
            using (var stream = new FileStream(
                       tempPath,
                       FileMode.CreateNew,
                       FileAccess.Write,
                       FileShare.None,
                       bufferSize: 4096,
                       FileOptions.WriteThrough))
            {
                JsonSerializer.Serialize(stream, Data, SerializerOptions);
                stream.Flush(flushToDisk: true);
            }

            File.Move(tempPath, FilePath, overwrite: true);
        }
        finally
        {
            if (File.Exists(tempPath))
            {
                try
                {
                    File.Delete(tempPath);
                }
                catch (IOException)
                {
                    // Preserve the original save exception. An orphaned hidden temp file is
                    // preferable to hiding why the save failed.
                }
                catch (UnauthorizedAccessException)
                {
                    // Same as above: never mask the failure that caused the save to abort.
                }
            }
        }

        // The main file is authoritative for active plans/reminders. Permanent history is
        // archived after a successful main-file commit; failures must not break normal task
        // saving because the hot copy remains in the main file for 30 days and can be retried.
        try
        {
            HistoryArchive.SyncFromData(Data, DateTimeOffset.Now);
            LastHistorySaveError = null;
        }
        catch (Exception ex)
        {
            LastHistorySaveError = ex.Message;
            System.Diagnostics.Debug.WriteLine($"History archive save failed: {ex}");
        }
    }

    private static PlannerData CreateDefaultData()
    {
        var data = new PlannerData();
        PlannerRules.Normalize(data);
        return data;
    }

    private void BackupCorruptFile()
    {
        var backupPath = FilePath + ".corrupt.bak";
        if (File.Exists(backupPath) || Directory.Exists(backupPath))
        {
            var timestamp = DateTime.UtcNow.ToString("yyyyMMddHHmmssfff", CultureInfo.InvariantCulture);
            var suffix = Guid.NewGuid().ToString("N")[..8];
            backupPath = FilePath + ".corrupt-" + timestamp + "-" + suffix + ".bak";
        }

        // Rename rather than copy so the broken file is not loaded again on the next start.
        File.Move(FilePath, backupPath);
    }
}
