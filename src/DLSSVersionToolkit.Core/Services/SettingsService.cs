namespace DLSSVersionToolkit.Core.Services;

using System.IO;
using System.Text.Json;
using System.Threading;
using DLSSVersionToolkit.Core.Models;

public interface ISettingsService
{
    Task<AppSettings> LoadAsync();
    Task SaveAsync(AppSettings settings);
    AppSettings GetCached();
}

public class SettingsService : ISettingsService
{
    private static readonly string SettingsDirectory = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
        "DLSSVersionToolkit"
    );
    private readonly string SettingsFile;

    /// <summary>
    /// Snapshot of the settings as they were when the Settings window was last opened (v0.76).
    /// A Save the user regrets can be undone with "Restore previous" in that window.
    /// </summary>
    public static string SnapshotFile => Path.Combine(SettingsDirectory, "settings.previous.json");
    private static readonly SemaphoreSlim _fileLock = new(1, 1);

    private AppSettings? _cachedSettings;

    public SettingsService(string? directory = null)
    {
        SettingsFile = Path.Combine(directory ?? SettingsDirectory, "settings.json");
    }

    private static void EnsureSettingsDirectoryExists()
    {
        if (!Directory.Exists(SettingsDirectory))
        {
            Directory.CreateDirectory(SettingsDirectory);
        }
    }

    public async Task<AppSettings> LoadAsync()
    {
        await _fileLock.WaitAsync();
        try
        {
            if (!File.Exists(SettingsFile))
            {
                _cachedSettings = new AppSettings();
                await SaveInternalAsync(_cachedSettings);
                return _cachedSettings;
            }

            var json = await File.ReadAllTextAsync(SettingsFile);
            var settings = JsonSerializer.Deserialize(json, ToolkitJsonContext.Default.AppSettings) ?? new AppSettings();
            _cachedSettings = settings;
            return settings;
        }
        catch (JsonException)
        {
            _cachedSettings = new AppSettings();
            return _cachedSettings;
        }
        finally
        {
            _fileLock.Release();
        }
    }

    public async Task SaveAsync(AppSettings settings)
    {
        await _fileLock.WaitAsync();
        try
        {
            await SaveInternalAsync(settings);
            _cachedSettings = settings;
        }
        finally
        {
            _fileLock.Release();
        }
    }

    private async Task SaveInternalAsync(AppSettings settings)
    {
        var json = JsonSerializer.Serialize(settings, ToolkitJsonContext.Default.AppSettings);
        Directory.CreateDirectory(Path.GetDirectoryName(SettingsFile)!);
        await AtomicFile.WriteAllTextAsync(SettingsFile, json, CancellationToken.None);
    }

    /// <summary>Saves <paramref name="settings"/> as the "previous" snapshot. Best-effort.</summary>
    public static async Task WriteSnapshotAsync(AppSettings settings)
    {
        try
        {
            EnsureSettingsDirectoryExists();
            var json = JsonSerializer.Serialize(settings, ToolkitJsonContext.Default.AppSettings);
            await AtomicFile.WriteAllTextAsync(SnapshotFile, json, CancellationToken.None);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            System.Diagnostics.Debug.WriteLine($"Settings snapshot failed (non-fatal): {ex.Message}");
        }
    }

    /// <summary>The "previous" snapshot, or null when none exists or it is unreadable.</summary>
    public static async Task<AppSettings?> ReadSnapshotAsync()
    {
        try
        {
            if (!File.Exists(SnapshotFile)) return null;
            return JsonSerializer.Deserialize(await File.ReadAllTextAsync(SnapshotFile), ToolkitJsonContext.Default.AppSettings);
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
        {
            System.Diagnostics.Debug.WriteLine($"Settings snapshot unreadable: {ex.Message}");
            return null;
        }
    }

    public AppSettings GetCached()
    {
        return _cachedSettings ?? new AppSettings();
    }
}