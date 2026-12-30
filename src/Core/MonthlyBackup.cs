// ============================================================================
// DueDone / Rixu · 文件职责与维护注释
// 运行维护说明（与 `运行维护说明.md` 配套）：
// 备份文件格式与 DTO：定义 rixu-monthly-backup v1 JSON、可选 RangeStart/RangeEnd（旧备份仅 Month）、
// Days/事项/未来提醒/Recent Reviews（记录快照）的数据形态，以及预览 MonthlyBackupPreview、导入结果 MonthlyImportResult。
// MonthlyBackupCodec 负责序列化、解析与结构校验；这里是纯数据/格式层，不写文件、不改服务状态。
// 维护要点：格式字段名属于兼容契约（旧备份无 Range 仍须可读），变更需同步测试与导入预览。
// ============================================================================
using System.Text.Encodings.Web;
using System.Text.Json;

namespace Rixu.Core;

/// <summary>
/// A schedule-window backup. Current files record the editable window
/// [RangeStart, RangeEnd] plus an optional snapshot of recent record reviews;
/// older files only have Month and are treated as that month's range.
/// It contains no global settings.
/// </summary>
public sealed class MonthlyBackupDocument
{
    public string Format { get; set; } = MonthlyBackupCodec.FormatId;
    public int Version { get; set; } = MonthlyBackupCodec.CurrentVersion;
    public string Month { get; set; } = "";
    public string? RangeStart { get; set; }
    public string? RangeEnd { get; set; }
    public DateTimeOffset ExportedAt { get; set; }
    public Dictionary<string, DayPlan> Days { get; set; } = new();
    /// <summary>Null only in backups created before future reminders existed (leave current reminders unchanged).</summary>
    public List<FutureReminder>? FutureReminders { get; set; }
    /// <summary>
    /// Recent record snapshots for the "记录" summary. Null only in backups created before
    /// this field existed; those old backups leave the current Reviews untouched. New backups
    /// always carry this field (an empty dictionary means "no records" and restores an empty history).
    /// </summary>
    public Dictionary<string, DayReview>? Reviews { get; set; }
    /// <summary>
    /// Permanent archive snapshots. Manual backups carry all local history; automatic monthly
    /// backups carry that calendar month's archived reviews. Null in older backups, which must
    /// leave the existing permanent archive untouched.
    /// </summary>
    public Dictionary<string, DayReview>? HistoryReviews { get; set; }
    /// <summary>
    /// Future-event snapshots ever configured locally (active and deleted). Null in older
    /// backups, which leave the existing future-event archive untouched.
    /// </summary>
    public List<FutureEventRecord>? FutureEventHistory { get; set; }
}

public sealed class MonthlyBackupPreview
{
    public string Month { get; init; } = "";
    public string RangeStart { get; init; } = "";
    public string RangeEnd { get; init; } = "";
    public int BackupDayCount { get; init; }
    public int BackupItemCount { get; init; }
    public int CompletedItemCount { get; init; }
    public int ImportableDayCount { get; init; }
    public int ImportableItemCount { get; init; }
    public int LockedOrPastDayCount { get; init; }
    public int FutureReminderCount { get; init; }
    public bool ReplacesFutureReminders { get; init; }
    public int ReviewCount { get; init; }
    public bool ReplacesReviews { get; init; }
    public int HistoryReviewCount { get; init; }
    public bool HasHistoryArchive { get; init; }
    public int FutureEventHistoryCount { get; init; }
    public bool HasFutureEventHistory { get; init; }
}

public sealed class MonthlyImportResult
{
    public int ImportedDayCount { get; init; }
    public int ImportedItemCount { get; init; }
    public int SkippedLockedDayCount { get; init; }
    public int ClearedEditableDayCount { get; init; }
}

public static class MonthlyBackupCodec
{
    public const string FormatId = "rixu-monthly-backup";
    public const int CurrentVersion = 1;

    private static readonly JsonSerializerOptions SerializerOptions = new()
    {
        PropertyNameCaseInsensitive = true,
        WriteIndented = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    public static string Serialize(MonthlyBackupDocument document)
    {
        ArgumentNullException.ThrowIfNull(document);
        return JsonSerializer.Serialize(document, SerializerOptions);
    }

    public static OperationResult<MonthlyBackupDocument> Parse(string? json)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            return OperationResult<MonthlyBackupDocument>.Fail("所选文件是空的，不是有效的备份。");
        }

        try
        {
            var document = JsonSerializer.Deserialize<MonthlyBackupDocument>(json, SerializerOptions);
            if (document is null)
            {
                return OperationResult<MonthlyBackupDocument>.Fail("无法读取备份文件内容。");
            }

            if (!string.Equals(document.Format, FormatId, StringComparison.Ordinal))
            {
                return OperationResult<MonthlyBackupDocument>.Fail("这不是DueDone的备份文件。");
            }

            if (document.Version != CurrentVersion)
            {
                return OperationResult<MonthlyBackupDocument>.Fail($"不支持这个备份版本（{document.Version}），当前只支持版本 {CurrentVersion}。");
            }

            if (!IsValidMonth(document.Month))
            {
                return OperationResult<MonthlyBackupDocument>.Fail("备份文件的月份格式无效，应为 yyyy-MM。");
            }

            document.Days ??= new Dictionary<string, DayPlan>();
            return OperationResult<MonthlyBackupDocument>.Ok(document);
        }
        catch (Exception ex) when (ex is JsonException or NotSupportedException or InvalidOperationException or FormatException or OverflowException)
        {
            System.Diagnostics.Debug.WriteLine($"Monthly backup parse failed: {ex}");
            return OperationResult<MonthlyBackupDocument>.Fail("无法解析文件：它不是有效的DueDone备份，或文件已损坏。");
        }
    }

    internal static bool IsValidMonth(string? month)
    {
        if (string.IsNullOrEmpty(month) || month.Length != 7 || month[4] != '-')
        {
            return false;
        }

        return DateOnly.TryParseExact(
            month + "-01",
            "yyyy-MM-dd",
            System.Globalization.CultureInfo.InvariantCulture,
            System.Globalization.DateTimeStyles.None,
            out _);
    }
}
