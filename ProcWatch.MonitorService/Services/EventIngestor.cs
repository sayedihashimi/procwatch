using System.Text.Json;
using System.Threading.Channels;
using Microsoft.EntityFrameworkCore;
using ProcWatch.MonitorService.Data;
using ProcWatch.MonitorService.Data.Entities;

namespace ProcWatch.MonitorService.Services;

public class EventIngestor : IDisposable
{
    private readonly IServiceProvider _serviceProvider;
    private readonly ILogger<EventIngestor> _logger;
    private readonly Channel<EventRecord> _channel;
    private readonly CancellationTokenSource _cts = new();
    private Task? _writerTask;
    private const int BatchSize = 100;
    private const int BatchDelayMs = 1000;

    public EventIngestor(IServiceProvider serviceProvider, ILogger<EventIngestor> logger, int channelCapacity = 10000)
    {
        _serviceProvider = serviceProvider;
        _logger = logger;
        _channel = Channel.CreateBounded<EventRecord>(new BoundedChannelOptions(channelCapacity)
        {
            FullMode = BoundedChannelFullMode.DropOldest
        });
    }

    public void Start()
    {
        _writerTask = Task.Run(async () => await WriteBatchesAsync(_cts.Token));
        _logger.LogInformation("EventIngestor started");
    }

    public async Task StopAsync()
    {
        _channel.Writer.Complete();
        _cts.Cancel();
        
        if (_writerTask != null)
        {
            await _writerTask;
        }
        
        _logger.LogInformation("EventIngestor stopped");
    }

    public bool TryEnqueue(EventRecord eventRecord)
    {
        return _channel.Writer.TryWrite(eventRecord);
    }

    public void EnqueueEvent(Guid sessionId, int pid, string? processName, string type, string op, 
        string? path = null, string? endpoints = null, string? source = "ETW", object? payload = null)
    {
        var eventRecord = new EventRecord
        {
            SessionId = sessionId,
            Pid = pid,
            ProcessName = processName,
            Timestamp = DateTime.UtcNow,
            Type = type,
            Op = op,
            Path = path,
            Endpoints = endpoints,
            Source = source,
            JsonPayload = payload != null ? JsonSerializer.Serialize(payload) : null
        };

        TryEnqueue(eventRecord);
    }

    public async Task EnqueueStatsAsync(Guid sessionId, ProcessStats stats)
    {
        using var scope = _serviceProvider.CreateScope();
        var dbContext = scope.ServiceProvider.GetRequiredService<ProcWatchDbContext>();

        var statsSample = new StatsSample
        {
            SessionId = sessionId,
            Pid = stats.Pid,
            Timestamp = stats.Timestamp,
            CpuPercent = stats.CpuPercent,
            WorkingSetBytes = stats.WorkingSetBytes,
            PrivateBytes = stats.PrivateBytes,
            HandleCount = stats.HandleCount,
            ThreadCount = stats.ThreadCount
        };

        dbContext.StatsSamples.Add(statsSample);
        await dbContext.SaveChangesAsync();
    }

    private async Task WriteBatchesAsync(CancellationToken cancellationToken)
    {
        var batch = new List<EventRecord>(BatchSize);
        var timer = new PeriodicTimer(TimeSpan.FromMilliseconds(BatchDelayMs));

        try
        {
            while (!cancellationToken.IsCancellationRequested)
            {
                try
                {
                    // Try to read with timeout
                    var readTask = _channel.Reader.ReadAsync(cancellationToken);
                    var timerTask = timer.WaitForNextTickAsync(cancellationToken);
                    
                    await Task.WhenAny(readTask.AsTask(), timerTask.AsTask());

                    // Collect items for batch
                    while (batch.Count < BatchSize && _channel.Reader.TryRead(out var item))
                    {
                        batch.Add(item);
                    }

                    // Write batch if we have items
                    if (batch.Count > 0)
                    {
                        await WriteBatchAsync(batch, cancellationToken);
                        batch.Clear();
                    }
                }
                catch (OperationCanceledException)
                {
                    break;
                }
                catch (Exception ex)
                {
                    _logger.LogError(ex, "Error in batch writer loop");
                    await Task.Delay(1000, cancellationToken);
                }
            }

            // Final flush
            while (_channel.Reader.TryRead(out var item))
            {
                batch.Add(item);
                if (batch.Count >= BatchSize)
                {
                    await WriteBatchAsync(batch, CancellationToken.None);
                    batch.Clear();
                }
            }

            if (batch.Count > 0)
            {
                await WriteBatchAsync(batch, CancellationToken.None);
            }
        }
        finally
        {
            timer.Dispose();
        }
    }

    private async Task WriteBatchAsync(List<EventRecord> batch, CancellationToken cancellationToken)
    {
        if (batch.Count == 0) return;

        try
        {
            using var scope = _serviceProvider.CreateScope();
            var dbContext = scope.ServiceProvider.GetRequiredService<ProcWatchDbContext>();

            // Temporarily disable change tracking for performance
            var previousAutoDetect = dbContext.ChangeTracker.AutoDetectChangesEnabled;
            dbContext.ChangeTracker.AutoDetectChangesEnabled = false;

            try
            {
                await dbContext.EventRecords.AddRangeAsync(batch, cancellationToken);
                await dbContext.SaveChangesAsync(cancellationToken);
                _logger.LogDebug("Wrote batch of {Count} events", batch.Count);
            }
            finally
            {
                dbContext.ChangeTracker.AutoDetectChangesEnabled = previousAutoDetect;
            }
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to write batch of {Count} events", batch.Count);
        }
    }

    public void Dispose()
    {
        _cts.Cancel();
        _cts.Dispose();
        _writerTask?.Wait(TimeSpan.FromSeconds(5));
    }
}
