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
    public sealed record GameProfileListItem(string Name, bool IsPinned);

    public ObservableCollection<GameProfileListItem> ManagedGameProfiles { get; } = [];

    [ObservableProperty]
    private string _gameProfileSearchQuery = "";

    partial void OnGameProfileSearchQueryChanged(string value) => RefreshManagedGameProfiles();

    [ObservableProperty]
    private bool _showPinnedGamesOnly;

    partial void OnShowPinnedGamesOnlyChanged(bool value) => RefreshManagedGameProfiles();

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(PinnedOnlyToggleLabel))]
    private int _pinnedGamesCount;

    public string PinnedOnlyToggleLabel => $"Pinned only ({PinnedGamesCount})";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasSelectedGameProfile))]
    private GameProfileListItem? _selectedGameProfile;

    public bool HasSelectedGameProfile => SelectedGameProfile != null;

    [ObservableProperty]
    private DlssPreset _gameSrPreset = DlssPreset.Default;

    [ObservableProperty]
    private DlssPreset _gameRrPreset = DlssPreset.Default;

    [ObservableProperty]
    private DlssPreset _gameFgPreset = DlssPreset.Default;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(GameFgMultiplierEnabled))]
    private DlssgMode _gameFgMode = DlssgMode.Disabled;

    [ObservableProperty]
    private int _gameFgMultiplier = 2;

    public bool GameFgMultiplierEnabled =>
        !IsSavingGameProfile &&
        DetectedGpu.SupportsFrameGeneration &&
        (GameFgMode == DlssgMode.On || GameFgMode == DlssgMode.Dynamic);

    [ObservableProperty]
    private bool _gameProfilePinned = true;

    [ObservableProperty]
    private string _gameProfileStatus = "Select a game on the left to inspect or customize its NVIDIA driver profile.";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(GameFgMultiplierEnabled))]
    private bool _isSavingGameProfile;

    partial void OnSelectedGameProfileChanged(GameProfileListItem? value)
    {
        if (value == null)
        {
            GameProfileStatus = "Select a game on the left to inspect or customize its NVIDIA driver profile.";
            return;
        }
        _ = LoadSelectedGameProfileAsync(value.Name);
    }

    private void RefreshManagedGameProfiles()
    {
        var selectedName = SelectedGameProfile?.Name;
        var pinned = _pinnedProfiles.GetPinnedSet();
        PinnedGamesCount = _allNamedGameProfiles.Count(n => pinned.Contains(n));

        var query = GameProfileSearchQuery?.Trim();
        IEnumerable<string> matches = _allNamedGameProfiles;
        if (ShowPinnedGamesOnly)
            matches = matches.Where(n => pinned.Contains(n));
        if (!string.IsNullOrEmpty(query))
            matches = matches.Where(n => n.Contains(query, StringComparison.OrdinalIgnoreCase));

        ManagedGameProfiles.Clear();
        foreach (var name in matches)
            ManagedGameProfiles.Add(new GameProfileListItem(name, pinned.Contains(name)));

        if (selectedName != null)
        {
            var match = ManagedGameProfiles.FirstOrDefault(
                g => string.Equals(g.Name, selectedName, StringComparison.OrdinalIgnoreCase));
            if (match != null && !Equals(SelectedGameProfile, match))
                SelectedGameProfile = match;
        }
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
        GameProfilePinned = template.PinProfile;
        GameProfileStatus = "Loaded 'NVIDIA Default' template — click Apply to Game (or Reset Game) to restore defaults.";
    }

    [RelayCommand]
    private void ExportPinnedProfiles()
    {
        var dialog = new SaveFileDialog
        {
            Title = "Export Pinned Game Profiles",
            Filter = "JSON files (*.json)|*.json",
            FileName = "dlss-pinned-games.json",
        };
        if (dialog.ShowDialog() != true) return;

        try
        {
            var data = _pinnedProfiles.Load();
            var json = JsonSerializer.Serialize(data, new JsonSerializerOptions { WriteIndented = true });
            File.WriteAllText(dialog.FileName, json);
            ShowTransientStatus($"Exported {data.PinnedProfiles.Count} pinned game(s).");
        }
        catch (Exception ex)
        {
            ThemedMessageBox.Show($"Could not export pinned profiles: {ex.Message}",
                "Game Profile Manager", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    [RelayCommand]
    private void ImportPinnedProfiles()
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

            var added = 0;
            foreach (var name in loaded.PinnedProfiles.Where(n => !string.IsNullOrWhiteSpace(n)))
            {
                if (_pinnedProfiles.SetPinned(name.Trim(), true))
                    added++;
            }
            RefreshManagedGameProfiles();
            ShowTransientStatus($"Imported {added} pinned game(s).");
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
        GameProfilePinned = _pinnedProfiles.IsPinned(profileName);
        try
        {
            var settings = await _presetOverrideService.GetProfileSettingsAsync(profileName);
            if (!string.Equals(SelectedGameProfile?.Name, profileName, StringComparison.OrdinalIgnoreCase))
                return;

            if (!settings.Found)
            {
                GameProfileStatus = settings.ErrorMessage ?? $"Could not read '{profileName}'.";
                return;
            }

            GameSrPreset = settings.SrPreset;
            GameRrPreset = settings.RrPreset;
            GameFgPreset = settings.FgPreset;
            GameFgMode = settings.FgMode;
            GameFgMultiplier = settings.FgMultiplier;
            GameProfileStatus = GameProfilePinned
                ? "Loaded from NVIDIA driver · Pinned (protected from Update All)"
                : "Loaded from NVIDIA driver · Follows global Update All sweeps";
        }
        catch (Exception ex)
        {
            GameProfileStatus = $"Failed to read profile: {ex.Message}";
        }
    }

    [RelayCommand]
    private async Task ApplyGameProfileAsync()
    {
        if (SelectedGameProfile is not { } item || IsSavingGameProfile) return;
        IsSavingGameProfile = true;
        GameProfileStatus = $"Applying settings to '{item.Name}'...";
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
                ApplyToAllGameProfiles = false,
            };

            var res = await _presetOverrideService.ApplyProfileSettingsAsync(item.Name, GameSrPreset, options);
            if (!res.Success)
            {
                GameProfileStatus = res.ErrorMessage ?? "Apply failed.";
                ThemedMessageBox.Show(res.ErrorMessage ?? "Could not update game profile.",
                    "Game Profile Manager", MessageBoxButton.OK, MessageBoxImage.Error);
                return;
            }

            _pinnedProfiles.SetPinned(item.Name, GameProfilePinned);
            RefreshManagedGameProfiles();
            GameProfileStatus = GameProfilePinned
                ? $"Applied to '{item.Name}' in {res.ElapsedMs}ms · Pinned (protected from Update All). Restart the game to take effect."
                : $"Applied to '{item.Name}' in {res.ElapsedMs}ms. Restart the game to take effect.";
            ShowTransientStatus($"Updated profile '{item.Name}'.");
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
