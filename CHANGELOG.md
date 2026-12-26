# Changelog

All notable changes to **CheckLocalizations Reforged** are documented in this file.

The format is based on [Keep a Changelog](https://keepachangelog.com/en/1.0.0/),
and this project adheres to [Semantic Versioning](https://semver.org/spec/v2.0.0.html).

## [Unreleased]

### Added
- **Reforged Edition (`v4.0.0`)**: Forked and turbocharged under **NiteForge** (`CheckLocalizations Reforged`, MIT License, preserving original Extension ID `playnite-checklocalizations-plugin` and full attribution to `Lacro59`).
- **50-Item Steam Batch Prefetch (`IStoreBrowseService/GetItems/v1`)**: Fetches `supported_languages` (exact **UI**, **Audio**, and **Subtitles** flags across all 30 Steam languages) for 50 Steam games per single HTTP request with 3× parallel batching and live progress bar updates — scanning 3,000+ Steam games in seconds instead of ~90 minutes.
- **Bounded Parallel Refresh (6 Workers)**: Overrode `LocalizationsDatabase.Refresh` with Phase 1 Steam batch prefetch + Phase 2 6-worker parallel refresh inside `BufferedUpdate()` with real-time progress and cancellation.
- **Modern SDK-Style Build & CI**: Converted `CheckLocalizations.csproj` to SDK-style `net462`, added `build.ps1`, `.github/workflows/build.yml`, `CONTRIBUTORS.md`, `.github/FUNDING.yml`, and NiteForge branding assets.

### Changed
- **Removed Hardcoded `Thread.Sleep(1000)`**: Eliminated the 1-second sleep per game in `LocalizationsApi.GetLocalizations` (which alone wasted 50 minutes on a 3,000-game library).
- **Smart Steam-First Strategy**: Uses Steam's full UI + Audio + Subtitles data immediately when available and only falls back to PCGamingWiki MediaWiki parsing when Steam has no localization data (e.g., GOG, Epic, DRM-free, or unlisted titles).
