namespace DLSSVersionToolkit.Core.Services;

using System.Diagnostics;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

/// <summary>
/// Lightweight, read-only detector of locally installed games across Steam, Epic Games,
/// and the NVIDIA App library (<c>ApplicationStorage.json</c>). Used by the Game Profiles
/// "Installed only" filter so users can focus on games actually on disk instead of all
/// ~7,000 NVIDIA driver profiles.
/// </summary>
public sealed class InstalledGamesSnapshot
{
    public HashSet<string> NormalizedTitles { get; } = new(StringComparer.OrdinalIgnoreCase);
    public HashSet<string> ExecutableNames { get; } = new(StringComparer.OrdinalIgnoreCase);

    public bool IsEmpty => NormalizedTitles.Count == 0 && ExecutableNames.Count == 0;

    /// <summary>
    /// Returns true if the given NVIDIA driver profile matches a locally detected game by
    /// executable filename (preferred, exact) or by normalized title.
    /// </summary>
    public bool IsInstalled(string? profileName, IReadOnlyList<string>? profileExecutables = null)
    {
        if (profileExecutables != null)
        {
            foreach (var exe in profileExecutables)
            {
                var file = Path.GetFileName(exe?.Trim() ?? "");
                if (!string.IsNullOrEmpty(file) && ExecutableNames.Contains(file))
                    return true;
            }
        }

        var normalized = InstalledGamesDetector.NormalizeTitle(profileName);
        if (string.IsNullOrEmpty(normalized))
            return false;

        if (NormalizedTitles.Contains(normalized))
            return true;

        // Handle NVIDIA profile names like "Squadron 42 - Star Citizen" matching "Star Citizen".
        if (normalized.Length >= 5)
        {
            foreach (var title in NormalizedTitles)
            {
                if (title.Length >= 5 &&
                    (normalized.Contains(title, StringComparison.OrdinalIgnoreCase) ||
                     title.Contains(normalized, StringComparison.OrdinalIgnoreCase)))
                {
                    return true;
                }
            }
        }

        return false;
    }
}

public static partial class InstalledGamesDetector
{
    [GeneratedRegex(@"""name""\s+""([^""]+)""", RegexOptions.IgnoreCase)]
    private static partial Regex SteamNameRegex();

    [GeneratedRegex(@"""path""\s+""([^""]+)""", RegexOptions.IgnoreCase)]
    private static partial Regex SteamLibraryPathRegex();

    /// <summary>
    /// Scans default Steam, Epic Games, and NVIDIA App library locations. Best-effort and
    /// non-throwing: missing launchers or unreadable files are silently skipped.
    /// </summary>
    public static InstalledGamesSnapshot DetectDefault()
    {
        var snapshot = new InstalledGamesSnapshot();

        var localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        if (!string.IsNullOrEmpty(localAppData))
        {
            var nvAppStorage = Path.Combine(
                localAppData, "NVIDIA Corporation", "NVIDIA App", "NvBackend", "ApplicationStorage.json");
            ScanNvidiaAppStorage(nvAppStorage, snapshot);
        }

        var programData = Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData);
        if (!string.IsNullOrEmpty(programData))
        {
            var epicManifests = Path.Combine(programData, "Epic", "EpicGamesLauncher", "Data", "Manifests");
            ScanEpicManifests(epicManifests, snapshot);
        }

        var steamCandidates = new[]
        {
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), "Steam"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "Steam"),
        };
        foreach (var steamRoot in steamCandidates.Where(d => !string.IsNullOrEmpty(d) && Directory.Exists(d)))
            ScanSteamRoot(steamRoot, snapshot);

        return snapshot;
    }

    /// <summary>Parses Steam <c>libraryfolders.vdf</c> and all discovered <c>appmanifest_*.acf</c> files.</summary>
    public static void ScanSteamRoot(string steamRoot, InstalledGamesSnapshot target)
    {
        try
        {
            var libraries = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { steamRoot };
            var vdfPath = Path.Combine(steamRoot, "steamapps", "libraryfolders.vdf");
            if (File.Exists(vdfPath))
            {
                var content = File.ReadAllText(vdfPath);
                foreach (Match match in SteamLibraryPathRegex().Matches(content))
                {
                    var raw = match.Groups[1].Value.Replace(@"\\", @"\");
                    if (!string.IsNullOrWhiteSpace(raw) && Directory.Exists(raw))
                        libraries.Add(raw);
                }
            }

            foreach (var lib in libraries)
            {
                var steamApps = Path.Combine(lib, "steamapps");
                if (!Directory.Exists(steamApps)) continue;
                foreach (var acf in Directory.EnumerateFiles(steamApps, "appmanifest_*.acf"))
                {
                    try
                    {
                        var text = File.ReadAllText(acf);
                        var m = SteamNameRegex().Match(text);
                        if (m.Success)
                            AddTitle(target, m.Groups[1].Value);
                    }
                    catch (Exception ex)
                    {
                        Debug.WriteLine($"InstalledGamesDetector: skipped {acf}: {ex.Message}");
                    }
                }
            }
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"InstalledGamesDetector.ScanSteamRoot failed: {ex.Message}");
        }
    }

    /// <summary>Parses Epic Games Launcher <c>*.item</c> manifests for DisplayName and LaunchExecutable.</summary>
    public static void ScanEpicManifests(string manifestsDir, InstalledGamesSnapshot target)
    {
        try
        {
            if (!Directory.Exists(manifestsDir)) return;
            foreach (var itemFile in Directory.EnumerateFiles(manifestsDir, "*.item"))
            {
                try
                {
                    using var doc = JsonDocument.Parse(File.ReadAllText(itemFile));
                    var root = doc.RootElement;
                    if (root.TryGetProperty("DisplayName", out var nameEl) && nameEl.ValueKind == JsonValueKind.String)
                        AddTitle(target, nameEl.GetString());
                    if (root.TryGetProperty("LaunchExecutable", out var exeEl) && exeEl.ValueKind == JsonValueKind.String)
                        AddExecutable(target, exeEl.GetString());
                }
                catch (Exception ex)
                {
                    Debug.WriteLine($"InstalledGamesDetector: skipped Epic manifest {itemFile}: {ex.Message}");
                }
            }
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"InstalledGamesDetector.ScanEpicManifests failed: {ex.Message}");
        }
    }

    /// <summary>Parses NVIDIA App <c>ApplicationStorage.json</c> for DisplayName and Executable entries.</summary>
    public static void ScanNvidiaAppStorage(string storageJsonPath, InstalledGamesSnapshot target)
    {
        try
        {
            if (!File.Exists(storageJsonPath)) return;
            using var doc = JsonDocument.Parse(File.ReadAllText(storageJsonPath));
            WalkJsonForApplications(doc.RootElement, target);
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"InstalledGamesDetector.ScanNvidiaAppStorage failed: {ex.Message}");
        }
    }

    private static void WalkJsonForApplications(JsonElement el, InstalledGamesSnapshot target)
    {
        if (el.ValueKind == JsonValueKind.Object)
        {
            if (el.TryGetProperty("DisplayName", out var dn) && dn.ValueKind == JsonValueKind.String)
                AddTitle(target, dn.GetString());
            if (el.TryGetProperty("Executable", out var ex) && ex.ValueKind == JsonValueKind.String)
                AddExecutable(target, ex.GetString());

            foreach (var prop in el.EnumerateObject())
                WalkJsonForApplications(prop.Value, target);
        }
        else if (el.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in el.EnumerateArray())
                WalkJsonForApplications(item, target);
        }
    }

    public static string NormalizeTitle(string? title)
    {
        if (string.IsNullOrWhiteSpace(title)) return "";
        var sb = new StringBuilder(title.Length);
        bool prevSpace = false;
        foreach (var ch in title.Trim())
        {
            if (char.IsLetterOrDigit(ch))
            {
                sb.Append(char.ToLowerInvariant(ch));
                prevSpace = false;
            }
            else if (char.IsWhiteSpace(ch) || ch is '-' or ':' or '_' or '/')
            {
                if (!prevSpace && sb.Length > 0)
                {
                    sb.Append(' ');
                    prevSpace = true;
                }
            }
        }
        return sb.ToString().Trim();
    }

    private static void AddTitle(InstalledGamesSnapshot target, string? title)
    {
        var norm = NormalizeTitle(title);
        if (!string.IsNullOrEmpty(norm))
            target.NormalizedTitles.Add(norm);
    }

    private static void AddExecutable(InstalledGamesSnapshot target, string? exe)
    {
        if (string.IsNullOrWhiteSpace(exe)) return;
        var file = Path.GetFileName(exe.Trim());
        if (!string.IsNullOrEmpty(file) && file.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
            target.ExecutableNames.Add(file);
    }
}
