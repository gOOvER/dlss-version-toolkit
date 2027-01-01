using System.IO;
using DLSSVersionToolkit.Core.Models;
using DLSSVersionToolkit.Core.Services;
using DLSSVersionToolkit.ViewModels;

namespace DLSSVersionToolkit.Wpf.Tests;

public class MainViewModelTests : IDisposable
{
    private readonly string _tempDir = Directory.CreateTempSubdirectory().FullName;
    public void Dispose()
    {
        try { Directory.Delete(_tempDir, true); } catch { }
    }

    private sealed class StubGpuService(GpuCapabilities caps) : IGpuCapabilityService
    {
        public GpuCapabilities DetectPrimaryGpu() => caps;
    }

    private sealed class StubIndicatorService : IDlssIndicatorService
    {
        public bool IsEnabled() => false;
        public void SetEnabled(bool enabled) { }
        public int? GetRawValue() => null;
        public bool TryGetRawValue(out int? value) { value = null; return true; }
        public void SetRawValue(int? value) { }
    }

    private sealed class StubPresetOverrideService : IPresetOverrideService
    {
        public bool IsAvailable => false;
        public bool DrsBaselineTrusted => true;
        public void EnsureDrsBaseline(bool trusted) { }
        public Task<PresetOverrideResult> GetCurrentPresetAsync(CancellationToken ct = default) =>
            Task.FromResult(new PresetOverrideResult(false, null, "stub"));
        public Task<PresetOverrideResult> ApplyPresetAsync(DlssPreset preset, PresetApplyOptions? options = null, IProgress<(int Done, int Total)>? progress = null, CancellationToken ct = default) =>
            Task.FromResult(new PresetOverrideResult(true, preset, null));
        public Task<PresetOverrideResult> RebuildProfileIndexAsync(CancellationToken ct = default) =>
            Task.FromResult(new PresetOverrideResult(true, null, null));
        public Task<PresetOverrideResult> RestoreBaselineAsync(IProgress<(int Done, int Total)>? progress = null, CancellationToken ct = default) =>
            Task.FromResult(new PresetOverrideResult(true, DlssPreset.Default, null));
    }

    private MainViewModel CreateVm(GpuCapabilities caps)
    {
        var settings = new SettingsService(_tempDir);
        var comparer = new VersionComparer();
        var ngxScanner = new NgxScanner(new NgxConfigParser());
        var backup = new BackupService();
        var manifest = new OverrideManifestService(comparer, Path.Combine(_tempDir, "overrides.json"));
        var scan = new ScanService(ngxScanner, new GlobalScanner(), new StreamlineScanner(), comparer, settings, overrides: manifest);
        var upgrade = new UpgradeService(ngxScanner, backup, comparer);

        return new MainViewModel(
            scan,
            upgrade,
            new ExportService(),
            settings,
            backup,
            new DlssDownloadService(),
            new StreamlineDownloadService(),
            new AnWaveAutoService(),
            new StubIndicatorService(),
            new WhitelistService(),
            new StubPresetOverrideService(),
            comparer,
            new LocalDllImportService(manifest),
            manifest,
            new StubGpuService(caps));
    }

    [Fact]
    public async Task BlackwellGpu_EnablesFullMfgAndQualityQuickPresetUsesDynamic4x()
    {
        var vm = CreateVm(GpuCapabilityService.Classify("NVIDIA GeForce RTX 5090"));
        await vm.DetectCurrentPresetForTestAsync();

        Assert.True(vm.CanConfigureSrRr);
        Assert.True(vm.CanConfigureFg);
        Assert.False(vm.HasGpuLimitationNote);
        Assert.Contains(DlssgMode.Dynamic, vm.AvailableFgModes);
        Assert.Equal([2, 3, 4, 5, 6], vm.AvailableFgMultipliers);

        vm.ApplyQuickPresetQualityCommand.Execute(null);
        Assert.Equal(DlssPreset.K, vm.GameSrPreset);
        Assert.Equal(DlssPresetDisplay.RayReconstructionDefault, vm.GameRrPreset);
        Assert.Equal(DlssPreset.B, vm.GameFgPreset);
        Assert.Equal(DlssgMode.Dynamic, vm.GameFgMode);
        Assert.Equal(4, vm.GameFgMultiplier);
        Assert.True(vm.GameProfilePinned);
    }

    [Fact]
    public async Task AdaLovelaceGpu_ClampsFgToFixed2xAndAdaptsQualityQuickPreset()
    {
        var vm = CreateVm(GpuCapabilityService.Classify("NVIDIA GeForce RTX 4090"));
        await vm.DetectCurrentPresetForTestAsync();

        Assert.True(vm.CanConfigureSrRr);
        Assert.True(vm.CanConfigureFg);
        Assert.True(vm.HasGpuLimitationNote);
        Assert.DoesNotContain(DlssgMode.Dynamic, vm.AvailableFgModes);
        Assert.Equal([2], vm.AvailableFgMultipliers);
        Assert.Equal(DlssgMode.On, vm.SelectedFgMode);
        Assert.Equal(2, vm.SelectedFgMultiplier);

        vm.ApplyQuickPresetQualityCommand.Execute(null);
        Assert.Equal(DlssPreset.K, vm.GameSrPreset);
        Assert.Equal(DlssPreset.B, vm.GameFgPreset);
        Assert.Equal(DlssgMode.On, vm.GameFgMode);
        Assert.Equal(2, vm.GameFgMultiplier);
    }

    [Fact]
    public async Task AmpereGpu_DisablesFgControlsAndCompetitivePresetLeavesFgDisabled()
    {
        var vm = CreateVm(GpuCapabilityService.Classify("NVIDIA GeForce RTX 3080"));
        await vm.DetectCurrentPresetForTestAsync();

        Assert.True(vm.CanConfigureSrRr);
        Assert.False(vm.CanConfigureFg);
        Assert.False(vm.FgMultiplierEnabled);
        Assert.False(vm.GameCanConfigureFg);
        Assert.True(vm.HasGpuLimitationNote);

        vm.ApplyQuickPresetQualityCommand.Execute(null);
        Assert.Equal(DlssPreset.K, vm.GameSrPreset);
        Assert.Equal(DlssPreset.Default, vm.GameFgPreset);
        Assert.Equal(DlssgMode.Disabled, vm.GameFgMode);

        vm.ApplyQuickPresetCompetitiveCommand.Execute(null);
        Assert.Equal(DlssPreset.K, vm.GameSrPreset);
        Assert.Equal(DlssgMode.Disabled, vm.GameFgMode);
    }

    [Fact]
    public async Task NonRtxGpu_DisablesAllDlssControlsAndStockPresetResetsState()
    {
        var vm = CreateVm(GpuCapabilityService.Classify("NVIDIA GeForce GTX 1660 Ti", "TU116"));
        await vm.DetectCurrentPresetForTestAsync();

        Assert.False(vm.CanConfigureSrRr);
        Assert.False(vm.CanConfigureFg);
        Assert.False(vm.GameCanConfigureSrRr);
        Assert.False(vm.GameCanConfigureFg);
        Assert.True(vm.HasGpuLimitationNote);

        vm.ApplyQuickPresetStockCommand.Execute(null);
        Assert.Equal(DlssPreset.Default, vm.GameSrPreset);
        Assert.Equal(DlssPreset.Default, vm.GameRrPreset);
        Assert.Equal(DlssPreset.Default, vm.GameFgPreset);
        Assert.Equal(DlssgMode.Disabled, vm.GameFgMode);
        Assert.False(vm.GameProfilePinned);
    }
}
