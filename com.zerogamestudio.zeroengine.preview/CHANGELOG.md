# ZeroEngine Preview · Change log

## 0.4.0-preview.2 · Local evaluation

将 `PreviewSessionView` 迁移至 ZeroEngine Editor UI 2.0（`ZeTheme` + `ZeNoticeBanner`），并同步更新依赖至 `com.zerogamestudio.zeroengine.editor-ui` `2.0.0-preview.1`。

Migrated `PreviewSessionView` onto ZeroEngine Editor UI 2.0 (`ZeTheme` + `ZeNoticeBanner`) and updated the Editor UI dependency to `2.0.0-preview.1`.

## 0.4.0-preview.1 · Local evaluation

新增只读会话卡，分别展示当前状态和正式运行默认值。查看时不注册预览或扫描资产。

PreviewSessionView separates session state and production defaults without registering gates or scanning assets.

The three-package compatibility trial targets Unity 2022.3.62f3 and Unity 6. Test existing
editor integrations and keep matching dependencies together when upgrading or rolling back.

## 0.3.0-preview.1 · Local evaluation

固定预览清单的观察时点，改善窄窗口的筛选布局。

Made captured gate summaries stable across later toggles and updated narrow-window filtering.

This entry describes the working copy. No package registry, customer project
or marketplace release is implied. See README.md for integration limits.
