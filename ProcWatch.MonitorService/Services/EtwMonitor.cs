using Microsoft.Diagnostics.Tracing;
using Microsoft.Diagnostics.Tracing.Parsers;
using Microsoft.Diagnostics.Tracing.Session;
using System.Runtime.Versioning;

namespace ProcWatch.MonitorService.Services;

[SupportedOSPlatform("windows")]
public class EtwMonitor : IDisposable
{
    private readonly ILogger<EtwMonitor> _logger;
    private readonly ProcessTreeTracker _processTracker;
    private readonly EventIngestor _eventIngestor;
    private TraceEventSession? _session;
    private Guid _sessionId;
    private bool _isElevated;
    private bool _isRunning;
    private Task? _processingTask;
    private readonly CancellationTokenSource _cts = new();

    public EtwMonitor(
        ILogger<EtwMonitor> logger,
        ProcessTreeTracker processTracker,
        EventIngestor eventIngestor)
    {
        _logger = logger;
        _processTracker = processTracker;
        _eventIngestor = eventIngestor;
    }

    public bool IsElevated => _isElevated;

    public void Start(Guid sessionId)
    {
        _sessionId = sessionId;
        _isElevated = CheckElevation();

        if (!_isElevated)
        {
            _logger.LogWarning("Not running with elevated privileges. ETW monitoring will be limited.");
            _eventIngestor.EnqueueEvent(_sessionId, 0, "system", "System", "Warning", 
                source: "System",
                payload: new { Message = "Not elevated. ETW monitoring disabled. Running in stats+snapshot mode." });
            return;
        }

        try
        {
            var sessionName = $"ProcWatch-{Guid.NewGuid():N}";
            _session = new TraceEventSession(sessionName);
            
            _logger.LogInformation("Starting ETW session: {SessionName}", sessionName);

            // Enable File I/O provider
            _session.EnableKernelProvider(
                KernelTraceEventParser.Keywords.FileIOInit | 
                KernelTraceEventParser.Keywords.FileIO |
                KernelTraceEventParser.Keywords.DiskFileIO);

            // Enable Image Load provider
            _session.EnableKernelProvider(KernelTraceEventParser.Keywords.ImageLoad);

            // Enable Registry provider
            _session.EnableKernelProvider(KernelTraceEventParser.Keywords.Registry);

            // Enable Process/Thread for better tracking
            _session.EnableKernelProvider(
                KernelTraceEventParser.Keywords.Process | 
                KernelTraceEventParser.Keywords.Thread);

            SetupEventCallbacks();
            
            _isRunning = true;
            _processingTask = Task.Run(() => ProcessEvents(_cts.Token));
            
            _logger.LogInformation("ETW monitoring started");
        }
        catch (UnauthorizedAccessException ex)
        {
            _logger.LogError(ex, "Failed to start ETW session - insufficient privileges");
            _isElevated = false;
            _eventIngestor.EnqueueEvent(_sessionId, 0, "system", "System", "Error",
                source: "System",
                payload: new { Message = "Failed to start ETW: insufficient privileges" });
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to start ETW monitoring");
            _eventIngestor.EnqueueEvent(_sessionId, 0, "system", "System", "Error",
                source: "System",
                payload: new { Message = $"Failed to start ETW: {ex.Message}" });
        }
    }

    private void SetupEventCallbacks()
    {
        if (_session?.Source == null) return;

        var kernel = new KernelTraceEventParser(_session.Source);

        // File I/O events
        kernel.FileIORead += data =>
        {
            if (ShouldCapture(data.ProcessID))
            {
                _eventIngestor.EnqueueEvent(_sessionId, data.ProcessID, data.ProcessName,
                    "File", "Read", path: data.FileName, source: "ETW");
            }
        };

        kernel.FileIOWrite += data =>
        {
            if (ShouldCapture(data.ProcessID))
            {
                _eventIngestor.EnqueueEvent(_sessionId, data.ProcessID, data.ProcessName,
                    "File", "Write", path: data.FileName, source: "ETW");
            }
        };

        kernel.FileIOCreate += data =>
        {
            if (ShouldCapture(data.ProcessID))
            {
                _eventIngestor.EnqueueEvent(_sessionId, data.ProcessID, data.ProcessName,
                    "File", "Create", path: data.FileName, source: "ETW");
            }
        };

        kernel.FileIODelete += data =>
        {
            if (ShouldCapture(data.ProcessID))
            {
                _eventIngestor.EnqueueEvent(_sessionId, data.ProcessID, data.ProcessName,
                    "File", "Delete", path: data.FileName, source: "ETW");
            }
        };

        // Image Load events (DLL/EXE loads)
        kernel.ImageLoad += data =>
        {
            if (ShouldCapture(data.ProcessID))
            {
                _eventIngestor.EnqueueEvent(_sessionId, data.ProcessID, data.ProcessName,
                    "Image", "Load", path: data.FileName, source: "ETW");
            }
        };

        // Registry events
        kernel.RegistryOpen += data =>
        {
            if (ShouldCapture(data.ProcessID))
            {
                _eventIngestor.EnqueueEvent(_sessionId, data.ProcessID, data.ProcessName,
                    "Registry", "Open", path: data.KeyName, source: "ETW");
            }
        };

        kernel.RegistryCreate += data =>
        {
            if (ShouldCapture(data.ProcessID))
            {
                _eventIngestor.EnqueueEvent(_sessionId, data.ProcessID, data.ProcessName,
                    "Registry", "Create", path: data.KeyName, source: "ETW");
            }
        };

        kernel.RegistrySetValue += data =>
        {
            if (ShouldCapture(data.ProcessID))
            {
                _eventIngestor.EnqueueEvent(_sessionId, data.ProcessID, data.ProcessName,
                    "Registry", "SetValue", path: data.KeyName, source: "ETW");
            }
        };

        kernel.RegistryQueryValue += data =>
        {
            if (ShouldCapture(data.ProcessID))
            {
                _eventIngestor.EnqueueEvent(_sessionId, data.ProcessID, data.ProcessName,
                    "Registry", "QueryValue", path: data.KeyName, source: "ETW");
            }
        };

        kernel.RegistryDeleteValue += data =>
        {
            if (ShouldCapture(data.ProcessID))
            {
                _eventIngestor.EnqueueEvent(_sessionId, data.ProcessID, data.ProcessName,
                    "Registry", "DeleteValue", path: data.KeyName, source: "ETW");
            }
        };
    }

    private void ProcessEvents(CancellationToken cancellationToken)
    {
        try
        {
            _session?.Source?.Process();
        }
        catch (Exception ex)
        {
            if (!cancellationToken.IsCancellationRequested)
            {
                _logger.LogError(ex, "Error processing ETW events");
            }
        }
    }

    private bool ShouldCapture(int pid)
    {
        return _processTracker.IsTracking(pid);
    }

    private bool CheckElevation()
    {
        try
        {
            using var identity = System.Security.Principal.WindowsIdentity.GetCurrent();
            var principal = new System.Security.Principal.WindowsPrincipal(identity);
            return principal.IsInRole(System.Security.Principal.WindowsBuiltInRole.Administrator);
        }
        catch
        {
            return false;
        }
    }

    public async Task StopAsync()
    {
        if (!_isRunning) return;

        _isRunning = false;
        _cts.Cancel();

        if (_session != null)
        {
            try
            {
                _session.Stop();
                _logger.LogInformation("ETW session stopped");
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Error stopping ETW session");
            }
        }

        if (_processingTask != null)
        {
            await _processingTask;
        }
    }

    public void Dispose()
    {
        StopAsync().Wait(TimeSpan.FromSeconds(5));
        _session?.Dispose();
        _cts.Dispose();
    }
}
