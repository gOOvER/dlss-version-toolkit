namespace DLSSVersionToolkit.Core.Services;

using System.Text;
using DLSSVersionToolkit.Core.Models;

public enum DiagnosticSeverity
{
    Ok,
    Warning,
    Error
}

public sealed record DiagnosticCheckItem(
    string Name,
    DiagnosticSeverity Severity,
    string Summary,
    string? Remediation = null);

public sealed record SystemDiagnosticsReport(
    DateTime GeneratedAtUtc,
    IReadOnlyList<DiagnosticCheckItem> Checks,
    string AnonymizedMarkdown)
{
    public bool HasErrors => Checks.Any(c => c.Severity == DiagnosticSeverity.Error);
    public bool HasWarnings => Checks.Any(c => c.Severity == DiagnosticSeverity.Warning);
}

/// <summary>
/// Runs a one-click system health check covering NVIDIA driver/GPU availability,
/// NGX write access, locked DLL detection, nvngx_config.txt override activation,
/// NVIDIA App whitelist status, and DRS baseline state. Produces an anonymized
/// Markdown report safe to paste into GitHub issues.
/// </summary>
public sealed class DiagnosticsService
{
    private readonly ISettingsService _settingsService;
    private readonly IPresetOverrideService _presetService;
    private readonly IGpuCapabilityService _gpuService;
    private readonly IWhitelistService _whitelistService;
    private readonly IDlssIndicatorService _indicatorService;
    private readonly PinnedGameProfilesStore _pinnedStore;

    public DiagnosticsService(
        ISettingsService settingsService,
        IPresetOverrideService presetService,
        IGpuCapabilityService gpuService,
        IWhitelistService whitelistService,
        IDlssIndicatorService indicatorService,
        PinnedGameProfilesStore pinnedStore)
    {
        _settingsService = settingsService;
        _presetService = presetService;
        _gpuService = gpuService;
        _whitelistService = whitelistService;
        _indicatorService = indicatorService;
        _pinnedStore = pinnedStore;
    }

    public async Task<SystemDiagnosticsReport> RunAsync(string appVersion, CancellationToken ct = default)
    {
        var checks = new List<DiagnosticCheckItem>();
        var settings = await _settingsService.LoadAsync();

        // 1. GPU & NvAPI
        var gpu = _gpuService.DetectPrimaryGpu();
        var driver = _presetService.GetCurrentDriverVersion();
        checks.Add(gpu.IsDetected
            ? new DiagnosticCheckItem("NVIDIA GPU & Driver", DiagnosticSeverity.Ok,
                $"{gpu.BadgeText} (Driver {driver ?? "unknown"})")
            : new DiagnosticCheckItem("NVIDIA GPU & Driver", DiagnosticSeverity.Warning,
                "NVIDIA GPU or NvAPI not detected.",
                "Ensure an NVIDIA RTX GPU and current GeForce driver are installed."));

        // 2. NGX write root & locked DLL check
        var ngxBase = NgxPathResolver.GetWritableBase(settings.NgxBasePath);
        if (string.IsNullOrEmpty(ngxBase))
        {
            checks.Add(new DiagnosticCheckItem("NGX Write Directory", DiagnosticSeverity.Error,
                "No writable NVIDIA NGX directory found.",
                "Reinstall the NVIDIA driver or verify C:\\ProgramData\\NVIDIA\\NGX exists."));
        }
        else
        {
            var writable = OperationGuard.IsDirectoryWritable(ngxBase);
            checks.Add(writable
                ? new DiagnosticCheckItem("NGX Write Directory", DiagnosticSeverity.Ok,
                    $"Writable ({AnonymizePath(ngxBase)})")
                : new DiagnosticCheckItem("NGX Write Directory", DiagnosticSeverity.Error,
                    $"NGX directory is not writable ({AnonymizePath(ngxBase)}).",
                    "Close running games and verify folder permissions."));

            var locked = FindLockedNgxDlls(ngxBase);
            checks.Add(locked.Count == 0
                ? new DiagnosticCheckItem("NGX DLL Lock Check", DiagnosticSeverity.Ok,
                    "No NGX DLLs are currently locked by a running process.")
                : new DiagnosticCheckItem("NGX DLL Lock Check", DiagnosticSeverity.Warning,
                    $"{locked.Count} DLL(s) currently held open: {string.Join(", ", locked)}",
                    "Close your running game before running Update All or restoring a backup."));

            // 3. nvngx_config.txt override activation
            var cfgPath = Path.Combine(ngxBase, "models", "nvngx_config.txt");
            if (File.Exists(cfgPath))
            {
                var cfgText = await File.ReadAllTextAsync(cfgPath, ct);
                var active = cfgText.Contains("dlss_override", StringComparison.OrdinalIgnoreCase);
                checks.Add(active
                    ? new DiagnosticCheckItem("DLSS Global Override", DiagnosticSeverity.Ok,
                        "Active in nvngx_config.txt.")
                    : new DiagnosticCheckItem("DLSS Global Override", DiagnosticSeverity.Warning,
                        "nvngx_config.txt exists but dlss_override section is not active.",
                        "Run Update All or Setup AnWave to activate the global override."));
            }
            else
            {
                checks.Add(new DiagnosticCheckItem("DLSS Global Override", DiagnosticSeverity.Warning,
                    "nvngx_config.txt not found yet.",
                    "Run Update All to initialize NGX and AnWave."));
            }
        }

        // 4. NVIDIA App whitelist
        var wl = await _whitelistService.DetectStateAsync(ct);
        checks.Add(wl switch
        {
            WhitelistState.Applied => new DiagnosticCheckItem("NVIDIA App Whitelist", DiagnosticSeverity.Ok, "Applied."),
            WhitelistState.NotApplicable => new DiagnosticCheckItem("NVIDIA App Whitelist", DiagnosticSeverity.Ok, "NVIDIA App not installed (not required)."),
            WhitelistState.Unreadable => new DiagnosticCheckItem("NVIDIA App Whitelist", DiagnosticSeverity.Warning,
                "NVIDIA App backend files could not be read.",
                "Close the NVIDIA App or run DLSS Version Toolkit as Administrator."),
            _ => new DiagnosticCheckItem("NVIDIA App Whitelist", DiagnosticSeverity.Warning,
                "Not applied — NVIDIA App may revert DLSS overrides.",
                "Run Update All or Manual Tools → Apply Whitelist.")
        });

        // 5. Global preset & pinned profiles
        var globalPreset = await _presetService.GetCurrentPresetAsync(ct);
        var pins = _pinnedStore.Load();
        checks.Add(globalPreset.Success
            ? new DiagnosticCheckItem("Driver Presets & Pins", DiagnosticSeverity.Ok,
                $"Global SR: {globalPreset.CurrentPreset?.ToString() ?? "Default"} · Pinned games: {pins.PinnedProfiles.Count} ({pins.ProfileSettings.Count} with full snapshots) · Indicator: {(_indicatorService.IsEnabled() ? "On" : "Off")}")
            : new DiagnosticCheckItem("Driver Presets & Pins", DiagnosticSeverity.Warning,
                globalPreset.ErrorMessage ?? "Could not read global DRS preset.",
                "Run as Administrator if driver profile access is blocked."));

        var md = BuildAnonymizedMarkdown(appVersion, checks);
        return new SystemDiagnosticsReport(DateTime.UtcNow, checks, md);
    }

    public static string AnonymizePath(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return "";
        var result = path;
        var replacements = new (string? Prefix, string Token)[]
        {
            (Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "%APPDATA%"),
            (Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "%LOCALAPPDATA%"),
            (Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "%USERPROFILE%"),
            (Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "%ProgramData%"),
        };

        foreach (var (prefix, token) in replacements)
        {
            if (!string.IsNullOrEmpty(prefix) && result.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                return token + result[prefix.Length..];
        }
        return result;
    }

    private static List<string> FindLockedNgxDlls(string ngxBase)
    {
        var locked = new List<string>();
        var releaseDir = Path.Combine(ngxBase, NgxScanner.ReleaseSubPath);
        if (!Directory.Exists(releaseDir)) return locked;

        try
        {
            foreach (var dll in Directory.EnumerateFiles(releaseDir, "nvngx_*.dll", SearchOption.AllDirectories))
            {
                try
                {
                    using var fs = new FileStream(dll, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
                }
                catch (IOException)
                {
                    locked.Add(Path.GetFileName(dll));
                    if (locked.Count >= 6) break;
                }
                catch (UnauthorizedAccessException)
                {
                    // Handled separately by directory writability check.
                }
            }
        }
        catch { }

        return locked;
    }

    private static string BuildAnonymizedMarkdown(string appVersion, IReadOnlyList<DiagnosticCheckItem> checks)
    {
        var sb = new StringBuilder();
        sb.AppendLine($"### DLSS Version Toolkit Diagnostics (v{appVersion})");
        sb.AppendLine($"- **OS:** `{Environment.OSVersion}` · **Runtime:** `.NET {Environment.Version}`");
        sb.AppendLine($"- **UTC:** `{DateTime.UtcNow:yyyy-MM-dd HH:mm:ss}Z`");
        sb.AppendLine();
        foreach (var c in checks)
        {
            var icon = c.Severity switch
            {
                DiagnosticSeverity.Ok => "✅",
                DiagnosticSeverity.Warning => "⚠️",
                _ => "❌"
            };
            sb.AppendLine($"- {icon} **{c.Name}:** {c.Summary}");
            if (!string.IsNullOrWhiteSpace(c.Remediation))
                sb.AppendLine($"  - *Next step:* {c.Remediation}");
        }
        return sb.ToString().TrimEnd();
    }
}
