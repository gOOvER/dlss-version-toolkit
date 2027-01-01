using DLSSVersionToolkit.Core.Models;
using DLSSVersionToolkit.Core.Services;

namespace DLSSVersionToolkit.Tests;

public class GpuCapabilityServiceTests
{
    [Theory]
    [InlineData("NVIDIA GeForce RTX 5090", null, GpuArchitectureTier.BlackwellOrNewer)]
    [InlineData("NVIDIA GeForce RTX 5070 Ti", null, GpuArchitectureTier.BlackwellOrNewer)]
    [InlineData("NVIDIA GeForce RTX 5060 Laptop GPU", null, GpuArchitectureTier.BlackwellOrNewer)]
    [InlineData("NVIDIA GeForce RTX 6090", null, GpuArchitectureTier.BlackwellOrNewer)]
    [InlineData("NVIDIA RTX PRO 6000 Blackwell Workstation Edition", null, GpuArchitectureTier.BlackwellOrNewer)]
    [InlineData("NVIDIA GeForce RTX 4090", null, GpuArchitectureTier.AdaLovelace)]
    [InlineData("NVIDIA GeForce RTX 4070 SUPER", null, GpuArchitectureTier.AdaLovelace)]
    [InlineData("NVIDIA RTX 6000 Ada Generation", null, GpuArchitectureTier.AdaLovelace)]
    [InlineData("NVIDIA RTX 2000 Ada Generation", null, GpuArchitectureTier.AdaLovelace)]
    [InlineData("NVIDIA GeForce RTX 3080 Ti", null, GpuArchitectureTier.Ampere)]
    [InlineData("NVIDIA RTX A6000", null, GpuArchitectureTier.Ampere)]
    [InlineData("NVIDIA GeForce RTX 2080 Ti", null, GpuArchitectureTier.Turing)]
    [InlineData("Quadro RTX 5000", null, GpuArchitectureTier.Turing)]
    [InlineData("NVIDIA TITAN RTX", null, GpuArchitectureTier.Turing)]
    [InlineData("NVIDIA GeForce GTX 1660 Ti", "TU116", GpuArchitectureTier.NonRtx)]
    [InlineData("NVIDIA GeForce GTX 1080 Ti", "GP102", GpuArchitectureTier.NonRtx)]
    [InlineData("NVIDIA GeForce MX450", null, GpuArchitectureTier.NonRtx)]
    [InlineData("Unknown Board", "GB202", GpuArchitectureTier.BlackwellOrNewer)]
    [InlineData("Unknown Board", "AD102", GpuArchitectureTier.AdaLovelace)]
    [InlineData("Unknown Board", "GA102", GpuArchitectureTier.Ampere)]
    [InlineData("Unknown Board", "TU102", GpuArchitectureTier.Turing)]
    [InlineData("Unknown Board", "GP104", GpuArchitectureTier.NonRtx)]
    [InlineData(null, null, GpuArchitectureTier.Unknown)]
    [InlineData("", "", GpuArchitectureTier.Unknown)]
    public void Classify_MapsGpuNamesAndArchitecturesToCorrectTier(
        string? name, string? arch, GpuArchitectureTier expected)
    {
        var caps = GpuCapabilityService.Classify(name, arch);
        Assert.Equal(expected, caps.Tier);
    }

    [Fact]
    public void Blackwell_SupportsAllFeaturesIncludingMfgAndDynamic()
    {
        var caps = GpuCapabilityService.Classify("NVIDIA GeForce RTX 5080");

        Assert.True(caps.SupportsSuperResolution);
        Assert.True(caps.SupportsRayReconstruction);
        Assert.True(caps.SupportsFrameGeneration);
        Assert.True(caps.SupportsMultiFrameGeneration);
        Assert.Equal(6, caps.MaxFrameGenMultiplier);
        Assert.Contains(DlssgMode.Dynamic, caps.SupportedFgModes);
        Assert.Equal([2, 3, 4, 5, 6], caps.SupportedFgMultipliers);
        Assert.Empty(caps.LimitationNote);

        var quality = caps.BuildQualityQuickPreset();
        Assert.Equal(DlssPreset.K, quality.SrPreset);
        Assert.Equal(DlssPresetDisplay.RayReconstructionDefault, quality.RrPreset);
        Assert.Equal(DlssPreset.B, quality.FgPreset);
        Assert.Equal(DlssgMode.Dynamic, quality.FgMode);
        Assert.Equal(4, quality.FgMultiplier);
        Assert.True(quality.PinProfile);
    }

    [Fact]
    public void AdaLovelace_CapsFrameGenerationAtFixed2x()
    {
        var caps = GpuCapabilityService.Classify("NVIDIA GeForce RTX 4090");

        Assert.True(caps.SupportsSuperResolution);
        Assert.True(caps.SupportsRayReconstruction);
        Assert.True(caps.SupportsFrameGeneration);
        Assert.False(caps.SupportsMultiFrameGeneration);
        Assert.Equal(2, caps.MaxFrameGenMultiplier);
        Assert.DoesNotContain(DlssgMode.Dynamic, caps.SupportedFgModes);
        Assert.Contains(DlssgMode.On, caps.SupportedFgModes);
        Assert.Equal([2], caps.SupportedFgMultipliers);
        Assert.Contains("RTX 50+", caps.LimitationNote);

        var quality = caps.BuildQualityQuickPreset();
        Assert.Equal(DlssPreset.K, quality.SrPreset);
        Assert.Equal(DlssPresetDisplay.RayReconstructionDefault, quality.RrPreset);
        Assert.Equal(DlssPreset.B, quality.FgPreset);
        Assert.Equal(DlssgMode.On, quality.FgMode);
        Assert.Equal(2, quality.FgMultiplier);
        Assert.True(quality.PinProfile);

        var comp = caps.BuildCompetitiveQuickPreset();
        Assert.Equal(DlssPreset.K, comp.SrPreset);
        Assert.Equal(DlssgMode.Off, comp.FgMode);
    }

    [Fact]
    public void AmpereAndTuring_DisableFrameGenerationControlsAndQuickPresetFg()
    {
        foreach (var name in new[] { "NVIDIA GeForce RTX 3080", "NVIDIA GeForce RTX 2070 SUPER" })
        {
            var caps = GpuCapabilityService.Classify(name);

            Assert.True(caps.SupportsSuperResolution);
            Assert.True(caps.SupportsRayReconstruction);
            Assert.False(caps.SupportsFrameGeneration);
            Assert.False(caps.SupportsMultiFrameGeneration);
            Assert.Equal(0, caps.MaxFrameGenMultiplier);
            Assert.Equal([DlssgMode.Disabled], caps.SupportedFgModes);
            Assert.Contains("RTX 40+", caps.LimitationNote);

            var quality = caps.BuildQualityQuickPreset();
            Assert.Equal(DlssPreset.K, quality.SrPreset);
            Assert.Equal(DlssPresetDisplay.RayReconstructionDefault, quality.RrPreset);
            Assert.Equal(DlssPreset.Default, quality.FgPreset);
            Assert.Equal(DlssgMode.Disabled, quality.FgMode);
            Assert.True(quality.PinProfile);

            var comp = caps.BuildCompetitiveQuickPreset();
            Assert.Equal(DlssPreset.K, comp.SrPreset);
            Assert.Equal(DlssgMode.Disabled, comp.FgMode);
        }
    }

    [Fact]
    public void NonRtx_DisablesAllDlssFeatures()
    {
        var caps = GpuCapabilityService.Classify("NVIDIA GeForce GTX 1660 Ti", "TU116");

        Assert.False(caps.SupportsSuperResolution);
        Assert.False(caps.SupportsRayReconstruction);
        Assert.False(caps.SupportsFrameGeneration);
        Assert.False(caps.SupportsMultiFrameGeneration);
        Assert.Contains("RTX", caps.LimitationNote);

        var quality = caps.BuildQualityQuickPreset();
        Assert.Equal(DlssPreset.Default, quality.SrPreset);
        Assert.Equal(DlssPreset.Default, quality.RrPreset);
        Assert.Equal(DlssPreset.Default, quality.FgPreset);
        Assert.Equal(DlssgMode.Disabled, quality.FgMode);
        Assert.False(quality.PinProfile);
    }

    [Fact]
    public void UnknownGpu_FailsOpenSoControlsRemainUsable()
    {
        var caps = GpuCapabilities.Unknown;

        Assert.False(caps.IsDetected);
        Assert.True(caps.SupportsSuperResolution);
        Assert.True(caps.SupportsRayReconstruction);
        Assert.True(caps.SupportsFrameGeneration);
        Assert.True(caps.SupportsMultiFrameGeneration);
        Assert.Empty(caps.LimitationNote);
    }
}
