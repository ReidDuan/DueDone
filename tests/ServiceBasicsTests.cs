using Rixu.Core;

namespace Rixu.Tests;

internal static class ServiceBasicsTests
{
    public static void NewService_HasDefaults_AndRangeBoundaries()
    {
        using var fixture = new ServiceFixture(TestTime.At(0, 8, 0));
        var service = fixture.Service;
        var today = new DateOnly(2026, 5, 10);
        var horizonEnd = new DateOnly(2026, 6, 30);

        Check.Equal(fixture.Clock.Value, service.Now);
        Check.Equal(today, service.Today);
        Check.Equal(horizonEnd, service.HorizonEnd);
        Check.Equal(52, service.Data.Settings.PlanningHorizonDays);
        Check.Equal(30, service.Data.Settings.HistoryRetentionDays);
        Check.True(service.Data.Settings.ReminderEnabled);
        Check.Equal("20:00", service.Data.Settings.ReminderTime);
        Check.Equal("00:00", service.Data.Settings.SettlementTime);
        Check.Equal(0, service.Data.Days.Count);
        Check.Equal(0, service.Data.Reviews.Count);

        Check.True(service.IsWithinPlanningRange(today));
        Check.True(service.IsWithinPlanningRange(new DateOnly(2026, 6, 1)));
        Check.True(service.IsWithinPlanningRange(horizonEnd));
        Check.False(service.IsWithinPlanningRange(today.AddDays(-1)));
        Check.False(service.IsWithinPlanningRange(horizonEnd.AddDays(1)));

        Check.True(service.CanEdit(today));
        Check.True(service.CanEdit(horizonEnd));
        Check.False(service.CanEdit(today.AddDays(-1)));
        Check.False(service.CanEdit(horizonEnd.AddDays(1)));

        Check.False(service.HasItems(today));
        Check.False(service.IsFinalized(today));
        Check.Null(service.GetDay(today));
        Check.Null(service.GetReview(today));
        Check.Equal(0, service.GetItemsForDisplay(today).Count);
        Check.Equal(0, service.GetRecentReviews().Count);
        Check.Equal(0, service.ProcessDueReviews().Count);
        Check.Equal(TestTime.At(1, 0, 0), service.GetSettlementTime(today),
            "An empty day settles at next midnight even though it never creates a review.");
        Check.False(File.Exists(fixture.FilePath), "Merely reading an empty planner must not create a file.");
    }

    public static void AddItem_TrimsTitle_AndRejectsInvalidInput()
    {
        using var fixture = new ServiceFixture();
        var service = fixture.Service;
        var today = service.Today;

        var added = Check.OkValue(service.AddItem(today, "  整理书桌  "));
        Check.Equal("整理书桌", added.Title);
        Check.Equal(32, added.Id.Length);
        Check.False(added.IsCompleted);
        Check.Null(added.CompletedAt);
        Check.False(added.HasTime);
        Check.True(service.HasItems(today));
        Check.Single(service.GetDay(today)!.Items).Title.Equals("整理书桌");

        Check.Fails(service.AddItem(today, ""), "不能为空");
        Check.Fails(service.AddItem(today, "   \t\r\n"), "不能为空");
        Check.Fails(service.AddItem(today, new string('日', 81)), "80");
        Check.Fails(
            service.AddItem(today, "倒序", new TimeOnly(11, 0), new TimeOnly(10, 0)),
            "不能晚于");

        Check.Equal(1, service.GetDay(today)!.Items.Count, "Failed adds must not leave partial items behind.");
        Check.Equal(1, fixture.Repository.Data.Days.Count, "Failed adds must not create empty day entries.");

        var maxTitle = new string('日', 80);
        var boundary = Check.OkValue(service.AddItem(today, "  " + maxTitle + "  "));
        Check.Equal(80, boundary.Title.Length);
        Check.Equal(maxTitle, boundary.Title);

        var emojiTitle = string.Concat(Enumerable.Repeat("😀", 80));
        var emojiBoundary = Check.OkValue(service.AddItem(today, emojiTitle));
        Check.Equal(80, new System.Globalization.StringInfo(emojiBoundary.Title).LengthInTextElements);
        Check.Fails(service.AddItem(today, emojiTitle + "😀"), "80");
    }

    public static void AddItem_TimeFieldsAreOptionalWithNewRelationRules()
    {
        using var fixture = new ServiceFixture(TestTime.At(0, 8, 0));
        var service = fixture.Service;
        var today = service.Today;

        var startOnly = Check.OkValue(service.AddItem(today, "仅开始", new TimeOnly(9, 0)));
        Check.True(startOnly.HasTime);
        Check.Equal(new TimeOnly(9, 0), startOnly.Start);
        Check.Null(startOnly.End);
        Check.Equal(0, startOnly.Deadlines.Count);

        var endOnly = Check.OkValue(service.AddItem(today, "仅结束", null, new TimeOnly(10, 0)));
        Check.True(endOnly.HasTime);
        Check.Null(endOnly.Start);
        Check.Equal(new TimeOnly(10, 0), endOnly.End);

        var deadlineOnly = Check.OkValue(service.AddItem(
            today,
            "仅期限",
            null,
            null,
            new[] { new TimeOnly(12, 0), new TimeOnly(8, 30) }));
        Check.True(deadlineOnly.HasTime);
        Check.Null(deadlineOnly.Start);
        Check.Null(deadlineOnly.End);
        Check.SequenceEqual(new[] { new TimeOnly(8, 30), new TimeOnly(12, 0) }, deadlineOnly.Deadlines);

        var equalStartEnd = Check.OkValue(service.AddItem(
            today,
            "起止相同",
            new TimeOnly(11, 0),
            new TimeOnly(11, 0)));
        Check.Equal(equalStartEnd.Start, equalStartEnd.End);

        var deadlineAtStart = Check.OkValue(service.AddItem(
            today,
            "期限等于开始",
            new TimeOnly(9, 0),
            null,
            new[] { new TimeOnly(9, 0) }));
        Check.Equal(new TimeOnly(9, 0), deadlineAtStart.Deadlines.Single());

        var deadlineBeforeEnd = Check.OkValue(service.AddItem(
            today,
            "期限早于结束但晚于开始",
            new TimeOnly(8, 0),
            new TimeOnly(12, 0),
            new[] { new TimeOnly(9, 0), new TimeOnly(8, 30) }));
        Check.SequenceEqual(
            new[] { new TimeOnly(8, 30), new TimeOnly(9, 0) },
            deadlineBeforeEnd.Deadlines);

        var endBeforeDeadline = Check.OkValue(service.AddItem(
            today,
            "无开始时期限可早于结束",
            null,
            new TimeOnly(5, 0),
            new[] { new TimeOnly(1, 0), new TimeOnly(23, 0) }));
        Check.SequenceEqual(
            new[] { new TimeOnly(1, 0), new TimeOnly(23, 0) },
            endBeforeDeadline.Deadlines);
        Check.Equal(new TimeOnly(5, 0), endBeforeDeadline.End);

        var countBeforeInvalid = service.GetDay(today)!.Items.Count;
        Check.Fails(
            service.AddItem(today, "开始晚于结束", new TimeOnly(11, 0), new TimeOnly(10, 0)),
            "不能晚于");
        Check.Fails(
            service.AddItem(today, "期限早于开始", new TimeOnly(9, 0), null, new[] { new TimeOnly(8, 59) }),
            "不能早于");
        Check.Fails(
            service.AddItem(
                today,
                "多期限中最早仍早于开始",
                new TimeOnly(9, 0),
                null,
                new[] { new TimeOnly(10, 0), new TimeOnly(8, 59) }),
            "不能早于");
        Check.Equal(countBeforeInvalid, service.GetDay(today)!.Items.Count);
        Check.False(service.IsFinalized(today));
    }

    public static void Deadlines_MaxTen_RejectEleventhAndDuplicates_AndAreSortedUniqueCloned()
    {
        using var fixture = new ServiceFixture(TestTime.At(0, 8, 0));
        var service = fixture.Service;
        var today = service.Today;
        var unsorted = Enumerable.Range(0, 10)
            .Select(index => new TimeOnly(18 - index, 0))
            .ToArray();

        var item = Check.OkValue(service.AddItem(
            today,
            "十个期限",
            new TimeOnly(8, 0),
            new TimeOnly(20, 0),
            unsorted));
        var expected = Enumerable.Range(0, 10)
            .Select(index => new TimeOnly(9 + index, 0))
            .ToArray();
        Check.SequenceEqual(expected, item.Deadlines);
        Check.SequenceEqual(expected, service.GetDay(today)!.Items.Single().Deadlines);

        unsorted[0] = new TimeOnly(23, 0);
        Check.Equal(new TimeOnly(9, 0), service.GetDay(today)!.Items.Single().Deadlines[0],
            "The saved deadline list must be cloned and sorted independently of the caller's list.");

        var countBeforeInvalid = service.GetDay(today)!.Items.Count;
        var eleven = Enumerable.Range(0, 11)
            .Select(index => new TimeOnly(8 + index, 0))
            .ToArray();
        Check.Fails(service.AddItem(today, "十一个期限", deadlines: eleven), "10");
        Check.Fails(
            service.AddItem(
                today,
                "重复期限",
                deadlines: new[] { new TimeOnly(9, 0), new TimeOnly(10, 0), new TimeOnly(9, 0) }),
            "重复");
        Check.Fails(
            service.AddItem(today, "相邻重复", deadlines: new[] { new TimeOnly(9, 0), new TimeOnly(9, 0) }),
            "重复");
        Check.Equal(countBeforeInvalid, service.GetDay(today)!.Items.Count);

        Check.Fails(service.UpdateItem(today, item.Id, "更新成十一个", null, null, eleven), "10");
        Check.Fails(
            service.UpdateItem(
                today,
                item.Id,
                "更新成重复",
                null,
                null,
                new[] { new TimeOnly(9, 0), new TimeOnly(9, 0) }),
            "重复");
        var unchanged = service.GetDay(today)!.Items.Single();
        Check.Equal("十个期限", unchanged.Title);
        Check.Equal(10, unchanged.Deadlines.Count);

        Check.Ok(service.UpdateItem(
            today,
            item.Id,
            "更新成两个无序期限",
            null,
            null,
            new[] { new TimeOnly(12, 0), new TimeOnly(7, 0) }));
        var updated = service.GetDay(today)!.Items.Single();
        Check.SequenceEqual(new[] { new TimeOnly(7, 0), new TimeOnly(12, 0) }, updated.Deadlines);
        Check.Null(updated.Start);
        Check.Null(updated.End);
        Check.True(updated.HasTime);
    }

    public static void AddItem_SupportsUntimed_AndOverlappingTimes()
    {
        using var fixture = new ServiceFixture();
        var service = fixture.Service;
        var today = service.Today;

        var morning = Check.OkValue(
            service.AddItem(today, "晨读", new TimeOnly(8, 0), new TimeOnly(9, 0)));
        var overlapping = Check.OkValue(
            service.AddItem(today, "电话", new TimeOnly(8, 30), new TimeOnly(9, 30)));
        var untimed = Check.OkValue(service.AddItem(today, "随时买菜"));

        Check.True(morning.HasTime);
        Check.True(overlapping.HasTime);
        Check.False(untimed.HasTime);
        Check.Equal(3, service.GetDay(today)!.Items.Count);
        Check.Equal(2, service.GetDay(today)!.Items.Count(item => item.HasTime));
        Check.NotEqual(morning.Id, overlapping.Id);
        Check.NotEqual(untimed.Id, morning.Id);
    }

    public static void GetItemsForDisplay_SortsTimedStably_ThenUntimedInOriginalOrder()
    {
        using var fixture = new ServiceFixture();
        var service = fixture.Service;
        var today = service.Today;

        Check.Ok(service.AddItem(today, "无时间 A"));
        Check.Ok(service.AddItem(today, "10:00", new TimeOnly(10, 0), new TimeOnly(11, 0)));
        Check.Ok(service.AddItem(today, "无时间 B"));
        Check.Ok(service.AddItem(today, "08:00 先", new TimeOnly(8, 0), new TimeOnly(9, 0)));
        Check.Ok(service.AddItem(today, "08:00 后", new TimeOnly(8, 0), new TimeOnly(8, 45)));
        Check.Ok(service.AddItem(today, "09:00", new TimeOnly(9, 0), new TimeOnly(9, 30)));
        Check.Ok(service.AddItem(today, "无时间 C"));

        var display = service.GetItemsForDisplay(today);
        Check.SequenceEqual(
            new[] { "08:00 先", "08:00 后", "09:00", "10:00", "无时间 A", "无时间 B", "无时间 C" },
            display.Select(item => item.Title));
        Check.SequenceEqual(
            new[] { "无时间 A", "无时间 B", "无时间 C" },
            display.Skip(4).Select(item => item.Title));
        Check.Equal(0, service.GetItemsForDisplay(today.AddDays(-1)).Count);
    }

    public static void GetItemsForDisplay_UsesStartThenEndThenFirstDeadlineAsStableKey()
    {
        using var fixture = new ServiceFixture(TestTime.At(0, 8, 0));
        var service = fixture.Service;
        var today = service.Today;

        Check.Ok(service.AddItem(today, "仅期限 07:00", null, null, new[] { new TimeOnly(7, 0), new TimeOnly(12, 0) }));
        Check.Ok(service.AddItem(today, "仅结束 07:30", null, new TimeOnly(7, 30)));
        Check.Ok(service.AddItem(today, "仅开始 08:00 先", new TimeOnly(8, 0)));
        Check.Ok(service.AddItem(today, "无时间 1"));
        Check.Ok(service.AddItem(
            today,
            "无开始：结束 11:00 优先于期限 06:00",
            null,
            new TimeOnly(11, 0),
            new[] { new TimeOnly(6, 0) }));
        Check.Ok(service.AddItem(today, "开始 09:00", new TimeOnly(9, 0), new TimeOnly(10, 0)));
        Check.Ok(service.AddItem(today, "无时间 2"));
        Check.Ok(service.AddItem(today, "仅期限 07:45", null, null, new[] { new TimeOnly(7, 45), new TimeOnly(13, 0) }));
        Check.Ok(service.AddItem(today, "仅开始 12:00", new TimeOnly(12, 0)));
        Check.Ok(service.AddItem(today, "仅开始 08:00 后", new TimeOnly(8, 0), new TimeOnly(8, 45)));

        var display = service.GetItemsForDisplay(today);
        Check.SequenceEqual(
            new[]
            {
                "仅期限 07:00",
                "仅结束 07:30",
                "仅期限 07:45",
                "仅开始 08:00 先",
                "仅开始 08:00 后",
                "开始 09:00",
                "无开始：结束 11:00 优先于期限 06:00",
                "仅开始 12:00",
                "无时间 1",
                "无时间 2"
            },
            display.Select(item => item.Title));
        Check.False(display[^1].HasTime);
        Check.True(display[0].HasTime);
        Check.Null(display[0].Start);
        Check.Equal(new TimeOnly(7, 0), display[0].Deadlines[0]);
    }

    public static void GetItemsForDisplay_ReturnsIsolatedReadOnlySnapshot()
    {
        using var fixture = new ServiceFixture();
        var service = fixture.Service;
        var today = service.Today;
        var added = Check.OkValue(service.AddItem(
            today,
            "原始标题",
            deadlines: new[] { new TimeOnly(18, 0) }));
        Check.Ok(service.AddItem(today, "第二项"));

        var snapshot = service.GetItemsForDisplay(today);
        Check.False(snapshot is List<PlanItem>, "The display collection must not be the stored mutable list.");
        var asCollection = Check.NotNull(snapshot as ICollection<PlanItem>, "Expected an ICollection view.");
        Check.True(asCollection.IsReadOnly, "The display collection must be read-only.");
        var asList = (IList<PlanItem>)snapshot;
        Check.Throws<NotSupportedException>(() => asList.Add(new PlanItem { Title = "注入" }));
        Check.Throws<NotSupportedException>(() => asList.RemoveAt(0));

        snapshot[0].Title = "外部篡改";
        snapshot[0].IsCompleted = true;
        snapshot[0].CompletedAt = DateTimeOffset.UtcNow;
        snapshot[0].Deadlines[0] = new TimeOnly(6, 0);
        snapshot[0].Deadlines.Add(new TimeOnly(7, 0));
        added.Title = "返回值篡改";
        added.Deadlines.Clear();

        var stored = service.GetDay(today)!.Items;
        Check.Equal("原始标题", stored[0].Title);
        Check.Equal("原始标题", service.GetItemsForDisplay(today)[0].Title);
        Check.False(stored[0].IsCompleted);
        Check.Null(stored[0].CompletedAt);
        Check.SequenceEqual(new[] { new TimeOnly(18, 0) }, stored[0].Deadlines);
        Check.SequenceEqual(new[] { new TimeOnly(18, 0) }, service.GetItemsForDisplay(today)[0].Deadlines);
        Check.Equal(2, stored.Count);
    }

    public static void DailyItemCounts_AreUnlimited_ForTimedAndUntimed()
    {
        using var fixture = new ServiceFixture(TestTime.At(0, 8, 0));
        var service = fixture.Service;
        var today = service.Today;

        for (var i = 0; i < 205; i++)
        {
            var at = new TimeOnly(i % 24, i % 60);
            Check.Ok(service.AddItem(
                today,
                $"带时间 {i}",
                at,
                at,
                new[] { at }));
        }

        Check.Equal(205, service.GetDay(today)!.Items.Count);
        Check.Equal(205, service.GetDay(today)!.Items.Count(item => item.HasTime));

        for (var i = 0; i < 205; i++)
        {
            Check.Ok(service.AddItem(today, $"无时间 {i}"));
        }

        Check.Equal(410, service.GetDay(today)!.Items.Count);
        Check.Equal(205, service.GetDay(today)!.Items.Count(item => item.HasTime));
        Check.Equal(205, service.GetDay(today)!.Items.Count(item => !item.HasTime));
        Check.False(service.IsFinalized(today));
        Check.Null(service.GetReview(today));
    }

    public static void UpdateItem_EditsAllFields_AndKeepsCompletion()
    {
        using var fixture = new ServiceFixture(TestTime.At(0, 8, 0));
        var service = fixture.Service;
        var today = service.Today;
        var item = Check.OkValue(service.AddItem(
            today,
            "  原标题  ",
            new TimeOnly(9, 0),
            new TimeOnly(10, 0),
            new[] { new TimeOnly(15, 0), new TimeOnly(11, 0) }));
        Check.SequenceEqual(
            new[] { new TimeOnly(11, 0), new TimeOnly(15, 0) },
            item.Deadlines);
        Check.Ok(service.ToggleItem(today, item.Id));
        var completedAt = service.GetDay(today)!.Items.Single().CompletedAt;
        Check.NotNull(completedAt);

        Check.Ok(service.UpdateItem(
            today,
            item.Id,
            "  更新后的标题  ",
            new TimeOnly(8, 30),
            new TimeOnly(9, 30),
            new[] { new TimeOnly(16, 0), new TimeOnly(8, 45), new TimeOnly(12, 0) }));

        var stored = service.GetDay(today)!.Items.Single();
        Check.Equal(item.Id, stored.Id);
        Check.Equal("更新后的标题", stored.Title);
        Check.Equal(new TimeOnly(8, 30), stored.Start);
        Check.Equal(new TimeOnly(9, 30), stored.End);
        Check.SequenceEqual(
            new[] { new TimeOnly(8, 45), new TimeOnly(12, 0), new TimeOnly(16, 0) },
            stored.Deadlines);
        Check.True(stored.IsCompleted, "Editing content must preserve completion state.");
        Check.Equal(completedAt, stored.CompletedAt);

        Check.Ok(service.UpdateItem(today, item.Id, "改成无时间", null, null));
        stored = service.GetDay(today)!.Items.Single();
        Check.Equal("改成无时间", stored.Title);
        Check.Null(stored.Start);
        Check.Null(stored.End);
        Check.Equal(0, stored.Deadlines.Count);
        Check.False(stored.HasTime);
        Check.True(stored.IsCompleted);
        Check.Equal(completedAt, stored.CompletedAt);
    }

    public static void UpdateItem_NotFoundAndValidationFailures_DoNotMutate()
    {
        using var fixture = new ServiceFixture();
        var service = fixture.Service;
        var today = service.Today;
        var item = Check.OkValue(service.AddItem(
            today,
            "原标题",
            new TimeOnly(9, 0),
            new TimeOnly(10, 0),
            new[] { new TimeOnly(12, 0) }));

        Check.Fails(
            service.UpdateItem(today, Guid.NewGuid().ToString("N"), "标题", null, null),
            "未找到");
        Check.Fails(
            service.UpdateItem(today, item.Id, " ", new TimeOnly(8, 0), new TimeOnly(9, 0)),
            "不能为空");
        Check.Fails(
            service.UpdateItem(today, item.Id, "坏时间", new TimeOnly(11, 0), new TimeOnly(10, 0)),
            "不能晚于");
        Check.Fails(
            service.UpdateItem(
                today,
                item.Id,
                "坏期限",
                new TimeOnly(9, 0),
                new TimeOnly(10, 0),
                new[] { new TimeOnly(8, 59) }),
            "不能早于");

        var stored = service.GetDay(today)!.Items.Single();
        Check.Equal("原标题", stored.Title);
        Check.Equal(new TimeOnly(9, 0), stored.Start);
        Check.Equal(new TimeOnly(10, 0), stored.End);
        Check.SequenceEqual(new[] { new TimeOnly(12, 0) }, stored.Deadlines);
        Check.True(stored.HasTime);
    }

    public static void DeleteItem_RemovesAndDeletesEmptyDay_NotFoundFails()
    {
        using var fixture = new ServiceFixture();
        var service = fixture.Service;
        var today = service.Today;
        var first = Check.OkValue(service.AddItem(today, "第一项"));
        var second = Check.OkValue(service.AddItem(today, "第二项"));

        Check.Fails(service.DeleteItem(today, Guid.NewGuid().ToString("N")), "未找到");
        Check.Equal(2, service.GetDay(today)!.Items.Count);

        Check.Ok(service.DeleteItem(today, first.Id));
        Check.Equal(second.Id, service.GetDay(today)!.Items.Single().Id);
        Check.True(service.HasItems(today));

        Check.Ok(service.DeleteItem(today, second.Id));
        Check.Null(service.GetDay(today));
        Check.False(service.HasItems(today));
        Check.False(service.Data.Days.ContainsKey(PlanService.DateKey(today)));
        Check.Fails(service.DeleteItem(today, second.Id), "未找到");
    }

    public static void ToggleItem_SetsAndClearsCompletedAt_AndNotFoundFails()
    {
        using var fixture = new ServiceFixture(TestTime.At(0, 8, 0));
        var service = fixture.Service;
        var today = service.Today;
        var item = Check.OkValue(service.AddItem(today, "要完成的事"));

        Check.Fails(service.ToggleItem(today, "missing-id"), "未找到");
        Check.Ok(service.ToggleItem(today, item.Id));
        var stored = service.GetDay(today)!.Items.Single();
        Check.True(stored.IsCompleted);
        Check.NotNull(stored.CompletedAt);
        Check.Equal(fixture.Clock.Value, stored.CompletedAt!.Value.DateTime);
        Check.False(item.IsCompleted, "The item returned by AddItem must be an isolated copy.");

        fixture.Clock.Advance(TimeSpan.FromMinutes(7));
        Check.Ok(service.ToggleItem(today, item.Id));
        Check.False(stored.IsCompleted);
        Check.Null(stored.CompletedAt);

        Check.Ok(service.ToggleItem(today, item.Id));
        Check.Equal(fixture.Clock.Value, stored.CompletedAt!.Value.DateTime);
    }

    public static void PastItems_BecomeReadOnly_AfterClockAdvances()
    {
        using var fixture = new ServiceFixture(TestTime.At(0, 8, 0));
        var service = fixture.Service;
        var originalDay = service.Today;
        var item = Check.OkValue(
            service.AddItem(originalDay, "留在昨天", new TimeOnly(8, 0), new TimeOnly(9, 0)));
        var untimed = Check.OkValue(service.AddItem(originalDay, "昨天无时间"));

        fixture.Clock.Advance(TimeSpan.FromDays(1));
        var newToday = service.Today;
        Check.Equal(originalDay.AddDays(1), newToday);
        Check.False(service.IsWithinPlanningRange(originalDay));
        Check.False(service.CanEdit(originalDay));
        Check.False(service.IsFinalized(originalDay), "Finalization has not been processed yet.");

        Check.Fails(service.AddItem(originalDay, "回填"), "过去");
        Check.True(service.IsFinalized(originalDay), "The first mutation must settle the due day first.");
        Check.Fails(service.UpdateItem(originalDay, item.Id, "改写", null, null), "过去");
        Check.Fails(service.DeleteItem(originalDay, item.Id), "过去");
        Check.Fails(service.ToggleItem(originalDay, untimed.Id), "过去");

        var stored = service.GetDay(originalDay)!;
        Check.Equal(2, stored.Items.Count);
        Check.Equal("留在昨天", stored.Items.Single(entry => entry.Id == item.Id).Title);
        Check.True(stored.Items.Single(entry => entry.Id == item.Id).HasTime);
        Check.False(stored.Items.Single(entry => entry.Id == untimed.Id).IsCompleted);
        Check.NotNull(service.GetReview(originalDay));
        Check.Equal(2, service.GetItemsForDisplay(originalDay).Count);
    }

    public static void OutOfRangeFuture_Seed_RejectsAddEditDeleteToggleAndCopy()
    {
        using var fixture = new ServiceFixture();
        var service = fixture.Service;
        var today = service.Today;
        var outside = service.HorizonEnd.AddDays(1);
        var key = PlanService.DateKey(outside);
        var seeded = new PlanItem
        {
            Id = Guid.NewGuid().ToString("N"),
            Title = "范围外事项",
            Start = new TimeOnly(9, 0),
            End = new TimeOnly(10, 0)
        };
        service.Data.Days[key] = new DayPlan { Items = new List<PlanItem> { seeded } };

        Check.False(service.IsWithinPlanningRange(outside));
        Check.False(service.CanEdit(outside));
        Check.Fails(service.AddItem(outside, "新增"), "不在可安排范围");
        Check.Fails(service.UpdateItem(outside, seeded.Id, "修改", null, null), "不在可安排范围");
        Check.Fails(service.DeleteItem(outside, seeded.Id), "不在可安排范围");
        Check.Fails(service.ToggleItem(outside, seeded.Id), "不在可安排范围");
        Check.Fails(service.CopyDay(today, outside), "不在可安排范围");

        var stored = service.GetDay(outside)!.Items.Single();
        Check.Equal("范围外事项", stored.Title);
        Check.Equal(seeded.Start, stored.Start);
        Check.False(stored.IsCompleted);
    }
}
