using Microsoft.Extensions.Options;
using ProcWatch.MonitorService.Configuration;
using ProcWatch.MonitorService.Data;
using ProcWatch.MonitorService.Data.Entities;
using ProcWatch.MonitorService.Services;
using System.Runtime.Versioning;

namespace ProcWatch.MonitorService;

[SupportedOSPlatform("windows")]
public class Worker : BackgroundService
{
    private readonly ILogger<Worker> _logger;
    private readonly IOptions<MonitoringOptions> _options;
    private readonly ProcWatchDbContext _dbContext;
    private readonly ProcessTreeTracker _processTracker;
    private readonly StatsSampler _statsSampler;
    private readonly EventIngestor _eventIngestor;
    private readonly EtwMonitor _etwMonitor;
    private Guid _sessionId;
    private MonitoredSession? _session;

    public Worker(
        ILogger<Worker> logger,
        IOptions<MonitoringOptions> options,
        ProcWatchDbContext dbContext,
        ProcessTreeTracker processTracker,
        StatsSampler statsSampler,
        EventIngestor eventIngestor,
        EtwMonitor etwMonitor)
    {
        _logger = logger;
        _options = options;
        _dbContext = dbContext;
        _processTracker = processTracker;
        _statsSampler = statsSampler;
        _eventIngestor = eventIngestor;
        _etwMonitor = etwMonitor;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var opts = _options.Value;
        
        // Validate options
        if (opts.TargetPid <= 0 && string.IsNullOrEmpty(opts.ProcessName))
        {
            _logger.LogError("Either TargetPid or ProcessName must be specified");
            return;
        }

        // Resolve process if needed
        int targetPid = opts.TargetPid;
        if (targetPid <= 0 && !string.IsNullOrEmpty(opts.ProcessName))
        {
            targetPid = FindProcessByName(opts.ProcessName);
            if (targetPid <= 0)
            {
                _logger.LogError("Process not found: {ProcessName}", opts.ProcessName);
                return;
            }
        }

        // Initialize session
        _sessionId = Guid.NewGuid();
        _session = new MonitoredSession
        {
            SessionId = _sessionId,
            StartTime = DateTime.UtcNow,
            TargetPid = targetPid,
            TargetProcessName = opts.ProcessName,
            IncludeChildren = opts.IncludeChildren,
            ArgsJson = System.Text.Json.JsonSerializer.Serialize(opts)
        };

        _dbContext.MonitoredSessions.Add(_session);
        await _dbContext.SaveChangesAsync(stoppingToken);

        _logger.LogInformation("Starting monitoring session {SessionId} for PID {Pid}", _sessionId, targetPid);

        // Setup process tracking events
        _processTracker.ProcessStarted += OnProcessStarted;
        _processTracker.ProcessExited += OnProcessExited;

        // Start components
        _eventIngestor.Start();
        _processTracker.StartTracking(targetPid, opts.IncludeChildren);
        _etwMonitor.Start(_sessionId);

        // Main monitoring loop
        var interval = TimeSpan.FromMilliseconds(opts.IntervalMs);
        var timer = new PeriodicTimer(interval);

        try
        {
            while (!stoppingToken.IsCancellationRequested && await timer.WaitForNextTickAsync(stoppingToken))
            {
                try
                {
                    // Refresh process tree
                    _processTracker.RefreshProcessTree();

                    // Sample stats for all tracked processes
                    var pids = _processTracker.TrackedPids;
                    var statsList = _statsSampler.SampleProcesses(pids);

                    // Persist stats
                    foreach (var stats in statsList)
                    {
                        await _eventIngestor.EnqueueStatsAsync(_sessionId, stats);
                    }

                    // Check if all processes exited
                    if (pids.Count == 0)
                    {
                        _logger.LogInformation("All monitored processes have exited");
                        break;
                    }
                }
                catch (Exception ex)
                {
                    _logger.LogError(ex, "Error in monitoring loop");
                }
            }
        }
        finally
        {
            timer.Dispose();
            await ShutdownAsync();
        }
    }

    private void OnProcessStarted(object? sender, ProcessEventArgs e)
    {
        _logger.LogInformation("Process started: PID {Pid} ({Name})", e.Pid, e.ProcessName ?? "unknown");
        
        var processInstance = new ProcessInstance
        {
            SessionId = _sessionId,
            Pid = e.Pid,
            ParentPid = e.ParentPid,
            ProcessName = e.ProcessName,
            StartTime = DateTime.UtcNow
        };

        _dbContext.ProcessInstances.Add(processInstance);
        _dbContext.SaveChanges();
    }

    private void OnProcessExited(object? sender, ProcessEventArgs e)
    {
        _logger.LogInformation("Process exited: PID {Pid}", e.Pid);
        
        var instance = _dbContext.ProcessInstances
            .FirstOrDefault(p => p.SessionId == _sessionId && p.Pid == e.Pid && p.EndTime == null);
        
        if (instance != null)
        {
            instance.EndTime = DateTime.UtcNow;
            _dbContext.SaveChanges();
        }
    }

    private int FindProcessByName(string processName)
    {
        try
        {
            var processes = System.Diagnostics.Process.GetProcessesByName(processName);
            if (processes.Length == 0)
                return -1;

            // Pick the newest (most recently started) process
            var newest = processes.OrderByDescending(p => p.StartTime).First();
            var pid = newest.Id;
            
            foreach (var p in processes)
                p.Dispose();
            
            return pid;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error finding process {ProcessName}", processName);
            return -1;
        }
    }

    private async Task ShutdownAsync()
    {
        _logger.LogInformation("Shutting down monitoring session {SessionId}", _sessionId);

        await _etwMonitor.StopAsync();
        await _eventIngestor.StopAsync();

        if (_session != null)
        {
            _session.EndTime = DateTime.UtcNow;
            await _dbContext.SaveChangesAsync();
        }

        _logger.LogInformation("Monitoring session completed");
    }
}
