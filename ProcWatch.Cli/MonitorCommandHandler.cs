using Spectre.Console;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using ProcWatch.MonitorService;
using ProcWatch.MonitorService.Services;
using ProcWatch.MonitorService.Data;
using Microsoft.EntityFrameworkCore;
using System.Diagnostics;
using System.Runtime.Versioning;
using Serilog;

namespace ProcWatch.Cli;

public static class MonitorCommandHandler
{
    private static CancellationTokenSource? _cts;
    private static int _totalEvents;
    private static int _totalSamples;
    private static DateTime _startTime;

    [SupportedOSPlatform("windows")]
    public static async Task HandleAsync(
        int pid,
        string? processName,
        string? dbPath,
        int intervalMs,
        int maxEvents,
        bool noConsole,
        bool noChildren)
    {
        // Validate inputs
        if (pid <= 0 && string.IsNullOrEmpty(processName))
        {
            AnsiConsole.MarkupLine("[red]Error: Either --pid or --process must be specified[/]");
            return;
        }

        // Resolve process name to PID if needed
        if (pid <= 0 && !string.IsNullOrEmpty(processName))
        {
            var processes = Process.GetProcessesByName(processName);
            if (processes.Length == 0)
            {
                AnsiConsole.MarkupLine($"[red]Error: No process found with name '{processName}'[/]");
                return;
            }
            pid = processes.OrderByDescending(p => p.StartTime).First().Id;
            AnsiConsole.MarkupLine($"[cyan]Found process '{processName}' with PID {pid}[/]");
        }

        // Check if process exists
        try
        {
            Process.GetProcessById(pid);
        }
        catch (ArgumentException)
        {
            AnsiConsole.MarkupLine($"[red]Error: Process with PID {pid} not found[/]");
            return;
        }

        // Determine database path
        if (string.IsNullOrEmpty(dbPath))
        {
            var timestamp = DateTime.Now.ToString("yyyyMMdd-HHmmss");
            dbPath = $"procwatch-{pid}-{timestamp}.sqlite";
        }

        _startTime = DateTime.Now;
        _cts = new CancellationTokenSource();

        // Setup log file path
        var logTimestamp = DateTime.Now.ToString("yyyyMMdd-HHmmss");
        var logFilePath = Path.Combine(Directory.GetCurrentDirectory(), $"procwatch-{logTimestamp}.log");

        // Setup Ctrl+C handler
        Console.CancelKeyPress += (sender, e) =>
        {
            e.Cancel = true;
            _cts.Cancel();
        };

        AnsiConsole.MarkupLine($"[cyan]ProcWatch Starting...[/]");
        AnsiConsole.MarkupLine($"  Target PID: [yellow]{pid}[/]");
        AnsiConsole.MarkupLine($"  Database: [yellow]{Path.GetFullPath(dbPath)}[/]");
        AnsiConsole.MarkupLine($"  Log File: [yellow]{logFilePath}[/]");
        AnsiConsole.MarkupLine($"  Include Children: [yellow]{!noChildren}[/]");
        AnsiConsole.MarkupLine($"  Interval: [yellow]{intervalMs}ms[/]");
        if (maxEvents > 0)
        {
            AnsiConsole.MarkupLine($"  Max Events: [yellow]{maxEvents}[/]");
        }
        AnsiConsole.WriteLine();

        try
        {
            // Configure Serilog
            Log.Logger = new LoggerConfiguration()
                .MinimumLevel.Information()
                .WriteTo.File(logFilePath,
                    outputTemplate: "{Timestamp:yyyy-MM-dd HH:mm:ss.fff zzz} [{Level:u3}] {Message:lj}{NewLine}{Exception}")
                .CreateLogger();

            // Build host
            var host = Host.CreateDefaultBuilder()
                .ConfigureLogging(logging =>
                {
                    // Remove all console logging
                    logging.ClearProviders();
                })
                .UseSerilog()
                .ConfigureServices((context, services) =>
                {
                    // Configure monitoring options
                    services.Configure<MonitorService.Configuration.MonitoringOptions>(options =>
                    {
                        options.TargetPid = pid;
                        options.DatabasePath = dbPath;
                        options.IntervalMs = intervalMs;
                        options.MaxEvents = maxEvents;
                        options.IncludeChildren = !noChildren;
                    });

                    // Register DbContext
                    services.AddDbContext<ProcWatchDbContext>(options =>
                        options.UseSqlite($"Data Source={dbPath}"));

                    // Register services
                    services.AddHostedService<MigrationService>();
                    services.AddSingleton<ProcessTreeTracker>();
                    services.AddSingleton<StatsSampler>();
                    services.AddSingleton<EventIngestor>();
                    services.AddSingleton<EtwMonitor>();
                    services.AddHostedService<Worker>();
                })
                .Build();

            // Start the monitoring
            if (noConsole)
            {
                // No console UI, just run
                AnsiConsole.MarkupLine("[dim]Monitoring in background. Press Ctrl+C to stop...[/]");
                await host.RunAsync(_cts.Token);
            }
            else
            {
                // Run with live dashboard
                var hostTask = host.RunAsync(_cts.Token);
                var dashboardTask = RunDashboard(pid, dbPath, _cts.Token);
                
                await Task.WhenAny(hostTask, dashboardTask);
            }
        }
        catch (OperationCanceledException)
        {
            // Normal shutdown
        }
        catch (Exception ex)
        {
            AnsiConsole.MarkupLine($"[red]Error: {ex.Message}[/]");
        }
        finally
        {
            // Flush and close log
            Log.CloseAndFlush();
        }

        // Print summary
        PrintSummary(dbPath);
    }

    private static async Task RunDashboard(int targetPid, string dbPath, CancellationToken cancellationToken)
    {
        await AnsiConsole.Live(CreateDashboardLayout())
            .AutoClear(false)
            .StartAsync(async ctx =>
            {
                while (!cancellationToken.IsCancellationRequested)
                {
                    try
                    {
                        // Update dashboard with current stats
                        var layout = CreateDashboardLayout();
                        
                        // Read stats from database
                        using (var dbContext = CreateDbContext(dbPath))
                        {
                            var sessionId = await dbContext.MonitoredSessions
                                .OrderByDescending(s => s.StartTime)
                                .Select(s => s.SessionId)
                                .FirstOrDefaultAsync(cancellationToken);

                            if (sessionId != Guid.Empty)
                            {
                                _totalEvents = await dbContext.EventRecords
                                    .Where(e => e.SessionId == sessionId)
                                    .CountAsync(cancellationToken);

                                _totalSamples = await dbContext.StatsSamples
                                    .Where(s => s.SessionId == sessionId)
                                    .CountAsync(cancellationToken);

                                // Get latest stats
                                var latestStats = await dbContext.StatsSamples
                                    .Where(s => s.SessionId == sessionId)
                                    .OrderByDescending(s => s.Timestamp)
                                    .Take(5)
                                    .ToListAsync(cancellationToken);

                                // Get recent events
                                var recentEvents = await dbContext.EventRecords
                                    .Where(e => e.SessionId == sessionId)
                                    .OrderByDescending(e => e.Timestamp)
                                    .Take(10)
                                    .ToListAsync(cancellationToken);

                                // Update layout with data
                                layout = CreateDashboardLayout(latestStats, recentEvents);
                            }
                        }

                        ctx.UpdateTarget(layout);
                        await Task.Delay(1000, cancellationToken);
                    }
                    catch (OperationCanceledException)
                    {
                        break;
                    }
                    catch
                    {
                        // Ignore errors during dashboard update
                    }
                }
            });
    }

    private static Layout CreateDashboardLayout(
        List<MonitorService.Data.Entities.StatsSample>? stats = null,
        List<MonitorService.Data.Entities.EventRecord>? events = null)
    {
        var layout = new Layout("Root")
            .SplitRows(
                new Layout("Header").Size(3),
                new Layout("Body").SplitColumns(
                    new Layout("Stats").Ratio(1),
                    new Layout("Events").Ratio(2)
                ),
                new Layout("Footer").Size(3)
            );

        // Header
        var elapsed = DateTime.Now - _startTime;
        var headerPanel = new Panel(
            Align.Center(
                new Markup($"[bold cyan]ProcWatch Monitor[/] | Running for: {elapsed:hh\\:mm\\:ss}"),
                VerticalAlignment.Middle))
        {
            Border = BoxBorder.Double
        };
        layout["Header"].Update(headerPanel);

        // Stats panel
        var statsTable = new Table()
            .Border(TableBorder.Rounded)
            .AddColumn("Metric")
            .AddColumn(new TableColumn("Value").RightAligned());

        statsTable.AddRow("Total Events", _totalEvents.ToString("N0"));
        statsTable.AddRow("Total Samples", _totalSamples.ToString("N0"));

        if (stats?.Any() == true)
        {
            var latest = stats.First();
            statsTable.AddRow("", "");
            statsTable.AddRow("[yellow]Latest Stats[/]", "");
            statsTable.AddRow("  PID", latest.Pid.ToString());
            statsTable.AddRow("  CPU %", $"{latest.CpuPercent:F1}%");
            statsTable.AddRow("  Memory", $"{latest.WorkingSetBytes / 1024 / 1024:N0} MB");
            statsTable.AddRow("  Handles", latest.HandleCount.ToString("N0"));
            statsTable.AddRow("  Threads", latest.ThreadCount.ToString());
        }

        layout["Stats"].Update(new Panel(statsTable) { Header = new PanelHeader("[green]Statistics[/]") });

        // Events panel
        var eventsTable = new Table()
            .Border(TableBorder.Rounded)
            .AddColumn("Time")
            .AddColumn("Type")
            .AddColumn("Details");

        if (events?.Any() == true)
        {
            foreach (var evt in events)
            {
                var time = evt.Timestamp.ToString("HH:mm:ss.fff");
                var typeColor = evt.Type switch
                {
                    "File" => "blue",
                    "Registry" => "yellow",
                    "Network" => "green",
                    "Image" => "magenta",
                    _ => "white"
                };
                var details = evt.Path ?? "";
                if (details.Length > 40)
                {
                    details = details.Substring(0, 37) + "...";
                }
                eventsTable.AddRow(time, $"[{typeColor}]{evt.Type}[/]", details);
            }
        }
        else
        {
            eventsTable.AddRow("[dim]Waiting for events...[/]", "", "");
        }

        layout["Events"].Update(new Panel(eventsTable) { Header = new PanelHeader("[green]Recent Events[/]") });

        // Footer
        var footerPanel = new Panel(
            Align.Center(
                new Markup("[dim]Press Ctrl+C to stop monitoring and view summary[/]"),
                VerticalAlignment.Middle))
        {
            Border = BoxBorder.None
        };
        layout["Footer"].Update(footerPanel);

        return layout;
    }

    private static ProcWatchDbContext CreateDbContext(string dbPath)
    {
        var options = new DbContextOptionsBuilder<ProcWatchDbContext>()
            .UseSqlite($"Data Source={dbPath}")
            .Options;
        return new ProcWatchDbContext(options);
    }

    private static void PrintSummary(string dbPath)
    {
        AnsiConsole.WriteLine();
        AnsiConsole.Write(new Rule("[yellow]Monitoring Summary[/]") { Justification = Justify.Left });
        AnsiConsole.WriteLine();

        var elapsed = DateTime.Now - _startTime;
        AnsiConsole.MarkupLine($"  Duration: [cyan]{elapsed:hh\\:mm\\:ss}[/]");
        AnsiConsole.MarkupLine($"  Total Events: [cyan]{_totalEvents:N0}[/]");
        AnsiConsole.MarkupLine($"  Total Samples: [cyan]{_totalSamples:N0}[/]");
        AnsiConsole.MarkupLine($"  Database: [cyan]{Path.GetFullPath(dbPath)}[/]");
        AnsiConsole.WriteLine();
    }
}
