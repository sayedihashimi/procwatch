using System.Diagnostics;
using System.Management;
using System.Runtime.Versioning;

namespace ProcWatch.MonitorService.Services;

[SupportedOSPlatform("windows")]
public class ProcessTreeTracker : IDisposable
{
    private readonly ILogger<ProcessTreeTracker> _logger;
    private readonly HashSet<int> _trackedPids = new();
    private readonly object _lock = new();
    private bool _includeChildren;

    public ProcessTreeTracker(ILogger<ProcessTreeTracker> logger)
    {
        _logger = logger;
    }

    public event EventHandler<ProcessEventArgs>? ProcessStarted;
    public event EventHandler<ProcessEventArgs>? ProcessExited;

    public IReadOnlySet<int> TrackedPids
    {
        get
        {
            lock (_lock)
            {
                return new HashSet<int>(_trackedPids);
            }
        }
    }

    public void StartTracking(int rootPid, bool includeChildren)
    {
        _includeChildren = includeChildren;
        
        lock (_lock)
        {
            _trackedPids.Clear();
            AddProcess(rootPid, null);

            if (_includeChildren)
            {
                DiscoverAndAddChildren(rootPid);
            }
        }

        _logger.LogInformation("Started tracking PID {Pid} (children: {IncludeChildren}), tracking {Count} processes",
            rootPid, includeChildren, _trackedPids.Count);
    }

    public void RefreshProcessTree()
    {
        if (!_includeChildren)
            return;

        lock (_lock)
        {
            var currentPids = new HashSet<int>(_trackedPids);
            
            // Discover children of all tracked PIDs
            foreach (var pid in currentPids)
            {
                try
                {
                    DiscoverAndAddChildren(pid);
                }
                catch (Exception ex)
                {
                    _logger.LogDebug(ex, "Failed to discover children for PID {Pid}", pid);
                }
            }

            // Check for exited processes
            var exitedPids = new List<int>();
            foreach (var pid in _trackedPids)
            {
                if (!IsProcessRunning(pid))
                {
                    exitedPids.Add(pid);
                }
            }

            foreach (var pid in exitedPids)
            {
                _trackedPids.Remove(pid);
                ProcessExited?.Invoke(this, new ProcessEventArgs(pid, null, null));
                _logger.LogDebug("Process {Pid} exited", pid);
            }
        }
    }

    private void AddProcess(int pid, int? parentPid)
    {
        if (_trackedPids.Add(pid))
        {
            string? processName = null;
            try
            {
                using var process = Process.GetProcessById(pid);
                processName = process.ProcessName;
            }
            catch { }

            ProcessStarted?.Invoke(this, new ProcessEventArgs(pid, parentPid, processName));
            _logger.LogDebug("Added process {Pid} ({Name}) to tracking", pid, processName ?? "unknown");
        }
    }

    private void DiscoverAndAddChildren(int parentPid)
    {
        try
        {
            // Use WMI to find child processes
            using var searcher = new ManagementObjectSearcher(
                $"SELECT ProcessId, Name FROM Win32_Process WHERE ParentProcessId = {parentPid}");
            using var results = searcher.Get();

            foreach (ManagementObject mo in results)
            {
                try
                {
                    var childPid = Convert.ToInt32(mo["ProcessId"]);
                    AddProcess(childPid, parentPid);
                }
                catch (Exception ex)
                {
                    _logger.LogDebug(ex, "Failed to add child process");
                }
            }
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "Failed to discover children for PID {Pid}", parentPid);
        }
    }

    private bool IsProcessRunning(int pid)
    {
        try
        {
            using var process = Process.GetProcessById(pid);
            return !process.HasExited;
        }
        catch
        {
            return false;
        }
    }

    public bool IsTracking(int pid)
    {
        lock (_lock)
        {
            return _trackedPids.Contains(pid);
        }
    }

    public void Dispose()
    {
        lock (_lock)
        {
            _trackedPids.Clear();
        }
    }
}

public class ProcessEventArgs : EventArgs
{
    public int Pid { get; }
    public int? ParentPid { get; }
    public string? ProcessName { get; }

    public ProcessEventArgs(int pid, int? parentPid, string? processName)
    {
        Pid = pid;
        ParentPid = parentPid;
        ProcessName = processName;
    }
}
