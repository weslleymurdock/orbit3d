using System.Numerics;
using Orbit.Engine;
using Orbit3D.Engine;
using Orbit3D.Engine.Graphics;

namespace Orbit3D.Engine.Tests;

public class UnifiedGameRuntime3DTests
{
    [Fact]
    public void ArchitectureBoundaries_RuntimeAssembliesDoNotReferenceGraphicsBackends()
    {
        var orbit2DRefs = typeof(Game).Assembly.GetReferencedAssemblies().Select(a => a.Name ?? string.Empty).ToArray();
        var orbit3DRefs = typeof(Scene3D).Assembly.GetReferencedAssemblies().Select(a => a.Name ?? string.Empty).ToArray();

        Assert.DoesNotContain(orbit2DRefs, n => n.Contains("Orbit3D", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(orbit2DRefs, n => n.Contains("Silk", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(orbit2DRefs, n => n.Contains("Assimp", StringComparison.OrdinalIgnoreCase));

        Assert.Contains(orbit3DRefs, n => string.Equals(n, "Orbit.Engine", StringComparison.Ordinal));
        Assert.DoesNotContain(orbit3DRefs, n => n.Contains("Silk", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(orbit3DRefs, n => n.Contains("OpenGL", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task Host3D_OperatesWithout2DRenderer_AndSeparatesGameplayUpdatesFromSurfaceRendering()
    {
        var clock = new ControllableClock();
        var scheduler = new ManualGameUpdateScheduler();
        var surface = new FakeGraphicsRenderSurface();
        using var game = new Test3DGame();
        using var host = new GameHost(
            game,
            new GameRuntimeOptions
            {
                FixedTimeStep = TimeSpan.FromMilliseconds(20),
                MaxFixedUpdatesPerFrame = 4,
                RenderWhenPaused = true
            },
            clock,
            scheduler);

        game.AttachRenderSurface(surface);
        await host.StartAsync();

        // Gameplay updates run even before a native 3D graphics context exists
        clock.Advance(TimeSpan.FromMilliseconds(45));
        Assert.True(scheduler.TriggerTick());
        Assert.Equal(2, game.FixedUpdateCalls);
        Assert.Equal(1, game.VariableUpdateCalls);
        Assert.Equal(0, game.TotalRenderedFrames);

        // Graphics context becomes current and surface resizes
        var device1 = new TestRenderDevice();
        var renderer1 = new TestRenderer3D(device1);
        surface.SimulateContextCreated(device1, renderer1);
        surface.SimulateResize(1280, 720);

        Assert.True(game.HasActiveGraphicsContext);
        Assert.Equal(1, game.ContextCreationCount);
        Assert.Equal(new Viewport(0, 0, 1280, 720), renderer1.Viewport);

        // Native surface renders multiple frames without forcing gameplay updates
        surface.SimulateRenderFrame();
        surface.SimulateRenderFrame();
        Assert.Equal(2, game.TotalRenderedFrames);
        Assert.Equal(2, renderer1.SubmittedDrawCalls);
        Assert.Equal(1, game.GpuResources.CachedMeshCount);
        Assert.Equal(1, game.VariableUpdateCalls);
        Assert.Equal(2, game.FixedUpdateCalls);

        // Pausing host stops gameplay updates while still allowing paused redraws
        host.Pause();
        clock.Advance(TimeSpan.FromSeconds(5));
        Assert.False(scheduler.TriggerTick());
        Assert.Equal(1, game.VariableUpdateCalls);

        surface.SimulateRenderFrame();
        Assert.Equal(3, game.TotalRenderedFrames);
        Assert.Equal(1, game.VariableUpdateCalls);
    }

    [Fact]
    public async Task Host3D_ContextRecreation_RebuildsGpuResourcesWithoutLosingGameState()
    {
        var clock = new ControllableClock();
        var scheduler = new ManualGameUpdateScheduler();
        var surface = new FakeGraphicsRenderSurface();
        using var game = new Test3DGame();
        using var host = new GameHost(game, clock: clock, scheduler: scheduler);

        game.AttachRenderSurface(surface);
        await host.StartAsync();

        var device1 = new TestRenderDevice();
        var renderer1 = new TestRenderer3D(device1);
        surface.SimulateContextCreated(device1, renderer1);
        surface.SimulateResize(800, 600);

        clock.Advance(TimeSpan.FromMilliseconds(50));
        Assert.True(host.Step());
        surface.SimulateRenderFrame();

        var rotationBeforeLoss = game.TargetNode!.Transform.Position;
        var gameTimeBeforeLoss = host.CurrentGameTime.TotalGameTime;
        Assert.Equal(1, device1.CreatedVertexBuffers);

        // Context lost while current -> disposes device1 resources, keeps CPU scene and GameHost running
        surface.SimulateContextLost(isContextCurrent: true);
        Assert.False(game.HasActiveGraphicsContext);
        Assert.Equal(1, game.ContextLossCount);
        Assert.True(device1.IsDisposed);
        Assert.Equal(0, game.GpuResources.CachedMeshCount);
        Assert.Equal(GameLifecycleState.Running, host.State);

        // Gameplay continues advancing on CPU while surface is suspended/recreating
        clock.Advance(TimeSpan.FromMilliseconds(25));
        Assert.True(host.Step());
        Assert.Equal(gameTimeBeforeLoss + TimeSpan.FromMilliseconds(25), host.CurrentGameTime.TotalGameTime);

        // New graphics context arrives -> rebuilds GPU buffers from retained CPU Mesh3D without recreating game
        var device2 = new TestRenderDevice();
        var renderer2 = new TestRenderer3D(device2);
        surface.SimulateContextCreated(device2, renderer2);
        surface.SimulateResize(800, 600);
        surface.SimulateRenderFrame();

        Assert.Equal(2, game.ContextCreationCount);
        Assert.Equal(1, device2.CreatedVertexBuffers);
        Assert.Equal(1, renderer2.SubmittedDrawCalls);
        Assert.NotEqual(rotationBeforeLoss, game.TargetNode.Transform.Position);
    }

    [Fact]
    public async Task PeriodicScheduler_StartsTicksAndStopsCleanlyOnShutdown()
    {
        var game = new Test3DGame();
        await using var host = new GameHost(
            game,
            new GameRuntimeOptions
            {
                TargetFrameTime = TimeSpan.FromMilliseconds(5),
                FixedTimeStep = TimeSpan.FromMilliseconds(5)
            });

        await host.StartAsync();
        var deadline = DateTime.UtcNow.AddSeconds(2);
        while (Volatile.Read(ref game.VariableUpdateCallsField) < 2 && DateTime.UtcNow < deadline)
        {
            await Task.Delay(10);
        }

        Assert.True(game.VariableUpdateCalls >= 2);
        await host.ShutdownAsync();
        var countAtShutdown = game.VariableUpdateCalls;
        await Task.Delay(30);
        Assert.Equal(countAtShutdown, game.VariableUpdateCalls);
    }

    [Fact]
    public async Task ApplicationLifecycle_UserPausedGameStaysPausedAcrossAppSuspendAndResume()
    {
        var clock = new ControllableClock();
        var scheduler = new ManualGameUpdateScheduler();
        var appLifecycle = new GameApplicationLifecycle();
        using var game = new Test3DGame();
        using var host = new GameHost(game, clock: clock, scheduler: scheduler, applicationLifecycle: appLifecycle);

        await host.StartAsync();
        host.Pause();
        Assert.Equal(GameLifecycleState.Paused, host.State);

        appLifecycle.NotifySuspending();
        clock.Advance(TimeSpan.FromSeconds(120));
        appLifecycle.NotifyResumed();

        // Must remain Paused because the user explicitly paused before suspension
        Assert.Equal(GameLifecycleState.Paused, host.State);
        Assert.False(scheduler.IsRunning);

        // Explicit user resume must still have zero delta spike from the 120s suspension
        host.Resume();
        clock.Advance(TimeSpan.FromMilliseconds(16));
        Assert.True(host.Step());
        Assert.Equal(TimeSpan.FromMilliseconds(16), host.CurrentGameTime.ElapsedGameTime);
    }

    [Fact]
    public async Task Mixed2DAnd3DHost_CoordinatesOverlayAnd3DSceneUnderSingleGameTime()
    {
        var clock = new ControllableClock();
        var scheduler = new ManualGameUpdateScheduler();
        var surface2D = new Recording2DSurface();
        var surface3D = new FakeGraphicsRenderSurface();
        using var game = new Mixed2D3DGame(surface2D, surface3D);
        using var host = new GameHost(
            game,
            new GameRuntimeOptions
            {
                FixedTimeStep = TimeSpan.FromMilliseconds(16),
                RenderOnScheduledTick = true
            },
            clock,
            scheduler);

        await host.StartAsync();
        var device = new TestRenderDevice();
        var renderer = new TestRenderer3D(device);
        surface3D.SimulateContextCreated(device, renderer);
        surface3D.SimulateResize(640, 480);

        clock.Advance(TimeSpan.FromMilliseconds(32));
        Assert.True(scheduler.TriggerTick());
        surface3D.SimulateRenderFrame();

        Assert.Equal(2, game.FixedSteps);
        Assert.Equal(32.0, game.HudScene.TotalUpdatedMilliseconds, 3);
        Assert.Equal(1, surface2D.RedrawRequests);
        Assert.Equal(1, renderer.SubmittedDrawCalls);
    }

    private sealed class Recording2DSurface : IGameSurface2D
    {
        public IGameScene? Scene { get; set; }
        public int RedrawRequests { get; private set; }
        public void RequestRedraw() => RedrawRequests++;
    }

    private sealed class MixedHudScene : GameScene
    {
        public double TotalUpdatedMilliseconds { get; private set; }
        public override void Update(double millisecondsSinceLastUpdate)
        {
            TotalUpdatedMilliseconds += millisecondsSinceLastUpdate;
            base.Update(millisecondsSinceLastUpdate);
        }
    }

    private sealed class Mixed2D3DGame : Game3D
    {
        private readonly IGameSurface2D hudSurface;
        private IRenderPipeline? pipeline;

        public Mixed2D3DGame(IGameSurface2D hudSurface, IGraphicsRenderSurface surface3D)
        {
            this.hudSurface = hudSurface;
            AttachRenderSurface(surface3D);
        }

        public MixedHudScene HudScene { get; } = new();
        public Scene3D WorldScene { get; } = new() { MainCamera = new Camera3D() };
        public int FixedSteps { get; private set; }

        protected override Task OnLoadAsync(CancellationToken cancellationToken = default)
        {
            hudSurface.Scene = HudScene;
            var model = new Model3D();
            model.Meshes.Add(new Mesh3D
            {
                Name = "Tri",
                Positions = [Vector3.Zero, Vector3.UnitX, Vector3.UnitY],
                Normals = [Vector3.UnitZ, Vector3.UnitZ, Vector3.UnitZ],
                Indices16 = [0, 1, 2],
                IndexFormat = IndexFormat.UInt16,
                Topology = PrimitiveTopology.TriangleList
            });
            var node = new Node3D { Name = "WorldMesh", Model = model };
            node.SetParent(WorldScene.RootNode);
            SceneView.SetScene(WorldScene);
            return Task.CompletedTask;
        }

        protected override void FixedUpdate(GameTime gameTime) => FixedSteps++;

        protected override void Update(GameTime gameTime)
        {
            HudScene.Update(gameTime.ElapsedMilliseconds);
        }

        protected override void Draw(GameTime gameTime)
        {
            hudSurface.RequestRedraw();
        }

        protected override void OnGraphicsDeviceCreated(IRenderDevice device, IRenderer3D renderer)
        {
            var shader = device.CreateShaderProgram(new ShaderProgramDescription(ShaderProgramKind.BasicLit, "MixedShader"));
            pipeline = device.CreatePipeline(new RenderPipelineDescription(shader));
            renderer.SetPipeline(pipeline);
        }

        protected override void OnRender3D(GameTime gameTime, IRenderDevice device, IRenderer3D renderer)
        {
            if (pipeline is null)
                return;

            var queue = WorldScene.BuildRenderQueue(WorldScene.MainCamera, SurfaceWidth, SurfaceHeight);
            renderer.BeginFrame(Vector4.Zero);
            try
            {
                foreach (var item in queue)
                {
                    if (item.Mesh is null)
                        continue;
                    var res = GpuResources.GetOrCreateMesh(item.Mesh, MeshBufferUploader.Create);
                    renderer.SetPipeline(pipeline);
                    renderer.BindMaterial(new Material3D());
                    renderer.DrawIndexed(res.VertexBuffer, res.IndexBuffer, res.IndexBuffer.Description.IndexCount);
                }
            }
            finally
            {
                renderer.EndFrame();
            }
        }
    }

    private sealed class ControllableClock : IGameClock
    {
        public TimeSpan CurrentTime { get; private set; }
        public void Advance(TimeSpan delta) => CurrentTime += delta;
    }

    private sealed class FakeGraphicsRenderSurface : IGraphicsRenderSurface
    {
        public event EventHandler<GraphicsDeviceCreatedEventArgs>? DeviceCreated;
        public event EventHandler<GraphicsDeviceLostEventArgs>? DeviceLost;
        public event EventHandler<GraphicsSurfaceResizedEventArgs>? SurfaceResized;
        public event EventHandler? RenderFrame;

        public void SimulateContextCreated(IRenderDevice device, IRenderer3D renderer) =>
            DeviceCreated?.Invoke(this, new GraphicsDeviceCreatedEventArgs(device, renderer));

        public void SimulateContextLost(bool isContextCurrent) =>
            DeviceLost?.Invoke(this, new GraphicsDeviceLostEventArgs(isContextCurrent));

        public void SimulateResize(int width, int height) =>
            SurfaceResized?.Invoke(this, new GraphicsSurfaceResizedEventArgs(width, height));

        public void SimulateRenderFrame() =>
            RenderFrame?.Invoke(this, EventArgs.Empty);
    }

    private sealed class Test3DGame : Game3D
    {
        public int VariableUpdateCallsField;
        private IRenderPipeline? pipeline;

        public int FixedUpdateCalls { get; private set; }
        public int VariableUpdateCalls => Volatile.Read(ref VariableUpdateCallsField);
        public Scene3D? Scene { get; private set; }
        public Node3D? TargetNode { get; private set; }

        protected override Task OnLoadAsync(CancellationToken cancellationToken = default)
        {
            var scene = new Scene3D
            {
                MainCamera = new Camera3D()
            };
            var model = new Model3D();
            model.Meshes.Add(new Mesh3D
            {
                Name = "Triangle",
                Positions =
                [
                    new Vector3(0f, 0f, 0f),
                    new Vector3(1f, 0f, 0f),
                    new Vector3(0f, 1f, 0f)
                ],
                Normals =
                [
                    Vector3.UnitZ,
                    Vector3.UnitZ,
                    Vector3.UnitZ
                ],
                Indices16 = [0, 1, 2],
                IndexFormat = IndexFormat.UInt16,
                Topology = PrimitiveTopology.TriangleList
            });
            model.Materials.Add(new Material3D { Name = "Default" });
            model.Meshes[0].MaterialIndex = 0;

            var node = new Node3D { Name = "Actor", Model = model };
            node.SetParent(scene.RootNode);

            Scene = scene;
            TargetNode = node;
            SceneView.SetScene(scene);
            return Task.CompletedTask;
        }

        protected override void FixedUpdate(GameTime gameTime)
        {
            FixedUpdateCalls++;
        }

        protected override void Update(GameTime gameTime)
        {
            Interlocked.Increment(ref VariableUpdateCallsField);
            if (TargetNode is not null)
            {
                TargetNode.Transform.Position += new Vector3((float)gameTime.ElapsedSeconds, 0f, 0f);
            }
        }

        protected override void OnGraphicsDeviceCreated(IRenderDevice device, IRenderer3D renderer)
        {
            var shader = device.CreateShaderProgram(new ShaderProgramDescription(ShaderProgramKind.BasicLit, "TestLit"));
            pipeline = device.CreatePipeline(new RenderPipelineDescription(shader));
            renderer.SetPipeline(pipeline);
        }

        protected override void OnGraphicsDeviceLost()
        {
            pipeline = null;
        }

        protected override void OnRender3D(GameTime gameTime, IRenderDevice device, IRenderer3D renderer)
        {
            if (Scene is null || pipeline is null)
                return;

            var camera = Scene.MainCamera!;
            var queue = Scene.BuildRenderQueue(camera, SurfaceWidth, SurfaceHeight);
            renderer.SetCamera(camera.ViewMatrix, camera.ProjectionMatrix);
            renderer.BeginFrame(new Vector4(0f, 0f, 0f, 1f));
            try
            {
                foreach (var item in queue)
                {
                    if (item.Mesh is null)
                        continue;

                    var meshResource = GpuResources.GetOrCreateMesh(item.Mesh, MeshBufferUploader.Create);
                    renderer.SetPipeline(pipeline);
                    renderer.SetWorldMatrix(item.WorldMatrix);
                    renderer.BindMaterial(item.Material ?? new Material3D());
                    renderer.DrawIndexed(meshResource.VertexBuffer, meshResource.IndexBuffer, meshResource.IndexBuffer.Description.IndexCount);
                }
            }
            finally
            {
                renderer.EndFrame();
            }
        }
    }

    private sealed class TestRenderDevice : IRenderDevice
    {
        private readonly List<IGraphicsResource> resources = [];

        public bool IsDisposed { get; private set; }
        public int CreatedVertexBuffers { get; private set; }

        public IVertexBuffer CreateVertexBuffer(VertexBufferDescription description, ReadOnlySpan<byte> data)
        {
            ObjectDisposedException.ThrowIf(IsDisposed, this);
            CreatedVertexBuffers++;
            var res = new TestVertexBuffer(this, description);
            resources.Add(res);
            return res;
        }

        public IIndexBuffer CreateIndexBuffer(IndexBufferDescription description, ReadOnlySpan<byte> data)
        {
            ObjectDisposedException.ThrowIf(IsDisposed, this);
            var res = new TestIndexBuffer(this, description);
            resources.Add(res);
            return res;
        }

        public ITextureResource CreateTexture(TextureDescription description, ReadOnlySpan<byte> data)
        {
            ObjectDisposedException.ThrowIf(IsDisposed, this);
            var res = new TestTexture(this, description);
            resources.Add(res);
            return res;
        }

        public IShaderProgram CreateShaderProgram(ShaderProgramDescription description)
        {
            ObjectDisposedException.ThrowIf(IsDisposed, this);
            var res = new TestShader(this, description);
            resources.Add(res);
            return res;
        }

        public IRenderPipeline CreatePipeline(RenderPipelineDescription description)
        {
            ObjectDisposedException.ThrowIf(IsDisposed, this);
            var res = new TestPipeline(this, description);
            resources.Add(res);
            return res;
        }

        public IRenderTarget CreateRenderTarget(RenderTargetDescription description)
        {
            ObjectDisposedException.ThrowIf(IsDisposed, this);
            var res = new TestRenderTarget(this, description);
            resources.Add(res);
            return res;
        }

        public void Dispose()
        {
            if (IsDisposed)
                return;
            IsDisposed = true;
            foreach (var r in resources)
                r.Dispose();
        }

        private abstract class TestResource(IRenderDevice owner) : IGraphicsResource
        {
            public IRenderDevice Owner { get; } = owner;
            public bool IsDisposed { get; private set; }
            public void Dispose() => IsDisposed = true;
        }

        private sealed class TestVertexBuffer(IRenderDevice owner, VertexBufferDescription description) : TestResource(owner), IVertexBuffer
        {
            public VertexBufferDescription Description { get; } = description;
        }

        private sealed class TestIndexBuffer(IRenderDevice owner, IndexBufferDescription description) : TestResource(owner), IIndexBuffer
        {
            public IndexBufferDescription Description { get; } = description;
        }

        private sealed class TestTexture(IRenderDevice owner, TextureDescription description) : TestResource(owner), ITextureResource
        {
            public TextureDescription Description { get; } = description;
        }

        private sealed class TestShader(IRenderDevice owner, ShaderProgramDescription description) : TestResource(owner), IShaderProgram
        {
            public ShaderProgramDescription Description { get; } = description;
        }

        private sealed class TestPipeline(IRenderDevice owner, RenderPipelineDescription description) : TestResource(owner), IRenderPipeline
        {
            public RenderPipelineDescription Description { get; } = description;
        }

        private sealed class TestRenderTarget(IRenderDevice owner, RenderTargetDescription description) : TestResource(owner), IRenderTarget
        {
            public RenderTargetDescription Description { get; } = description;
        }
    }

    private sealed class TestRenderer3D(IRenderDevice device) : IRenderer3D
    {
        private readonly RenderMetricsTracker tracker = new();

        public IRenderDevice Device { get; } = device;
        public Viewport Viewport { get; private set; }
        public bool IsDisposed { get; private set; }
        public RenderMetrics Metrics => tracker.Current;
        public int SubmittedDrawCalls { get; private set; }

        public void Resize(int width, int height) => Viewport = new Viewport(0, 0, width, height);
        public void SetViewport(Viewport viewport) => Viewport = viewport;
        public void BeginFrame(Vector4 clearColor, IRenderTarget? renderTarget = null) => tracker.BeginFrame();
        public void EndFrame() => tracker.CompleteFrame();
        public void SetCamera(Matrix4x4 view, Matrix4x4 projection) { }
        public void SetWorldMatrix(Matrix4x4 world) { }
        public void SetPipeline(IRenderPipeline pipeline) { }
        public void BindMaterial(Material3D material) { }
        public void BindTexture(int slot, ITextureResource texture) { }
        public void SetLights(ReadOnlySpan<Light3D> lights) { }
        public void SetBoneMatrices(ReadOnlySpan<Matrix4x4> boneMatrices) { }

        public void DrawIndexed(IVertexBuffer vertexBuffer, IIndexBuffer indexBuffer, int indexCount, int startIndex = 0, int baseVertex = 0)
        {
            SubmittedDrawCalls++;
            tracker.RecordDraw(indexCount, indexCount / 3);
        }

        public void Dispose() => IsDisposed = true;
    }
}
