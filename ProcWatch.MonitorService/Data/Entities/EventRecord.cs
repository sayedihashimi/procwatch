namespace ProcWatch.MonitorService.Data.Entities;

public class EventRecord
{
    public long Id { get; set; }
    public Guid SessionId { get; set; }
    public int Pid { get; set; }
    public string? ProcessName { get; set; }
    public DateTime Timestamp { get; set; }
    public string Type { get; set; } = string.Empty; // File, Registry, Network, Image, System
    public string Op { get; set; } = string.Empty; // Read, Write, Load, etc.
    public string? Path { get; set; } // File path, registry key, or DLL path
    public string? Endpoints { get; set; } // Network endpoints (local:remote)
    public string? Source { get; set; } // ETW, Snapshot, System
    public string? JsonPayload { get; set; } // Additional data as JSON

    // Navigation property
    public MonitoredSession? Session { get; set; }
}
