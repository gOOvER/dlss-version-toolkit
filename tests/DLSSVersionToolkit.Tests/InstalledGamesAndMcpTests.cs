namespace DLSSVersionToolkit.Tests;

using System.Text.Json;
using DLSSVersionToolkit.Core.Models;
using DLSSVersionToolkit.Core.Services;
using DLSSVersionToolkit.Mcp;

public class InstalledGamesAndMcpTests
{
    [Fact]
    public void InstalledGamesDetector_ScansSteamEpicAndNvidiaApp()
    {
        var temp = Directory.CreateTempSubdirectory("dlss_installed_games_");
        try
        {
            // Steam mock
            var steamRoot = Path.Combine(temp.FullName, "Steam");
            var steamApps = Path.Combine(steamRoot, "steamapps");
            Directory.CreateDirectory(steamApps);
            File.WriteAllText(Path.Combine(steamApps, "appmanifest_1091500.acf"), """
                "AppState"
                {
                    "appid" "1091500"
                    "name"  "Cyberpunk 2077"
                }
                """);

            // Epic mock
            var epicDir = Path.Combine(temp.FullName, "EpicManifests");
            Directory.CreateDirectory(epicDir);
            File.WriteAllText(Path.Combine(epicDir, "alanwake2.item"), """
                {
                  "DisplayName": "Alan Wake 2",
                  "LaunchExecutable": "AlanWake2.exe"
                }
                """);

            // NVIDIA App ApplicationStorage.json mock
            var nvJson = Path.Combine(temp.FullName, "ApplicationStorage.json");
            File.WriteAllText(nvJson, """
                {
                  "Applications": [
                    {
                      "Application": {
                        "DisplayName": "Star Citizen",
                        "Executable": "StarCitizen.exe"
                      }
                    }
                  ]
                }
                """);

            var snapshot = new InstalledGamesSnapshot();
            InstalledGamesDetector.ScanSteamRoot(steamRoot, snapshot);
            InstalledGamesDetector.ScanEpicManifests(epicDir, snapshot);
            InstalledGamesDetector.ScanNvidiaAppStorage(nvJson, snapshot);

            Assert.True(snapshot.IsInstalled("Cyberpunk 2077"));
            Assert.True(snapshot.IsInstalled("Alan Wake 2"));
            Assert.True(snapshot.IsInstalled("Squadron 42 - Star Citizen"));
            Assert.True(snapshot.IsInstalled("Unknown Profile Name", ["StarCitizen.exe"]));
            Assert.True(snapshot.IsInstalled("Other Name", ["C:\\Games\\AW2\\AlanWake2.exe"]));
            Assert.False(snapshot.IsInstalled("Uninstalled Game XYZ", ["notinstalled.exe"]));
        }
        finally
        {
            temp.Delete(true);
        }
    }

    [Fact]
    public void InstalledGamesDetector_ScansXboxGamesAndGameFolderDllsReadOnly()
    {
        var temp = Directory.CreateTempSubdirectory("dlss_xbox_scan_");
        try
        {
            var xboxRoot = Path.Combine(temp.FullName, "XboxGames");
            var gameContent = Path.Combine(xboxRoot, "Starfield", "Content");
            var binDir = Path.Combine(gameContent, "Binaries");
            Directory.CreateDirectory(binDir);
            File.WriteAllText(Path.Combine(binDir, "nvngx_dlss.dll"), "not-a-real-pe");

            var snapshot = new InstalledGamesSnapshot();
            InstalledGamesDetector.ScanXboxGamesDirectory(xboxRoot, snapshot);

            Assert.True(snapshot.IsInstalled("Starfield"));
            var dir = snapshot.FindInstallDirectory("Starfield");
            Assert.Equal(gameContent, dir);

            var dlls = InstalledGamesDetector.ScanGameFolderDlssDlls(dir!);
            var entry = Assert.Single(dlls);
            Assert.Equal("nvngx_dlss.dll", entry.FileName);
            Assert.Equal("Unknown", entry.Version);
        }
        finally
        {
            temp.Delete(true);
        }
    }

    [Fact]
    public void PinnedGameProfilesStore_PersistsAndClearsPresetSnapshots()
    {
        var temp = Directory.CreateTempSubdirectory("dlss_pins_snap_");
        try
        {
            var store = new PinnedGameProfilesStore(temp.FullName);
            var snap = PinnedGamePresetSnapshot.FromValues(
                DlssPreset.M, DlssPreset.F, DlssPreset.B, DlssgMode.Dynamic, 4, DlssSrScalingMode.ForceDlaa);

            Assert.True(store.SetPinned("Squadron 42 - Star Citizen", true, snap));
            Assert.True(store.TryGetProfileSnapshot("Squadron 42 - Star Citizen", out var loaded));
            Assert.NotNull(loaded);

            var parsed = loaded!.ToParsedValues();
            Assert.Equal(DlssPreset.M, parsed.Sr);
            Assert.Equal(DlssPreset.F, parsed.Rr);
            Assert.Equal(DlssPreset.B, parsed.Fg);
            Assert.Equal(DlssgMode.Dynamic, parsed.Mode);
            Assert.Equal(4, parsed.Multiplier);
            Assert.Equal(DlssSrScalingMode.ForceDlaa, parsed.SrScaling);

            Assert.True(store.SetPinned("Squadron 42 - Star Citizen", false));
            Assert.False(store.TryGetProfileSnapshot("Squadron 42 - Star Citizen", out _));
        }
        finally
        {
            temp.Delete(true);
        }
    }

    [Fact]
    public async Task DiagnosticsService_RunsAndAnonymizesPaths()
    {
        var userProfile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        if (!string.IsNullOrEmpty(userProfile))
        {
            var anonymized = DiagnosticsService.AnonymizePath(Path.Combine(userProfile, "Games", "Test"));
            Assert.StartsWith("%USERPROFILE%", anonymized, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain(userProfile, anonymized, StringComparison.OrdinalIgnoreCase);
        }

        Assert.Contains(DlssPresetSettingIds.SR_OVERRIDE_DLAA_MODE, DrsBaselineStore.ManagedSettingIds);
        Assert.Contains(DlssPresetSettingIds.SR_OVERRIDE_SCALING_RATIO, DrsBaselineStore.ManagedSettingIds);
        Assert.Contains("DLAA", DlssSrScalingDisplay.GetLabel(DlssSrScalingMode.ForceDlaa));

        var tempAppData = Path.Combine(Path.GetTempPath(), "dlss_diag_test_" + Guid.NewGuid().ToString("N"));
        var svc = new DiagnosticsService(
            new FakeSettingsService(),
            new FakePresetService(),
            new FakeGpuService(),
            new FakeWhitelistService(),
            new FakeIndicatorService(),
            new PinnedGameProfilesStore(tempAppData));

        var report = await svc.RunAsync("0.84");
        Assert.NotEmpty(report.Checks);
        Assert.Contains("DLSS Version Toolkit Diagnostics (v0.84)", report.AnonymizedMarkdown);
        Assert.Contains("RTX 5090", report.AnonymizedMarkdown);
    }

    [Fact]
    public async Task McpTools_ReadOnlyByDefault_BlocksWriteOperations()
    {
        var tools = CreateTools(allowWrite: false, out var indicator);

        var setRes = JsonDocument.Parse(await tools.SetGameProfileAsync("Cyberpunk 2077", "L"));
        Assert.False(setRes.RootElement.GetProperty("success").GetBoolean());
        Assert.Contains("read-only", setRes.RootElement.GetProperty("error").GetString(), StringComparison.OrdinalIgnoreCase);

        var resetRes = JsonDocument.Parse(await tools.ResetGameProfileAsync("Cyberpunk 2077"));
        Assert.False(resetRes.RootElement.GetProperty("success").GetBoolean());
        Assert.Contains("read-only", resetRes.RootElement.GetProperty("error").GetString(), StringComparison.OrdinalIgnoreCase);

        var indRes = JsonDocument.Parse(tools.ToggleIndicator(true));
        Assert.False(indRes.RootElement.GetProperty("success").GetBoolean());
        Assert.False(indicator.Enabled);
    }

    [Fact]
    public async Task McpTools_AllowWrite_ValidatesInputsAndAppliesIndicator()
    {
        var tools = CreateTools(allowWrite: true, out var indicator);

        var invalidPreset = JsonDocument.Parse(await tools.SetGameProfileAsync("Cyberpunk 2077", srPreset: "NOT_A_PRESET"));
        Assert.False(invalidPreset.RootElement.GetProperty("success").GetBoolean());
        Assert.Contains("Invalid preset", invalidPreset.RootElement.GetProperty("error").GetString());

        var invalidMode = JsonDocument.Parse(await tools.SetGameProfileAsync("Cyberpunk 2077", srPreset: "L", fgMode: "Turbo99"));
        Assert.False(invalidMode.RootElement.GetProperty("success").GetBoolean());
        Assert.Contains("Invalid fgMode", invalidMode.RootElement.GetProperty("error").GetString());

        var indOn = JsonDocument.Parse(tools.ToggleIndicator(true));
        Assert.True(indOn.RootElement.GetProperty("success").GetBoolean());
        Assert.True(indOn.RootElement.GetProperty("dlssIndicatorEnabled").GetBoolean());
        Assert.True(indicator.Enabled);

        var gpuJson = JsonDocument.Parse(tools.GetGpuInfo());
        Assert.True(gpuJson.RootElement.GetProperty("detected").GetBoolean());
        Assert.Equal("NVIDIA GeForce RTX 5090", gpuJson.RootElement.GetProperty("gpuName").GetString());
        Assert.Equal(6, gpuJson.RootElement.GetProperty("maxFrameGenMultiplier").GetInt32());
    }

    private static DlssToolkitMcpTools CreateTools(bool allowWrite, out FakeIndicatorService indicator)
    {
        var tempAppData = Path.Combine(Path.GetTempPath(), "dlss_mcp_test_" + Guid.NewGuid().ToString("N"));
        indicator = new FakeIndicatorService();
        return new DlssToolkitMcpTools(
            new McpServerOptions { AllowWrite = allowWrite },
            new FakeSettingsService(),
            new FakeScanService(),
            new FakePresetService(),
            new FakeGpuService(),
            new FakeWhitelistService(),
            indicator,
            new PinnedGameProfilesStore(tempAppData),
            new NvidiaOtaService(),
            new DlssDownloadService(),
            new StreamlineDownloadService());
    }

    private sealed class FakeSettingsService : ISettingsService
    {
        private AppSettings _s = new();
        public Task<AppSettings> LoadAsync() => Task.FromResult(_s);
        public Task SaveAsync(AppSettings settings) { _s = settings; return Task.CompletedTask; }
        public AppSettings GetCached() => _s;
    }

    private sealed class FakeScanService : IScanService
    {
        public Task<ScanResult> ScanAllAsync(string? ngxBasePath = null, string? anWavePath = null, string? streamlinePath = null)
            => Task.FromResult(new ScanResult());
    }

    private sealed class FakePresetService : IPresetOverrideService
    {
        public bool IsAvailable => true;
        public bool DrsBaselineTrusted => true;
        public void EnsureDrsBaseline(bool trusted) { }
        public Task<PresetOverrideResult> GetCurrentPresetAsync(CancellationToken ct = default)
            => Task.FromResult(new PresetOverrideResult(true, DlssPreset.L, null));
        public Task<PresetOverrideResult> ApplyPresetAsync(DlssPreset preset, PresetApplyOptions? options = null, IProgress<(int Done, int Total)>? progress = null, CancellationToken ct = default)
            => Task.FromResult(new PresetOverrideResult(true, preset, null));
        public Task<PresetOverrideResult> RebuildProfileIndexAsync(CancellationToken ct = default)
            => Task.FromResult(new PresetOverrideResult(true, null, null));
        public Task<PresetOverrideResult> RestoreBaselineAsync(IProgress<(int Done, int Total)>? progress = null, CancellationToken ct = default)
            => Task.FromResult(new PresetOverrideResult(true, null, null));
    }

    private sealed class FakeGpuService : IGpuCapabilityService
    {
        public GpuCapabilities DetectPrimaryGpu() => new("NVIDIA GeForce RTX 5090", GpuArchitectureTier.BlackwellOrNewer);
    }

    private sealed class FakeWhitelistService : IWhitelistService
    {
        public bool IsAvailable => true;
        public Task<WhitelistResult> ApplyWhitelistAsync(CancellationToken ct = default)
            => Task.FromResult(new WhitelistResult(true, 0, null, [], false));
        public Task<WhitelistState> DetectStateAsync(CancellationToken ct = default)
            => Task.FromResult(WhitelistState.Applied);
        public Task<(bool Success, string? ErrorMessage)> RestartNvidiaServicesAsync(CancellationToken ct = default)
            => Task.FromResult((true, (string?)null));
        public Task<WhitelistResult> UnlockUnsupportedGamesAsync(CancellationToken ct = default)
            => Task.FromResult(new WhitelistResult(true, 0, null, [], false));
    }

    private sealed class FakeIndicatorService : IDlssIndicatorService
    {
        public bool Enabled { get; private set; }
        public int? GetRawValue() => Enabled ? 1024 : null;
        public bool TryGetRawValue(out int? value) { value = Enabled ? 1024 : null; return true; }
        public bool IsEnabled() => Enabled;
        public void SetRawValue(int? value) => Enabled = value == 1024;
        public void SetEnabled(bool enabled) => Enabled = enabled;
    }
}
