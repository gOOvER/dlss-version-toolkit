namespace DLSSVersionToolkit.Core.Models;

/// <summary>
/// NVIDIA GPU architecture tier relevant for DLSS feature support.
/// </summary>
public enum GpuArchitectureTier
{
    /// <summary>GPU could not be detected (e.g. NvAPI unavailable). Fail-open so controls stay usable.</summary>
    Unknown = 0,

    /// <summary>Non-RTX GPU (e.g. GTX 10/16 series, GT, legacy Quadro) — no Tensor-core DLSS support.</summary>
    NonRtx = 1,

    /// <summary>RTX 20 series / Quadro RTX (Turing) — DLSS-SR and DLSS-RR supported; no Frame Generation.</summary>
    Turing = 2,

    /// <summary>RTX 30 series / RTX A-series (Ampere) — DLSS-SR and DLSS-RR supported; no Frame Generation.</summary>
    Ampere = 3,

    /// <summary>RTX 40 series / RTX Ada Generation (Ada Lovelace) — SR, RR, and 2x Fixed Frame Generation.</summary>
    AdaLovelace = 4,

    /// <summary>RTX 50 series / RTX PRO Blackwell and newer — full SR, RR, FG, Multi Frame Generation (up to 6x) &amp; Dynamic mode.</summary>
    BlackwellOrNewer = 5,
}

/// <summary>
/// Resolved DLSS quick-preset values tailored to the detected GPU hardware.
/// </summary>
public sealed record QuickPresetValues(
    DlssPreset SrPreset,
    DlssPreset RrPreset,
    DlssPreset FgPreset,
    DlssgMode FgMode,
    int FgMultiplier,
    bool PinProfile,
    string Summary);

/// <summary>
/// Hardware DLSS feature capabilities for the detected primary NVIDIA GPU.
/// </summary>
public sealed record GpuCapabilities(string GpuName, GpuArchitectureTier Tier)
{
    public static GpuCapabilities Unknown { get; } = new("GPU not detected", GpuArchitectureTier.Unknown);

    public bool IsDetected => Tier != GpuArchitectureTier.Unknown;

    /// <summary>DLSS Super Resolution requires RTX 20+ (Turing or newer). Unknown fails open.</summary>
    public bool SupportsSuperResolution => Tier is GpuArchitectureTier.Unknown or >= GpuArchitectureTier.Turing;

    /// <summary>DLSS Ray Reconstruction requires RTX 20+ (Turing or newer). Unknown fails open.</summary>
    public bool SupportsRayReconstruction => Tier is GpuArchitectureTier.Unknown or >= GpuArchitectureTier.Turing;

    /// <summary>DLSS Frame Generation (2x) requires RTX 40+ (Ada Lovelace or newer). Unknown fails open.</summary>
    public bool SupportsFrameGeneration => Tier is GpuArchitectureTier.Unknown or >= GpuArchitectureTier.AdaLovelace;

    /// <summary>DLSS Multi Frame Generation (3x–6x and Dynamic mode) requires RTX 50+ (Blackwell or newer). Unknown fails open.</summary>
    public bool SupportsMultiFrameGeneration => Tier is GpuArchitectureTier.Unknown or >= GpuArchitectureTier.BlackwellOrNewer;

    /// <summary>Maximum supported frame multiplier (6 on RTX 50+, 2 on RTX 40, 0 when FG is unsupported).</summary>
    public int MaxFrameGenMultiplier =>
        SupportsMultiFrameGeneration ? 6 :
        SupportsFrameGeneration ? 2 : 0;

    /// <summary>Compact GPU name without redundant "NVIDIA GeForce " prefix.</summary>
    public string ShortGpuName
    {
        get
        {
            var name = (GpuName ?? "").Trim();
            if (name.StartsWith("NVIDIA GeForce ", StringComparison.OrdinalIgnoreCase))
                name = name["NVIDIA GeForce ".Length..].Trim();
            else if (name.StartsWith("NVIDIA ", StringComparison.OrdinalIgnoreCase))
                name = name["NVIDIA ".Length..].Trim();
            return string.IsNullOrEmpty(name) ? "Unknown GPU" : name;
        }
    }

    /// <summary>Short capability summary shown alongside the GPU name.</summary>
    public string FeatureSummary => Tier switch
    {
        GpuArchitectureTier.BlackwellOrNewer => "SR · RR · FG · MFG (up to 6x)",
        GpuArchitectureTier.AdaLovelace => "SR · RR · FG (2x)",
        GpuArchitectureTier.Ampere or GpuArchitectureTier.Turing => "SR · RR · No FG",
        GpuArchitectureTier.NonRtx => "No DLSS support",
        _ => "Hardware capabilities unknown"
    };

    /// <summary>Single-line badge text for the Dashboard / Game Profiles header.</summary>
    public string BadgeText => IsDetected
        ? $"{ShortGpuName}  ·  {FeatureSummary}"
        : "GPU not detected (NvAPI unavailable)";

    /// <summary>Optional hardware limitation notice for the user, or empty when all features are supported.</summary>
    public string LimitationNote => Tier switch
    {
        GpuArchitectureTier.NonRtx =>
            $"{ShortGpuName}: DLSS requires an NVIDIA RTX GPU (RTX 20 series or newer).",
        GpuArchitectureTier.Turing or GpuArchitectureTier.Ampere =>
            $"{ShortGpuName}: DLSS Frame Generation requires RTX 40+ — FG controls are disabled.",
        GpuArchitectureTier.AdaLovelace =>
            $"{ShortGpuName}: Multi Frame Generation (3x–6x / Dynamic) requires RTX 50+ — capped at Fixed 2x.",
        _ => ""
    };

    /// <summary>DLSSG modes supported by this GPU.</summary>
    public IReadOnlyList<DlssgMode> SupportedFgModes =>
        SupportsMultiFrameGeneration
            ? DlssPresetDisplay.FrameGenModes
            : SupportsFrameGeneration
                ? [DlssgMode.Disabled, DlssgMode.Off, DlssgMode.On, DlssgMode.Auto]
                : [DlssgMode.Disabled];

    /// <summary>Frame Generation multipliers supported by this GPU.</summary>
    public IReadOnlyList<int> SupportedFgMultipliers =>
        SupportsMultiFrameGeneration
            ? DlssPresetDisplay.FrameGenMultipliers
            : [2];

    /// <summary>Recommended default FG mode for this GPU.</summary>
    public DlssgMode RecommendedFgMode =>
        SupportsMultiFrameGeneration ? DlssgMode.Dynamic :
        SupportsFrameGeneration ? DlssgMode.On :
        DlssgMode.Disabled;

    /// <summary>Recommended default FG multiplier for this GPU.</summary>
    public int RecommendedFgMultiplier =>
        SupportsMultiFrameGeneration ? DlssPresetDisplay.FrameGenMultiplierDefault : 2;

    /// <summary>
    /// Builds the hardware-appropriate 'Quality / Path Tracing' quick preset for this GPU.
    /// Uses SR Preset K (official Quality/DLAA default), RR Preset F, and adapts FG to the GPU tier.
    /// </summary>
    public QuickPresetValues BuildQualityQuickPreset()
    {
        if (!SupportsSuperResolution)
        {
            return new QuickPresetValues(
                DlssPreset.Default, DlssPreset.Default, DlssPreset.Default,
                DlssgMode.Disabled, 2, false,
                "SR/RR/FG not supported on this GPU");
        }

        if (SupportsMultiFrameGeneration)
        {
            return new QuickPresetValues(
                DlssPreset.K, DlssPresetDisplay.RayReconstructionDefault, DlssPreset.B,
                DlssgMode.Dynamic, 4, true,
                "SR Preset K · RR Preset F · FG Preset B · Dynamic 4x · Pinned");
        }

        if (SupportsFrameGeneration)
        {
            return new QuickPresetValues(
                DlssPreset.K, DlssPresetDisplay.RayReconstructionDefault, DlssPreset.B,
                DlssgMode.On, 2, true,
                "SR Preset K · RR Preset F · FG Preset B · Fixed 2x · Pinned");
        }

        return new QuickPresetValues(
            DlssPreset.K, DlssPresetDisplay.RayReconstructionDefault, DlssPreset.Default,
            DlssgMode.Disabled, 2, true,
            "SR Preset K · RR Preset F · FG disabled (RTX 40+ required) · Pinned");
    }

    /// <summary>
    /// Builds the hardware-appropriate 'Competitive / Low Latency' quick preset for this GPU.
    /// </summary>
    public QuickPresetValues BuildCompetitiveQuickPreset()
    {
        if (!SupportsSuperResolution)
        {
            return new QuickPresetValues(
                DlssPreset.Default, DlssPreset.Default, DlssPreset.Default,
                DlssgMode.Disabled, 2, false,
                "SR/RR/FG not supported on this GPU");
        }

        var fgMode = SupportsFrameGeneration ? DlssgMode.Off : DlssgMode.Disabled;
        var summary = SupportsFrameGeneration
            ? "SR Preset K · RR Default · FG Off · Pinned"
            : "SR Preset K · RR Default · Pinned";

        return new QuickPresetValues(
            DlssPreset.K, DlssPreset.Default, DlssPreset.Default,
            fgMode, 2, true, summary);
    }

    /// <summary>
    /// Builds the 'NVIDIA Default' quick preset.
    /// </summary>
    public QuickPresetValues BuildDefaultQuickPreset() =>
        new(DlssPreset.Default, DlssPreset.Default, DlssPreset.Default,
            DlssgMode.Disabled, 2, false, "All presets Default · Unpinned");
}
