using System.Diagnostics;

namespace PhoneNotify.Tests;

internal static class Assert
{
    public static void True(bool condition, string message = "Expected condition to be true")
    {
        if (!condition)
        {
            throw new AssertionException(message);
        }
    }

    public static void False(bool condition, string message = "Expected condition to be false")
    {
        if (condition)
        {
            throw new AssertionException(message);
        }
    }

    public static void Equal<T>(T expected, T actual, string message = "")
    {
        if (!EqualityComparer<T>.Default.Equals(expected, actual))
        {
            string prefix = string.IsNullOrEmpty(message) ? "" : message + ": ";
            throw new AssertionException($"{prefix}expected <{expected}>, actual <{actual}>");
        }
    }

    public static void NotNull(object? value, string message)
    {
        if (value == null)
        {
            throw new AssertionException(message);
        }
    }

    public static void Null(object? value, string message)
    {
        if (value != null)
        {
            throw new AssertionException(message);
        }
    }

    public static TException Throws<TException>(Action action, string message)
        where TException : Exception
    {
        try
        {
            action();
        }
        catch (TException ex)
        {
            return ex;
        }

        throw new AssertionException($"{message} (expected {typeof(TException).Name})");
    }

    public static async Task<TException> ThrowsAsync<TException>(Func<Task> action, string message)
        where TException : Exception
    {
        try
        {
            await action();
        }
        catch (TException ex)
        {
            return ex;
        }

        throw new AssertionException($"{message} (expected {typeof(TException).Name})");
    }
}

internal sealed class AssertionException(string message) : Exception(message);

internal sealed class TestRunner
{
    private readonly List<(string Name, Func<Task> Run)> _tests = [];

    public void Add(string name, Action test) => _tests.Add((name, () =>
    {
        test();
        return Task.CompletedTask;
    }));

    public void Add(string name, Func<Task> test) => _tests.Add((name, test));

    public List<string> RunAllOnUiThread(string? filter = null)
    {
        var results = new List<string>();
        var sw = Stopwatch.StartNew();
        int passed = 0;

        foreach (var (name, run) in _tests)
        {
            if (!string.IsNullOrWhiteSpace(filter) &&
                !name.Contains(filter, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            try
            {
                if (SynchronizationContext.Current is not WindowsFormsSynchronizationContext)
                {
                    SynchronizationContext.SetSynchronizationContext(new WindowsFormsSynchronizationContext());
                }

                AwaitOnUiThread(run(), timeoutSeconds: 30);
                passed++;
                string line = $"PASS: {name}";
                results.Add(line);
                Console.WriteLine(line);
                Console.Out.Flush();
            }
            catch (Exception ex)
            {
                throw new Exception($"FAIL [{name}]: {ex.Message}", ex);
            }
        }

        results.Add($"TOTAL: {passed} tests passed in {sw.ElapsedMilliseconds} ms");
        Console.WriteLine(results[^1]);
        Console.Out.Flush();
        return results;
    }

    public static void PumpUntil(Func<bool> condition, int timeoutSeconds = 15)
    {
        var sw = Stopwatch.StartNew();
        while (!condition())
        {
            if (sw.Elapsed.TotalSeconds > timeoutSeconds)
            {
                throw new TimeoutException("UI pump condition timed out.");
            }

            System.Windows.Forms.Application.DoEvents();
            Thread.Sleep(10);
        }

        System.Windows.Forms.Application.DoEvents();
    }

    public static void AwaitOnUiThread(Task task, int timeoutSeconds = 25)
    {
        PumpUntil(() => task.IsCompleted, timeoutSeconds);
        task.GetAwaiter().GetResult();
    }

    public static T AwaitOnUiThread<T>(Task<T> task, int timeoutSeconds = 25)
    {
        PumpUntil(() => task.IsCompleted, timeoutSeconds);
        return task.GetAwaiter().GetResult();
    }
}

internal sealed class TempTestDirectory : IDisposable
{
    public string Path { get; }

    public TempTestDirectory(string prefix = "pn-test")
    {
        Path = System.IO.Path.Combine(System.IO.Path.GetTempPath(), $"{prefix}-{Guid.NewGuid():N}");
        Directory.CreateDirectory(Path);
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(Path))
            {
                Directory.Delete(Path, recursive: true);
            }
        }
        catch
        {
        }
    }
}
