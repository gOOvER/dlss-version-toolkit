namespace DLSSVersionToolkit.Core.Services;

using System.Diagnostics;
using System.Text.Json;
using DLSSVersionToolkit.Core.Models;

/// <summary>
/// Persisted DLSS preset and Frame Generation values for a pinned game profile so
/// Export/Import Pins and the Driver-Update Guard can restore full per-game settings.
/// </summary>
public sealed class PinnedGamePresetSnapshot
{
    public string SrPreset { get; set; } = "Default";
    public string RrPreset { get; set; } = "Default";
    public string FgPreset { get; set; } = "Default";
    public string FgMode { get; set; } = "Disabled";
    public int FgMultiplier { get; set; } = 2;
    public string SrScalingMode { get; set; } = "Default";

    public static PinnedGamePresetSnapshot FromValues(
        DlssPreset sr, DlssPreset rr, DlssPreset fg, DlssgMode mode, int multiplier,
        DlssSrScalingMode srScaling = DlssSrScalingMode.Default) => new()
    {
        SrPreset = sr.ToString(),
        RrPreset = rr.ToString(),
        FgPreset = fg.ToString(),
        FgMode = mode.ToString(),
        FgMultiplier = Math.Clamp(multiplier, 2, 6),
        SrScalingMode = srScaling.ToString(),
    };

    public (DlssPreset Sr, DlssPreset Rr, DlssPreset Fg, DlssgMode Mode, int Multiplier, DlssSrScalingMode SrScaling) ToParsedValues()
    {
        var sr = Enum.TryParse<DlssPreset>(SrPreset, true, out var s) ? s : DlssPreset.Default;
        var rr = Enum.TryParse<DlssPreset>(RrPreset, true, out var r) ? r : DlssPreset.Default;
        var fg = Enum.TryParse<DlssPreset>(FgPreset, true, out var f) ? f : DlssPreset.Default;
        var mode = Enum.TryParse<DlssgMode>(FgMode, true, out var m) ? m : DlssgMode.Disabled;
        var scaling = Enum.TryParse<DlssSrScalingMode>(SrScalingMode, true, out var sc) ? sc : DlssSrScalingMode.Default;
        return (sr, rr, fg, mode, Math.Clamp(FgMultiplier, 2, 6), scaling);
    }
}

/// <summary>Persisted set of game profile names (and optional saved presets) pinned against global Update All sweeps.</summary>
public sealed class PinnedGameProfiles
{
    public DateTime UpdatedAt { get; set; }
    public List<string> PinnedProfiles { get; set; } = [];
    public Dictionary<string, PinnedGamePresetSnapshot> ProfileSettings { get; set; } = new(StringComparer.OrdinalIgnoreCase);
}

/// <summary>
/// Tracks per-game profiles that the user customized via the Game Profile Manager so that
/// global Update All preset sweeps skip them instead of overwriting per-game choices.
/// Also stores per-game preset snapshots so settings survive driver clean installs and
/// full JSON export/import across machines.
/// </summary>
public sealed class PinnedGameProfilesStore
{
    public const string FileName = "game-overrides.json";

    private readonly Lock _lock = new();
    private readonly string _path;

    public PinnedGameProfilesStore(string? appDataRoot = null)
    {
        var root = appDataRoot ?? Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            "DLSSVersionToolkit");
        _path = Path.Combine(root, FileName);
    }

    public string FilePath => _path;

    public PinnedGameProfiles Load()
    {
        lock (_lock)
        {
            try
            {
                if (!File.Exists(_path))
                    return new PinnedGameProfiles();
                var loaded = JsonSerializer.Deserialize(File.ReadAllText(_path), ToolkitJsonContext.Default.PinnedGameProfiles);
                if (loaded != null)
                {
                    loaded.PinnedProfiles ??= [];
                    loaded.ProfileSettings = loaded.ProfileSettings != null
                        ? new Dictionary<string, PinnedGamePresetSnapshot>(loaded.ProfileSettings, StringComparer.OrdinalIgnoreCase)
                        : new Dictionary<string, PinnedGamePresetSnapshot>(StringComparer.OrdinalIgnoreCase);
                    return loaded;
                }
            }
            catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
            {
                Debug.WriteLine($"PinnedGameProfilesStore.Load failed: {ex.Message}");
            }
            return new PinnedGameProfiles();
        }
    }

    public HashSet<string> GetPinnedSet()
    {
        var data = Load();
        return new HashSet<string>(data.PinnedProfiles, StringComparer.OrdinalIgnoreCase);
    }

    public bool IsPinned(string profileName)
    {
        if (string.IsNullOrWhiteSpace(profileName)) return false;
        return GetPinnedSet().Contains(profileName.Trim());
    }

    public bool SetPinned(string profileName, bool pinned, PinnedGamePresetSnapshot? snapshot = null)
    {
        if (string.IsNullOrWhiteSpace(profileName)) return false;
        var normalized = profileName.Trim();
        lock (_lock)
        {
            var data = Load();
            var set = new HashSet<string>(
                data.PinnedProfiles.Where(n => !string.IsNullOrWhiteSpace(n)).Select(n => n.Trim()),
                StringComparer.OrdinalIgnoreCase);
            if (pinned)
            {
                set.Add(normalized);
                if (snapshot != null)
                    data.ProfileSettings[normalized] = snapshot;
            }
            else
            {
                set.Remove(normalized);
                data.ProfileSettings.Remove(normalized);
            }

            data.PinnedProfiles = set.OrderBy(n => n, StringComparer.OrdinalIgnoreCase).ToList();
            data.UpdatedAt = DateTime.UtcNow;
            return SaveInternal(data);
        }
    }

    public bool TryGetProfileSnapshot(string profileName, out PinnedGamePresetSnapshot? snapshot)
    {
        snapshot = null;
        if (string.IsNullOrWhiteSpace(profileName)) return false;
        var data = Load();
        return data.ProfileSettings.TryGetValue(profileName.Trim(), out snapshot);
    }

    public Dictionary<string, PinnedGamePresetSnapshot> GetAllSnapshots()
    {
        var data = Load();
        return new Dictionary<string, PinnedGamePresetSnapshot>(data.ProfileSettings, StringComparer.OrdinalIgnoreCase);
    }

    public bool ClearAll()
    {
        lock (_lock)
        {
            return SaveInternal(new PinnedGameProfiles
            {
                UpdatedAt = DateTime.UtcNow,
                PinnedProfiles = [],
                ProfileSettings = new(StringComparer.OrdinalIgnoreCase)
            });
        }
    }

    private bool SaveInternal(PinnedGameProfiles data)
    {
        try
        {
            var dir = Path.GetDirectoryName(_path);
            if (dir != null) Directory.CreateDirectory(dir);
            AtomicFile.WriteAllText(_path, JsonSerializer.Serialize(data, ToolkitJsonContext.Default.PinnedGameProfiles));
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Debug.WriteLine($"PinnedGameProfilesStore.Save failed: {ex.Message}");
            return false;
        }
    }
}
