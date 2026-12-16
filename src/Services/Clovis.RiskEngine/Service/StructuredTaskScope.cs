namespace Clovis.RiskEngine.Service;

using System.Diagnostics;

/// <summary>
/// Structured concurrency helper for parallel execution with deadline cancellation.
/// Equivalent to Java 25's StructuredTaskScope.open(Joiner.awaitAllSuccessfulOrThrow(), ...)
/// </summary>
public static class StructuredTaskScope
{
    /// <summary>
    /// Runs multiple tasks in parallel with a shared deadline.
    /// Cancels all tasks if any fails or deadline expires.
    /// </summary>
    public static async Task<T[]> RunAllAsync<T>(
        IEnumerable<Func<CancellationToken, Task<T>>> tasks,
        TimeSpan deadline,
        CancellationToken externalToken = default)
    {
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(externalToken);
        cts.CancelAfter(deadline);

        var taskList = tasks.Select(f => f(cts.Token)).ToArray();

        try
        {
            return await Task.WhenAll(taskList);
        }
        catch (OperationCanceledException) when (cts.Token.IsCancellationRequested)
        {
            throw new TimeoutException($"Parallel execution exceeded deadline of {deadline.TotalMilliseconds}ms");
        }
        catch
        {
            cts.Cancel();
            throw;
        }
    }

    /// <summary>
    /// Runs multiple tasks and returns the first successful result.
    /// Cancels remaining tasks on first success or if all fail.
    /// </summary>
    public static async Task<T> RunFirstSuccessAsync<T>(
        IEnumerable<Func<CancellationToken, Task<T>>> tasks,
        TimeSpan deadline,
        CancellationToken externalToken = default)
    {
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(externalToken);
        cts.CancelAfter(deadline);

        var taskList = tasks.Select(f => f(cts.Token)).ToArray();

        try
        {
            var completedTask = await Task.WhenAny(taskList);
            var result = await completedTask;
            cts.Cancel();
            return result;
        }
        catch (OperationCanceledException) when (cts.Token.IsCancellationRequested)
        {
            throw new TimeoutException($"No task succeeded within deadline of {deadline.TotalMilliseconds}ms");
        }
    }

    /// <summary>
    /// Runs tasks with individual deadlines and collects all results or exceptions.
    /// </summary>
    public static async Task<ParallelResult<T>> RunWithIndividualDeadlinesAsync<T>(
        IEnumerable<(string Name, Func<CancellationToken, Task<T>> Task, TimeSpan Deadline)> tasks,
        CancellationToken externalToken = default)
    {
        var results = new List<ParallelResultItem<T>>();

        foreach (var (name, taskFunc, deadline) in tasks)
        {
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(externalToken);
            cts.CancelAfter(deadline);

            var stopwatch = Stopwatch.StartNew();
            try
            {
                var result = await taskFunc(cts.Token);
                stopwatch.Stop();
                results.Add(new ParallelResultItem<T>(name, result, null, stopwatch.Elapsed));
            }
            catch (OperationCanceledException) when (cts.Token.IsCancellationRequested)
            {
                stopwatch.Stop();
                results.Add(new ParallelResultItem<T>(name, default, new TimeoutException($"Task '{name}' exceeded deadline of {deadline.TotalMilliseconds}ms"), stopwatch.Elapsed));
            }
            catch (Exception ex)
            {
                stopwatch.Stop();
                results.Add(new ParallelResultItem<T>(name, default, ex, stopwatch.Elapsed));
            }
        }

        return new ParallelResult<T>(results);
    }
}

/// <summary>
/// Result of parallel execution with individual deadlines.
/// </summary>
/// <typeparam name="T">Result type.</typeparam>
/// <param name="Items">Individual task results.</param>
public sealed record ParallelResult<T>(IReadOnlyList<ParallelResultItem<T>> Items)
{
    public bool AllSucceeded => Items.All(i => i.Exception == null);
    public IReadOnlyList<ParallelResultItem<T>> Successful => Items.Where(i => i.Exception == null).ToList();
    public IReadOnlyList<ParallelResultItem<T>> Failed => Items.Where(i => i.Exception != null).ToList();
}

/// <summary>
/// Individual task result in parallel execution.
/// </summary>
/// <typeparam name="T">Result type.</typeparam>
/// <param name="Name">Task name.</param>
/// <param name="Result">Task result (default if failed).</param>
/// <param name="Exception">Exception if failed.</param>
/// <param name="Duration">Execution duration.</param>
public sealed record ParallelResultItem<T>(
    string Name,
    T? Result,
    Exception? Exception,
    TimeSpan Duration);