# Orbit3D Agent Instructions

## Project goal
Orbit3D is a programmatic cross-platform 2D/3D game runtime built on .NET MAUI. Preserve the existing 2D engine while evolving the backend-neutral 3D runtime. The project is runtime-only; do not introduce an editor.

## Mandatory project structure
Every new project MUST follow this repository structure and responsibility separation. Do not create ad-hoc project roots or combine unrelated responsibilities.

| Category | Required location / naming | Responsibility |
|---|---|---|
| 2D runtime | `engine/Orbit.Engine/` | Existing 2D runtime and MAUI 2D rendering path |
| Input | `engine/Orbit.Input/` | Reusable input contracts and platform integrations |
| 3D runtime | `engine/Orbit3D.Engine/` | Backend-neutral 3D runtime, scene, assets, animation and graphics contracts |
| Graphics backend | `engine/Orbit3D.Graphics.<Backend>/` | One isolated project per concrete graphics backend |
| Engine unit tests | `engine/<CorrespondingProject>.Tests/` | Tests for the matching reusable engine project |
| Game/sample apps | `games/2D/<Sample>/` or `games/3D/<Sample>/` | Runnable applications |
| Sample UI automation | `games/<dimension>/<Sample>.UITests/` | UI tests dedicated to exactly one sample |

Rules:
1. Reuse an existing project when the responsibility belongs there. Create a new project only for a distinct reusable subsystem, backend, test suite or sample.
2. Reusable libraries and unit tests belong under `engine/`; apps and their dedicated UI tests belong under `games/`.
3. Keep 2D and 3D ownership separate. `Orbit.Engine` MUST NOT depend on `Orbit3D.Engine`.
4. Keep each sample application and its UI automation independent from other samples.
5. Add projects to the appropriate existing solution and update architecture/development documentation when topology changes.
6. Do not introduce alternate project roots or a new top-level project directory without explicit approval.

## Mandatory runtime/backend separation
This boundary MUST be preserved for all new features, refactors and dependencies.

- Runtime concepts and public backend-neutral contracts belong in `Orbit3D.Engine`.
- Each concrete graphics backend belongs in its own `Orbit3D.Graphics.<Backend>` project and implements runtime contracts. The current backend is `Orbit3D.Graphics.Silk`.
- NEVER introduce Silk.NET references, namespaces, types or packages into `Orbit.Engine`, `Orbit3D.Engine` or backend-neutral gameplay/runtime code.
- Apply the same prohibition to every future backend SDK/library (OpenGL bindings, Metal, Direct3D, Vulkan, etc.). Runtime APIs must not expose backend-specific types.
- Native graphics calls, surface handlers, context management, shader compilation and GPU resource implementations belong in the matching backend project.
- Backends may reference runtime contracts; runtime projects must never reference backend projects. Never reverse this dependency.
- Samples may reference a backend only at the application composition/host boundary to register it. Gameplay, scenes, models and reusable systems must use runtime APIs.
- When native support is needed, extend a neutral runtime contract and implement it in relevant backend projects. Do not put backend-specific code or conditional compilation in runtime projects.

## Runtime/toolchain baseline
- .NET SDK `11.0.100` is pinned in `global.json` with `rollForward: disable`.
- MAUI is centrally managed in `Directory.Build.props` (`MauiVersion=11.0.10`).
- Preserve the existing `GraphicsView` / `IDrawable` / `ICanvas` 2D path.
- Do not arbitrarily change SDK, MAUI, target frameworks, package/workload pins or remove a target. Require a concrete incompatibility and document the reason.

## Native development and validation topology
| Platform | Workspace | Build, execution and UI tests |
|---|---|---|
| Windows | Local Windows VS Code / Antigravity | Local Windows |
| Android | Local Windows VS Code / Antigravity | Local Windows, physical device or emulator |
| iOS | Remote macOS workspace (VS Code Remote - SSH or direct SSH) | Remote macOS host |
| Mac Catalyst | Remote macOS workspace (VS Code Remote - SSH or direct SSH) | Remote macOS host |

Current documented Apple baseline: macOS `27.2`, Apple Silicon M4, .NET SDK `11.0.100`, Xcode `27.2`. Verify installed versions, workloads and simulator availability for each task. Execute Apple builds, simulator/app runs, and UI tests on the remote macOS host either via VS Code Remote - SSH or via direct Windows-to-macOS SSH synchronization and execution when configured (e.g., via `.env`, never committing credentials).

For cross-platform changes, implement/validate Windows and Android on Windows, then iOS and Mac Catalyst on the remote macOS host. Report evidence per platform. GitHub Actions is helper-only, never validation authority or a stage DoD requirement. Report unavailable targets as blocked/not executed.

## Architecture, assets and performance
- Keep Orbit-owned public types independent from Assimp and all backend SDKs.
- Use `System.Numerics` where practical.
- Preserve runtime model -> asset conversion -> graphics abstraction -> backend separation.
- Do not use `ICanvas` as the primary 3D rasterizer.
- Do not perform Assimp traversal, texture decoding, vertex marshaling or GPU resource creation in the frame hot path.
- GPU resources require explicit ownership, context/device affinity and disposal; CPU asset data and GPU resources have separate lifetimes.
- Read the actual Assimp.MAUI API before integration; convert native data to Orbit-owned data and release native resources at the boundary.
- Stage 11's required animation asset is `assets/Idle.fbx`; do not replace it with synthetic or unrelated content.
- Keep `AnimationSample` and its UI tests independent from `SilkTriangleSample` and its UI tests.
- Preserve existing public APIs/behavior unless a breaking change is explicitly approved.

## Code style
Follow repository conventions. Public APIs require XML documentation. Prefer focused types, explicit ownership, predictable lifecycle and async APIs. Avoid speculative abstractions and unrelated refactors.

## Validation
For every stage: inspect code and relevant docs/tests; build affected projects on native workspaces; run unit/integration tests; execute real apps and Appium UI tests on affected platforms; validate 2D regression when shared code changes; report evidence and blocked/not-executed targets; update docs and roadmap only when DoD is met. A build or CI pass alone does not prove runtime behavior.

## Git operations
Do not commit/push by default. Perform remote GitHub writes only when explicitly requested. Never force-push or rewrite shared history. If a remote operation fails, report the exact blocker without claiming success.
