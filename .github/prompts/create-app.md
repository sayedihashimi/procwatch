# ProcWatch (Windows-only) — Copilot Prompt (Aspire 13 + .NET 10)

You are an expert Windows/.NET engineer. Build a **Windows-only** monitoring tool named **ProcWatch** using **.NET 10** and **Aspire 13**. Use the Aspire 13 sample solution structure/patterns from:
- Repo reference: https://github.com/sayedihashimi/todojsaspire
- Aspire docs: https://aspire.dev/

This tool monitors a target process (and **child processes by default**) and captures:
- **File** reads/writes
- **Network** activity
- **CPU/memory/handles/threads** stats
- **Registry** read/write
- **DLL/module loads**

The tool should:
- Start monitoring and keep running in the foreground
- Update a live console dashboard (no scrolling spam; redraw-in-place)
- Stop on **Ctrl+C** gracefully
- Persist everything to **SQLite** using **EF Core**, including **EF migrations** and a **MigrationService** patterned after the referenced solution

---

## REQUIRED WORKFLOW (Memory → Plan → Implement → Verify → Iterate)

### 0) Memory (required, first)
Before planning or coding:

1. **Read all files under** `.\github\memories\**\*.md` (or `*.txt`) **if they exist**.
2. Extract any relevant lessons (build commands, Aspire patterns, EF migration gotchas, TraceEvent quirks, required privileges, etc.)
3. Use those lessons to improve the plan and implementation.

### 0b) Memory writing (required, continuous)
During execution, whenever you learn anything **novel** (new constraint, tricky behavior, bug fix, working snippet, command that solved an issue, etc.), you MUST record it in a new file under:

`.\github\memories\`

Rules:
- **Each prompt invocation (“session”) gets its own file.**
- File name format (pick one and follow consistently):
  - `.\github\memories\procwatch-session-YYYYMMDD-HHMMSS.md`
- Append as you go; do not wait until the end.
- Keep entries concise and actionable.

The session memory file must include:
- Date/time + short summary of session goal
- What worked / what didn’t
- Commands used to verify (`dotnet build`, `dotnet test`, migrations commands, etc.)
- Key decisions (ETW provider choices, fallback behavior, batching strategy)
- Any fixes and their root cause

---

## REQUIRED WORKFLOW (Plan → Implement → Verify → Iterate)
You MUST follow this workflow:

1. **Create a step-by-step plan** to fulfill the request. The plan should be broken into small, deliverable steps (repo scaffolding, DB/migrations, ETW plumbing, stats sampler, console UI, CLI wiring, Aspire AppHost wiring, tests, docs).
2. **Iterate through the plan step-by-step**, implementing each step completely before moving to the next.
3. **For every verifiable step**, you MUST verify it:
   - After scaffolding: solution loads and projects reference correctly.
   - After EF/migrations: migrations exist, DB can be created/applied at startup, basic CRUD works.
   - After ETW wiring: monitor starts without crashes; events are captured or fallback is engaged.
   - After CLI wiring: argument parsing works; Ctrl+C stops gracefully.
   - After code generation: the solution **builds** and **runs** without errors.
   - After tests are added: **all tests pass**.
4. If verification fails, **fix and re-verify** before continuing.
5. Keep the plan updated as you learn, but do not skip verification.
6. As you execute steps, **write novel learnings to the session memory file** (see Memory writing section).

Output should include:
- The plan (with checkboxes)
- The implementation (files and code)
- Verification commands and expected results
- Any fixes applied due to verification failures
- Memory file updates as they occur (write them to disk, not just in chat)

No TODOs. Produce working code.

---

## Solution shape (Aspire 13)
Create an Aspire solution similar to the referenced repo layout:
- `ProcWatch.AppHost` (Aspire App Host)
- `ProcWatch.ServiceDefaults` (standard Aspire defaults)
- `ProcWatch.MonitorService` (worker/service that does ETW + stats sampling + persistence)
- `ProcWatch.Cli` (command-line entrypoint that users run; it wires args and connects/starts the monitor service via Aspire, and hosts the console dashboard)

Follow the conventions from the sample repo (naming, hosting, configuration, DI, logging, health checks). Keep it simple but production-grade.

---

## CLI requirements
Implement:

`procwatch monitor --pid <PID> --db <path> [--interval-ms <n>] [--max-events <n>] [--no-console]`

Also support:

`procwatch monitor --process <name> --db <path> ...`

Rules:
- If both `--pid` and `--process` supplied, prefer `--pid`.
- If multiple processes match `--process`, pick the **newest** instance (most recent start time).
- **Child processes are monitored by default**. Provide an opt-out switch:
  - `--no-children` to monitor only the target PID.
- Default `--interval-ms` = `1000`.
- If `--db` is omitted, default to: `procwatch-<pid>-<yyyyMMdd-HHmmss>.sqlite` in current directory.

Ctrl+C:
- Must stop ETW session cleanly, stop timers, flush EF/DB writes, and print a short summary (counts by event type + DB path).

---

## Data persistence (SQLite + EF Core + Migrations)
Use EF Core + SQLite.

### EF requirements
- Implement a DbContext (e.g. `ProcWatchDbContext`).
- Implement EF migrations and ensure they are applied at startup using a **MigrationService** patterned after the referenced repo (same concept and style).
- The DB should be append-only; do not rewrite/delete rows unless necessary.

### Schema guidance
Use tables like:
- `MonitoredSession` (SessionId GUID, StartTime, TargetPid, TargetProcessName, IncludeChildren, ArgsJson)
- `ProcessInstance` (Id, SessionId, Pid, ParentPid, ProcessName, StartTime, EndTime nullable)
- `EventRecord` (Id, SessionId, Pid, ProcessName, Timestamp, Type, Op, JsonPayload, ImportantFields columns as needed)
- `StatsSample` (Id, SessionId, Pid, Timestamp, CpuPct, WorkingSetBytes, PrivateBytes, HandleCount, ThreadCount)

Store type-specific payload in `JsonPayload` (System.Text.Json) but also include key queryable columns where useful (e.g., file path, remote endpoint).

Make inserts efficient:
- Use a bounded channel/queue for events and a single writer loop that batches inserts.
- Keep EF change-tracking overhead low (e.g., `AddRange` + `SaveChanges` in batches; consider `AutoDetectChangesEnabled = false` inside batch scope).

---

## Monitoring implementation (Windows-only)
### Primary mechanism: ETW (TraceEvent)
Use `Microsoft.Diagnostics.Tracing.TraceEvent` to subscribe to appropriate ETW/kernel providers to capture:
- File I/O (read/write/create/rename/delete when possible)
- Registry operations (open/query/set/delete)
- Image loads (DLL/EXE load events)
- Network activity (prefer ETW if viable)

### Network fallback
If ETW network capture is unreliable or requires extra privileges:
- Implement a fallback mode that periodically snapshots active connections for the monitored PIDs using .NET APIs (e.g. IP Helper / `System.Net.NetworkInformation`) and records diffs (new connections, closed connections).
- Clearly label fallback records as `Source = "Snapshot"`.

### Process + children tracking
- By default, monitor target PID **and all descendants**.
- Maintain a set of active PIDs:
  - Start with target PID
  - Discover children via WMI/CIM (`Win32_Process`) or Toolhelp snapshot APIs
  - Update periodically (e.g., every 1s) and/or on process start ETW events
- If the target process exits, keep monitoring children until all tracked processes exit (or stop immediately—choose the safer/more intuitive behavior and document it).

### Stats sampling
Every `interval-ms`:
- CPU % (per-process), working set, private bytes, handle count, thread count
- Include a “total/aggregate” view for all monitored PIDs combined (for dashboard)

---

## Console dashboard (live updating)
Use `Spectre.Console` for a dashboard that refreshes in place:
Display:
- Target PID/name + session uptime
- Whether children are included + count of currently tracked PIDs
- Aggregate CPU %, working set, private bytes
- Event counters since start (File/Net/Registry/Module)
- Last event summary line (type/op + key details)

Rules:
- If `--no-console` then do not render the dashboard, but still log and persist.
- Avoid flooding logs; keep console output minimal.

---

## Robustness & permissions
- Detect and message clearly if running without required privileges (ETW may require elevation). If ETW fails:
  - Continue with stats + network snapshot mode
  - Record an `EventRecord` of type `system` describing the failure
- Handle:
  - PID not found
  - process exits immediately
  - DB path invalid
  - ETW session name conflicts (use unique session name per run)

---

## Code organization (recommended)
Create small focused components:
- `EtwMonitor` (ETW session setup + event callbacks)
- `ProcessTreeTracker` (target + children PID set management)
- `StatsSampler` (periodic stats per PID + aggregate)
- `EventIngestor` (Channel + batching)
- `ProcWatchDbContext` + entities + migrations
- `MigrationService` (patterned after todojsaspire)
- `ConsoleDashboard` (Spectre.Console loop driven by sampled state)

Use DI, logging, options pattern (`IOptions<ProcWatchOptions>`).

---

## Deliverables
Produce a complete working repo that:
- Builds with `dotnet build`
- Runs via Aspire AppHost for local orchestration
- Provides a CLI experience that users invoke (`ProcWatch.Cli`)
- Uses EF migrations and applies them automatically via MigrationService pattern
- Works on Windows 11+ (document minimum)

Include `README.md` with:
- Setup/run commands
- Example usage
- Notes about elevation/limitations

No TODOs. Code must compile and run.

---

## NuGet packages (suggested)
- `Microsoft.Diagnostics.Tracing.TraceEvent`
- `Microsoft.EntityFrameworkCore`
- `Microsoft.EntityFrameworkCore.Sqlite`
- `Microsoft.EntityFrameworkCore.Design` (for migrations)
- `Spectre.Console`
- Aspire packages consistent with Aspire 13 patterns in the referenced solution

---

## Acceptance checklist
- [ ] Memory files read before planning; session memory file created and appended during work
- [ ] Plan created and tracked step-by-step
- [ ] Each verifiable step verified; failures fixed and re-verified
- [ ] `procwatch monitor --pid ...` starts, updates dashboard, writes to SQLite
- [ ] Ctrl+C stops cleanly and prints summary
- [ ] Child processes monitored by default; `--no-children` works
- [ ] EF migrations exist and are applied via MigrationService pattern
- [ ] File/registry/module events captured via ETW when permitted
- [ ] Network captured via ETW or snapshot fallback with diffs
- [ ] Stats sampled every interval and persisted
- [ ] `dotnet build` succeeds; app runs without runtime errors; tests pass
