using Microsoft.EntityFrameworkCore;
using ProcWatch.MonitorService;
using ProcWatch.MonitorService.Configuration;
using ProcWatch.MonitorService.Data;
using ProcWatch.MonitorService.Services;
using System.Runtime.Versioning;

#pragma warning disable CA1416 // Validate platform compatibility

var builder = Host.CreateApplicationBuilder(args);

// Add service defaults for Aspire
builder.AddServiceDefaults();

// Configure monitoring options
builder.Services.Configure<MonitoringOptions>(builder.Configuration.GetSection("Monitoring"));

// Add DbContext with SQLite
var dbPath = builder.Configuration["Monitoring:DatabasePath"] ?? "procwatch.sqlite";
builder.Services.AddDbContext<ProcWatchDbContext>(options =>
    options.UseSqlite($"Data Source={dbPath}"));

// Add MigrationService to apply EF migrations on startup
builder.Services.AddHostedService<MigrationService>();

// Register monitoring services
builder.Services.AddSingleton<ProcessTreeTracker>();
builder.Services.AddSingleton<StatsSampler>();
builder.Services.AddSingleton<EventIngestor>();
builder.Services.AddSingleton<EtwMonitor>();

// Add worker service
builder.Services.AddHostedService<Worker>();

var host = builder.Build();
host.Run();
