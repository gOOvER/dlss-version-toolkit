# Changelog

All notable changes to this project will be documented in this file.

The format is based on [Keep a Changelog](https://keepachangelog.com/en/1.0.0/),
and this project adheres to [Semantic Versioning](https://semver.org/spec/v2.0.0.html).

## [0.85] - 2027-01-02

### Changed
- **Modernized Dropdown (`ComboBox`) Design**: Upgraded all dropdowns across Dashboard and Game Profiles with rounded `6px` corners, 34px minimum height, animated rotating chevron icon, green active border when open, soft drop-shadow fade popups, and rounded green-tinted selected item pills.
- **Dashboard Section Order**: Moved **Installed Versions** directly below the hero version strip, followed by the **Global Override Presets** card for a cleaner top-to-bottom reading flow (status → installed details → actions).

## [0.84] - 2027-01-02

### Added
- **Per-Game DLSS-SR Scaling / DLAA Override (`DlssSrScalingMode`)**: Added NVIDIA DRS `0x10E41DF4` (Force DLAA 100%) and `0x10E41DF5` (Custom 85%/77%/67%/58%/50% internal render scale) support to Game Profiles, `DrsBaselineStore`, and pinned preset snapshots.
- **One-Click System Health Check (`DiagnosticsService`)**: Added **Health Check** under **HELP** (and in the System Tray menu) to verify GPU/driver status, NGX writability, locked DLL detection, `nvngx_config.txt` activation, and NVIDIA App whitelist state, with one-click copy of an anonymized Markdown report for GitHub issues.
- **System Tray Quick-Actions**: Expanded the tray context menu with **Update All**, **Rescan Now**, live **DLSS Indicator On/Off** toggle, and **System Health Check**.
- **Modified-Only Filter in Game Profiles**: Added a **Modified only (N)** filter toggle alongside **Installed only** and **Pinned only** to list saved game profiles whose settings differ from the global dashboard presets.
- **Driver-Update Guard**: Tracks the last known NVIDIA driver version (`AppSettings.LastKnownDriverVersion`) and displays an actionable dashboard banner whenever a driver update is detected, with one-click **Restore My Setup** to re-apply the whitelist, unlock unsupported games, and restore all saved pinned game profile presets.
- **Full Per-Game Preset Backup & Restore (`PinnedGamePresetSnapshot`)**: Pinning a game now stores its exact SR/RR/FG presets, SR scaling/DLAA override, Frame Generation mode, and multiplier; **Export Pins** / **Import Pins** back up and restore complete per-game settings across driver clean installs or new PCs.
- **Read-Only Game Folder DLL Inspection & Expanded Launcher Detection**: Extended `InstalledGamesDetector` to cover **GOG Galaxy**, **Xbox / Game Pass**, and **Battle.net** (in addition to Steam, Epic Games, and NVIDIA App) and added a read-only **GAME FOLDER DLLS** section in Game Profiles showing bundled `nvngx_dlss*.dll` versions via `DllVersionReader`.
- **Unsaved-Changes Switch Guard & Keyboard Shortcuts**: Prompts to Save / Discard / Cancel when switching away from a game profile with unsaved edits; added `F5` (Rescan), `Ctrl+F` (focus Game Profiles search), and `Ctrl+S` (Apply to Game).
- **Headless CLI Mode (`CliRunner`)**: Added `--scan [--json]`, `--restore-pins`, and `--help` flags to `DLSSVersionToolkit.exe` for scripting and Windows Task Scheduler automation.
- **Updated README Screenshots**: Replaced the outdated dashboard screenshot with fresh v0.83 Dashboard (`docs/main-window.png`) and Game Profiles (`docs/game-profiles.png`) screenshots.

### Changed
- **Modernized Card-Based Dashboard & Game Profiles Layout**: Moved the Dashboard's global preset controls into a structured, rounded **Global Override Presets** card with equal-width 3-column preset pickers and a separated action bar; grouped the Game Profiles editor into clean **Quick Presets**, **Super Resolution & Ray Reconstruction**, and **Frame Generation** sub-cards.

## [0.83] - 2027-01-02

### Added
- **Local stdio MCP Server (`DLSSVersionToolkit.Mcp`)**: Optional Model Context Protocol server (`ModelContextProtocol` SDK) built directly on `DLSSVersionToolkit.Core` exposing read-only inspection tools (`dlss_scan`, `dlss_check_updates`, `dlss_gpu_info`, `dlss_list_games`, `dlss_get_game_profile`) by default, plus write tools (`dlss_set_game_profile`, `dlss_reset_game_profile`, `dlss_toggle_indicator`) gated behind `--allow-write`.
- **Game Profiles UX & Installed-Game Detection (`InstalledGamesDetector`)**: Added an **Installed only** filter (Steam, Epic Games, NVIDIA App), `.exe` filename search with a clear (`✕`) button, an amber **Unsaved Changes** dirty-state badge, a **vs. Global Presets** comparison card, and a two-column profile editor with linked `.exe` inspection.
- **GPU Hardware Capability Detection (`GpuCapabilityService`)**: Detects the primary NVIDIA GPU via NvAPI and classifies DLSS support by architecture tier (Blackwell RTX 50+ with MFG/Dynamic up to 6x, Ada Lovelace RTX 40 with 2x Fixed FG, Turing/Ampere RTX 20/30 with SR/RR only, and non-RTX GPUs).
- **Hardware Badge & Limitation Notices**: Displays the detected GPU and supported DLSS features in both the Dashboard and Game Profiles views, disables unsupported Frame Generation controls on RTX 20/30 or non-RTX GPUs, and caps FG mode/multiplier on RTX 40 to Fixed 2x.
- **WPF Test Project & Expanded Core Coverage**: Added `DLSSVersionToolkit.Wpf.Tests` (`net10.0-windows`) covering `MainViewModel` hardware clamping/Quick Presets and all WPF converters, added Core coverage tests for `OtaUpdateService`, `AtomicFile`, `SettingsService`, `PinnedGameProfilesStore`, `PresetOverrideService` pinned-skip logic, and `ExportService`, and enabled Cobertura code coverage summaries in CI.

### Security
- **CSV Export Formula-Injection Protection**: Hardened `ExportService.EscapeCsv` to escape carriage returns (`\r`) and neutralize leading spreadsheet formula characters (`=`, `+`, `@`, `\t`, `\r`).

### Changed
- **Redesigned Sidebar & Navigation**: Slimmed the sidebar to 236px with uniform monochrome Fluent/MDL2 icons, cleanly separated **Navigation**, **Tools**, and collapsible **Manual Tools**, added a pinned-game count badge on **Game Profiles**, moved **Rescan** into the header and the **System Status** card, removed the duplicate **Index Game Profiles** sidebar entry, and moved **Import local DLLs to NGX Staging tree** into **Settings**.
- **Hardware-Aware Quick Presets**: Updated Game Profile Quick Presets (**Quality / Path Tracing** now uses SR Preset K + RR Preset F and adapts FG to Dynamic 4x on RTX 50+, Fixed 2x on RTX 40, or Disabled on RTX 20/30; **Competitive / Low Latency** adapts FG mode accordingly) with dynamic hardware-specific tooltips.

## [0.82] - 2026-12-31

### Added
- **Game Profile Quick Presets & Pinned Filter**: Added one-click templates (**Quality / Path Tracing**, **Competitive / Low Latency**, **NVIDIA Default**), a **Pinned only** filter toggle, and JSON **Export / Import** for pinned game profiles.

### Changed
- **Dark-Themed CheckBoxes**: Replaced the default white WPF CheckBox chrome with a dark NVIDIA-green (`#76B900`) `ControlTemplate` across all windows and dialogs.
- **ViewModel Modularization**: Extracted the Game Profile Manager logic into a dedicated partial class (`MainViewModel.GameProfiles.cs`).
- **Zero Build Warnings**: Suppressed benign cross-platform `CA1416` warnings in `DLSSVersionToolkit.Core` and `DLSSVersionToolkit.Tests` for clean local and CI build logs.
- **GitHub Actions**: Switched all workflow action references in `ci.yml` and `release.yml` from commit SHAs to floating major version tags (`actions/checkout@v7`, `actions/setup-dotnet@v6`, `actions/upload-artifact@v7`, `actions/download-artifact@v8`, `softprops/action-gh-release@v3`).

### Removed
- **Unused Design & Brand Assets**: Removed the obsolete static HTML mockup (`design/mockup-v1.html`) and unused upstream brand artwork (`docs/brand/`).

## [0.81.0] - 2026-12-31

### Added
- **Game Profile Manager**: Added a dedicated **Game Profiles** tab in the sidebar (and clickable game chips under **Your Games**) to inspect and customize DLSS-SR/RR/FG presets, Frame Generation mode, and multiplier per game profile directly in the NVIDIA driver.
- **Per-Game Pinning (`PinnedGameProfilesStore`)**: Pinned game profiles are persisted atomically in `game-overrides.json` and automatically skipped during global **Update All** preset sweeps, with per-game baseline restore via **Reset Game**.

## [0.80.3] - 2026-12-31

### Fixed
- **App Update Visibility on Rescan**: Re-checks GitHub for newer toolkit releases on every **Rescan** (not only once at startup) and sends `Cache-Control: no-cache` on release checks so freshly published versions appear reliably.
- **OTA Cache Filter Source Match**: Matched `OtaCacheScanner.SourceProduction` (`NGX_OTA`) and `OtaCacheScanner.SourceStaging` (`NGX_OTA_Staging`) instead of an outdated `"OtaCache"` prefix so legacy NVIDIA OTA cache rows are properly hidden by default and counted in the **Show older OTA cache** toggle.

## [0.80.2] - 2026-12-31

### Added
- **VirusTotal Release Scan**: Automatically uploads the published `DLSSVersionToolkit.exe` to VirusTotal in `.github/workflows/release.yml` (via the `VIRUSTOTAL_API_KEY` repository secret) and appends the SHA-256 checksum and VirusTotal report link to the GitHub release notes.
- **Authors & Attribution (`AUTHORS.md`)**: Documented upstream authorship (`scubamount`) and fork maintenance (`gOOvER`) in compliance with Apache License 2.0 and `NOTICE`.

### Changed
- **Header & Window Title**: Removed the duplicate author label from the window title bar and header, displaying the live application version (`vX.Y.Z`) next to `DLSS TOOLKIT` instead.
- **Your Games Search Box**: Added a visible `Filter games…` placeholder and higher-contrast border to the games search input.
- **Documentation & Badges**: Removed non-Apache-2.0 brand header artwork from `README.md`, updated Star History to the fork, and unified the badge bar with semantic colors and an auto-pinned VirusTotal badge.

## [0.80.1] - 2026-12-31

### Changed
- **Native Dark Title Bar**: Applied Windows dark title bar and true-black caption (`DWMWA_USE_IMMERSIVE_DARK_MODE` / `DWMWA_CAPTION_COLOR`) globally to all application windows and dialogs.
- **Two-Column Settings Window**: Refactored `SettingsDialog` into a two-column layout (`PATHS` on the left, `BEHAVIOUR` and `UPDATE SOURCES` on the right) so all options fit without vertical scrolling.
- **Dashboard Layout & OTA Cache Filter**: Left-aligned the preset pickers and action buttons with the dashboard card and added a **Show older OTA cache** toggle above the **Installed Versions** table (hiding legacy older OTA cache rows by default while keeping the newest entry per source visible).

## [0.80] - 2026-12-31

### Added
- **Application Icon**: Multi-resolution Windows icon (`src/DLSSVersionToolkit/Assets/app.ico`, 16–256 px) embedded in the single-file executable, window title bar, taskbar, and system tray (`TaskbarIcon`).
- **Opt-In NVIDIA OTA Payload Sync (`OtaUpdateService`)**: Wired verified NVIDIA OTA payload downloads (HTTPS only, published SHA-256 sidecar, x64 PE check, NVIDIA Corporation Authenticode verification) into **Update All** when both the OTA preference and redistribution acceptance are enabled in Settings.
- **Games Filter**: Live search box above the **Your Games** section to filter indexed game profiles by name.
- **JSON Source Generation (`ToolkitJsonContext`)**: Compile-time `System.Text.Json` serialization for `AppSettings`, `OverrideManifest`, `DrsBaseline`, `OverrideBaseline`, `ProfileIndex`, and `UpdateRunReport`.
- **Release Guards (`tests/release-guards.sh`)**: Automated CI checks for release ancestry, version matching, and Winget/Scoop manifest integrity.

### Changed
- **Toolchain & Runtime (.NET 10)**: Upgraded all projects and CI workflows to `.NET 10` (`global.json` pinned to `10.0.403`) with `PublishReadyToRun` enabled for faster single-file startup.
- **Parallel Scanning**: `ScanService.ScanAllAsync` now scans NGX/OTA cache, AnWave, and Streamline concurrently off the UI thread while preserving deterministic result ordering.
- **.NET 10 Networking & Concurrency**: Switched all HTTP services to shared `SocketsHttpHandler` instances with `PooledConnectionLifetime` and `AutomaticDecompression = DecompressionMethods.All`; adopted `System.Threading.Lock`, `ConcurrentDictionary`, `[GeneratedRegex]`, `SHA256.HashData`/`HashDataAsync`, and `Convert.ToHexStringLower`.
- **Auto-Updater Target**: Pointed `AppUpdateService` to `gOOvER/dlss-version-toolkit` releases.
- **Dependencies**: Updated `SharpCompress` to `0.51.0`, `Microsoft.NET.Test.Sdk` to `18.13.0`, `coverlet.collector` to `10.1.1`, and `xunit.runner.visualstudio` to `4.0.2`.

### Security
- **Strict NVIDIA Authenticode Verification**: Hardened `WindowsAuthenticodeVerifier` to verify the full Windows trust policy (`WinVerifyTrust` with revocation and timestamp checks) and require certificate organization `O=NVIDIA Corporation`.
- **Signed Downloads Across All Channels**: Enforced x64 PE + NVIDIA Authenticode verification on `DlssDownloadService`, `StreamlineDownloadService`, `AnWaveAutoService` DLL extraction, and `OtaPayloadDownloader` (upgraded from a 2-byte `MZ` check to full x64 PE header validation, rejecting ARM64 payloads).
- **Atomic File Writes (`AtomicFile`)**: Rolled out `Flush(true)` + `File.Replace` across `SettingsService`, `OverrideManifestService`, `DrsBaselineStore`, `OverrideResetService`, `AnWaveAutoService`, `ProfileIndexStore`, `WhitelistService`, and `UpdateRunReport` so writes succeed even while readers hold handles on Windows.

### Fixed
- **Rollback & Backup Safety**: Preserved the oldest backup snapshot until a restore finishes, isolated rollback copies for whitelist (`.whitelist.bak`) and unlock (`.bak`), recovered displaced release folders before retrying restores, and rolled back interrupted DLL upgrades cleanly.
- **Error Handling & Warnings**: Returned structured error results instead of throwing in `AnWaveAutoService.ExtractGlomFromCacheAsync`, corrected access-denied guidance on `nvngx_config.txt`, guarded `ShowTransientStatus`, and resolved all non-CA1416 compiler and test warnings (including `ThemedMessageBox` nullability).
- **Long Paths & Numeric Versions**: Added Windows long-path support and numeric fallback parsing for DLL version resources containing build labels.

### Removed
- **Dead PowerShell Prototype (`001-dlss-version-checker`)**: Removed unused `src/DLSSVersion/*.psm1`, `src/DLSSVersion.psd1`, `src/DLSSVersion.psm1`, `check-dlss-versions.ps1`, `install.ps1`, `tests/DLSSVersion.Tests.ps1`, and `specs/001-dlss-version-checker/`.
- **Unused C# Fields**: Removed dead constants/fields in `BackupService` and `StreamlineDownloadService`.

## [0.79] - 2026-10-05

### Fixed
- `DrsBaselineStore.EnsureCreated` now throws `IOException` if writing the baseline to disk fails instead of silently keeping an in-memory-only baseline; startup surfaces the error naming `%APPDATA%\DLSSVersionToolkit`.
- Indicator baseline capture runs in its own `try` block so a failure cannot mask DRS baseline creation.

### Changed
- Updated test packages (`coverlet.collector` 10.1.0, `Microsoft.NET.Test.Sdk` 18.10.1, `xunit.runner.visualstudio` 4.0.0).

## [0.78] - 2026-10-05

### Security
- Split `release.yml` into a read-only `build` job and a separate `contents: write` `publish` job that re-verifies artifact SHA-256 checksums without running project code; pinned all GitHub Actions to full commit SHAs.

### Added
- Runtime-aware self-updater: publishes `DLSSVersionToolkit.runtimeconfig.json` alongside releases and refuses updates whose required `.NET` runtime is missing or unreadable.

### Fixed
- Progress status line now displays whenever non-empty and clears transient confirmations automatically (`ShowTransientStatus`).
- Header status pill displays `NOT CHECKED` until all version feeds answer instead of claiming `UP TO DATE` before a scan or on a dead feed.
- Removed dead code (`FileLogger.cs`, unused `Microsoft.Extensions.Logging` reference, unused ViewModel properties and converters).

## [0.77] - 2026-10-05

### Added
- `DrsBaselineStore` to capture per-profile pre-toolkit DRS values lazily before first write so **Reset all overrides** restores original NVIDIA App presets where trusted.

### Fixed
- Per-feature preset gating: leaving SR at Default no longer skips RR/FG or turns them off.
- Fixed `HasRunSteps` change notification so the **Last Run** panel appears reliably.
- Reported failed `net start` calls instead of swallowing them in Debug logs.
- Distinguished unreadable whitelist files (`WhitelistState.Unreadable`) from `Applied`.
- Made AnWave archive downloads atomic with `Content-Length` validation.
- Prevented background scan timer ticks from running mid-mutation.

## [0.76] - 2026-09-23

### Added
- **Reset all overrides** action with pre-toolkit baseline capture and safety backup.
- Live feed-health indicator and Settings snapshot with **Restore previous**.

### Fixed
- Added production OTA root candidate resolution (`d6e9b45e…` first) with visible feed-failure reporting.
- Restricted Streamline SDK asset selection and extraction strictly to x64 (`AMD64` COFF machine verification).
- Queued scans with `SemaphoreSlim` instead of dropping post-update rescans.
- Aligned global preset reader with writer (`BaseProfile`) and read `nvngx_config.txt` back from disk for override status.

[Unreleased]: https://github.com/gOOvER/dlss-version-toolkit/compare/v0.82...HEAD
[0.82]: https://github.com/gOOvER/dlss-version-toolkit/releases/tag/v0.82
[0.81.0]: https://github.com/gOOvER/dlss-version-toolkit/releases/tag/v0.81.0
[0.80.3]: https://github.com/gOOvER/dlss-version-toolkit/releases/tag/v0.80.3
[0.80.2]: https://github.com/gOOvER/dlss-version-toolkit/releases/tag/v0.80.2
[0.80.1]: https://github.com/gOOvER/dlss-version-toolkit/releases/tag/v0.80.1
[0.80]: https://github.com/gOOvER/dlss-version-toolkit/releases/tag/v0.80
[0.79]: https://github.com/gOOvER/dlss-version-toolkit/releases/tag/v0.79
[0.78]: https://github.com/gOOvER/dlss-version-toolkit/releases/tag/v0.78
[0.77]: https://github.com/gOOvER/dlss-version-toolkit/releases/tag/v0.77
[0.76]: https://github.com/gOOvER/dlss-version-toolkit/releases/tag/v0.76
