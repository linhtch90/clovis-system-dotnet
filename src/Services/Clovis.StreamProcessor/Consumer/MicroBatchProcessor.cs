namespace Clovis.StreamProcessor.Consumer;

using Clovis.Common.Domain;
using Clovis.StreamProcessor.Configuration;
using Clovis.Observability;
using Confluent.Kafka;
using Microsoft.Extensions.Options;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.Diagnostics.Metrics;

/// <summary>
/// Micro-batch processor using Channel&lt;T&gt; for backpressure and batching.
/// Equivalent to Java 25: Stream.gather(Gatherers.windowFixed(100))
/// </summary>
/// <typeparam name="T">Event type.</typeparam>
public sealed class MicroBatchProcessor<T> : IAsyncDisposable where T : notnull
{
    private readonly Channel<T> _channel;
    private readonly MicroBatchOptions _options;
    private readonly Func<IReadOnlyList<T>, CancellationToken, Task> _batchHandler;
    private readonly Meter _meter;
    private readonly Counter<long> _batchesProcessed;
    private readonly Counter<long> _eventsProcessed;
    private readonly Histogram<double> _batchLatency;
    private readonly Histogram<int> _batchSize;
    private readonly CancellationTokenSource _cts = new();
    private readonly List<Task> _workerTasks = new();
    private bool _disposed;

    public MicroBatchProcessor(
        IOptions<MicroBatchOptions> options,
        Func<IReadOnlyList<T>, CancellationToken, Task> batchHandler)
    {
        _options = options.Value;
        _batchHandler = batchHandler;

        var boundedOptions = new BoundedChannelOptions(_options.BatchSize * _options.MaxConcurrentBatches)
        {
            FullMode = BoundedChannelFullMode.Wait,
            SingleReader = false,
            SingleWriter = false
        };
        _channel = Channel.CreateBounded<T>(boundedOptions);

        _meter = new Meter("Clovis.StreamProcessor.MicroBatch");
        _batchesProcessed = _meter.CreateCounter<long>("clovis.stream.batches.processed", description: "Micro-batches processed");
        _eventsProcessed = _meter.CreateCounter<long>("clovis.stream.events.processed", description: "Events processed in micro-batches");
        _batchLatency = _meter.CreateHistogram<double>("clovis.stream.batch.latency.ms", description: "Micro-batch processing latency");
        _batchSize = _meter.CreateHistogram<int>("clovis.stream.batch.size", description: "Micro-batch size");

        StartWorkers();
    }

    /// <summary>
    /// Tries to add an event to the micro-batch pipeline.
    /// </summary>
    public ValueTask<bool> TryWriteAsync(T item, CancellationToken cancellationToken = default)
    {
        return _channel.Writer.TryWrite(item) 
            ? ValueTask.FromResult(true) 
            : _channel.Writer.WriteAsync(item, cancellationToken).AsTask().ContinueWith(_ => true, cancellationToken);
    }

    /// <summary>
    /// Adds an event to the micro-batch pipeline (waits if full).
    /// </summary>
    public async ValueTask WriteAsync(T item, CancellationToken cancellationToken = default)
    {
        await _channel.Writer.WriteAsync(item, cancellationToken);
    }

    private void StartWorkers()
    {
        for (int i = 0; i < _options.MaxConcurrentBatches; i++)
        {
            _workerTasks.Add(Task.Run(ProcessBatchesAsync, _cts.Token));
        }
    }

    private async Task ProcessBatchesAsync()
    {
        var batch = new List<T>(_options.BatchSize);
        var timeoutCts = new CancellationTokenSource();

        while (!_cts.Token.IsCancellationRequested)
        {
            batch.Clear();
            timeoutCts.CancelAfter(_options.BatchTimeout);

            try
            {
                // Wait for first item
                var firstItem = await _channel.Reader.ReadAsync(_cts.Token);
                batch.Add(firstItem);

                // Try to fill batch up to size or timeout
                while (batch.Count < _options.BatchSize)
                {
                    if (_channel.Reader.TryRead(out var item))
                    {
                        batch.Add(item);
                    }
                    else
                    {
                        // Wait for more items with timeout
                        var readTask = _channel.Reader.ReadAsync(timeoutCts.Token);
                        var completedTask = await Task.WhenAny(readTask, Task.Delay(_options.BatchTimeout, _cts.Token));
                        
                        if (completedTask == readTask && readTask.IsCompletedSuccessfully)
                        {
                            batch.Add(readTask.Result);
                        }
                        else
                        {
                            break; // Timeout or cancellation
                        }
                    }
                }

                if (batch.Count > 0)
                {
                    await ProcessBatchAsync(batch);
                }
            }
            catch (OperationCanceledException) when (_cts.Token.IsCancellationRequested)
            {
                break;
            }
            catch (OperationCanceledException)
            {
                // Batch timeout - process what we have
                if (batch.Count > 0)
                {
                    await ProcessBatchAsync(batch);
                }
            }
            catch (Exception ex)
            {
                // Log error but continue processing
                Debug.WriteLine($"Micro-batch error: {ex.Message}");
            }
            finally
            {
                timeoutCts.Dispose();
                timeoutCts = new CancellationTokenSource();
            }
        }
    }

    private async Task ProcessBatchAsync(List<T> batch)
    {
        var stopwatch = Stopwatch.StartNew();
        var batchCopy = batch.ToList(); // Copy for processing

        try
        {
            await _batchHandler(batchCopy, _cts.Token);
            
            stopwatch.Stop();
            _batchesProcessed.Add(1);
            _eventsProcessed.Add(batchCopy.Count);
            _batchLatency.Record(stopwatch.Elapsed.TotalMilliseconds);
            _batchSize.Record(batchCopy.Count);
        }
        catch (Exception ex)
        {
            stopwatch.Stop();
            // Batch failed - could implement retry logic here
            throw;
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (_disposed) return;
        _disposed = true;

        _channel.Writer.Complete();
        _cts.Cancel();

        await Task.WhenAll(_workerTasks);
        
        _meter.Dispose();
        _cts.Dispose();
    }
}