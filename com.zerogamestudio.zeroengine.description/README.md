# ZeroEngine Description

Engine-agnostic semantic template compilation, pluggable reference/value resolution, structured description documents, and data-driven Unity presentation.

## Architecture

- **`ZeroEngine.Description` (`Runtime/Core`)**: Pure C# (`noEngineReferences: true`). Zero Unity, UI, localization storage, or game-domain dependencies.
  - 8 core contracts: `SemanticRef`, `ValueRef`, `MessagePlan`, `ResolvedValue`, `DescriptionDocument`, `DescriptionRegistry`, `DescriptionDiagnostic`, `DependencySet`.
  - 3 core operations on `DescriptionEngine`: `Compile(template, schema)`, `Resolve(plan, context)`, `Compose(input)`.
  - Extensible via `ISemanticNamespaceHandler`, `ILegacySyntaxAdapter`, `IValueSlotProvider`, and `ISemanticReferenceResolver`.
  - Supports locale-specific surface forms (e.g., `{buff:Bleed|text=кровотечении}`) while preserving canonical identity, semantic roles, and glossary linking.
  - Shared `DescriptionTemplateValidator` for runtime and CI localization quality gates.
- **`ZeroEngine.Description.Unity` (`Runtime/Unity`)**: Data-driven `DescriptionThemeAsset`, `DescriptionLayoutAsset`, TMP `DescriptionMarkupRenderer`, auto-wrapping uGUI `DescriptionChipStripView`, and structured `DescriptionDocumentCardView`.

## Version

`0.1.0-preview.1` - Initial frozen v0.1 contracts, pure-C# semantic engine, CI validator, and Unity theme/chip/card renderer.
