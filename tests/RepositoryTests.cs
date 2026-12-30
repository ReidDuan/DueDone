using System.Text;
using System.Text.Json;
using Rixu.Core;

namespace Rixu.Tests;

internal static class RepositoryTests
{
    public static void Repository_NewAndMissingFile_UseDefaultsWithoutCreatingFiles()
    {
        using var temp = new TempDirectory();
        var path = Path.Combine(temp.Path, "nested", "plan.json");
        var repository = new PlanRepository(path);

        Check.Equal(Path.GetFullPath(path), repository.FilePath);
        CheckDefaults(repository.Data);
        repository.Load();
        CheckDefaults(repository.Data);
        Check.False(File.Exists(path));
        Check.False(Directory.Exists(Path.GetDirectoryName(path)!),
            "Load must not create a missing directory when the file does not exist.");
    }

    public static void Repository_Save_CreatesDirectory_ReplacesFile_AndReloadRoundTrips()
    {
        using var fixture = new ServiceFixture(TestTime.At(0, 8, 0));
        var service = fixture.Service;
        var today = service.Today;
        var timed = Check.OkValue(
            service.AddItem(
                today,
                "持久化定时",
                new TimeOnly(8, 30),
                new TimeOnly(9, 15),
                new[] { new TimeOnly(10, 30), new TimeOnly(9, 0) }));
        var untimed = Check.OkValue(service.AddItem(today, "持久化无时间"));
        Check.Ok(service.ToggleItem(today, timed.Id));
        var completedAt = service.GetDay(today)!.Items.Single(item => item.Id == timed.Id).CompletedAt;
        Check.NotNull(completedAt);
        Check.Ok(service.UpdateReminder(false, new TimeOnly(7, 5)));
        Check.Ok(service.UpdateSettlementTime(new TimeOnly(21, 30)));

        var directory = Path.GetDirectoryName(fixture.FilePath)!;
        Check.True(Directory.Exists(directory), "Save should create the destination directory.");
        Check.True(File.Exists(fixture.FilePath));
        Check.Equal(1, Directory.GetFiles(directory).Length, "Only the final plan file should remain.");
        Check.Equal(0, Directory.GetFiles(directory, "*.tmp").Length, "Temporary files must not be left behind.");
        using (var document = JsonDocument.Parse(File.ReadAllText(fixture.FilePath, Encoding.UTF8)))
        {
            Check.Equal(1, document.RootElement.GetProperty("SchemaVersion").GetInt32());
        }

        var reloaded = fixture.ReloadService();
        Check.Equal(52, reloaded.Data.Settings.PlanningHorizonDays);
        Check.False(reloaded.Data.Settings.ReminderEnabled);
        Check.Equal("07:05", reloaded.Data.Settings.ReminderTime);
        Check.Equal("21:30", reloaded.Data.Settings.SettlementTime);
        Check.Equal(new DateOnly(2026, 6, 30), reloaded.HorizonEnd);
        Check.Equal(today.ToDateTime(new TimeOnly(21, 30)), reloaded.GetSettlementTime(today));
        var items = reloaded.GetDay(today)!.Items;
        Check.Equal(2, items.Count);
        var storedTimed = items.Single(item => item.Id == timed.Id);
        Check.Equal("持久化定时", storedTimed.Title);
        Check.Equal(new TimeOnly(8, 30), storedTimed.Start);
        Check.Equal(new TimeOnly(9, 15), storedTimed.End);
        Check.SequenceEqual(
            new[] { new TimeOnly(9, 0), new TimeOnly(10, 30) },
            storedTimed.Deadlines);
        Check.True(storedTimed.HasTime);
        Check.True(storedTimed.IsCompleted);
        Check.Equal(completedAt, storedTimed.CompletedAt);
        var storedUntimed = items.Single(item => item.Id == untimed.Id);
        Check.Equal("持久化无时间", storedUntimed.Title);
        Check.False(storedUntimed.HasTime);
        Check.False(storedUntimed.IsCompleted);
        Check.Null(storedUntimed.CompletedAt);

        // A second save must replace the same file rather than append or leave a sibling.
        Check.Ok(reloaded.ToggleItem(today, untimed.Id));
        Check.Equal(1, Directory.GetFiles(directory).Length);
        var reloadedAgain = fixture.ReloadService();
        Check.True(reloadedAgain.GetDay(today)!.Items.Single(item => item.Id == untimed.Id).IsCompleted);
    }

    public static void Repository_CorruptJson_IsRenamedToBackup_AndFallsBackToDefaults()
    {
        using var temp = new TempDirectory();
        var path = Path.Combine(temp.Path, "plan.json");
        const string corrupt = "{ this is not valid JSON";
        File.WriteAllText(path, corrupt, new UTF8Encoding(false));
        var repository = new PlanRepository(path);

        repository.Load();
        CheckDefaults(repository.Data);
        Check.False(File.Exists(path), "The corrupt file should be moved out of the active path.");
        var backup = path + ".corrupt.bak";
        Check.True(File.Exists(backup), "The first corrupt file should be preserved as plan.json.corrupt.bak.");
        Check.Equal(corrupt, File.ReadAllText(backup, Encoding.UTF8));

        repository.Data.Settings.PlanningHorizonDays = 29;
        repository.Save();
        Check.True(File.Exists(path));
        var reloaded = new PlanRepository(path);
        reloaded.Load();
        Check.Equal(29, reloaded.Data.Settings.PlanningHorizonDays);
        Check.Equal(0, reloaded.Data.Days.Count);
        Check.True(File.Exists(backup), "A later successful save must not delete the backup.");
    }

    public static void Repository_EmptyNullAndArrayRoot_AreCorrupt_WithUniqueBackups()
    {
        using var temp = new TempDirectory();
        var path = Path.Combine(temp.Path, "plan.json");
        var repository = new PlanRepository(path);
        string[] payloads = { "", "null", "[]" };

        for (var i = 0; i < payloads.Length; i++)
        {
            File.WriteAllText(path, payloads[i], new UTF8Encoding(false));
            repository.Load();
            CheckDefaults(repository.Data);
            Check.False(File.Exists(path));

            var backups = Directory.GetFiles(temp.Path, "plan.json.corrupt*.bak")
                .OrderBy(name => name, StringComparer.Ordinal)
                .ToArray();
            Check.Equal(i + 1, backups.Length, "Every corrupt file must get its own backup.");
            Check.SequenceEqual(
                payloads.Take(i + 1).OrderBy(value => value, StringComparer.Ordinal),
                backups.Select(File.ReadAllText).OrderBy(value => value, StringComparer.Ordinal));
        }
    }

    public static void Repository_NormalizesInvalidSettings_AndNullSections()
    {
        using var temp = new TempDirectory();
        var path = Path.Combine(temp.Path, "plan.json");
        const string invalidSettings = """
            {
              "SchemaVersion": 99,
              "Settings": {
                "PlanningHorizonDays": 99,
                "HistoryRetentionDays": 7,
                "ReminderEnabled": false,
                "ReminderTime": "25:61",
                "SettlementTime": "25:61"
              },
              "Days": null,
              "Reviews": null
            }
            """;
        File.WriteAllText(path, invalidSettings, new UTF8Encoding(encoderShouldEmitUTF8Identifier: true));
        var repository = new PlanRepository(path);

        repository.Load();
        Check.Equal(1, repository.Data.SchemaVersion);
        Check.Equal(62, repository.Data.Settings.PlanningHorizonDays, "Horizon above the two-month maximum should be clamped to 62.");
        Check.Equal(30, repository.Data.Settings.HistoryRetentionDays, "Retention is always normalized to 30.");
        Check.False(repository.Data.Settings.ReminderEnabled);
        Check.Equal("20:00", repository.Data.Settings.ReminderTime, "Invalid reminder times fall back to 20:00.");
        Check.Equal("00:00", repository.Data.Settings.SettlementTime,
            "Invalid settlement times fall back to next-midnight 00:00.");
        Check.Equal(0, repository.Data.Days.Count);
        Check.Equal(0, repository.Data.Reviews.Count);
        Check.False(File.Exists(path + ".corrupt.bak"), "A normalizable JSON document is not corrupt.");

        const string lowAndMissing = """
            {
              "Settings": {
                "PlanningHorizonDays": -5,
                "HistoryRetentionDays": 12,
                "ReminderTime": "7:05"
              }
            }
            """;
        File.WriteAllText(path, lowAndMissing, new UTF8Encoding(false));
        repository.Load();
        Check.Equal(1, repository.Data.SchemaVersion);
        Check.Equal(1, repository.Data.Settings.PlanningHorizonDays, "Horizon below 1 should be clamped to one remaining day.");
        Check.Equal(30, repository.Data.Settings.HistoryRetentionDays);
        Check.True(repository.Data.Settings.ReminderEnabled, "Missing ReminderEnabled should be filled with true.");
        Check.Equal("20:00", repository.Data.Settings.ReminderTime, "Non-HH:mm text is not a valid reminder time.");
        Check.Equal("00:00", repository.Data.Settings.SettlementTime,
            "Old data without SettlementTime must load as the default 00:00.");
        Check.Equal(0, repository.Data.Days.Count, "Missing Days should be filled with an empty dictionary.");
        Check.Equal(0, repository.Data.Reviews.Count, "Missing Reviews should be filled with an empty dictionary.");
        Check.False(File.Exists(path + ".corrupt.bak"));

        const string validReminder = """
            {
              "Settings": {
                "PlanningHorizonDays": 12,
                "HistoryRetentionDays": 3,
                "ReminderTime": "23:59",
                "SettlementTime": "22:30"
              }
            }
            """;
        File.WriteAllText(path, validReminder, new UTF8Encoding(false));
        repository.Load();
        Check.Equal(12, repository.Data.Settings.PlanningHorizonDays);
        Check.Equal(30, repository.Data.Settings.HistoryRetentionDays);
        Check.Equal("23:59", repository.Data.Settings.ReminderTime);
        Check.Equal("22:30", repository.Data.Settings.SettlementTime);
        Check.True(repository.Data.Settings.ReminderEnabled);
    }

    public static void Repository_RepairsMissingFields_RemovesEmptyDays_AndNormalizesReviews()
    {
        using var temp = new TempDirectory();
        var path = Path.Combine(temp.Path, "plan.json");
        const string json = """
            {
              "SchemaVersion": 1,
              "Settings": null,
              "Days": {
                "2026-05-10": { "Items": null },
                "2026-05-11": { "Items": [] },
                "2026-05-12": null,
                "2026-05-13": { "Items": [ null ] },
                "bad-key": { "Items": [ { "Title": "无效日期" } ] },
                "2026-5-15": { "Items": [ { "Title": "非规范日期" } ] },
                "2026-05-14": {
                  "Items": [
                    null,
                    {
                      "Title": null,
                      "Start": "08:00:00",
                      "End": null,
                      "IsCompleted": false,
                      "CompletedAt": "2026-05-10T12:00:00+08:00"
                    },
                    {
                      "Id": "same-id",
                      "Title": "保留",
                      "IsCompleted": true
                    },
                    {
                      "Id": "same-id",
                      "Title": "重复编号",
                      "Deadlines": [ "19:00:00", "09:00:00", "18:00:00", "09:00:00" ]
                    }
                  ]
                }
              },
              "Reviews": {
                "2026-05-09": null,
                "bad-review-key": { "Items": [] },
                "2026-05-08": {
                  "Trigger": "end_of_day",
                  "Items": null
                },
                "2026-05-06": {
                  "Date": "2026-05-06",
                  "FinalizedAt": "2026-05-07T00:00:00+08:00",
                  "Trigger": "last_segment",
                  "Items": []
                },
                "2026-05-07": {
                  "Date": "wrong",
                  "FinalizedAt": "2026-05-08T00:00:00+08:00",
                  "Trigger": "nonsense",
                  "Items": [
                    null,
                    {
                      "Title": null,
                      "Start": "09:00:00",
                      "End": "10:00:00",
                      "IsCompleted": true
                    },
                    { "Title": "无定时" },
                    { "Title": "半时间", "Start": "08:00:00" },
                    {
                      "Title": "旧记录多期限",
                      "Deadlines": [ "12:00:00", "08:00:00", "12:00:00" ]
                    }
                  ]
                }
              }
            }
            """;
        File.WriteAllText(path, json, new UTF8Encoding(false));
        var repository = new PlanRepository(path);

        repository.Load();

        Check.Equal(31, repository.Data.Settings.PlanningHorizonDays);
        Check.Equal(30, repository.Data.Settings.HistoryRetentionDays);
        Check.True(repository.Data.Settings.ReminderEnabled);
        Check.Equal("20:00", repository.Data.Settings.ReminderTime);
        Check.Equal("00:00", repository.Data.Settings.SettlementTime);
        Check.SequenceEqual(new[] { "2026-05-14" }, repository.Data.Days.Keys);

        var items = repository.Data.Days["2026-05-14"].Items;
        Check.Equal(3, items.Count);
        Check.Equal("", items[0].Title);
        Check.True(!string.IsNullOrWhiteSpace(items[0].Id));
        Check.NotEqual("same-id", items[0].Id);
        Check.Equal(new TimeOnly(8, 0), items[0].Start,
            "A Start-only item is valid in the new model and must be preserved.");
        Check.False(items[0].End.HasValue);
        Check.Equal(0, items[0].Deadlines.Count, "Missing Deadlines must default to an empty list.");
        Check.False(items[0].IsCompleted);
        Check.Null(items[0].CompletedAt, "Unfinished items must not retain a stale CompletedAt.");
        Check.Equal("same-id", items[1].Id);
        Check.Equal("保留", items[1].Title);
        Check.True(items[1].IsCompleted);
        Check.Null(items[1].CompletedAt);
        Check.Equal(0, items[1].Deadlines.Count);
        Check.Equal("重复编号", items[2].Title);
        Check.NotEqual("same-id", items[2].Id, "Duplicate Ids must be repaired.");
        Check.NotEqual(items[0].Id, items[2].Id);
        Check.SequenceEqual(
            new[] { new TimeOnly(9, 0), new TimeOnly(18, 0), new TimeOnly(19, 0) },
            items[2].Deadlines,
            "Loaded deadlines should be sorted and deduplicated.");

        Check.SequenceEqual(
            new[] { "2026-05-06", "2026-05-07", "2026-05-08" },
            repository.Data.Reviews.Keys.OrderBy(key => key, StringComparer.Ordinal));
        var emptyReview = repository.Data.Reviews["2026-05-08"];
        Check.Equal("2026-05-08", emptyReview.Date);
        Check.Equal("end_of_day", emptyReview.Trigger, "Legacy end_of_day reviews must remain readable.");
        Check.Equal(0, emptyReview.Items.Count);
        Check.Equal("last_segment", repository.Data.Reviews["2026-05-06"].Trigger,
            "Legacy last_segment reviews must remain readable.");

        var review = repository.Data.Reviews["2026-05-07"];
        Check.Equal("2026-05-07", review.Date, "The dictionary key is the authoritative review date.");
        Check.Equal("settlement", review.Trigger, "An invalid trigger should be normalized to settlement.");
        Check.Equal(4, review.Items.Count);
        Check.Equal("", review.Items[0].Title);
        Check.True(review.Items[0].IsCompleted);
        Check.Equal(new TimeOnly(9, 0), review.Items[0].Start);
        Check.Equal(new TimeOnly(10, 0), review.Items[0].End);
        Check.False(review.Items[1].Start.HasValue);
        Check.Equal("无定时", review.Items[1].Title);
        Check.Equal("半时间", review.Items[2].Title);
        Check.Equal(new TimeOnly(8, 0), review.Items[2].Start,
            "A Start-only snapshot item is valid in the new model.");
        Check.False(review.Items[2].End.HasValue);
        Check.Equal(0, review.Items[2].Deadlines.Count);
        Check.Equal("旧记录多期限", review.Items[3].Title);
        Check.SequenceEqual(
            new[] { new TimeOnly(8, 0), new TimeOnly(12, 0) },
            review.Items[3].Deadlines);
        Check.Equal(0, review.Items[0].Deadlines.Count);
        Check.False(File.Exists(path + ".corrupt.bak"), "Recoverable shape repairs must not discard the file.");
    }

    public static void Repository_SaveFailure_Propagates_AndCleansTemporaryFile()
    {
        using var temp = new TempDirectory();
        var blockedPath = Path.Combine(temp.Path, "blocked");
        Directory.CreateDirectory(blockedPath);
        var repository = new PlanRepository(blockedPath);
        repository.Data.Settings.PlanningHorizonDays = 29;

        Check.ThrowsAny<IOException, UnauthorizedAccessException>(() => repository.Save());
        Check.True(Directory.Exists(blockedPath), "The blocking directory must still exist after the failed replace.");
        Check.Equal(0, Directory.GetFiles(temp.Path).Length, "The temp file must be deleted after a failed save.");
        Check.Equal(29, repository.Data.Settings.PlanningHorizonDays);
    }

    public static void Service_AddItem_PropagatesSaveFailure()
    {
        using var temp = new TempDirectory();
        var blockedPath = Path.Combine(temp.Path, "blocked");
        Directory.CreateDirectory(blockedPath);
        var repository = new PlanRepository(blockedPath);
        var service = new PlanService(repository, () => TestTime.At(0, 8, 0));

        Check.ThrowsAny<IOException, UnauthorizedAccessException>(() => service.AddItem(service.Today, "无法落盘"));
        Check.Equal(1, service.GetDay(service.Today)!.Items.Count,
            "The in-memory add happens before Save; its failure is propagated, not swallowed.");
        Check.Equal(0, Directory.GetFiles(temp.Path).Length, "A failed service save must also clean its temp file.");
    }

    private static void CheckDefaults(PlannerData data)
    {
        Check.Equal(1, data.SchemaVersion);
        Check.NotNull(data.Settings);
        Check.Equal(31, data.Settings.PlanningHorizonDays);
        Check.Equal(30, data.Settings.HistoryRetentionDays);
        Check.True(data.Settings.ReminderEnabled);
        Check.Equal("20:00", data.Settings.ReminderTime);
        Check.Equal("00:00", data.Settings.SettlementTime);
        Check.NotNull(data.Days);
        Check.Equal(0, data.Days.Count);
        Check.NotNull(data.Reviews);
        Check.Equal(0, data.Reviews.Count);
    }
}
