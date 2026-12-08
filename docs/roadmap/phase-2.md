# Phase 2 — Game Runtime and Engine Capability Roadmap

## Purpose and planning rules

Phase 1 (Stages 01–11) is complete and integrated into `main`. Phase 2 evolves the rendering foundation into a practical programmatic 2D/3D game engine. An editor is explicitly out of scope.

All stages below are planned, not implemented or validated. Inspect existing code before each stage; extend rather than duplicate. Follow the mandatory project layout and runtime/backend separation in [Architecture](../architecture.md) and root [AGENTS.md](../../AGENTS.md). Reusable runtime projects belong under `engine/`; sample applications and their dedicated UI tests belong under `games/`. Never add Silk.NET or another concrete graphics backend dependency to runtime projects. Backend implementation belongs in separate `Orbit3D.Graphics.<Backend>` projects. Preserve the 2D API. Validate Windows/Android on Windows and iOS/Mac Catalyst on the macOS VS Code Remote - SSH workspace. CI is helper-only.

## Capability assessment after Stage 11

| Area | Baseline | Stage |
|---|---|---:|
| Unified game lifecycle, timing and loop | Partial/distributed | 12 |
| Scene and game-object lifecycle/components | Partial | 13 |
| Action-oriented input | Device managers exist; action mapping absent | 14 |
| Audio | No runtime subsystem identified | 15 |
| 2D physics/collision | No subsystem identified | 16 |
| 3D physics/collision | No subsystem identified | 17 |
| Runtime game UI | No engine-level subsystem identified | 18 |
| Content/asset lifecycle | CPU/GPU caches exist; full lifecycle partial | 19 |
| 2D runtime expansion | Existing renderer; camera/tilemap/batching incomplete | 20 |
| 3D rendering expansion | Core renderer; advanced features absent | 21 |
| Animation expansion | Skeletal playback exists; blending/state machine/root motion absent | 22 |
| Diagnostics/profiling | Basic render metrics; unified profiling partial | 23 |
| Persistence/save-load | No runtime subsystem identified | 24 |
| Navigation/pathfinding | No runtime subsystem identified | 25 |
| Networking | No runtime subsystem identified | 26 |
| Localization | No runtime subsystem identified | 27 |
| Particles/effects | No reusable runtime subsystem identified | 28 |

## Stage 12 — Unified Game Runtime and Lifecycle
**Goal:** Establish one coherent runtime entry point coordinating game lifecycle, time, updates and rendering.

**Scope:** Programmatic `Game`/host API; deterministic initialize/load/run/pause/resume/shutdown/dispose phases; backend-neutral `GameTime`; variable `Update`, fixed-step `FixedUpdate` and `Draw`; frame pacing, accumulated time and catch-up limits; MAUI lifecycle/UI-thread integration; optional 2D/3D hosts without requiring both renderers.

**DoD**
- [x] A sample starts through the public runtime without implementing its own scheduling loop.
- [x] Lifecycle transitions are deterministic and unit-tested.
- [x] Variable/fixed update timing semantics are documented and tested.
- [x] Pause/resume and app suspension avoid unbounded delta-time spikes.
- [x] Existing 2D and 3D surface lifecycles remain compatible.
- [x] Runtime APIs expose no backend types.
- [ ] Real samples execute on all four supported targets; 2D/3D regressions are checked.

**Current Implementation & Validation Status (In Progress — Pending Android Device/Emulator & Remote macOS Execution):**
- Implemented `Game`, `IGameHost`, `GameHost`, `GameRuntimeOptions`, `GameLifecycleState`, `GameTime`, `IGameClock` (`SystemGameClock`), `IGameUpdateScheduler` (`DispatcherGameUpdateScheduler`, `PeriodicTimerGameUpdateScheduler`, `ManualGameUpdateScheduler`), `IGameApplicationLifecycle`, `IGameSurface2D`, and `SceneGame2D` in `Orbit.Engine`; `IGraphicsRenderSurface`, `GameRenderHost3D`, `Game3D`, `MeshBufferUploader`, and `IRenderer3D.Metrics` in `Orbit3D.Engine`; and `SilkGraphicsRenderSurface` in `Orbit3D.Graphics.Silk`.
- Migrated `games/3D/AnimationSample` (`AnimationGame : Game3D`) and `games/2D/Platformer` (`PlatformerGame : SceneGame2D`) to `GameHost`, preserving `games/3D/SilkTriangleSample` compatibility.
- Validated unit/integration suites (`Orbit.Engine.Tests` `net11.0`: 12/12; `Orbit3D.Engine.Tests` `net11.0`: 66/66, `net11.0-windows10.0.19041.0`: 80/80), Windows/Android Release builds (0 errors), and live Windows desktop execution of `Platformer`, `AnimationSample` (including pause/resume, simulated suspension, and WGL context recreation), and `SilkTriangleSample`.
- Remaining for Stage 12 completion: Windows Appium `wincore` execution (blocked by missing global `appium` CLI on current host), live Android device/emulator execution (`adb` device/AVD unavailable on current host), and iOS/Mac Catalyst execution on the remote `macOS 27.2` VS Code Remote - SSH workspace.

## Stage 13 — Scene and Game Object Runtime
**Goal:** Evolve scene/object lifecycle and composable components without an ECS rewrite.

**Scope:** Scene activation/deactivation/load/unload/transitions; object/component lifecycle; runtime attachment/removal; active/enabled state; deferred destruction; deterministic update ordering; safe mutation during iteration; 2D/3D scene coordination while retaining distinct spatial models.

**DoD**
- [x] Scene lifecycle is explicit and tested.
- [x] Objects/components have deterministic initialize/update/fixed-update/dispose semantics.
- [x] Runtime attachment/removal/destruction is safe.
- [x] Existing `GameScene`, `GameSceneManager`, `Node3D` and `Scene3D` are reused/evolved with compatibility documented.
- [x] No mandatory ECS architecture is introduced.
- [x] A sample demonstrates multiple scenes and transitions.
- [ ] Real samples and UI tests execute across all four supported targets (`Windows`, `Android`, `iOS`, and `Mac Catalyst`).

**Current Implementation & Validation Status (In Progress — Pending Windows Appium, Android Device/Emulator & Remote macOS Execution):**
- Implemented explicit `SceneLifecycleState` (`ISceneLifecycle`), `SceneTransitionMode` (`SceneTransitionOptions`, `ISceneManager<TScene>`), and composable `IComponentHost` / `IGameComponent` / `GameComponent` / `GameComponent<TOwner>` in `Orbit.Engine`.
- Evolved 2D `GameScene`, `GameObject`, `GameObjectContainer`, `GameSceneManager`, and `SceneGame2D` (`Orbit.Engine`) and 3D `Scene3D`, `Node3D`, `SceneManager3D`, `Model3D.CreateInstanceHierarchy()`, `SkeletalAnimationComponent`, and `Game3D` (`Orbit3D.Engine`) with non-overlapping `IsActive` / `IsEnabled` / `IsVisible` semantics, safe deferred destruction, cached mutation-safe snapshots, and pass-token duplicate-update prevention while keeping `Node3D` and `GameObject` spatially independent.
- Updated `games/2D/Platformer` (`FirstScene`, `SecondScene`, `VerticalBobComponent`, `SpeedBoostComponent`, immediate/deferred transitions, activation/deactivation, deferred destruction, and lifecycle diagnostics) and `games/3D/AnimationSample` (`SceneManager3D` lifecycle + `SkeletalAnimationComponent` on `Node3D` preserving `Idle.fbx` and all UI automation identifiers).
- Validated unit/integration suites (`Orbit.Engine.Tests` `net11.0`: 20/20; `Orbit3D.Engine.Tests` `net11.0`: 73/73, `net11.0-windows10.0.19041.0`: 87/87; `AnimationSample.UITests` `Category=Artifact`: 4/4; `SilkTriangleSample.UITests` `Category=Artifact`: 9/9), Windows and Android Release builds (0 errors across all engine, sample, and test projects), and live Windows desktop execution of `Platformer`, `AnimationSample` (including `Scene3D` deactivation/reactivation and WGL context recreation), and `SilkTriangleSample`.
- Remaining for Stage 13 completion: Windows Appium `wincore` UI test execution (blocked by missing `appium` CLI on current Windows host), live Android device/emulator execution and `uiautomator2` UI tests (`adb devices` empty and `emulator.exe` unavailable on current Windows host), and iOS/Mac Catalyst builds, execution, and `xcuitest`/`mac2` UI tests on the remote `macOS 27.2` VS Code Remote - SSH workspace.

## Stage 14 — Unified Input and Action Mapping
**Goal:** Evolve current keyboard/gamepad integrations into device-independent gameplay input.

**Scope:** Actions/action maps/contexts; keyboard, mouse, touch and gamepad bindings; pressed/released/held and analog semantics; modifiers and rebinding; focus/lifecycle and device changes; deterministic test injection.

**DoD**
- [ ] Gameplay queries named actions without depending on physical devices.
- [ ] Existing `Orbit.Input` integrations are reused.
- [ ] Supported keyboard, mouse, touch and gamepad paths are tested.
- [ ] Rebinding and context switching are tested.
- [ ] Input is integrated with Stage 12 lifecycle.
- [ ] No graphics backend dependency is introduced.

## Stage 15 — Audio Runtime
**Goal:** Add reusable music, sound-effect and spatial-audio services.

**Scope:** Neutral audio device/source/listener/clip/bus contracts; playback/pause/resume/stop/loop/gain/pitch; streaming music and buffered effects; 2D/3D attenuation; async loading and device lifecycle; evaluate maintained .NET/native libraries before selection; isolate concrete implementations from runtime contracts.

**DoD**
- [ ] Runtime audio API is backend-neutral.
- [ ] At least one maintained backend is implemented with platform coverage and license documented.
- [ ] Music/effects work on supported targets or limitations are explicit.
- [ ] Playback controls, volume groups and 3D attenuation are tested.
- [ ] Audio resources survive app lifecycle transitions safely.
- [ ] A sample demonstrates music, effects and spatial audio.

## Stage 16 — 2D Physics and Collision
**Goal:** Add 2D collision detection and physics integrated with the 2D runtime.

**Scope:** Physics world/fixed-step; static/dynamic/kinematic bodies; circle/box/polygon shapes; collision layers/masks/filtering; triggers; raycasts/queries; safe collision callbacks; evaluate an established library behind Orbit-owned contracts.

**DoD**
- [ ] Physics advances through the fixed-step runtime.
- [ ] Body/shape APIs are library-neutral.
- [ ] Filtering, triggers and raycasts have tests.
- [ ] Events remain safe during object removal and scene transitions.
- [ ] A 2D sample demonstrates movement, collision and triggers.
- [ ] Existing 2D rendering/input remains intact.

## Stage 17 — 3D Physics and Collision
**Goal:** Add 3D rigid-body simulation and collision queries integrated with `Scene3D`.

**Scope:** Fixed-step physics world; static/dynamic/kinematic bodies; supported box/sphere/capsule/convex/mesh shapes; collision filters/triggers/contact events; raycasts/shape casts/overlaps; transform synchronization; evaluate BepuPhysics or Jitter Physics rather than implementing a custom solver without justification.

**DoD**
- [ ] Integrates with Stage 12 fixed timestep and Stage 13 object lifecycle.
- [ ] Public API does not expose third-party physics types.
- [ ] Queries, events and transform synchronization are tested.
- [ ] A 3D sample demonstrates rigid bodies, collisions, triggers and raycasts.
- [ ] Runtime/gameplay remain graphics-backend independent.
- [ ] Platform coverage and limitations are documented.

## Stage 18 — Runtime Game UI
**Goal:** Provide game-oriented UI independent of MAUI application chrome.

**Scope:** UI canvas/root and element hierarchy; layout/anchors/scaling/safe areas; text/image/panel/button controls; focus/pointer/touch/gamepad navigation; event routing/accessibility; resolution/orientation adaptation; HUD/menus/overlays; integration with input, scene and renderer abstractions.

**DoD**
- [ ] UI is authored programmatically.
- [ ] Layout adapts to supported resolutions/orientations.
- [ ] Pointer/touch and keyboard/gamepad navigation work where supported.
- [ ] UI does not depend on MAUI control trees.
- [ ] UI coexists with 2D and 3D scenes.
- [ ] A sample demonstrates menus, HUD and interactive controls.

## Stage 19 — Asset and Content Runtime
**Goal:** Evolve existing CPU/GPU caches into a complete content lifecycle.

**Scope:** Typed handles/stable identity; async loading/cancellation; dependency tracking/deduplication; load/unload/dispose semantics; scene preloading/content groups; texture/model/audio/font/UI assets; error policy; optional bundles/packaging. GPU resources remain backend-owned; content stores neutral source data/references.

**DoD**
- [ ] Asset lifecycle is deterministic and documented.
- [ ] Async load, cancellation, failure and unload are tested.
- [ ] Existing `AssetCache` and `GpuResourceCache` are evolved, not duplicated.
- [ ] CPU assets survive context recreation; backend resources rebuild safely.
- [ ] Scene preload and dependency resolution are demonstrated.
- [ ] No backend-specific types leak into content APIs.

## Stage 20 — 2D Runtime Expansion
**Goal:** Extend the existing 2D engine without replacing its MAUI rendering foundation.

**Scope:** Camera2D/world-screen transforms; sprite batching/atlases/sheets; complete sprite animation timing and reverse playback; layers/order/parallax; tilemaps/tilesets; text/fonts; integrate physics and action input; preserve `GraphicsView`/`IDrawable`/`ICanvas` unless measured limitations justify change.

**DoD**
- [ ] Camera transforms and coordinate conversion are tested.
- [ ] Sprite atlas/batch path reduces avoidable draw overhead.
- [ ] Sprite animation modes/timing are fully tested.
- [ ] Tilemaps support practical runtime data/loading.
- [ ] Layering, parallax and text are demonstrated.
- [ ] A 2D sample combines input, physics, UI and scene lifecycle.
- [ ] Existing public API compatibility is preserved or breaking changes are versioned.

## Stage 21 — 3D Rendering Expansion
**Goal:** Extend the renderer for complex scenes and materials.

**Scope:** Frustum culling; instancing/batching; LOD; PBR metallic/roughness materials; normal mapping/texture channels; environment/sky rendering; shadow mapping; render passes/post-processing; profile-driven GPU resource and pipeline improvements. Native implementation remains in backend projects.

**DoD**
- [ ] Runtime contracts expose capabilities without backend APIs.
- [ ] Each supported backend implements features or reports capability limits.
- [ ] Frustum culling is tested against camera/scene bounds.
- [ ] Instancing/LOD are measured with representative scenes.
- [ ] PBR/environment/shadows render on documented target profiles.
- [ ] Post-processing handles resize and context loss.
- [ ] Static and skeletal samples remain regression-clean.

## Stage 22 — Animation Runtime Expansion
**Goal:** Extend Stage 11 skeletal animation rather than replacing it.

**Scope:** Blending/cross-fade; animation state machines/transitions; layers/masks; root motion; events/markers; playback synchronization; retargeting only after source skeleton semantics are defined. CPU evaluation/data remain backend-neutral; GPU skinning remains backend-owned.

**DoD**
- [ ] Existing `Skeleton3D`, `SkinningData`, `AnimationClip3D` and `AnimationEvaluator` are reused.
- [ ] Blending and state transitions are deterministic and tested.
- [ ] Root-motion/event coordinate and time semantics are documented.
- [ ] GPU skinning survives context/device recreation.
- [ ] A sample demonstrates blending and a state machine across supported targets.

## Stage 23 — Diagnostics and Profiling
**Goal:** Expand render metrics into engine-wide diagnostics.

**Scope:** Frame/update/fixed-update/render timing; CPU scopes/markers; scene/object and resource counts; asset cache/load/upload metrics; neutral snapshots/event streams; configurable debug overlays/log sinks; backend GPU counters behind capability interfaces; exportable captures.

**DoD**
- [ ] Metrics document units, sampling and thread-safety.
- [ ] Instrumentation can be configured with bounded overhead.
- [ ] Runtime/backend metrics remain separated.
- [ ] A sample demonstrates live diagnostics and capture export.
- [ ] Aggregation and lifecycle are tested.

## Stage 24 — Persistence and Save/Load
**Goal:** Persist explicit game state without coupling runtime to a storage provider or editor serialization.

**Scope:** Versioned save metadata/payloads; opt-in game-state DTOs; async storage abstraction; platform storage providers; atomic writes/corruption handling/migrations. Do not serialize arbitrary runtime graphs or native/backend handles.

**DoD**
- [ ] Games save/load versioned state through a stable API.
- [ ] Storage is replaceable and platform-aware.
- [ ] Atomicity, corruption, missing saves and migration are tested.
- [ ] No GPU/native resource is serialized.
- [ ] A sample demonstrates save/load across restarts.

## Stage 25 — Navigation and Pathfinding
**Goal:** Provide reusable gameplay navigation.

**Scope:** Grid navigation; A* or another documented algorithm; configurable cost/heuristic; 2D/3D coordinate adapters; dynamic obstacle invalidation; async/cancellable requests; defer navmesh until a concrete requirement exists.

**DoD**
- [ ] Navigation is independent of render/physics backends.
- [ ] Deterministic pathfinding and edge cases are unit-tested.
- [ ] 2D grid navigation is demonstrated.
- [ ] 3D integration is demonstrated or explicitly deferred.
- [ ] Dynamic updates and cancellation are bounded.

## Stage 26 — Networking Runtime
**Goal:** Provide networking primitives without imposing a single game protocol.

**Scope:** Transport abstraction/lifecycle; client/server sessions; framing/serialization; reliability/ordering/channel semantics; timeout/cancellation/reconnect; security/encryption requirements; optional authoritative replication primitives; evaluate maintained libraries.

**DoD**
- [ ] Public API is transport-neutral.
- [ ] Connection lifecycle, framing and cancellation are tested.
- [ ] No insecure transport defaults or embedded credentials.
- [ ] A local two-instance sample demonstrates message exchange.
- [ ] Platform support and limitations are documented.

## Stage 27 — Localization
**Goal:** Support localized game text and culture-aware formatting.

**Scope:** Culture selection/fallback; resource/catalog abstraction; localized strings/formatting; runtime culture switching; pluralization; font/glyph coverage and runtime UI integration.

**DoD**
- [ ] Game code resolves localized resources through a stable API.
- [ ] Fallback/missing-key behavior is deterministic and tested.
- [ ] Runtime culture switching updates UI content.
- [ ] A sample demonstrates at least two cultures and documents font coverage.

## Stage 28 — Particle and Effects Runtime
**Goal:** Add reusable 2D/3D visual effects.

**Scope:** Emitter/system lifecycle; CPU simulation and bounded pooling; 2D sprite and 3D billboard/world particles; emission shapes, lifetime, velocity, size, color and curves; deterministic seeds; optional GPU simulation only behind neutral capabilities and backend implementations.

**DoD**
- [ ] Seeded particle simulation is deterministic.
- [ ] Lifecycle, pooling and bounds are tested.
- [ ] 2D and 3D rendering paths are demonstrated.
- [ ] GPU-specific paths remain isolated in backend projects.
- [ ] Diagnostics report particle counts and costs.

## Phase 2 completion criteria

The runtime has coherent lifecycle/timing/scene/object APIs; core gameplay services (input, audio, physics and UI) are programmatically usable; content, persistence, diagnostics, navigation/network/localization have tested implementations or explicit scope decisions; 2D and 3D samples demonstrate integrated gameplay; supported targets have native execution evidence; project/backend boundaries remain intact; and no editor is required.
