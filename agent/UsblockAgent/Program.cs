using UsblockAgent;

var cliArgs = Environment.GetCommandLineArgs();
bool Has(string flag) => cliArgs.Any(a => string.Equals(a, flag, StringComparison.OrdinalIgnoreCase));

// Modo de restauración: lo usa el MSI durante la desinstalación.
if (Has("--restore-access"))
{
    PolicyApplier.RestoreUsbAccess();
    return;
}

// Modo vigilante: se ejecuta como servicio UsblockAgentGuard o desde la tarea SYSTEM.
if (Has("--ensure-once"))
{
    GuardWorker.EnsureAllServices();
    return;
}

var exeName = Path.GetFileNameWithoutExtension(Environment.ProcessPath ?? "UsblockAgent");
if (Has("--guard") || exeName.Equals("UsblockAgentGuard", StringComparison.OrdinalIgnoreCase))
{
    var guardBuilder = Host.CreateApplicationBuilder(args);
    guardBuilder.Services.AddWindowsService(options =>
    {
        options.ServiceName = "UsblockAgentGuard";
    });
    guardBuilder.Services.AddHostedService<GuardWorker>();
    guardBuilder.Build().Run();
    return;
}

var builder = Host.CreateApplicationBuilder(args);

// Enable running as Windows Service
builder.Services.AddWindowsService(options =>
{
    options.ServiceName = "UsblockAgent";
});

var config = new AgentConfig();
builder.Configuration.GetSection("Usblock").Bind(config);

// Allow env var overrides
config.ServerUrl = Environment.GetEnvironmentVariable("USBLOCK_SERVER_URL") ?? config.ServerUrl;
config.EnrollToken = Environment.GetEnvironmentVariable("USBLOCK_ENROLL_TOKEN") ?? config.EnrollToken;
var hbEnv = Environment.GetEnvironmentVariable("USBLOCK_HEARTBEAT_SECONDS");
if (int.TryParse(hbEnv, out var hb) && hb > 0) config.HeartbeatSeconds = hb;
config.DataDir = Environment.GetEnvironmentVariable("USBLOCK_DATA_DIR") ?? config.DataDir;

builder.Services.AddSingleton(config);
builder.Services.AddSingleton<PolicyApplier>();
builder.Services.AddHttpClient<ApiClient>(client =>
{
    client.Timeout = TimeSpan.FromSeconds(15);
});
builder.Services.AddHostedService<Worker>();

var host = builder.Build();
host.Run();
