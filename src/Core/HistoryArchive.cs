// ============================================================================
// DueDone / Rixu · 文件职责与维护注释
// 永久本地历史档案：按年份保存已结算日记录（Reviews），并保存“未来事件提醒”的
// 设定/修改/删除快照。主 rixu-data.json 只保留最近 30 天热缓存，历史不会再被清理。
// 文件损坏时隔离为 .corrupt-*.bak 而不影响其它年份；写入使用临时文件原子替换。
// ============================================================================
using System.Globalization;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Rixu.Core;

public sealed class FutureEventRecord
{
    public string Id { get; set; } = "";
    public string Title { get; set; } = "未来事件提醒";
    public DateTime RemindAt { get; set; }
    public int IntervalMinutes { get; set; }
    public int RepeatCount { get; set; } = 1;
    public DateTimeOffset RecordedAt { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
    public DateTimeOffset? DeletedAt { get; set; }

    [JsonIgnore]
    public bool IsDeleted => DeletedAt.HasValue;
}

public sealed class HistoryYearDocument
{
    public int Version { get; set; } = 1;
    public int Year { get; set; }
    public Dictionary<string, DayReview> Reviews { get; set; } = new();
}

public sealed class FutureEventArchiveDocument
{
    public int Version { get; set; } = 1;
    public List<FutureEventRecord> Records { get; set; } = new();
}

public sealed class HistoryArchiveStore
{
    private static readonly JsonSerializerOptions SerializerOptions = new()
    {
        PropertyNameCaseInsensitive = true,
        WriteIndented = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    private readonly object _gate = new();
    private readonly string _directory;
    private Dictionary<string, DayReview>? _reviews;
    private List<FutureEventRecord>? _futureEvents;

    public HistoryArchiveStore(string directory)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(directory);
        _directory = Path.GetFullPath(directory);
    }

    public string DirectoryPath => _directory;
    public string? LastError { get; private set; }

    public IReadOnlyList<DayReview> GetReviews()
    {
        lock (_gate)
        {
            EnsureReviewsLoaded();
            return _reviews!.Values
                .OrderByDescending(review => review.Date, StringComparer.Ordinal)
                .Select(PlannerRules.CloneReview)
                .ToList()
                .AsReadOnly();
        }
    }

    public IReadOnlyList<FutureEventRecord> GetFutureEvents()
    {
        lock (_gate)
        {
            EnsureFutureLoaded();
            return _futureEvents!
                .OrderBy(record => record.DeletedAt.HasValue ? 1 : 0)
                .ThenBy(record => record.DeletedAt.HasValue ? 0 : 1)
                .ThenBy(record => record.DeletedAt ?? DateTimeOffset.MaxValue)
                .ThenBy(record => record.UpdatedAt)
                .Select(CloneFutureEvent)
                .ToList()
                .AsReadOnly();
        }
    }

    public void MergeReviews(IEnumerable<DayReview> reviews)
    {
        ArgumentNullException.ThrowIfNull(reviews);
        lock (_gate)
        {
            EnsureReviewsLoaded();
            var changedYears = new HashSet<int>();
            foreach (var source in reviews)
            {
                if (source is null || !PlannerRules.TryParseDateKey(source.Date, out var date))
                {
                    continue;
                }

                var incoming = NormalizeReview(source);
                if (incoming is null)
                {
                    continue;
                }

                if (!_reviews!.TryGetValue(incoming.Date, out var existing) ||
                    incoming.FinalizedAt >= existing.FinalizedAt)
                {
                    if (existing is null || !ReviewsEquivalent(existing, incoming))
                    {
                        _reviews[incoming.Date] = incoming;
                        changedYears.Add(date.Year);
                    }
                }
            }

            foreach (var year in changedYears.OrderBy(year => year))
            {
                SaveYear(year);
            }
        }
    }

    public void SyncFromData(PlannerData data, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(data);
        MergeReviews(data.Reviews.Values);
        SyncFutureEvents(data.FutureReminders, now);
    }

    /// <summary>
    /// Synchronizes snapshots with the current active future reminders. New reminders are
    /// recorded, edits update the snapshot, and reminders removed from the active list are
    /// retained with DeletedAt (never physically erased).
    /// </summary>
    public void SyncFutureEvents(IReadOnlyList<FutureReminder> currentReminders, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(currentReminders);
        lock (_gate)
        {
            EnsureFutureLoaded();
            var changed = false;
            var currentById = new Dictionary<string, FutureReminder>(StringComparer.Ordinal);
            foreach (var reminder in currentReminders)
            {
                if (reminder is null || string.IsNullOrWhiteSpace(reminder.Id))
                {
                    continue;
                }

                currentById[reminder.Id] = reminder;
            }

            foreach (var reminder in currentById.Values)
            {
                if (string.IsNullOrWhiteSpace(reminder.Title))
                {
                    continue;
                }

                var existing = _futureEvents!.FirstOrDefault(record => string.Equals(record.Id, reminder.Id, StringComparison.Ordinal));
                if (existing is null)
                {
                    _futureEvents!.Add(new FutureEventRecord
                    {
                        Id = reminder.Id,
                        Title = reminder.Title.Trim(),
                        RemindAt = NormalizeReminderDate(reminder.RemindAt),
                        IntervalMinutes = Math.Clamp(reminder.IntervalMinutes, 0, PlannerRules.MaxFutureIntervalMinutes),
                        RepeatCount = Math.Clamp(reminder.RepeatCount, 1, PlannerRules.MaxFutureRepeatCount),
                        RecordedAt = now,
                        UpdatedAt = now,
                        DeletedAt = null
                    });
                    changed = true;
                }
                else if (existing.DeletedAt.HasValue || !FutureEventFieldsEqual(existing, reminder))
                {
                    existing.Title = reminder.Title.Trim();
                    existing.RemindAt = NormalizeReminderDate(reminder.RemindAt);
                    existing.IntervalMinutes = Math.Clamp(reminder.IntervalMinutes, 0, PlannerRules.MaxFutureIntervalMinutes);
                    existing.RepeatCount = Math.Clamp(reminder.RepeatCount, 1, PlannerRules.MaxFutureRepeatCount);
                    existing.UpdatedAt = now;
                    existing.DeletedAt = null;
                    changed = true;
                }
            }

            foreach (var record in _futureEvents!)
            {
                if (!record.DeletedAt.HasValue && !currentById.ContainsKey(record.Id))
                {
                    record.UpdatedAt = now;
                    record.DeletedAt = now;
                    changed = true;
                }
            }

            if (changed)
            {
                SaveFutureEvents();
            }
        }
    }

    public void MergeFutureEvents(IEnumerable<FutureEventRecord> incoming)
    {
        ArgumentNullException.ThrowIfNull(incoming);
        lock (_gate)
        {
            EnsureFutureLoaded();
            var changed = false;
            foreach (var source in incoming)
            {
                if (source is null)
                {
                    continue;
                }

                var normalized = NormalizeFutureEvent(source, DateTimeOffset.UtcNow);
                if (normalized is null)
                {
                    continue;
                }

                var existing = _futureEvents!.FirstOrDefault(record => string.Equals(record.Id, normalized.Id, StringComparison.Ordinal));
                if (existing is null)
                {
                    _futureEvents!.Add(normalized);
                    changed = true;
                }
                else if (normalized.UpdatedAt > existing.UpdatedAt && !FutureEventsEquivalent(existing, normalized))
                {
                    var index = _futureEvents!.IndexOf(existing);
                    _futureEvents[index] = normalized;
                    changed = true;
                }
            }

            if (changed)
            {
                SaveFutureEvents();
            }
        }
    }

    internal static FutureEventRecord? NormalizeFutureEvent(FutureEventRecord? source, DateTimeOffset fallbackTime)
    {
        if (source is null)
        {
            return null;
        }

        var title = source.Title?.Trim() ?? string.Empty;
        if (string.IsNullOrEmpty(title) || new StringInfo(title).LengthInTextElements > PlannerRules.MaxTitleLength)
        {
            return null;
        }

        if (source.IntervalMinutes < 0 || source.IntervalMinutes > PlannerRules.MaxFutureIntervalMinutes ||
            source.RepeatCount < 1 || source.RepeatCount > PlannerRules.MaxFutureRepeatCount ||
            (source.RepeatCount > 1 && source.IntervalMinutes < 1))
        {
            return null;
        }

        var recordedAt = source.RecordedAt == default ? fallbackTime : source.RecordedAt;
        var updatedAt = source.UpdatedAt == default ? recordedAt : source.UpdatedAt;
        return new FutureEventRecord
        {
            Id = string.IsNullOrWhiteSpace(source.Id) ? PlannerRules.NewId() : source.Id.Trim(),
            Title = title,
            RemindAt = NormalizeReminderDate(source.RemindAt),
            IntervalMinutes = source.IntervalMinutes,
            RepeatCount = source.RepeatCount,
            RecordedAt = recordedAt,
            UpdatedAt = updatedAt,
            DeletedAt = source.DeletedAt
        };
    }

    public static FutureEventRecord CloneFutureEvent(FutureEventRecord record) => new()
    {
        Id = record.Id,
        Title = record.Title,
        RemindAt = record.RemindAt,
        IntervalMinutes = record.IntervalMinutes,
        RepeatCount = record.RepeatCount,
        RecordedAt = record.RecordedAt,
        UpdatedAt = record.UpdatedAt,
        DeletedAt = record.DeletedAt
    };

    private void EnsureReviewsLoaded()
    {
        if (_reviews is not null)
        {
            return;
        }

        var loaded = new Dictionary<string, DayReview>(StringComparer.Ordinal);
        if (System.IO.Directory.Exists(_directory))
        {
            foreach (var file in System.IO.Directory.EnumerateFiles(_directory, "reviews-*.json").OrderBy(path => path, StringComparer.Ordinal))
            {
                try
                {
                    var document = JsonSerializer.Deserialize<HistoryYearDocument>(File.ReadAllText(file), SerializerOptions);
                    if (document?.Reviews is null)
                    {
                        continue;
                    }

                    var normalized = PlannerRules.NormalizeReviews(document.Reviews);
                    foreach (var pair in normalized)
                    {
                        if (!PlannerRules.TryParseDateKey(pair.Key, out _))
                        {
                            continue;
                        }

                        if (!loaded.TryGetValue(pair.Key, out var existing) || pair.Value.FinalizedAt > existing.FinalizedAt)
                        {
                            loaded[pair.Key] = pair.Value;
                        }
                    }
                }
                catch (Exception ex) when (ex is JsonException or NotSupportedException or FormatException or InvalidOperationException or OverflowException or IOException or UnauthorizedAccessException)
                {
                    LastError = ex.Message;
                    Quarantine(file);
                }
            }
        }

        _reviews = loaded;
    }

    private void EnsureFutureLoaded()
    {
        if (_futureEvents is not null)
        {
            return;
        }

        var loaded = new List<FutureEventRecord>();
        var file = FutureEventsPath;
        if (File.Exists(file))
        {
            try
            {
                var document = JsonSerializer.Deserialize<FutureEventArchiveDocument>(File.ReadAllText(file), SerializerOptions);
                foreach (var source in document?.Records ?? new List<FutureEventRecord>())
                {
                    var normalized = NormalizeFutureEvent(source, DateTimeOffset.UtcNow);
                    if (normalized is null)
                    {
                        continue;
                    }

                    var existing = loaded.FirstOrDefault(record => string.Equals(record.Id, normalized.Id, StringComparison.Ordinal));
                    if (existing is null)
                    {
                        loaded.Add(normalized);
                    }
                    else if (normalized.UpdatedAt > existing.UpdatedAt)
                    {
                        loaded[loaded.IndexOf(existing)] = normalized;
                    }
                }
            }
            catch (Exception ex) when (ex is JsonException or NotSupportedException or FormatException or InvalidOperationException or OverflowException or IOException or UnauthorizedAccessException)
            {
                LastError = ex.Message;
                Quarantine(file);
            }
        }

        _futureEvents = loaded;
    }

    private string FutureEventsPath => Path.Combine(_directory, "future-events.json");

    private void SaveYear(int year)
    {
        var subset = _reviews!
            .Where(pair => pair.Key.Length >= 4 && int.TryParse(pair.Key.Substring(0, 4), NumberStyles.None, CultureInfo.InvariantCulture, out var parsed) && parsed == year)
            .ToDictionary(pair => pair.Key, pair => PlannerRules.CloneReview(pair.Value), StringComparer.Ordinal);
        WriteAtomic(Path.Combine(_directory, $"reviews-{year:D4}.json"), new HistoryYearDocument
        {
            Year = year,
            Reviews = subset
        });
    }

    private void SaveFutureEvents()
    {
        WriteAtomic(FutureEventsPath, new FutureEventArchiveDocument
        {
            Records = _futureEvents!.Select(CloneFutureEvent).ToList()
        });
    }

    private static DayReview? NormalizeReview(DayReview source)
    {
        var key = source.Date;
        if (!PlannerRules.TryParseDateKey(key, out _))
        {
            return null;
        }

        var normalized = PlannerRules.NormalizeReviews(new Dictionary<string, DayReview>
        {
            [key] = PlannerRules.CloneReview(source)
        });
        return normalized.TryGetValue(key, out var review) ? review : null;
    }

    private static bool ReviewsEquivalent(DayReview left, DayReview right)
    {
        if (!string.Equals(left.Date, right.Date, StringComparison.Ordinal) ||
            left.FinalizedAt != right.FinalizedAt ||
            !string.Equals(left.Trigger, right.Trigger, StringComparison.Ordinal) ||
            left.Items.Count != right.Items.Count)
        {
            return false;
        }

        for (var i = 0; i < left.Items.Count; i++)
        {
            var a = left.Items[i];
            var b = right.Items[i];
            if (!string.Equals(a.Title, b.Title, StringComparison.Ordinal) ||
                a.Start != b.Start || a.End != b.End || a.IsCompleted != b.IsCompleted ||
                !a.Deadlines.SequenceEqual(b.Deadlines))
            {
                return false;
            }
        }

        return true;
    }

    private static bool FutureEventFieldsEqual(FutureEventRecord record, FutureReminder reminder) =>
        string.Equals(record.Title, reminder.Title.Trim(), StringComparison.Ordinal) &&
        record.RemindAt == NormalizeReminderDate(reminder.RemindAt) &&
        record.IntervalMinutes == reminder.IntervalMinutes &&
        record.RepeatCount == reminder.RepeatCount;

    private static bool FutureEventsEquivalent(FutureEventRecord left, FutureEventRecord right) =>
        string.Equals(left.Id, right.Id, StringComparison.Ordinal) &&
        string.Equals(left.Title, right.Title, StringComparison.Ordinal) &&
        left.RemindAt == right.RemindAt &&
        left.IntervalMinutes == right.IntervalMinutes &&
        left.RepeatCount == right.RepeatCount &&
        left.RecordedAt == right.RecordedAt &&
        left.UpdatedAt == right.UpdatedAt &&
        left.DeletedAt == right.DeletedAt;

    private static DateTime NormalizeReminderDate(DateTime value) =>
        new(value.Year, value.Month, value.Day, value.Hour, value.Minute, 0, DateTimeKind.Unspecified);

    private void WriteAtomic<T>(string path, T document)
    {
        System.IO.Directory.CreateDirectory(_directory);
        var temp = Path.Combine(_directory, "." + Path.GetFileName(path) + "." + Guid.NewGuid().ToString("N") + ".tmp");
        try
        {
            using (var stream = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None, 4096, FileOptions.WriteThrough))
            {
                JsonSerializer.Serialize(stream, document, SerializerOptions);
                stream.Flush(flushToDisk: true);
            }

            File.Move(temp, path, overwrite: true);
        }
        finally
        {
            if (File.Exists(temp))
            {
                try { File.Delete(temp); }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }
        }
    }

    private void Quarantine(string path)
    {
        try
        {
            if (!File.Exists(path))
            {
                return;
            }

            var target = path + ".corrupt-" + DateTime.UtcNow.ToString("yyyyMMddHHmmssfff", CultureInfo.InvariantCulture) + "-" + Guid.NewGuid().ToString("N")[..8] + ".bak";
            File.Move(path, target, overwrite: false);
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }
}
