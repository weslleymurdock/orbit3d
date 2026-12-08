> **Mandatory architecture rules:** Preserve the existing project layout when adding projects: reusable engine/runtime libraries and their unit tests under `engine/`; runnable samples/games and each sample's independent UI automation under `games/2D/` or `games/3D/`. Keep `Orbit.Engine` (2D), `Orbit.Input`, `Orbit3D.Engine` (backend-neutral 3D runtime/contracts), and each `Orbit3D.Graphics.<Backend>` implementation in their existing responsibilities. Runtime projects MUST NOT reference Silk.NET or any current/future graphics backend SDK; all native API calls, surface handlers, context management, shaders and GPU resource implementations belong in the matching backend project. Backends implement runtime contracts; runtime never references a backend. See [root AGENTS.md](../AGENTS.md).

# Orbit3D Architecture

## Layers
1. Game/runtime model — scenes, objects, transforms, cameras and lights.
2. Asset pipeline — import and conversion to Orbit-owned data.
3. Graphics abstraction — backend-neutral GPU resources and render operations.
4. Platform backend — OpenGL/Metal/Direct3D/Vulkan or another selected implementation.

## Existing 2D path
`GameSceneView -> GraphicsView -> IDrawable -> ICanvas`

This remains the 2D path.

## Target 3D path
`GameSceneView3D -> GraphicsSurface -> IRenderDevice -> IRenderer3D -> GPU backend`

The scene/runtime must not know which graphics API is active.

## Stage 04 backend split
The concrete backend lives in a dedicated project: `Orbit3D.Graphics.Silk`. It depends on `Orbit3D.Engine` and on the stable `Silk.NET` package line, but the runtime-facing engine contracts stay free of `Silk.NET.*` types. The surface/view abstractions are intentionally lightweight so they can be exercised in unit tests without a live MAUI window host.

## Stage 05 status
`Orbit3D.Graphics.Silk` issues OpenGL commands for resource upload, shader creation, frame clear, pipeline state, uniforms and indexed draws using a current platform-owned `SilkGraphicsContext`. `SilkGraphicsSurface` has an Android `GLSurfaceView` handler that owns an OpenGL ES 3 context and uses the platform's automatic frame presentation. Context validity is compared by the native EGL context handle, not the JNI wrapper handle. `UseSilkGraphics()` registers `UseOrbit3DEngine()`, which registers the Assimp importer and loads Android native libraries in `OnCreate` in dependency order. The sample imports `Resources/Raw/poly.obj` once, then uploads and draws its tetrahedron meshes. The Android path is visually validated on physical device M1908C3JGG: the tetrahedron is visible, a frame submits one indexed draw with 12 indices, and OpenGL reports no error. Other MAUI targets still have no native handler. `GameSceneView3D.GraphicsSurface` remains backend-neutral metadata.

## Stage 07 Windows surface
Windows uses the same `SilkGraphicsSurface`, `SilkRenderDevice`, and `SilkRenderer3D` runtime. Its MAUI handler creates an owned, non-activating native popup aligned over the WinUI view because a child HWND is occluded by the WinUI desktop composition surface. The popup uses a window class with a private device context, owns a double-buffered WGL OpenGL 3.3 core context, and presents with `SwapBuffers`. Bounds are mapped from the MAUI view through the host client area to screen pixels, with DPI scaling; hit-testing passes through to preserve MAUI input. Unload destroys the popup and context after reporting context loss with the context current. The Engine has no Silk, WGL, Win32, or WinUI dependency.

## Stage 08 iOS surface
iOS uses `SilkGraphicsSurface`, `SilkRenderDevice`, and `SilkRenderer3D` backed by `Silk.NET.OpenGLES` (OpenGL ES 3.0). Its MAUI handler (`SilkGraphicsSurfaceHandler`) creates a native `UIView` (`SilkIosSurfaceView`) backed by `CAEAGLLayer` (`Opaque = true`, `RGBA8`, `RetainedBacking = false`) and an `EAGLContext` (`EAGLRenderingAPI.OpenGLES3`) driven by `CADisplayLink`. Because iOS `CAEAGLLayer` renders into an application-generated framebuffer object rather than framebuffer `0`, `SilkGraphicsContext.DefaultFramebuffer` stores the layer FBO handle (with attached `ColorAttachment0` and `DepthComponent24` renderbuffers) and `SilkRenderer3D`/`SilkRenderDevice` bind `DefaultFramebuffer` for on-screen rendering and post-render-target restoration. UIKit lifecycle events (`OnResignActivation`, `DidEnterBackground`, `WillEnterForeground`, `OnActivated`) pause rendering, release context-bound GPU resources while the `EAGLContext` is current on backgrounding, and recreate the context/renderbuffers on foreground resume. Public `Orbit3D.Engine` contracts remain free of `UIKit`, `CoreAnimation`, `OpenGLES`, or `Silk.NET` types.

## Stage 09 Mac Catalyst surface
Mac Catalyst reuses `SilkGraphicsSurface`, `SilkRenderDevice`, and `SilkRenderer3D` with desktop OpenGL (`isOpenGles: false`, `#version 330 core` shaders). Because Mac Catalyst (`macabi`) omits `OpenGLES.framework` / `EAGLContext` at runtime and does not expose AppKit's `NSOpenGLContext` or `CAOpenGLLayer` in `Microsoft.MacCatalyst.dll`, `SilkMacSurfaceView` (`UIView`) registers an Objective-C `CAOpenGLLayer` subclass (`OrbitSilkOpenGLLayer`) at runtime via `libobjc.dylib` and loads desktop OpenGL/CGL symbols from `/System/Library/Frameworks/OpenGL.framework/OpenGL`. `copyCGLPixelFormatForDisplayMask:` requests a hardware-accelerated, double-buffered CGL OpenGL 4.1 core-profile pixel format (`kCGLOGLPVersion_GL4_Core`, 24-bit color, 8-bit alpha, 24-bit depth). `CADisplayLink` invalidates the layer on the main run loop (`SetNeedsDisplay`), and `drawInCGLContext:pixelFormat:forLayerTime:displayTime:` adopts the compositor-supplied CGL context via `SilkNativeContextLifetime`, queries `GL_FRAMEBUFFER_BINDING` and `GL_VIEWPORT` to update `SilkGraphicsContext.DefaultFramebuffer` and surface dimensions, executes `RenderFrame`, and flushes before Core Animation presents the layer. Surface suspension/release activates the retained CGL context via `CGLSetCurrentContext` before raising `ContextLost`, ensuring deterministic GPU resource deletion. Public `Orbit3D.Engine` contracts remain free of Mac Catalyst, Objective-C, CGL, or `Silk.NET` types.

## Dependency direction
Game code -> Orbit.Engine (2D) / Orbit3D.Engine (3D).
Orbit3D.Engine -> Orbit.Engine (Orbit3D.Engine owns the 3D functionality and Orbit.Engine must not become coupled to 3D).
Asset import -> Assimp.MAUI -> Orbit-owned asset/model types.
Platform backend -> renderer abstractions -> native graphics API.

Never reverse these dependencies.

## Math
Use `System.Numerics` where practical.
- Coordinate system: Right-handed (Y is up)
- Handedness: Right-handed
- Units: Meters (standard convention)
- Matrix convention: Row-major (as per `System.Numerics`), multiplication order is Vector * Matrix
- Camera forward direction: -Z (negative Z)
- Front-face convention: Counter-clockwise (CCW)
- Depth range: Platform dependent (handled by renderer backend)

## 2D/3D coexistence
Do not replace the 2D renderer. Introduce 3D-specific runtime types where semantics differ. Future composition may combine 2D overlays and 3D rendering.

## Stage 12 unified game runtime and lifecycle

### Project placement rationale
The unified programmatic game runtime is split cleanly along the existing dependency direction (`Orbit3D.Engine -> Orbit.Engine`, with `Orbit.Engine` independent of `Orbit3D.Engine`, `Assimp.MAUI`, and all graphics backends):

1. **Dimension-neutral core runtime & 2D host (`Orbit.Engine`)**:
   - `Game`, `IGameHost`, `GameHost`, `GameRuntimeOptions`, `GameLifecycleState`, `GameTime`, `IGameClock` (`SystemGameClock`), `IGameUpdateScheduler` (`DispatcherGameUpdateScheduler`, `PeriodicTimerGameUpdateScheduler`, `ManualGameUpdateScheduler`), and `IGameApplicationLifecycle` (`GameApplicationLifecycle`).
   - Optional 2D integration: `IGameSurface2D` (implemented by `GameSceneView`), `SceneGame2D`, `IFixedUpdate`, and `IGameTimeUpdate`.
   - Why `Orbit.Engine`: 2D-only games (such as `games/2D/Platformer`) consume `Game`, `GameHost`, and `GameTime` without referencing `Orbit3D.Engine`, `Assimp.MAUI`, or any 3D renderer. Existing `IGameSceneManager` / `GameSceneManager` / `GameState` APIs remain backward-compatible and now use the monotonic `IGameClock` with generation-guarded update scheduling.
2. **Backend-neutral 3D surface coordination (`Orbit3D.Engine`)**:
   - `IGraphicsRenderSurface`, `GameRenderHost3D`, `Game3D`, and `MeshBufferUploader`, plus `IRenderer3D.Metrics`.
   - Why `Orbit3D.Engine`: 3D-only games subclass `Game3D` (or compose `Game` + `GameRenderHost3D`) without creating a `GameScene`, `GameSceneView`, or `ICanvas`. Mixed 2D/3D games coordinate both an `IGameSurface2D` and a `GameRenderHost3D` under one `GameHost` and one `GameTime`.
3. **Concrete Silk surface adapter (`Orbit3D.Graphics.Silk`)**:
   - `SilkGraphicsRenderSurface` (`surface.CreateRenderSurface()`) adapts `SilkGraphicsSurface` (`ContextCreated`, `ContextLost`, `SurfaceResized`, `RenderFrame`) to `IGraphicsRenderSurface` at the application composition boundary. Neither `Orbit.Engine` nor `Orbit3D.Engine` references `Silk.NET`.

### Deterministic lifecycle model
`GameLifecycleState` defines explicit phases distinct from the legacy 2D level-outcome enum `GameState`:
`Uninitialized -> Initializing -> Initialized -> Loading -> Ready -> Running <-> Paused -> Stopping -> Stopped -> Disposed`

- `InitializeAsync(CancellationToken)`: transitions `Uninitialized -> Initializing -> Initialized` (idempotent when already `Initialized`; rolls back to `Uninitialized` and runs shutdown cleanup on failure or cancellation).
- `LoadAsync(CancellationToken)`: transitions `Initialized -> Loading -> Ready` (idempotent when already `Ready`; rolls back to `Initialized` and runs unload cleanup on failure or cancellation).
- `Start()` / `StartAsync(CancellationToken)`: transitions `Ready` (or non-shut-down `Stopped`) to `Running`, anchors the monotonic clock baseline, and activates `IGameUpdateScheduler`.
- `Pause()` / `Resume()`: halts and restarts gameplay scheduling without accumulating paused wall-clock duration.
- `Stop()`: halts scheduling through `Stopping -> Stopped` while keeping loaded content available for restart.
- `ShutdownAsync(CancellationToken)`: stops scheduling, waits for any in-flight update or render callback on external threads to complete, unloads content, and marks `IsShutDown = true` in `Stopped`.
- `Dispose()` / `DisposeAsync()`: idempotently releases all owned resources and transitions to `Disposed`.

### Timing, update, and rendering separation
- **Monotonic `GameTime`**: `SystemGameClock` uses `Stopwatch` timestamps (`TimeSpan` units; `DateTime.UtcNow` is never used). `GameTime` is an allocation-free `readonly record struct` exposing `TotalGameTime`, `ElapsedGameTime`, `IsFixedTimeStep`, `IsRunningSlowly`, `FrameCount`, `FixedUpdateCount`, and `Alpha` (`[0, 1]` fixed-step interpolation remainder).
- **Fixed and variable updates (`IGameHost.Step()`)**: Negative raw deltas are clamped to `TimeSpan.Zero`; long interruptions exceeding `MaxElapsedTime` (default `250 ms`) are clamped and flag `IsRunningSlowly = true`. Fixed updates accumulate clamped elapsed time and execute `0..MaxFixedUpdatesPerFrame` (default `5`) deterministic steps of `FixedTimeStep` (default `1/60 s`) **before** variable `Update(GameTime)`. When `MaxFixedUpdatesPerFrame` is reached, excess accumulated time is dropped to prevent a spiral of death.
- **Independent rendering & threading (`IGameHost.Render()`)**: Gameplay updates (`Step()`) never invoke GPU commands and rendering (`Render()`) never forces gameplay updates. `GameHost` serializes synchronous `FixedUpdate`/`Update` steps against `Render` callbacks via an internal execution gate so multi-threaded backends (such as Android `GLSurfaceView`'s `GLThread` running alongside UI-thread `DispatcherGameUpdateScheduler` ticks) never race on shared scene or bone-palette state, while all GPU calls execute strictly on the backend's valid graphics context thread. When `RenderWhenPaused` is `true` (default), native surfaces can continue redrawing the current scene during `Paused` (for example on resize or camera orbit) while gameplay time remains frozen.
- **MAUI lifecycle coordination**: `UseOrbitEngine()` (also invoked by `UseOrbit3DEngine()` and `UseSilkGraphics()`) registers `IGameApplicationLifecycle` idempotently. Platform suspension (`OnPause` on Android, `OnResignActivation`/`DidEnterBackground`/`SceneDidDisconnect` on Apple, hidden window visibility on Windows) pauses running hosts and re-anchors the clock upon resume so resuming never produces an elapsed-time spike, while preserving user-initiated pauses across app background/foreground cycles.

## Ownership
CPU asset data and GPU resources have separate lifetimes. Renderer/device owns device-dependent resources. Scene/model references must not accidentally own global resources.

## Stage 13 scene, game-object, and component runtime

### Shared contracts and 2D/3D spatial separation
Stage 13 extends the Stage 12 `GameHost` execution model without introducing an ECS framework, a second game loop, or a cross-dimensional scene graph:

- **Dimension-neutral contracts (`Orbit.Engine`)**:
  - `SceneLifecycleState`, `SceneLifecycleStateChangedEventArgs`, and `ISceneLifecycle` define explicit scene lifecycle phases shared by 2D `GameScene` (`IGameScene`) and 3D `Scene3D`.
  - `SceneTransitionMode`, `SceneTransitionOptions`, `SceneChangedEventArgs<TScene>`, and `ISceneManager<TScene>` define deterministic immediate and deferred scene replacement contracts shared by 2D `GameSceneManager` (`IGameSceneManager`) and 3D `SceneManager3D`.
  - `IComponentHost`, `IGameComponent`, `GameComponent`, and `GameComponent<TOwner>` provide composable, single-owner behaviors attachable to both 2D `GameObject` and 3D `Node3D`.
- **Independent 2D and 3D spatial models**:
  - 2D retains `GameScene -> GameObjectContainer -> GameObject -> IDrawable -> ICanvas` (`RectF Bounds`).
  - 3D retains `Scene3D -> RootNode (Node3D) -> Transform3D / Model3D -> RenderQueue3D -> IRenderer3D`. `Node3D` does **not** inherit from `GameObject`, and `Orbit.Engine` has zero references to `Orbit3D.Engine`, `Assimp.MAUI`, or any graphics backend.
- **Mixed 2D/3D coordination**:
  - Mixed applications run under one `GameHost` and observe the exact same monotonic `GameTime`, coordinating a 3D world via `SceneManager3D` (`GameRenderHost3D` / `IGraphicsRenderSurface`) alongside a 2D HUD/overlay via `GameSceneManager` (`IGameSurface2D`).

### Explicit scene lifecycle (`SceneLifecycleState`)
Scenes progress deterministically through:
`Created -> Initializing -> Initialized -> Loading -> Loaded -> Activating -> Active <-> Deactivating / Inactive -> Unloading -> Unloaded -> Disposed`

- `Initialize()` (synchronous): executes one-time scene and attached-object initialization (`Created -> Initializing -> Initialized`). Idempotent once initialized; rolls back to `Created` and cleans up partial objects on failure.
- `LoadAsync(CancellationToken)` (asynchronous): loads scene assets and content (`Initialized -> Loading -> Loaded`). Supports cancellation; rolls back to `Initialized` and invokes unload cleanup if loading fails or is cancelled.
- `Activate()` / `Deactivate()` (synchronous): transitions between `Loaded`/`Inactive` and `Active`. Deactivation (`Active -> Deactivating -> Inactive`) halts updates and render participation while preserving the scene hierarchy in memory so it can be re-activated without re-initializing or reloading.
- `Unload()` (synchronous): valid from `Loaded` or `Inactive` (an `Active` scene must be deactivated first). Flushes deferred destructions, destroys scene-owned objects/components, releases scene-owned references, and transitions to `Unloaded`.
- `Dispose()` (synchronous, idempotent): safely deactivates (if `Active`), unloads (if `Loaded`/`Inactive`), releases owned objects/components, and transitions to `Disposed`.

### Scene managers and transition semantics
`GameSceneManager` (2D) and `SceneManager3D` (3D) manage scene registration (by key, `Type`, or factory), per-scene `IServiceScope` lifetimes, activation/deactivation, unloading, and replacement:

- **Safe replacement ordering**: During a transition, the replacement scene is resolved in its own `IServiceScope`, initialized (`Initialize()`), and loaded (`LoadAsync`) **before** the currently active scene is deactivated or unloaded. If replacement resolution, initialization, or loading fails or is cancelled, the candidate scene and its scope are disposed and the previous active scene and scope remain intact.
- **Immediate vs. deferred transitions**:
  - `SceneTransitionMode.Immediate`: executes asynchronously right away and rejects overlapping concurrent immediate transitions with `InvalidOperationException`.
  - `SceneTransitionMode.Deferred` (`RequestTransition(...)`): queues the request for execution at the post-update safe boundary (`ExecutePendingTransitionsAsync` / `SceneGame2D.Update` / `Game3D.Update`). Repeated deferred requests before the boundary deterministically supersede earlier unstarted pending requests.
  - Setting `SceneTransitionOptions.UnloadPreviousScene = false` deactivates the outgoing scene to `SceneLifecycleState.Inactive` without unloading or disposing it, allowing fast re-activation later.

### Object lifecycle, components, participation flags, and deferred destruction
- **Distinct object operations**:
  - **Remove** (`container.Remove(obj)` / `parentNode.RemoveChild(child)` / `SetParent(null)`): deactivates and detaches the object from its parent and scene without destroying or disposing it; re-attaching preserves once-only `IsInitialized`.
  - **Deactivate** (`IsActive = false`): keeps parent/scene ownership intact while suppressing gameplay updates and rendering for the object and its entire descendant subtree.
  - **Destroy** (`obj.Destroy()` / `node.Destroy()` / `component.Destroy()`): marks the target (and descendants/components) `IsPendingDestruction = true` immediately—suppressing all subsequent callbacks and rendering even within the same iteration pass—and completes bottom-up destruction and disposal at the scene's safe boundary.
  - **Dispose** (`Dispose()`): deterministic, idempotent resource release. Shared external assets (`Model3D`, `Mesh3D`, `Material3D`, `Texture2D`, `IImage`, and backend GPU caches) are **never** disposed by `GameObject` or `Node3D` destruction; `Model3D.CreateInstanceHierarchy()` clones runtime `Node3D` trees from cached asset templates so scene unloading never mutates cached `Model3D.RootNode` hierarchies.
- **Non-overlapping participation properties**:
  - `IsActive` (on `ISceneLifecycle`, `GameObject`, `Node3D`): controls lifecycle and subtree runtime participation (`IsActiveInHierarchy` / `IsEffectivelyActive`).
  - `IsEnabled` (on `IGameComponent`): controls whether an individual attached component participates in `FixedUpdate` and `Update` without affecting sibling components or the owning object.
  - `IsVisible` (on `GameObject` and `Node3D`): controls visual rendering only; invisible active objects continue executing `FixedUpdate` and `Update`.
- **Deterministic execution sequence per `GameHost.Step()`**:
  1. `0..MaxFixedUpdatesPerFrame` fixed steps: `Scene.OnFixedUpdate` -> depth-first pre-order active objects/nodes (`Components[0..m-1].FixedUpdate` -> `Object/Node.OnFixedUpdate` -> children) -> `ProcessPendingDestructions()`.
  2. Variable update step: `Scene.OnUpdate` -> depth-first pre-order active objects/nodes (`Components[0..m-1].Update` -> `Object/Node.OnUpdate` / `Update(double)` -> children) -> `ProcessPendingDestructions()`.
  3. Post-update safe boundary: execute any queued deferred scene transition.
  4. Independent draw/render pass: 2D `GameSceneView` redraw invalidation or 3D `Scene3D.BuildRenderQueue` on the native graphics context thread.

## Editor boundary
0.1-rc1 is runtime-only. Do not introduce editor, inspector or editor serialization assumptions.
