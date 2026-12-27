# ZeroEngine AI Localization & De-AI Standard Workflow (v2.5.0)

> Standard authoring, translation, de-AI polishing, and 12-gate auditing workflow shared across all ZeroEngine games.

## Core Principles

1. **Never raw-translate bare tables**: Never feed raw `Key, zh-CN` sheets directly into an LLM without context, category tone, speaker voice, and locked glossary hits.
2. **Rules live in tracked data, not chat prompts**:
   - `style-guide.json` (`LocalizationStyleGuideCodec`): project tone, per-role rules (`UiLabel`, `GameplayDescription`, `NarrativeLore`, `Dialogue`, `SystemMessage`), per-locale guidelines, regional terms, and anti-pattern contrasts.
   - `voice-sheet.csv` (`LocalizationVoiceSheetCodec`): per-character persona, self/second-person pronouns (e.g., `ja-JP` `俺/私/ボク`, `ko-KR` `반말/존댓말`), catchphrases, forbidden words, and golden examples.
   - `glossary.csv` (`LocalizationGlossaryCodec`): locked gameplay/worldview terms, allowed variants, and forbidden terms.
3. **Separate translation from de-AI critique**: Every batch runs two distinct passes (Pass 1 idiomatic translation -> Pass 2 native de-AI critic), then exports a review diff before merging.
4. **Enforce deterministic gates before landing**: All 12 gates (`LocalizationAuditRunner`) run automatically—including **Gate 12 (`gate.style-deai`)** and `LocalizationReviewDiffCodec`'s stale-`SourceHash` and protected-token guards.

## 4-Stage Pipeline

### Stage 0 — Export Context-Rich Prompt Pack (JSONL)
- Use `LocalizationPromptPackCodec.BuildTablePromptPack(...)` or `BuildDialoguePromptPack(...)` (or Editor `LocalizationAuditService.ExportTablePromptPackForLocale`).
- Each JSONL record contains:
  - `referenceText`, `currentText`, `sourceHash`
  - `role`, `projectTone`, `categoryTone`, `localeGuidelines`
  - `speaker` / `listener` voice summary (for dialogue)
  - `contextBefore` / `contextAfter` (±2–3 turns)
  - `matchedGlossary` (only the terms hit in that specific line)
  - `protectedTokens` (`{0}`, `{ko:...}`, `{fr:...}`, `<buff=...>`, `<color>`, `maxUiChars`)
  - `styleFlags` (existing Gate 12 findings on `currentText`)

### Stage 1 — Pass 1: Context-Aware Idiomatic Translation
- Translate meaning, subtext, and character voice—never word-for-word literal structure.
- Preserve every item in `protectedTokens` verbatim.
- Respect every locked term in `matchedGlossary` and never emit any listed `forbidden` term.

### Stage 2 — Pass 2: Native De-AI Critic
- Independently review `referenceText` + Pass 1 output against `style-guide.json` and `voice-sheet.csv`.
- Eliminate machine-translation and LLM fingerprints:
  - `en-US`: remove AI buzzwords (`delve`, `tapestry`, `utilize`, `furthermore`, etc.), literal Chinese interjections (`Hehe`, `Haha`, `Eh?`), and stiff openers (`It seems that you...`, `Allow me to...`).
  - `ja-JP`: remove redundant textbook `あなた`, uniform `です/ます` flattening, and Chinese-calque formalisms (`飲料`, `アイドルモード`, `主武器`).
  - `zh-TW`: enforce authentic Taiwan gaming terms (`選單`, `預設`, `啟用`, `資訊`, `模組`, `網路`) rather than Mainland-to-Traditional character swaps.
  - `ko-KR`: enforce character speech level (`반말` vs `존댓말`), drop unnatural `당신`, and use `{ko:...}` after dynamic tags.
- Output structured `LocalizationReviewDiffEntry` rows with `ChangeTag` (`de-ai` / `voice` / `idiom` / `concise`) and brief `Rationale`.

### Stage 3 — Producer Golden-Sample Acceptance & Atomic Merge
- Always review a Golden Sample pack (30–50 representative dialogue lines + 20 core UI/item entries) via `LocalizationReviewDiffCodec.ToMarkdownReviewTable(...)` before scaling to a full locale.
- Apply approved rows via `LocalizationAuditService.ApplyReviewedDiffToSources(...)` (or `LocalizationReviewDiffCodec.ApplyApprovedDiffToTable(...)`), which rejects stale `SourceHash` edits and broken placeholders/tags automatically.
- Recompile single-source CSV -> `LocalizationTableAsset` and verify **0 blocking errors** across all 12 gates + review `LocalizationStyleDensityReport`.
