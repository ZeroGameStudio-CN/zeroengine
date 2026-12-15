# Asset Store Technical & Compliance Checklist — ZeroEngine Inspector

Pre-submission audit record for standalone commercial distribution (`Assets/ZeroEngine/Inspector/`).

## 1. Architecture & Packaging Hygiene
- [x] **Single root folder**: Commercial exporter packs everything cleanly under `Assets/ZeroEngine/Inspector/` (`EditorUI/`, `Preview/`, `Inspector/`, `Samples/`, `Documentation/`).
- [x] **No UPM modification required**: Verified zero-UPM `Assets/` drop-in import compiles with 0 errors and 0 warnings on a clean blank project.
- [x] **Isolated namespaces & CSS**: All C# types live under `ZeroEngine.EditorUI.*`, `ZeroEngine.Preview.*`, `ZeroEngine.Inspector.*`; all USS selectors are scoped strictly under `.ze-root` (zero leakage to Unity built-in windows).
- [x] **No internal test clutter in commercial export**: `Tools/Packages/Export-InspectorCommercialBundle.ps1` strips `Tests/` and dev-only metadata automatically.
- [x] **Complete `.meta` coverage**: Every script, `.uss`, `.asmdef`, `.asset`, `.prefab`, and directory ships with deterministic `.meta` files and unique GUIDs.

## 2. Dependencies & Compatibility
- [x] **Zero third-party commercial dependencies**: Zero references to `Sirenix.*` outside `Editor/Odin/` (`defineConstraints: ["ODIN_INSPECTOR"]`).
- [x] **Zero SRP / TMP dependencies**: No URP, HDRP, or TextMeshPro hard references; works across Built-in, URP, and HDRP.
- [x] **Unity 2022.3 LTS compile floor**: Verified against official Unity `2022.3.62f3` reference assemblies (`C# 9.0` / `netstandard2.1`, 0 errors, 0 warnings).
- [x] **Unity 6 runtime & UI verification**: Verified on `6000.3.10f1` (`Assets/` zero-UPM), `6000.6.9f1` (EditMode + Odin + Pipeline), and `6000.7.0f1` (production POB project).

## 3. Runtime Safety, Privacy & Legal
- [x] **No hidden networking / telemetry**: Automated bundle audit confirms zero `UnityWebRequest`, `System.Net.Http`, `WebClient`, or background phone-home calls.
- [x] **No hardcoded local paths or credentials**: Automated audit confirms zero workstation-specific absolute drive paths, API keys, or tokens inside package files.
- [x] **Default-off & reversible**: Shared Inspector starts disabled; does not alter user assets on import or window open.
- [x] **Licensing**: First-party MIT `LICENSE.md` and `Third Party Notices.txt` included at bundle root.
- [x] **Offline documentation**: Bilingual `README.md`, `Documentation/README.zh-CN.md`, and `Documentation/QuickStart.md` included directly in the package.

## 4. Remaining Human-Only Publisher Portal Steps (Not Automated)
- [ ] Upload verified `.unitypackage` via Unity Asset Store Publisher Portal & Unity Asset Store Tools.
- [ ] Upload store key art (Cover `1600×1200`, Card `420×280`, Social `1200×630`) and attach verified screenshots + `ze-inspector-workflow-demo.mp4` link.
- [ ] Set pricing tier, support email/Discord URL, and submit for Unity Asset Store review.
