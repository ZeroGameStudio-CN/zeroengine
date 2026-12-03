# ZeroEngine Asset Budget

ZeroEngine Asset Budget 是跨项目的纯 **Editor-only** 资源包体与内存预算审计工具（零运行时程序集、零包体侵入），接入 `ZGS > 工作台` 提供只读扫描、安全项确认修复、JSON 报告导出及 EditMode 回归门禁辅助。

## 核心能力

- **贴图显存与导入审计**：
  - 识别超出阈值的未压缩 `RGBA32` 贴图并估算 `BC7 (CompressedHQ)` 显存与包体节省（自动跳过 `NormalMap`、非 4 倍数尺寸及默认跳过 `FilterMode.Point` 像素图）；
  - 识别开启 `isReadable` 造成 CPU+GPU 双倍常驻内存的贴图（仅告警，需人工确认无脚本读像素）；
  - 识别开启 `mipmapEnabled` 的 2D `Sprite` 贴图（多占 33% 显存）。
- **静态网格审计**：扫描超过体积阈值的 `.asset` 网格，报告 `m_IsReadable = true` 与 `m_MeshCompression < Medium (2)`。自动安全修复仅启用压缩，不自动关闭 `m_IsReadable`（避免误伤 `MeshCollider` 或运行期网格读取）。
- **长音效内存审计**：扫描 `DecompressOnLoad` 且时长超过阈值的 `AudioClip`，估算解码常驻 PCM 内存并支持安全切换为 `CompressedInMemory`。
- **超大字体文件审计**：扫描超过体积阈值的 `.ttc/.otf/.ttf` 字体二进制（提示通过外部子集化工具按语言表裁剪）。

## 安装与入口

在消费项目中通过 ZE Registry 或固定测试 commit 的 Git UPM 依赖安装：

```json
"com.zerogamestudio.zeroengine.asset-budget": "https://github.com/ZeroGameStudio-CN/zeroengine.git?path=com.zerogamestudio.zeroengine.asset-budget#<tested-commit>"
```

同时确保与 `com.zerogamestudio.zeroengine.editor-ui` 及 `com.zerogamestudio.zeroengine.dashboard` 处于同一已验证版本队列。安装后从 `ZGS > 工作台` 的「质量与性能 → 资源与内存预算」打开面板，或右键 `Create > ZeroEngine > Asset Budget > Asset Budget Profile` 创建项目配置档。

## EditMode 回归门禁示例

```csharp
var report = AssetBudgetScanner.Scan(profile);
string summary = AssetBudgetScanner.FormatSummary(report);
Assert.That(report.findings.FindAll(f => f.severity == BudgetSeverity.Error), Is.Empty, summary);
```

## 安全边界

- 默认扫描为纯只读操作，不会修改任何资源或触发版本库提交。
- 批量修复必须经弹窗显式确认，且仅处理 `autoFixSafe == true` 的项（`NormalMap`、`FilterMode.Point`、`isReadable` 均不自动修改）。
