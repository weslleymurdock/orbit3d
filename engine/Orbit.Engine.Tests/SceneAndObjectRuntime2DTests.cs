#nullable enable

using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Maui.Graphics;
using NUnit.Framework;

namespace Orbit.Engine.Tests;

[TestFixture]
public class SceneAndObjectRuntime2DTests
{
    [Test]
    public async Task SceneLifecycle_FullSequence_TransitionsDeterministically_AndIsIdempotent()
    {
        var log = new List<string>();
        var transitions = new List<(SceneLifecycleState Previous, SceneLifecycleState Current)>();
        var scene = new InstrumentedScene("Stage1", log);
        var obj = new InstrumentedObject("Hero", log);
        var comp = new InstrumentedComponent("HeroComp", log);
        obj.AddComponent(comp);
        scene.Add(obj);

        scene.LifecycleStateChanged += (_, e) => transitions.Add((e.PreviousState, e.CurrentState));

        scene.LifecycleState.Should().Be(SceneLifecycleState.Created);
        scene.IsInitialized.Should().BeFalse();
        scene.IsLoaded.Should().BeFalse();
        scene.IsActive.Should().BeFalse();
        obj.IsInitialized.Should().BeFalse();
        comp.IsInitialized.Should().BeFalse();

        // Initialize + repeated call
        scene.Initialize();
        scene.Initialize();
        scene.LifecycleState.Should().Be(SceneLifecycleState.Initialized);
        scene.IsInitialized.Should().BeTrue();
        scene.InitCalls.Should().Be(1);
        obj.InitCalls.Should().Be(1);
        comp.InitCalls.Should().Be(1);

        // Load + repeated call
        await scene.LoadAsync();
        await scene.LoadAsync();
        scene.LifecycleState.Should().Be(SceneLifecycleState.Loaded);
        scene.IsLoaded.Should().BeTrue();
        scene.IsActive.Should().BeFalse();
        scene.LoadCalls.Should().Be(1);

        // Updates do not run while Loaded (not yet Active)
        scene.Update(new GameTime(TimeSpan.FromMilliseconds(16), TimeSpan.FromMilliseconds(16)));
        obj.VariableUpdateCalls.Should().Be(0);
        comp.VariableUpdateCalls.Should().Be(0);

        // Activate + repeated call
        scene.Activate();
        scene.Activate();
        scene.LifecycleState.Should().Be(SceneLifecycleState.Active);
        scene.IsActive.Should().BeTrue();
        scene.ActivateCalls.Should().Be(1);
        obj.ActivateCalls.Should().Be(1);
        comp.ActivateCalls.Should().Be(1);

        // Deactivate preserves objects without destroying; reactivate does not re-initialize
        scene.Deactivate();
        scene.Deactivate();
        scene.LifecycleState.Should().Be(SceneLifecycleState.Inactive);
        scene.IsLoaded.Should().BeTrue();
        scene.IsActive.Should().BeFalse();
        scene.DeactivateCalls.Should().Be(1);
        obj.DeactivateCalls.Should().Be(1);
        comp.DeactivateCalls.Should().Be(1);
        obj.IsDestroyed.Should().BeFalse();

        scene.Activate();
        scene.LifecycleState.Should().Be(SceneLifecycleState.Active);
        obj.InitCalls.Should().Be(1);
        comp.InitCalls.Should().Be(1);
        obj.ActivateCalls.Should().Be(2);
        comp.ActivateCalls.Should().Be(2);

        // Deactivate -> Unload -> Dispose
        scene.Deactivate();
        scene.Unload();
        scene.Unload();
        scene.LifecycleState.Should().Be(SceneLifecycleState.Unloaded);
        scene.IsLoaded.Should().BeFalse();
        scene.UnloadCalls.Should().Be(1);
        obj.IsDestroyed.Should().BeTrue();
        obj.IsDisposed.Should().BeTrue();
        comp.IsDestroyed.Should().BeTrue();
        comp.IsDisposed.Should().BeTrue();

        scene.Dispose();
        scene.Dispose();
        scene.LifecycleState.Should().Be(SceneLifecycleState.Disposed);
        scene.IsDisposed.Should().BeTrue();
        scene.DisposeCalls.Should().Be(1);

        transitions.Should().ContainInOrder(
            (SceneLifecycleState.Created, SceneLifecycleState.Initializing),
            (SceneLifecycleState.Initializing, SceneLifecycleState.Initialized),
            (SceneLifecycleState.Initialized, SceneLifecycleState.Loading),
            (SceneLifecycleState.Loading, SceneLifecycleState.Loaded),
            (SceneLifecycleState.Loaded, SceneLifecycleState.Activating),
            (SceneLifecycleState.Activating, SceneLifecycleState.Active),
            (SceneLifecycleState.Active, SceneLifecycleState.Deactivating),
            (SceneLifecycleState.Deactivating, SceneLifecycleState.Inactive),
            (SceneLifecycleState.Inactive, SceneLifecycleState.Activating),
            (SceneLifecycleState.Activating, SceneLifecycleState.Active),
            (SceneLifecycleState.Active, SceneLifecycleState.Deactivating),
            (SceneLifecycleState.Deactivating, SceneLifecycleState.Inactive),
            (SceneLifecycleState.Inactive, SceneLifecycleState.Unloading),
            (SceneLifecycleState.Unloading, SceneLifecycleState.Unloaded),
            (SceneLifecycleState.Unloaded, SceneLifecycleState.Disposed));
    }

    [Test]
    public async Task SceneLifecycle_InvalidTransitions_Failures_AndCancellation_MaintainConsistentState()
    {
        var scene = new InstrumentedScene("InvalidCheck", []);

        await FluentActions.Invoking(() => scene.LoadAsync()).Should().ThrowAsync<InvalidOperationException>();
        FluentActions.Invoking(() => scene.Activate()).Should().Throw<InvalidOperationException>();
        FluentActions.Invoking(() => scene.Deactivate()).Should().Throw<InvalidOperationException>();
        FluentActions.Invoking(() => scene.Unload()).Should().Throw<InvalidOperationException>();

        scene.Initialize();
        FluentActions.Invoking(() => scene.Activate()).Should().Throw<InvalidOperationException>();
        FluentActions.Invoking(() => scene.Deactivate()).Should().Throw<InvalidOperationException>();
        FluentActions.Invoking(() => scene.Unload()).Should().Throw<InvalidOperationException>();

        await scene.LoadAsync();
        FluentActions.Invoking(() => scene.Deactivate()).Should().Throw<InvalidOperationException>();

        scene.Activate();
        // Unload while Active requires Deactivate first
        FluentActions.Invoking(() => scene.Unload()).Should().Throw<InvalidOperationException>();

        scene.Deactivate();
        scene.Unload();
        FluentActions.Invoking(() => scene.Initialize()).Should().Throw<InvalidOperationException>();
        await FluentActions.Invoking(() => scene.LoadAsync()).Should().ThrowAsync<InvalidOperationException>();
        FluentActions.Invoking(() => scene.Activate()).Should().Throw<InvalidOperationException>();

        scene.Dispose();
        FluentActions.Invoking(() => scene.Initialize()).Should().Throw<ObjectDisposedException>();
        await FluentActions.Invoking(() => scene.LoadAsync()).Should().ThrowAsync<ObjectDisposedException>();
        FluentActions.Invoking(() => scene.Activate()).Should().Throw<ObjectDisposedException>();

        // Failed initialization rolls back to Created and cleans up partial objects
        InstrumentedObject? partialInitObj = null;
        var failingInitScene = new InstrumentedScene("FailInit", [])
        {
            OnInitializeAction = s =>
            {
                partialInitObj = new InstrumentedObject("PartialInit", []);
                s.Add(partialInitObj);
                throw new InvalidOperationException("Init failure");
            }
        };

        FluentActions.Invoking(() => failingInitScene.Initialize()).Should().Throw<InvalidOperationException>();
        failingInitScene.LifecycleState.Should().Be(SceneLifecycleState.Created);
        failingInitScene.GameObjectsSnapshot.Should().BeEmpty();
        partialInitObj!.IsDisposed.Should().BeTrue();

        // Failed loading releases load resources and rolls back to Initialized
        InstrumentedObject? partialLoadObj = null;
        var failingLoadScene = new InstrumentedScene("FailLoad", [])
        {
            OnLoadHandler = (s, _) =>
            {
                partialLoadObj = new InstrumentedObject("PartialLoad", []);
                s.Add(partialLoadObj);
                throw new InvalidOperationException("Load failure");
            }
        };
        failingLoadScene.Initialize();
        await FluentActions.Invoking(() => failingLoadScene.LoadAsync()).Should().ThrowAsync<InvalidOperationException>();
        failingLoadScene.LifecycleState.Should().Be(SceneLifecycleState.Initialized);
        failingLoadScene.UnloadCalls.Should().Be(1);
        partialLoadObj!.IsDisposed.Should().BeTrue();

        // Cancelled loading rolls back to Initialized
        using var cts = new CancellationTokenSource();
        var cancellableScene = new InstrumentedScene("CancelLoad", [])
        {
            OnLoadHandler = async (_, ct) =>
            {
                cts.Cancel();
                await Task.Yield();
                ct.ThrowIfCancellationRequested();
            }
        };
        cancellableScene.Initialize();
        await FluentActions.Invoking(() => cancellableScene.LoadAsync(cts.Token)).Should().ThrowAsync<OperationCanceledException>();
        cancellableScene.LifecycleState.Should().Be(SceneLifecycleState.Initialized);
    }

    [Test]
    public async Task SceneManager_Registration_Scopes_ImmediateDeferredConcurrentAndFailedTransitions_AreDeterministic()
    {
        var disposedTokens = new List<string>();
        var services = new ServiceCollection();
        services.AddScoped(_ => new ScopedTracker(disposedTokens));
        services.AddTransient<ScopedTestSceneA>();
        services.AddTransient<ScopedTestSceneB>();
        using var provider = services.BuildServiceProvider();

        var surface = new Fake2DSurface();
        using var manager = new GameSceneManager(provider.GetRequiredService<IServiceScopeFactory>());
        manager.AttachSurface(surface);
        manager.RegisterScene<ScopedTestSceneA>("SceneA");
        manager.RegisterScene<ScopedTestSceneB>("SceneB");

        // Initial activation
        var sceneA = (ScopedTestSceneA)await manager.TransitionToAsync("SceneA");
        manager.Start();
        sceneA.LifecycleState.Should().Be(SceneLifecycleState.Active);
        surface.Scene.Should().BeSameAs(sceneA);

        // Failed replacement preserves SceneA and its scoped dependency while disposing failed candidate scope
        manager.RegisterScene("BrokenScene", (sp, _) =>
        {
            var tracker = sp!.GetRequiredService<ScopedTracker>();
            tracker.Label = "BrokenScope";
            return Task.FromResult<IGameScene>(new InstrumentedScene("Broken", [])
            {
                OnLoadHandler = (_, _) => throw new InvalidOperationException("Replacement failed")
            });
        });

        await FluentActions.Invoking(() => manager.TransitionToAsync("BrokenScene"))
            .Should().ThrowAsync<InvalidOperationException>();

        manager.CurrentScene.Should().BeSameAs(sceneA);
        sceneA.LifecycleState.Should().Be(SceneLifecycleState.Active);
        sceneA.Tracker.IsDisposed.Should().BeFalse();
        disposedTokens.Should().Contain("BrokenScope");

        // Concurrent immediate transition is rejected while one is in-flight
        var loadGate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var enteredLoad = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        manager.RegisterScene("SlowScene", (_, _) => Task.FromResult<IGameScene>(new InstrumentedScene("Slow", [])
        {
            OnLoadHandler = async (_, ct) =>
            {
                enteredLoad.TrySetResult();
                await loadGate.Task.WaitAsync(ct);
            }
        }));

        var inFlightTransition = manager.TransitionToAsync("SlowScene");
        await enteredLoad.Task;
        manager.IsTransitionInProgress.Should().BeTrue();
        await FluentActions.Invoking(() => manager.TransitionToAsync("SceneB"))
            .Should().ThrowAsync<InvalidOperationException>();

        loadGate.SetResult();
        var slowScene = await inFlightTransition;
        manager.CurrentScene.Should().BeSameAs(slowScene);
        sceneA.IsDisposed.Should().BeTrue();
        sceneA.Tracker.IsDisposed.Should().BeTrue();

        // Repeated deferred transition requests: last request supersedes earlier pending request
        var deferredA = manager.TransitionToAsync(
            "SceneA",
            new SceneTransitionOptions { Mode = SceneTransitionMode.Deferred });
        var deferredB = manager.TransitionToAsync(
            "SceneB",
            new SceneTransitionOptions { Mode = SceneTransitionMode.Deferred });

        await FluentActions.Invoking(() => deferredA).Should().ThrowAsync<TaskCanceledException>();
        manager.HasPendingTransition.Should().BeTrue();

        (await manager.ExecutePendingTransitionsAsync()).Should().BeTrue();
        var committedB = (ScopedTestSceneB)await deferredB;
        manager.CurrentScene.Should().BeSameAs(committedB);
        committedB.LifecycleState.Should().Be(SceneLifecycleState.Active);
        slowScene.IsDisposed.Should().BeTrue();

        // Cancelled deferred transition before execution leaves current scene intact
        using var cancelDeferredCts = new CancellationTokenSource();
        var cancelledDeferredTask = manager.TransitionToAsync(
            "SceneA",
            new SceneTransitionOptions { Mode = SceneTransitionMode.Deferred },
            cancelDeferredCts.Token);
        cancelDeferredCts.Cancel();
        await FluentActions.Invoking(() => cancelledDeferredTask).Should().ThrowAsync<TaskCanceledException>();
        manager.HasPendingTransition.Should().BeFalse();
        manager.CurrentScene.Should().BeSameAs(committedB);

        // Manager disposal disposes active scene and its scope
        manager.Dispose();
        committedB.IsDisposed.Should().BeTrue();
        committedB.Tracker.IsDisposed.Should().BeTrue();
        surface.Scene.Should().BeNull();
    }

    [Test]
    public void ObjectAndComponentLifecycle_Ownership_Ordering_ActiveEnabledVisible_AndRemovalWork()
    {
        var log = new List<string>();
        using var scene = new InstrumentedScene("Arena", log);
        scene.Initialize();
        scene.LoadAsync().GetAwaiter().GetResult();
        scene.Activate();

        var parent = new InstrumentedObject("Parent", log);
        var comp1 = new InstrumentedComponent("Comp1", log);
        var comp2 = new InstrumentedComponent("Comp2", log);
        parent.AddComponent(comp1);
        parent.AddComponent(comp2);

        // Duplicate component attachment & cross-owner attachment rejected
        FluentActions.Invoking(() => parent.AddComponent(comp1)).Should().Throw<InvalidOperationException>();
        var otherObject = new InstrumentedObject("Other", log);
        FluentActions.Invoking(() => otherObject.AddComponent(comp1)).Should().Throw<InvalidOperationException>();

        var child = new InstrumentedObject("Child", log);
        parent.Add(child);

        // Duplicate object attachment, foreign parent attachment, and cycle rejected
        FluentActions.Invoking(() => parent.Add(child)).Should().Throw<InvalidOperationException>();
        FluentActions.Invoking(() => otherObject.Add(child)).Should().Throw<InvalidOperationException>();
        FluentActions.Invoking(() => child.Add(parent)).Should().Throw<ArgumentException>();
        FluentActions.Invoking(() => parent.SetParent(child)).Should().Throw<ArgumentException>();

        scene.Add(parent);
        parent.Parent.Should().BeSameAs(scene);
        parent.CurrentScene.Should().BeSameAs(scene);
        child.CurrentScene.Should().BeSameAs(scene);
        parent.InitCalls.Should().Be(1);
        child.InitCalls.Should().Be(1);
        comp1.InitCalls.Should().Be(1);
        comp2.InitCalls.Should().Be(1);
        comp1.IsActive.Should().BeTrue();
        comp2.IsActive.Should().BeTrue();

        log.Clear();
        var fixedTime = new GameTime(TimeSpan.FromMilliseconds(16), TimeSpan.FromMilliseconds(16), isFixedTimeStep: true);
        var varTime = new GameTime(TimeSpan.FromMilliseconds(16), TimeSpan.FromMilliseconds(16), isFixedTimeStep: false);
        scene.FixedUpdate(fixedTime);
        scene.Update(varTime);

        log.Should().Equal(
            "Comp1:FixedUpdate",
            "Comp2:FixedUpdate",
            "Parent:FixedUpdate",
            "Child:FixedUpdate",
            "Comp1:Update",
            "Comp2:Update",
            "Parent:Update",
            "Child:Update");

        // Disabling a component suppresses its updates without affecting sibling components or owner
        comp1.IsEnabled = false;
        comp1.IsActive.Should().BeFalse();
        log.Clear();
        scene.Update(varTime);
        log.Should().Equal("Comp2:Update", "Parent:Update", "Child:Update");

        // Invisible object still updates, but does not render
        child.IsVisible = false;
        var canvas = new FakeCanvas();
        ((IDrawable)scene).Draw(canvas, new RectF(0, 0, 100, 100));
        parent.RenderCalls.Should().Be(1);
        child.RenderCalls.Should().Be(0);
        scene.Update(varTime);
        child.VariableUpdateCalls.Should().Be(3);

        // Inactive parent suppresses both updates and rendering for itself and all descendants
        child.IsVisible = true;
        parent.IsActive = false;
        child.IsActive.Should().BeTrue();
        child.IsActiveInHierarchy.Should().BeFalse();
        comp2.IsActive.Should().BeFalse();

        log.Clear();
        scene.Update(varTime);
        ((IDrawable)scene).Draw(canvas, new RectF(0, 0, 100, 100));
        log.Should().BeEmpty();
        parent.RenderCalls.Should().Be(1);
        child.RenderCalls.Should().Be(0);

        // Removing and reattaching object & component preserves once-only initialization
        parent.IsActive = true;
        parent.RemoveComponent(comp2).Should().BeTrue();
        comp2.Owner.Should().BeNull();
        comp2.IsDisposed.Should().BeFalse();
        parent.AddComponent(comp2);
        comp2.InitCalls.Should().Be(1);

        scene.Remove(parent);
        parent.Parent.Should().BeNull();
        parent.CurrentScene.Should().BeNull();
        child.CurrentScene.Should().BeNull();
        parent.IsDestroyed.Should().BeFalse();
        scene.Add(parent);
        parent.InitCalls.Should().Be(1);
        child.InitCalls.Should().Be(1);

        // Disposed components and objects cannot be reattached
        parent.RemoveComponent(comp1);
        comp1.Dispose();
        FluentActions.Invoking(() => parent.AddComponent(comp1)).Should().Throw<ObjectDisposedException>();

        scene.Remove(otherObject);
        otherObject.Dispose();
        FluentActions.Invoking(() => scene.Add(otherObject)).Should().Throw<ObjectDisposedException>();
    }

    [Test]
    public void DeferredDestruction_AndCollectionMutationDuringIteration_AreSafeAndPreventPostDestructionCallbacks()
    {
        var log = new List<string>();
        using var scene = new InstrumentedScene("MutationScene", log);
        scene.Initialize();
        scene.LoadAsync().GetAwaiter().GetResult();
        scene.Activate();

        var parentToDestroy = new InstrumentedObject("DoomedParent", log);
        var childOfDoomed = new InstrumentedObject("DoomedChild", log);
        var childComp = new InstrumentedComponent("DoomedChildComp", log);
        childOfDoomed.AddComponent(childComp);
        parentToDestroy.Add(childOfDoomed);

        var siblingVictim = new InstrumentedObject("SiblingVictim", log);
        var victimComp1 = new InstrumentedComponent("VictimComp1", log);
        var victimComp2 = new InstrumentedComponent("VictimComp2", log);
        victimComp1.OnUpdateAction = _ =>
        {
            // Destroy sibling component during component iteration; VictimComp2 must not execute!
            victimComp2.Destroy();
            victimComp2.Destroy(); // Duplicate request is idempotent
        };
        siblingVictim.AddComponent(victimComp1);
        siblingVictim.AddComponent(victimComp2);

        var earlyUpdatedChild = new InstrumentedObject("ReparentedMover", log);
        var lateContainer = new InstrumentedObject("LateContainer", log);
        InstrumentedObject? dynamicallyAddedObject = null;
        InstrumentedComponent? dynamicallyAddedComponent = null;

        var mutator = new InstrumentedObject("Mutator", log);
        mutator.OnUpdateAction = _ =>
        {
            // 1. Reparent an already-updated object into a not-yet-visited container -> must NOT update twice!
            earlyUpdatedChild.SetParent(lateContainer);

            // 2. Request deferred destruction of an upcoming parent object + duplicate request
            parentToDestroy.Destroy();
            parentToDestroy.Destroy();
            childOfDoomed.Destroy();

            // 3. Add a new object and a new component mid-pass -> initialized/activated immediately, updates on NEXT pass
            dynamicallyAddedObject = new InstrumentedObject("DynamicObj", log);
            lateContainer.Add(dynamicallyAddedObject);

            dynamicallyAddedComponent = new InstrumentedComponent("DynamicComp", log);
            lateContainer.AddComponent(dynamicallyAddedComponent);
        };

        scene.Add(earlyUpdatedChild);
        scene.Add(mutator);
        scene.Add(parentToDestroy);
        scene.Add(siblingVictim);
        scene.Add(lateContainer);

        log.Clear();
        var step1 = new GameTime(TimeSpan.FromMilliseconds(16), TimeSpan.FromMilliseconds(16));
        scene.Update(step1);

        // ReparentedMover updated exactly once before Mutator reparented it under LateContainer
        earlyUpdatedChild.VariableUpdateCalls.Should().Be(1);
        earlyUpdatedChild.Parent.Should().BeSameAs(lateContainer);

        // DoomedParent, DoomedChild, and DoomedChildComp received ZERO update callbacks after Destroy() and were disposed at safe boundary
        parentToDestroy.VariableUpdateCalls.Should().Be(0);
        childOfDoomed.VariableUpdateCalls.Should().Be(0);
        childComp.VariableUpdateCalls.Should().Be(0);
        parentToDestroy.IsDestroyed.Should().BeTrue();
        parentToDestroy.IsDisposed.Should().BeTrue();
        parentToDestroy.DisposeCalls.Should().Be(1);
        childOfDoomed.IsDestroyed.Should().BeTrue();
        childOfDoomed.DisposeCalls.Should().Be(1);
        childComp.IsDestroyed.Should().BeTrue();
        childComp.DisposeCalls.Should().Be(1);
        scene.GameObjectsSnapshot.Should().NotContain(parentToDestroy);

        // VictimComp2 was destroyed during component iteration of SiblingVictim -> never updated and detached/disposed cleanly
        victimComp2.VariableUpdateCalls.Should().Be(0);
        victimComp2.IsDestroyed.Should().BeTrue();
        victimComp2.DisposeCalls.Should().Be(1);
        siblingVictim.Components.Should().ContainSingle().Which.Should().BeSameAs(victimComp1);

        // Dynamically added object & component initialized/activated in pass 1, and begin updating in pass 2
        dynamicallyAddedObject!.IsInitialized.Should().BeTrue();
        dynamicallyAddedObject.VariableUpdateCalls.Should().Be(0);
        dynamicallyAddedComponent!.IsInitialized.Should().BeTrue();
        dynamicallyAddedComponent.VariableUpdateCalls.Should().Be(0);

        mutator.OnUpdateAction = null;
        victimComp1.OnUpdateAction = null;

        var step2 = new GameTime(TimeSpan.FromMilliseconds(32), TimeSpan.FromMilliseconds(16));
        scene.Update(step2);
        dynamicallyAddedObject.VariableUpdateCalls.Should().Be(1);
        dynamicallyAddedComponent.VariableUpdateCalls.Should().Be(1);

        // FixedUpdate deferred destruction also flushes at fixed-step boundary
        var fixedDoomed = new InstrumentedObject("FixedDoomed", log);
        fixedDoomed.OnFixedUpdateAction = _ => fixedDoomed.Destroy();
        scene.Add(fixedDoomed);

        scene.FixedUpdate(new GameTime(TimeSpan.FromMilliseconds(16), TimeSpan.FromMilliseconds(16), isFixedTimeStep: true));
        fixedDoomed.FixedUpdateCalls.Should().Be(1);
        fixedDoomed.IsDestroyed.Should().BeTrue();
        fixedDoomed.IsDisposed.Should().BeTrue();
        scene.GameObjectsSnapshot.Should().NotContain(fixedDoomed);
    }

    [Test]
    public void ObjectAndComponentRemovalDuringIteration_SkipsRemovedUnvisitedSiblings_WithoutDestroyingThem()
    {
        var log = new List<string>();
        using var scene = new InstrumentedScene("RemovalIteration", log);
        scene.Initialize();
        scene.LoadAsync().GetAwaiter().GetResult();
        scene.Activate();

        var removerObj = new InstrumentedObject("Remover", log);
        var unvisitedRemovedObj = new InstrumentedObject("RemovedSibling", log);

        var compHolder = new InstrumentedObject("CompHolder", log);
        var compRemover = new InstrumentedComponent("CompRemover", log);
        var compRemoved = new InstrumentedComponent("CompRemoved", log);

        removerObj.OnUpdateAction = _ => scene.Remove(unvisitedRemovedObj);
        compRemover.OnUpdateAction = _ => compHolder.RemoveComponent(compRemoved);

        compHolder.AddComponent(compRemover);
        compHolder.AddComponent(compRemoved);

        scene.Add(removerObj);
        scene.Add(unvisitedRemovedObj);
        scene.Add(compHolder);

        scene.Update(new GameTime(TimeSpan.FromMilliseconds(16), TimeSpan.FromMilliseconds(16)));

        unvisitedRemovedObj.VariableUpdateCalls.Should().Be(0);
        unvisitedRemovedObj.Parent.Should().BeNull();
        unvisitedRemovedObj.IsDestroyed.Should().BeFalse();
        unvisitedRemovedObj.IsDisposed.Should().BeFalse();

        compRemoved.VariableUpdateCalls.Should().Be(0);
        compRemoved.Owner.Should().BeNull();
        compRemoved.IsDestroyed.Should().BeFalse();
        compRemoved.IsDisposed.Should().BeFalse();
    }

    [Test]
    public async Task SceneManager_RetainedInactiveScene_ReactivatesWithoutReinitializing_AndDisposesOnShutdown()
    {
        var log = new List<string>();
        var scene1 = new InstrumentedScene("HubScene", log);
        var hubObject = new InstrumentedObject("HubNpc", log);
        scene1.Add(hubObject);

        var scene2 = new InstrumentedScene("SubMenuScene", log);

        var manager = new GameSceneManager();
        await manager.TransitionToAsync(scene1);
        manager.Start();

        scene1.LifecycleState.Should().Be(SceneLifecycleState.Active);
        hubObject.InitCalls.Should().Be(1);

        // Switch to scene2 while keeping scene1 cached in Inactive state
        await manager.TransitionToAsync(
            scene2,
            new SceneTransitionOptions
            {
                Mode = SceneTransitionMode.Immediate,
                UnloadPreviousScene = false
            });

        scene1.LifecycleState.Should().Be(SceneLifecycleState.Inactive);
        scene1.IsDisposed.Should().BeFalse();
        hubObject.IsDestroyed.Should().BeFalse();
        scene2.LifecycleState.Should().Be(SceneLifecycleState.Active);

        // Switch back to retained scene1 instance -> re-activates without re-initializing or re-loading
        await manager.TransitionToAsync(scene1);
        scene1.LifecycleState.Should().Be(SceneLifecycleState.Active);
        scene1.InitCalls.Should().Be(1);
        scene1.LoadCalls.Should().Be(1);
        hubObject.InitCalls.Should().Be(1);
        scene2.IsDisposed.Should().BeTrue();

        // Retain scene1 again and verify manager.Dispose() cleans up both current and retained inactive scenes
        var scene3 = new InstrumentedScene("FinaleScene", log);
        await manager.TransitionToAsync(
            scene3,
            new SceneTransitionOptions
            {
                Mode = SceneTransitionMode.Immediate,
                UnloadPreviousScene = false
            });

        manager.Dispose();
        scene3.IsDisposed.Should().BeTrue();
        scene1.IsDisposed.Should().BeTrue();
    }

    [Test]
    public async Task Host2DIntegration_DeferredTransitionFromComponent_PauseTransitions_AndShutdown_AreDeterministic()
    {
        var clock = new TestClock();
        var scheduler = new ManualGameUpdateScheduler();
        var surface = new Fake2DSurface();
        var log = new List<string>();

        using var game = new MultiSceneTestGame2D(surface, log);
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
        game.CurrentScene!.Name.Should().Be("Level1");
        game.CurrentScene.LifecycleState.Should().Be(SceneLifecycleState.Active);

        // Tick 1: component inside Level1 requests deferred transition to Level2 mid-Update
        clock.Advance(TimeSpan.FromMilliseconds(16));
        scheduler.TriggerTick().Should().BeTrue();

        game.CurrentScene!.Name.Should().Be("Level2");
        game.CurrentScene.LifecycleState.Should().Be(SceneLifecycleState.Active);
        surface.Scene.Should().BeSameAs(game.CurrentScene);
        game.Level1CompletedUpdateAfterRequest.Should().BeTrue();

        // Transition while Paused
        host.Pause();
        await game.SceneManager.TransitionToAsync("Level1");
        game.CurrentScene!.Name.Should().Be("Level1");
        game.CurrentScene.LifecycleState.Should().Be(SceneLifecycleState.Active);

        var activeBeforeShutdown = game.CurrentScene;
        await host.ShutdownAsync();
        activeBeforeShutdown.IsDisposed.Should().BeTrue();
        game.CurrentScene.Should().BeNull();
        surface.Scene.Should().BeNull();
    }

    private sealed class TestClock : IGameClock
    {
        public TimeSpan CurrentTime { get; private set; }
        public void Advance(TimeSpan delta) => CurrentTime += delta;
    }

    private sealed class MultiSceneTestGame2D : SceneGame2D
    {
        private readonly List<string> log;

        public MultiSceneTestGame2D(IGameSurface2D surface, List<string> log)
            : base(surface)
        {
            this.log = log;
            SceneManager.RegisterScene("Level1", CreateLevel1);
            SceneManager.RegisterScene("Level2", () => new InstrumentedScene("Level2", this.log));
        }

        public bool Level1CompletedUpdateAfterRequest { get; private set; }

        protected override async Task OnLoadAsync(CancellationToken cancellationToken = default)
        {
            await SceneManager.TransitionToAsync(
                "Level1",
                new SceneTransitionOptions { ActivateIncomingScene = false },
                cancellationToken);
        }

        private IGameScene CreateLevel1()
        {
            var scene = new InstrumentedScene("Level1", log);
            var trigger = new InstrumentedObject("Portal", log);
            var triggerComp = new InstrumentedComponent("PortalTrigger", log)
            {
                OnUpdateAction = _ =>
                {
                    if (!SceneManager.HasPendingTransition)
                    {
                        SceneManager.RequestTransition("Level2");
                        // Verify Level1 is still active and intact for the rest of the current Update frame!
                        if (ReferenceEquals(SceneManager.CurrentScene, scene) && scene.IsActive)
                        {
                            Level1CompletedUpdateAfterRequest = true;
                        }
                    }
                }
            };
            trigger.AddComponent(triggerComp);
            scene.Add(trigger);
            return scene;
        }
    }

    private sealed class Fake2DSurface : IGameSurface2D
    {
        public IGameScene? Scene { get; set; }
        public int RedrawCount { get; private set; }
        public void RequestRedraw() => RedrawCount++;
    }

    private sealed class ScopedTracker(List<string> disposedLog) : IDisposable
    {
        public string Label { get; set; } = Guid.NewGuid().ToString("N");
        public bool IsDisposed { get; private set; }

        public void Dispose()
        {
            if (IsDisposed)
                return;
            IsDisposed = true;
            disposedLog.Add(Label);
        }
    }

    private sealed class ScopedTestSceneA : GameScene
    {
        public ScopedTestSceneA(ScopedTracker tracker)
        {
            Tracker = tracker;
            Tracker.Label = "SceneAScope";
        }

        public ScopedTracker Tracker { get; }
    }

    private sealed class ScopedTestSceneB : GameScene
    {
        public ScopedTestSceneB(ScopedTracker tracker)
        {
            Tracker = tracker;
            Tracker.Label = "SceneBScope";
        }

        public ScopedTracker Tracker { get; }
    }

    private sealed class InstrumentedScene(string name, List<string> log) : GameScene
    {
        public int InitCalls { get; private set; }
        public int LoadCalls { get; private set; }
        public int ActivateCalls { get; private set; }
        public int DeactivateCalls { get; private set; }
        public int UnloadCalls { get; private set; }
        public int DisposeCalls { get; private set; }

        public Action<InstrumentedScene>? OnInitializeAction { get; init; }
        public Func<InstrumentedScene, CancellationToken, Task>? OnLoadHandler { get; init; }

        protected override void OnInitialize()
        {
            Name = name;
            InitCalls++;
            log.Add($"{name}:Init");
            OnInitializeAction?.Invoke(this);
        }

        protected override async Task OnLoadAsync(CancellationToken cancellationToken = default)
        {
            LoadCalls++;
            log.Add($"{name}:Load");
            if (OnLoadHandler is not null)
            {
                await OnLoadHandler(this, cancellationToken);
            }
        }

        protected override void OnActivated()
        {
            ActivateCalls++;
            log.Add($"{name}:Activate");
        }

        protected override void OnDeactivated()
        {
            DeactivateCalls++;
            log.Add($"{name}:Deactivate");
        }

        protected override void OnUnload()
        {
            UnloadCalls++;
            log.Add($"{name}:Unload");
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
                DisposeCalls++;
            base.Dispose(disposing);
        }
    }

    private sealed class InstrumentedObject : GameObject
    {
        private readonly List<string> log;

        public InstrumentedObject(string name, List<string> log)
        {
            Name = name;
            this.log = log;
        }

        public int InitCalls { get; private set; }
        public int ActivateCalls { get; private set; }
        public int DeactivateCalls { get; private set; }
        public int FixedUpdateCalls { get; private set; }
        public int VariableUpdateCalls { get; private set; }
        public int RenderCalls { get; private set; }
        public int DestroyCalls { get; private set; }
        public int DisposeCalls { get; private set; }

        public Action<GameTime>? OnFixedUpdateAction { get; set; }
        public Action<GameTime>? OnUpdateAction { get; set; }

        protected override void OnInitialize()
        {
            InitCalls++;
            log.Add($"{Name}:Init");
        }

        protected override void OnActivated()
        {
            ActivateCalls++;
            log.Add($"{Name}:Activate");
        }

        protected override void OnDeactivated()
        {
            DeactivateCalls++;
            log.Add($"{Name}:Deactivate");
        }

        protected override void OnFixedUpdate(GameTime gameTime)
        {
            FixedUpdateCalls++;
            log.Add($"{Name}:FixedUpdate");
            OnFixedUpdateAction?.Invoke(gameTime);
        }

        protected override void OnUpdate(GameTime gameTime)
        {
            VariableUpdateCalls++;
            log.Add($"{Name}:Update");
            OnUpdateAction?.Invoke(gameTime);
        }

        public override void Render(ICanvas canvas, RectF dimensions)
        {
            RenderCalls++;
            base.Render(canvas, dimensions);
        }

        protected override void OnDestroyed()
        {
            DestroyCalls++;
            log.Add($"{Name}:Destroyed");
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
                DisposeCalls++;
            base.Dispose(disposing);
        }
    }

    private sealed class InstrumentedComponent(string label, List<string> log) : GameComponent<GameObject>
    {
        public int InitCalls { get; private set; }
        public int ActivateCalls { get; private set; }
        public int DeactivateCalls { get; private set; }
        public int FixedUpdateCalls { get; private set; }
        public int VariableUpdateCalls { get; private set; }
        public int DestroyCalls { get; private set; }
        public int DisposeCalls { get; private set; }

        public Action<GameTime>? OnUpdateAction { get; set; }

        protected override void OnInitialize()
        {
            InitCalls++;
            log.Add($"{label}:Init");
        }

        protected override void OnActivated()
        {
            ActivateCalls++;
            log.Add($"{label}:Activate");
        }

        protected override void OnDeactivated()
        {
            DeactivateCalls++;
            log.Add($"{label}:Deactivate");
        }

        protected override void FixedUpdate(GameTime gameTime)
        {
            FixedUpdateCalls++;
            log.Add($"{label}:FixedUpdate");
        }

        protected override void Update(GameTime gameTime)
        {
            VariableUpdateCalls++;
            log.Add($"{label}:Update");
            OnUpdateAction?.Invoke(gameTime);
        }

        protected override void OnDestroyed()
        {
            DestroyCalls++;
            log.Add($"{label}:Destroyed");
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
                DisposeCalls++;
            base.Dispose(disposing);
        }
    }

    private sealed class FakeCanvas : ICanvas
    {
        public float DisplayScale { get; set; } = 1f;
        public float StrokeSize { get; set; }
        public float MiterLimit { get; set; }
        public Color StrokeColor { get; set; } = Colors.Black;
        public LineCap StrokeLineCap { get; set; }
        public LineJoin StrokeLineJoin { get; set; }
        public float[] StrokeDashPattern { get; set; } = [];
        public float StrokeDashOffset { get; set; }
        public Color FillColor { get; set; } = Colors.Black;
        public Color FontColor { get; set; } = Colors.Black;
        public Microsoft.Maui.Graphics.IFont Font { get; set; } = Microsoft.Maui.Graphics.Font.Default;
        public float FontSize { get; set; } = 12f;
        public float Alpha { get; set; } = 1f;
        public bool Antialias { get; set; } = true;
        public BlendMode BlendMode { get; set; }

        public void ClipPath(PathF path, WindingMode windingMode = WindingMode.NonZero) { }
        public void ClipRectangle(float x, float y, float width, float height) { }
        public void ConcatTransform(System.Numerics.Matrix3x2 transform) { }
        public void ConcatenateTransform(System.Numerics.Matrix3x2 transform) { }
        public void DrawArc(float x, float y, float width, float height, float startAngle, float endAngle, bool clockwise, bool closed) { }
        public void DrawEllipse(float x, float y, float width, float height) { }
        public void DrawImage(Microsoft.Maui.Graphics.IImage image, float x, float y, float width, float height) { }
        public void DrawLine(float x1, float y1, float x2, float y2) { }
        public void DrawPath(PathF path) { }
        public void DrawRectangle(float x, float y, float width, float height) { }
        public void DrawRoundedRectangle(float x, float y, float width, float height, float cornerRadius) { }
        public void DrawString(string value, float x, float y, HorizontalAlignment horizontalAlignment) { }
        public void DrawString(string value, float x, float y, float width, float height, HorizontalAlignment horizontalAlignment, VerticalAlignment verticalAlignment, TextFlow textFlow = TextFlow.ClipBounds, float lineSpacingAdjustment = 0) { }
        public void DrawText(Microsoft.Maui.Graphics.Text.IAttributedText value, float x, float y, float width, float height) { }
        public void FillArc(float x, float y, float width, float height, float startAngle, float endAngle, bool clockwise) { }
        public void FillEllipse(float x, float y, float width, float height) { }
        public void FillPath(PathF path, WindingMode windingMode) { }
        public void FillRectangle(float x, float y, float width, float height) { }
        public void FillRoundedRectangle(float x, float y, float width, float height, float cornerRadius) { }
        public SizeF GetStringSize(string value, Microsoft.Maui.Graphics.IFont font, float fontSize) => SizeF.Zero;
        public SizeF GetStringSize(string value, Microsoft.Maui.Graphics.IFont font, float fontSize, HorizontalAlignment horizontalAlignment, VerticalAlignment verticalAlignment) => SizeF.Zero;
        public void ResetState() { }
        public bool RestoreState() => true;
        public void Rotate(float degrees, float x, float y) { }
        public void Rotate(float degrees) { }
        public void SaveState() { }
        public void Scale(float sx, float sy) { }
        public void SetFillPaint(Paint paint, RectF rectangle) { }
        public void SetShadow(SizeF offset, float blur, Color color) { }
        public void SubtractFromClip(float x, float y, float width, float height) { }
        public void Translate(float tx, float ty) { }
    }
}
