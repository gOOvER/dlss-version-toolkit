namespace DLSSVersionToolkit.Core.Services;

using System.Diagnostics;
using System.Runtime.Versioning;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Win32;

/// <summary>Read-only information about a DLSS DLL bundled inside a game's install folder.</summary>
public sealed record GameFolderDllInfo(string FileName, string Version, string RelativePath);

/// <summary>
/// Lightweight, read-only detector of locally installed games across Steam, Epic Games,
/// GOG Galaxy, Xbox / Game Pass, Battle.net, and the NVIDIA App library (<c>ApplicationStorage.json</c>).
/// Used by the Game Profiles "Installed only" filter and read-only game-folder DLL inspection.
/// </summary>
public sealed class InstalledGamesSnapshot
{
    public HashSet<string> NormalizedTitles { get; } = new(StringComparer.OrdinalIgnoreCase);
    public HashSet<string> ExecutableNames { get; } = new(StringComparer.OrdinalIgnoreCase);
    public Dictionary<string, string> InstallDirsByTitle { get; } = new(StringComparer.OrdinalIgnoreCase);
    public Dictionary<string, string> InstallDirsByExe { get; } = new(StringComparer.OrdinalIgnoreCase);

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

    /// <summary>Resolves the local installation directory for a profile if one was discovered.</summary>
    public string? FindInstallDirectory(string? profileName, IReadOnlyList<string>? profileExecutables = null)
    {
        if (profileExecutables != null)
        {
            foreach (var exe in profileExecutables)
            {
                var file = Path.GetFileName(exe?.Trim() ?? "");
                if (!string.IsNullOrEmpty(file) &&
                    InstallDirsByExe.TryGetValue(file, out var dir) &&
                    Directory.Exists(dir))
                {
                    return dir;
                }
            }
        }

        var normalized = InstalledGamesDetector.NormalizeTitle(profileName);
        if (string.IsNullOrEmpty(normalized))
            return null;

        if (InstallDirsByTitle.TryGetValue(normalized, out var exactDir) && Directory.Exists(exactDir))
            return exactDir;

        if (normalized.Length >= 5)
        {
            foreach (var (title, dir) in InstallDirsByTitle)
            {
                if (title.Length >= 5 &&
                    Directory.Exists(dir) &&
                    (normalized.Contains(title, StringComparison.OrdinalIgnoreCase) ||
                     title.Contains(normalized, StringComparison.OrdinalIgnoreCase)))
                {
                    return dir;
                }
            }
        }

        return null;
    }
}

public static partial class InstalledGamesDetector
{
    [GeneratedRegex(@"""name""\s+""([^""]+)""", RegexOptions.IgnoreCase)]
    private static partial Regex SteamNameRegex();

    [GeneratedRegex(@"""installdir""\s+""([^""]+)""", RegexOptions.IgnoreCase)]
    private static partial Regex SteamInstallDirRegex();

    [GeneratedRegex(@"""path""\s+""([^""]+)""", RegexOptions.IgnoreCase)]
    private static partial Regex SteamLibraryPathRegex();

    private static readonly HashSet<string> SkippedSubdirs = new(StringComparer.OrdinalIgnoreCase)
    {
        "ShaderCache", "Logs", "CrashReports", "SaveGames", "Screenshots", "Movies", "Videos", "Audio", "Sound"
    };

    /// <summary>
    /// Scans default Steam, Epic Games, GOG Galaxy, Xbox / Game Pass, Battle.net, and NVIDIA App
    /// library locations. Best-effort and non-throwing: missing launchers or unreadable files are skipped.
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

        ScanXboxGamesRoots(snapshot);

        if (OperatingSystem.IsWindows())
        {
            ScanGogRegistry(snapshot);
            ScanBattleNetRegistry(snapshot);
        }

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
                        var nameMatch = SteamNameRegex().Match(text);
                        if (!nameMatch.Success) continue;

                        string? fullInstallDir = null;
                        var dirMatch = SteamInstallDirRegex().Match(text);
                        if (dirMatch.Success)
                        {
                            var candidate = Path.Combine(steamApps, "common", dirMatch.Groups[1].Value);
                            if (Directory.Exists(candidate))
                                fullInstallDir = candidate;
                        }

                        AddTitle(target, nameMatch.Groups[1].Value, fullInstallDir);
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

    /// <summary>Parses Epic Games Launcher <c>*.item</c> manifests for DisplayName, InstallLocation, and LaunchExecutable.</summary>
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
                    string? installLoc = root.TryGetProperty("InstallLocation", out var locEl) && locEl.ValueKind == JsonValueKind.String
                        ? locEl.GetString()
                        : null;
                    if (root.TryGetProperty("DisplayName", out var nameEl) && nameEl.ValueKind == JsonValueKind.String)
                        AddTitle(target, nameEl.GetString(), installLoc);
                    if (root.TryGetProperty("LaunchExecutable", out var exeEl) && exeEl.ValueKind == JsonValueKind.String)
                        AddExecutable(target, exeEl.GetString(), installLoc);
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

    /// <summary>Parses NVIDIA App <c>ApplicationStorage.json</c> for DisplayName, Executable, and InstallDirectory entries.</summary>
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

    /// <summary>Scans <c>&lt;Drive&gt;:\XboxGames</c> folders on fixed local drives for Xbox / Game Pass titles.</summary>
    public static void ScanXboxGamesRoots(InstalledGamesSnapshot target)
    {
        try
        {
            foreach (var drive in DriveInfo.GetDrives())
            {
                if (drive.DriveType != DriveType.Fixed || !drive.IsReady) continue;
                var xboxRoot = Path.Combine(drive.RootDirectory.FullName, "XboxGames");
                ScanXboxGamesDirectory(xboxRoot, target);
            }
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"InstalledGamesDetector.ScanXboxGamesRoots failed: {ex.Message}");
        }
    }

    /// <summary>Scans a single XboxGames directory (each immediate subfolder containing a <c>Content</c> folder is a game).</summary>
    public static void ScanXboxGamesDirectory(string xboxRoot, InstalledGamesSnapshot target)
    {
        try
        {
            if (!Directory.Exists(xboxRoot)) return;
            foreach (var gameDir in Directory.EnumerateDirectories(xboxRoot))
            {
                var contentDir = Path.Combine(gameDir, "Content");
                if (!Directory.Exists(contentDir)) continue;
                var title = Path.GetFileName(gameDir);
                AddTitle(target, title, contentDir);
            }
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"InstalledGamesDetector.ScanXboxGamesDirectory failed: {ex.Message}");
        }
    }

    [SupportedOSPlatform("windows")]
    private static void ScanGogRegistry(InstalledGamesSnapshot target)
    {
        foreach (var subKeyPath in new[] { @"SOFTWARE\WOW6432Node\GOG.com\Games", @"SOFTWARE\GOG.com\Games" })
        {
            try
            {
                using var gamesKey = Registry.LocalMachine.OpenSubKey(subKeyPath);
                if (gamesKey == null) continue;
                foreach (var gameId in gamesKey.GetSubKeyNames())
                {
                    using var gKey = gamesKey.OpenSubKey(gameId);
                    if (gKey == null) continue;
                    var name = gKey.GetValue("gameName") as string;
                    var path = gKey.GetValue("path") as string;
                    var exe = gKey.GetValue("exe") as string;
                    AddTitle(target, name, path);
                    AddExecutable(target, exe, path);
                }
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"InstalledGamesDetector.ScanGogRegistry failed: {ex.Message}");
            }
        }
    }

    [SupportedOSPlatform("windows")]
    private static void ScanBattleNetRegistry(InstalledGamesSnapshot target)
    {
        foreach (var subKeyPath in new[]
                 {
                     @"SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall",
                     @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall"
                 })
        {
            try
            {
                using var uninstallKey = Registry.LocalMachine.OpenSubKey(subKeyPath);
                if (uninstallKey == null) continue;
                foreach (var appKeyName in uninstallKey.GetSubKeyNames())
                {
                    using var appKey = uninstallKey.OpenSubKey(appKeyName);
                    if (appKey == null) continue;
                    var publisher = appKey.GetValue("Publisher") as string;
                    if (string.IsNullOrWhiteSpace(publisher) ||
                        !publisher.Contains("Blizzard", StringComparison.OrdinalIgnoreCase))
                        continue;

                    var name = appKey.GetValue("DisplayName") as string;
                    var installLoc = appKey.GetValue("InstallLocation") as string;
                    if (string.Equals(name, "Battle.net", StringComparison.OrdinalIgnoreCase))
                        continue;
                    AddTitle(target, name, installLoc);
                }
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"InstalledGamesDetector.ScanBattleNetRegistry failed: {ex.Message}");
            }
        }
    }

    /// <summary>
    /// Performs a bounded, strictly read-only scan of a game's install directory for bundled
    /// <c>nvngx_dlss*.dll</c> files and reads each file's version via <see cref="DllVersionReader"/>.
    /// Never modifies or writes anything inside game folders.
    /// </summary>
    public static IReadOnlyList<GameFolderDllInfo> ScanGameFolderDlssDlls(string installDir, int maxDepth = 4)
    {
        var results = new List<GameFolderDllInfo>();
        if (string.IsNullOrWhiteSpace(installDir) || !Directory.Exists(installDir))
            return results;

        var queue = new Queue<(string Dir, int Depth)>();
        queue.Enqueue((installDir, 0));

        while (queue.Count > 0 && results.Count < 16)
        {
            var (dir, depth) = queue.Dequeue();
            try
            {
                foreach (var file in Directory.EnumerateFiles(dir, "nvngx_dlss*.dll"))
                {
                    var name = Path.GetFileName(file);
                    var ver = DllVersionReader.ReadFileVersion(file) ?? "Unknown";
                    var rel = Path.GetRelativePath(installDir, file);
                    results.Add(new GameFolderDllInfo(name, ver, rel));
                    if (results.Count >= 16) break;
                }

                if (depth < maxDepth)
                {
                    foreach (var sub in Directory.EnumerateDirectories(dir))
                    {
                        var subName = Path.GetFileName(sub);
                        if (SkippedSubdirs.Contains(subName)) continue;
                        queue.Enqueue((sub, depth + 1));
                    }
                }
            }
            catch (Exception ex) when (ex is UnauthorizedAccessException or IOException)
            {
                // Skip protected subdirectories cleanly.
            }
        }

        return results
            .OrderBy(r => r.FileName, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    private static void WalkJsonForApplications(JsonElement el, InstalledGamesSnapshot target)
    {
        if (el.ValueKind == JsonValueKind.Object)
        {
            string? installDir = null;
            if (el.TryGetProperty("InstallDirectory", out var dirEl) && dirEl.ValueKind == JsonValueKind.String)
                installDir = dirEl.GetString();
            else if (el.TryGetProperty("InstallPath", out var pathEl) && pathEl.ValueKind == JsonValueKind.String)
                installDir = pathEl.GetString();

            if (el.TryGetProperty("DisplayName", out var dn) && dn.ValueKind == JsonValueKind.String)
                AddTitle(target, dn.GetString(), installDir);
            if (el.TryGetProperty("Executable", out var ex) && ex.ValueKind == JsonValueKind.String)
                AddExecutable(target, ex.GetString(), installDir);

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

    private static void AddTitle(InstalledGamesSnapshot target, string? title, string? installDir = null)
    {
        var norm = NormalizeTitle(title);
        if (string.IsNullOrEmpty(norm)) return;
        target.NormalizedTitles.Add(norm);
        if (!string.IsNullOrWhiteSpace(installDir) && Directory.Exists(installDir))
            target.InstallDirsByTitle.TryAdd(norm, installDir);
    }

    private static void AddExecutable(InstalledGamesSnapshot target, string? exe, string? installDir = null)
    {
        if (string.IsNullOrWhiteSpace(exe)) return;
        var file = Path.GetFileName(exe.Trim());
        if (string.IsNullOrEmpty(file) || !file.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
            return;
        target.ExecutableNames.Add(file);
        if (!string.IsNullOrWhiteSpace(installDir) && Directory.Exists(installDir))
            target.InstallDirsByExe.TryAdd(file, installDir);
    }
}
