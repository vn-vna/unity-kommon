# Scheherazade

Scheherazade (repository `unity-kommon`) is a set of Unity 6 frameworks and editor tools. It is meant to be embedded as a git submodule at `Assets/Plugins/Scheherazade`. This README explains how to add it to a Unity project and use it:

- the submodule setup;
- package and define prerequisites;
- the full module inventory;
- the bootstrap order;
- a usage reference for every runtime module, framework, and editor tool.

Paths in this README are relative to the repository root, which is the mount folder, unless they start with `Assets/` (the consumer project). The reference consumer is *Sand on Finger*. Its files are cited as examples, but they are not part of this repository.

> Written 2026-12-24 by reviewing the source at commit `13e1207`. Nothing here was compiled in a fresh project.
>
> Items marked **(unverified)** were not confirmed in code. Check them before relying on them.

---

## 1. Submodule

| Item | Value |
|---|---|
| Remote | `https://github.com/vn-vna/unity-kommon.git` |
| **Branch to track** | **`v3`** |
| Code baseline | `13e12070cb4f62039057bc3c2f6c4b59ce56cd04` (`13e1207`, 2026-12-16), the commit Sand on Finger pins. `v3` was branched from it, and the next commit added only this README. |
| Relation to `v2` | `v3` is ahead of `origin/v2` (`38bfed8`) and not behind it. `v2` lacks the explicit SDK startup, portable Lua UI hosting, atomic ItemDatabase writes, etc. Use `v3`, not `v2`. |
| Mount path | `Assets/Plugins/Scheherazade`. Keep this path: the docs, settings providers and default asset paths assume it. |

### 1.1 Adding it to a project

Run these commands from the **Unity project root**, the folder that contains `Assets/`:

```powershell
git submodule add -b v3 https://github.com/vn-vna/unity-kommon.git Assets/Plugins/Scheherazade
git add .gitmodules Assets/Plugins/Scheherazade
git commit -m "chore: add Scheherazade v3"
```

Git records the exact `v3` commit in the parent repository (the gitlink). Every clone gets that commit until you deliberately upgrade. To start from the code baseline instead, run `git -C Assets/Plugins/Scheherazade checkout 13e1207` before the `git add`.

The resulting `.gitmodules` entry:

```ini
[submodule "Assets/Plugins/Scheherazade"]
	path = Assets/Plugins/Scheherazade
	url = https://github.com/vn-vna/unity-kommon.git
	branch = v3
```

Cloning the consumer project later:

```powershell
git clone --recurse-submodules <consumer-repo>
# or, after a plain clone:
git submodule update --init --recursive
```

Rules:

- **`git submodule update` checks out the recorded SHA, not the branch tip.** Only run `git submodule update --remote` when you deliberately want to upgrade. Then re-run your tests and commit the new gitlink.
- The `.meta` files are committed inside the submodule. Never let Unity regenerate them. Other asmdefs reference `Com.Scheherazade.Common` by GUID `2e9dccbfa86a47f42b2bae5945194760`, and Haptics by GUID `110ad297754372a49a01476ec2080e60`.
- Do not edit files inside the submodule from the consumer repo. Make the change on a branch in `unity-kommon`, push it, then bump the gitlink.

---

## 2. Prerequisites in the consumer project

### 2.1 Unity

Use **Unity 6** (Sand on Finger uses `6000.0.72f1`). The code relies on `UnityEngine.Awaitable`, which needs 2023.1+, and on Unity 6 UI Toolkit APIs. The project uses URP 17.0.4, but the Scheherazade runtime is not URP-only. `ConveyorColor.shader` has URP and Built-in passes.

### 2.2 Packages (`Packages/manifest.json`)

| Package | Needed by | Required? |
|---|---|---|
| `com.unity.nuget.newtonsoft-json` (3.2.1) | `AsyncResourceLoader/CatalogData.cs`, `CatalogEntry.cs`, `CachedSegmentationProvider`, PuzzleLevels catalog editor. These use Newtonsoft **without a guard**. | **Yes** |
| `com.unity.collections` (2.6.5), `com.unity.burst` (1.8.x), `com.unity.mathematics` | SandEngine (unsafe, Burst jobs). | Yes if SandEngine is enabled |
| `com.unity.ugui`, TextMeshPro | `Com.Scheherazade.Common`, DebugCaller | Yes |
| `com.unity.addressables` (2.9.1), `com.unity.addressables.android` | `AddressableProvider`, PuzzleLevels Addressable provider, `UserInterface.Addressables` (hard reference) | Yes if UserInterface is enabled; otherwise optional (`UNITY_ADDRESSABLES`) |
| `com.unity.test-framework` | Test assemblies | Recommended |
| Firebase `app`/`analytics`/`remote-config`/`crashlytics` 14.2.0, EDM4U 1.2.190, `com.google.play.core` 1.8.5 | Integration (Firebase tracking, remote config) | Optional. Sand on Finger ships them as `file:../Deps/*.tgz` tarballs; copy `Deps/` if you need them. |
| Unity IAP 5.x (`com.unity.purchasing`) | Integration IAP | Optional |
| AppLovin MAX (`com.applovin.mediation.ads`) | Ads | Optional |
| AppMetrica, Adjust SDK | Tracking | Optional |
| Google Play Games plugin, Apple GameKit/Core plugins | UserIdentity, Leaderboard, Google save adapter | Optional |
| `com.unity.services.cloudsave` | DataSync `UnityCloudSaveAdaptor` | Optional |

The `Dev Menu > Tools > Dependencies Downloader` window inside Scheherazade can install the tarball, Git and `.unitypackage` SDKs for you.

### 2.3 Assets that are not packages

- **XLua**: only required when UserInterface is enabled.
  - `Com.Scheherazade.UserInterface.Hosting` references the `XLua.Runtime` asmdef by name. Copy Sand on Finger's `Assets/XLua/` and the native `xlua` plugins from `Assets/Plugins/{Android/libs,arm64,x86,x86_64,iOS,xlua.bundle,OpenHarmony}`.
  - Policy: interpreter only. `UILuaRuntime.ValidateInterpreter` accepts only Lua 5.3 or 5.4 and throws `NotSupportedException` if a `jit` global or a loaded or preloaded `jit` module exists.
  - Do not ship an xLua build that uses LuaJIT.
- **Odin Inspector**: optional.
  - `Runtime/Odin/FakeAttributes.cs` supplies no-op Odin attributes when `ODIN_INSPECTOR` is not defined.
  - `Integration/Editor/IntegrationSettings.cs` uses Odin under `#if ODIN_INSPECTOR`.
  - Sand on Finger has Odin 3.3 installed (defines `ODIN_INSPECTOR*`, `ODIN_VALIDATOR*`).
- **DOTween**: the Common asmdef references `DOTween.Modules`, but there is no `using DG.*` in the module. It is not needed.

### 2.4 Missing SDK assemblies are fine

The `Com.Scheherazade.Common` asmdef references SDK assemblies by name:

- `Unity.Purchasing*`, `AdjustSdk.Scripts`, `MaxSdk.Scripts`, `AppMetrica`
- `Google.Play.*`, `Google.Play.Games`
- `Unity.Services.CloudSave`, `DOTween.Modules`

Unity drops references that do not resolve, and every use of those SDKs sits behind a `#if`. Sand on Finger compiles without MAX, IAP, Adjust, AppMetrica, Play Games, CloudSave and DOTween. Install only what you use.

`Editor/Com.Scheherazade.Common.Editor.asmdef` also references the GUID `5c49224dd69cf994c99d843f9a4b3548`. That GUID resolves to nothing, in Sand on Finger or in the package cache. It is harmless, so ignore it.

### 2.5 Scripting define symbols

**Set automatically** by `versionDefines` in `Com.Scheherazade.Common.asmdef` when the matching package is installed:

| Define | Package |
|---|---|
| `UNITY_PURCHASING` | `com.unity.purchasing` |
| `APPLOVIN_MAX` | `com.applovin.mediation.ads` |
| `TRACKING_APPMETRICA` | `io.appmetrica.analytics` |
| `UNITY_ADDRESSABLES` | `com.unity.addressables` |
| `FIREBASE_APP` | `com.google.firebase.app` |
| `FIREBASE_ANALYTICS` | `com.google.firebase.analytics` |
| `FIREBASE_REMOTE` | `com.google.firebase.remote-config` |
| `NEWTONSOFT_JSON` | `com.unity.nuget.newtonsoft-json` |
| `UNITY_CLOUDSAVE` | `com.unity.services.cloudsave` |

These are set per assembly, so your own asmdefs do not see them. Add matching `versionDefines` to your asmdefs if your code needs them.

**Set manually** in Player Settings, or through the Integration and DataSync settings pages:

| Define | Effect |
|---|---|
| `TRACKING_ADJUST` | Enables the Adjust tracking and segmentation providers |
| `GOOGLEPLAY_REVIEW` | Enables `GooglePlayInAppReviewModule` |
| `GOOGLE_PLAY_GAMES` | Normally set by the Play Games plugin. Enables the Play Games identity and leaderboard providers and the Google save adapter (together with `GOOGLE_SERVICES_SAVE`). |
| `APPLE_GAMEKIT` | Enables the Game Center identity and leaderboard providers |
| `GOOGLE_SERVICES_SAVE` | Enables the Google Play saved-games DataSync adapter |
| `CHRONO_NTP` | Compiles `NtpTimeProvider` |
| `NO_LOGGING` | Strips `QuickLog` bodies |
| `DISABLE_ANTICHEAT` | Skips the Android `PrivacyScreen` |
| `PLATFORM_SKIP_IAP_VALIDATION` | Skips on-device Android receipt validation |

**Build-flavor defines.** Use these only for playable or creative builds:

- `PLA_CREATIVE_BUILD`, `UNITY_LUNA`, `CREATIVE_WEBGL`, `CREATIVE_CORE_GAME`, `CREATIVE_SIMULATOR_BUILD`
- They strip the SDK providers and the automatic directors (DataSync, Chrono, ItemDatabase, Achievement, DebugCaller, DirectCommand, IntegrationCentre bootstrap).
- They swap in the `Runtime/Compatibility` and `Threading/Creative*` shims.
- **Do not set them in a normal game build.**

**Module switches**: `SCHEHERAZADE_DISABLE_*`, covered in §3.2.

### 2.6 Player Settings

- **Allow unsafe code** is not needed at project level. The SandEngine asmdef sets `allowUnsafeCode: true` itself.
- **Android:**
  - Haptics needs the `VIBRATE` permission. The Haptics settings page writes an androidlib for it; Sand on Finger ships `Assets/Plugins/Android/SandHapticsPermissions.androidlib`.
  - Native Java sources live under `Native/Android/com/scheherazade/android/`. Unity compiles them automatically.
- **iOS:**
  - `Editor/Build/IosNativeBuildPostprocessor` adds `CoreHaptics.framework` and strips bitcode from `LofeltHaptics.framework`, if that framework is present.
  - Native bridges live in `Native/iOS/*.mm`.

---

## 3. Module inventory

### 3.1 Layout

```
Assets/Plugins/Scheherazade/
├─ Runtime/      → assembly Com.Scheherazade.Common       (~30 utility modules + Integration via .asmref)
├─ Editor/       → assembly Com.Scheherazade.Editor       (editor tools; Integration/Editor via .asmref)
│  └─ Framework/Modules → Com.Scheherazade.FrameworkSettings.Editor (module on/off UI)
├─ Frameworks/<Name>/{Runtime,Editor,Tests}  → one asmdef per framework
├─ Native/Android, Native/iOS                 → Java/ObjC++ bridges (haptics, dialog, privacy cover)
└─ Icons/
```

**Integration has no asmdef of its own.** `Frameworks/Integration/Runtime/Com.Scheherazade.Common.asmref` compiles it into `Com.Scheherazade.Common`. `Frameworks/Integration/Editor/Com.Scheherazade.Common.Editor.asmref` compiles its editor code into `Com.Scheherazade.Editor`. As a result, Integration cannot be disabled with a module define.

### 3.2 Framework assemblies, dependencies and switches

Every framework asmdef is `autoReferenced: true`. Reference it **by name** from your asmdefs, as Sand on Finger does.

| Framework | Runtime assembly | Depends on | Disable define | Needs enabled |
|---|---|---|---|---|
| Achievement | `Com.Scheherazade.Achievement` | Common | `SCHEHERAZADE_DISABLE_ACHIEVEMENT` | — |
| ConveyorSystem | `Com.Scheherazade.ConveyorSystem` | *(engine only)* | `SCHEHERAZADE_DISABLE_CONVEYOR_SYSTEM` | — |
| DebugCaller | `Com.Scheherazade.DebugCaller` | Common, TMP, uGUI | `SCHEHERAZADE_DISABLE_DEBUG_CALLER` | — |
| DirectCommand | `Com.Scheherazade.DirectCommand` | Common | `SCHEHERAZADE_DISABLE_DIRECT_COMMAND` | — |
| Economy | `Com.Scheherazade.Economy` | Common, ItemDatabase | `SCHEHERAZADE_DISABLE_ECONOMY` | ItemDatabase |
| GridSystem | `Com.Scheherazade.GridSystem` | Common | `SCHEHERAZADE_DISABLE_GRID_SYSTEM` | — |
| Haptics | `Com.Scheherazade.Haptics` | Common | `SCHEHERAZADE_DISABLE_HAPTICS` | — |
| Integration | *(inside Common)* | Common + optional SDKs | *(none)* | — |
| ItemDatabase | `Com.Scheherazade.ItemDatabase` | Common | `SCHEHERAZADE_DISABLE_ITEM_DATABASE` | — |
| Leaderboard | `Com.Scheherazade.Leaderboard` | Common, Play Games/GameKit (optional) | `SCHEHERAZADE_DISABLE_LEADERBOARD` | — |
| ParallelCollectorQueue | `Com.Scheherazade.ParallelCollectorQueue` | *(none; `noEngineReferences`)* | `SCHEHERAZADE_DISABLE_PARALLEL_COLLECTOR_QUEUE` | — |
| PuzzleLevels | `Com.Scheherazade.PuzzleLevels` | Common, Addressables (optional) | `SCHEHERAZADE_DISABLE_PUZZLE_LEVELS` | — |
| SandEngine | `Com.Scheherazade.SandEngine` (unsafe) | Common, GridSystem, Collections, Burst | `SCHEHERAZADE_DISABLE_SAND_ENGINE` | GridSystem |
| ScreenSplash | `Com.Scheherazade.ScreenSplash` | Common | `SCHEHERAZADE_DISABLE_SCREEN_SPLASH` | — |
| Sound | `Com.Scheherazade.Sound` | Common | `SCHEHERAZADE_DISABLE_SOUND` | — |
| UserIdentity | `Com.Scheherazade.UserIdentity` | Common, Play Games/GameKit (optional) | `SCHEHERAZADE_DISABLE_USER_IDENTITY` | — |
| UserInterface | `Com.Scheherazade.UserInterface` (uGUI panels) | Common, Haptics | `SCHEHERAZADE_DISABLE_USER_INTERFACE` | Haptics |
| ↳ Hosting | `Com.Scheherazade.UserInterface.Hosting` | `XLua.Runtime` | same | — |
| ↳ Addressables | `Com.Scheherazade.UserInterface.Addressables` | Hosting, Addressables | same | — |

Editor assemblies follow the pattern `Com.Scheherazade.<Name>.Editor`. PuzzleLevels has an extra one, `Com.Scheherazade.PuzzleLevels.Editor.Validation`. UserInterface has `…Hosting.Editor` and `…Addressables.Editor`.

**Turning modules off.** Use **Project Settings > Framework**, from `Editor/Framework/Modules/FrameworkSettingsProvider.cs`.

1. Toggle modules to build a draft, then press **Apply**. Apply writes or removes `SCHEHERAZADE_DISABLE_<ID>` through `PlayerSettings.SetScriptingDefineSymbols`, for the **active build target only**.
2. Player Settings is the only place this is saved; there is no separate settings asset. Repeat for every target you ship.
3. Enabling a module also re-enables its dependencies.
4. Assets of a disabled module are kept. **Do not remove "missing script" components or save scenes while a module is off.**
5. Apply is refused while Unity is compiling or entering Play Mode, or if the defines changed under the draft.

**Fully standalone frameworks.** ConveyorSystem and ParallelCollectorQueue do not depend on Common. You can lift either one alone.

### 3.3 Runtime utility modules (`Com.Scheherazade.Common`)

| Folder | Namespace | What it is |
|---|---|---|
| AC | `Com.Scheherazade.FallAway.AC` | `PrivacyScreen`: covers the app view when backgrounded (iOS `.mm`, Android `PrivacyCoverManager`). |
| Alert | `…Common.Alert` | `NativeDialogue.ShowAlert/ShowSimpleAlert`: native Android dialog. |
| AsyncResourceLoader | `…Common.AsyncResourceLoader` | Provider-chain async resource manager base (`AsyncResourceManagerBase<TSelf,TRes>`): Addressable, Cached (LRU), Downloadable, ReferenceTable, Resources-folder and StreamingAssets providers, plus a catalog. PuzzleLevels is built on it. |
| AutoBind | `…Common.AutoBind` | **Stub, not usable**: the attribute does not derive from `Attribute`, and the drawer is empty. |
| Chrono | `…Common.Chrono` | `ChronoDirector`: time providers (system, mock, NTP), timers and timeouts, last-online persistence. |
| Cmd | `…Common` | Command queue (`Commander`, `SimpleCommandQueue`), `KeyChoord` shortcuts, `CliStartupOptions`. |
| Compatibility | `…Common.Compatibility` | BCL shims; compiled **only** with `PLA_CREATIVE_BUILD`. |
| DataSync | `…Common.DataSync` | Versioned save system: adapters (Local, UnityCloudSave, Google saved games), translators (Unity JSON, Newtonsoft JSON/BSON), conflict plans, migrators, `KvStore`. |
| EventProxy | `…Common.EventProxy` | Reflection-based publisher/subscriber wiring component. |
| Extensions | `…Common.Extensions` | Collection, colour, dictionary, enum, GameObject, string and vector extensions (`WithY`, `AddOrUpdate`, `FindChild`…). |
| Graph | `…Common.Graph` | Small generic `Graph<T>`. |
| ImplicitDeps | `…Common.ImplicitDeps` | `[ImplicitlyCalledBy]`, a documentation marker. |
| Inspector | `…Common.Inspector` | Odin-free `[ShowInInspector]`, plus `ValueDropDown` (editor). |
| Lazy | `…Common.Lazy` | `LazyValue<T>`. |
| LegacyInput | `…Common.LegacyInput` | Old Input Manager action maps with `[InputActionHandler]`. |
| LoadingManager | `…Common.LoadingManager` | Loading-screen task pipeline with a builder API. |
| Logging | `…Common.Logging` | `QuickLog.Info<T>/Warning<T>/Error<T>/…` with `LoggingConfiguration`. |
| MagicBooleanArray | `…Common.MBA` | Bit-packed bool array and `TinyGridData`. |
| MappedList | `…Common.MappedList` | `MappedList<K,T>`: a list indexed as a dictionary. |
| NoiseBaker | `…Common.NoiseBaker` | Perlin, Simplex, Value, Voronoi and fractal noise to `Texture2D`. |
| Odin | `…Common.OdinInspector` / `Sirenix.OdinInspector` | Fake Odin attributes, used when Odin is absent. |
| PathController | `…Common.PathController` | Bezier waypoint path, followers and a path mesh renderer. |
| Singleton | `…Common.Singleton` | `SingletonBehavior<T>`, `SingletonScriptableObject<T>` with `[SingletonScriptableConfig]`, `KeepAliveComponent`, global references. |
| Threading | `…Common.Threading` | `Dispatcher` (main-thread dispatch), `RetryableActionInvoker`. |
| VariantController | `Com.Scheherazade.MVOC` | `VariantController<TIndex,TVariant>`: switches between object variants. |
| VersionInfo | `…Common.VIC` | Version label from providers to consumers, plus a build pre/post processor. |
| *(root)* | | `DebugCallerState` (persistent debug flag), `ScheherazadeTypeNameMigration`. |

`AnchorVisualizer/`, `LocalSave/` and `Leaderboard/` under `Runtime/` are empty folders. Local save is `DataSync/Adapters/LocalSaveAdapter`. Leaderboard is the framework.

### 3.4 Native code

| File | Used by |
|---|---|
| `Native/Android/com/scheherazade/android/HapticEngine.java` | Haptics `AndroidHapticProvider` |
| `Native/Android/…/NativeDialog.java` | `Runtime/Alert/NativeDialogue` |
| `Native/Android/…/PrivacyCoverManager.java` | `Runtime/AC/PrivacyScreen` |
| `Native/iOS/HapticBridge.mm` | Haptics `IosHapticProvider` (UIKit feedback + CoreHaptics) |
| `Native/iOS/PrivacyScreenBridge.mm` | `PrivacyScreen` |

---

## 4. Bootstrap and configuration assets

Most managers are **`SingletonScriptableObject<T>`** assets. They load in this order:

1. The `[SingletonScriptableConfig(Resources, path)]` path.
2. `Resources.Load<T>(typeof(T).Name)`.
3. In the Editor only, an `AssetDatabase` search.

**Create these assets through the Project Settings pages** rather than by hand. The pages put them in the right `Resources` path.

Assets used by Sand on Finger (copy or recreate them):

| Asset | Purpose |
|---|---|
| `Assets/Resources/IntegrationCentre.asset` | Integration module list. Sand on Finger sets `automaticStartup: 0` and an empty module list. |
| `Assets/Resources/AsyncResourceLoaderConfiguration.asset` | Registered resource managers (PuzzleLevelManager). |
| `Assets/Resources/Integration/Managers/DataSyncConfiguration.asset` | DataSync adapters, translator, conflict plan. |
| `Assets/Resources/Integration/Managers/HapticConfiguration.asset` | Haptic providers and rhythms. |
| `Assets/Resources/Integration/Managers/ItemDatabaseConfiguration.asset` | Item and tag definitions. **Without it, ItemDatabase is Disabled.** |
| `Assets/Resources/NoBuild/NoBuildSettings.asset` | NoBuild editor workbench. |

Other well-known paths:

| Path | Notes |
|---|---|
| `Resources/Integration/Managers/SoundConfiguration` | |
| `Resources/Integration/Managers/AchievementConfiguration` | |
| `Resources/Integration/Managers/UserIdentityConfiguration` | |
| `Resources/Integration/Managers/LeaderboardConfiguration` | |
| `Resources/Integration/Managers/LoadingConfiguration` | |
| `Resources/LoggingConfiguration` | |
| `Resources/ChronoConfiguration` | |
| `Resources/DirectCmdSettings` | |
| `Resources/PuzzleLevelManager` | Name-based fallback; the explicit placement is **(unverified)**. |
| `Resources/PuzzleLevelOverrideConfig` | |

### 4.1 Start-up behaviour by module

| Module | Automatic | What you must call |
|---|---|---|
| IntegrationCentre | `BeforeSceneLoad`, **only if `AutomaticStartup` is true** | Sand on Finger turns it off and calls `IntegrationCentre.Instance.Initialize()` itself; see below. The vendor SDKs then start through the facades (`Tracking.InitializeAsync()`, `Ads.Initialize()`…). |
| DataSync / KvStore | Director auto-created | `await DataSync.WaitUntilReadyAsync()`. Before using `KvStore.Get/Set`, call `await KvStore.SetDefaultBudgetAsync("<budget name>")`. |
| ItemDatabase | `AfterSceneLoad` if the config exists | `await ItemDatabase.InitializationTask` |
| Achievement | `AfterSceneLoad` (falls back to the local JSON provider) | — |
| Haptics | **No** | `Haptics.Initialize()` |
| Sound | **No** (lazy on first call) | `Sounds.Initialize()` |
| UserIdentity | Manager auto-created if the config exists | `await Identity.InitializeAsync()` |
| Leaderboard | Director auto-created if the config has a provider | `await LeaderboardDirector.Instance.InitializeAsync()` |
| PuzzleLevels | **No** | `await PuzzleLevel.InitializeAsync()` |
| DebugCaller, DirectCommand | Fully automatic | — |
| GridSystem | `GridManager` auto-created; boards initialize if `AutoConfigure` is on | otherwise `board.Initialize()` |
| SandEngine, ConveyorSystem, ParallelCollectorQueue | **No**. Plain C# objects you construct. | — |

**Sand on Finger's SDK start-up pattern** (`Assets/__Project/Scripts/Runtime/Bootstrap/Bootstrap.cs`, guarded by the project define `PRODUCTION_MOBILE_SDK`):

```csharp
var centre = IntegrationCentre.Instance;           // null if no asset
if (centre == null) { /* skip optional SDKs */ return; }
centre.Initialize();                               // idempotent per play session, main thread
```

The test `BootstrapGameTests.SavedLevel.cs` asserts `IntegrationCentre.AutomaticStartup == false`. `IsInitialized` only means the module reset pass is done; it does **not** mean any vendor SDK is ready. Firebase Core is started on demand with `await IntegrationCentre.Instance.ThirdPartyManager.EnsureFirebaseCoreAsync()`. The play session resets correctly with domain reload disabled.

---

## 5. Framework specifications

Each framework below is described with the same headings: **Purpose · Assembly & namespace · Public API · Setup · Usage · Editor tooling · Dependencies · Tests**. Signatures were read from source. Example ids such as `"coin"` and `"pop"` are placeholders.

### 5.1 SandEngine

**Purpose.** Cellular sand simulation on a packed `int` grid. It supports interchangeable backends: Burst jobs, GPU compute, single-thread, and a PLA (playable-ad) backend.

**Assembly & namespace.**
- Assembly: `Com.Scheherazade.SandEngine`, with `allowUnsafeCode`.
- Namespace: `Com.Scheherazade.Common.Frameworks.SandEngine`. The PLA backend and generated kernels are in `.Pla`.

**Public API** (`Frameworks/SandEngine/Runtime/`)

| Type | File | Role |
|---|---|---|
| `SandEngine` (plain C# class) | `SandEngine.cs`, `SandEngine.Removal.cs` | Simulation facade; see the method groups below. |
| `SandCollectionRegion` | `SandEngine.cs` | Region descriptor used by `CollectSandInRegions*`. |
| `ISandBackend`, `IScheduledSandBackend`, `ISandViewBackend`, `StepParams`, `JobBackend` | `SandBackend.cs` | Backend contracts and the Burst job backend. |
| `SandBackendFactory.Create(settings, w, h)`, `SandBackendType { Auto, Jobs, Gpu, SingleThread }` | `SandBackendFactory.cs` | Backend selection. |
| `SingleThreadBackend(width, height)`, `GpuBackend`, `Pla.SandPlaBackend` | | Backend implementations. |
| `ISandEngineSettings` (required), `ISandSettlingSettings`, `ISandCoherentFallSettings` (optional) | `ISandEngineSettings.cs` | Settings interfaces. Settings are borrowed and read live. |
| `ISandBackendSettings` | `ISandBackendSettings.cs` | `BackendType`, `GpuComputeShader` (not under `PLA_CREATIVE_BUILD`), `AllowBackendFallback`. |
| `ElementType { Empty = 0, Sand = 1, Wall = 2 }`, `SandCell`, `SandViewCell` | `SandTypes.cs` | Cell types. `SandCell` provides `Pack(ElementType type, int velocity, int payload)`, `PackColorVariant(int colorIndex, int variant)` and `GetPayload(int cell)`. |
| `SandRemovalSampleBuffer` | `SandRemovalSample.cs` | Removal samples. |
| `SandGravityRegion`, `IRegionalSandBackend`, `SandGravityDirection` | | Regional gravity. |
| Fallback view extraction | `SandViewExtraction.cs` | View extraction for custom backends. |

`SandEngine` method groups:
- Writing and emitting: `WriteCells`, `TryEmitSand`, `DrawStamp`, `Clear`, `Resize`.
- Stepping: `Step` or `ScheduleStep` / `CompleteStep`.
- Collecting: `CollectSand`, `CollectSandInRegions`, `CollectSandInRegionsNearestFirst`, `CollectSandInRegionsRandomized`, `CommitReservedRemovals`.
- Other: `CountSand`, `RegisterGravityRegion(string ownerId, RectInt bounds, GridCoord direction, int priority = 0)`, `RequestBatchCollapse`, `ViewBuffer`.

**Setup.**
- No ScriptableObject, component or Resources path is required. Implement `ISandEngineSettings` on any object or asset. Also implement `ISandBackendSettings` if you use the factory.
- The GPU backend needs `Frameworks/SandEngine/Runtime/Shaders/SandSimulation.compute` (GUID `fe6d791651734544b940bd045e99c65e`), passed in through `ISandBackendSettings.GpuComputeShader`. It is never loaded from Resources.
- Native WebGL is forced to `SingleThreadBackend`. `PLA_CREATIVE_BUILD` forces `SandPlaBackend`. Under PLA, buffers alias to `SandPlaBuffer<int>` instead of `NativeArray<int>`.
- Rendering, palettes, the LUT shader and pool accounting belong to the consumer.

**Usage.**

```csharp
using Com.Scheherazade.Common.Frameworks.SandEngine;
using var backend = new SingleThreadBackend(width: 64, height: 128);   // or SandBackendFactory.Create(backendSettings, 64, 128)
var engine = new SandEngine(backend, mySettings);                      // mySettings : ISandEngineSettings
int grain = SandCell.Pack(ElementType.Sand, velocity: 0, payload: SandCell.PackColorVariant(2, 3));
engine.WriteCells(cells);                    // int[] seed; or engine.TryEmitSand(index, colorByte)
engine.ScheduleStep(); engine.CompleteStep(); // or engine.Step()
if (((ISandViewBackend)backend).RefreshViewBuffer()) { /* upload engine.ViewBuffer to your texture */ }
int taken = engine.CollectSand(cx, cy, radiusCells: 4, matchColorIndex: 2, maxCount: 50);
```

For a complete example that uses only the public API, see [`IndependentConsumerTests.cs`](Frameworks/SandEngine/Editor/ConsumerTests/IndependentConsumerTests.cs). It includes a full `ISandEngineSettings` implementation.

**Editor tooling.**
- `Tools/SandSim/Sand PLA Backend/Regenerate Kernels` and `Tools/SandSim/Sand PLA Backend/Validate Kernels`, from `Editor/Generation/SandPlaKernelGenerator.cs`.
- The generator produces `Runtime/SandPlaBackend/Generated/*.g.cs` from `SandAlgorithmCore.cs`, `SandResolutionJobs.cs`, `RegionalSandStepJob.cs` and `SandBatchCollapse.cs`. Never hand-edit the generated files.

**Dependencies.**
- Common, GridSystem (`GridCoord`), `Unity.Collections`, `Unity.Burst`.
- Disable defines: `SCHEHERAZADE_DISABLE_SAND_ENGINE`. `SCHEHERAZADE_DISABLE_GRID_SYSTEM` also disables it.

**Tests.**
- `Com.Scheherazade.SandEngine.EditorTests`: coherent fall, contact slip, frictionless wall, generated kernels, native backend compatibility, view refresh, supported slide, benchmark.
- `Com.Scheherazade.SandEngine.ConsumerTests`: public API only, no game references.

Further reading: [SandEngine README](Frameworks/SandEngine/README.md), [PLA backend README](Frameworks/SandEngine/Runtime/SandPlaBackend/README.md).

### 5.2 ConveyorSystem

**Purpose.** Closed-loop conveyor transport. It has a headless world, generation-checked payload handles, teleport modules, and pooled or GPU-instanced payload views. There is no physics; transport uses logical lanes.

**Assembly & namespace.** `Com.Scheherazade.ConveyorSystem` (no assembly references), namespace `Com.Scheherazade.Common.Frameworks.ConveyorSystem`.

**Public API** (`Frameworks/ConveyorSystem/Runtime/`)

| Type | Members |
|---|---|
| `ConveyorWorld(int payloadCapacity, int resultCapacity)` (`Core/ConveyorWorld*.cs`) | `CreateConveyor(string id, ConveyorPath path, IConveyorTransportProvider provider, …, channels)`, `TryInsertAt`, `TryReserveIngress`, `CommitIngress`, `CancelIngress`, `TryRemove`, `Tick(double dt, object driver = null)`, `ClaimClock`, `TryDequeueResult`, `DispatchResults`, `Shutdown(ConveyorShutdownDisposition)` |
| `ConveyorRuntime` (`Core/ConveyorRuntime.cs`) | One conveyor; `.Frame` holds published poses |
| `ConveyorManager` component (`Components/ConveyorManager.cs`) | Fields `conveyors[]`, `payloadCapacity` (4096), `fixedStep` (1/60), `maximumCatchUpSteps`. Members `World`, `Running`, `ResultPublished`, `Initialize()`, `StepOnce()`, `Configure(...)`, `Shutdown(...)` |
| `Conveyor` component (`Components/Conveyor.cs`) | Fields `id`, `definition`, `configuration`. Members `Runtime`, `Configure(id, definition, configuration)`, `Initialize(world)`, `Render()` |
| Contracts (`Contracts/`) | `IConveyorTransportProvider`, `IConveyorPayloadViewProvider`, `IConveyorPayloadView`, `IConveyorModuleFactory`, `IConveyorPathProvider`, `IConveyorGeometryProvider` |
| Value types (`Contracts/ConveyorTypes.cs`) | `ConveyorPayloadDescriptor(long consumerKey, int profileId = 0)`, `ConveyorPayloadHandle`, `ConveyorResult`, `ConveyorAdmissionStatus`, `ConveyorShutdownDisposition` |
| Transport | `LogicalLaneTransportProvider(double speed = 1, double slotSpacing = 0.5, …)`, `LogicalPayloadProfile(int id, int footprintSlots)` |
| Path | `ConveyorDefinitionSnapshot(IReadOnlyList<Vector3> points)` or `(IReadOnlyList<ConveyorSegmentPlacement> segments)`, `RoundedPolylinePathProvider.Bake(snapshot, Matrix4x4)` |
| Teleport | `TeleportModuleFactory(string destinationId, double entrance, double exit, …)`, `BlockingTransferPolicy` |

**Setup.**

Create the ScriptableObjects from **Create > Scheherazade/Conveyor System/…**:

| Group | Assets |
|---|---|
| Core | `Definition`, `Configuration`, `Prefab Segment` |
| Providers | `Logical Transport`, `Rounded Path`, `Generated Belt Geometry`, `Rimmed Belt Geometry`, `Prefab Segment Geometry` |
| Views | `Instanced Payloads`, `Palette Grains`, `Pooled Payloads` |
| Modules and policies | `Modules/Teleport`, `Policies/Blocking`, `Policies/Vaporizing` |

Notes:
- Shader: `Runtime/Shaders/ConveyorColor.shader` (URP and Built-in passes, per-instance `_BaseColor`). Palette views need an instancing shader that exposes `_BaseColor`.
- Scene flow: add a `Conveyor` and a `ConveyorManager`, then add the conveyor to `conveyors`. In Play Mode, use `manager.World` and `conveyor.Runtime`.
- The manager claims the world clock and drives synchronous backends only.

**Usage (headless).**

```csharp
var def  = new ConveyorDefinitionSnapshot(new[]{ new Vector3(-3,0,-2), new Vector3(3,0,-2), new Vector3(3,0,2), new Vector3(-3,0,2) });
ConveyorPath path = new RoundedPolylinePathProvider().Bake(def, Matrix4x4.identity);
var world = new ConveyorWorld(payloadCapacity: 1024, resultCapacity: 2048);
ConveyorRuntime a = world.CreateConveyor("a", path, new LogicalLaneTransportProvider(speed: 1.5, slotSpacing: 0.5), channels: 2);
var status = world.TryInsertAt(a, new ConveyorPayloadDescriptor(consumerKey: 123, profileId: 0), channel: 0, distance: 1, out ConveyorPayloadHandle handle);
world.Tick(1.0 / 60.0);
while (world.TryDequeueResult(out ConveyorResult r)) { /* reconcile accounting */ }
world.Shutdown(ConveyorShutdownDisposition.Discard);
```

Rules:
- Drain results every tick, because the result queue is bounded and applies back-pressure.
- Destructive producers reserve first: `TryReserveIngress`, then `CommitIngress` or `CancelIngress`.

**Editor tooling.**
- `Tools/Scheherazade/Conveyor System/Create Starter Assets…`
- `Tools/Scheherazade/Conveyor System/Conveyor Editor` (dockable window)
- `GameObject/Scheherazade/Conveyor System/Conveyor` and `…/Manager`
- Custom inspector with Scene View handles and prefab baking (`ConveyorEditor`, `ConveyorEditorBaker`).

**Dependencies.** Unity engine only. Disable define: `SCHEHERAZADE_DISABLE_CONVEYOR_SYSTEM`. It can be copied on its own.

**Tests.**
- `Com.Scheherazade.ConveyorSystem.EditorTests`: editor window, manufacturing, mesh alignment, pose modifier.
- `Com.Scheherazade.ConveyorSystem.ConsumerTests`: frame publisher, indexed swarm, runtime, teleport.
- `Com.Scheherazade.ConveyorSystem.PlayModeTests`: lifecycle.

Further reading: [ConveyorSystem README](Frameworks/ConveyorSystem/README.md).

### 5.3 ParallelCollectorQueue

**Purpose.** Headless, single-threaded model of parallel front-loaded collector boxes. It covers type-matched intake, a FIFO reserve, linked pairs and an event queue.

**Assembly & namespace.** `Com.Scheherazade.ParallelCollectorQueue` (`noEngineReferences: true`, pure C#), namespace `Com.Scheherazade.Common.Frameworks.ParallelCollectorQueue`.

**Public API.**
- `ParallelCollectorQueue(IReadOnlyList<CollectorDefinition> definitions, int queueCount = 4, … targetDepth, eventCapacity)`. Passing `eventCapacity: 0` means `max(64, MaximumEventsPerCollection)`.
  - Collection: `TryCollect(queue, handle, typeId, offeredUnits, out int accepted)`, `TryCollectQueued`.
  - Lookup: `TryGetFront`, `TryGetCollector`, `GetCollectorAt`, `GetQueuedCollector`, `GetReserveCollector`.
  - Blocking: `SetQueueBlocked`, `IsQueueBlocked`.
  - Events: `TryDequeueEvent`, `DispatchEvents`, the event `EventPublished`.
  - Other: `CreateSimulationCopy`, `TryReorderUncreditedSegment`.
  - Properties: `IsCompleted`, `RemainingCollectorCount`, `TotalRequiredUnits`, `CollectedUnits`.
- `CollectorDefinition(int id, int typeId, int requiredUnits, int linkedGroupId = NoLinkedGroup)`.
- `CollectorHandle`, `CollectorSnapshot`, `CollectorQueueEvent`, `FixedCollectorColumns`.
- `CollectorCollectionStatus`: `Accepted`, `InvalidQueue`, `InvalidQuantity`, `Empty`, `StaleCollector`, `Blocked`, `TypeMismatch`, `FilledHeld`, `EventBufferFull`.

**Setup.** No assets, components or per-frame pump are needed. Create one instance per run; it has no `Dispose`. A typical configuration is `queueCount: 4, targetDepth: 3`.

**Usage.**

```csharp
var q = new ParallelCollectorQueue(new[]{
    new CollectorDefinition(10, typeId: 0, requiredUnits: 120),
    new CollectorDefinition(20, typeId: 1, requiredUnits: 80) }, queueCount: 2, targetDepth: 1);
if (q.TryGetFront(0, out CollectorSnapshot front))
    q.TryCollect(0, front.Handle, front.Definition.TypeId, offeredUnits: 1, out int accepted);
while (q.TryDequeueEvent(out CollectorQueueEvent e)) { /* update views */ }
```

Rules:
- `EventBufferFull` rejects the whole offer. Drain the events and retry.
- Choose one event model: polling, or `EventPublished` together with `DispatchEvents()`.
- The queue is not thread-safe.

**Editor tooling.** None. **Dependencies.** None. Disable define: `SCHEHERAZADE_DISABLE_PARALLEL_COLLECTOR_QUEUE`.

**Tests.** `…ParallelCollectorQueue.EditorTests` (queue, fixed columns) and `…ParallelCollectorQueue.ConsumerTests`.

Further reading: [ParallelCollectorQueue README](Frameworks/ParallelCollectorQueue/README.md).

### 5.4 GridSystem

**Purpose.** A pluggable cell grid. It provides placeable occupants, a drag-and-snap "drifter", and provider interfaces for input, coordinates, cell views and feedback.

**Assembly & namespace.** `Com.Scheherazade.GridSystem`, namespace `Com.Scheherazade.Common.Frameworks.GridSystem`.

**Public API** (`Frameworks/GridSystem/Runtime/`)

| Type | Members |
|---|---|
| `GridBoard` component (`Manager/GridBoard.cs`, menu `Scheherazade/Grid System/Grid Board`) | Fields `configuration`, `_cellsPerChunk` (256), `cellRoot`, `autoCreateCellContainer`, `cellContainerName`. Events `MouseDownOnCell`, `MouseDragOnCell`, `MouseUpOnCell`, `AllCellsCreated`, `AllCellsCleared`, `DrifterCreated`, `SnappedCellChanged`, `DrifterAppended`, `DriftingFinished`. Methods `Initialize()`, `InitializeAsync(ct)`, `InitializeCoroutine()`, `Shutdown()`, `Resize(GridCoord, bool[] mapping = null)`, `Tick()`, `PlaceObjectAtPosition(GridCoord, IGridOccupant)`, `CheckObjectPlaceable`, `MoveOccupants`, `RemoveObject`, `AccessCell`, `Clear`, `ResetMap`. Properties `Map`, `Drifter`, `GridSize`, `Coordinates`. |
| `GridManager` (hidden singleton) | `EnsureCreated()`, `GetGrid(string id)`; ticks boards in `Update` |
| Map and cells | `GridMap`, `GridCell`, `GridCellFlag`, `GridOccupantFlag`, `GridCoord(int x, int y)`, `DirectionFlag` |
| `GridConfiguration` (asset, `Scheherazade/Grid System/Grid Configuration`) | `Id`, `AutoConfigure`, `GridSize`, `PoolSize`, `BorderSize`, drifter speed and nudge, provider slots |
| Occupants | `GridOccupant`, `IGridOccupant`, `PlaceableObject` (asset, `Scheherazade/Grid System/Placeable Object`), `PlaceableObjectGrid` |
| Drifting | `GridDrifter`, `GridSnappingAdapter`, `IDrifter`, `IGridDrifterModule`, `GridOccupancyDriftModule` |

**Setup.** **You must implement the provider ScriptableObjects.** No concrete providers ship with the framework:

| Interface | Members |
|---|---|
| `IGridCellFactoryProvider` | `BindParent`, `AttachCellView`, `DetachCellView`, `RefreshCellView`, `SetCellActive` |
| `IGridCoordinateProvider` | `CellToWorld`, `WorldToCell`, `TryRaycastGridPlane`, `Flatten`, `Unflatten` |
| `IGridPointerProvider` | `Ready`, `IsPointerActive`, `IsPointerOverUI`, `GetPointerRay` |
| `IGridFeedbackProvider` | — |
| `IGridGameStateProvider` | `IsPaused`, `IsInteractionActive`, `ResolvePressCell` |
| `IBorderGenerator` | — |

Initialization:
- A board initializes itself only when `AutoConfigure` is enabled. Otherwise call `Initialize*` yourself.
- A board without a configuration logs an error and disables itself.

**Usage.**

```csharp
GridBoard board = GridManager.EnsureCreated().GetGrid("main");   // GridConfiguration.Id
// If the GridConfiguration has AutoConfigure off, initialize manually:
board.Initialize();
board.AllCellsCreated += () => { };
bool placed = board.PlaceObjectAtPosition(new GridCoord(2, 3), occupant);
GridCell cell = board.AccessCell(2, 3);
```

**Editor tooling.** `GridBoardEditor` (inspector) and `GridBoardSceneDebugger`. **Dependencies.** Common. Disable define: `SCHEHERAZADE_DISABLE_GRID_SYSTEM`; this also disables SandEngine. **Tests.** None.

### 5.5 PuzzleLevels

**Purpose.** Loads level data (text or bytes) through a configurable provider chain. It adds an LRU cache, preloading, overrides, custom path tags and an editor catalog build pipeline.

**Assembly & namespace.** `Com.Scheherazade.PuzzleLevels`, namespaces `Com.Scheherazade.Common.Frameworks.PuzzleLevels` and `.Providers`. `UNITY_ADDRESSABLES` is set automatically when Addressables is installed.

**Public API.**
- `PuzzleLevel` (static facade):
  - Initialization: `Initialize(float timeout = 30f)`, `InitializeAsync`, `InitializeTaskAsync`, `InitializeCoroutine`.
  - Loading: `GetLevelAsync(string levelId, float timeoutSeconds = 30f, CancellationToken)`, which returns `Awaitable<IPuzzleLevelData>`; also `GetLevelTaskAsync`, `GetLevelCoroutine`.
  - Cache: `TryGetPreloadedLevel`, `Preload(string)`, `ClearCache`, `RefreshCatalogs*`.
  - Properties: `IsInitialized`, `Status`, `AllowLoadLevels`, `CachedLevelIds`.
- `PuzzleLevelManager : AsyncResourceManagerBase<PuzzleLevelManager, TextAsset>`, a ScriptableObject singleton:
  - Tags: `SetCustomTag(s)`, `RemoveCustomTag`, `ClearCustomTags`.
  - Loading: `GetLevelAsync`, `PreloadLevel(Async)`, `ClearCache`, `RefreshCatalogs`.
  - Overrides: `GetOverrideRegistry`.
- `PuzzleLevelId`, implicitly converted from `string`.
- `IPuzzleLevelData`: `LevelId`, `Type`, `IsLoaded`, `GetText()`, `GetBytes()`, `GetParsed<T>()`, `TryGetParsed<T>(out T, out Exception)`.

**Setup.**
- Configure the framework in **Project Settings > Framework > Puzzle Levels**, which has catalog, preload and override tabs. The provider chain is the manager's serialized `initialProviders`.
- Provider assets, under **Create > Scheherazade/Puzzle Levels/…**:
  - `Providers/{Addressable, Cached (LRU), Downloadable, Reference Table Asset, Reference Table Provider, Resources Folder, Streaming Assets}`
  - `Preload Configuration`, `Preload Plugins/{Numeric Pattern, Authored Sequence}`, `Override Config`
- Provider paths, URLs and keys are format strings with `{id}`, `{0}` and `{customTag}`. An unresolved placeholder throws.
- Runtime lookup:
  - The manager resolves as `Resources/PuzzleLevelManager`, with an AssetDatabase fallback in the Editor.
  - The override config resolves as `Resources/PuzzleLevelOverrideConfig` when none is assigned.
  - The hidden `[PuzzleLevelOverrideRegistry]` is created `BeforeSceneLoad` unless `AllowOverrides` is false or a creative define is set.

**Usage.**

```csharp
using Com.Scheherazade.Common.Frameworks.PuzzleLevels;
await PuzzleLevel.InitializeAsync(timeout: 30f);
PuzzleLevel.Preload("level_002");
IPuzzleLevelData data = await PuzzleLevel.GetLevelAsync("level_001");
string text = data.GetText();
if (data.TryGetParsed<MyLevel>(out var level, out var error)) { /* use level */ }
```

**Editor tooling.**
- Menus: `Tools/Puzzle Levels/Override Injector` and `Tools/Puzzle Levels/Validate Project`.
- The settings page `Project/Framework/Puzzle Levels`.
- The catalog pipeline (`Editor/Catalogs/`, `GitCatalogCollector`), with `PuzzleLevelCatalogBuildProcessor : BuildPlayerProcessor` (callback order −1000).
- A separate validation assembly, `Com.Scheherazade.PuzzleLevels.Editor.Validation`.

**Dependencies.** Common (AsyncResourceLoader, Threading, Logging) and Addressables (optional). Disable define: `SCHEHERAZADE_DISABLE_PUZZLE_LEVELS`.

**Tests.** `Com.Scheherazade.PuzzleLevels.EditorTests` covers the catalog pipeline and workspace, settings navigation and presentation, build guard, lifecycle, preload plugins, provider actions and provider safety.

### 5.6 ItemDatabase

**Purpose.** A persistent, transactional inventory. It has item definitions, typed tag data, a commit queue with revision and idempotency write contexts, middleware, an expiry scheduler, and persistence through DataSync.

**Assembly & namespace.** `Com.Scheherazade.ItemDatabase`, namespaces `Com.Scheherazade.Common.ItemDatabase` and `.Middlewares`.

**Public API.**

`ItemDatabase` (static facade):

| Group | Members |
|---|---|
| State | `IsEnabled`, `State`, `InitializationTask` |
| Reads | `GetItem`, `GetTag<T>`, `HasItem`, `HasTag<TTagDef>`, `GetQuantity(string)`, `Count`, `AllItems`, `Query()`, `GetDefinition` |
| Writes | `AddItemAsync` (overloads: `InventoryItem`, `AddItemRequest`, `AddItemRequest` + `ItemDatabaseWriteContext`), `RemoveItemAsync`, `TryRemoveItemAsync`, `RemoveQuantityAsync`, `SetTagAsync<T>`, `TrySetTagAsync<T>`, `RemoveTagAsync`, `TryRemoveTagAsync`, `ConsumeByItemIdAsync`, `TrySetTagAndAddNewItemAsync`, `ExpireNowAsync` |
| Exchanges | `PreviewExchange`, `ExecuteExchangeAsync` |
| Sync | `ReloadAsync`, `ForceSyncAsync` |
| Idempotency | `CreateWriteContext(string operationId = null)`, `GetOperationResult` |

Other types:
- `ItemDatabaseDirector : SingletonBehavior` (menu `Scheherazade/Item Database Director`): `ReadyTask`, the event `LifecycleStateChanged`, and the startup interface `IItemDatabaseStartupDefinition`.
- `ItemDatabaseConfiguration`: `ItemDefinitions[]`, `TagDefinitions[]`, `MiddlewareTypeNames[]`.
- `ItemDefinition`: `ItemId`, `Description`, `Metadata`, `Tags`.
- `TagDefinition` (abstract), with built-in tags `CurrencyTag`, `StackableTag` (`StackableData.count`), `ExpirableTag`, `ArmorTag`, `WeaponTag`. Data classes are linked with `[TagData(typeof(...))]` and implement `ITagData`.
- Requests and results:
  - `AddItemRequest(itemId, quantity = 1, requestedKey = null, customName = null, createdAtUtc = null, initialTags = null)`
  - `InventoryExchangeRequest`, `InventoryCost(itemId, quantity)`
  - `ItemDatabaseWriteContext(storeId, expectedRevision, operationId, issuedAtUtc = null)`
  - `ItemOperationResult`: `Succeeded`, `IsDurable`, `WasReplay`
- Middleware: `AutoStackMiddleware`, `ExpirableItemMiddleware`, `ValidationMiddleware`, and interfaces such as `IItemDatabaseBeforeAddMiddleware`.

**Setup.**
- The configuration asset is required at `Resources/Integration/Managers/ItemDatabaseConfiguration`. **If it is missing, the module is Disabled**: writes do nothing or return "unavailable".
- Create the configuration, items and tags in **Project Settings > Framework > Item Database**. There is no `CreateAssetMenu` entry for them.
- `ItemDatabaseDirector.Bootstrap()` runs `AfterSceneLoad` when the configuration exists. It runs earlier if the active scene has one root component implementing `IItemDatabaseStartupDefinition`. Creative defines skip it; under `PLA_CREATIVE_BUILD` it completes as Disabled.
- Persistence: `ItemDatabaseSyncer` with `DataSyncItemDatabaseTransport`, DataSync key `"item_db"`.

**Usage.**

```csharp
using IDB = Com.Scheherazade.Common.ItemDatabase.ItemDatabase;
await IDB.InitializationTask;
if (!IDB.IsEnabled) return;
var ctx = IDB.CreateWriteContext("grant-welcome-1");      // stable operation id = safe retry/replay
ItemOperationResult r = await IDB.AddItemAsync(new AddItemRequest("coin", quantity: 100), ctx);
long coins = IDB.GetQuantity("coin");
```

**Editor tooling.**
- `Tools/Scheherazade/Item Database/Validate Configuration`. It also runs as a pre-build step.
- The settings page `Project/Framework/Item Database`, including saved-data debugging.
- An `ItemDefinition` inspector.

**Dependencies.** Common (singletons, DataSync, logging). Disable define: `SCHEHERAZADE_DISABLE_ITEM_DATABASE`; this also disables Economy.

**Tests.**
- `Com.Scheherazade.ItemDatabase.EditorTests` covers acknowledged storage, conditional tag-and-add, default startup, durable inventory, integrity, key status and local snapshots.
- `Com.Scheherazade.ItemDatabase.SavedDebug.EditorTests` covers the saved-data debug tooling.

### 5.7 Economy

**Purpose.** Data-driven transactions: costs and rewards over ItemDatabase items, executed atomically through `ItemDatabase.ExecuteExchangeAsync`. It also defines in-app purchase packs.

**Assembly & namespace.** `Com.Scheherazade.Economy`, namespace `Com.Scheherazade.Economy`.

**Public API.**

Assets (all under **Create > FallAway/Economy/…**):

| Asset | Members |
|---|---|
| `Transaction` | `TransactionId`, `Name`, `Costs`, `Rewards`. Costs and rewards may come from `TransactionItemListProvider` or `TransactionItemOverrideProvider` assets. |
| `TransactionDatabase` | `Transactions`, `GetTransactionById`, `FindOne`, `FindMany`, `CheckRegistered` |
| `InAppPurchasePack` | `packId`, `packName`, `transactions`, `recoveryTransactions`, `allowRecover`, `saleDisplay`; implements `IInAppPurchaseProduct` |
| `InAppPurchaseDatabase` | `Packs`, `PackMapping` |

Code types:
- `TransactionItem(ItemDefinition, int)`, with `DateTime` or `TimeSpan` expiry overloads, and `ExpirationMode`.
- `TransactionManagerBase<T> : SingletonBehavior<T>` (abstract, component menu `Scheherazade/Economy/Transaction Manager`): `CheckTransactionPerformable(Transaction)`, `CheckTransactionsPerformable(IEnumerable<Transaction>)`, `PerformTransactionsAsync(IEnumerable<Transaction>, ItemDatabaseWriteContext, CancellationToken = default)` returning `Task<TransactionResult>`, and the event `TransactionCompleted`.
- `EconomyTransactionCompiler.Compile(IEnumerable<Transaction>, ItemDatabaseWriteContext)` returns an `InventoryExchangeRequest`. It requires a non-empty `OperationId` and accepts at most 128 transactions.
- `TransactionResult` (`Operation`, `Success`, `ErrorMessage`) and `InAppPurchaseResult`.

**Setup.**
1. Create `ItemDefinition`s through ItemDatabase.
2. Create `Transaction` assets and, if you want registries, the databases.
3. Subclass `TransactionManagerBase<T>` and put the subclass on a GameObject.

**Usage.**

```csharp
class GameTransactions : TransactionManagerBase<GameTransactions> { }

var ctx = Com.Scheherazade.Common.ItemDatabase.ItemDatabase.CreateWriteContext("buy-pack-42");
if (GameTransactions.Instance.CheckTransactionPerformable(buyTx)) {
    TransactionResult res = await GameTransactions.Instance.PerformTransactionsAsync(new[]{ buyTx }, ctx);
    if (!res.Success) Debug.LogWarning(res.ErrorMessage);
}
```

**Editor tooling.** Only the asset menus. **Dependencies.** Common and ItemDatabase. Disable defines: `SCHEHERAZADE_DISABLE_ECONOMY` and `SCHEHERAZADE_DISABLE_ITEM_DATABASE`.

**Tests.** `Com.Scheherazade.Economy.EditorTests`: transactions and assembly-boundary tests. It reuses the ItemDatabase test harness.

### 5.8 Achievement

**Purpose.** Achievement unlock and progress tracking through a pluggable provider. The default provider stores local JSON.

**Assembly & namespace.** `Com.Scheherazade.Achievement`, namespace `Com.Scheherazade.Common.Achievement`.

**Public API.**
- `Achievement` (static-style facade): `UnlockAsync(id, ct)`, `IncrementAchievementAsync(id, int steps, ct)`, `GetStateAsync(id, ct)`, `GetAllStatesAsync(ct)`, and the fire-and-forget `Unlock` and `IncrementAchievement`. Every call first awaits `AchievementDirector.ReadyTask`.
- `AchievementDirector` (`DontDestroyOnLoad`): events `AchievementUnlocked`, `ProgressUpdated`, `Upgraded`, `Error`.
- `AchievementConfiguration`: `ProviderAsset` / `Provider`, `Achievements[]`.
- `AchievementDefinition`: `Id`, `DisplayName`, `Description`, `Type` (`OneTime` or `Upgradable`), `MaxSteps`, `IncrementValue`, `TotalTarget`.
- `AchievementState`: `Id`, `IsUnlocked`, `Progress`, `CurrentStep`, `UnlockedAt`, `LastUpdatedAt`.
- `IAchievementProvider`: `ProviderId`, `IsAvailable`, `InitializeAsync`, `UnlockAsync`, `IncrementProgressAsync`, `GetStateAsync`, `GetAllStatesAsync`. The default implementation is `LocalAchievementProvider`, which writes JSON under `persistentDataPath`.

**Setup.**
- The configuration lives at `Resources/Integration/Managers/AchievementConfiguration` and is created in **Project Settings > Framework > Achievements**.
- The director is created automatically `AfterSceneLoad`. Creative defines skip it. Without a configuration it falls back to `LocalAchievementProvider`, but definitions only come from the configuration.

**Usage.**

```csharp
using Com.Scheherazade.Common.Achievement;
await Achievement.UnlockAsync("first_win");
await Achievement.IncrementAchievementAsync("collect_100", steps: 5);
AchievementState s = await Achievement.GetStateAsync("collect_100");
AchievementDirector.Instance.AchievementUnlocked += (id, state) => { };
```

The class has the same name as its namespace, so fully qualify it if the name collides.

**Editor tooling.** The settings page only. **Dependencies.** Common. Disable define: `SCHEHERAZADE_DISABLE_ACHIEVEMENT`. **Tests.** None.

### 5.9 Integration (ads, IAP, tracking, remote config, review, segmentation, currency)

**Purpose.** A registry of "manager" ScriptableObjects owned by `IntegrationCentre`, with static facades for each vendor domain. Firebase Core readiness is available on demand.

**Assembly & namespace.**
- Compiled **into `Com.Scheherazade.Common`** through `Frameworks/Integration/Runtime/Com.Scheherazade.Common.asmref`. The editor code goes into `Com.Scheherazade.Editor` through `Editor/Com.Scheherazade.Common.Editor.asmref`.
- There is no disable define; each provider compiles out under its own `#if`.
- Namespaces: `Com.Scheherazade.Common.Integration` plus `.Ads`, `.InAppPurchase` (`.Processing`, `.Validation`), `.RemoteConfig`, `.Tracking`, `.Segmentation`, `.IAR`, `.Converter`.

**Folder map** (`Frameworks/Integration/Runtime/`):
- `Ads/` and `Ads/ApplovinMax/`
- `Converter/`, with `FallbackExchange/` and `Fawazahmed0Exchange/`
- `Facades/`
- `IAR/` (in-app review)
- `InAppPurchase/`, with `Processing/`, `PseudoIap/`, `UnityIap/`, `Validation/`
- `RemoteConfig/` and `RemoteConfig/Firebase/`
- `Segmentation/`
- `Tracking/`, with `Adjust/`, `AppMetrica/`, `Firebase/`

Editor code is in `Frameworks/Integration/Editor/` (`Ads`, `InAppPurchase`, `Tracking`, and the test assemblies). Play-mode tests are in `Frameworks/Integration/Tests/PlayMode/`.

**Public API**

| Type | Role |
|---|---|
| `IntegrationCentre` (`SingletonScriptableObject`) | `Initialize()`, `AutomaticStartup`, `IsInitialized`, `Modules`, `GetModule<T>()`, `ThirdPartyManager` (`ThirdPartyReadiness`) |
| `Integration` (static registry) | `AdsManager`, `InAppPurchaseManager`, `RemoteConfigManager`, `TrackingManager`, `InAppReviewManager`, `UserSegmentation`, `CurrencyConverter`, `Status`, `IsReady`, `GetManager<T>()`, `TryGetManager<T>()`, `GetModule<T>()` |
| `ThirdPartyReadiness` | `EnsureFirebaseCoreAsync()`, shared across the play session; a retryable failure is retried once on a later explicit call |
| Facades (`Facades/`) | `Ads`, `InAppPurchases`, `Tracking`, `RemoteConfig`, `Segmentation`, `InAppReview`, `Currency`, each with `Initialize` / `InitializeCoroutine` / `InitializeAsync` |
| Abstract managers (subclass them) | `AdsManagerBase<T>`, `InAppPurchaseManagerBase<T>`, `TrackingManagerBase<T>`, `RemoteConfigManagerBase<T>`, `InAppReviewManagerBase<T>`, `UserSegmentationBase<T>`, `CurrencyConverterBase<T>`. Each is a `SingletonScriptableObject<T>` and an `IIntegrationModule`. |
| Providers | `ApplovinMaxAdsServiceProvider`, `UnityInAppPurchaseProvider`, `PseudoInAppPurchaseProvider`, `FirebaseTrackingProvider`, `AdjustTrackingProvider`, `AppMetricaTrackingProvider`, `FirebaseRemoteConfigProvider`, `MockRemoteConfigProvider`, `GooglePlayInAppReviewModule`, `OpenStoreInAppReviewModule`, Adjust and cached segmentation providers, `FirebaseUserSegmentationTracker` |
| IAP processing | `InAppPurchaseProcessingOptions`, `ITransactionProcessingIapProvider.ConfigureTransactionProcessing(options)` |
| IAP validation | `InAppPurchaseReceiptValidationPipeline` and its steps `SingleProductOrderValidationStep`, `StoreKit2ReceiptValidationStep`, `EditorSimulatedReceiptValidationStep`, `GooglePlayTangleReceiptValidationStepBase` |
| Handles | `PurchaseHandle`, `PurchaseResult`, `AdsInvocationHandler` (`Observe(...)`) |

Facade calls:

| Facade | Calls |
|---|---|
| `Ads` | `ShowRewarded(placement)`, `ShowInterstitial(placement, force)`, `ShowBanner()`, `ShowAppOpen(placement)` |
| `InAppPurchases` | `BuyProduct(id)`, `BuyProductAsync(id)` → `Task<bool>`, `RestorePurchases()`, `GetProductPrice(id)` |
| `Tracking` | `TrackAction(name, params (string, object)[])` |
| `RemoteConfig` | `Get<T>()`, `WaitForConfigAsync` |
| `InAppReview` | `Request()` |
| `Currency` | `Convert(from, to, amount)` |
| `Segmentation` | `WaitForInitializedAsync` |

When no manager is registered:
- Non-async calls fail safe: they do nothing or return a terminal `Failed` / `Unavailable` handle.
- `*Async` calls throw `IntegrationModuleNotFoundException`.

**Setup.**

Asset menus (`CreateAssetMenu`):

| Menu path | Creates |
|---|---|
| `Scheherazade/Integration/Integration Centre` | `IntegrationCentre` |
| `Dev Menu/Integration/Ads/Ads Configuration` | Ads configuration |
| `Scheherazade/Ads Service Providers/Applovin Max` | `ApplovinMaxAdsServiceProvider` |
| `Scheherazade/In-App Purchase Providers/{Unity IAP, Pseudo Provider}` | IAP providers |
| `Scheherazade/IAP Validation/Receipt Validation Pipeline`, `…/Steps/{Single Product Order, StoreKit 2 Receipt, Editor Simulated Receipt}` | Validation pipeline and steps |
| `Scheherazade/Tracking Providers/{Firebase, Adjust, AppMetrica}` | Tracking providers |
| `Scheherazade/Remote Config Providers/{Firebase, Mock}` | Remote-config providers |
| `Scheherazade/Segmentation Providers/{Adjust, Cached}`, `Scheherazade/Segmentation Trackers/Firebase` | Segmentation |
| `Scheherazade/Providers/In-App Review/Open Store` | `OpenStoreInAppReviewModule` |

Wiring:
- Concrete managers have no asset menu. Subclass the base, create the asset (or let **Project Settings > Integration** create it), and list it in `IntegrationCentre.moduleScriptableObjects`.
- The Ads provider holds the SDK key, consent setting and ad unit ids. Never log or commit the key.
- IAP receipt validation:
  1. Bind the pipeline under **Integration > In-App Purchase > Receipt Validation**. That binding alone does nothing.
  2. In your derived IAP manager, pass `ReceiptValidationPipeline` into `InAppPurchaseProcessingOptions`.
  3. Call `ConfigureTransactionProcessing(options)` before the provider initializes.
- Ads defaults: `ShowInterstitialAdsInterval` is 120 s and the initialization timeout is 30 s. The interval mode is `DeltaTime` or `TimePoint`.

Startup sequence:
1. `IntegrationCentre.Bootstrap()` runs `BeforeSceneLoad`; creative defines skip it.
2. It calls `Initialize()` only when `AutomaticStartup` is true. The serialized default is `true`; set it to false when your app owns SDK startup.
3. `Initialize()` builds `Modules`, registers each module's interfaces with `Integration`, spawns the hidden `[Scheherazade Integration Ticker]` (`DontDestroyOnLoad`), and calls `Reset()` on every module.
4. It runs once per play session. A failed attempt is not retried in the same session, and the session resets correctly when domain reload is disabled.
5. Vendor SDKs start only when you call the facade `Initialize*` methods.
6. Firebase Core starts only through `EnsureFirebaseCoreAsync()`, and only in Play Mode on the active centre.

Vendor gating:

| SDK | Gate |
|---|---|
| AppLovin MAX | `APPLOVIN_MAX` |
| Unity IAP 5.x | `UNITY_PURCHASING`, plus a project-generated `GooglePlayTangle` for Google receipts |
| Firebase Core | `FIREBASE_APP`, only in the Editor, Android or iOS |
| Firebase analytics | `FIREBASE_ANALYTICS` |
| Firebase remote config | `FIREBASE_REMOTE` |
| Adjust | `TRACKING_ADJUST` (manual) |
| AppMetrica | `TRACKING_APPMETRICA` |
| Google in-app review | `GOOGLEPLAY_REVIEW` (manual) |

Every gate also requires `!PLA_CREATIVE_BUILD`, and Firebase gates also exclude `CREATIVE_WEBGL` and `UNITY_LUNA`.

**Usage.**

```csharp
using Com.Scheherazade.Common.Integration;
using Com.Scheherazade.Common.Integration.Ads;
using Com.Scheherazade.Common.Integration.InAppPurchase;
using Com.Scheherazade.Common.Integration.Tracking;

IntegrationCentre.Instance.Initialize();      // only when AutomaticStartup == false; main thread, once per session
await Tracking.InitializeAsync();
Ads.Initialize();
Tracking.TrackAction("level_start", ("level", 3));
AdsInvocationHandler h = Ads.ShowRewarded("revive");
h.Observe(s => { if (s.IsTerminal && s.Status == AdsInvocationStatus.Succeeded && s.RewardEarned) Grant(); });
PurchaseHandle p = InAppPurchases.BuyProduct("coins_small");
await IntegrationCentre.Instance.ThirdPartyManager.EnsureFirebaseCoreAsync();
```

**Editor tooling.**
- Project Settings pages: `Project/Integration` and `Project/Integration/{Ads, Tracking, In-App Purchase, Remote Config, In-App Review, User Segmentation, Third Party Manager}`.
- Related tools: the Dependencies Downloader, the Crashlytics symbol uploader, and the DataSync player-build validation (§7).

**Tests.**
- `Com.Scheherazade.Integration.ThirdParty.EditorTests`: third-party manager, Firebase remote-config, shared and tracking startup, segmentation consent.
- `Com.Scheherazade.InAppPurchase.Validation.EditorTests`: purchase handle, receipt pipeline.
- `Com.Scheherazade.Integration.ThirdParty.PlayModeTests`: centre session.

Further reading: [Ads README](Frameworks/Integration/Runtime/Ads/README.md), [IAP processing README](Frameworks/Integration/Runtime/InAppPurchase/Processing/README.md), [receipt validation README](Frameworks/Integration/Runtime/InAppPurchase/Validation/README.md).

### 5.10 UserInterface (uGUI panels and portable Lua UI host)

**Purpose.** This framework has two layers:
1. A legacy uGUI panel system.
2. A **portable UI host**: a UI Toolkit prefab driven by interpreter-only Lua (XLua), packaged as a `UIPluginDefinition`. It is loaded from Addressables or a file bundle and mounted by `UIHost`.

**Assemblies.**

| Assembly | Folder | Namespace | References |
|---|---|---|---|
| `Com.Scheherazade.UserInterface` | `Runtime/` | `Com.Scheherazade.Common.UserInterface` | Common, Haptics |
| `Com.Scheherazade.UserInterface.Hosting` | `Runtime/Hosting/` | `…UserInterface.Hosting` | `XLua.Runtime` |
| `Com.Scheherazade.UserInterface.Addressables` | `Runtime/Addressables/` | `…UserInterface.Hosting` | Hosting, Addressables, ResourceManager |
| `…Hosting.Editor`, `…Addressables.Editor` | `Editor/Hosting`, `Editor/Addressables` | `…Hosting.Editor` | |

Disable define: `SCHEHERAZADE_DISABLE_USER_INTERFACE`. The panel assembly also needs Haptics enabled.

**Public API: panels.**
- `UIManagerBase<TSelf>`.
- `UIPanelBase`: requires Canvas, GraphicRaycaster, RectTransform and CanvasGroup. Events `PreShowPanel`, `ShowStarted`, `ShowCompleted`, `PreHidePanel`, `HideStarted`, `HideCompleted`.
- `UIPanelContentBase`, `UIPanelBackgroundBase`, `[UIPanelInfo(panelId)]`.
- `UIPanelInstance<T>`: `Show`, `Hide`, `ForceInitialize`, `Release`.
- `AnimationHandle`.
- `UIHapticButton` (component menu `UI/UI Haptic Button`, default rhythm `"medium_tap"`).

**Public API: hosting.**

| Type | Members |
|---|---|
| `UIPluginRegistry` | `Register(string adapterId, Func<GameObject, IUIPlugin> factory)` |
| `UIActionRegistry` | `Register(string id, Func<bool> available, Action execute)` |
| `UIHost(registry, actions)` | `Mount(IUIPluginPackage package, Transform inactiveParent)` (takes ownership of the package), `Show()`, `Tick()`, `Activate(actionId)`, `HandleBack()`, `State` |
| `UIHostState` | `Empty`, `PackageLoaded`, `Initializing`, `Ready`, `Hidden`, `Failed`, `Disposed` |
| `UIPluginDefinition` (ScriptableObject) | `Configure(string id, string adapter, GameObject content, string entry, UILuaModule[] sources, string[] screenIds, string[] modalIds, string firstScreen, string root)`, `Validate()`, `CurrentHostApiVersion = 1` |
| `UIToolkitLuaPlugin` | `AdapterId = "toolkit.lua.v1"`; its Lua API methods are `[Preserve]` |
| Loading | `UIAddressablePackage.LoadAsync(string address, CancellationToken = default)` → `Awaitable<UIAddressablePackage>`; `UIPluginPackage.LoadAsync(string catalogPath, CancellationToken)` → `Awaitable<UIPluginPackage>`; `UIPluginCatalog` |
| Other | `UIPluginContext`, `IUIPluginPackage`, `IUIPlugin`, `UINavigation`, `UILuaRuntime` |

**Setup.**
- Install XLua and its native libraries (§2.3).
- `UILuaRuntime.ValidateInterpreter` accepts only Lua 5.3 or 5.4 with no JIT; LuaJIT throws `NotSupportedException`.
- `UIPluginDefinition.Validate()` limits: host API 1, at most 4 MiB of Lua source, 32 modules, 64 windows, an 8 KiB catalog, and a 64 MiB bundle.
- Mounting rules:
  - `Mount` may be called only once, and the parent must be **inactive**.
  - A failed mount sets `State = Failed`.
  - `Show()` requires the owner to be active.
  - Call `Tick()` every frame.
- Addressables delivery (Editor): `UIAddressableRegistration.Register(definition, address, groupName)`, then `EnableStandardPlayerBuild()` and `BuildContent()` before you build the player.
- File-bundle delivery: `UIPluginBundleBuilder.Build(definition, bundleFile, outputFolder, BuildTarget)` returns a `UIPluginCatalog`. Load it with `UIPluginPackage.LoadAsync(catalogPath, token)`.
- Settings are stored in `ProjectSettings/PortableUISettings.json`; the default output root is `../artifacts/portable-ui-builds`.

**Usage.**

```csharp
using Com.Scheherazade.Common.UserInterface.Hosting;
var registry = new UIPluginRegistry();
registry.Register(UIToolkitLuaPlugin.AdapterId, go => new UIToolkitLuaPlugin(go));
var actions = new UIActionRegistry();
actions.Register("game.play", () => canPlay, OnPlay);
var package = await UIAddressablePackage.LoadAsync("ui/main");
var host = new UIHost(registry, actions);
host.Mount(package, inactiveOwner.transform);   // host now owns the package
inactiveOwner.SetActive(true);
host.Show();
// each frame: host.Tick();  input: host.Activate("game.play");  back: host.HandleBack();
```

Reference consumer files in Sand on Finger:
- `Assets/__Project/Scripts/Runtime/UserInterface/SandGameUi.cs` (runtime)
- `Assets/__Project/Scripts/Editor/UserInterface/SandLoadingUiBuilder.cs` (authoring)

**Editor tooling.**
- The settings page `Project/Portable UI`.
- Builder APIs: `UIPluginBundleBuilder`, `UIAddressableRegistration`, `PortableUiPackageActions` (`RegisterDefaultPackage`, `DefaultProfile`).

**Tests.** `Com.Scheherazade.UserInterface.Hosting.EditorTests` covers the host, Lua runtime, navigation, catalog, settings and settings view.

### 5.11 Haptics

**Purpose.** Platform haptics with timeline rhythms, using per-platform providers and a fire-and-forget facade.

**Assembly & namespace.** `Com.Scheherazade.Haptics`, namespace `Com.Scheherazade.Common.Haptics`.

**Public API.**
- `Haptics` (static-style facade):
  - Initialization: `Initialize()`, `InitializeAsync`, `InitializeTaskAsync`, `InitializeCoroutine`.
  - State: `Enabled` (setting it to false stops all haptics), `IntensityScale`, `IsReady`.
  - Playback: `PlayRhythm(string rhythmId, float intensityScale = 1f)`, `PlayRhythm(HapticRhythm, float = 1f)`, `Stop(handle)`, `Pause(handle)`, `Resume(handle)`, `StopAll()`.
  - One-shot cues: `Cue(HapticWaveformType, intensity, durationSeconds)`, `Supports(HapticWaveformType)`.
- `HapticWaveformType`: `LightImpact`, `MediumImpact`, `HeavyImpact`, `NotificationSuccess`, `NotificationWarning`, `NotificationError`, `SelectionTick`, `VibrationBurst`, `Custom`, `VibrationPulse`.
- `HapticManager : SingletonBehavior`: `TryCreateIfConfigured()`, `IsAvailable`, events `RhythmStarted`, `RhythmStopped`, `Error`.
- `HapticConfiguration`, loaded from `Resources/Integration/Managers/HapticConfiguration`: `AndroidProviderAsset`, `IosProviderAsset`, `Rhythms`, `Provider`, `Find(rhythmId)`.
- Rhythm data: `HapticRhythm`, `HapticKeyframe`, `HapticRhythmTemplate(s)`, `HapticHandle`, `HapticTimelineRunner`.
- Providers: `IHapticProvider`, `AndroidHapticProvider`, `IosHapticProvider`, `NullHapticProvider`.

**Setup.**
- Use **Project Settings > Framework > Haptics**. It creates the configuration, the providers (under `Assets/Resources/Integration/Haptics/Providers`), the rhythms, and an androidlib with the `VIBRATE` permission.
- Provider asset menus: `Scheherazade/Haptics/{Android, iOS, Null} Haptic Provider`.
- **Startup is explicit.** `Haptics.Initialize()` spawns the hidden `[Scheherazade Haptic Manager]` only if the configuration exists; otherwise it returns false.
- Native code: Android `HapticEngine.java` (through `AndroidJavaClass`), iOS `HapticBridge.mm` (through `DllImport("__Internal")`).

**Usage.**

```csharp
using Com.Scheherazade.Common.Haptics;
if (Haptics.Initialize() && HapticManager.Instance?.IsAvailable == true) {
    HapticHandle h = Haptics.PlayRhythm("medium_tap");
    Haptics.Cue(HapticWaveformType.SelectionTick, 0.8f, 0.05f);
}
Haptics.Enabled = false;
```

**Editor tooling.** The settings page, keyframe and timeline property drawers, and an `[InitializeOnLoad]` configuration sanity checker. **Dependencies.** Common. Disable define: `SCHEHERAZADE_DISABLE_HAPTICS`; this also disables the UserInterface panels. **Tests.** None.

### 5.12 Sound

**Purpose.** SFX and BGM playback with buses, volume, mute and handles, through pluggable player providers.

**Assembly & namespace.** `Com.Scheherazade.Sound`, namespace `Com.Scheherazade.Common.Sound`. **The facade class is named `Sounds`.**

**Public API.**
- `Sounds`:
  - Initialization: `Initialize`, `InitializeAsync`, `InitializeTaskAsync`, `InitializeCoroutine`.
  - Playback: `PlaySfx(id, volumeScale)`, `PlaySfx(SoundDefinition, …)`, `PlayBgm(id | SoundDefinition)`, `Stop`, `Pause`, `Resume`, `StopAll`, `StopBgm`.
  - Volume: `SetSfxVolume`, `SetBgmVolume`, `Mute(bool)`, `ToggleMute()`.
- `SoundManager : SingletonBehavior`: `TryCreateIfConfigured()`, `SfxVolume`, `BgmVolume`, `Muted`, events `SoundPlayed`, `SoundStopped`, `BgmChanged`, `VolumeChanged`.
- Data: `SoundConfiguration` (with `SfxProviderAsset` and `BgmProviderAsset`), `SoundDefinition` (keyed by `Id`), `SoundDefinitionRef` (an inspector field with `Play`, `Stop`, `Pause`, `Resume`), `SoundHandle`, `SoundBusType`.
- Providers: `ISoundPlayerProvider`, `SimpleSoundPlayerProvider`, `PooledSoundPlayerProvider`, `AudioSourcePlayerPool`, `PooledAudioPlayer`.

**Setup.**
- The configuration lives at `Resources/Integration/Managers/SoundConfiguration` and is created in **Project Settings > Framework > Sounds**. `SoundDefinition`s are stored as sub-assets of the configuration.
- Provider menus: `Scheherazade/Sound/{Simple, Pooled} Sound Player Provider`.
- Call `Sounds.Initialize()` explicitly. Other calls try to initialize lazily and log a failure.

**Usage.**

```csharp
using Com.Scheherazade.Common.Sound;
Sounds.Initialize();
SoundHandle sfx = Sounds.PlaySfx("pop", 0.8f);
Sounds.PlayBgm("menu_theme");
Sounds.SetBgmVolume(0.5f);
Sounds.ToggleMute();
```

**Editor tooling.** The settings page and a `SoundDefinitionRef` drawer. **Dependencies.** Common. Disable define: `SCHEHERAZADE_DISABLE_SOUND`. **Tests.** None.

### 5.13 UserIdentity

**Purpose.** A canonical local user profile with linked platform identities: an anonymous layer that is always present, plus Google Play Games and Apple Game Center.

**Assembly & namespace.** `Com.Scheherazade.UserIdentity`, namespace `Com.Scheherazade.Common.UserIdentity`. It references Common, `Google.Play.Games`, `Apple.Core` and `Apple.GameKit`; any of those may be absent.

**Public API.**
- `Identity` (static facade):
  - Properties: `Status`, `IsInitialized`, `IsSignedIn`, `CanonicalId`, `DisplayName`, `CurrentUser`.
  - Methods: `InitializeAsync(ct)`, `SignInAsync(forceUi, ct)`, `SignInAsync(Type providerType, forceUi, ct)`, `SignOutAsync(Type, ct)`, `IsLinkedTo`, `FindLink`, `GetLinkedIdentities`, `GetProviders`.
  - Coroutine and fire-and-forget variants: `InitializeCoroutine`, `SignInCoroutine`, `SignOutCoroutine`, `SignIn`, `SignOut`.
- `UserIdentityManager`: events `IdentityChanged`, `StatusChanged`.
- Other types: `UserIdentityConfiguration` (`AndroidProviders`, `IosProviders`, `DeviceDisplayName = "Player"`, `AutoLinkAuthenticatedOnInit = true`), `UserProfile`, `IdentityLink`, `IIdentityProvider`, `SignInResult` (`Success`, `ProviderType`, `Message`), `UserIdentityException`.

**Setup.**
- The configuration lives at `Resources/Integration/Managers/UserIdentityConfiguration`.
- Provider menus: `Scheherazade/User Identity/{Anonymous Provider, Google Service Provider, Apple Game Center Provider}`.
- The manager is created automatically `AfterSceneLoad` if the configuration exists. You must still call `Identity.InitializeAsync()`.
- Platform providers compile as stubs unless their define is set: `UNITY_ANDROID && GOOGLE_PLAY_GAMES`, or `UNITY_IOS && APPLE_GAMEKIT`.

**Usage.**

```csharp
using Com.Scheherazade.Common.UserIdentity;
if (await Identity.InitializeAsync()) {
    var results = await Identity.SignInAsync(forceUi: false);
    string id = Identity.CanonicalId;
}
```

**Editor tooling.** The settings page `Project/Framework/User Identity`. Disable define: `SCHEHERAZADE_DISABLE_USER_IDENTITY`. **Tests.** None.

### 5.14 Leaderboard

**Purpose.** Score reporting and leaderboard fetching through a provider (Google Play Games, Game Center, local or null), with support for timeframes and reset cadence.

**Assembly & namespace.** `Com.Scheherazade.Leaderboard`, namespace `Com.Scheherazade.Common.Leaderboard`.

**Public API.**
- `Leaderboard` (facade):
  - Async: `ReportScoreAsync(id, score, metadata, mode = Best, ct)`, `FetchLeaderboardAsync(id, index, size, ct, timeframe)`, `FetchLeaderboardAroundPlayerAsync`, `FetchPlayerEntryAsync`.
  - Callback variants: `ReportScore`, `FetchLeaderboard`, `FetchLeaderboardAroundPlayer`, `FetchPlayerEntry`.
  - Capabilities: `Supports(LeaderboardProviderFeatures)`, `SupportsTimeframe`.
  - Until the director is `Ready`, calls throw `LeaderboardNotInitializedException`.
- `LeaderboardDirector`: `Initialize(timeOut)`, `InitializeAsync(timeOut)` → `Task<bool>`, `InitializeCoroutine`, `Shutdown()`, `Status`, `ActiveProviderFeatures`, events `ScoreReported`, `LeaderboardFetched`, `PlayerEntryFetched`, `ErrorOccurred`.
- Data: `LeaderboardConfiguration` (`AndroidProvider`, `IosProvider`, `Leaderboards`), `LeaderboardDefinition` (`Id`, `DisplayName`, `Type`, `SortOrder`, `ResetCadence`), `LeaderboardResult`, `LeaderboardEntry`, `LeaderboardScoreSubmissionMode`, `LeaderboardSortingOrder`, `LeaderboardTimeframe`, `LeaderboardType`, `LeaderboardCadence`.
- Providers: `GoogleServiceLeaderboardProvider`, `GameCenterLeaderboardProvider`, `LocalLeaderboardProvider`, `NullLeaderboardProvider`.

**Setup.**
- The configuration lives at `Resources/Integration/Managers/LeaderboardConfiguration`. Providers are created by the settings page; they have no asset menu.
- The director is created automatically `AfterSceneLoad` when a provider exists, but it stays `Uninitialized` until you call `Initialize`.

**Usage.**

```csharp
using Com.Scheherazade.Common.Leaderboard;
await LeaderboardDirector.Instance.InitializeAsync();
await Leaderboard.ReportScoreAsync("high_score", 1200);
LeaderboardResult page = await Leaderboard.FetchLeaderboardAsync("high_score", 0, 10);
```

**Editor tooling.** The settings page `Project/Framework/Leaderboards`, plus provider inspectors. Disable define: `SCHEHERAZADE_DISABLE_LEADERBOARD`. **Tests.** None.

### 5.15 ScreenSplash

**Purpose.** A radial splash overlay fixed to the screen, for gameplay events. It draws on its own Canvas so camera motion and the HUD stay stable.

**Assembly & namespace.** `Com.Scheherazade.ScreenSplash`, namespace `Com.Scheherazade.Common.ScreenSplash`.

**Public API.**
- `ScreenSplashManager` (component menu `Scheherazade/Screen Splash Manager`; not a singleton):
  - `PlayRythm(ScreenSplashRythm)`, `PlayRythm(rythm, duration)`, `PlayRythm(rythm, duration, loopIntensity)`, `PlayLoopingRythm(rythm)`.
  - `Stop(handle)`, `StopAll()`, `ActiveSplashCount`.
- `ScreenSplashHandle` (`IsValid`).
- `ScreenSplashRythm` (asset menu `Scheherazade/Screen Splash/Rythm`): `SplashType` (Radial), `Duration`, `SplashColor`, `BorderWidth`, `EdgeSoftness`, `SplashReach`, `NoiseScale`, `NoiseSpeed`, `EvaluateIntensity(float)`.

**Setup.**
- The shader is `Frameworks/ScreenSplash/Runtime/ScreenSplashOverlay.shader` (`Com.Scheherazade/UI/Screen Splash`); assign it to the `splashShader` field.
- The overlay Canvas uses `sortingOrder` −100 by default.
- The manager updates on unscaled time and calls `StopAll` when disabled.

**Usage.**

```csharp
ScreenSplashHandle h = splash.PlayRythm(hitRythm);
splash.Stop(h);
```

Disable define: `SCHEHERAZADE_DISABLE_SCREEN_SPLASH`. There is no editor assembly and no tests.

### 5.16 DebugCaller

**Purpose.** A hidden gesture that turns on a persistent debug flag and raises an event. The gesture is either holding a screen corner for 5 s or tapping 7 times within 5 s. The framework also provides an integration status panel and a version-label unlock.

**Assembly & namespace.** `Com.Scheherazade.DebugCaller` (references Common, TMP, uGUI), namespace `Com.Scheherazade.Common.DebugCaller`.

**Public API.**
- `DebugCaller` (sealed component, menu `Scheherazade/Debug/Debug Caller`):
  - `static event Action DebuggerRequested`, `static void EnableAndShowDebugger()`.
  - Tunables: `cornerHoldDuration`, `tapWindowDuration`, `requiredTapCount`, corner sizes, border colour.
- `DebugCallerOptions`: `DebugEnabled`, `ShowIntegrationStatus()`, `ShowCompactIntegrationStatus()`, `RefreshIntegrationStatus()`, `HideIntegrationStatus()`, `ClearDebugEnabledState()`.
- `DebugCallerState` (in Common): `IsEnabled`, `Enable()`, `Clear()`, `FormatVersion`, `StateChanged`.
  - PlayerPrefs key: `"Com.Scheherazade.DebugCaller.Enabled"`.
  - Version suffix: `" [debug enabled]"`.
- `VersionDebugUnlock` (menu `Scheherazade/Debug/Version Debug Unlock`), `VersionDebugUnlockGesture`.

**Setup.** It bootstraps itself `AfterSceneLoad` as the hidden `[Scheherazade Debug Caller]`; creative defines skip it. Nothing consumes `DebuggerRequested` by default, so subscribe your own debug UI.

**Usage.**

```csharp
using Com.Scheherazade.Common.DebugCaller;
DebugCaller.DebuggerRequested += OpenMyDebugMenu;
if (DebugCallerState.IsEnabled) { /* debug-only UI */ }
```

Disable define: `SCHEHERAZADE_DISABLE_DEBUG_CALLER`. **Tests.** `Com.Scheherazade.DebugCaller.EditorTests` covers the gesture, state, touch geometry and version unlock.

### 5.17 DirectCommand

**Purpose.** A file-polled command channel for devices and the Editor. It watches `Application.persistentDataPath/__dcf__` and runs registered commands.

**Assembly & namespace.** `Com.Scheherazade.DirectCommand`. **The namespace is `Com.Scheherazade.Common`.**

**Public API.**
- `DirectCmdForwarding` (singleton, `DontDestroyOnLoad`):
  - `static DirectCmdCommandBuilder RegisterCommand(string name)`.
  - Events `FileFound`, `FileProcessed`.
  - Polls every frame, or at `pollInterval` (0.5 s).
- `DirectCmdCommandBuilder`:
  - `WithParameter<T>(string longName, string shortName = null, bool required = false, T defaultValue = default)`
  - `WithSubcommand(string name, Action<DirectCmdCommandBuilder> configure)`
  - `DisablePositional()`
  - `OnExecute(Action<DirectCmdContext>)`, or `OnExecute(Action<DirectCmdContext[]>)`
- `DirectCmdContext`: `CommandName`, `SubcommandPath`, `PositionalCount`, `GetPositional`, `GetParam<T>`, `TryGetParam<T>`.
- `DirectCmdSettings`: `Exists`, `PollEveryFrame`, `PollInterval`, `EnableAdsCommands`, `EnableIapCommands`, `EnableTrackingCommands`, `EnableTrackingFilterCommands`.
- Built-in commands (registered `BeforeSceneLoad`):
  - `ads show banner|interstitial|reward|appopen`
  - `iap buy`
  - `tracking enabled on|off` and `tracking filtered on|off`
  - `admin execute`

**Setup.**
- It bootstraps itself `BeforeSceneLoad`; `CREATIVE_CORE_GAME` and `PLA_CREATIVE_BUILD` skip it.
- The settings asset `Assets/Resources/DirectCmdSettings.asset` is optional. Without it, defaults apply.

**Usage.**

```csharp
using Com.Scheherazade.Common;
DirectCmdForwarding.RegisterCommand("level")
    .WithSubcommand("load", sub => sub
        .WithParameter<int>("id", "i", required: true)
        .OnExecute(ctx => LoadLevel(ctx.GetParam<int>("id"))));
```

**Editor tooling.** `Dev Menu/Tools/Direct Command` opens `Project/Framework/Direct Command`. Disable define: `SCHEHERAZADE_DISABLE_DIRECT_COMMAND`. **Tests.** None.

---

## 6. Runtime module specifications (`Com.Scheherazade.Common`)

Every module below compiles into `Com.Scheherazade.Common`, which is always on. Component menus are under `Scheherazade/…`.

### 6.1 AC: privacy screen
- **Namespace:** `Com.Scheherazade.FallAway.AC`.
- **Type:** `PrivacyScreen`, a sealed singleton component (menu `Scheherazade/Anti Cheat/Privacy Screen`).
- **Behavior:** covers the app view when it goes to the background.
  - iOS uses `PrivacyScreenBridge.mm`.
  - Android uses `com.scheherazade.android.PrivacyCoverManager`; `DISABLE_ANTICHEAT` skips it.
- **Usage:** add the component to a persistent GameObject. It has no public API.

### 6.2 Alert: native dialog
- **Namespace:** `Com.Scheherazade.Common.Alert`.
- **Type:** `NativeDialogue`, with:
  - `static ShowSimpleAlert(title, message)`
  - `static ShowAlert(title, message, positiveButton, negativeButton, Action onPositive = null, Action onNegative = null)`
- **Platforms:** active on Android devices only (`UNITY_ANDROID && !UNITY_EDITOR`).

```csharp
NativeDialogue.ShowAlert("Quit?", "Exit game?", "Yes", "No", onPositive: () => Application.Quit());
```

### 6.3 AsyncResourceLoader
- **Namespace:** `Com.Scheherazade.Common.AsyncResourceLoader`. PuzzleLevels is built on it.
- **Core type:** `AsyncResourceManagerBase<TSelf, TResource> : SingletonScriptableObject<TSelf>`.
  - `Status`, `Initialize(float timeout)`, `InitializeCoroutine`.
  - `LoadResouceAsync(IAsyncResourceId id)` → `ResourceLoadingHandler<TResource>`.
  - `SetRuntimeProviders`, `ClearRuntimeProviders`, `GetProviderSnapshot`, `Reset`.
  - The serialized provider chain is `initialProviders`.
- **Handle:** `ResourceLoadingHandler<T>`: `Resouce`, `LoadingStatus`, `ResourceStatus`, `Progress`, `Exception`, `IsCompleted`, `Cancel(ct)`.
- **Contracts:** `IAsyncResourceProvider(<T>)`, `IAsyncResourceId`, `IResourceManager`, `IResourceIdResolver<T>`, `ICatalogAwareAsyncResourceProvider`, `IInvalidatableCatalog`.
- **Configuration:** `AsyncResourceLoadingConfiguration` (`Resources/AsyncResourceLoaderConfiguration`; registered managers), `AsyncResourceProviderGraph`, `CatalogConfig`, `CatalogEntry`, `CatalogData` (uses Newtonsoft).
- **Attributes:** `[AsyncResourceManagerHost(settingsPath)]`, `[ResourceProvider(displayName, description)]` (with `RequiredDefines`).
- **Providers:**

| Provider | Notes |
|---|---|
| `AddressableAsyncResourceProvider<T>` | `UNITY_ADDRESSABLES` |
| `CachedAsyncResourceProvider<T>` | LRU cache |
| `DownloadableResourceProvider<T>` | Abstract; `CacheBasePathType`, `CustomDownloadHeader` |
| `ReferenceTableAsyncResourceProvider<T>` | Abstract; `IAsyncResourceReferenceTable<T>` |
| `ResourceFolderAsyncResourceProvider<T>` | |
| `StreamingAssetProvider<T>` | Abstract |

```csharp
// class TextureManager : AsyncResourceManagerBase<TextureManager, Texture2D> { }
TextureManager.Instance.Initialize(30f);
ResourceLoadingHandler<Texture2D> h = TextureManager.Instance.LoadResouceAsync(id);   // id : IAsyncResourceId
// await/poll h.IsCompleted, then use h.Resouce
```

The settings page **Project Settings > Tools > Async Resource Loader** includes a wizard that generates a manager.

### 6.4 AutoBind
`AutoBindAttribute` and `AutoBindFromFlag` (`GameObject`, `Children`, `Parents`). **This module is a non-functional stub**: the class does not derive from `Attribute`, and its drawer is empty. Do not use it.

### 6.5 Chrono: time
- **Namespace:** `Com.Scheherazade.Common.Chrono`.
- **Director:** `ChronoDirector`, a singleton component configured by `ChronoConfiguration` (`Resources/ChronoConfiguration`, asset menu `Scheherazade/Chrono/Chrono Configuration`).
  - `UtcNow`, `StartTimer(Action, float interval, limit)`, `StartTimeout(Action, float delay)`.
  - Creative builds skip it.
- **Interfaces:** `ITimeProvider` (`Epoch`, `Now`, `UtcNow`, `Today`, `UnixTimeMilliseconds`, `UnixTimeSeconds`), `ITimerHandle` (`Counter`, `IsActive`, `Cancel()`), `ISettableTimeProvider`, `ITickableTimeProvider`, `IChronoPersister`.
- **Time providers:** `SystemTimeProvider`, `MockTimeProvider`, `NtpTimeProvider` (requires `CHRONO_NTP`).
- **Persisters:** `JsonChronoPersister`, `PlayerPrefsChronoPersister`, `NullChronoPersister`.
- **Value type:** `SerializableDateTime`.

```csharp
DateTime now = ChronoDirector.UtcNow;
ITimerHandle t = ChronoDirector.StartTimer(() => Debug.Log("tick"), 1f, limit: 5);
ChronoDirector.StartTimeout(() => Debug.Log("done"), 3f);
t.Cancel();
```

### 6.6 Cmd: commands, shortcuts, CLI options
- **Namespace:** `Com.Scheherazade.Common`.
- **Command queue:** `CommandInfoAttribute`, `CommandStatus`, `IManagedCommand`, `IContextualCommand<TContext>`, `ICommandQueue`, `ICommandManager`, `SimpleCommandQueue` (abstract), `Commander`.
- **`KeyChoord`** (singleton component): Emacs-style key sequences.
  - `RegisterShortcut(string id, string pattern, Action action)` and `UnregisterShortcut(id)`.
  - A pattern is a whitespace-separated sequence of steps. A step is either a single key, or `<mods-key>` with the modifiers `C`/`ctrl`/`control`, `A`/`alt`/`option` and `S`/`shift`.
  - Named keys: `space`, `tab`, `enter`, `esc`, `backspace`, `delete`, arrow keys, `home`, `end`, `pageup`, `pagedown`.
  - Settings: `maxSequenceLength` (8), `sequenceStepDelay` (1 s).
- **`CliStartupOptions`:** `TryGetValue(key, out value)`. Its file guard `#if !NO_CLI_STARTUP_OPTIONSA` is effectively always on.

```csharp
KeyChoord.RegisterShortcut("debug", "<C-d> b g", () => Debug.Log("debug"));
if (CliStartupOptions.Instance.TryGetValue("level", out var v)) { }
```

### 6.7 Compatibility
Shims for the playable-ad build: `CreativeArray`, `CreativeMath`, `CreativeSingleThreadInterlocked`, `CreativeTasks`, `CreativeRectInt`. **They compile only with `PLA_CREATIVE_BUILD`** (some also need `UNITY_LUNA`).

### 6.8 DataSync: saves and the KV store
- **Namespace:** `Com.Scheherazade.Common.DataSync`.
- **Facade:** `static DataSync`:
  - `WaitUntilReadyAsync`
  - `SaveAsync<T>(key, data, ct)`, `LoadAsync<T>`, `DeleteAsync`, `ExistsAsync`
  - `OpenReadStreamAsync`, `WriteStreamAsync`
  - Fire-and-forget `Save<T>` and `Load<T>`
- **Director and configuration:** `DataSyncDirector` (component), `DataSyncConfiguration` (`Resources/Integration/Managers/DataSyncConfiguration`).
- **Conflict plans:** `ConflictResolutionPlan`, `PriorityOrderPlan`, `LastWriteCompletePlan`, `PreferredAdapterPlan`.
- **Versioning:** `VersionTag`, `VersionMigrator<TOld, TNew>`, `VersionRegistry`, `[CurrentDataVersion]`, `[MigratorVersion]`.
- **Adapters** (ScriptableObjects):

| Adapter | Gate |
|---|---|
| `LocalSaveAdapter` | none |
| `UnityCloudSaveAdaptor` | `UNITY_CLOUDSAVE` |
| `GoogleServiceSaveAdapter` | `UNITY_ANDROID && GOOGLE_PLAY_GAMES && GOOGLE_SERVICES_SAVE` |

- **Translators:** `UnityJsonTranslator`; `NewtonsoftJsonTranslator` and `NewtonsoftBsonTranslator` (`NEWTONSOFT_JSON`).
- **KV store:** `KvStore` (static):
  - Budgets: `SetDefaultBudgetAsync(string name, ct)`, `SetDefaultBudget(KvBudget)`, `TryGetBudget`.
  - Values: `Get<T>(key, default)`, `Set<T>`, `Delete`, `Remove`.
  - `KvBudget` itself offers `SetAsync`, `GetAsync`, `HasKeyAsync`, `DeleteAsync`, `ForceSyncAsync`, `Get`, `Set`, `HasKey`, `Keys`.
  - **The plain `Get`/`Set` calls throw until a default budget is set.**
- **Other types:** `SerializableDictionary<K,V>`, and `DataSyncException` with its subclasses.
- **Editor:** the settings page **Project Settings > Tools > Data Sync**, and the build validator `Tools/Scheherazade/DataSync/Validate Configuration For Player Build`.

```csharp
await DataSync.WaitUntilReadyAsync();
await DataSync.SaveAsync("profile", profile);
Profile p = await DataSync.LoadAsync<Profile>("profile");
await KvStore.SetDefaultBudgetAsync("settings");
KvStore.Set("sfx", true);
bool sfx = KvStore.Get("sfx", false);
```

### 6.9 EventProxy
- **Type:** `EventProxy`, a component (menu `Scheherazade/Event Proxy`) that wires publisher events to subscriber methods by reflection.
- **Attributes:** `[EventPublisher(Type, methodName)]` or `[EventPublisher(eventName)]`, and `[EventSubscriber(eventName)]`.
- **Methods:** `AddPublisher<T>`, `RemovePublisher<T>`, `AddSubscriber<T>`, `RemoveSubscriber<T>`, `ClearAllPublishers`, `ClearAllSubscribers`, `CollectEventProxyData`, `AttachAllEvents`, `DetatchAllEvents`.

```csharp
proxy.AddPublisher(publisher); proxy.AddSubscriber(subscriber);
proxy.CollectEventProxyData(); proxy.AttachAllEvents();
```

### 6.10 Extensions
Namespace `Com.Scheherazade.Common.Extensions`. Extension classes:

| Class | Methods |
|---|---|
| `CollectionExtensions` | `Access` (2D/3D), `IterateThrough`, `EnumerateWithIndex`, `ZipWith` |
| `ColorExtensions` | `WithRed`, `WithGreen`, `WithBlue` |
| `DictionaryExtenstions` | `AddOrUpdate`, `AddIfKeyNotPresent`, `TryAddKey` |
| `EnumExtensions` | — |
| `GameObjectUtils` | `FindChild`, `FindComponentInChildren<T>`, `SetActiveGameObjectRecursive`, `SetLayerRecursively` |
| `ScalarValueExtensions` | — |
| `StringExtensions` | `ToPascalCase`, `ToCamelCase` |
| `VectorExtensions`, `VectorSwizzleExtensions` | `WithX`, `WithY`, swizzles, tuple `Deconstruct` |
| `QuaternionExtensions` | — |

### 6.11 Graph, ImplicitDeps, Lazy, MappedList, MagicBooleanArray
- **Graph:** `Graph<T>` (`Nodes`, `AddNode(GraphNode<T>)`, `RemoveNode`) and `GraphNode<T>`.
- **ImplicitDeps:** `[ImplicitlyCalledBy(string methodName)]`, a documentation marker for methods invoked by reflection.
- **Lazy:** `LazyValue<T>(Func<T> factory)`, with `.Value` and the event `OnValueInitialized`. The value is cached; a null result is evaluated again on the next access.
- **MappedList:** `MappedList<K,T>(IEnumerable<T> list, Func<T,K> keySelector) : IDictionary<K,T>`.
- **MagicBooleanArray** (namespace `…Common.MBA`): bit packing into a `long`.
  - `MagicBooleanArray(int length)`: `Data`, `Clear`, `SetAll`, `FromString`, `FromRawData(long)`.
  - `TinyGridData(width, height)`: `RawData`, `FromRawData(long, w, h)`.

```csharp
var tex = new LazyValue<Texture2D>(() => Resources.Load<Texture2D>("x"));
var byId = new MappedList<string, Item>(items, i => i.Id);
```

### 6.12 Inspector and Odin
- **`[ShowInInspector]`** (namespace `…Common.Inspector`): an Odin-free property attribute with `ReadOnly` and `LiveReload`. `Editor/Inspector/ShowInInspectorDrawer` draws it.
- The editor also adds `[ValueDropDown]` and a `PathController` inspector.
- **Odin** (`Runtime/Odin/FakeAttributes.cs`):
  - When `ODIN_INSPECTOR` is not defined, about 29 no-op attributes compile, including `Button`, `BoxGroup`, `FoldoutGroup`, `LabelText`, `ReadOnly`, `ShowIf`, `HideIf` and `Required`.
  - Their namespace is `Com.Scheherazade.Common.OdinInspector`, or `Sirenix.OdinInspector` with `FAKE_ODIN_NAMESPACE`.
  - Odin-attributed code therefore compiles without Sirenix.

### 6.13 LegacyInput
- **Namespace:** `Com.Scheherazade.Common.LegacyInput`.
- **Component:** `LegacyInputController` (menu `Scheherazade/Legacy Input Controller`): `Enable`, `Disable`, `SwitchMapping(name)`, `EnableMapping`, `DisbaleMapping`, `DiableAllMappings`, `EnableAction(mapping, name)`, `DisableAction`.
- **Data:** `InputActionMapping` (ScriptableObject), `InputActionDescription`, `InputActionEntry`, `InputActionInfo`.
- **Handlers:** `[InputActionHandler(mapping, name, ActionState)]` with `ActionState { None, Started, Performed, Canceled }`, and the marker interface `IInputActionListener`.

```csharp
class Player : MonoBehaviour, IInputActionListener {
    [InputActionHandler("Gameplay", "Jump", ActionState.Performed)] void OnJump() { }
}
```

### 6.14 LoadingManager
- **Namespace:** `Com.Scheherazade.Common.LoadingManager`.
- **Component:** `LoadingManager` (singleton, menu `Scheherazade/Loading Manager`).
  - Events `LoadingTextUpdate`, `LoadingStarted`, `LoadingProgressUpdate`, `LoadingFinished`.
  - `IsLoading`, `Progress`, `Configuration`, `ActiveGroups`.
  - `CreateLoading(contextId)`, `StartLoading`, `UpdateTaskProgress(taskId, p)`, `CompleteTask(taskId)`, `StopLoading`, `ManualUpdate`.
- **Builders:**
  - `LoadingBuilder`: `WithGroup`, `WithStartListener`, `WithProgressListener`, `WithCompleteListener`, `Start(minimumLoadingTime, onFinished)`.
  - `LoadingTaskGroupBuilder`: `WithMode`, `WithTask`, `WithCoroutineTask(id, IEnumerator)`, `WithAsyncTask(id, Task)`, `WithDelegateTask`.
- **Tasks:** `AsyncLoadingTask`, `CoroutineLoadingTask`, `DelegateLoadingTask`, plus `ILoadingTask`, `IProgressReportableTask`, `LoadingExecutionMode`.
- **Configuration:** `Resources/Integration/Managers/LoadingConfiguration`, from **Project Settings > Tools > Loading Manager**.

```csharp
LoadingManager.CreateLoading("boot")
    .WithGroup("core", g => g.WithCoroutineTask("cfg", LoadConfig()).WithAsyncTask("save", DataSync.WaitUntilReadyAsync()))
    .WithCompleteListener(() => Debug.Log("ready"))
    .Start(minimumLoadingTime: 1f);
```

### 6.15 Logging
- **Namespace:** `Com.Scheherazade.Common.Logging`.
- **Types:**
  - `QuickLog` (singleton). Typed methods: `Log<T>`, `Debug<T>`, `Info<T>`, `Warning<T>`, `Error<T>`, `Critical<T>`, each taking a message and optional `params object[]`. Untyped methods: `SLog`, `SDebug`, `SInfo`, `SWarning`, `SError`, `SCritical`.
  - `LogLevel`.
  - `LoggingConfiguration` (`Resources/LoggingConfiguration`, from **Project Settings > Tools > Quick Log**).
- **Stripping:** `NO_LOGGING` removes the method bodies.

```csharp
QuickLog.Info<MyClass>("Loaded {0} items", count);
QuickLog.SWarning("careful");
```

### 6.16 NoiseBaker
- **Namespace:** `Com.Scheherazade.Common.NoiseBaker`.
- **Entry points:** `static NoiseBaker`: `Bake(NoiseBakerSettings)` → `Texture2D`, `BakeAsync`, `Sample(settings, u, v)`, `SampleColor`, `BuildSources`, `BuildModule`.
- **Settings:** `NoiseBakerSettings` (`FractalSettings`, `VoronoiSettings`, `ChannelSettings`), `NoiseBakerPreset` (asset).
- **Noise sources:** `PerlinNoise`, `SimplexNoise`, `ValueNoise`, `VoronoiNoise`, `FractalNoise`.
- **Coordinate mappers:** UV, mirror, factory.
- **Editor:** `Dev Menu/Tools/Noise Generator`.

### 6.17 PathController
- **Namespace:** `Com.Scheherazade.Common.PathController`.
- **`PathController`** (component): `waypoints`, `controlObject`, `duration`, `GetPathPositions(resolution)`, `GetPathPositionsNonAllocate`, `AddWaypoint`, `RefreshWaypoints`, `RemoveWaypoint`, `FlattenWaypointsOnPlane(FlattenAxis)`, events `OnWaypointAdded` and `OnWaypointRemoved`.
- **Waypoints:** `PathControllerWaypoint`, `PathControllerWaypointHandle`, `PathWaypoint`.
- **`PathFollower`:** `UpdateFollowerManually`, `GoToFollowingPositionImmediately`, `Detach`.
- **Other components:** `PathFollowingGroup`, and `PathMeshRenderer` (`PathMeshType`, `PlaneType`, `SurroundType`).

```csharp
Vector3[] points = pathController.GetPathPositions(40);
```

### 6.18 Singleton
- **Namespace:** `Com.Scheherazade.Common.Singleton`.
- **`SingletonBehavior<T>`:** `Instance`, with virtual `Awake`, `OnEnable` and `OnDestroy`.
- **`SingletonScriptableObject<T>`:** `Instance`, `CachedInstance`, `CreateOrMoveToDesignatedPath()`. It loads from:
  1. `[SingletonScriptableConfig(ScriptableLoadSource.Resources | StreamingAssets | AssetPath, path)]`
  2. `Resources/<TypeName>`
  3. An AssetDatabase search (Editor only)
- **Lifetime:** `[DontDestroyOnLoad]` and `KeepAliveComponent` (menu `Scheherazade/Common/Dont Destroy On Load`).
- **Global references:** `[AutoRegisterGlobal(holderType, name)]`, `[GlobalReferenceHolder]`, `GlobalReferenceHelper.GetReference<T>()`.

```csharp
[SingletonScriptableConfig(ScriptableLoadSource.Resources, "Game/Settings")]
class GameSettings : SingletonScriptableObject<GameSettings> { }
var settings = GameSettings.Instance;
```

### 6.19 Threading
- **Namespace:** `Com.Scheherazade.Common.Threading`.
- **`Dispatcher`** (singleton, menu `Scheherazade/Common/Threading/Dispatcher`):
  - `IsAvailable`, `IsMainThread`.
  - `Dispatch(Action)`, `Dispatch<T>(Func<T>)`, `DispatchAwaitable`, `TryDispatch`.
  - `DispatchOnMainThread`, `TryDispatchOnMainThread`, `DispatchDelayedOnMainThread(Action, float)`.
  - `DispatchActionAsync`, `DispatchCoroutine`, `CreateContext()`.
- **Handles:** `DispatchHandle(<T>)` (`Status`, `IsFaulted`, `IsQueued`, `IsRunning`, `IsSucceeded`, `Task`, `Awaitable`, `ReportProgress`), `DispatchStatus`, `DispatcherContext(<T>)`.
- **`RetryableActionInvoker`:**
  - `Schedule(Action<RetryHandle>, RetryStrategyConfig)`.
  - `RetryStrategyConfig` fields: `strategy`, `baseInterval`, `maxInterval`, `jitterFactor`, `timeout`.
  - `RetryHandle`: `Execute`, `Complete(generation)`, `Fail(generation)`, `Cancel`.
- **Creative builds only:** `CreativeBrowserThread`, `CreativeCompletionSource`, `CreativeFrameTiming`.

```csharp
Dispatcher.DispatchOnMainThread(() => label.text = "ok");
Dispatcher.DispatchDelayedOnMainThread(() => Debug.Log("later"), 2f);
```

### 6.20 VariantController
- **Namespace:** `Com.Scheherazade.MVOC`.
- **Types:**
  - `IObjectVariant<TIndex, TVariant>` (`Controller`, `Index`, `IsDefault`).
  - `VariantController<TIndex, TVariant> : MonoBehaviour` (abstract): `Variants`, `CurrentVariant`, `ForceUpdateVariant()`, `UpdateVariant()`, and the abstract `EnableCurrentVariant` / `DisableCurrentVariant`.

### 6.21 VersionInfo
- **Namespace:** `Com.Scheherazade.Common.VIC`.
- **Components and configuration:** `VersionInfoManager`, `VersionInfoConfiguration`, `VersionInfoCanvas` (menu `Scheherazade/Version Info/Version Info Canvas`).
- **Interfaces:** `IVersionInfoProvider` (`string GetVersionInfo()`), `IVersionInfoConsumer` (`IsActive`, `Consume(string)`), `IVersionNamePlaceholderProvider`.
- **Providers:** `ApplicationVersionProvider`, `ResourceTextAssetProvider`, `KeyValuePlaceholderProvider`.
- **Consumers:** `DefaultCanvasConsumer`, `PrefabVersionInfoConsumer`.
- **Editor:** **Project Settings > Tools > Version Info**, and the `VersionInfoBuildProcessor` that runs before and after builds.

```csharp
class MyProvider : ScriptableObject, IVersionInfoProvider { public string GetVersionInfo() => Application.version; }
```

### 6.22 Root files and empty folders
- **Root files:**
  - `DebugCallerState.cs`: the persistent debug flag (§5.16).
  - `ScheherazadeTypeNameMigration.cs`: type-name migration for serialized data.
- **Empty folders:** `AnchorVisualizer/`, `LocalSave/` (see `DataSync/Adapters/LocalSaveAdapter`) and `Leaderboard/` (see Frameworks/Leaderboard).

---

## 7. Editor tool specifications (`Com.Scheherazade.Editor`)

| Folder | Purpose | Entry point |
|---|---|---|
| *(root)* | KV store debugging, housekeeping | `Tools/Scheherazade/KV Store Editor`; `Dev Menu/Tools/Clean Gradle Cache`; `Dev Menu/Data/Open Saved Folder`; `Dev Menu/Data/Clear Saved Folder` |
| AsyncResourceLoader | Settings, manager wizard, catalog builder, S3 uploader | Project Settings > Tools > Async Resource Loader; `Dev Menu/Catalog/Builder` |
| Build | iOS post-build: adds CoreHaptics, strips bitcode from `LofeltHaptics.framework` | automatic, `[PostProcessBuild(1000)]` |
| Chrono | Settings, `SerializableDateTime` date-picker drawer | Project Settings > Tools > Chrono Director |
| CustomHierarchyView | Hierarchy window overlay | Preferences > Custom Hierarchy View |
| CustomPopupDropdown | Helper: `CustomPopupDropdown.Show(...)`, `ShowLastRect(PopupWindowContent)` | API only |
| DataSync | Settings, build validator, Google adapter inspector | Project Settings > Tools > Data Sync; `Tools/Scheherazade/DataSync/Validate Configuration For Player Build`; runs before builds |
| DependenciesDownloader | Installs SDKs from UPM tarballs and Git, queues `.unitypackage` files, Facebook SDK tab | `Dev Menu/Tools/Dependencies Downloader`. Workflow: refresh → queue → review → apply. Manifest edits are batched into one UPM resolve; `.unitypackage` files import one at a time across reloads. Staging: `Temp/DependenciesDownloader/Downloads/`; state: `ProjectSettings/Scheherazade/DependenciesDownloader/`. [README](Editor/DependenciesDownloader/README.md) |
| FirebaseTools | Crashlytics symbol upload | `Dev Menu/Tools/Firebase Crashlytics Symbol Uploader` |
| Framework | Module switches (§3.2) and the shared editor infrastructure (`EditorAssetStore`, `SerializedBindingSession`, `EditorStateStore`) | Project Settings > Framework |
| Inspector | `[ShowInInspector]` drawer, MonoBehaviour editor, `PathController` editor, `[ValueDropDown]` | automatic |
| KeystoreManager | Android keystore helper | `Dev Menu/Tools/Keystore Helper` |
| LoadingManager | Settings | Project Settings > Tools > Loading Manager |
| Logging | Settings | Project Settings > Tools > Quick Log |
| NoBuild | Build and scene/define-set workbench, ADB installs with `aapt`/bundletool inspection, build preflight, toolbar menu | `Dev Menu/Tools/NoBuild`; Project Settings > Tools > No Build; shortcuts `NoBuild/Switch To Scene Set 1..12` (Shift+Ctrl+F1..F12) and `Switch To Combo 1..9` (Shift+Ctrl+1..9). Custom WebGL builders register with `NoBuildProjectBuilders.Register(id, preview, build)`. Android builds need the classic Android profile to be active. [README](Editor/NoBuild/README.md) |
| NoiseBaker | Noise texture window | `Dev Menu/Tools/Noise Generator` |
| ROAP | Opens apps on a device over ADB | `Dev Menu/Tools/Remotely Open Android App` |
| ScriptGeneration | C# templates for managers, providers, consumers and persisters (`ScriptTemplateGenerator`) | API only |
| TextureAdjustment | `.texadj` scripted importer | `Assets/Create/Scheherazade/Texture Adjustment` and `… (from Texture)` |
| TileStripper | PNG strip tool | `Dev Menu/Tools/PNG Stripper` |
| Toolkit | Shared helpers: `AdbPathResolver`, `ScriptableObjectUtility.FindOrCreateAsset<T>`, `SerializedPropertyExtensions`, `EditorPrefsStore`, `Gui/*` styles and tokens | API only |
| VersionInfo | Settings, build pre/post processor | Project Settings > Tools > Version Info |

Empty folders: `Cmd`, `Leaderboard`, `LegacyInputController`, `Prebuild`, `ToolbarModifier`. The `AutoBind` drawer is an empty file.

---

## 8. Native code

| File | Exports | Used by |
|---|---|---|
| `Native/Android/com/scheherazade/android/HapticEngine.java` | `isAvailable`, `hasAmplitudeControl`, `cue(ctx, durationMs, amplitude 0–255, waveformType)`, `beginContinuous`, `updateContinuous`, `endContinuous(tokenId)`, `cancelAll` | `AndroidHapticProvider` |
| `Native/Android/com/scheherazade/android/NativeDialog.java` | `showAlert(title, message, positive, negative, gameObjectName, callbackMethod)`, `showSimpleAlert` | `NativeDialogue` |
| `Native/Android/com/scheherazade/android/PrivacyCoverManager.java` | `showCover(Activity)`, `removeCover(Activity)` | `PrivacyScreen` |
| `Native/iOS/HapticBridge.mm` | `haptic_isAvailable`, `haptic_supportsHeavy`, `haptic_supportsContinuous`, `haptic_cue(type, intensity)`, `haptic_beginContinuous`, `haptic_updateContinuous`, `haptic_endContinuous`, `haptic_cancelAll` (UIKit generators + CoreHaptics) | `IosHapticProvider` |
| `Native/iOS/PrivacyScreenBridge.mm` | `scheherazade_privacy_showCover`, `scheherazade_privacy_removeCover` | `PrivacyScreen` |

---

## 9. Test assemblies

Run them from the Unity Test Runner. Most are constrained by `UNITY_INCLUDE_TESTS`.

| Area | Assemblies |
|---|---|
| Core | `Com.Scheherazade.EditorTests` (AsyncResourceLoader, type-name migration), `Com.Scheherazade.DependenciesDownloader.EditorTests`, `Com.Scheherazade.NoBuild.EditorTests`, `Com.Scheherazade.VersionInfo.EditorTests`, `Com.Scheherazade.FrameworkSettings.EditorTests` |
| SandEngine | `Com.Scheherazade.SandEngine.EditorTests`, `Com.Scheherazade.SandEngine.ConsumerTests` |
| ConveyorSystem | `Com.Scheherazade.ConveyorSystem.EditorTests`, `Com.Scheherazade.ConveyorSystem.ConsumerTests`, `Com.Scheherazade.ConveyorSystem.PlayModeTests` |
| ParallelCollectorQueue | `Com.Scheherazade.ParallelCollectorQueue.EditorTests`, `Com.Scheherazade.ParallelCollectorQueue.ConsumerTests` |
| PuzzleLevels | `Com.Scheherazade.PuzzleLevels.EditorTests` |
| ItemDatabase | `Com.Scheherazade.ItemDatabase.EditorTests`, `Com.Scheherazade.ItemDatabase.SavedDebug.EditorTests` |
| Economy | `Com.Scheherazade.Economy.EditorTests` |
| DebugCaller | `Com.Scheherazade.DebugCaller.EditorTests` |
| Integration | `Com.Scheherazade.Integration.ThirdParty.EditorTests`, `Com.Scheherazade.InAppPurchase.Validation.EditorTests`, `Com.Scheherazade.Integration.ThirdParty.PlayModeTests` |
| UserInterface | `Com.Scheherazade.UserInterface.Hosting.EditorTests` |

GridSystem, Achievement, Haptics, Sound, UserIdentity, Leaderboard, ScreenSplash and DirectCommand have no tests.

**Acceptance check after integrating:**
1. The Console shows no compile errors.
2. **Project Settings > Framework** lists every module you need as *Compiled*.
3. The ConsumerTests assemblies for the gameplay frameworks you use pass. They exercise the frameworks with no game code.

---

## 10. Integration checklist

1. Add the submodule at `Assets/Plugins/Scheherazade`, tracking `v3` (§1).
2. Add the required packages: Newtonsoft always; Collections and Burst for SandEngine; Addressables and XLua for UserInterface (§2).
3. Let Unity compile. In **Project Settings > Framework**, turn off the modules you don't need, **for every build target**.
4. Create the configuration assets from the settings pages (§4). At minimum:
   - `IntegrationCentre`, after deciding the `AutomaticStartup` value.
   - `DataSyncConfiguration`, if you persist data.
   - `ItemDatabaseConfiguration`, for inventory or economy.
5. Write one bootstrap that runs once, on the main thread, before gameplay:
   1. `IntegrationCentre.Instance?.Initialize()`, then the facade `Initialize*` calls.
   2. `await DataSync.WaitUntilReadyAsync()`, then `KvStore.SetDefaultBudgetAsync(...)`.
   3. `await ItemDatabase.InitializationTask`.
   4. `Sounds.Initialize()` and `Haptics.Initialize()`.
   5. `await PuzzleLevel.InitializeAsync()`.
   6. `Identity` and `LeaderboardDirector` initialization, if you use them.
6. Reference the framework asmdefs **by name** from your game asmdefs.
7. Set the manual defines you need: `TRACKING_ADJUST`, `GOOGLEPLAY_REVIEW`, `APPLE_GAMEKIT`, `GOOGLE_SERVICES_SAVE`, `CHRONO_NTP`… (§2.5).
8. Platform setup:
   - Android: the VIBRATE permission, an EDM4U resolve, and a keystore (`Dev Menu/Tools/Keystore Helper`).
   - iOS: confirm that CoreHaptics is linked.
9. Run the test assemblies from §9 that cover the modules you use.

## 11. Known quirks and gaps

- **Misspelled public names.** Keep them as written: `LoadResouceAsync`, `Resouce`, `KeyChoord`, `Rythm`, `DisbaleMapping`, `DiableAllMappings`, `DetatchAllEvents`, `DictionaryExtenstions`.
- **Always-on guard.** `CliStartupOptions` is guarded by `#if !NO_CLI_STARTUP_OPTIONSA`, so the guard is effectively always on.
- **Non-functional module.** `Runtime/AutoBind` does not work (§6.4).
- **Dangling reference.** `Editor/Com.Scheherazade.Common.Editor.asmdef` references GUID `5c49224d…`, which does not resolve. This is harmless.
- **Stale README references:**
  - The IAP processing README names a `Com.Scheherazade.InAppPurchase.EditorTests` assembly that does not exist.
  - The [PLA backend README](Frameworks/SandEngine/Runtime/SandPlaBackend/README.md) places the kernel generator under `Editor/SandSim/`. It is actually at `Frameworks/SandEngine/Editor/Generation/SandPlaKernelGenerator.cs`.
- **Unconfirmed placement.** Whether `PuzzleLevelManager` must sit at `Resources/PuzzleLevelManager` in a player build is **(unverified)**. The code falls back to a name-based Resources lookup.
- **No fresh-project test yet.** This README was written from a source review. Nothing was compiled in a fresh consumer project.
