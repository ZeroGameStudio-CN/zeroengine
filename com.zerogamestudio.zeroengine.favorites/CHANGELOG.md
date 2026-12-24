# Changelog

## 0.1.0 - Unreleased

- Initial Editor-only release of ZeroEngine Favorites.
- Added workspace-scoped atomic JSON persistence under `UserSettings/ZeroEngine/` with `.bak` recovery and fail-closed corrupt/future-schema protection.
- Added multi-group favorites, `GUID + localFileId` identity resolution, non-destructive missing-asset preservation, group JSON export/import, and automatic Prefab Stage history tracking.
- Added UI Toolkit dockable window, hotkey quick-switcher popup (`Alt+Shift+F`), Project context menus, Dashboard IMGUI workspace panel, and optional Data Toolkit bridge.
