// ============================================================================
// DueDone / Rixu · 文件职责与维护注释
// 运行维护说明（与 `运行维护说明.md` 配套）：
// 批量文本解析器（纯领域、无 IO）：把一行一条的文本解析为 BulkParsedItem。
// 支持「/」行分隔（全角「／」亦可）、「开始=HH:mm」、「结束=HH:mm,HH:mm」（最多10项、升序去重），
// 并逐行收集用户可读的 BulkParseIssue；旧「\\」「|」分隔给出明确错误。
// 维护要点：解析结果必须继续保持整批原子提交；不要在此访问 Android 或文件系统。
// ============================================================================
using System.Globalization;

namespace Rixu.Core;

public sealed class BulkParsedItem
{
    public int LineNumber { get; init; }
    public string Title { get; init; } = "";
    public TimeOnly? Start { get; init; }
    public List<TimeOnly> EndTimes { get; init; } = new();
}

public sealed class BulkParseIssue
{
    public int LineNumber { get; init; }
    public string Message { get; init; } = "";
}

public sealed class BulkParseResult
{
    public IReadOnlyList<BulkParsedItem> Items { get; init; } = Array.Empty<BulkParsedItem>();
    public IReadOnlyList<BulkParseIssue> Issues { get; init; } = Array.Empty<BulkParseIssue>();
}

/// <summary>
/// Parses one event per line. Fields are separated by a forward slash:
///   标题 / 开始=HH:mm / 结束=HH:mm,HH:mm
/// Only the title is mandatory; the two optional fields may appear in any order.
/// Up to ten end times may be listed with English or Chinese commas.
/// </summary>
public static class BulkItemTextParser
{
    public const string SyntaxHelp =
        "一行写一条事项，标题放最前面；用斜杠 / 分隔可选字段。\n" +
        "可用字段：开始=HH:mm、结束=HH:mm,HH:mm（每个事项最多 10 个结束时间，用英文逗号或中文逗号分隔）。\n\n" +
        "示例：\n" +
        "写周报 / 开始=09:00 / 结束=10:30,12:00,13:00\n" +
        "买牛奶\n" +
        "晨会 / 开始=08:30 / 结束=09:00\n" +
        "提交报告 / 结束=18:00\n" +
        "整理房间 / 开始=14:00 / 结束=15:30,16:30";
    public static BulkParseResult Parse(string? text)
    {
        var parsedItems = new List<BulkParsedItem>();
        var issues = new List<BulkParseIssue>();
        if (string.IsNullOrWhiteSpace(text))
        {
            return new BulkParseResult();
        }

        var lines = text.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');
        for (var lineIndex = 0; lineIndex < lines.Length; lineIndex++)
        {
            var lineNumber = lineIndex + 1;
            var rawLine = lines[lineIndex];
            if (string.IsNullOrWhiteSpace(rawLine))
            {
                continue;
            }

            if (rawLine.Contains('\\') || rawLine.Contains('＼') || rawLine.Contains('|') || rawLine.Contains('｜'))
            {
                issues.Add(new BulkParseIssue
                {
                    LineNumber = lineNumber,
                    Message = "字段分隔请使用斜杠 /（不再使用反斜杠或 |）；一行内也不要出现这些旧分隔符。"
                });
                continue;
            }

            var line = rawLine.Replace('／', '/');
            var parts = line.Split('/');
            var title = parts[0].Trim();
            var lineIssues = new List<string>();
            if (title.Length == 0)
            {
                lineIssues.Add("标题不能为空，格式应为“标题 / 开始=09:00 / 结束=10:30,12:00,13:00”。");
            }
            else if (new StringInfo(title).LengthInTextElements > PlannerRules.MaxTitleLength)
            {
                lineIssues.Add("事项标题不能超过 80 个字。");
            }

            TimeOnly? start = null;
            var endTimes = new List<TimeOnly>();
            var seenFields = new HashSet<string>(StringComparer.Ordinal);

            for (var partIndex = 1; partIndex < parts.Length; partIndex++)
            {
                var field = parts[partIndex].Trim();
                if (field.Length == 0)
                {
                    lineIssues.Add("多了一个空的字段；不需要的字段请整段删掉。");
                    continue;
                }

                var separatorIndex = field.IndexOfAny(new[] { '=', '＝' });
                if (separatorIndex < 0)
                {
                    var colonIndex = field.IndexOfAny(new[] { ':', '：' });
                    var colonKey = colonIndex > 0 ? field[..colonIndex].Trim() : string.Empty;
                    if (colonIndex > 0 && colonKey is "开始" or "开始时间" or "结束" or "结束时间")
                    {
                        separatorIndex = colonIndex;
                    }
                    else
                    {
                        lineIssues.Add($"字段“{field}”缺少“=”，应写成 开始=09:00 或 结束=10:30,12:00。字段之间请用斜杠 / 分隔。");
                        continue;
                    }
                }

                var key = field[..separatorIndex].Trim();
                var value = field[(separatorIndex + 1)..].Trim();
                if (key.Length == 0)
                {
                    lineIssues.Add($"字段“{field}”缺少字段名，可用字段：开始、结束。");
                    continue;
                }

                if (key is "开始时间")
                {
                    key = "开始";
                }
                else if (key is "结束时间")
                {
                    key = "结束";
                }

                if (key is not ("开始" or "结束"))
                {
                    lineIssues.Add($"无法识别字段“{key}”，可用字段：开始、结束。字段之间请使用斜杠 / 分隔。");
                    continue;
                }

                if (!seenFields.Add(key))
                {
                    lineIssues.Add($"同一事项的“{key}”只能写一次。");
                    continue;
                }

                if (value.Length == 0)
                {
                    lineIssues.Add($"字段“{key}”后面缺少时间。");
                    continue;
                }

                if (key == "开始")
                {
                    if (TryParseClock(value, out var time))
                    {
                        start = time;
                    }
                    else
                    {
                        lineIssues.Add(InvalidTimeMessage(value));
                    }
                }
                else
                {
                    var tokens = value.Split(new[] { ',', '，' }, StringSplitOptions.None);
                    var parsedEndTimes = new List<TimeOnly>();
                    var hadInvalid = false;
                    foreach (var rawToken in tokens)
                    {
                        var token = rawToken.Trim();
                        if (token.Length == 0)
                        {
                            lineIssues.Add("结束时间列表中有空的时间，请用英文逗号或中文逗号分隔，例如 结束=12:00,13:00。");
                            hadInvalid = true;
                            continue;
                        }

                        if (TryParseClock(token, out var endTime))
                        {
                            parsedEndTimes.Add(endTime);
                        }
                        else
                        {
                            lineIssues.Add(InvalidTimeMessage(token));
                            hadInvalid = true;
                        }
                    }

                    if (hadInvalid)
                    {
                        continue;
                    }

                    if (parsedEndTimes.Count > PlannerRules.MaxDeadlinesPerItem)
                    {
                        lineIssues.Add("每个事项最多只能设置 10 个结束时间。");
                    }
                    else if (parsedEndTimes.Distinct().Count() != parsedEndTimes.Count)
                    {
                        lineIssues.Add("结束时间不能重复。");
                    }
                    else
                    {
                        parsedEndTimes.Sort();
                        endTimes = parsedEndTimes;
                    }
                }
            }

            if (lineIssues.Count == 0 && start.HasValue && endTimes.Count > 0 && endTimes[0] < start.Value)
            {
                lineIssues.Add("结束时间不能早于开始时间。");
            }

            if (lineIssues.Count > 0)
            {
                issues.Add(new BulkParseIssue { LineNumber = lineNumber, Message = lineIssues[0] });
                continue;
            }

            parsedItems.Add(new BulkParsedItem
            {
                LineNumber = lineNumber,
                Title = title,
                Start = start,
                EndTimes = endTimes
            });
        }

        return new BulkParseResult { Items = parsedItems.AsReadOnly(), Issues = issues.AsReadOnly() };
    }

    private static bool TryParseClock(string value, out TimeOnly time)
    {
        time = default;
        return value.Length == 5
               && value[2] == ':'
               && char.IsAsciiDigit(value[0]) && char.IsAsciiDigit(value[1])
               && char.IsAsciiDigit(value[3]) && char.IsAsciiDigit(value[4])
               && TimeOnly.TryParseExact(value, "HH:mm", CultureInfo.InvariantCulture, DateTimeStyles.None, out time);
    }

    private static string InvalidTimeMessage(string value) =>
        $"时间“{value}”格式不正确，应为 24 小时制 HH:mm（如 09:30）；分钟只能到 59。";
}
