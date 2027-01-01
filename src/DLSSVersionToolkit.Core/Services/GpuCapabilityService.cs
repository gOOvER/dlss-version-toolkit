using System.Diagnostics;
using System.Text.RegularExpressions;
using DLSSVersionToolkit.Core.Models;
using NvAPIWrapper;
using NvAPIWrapper.GPU;

namespace DLSSVersionToolkit.Core.Services;

public interface IGpuCapabilityService
{
    /// <summary>
    /// Probes the installed NVIDIA GPUs via NvAPI and returns the DLSS hardware capabilities
    /// of the highest-tier NVIDIA GPU found. Never throws; returns <see cref="GpuCapabilities.Unknown"/>
    /// when NvAPI is unavailable or no NVIDIA GPU is present.
    /// </summary>
    GpuCapabilities DetectPrimaryGpu();
}

/// <summary>
/// Detects installed NVIDIA GPU hardware via NvAPI and classifies its DLSS feature tier
/// (SR/RR, Frame Generation 2x, Multi Frame Generation 3x–6x / Dynamic).
/// </summary>
public sealed partial class GpuCapabilityService : IGpuCapabilityService
{
    [GeneratedRegex(@"\bRTX\s*(?<series>[2-9]\d{3})\b", RegexOptions.IgnoreCase)]
    private static partial Regex ConsumerRtxRegex();

    [GeneratedRegex(@"\bRTX\s*A\d{3,4}\b", RegexOptions.IgnoreCase)]
    private static partial Regex AmpereWorkstationRegex();

    [GeneratedRegex(@"\b(GTX|GT\s+\d|MX\d{3}|Quadro\s+[PMK]\d|Tesla\s+[PKMV]\d)\b", RegexOptions.IgnoreCase)]
    private static partial Regex NonRtxRegex();

    [GeneratedRegex(@"^(?<prefix>GB|AD|GA|TU|GP|GM|GK)\d+", RegexOptions.IgnoreCase)]
    private static partial Regex ArchShortNameRegex();

    public GpuCapabilities DetectPrimaryGpu()
    {
        try
        {
            NVIDIA.Initialize();
            var gpus = PhysicalGPU.GetPhysicalGPUs();
            if (gpus == null || gpus.Length == 0)
                return GpuCapabilities.Unknown;

            GpuCapabilities? best = null;
            foreach (var gpu in gpus)
            {
                string? name = null;
                string? archShortName = null;
                try { name = gpu.FullName; } catch { /* ignore individual GPU query failures */ }
                try { archShortName = gpu.ArchitectInformation?.ShortName; } catch { /* newer GPUs may not map in older wrapper enums */ }

                var caps = Classify(name, archShortName);
                if (best == null || caps.Tier > best.Tier)
                    best = caps;
            }

            return best ?? GpuCapabilities.Unknown;
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"GpuCapabilityService.DetectPrimaryGpu failed (non-fatal): {ex.Message}");
            return GpuCapabilities.Unknown;
        }
    }

    /// <summary>
    /// Classifies an NVIDIA GPU name (and optional NvAPI architecture short name such as "AD102", "GB202")
    /// into its DLSS hardware capability tier. Pure and deterministic for unit testing.
    /// </summary>
    public static GpuCapabilities Classify(string? gpuName, string? archShortName = null)
    {
        var name = (gpuName ?? "").Trim();
        var arch = (archShortName ?? "").Trim();

        if (string.IsNullOrEmpty(name) && string.IsNullOrEmpty(arch))
            return GpuCapabilities.Unknown;

        var displayName = string.IsNullOrEmpty(name) ? arch : name;

        // 1. Explicit non-RTX GPUs first (e.g. GTX 1660 Ti uses Turing TU116 silicon without Tensor cores).
        if (!string.IsNullOrEmpty(name) && NonRtxRegex().IsMatch(name))
            return new GpuCapabilities(displayName, GpuArchitectureTier.NonRtx);

        // 2. Workstation / explicit architecture naming BEFORE numeric consumer series
        //    (e.g. "Quadro RTX 5000" is Turing, "RTX 6000 Ada Generation" is Ada — not RTX 50/60 Blackwell).
        if (!string.IsNullOrEmpty(name))
        {
            if (name.Contains("Blackwell", StringComparison.OrdinalIgnoreCase) ||
                name.Contains("RTX PRO", StringComparison.OrdinalIgnoreCase))
                return new GpuCapabilities(displayName, GpuArchitectureTier.BlackwellOrNewer);

            if (name.Contains("Ada", StringComparison.OrdinalIgnoreCase) &&
                name.Contains("RTX", StringComparison.OrdinalIgnoreCase))
                return new GpuCapabilities(displayName, GpuArchitectureTier.AdaLovelace);

            if (name.Contains("Quadro RTX", StringComparison.OrdinalIgnoreCase) ||
                name.Contains("TITAN RTX", StringComparison.OrdinalIgnoreCase))
                return new GpuCapabilities(displayName, GpuArchitectureTier.Turing);

            if (AmpereWorkstationRegex().IsMatch(name))
                return new GpuCapabilities(displayName, GpuArchitectureTier.Ampere);

            // 3. Consumer / Laptop GeForce RTX series by model number (RTX 20xx / 30xx / 40xx / 50xx / 60xx+).
            var rtxMatch = ConsumerRtxRegex().Match(name);
            if (rtxMatch.Success && int.TryParse(rtxMatch.Groups["series"].Value, out var series))
            {
                var tier = series switch
                {
                    >= 5000 => GpuArchitectureTier.BlackwellOrNewer,
                    >= 4000 => GpuArchitectureTier.AdaLovelace,
                    >= 3000 => GpuArchitectureTier.Ampere,
                    >= 2000 => GpuArchitectureTier.Turing,
                    _ => GpuArchitectureTier.Unknown,
                };
                if (tier != GpuArchitectureTier.Unknown)
                    return new GpuCapabilities(displayName, tier);
            }
        }

        // 4. Fallback to NvAPI architecture short name (GB202, AD102, GA102, TU102, GP102, ...).
        if (!string.IsNullOrEmpty(arch))
        {
            var archMatch = ArchShortNameRegex().Match(arch);
            if (archMatch.Success)
            {
                var tier = archMatch.Groups["prefix"].Value.ToUpperInvariant() switch
                {
                    "GB" => GpuArchitectureTier.BlackwellOrNewer,
                    "AD" => GpuArchitectureTier.AdaLovelace,
                    "GA" => GpuArchitectureTier.Ampere,
                    "TU" => GpuArchitectureTier.Turing,
                    "GP" or "GM" or "GK" => GpuArchitectureTier.NonRtx,
                    _ => GpuArchitectureTier.Unknown,
                };
                if (tier != GpuArchitectureTier.Unknown)
                    return new GpuCapabilities(displayName, tier);
            }
        }

        return new GpuCapabilities(displayName, GpuArchitectureTier.Unknown);
    }
}
