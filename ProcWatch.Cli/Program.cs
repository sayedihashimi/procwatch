using ProcWatch.Cli;
using Spectre.Console;

#pragma warning disable CA1416 // Windows-only application

// For now, simple implementation without System.CommandLine complexity
if (args.Length == 0 || args[0] != "monitor")
{
    AnsiConsole.MarkupLine("[red]Usage: procwatch monitor --pid <PID> [options][/]");
    return 1;
}

// Parse arguments manually for now (or use a simpler approach)
int pid = 0;
string? processName = null;
string? dbPath = null;
int intervalMs = 1000;
int maxEvents = 0;
bool noConsole = false;
bool noChildren = false;

for (int i = 1; i < args.Length; i++)
{
    switch (args[i])
    {
        case "--pid" when i + 1 < args.Length:
            int.TryParse(args[++i], out pid);
            break;
        case "--process" when i + 1 < args.Length:
            processName = args[++i];
            break;
        case "--db" when i + 1 < args.Length:
            dbPath = args[++i];
            break;
        case "--interval-ms" when i + 1 < args.Length:
            int.TryParse(args[++i], out intervalMs);
            break;
        case "--max-events" when i + 1 < args.Length:
            int.TryParse(args[++i], out maxEvents);
            break;
        case "--no-console":
            noConsole = true;
            break;
        case "--no-children":
            noChildren = true;
            break;
    }
}

await MonitorCommandHandler.HandleAsync(pid, processName, dbPath, intervalMs, maxEvents, noConsole, noChildren);
return 0;
