# ZeroEngine Console

Consolidated developer console suite: core parser/registry, unified Terminal/Quick/Commands frosted-glass uGUI visual studio, Quantum Console adapter, test session helpers, and optional Unity Pipeline CLI bridge.

## Unified Visual Studio & Frosted Backdrop Blur (1.6.0 / 1.6.2)

- **Unified 3-Mode Single Window (`ConsoleViewMode`: `Terminal` / `Quick` / `Commands`)**: Switch seamlessly inside the same `NativeConsole` window (`ViewMode`, `SetViewMode(mode)`, `Open(mode)`, `Toggle(mode)`), persisted per profile via `ConsolePreferencesData.ActiveViewMode`. All visual actions execute through the shared `ConsoleSession` pipeline, recording into history, output logs, and the shared single-line bottom status bar. `NativeConsole.DefaultPosition` configures the default unclamped window anchor (preserving `(16, 16)` when unset), and a top `HeaderScrim` keeps title pills readable over bright backgrounds.
- **Terminal Readability, Highlighted 3-Column Completion & Partial Selection (1.6.2)**: `ConsoleVisualCatalogHelper.SanitizeRichTextTags` strips Unity/TMP markup tags (`<color=...>`, `<b>`, `<size=...>`, etc.) from logs and copy output while preserving C# generics (`<int>`, `List<string>`) and comparisons. Consecutive identical non-echo log entries collapse automatically with a `[×N]` badge before the 256-row window cap. Single-click copies a log line and double-click opens a pooled read-only inline selection overlay (`Ctrl+C` / `Esc`) for partial-line text copying. Prefix-matching command completions display muted inline ghost text right at the caret (`RightArrow` to accept), and the completion popup aligns command name (with matched-character highlighting), description, and compact right-aligned parameter signatures across three crisp columns with a 2px active row indicator.
- **Quick Panels Registry (`ConsoleQuickPanelRegistry` & `ConsoleHost.QuickPanels`)**: Projects register domain tabs (`ConsoleQuickTab` -> `ConsoleQuickSection` -> `ConsoleQuickItem.Action` / `PresetStrip` / `CommandForm` / `LiveReadout`) via `host.RegisterQuickTab(module, tab)` / `host.RegisterQuickTabs(module, tabs)` with disposable leases. Dynamic sections refresh in place without clobbering static form inputs or scroll position, and provider exceptions degrade cleanly to a warning readout.
- **Auto-Generated Command Studio (`ConsoleVisualCatalogHelper`)**: Automatically groups policy-visible commands by semantic domain (skipping generic verb tokens such as `add`/`change`/`clear`/`unlock` to resolve the target domain), supports fuzzy/Chinese/acronym search, ellipsizes long command rows with hover full-text hints, renders typed controls (`bool` toggles, `enum` pills, `Vector3` & consecutive `x/y/z` triplets, async completer chips with shared-prefix middle-elision via `ComputeCommonPrefixLength` / `FormatChipLabel` so long asset IDs preserve their distinguishing tails), and synthesizes `ConsoleLexer`-safe command lines omitting trailing defaults.
- **Universal Frosted Glass Backdrop Blur (`NativeConsole.BackdropBlurEnabled`, default `true`)**: Captures the active scene camera once on open (and once after command completion, or manually via `RefreshBackdropBlur(Camera)`) into a 1/6-resolution `RenderTexture` (~100 KB VRAM), applies a 3-pass 4-tap Kawase blur (`Hidden/ZeroEngine/ConsoleBackdropBlur`, zero `multi_compile` variants, URP/Built-in/HDRP compatible), layers a 78% smoked obsidian dark tint with a single-mesh zero-overdraw hollow 1px frost rim (`ConsoleSurface`), and releases all `RenderTexture`s and UI trees immediately on close (0 KB VRAM / 0 B GC idle). Automatically falls back to an 88% dark surface when no camera or blur shader is available.

## Private-channel passcode gate & sequence matcher (1.5.0 / 1.5.1+)

- **`ConsoleAccessOptions(..., requirePasscodeOnPrivateChannel: true)`** (`ZeroEngine.Console.Core`): keeps verified Tier 2 trusted private channels (e.g. Steam `pobtest`/`pobtest2`/`pobsmoke`) locked and untainted by default (`CanOpenConsole == false`, `IsPrivateChannelPasscodeRequired == true`, `IsTainted == false`) until unlocked via `gate.UnlockPrivateChannelWithPasscode(taintGameplay: true)`. Retail/public/beta/demo/unverified channels remain strictly fail-closed and never set `IsPrivateChannelPasscodeRequired`. Ending the channel session (`UpdateChannel(None)`) or calling `Lock()` automatically revokes access and resets the passcode requirement.
- **`ConsoleSequenceMatcher<T>` / `ConsoleSequenceMatcher.Advance<T>`** (`ZeroEngine.Console.Core`): reusable pure-C# KMP / sliding-window sequence matcher for project-supplied passcodes and key combos (`char`, `KeyCode`, `UnityEngine.InputSystem.Key`, or custom tokens) without embedding any secrets in ZeroEngine. Includes `AdvanceWithTimeout` / `ResetIfTimedOut` (1.5.1) for deterministic idle expiration.
- **`ConsoleAccessController.ConfigurePrivateChannelPasscode` / `ConfigurePrivateChannelKeyPasscode`** (`ZeroEngine.Console.UI`): optional zero-glue passcode listener on verified private channels (`IsPrivateChannelPasscodeRequired`), supporting optional UI-state predicates, unlock callbacks, taint latching, configurable idle input timeout (`inputTimeoutSeconds`, default 3s), and both text and non-printable key sequences across Legacy Input and Unity Input System.

## Test helpers & AI-native Unity Pipeline CLI bridge (1.2.0 / 1.3.0+)

- **`ConsoleLeases.Combine(...)`** (`ZeroEngine.Console.Core`): combines multiple module or converter `IDisposable` handles into one idempotent handle that disposes in reverse order and preserves all failures.
- **`ConsoleBatch`** (`ZeroEngine.Console.Core`): `ParseScript(string)` + `ExecuteAsync(...)` sequential multi-command execution with stop-on-error and ring-buffer-safe per-step output delta slicing.
- **`ConsoleHost.Active` / `TryGetActive` / `GetActiveHosts` / `CompleteAsync` / `ExecuteBatchAsync`** (`ZeroEngine.Console.Unity`): tracks currently enabled `ConsoleHost` instances in-memory (preferring initialized hosts, zero scene scanning) and exposes host-level completion and batch execution.
- **`ConsoleTestSession.Create(...)`** (`ZeroEngine.Console.Unity`): creates a self-contained headless `ConsoleSession` with `UnityConsoleValues`, `UnityConsoleValueFormatter`, `CompleteAsync`, `ExecuteBatchAsync`, `ExecuteScriptAsync`, and optional `ConsoleCommonCommands` for EditMode/PlayMode and automated tests.
- **`ConsoleDataProjection.ToSerializable(object)`** (`ZeroEngine.Console.Unity`): converts Unity structs (`Vector2/3/4`, `Quaternion`, `Color`, `Rect`, `Bounds`, `UnityEngine.Object`) and plain DTOs into cycle-safe JSON-serializable payloads.
- **Optional Unity Pipeline CLI bridge** (`ZeroEngine.Console.Pipeline`, compiled only when `com.unity.pipeline` `[1.0.1,2.0.0)` is installed and `UNITY_EDITOR || DEVELOPMENT_BUILD` is defined — supports both Unity Editor and Development Player builds, stripped in Release builds):
  - `ze.console status`: inspect PlayMode, active `ConsoleHost`, command count, and output count.
  - `ze.console list [--filter] [--module]`: returns every authorized command with structured `parameters` schema (`name`, `type`, `optional`, `variadic`, `defaultValue`, `description`, `enumValues`).
  - `ze.console complete --line "<partial>" [--caret] [--limit]`: query live command/argument completions and parameter hints without executing.
  - `ze.console exec --line "<cmd>" [--timeout] [--require-play-mode]`: execute one command and return both human `message` / `formattedData` and structured JSON `data` + `outputs`.
  - `ze.console batch --script "<lines>" [--stop-on-error] [--timeout] [--require-play-mode]`: execute a multi-line setup/probe sequence in one CLI roundtrip with per-step structured `data`.
  - `ze.console output [--limit]` / `ze.console clear`: read or clear session output history.

---

<!-- Consolidated module: com.zerogamestudio.zeroengine.console -->

# ZeroEngine.Console

Implementation candidate. This package owns native command contracts and a
frontend-independent execution pipeline. Projects explicitly register modules;
gameplay packages do not acquire a Console dependency.

The pure `ZeroEngine.Console.Core` assembly references neither Unity nor Quantum
Console. Unity hosting and frontends are separate boundaries. See the
[protocol specification](https://github.com/ZeroGameStudio-CN/zeroengine/blob/main/docs/specs/2026-11-10-native-console.md) for the slice
and migration gates. No consumer adoption or release is established by this source.

```csharp
using ZeroEngine.Console;
using System.Threading.Tasks;

var registry = new ConsoleRegistry();
var session = new ConsoleSession(registry);
var registration = registry.Register("project", new[] {
    new ConsoleBinding(
        new ConsoleCommand("project.echo", "project-echo", "project", "Echo a value.",
            new[] { new ConsoleParameter("value", typeof(string)) }),
        (context, args, token) => Task.FromResult(ConsoleResult.Success(args.Get<string>(0))))
});
var result = await session.ExecuteLineAsync("project-echo \"中文 value\"",
    new ConsoleCaller(ConsoleEnvironment.Editor));
```

Dispose registrations when a module unloads, then dispose the session and registry
when their owner ends. A Unity owner can use `ConsoleHost`; its dispatcher keeps
handlers on the main thread, including calls submitted from a worker.

New Inspector hosts default to **On Demand**. The first open or a main-thread
`ExecuteAsync` creates the registry and session. Register project modules from
`Started` to catch that activation, or call `Initialize()` on the main thread
before worker submissions. Existing serialized hosts keep **On Enable** mode.
Explicit Unity log capture initializes the host as soon as access permits it.

The registry reuses its sorted catalog until a module registers or unloads.
Discovery and completion still check the current caller and policy on every
request; returned command arrays remain caller-owned snapshots. Execution links
module/session cancellation with an optional caller token and creates a deadline
timer only when requested. Cancelling an uncooperative handler keeps the session
busy until that handler ends, without replaying it or claiming rollback.

`RegisterOverloads(module, bindings)` explicitly registers a command family with
distinct stable IDs and a shared name/aliases. Ordinary `Register` still rejects
duplicate names; another registration cannot append to or shadow a family.
Each name has at most 32 variants. Text dispatch prefers fixed arity, then defaults,
then variadic parameters; within that shape, typed conversions precede unquoted
string fallback, while quoted strings prefer string parameters. Equally valid
conversions return `ambiguous-overload` without calling a handler; use its stable
ID to select explicitly. Typed invocation prefers exact supplied types.
Converters can be consulted for multiple variants and must be free of business
side effects. Chosen arguments are reused rather than converted again.
Completion deduplicates insertion values and hints expose only policy-visible
alternative signatures through `ConsoleCommandHint.Alternatives`.

Built-in scalar conversion includes `byte`, `sbyte`, `short`, `ushort` and `char`
alongside the larger integer, floating-point, decimal, bool, enum, string and Guid
types. Integer bounds are enforced; `char` requires one UTF-16 code unit. Nullable
and array conversion reuse the same rules, with explicit custom converters taking
precedence for their registration lifetime.

`ConsoleHost` also supplies `Vector2/3/4`, `Vector2Int/3Int`, `Quaternion`, `Color`
and `Color32` conversion. Use comma-separated components, optionally enclosed in
parentheses or brackets; vector/quaternion component counts must match the type.
Colors accept normalized RGB/RGBA components, HTML/named colors and `0xRRGGBB[AA]`.
Nonfinite components, integer overflow and colors outside `[0,1]` are rejected.
These rules also compose with nullable values and arrays.

The pure core keeps its parameterless `ConsoleValues` constructor and engine
independence. `new ConsoleValues(fallback)` supplies an explicit conversion
fallback after built-ins; return false with no error for an unclaimed type.
Type-specific `Register` converters take precedence and disposing their handle
restores the default behavior. No value or scene-object cache is created.

Standard generic collections also accept `[item, item]`, including nested values.
List/collection interfaces use `List<T>`, set interfaces use `HashSet<T>`; queue
and stack construction follows their normal enumerable constructors. Dictionaries
use `[(key, value), (key, value)]` and reject duplicate or null keys. Explicit
converters and the existing fallback retain priority over these collection rules.

Numeric arithmetic is opt-in through `session.Values.EnableArithmetic = true`.
It supports `+ - * / %`, unary signs and parentheses, with bounded depth/work,
invariant literals and checked numeric ranges. Integer division truncates at each
division. Enclose an expression containing spaces in parentheses or quotes so it
remains one command argument. It does not evaluate C#, functions or object access.

`session.Macros = new ConsoleMacros()` opts that session into explicit `#name`
substitution. `Define`, `Remove`, `Clear` and `Snapshot` belong to its owner;
expansion is bounded and cycles fail before any handler runs. History keeps the
typed line, and expanded commands still pass the normal parser and live policy.
Unknown names remain unchanged. Caret hints use the expanded parameter index,
while applying a completion preserves the original macro, quotes and suffix.
`#name` completion respects the target command's live policy. Cycles fail without
calling providers, and an async response is discarded if definitions changed.
Names are case-sensitive, cached until mutation, and limited to 256 per session.

`ConsoleMethodBinding.Create` explicitly binds one selected `MethodInfo` and an
optional instance. It maps optional/params parameters, injects `CancellationToken`
and awaits `Task`/`Task<T>` and `ValueTask`/`ValueTask<T>` exactly once. A returned `ConsoleResult` preserves its business
status; ordinary values become data, while void/untyped tasks remain unconfirmed.
Async void, custom awaitables and ref/out/pointer parameters require
explicit adapters. `CreateGeneric` closes an explicitly supplied method and type
list, checking constraints at registration. Register aliases such as `echo<int>`
for the types the application permits; unknown type names do not trigger a type
scan or create a new method. Use `RegisterOverloads` for shared-name dispatch.
There is no automatic assembly or scene-object scan.
Reflection bindings and dynamically constructed generic collections require the
consumer's normal stripping/AOT preservation; these additions have Editor coverage,
not a new IL2CPP support claim.

## Named references and prompts

Use `ConsoleNamedValues<T>` to expose specific project-owned reference values as
`@name` arguments. Construct it with `session.Values`, register the values and
pass `names.CompleteAsync` to the command's existing `ConsoleBinding`. For example,
`names.Register("main-camera", camera, "Main camera")` supplies the typed value
for `inspect @main-camera` and offers its label in completion.

Retain each registration for the lifetime of the referenced object. Dispose its
handle when the object leaves the scene or module. Unity projects can pass an
availability predicate such as `value => value != null` to check their Unity
object types. Register only references that every caller of the binding may see.
Apply finer business permissions in the handler before changing an object.

Use `RegisterResolver` to resolve an existing project selection at lookup time.
Its resolver returns the current value or null while there is no target. Keep
it bounded and free of business side effects, because completion and conversion
both consult it.

Use `await invocation.ConfirmAsync("Apply the pending changes?")` before an action
that needs an explicit decision. Branch on the returned bool before performing
the action. A decline, a closed frontend or an unavailable frontend returns false.
Caller/module cancellation and deadlines still use the session's existing status
and cancellation path. The prompt uses the current command and caller policy.

Use `ChooseAsync(question, options)` to present two to eight choices through
that same channel. Each `ConsoleCompletionItem` supplies a stable ID and a
visible label. The handler receives the chosen ID, or null on decline. It can
then ask for confirmation through the same invocation.

The Native frontend acquires the interaction channel while visible. Custom
frontends can acquire the same exclusive channel through
`session.TryAcquireInteraction()`, render its `PendingPrompt` and pass
that exact request to `Respond` with a fresh caller. Dispose the channel when
closing the view. Responses stay outside command history and dispatch.

Results are immutable. Empty successes may be shared; use the invocation ID on
the context/output to identify a call, and read status/code/data from the result.
Session disposal cancels its active invocation and pending completion separately,
so execution does not need a second per-call session cancellation registration.

`ConsoleCommand.Signature` caches readable parameter types, optional defaults and
variadic markers. `session.GetHint(line, caret, caller)` returns the current
parameter and description without executing anything. Completion responses carry
the same metadata in `Hint`; both paths apply the caller's live policy. Use
`Apply(line, index, out caret)` when editing the middle of a line so the insertion
caret stays before the retained tail. Cached completion metadata is unfiltered;
caller permissions are checked for each request and again after async providers.

Unity hosts format data-only results by default. An explicit result message takes
precedence, and the original status/data remain unchanged. Bare core sessions
keep presentation opt-in: set `ResultFormatter = ConsoleValueFormatter.Default`
or supply `IConsoleValueFormatter`. Set it to `null` for data-only automation.
The default formats invariant scalars, quoted collection strings, dictionaries,
tuples and nested sequences, with depth/item/length limits and cycle detection.
It does not inspect arbitrary properties or call unknown objects' `ToString`.
Override `TryFormatAtom` for explicit application types; Unity values stay in
`UnityConsoleValueFormatter`. Formatting errors do not turn a completed business
operation into a failure or execute it again.
Custom formatters may run on the completion thread; restrict them to safe data
formatting and dispatch scene-object work explicitly through the Unity owner.

For frequent output refreshes, use `CopyOutputTo(ref buffer, out revision)` with
a caller-owned `ConsoleOutput[]`. It grows the buffer when needed, returns the
valid entry count and captures the revision under the same lock. Unused entries
are cleared. Reuse that buffer on one consuming thread; `GetOutput` and
`GetOutputSnapshot` remain independent allocating snapshots for occasional reads.

Legacy wrappers can return `ConsoleResult.Unconfirmed` after a `void` or string
handler returns, or `ConsoleResult.Started` for work whose completion cannot be
observed. Both preserve optional data, report warning output and keep `IsSuccess`
false. Only a handler with an established business outcome returns `Success`.
A custom completer may return `null` for a parameter it does not own; the session
then supplies its built-in bool/enum completion, including nullable values and
the explicit `null` token. An empty list deliberately supplies no candidates.
Command names and aliases match any case-insensitive fragment, with prefix
matches shown first. Parameter completion searches the canonical value and its
display label; applying a candidate inserts the canonical value with native quoting. Editor resource
providers can therefore offer metadata-only asset paths under readable labels.
`ConsoleHost.ExecuteAsync(idOrName, object[])` provides the same main-thread,
policy-checked path for typed callers. Projects that rely on legacy `Debug.Log`
feedback can explicitly enable `CaptureUnityLogs`; messages use the session's
bounded queue and the subscription ends when the host is disabled. Capture is
off by default and does not turn log text into a business result.

Both Host execution overloads return a structured `Cancelled` result when the
request token is cancelled before main-thread dispatch. The handler is not run;
this applies to requests made on the Unity thread and on worker threads.

Kernel EditMode cases cover binding, live policy, registration lifetime and
cancellation. Host PlayMode cases cover Unity dispatch and lifecycle. Native
UI/QC compatibility, Player behavior and consumer adoption have separate checks.

---

<!-- Consolidated module: com.zerogamestudio.zeroengine.console.ui -->

# ZE Console UI

Add `ConsoleHost` and `NativeConsole` to an owned
GameObject. The view builds its own bounded hierarchy, uses the host's native
pipeline and can operate without Quantum Console. A project can supply a font
and an input-isolation lease; the view restores its own cursor/selection state.

New Inspector hosts default to **On Demand** and new NativeConsole components
default to **Release View On Close**. Opening creates the session and panel.
Candidate rows, log search and hover hints are created on use. The candidate
list shows navigation when it has more than one choice. Command-name prefixes
are handled on the next update. Argument completion coalesces quick edits before
calling providers. Closing returns the Canvas, rendered rows
and any console-owned dynamic font to Unity. The session, command leases,
history, draft, caret, and log filter remain available on reopen. Turn off
**Release View On Close** when frequent reopening matters more than keeping
the closed view's memory low.

Fonts are resolved lazily when the view opens. Without a project font, one dynamic
OS font uses an ordered family list for Latin, CJK and other installed scripts,
falling back to Unity's built-in font. Unity selects an available face per glyph;
the package includes no font files or baked atlas. A cached view reuses its font.

Assign the Inspector **Font**, or call `ConfigureFont(projectFont)`, to borrow the
project's existing `UnityEngine.Font` unchanged, including its own fallback rules.
This never rewrites font names, materials, import settings, TMP assets or global
fallback tables, and never destroys the borrowed font. Font changes update only
the console's labels without rebuilding its view or clearing draft/history.
`ConfigureFont(null)` restores automatic OS selection. The third-party
`ConsoleInputOverlay` exposes the same configuration for its own labels and leaves
the external input widget untouched.

For project localization, set `FontProvider` once to return the active source
`UnityEngine.Font`; it is queried once per open, not every frame. A null result or
provider failure retains the current valid font; an unloaded font falls back on
reopen. Keep the project's font lease while the console is open. A locale-change
event can call `ConfigureFont` directly to update an already open view.

OS coverage varies by device. A supplied bitmap font keeps its fixed glyph set;
platforms without accessible OS fonts, such as WebGL, need a project-supplied font
with the required glyphs. No bundled universal font means no guarantee of every
Unicode character. Legacy uGUI glyph fallback does not add complex-script shaping,
bidirectional layout or color emoji support. Target-platform rendering and input
still require their matching native checks; Editor coverage does not certify them.

Use `ConsoleFrontendSelector` on the same owner for `Auto / Native / Quantum`
selection. Supply an optional frontend component using `ConfigureQuantum` and
open through the selector. With no compatible provider, Auto uses Native and
records one reason. An on-demand selector resolves the provider on its first
open. `AcquireInputIsolation` supplies the project's disposable
gameplay/navigation lease and is restored when the selector is disabled.
Set `Preference` before enabling an inactive owner to choose Native without an
unnecessary missing-Quantum warning. Set `KeyboardShortcutEnabled = false` on
the selector when the project's existing input action owns opening and closing.

Both presentations use the same host, policy, quoted argument completion,
bounded output/history and cancellation. Switching closes the previous view
and releases its EventSystem/input state before opening the next; it does not
cancel or replay an already started business command.

The desktop window opens at the lower left, defaulting to 980 × 540 reference
units (minimum 460 × 300, compact toolbar auto-adapts on narrow/portrait touch layouts). Adjust **Preferred Size** in the Inspector or `NativeConsole.PreferredSize`
at runtime; it fits inside the available Canvas and soft-keyboard area. The
toolbar supplies Clear, Copy, font size (12–28), log search, pin, severity filter with live warning/error counts, and an explicit
follow-output switch. Turning follow off keeps the current reading position
when messages arrive; turning it on returns to the newest output. The scrollable
view retains up to the last 256 session entries and displays each message up to
the session's own limit, without an additional 1,024-character UI truncation.

Use `Tab` / `Shift+Tab` (or `↑`/`↓`) to cycle multi-item completions (`Tab` inserts immediately when only one candidate matches), `Enter` to apply a navigated completion or execute, `↑`/`↓` for history when browsing history or when suggestions are closed, `Ctrl+F` to search logs, `Ctrl+L` to clear output, and `Esc` to dismiss suggestions/search first before closing the console. Touch layouts
hide the keyboard-shortcut footer.
Completion selection never executes a command. Its visible rows adjust to the
window and font size; submitting clears the stale suggestions. Projects that
own the toggle action retain it through `KeyboardShortcutEnabled = false`.
An empty or whitespace-only draft keeps the log view clear; suggestions appear
after text is entered. Clearing the draft also cancels pending suggestions.

Resolved commands show a compact signature and the active parameter's type and
description above the input. Optional defaults and variadic parameters stay in
the signature; quoted arguments and a caret in the middle select the correct
parameter. The hint uses the same policy as completion, reserves its own area
above the input, and releases that space when the draft clears. Applying a
completion retains the remaining text and puts the caret after the inserted value.
Data-only command returns use the shared Host formatter; existing result messages
remain authoritative and business status is preserved.

Commands can request confirmation through the existing session. The Native view
shows the question with explicit Confirm and Back buttons. It keeps the question
in the output for longer detail and leaves command history unchanged. Closing
the view declines the pending confirmation. The normal Enter path never accepts
a confirmation.

Numbered choices reuse the existing candidate rows. Click a visible choice or
type its number and press Enter. Use the existing navigation controls for
choices beyond the visible rows. The result goes to the waiting command.

Common actions use a consistent set of procedural line icons, with Chinese
descriptions and shortcut hints on hover. The follow control shows its active or
paused state; ready/running and cancellation retain distinct visual states.
Hints stay inside the window and do not take keyboard focus. Icons require no
sprite sheet, icon font or external UI package.

The visible title is **ZE Console**. Frosted smoked-obsidian glass surfaces
(optional 1/6-res 3-pass Kawase backdrop blur with automatic dark fallback) and
restrained blue-gray accents retain crisp readability over bright 3D scenes with
zero idle VRAM or per-frame blur cost.
`TouchLayoutPreview` previews the mobile canvas scale in the Editor; mobile builds
select it automatically, choose landscape or portrait scaling from the actual
screen dimensions, and account for the reported soft-keyboard height. The package
uses the project's screen orientation settings.

## Shared access & Release QA Security (1.1.0+)

Add `ConsoleAccessController` on the same owner to reuse Editor access and Release
QA activation. Editor and Development builds open directly; Release builds fail
closed and NEVER accept plaintext sequences or unauthenticated `Unlock()` calls.

Install an application-lifetime `ConsoleAccessSession` via `ConsoleAccess.Install(...)`
with an explicit `QaTicketKeyring` (default `QaTicketKeyring.Empty`, or opt-in
`StudioQaKeyrings.ZeroGameStudioV1`) and optional private-channel allowlist:
- **Tier 1 (Editor / Development)**: full console access.
- **Tier 2 (Trusted Private Channels)**: opens automatically once platform, AppID,
  and identity are verified; stays clean (no leaderboard/achievement taint) until a
  mutating gameplay command passes `IConsoleExecutionPolicy.PrepareExecutionAsync`.
- **Tier 3 (Public Release / Mobile)**: locked by default; authorized only via
  offline Ed25519 Signed QA Tickets (`ZGSQA1`, optional legacy `POBQA1`) discovered
  from CLI, app dir, `persistentDataPath`, shared studio folder
  (`%LOCALAPPDATA%\ZeroGameStudio\qa-ticket.txt`), or activated through the
  standalone masked uGUI `ConsoleTicketActivationDialog` (opened automatically by
  `ConsoleAccessController.TriggerHiddenAccess()` / 7-tap).
- **Watermark**: add `ConsoleQaStatusWatermark` to display non-interactive private
  channel / tainted-session status in Release builds.
- **Offline Signing CLI**: `Tools~/SignQaTicket/sign_qa_ticket.py` (`keygen`,
  `device-id`, `install-local`, `sign`, `verify`; pure Python stdlib).

`Lock()` revokes access for the session and closes any open `NativeConsole`.
`ConsoleAccessSession.ClearSavedAppTicketAsync()` removes only tickets stored
under the current app's `persistentDataPath`. Command environments and capabilities
still apply, and unclassified non-`ze.console` Player commands fail closed.
Touch/soft-keyboard behavior requires device acceptance; an Editor preview alone
does not establish Android or iOS support.

The search icon opens a collapsible log-search row. Search matches committed text
as a literal, case-insensitive substring, including Chinese; it does not run
commands or change the command draft, history or retained output. New messages
use the current filter. An empty result has an explicit hint. Copy exports the
matching retained messages while a filter is active; clearing or closing search
restores the full output and Copy behavior. The displayed pool remains bounded
to the last 256 matching entries and is reused between filter changes.
Output refreshes reuse a caller-owned session buffer and the existing text rows;
they do not allocate a new snapshot array for every batch of messages. Hidden rows
release their old text after filtering or clearing.
`GetFilteredOutputText()` returns the same plain text without touching the OS
clipboard, for project-owned exports and headless verification. Toolbar actions
preserve the selected input field; explicitly running a command selects its draft.

Composition guards read the current EventSystem module's active `BaseInput`,
including its `inputOverride`, before falling back to Unity's legacy input.
Custom input providers must expose their current `compositionString` there.
Native and Quantum use the same guard and defer submission while that provider
reports an active composition.

## Dependencies

The native view requires this repository's Console host and Unity's uGUI/UI
modules. It does not depend on Quantum Console, TextMeshPro, UniTask, a tweening
library, an icon set or additional font assets. Rounded surfaces are small UI
meshes; their materials and rendering remain Unity UI's defaults.

The optional `ZeroEngine.Console.UI.InputSystem` assembly is compiled only when
Unity Input System is installed and enabled. It registers keyboard, EventSystem
and composition input through `ConsoleInputBackend`; the native UI assembly has
no reference to `Unity.InputSystem`. Without the adapter, the existing legacy
input path remains available. New-input-only projects need that official Unity
package; this package does not install it automatically.

---

<!-- Consolidated module: com.zerogamestudio.zeroengine.console.quantum -->

# Optional Quantum frontend

The optional adapter reuses Quantum's public response and log APIs. A ZE
command's pending confirmation appears in the owned Quantum view. Answer
`yes` or `no` after the question appears. These responses bypass command
history, and closing the view declines the confirmation. The adapter mirrors
logs through the session's reusable output buffer.

For a choice prompt, the adapter prints the available numbered options.
Respond with the number or enter `cancel` to decline. The chosen ID goes
back to the original command through Quantum's public response callback.

G4 compatibility candidate. Quantum Console is a separately installed vendor
SDK; this package contains neither its code nor its assets. A project supplies
its QC prefab and an explicitly verified compatibility profile. Unknown profiles
fall back to the independent native frontend.

Projects with an established Quantum command entry can keep using the installed
SDK's command table, parser, suggestions and executor directly. Use this optional
bridge to display ZE-registered commands in a Quantum view. It owns a cloned QC
instance through public response and lifecycle APIs and passes raw input to the
ZE session so both ZE frontends share access policy and history.

SDK 2.6.7's response route has a native proof with quoted Chinese input, rearming
and one native execution per submission. Platform support is bounded below.

## Explicit setup

Pin the Console, UI and Quantum packages to the same tested Git commit. The
Quantum package compiles without the vendor SDK; it has no vendor assembly
reference and does not register duplicate QC command handlers.

1. Supply the project's licensed QC prefab. Keep it outside the ZE repository.
2. In explicit Editor setup, call
   `QuantumProfileVerifier.VerifyPrefab(prefab)` and save the returned owned
   `QuantumCompatibilityProfile` with `AssetDatabase.CreateAsset`. This validates
   the inspected 2.6.7 source fingerprint and binds the current assembly identity.
   Changed SDK source/assembly requires explicit verification again.
3. Add `ConsoleHost`, `NativeConsole`, `QuantumConsoleFrontend` and
   `ConsoleFrontendSelector` to the project's Console owner. Call
   `quantum.Configure(prefab, profile)` and `selector.ConfigureQuantum(quantum)`.
4. Supply the project's input/navigation lease through
   `selector.AcquireInputIsolation`. The selector closes the previous frontend
   before opening the next. Call `Select(Native)` to keep the independent UI.

For Chinese or other scripts outside the vendor prefab's font coverage, provide
the project's TMP font through `quantum.ConfigureFont(fontAsset)` or Text Font
in the Inspector. It is assigned only to cloned widgets; source prefabs and fonts
are not rewritten. The bridge's default prompt is ASCII so opening it does not
create a missing-glyph warning loop on an unconfigured vendor font.

The adapter clones the prefab and key configuration. It owns submission,
IME-safe keyboard handling, native completion/history, cancellation and input
restoration. It never leaves a borrowed QC instance in response mode. A profile
or opening failure selects Native with one specific reason. Already started
commands are never replayed during a frontend change.

An Editor profile is accepted only in the Editor. A Windows Player profile must
bind the **final linked** QC assembly: Unity's linker can change its module ID
after script precompilation. The verified build workflow is:

1. Compile with the final target/backend/development settings and create an
   owned provisional profile with `QuantumProfileVerifier.VerifyPlayerAssembly`.
2. Build a probe Player, then read its final linked `QFSW.QC.dll`. The tested
   Unity 6000.6.4f1 Windows pipeline retains it in the Bee `ManagedStripped`
   output; for Mono, require byte equality with the DLL shipped in the Player.
3. Call `QuantumProfileVerifier.VerifyPlayerAssembly(prefab, linkedQcDll,
   RuntimePlatform.WindowsPlayer, backend)`, reacquire the asset references after
   `BuildPlayer`, and update the same owned profile asset before saving.
4. Build again with unchanged compilation inputs. Require the assembly name,
   module ID and DLL SHA-256 to remain identical to the stored linked profile,
   then run the resulting Player to check its runtime identity and frontend.

The verifier reads public PE metadata through Unity's bundled Cecil without
loading the vendor DLL into the Editor domain. Profiles also bind the Unity
version, platform and `mono`/`il2cpp` backend. Any identity mismatch selects Native.
The supplied `link.xml` preserves the public vendor types and tolerates a missing
SDK.

For SDK 2.6.7 on Unity **6000.6.4f1 / Windows**, the managed Player checks establish
QC support for **Mono Development** with this two-pass workflow. The same
**IL2CPP Development** runtime reports an all-zero `ModuleVersionId`, so QC is
**unsupported** there and the strict identity guard selects Native. A successful
Native fallback is independent evidence and never counts as QC compatibility.
Other Unity versions, SDK revisions, targets and backends require their own
verified profile and Player evidence. The independent Native frontend supports
the tested SDK-absent Mono/IL2CPP configurations; release builds keep the host
disabled by default. Controlled composition input checks use the active
EventSystem input override; OS input-method acceptance remains unverified.

---

## 1.4.0 AI-First Protocol & Native Console Graduation

1.4.0 completes the full QFSW-free native console experience for both AI agents and human developers/QA:

- **Command Side-Effect Metadata (`ConsoleCommandEffect`)**: Commands declare `Unspecified`, `ReadOnly`, `MutatesSession`, or `MutatesSave` via `ConsoleCommand.Create(...)` / `ConsoleMethodBinding.CreateWithEffect(...)` / `CreateGenericWithEffect(...)` (preserving 1.3.0 source- and binary-compatible `ConsoleCommand` / `ConsoleMethodBinding` signatures). Built-in `ze-help`, `ze-session`, and `ze-snapshot` are `ReadOnly`; `ConsoleSession.ExecuteLineReadOnlyAsync` / `ExecuteReadOnlyAsync`, `ConsoleHost.ExecuteReadOnlyAsync` / `ExecuteBatchReadOnlyAsync`, and `ze.console list|exec|batch --read-only-only` enforce read-only execution even across overloaded command families.
- **Unified Snapshot Protocol (`IConsoleSnapshotProvider` / `ConsoleSnapshotRegistry`)**: Register project read-only snapshot sections on `session.Snapshots` or `host.RegisterSnapshot(..., canAccess)` with optional caller access policies (`canAccess`; parameterless discovery hides restricted sections fail-closed). Accessible everywhere via `ze-snapshot [section]` (data-only single section for readable formatting in Native Console, with explicit `(null)` notice when a provider returns `null`) and `ze.console snapshot [--section <name>]` (distinguishing `unknown-snapshot-section`, `snapshot-access-denied`, `snapshot-provider-failed`, partial capture counts, and `truncated` projection status with aligned exit codes).
- **Fuzzy & Chinese Description Completion (`ConsoleFuzzyMatcher`)**: Command completion ranks exact > prefix > substring > segment acronym > compact subsequence > description match (including Chinese), and `NativeConsole` displays two-tone `label — description` rows with single-line clipping and UTF-16 surrogate-safe truncation. Argument completion uses bounded Top-K ranking (deduplicating overloaded insertion values before Top-K truncation) so exact/prefix matches beat large sets of weak description matches.
- **Cross-Session Persistence & Pinned Quick Bar**: Call `native.EnablePersistence(profileKey, store)` (defaults to `UnityConsolePreferencesStore` backed by scoped `PlayerPrefs`, or inject `InMemoryConsolePreferencesStore` in tests) to persist command history (`ConsoleSession.SeedHistory` / `ReplaceHistory` on profile switch, preserved across `OnDemand` startup and host stop), structured pinned quick-command entries (`ConsolePinnedCommand` via `SetDefaultPinnedEntries` / `SetDefaultPinnedCommands`, with separate `Label` & `Command` + `HasCustomizedPins` so unmodified defaults stay upgradable while explicit emptying persists, horizontally scrollable), font size, panel geometry/maximized state, and log level filter—isolated per profile.
- **Interactive Native Window**: Default `980 × 540` desktop layout with 1-click Maximize/Restore button in the title bar (double-click title bar toggles maximize/restore; drag moves; bottom-right grip resizes; compact responsive toolbar and vertical collapse under soft keyboards prevent overlap and negative viewport heights). Toolbar adds Pin (`收藏`) and log severity filter (`全部` / `警告+` / `错误` with live counts); structured command echoes (`ConsoleOutput.CommandEcho` with monotonic `Sequence` and untruncated `ReplayCommand`) support safe click-to-refill and double-click-to-rerun (restoring the pre-click draft under unified IME/confirmation/busy guards) while ordinary logs remain strictly copy-only. Release QA channel/taint status reads the bound `host.AccessGate` and appears concisely inline in the title bar (`· pobtest` / `· 已禁榜/成就`, narrow `· QA` / `· 禁榜`) with zero persistent screen watermark overlap; `ConsoleQaStatusWatermark` remains an opt-in component with configurable anchor/offset.
