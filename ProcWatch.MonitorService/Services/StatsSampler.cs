using System.Diagnostics;

namespace ProcWatch.MonitorService.Services;

public class StatsSampler
{
    private readonly ILogger<StatsSampler> _logger;
    private readonly Dictionary<int, ProcessStats> _previousStats = new();
    private readonly Dictionary<int, DateTime> _lastSampleTime = new();

    public StatsSampler(ILogger<StatsSampler> logger)
    {
        _logger = logger;
    }

    public ProcessStats? SampleProcess(int pid)
    {
        try
        {
            using var process = Process.GetProcessById(pid);
            var now = DateTime.UtcNow;
            
            var currentStats = new ProcessStats
            {
                Pid = pid,
                Timestamp = now,
                WorkingSetBytes = process.WorkingSet64,
                PrivateBytes = process.PrivateMemorySize64,
                HandleCount = process.HandleCount,
                ThreadCount = process.Threads.Count,
                CpuPercent = 0.0
            };

            // Calculate CPU percentage if we have previous stats
            if (_previousStats.TryGetValue(pid, out var prevStats) && 
                _lastSampleTime.TryGetValue(pid, out var prevTime))
            {
                var timeDiff = (now - prevTime).TotalMilliseconds;
                if (timeDiff > 0)
                {
                    var cpuTime = (process.TotalProcessorTime - prevStats.TotalProcessorTime).TotalMilliseconds;
                    currentStats.CpuPercent = (cpuTime / timeDiff) * 100.0 / Environment.ProcessorCount;
                }
            }

            currentStats.TotalProcessorTime = process.TotalProcessorTime;
            _previousStats[pid] = currentStats;
            _lastSampleTime[pid] = now;

            return currentStats;
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "Failed to sample process {Pid}", pid);
            _previousStats.Remove(pid);
            _lastSampleTime.Remove(pid);
            return null;
        }
    }

    public List<ProcessStats> SampleProcesses(IEnumerable<int> pids)
    {
        var results = new List<ProcessStats>();
        foreach (var pid in pids)
        {
            var stats = SampleProcess(pid);
            if (stats != null)
            {
                results.Add(stats);
            }
        }
        return results;
    }

    public void ClearCache()
    {
        _previousStats.Clear();
        _lastSampleTime.Clear();
    }
}

public class ProcessStats
{
    public int Pid { get; set; }
    public DateTime Timestamp { get; set; }
    public double CpuPercent { get; set; }
    public long WorkingSetBytes { get; set; }
    public long PrivateBytes { get; set; }
    public int HandleCount { get; set; }
    public int ThreadCount { get; set; }
    
    // Internal for CPU calculation
    internal TimeSpan TotalProcessorTime { get; set; }
}
