> **Architecture rule:** Runtime performance work must preserve the runtime/backend boundary. Do not add Silk.NET or future backend SDK references to `Orbit.Engine`, `Orbit3D.Engine` or gameplay code. Backend-specific optimizations remain in `Orbit3D.Graphics.<Backend>`; expose neutral capabilities/metrics to runtime. Follow the mandatory project layout in [AGENTS.md](../AGENTS.md).

# 3D Performance Rules

## Target data path
`Assimp import (once) -> Orbit CPU asset (cached) -> GPU upload (once/change) -> GPU rendering (many frames)`

## Forbidden hot-path work
Do not perform per frame Assimp traversal, native property access for every vertex, vertex/index marshaling, texture decoding, GPU resource creation, GPU readback or repeated shader compilation.

## Resource strategy
Upload immutable meshes once. Decode/upload textures once. Cache resources by asset/device. If a device is recreated, recreate device-dependent resources from CPU-side data or a reloadable cache.

## Stage 04 implementation notes
The concrete backend keeps the lifetime model explicit:
- device owns resources;
- resources are created once and reused across frames;
- shader compilation and mesh uploads are not performed per frame;
- the renderer validates ownership and disposal before draw calls.
This avoids the common Stage 04 bug where a backend leaks or recreates GPU resources during normal render loops.

## Stage 05 status
The Silk path uploads buffers/textures and compiles programs at resource creation, then reuses their handles in `DrawIndexed`. `SilkMeshBuffers.Create` interleaves available position/normal/UV/tangent attributes, validates indices once, and uploads the mesh once. Uniform lookup and render-state application currently happen per draw and can be cached after profiling. On context loss, old handles are abandoned instead of deleted through a different context; applications must recreate buffers/programs from CPU-side assets. Automatic cache/re-upload is not integrated. `Texture2D` currently lacks dimensions and pixel format, so its raw `Data` cannot yet be uploaded from a material reference without adding that asset metadata.

## Scene performance
Start with hierarchical transforms, frustum culling, a simple render queue and stable resource bindings. Add batching or instancing only when measurements justify it.

## Allocation policy
Avoid allocations in Update/Render. Prefer reusable collections and preallocated resource descriptions.

## Instrumentation
Track frame time, FPS, draw calls, triangles, visible objects and GPU resource counts.

## Validation
Benchmark representative assets and object counts, recording platform/device/configuration. Avoid conclusions from a trivial sample alone.

## Stage 06 runtime notes
The runtime path keeps CPU asset caches and GPU caches separate. A `GpuResourceCache` is bound to the active `IRenderDevice`, invalidates stale entries when the graphics context changes, and rebuilds buffers/textures lazily from the original `Mesh3D` and `Texture2D` data instead of reusing handles from a lost context. Per-frame metrics are derived from the actual `DrawIndexed` calls that reach the backend so that skipped or invalid queue items do not inflate `DrawCalls` or `RenderedItems`.

## Stage 07 Windows lifecycle
The Windows WGL context is created and used on the WinUI UI thread. The surface obtains actual pixel dimensions from its native child HWND after layout/DPI changes and stops submitting frames while hidden. On unload, context loss is signaled while WGL is still current so the sample can dispose its GPU cache and device-owned pipeline resources deterministically; a recreated context rebuilds GPU data from retained CPU-side model and texture data.

## Stage 12 unified game loop and frame pacing
- **Monotonic zero-allocation timing**: `SystemGameClock` uses `Stopwatch.GetTimestamp()` / `Stopwatch.GetElapsedTime(...)`, and `GameTime` is an immutable value type (`readonly record struct`), avoiding per-frame heap allocations and wall-clock jumps.
- **No busy-waiting or overlapping ticks**: `DispatcherGameUpdateScheduler` reuses a single `IDispatcherTimer` with a preallocated tick delegate, `PeriodicTimerGameUpdateScheduler` awaits `PeriodicTimer.WaitForNextTickAsync` asynchronously without spin loops, and `GameHost.Step()` guards execution with an atomic non-reentrant flag (`Interlocked.CompareExchange`) so slow frames never cause overlapping gameplay updates.
- **Spiral-of-death protection**: Raw frame deltas are clamped to `GameRuntimeOptions.MaxElapsedTime` (default `250 ms`), and fixed-step catch-up iterations are bounded to `GameRuntimeOptions.MaxFixedUpdatesPerFrame` (default `5`). When the catch-up cap is reached, `GameTime.IsRunningSlowly` is set and excess accumulated fixed time is discarded rather than carried indefinitely into subsequent frames.
- **Native swapchain presentation respected**: For accelerated 3D surfaces (`SilkGraphicsSurface`), the native platform surface (`GLSurfaceView` on Android, `CADisplayLink` on iOS/Mac Catalyst, `CompositionTarget.Rendering` on Windows) continues to own vsync and presentation timing; `GameHost` never replaces native surface callbacks with a generic timer and never performs asset import or shader compilation in `FixedUpdate`/`Update`.

## Stage 13 scene, hierarchy, and component traversal performance
- **Lazy component lists and cached immutable snapshots**: `ComponentHostCore` allocates no `List<IGameComponent>` on objects or `Node3D` instances that have zero attached components (such as the 240 bone/hierarchy nodes in `Idle.fbx` or static 2D tiles), returning `Array.Empty<IGameComponent>()`. Both `GameObjectContainer`, `Node3D`, and `ComponentHostCore` cache their `T[]` traversal snapshots and invalidate them only when children or components are added or removed, eliminating per-frame `.ToList()` allocations on steady-state frames while keeping iteration safe against mid-loop collection mutations.
- **Zero-LINQ hot paths and O(1) pass-token deduplication**: Scene, object, node, and component `FixedUpdate`, `Update`, and `BuildRenderQueue` loops use indexed `for` iteration without LINQ or per-frame reflection. Monotonic `long` update-pass tokens on `GameScene` and `Scene3D` prevent duplicate updates in O(1) when objects or nodes are reparented mid-frame.
- **Bounded deferred destruction queues**: Destruction requests mark subtrees `IsPendingDestruction = true` immediately so skipped objects incur no further callback work, and FIFO destruction queues are drained and cleared deterministically at the end of every fixed-update and variable-update pass.
