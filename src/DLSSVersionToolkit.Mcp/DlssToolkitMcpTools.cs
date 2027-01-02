namespace DLSSVersionToolkit.Mcp;

using System.ComponentModel;
using System.Text.Json;
using DLSSVersionToolkit.Core.Models;
using DLSSVersionToolkit.Core.Services;
using ModelContextProtocol.Server;

[McpServerToolType]
public sealed class DlssToolkitMcpTools
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase
    };

    private readonly McpServerOptions _options;
    private readonly ISettingsService _settingsService;
    private readonly IScanService _scanService;
    private readonly IPresetOverrideService _presetService;
    private readonly IGpuCapabilityService _gpuService;
    private readonly IWhitelistService _whitelistService;
    private readonly IDlssIndicatorService _indicatorService;
    private readonly PinnedGameProfilesStore _pinnedStore;
    private readonly NvidiaOtaService _otaService;
    private readonly IDlssDownloadService _dlssDownloadService;
    private readonly IStreamlineDownloadService _streamlineDownloadService;

    public DlssToolkitMcpTools(
        McpServerOptions options,
        ISettingsService settingsService,
        IScanService scanService,
        IPresetOverrideService presetService,
        IGpuCapabilityService gpuService,
        IWhitelistService whitelistService,
        IDlssIndicatorService indicatorService,
        PinnedGameProfilesStore pinnedStore,
        NvidiaOtaService otaService,
        IDlssDownloadService dlssDownloadService,
        IStreamlineDownloadService streamlineDownloadService)
    {
        _options = options;
        _settingsService = settingsService;
        _scanService = scanService;
        _presetService = presetService;
        _gpuService = gpuService;
        _whitelistService = whitelistService;
        _indicatorService = indicatorService;
        _pinnedStore = pinnedStore;
        _otaService = otaService;
        _dlssDownloadService = dlssDownloadService;
        _streamlineDownloadService = streamlineDownloadService;
    }

    [McpServerTool(Name = "dlss_scan"), Description("Scan local NVIDIA NGX, AnWave, Streamline SDK DLL versions, whitelist status, and DLSS indicator state.")]
    public async Task<string> ScanAsync(CancellationToken ct = default)
    {
        var settings = await _settingsService.LoadAsync();
        var result = await _scanService.ScanAllAsync(settings.NgxBasePath, settings.AnWavePath, settings.StreamlinePath);
        var whitelistState = await _whitelistService.DetectStateAsync(ct);
        var indicatorEnabled = _indicatorService.IsEnabled();
        var currentPreset = await _presetService.GetCurrentPresetAsync(ct);

        var payload = new
        {
            scannedAt = result.ScannedAt,
            whitelistState = whitelistState.ToString(),
            dlssIndicatorEnabled = indicatorEnabled,
            globalSrPreset = currentPreset.Success ? currentPreset.CurrentPreset?.ToString() : null,
            globalPresetError = currentPreset.Success ? null : currentPreset.ErrorMessage,
            warnings = result.Warnings,
            errors = result.Errors,
            sources = result.Sources.Select(e => new
            {
                source = e.DisplaySource,
                rawSource = e.Source,
                path = e.Path,
                dlss = e.DLSS,
                frameGen = e.FrameGen,
                dlssd = e.DLSSD,
                dlssnr = e.DLSSNR,
                deepDvc = e.DeepDVC,
                streamline = e.Streamline,
                hasLocalOverride = e.HasOverride,
                overriddenDlls = e.OverriddenDlls
            }).ToList()
        };

        return JsonSerializer.Serialize(payload, JsonOptions);
    }

    [McpServerTool(Name = "dlss_check_updates"), Description("Check GitHub (NVIDIA/DLSS, NVIDIA-RTX/Streamline) and NVIDIA OTA feeds for the latest available DLSS and Streamline versions.")]
    public async Task<string> CheckUpdatesAsync(
        [Description("Include NVIDIA's staging (pre-release) OTA channel.")] bool includePreRelease = true,
        CancellationToken ct = default)
    {
        var otaProdTask = _otaService.GetVersionsAsync(OtaChannel.Production, ct);
        var otaStagingTask = includePreRelease
            ? _otaService.GetVersionsAsync(OtaChannel.Staging, ct)
            : Task.FromResult<IReadOnlyList<OtaComponentVersion>>([]);
        var dlssTask = _dlssDownloadService.GetAvailableReleasesAsync(ct);
        var streamlineTask = _streamlineDownloadService.GetAvailableReleasesAsync(ct);

        await Task.WhenAll(otaProdTask, otaStagingTask, dlssTask, streamlineTask);

        var otaVersions = otaProdTask.Result.Concat(otaStagingTask.Result).ToList();
        var dlssReleases = dlssTask.Result;
        var slReleases = streamlineTask.Result;

        var payload = new
        {
            checkedAt = DateTime.UtcNow,
            github = new
            {
                dlssSdk = dlssReleases.FirstOrDefault()?.Version,
                dlssTag = dlssReleases.FirstOrDefault()?.Tag,
                streamlineSdk = slReleases.FirstOrDefault()?.Version,
                streamlineTag = slReleases.FirstOrDefault()?.Tag
            },
            nvidiaOta = otaVersions.Select(v => new
            {
                component = v.Component,
                version = v.Version,
                channel = v.Channel.ToString(),
                isPreRelease = v.IsPreRelease
            }).ToList()
        };

        return JsonSerializer.Serialize(payload, JsonOptions);
    }

    [McpServerTool(Name = "dlss_gpu_info"), Description("Detect the installed NVIDIA GPU and its supported DLSS features (SR, RR, 2x FG, Multi-Frame Generation).")]
    public string GetGpuInfo()
    {
        var gpu = _gpuService.DetectPrimaryGpu();
        var payload = new
        {
            detected = gpu.IsDetected,
            gpuName = gpu.GpuName,
            architecture = gpu.Tier.ToString(),
            supportsSuperResolution = gpu.SupportsSuperResolution,
            supportsRayReconstruction = gpu.SupportsRayReconstruction,
            supportsFrameGeneration = gpu.SupportsFrameGeneration,
            supportsMultiFrameGeneration = gpu.SupportsMultiFrameGeneration,
            maxFrameGenMultiplier = gpu.MaxFrameGenMultiplier,
            badgeText = gpu.BadgeText,
            limitationNote = gpu.LimitationNote
        };
        return JsonSerializer.Serialize(payload, JsonOptions);
    }

    [McpServerTool(Name = "dlss_list_games"), Description("List indexed NVIDIA driver game profiles with optional filters for search query (title or .exe), pinned-only, or locally installed games.")]
    public string ListGames(
        [Description("Optional substring filter matching profile title or linked .exe filename.")] string? query = null,
        [Description("Return only pinned game profiles.")] bool pinnedOnly = false,
        [Description("Return only games detected as installed locally (Steam, Epic, NVIDIA App).")] bool installedOnly = false,
        [Description("Maximum number of profiles to return (1..200).")] int limit = 50)
    {
        var clampedLimit = Math.Clamp(limit, 1, 200);
        var index = ProfileIndexStore.LoadRaw();
        if (index == null || index.GameProfileNames.Count == 0)
        {
            return JsonSerializer.Serialize(new
            {
                indexed = false,
                message = "No profile index found. Run 'Index Game Profiles' or 'Update All' in the toolkit first.",
                games = Array.Empty<object>()
            }, JsonOptions);
        }

        var pinned = _pinnedStore.GetPinnedSet();
        var installed = InstalledGamesDetector.DetectDefault();
        var exesByProfile = index.ProfileExecutables ?? new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
        var trimmed = query?.Trim();

        var matches = index.GameProfileNames
            .Where(n => !ProfileIndexStore.IsUnnamedProfileName(n))
            .OrderBy(n => n, StringComparer.OrdinalIgnoreCase)
            .Select(name =>
            {
                exesByProfile.TryGetValue(name, out var exes);
                return new
                {
                    name,
                    isPinned = pinned.Contains(name),
                    isInstalled = installed.IsInstalled(name, exes),
                    executables = exes ?? []
                };
            })
            .Where(g => !pinnedOnly || g.isPinned)
            .Where(g => !installedOnly || g.isInstalled)
            .Where(g => string.IsNullOrEmpty(trimmed) ||
                        g.name.Contains(trimmed, StringComparison.OrdinalIgnoreCase) ||
                        g.executables.Any(e => e.Contains(trimmed, StringComparison.OrdinalIgnoreCase)))
            .ToList();

        var payload = new
        {
            indexed = true,
            driverVersion = index.DriverVersion,
            indexedAt = index.IndexedAt,
            totalMatches = matches.Count,
            returned = Math.Min(matches.Count, clampedLimit),
            games = matches.Take(clampedLimit).ToList()
        };

        return JsonSerializer.Serialize(payload, JsonOptions);
    }

    [McpServerTool(Name = "dlss_get_game_profile"), Description("Read live NVIDIA driver DLSS preset and Frame Generation settings for a specific game profile.")]
    public async Task<string> GetGameProfileAsync(
        [Description("Exact NVIDIA driver profile name (e.g. 'Squadron 42 - Star Citizen').")] string profileName,
        CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(profileName))
            return JsonSerializer.Serialize(new { found = false, error = "profileName is required." }, JsonOptions);

        var settings = await _presetService.GetProfileSettingsAsync(profileName.Trim(), ct);
        var isPinned = _pinnedStore.IsPinned(profileName.Trim());

        var payload = new
        {
            profileName = settings.ProfileName,
            found = settings.Found,
            isPinned,
            srPreset = settings.SrPreset.ToString(),
            rrPreset = settings.RrPreset.ToString(),
            fgPreset = settings.FgPreset.ToString(),
            fgMode = settings.FgMode.ToString(),
            fgMultiplier = settings.FgMultiplier,
            executables = settings.Applications ?? [],
            error = settings.ErrorMessage
        };

        return JsonSerializer.Serialize(payload, JsonOptions);
    }

    [McpServerTool(Name = "dlss_set_game_profile"), Description("Write DLSS presets and Frame Generation settings to a single NVIDIA game profile and optionally pin it. Requires --allow-write.")]
    public async Task<string> SetGameProfileAsync(
        [Description("Exact NVIDIA driver profile name.")] string profileName,
        [Description("DLSS-SR preset (Default, A..M, Latest).")] string srPreset = "L",
        [Description("DLSS-RR preset (Default, A..M, Latest).")] string rrPreset = "F",
        [Description("DLSS-FG preset (Default, A..M, Latest).")] string fgPreset = "B",
        [Description("DLSS-FG mode (Disabled, Off, On, Auto, Dynamic).")] string fgMode = "Dynamic",
        [Description("DLSS-FG multiplier (2..6).")] int fgMultiplier = 2,
        [Description("Pin this profile so global Update All skips it.")] bool pin = true,
        CancellationToken ct = default)
    {
        if (!_options.AllowWrite)
            return WriteBlockedResponse("dlss_set_game_profile");

        if (string.IsNullOrWhiteSpace(profileName))
            return JsonSerializer.Serialize(new { success = false, error = "profileName is required." }, JsonOptions);

        if (!Enum.TryParse<DlssPreset>(srPreset, true, out var sr) ||
            !Enum.TryParse<DlssPreset>(rrPreset, true, out var rr) ||
            !Enum.TryParse<DlssPreset>(fgPreset, true, out var fg))
        {
            return JsonSerializer.Serialize(new { success = false, error = "Invalid preset value. Use Default, A..M, or Latest." }, JsonOptions);
        }

        if (!Enum.TryParse<DlssgMode>(fgMode, true, out var mode))
            return JsonSerializer.Serialize(new { success = false, error = "Invalid fgMode. Use Disabled, Off, On, Auto, or Dynamic." }, JsonOptions);

        var gpu = _gpuService.DetectPrimaryGpu();
        var clampedMult = Math.Clamp(fgMultiplier, 2, Math.Max(2, gpu.MaxFrameGenMultiplier));

        var applyOptions = new PresetApplyOptions
        {
            EnableSuperResolution = gpu.SupportsSuperResolution,
            EnableRayReconstruction = gpu.SupportsRayReconstruction,
            EnableFrameGeneration = gpu.SupportsFrameGeneration,
            RayReconstructionPreset = rr,
            FrameGenerationPreset = fg,
            FrameGenerationMode = mode,
            FrameGenerationMultiplier = clampedMult,
            ApplyToAllGameProfiles = false
        };

        var result = await _presetService.ApplyProfileSettingsAsync(profileName.Trim(), sr, applyOptions, ct);
        if (result.Success)
            _pinnedStore.SetPinned(profileName.Trim(), pin);

        return JsonSerializer.Serialize(new
        {
            success = result.Success,
            profileName = profileName.Trim(),
            pinned = result.Success && pin,
            elapsedMs = result.ElapsedMs,
            requiresAdmin = result.PermissionIssue,
            error = result.ErrorMessage
        }, JsonOptions);
    }

    [McpServerTool(Name = "dlss_reset_game_profile"), Description("Reset a single NVIDIA game profile back to its pre-toolkit baseline (or NVIDIA defaults) and unpin it. Requires --allow-write.")]
    public async Task<string> ResetGameProfileAsync(
        [Description("Exact NVIDIA driver profile name.")] string profileName,
        CancellationToken ct = default)
    {
        if (!_options.AllowWrite)
            return WriteBlockedResponse("dlss_reset_game_profile");

        if (string.IsNullOrWhiteSpace(profileName))
            return JsonSerializer.Serialize(new { success = false, error = "profileName is required." }, JsonOptions);

        var result = await _presetService.ResetProfileToBaselineAsync(profileName.Trim(), ct);
        if (result.Success)
            _pinnedStore.SetPinned(profileName.Trim(), false);

        return JsonSerializer.Serialize(new
        {
            success = result.Success,
            profileName = profileName.Trim(),
            elapsedMs = result.ElapsedMs,
            requiresAdmin = result.PermissionIssue,
            error = result.ErrorMessage
        }, JsonOptions);
    }

    [McpServerTool(Name = "dlss_toggle_indicator"), Description("Enable or disable the NVIDIA on-screen DLSS debug indicator overlay. Requires --allow-write.")]
    public string ToggleIndicator(
        [Description("True to enable the on-screen DLSS indicator, false to disable it.")] bool enabled)
    {
        if (!_options.AllowWrite)
            return WriteBlockedResponse("dlss_toggle_indicator");

        try
        {
            _indicatorService.SetEnabled(enabled);
            return JsonSerializer.Serialize(new
            {
                success = true,
                dlssIndicatorEnabled = _indicatorService.IsEnabled()
            }, JsonOptions);
        }
        catch (Exception ex)
        {
            return JsonSerializer.Serialize(new
            {
                success = false,
                error = ex.Message
            }, JsonOptions);
        }
    }

    private static string WriteBlockedResponse(string toolName) =>
        JsonSerializer.Serialize(new
        {
            success = false,
            error = $"Tool '{toolName}' is disabled because the MCP server is running in read-only mode. Start DLSSVersionToolkit.Mcp with --allow-write to permit driver or registry changes."
        }, JsonOptions);
}
