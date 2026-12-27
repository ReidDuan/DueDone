using Rixu.Core;

namespace Rixu.Tests;

internal sealed class CheckFailedException : Exception
{
    public CheckFailedException(string message) : base(message)
    {
    }
}

internal static class Check
{
    public static void True(bool condition, string message = "Condition was false.")
    {
        if (!condition)
        {
            throw new CheckFailedException(message);
        }
    }

    public static void False(bool condition, string message = "Condition was true.")
    {
        True(!condition, message);
    }

    public static void Equal<T>(T expected, T actual, string? message = null)
    {
        if (!EqualityComparer<T>.Default.Equals(expected, actual))
        {
            throw new CheckFailedException(
                $"{message ?? "Values differ"}: expected <{Format(expected)}>, actual <{Format(actual)}>.");
        }
    }

    public static void NotEqual<T>(T unexpected, T actual, string? message = null)
    {
        if (EqualityComparer<T>.Default.Equals(unexpected, actual))
        {
            throw new CheckFailedException(
                $"{message ?? "Values should differ"}: both were <{Format(actual)}>.");
        }
    }

    public static void Null(object? value, string? message = null)
    {
        if (value is not null)
        {
            throw new CheckFailedException($"{message ?? "Expected null"}: actual <{Format(value)}>.");
        }
    }

    public static void NotNull(object? value, string? message = null)
    {
        if (value is null)
        {
            throw new CheckFailedException(message ?? "Expected a non-null value.");
        }
    }

    public static T NotNull<T>(T? value, string? message = null) where T : class
    {
        if (value is null)
        {
            throw new CheckFailedException(message ?? "Expected a non-null reference.");
        }

        return value;
    }

    public static void Contains(string expectedSubstring, string? actual, string? message = null)
    {
        if (actual is null || !actual.Contains(expectedSubstring, StringComparison.Ordinal))
        {
            throw new CheckFailedException(
                $"{message ?? "Substring not found"}: expected <{expectedSubstring}> in <{actual ?? "<null>"}>.");
        }
    }

    public static void SequenceEqual<T>(
        IEnumerable<T> expected,
        IEnumerable<T> actual,
        string? message = null)
    {
        var expectedList = expected.ToList();
        var actualList = actual.ToList();
        if (!expectedList.SequenceEqual(actualList))
        {
            throw new CheckFailedException(
                $"{message ?? "Sequences differ"}: expected [{string.Join(", ", expectedList.Select(Format))}], " +
                $"actual [{string.Join(", ", actualList.Select(Format))}].");
        }
    }

    public static T Single<T>(IEnumerable<T> values, string? message = null)
    {
        var list = values.ToList();
        if (list.Count != 1)
        {
            throw new CheckFailedException(
                $"{message ?? "Expected exactly one element"}: actual count {list.Count}.");
        }

        return list[0];
    }

    public static TException Throws<TException>(Action action, string? message = null) where TException : Exception
    {
        try
        {
            action();
        }
        catch (TException ex)
        {
            return ex;
        }
        catch (Exception ex)
        {
            throw new CheckFailedException(
                $"{message ?? "Unexpected exception type"}: expected {typeof(TException).Name}, " +
                $"got {ex.GetType().Name}: {ex.Message}");
        }

        throw new CheckFailedException(
            $"{message ?? "Expected an exception"}: expected {typeof(TException).Name}, but none was thrown.");
    }

    public static void ThrowsAny<TFirst, TSecond>(Action action, string? message = null)
        where TFirst : Exception
        where TSecond : Exception
    {
        try
        {
            action();
        }
        catch (Exception ex) when (ex is TFirst or TSecond)
        {
            return;
        }
        catch (Exception ex)
        {
            throw new CheckFailedException(
                $"{message ?? "Unexpected exception type"}: expected {typeof(TFirst).Name} or " +
                $"{typeof(TSecond).Name}, got {ex.GetType().Name}: {ex.Message}");
        }

        throw new CheckFailedException(
            $"{message ?? "Expected an exception"}: expected {typeof(TFirst).Name} or " +
            $"{typeof(TSecond).Name}, but none was thrown.");
    }

    public static void Ok(OperationResult result)
    {
        True(result.Success, $"Expected success, got failure: {result.Error ?? "<no error>"}.");
        Null(result.Error, "A successful operation should not carry an error message.");
    }

    public static T OkValue<T>(OperationResult<T> result)
    {
        Ok(result);
        if (result.Value is null)
        {
            throw new CheckFailedException("A successful generic operation must carry a value.");
        }

        return result.Value;
    }

    public static void Fails(OperationResult result, string? expectedErrorSubstring = null)
    {
        False(result.Success, "Expected the operation to fail, but it succeeded.");
        var error = NotNull(result.Error, "A failed operation must include an error message.");
        True(error.Any(IsHanCharacter), $"The failure message must be in Chinese: <{error}>.");
        if (expectedErrorSubstring is not null)
        {
            Contains(expectedErrorSubstring, error);
        }
    }

    private static bool IsHanCharacter(char value) => value is >= '\u4e00' and <= '\u9fff';

    private static string Format<T>(T value) => value switch
    {
        null => "<null>",
        string text => "\"" + text + "\"",
        _ => value.ToString() ?? ""
    };
}

internal static class TestRunner
{
    private static int _passed;
    private static readonly List<string> Failures = new();

    public static void Run(string name, Action body)
    {
        try
        {
            body();
            _passed++;
            Console.WriteLine($"PASS  {name}");
        }
        catch (Exception ex)
        {
            Failures.Add($"{name}: {ex.Message}");
            Console.WriteLine($"FAIL  {name}");
            Console.WriteLine($"      {ex.GetType().Name}: {ex.Message}");
        }
    }

    public static int Finish()
    {
        Console.WriteLine();
        Console.WriteLine($"SUMMARY: {_passed} passed, {Failures.Count} failed, {_passed + Failures.Count} total");
        if (Failures.Count > 0)
        {
            Console.WriteLine("FAILED TESTS:");
            foreach (var failure in Failures)
            {
                Console.WriteLine("  - " + failure);
            }
        }

        return Failures.Count == 0 ? 0 : 1;
    }
}

internal sealed class TestClock
{
    public TestClock(DateTime value)
    {
        Value = value;
    }

    public DateTime Value { get; set; }

    public void Advance(TimeSpan amount)
    {
        Value = Value.Add(amount);
    }
}

internal static class TestTime
{
    private static readonly DateTime BaseMidnight =
        new(2026, 5, 10, 0, 0, 0, DateTimeKind.Unspecified);

    public static DateTime At(int dayOffset, int hour, int minute, int second = 0) =>
        BaseMidnight.AddDays(dayOffset).AddHours(hour).AddMinutes(minute).AddSeconds(second);
}

internal sealed class TempDirectory : IDisposable
{
    public TempDirectory()
    {
        Path = System.IO.Path.Combine(
            System.IO.Path.GetTempPath(),
            "Rixu.Core.Tests",
            Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path);
    }

    public string Path { get; }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(Path))
            {
                Directory.Delete(Path, recursive: true);
            }
        }
        catch (IOException)
        {
            // A cleanup failure must not hide the test result.
        }
        catch (UnauthorizedAccessException)
        {
            // Same as above; the OS temp directory is periodically cleaned by the OS.
        }
    }
}

internal sealed class ServiceFixture : IDisposable
{
    public ServiceFixture(DateTime? now = null)
    {
        Temp = new TempDirectory();
        FilePath = Path.Combine(Temp.Path, "data", "plan.json");
        Clock = new TestClock(now ?? TestTime.At(0, 8, 0));
        Repository = new PlanRepository(FilePath);
        Service = new PlanService(Repository, () => Clock.Value);
    }

    public TempDirectory Temp { get; }

    public string FilePath { get; }

    public TestClock Clock { get; }

    public PlanRepository Repository { get; }

    public PlanService Service { get; }

    public PlanService ReloadService()
    {
        Repository.Load();
        return new PlanService(Repository, () => Clock.Value);
    }

    public void Dispose()
    {
        Temp.Dispose();
    }
}
