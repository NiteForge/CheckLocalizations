<div align="center">
  <img src=".github/assets/social-banner.png" alt="CheckLocalizations Reforged Banner" width="100%" />

  # CheckLocalizations Reforged

  **Ultra-fast game localization scanner for Playnite — 50-item Steam batching (UI, Audio & Subtitles) + PCGamingWiki & RetroAchievements.**

  [![Build](https://github.com/NiteForge/CheckLocalizations/actions/workflows/build.yml/badge.svg)](https://github.com/NiteForge/CheckLocalizations/actions/workflows/build.yml)
  [![GitHub Release](https://img.shields.io/github/v/release/NiteForge/CheckLocalizations?include_prereleases&label=Version&color=brightgreen&logo=github)](https://github.com/NiteForge/CheckLocalizations/releases/latest)
  [![Playnite](https://img.shields.io/badge/Playnite-Desktop%2010+-7c3aed?logo=gamepad&logoColor=white)](https://playnite.link)
  [![License](https://img.shields.io/badge/License-MIT-blue.svg)](LICENSE)
  [![Support](https://img.shields.io/badge/Support-donate.goover.dev-ff69b4?logo=ko-fi&logoColor=white)](https://donate.goover.dev)
</div>

---

## ✨ What's New in Reforged (`v4.0.0`)

- **Up to 100× Faster Library Scans**:
  - Removed the hardcoded `Thread.Sleep(1000)` per game.
  - Added **50-item Steam `IStoreBrowseService/GetItems/v1` batch prefetch** returning exact **UI**, **Audio**, and **Subtitles** support across all 30 Steam languages in ~5 seconds for 3,000 Steam games.
  - Added **6-worker bounded parallel refresh** with `BufferedUpdate()` and cancel support.
  - Smart Steam-first fallback: skips slow PCGamingWiki HTML scrapes when Steam already provides complete UI + Audio + Subtitles data.
- **Drop-In Theme Compatibility**: Keeps the original Extension ID (`playnite-checklocalizations-plugin`) so all theme controls (`CheckLocalizations_PluginFlags`, `CheckLocalizations_PluginListLanguages`, etc.) work seamlessly.

---

## 🤝 Contributors & Support

- See [CONTRIBUTORS.md](CONTRIBUTORS.md) and [CHANGELOG.md](CHANGELOG.md).
- Support my Playnite Reforged projects at [donate.goover.dev](https://donate.goover.dev).
