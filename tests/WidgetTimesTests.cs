using Rixu.Core;

namespace Rixu.Tests;

internal static class WidgetTimesTests
{
    public static void WidgetTimeDisplay_UsesStartAndLatestEnd_WithBlankForUnset()
    {
        var untimed = new PlanItem { Title = "两个都没设" };
        Check.Null(untimed.LatestEnd);
        Check.Equal(string.Empty, WidgetTimeDisplay.StartText(untimed));
        Check.Equal(string.Empty, WidgetTimeDisplay.LatestEndText(untimed));

        var startOnly = new PlanItem { Title = "只设开始", Start = new TimeOnly(9, 5) };
        Check.Null(startOnly.LatestEnd);
        Check.Equal("09:05", WidgetTimeDisplay.StartText(startOnly));
        Check.Equal(string.Empty, WidgetTimeDisplay.LatestEndText(startOnly));

        var deadlinesOnly = new PlanItem
        {
            Title = "多个结束时间",
            Deadlines = new List<TimeOnly> { new(18, 0), new(22, 30), new(21, 15) }
        };
        Check.Equal(new TimeOnly(22, 30), deadlinesOnly.LatestEnd);
        Check.Equal(string.Empty, WidgetTimeDisplay.StartText(deadlinesOnly));
        Check.Equal("22:30", WidgetTimeDisplay.LatestEndText(deadlinesOnly));

        var legacyAndNew = new PlanItem
        {
            Title = "旧单结束与多结束兼容",
            Start = new TimeOnly(7, 5),
            End = new TimeOnly(23, 10),
            Deadlines = new List<TimeOnly> { new(19, 0), new(20, 0) }
        };
        Check.Equal(new TimeOnly(23, 10), legacyAndNew.LatestEnd);
        Check.Equal("07:05", WidgetTimeDisplay.StartText(legacyAndNew));
        Check.Equal("23:10", WidgetTimeDisplay.LatestEndText(legacyAndNew));

        var legacyOnly = new PlanItem { Title = "旧单结束", End = new TimeOnly(23, 59) };
        Check.Equal("23:59", WidgetTimeDisplay.LatestEndText(legacyOnly));
    }

    public static void WidgetTimes_DefaultOff_SettlesBeforeUpdate_AndPersists()
    {
        using (var fixture = new ServiceFixture(TestTime.At(0, 8, 0)))
        {
            var service = fixture.Service;
            Check.False(service.Data.Settings.ShowWidgetTimes);

            Check.Ok(service.UpdateWidgetTimes(true));
            Check.True(service.Data.Settings.ShowWidgetTimes);
            var reloaded = fixture.ReloadService();
            Check.True(reloaded.Data.Settings.ShowWidgetTimes, "Enabled widget times must survive a JSON round trip.");

            Check.Ok(service.UpdateWidgetTimes(false));
            Check.False(service.Data.Settings.ShowWidgetTimes);
            reloaded = fixture.ReloadService();
            Check.False(reloaded.Data.Settings.ShowWidgetTimes, "Disabled widget times must survive a JSON round trip.");
        }

        using (var fixture = new ServiceFixture(TestTime.At(0, 8, 0)))
        {
            var service = fixture.Service;
            var day = service.Today;
            Check.Ok(service.UpdateSettlementTime(new TimeOnly(9, 0)));
            Check.Ok(service.AddItem(day, "到点事项", new TimeOnly(8, 30), new TimeOnly(9, 0)));
            fixture.Clock.Value = TestTime.At(0, 9, 0);

            Check.Ok(service.UpdateWidgetTimes(true));
            Check.True(service.IsFinalized(day), "Changing a global display setting must settle due days first.");
            Check.NotNull(service.GetReview(day));
            Check.True(service.Data.Settings.ShowWidgetTimes);
        }
    }
}
