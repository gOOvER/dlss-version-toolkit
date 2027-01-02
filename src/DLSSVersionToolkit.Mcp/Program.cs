using DLSSVersionToolkit.Core.Services;
using DLSSVersionToolkit.Mcp;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

var allowWrite = args.Any(a =>
    string.Equals(a, "--allow-write", StringComparison.OrdinalIgnoreCase));

var builder = Host.CreateApplicationBuilder(args);

// MCP stdio protocol owns stdout; route all host logs to stderr.
builder.Logging.ClearProviders();
builder.Logging.AddConsole(options =>
{
    options.LogToStandardErrorThreshold = LogLevel.Trace;
});

builder.Services.AddSingleton(new McpServerOptions { AllowWrite = allowWrite });
builder.Services.AddSingleton<ISettingsService, SettingsService>();
builder.Services.AddSingleton<INgxConfigParser, NgxConfigParser>();
builder.Services.AddSingleton<INgxScanner, NgxScanner>();
builder.Services.AddSingleton<IGlobalScanner, GlobalScanner>();
builder.Services.AddSingleton<IStreamlineScanner, StreamlineScanner>();
builder.Services.AddSingleton<IVersionComparer, VersionComparer>();
builder.Services.AddSingleton<IOverrideManifestService, OverrideManifestService>();
builder.Services.AddSingleton<OtaCacheScanner>();
builder.Services.AddSingleton<IScanService, ScanService>();
builder.Services.AddSingleton<IPresetOverrideService, PresetOverrideService>();
builder.Services.AddSingleton<IGpuCapabilityService, GpuCapabilityService>();
builder.Services.AddSingleton<IWhitelistService, WhitelistService>();
builder.Services.AddSingleton<IDlssIndicatorService, DlssIndicatorService>();
builder.Services.AddSingleton<PinnedGameProfilesStore>();
builder.Services.AddSingleton<NvidiaOtaService>();
builder.Services.AddSingleton<IDlssDownloadService, DlssDownloadService>();
builder.Services.AddSingleton<IStreamlineDownloadService, StreamlineDownloadService>();

builder.Services
    .AddMcpServer(options =>
    {
        options.ServerInfo = new()
        {
            Name = "dlss-version-toolkit",
            Version = "0.83"
        };
    })
    .WithStdioServerTransport()
    .WithToolsFromAssembly();

await builder.Build().RunAsync();
