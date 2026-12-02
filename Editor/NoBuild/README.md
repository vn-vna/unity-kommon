# NoBuild

## WebGL and protected output

- Before building Android APK, AAB or exporting an Android project, activate the **classic Android platform profile** in Unity and wait for compilation/import to finish. Shared NoBuild preflight refuses a different active target; it does not switch targets automatically. Addressables resolves target-dependent catalog paths before Unity's internal player-build target switch, so that late switch cannot safely prepare Android content. The existing idle/compilation and native-profile guards also apply. Output templates and filenames are unchanged.

- Classic WebGL uses existing scene/define sets, IL2CPP and Unity's current Web publishing settings. Install WebGL support, activate WebGL and finish compilation first. An active native profile blocks the classic route; activate the classic platform profile rather than mixing native and legacy inputs.
- Set **Native Profile GUID** to link an exact active native WebGL profile. Native scenes, defines and settings are authoritative; legacy overrides are not applied. GUID strings survive JSON profile snapshots.
- Alternatively set **Project Builder ID**. The project registers its cheap inspector and authoritative commit using `NoBuildProjectBuilders.Register(string, Func<string, NoBuildProjectBuildPreview>, Func<string, BuildReport>)`. The two routes are exclusive, WebGL-only, and missing adapters fail closed. A successful adapter must finish staging/restoration before returning; throw on failure. NoBuild reports the requested final destination independently of the raw build report.
- `{datetime-minute}` is invariant local `yyMMdd-HHmm`. Folder and filename resolution share one clock. Confirmation pins output and context; changed ownership/scenes/defines/native inputs require a new confirmation. **Refuse Existing Output** rejects collisions; native/delegated destinations always reject collisions.
- WebGL destinations are extensionless folders. Android APK/AAB still resolve `.apk`/`.aab` and retain Android-only deployment.
- Project preset examples: folder `{project-root}/Builds/Android`, name `sof-v{app-version}-b{app-bundle}-{datetime-minute}`; Creative uses `{project-root}/Builds/Simulation` and its registered project-owned builder. Presets and game policy remain project-owned.

### Design compliance

Extends existing `UI/NoBuildSettingsProvider.cs`, `UI/NoBuildDropdowns.cs` and shared preflight/executor, without new chrome. D01–D08, D11–D13 comply by compact labeled fields, single-owner inputs, shared preview/commit validation, explicit cancellation and bounded inspection. D09–D10 not applicable (no motion/layout redesign). Baseline: workspace Level Editor design contract/inventory; no exceptions. Unity tests, live UI/theme/scale/keyboard review and actual builds remain parent-owned and unrun here.

Open **Dev Menu → Tools → NoBuild** or use **Manage…** in the NoBuild toolbar menu.

## Scene and define workflows

- **Open Scene Set** replaces the current scene setup after Unity's modified-scene save prompt. The first enabled, valid scene becomes active.
- **Capture Open Scenes** captures saved, loaded scenes with the active scene first. Save untitled scenes before capturing them.
- **Copy Scene Order to Build Override** gives builds their own editable scene order.
- Green state indicators and **Matches Editor** filters are based on actual open scenes or configured Player Settings symbols. A selected scene set also supplies the shortcut-combination context; opening a combination can intentionally produce a different scene setup.
- Define application merges into the displayed Editor target: enabled symbols are added, disabled symbols are removed, and symbols outside the set are preserved. Editing an applied set makes Apply available again when its symbols differ.
- Scene and define selections are session-local; define context is tracked per target group. Tabs, selection, search, expansion, and scroll survive assembly reloads.

## Quick menu and shortcuts

Search the toolbar popup, then use **Up/Down** to select and **Enter** to execute. **Escape** clears a search. Full names are available in tooltips.

Scene sets use the existing `NoBuild/Switch To Scene Set 1…12` bindings. Combinations use fixed slots `1…9`: disabling or invalidating slot 1 does not move slot 2 onto binding 1. The settings UI and tooltips display the actual bindings from Unity's Shortcut Manager.

**Play** belongs to the scene-combination rows under **Open Scenes**. It opens only that combination's scenes, makes the first one active, and then enters Play Mode. Cancelling the modified-scene save prompt also cancels Play. Scene-set rows only open/select the full set.

## Builds

Toolbar and settings actions open the same confirmation with target, backend, mode, artifact, scenes, define changes, and the exact output path including its extension.

Preflight reports missing references, invalid/conflicting symbols, incompatible Android output options, missing build support, and unknown template tokens. **None** explicitly preserves existing defines; a missing define-set reference is an error. If a profile removes a currently enabled symbol, use **Apply Defines & Compile**, wait for Unity, then build again.

Use **Insert Token…** for templates, including named flag tokens generated from the configured flag IDs. Flag IDs must be unique. File-name values containing path separators are normalized to avoid accidental subfolders; relative build folders are resolved from the project root.

The most recent result is shown in settings with **Reveal Last Build** and **Copy Output Path**. Native builds continue to use Unity's own build progress UI. Build & Run reports outcomes per device.

## Android devices

- Device refresh uses cached, asynchronous `adb devices -l` results and shows authorization/offline guidance.
- **Select APK/AAB…** displays the selected artifact and verifies its package. APK inspection uses Android SDK `aapt`/`aapt2`; AAB inspection uses Java and bundletool.
- Installation verifies artifact identity again before recovery can uninstall anything. **Uninstall & Reinstall** is offered for version/signature conflicts and explicitly removes local app data.
- Wireless discovery, pairing, install, and launch show status and support **Cancel Device Operation**. Only one NoBuild device operation runs at a time.
- **Tool Paths** exposes local ADB, Java, and bundletool overrides. Missing bundletool is downloaded into `Library/NoBuild`; failures leave an actionable result, and partially downloaded files are cleaned up.
- The Launch Package field is explicit and updates when an artifact is inspected. Remembered device preferences are project-scoped.

## Verification

Run the EditMode assembly `Com.Scheherazade.NoBuild.EditorTests`. It covers preflight, output paths, define/flag authority, state persistence, device parsing, recovery policy, scene-reference stability, and process timeout/cancellation.
