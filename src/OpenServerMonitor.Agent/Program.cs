using System.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using NLog;
using NLog.Extensions.Logging;
using OpenServerMonitor.Agent;
using OpenServerMonitor.Agent.Buffer;
using OpenServerMonitor.Agent.Collectors;
using OpenServerMonitor.Agent.Services;

// CLI subcommands: init, show-key, rotate-key
if (args.Length > 0)
{
    var command = args[0].ToLowerInvariant();
    if (command is "init" or "show-key" or "rotate-key")
    {
        var dataDir = GetArgValue(args, "--data-dir") ?? AgentOptions.GetDefaultDataDirectory();
        var keyStore = new KeyStoreService(dataDir);

        switch (command)
        {
            case "init":
                var kp = keyStore.InitializeOrLoad();
                Console.WriteLine("Ed25519 key pair ready.");
                Console.WriteLine($"Data Directory : {dataDir}");
                Console.WriteLine($"Public Key     : {kp.PublicKeyBase64}");
                Console.WriteLine("Copy the Public Key above into OpenServerMonitor Web UI to register this server.");
                return 0;

            case "show-key":
                Console.WriteLine(keyStore.ReadPublicKey());
                return 0;

            case "rotate-key":
                var rotated = keyStore.RotateKey();
                Console.WriteLine("Generated new Ed25519 key pair for zero-downtime rotation.");
                Console.WriteLine($"New Public Key : {rotated.PublicKeyBase64}");
                Console.WriteLine("Submit this key in the Web UI (Rotate Key) before restarting the agent if needed.");
                return 0;
        }
    }
}

// Low-priority execution on Windows (Linux systemd enforces Nice=10 / IOSchedulingClass=idle)
if (OperatingSystem.IsWindows())
{
    try
    {
        Process.GetCurrentProcess().PriorityClass = ProcessPriorityClass.BelowNormal;
    }
    catch
    {
        // Ignore if denied by container/policy.
    }
}

var builder = Host.CreateApplicationBuilder(args);

builder.Logging.ClearProviders();
builder.Logging.SetMinimumLevel(Microsoft.Extensions.Logging.LogLevel.Trace);
builder.Logging.AddNLog(builder.Configuration);

var nlogLogger = LogManager.GetCurrentClassLogger();
try
{
    builder.Services.AddWindowsService(options => options.ServiceName = "OpenServerMonitor Agent");
builder.Services.AddSystemd();

builder.Services.Configure<AgentOptions>(builder.Configuration.GetSection(AgentOptions.SectionName));

builder.Services.AddSingleton<AgentRuntimeState>();
builder.Services.AddSingleton(sp =>
{
    var opts = sp.GetRequiredService<Microsoft.Extensions.Options.IOptions<AgentOptions>>().Value;
    return new KeyStoreService(opts.DataDirectory);
});

builder.Services.AddSingleton<ILocalMetricBuffer>(sp =>
{
    var opts = sp.GetRequiredService<Microsoft.Extensions.Options.IOptions<AgentOptions>>().Value;
    var dbPath = Path.Combine(opts.DataDirectory, "metrics_buffer.db");
    return new SqliteLocalMetricBuffer(dbPath);
});

if (OperatingSystem.IsWindows())
{
    builder.Services.AddSingleton<IMetricCollector, WindowsMetricCollector>();
    builder.Services.AddSingleton<ISystemLogCollector, WindowsEventLogCollector>();
    builder.Services.AddSingleton<ISystemInfoCollector, WindowsSystemInfoCollector>();
    builder.Services.AddSingleton<IDiskHealthCollector, WindowsDiskHealthCollector>();
    builder.Services.AddSingleton<IServiceCollector, WindowsServiceCollector>();
}
else
{
    builder.Services.AddSingleton<IMetricCollector, LinuxMetricCollector>();
    builder.Services.AddSingleton<ISystemLogCollector, LinuxJournaldLogCollector>();
    builder.Services.AddSingleton<ISystemInfoCollector, LinuxSystemInfoCollector>();
    builder.Services.AddSingleton<IDiskHealthCollector, LinuxDiskHealthCollector>();
    builder.Services.AddSingleton<IServiceCollector, LinuxSystemdServiceCollector>();
}

builder.Services.AddSingleton<IDiskSpaceAnalyzer, DiskSpaceAnalyzer>();
builder.Services.AddHostedService<DiskSpaceAnalyzerWorker>();
builder.Services.AddHostedService<ServiceLogFetchWorker>();

builder.Services.AddHttpClient<AwsImdsMetadataProvider>();
builder.Services.AddHttpClient("ManagerClient", client =>
{
    client.Timeout = TimeSpan.FromSeconds(30);
});

builder.Services.AddHostedService<MetricCollectionWorker>();
builder.Services.AddHostedService<MetricPushWorker>();
builder.Services.AddHostedService<BufferRetentionWorker>();

    var host = builder.Build();
    await host.RunAsync();
    return 0;
}
catch (Exception ex)
{
    nlogLogger.Error(ex, "OpenServerMonitor Agent terminated unexpectedly.");
    throw;
}
finally
{
    LogManager.Shutdown();
}

static string? GetArgValue(string[] arguments, string flag)
{
    for (var i = 0; i < arguments.Length - 1; i++)
    {
        if (string.Equals(arguments[i], flag, StringComparison.OrdinalIgnoreCase))
            return arguments[i + 1];
    }
    return null;
}
