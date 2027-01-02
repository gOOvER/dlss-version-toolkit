namespace DLSSVersionToolkit.ViewModels;

using System.Collections.ObjectModel;
using System.IO;
using System.Text.Json;
using System.Windows;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using DLSSVersionToolkit.Core.Models;
using DLSSVersionToolkit.Core.Services;
using DLSSVersionToolkit.Views;
using Microsoft.Win32;

public partial class MainViewModel
{
    public sealed record GameProfileListItem(string Name, bool IsPinned, bool IsInstalled);

    private sealed record GameProfileSnapshot(
        DlssPreset SrPreset,
        DlssPreset RrPreset,
        DlssPreset FgPreset,
        DlssgMode FgMode,
        int FgMultiplier,
        DlssSrScalingMode SrScalingMode,
        bool IsPinned);

    private Dictionary<string, List<string>> _profileExecutables = new(StringComparer.OrdinalIgnoreCase);
    private InstalledGamesSnapshot? _installedGamesSnapshot;
    private GameProfileSnapshot? _loadedGameProfileSnapshot;
    private bool _suppressDirtyTracking;
    private bool _isRevertingGameSelection;
    private string? _detectedNewDriverVersion;

    public ObservableCollection<GameProfileListItem> ManagedGameProfiles { get; } = [];
    public ObservableCollection<string> SelectedGameExecutables { get; } = [];
    public ObservableCollection<GameFolderDllInfo> SelectedGameFolderDlls { get; } = [];

    // --- Driver-Update Guard ---
    [ObservableProperty]
    private bool _isDriverUpdateBannerVisible;

    [ObservableProperty]
    private string _driverUpdateBannerMessage = "";

    [ObservableProperty]
    private bool _isRestoringDriverSetup;

    internal async Task CheckDriverUpdateGuardAsync()
    {
        try
        {
            var currentDriver = await Task.Run(() => _presetOverrideService.GetCurrentDriverVersion());
            if (string.IsNullOrWhiteSpace(currentDriver))
                return;

            var settings = await _settingsService.LoadAsync();
            if (string.IsNullOrWhiteSpace(settings.LastKnownDriverVersion))
            {
                settings.LastKnownDriverVersion = currentDriver;
                await _settingsService.SaveAsync(settings);
                return;
            }

            if (!string.Equals(settings.LastKnownDriverVersion, currentDriver, StringComparison.OrdinalIgnoreCase))
            {
                _detectedNewDriverVersion = currentDriver;
                var pinCount = _pinnedProfiles.GetPinnedSet().Count;
                var pinNote = pinCount > 0 ? $" and {pinCount} pinned game profile(s)" : "";
                DriverUpdateBannerMessage =
                    $"NVIDIA driver changed ({settings.LastKnownDriverVersion} → {currentDriver}). " +
                    $"Driver updates often reset your whitelist{pinNote}.";
                IsDriverUpdateBannerVisible = true;
            }
        }
        catch
        {
            // Never let the guard break startup or scan.
        }
    }

    [RelayCommand]
    private async Task RestoreSetupAfterDriverUpdateAsync()
    {
        if (IsRestoringDriverSetup) return;
        IsRestoringDriverSetup = true;
        DownloadStatus = "Restoring whitelist and pinned game profiles...";
        try
        {
            var summaryParts = new List<string>();

            var wl = await _whitelistService.ApplyWhitelistAsync();
            if (wl.Success)
            {
                await _whitelistService.RestartNvidiaServicesAsync();
                summaryParts.Add("whitelist re-applied");
            }

            var unlock = await _whitelistService.UnlockUnsupportedGamesAsync();
            if (unlock.Success && unlock.GamesModified > 0)
                summaryParts.Add($"{unlock.GamesModified} game(s) unlocked");

            var snapshots = _pinnedProfiles.GetAllSnapshots();
            var restoredPins = 0;
            foreach (var (name, snap) in snapshots)
            {
                var (sr, rr, fg, mode, mult, srScaling) = snap.ToParsedValues();
                var opts = new PresetApplyOptions
                {
                    EnableSuperResolution = DetectedGpu.SupportsSuperResolution,
                    EnableRayReconstruction = DetectedGpu.SupportsRayReconstruction,
                    EnableFrameGeneration = DetectedGpu.SupportsFrameGeneration,
                    RayReconstructionPreset = rr,
                    FrameGenerationPreset = fg,
                    FrameGenerationMode = mode,
                    FrameGenerationMultiplier = Math.Clamp(mult, 2, Math.Max(2, DetectedGpu.MaxFrameGenMultiplier)),
                    SrScalingMode = srScaling,
                    ApplyToAllGameProfiles = false,
                };
                var res = await _presetOverrideService.ApplyProfileSettingsAsync(name, sr, opts);
                if (res.Success)
                    restoredPins++;
            }

            if (snapshots.Count > 0)
                summaryParts.Add($"{restoredPins}/{snapshots.Count} pinned profile(s) restored");

            await AcknowledgeDriverVersionAsync();
            var summary = summaryParts.Count > 0
                ? string.Join(" · ", summaryParts)
                : "Driver version recorded.";
            ShowTransientStatus($"Setup restored: {summary}");
            await ScanAsync();
        }
        catch (Exception ex)
        {
            ThemedMessageBox.Show($"Could not restore setup: {ex.Message}",
                "Driver-Update Guard", MessageBoxButton.OK, MessageBoxImage.Error);
        }
        finally
        {
            IsRestoringDriverSetup = false;
            DownloadStatus = "";
        }
    }

    [RelayCommand]
    private async Task DismissDriverUpdateBannerAsync()
    {
        await AcknowledgeDriverVersionAsync();
    }

    [RelayCommand]
    private async Task RunHealthCheckAsync()
    {
        DownloadStatus = "Running system health check...";
        try
        {
            var diagnostics = new DiagnosticsService(
                _settingsService,
                _presetOverrideService,
                _gpuCapabilityService,
                _whitelistService,
                _dlssIndicatorService,
                _pinnedProfiles);

            var version = AppVersionDisplay.TrimStart('v', 'V');
            var report = await diagnostics.RunAsync(version);

            var lines = new List<string>();
            foreach (var check in report.Checks)
            {
                var icon = check.Severity switch
                {
                    DiagnosticSeverity.Ok => "✓",
                    DiagnosticSeverity.Warning => "⚠",
                    _ => "✗"
                };
                lines.Add($"{icon} {check.Name}: {check.Summary}");
                if (!string.IsNullOrWhiteSpace(check.Remediation))
                    lines.Add($"    → {check.Remediation}");
            }

            var message = string.Join("\n", lines) +
                          "\n\nCopy the anonymized Markdown diagnostics report to clipboard (for GitHub issues)?";
            var title = report.HasErrors
                ? "System Health Check — Issues Found"
                : report.HasWarnings
                    ? "System Health Check — Warnings"
                    : "System Health Check — All Good";

            var iconType = report.HasErrors
                ? MessageBoxImage.Error
                : report.HasWarnings
                    ? MessageBoxImage.Warning
                    : MessageBoxImage.Information;

            var copy = ThemedMessageBox.Show(message, title, MessageBoxButton.YesNo, iconType);
            if (copy == MessageBoxResult.Yes)
            {
                Clipboard.SetText(report.AnonymizedMarkdown);
                ShowTransientStatus("Copied anonymized diagnostics report to clipboard.");
            }
        }
        catch (Exception ex)
        {
            ThemedMessageBox.Show($"Health check failed: {ex.Message}",
                "System Health Check", MessageBoxButton.OK, MessageBoxImage.Error);
        }
        finally
        {
            DownloadStatus = "";
        }
    }

    private async Task AcknowledgeDriverVersionAsync()
    {
        IsDriverUpdateBannerVisible = false;
        if (string.IsNullOrWhiteSpace(_detectedNewDriverVersion))
            return;
        try
        {
            var settings = await _settingsService.LoadAsync();
            settings.LastKnownDriverVersion = _detectedNewDriverVersion;
            await _settingsService.SaveAsync(settings);
        }
        catch { }
    }

    // --- Game Profiles search, filters & editor ---

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasGameProfileSearchQuery))]
    private string _gameProfileSearchQuery = "";

    public bool HasGameProfileSearchQuery => !string.IsNullOrWhiteSpace(GameProfileSearchQuery);

    partial void OnGameProfileSearchQueryChanged(string value) => RefreshManagedGameProfiles();

    [RelayCommand]
    private void ClearGameProfileSearch() => GameProfileSearchQuery = "";

    [ObservableProperty]
    private bool _showPinnedGamesOnly;

    partial void OnShowPinnedGamesOnlyChanged(bool value) => RefreshManagedGameProfiles();

    [ObservableProperty]
    private bool _showInstalledGamesOnly;

    partial void OnShowInstalledGamesOnlyChanged(bool value) => RefreshManagedGameProfiles();

    [ObservableProperty]
    private bool _showModifiedGamesOnly;

    partial void OnShowModifiedGamesOnlyChanged(bool value) => RefreshManagedGameProfiles();

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(PinnedOnlyToggleLabel))]
    private int _pinnedGamesCount;

    public string PinnedOnlyToggleLabel => $"Pinned only ({PinnedGamesCount})";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(InstalledOnlyToggleLabel))]
    private int _installedGamesCount;

    public string InstalledOnlyToggleLabel => $"Installed only ({InstalledGamesCount})";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ModifiedOnlyToggleLabel))]
    private int _modifiedGamesCount;

    public string ModifiedOnlyToggleLabel => $"Modified only ({ModifiedGamesCount})";

    public IReadOnlyList<DlssSrScalingMode> AvailableSrScalingModes => DlssSrScalingDisplay.AvailableModes;

    [ObservableProperty]
    private DlssSrScalingMode _gameSrScalingMode = DlssSrScalingMode.Default;

    partial void OnGameSrScalingModeChanged(DlssSrScalingMode value) => RecomputeGameProfileState();

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasSelectedGameProfile))]
    [NotifyPropertyChangedFor(nameof(SelectedGameInstalledLabel))]
    private GameProfileListItem? _selectedGameProfile;

    public bool HasSelectedGameProfile => SelectedGameProfile != null;

    public string SelectedGameInstalledLabel => SelectedGameProfile switch
    {
        null => "",
        { IsInstalled: true } => "Detected on this PC",
        _ => "Not detected in local launchers"
    };

    [ObservableProperty]
    private DlssPreset _gameSrPreset = DlssPreset.Default;

    partial void OnGameSrPresetChanged(DlssPreset value) => RecomputeGameProfileState();

    [ObservableProperty]
    private DlssPreset _gameRrPreset = DlssPreset.Default;

    partial void OnGameRrPresetChanged(DlssPreset value) => RecomputeGameProfileState();

    [ObservableProperty]
    private DlssPreset _gameFgPreset = DlssPreset.Default;

    partial void OnGameFgPresetChanged(DlssPreset value) => RecomputeGameProfileState();

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(GameFgMultiplierEnabled))]
    private DlssgMode _gameFgMode = DlssgMode.Disabled;

    partial void OnGameFgModeChanged(DlssgMode value) => RecomputeGameProfileState();

    [ObservableProperty]
    private int _gameFgMultiplier = 2;

    partial void OnGameFgMultiplierChanged(int value) => RecomputeGameProfileState();

    public bool GameFgMultiplierEnabled =>
        !IsSavingGameProfile &&
        DetectedGpu.SupportsFrameGeneration &&
        (GameFgMode == DlssgMode.On || GameFgMode == DlssgMode.Dynamic);

    [ObservableProperty]
    private bool _gameProfilePinned = true;

    partial void OnGameProfilePinnedChanged(bool value) => RecomputeGameProfileState();

    [ObservableProperty]
    private bool _hasUnsavedGameProfileChanges;

    [ObservableProperty]
    private bool _gameDiffersFromGlobal;

    [ObservableProperty]
    private string _globalPresetsComparisonText = "";

    [ObservableProperty]
    private string _gameProfileDiffSummary = "";

    public bool HasSelectedGameExecutables => SelectedGameExecutables.Count > 0;
    public bool HasSelectedGameFolderDlls => SelectedGameFolderDlls.Count > 0;

    [ObservableProperty]
    private string _gameProfileStatus = "Select a game on the left to inspect or customize its NVIDIA driver profile.";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(GameFgMultiplierEnabled))]
    private bool _isSavingGameProfile;

    partial void OnSelectedGameProfileChanged(GameProfileListItem? oldValue, GameProfileListItem? newValue)
    {
        if (_isRevertingGameSelection)
            return;

        if (oldValue != null &&
            HasUnsavedGameProfileChanges &&
            !string.Equals(oldValue.Name, newValue?.Name, StringComparison.OrdinalIgnoreCase))
        {
            var answer = ThemedMessageBox.Show(
                $"You have unsaved changes for '{oldValue.Name}'.\n\nSave them to the NVIDIA driver before switching?",
                "Unsaved Game Profile Changes",
                MessageBoxButton.YesNoCancel,
                MessageBoxImage.Question);

            if (answer == MessageBoxResult.Cancel)
            {
                _isRevertingGameSelection = true;
                SelectedGameProfile = oldValue;
                _isRevertingGameSelection = false;
                return;
            }

            if (answer == MessageBoxResult.Yes)
            {
                _ = SaveThenSwitchGameProfileAsync(oldValue, newValue);
                return;
            }
        }

        if (newValue == null)
        {
            _loadedGameProfileSnapshot = null;
            HasUnsavedGameProfileChanges = false;
            SelectedGameExecutables.Clear();
            SelectedGameFolderDlls.Clear();
            OnPropertyChanged(nameof(HasSelectedGameExecutables));
            OnPropertyChanged(nameof(HasSelectedGameFolderDlls));
            GameProfileStatus = "Select a game on the left to inspect or customize its NVIDIA driver profile.";
            return;
        }
        _ = LoadSelectedGameProfileAsync(newValue.Name);
    }

    private async Task SaveThenSwitchGameProfileAsync(GameProfileListItem previous, GameProfileListItem? next)
    {
        await ApplyGameProfileCoreAsync(previous.Name);
        if (next != null)
            await LoadSelectedGameProfileAsync(next.Name);
    }

    private InstalledGamesSnapshot EnsureInstalledGamesSnapshot(bool forceRefresh = false)
    {
        if (forceRefresh || _installedGamesSnapshot == null)
            _installedGamesSnapshot = InstalledGamesDetector.DetectDefault();
        return _installedGamesSnapshot;
    }

    private void RecomputeGameProfileState()
    {
        GlobalPresetsComparisonText =
            $"SR {SelectedPreset} · RR {SelectedRrPreset} · FG {SelectedFgPreset} · {SelectedFgMode}" +
            (SelectedFgMode is DlssgMode.On or DlssgMode.Dynamic ? $" ({SelectedFgMultiplier}x)" : "");

        var diffs = new List<string>();
        if (GameSrPreset != SelectedPreset) diffs.Add($"SR {GameSrPreset}");
        if (GameSrScalingMode != DlssSrScalingMode.Default) diffs.Add(DlssSrScalingDisplay.GetLabel(GameSrScalingMode));
        if (GameRrPreset != SelectedRrPreset) diffs.Add($"RR {GameRrPreset}");
        if (GameFgPreset != SelectedFgPreset) diffs.Add($"FG {GameFgPreset}");
        if (GameFgMode != SelectedFgMode) diffs.Add($"Mode {GameFgMode}");
        else if (GameFgMode is DlssgMode.On or DlssgMode.Dynamic && GameFgMultiplier != SelectedFgMultiplier)
            diffs.Add($"FG {GameFgMultiplier}x");

        GameDiffersFromGlobal = diffs.Count > 0;
        GameProfileDiffSummary = diffs.Count == 0
            ? "Matches global dashboard presets"
            : $"Differs from global: {string.Join(" · ", diffs)}";

        if (_suppressDirtyTracking || _loadedGameProfileSnapshot == null)
            return;

        HasUnsavedGameProfileChanges =
            _loadedGameProfileSnapshot.SrPreset != GameSrPreset ||
            _loadedGameProfileSnapshot.RrPreset != GameRrPreset ||
            _loadedGameProfileSnapshot.FgPreset != GameFgPreset ||
            _loadedGameProfileSnapshot.FgMode != GameFgMode ||
            _loadedGameProfileSnapshot.FgMultiplier != GameFgMultiplier ||
            _loadedGameProfileSnapshot.SrScalingMode != GameSrScalingMode ||
            _loadedGameProfileSnapshot.IsPinned != GameProfilePinned;
    }

    private void RefreshManagedGameProfiles(bool refreshInstalled = false)
    {
        var selectedName = SelectedGameProfile?.Name;
        var pinned = _pinnedProfiles.GetPinnedSet();
        var snapshots = _pinnedProfiles.GetAllSnapshots();
        var installed = EnsureInstalledGamesSnapshot(refreshInstalled);

        var pinnedCount = 0;
        var installedCount = 0;
        var modifiedCount = 0;
        var installedLookup = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var modifiedLookup = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var name in _allNamedGameProfiles)
        {
            if (pinned.Contains(name))
                pinnedCount++;

            if (snapshots.TryGetValue(name, out var snap))
            {
                var (sr, rr, fg, mode, mult, scaling) = snap.ToParsedValues();
                var differs =
                    sr != SelectedPreset ||
                    rr != SelectedRrPreset ||
                    fg != SelectedFgPreset ||
                    mode != SelectedFgMode ||
                    scaling != DlssSrScalingMode.Default ||
                    (mode is DlssgMode.On or DlssgMode.Dynamic && mult != SelectedFgMultiplier);
                if (differs)
                {
                    modifiedCount++;
                    modifiedLookup.Add(name);
                }
            }

            _profileExecutables.TryGetValue(name, out var exes);
            if (installed.IsInstalled(name, exes))
            {
                installedCount++;
                installedLookup.Add(name);
            }
        }

        PinnedGamesCount = pinnedCount;
        InstalledGamesCount = installedCount;
        ModifiedGamesCount = modifiedCount;

        var query = GameProfileSearchQuery?.Trim();
        IEnumerable<string> matches = _allNamedGameProfiles;
        if (ShowPinnedGamesOnly)
            matches = matches.Where(n => pinned.Contains(n));
        if (ShowInstalledGamesOnly)
            matches = matches.Where(n => installedLookup.Contains(n));
        if (ShowModifiedGamesOnly)
            matches = matches.Where(n => modifiedLookup.Contains(n));
        if (!string.IsNullOrEmpty(query))
        {
            matches = matches.Where(n =>
                n.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                (_profileExecutables.TryGetValue(n, out var exes) &&
                 exes.Any(e => e.Contains(query, StringComparison.OrdinalIgnoreCase))));
        }

        ManagedGameProfiles.Clear();
        foreach (var name in matches)
            ManagedGameProfiles.Add(new GameProfileListItem(name, pinned.Contains(name), installedLookup.Contains(name)));

        if (selectedName != null)
        {
            var match = ManagedGameProfiles.FirstOrDefault(
                g => string.Equals(g.Name, selectedName, StringComparison.OrdinalIgnoreCase));
            if (match != null && !Equals(SelectedGameProfile, match))
            {
                _isRevertingGameSelection = true;
                SelectedGameProfile = match;
                _isRevertingGameSelection = false;
            }
        }

        RecomputeGameProfileState();
    }

    [RelayCommand]
    private void ApplyQuickPresetQuality()
    {
        var template = DetectedGpu.BuildQualityQuickPreset();
        GameSrPreset = template.SrPreset;
        GameRrPreset = template.RrPreset;
        GameFgPreset = template.FgPreset;
        GameFgMode = template.FgMode;
        GameFgMultiplier = template.FgMultiplier;
        GameSrScalingMode = DlssSrScalingMode.Default;
        GameProfilePinned = template.PinProfile;
        GameProfileStatus = $"Loaded 'Quality / Path Tracing' ({template.Summary}) — click Apply to Game to write to driver.";
    }

    [RelayCommand]
    private void ApplyQuickPresetCompetitive()
    {
        var template = DetectedGpu.BuildCompetitiveQuickPreset();
        GameSrPreset = template.SrPreset;
        GameRrPreset = template.RrPreset;
        GameFgPreset = template.FgPreset;
        GameFgMode = template.FgMode;
        GameFgMultiplier = template.FgMultiplier;
        GameSrScalingMode = DlssSrScalingMode.Default;
        GameProfilePinned = template.PinProfile;
        GameProfileStatus = $"Loaded 'Competitive / Low Latency' ({template.Summary}) — click Apply to Game to write to driver.";
    }

    [RelayCommand]
    private void ApplyQuickPresetStock()
    {
        var template = DetectedGpu.BuildDefaultQuickPreset();
        GameSrPreset = template.SrPreset;
        GameRrPreset = template.RrPreset;
        GameFgPreset = template.FgPreset;
        GameFgMode = template.FgMode;
        GameFgMultiplier = template.FgMultiplier;
        GameSrScalingMode = DlssSrScalingMode.Default;
        GameProfilePinned = template.PinProfile;
        GameProfileStatus = "Loaded 'NVIDIA Default' template — click Apply to Game (or Reset Game) to restore defaults.";
    }

    [RelayCommand]
    private async Task ExportPinnedProfilesAsync()
    {
        var dialog = new SaveFileDialog
        {
            Title = "Export Pinned Game Profiles (with presets)",
            Filter = "JSON files (*.json)|*.json",
            FileName = "dlss-pinned-games.json",
        };
        if (dialog.ShowDialog() != true) return;

        try
        {
            var data = _pinnedProfiles.Load();
            // Backfill live DRS settings for any pinned profile that does not yet have a stored snapshot.
            foreach (var name in data.PinnedProfiles)
            {
                if (data.ProfileSettings.ContainsKey(name))
                    continue;
                var live = await _presetOverrideService.GetProfileSettingsAsync(name);
                if (live.Found)
                {
                    data.ProfileSettings[name] = PinnedGamePresetSnapshot.FromValues(
                        live.SrPreset, live.RrPreset, live.FgPreset, live.FgMode, live.FgMultiplier, live.SrScalingMode);
                }
            }

            var json = JsonSerializer.Serialize(data, new JsonSerializerOptions { WriteIndented = true });
            File.WriteAllText(dialog.FileName, json);
            ShowTransientStatus($"Exported {data.PinnedProfiles.Count} pinned game(s) with preset values.");
        }
        catch (Exception ex)
        {
            ThemedMessageBox.Show($"Could not export pinned profiles: {ex.Message}",
                "Game Profile Manager", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    [RelayCommand]
    private async Task ImportPinnedProfilesAsync()
    {
        var dialog = new OpenFileDialog
        {
            Title = "Import Pinned Game Profiles",
            Filter = "JSON files (*.json)|*.json",
        };
        if (dialog.ShowDialog() != true) return;

        try
        {
            var loaded = JsonSerializer.Deserialize<PinnedGameProfiles>(File.ReadAllText(dialog.FileName));
            if (loaded?.PinnedProfiles == null)
            {
                ThemedMessageBox.Show("The selected file is not a valid pinned-games JSON export.",
                    "Game Profile Manager", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            var snapshots = loaded.ProfileSettings != null
                ? new Dictionary<string, PinnedGamePresetSnapshot>(loaded.ProfileSettings, StringComparer.OrdinalIgnoreCase)
                : new Dictionary<string, PinnedGamePresetSnapshot>(StringComparer.OrdinalIgnoreCase);

            var added = 0;
            foreach (var name in loaded.PinnedProfiles.Where(n => !string.IsNullOrWhiteSpace(n)))
            {
                var trimmed = name.Trim();
                snapshots.TryGetValue(trimmed, out var snap);
                if (_pinnedProfiles.SetPinned(trimmed, true, snap))
                    added++;
            }

            var appliedCount = 0;
            if (snapshots.Count > 0)
            {
                var applyPrompt = ThemedMessageBox.Show(
                    $"Imported {added} pinned game(s), including saved DLSS presets for {snapshots.Count} profile(s).\n\n" +
                    "Apply the imported DLSS presets to the NVIDIA driver now?",
                    "Import Pinned Game Profiles",
                    MessageBoxButton.YesNo,
                    MessageBoxImage.Question);

                if (applyPrompt == MessageBoxResult.Yes)
                {
                    foreach (var (name, snap) in snapshots)
                    {
                        var (sr, rr, fg, mode, mult, srScaling) = snap.ToParsedValues();
                        var opts = new PresetApplyOptions
                        {
                            EnableSuperResolution = DetectedGpu.SupportsSuperResolution,
                            EnableRayReconstruction = DetectedGpu.SupportsRayReconstruction,
                            EnableFrameGeneration = DetectedGpu.SupportsFrameGeneration,
                            RayReconstructionPreset = rr,
                            FrameGenerationPreset = fg,
                            FrameGenerationMode = mode,
                            FrameGenerationMultiplier = Math.Clamp(mult, 2, Math.Max(2, DetectedGpu.MaxFrameGenMultiplier)),
                            SrScalingMode = srScaling,
                            ApplyToAllGameProfiles = false,
                        };
                        var res = await _presetOverrideService.ApplyProfileSettingsAsync(name, sr, opts);
                        if (res.Success)
                            appliedCount++;
                    }
                }
            }

            RefreshManagedGameProfiles();
            ShowTransientStatus(appliedCount > 0
                ? $"Imported {added} pinned game(s) and applied {appliedCount} profile(s) to the driver."
                : $"Imported {added} pinned game(s).");
        }
        catch (Exception ex)
        {
            ThemedMessageBox.Show($"Could not import pinned profiles: {ex.Message}",
                "Game Profile Manager", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    [RelayCommand]
    private async Task ReloadGameProfileAsync()
    {
        if (SelectedGameProfile is { } item)
            await LoadSelectedGameProfileAsync(item.Name);
    }

    private async Task LoadSelectedGameProfileAsync(string profileName)
    {
        GameProfileStatus = $"Reading '{profileName}' from NVIDIA driver...";
        _suppressDirtyTracking = true;
        HasUnsavedGameProfileChanges = false;
        GameProfilePinned = _pinnedProfiles.IsPinned(profileName);
        try
        {
            var settings = await _presetOverrideService.GetProfileSettingsAsync(profileName);
            if (!string.Equals(SelectedGameProfile?.Name, profileName, StringComparison.OrdinalIgnoreCase))
                return;

            SelectedGameExecutables.Clear();
            var apps = settings.Applications is { Count: > 0 }
                ? settings.Applications
                : (_profileExecutables.TryGetValue(profileName, out var cachedApps) ? cachedApps : null);
            if (apps != null)
            {
                foreach (var exe in apps)
                    SelectedGameExecutables.Add(exe);
            }
            OnPropertyChanged(nameof(HasSelectedGameExecutables));

            // Read-only scan of local game folder DLLs (if the game's install path was detected).
            SelectedGameFolderDlls.Clear();
            OnPropertyChanged(nameof(HasSelectedGameFolderDlls));
            var installDir = EnsureInstalledGamesSnapshot().FindInstallDirectory(profileName, apps);
            if (!string.IsNullOrEmpty(installDir))
            {
                var dlls = await Task.Run(() => InstalledGamesDetector.ScanGameFolderDlssDlls(installDir));
                if (string.Equals(SelectedGameProfile?.Name, profileName, StringComparison.OrdinalIgnoreCase))
                {
                    foreach (var dll in dlls)
                        SelectedGameFolderDlls.Add(dll);
                    OnPropertyChanged(nameof(HasSelectedGameFolderDlls));
                }
            }

            if (!settings.Found)
            {
                _loadedGameProfileSnapshot = null;
                GameProfileStatus = settings.ErrorMessage ?? $"Could not read '{profileName}'.";
                return;
            }

            GameSrPreset = settings.SrPreset;
            GameRrPreset = settings.RrPreset;
            GameFgPreset = settings.FgPreset;
            GameFgMode = settings.FgMode;
            GameFgMultiplier = settings.FgMultiplier;
            GameSrScalingMode = settings.SrScalingMode;

            _loadedGameProfileSnapshot = new GameProfileSnapshot(
                GameSrPreset, GameRrPreset, GameFgPreset, GameFgMode, GameFgMultiplier, GameSrScalingMode, GameProfilePinned);
            HasUnsavedGameProfileChanges = false;

            GameProfileStatus = GameProfilePinned
                ? "Loaded from NVIDIA driver · Pinned (protected from Update All)"
                : "Loaded from NVIDIA driver · Follows global Update All sweeps";
        }
        catch (Exception ex)
        {
            _loadedGameProfileSnapshot = null;
            GameProfileStatus = $"Failed to read profile: {ex.Message}";
        }
        finally
        {
            _suppressDirtyTracking = false;
            RecomputeGameProfileState();
        }
    }

    [RelayCommand]
    private async Task ApplyGameProfileAsync()
    {
        if (SelectedGameProfile is not { } item || IsSavingGameProfile) return;
        await ApplyGameProfileCoreAsync(item.Name);
    }

    private async Task ApplyGameProfileCoreAsync(string profileName)
    {
        if (IsSavingGameProfile) return;
        IsSavingGameProfile = true;
        GameProfileStatus = $"Applying settings to '{profileName}'...";
        try
        {
            var options = new PresetApplyOptions
            {
                EnableSuperResolution = DetectedGpu.SupportsSuperResolution,
                EnableRayReconstruction = DetectedGpu.SupportsRayReconstruction,
                EnableFrameGeneration = DetectedGpu.SupportsFrameGeneration,
                RayReconstructionPreset = GameRrPreset,
                FrameGenerationPreset = GameFgPreset,
                FrameGenerationMode = GameFgMode,
                FrameGenerationMultiplier = GameFgMultiplier,
                SrScalingMode = GameSrScalingMode,
                ApplyToAllGameProfiles = false,
            };

            var res = await _presetOverrideService.ApplyProfileSettingsAsync(profileName, GameSrPreset, options);
            if (!res.Success)
            {
                GameProfileStatus = res.ErrorMessage ?? "Apply failed.";
                ThemedMessageBox.Show(res.ErrorMessage ?? "Could not update game profile.",
                    "Game Profile Manager", MessageBoxButton.OK, MessageBoxImage.Error);
                return;
            }

            var snap = GameProfilePinned
                ? PinnedGamePresetSnapshot.FromValues(GameSrPreset, GameRrPreset, GameFgPreset, GameFgMode, GameFgMultiplier, GameSrScalingMode)
                : null;
            _pinnedProfiles.SetPinned(profileName, GameProfilePinned, snap);
            _loadedGameProfileSnapshot = new GameProfileSnapshot(
                GameSrPreset, GameRrPreset, GameFgPreset, GameFgMode, GameFgMultiplier, GameSrScalingMode, GameProfilePinned);
            HasUnsavedGameProfileChanges = false;
            RefreshManagedGameProfiles();
            GameProfileStatus = GameProfilePinned
                ? $"Applied to '{profileName}' in {res.ElapsedMs}ms · Pinned (protected from Update All). Restart the game to take effect."
                : $"Applied to '{profileName}' in {res.ElapsedMs}ms. Restart the game to take effect.";
            ShowTransientStatus($"Updated profile '{profileName}'.");
        }
        finally
        {
            IsSavingGameProfile = false;
        }
    }

    [RelayCommand]
    private async Task ResetGameProfileAsync()
    {
        if (SelectedGameProfile is not { } item || IsSavingGameProfile) return;
        var confirm = ThemedMessageBox.Show(
            $"Reset '{item.Name}' back to its pre-toolkit baseline (or NVIDIA defaults) and unpin it?",
            "Reset Game Profile", MessageBoxButton.YesNo, MessageBoxImage.Question);
        if (confirm != MessageBoxResult.Yes) return;

        IsSavingGameProfile = true;
        GameProfileStatus = $"Resetting '{item.Name}'...";
        try
        {
            var res = await _presetOverrideService.ResetProfileToBaselineAsync(item.Name);
            if (!res.Success)
            {
                GameProfileStatus = res.ErrorMessage ?? "Reset failed.";
                ThemedMessageBox.Show(res.ErrorMessage ?? "Could not reset game profile.",
                    "Game Profile Manager", MessageBoxButton.OK, MessageBoxImage.Error);
                return;
            }

            _pinnedProfiles.SetPinned(item.Name, false);
            GameProfilePinned = false;
            HasUnsavedGameProfileChanges = false;
            RefreshManagedGameProfiles();
            await LoadSelectedGameProfileAsync(item.Name);
            GameProfileStatus = $"Reset '{item.Name}' to baseline and unpinned. Restart the game to take effect.";
            ShowTransientStatus($"Reset profile '{item.Name}'.");
        }
        finally
        {
            IsSavingGameProfile = false;
        }
    }
}
