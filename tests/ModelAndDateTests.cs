using System.Text;
using System.Text.Json;
using Rixu.Core;

namespace Rixu.Tests;

internal static class ModelAndDateTests
{
    public static void DateKeys_RoundTrip_Invariant_AndRejectMalformed()
    {
        Check.Equal("2026-01-02", PlanService.DateKey(new DateOnly(2026, 1, 2)));
        Check.Equal("0001-01-01", PlanService.DateKey(new DateOnly(1, 1, 1)));
        Check.Equal(new DateOnly(2024, 2, 29), PlanService.ParseDate("2024-02-29"));
        Check.Equal(new DateOnly(9999, 12, 31), PlanService.ParseDate("9999-12-31"));

        string?[] invalidKeys =
        {
            null,
            "",
            "2026-1-02",
            "2026-01-2",
            "2026/01/02",
            "2026-13-01",
            "2026-02-30",
            " 2026-01-02",
            "2026-01-02 ",
            "2026-01-02T00:00:00",
            "0000-01-01",
            "abcd-ef-gh"
        };

        foreach (var key in invalidKeys)
        {
            Check.Throws<FormatException>(
                () => PlanService.ParseDate(key!),
                $"Malformed date key <{key ?? "<null>"}> should be rejected.");
        }
    }

    public static void ReviewCounts_TrackItems_AndUnfinishedFilter()
    {
        var review = new DayReview
        {
            Date = "2026-05-10",
            Trigger = "last_segment",
            Items = new List<ReviewItem>
            {
                new()
                {
                    Title = "晨间阅读",
                    Start = new TimeOnly(8, 0),
                    End = new TimeOnly(8, 30),
                    IsCompleted = true
                },
                new() { Title = "买菜" },
                new() { Title = "复盘", IsCompleted = true }
            }
        };

        Check.Equal(3, review.TotalCount);
        Check.Equal(2, review.CompletedCount);
        Check.Equal(1, review.UnfinishedCount);
        Check.Equal("买菜", review.UnfinishedItems.Single().Title);
        Check.True(review.Items[0].Start.HasValue && review.Items[0].End.HasValue);
        Check.True(new PlanItem
        {
            Start = new TimeOnly(9, 0),
            End = new TimeOnly(10, 0)
        }.HasTime);
        Check.True(new PlanItem { Start = new TimeOnly(9, 0) }.HasTime);
        Check.True(new PlanItem { End = new TimeOnly(10, 0) }.HasTime);
        Check.True(new PlanItem { Deadlines = { new TimeOnly(18, 0) } }.HasTime);
        Check.False(new PlanItem().HasTime);
        Check.Equal(0, review.Items[0].Deadlines.Count);

        var json = JsonSerializer.Serialize(review);
        using var document = JsonDocument.Parse(json);
        var root = document.RootElement;
        Check.False(root.TryGetProperty("TotalCount", out _), "TotalCount is derived and must not be persisted.");
        Check.False(root.TryGetProperty("CompletedCount", out _));
        Check.False(root.TryGetProperty("UnfinishedCount", out _));
        Check.False(root.TryGetProperty("UnfinishedItems", out _));

        var itemJson = JsonSerializer.Serialize(new PlanItem());
        using var itemDocument = JsonDocument.Parse(itemJson);
        Check.False(itemDocument.RootElement.TryGetProperty("HasTime", out _));
    }

    public static void OperationResults_CarrySuccessAndErrors()
    {
        var success = OperationResult.Ok();
        Check.True(success.Success);
        Check.Null(success.Error);

        var failure = OperationResult.Fail("操作失败");
        Check.False(failure.Success);
        Check.Equal("操作失败", failure.Error);

        var typedSuccess = OperationResult<int>.Ok(7);
        Check.True(typedSuccess.Success);
        Check.Null(typedSuccess.Error);
        Check.Equal(7, typedSuccess.Value);

        var typedFailure = OperationResult<int>.Fail("拒绝");
        Check.False(typedFailure.Success);
        Check.Equal("拒绝", typedFailure.Error);
    }
}
