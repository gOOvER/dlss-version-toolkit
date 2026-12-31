namespace DLSSVersionToolkit.Core.Services;

using DLSSVersionToolkit.Core.Models;

/// <summary>Outcome of attempting to pull newer verified DLLs from NVIDIA's OTA CDN.</summary>
public sealed class OtaSyncResult
{
    public bool Permitted { get; set; }
    public List<string> Updated { get; } = [];
    public List<string> Warnings { get; } = [];
    public bool AnyApplied => Updated.Count > 0;
}

/// <summary>
/// Orchestrates opt-in NVIDIA OTA payload downloads and syncs any strictly newer, verified
/// component DLLs into NGX Release. Keeps the Update All flow in MainViewModel thin and
/// independently testable.
/// </summary>
public sealed class OtaUpdateService
{
    private static readonly (string Component, string DllName)[] OtaComponents =
    [
        ("dlss", "nvngx_dlss.dll"),
        ("dlssg", "nvngx_dlssg.dll"),
        ("dlssd", "nvngx_dlssd.dll"),
        ("deepdvc", "nvngx_deepdvc.dll"),
    ];

    private readonly NvidiaOtaService _otaService;
    private readonly OtaPayloadDownloader _downloader;
    private readonly IUpgradeService _upgradeService;
    private readonly IVersionComparer _versionComparer;

    public OtaUpdateService(
        NvidiaOtaService otaService,
        OtaPayloadDownloader downloader,
        IUpgradeService upgradeService,
        IVersionComparer versionComparer)
    {
        _otaService = otaService;
        _downloader = downloader;
        _upgradeService = upgradeService;
        _versionComparer = versionComparer;
    }

    /// <summary>
    /// Downloads and syncs any OTA component strictly newer than what is currently in
    /// <paramref name="targetReleasePath"/>. Returns immediately without network I/O when
    /// <see cref="OtaPayloadDownloader.IsDownloadPermitted"/> is false.
    /// </summary>
    public async Task<OtaSyncResult> SyncNewerFromOtaAsync(
        AppSettings settings,
        string ngxBasePath,
        string? targetReleasePath,
        CancellationToken ct = default)
    {
        var result = new OtaSyncResult { Permitted = OtaPayloadDownloader.IsDownloadPermitted(settings) };
        if (!result.Permitted || string.IsNullOrWhiteSpace(ngxBasePath))
            return result;

        var stage = Path.Combine(Path.GetTempPath(), $"DLSSVT_ota_sync_{Guid.NewGuid():N}");
        try
        {
            var downloaded = new List<(string DllName, string Version, OtaChannel Channel)>();
            foreach (var (component, dllName) in OtaComponents)
            {
                ct.ThrowIfCancellationRequested();
                var newest = await _otaService.GetNewestAsync(component, settings.IncludePreReleaseChannel, ct)
                    .ConfigureAwait(false);
                if (newest == null || string.IsNullOrWhiteSpace(newest.Version))
                    continue;

                var installed = string.IsNullOrWhiteSpace(targetReleasePath)
                    ? null
                    : DllVersionReader.ReadComponentVersion(targetReleasePath, dllName);
                if (!string.IsNullOrWhiteSpace(installed) && !_versionComparer.IsNewer(newest.Version, installed))
                    continue;

                Directory.CreateDirectory(stage);
                var dest = Path.Combine(stage, dllName);
                var resolvedRoot = _otaService.ResolvedRootFor(newest.Channel);
                var dl = await _downloader.DownloadAsync(
                    component, newest.Version, dest, newest.Channel, settings, ct, resolvedRoot)
                    .ConfigureAwait(false);

                if (dl.Success)
                    downloaded.Add((dllName, newest.Version, newest.Channel));
                else
                    result.Warnings.Add($"{dllName} v{newest.Version}: {dl.Error}");
            }

            if (downloaded.Count == 0)
                return result;

            // UpgradeService.SyncToNGX requires nvngx_dlss.dll in the source folder to resolve binPath.
            // If only companion DLLs (dlssg/dlssd/deepdvc) were newer on OTA, copy the current
            // nvngx_dlss.dll alongside them so KeepInstalled preserves it while companions update.
            var stagedMain = Path.Combine(stage, "nvngx_dlss.dll");
            if (!File.Exists(stagedMain) && !string.IsNullOrWhiteSpace(targetReleasePath))
            {
                var currentMain = DllVersionReader.FindComponentFile(targetReleasePath, "nvngx_dlss.dll");
                if (currentMain != null)
                    OperationGuard.CopyVerified(currentMain, stagedMain);
            }

            if (!File.Exists(stagedMain))
            {
                result.Warnings.Add("OTA sync skipped: could not locate base nvngx_dlss.dll.");
                return result;
            }

            var syncOp = _upgradeService.SyncToNGX(stage, "NvidiaOTA", ngxBasePath);
            if (syncOp.Status == OperationStatus.Completed)
            {
                foreach (var (dllName, version, channel) in downloaded)
                {
                    if (syncOp.FilesCopied.Contains(dllName, StringComparer.OrdinalIgnoreCase))
                        result.Updated.Add($"{dllName} v{version}{(channel == OtaChannel.Staging ? " (staging)" : "")}");
                }
                foreach (var w in syncOp.Warnings)
                    result.Warnings.Add(w);
            }
            else
            {
                result.Warnings.Add($"OTA sync {syncOp.Status}: {syncOp.ErrorMessage}");
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            result.Warnings.Add($"OTA sync failed (non-fatal): {ex.Message}");
        }
        finally
        {
            try { if (Directory.Exists(stage)) Directory.Delete(stage, true); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }

        return result;
    }
}
