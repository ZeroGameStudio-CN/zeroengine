# ZeroEngine Favorites

Editor-only personal grouped asset & prefab favorites, quick-switcher popup, and prefab history tool for Unity 6+ built on the ZeroEngine Editor UI 2.0 Design System.

## Features

- **Per-workspace local persistence**: Stores personal groups and entries atomically in `UserSettings/ZeroEngine/Favorites.json` (with `.bak` recovery and schema/corrupt-file protection) and prefab history in `UserSettings/ZeroEngine/FavoritesPrefabHistory.json`, keeping Plastic/Git working copies clean.
- **Stable asset identity (`GUID + localFileId`)**: Tracks moved/renamed assets and sub-assets accurately. Assets temporarily absent across VCS branches stay preserved as unavailable (`暂不可用`) rather than being silently deleted, and never auto-rebind to a different GUID by path.
- **Multi-group membership & aliases**: Pin the same Prefab, ScriptableObject, Scene, Material, or Folder into multiple task groups with Morandi color rails, custom display aliases, and notes without renaming original files.
- **Zero-friction drag & drop**: Drag assets from Project into any group, reorder across groups, or drag favorite assets directly into Scene View, Hierarchy, or Inspector ObjectFields without stealing current `Selection`.
- **Three access surfaces**:
  - Dockable UI Toolkit window (`ZGS/常用收藏` or `Window/ZeroEngine/Favorites`)
  - Instant hotkey quick-switcher popup (`Alt+Shift+F`, `ZGS/快捷收藏浮窗`)
  - ZeroEngine Dashboard embedded panel (`ZGS > 工作台 > 常用收藏`)
- **Optional Data Manager bridge**: When `com.zerogamestudio.zeroengine.data-toolkit` is present, `[ManageableData]` ScriptableObjects can jump directly into Data Manager without adding a hard package dependency.

## Install

Pin `com.zerogamestudio.zeroengine.favorites` and `com.zerogamestudio.zeroengine.editor-ui@2.0.0-preview.4` together in `Packages/manifest.json`.
