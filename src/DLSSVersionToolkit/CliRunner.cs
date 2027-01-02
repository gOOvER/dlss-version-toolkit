namespace DLSSVersionToolkit;

using System.Runtime.InteropServices;
using System.Text.Json;
using DLSSVersionToolkit.Core.Services;

/// <summary>
/// Optional headless CLI mode for automation and Windows Task Scheduler
/// (<c>--scan [--json]</c>, <c>--restore-pins</c>, <c>--help</c>).
/// Runs before the WPF window or single-instance mutex is created.
/// </summary>
internal static class CliRunner
{
    private const int AttachParentProcess = -1;

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool AttachConsole(int dwProcessId);

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase
    };

    public static bool IsCliInvocation(string[] args) =>
        args.Any(a =>
            a.Equals("--help", StringComparison.OrdinalIgnoreCase) ||
            a.Equals("-h", StringComparison.OrdinalIgnoreCase) ||
            a.Equals("--scan", StringComparison.OrdinalIgnoreCase) ||
            a.Equals("--restore-pins", StringComparison.OrdinalIgnoreCase));

    public static async Task<int> RunAsync(string[] args)
    {
        if (!Console.IsOutputRedirected)
            _ = AttachConsole(AttachParentProcess);

        if (args.Any(a => a.Equals("--help", StringComparison.OrdinalIgnoreCase) ||
                          a.Equals("-h", StringComparison.OrdinalIgnoreCase)))
        {
            Console.WriteLine("DLSS Version Toolkit — Headless CLI");
            Console.WriteLine();
            Console.WriteLine("Usage:");
            Console.WriteLine("  DLSSVersionToolkit.exe --scan [--json]     Scan local NGX/AnWave/Streamline versions, GPU and whitelist.");
            Console.WriteLine("  DLSSVersionToolkit.exe --restore-pins      Re-apply all saved pinned game profile presets to the NVIDIA driver.");
            Console.WriteLine("  DLSSVersionToolkit.exe --help              Show this help message.");
            return 0;
        }

        var asJson = args.Any(a => a.Equals("--json", StringComparison.OrdinalIgnoreCase));

        if (args.Any(a => a.Equals("--scan", StringComparison.OrdinalIgnoreCase)))
            return await RunScanAsync(asJson);

        if (args.Any(a => a.Equals("--restore-pins", StringComparison.OrdinalIgnoreCase)))
            return await RunRestorePinsAsync(asJson);

        return 0;
    }

    private static async Task<int> RunScanAsync(bool asJson)
    {
        var settingsService = new SettingsService();
        var configParser = new NgxConfigParser();
        var versionComparer = new VersionComparer();
        var scanService = new ScanService(
            new NgxScanner(configParser),
            new GlobalScanner(),
            new StreamlineScanner(),
            versionComparer,
            settingsService,
            new OtaCacheScanner(),
            new OverrideManifestService(versionComparer));
        var gpuService = new GpuCapabilityService();
        var whitelistService = new WhitelistService();
        var presetService = new PresetOverrideService();
        var indicatorService = new DlssIndicatorService();

        var settings = await settingsService.LoadAsync();
        var scan = await scanService.ScanAllAsync(settings.NgxBasePath, settings.AnWavePath, settings.StreamlinePath);
        var gpu = gpuService.DetectPrimaryGpu();
        var whitelist = await whitelistService.DetectStateAsync();
        var preset = await presetService.GetCurrentPresetAsync();
        var driver = presetService.GetCurrentDriverVersion();

        if (asJson)
        {
            var payload = new
            {
                scannedAt = scan.ScannedAt,
                driverVersion = driver,
                gpu = new { name = gpu.GpuName, tier = gpu.Tier.ToString(), badge = gpu.BadgeText },
                whitelistState = whitelist.ToString(),
                dlssIndicatorEnabled = indicatorService.IsEnabled(),
                globalSrPreset = preset.Success ? preset.CurrentPreset?.ToString() : null,
                sources = scan.Sources.Select(s => new
                {
                    source = s.DisplaySource,
                    path = s.Path,
                    dlss = s.DLSS,
                    frameGen = s.FrameGen,
                    dlssd = s.DLSSD,
                    dlssnr = s.DLSSNR,
                    deepDvc = s.DeepDVC,
                    streamline = s.Streamline,
                    hasOverride = s.HasOverride
                }).ToList()
            };
            Console.WriteLine(JsonSerializer.Serialize(payload, JsonOptions));
        }
        else
        {
            Console.WriteLine($"GPU:       {gpu.BadgeText}");
            Console.WriteLine($"Driver:    {driver ?? "unknown"}");
            Console.WriteLine($"Whitelist: {whitelist}");
            Console.WriteLine($"Global SR: {(preset.Success ? preset.CurrentPreset?.ToString() : preset.ErrorMessage)}");
            Console.WriteLine($"Indicator: {(indicatorService.IsEnabled() ? "On" : "Off")}");
            Console.WriteLine();
            foreach (var s in scan.Sources)
                Console.WriteLine($"- {s.DisplaySource,-26} DLSS={s.DLSS}  FG={s.FrameGen}  RR={s.DLSSD}  NR={s.DLSSNR}");
        }

        return 0;
    }

    private static async Task<int> RunRestorePinsAsync(bool asJson)
    {
        var pinnedStore = new PinnedGameProfilesStore();
        var presetService = new PresetOverrideService();
        var gpu = new GpuCapabilityService().DetectPrimaryGpu();
        var snapshots = pinnedStore.GetAllSnapshots();

        var restored = new List<string>();
        var failed = new List<object>();

        foreach (var (name, snap) in snapshots)
        {
            var (sr, rr, fg, mode, mult, srScaling) = snap.ToParsedValues();
            var opts = new PresetApplyOptions
            {
                EnableSuperResolution = gpu.SupportsSuperResolution,
                EnableRayReconstruction = gpu.SupportsRayReconstruction,
                EnableFrameGeneration = gpu.SupportsFrameGeneration,
                RayReconstructionPreset = rr,
                FrameGenerationPreset = fg,
                FrameGenerationMode = mode,
                FrameGenerationMultiplier = Math.Clamp(mult, 2, Math.Max(2, gpu.MaxFrameGenMultiplier)),
                SrScalingMode = srScaling,
                ApplyToAllGameProfiles = false
            };

            var res = await presetService.ApplyProfileSettingsAsync(name, sr, opts);
            if (res.Success)
                restored.Add(name);
            else
                failed.Add(new { profile = name, error = res.ErrorMessage });
        }

        if (asJson)
        {
            Console.WriteLine(JsonSerializer.Serialize(new
            {
                total = snapshots.Count,
                restoredCount = restored.Count,
                restored,
                failed
            }, JsonOptions));
        }
        else
        {
            Console.WriteLine($"Restored {restored.Count}/{snapshots.Count} pinned game profile(s).");
            if (failed.Count > 0)
                Console.WriteLine($"Failed: {failed.Count}");
        }

        return failed.Count == 0 ? 0 : 1;
    }
}
