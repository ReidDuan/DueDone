// ============================================================================
// DueDone / Rixu · 文件职责与维护注释
// 运行维护说明（与 `运行维护说明.md` 配套）：
// 批量文本领域扩展（partial）：将 BulkTextParser 的解析结果交给 PlanService 做日期/权限校验，
// 在全部行合法后整批添加并只保存一次（任一行错误整批拒绝，返回带行号错误）。
// 维护要点：不要改成逐行落盘；上限/原子性和 BulkTextParser 的错误语义必须一起维护。
// ============================================================================
namespace Rixu.Core;

public sealed partial class PlanService
{
    /// <summary>Parses bulk text for live preview/validation without changing any data.</summary>
    public static BulkParseResult ParseBulkText(string? text) => BulkItemTextParser.Parse(text);

    /// <summary>
    /// Adds all items described by the bulk syntax in one save. If any line is invalid, nothing is
    /// added; the caller can show the line-numbered issues returned by <see cref="ParseBulkText"/>.
    /// </summary>
    public OperationResult<int> AddItemsFromText(DateOnly date, string? text)
    {
        var now = Now;
        SettleDueReviewsAndCleanup(now);
        var today = DateOnly.FromDateTime(now);
        var dateError = GetEditError(date, today);
        if (dateError is not null)
        {
            return OperationResult<int>.Fail(dateError);
        }

        var parsed = BulkItemTextParser.Parse(text);
        if (parsed.Issues.Count > 0)
        {
            var first = parsed.Issues[0];
            return OperationResult<int>.Fail($"第 {first.LineNumber} 行：{first.Message}");
        }

        if (parsed.Items.Count == 0)
        {
            return OperationResult<int>.Fail("没有可添加的事项，请至少输入一行。");
        }

        var normalized = new List<(BulkParsedItem Item, string Title, List<TimeOnly> EndTimes)>(parsed.Items.Count);
        foreach (var item in parsed.Items)
        {
            var fieldError = ValidateEndTimesFields(item.Title, item.Start, item.EndTimes, out var title, out var endTimes);
            if (fieldError is not null)
            {
                return OperationResult<int>.Fail($"第 {item.LineNumber} 行：{fieldError}");
            }

            normalized.Add((item, title, endTimes));
        }

        var key = DateKey(date);
        if (!Data.Days.TryGetValue(key, out var day) || day is null)
        {
            day = new DayPlan();
            Data.Days[key] = day;
        }

        day.Items ??= new List<PlanItem>();
        foreach (var entry in normalized)
        {
            day.Items.Add(new PlanItem
            {
                Id = PlannerRules.NewId(),
                Title = entry.Title,
                Start = entry.Item.Start,
                End = null,
                Deadlines = entry.EndTimes,
                IsCompleted = false,
                CompletedAt = null
            });
        }

        FinalizeDue(now, date);
        Repository.Save();
        return OperationResult<int>.Ok(normalized.Count);
    }
}
