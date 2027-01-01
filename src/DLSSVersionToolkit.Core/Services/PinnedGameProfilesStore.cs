namespace DLSSVersionToolkit.Core.Services;

using System.Diagnostics;
using System.Text.Json;
using DLSSVersionToolkit.Core.Models;

/// <summary>Persisted set of game profile names pinned against global Update All preset sweeps.</summary>
public sealed class PinnedGameProfiles
{
    public DateTime UpdatedAt { get; set; }
    public List<string> PinnedProfiles { get; set; } = [];
}

/// <summary>
/// Tracks per-game profiles that the user customized via the Game Profile Manager so that
/// global Update All preset sweeps skip them instead of overwriting per-game choices.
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

    public bool SetPinned(string profileName, bool pinned)
    {
        if (string.IsNullOrWhiteSpace(profileName)) return false;
        var normalized = profileName.Trim();
        lock (_lock)
        {
            var data = Load();
            var set = new HashSet<string>(
                data.PinnedProfiles.Where(n => !string.IsNullOrWhiteSpace(n)).Select(n => n.Trim()),
                StringComparer.OrdinalIgnoreCase);
            if (pinned) set.Add(normalized);
            else set.Remove(normalized);

            data.PinnedProfiles = set.OrderBy(n => n, StringComparer.OrdinalIgnoreCase).ToList();
            data.UpdatedAt = DateTime.UtcNow;
            return SaveInternal(data);
        }
    }

    public bool ClearAll()
    {
        lock (_lock)
        {
            return SaveInternal(new PinnedGameProfiles { UpdatedAt = DateTime.UtcNow, PinnedProfiles = [] });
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
