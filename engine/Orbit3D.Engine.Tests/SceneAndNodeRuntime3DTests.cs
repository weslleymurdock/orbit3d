using System.Numerics;
using Orbit.Engine;
using Orbit3D.Engine;
using Orbit3D.Engine.Graphics;

namespace Orbit3D.Engine.Tests;

public class SceneAndNodeRuntime3DTests
{
    [Fact]
    public async Task Scene3D_Lifecycle_States_InvalidTransitions_Failures_AndCancellation_WorkDeterministically()
    {
        var log = new List<string>();
        var scene = new InstrumentedScene3D("WorldA", log);
        var node = new InstrumentedNode3D("PlayerNode", log);
        var comp = new InstrumentedNodeComponent("PlayerController", log);
        node.AddComponent(comp);
        scene.RootNode.AddChild(node);

        Assert.Equal(SceneLifecycleState.Created, scene.LifecycleState);
        Assert.Same(scene, node.Scene);
        Assert.False(node.IsInitialized);
        Assert.False(comp.IsInitialized);

        await Assert.ThrowsAsync<InvalidOperationException>(() => scene.LoadAsync());
        Assert.Throws<InvalidOperationException>(() => scene.Activate());
        Assert.Throws<InvalidOperationException>(() => scene.Deactivate());
        Assert.Throws<InvalidOperationException>(() => scene.Unload());

        scene.Initialize();
        scene.Initialize(); // Idempotent
        Assert.Equal(SceneLifecycleState.Initialized, scene.LifecycleState);
        Assert.Equal(1, node.InitCount);
        Assert.Equal(1, comp.InitCount);

        await scene.LoadAsync();
        await scene.LoadAsync(); // Idempotent
        Assert.Equal(SceneLifecycleState.Loaded, scene.LifecycleState);
        Assert.False(scene.IsActive);

        // Loaded but not Active -> no updates
        scene.Update(new GameTime(TimeSpan.FromMilliseconds(16), TimeSpan.FromMilliseconds(16)));
        Assert.Equal(0, node.UpdateCount);
        Assert.Equal(0, comp.UpdateCount);

        scene.Activate();
        scene.Activate(); // Idempotent
        Assert.Equal(SceneLifecycleState.Active, scene.LifecycleState);
        Assert.True(scene.IsActive);
        Assert.True(node.IsEffectivelyActive);
        Assert.True(comp.IsActive);

        scene.Update(new GameTime(TimeSpan.FromMilliseconds(16), TimeSpan.FromMilliseconds(16)));
        Assert.Equal(1, comp.UpdateCount);
        Assert.Equal(1, node.UpdateCount);

        // Deactivate suppresses updates and render queue without destroying hierarchy
        scene.Deactivate();
        Assert.Equal(SceneLifecycleState.Inactive, scene.LifecycleState);
        Assert.Empty(scene.BuildRenderQueue());
        scene.Update(new GameTime(TimeSpan.FromMilliseconds(32), TimeSpan.FromMilliseconds(16)));
        Assert.Equal(1, node.UpdateCount);
        Assert.False(node.IsDestroyed);

        // Reactivate restores updates without re-initializing
        scene.Activate();
        Assert.Equal(1, node.InitCount);
        Assert.Equal(1, comp.InitCount);
        Assert.Equal(2, node.ActivateCount);
        Assert.Equal(2, comp.ActivateCount);

        // Unload while Active throws
        Assert.Throws<InvalidOperationException>(() => scene.Unload());

        scene.Deactivate();
        scene.Unload();
        Assert.Equal(SceneLifecycleState.Unloaded, scene.LifecycleState);
        Assert.True(node.IsDestroyed);
        Assert.True(comp.IsDisposed);

        scene.Dispose();
        scene.Dispose();
        Assert.Equal(SceneLifecycleState.Disposed, scene.LifecycleState);
        Assert.Throws<ObjectDisposedException>(() => scene.Initialize());

        // Load cancellation rolls back to Initialized
        using var cts = new CancellationTokenSource();
        var cancelScene = new InstrumentedScene3D("Cancel3D", [])
        {
            OnLoadHandler = (_, ct) =>
            {
                cts.Cancel();
                ct.ThrowIfCancellationRequested();
                return Task.CompletedTask;
            }
        };
        cancelScene.Initialize();
        await Assert.ThrowsAsync<OperationCanceledException>(() => cancelScene.LoadAsync(cts.Token));
        Assert.Equal(SceneLifecycleState.Initialized, cancelScene.LifecycleState);
    }

    [Fact]
    public async Task Node3D_Hierarchy_Transforms_Reparenting_ActiveVisible_AndComponents_RemainIndependentAndDeterministic()
    {
        // Node3D does not inherit from 2D GameObject
        Assert.False(typeof(GameObject).IsAssignableFrom(typeof(Node3D)));

        var log = new List<string>();
        using var scene = new InstrumentedScene3D("SpatialScene", log);
        scene.Initialize();
        await scene.LoadAsync();
        scene.Activate();

        var sharedModel = CreateTriangleModel("SharedMesh");
        var parentA = new InstrumentedNode3D("ParentA", log) { Model = sharedModel };
        parentA.Transform.Position = new Vector3(10f, 0f, 0f);

        var parentB = new InstrumentedNode3D("ParentB", log);
        parentB.Transform.Position = new Vector3(0f, 25f, 0f);

        var child = new InstrumentedNode3D("Child", log) { Model = sharedModel };
        child.Transform.Position = new Vector3(0f, 0f, -5f);

        var comp1 = new InstrumentedNodeComponent("Comp1", log);
        var comp2 = new InstrumentedNodeComponent("Comp2", log);
        child.AddComponent(comp1);
        child.AddComponent(comp2);

        // Duplicate/foreign ownership and RootNode protection
        Assert.Throws<InvalidOperationException>(() => child.AddComponent(comp1));
        Assert.Throws<InvalidOperationException>(() => parentA.AddComponent(comp1));
        Assert.Throws<InvalidOperationException>(() => scene.RootNode.SetParent(parentA));
        Assert.Throws<InvalidOperationException>(() => scene.RootNode.Destroy());

        parentA.AddChild(child);
        Assert.Throws<InvalidOperationException>(() => parentA.AddChild(child));
        Assert.Throws<InvalidOperationException>(() => parentB.AddChild(child));

        scene.RootNode.AddChild(parentA);
        scene.RootNode.AddChild(parentB);

        Assert.Equal(new Vector3(10f, 0f, -5f), child.WorldMatrix.Translation);

        // Reparenting updates world transform and preserves single initialization
        child.SetParent(parentB);
        Assert.Same(parentB, child.Parent);
        Assert.Same(scene, child.Scene);
        Assert.Equal(new Vector3(0f, 25f, -5f), child.WorldMatrix.Translation);
        Assert.Equal(1, child.InitCount);
        Assert.Equal(1, comp1.InitCount);

        // Invisible node is omitted from RenderQueue3D while continuing FixedUpdate and Update
        parentA.IsVisible = false;
        var queue = scene.BuildRenderQueue();
        Assert.Single(queue);
        Assert.Same(child, queue[0].Node);

        log.Clear();
        scene.FixedUpdate(new GameTime(TimeSpan.FromMilliseconds(16), TimeSpan.FromMilliseconds(16), isFixedTimeStep: true));
        scene.Update(new GameTime(TimeSpan.FromMilliseconds(16), TimeSpan.FromMilliseconds(16)));
        Assert.Equal(1, parentA.FixedUpdateCount);
        Assert.Equal(1, parentA.UpdateCount);
        Assert.Equal(1, comp1.UpdateCount);
        Assert.Equal(1, comp2.UpdateCount);

        // Disabling component suppresses only that component
        comp1.IsEnabled = false;
        scene.Update(new GameTime(TimeSpan.FromMilliseconds(32), TimeSpan.FromMilliseconds(16)));
        Assert.Equal(1, comp1.UpdateCount);
        Assert.Equal(2, comp2.UpdateCount);

        // Inactive parent suppresses descendant updates and descendant render queue entries
        parentB.IsActive = false;
        Assert.False(child.IsActiveInHierarchy);
        Assert.False(comp2.IsActive);
        Assert.Empty(scene.BuildRenderQueue());

        scene.Update(new GameTime(TimeSpan.FromMilliseconds(48), TimeSpan.FromMilliseconds(16)));
        Assert.Equal(2, comp2.UpdateCount);
        Assert.Equal(2, child.UpdateCount);
    }

    [Fact]
    public async Task Node3D_DeferredDestruction_AndSafeHierarchyMutation_PreserveSharedAssetsAndPreventDuplicateUpdates()
    {
        var log = new List<string>();
        using var scene = new InstrumentedScene3D("Mutation3D", log);
        scene.Initialize();
        await scene.LoadAsync();
        scene.Activate();

        var sharedModel = CreateTriangleModel("SharedAsset");
        var earlyMover = new InstrumentedNode3D("EarlyMover", log) { Model = sharedModel };
        var mutator = new InstrumentedNode3D("Mutator", log);
        var doomedParent = new InstrumentedNode3D("DoomedParent", log) { Model = sharedModel };
        var doomedChild = new InstrumentedNode3D("DoomedChild", log) { Model = sharedModel };
        var doomedComp = new InstrumentedNodeComponent("DoomedComp", log);
        doomedChild.AddComponent(doomedComp);
        doomedParent.AddChild(doomedChild);
        var lateParent = new InstrumentedNode3D("LateParent", log);

        InstrumentedNode3D? spawnedDuringUpdate = null;
        mutator.OnUpdateAction = _ =>
        {
            // Reparent already-updated EarlyMover under not-yet-visited LateParent -> must not update twice!
            earlyMover.SetParent(lateParent);

            // Request deferred destruction of DoomedParent -> neither DoomedParent, DoomedChild, nor DoomedComp may update or render
            doomedParent.Destroy();
            doomedParent.Destroy();

            spawnedDuringUpdate = new InstrumentedNode3D("Spawned", log) { Model = sharedModel };
            lateParent.AddChild(spawnedDuringUpdate);
        };

        scene.RootNode.AddChild(earlyMover);
        scene.RootNode.AddChild(mutator);
        scene.RootNode.AddChild(doomedParent);
        scene.RootNode.AddChild(lateParent);

        scene.Update(new GameTime(TimeSpan.FromMilliseconds(16), TimeSpan.FromMilliseconds(16)));

        Assert.Equal(1, earlyMover.UpdateCount);
        Assert.Same(lateParent, earlyMover.Parent);

        Assert.Equal(0, doomedParent.UpdateCount);
        Assert.Equal(0, doomedChild.UpdateCount);
        Assert.Equal(0, doomedComp.UpdateCount);
        Assert.True(doomedParent.IsDestroyed);
        Assert.True(doomedChild.IsDestroyed);
        Assert.True(doomedComp.IsDisposed);

        // External Model3D asset and its meshes remain intact after Node3D destruction
        Assert.Single(sharedModel.Meshes);
        var queue = scene.BuildRenderQueue();
        Assert.Equal(2, queue.Count);
        Assert.DoesNotContain(queue, item => ReferenceEquals(item.Node, doomedParent) || ReferenceEquals(item.Node, doomedChild));

        Assert.NotNull(spawnedDuringUpdate);
        Assert.True(spawnedDuringUpdate!.IsInitialized);
        Assert.Equal(0, spawnedDuringUpdate.UpdateCount);

        mutator.OnUpdateAction = null;
        scene.Update(new GameTime(TimeSpan.FromMilliseconds(32), TimeSpan.FromMilliseconds(16)));
        Assert.Equal(1, spawnedDuringUpdate.UpdateCount);
    }

    [Fact]
    public async Task HostIntegration_Mixed2DAnd3D_TransitionsRunningAndPaused_SuspendResume_ContextRecreation_AndShutdown()
    {
        var clock = new ControllableClock();
        var scheduler = new ManualGameUpdateScheduler();
        var appLifecycle = new GameApplicationLifecycle();
        var surface2D = new FakeSurface2D();
        var surface3D = new FakeGraphicsRenderSurface();

        using var game = new MixedLifecycleGame(surface2D, surface3D);
        using var host = new GameHost(
            game,
            new GameRuntimeOptions
            {
                FixedTimeStep = TimeSpan.FromMilliseconds(16),
                RenderOnScheduledTick = true,
                RenderWhenPaused = true,
                PauseOnApplicationSuspension = true
            },
            clock,
            scheduler,
            appLifecycle);

        await host.StartAsync();

        var device1 = new TestRenderDevice();
        var renderer1 = new TestRenderer3D(device1);
        surface3D.SimulateContextCreated(device1, renderer1);
        surface3D.SimulateResize(1280, 720);

        // Both 2D HUD and 3D world scenes are Active and observe identical GameTime
        Assert.Equal(SceneLifecycleState.Active, game.HudManager.CurrentScene!.LifecycleState);
        Assert.Equal(SceneLifecycleState.Active, game.SceneManager.CurrentScene!.LifecycleState);

        clock.Advance(TimeSpan.FromMilliseconds(16));
        Assert.True(scheduler.TriggerTick());
        surface3D.SimulateRenderFrame();

        Assert.Equal(game.LastHudObservedTotalTime, game.LastWorldObservedTotalTime);
        Assert.Equal(TimeSpan.FromMilliseconds(16), game.LastWorldObservedTotalTime);
        Assert.Equal(1, renderer1.DrawCalls);

        // Deferred 2D + 3D scene transition while Running
        game.HudManager.RequestTransition("Hud2");
        game.SceneManager.RequestTransition("World2");

        clock.Advance(TimeSpan.FromMilliseconds(16));
        Assert.True(scheduler.TriggerTick());
        surface3D.SimulateRenderFrame();

        Assert.Equal("Hud2", game.HudManager.CurrentScene!.Name);
        Assert.Equal("World2", game.SceneManager.CurrentScene!.Name);
        Assert.Equal(SceneLifecycleState.Active, game.HudManager.CurrentScene.LifecycleState);
        Assert.Equal(SceneLifecycleState.Active, game.SceneManager.CurrentScene.LifecycleState);

        // Immediate transition while Paused commits without advancing gameplay updates
        host.Pause();
        var hudUpdatesAtPause = game.HudComponentUpdates;
        var worldUpdatesAtPause = game.WorldComponentUpdates;

        await game.HudManager.TransitionToAsync("Hud1");
        await game.SceneManager.TransitionToAsync("World1");
        Assert.Equal("Hud1", game.HudManager.CurrentScene.Name);
        Assert.Equal("World1", game.SceneManager.CurrentScene.Name);
        Assert.Equal(hudUpdatesAtPause, game.HudComponentUpdates);
        Assert.Equal(worldUpdatesAtPause, game.WorldComponentUpdates);

        host.Resume();

        // Graphics context loss & recreation preserves CPU Scene3D, Node3D transforms, and component state
        var activeWorld = game.SceneManager.CurrentScene!;
        var worldNode = activeWorld.RootNode.Children[0];
        worldNode.Transform.Position = new Vector3(3f, 4f, 5f);

        surface3D.SimulateContextLost(isContextCurrent: true);
        Assert.True(device1.IsDisposed);
        Assert.Equal(SceneLifecycleState.Active, activeWorld.LifecycleState);
        Assert.Equal(new Vector3(3f, 4f, 5f), worldNode.Transform.Position);

        // Application suspend & resume excludes background duration
        appLifecycle.NotifySuspending();
        clock.Advance(TimeSpan.FromSeconds(45));
        appLifecycle.NotifyResumed();

        var device2 = new TestRenderDevice();
        var renderer2 = new TestRenderer3D(device2);
        surface3D.SimulateContextCreated(device2, renderer2);
        surface3D.SimulateResize(1280, 720);

        clock.Advance(TimeSpan.FromMilliseconds(16));
        Assert.True(scheduler.TriggerTick());
        surface3D.SimulateRenderFrame();

        Assert.Equal(TimeSpan.FromMilliseconds(16), host.CurrentGameTime.ElapsedGameTime);
        Assert.Equal(1, renderer2.DrawCalls);
        Assert.Equal(new Vector3(3f, 4f, 5f), worldNode.Transform.Position);

        // Shutdown & Dispose unload and dispose both 2D and 3D scenes; zero updates execute afterward
        var finalHudScene = game.HudManager.CurrentScene!;
        var finalWorldScene = game.SceneManager.CurrentScene!;
        await host.ShutdownAsync();
        host.Dispose();

        Assert.True(finalHudScene.IsDisposed);
        Assert.True(finalWorldScene.IsDisposed);
        var updatesAfterDispose = game.WorldComponentUpdates;
        clock.Advance(TimeSpan.FromMilliseconds(16));
        Assert.False(host.Step());
        Assert.Equal(updatesAfterDispose, game.WorldComponentUpdates);
    }

    [Fact]
    public async Task SceneManager3D_FailedReplacement_Cancellation_AndRetainedInactiveScene_PreserveActiveScene()
    {
        var view = new GameSceneView3D();
        using var manager = new SceneManager3D(sceneView: view);
        var log = new List<string>();

        var scene1 = new InstrumentedScene3D("Sector1", log);
        var actor1 = new InstrumentedNode3D("Sector1Actor", log) { Model = CreateTriangleModel("S1") };
        scene1.RootNode.AddChild(actor1);

        await manager.TransitionToAsync(scene1);
        Assert.Same(scene1, manager.CurrentScene);
        Assert.Same(scene1, view.Scene);
        Assert.Equal(SceneLifecycleState.Active, scene1.LifecycleState);

        // Failed replacement preserves Sector1
        manager.RegisterScene("Broken3D", () => new InstrumentedScene3D("Broken3D", log)
        {
            OnLoadHandler = (_, _) => throw new InvalidOperationException("3D asset load failure")
        });

        await Assert.ThrowsAsync<InvalidOperationException>(() => manager.TransitionToAsync("Broken3D"));
        Assert.Same(scene1, manager.CurrentScene);
        Assert.Same(scene1, view.Scene);
        Assert.Equal(SceneLifecycleState.Active, scene1.LifecycleState);
        Assert.False(actor1.IsDestroyed);

        // Switch to Sector2 while retaining Sector1 as Inactive
        var scene2 = new InstrumentedScene3D("Sector2", log);
        await manager.TransitionToAsync(
            scene2,
            new SceneTransitionOptions
            {
                Mode = SceneTransitionMode.Immediate,
                UnloadPreviousScene = false
            });

        Assert.Equal(SceneLifecycleState.Inactive, scene1.LifecycleState);
        Assert.Equal(SceneLifecycleState.Active, scene2.LifecycleState);
        Assert.Same(scene2, view.Scene);

        // Switch back to retained Sector1 without re-initializing actor1
        await manager.TransitionToAsync(scene1);
        Assert.Equal(SceneLifecycleState.Active, scene1.LifecycleState);
        Assert.Equal(1, actor1.InitCount);
        Assert.True(scene2.IsDisposed);

        manager.Dispose();
        Assert.True(scene1.IsDisposed);
        Assert.Null(view.Scene);
    }

    [Fact]
    public async Task Model3D_CreateInstanceHierarchy_AndSkeletalAnimationComponent_PreserveCachedTemplateAcrossSceneUnload()
    {
        var templateModel = CreateTriangleModel("CharacterTemplate");
        var armTemplate = new Node3D { Name = "Arm", Model = templateModel };
        armTemplate.Transform.Position = new Vector3(1f, 2f, 3f);
        armTemplate.SetParent(templateModel.RootNode);

        var skeleton = new Skeleton3D(
            "TestSkeleton",
            (SkeletonNode[])[new SkeletonNode(0, "Hips", -1, Matrix4x4.Identity, Vector3.Zero, Quaternion.Identity, Vector3.One)],
            (Bone3D[])[new Bone3D(0, "Hips", 0, -1, Matrix4x4.Identity, Matrix4x4.Identity)],
            Matrix4x4.Identity);
        var clip = new AnimationClip3D(
            "TestIdle",
            durationInTicks: 60.0,
            ticksPerSecond: 60.0,
            (AnimationChannel3D[])
            [
                new AnimationChannel3D(
                    "Hips",
                    (VectorKeyframe[])[new VectorKeyframe(0.0, Vector3.Zero), new VectorKeyframe(60.0, new Vector3(0f, 5f, 0f))],
                    Array.Empty<QuaternionKeyframe>(),
                    Array.Empty<VectorKeyframe>())
            ]);

        var evaluator = new AnimationEvaluator(skeleton, (AnimationClip3D[])[clip]);
        evaluator.Play();
        var animComponent = new SkeletalAnimationComponent(evaluator);

        using var sceneA = new Scene3D { Name = "SceneA" };
        var instanceA = templateModel.CreateInstanceHierarchy();
        instanceA.AddComponent(animComponent);
        sceneA.RootNode.AddChild(instanceA);

        sceneA.Initialize();
        await sceneA.LoadAsync();
        sceneA.Activate();

        sceneA.Update(new GameTime(TimeSpan.FromMilliseconds(500), TimeSpan.FromMilliseconds(500)));
        Assert.Equal(1, animComponent.EvaluationCount);
        Assert.True(evaluator.CurrentTimeInSeconds > 0.0);

        // Unloading SceneA destroys instanceA and animComponent, while templateModel.RootNode remains untouched
        sceneA.Deactivate();
        sceneA.Unload();

        Assert.True(instanceA.IsDestroyed);
        Assert.True(animComponent.IsDisposed);
        Assert.False(templateModel.RootNode.IsDestroyed);
        Assert.False(templateModel.RootNode.IsDisposed);
        Assert.Single(templateModel.RootNode.Children);
        Assert.Equal(new Vector3(1f, 2f, 3f), templateModel.RootNode.Children[0].Transform.Position);

        // Reusable in SceneB
        using var sceneB = new Scene3D { Name = "SceneB" };
        var instanceB = templateModel.CreateInstanceHierarchy();
        sceneB.RootNode.AddChild(instanceB);
        sceneB.Initialize();
        await sceneB.LoadAsync();
        sceneB.Activate();

        var queueB = sceneB.BuildRenderQueue();
        Assert.Single(queueB);
        Assert.Equal(new Vector3(1f, 2f, 3f), queueB[0].WorldMatrix.Translation);
    }

    [Fact]
    public async Task Node3D_RemovalAndComponentRemovalDuringIteration_AndStableRenderQueueOrdering_AreDeterministic()
    {
        var log = new List<string>();
        using var scene = new InstrumentedScene3D("Ordering3D", log);
        scene.Initialize();
        await scene.LoadAsync();
        scene.Activate();

        var model = CreateTriangleModel("OrderedTri");
        var node1 = new InstrumentedNode3D("N1", log) { Model = model };
        var node2 = new InstrumentedNode3D("N2", log) { Model = model };
        var node3 = new InstrumentedNode3D("N3", log) { Model = model };

        var compA = new InstrumentedNodeComponent("CA", log);
        var compB = new InstrumentedNodeComponent("CB", log);
        node3.AddComponent(compA);
        node3.AddComponent(compB);

        scene.RootNode.AddChild(node1);
        scene.RootNode.AddChild(node2);
        scene.RootNode.AddChild(node3);

        // Consecutive updates and render queues have identical deterministic ordering when hierarchy does not change
        var q1 = scene.BuildRenderQueue();
        var q2 = scene.BuildRenderQueue();
        Assert.Equal(new[] { "N1", "N2", "N3" }, q1.Select(i => i.Node!.Name).ToArray());
        Assert.Equal(new[] { "N1", "N2", "N3" }, q2.Select(i => i.Node!.Name).ToArray());

        // Non-destructive RemoveChild and RemoveComponent during Update skip unvisited siblings safely
        node1.OnUpdateAction = _ => scene.RootNode.RemoveChild(node2);
        compA.OnUpdateAction = _ => node3.RemoveComponent(compB);

        scene.Update(new GameTime(TimeSpan.FromMilliseconds(16), TimeSpan.FromMilliseconds(16)));

        Assert.Equal(1, node1.UpdateCount);
        Assert.Equal(0, node2.UpdateCount);
        Assert.Null(node2.Parent);
        Assert.Null(node2.Scene);
        Assert.False(node2.IsDestroyed);

        Assert.Equal(1, compA.UpdateCount);
        Assert.Equal(0, compB.UpdateCount);
        Assert.Null(compB.Owner);
        Assert.False(compB.IsDestroyed);
    }

    private static Model3D CreateTriangleModel(string name)
    {
        var model = new Model3D();
        model.Meshes.Add(new Mesh3D
        {
            Name = name,
            Positions = [Vector3.Zero, Vector3.UnitX, Vector3.UnitY],
            Normals = [Vector3.UnitZ, Vector3.UnitZ, Vector3.UnitZ],
            Indices16 = [0, 1, 2],
            IndexFormat = IndexFormat.UInt16,
            Topology = PrimitiveTopology.TriangleList,
            MaterialIndex = 0
        });
        model.Materials.Add(new Material3D { Name = $"{name}_Mat" });
        return model;
    }

    private sealed class InstrumentedScene3D(string name, List<string> log) : Scene3D
    {
        public Func<InstrumentedScene3D, CancellationToken, Task>? OnLoadHandler { get; init; }

        protected override void OnInitialize()
        {
            Name = name;
            log.Add($"{name}:Init");
        }

        protected override async Task OnLoadAsync(CancellationToken cancellationToken = default)
        {
            log.Add($"{name}:Load");
            if (OnLoadHandler is not null)
                await OnLoadHandler(this, cancellationToken);
        }

        protected override void OnActivated() => log.Add($"{name}:Activate");
        protected override void OnDeactivated() => log.Add($"{name}:Deactivate");
        protected override void OnUnload() => log.Add($"{name}:Unload");
    }

    private sealed class InstrumentedNode3D : Node3D
    {
        private readonly List<string> log;

        public InstrumentedNode3D(string name, List<string> log)
        {
            Name = name;
            this.log = log;
        }

        public int InitCount { get; private set; }
        public int ActivateCount { get; private set; }
        public int DeactivateCount { get; private set; }
        public int FixedUpdateCount { get; private set; }
        public int UpdateCount { get; private set; }
        public Action<GameTime>? OnUpdateAction { get; set; }

        protected override void OnInitialize()
        {
            InitCount++;
            log.Add($"{Name}:Init");
        }

        protected override void OnActivated()
        {
            ActivateCount++;
            log.Add($"{Name}:Activate");
        }

        protected override void OnDeactivated()
        {
            DeactivateCount++;
            log.Add($"{Name}:Deactivate");
        }

        protected override void OnFixedUpdate(GameTime gameTime)
        {
            FixedUpdateCount++;
            log.Add($"{Name}:FixedUpdate");
        }

        protected override void OnUpdate(GameTime gameTime)
        {
            UpdateCount++;
            log.Add($"{Name}:Update");
            OnUpdateAction?.Invoke(gameTime);
        }
    }

    private sealed class InstrumentedNodeComponent(string label, List<string> log) : GameComponent<Node3D>
    {
        public int InitCount { get; private set; }
        public int ActivateCount { get; private set; }
        public int DeactivateCount { get; private set; }
        public int UpdateCount { get; private set; }
        public Action<GameTime>? OnUpdateAction { get; set; }

        protected override void OnInitialize()
        {
            InitCount++;
            log.Add($"{label}:Init");
        }

        protected override void OnActivated()
        {
            ActivateCount++;
            log.Add($"{label}:Activate");
        }

        protected override void OnDeactivated()
        {
            DeactivateCount++;
            log.Add($"{label}:Deactivate");
        }

        protected override void Update(GameTime gameTime)
        {
            UpdateCount++;
            log.Add($"{label}:Update");
            OnUpdateAction?.Invoke(gameTime);
        }
    }

    private sealed class MixedLifecycleGame : Game3D
    {
        private readonly Model3D sharedModel = CreateTriangleModel("MixedTri");
        private IRenderPipeline? pipeline;

        public MixedLifecycleGame(IGameSurface2D hudSurface, IGraphicsRenderSurface renderSurface3D)
        {
            HudManager = new GameSceneManager();
            HudManager.AttachSurface(hudSurface);
            AttachRenderSurface(renderSurface3D);

            HudManager.RegisterScene("Hud1", () => CreateHudScene("Hud1"));
            HudManager.RegisterScene("Hud2", () => CreateHudScene("Hud2"));
            SceneManager.RegisterScene("World1", () => CreateWorldScene("World1"));
            SceneManager.RegisterScene("World2", () => CreateWorldScene("World2"));
        }

        public GameSceneManager HudManager { get; }
        public TimeSpan LastHudObservedTotalTime { get; private set; }
        public TimeSpan LastWorldObservedTotalTime { get; private set; }
        public int HudComponentUpdates { get; private set; }
        public int WorldComponentUpdates { get; private set; }

        protected override async Task OnLoadAsync(CancellationToken cancellationToken = default)
        {
            await HudManager.TransitionToAsync(
                "Hud1",
                new SceneTransitionOptions { ActivateIncomingScene = false },
                cancellationToken);
            await SceneManager.TransitionToAsync(
                "World1",
                new SceneTransitionOptions { ActivateIncomingScene = false },
                cancellationToken);
        }

        protected override void OnStarted()
        {
            base.OnStarted();
            HudManager.Start();
        }

        protected override void FixedUpdate(GameTime gameTime)
        {
            base.FixedUpdate(gameTime);
            HudManager.FixedUpdate(gameTime);
        }

        protected override void Update(GameTime gameTime)
        {
            base.Update(gameTime);
            HudManager.Update(gameTime);
        }

        protected override void Draw(GameTime gameTime)
        {
            HudManager.Surface?.RequestRedraw();
        }

        protected override async Task OnUnloadAsync(CancellationToken cancellationToken = default)
        {
            HudManager.UnloadCurrentScene();
            await base.OnUnloadAsync(cancellationToken);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                HudManager.Dispose();
            }

            base.Dispose(disposing);
        }

        protected override void OnGraphicsDeviceCreated(IRenderDevice device, IRenderer3D renderer)
        {
            var shader = device.CreateShaderProgram(new ShaderProgramDescription(ShaderProgramKind.BasicLit, "MixedLit"));
            pipeline = device.CreatePipeline(new RenderPipelineDescription(shader));
            renderer.SetPipeline(pipeline);
        }

        protected override void OnGraphicsDeviceLost() => pipeline = null;

        protected override void OnRender3D(GameTime gameTime, IRenderDevice device, IRenderer3D renderer)
        {
            var activeScene = SceneManager.CurrentScene;
            if (activeScene is null || pipeline is null)
                return;

            var queue = activeScene.BuildRenderQueue(activeScene.MainCamera, SurfaceWidth, SurfaceHeight);
            renderer.BeginFrame(Vector4.Zero);
            try
            {
                foreach (var item in queue)
                {
                    if (item.Mesh is null)
                        continue;
                    var meshRes = GpuResources.GetOrCreateMesh(item.Mesh, MeshBufferUploader.Create);
                    renderer.SetPipeline(pipeline);
                    renderer.BindMaterial(item.Material ?? new Material3D());
                    renderer.DrawIndexed(meshRes.VertexBuffer, meshRes.IndexBuffer, meshRes.IndexBuffer.Description.IndexCount);
                }
            }
            finally
            {
                renderer.EndFrame();
            }
        }

        private IGameScene CreateHudScene(string key)
        {
            var scene = new SimpleHudScene { Name = key };
            var obj = new SimpleHudObject();
            obj.AddComponent(new CallbackComponent(gt =>
            {
                HudComponentUpdates++;
                LastHudObservedTotalTime = gt.TotalGameTime;
            }));
            scene.Add(obj);
            return scene;
        }

        private Scene3D CreateWorldScene(string key)
        {
            var scene = new Scene3D { Name = key, MainCamera = new Camera3D() };
            var node = new Node3D { Name = $"{key}_Actor", Model = sharedModel };
            node.AddComponent(new CallbackComponent(gt =>
            {
                WorldComponentUpdates++;
                LastWorldObservedTotalTime = gt.TotalGameTime;
            }));
            scene.RootNode.AddChild(node);
            return scene;
        }
    }

    private sealed class SimpleHudScene : GameScene;

    private sealed class SimpleHudObject : GameObject
    {
        public override void Render(Microsoft.Maui.Graphics.ICanvas canvas, Microsoft.Maui.Graphics.RectF dimensions) { }
    }

    private sealed class CallbackComponent(Action<GameTime> onUpdate) : GameComponent
    {
        protected override void Update(GameTime gameTime) => onUpdate(gameTime);
    }

    private sealed class ControllableClock : IGameClock
    {
        public TimeSpan CurrentTime { get; private set; }
        public void Advance(TimeSpan delta) => CurrentTime += delta;
    }

    private sealed class FakeSurface2D : IGameSurface2D
    {
        public IGameScene? Scene { get; set; }
        public int RedrawCount { get; private set; }
        public void RequestRedraw() => RedrawCount++;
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

    private sealed class TestRenderDevice : IRenderDevice
    {
        private readonly List<IGraphicsResource> resources = [];
        public bool IsDisposed { get; private set; }

        public IVertexBuffer CreateVertexBuffer(VertexBufferDescription description, ReadOnlySpan<byte> data)
        {
            var res = new DummyVertexBuffer(this, description);
            resources.Add(res);
            return res;
        }

        public IIndexBuffer CreateIndexBuffer(IndexBufferDescription description, ReadOnlySpan<byte> data)
        {
            var res = new DummyIndexBuffer(this, description);
            resources.Add(res);
            return res;
        }

        public ITextureResource CreateTexture(TextureDescription description, ReadOnlySpan<byte> data) =>
            throw new NotSupportedException();

        public IShaderProgram CreateShaderProgram(ShaderProgramDescription description)
        {
            var res = new DummyShader(this, description);
            resources.Add(res);
            return res;
        }

        public IRenderPipeline CreatePipeline(RenderPipelineDescription description)
        {
            var res = new DummyPipeline(this, description);
            resources.Add(res);
            return res;
        }

        public IRenderTarget CreateRenderTarget(RenderTargetDescription description) =>
            throw new NotSupportedException();

        public void Dispose()
        {
            IsDisposed = true;
            foreach (var r in resources)
                r.Dispose();
        }

        private abstract class BaseResource(IRenderDevice owner) : IGraphicsResource
        {
            public IRenderDevice Owner { get; } = owner;
            public bool IsDisposed { get; private set; }
            public void Dispose() => IsDisposed = true;
        }

        private sealed class DummyVertexBuffer(IRenderDevice owner, VertexBufferDescription description) : BaseResource(owner), IVertexBuffer
        {
            public VertexBufferDescription Description { get; } = description;
        }

        private sealed class DummyIndexBuffer(IRenderDevice owner, IndexBufferDescription description) : BaseResource(owner), IIndexBuffer
        {
            public IndexBufferDescription Description { get; } = description;
        }

        private sealed class DummyShader(IRenderDevice owner, ShaderProgramDescription description) : BaseResource(owner), IShaderProgram
        {
            public ShaderProgramDescription Description { get; } = description;
        }

        private sealed class DummyPipeline(IRenderDevice owner, RenderPipelineDescription description) : BaseResource(owner), IRenderPipeline
        {
            public RenderPipelineDescription Description { get; } = description;
        }
    }

    private sealed class TestRenderer3D(IRenderDevice device) : IRenderer3D
    {
        public IRenderDevice Device { get; } = device;
        public Viewport Viewport { get; private set; }
        public bool IsDisposed { get; private set; }
        public RenderMetrics Metrics => default;
        public int DrawCalls { get; private set; }

        public void Resize(int width, int height) => Viewport = new Viewport(0, 0, width, height);
        public void SetViewport(Viewport viewport) => Viewport = viewport;
        public void BeginFrame(Vector4 clearColor, IRenderTarget? renderTarget = null) { }
        public void EndFrame() { }
        public void SetCamera(Matrix4x4 view, Matrix4x4 projection) { }
        public void SetWorldMatrix(Matrix4x4 world) { }
        public void SetPipeline(IRenderPipeline pipeline) { }
        public void BindMaterial(Material3D material) { }
        public void BindTexture(int slot, ITextureResource texture) { }
        public void SetLights(ReadOnlySpan<Light3D> lights) { }
        public void SetBoneMatrices(ReadOnlySpan<Matrix4x4> boneMatrices) { }
        public void DrawIndexed(IVertexBuffer vertexBuffer, IIndexBuffer indexBuffer, int indexCount, int startIndex = 0, int baseVertex = 0) => DrawCalls++;
        public void Dispose() => IsDisposed = true;
    }
}
