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
| DataSync / KvStore | Director auto-created | `await DataSync.WaitUntilReadyAsync()`. Before using `KvStore.Get/Set`, set a default budget (`KvStore.SetDefaultBudgetAsync`, signature **unverified**). |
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

## 5. Framework usage reference

All signatures below were read from source. Example ids such as `"coin"` and `"pop"` are placeholders.

### 5.1 SandEngine: `Com.Scheherazade.Common.Frameworks.SandEngine`

Cellular sand on a packed `int` grid. Backends are Jobs/Burst, GPU compute, single-thread and a PLA backend. `SandEngine` is a plain C# class.

You implement `ISandEngineSettings`, and optionally `ISandBackendSettings` (`BackendType`, `GpuComputeShader`, `AllowBackendFallback`).

- The GPU backend needs `Frameworks/SandEngine/Runtime/Shaders/SandSimulation.compute`, passed in through the settings. It is not loaded from Resources.
- WebGL is forced to `SingleThreadBackend`.
- Rendering, palettes and the LUT stay in **your** code.

```csharp
using Com.Scheherazade.Common.Frameworks.SandEngine;
using var backend = new SingleThreadBackend(width: 64, height: 128); // or SandBackendFactory.Create(backendSettings, w, h)
var engine = new SandEngine(backend, mySettings);                    // mySettings : ISandEngineSettings
int grain = SandCell.Pack(ElementType.Sand, velocity: 0, payload: SandCell.PackColorVariant(2, 3));
engine.WriteCells(cells);           // or engine.TryEmitSand(index, colorByte)
engine.ScheduleStep(); engine.CompleteStep();   // or engine.Step()
if (((ISandViewBackend)backend).RefreshViewBuffer()) { /* upload engine.ViewBuffer */ }
int taken = engine.CollectSand(cx, cy, radiusCells: 4, matchColorIndex: 2, maxCount: 50);
```

Other `SandEngine` calls:

- `CollectSandInRegions*`, `CommitReservedRemovals`
- `DrawStamp`, `Clear`, `Resize`, `CountSand`
- `RegisterGravityRegion(ownerId, RectInt, GridCoord dir, priority)`
- `RequestBatchCollapse`

Editor menus:

- `Tools/SandSim/Sand PLA Backend/Regenerate Kernels`
- `Tools/SandSim/Sand PLA Backend/Validate Kernels`

Never hand-edit `Runtime/SandPlaBackend/Generated/*.g.cs`.

Further reading: [SandEngine README](Frameworks/SandEngine/README.md), [PLA backend README](Frameworks/SandEngine/Runtime/SandPlaBackend/README.md). For a complete consumer example, see [`IndependentConsumerTests.cs`](Frameworks/SandEngine/Editor/ConsumerTests/IndependentConsumerTests.cs).

### 5.2 ConveyorSystem: `Com.Scheherazade.Common.Frameworks.ConveyorSystem`

Closed-loop logical conveyor transport. No physics; generation-checked payload handles, teleport modules, pooled or instanced views.

**Scene setup:**
- Add `Conveyor` and `ConveyorManager` components; the manager's `fixedStep` is 1/60 by default.
- The ScriptableObjects live under `Create > Scheherazade/Conveyor System/…`:
  - Definition and Configuration
  - Providers: Logical Transport, Rounded Path, Generated/Rimmed/Prefab Belt Geometry
  - Views: Instanced, Palette, Pooled
  - Modules: Teleport
  - Policies: Blocking, Vaporizing
- For quick starter assets, use `Tools/Scheherazade/Conveyor System/Create Starter Assets…`.

**Headless use:**

```csharp
var def  = new ConveyorDefinitionSnapshot(new[]{ new Vector3(-3,0,-2), new Vector3(3,0,-2), new Vector3(3,0,2), new Vector3(-3,0,2) });
ConveyorPath path = new RoundedPolylinePathProvider().Bake(def, Matrix4x4.identity);
var world = new ConveyorWorld(payloadCapacity: 1024, resultCapacity: 2048);
ConveyorRuntime a = world.CreateConveyor("a", path, new LogicalLaneTransportProvider(speed: 1.5, slotSpacing: 0.5), channels: 2);
world.TryInsertAt(a, new ConveyorPayloadDescriptor(consumerKey: 123, profileId: 0), channel: 0, distance: 1, out var handle);
world.Tick(1.0 / 60.0);
while (world.TryDequeueResult(out ConveyorResult r)) { /* reconcile */ }   // drain every tick: bounded queue back-pressures
world.Shutdown(ConveyorShutdownDisposition.Discard);
```

For destructive producers, reserve first: `TryReserveIngress`, then `CommitIngress` or `CancelIngress`.

Editor:

- `Tools/Scheherazade/Conveyor System/Conveyor Editor` (a window)
- `GameObject/Scheherazade/Conveyor System/{Conveyor,Manager}`

Docs: [ConveyorSystem README](Frameworks/ConveyorSystem/README.md).

### 5.3 ParallelCollectorQueue: `Com.Scheherazade.Common.Frameworks.ParallelCollectorQueue`

Pure C# model of parallel front-loaded collector boxes: type-matched intake, FIFO reserve, linked pairs, an event queue. **Not thread-safe.**

```csharp
var q = new ParallelCollectorQueue(new[]{
    new CollectorDefinition(10, typeId: 0, requiredUnits: 120),
    new CollectorDefinition(20, typeId: 1, requiredUnits: 80) }, queueCount: 2, targetDepth: 1);
if (q.TryGetFront(0, out CollectorSnapshot front))
    q.TryCollect(0, front.Handle, front.Definition.TypeId, offeredUnits: 1, out int accepted);
while (q.TryDequeueEvent(out CollectorQueueEvent e)) { /* update views */ }
```

- `EventBufferFull` rejects the whole offer. Drain the events and retry.
- Pick one event model: polling with `TryDequeueEvent`, or `EventPublished` plus `DispatchEvents()`.

Docs: [ParallelCollectorQueue README](Frameworks/ParallelCollectorQueue/README.md).

### 5.4 GridSystem: `Com.Scheherazade.Common.Frameworks.GridSystem`

Cell grid with placeable occupants and a drag/snap "drifter".

**Setup:**
- Put a `GridBoard` component on a GameObject. Give it a `GridConfiguration` asset (`Create > Scheherazade/Grid System/Grid Configuration`).
- **You must write the provider ScriptableObjects.** Nothing concrete ships. They implement:
  - `IGridCellFactoryProvider`, `IGridCoordinateProvider`, `IGridPointerProvider`
  - `IGridFeedbackProvider`, `IGridGameStateProvider`, `IBorderGenerator`

```csharp
GridBoard board = GridManager.EnsureCreated().GetGrid("main");     // GridConfiguration.Id
if (!autoConfigure) board.Initialize();
board.PlaceObjectAtPosition(new GridCoord(2, 3), occupant);       // IGridOccupant
GridCell c = board.AccessCell(2, 3);
```

### 5.5 PuzzleLevels: `Com.Scheherazade.Common.Frameworks.PuzzleLevels`

Level text or bytes loaded through a provider chain, with an LRU cache, preload, overrides and `{customTag}` paths.

Configure it in **Project Settings > Framework > Puzzle Levels**: providers, catalogs, preload, overrides. Provider assets are under `Create > Scheherazade/Puzzle Levels/Providers/…`. Their path templates use `{id}`, `{0}` and `{customTag}`; an unresolved placeholder throws.

```csharp
await PuzzleLevel.InitializeAsync(timeout: 30f);
PuzzleLevel.Preload("level_002");
IPuzzleLevelData data = await PuzzleLevel.GetLevelAsync("level_001");
string text = data.GetText();
if (data.TryGetParsed<MyLevel>(out var level, out var err)) { }
```

Editor:

- `Tools/Puzzle Levels/Override Injector`
- `Tools/Puzzle Levels/Validate Project`
- The catalog build processor runs before player builds (`callbackOrder -1000`).

### 5.6 ItemDatabase: `Com.Scheherazade.Common.ItemDatabase`

Transactional, persistent inventory: definitions plus tags (Currency, Stackable, Expirable, Armor, Weapon), middleware, idempotent write contexts, persisted through DataSync (key `"item_db"`).

**Setup:**
- Create the config, items and tags in **Project Settings > Framework > Item Database**.
- The config lives at `Resources/Integration/Managers/ItemDatabaseConfiguration`.

```csharp
using IDB = Com.Scheherazade.Common.ItemDatabase.ItemDatabase;
await IDB.InitializationTask;
var ctx = IDB.CreateWriteContext("grant-welcome-1");      // stable op id → safe retry
ItemOperationResult r = await IDB.AddItemAsync(new AddItemRequest("coin", quantity: 100), ctx);
long coins = IDB.GetQuantity("coin");
```

Other calls:

- `RemoveQuantityAsync`, `SetTagAsync<T>`, `ConsumeByItemIdAsync`
- `PreviewExchange` / `ExecuteExchangeAsync`
- `Query()`, `ForceSyncAsync`

Guard on `IsEnabled` and `State`. Validate with `Tools/Scheherazade/Item Database/Validate Configuration`, which also runs before every build.

### 5.7 Economy: `Com.Scheherazade.Economy`

`Transaction` assets hold costs and rewards over ItemDatabase items; they execute atomically through `ExecuteExchangeAsync`. There are also IAP pack definitions.

- Asset menus are under `Create > FallAway/Economy/…`: Transaction, TransactionDatabase, In App Purchase Pack, In App Purchase Database.
- Subclass the abstract `TransactionManagerBase<T>` and put it on a GameObject.

```csharp
class GameTransactions : TransactionManagerBase<GameTransactions> { }
var ctx = Com.Scheherazade.Common.ItemDatabase.ItemDatabase.CreateWriteContext("buy-pack-42");
if (GameTransactions.Instance.CheckTransactionPerformable(buyTx)) {
    TransactionResult res = await GameTransactions.Instance.PerformTransactionsAsync(new[]{ buyTx }, ctx);
}
```

### 5.8 Achievement: `Com.Scheherazade.Common.Achievement`

```csharp
await Achievement.UnlockAsync("first_win");
await Achievement.IncrementAchievementAsync("collect_100", steps: 5);
AchievementState s = await Achievement.GetStateAsync("collect_100");
AchievementDirector.Instance.AchievementUnlocked += (id, state) => { };
```

- Define achievements in **Project Settings > Framework > Achievements**.
- The default provider is `LocalAchievementProvider`, which writes JSON under `persistentDataPath`.
- Plug in other backends through `IAchievementProvider`.
- The type has the same name as its namespace. Fully qualify it if it collides.

### 5.9 Integration: `Com.Scheherazade.Common.Integration` (compiled into Common)

Areas:

- Ads (AppLovin MAX)
- IAP: Unity IAP 5.x, a pseudo provider, the receipt-validation pipeline
- Tracking (Firebase, Adjust, AppMetrica, templated events)
- Remote config (Firebase or Mock)
- In-app review (Google Play or open store)
- User segmentation
- Currency conversion

**Setup:**
- Configure everything in **Project Settings > Integration** and its sub-pages: Ads, Tracking, In-App Purchase, Remote Config, In-App Review, User Segmentation, Third Party Manager.
- Manager types (`AdsManagerBase<T>`, `TrackingManagerBase<T>`, `InAppPurchaseManagerBase<T>`…) are abstract. **Subclass each one you use and add the asset to `IntegrationCentre.moduleScriptableObjects`.**
- Provider assets are under `Create > Scheherazade/{Ads Service Providers,In-App Purchase Providers,Tracking Providers,Remote Config Providers,Segmentation Providers,IAP Validation}/…`.

```csharp
using Com.Scheherazade.Common.Integration.Ads;
using Com.Scheherazade.Common.Integration.InAppPurchase;
using Com.Scheherazade.Common.Integration.Tracking;

IntegrationCentre.Instance.Initialize();     // only if AutomaticStartup == false (Sand on Finger's choice)
await Tracking.InitializeAsync();
Ads.Initialize();
Tracking.TrackAction("level_start", ("level", 3));
var h = Ads.ShowRewarded("revive");          // h.Observe(s => { if (s.IsTerminal && s.RewardEarned) Grant(); })
PurchaseHandle p = InAppPurchases.BuyProduct("coins_small");
```

Facade behaviour:

- Non-async facade calls fail safe: they no-op or return a `Failed`/`Unavailable` handle when no manager is registered.
- `*Async` calls throw `IntegrationModuleNotFoundException` in that case.

Receipt validation:

- Bind the pipeline under Integration > In-App Purchase > Receipt Validation.
- Then the derived IAP manager must pass it into `InAppPurchaseProcessingOptions` and call `ConfigureTransactionProcessing(options)` before provider init.
- See the [IAP processing](Frameworks/Integration/Runtime/InAppPurchase/Processing/README.md), [receipt validation](Frameworks/Integration/Runtime/InAppPurchase/Validation/README.md) and [Ads](Frameworks/Integration/Runtime/Ads/README.md) READMEs.

Never log or commit SDK keys.

### 5.10 UserInterface: `Com.Scheherazade.Common.UserInterface[.Hosting]`

There are two layers.

**Legacy uGUI panels**
- Types: `UIManagerBase<T>`, `UIPanelBase` with show/hide events, `UIPanelInstance<T>`, `UIHapticButton`.

**Portable Lua UI host** (what Sand on Finger uses)
- A UI Toolkit prefab plus Lua modules, packaged as a `UIPluginDefinition`.
- It is loaded from Addressables (`UIAddressablePackage`) or a file bundle (`UIPluginPackage`).
- A `UIHost` mounts it, and `UIToolkitLuaPlugin` (`AdapterId = "toolkit.lua.v1"`) drives it.

```csharp
using Com.Scheherazade.Common.UserInterface.Hosting;
var registry = new UIPluginRegistry();
registry.Register(UIToolkitLuaPlugin.AdapterId, go => new UIToolkitLuaPlugin(go));
var actions = new UIActionRegistry();
actions.Register("game.play", () => canPlay, OnPlay);            // (id, Func<bool> available, Action execute)
var package = await UIAddressablePackage.LoadAsync("ui/main");   // Mount transfers ownership of the package
var host = new UIHost(registry, actions);
host.Mount(package, inactiveOwner.transform);                    // parent must be INACTIVE
inactiveOwner.SetActive(true);
host.Show();
// every frame: host.Tick();   input: host.Activate("game.play");   back: host.HandleBack();
```

**Authoring (Editor):**

```csharp
definition.Configure(id, UIToolkitLuaPlugin.AdapterId, prefab, entryModule,
                     UILuaModule[] sources, screenIds, modalIds, firstScreen, root);
```

- Then call `UIAddressableRegistration.Register(definition, address, group)`, then `EnableStandardPlayerBuild()` / `BuildContent()`.
- Or build a file bundle with `UIPluginBundleBuilder.Build(definition, bundleFile, outputFolder, target)`.
- Limits (`UIPluginDefinition.Validate`): host API v1, at most 4 MiB of Lua, 32 modules, 64 windows, an 8 KiB catalog and a 64 MiB bundle.
- Settings: **Project Settings > Portable UI** (`ProjectSettings/PortableUISettings.json`).
- Reference implementation: `Assets/__Project/Scripts/Runtime/UserInterface/SandGameUi.cs`, plus `Scripts/Editor/UserInterface/SandLoadingUiBuilder.cs`.

### 5.11 Haptics: `Com.Scheherazade.Common.Haptics`

Setup is in **Project Settings > Framework > Haptics**. It creates `HapticConfiguration`, the Android/iOS/Null providers, the rhythms, and the VIBRATE androidlib.

```csharp
Haptics.Initialize();                               // explicit; false if no config
HapticHandle h = Haptics.PlayRhythm("medium_tap");  // rhythm id from config
Haptics.Cue(waveformType, intensity: 0.8f, durationSeconds: 0.05f);
Haptics.Enabled = false;                            // also stops all
```

Guard native use as Sand on Finger does: `HapticManager.Instance?.IsAvailable == true`.

### 5.12 Sound: `Com.Scheherazade.Common.Sound` (facade class `Sounds`)

Setup is in **Project Settings > Framework > Sounds**. `SoundDefinition` entries are sub-assets of `SoundConfiguration`. Simple and pooled player providers are available.

```csharp
Sounds.Initialize();
SoundHandle sfx = Sounds.PlaySfx("pop", 0.8f);
Sounds.PlayBgm("menu_theme"); Sounds.SetBgmVolume(0.5f); Sounds.ToggleMute();
```

Inspector-friendly references use `SoundDefinitionRef.Play()`.

### 5.13 UserIdentity: `Com.Scheherazade.Common.UserIdentity`

```csharp
if (await Identity.InitializeAsync()) {
    var results = await Identity.SignInAsync(forceUi: false);
    string id = Identity.CanonicalId;
}
```

- Providers: Anonymous (always present), Google Play Games (`GOOGLE_PLAY_GAMES`), Game Center (`APPLE_GAMEKIT`).
- Configure them in **Project Settings > Framework > User Identity**.

### 5.14 Leaderboard: `Com.Scheherazade.Common.Leaderboard`

```csharp
await LeaderboardDirector.Instance.InitializeAsync();
await Leaderboard.ReportScoreAsync("high_score", 1200);       // default mode: Best
LeaderboardResult page = await Leaderboard.FetchLeaderboardAsync("high_score", 0, 10);
```

- Providers: Google Play Games, Game Center, Local, Null.
- The facade throws `LeaderboardNotInitializedException` until the director is `Ready`.

### 5.15 ScreenSplash: `Com.Scheherazade.Common.ScreenSplash`

Add a `ScreenSplashManager` component. Create `ScreenSplashRythm` assets via `Create > Scheherazade/Screen Splash/Rythm` (the spelling "Rythm" is in the code). The shader is `Com.Scheherazade/UI/Screen Splash`.

```csharp
ScreenSplashHandle h = splash.PlayRythm(hitRythm);
splash.Stop(h);
```

### 5.16 DebugCaller: `Com.Scheherazade.Common.DebugCaller`

Self-bootstrapping. Hold a screen corner for 5 s, or tap 7 times within 5 s, and it sets a persistent debug flag.

```csharp
DebugCaller.DebuggerRequested += OpenMyDebugMenu;
if (DebugCallerState.IsEnabled) { /* debug-only UI */ }
```

### 5.17 DirectCommand: namespace `Com.Scheherazade.Common`

Self-bootstrapping. It polls `persistentDataPath/__dcf__` for command files.

- Built-in commands: `ads show …`, `iap buy`, `tracking enabled|filtered on|off`, `admin execute`.
- Settings page: `Dev Menu/Tools/Direct Command`.

```csharp
DirectCmdForwarding.RegisterCommand("level")
    .OnExecute(ctx => LoadLevel(ctx.GetParam<int>("id", 1)));   // WithParameter/WithSubcommand signatures: see source
```

---

## 6. Editor tools (`Com.Scheherazade.Editor`)

| Tool | Where |
|---|---|
| Module on/off | Project Settings > **Framework** |
| Integration pages | Project Settings > **Integration** (+ sub-pages) |
| Framework module pages | Project Settings > Framework > {Achievements, Direct Command, Haptics, Item Database, Leaderboards, Puzzle Levels, Sounds, User Identity} |
| Async Resource Loader, Chrono Director, Data Sync, Loading Manager, Quick Log, No Build, Version Info | Project Settings > **Tools** > … |
| Portable UI | Project Settings > Portable UI |
| Custom Hierarchy View | Preferences > Custom Hierarchy View |
| KV Store editor | `Tools/Scheherazade/KV Store Editor` |
| DataSync player-build check | `Tools/Scheherazade/DataSync/Validate Configuration For Player Build` (also a pre-build step) |
| ItemDatabase check | `Tools/Scheherazade/Item Database/Validate Configuration` (also a pre-build step) |
| Dependencies Downloader (UPM tarballs, `.unitypackage`, Facebook SDK) | `Dev Menu/Tools/Dependencies Downloader`. [README](Editor/DependenciesDownloader/README.md) |
| NoBuild (scene and define sets, ADB install, toolbar) | `Dev Menu/Tools/NoBuild`; shortcuts Shift+Ctrl+F1..F12 / 1..9. [README](Editor/NoBuild/README.md) |
| Catalog builder (+ S3 upload) | `Dev Menu/Catalog/Builder` |
| Crashlytics symbol uploader | `Dev Menu/Tools/Firebase Crashlytics Symbol Uploader` |
| Keystore helper | `Dev Menu/Tools/Keystore Helper` |
| ROAP (open an app on a device over ADB) | `Dev Menu/Tools/Remotely Open Android App` |
| Noise generator | `Dev Menu/Tools/Noise Generator` |
| PNG stripper | `Dev Menu/Tools/PNG Stripper` |
| Gradle and save-folder helpers | `Dev Menu/Tools/Clean Gradle Cache`, `Dev Menu/Data/Open Saved Folder`, `Dev Menu/Data/Clear Saved Folder` |
| Texture adjustment importer (`.texadj`) | `Assets/Create/Scheherazade/Texture Adjustment` |
| iOS post-build | Automatic (`IosNativeBuildPostprocessor`) |
| Version info pre/post-build | Automatic (`VersionInfoBuildProcessor`) |

The settings-page UI text is bilingual: English, or Vietnamese when the system UI culture is Vietnamese.

---

## 7. Test assemblies

Run these from the Unity Test Runner. Most are constrained by `UNITY_INCLUDE_TESTS`.

**Edit-mode test assemblies:**

| Area | Assemblies |
|---|---|
| Core | `Com.Scheherazade.EditorTests` (AsyncResourceLoader), `Com.Scheherazade.DependenciesDownloader.EditorTests`, `Com.Scheherazade.NoBuild.EditorTests`, `Com.Scheherazade.VersionInfo.EditorTests`, `Com.Scheherazade.FrameworkSettings.EditorTests` |
| SandEngine | `Com.Scheherazade.SandEngine.EditorTests`, `Com.Scheherazade.SandEngine.ConsumerTests` |
| ConveyorSystem | `Com.Scheherazade.ConveyorSystem.EditorTests`, `Com.Scheherazade.ConveyorSystem.ConsumerTests` |
| ParallelCollectorQueue | `Com.Scheherazade.ParallelCollectorQueue.EditorTests`, `Com.Scheherazade.ParallelCollectorQueue.ConsumerTests` |
| PuzzleLevels | `Com.Scheherazade.PuzzleLevels.EditorTests` |
| ItemDatabase | `Com.Scheherazade.ItemDatabase.EditorTests`, `Com.Scheherazade.ItemDatabase.SavedDebug.EditorTests` |
| Economy | `Com.Scheherazade.Economy.EditorTests` |
| DebugCaller | `Com.Scheherazade.DebugCaller.EditorTests` |
| Integration | `Com.Scheherazade.Integration.ThirdParty.EditorTests`, `Com.Scheherazade.InAppPurchase.Validation.EditorTests` |
| UserInterface | `Com.Scheherazade.UserInterface.Hosting.EditorTests` |

**Play-mode test assemblies:** `Com.Scheherazade.ConveyorSystem.PlayModeTests` and `Com.Scheherazade.Integration.ThirdParty.PlayModeTests`.

There are no tests for GridSystem, Achievement, Haptics, Sound, UserIdentity, Leaderboard, ScreenSplash or DirectCommand.

**Acceptance check after integrating:**

1. Open the project and check that the Console shows no compile errors.
2. In **Project Settings > Framework**, every module you need shows *Compiled*.
3. Run the ConsumerTests assemblies for the gameplay frameworks you use. These build the frameworks without any game code.

---

## 8. Integration checklist

1. Add the submodule at `Assets/Plugins/Scheherazade`, tracking branch `v3`, and pin `13e1207` (§1).
2. Add the required packages: Newtonsoft; Collections and Burst if you use SandEngine; Addressables and XLua if you use UserInterface (§2).
3. Let it compile. In **Project Settings > Framework**, disable the modules you don't need, for **every** build target you ship.
4. Create the configuration assets through the settings pages (§4). At minimum:
   - `IntegrationCentre` (decide on `AutomaticStartup`)
   - `DataSyncConfiguration`, if you persist anything
   - `ItemDatabaseConfiguration`, if you use inventory or economy
5. Write a bootstrap that runs once, on the main thread, before gameplay:
   1. `IntegrationCentre.Instance?.Initialize()`, followed by the vendor facade inits.
   2. `await DataSync.WaitUntilReadyAsync()`.
   3. `await ItemDatabase.InitializationTask`.
   4. `Sounds.Initialize()`, `Haptics.Initialize()`.
   5. `await PuzzleLevel.InitializeAsync()`.
   6. Identity or Leaderboard init, if you use them.
6. Reference the framework asmdefs **by name** from your game asmdefs (see Sand on Finger's `Com.SandOnFinger.Runtime.asmdef` for a full example).
7. Set the manual defines you need: `TRACKING_ADJUST`, `GOOGLEPLAY_REVIEW`, `APPLE_GAMEKIT`, `GOOGLE_SERVICES_SAVE`, … (§2.5).
8. Android: VIBRATE permission (Haptics), EDM4U resolve, keystore (`Dev Menu/Tools/Keystore Helper`). iOS: verify CoreHaptics is linked.
9. Run the test assemblies from §7 that cover what you use.

## 9. Known gaps and quirks

- These signatures were not read; check the source before use: `AsyncResourceManagerBase.LoadResouceAsync` parameters, `KvStore.SetDefaultBudgetAsync`, the `KeyChoord` shortcut grammar, `DirectCmdCommandBuilder.WithParameter/WithSubcommand`, `HapticWaveformType` members.
- Misspellings are part of the public API; keep them: `LoadResouceAsync`, `Resouce`, `KeyChoord`, `Rythm`, `DisbaleMapping`, `DetatchAllEvents`.
- `CliStartupOptions` is guarded by `#if !NO_CLI_STARTUP_OPTIONSA`. The trailing `A` looks like a typo, so that guard is effectively always on.
- `Runtime/AutoBind` is non-functional.
- `Editor/Com.Scheherazade.Common.Editor.asmdef` has a dangling GUID reference, `5c49224d…`.
- The IAP Processing README refers to a `Com.Scheherazade.InAppPurchase.EditorTests` assembly that does not exist at this commit.
- The [PLA backend README](Frameworks/SandEngine/Runtime/SandPlaBackend/README.md) places the kernel generator at `Editor/SandSim/`. It is actually at `Frameworks/SandEngine/Editor/Generation/SandPlaKernelGenerator.cs`.
