# ProcWatch

A comprehensive Windows process monitoring tool built with .NET 10 and Aspire 13.

## Features

- **Process Tree Monitoring**: Tracks target process and all child processes automatically
- **Real-time Event Capture**: Monitors file I/O, registry access, network connections, and DLL loads via ETW (Event Tracing for Windows)
- **Performance Metrics**: Captures CPU usage, memory consumption, handle count, and thread count at configurable intervals
- **SQLite Persistence**: All events and metrics are stored in a SQLite database for later analysis
- **Live Dashboard**: Real-time Spectre.Console UI showing current stats and recent events
- **Graceful Shutdown**: Ctrl+C handling with summary statistics

## Architecture

The solution consists of 4 projects:

- **ProcWatch.Cli**: Command-line interface with Spectre.Console dashboard
- **ProcWatch.MonitorService**: Core monitoring service with ETW integration
- **ProcWatch.ServiceDefaults**: Aspire service defaults
- **ProcWatch.AppHost**: Aspire orchestration (optional)

### Key Technologies

- **.NET 10.0**: Latest .NET runtime
- **Aspire 13.0.0**: Distributed application orchestration
- **TraceEvent 3.1.28**: ETW event capture
- **Entity Framework Core 10.0.1**: Data persistence with SQLite
- **Spectre.Console 0.54.0**: Rich terminal UI
- **System.Management**: Process tree discovery via WMI

### Monitoring Architecture

1. **ProcessTreeTracker**: Uses WMI to discover target process and all children
2. **StatsSampler**: Periodically samples CPU, memory, handles, and threads
3. **EtwMonitor**: Captures kernel events (file, registry, image, process) via TraceEvent
4. **EventIngestor**: Channel-based batched writes to SQLite for performance
5. **Worker**: Orchestrates all services and handles process lifecycle

## Requirements

- **Windows 10/11**: Minimum version 1809 (10.0.17763.0)
- **.NET 10.0 SDK**: Required to build and run
- **Administrator Privileges**: Required for ETW kernel event capture (optional - will degrade gracefully to stats-only mode)

## Building

```powershell
dotnet build
```

## Usage

### Monitor by PID

```powershell
.\ProcWatch.Cli\bin\Debug\net10.0\ProcWatch.Cli.exe monitor --pid 1234
```

### Monitor by Process Name

```powershell
.\ProcWatch.Cli\bin\Debug\net10.0\ProcWatch.Cli.exe monitor --process notepad
```

### Additional Options

```powershell
# Custom database path
.\ProcWatch.Cli.exe monitor --pid 1234 --db c:\logs\myapp.sqlite

# Adjust sampling interval
.\ProcWatch.Cli.exe monitor --pid 1234 --interval-ms 500

# Limit maximum events captured
.\ProcWatch.Cli.exe monitor --pid 1234 --max-events 10000

# Disable live console UI (logging only)
.\ProcWatch.Cli.exe monitor --pid 1234 --no-console

# Don't monitor child processes
.\ProcWatch.Cli.exe monitor --pid 1234 --no-children
```

## Dashboard

The live dashboard displays:

- **Header**: Runtime duration
- **Statistics Panel**: Total events, total samples, latest CPU/memory/handles/threads
- **Events Panel**: Recent 10 events with timestamps and types
- **Footer**: Instructions to stop monitoring

## Data Model

### MonitoredSession
Tracks overall monitoring session with start/end times and target PID.

### ProcessInstance
Individual process lifecycle (PID, name, start/end times).

### EventRecord
Captured events:
- **Type**: File, Registry, Network, Image, System
- **Op**: Read, Write, Load, Connect, etc.
- **Path**: File path, registry key, or DLL path
- **Endpoints**: Network connections (local:remote)
- **JsonPayload**: Additional data as JSON

### StatsSample
Performance metrics:
- CPU percentage (calculated from kernel/user time deltas)
- Working set (memory)
- Handle count
- Thread count

## Graceful Shutdown

Press Ctrl+C to stop monitoring. The tool will:

1. Stop ETW session
2. Flush pending events from ingestion queue
3. Display summary:
   - Total runtime
   - Events captured
   - Samples collected
   - Database path

## Elevation

If not running as administrator:
- ETW kernel events will not be captured (file/registry/DLL/network)
- Stats sampling will continue (CPU/memory/handles/threads)
- A warning will be displayed at startup

## Database Schema

The SQLite database includes:
- **MonitoredSessions**: Session tracking
- **ProcessInstances**: Process lifecycle
- **EventRecords**: All captured events with indexes on SessionId+Timestamp, SessionId+Type, and Path
- **StatsSamples**: Performance metrics with index on SessionId+Timestamp

## Example Session

```powershell
PS> .\ProcWatch.Cli.exe monitor --pid 12345
ProcWatch Starting...
  Target PID: 12345
  Database: C:\procwatch\procwatch-12345-20241212-124500.sqlite
  Include Children: True
  Interval: 1000ms

┌─────────────────────────────────────────────────────────┐
│    ProcWatch Monitor | Running for: 00:01:23           │
└─────────────────────────────────────────────────────────┘

╭─ Statistics ─────────╮  ╭─ Recent Events ──────────────────────────────────────╮
│ Total Events    1,234 │  │ Time         Type      Details                       │
│ Total Samples      83 │  │ 12:45:23.456 File      C:\app\data.txt               │
│                       │  │ 12:45:23.234 Registry  HKLM\Software\MyApp           │
│ Latest Stats          │  │ 12:45:22.987 Image     C:\app\mylib.dll              │
│   PID          12345  │  │ 12:45:22.765 Network   10.0.0.5:443 -> 172.16...    │
│   CPU %          12.5 │  │ ...                                                  │
│   Memory        245MB │  │                                                      │
│   Handles       1,024 │  │                                                      │
│   Threads          12 │  │                                                      │
╰──────────────────────╯  ╰──────────────────────────────────────────────────────╯

Press Ctrl+C to stop monitoring and view summary
```

## Limitations

- **Windows-only**: Uses Windows-specific APIs (ETW, WMI, Process)
- **Elevation for ETW**: Kernel event capture requires administrator privileges
- **Process exit**: Monitoring stops if target process exits
- **ETW overhead**: High-frequency events may impact performance

## License

See LICENSE file for details.
