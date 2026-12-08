using System.Numerics;
using Orbit.Engine;
using Orbit3D.Engine;
using Orbit3D.Engine.Graphics;

namespace AnimationSample;

/// <summary>
/// Immutable diagnostics snapshot captured from <see cref="AnimationGame"/> for UI presentation and automated validation.
/// </summary>
public readonly record struct AnimationGameDiagnostics
{
    public required string Phase { get; init; }
    public required string HostState { get; init; }
    public required string SceneState { get; init; }
    public required int AttachedComponents { get; init; }
    public required bool HasContext { get; init; }
    public required bool HasAssets { get; init; }
    public required int BoneCount { get; init; }
    public required int NodeCount { get; init; }
    public required int ClipCount { get; init; }
    public required string SelectedClipName { get; init; }
    public required string PlaybackState { get; init; }
    public required double CurrentTimeInSeconds { get; init; }
    public required double DurationInSeconds { get; init; }
    public required float PlaybackSpeed { get; init; }
    public required bool IsLooping { get; init; }
    public required uint PoseHash { get; init; }
    public required int DrawCalls { get; init; }
    public required int TriangleCount { get; init; }
    public required float FramesPerSecond { get; init; }
    public required long RenderedFrames { get; init; }
    public required long UpdateFrames { get; init; }
    public required long FixedUpdateSteps { get; init; }
    public required int ContextCreationCount { get; init; }
    public required int ContextLossCount { get; init; }
    public required int ViewportWidth { get; init; }
    public required int ViewportHeight { get; init; }
}

/// <summary>
/// Backend-neutral 3D skeletal animation game coordinated by <see cref="GameHost"/> and <see cref="SceneManager3D"/>.
/// Owns <see cref="Scene3D"/> lifecycle, <see cref="Node3D"/> hierarchy, asset loading, camera state,
/// and <see cref="SkeletalAnimationComponent"/> updates through <see cref="GameTime"/>
/// without referencing any concrete graphics backend SDK.
/// </summary>
public sealed class AnimationGame : Game3D
{
    public const string DefaultModelAssetName = "Idle.fbx";

    private static readonly AssetImportSettings DefaultImportSettings = new()
    {
        GenerateNormals = true,
        Triangulate = true,
        JoinIdenticalVertices = true,
        FlipUVs = true
    };

    private static readonly float[] SpeedPresets = [0.5f, 1.0f, 2.0f];

    private readonly IModelImporter modelImporter;
    private readonly IAssetCache assetCache;
    private readonly Func<string, CancellationToken, Task<byte[]>> assetReader;
    private readonly object stateSync = new();

    private Scene3D? scene;
    private Node3D? actorRootNode;
    private SkeletalAnimationComponent? animationComponent;
    private Model3D? loadedModel;
    private AnimationEvaluator? evaluator;
    private Light3D[] cachedLights = [];
    private IRenderPipeline? skinnedPipeline;
    private IRenderPipeline? staticPipeline;
    private RenderMetrics lastRenderMetrics;
    private bool hasRenderedCurrentContextFrame;
    private bool wasEvaluatorPlayingBeforeHostPause;

    private int speedPresetIndex = 1;
    private long updateFrameCount;
    private long fixedStepCount;

    private Vector3 cameraTarget = new(0f, 85f, 0f);
    private float cameraDistance = 260f;
    private float cameraYaw;
    private float cameraPitch = 0.1f;

    public AnimationGame(
        IModelImporter modelImporter,
        Func<string, CancellationToken, Task<byte[]>> assetReader,
        IAssetCache? assetCache = null)
    {
        ArgumentNullException.ThrowIfNull(modelImporter);
        ArgumentNullException.ThrowIfNull(assetReader);
        this.modelImporter = modelImporter;
        this.assetReader = assetReader;
        this.assetCache = assetCache ?? new ModelAssetCache();
    }

    /// <summary>
    /// Raised after a 3D frame completes rendering on the active graphics surface.
    /// </summary>
    public event Action<RenderMetrics, bool>? FrameRendered;

    /// <summary>
    /// Raised when graphics context state changes (created or lost).
    /// </summary>
    public event Action<bool>? GraphicsContextStateChanged;

    /// <summary>
    /// Gets the names of the loaded animation clips.
    /// </summary>
    public IReadOnlyList<string> ClipNames { get; private set; } = [];

    /// <inheritdoc />
    protected override Task OnInitializeAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        lock (stateSync)
        {
            speedPresetIndex = 1;
            cameraYaw = 0f;
            cameraPitch = 0.1f;
            updateFrameCount = 0;
            fixedStepCount = 0;
        }

        return Task.CompletedTask;
    }

    /// <inheritdoc />
    protected override async Task OnLoadAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var assetData = await assetReader(DefaultModelAssetName, cancellationToken).ConfigureAwait(false);

        var model = await Task.Run(() =>
        {
            cancellationToken.ThrowIfCancellationRequested();
            using var stream = new MemoryStream(assetData, writable: false);
            return assetCache.GetOrAdd(
                DefaultModelAssetName,
                () => modelImporter.Import(stream, "fbx"),
                DefaultImportSettings);
        }, cancellationToken).ConfigureAwait(false);

        if (model.Skeleton is null || model.Skeleton.BoneCount == 0)
            throw new InvalidOperationException("Imported FBX model does not contain a skeleton.");
        if (model.Animations.Count == 0)
            throw new InvalidOperationException("Imported FBX model does not contain any animation clips.");

        var palette = new[]
        {
            new Vector4(0.82f, 0.85f, 0.90f, 1.0f),
            new Vector4(0.25f, 0.22f, 0.20f, 1.0f),
            new Vector4(0.95f, 0.95f, 0.98f, 1.0f),
            new Vector4(0.75f, 0.35f, 0.35f, 1.0f)
        };
        for (var i = 0; i < model.Meshes.Count; i++)
        {
            var matIdx = model.Meshes[i].MaterialIndex;
            if (matIdx >= 0 && matIdx < model.Materials.Count)
                model.Materials[matIdx].BaseColor = palette[i % palette.Length];
        }

        ComputeModelBounds(model, out var center, out var radius);

        var animEvaluator = new AnimationEvaluator(model.Skeleton, model.Animations)
        {
            IsLooping = true,
            PlaybackSpeed = SpeedPresets[speedPresetIndex]
        };
        animEvaluator.Play();

        var animComponent = new SkeletalAnimationComponent(animEvaluator);
        var modelInstanceNode = model.CreateInstanceHierarchy();
        modelInstanceNode.Name = DefaultModelAssetName;
        modelInstanceNode.AddComponent(animComponent);

        var runtimeScene = new Scene3D { Name = "IdleAnimationScene" };
        modelInstanceNode.SetParent(runtimeScene.RootNode);
        runtimeScene.MainCamera = new Camera3D
        {
            FieldOfView = MathF.PI / 4f,
            NearClip = Math.Max(0.05f, radius * 0.01f),
            FarClip = Math.Max(500f, radius * 25f)
        };
        var keyLight = new Light3D
        {
            Type = LightType.Directional,
            Direction = Vector3.Normalize(new Vector3(-0.4f, -0.7f, -1.0f)),
            Color = Vector3.One,
            Intensity = 1.25f
        };
        runtimeScene.Lights.Add(keyLight);

        await SceneManager.TransitionToAsync(
            runtimeScene,
            new SceneTransitionOptions
            {
                Mode = SceneTransitionMode.Immediate,
                ActivateIncomingScene = State is GameLifecycleState.Running or GameLifecycleState.Paused,
                UnloadPreviousScene = true
            },
            cancellationToken).ConfigureAwait(false);

        var names = model.Animations.Select(static c => c.Name).ToArray();
        lock (stateSync)
        {
            loadedModel = model;
            scene = runtimeScene;
            actorRootNode = modelInstanceNode;
            animationComponent = animComponent;
            cachedLights = [keyLight];
            evaluator = animEvaluator;
            cameraTarget = center;
            cameraDistance = Math.Max(2.5f, radius * 2.4f);
            ClipNames = names;
        }
    }

    /// <inheritdoc />
    protected override void OnPaused()
    {
        lock (stateSync)
        {
            wasEvaluatorPlayingBeforeHostPause = evaluator?.State == AnimationPlaybackState.Playing;
            evaluator?.Pause();
        }
    }

    /// <inheritdoc />
    protected override void OnResumed()
    {
        lock (stateSync)
        {
            if (wasEvaluatorPlayingBeforeHostPause && evaluator?.State == AnimationPlaybackState.Paused)
            {
                evaluator.Resume();
            }

            wasEvaluatorPlayingBeforeHostPause = false;
        }
    }

    /// <inheritdoc />
    protected override async Task OnUnloadAsync(CancellationToken cancellationToken = default)
    {
        await base.OnUnloadAsync(cancellationToken).ConfigureAwait(false);
        lock (stateSync)
        {
            animationComponent = null;
            actorRootNode = null;
            evaluator = null;
            scene = null;
            loadedModel = null;
            cachedLights = [];
            ClipNames = [];
        }
    }

    /// <inheritdoc />
    protected override void FixedUpdate(GameTime gameTime)
    {
        lock (stateSync)
        {
            fixedStepCount++;
            base.FixedUpdate(gameTime);
        }
    }

    /// <inheritdoc />
    protected override void Update(GameTime gameTime)
    {
        lock (stateSync)
        {
            updateFrameCount++;
            base.Update(gameTime);
        }
    }

    /// <inheritdoc />
    protected override void OnGraphicsDeviceCreated(IRenderDevice device, IRenderer3D renderer)
    {
        lock (stateSync)
        {
            var skinnedShader = device.CreateShaderProgram(new ShaderProgramDescription(ShaderProgramKind.BasicLitSkinned, "SkinnedRuntimeShader"));
            skinnedPipeline = device.CreatePipeline(new RenderPipelineDescription(skinnedShader, cullMode: CullMode.Back));

            var staticShader = device.CreateShaderProgram(new ShaderProgramDescription(ShaderProgramKind.BasicLit, "StaticFallbackShader"));
            staticPipeline = device.CreatePipeline(new RenderPipelineDescription(staticShader, cullMode: CullMode.Back));

            renderer.SetPipeline(skinnedPipeline);
            hasRenderedCurrentContextFrame = false;
            lastRenderMetrics = default;
        }

        GraphicsContextStateChanged?.Invoke(true);
    }

    /// <inheritdoc />
    protected override void OnGraphicsDeviceLost()
    {
        lock (stateSync)
        {
            skinnedPipeline = null;
            staticPipeline = null;
            hasRenderedCurrentContextFrame = false;
            lastRenderMetrics = default;
        }

        GraphicsContextStateChanged?.Invoke(false);
    }

    /// <inheritdoc />
    protected override void OnRender3D(GameTime gameTime, IRenderDevice device, IRenderer3D renderer)
    {
        RenderMetrics metrics;
        bool isFirstFrameOnContext;

        lock (stateSync)
        {
            var width = SurfaceWidth;
            var height = SurfaceHeight;
            var activeScene = SceneManager.CurrentScene ?? scene;
            if (activeScene is null || skinnedPipeline is null || width <= 0 || height <= 0)
                return;

            var camera = activeScene.MainCamera;
            if (camera is not null)
            {
                camera.AspectRatio = width / (float)height;
                UpdateCameraTransformLocked(camera);
            }

            var queue = activeScene.BuildRenderQueue(camera, width, height);
            if (camera is not null)
            {
                renderer.SetCamera(camera.ViewMatrix, camera.ProjectionMatrix);
            }

            renderer.SetLights(cachedLights);
            if (evaluator is not null)
                renderer.SetBoneMatrices(evaluator.BoneMatrices);

            renderer.BeginFrame(new Vector4(0.06f, 0.08f, 0.12f, 1f));
            try
            {
                foreach (var item in queue)
                {
                    if (item.Mesh is null)
                        continue;

                    var meshResource = GpuResources.GetOrCreateMesh(item.Mesh, MeshBufferUploader.Create);
                    var useSkinned = item.Mesh.Skinning is not null;
                    renderer.SetPipeline(useSkinned ? skinnedPipeline : (staticPipeline ?? skinnedPipeline));
                    renderer.SetWorldMatrix(Matrix4x4.Identity);
                    renderer.BindMaterial(item.Material ?? new Material3D { BaseColor = new Vector4(0.85f, 0.88f, 0.95f, 1f) });
                    renderer.DrawIndexed(meshResource.VertexBuffer, meshResource.IndexBuffer, meshResource.IndexBuffer.Description.IndexCount);
                }
            }
            finally
            {
                renderer.EndFrame();
            }

            metrics = renderer.Metrics;
            lastRenderMetrics = metrics;
            isFirstFrameOnContext = !hasRenderedCurrentContextFrame && metrics.DrawCalls > 0;
            if (isFirstFrameOnContext)
                hasRenderedCurrentContextFrame = true;
        }

        FrameRendered?.Invoke(metrics, isFirstFrameOnContext);
    }

    public void DeactivateScene()
    {
        lock (stateSync)
        {
            SceneManager.DeactivateCurrentScene();
        }
    }

    public void ActivateScene()
    {
        lock (stateSync)
        {
            if (SceneManager.CurrentScene is { LifecycleState: SceneLifecycleState.Loaded or SceneLifecycleState.Inactive })
            {
                SceneManager.ActivateCurrentScene();
            }
        }
    }

    public void OrbitCamera(float yawDelta, float pitchDelta)
    {
        lock (stateSync)
        {
            cameraYaw -= yawDelta;
            cameraPitch = Math.Clamp(cameraPitch + pitchDelta, -1.2f, 1.2f);
        }
    }

    public void ZoomCamera(float scaleFactor)
    {
        lock (stateSync)
        {
            cameraDistance = Math.Clamp(cameraDistance * scaleFactor, 20f, 1000f);
        }
    }

    public void PlayClip()
    {
        if (Host is { State: GameLifecycleState.Paused })
        {
            lock (stateSync)
            {
                wasEvaluatorPlayingBeforeHostPause = true;
            }
            Host.Resume();
        }

        lock (stateSync)
        {
            if (SceneManager.CurrentScene is { LifecycleState: SceneLifecycleState.Loaded or SceneLifecycleState.Inactive })
            {
                SceneManager.ActivateCurrentScene();
            }

            evaluator?.Play();
        }
    }

    public void PauseClipAndHost()
    {
        if (Host is { State: GameLifecycleState.Running })
        {
            Host.Pause();
            return;
        }

        lock (stateSync)
        {
            evaluator?.Pause();
        }
    }

    public void ResumeClipAndHost()
    {
        lock (stateSync)
        {
            wasEvaluatorPlayingBeforeHostPause = true;
        }

        if (Host is { State: GameLifecycleState.Paused })
        {
            Host.Resume();
        }

        lock (stateSync)
        {
            evaluator?.Resume();
        }
    }

    public void StopClip()
    {
        lock (stateSync)
        {
            wasEvaluatorPlayingBeforeHostPause = false;
            evaluator?.Stop();
        }
    }

    public bool ToggleLooping()
    {
        lock (stateSync)
        {
            if (evaluator is null)
                return true;

            evaluator.IsLooping = !evaluator.IsLooping;
            return evaluator.IsLooping;
        }
    }

    public float CyclePlaybackSpeed()
    {
        lock (stateSync)
        {
            speedPresetIndex = (speedPresetIndex + 1) % SpeedPresets.Length;
            var speed = SpeedPresets[speedPresetIndex];
            if (evaluator is not null)
                evaluator.PlaybackSpeed = speed;
            return speed;
        }
    }

    public void SelectClip(int clipIndex)
    {
        lock (stateSync)
        {
            if (evaluator is not null && clipIndex >= 0 && clipIndex < evaluator.Clips.Count)
            {
                evaluator.SelectClip(clipIndex);
            }
        }
    }

    public AnimationGameDiagnostics CaptureDiagnostics(RenderMetrics? metricsOverride = null)
    {
        lock (stateSync)
        {
            var activeScene = SceneManager.CurrentScene ?? scene;
            var hasContext = HasActiveGraphicsContext;
            var hasAssets = loadedModel is not null;
            var frames = TotalRenderedFrames;
            var metrics = metricsOverride ?? lastRenderMetrics;
            var boneCount = loadedModel?.Skeleton?.BoneCount ?? 0;
            var nodeCount = loadedModel?.Skeleton?.Nodes.Count ?? 0;
            var clipCount = loadedModel?.Animations.Count ?? 0;
            var clipName = evaluator?.SelectedClip?.Name ?? "None";
            var playbackState = evaluator?.State.ToString() ?? "Stopped";
            var time = evaluator?.CurrentTimeInSeconds ?? 0.0;
            var duration = evaluator?.DurationInSeconds ?? 0.0;
            var speed = evaluator?.PlaybackSpeed ?? SpeedPresets[speedPresetIndex];
            var loop = evaluator?.IsLooping ?? true;
            var poseHash = evaluator is not null ? ComputePoseHash(evaluator.BoneMatrices) : 0u;
            var sceneState = activeScene?.LifecycleState.ToString() ?? "None";
            var componentCount = actorRootNode?.Components.Count ?? (animationComponent is not null ? 1 : 0);
            var phase = hasContext && hasAssets && hasRenderedCurrentContextFrame
                ? "Rendering"
                : (hasContext ? "ContextCreated" : (hasAssets ? "AssetsLoaded" : "Importing"));

            return new AnimationGameDiagnostics
            {
                Phase = phase,
                HostState = State.ToString(),
                SceneState = sceneState,
                AttachedComponents = componentCount,
                HasContext = hasContext,
                HasAssets = hasAssets,
                BoneCount = boneCount,
                NodeCount = nodeCount,
                ClipCount = clipCount,
                SelectedClipName = clipName,
                PlaybackState = playbackState,
                CurrentTimeInSeconds = time,
                DurationInSeconds = duration,
                PlaybackSpeed = speed,
                IsLooping = loop,
                PoseHash = poseHash,
                DrawCalls = metrics.DrawCalls,
                TriangleCount = metrics.TriangleCount,
                FramesPerSecond = metrics.FramesPerSecond,
                RenderedFrames = frames,
                UpdateFrames = updateFrameCount,
                FixedUpdateSteps = fixedStepCount,
                ContextCreationCount = ContextCreationCount,
                ContextLossCount = ContextLossCount,
                ViewportWidth = SurfaceWidth,
                ViewportHeight = SurfaceHeight
            };
        }
    }

    private void UpdateCameraTransformLocked(Camera3D camera)
    {
        var cosPitch = MathF.Cos(cameraPitch);
        var offset = new Vector3(
            MathF.Sin(cameraYaw) * cosPitch * cameraDistance,
            MathF.Sin(cameraPitch) * cameraDistance,
            MathF.Cos(cameraYaw) * cosPitch * cameraDistance);
        var eye = cameraTarget + offset;
        camera.Transform.Position = eye;
        var view = Matrix4x4.CreateLookAt(eye, cameraTarget, Vector3.UnitY);
        if (Matrix4x4.Invert(view, out var world))
            camera.Transform.Rotation = Quaternion.CreateFromRotationMatrix(world);
    }

    private static void ComputeModelBounds(Model3D model, out Vector3 center, out float radius)
    {
        var min = new Vector3(float.MaxValue);
        var max = new Vector3(float.MinValue);
        var hasVerts = false;
        foreach (var mesh in model.Meshes)
        {
            if (mesh.Positions is null)
                continue;
            foreach (var p in mesh.Positions)
            {
                min = Vector3.Min(min, p);
                max = Vector3.Max(max, p);
                hasVerts = true;
            }
        }

        if (!hasVerts)
        {
            center = Vector3.Zero;
            radius = 100f;
            return;
        }

        center = (min + max) * 0.5f;
        radius = Math.Max(1.0f, (max - min).Length() * 0.5f);
    }

    private static uint ComputePoseHash(ReadOnlySpan<Matrix4x4> matrices)
    {
        uint hash = 2166136261u;
        for (var i = 0; i < matrices.Length; i++)
        {
            var m = matrices[i];
            hash = (hash ^ (uint)Math.Round(m.M41 * 1000f)) * 16777619u;
            hash = (hash ^ (uint)Math.Round(m.M42 * 1000f)) * 16777619u;
            hash = (hash ^ (uint)Math.Round(m.M43 * 1000f)) * 16777619u;
            hash = (hash ^ (uint)Math.Round(m.M12 * 1000f)) * 16777619u;
        }

        return hash;
    }
}
