#nullable enable

using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using FluentAssertions;
using Microsoft.Maui.Dispatching;
using Microsoft.Maui.Graphics;
using NUnit.Framework;
using Orbit.Engine.Tests.Mocks;

namespace Orbit.Engine.Tests;

[TestFixture]
public class UnifiedGameRuntimeTests
{
    [Test]
    public async Task Lifecycle_FullSequence_TransitionsDeterministically()
    {
        var clock = new FakeClock();
        var scheduler = new ManualGameUpdateScheduler();
        var game = new RecordingGame();
        var transitions = new List<(GameLifecycleState Previous, GameLifecycleState Current)>();

        using var host = new GameHost(game, clock: clock, scheduler: scheduler);
        host.StateChanged += (_, e) => transitions.Add((e.PreviousState, e.CurrentState));

        host.State.Should().Be(GameLifecycleState.Uninitialized);
        game.State.Should().Be(GameLifecycleState.Uninitialized);

        await host.InitializeAsync();
        host.State.Should().Be(GameLifecycleState.Initialized);
        game.InitializeCount.Should().Be(1);

        await host.LoadAsync();
        host.State.Should().Be(GameLifecycleState.Ready);
        game.LoadCount.Should().Be(1);

        host.Start();
        host.State.Should().Be(GameLifecycleState.Running);
        scheduler.IsRunning.Should().BeTrue();
        game.StartedCount.Should().Be(1);

        host.Pause();
        host.State.Should().Be(GameLifecycleState.Paused);
        scheduler.IsRunning.Should().BeFalse();
        game.PausedCount.Should().Be(1);

        host.Resume();
        host.State.Should().Be(GameLifecycleState.Running);
        scheduler.IsRunning.Should().BeTrue();
        game.ResumedCount.Should().Be(1);

        host.Stop();
        host.State.Should().Be(GameLifecycleState.Stopped);
        scheduler.IsRunning.Should().BeFalse();
        game.StoppedCount.Should().Be(1);

        // Restart from Stopped before Shutdown
        host.Start();
        host.State.Should().Be(GameLifecycleState.Running);
        game.StartedCount.Should().Be(2);

        await host.ShutdownAsync();
        host.State.Should().Be(GameLifecycleState.Stopped);
        host.IsShutDown.Should().BeTrue();
        scheduler.IsRunning.Should().BeFalse();
        game.UnloadCount.Should().Be(1);
        game.ShutdownCount.Should().Be(1);

        host.Dispose();
        host.State.Should().Be(GameLifecycleState.Disposed);
        game.IsDisposed.Should().BeTrue();

        transitions.Should().ContainInOrder(
            (GameLifecycleState.Uninitialized, GameLifecycleState.Initializing),
            (GameLifecycleState.Initializing, GameLifecycleState.Initialized),
            (GameLifecycleState.Initialized, GameLifecycleState.Loading),
            (GameLifecycleState.Loading, GameLifecycleState.Ready),
            (GameLifecycleState.Ready, GameLifecycleState.Running),
            (GameLifecycleState.Running, GameLifecycleState.Paused),
            (GameLifecycleState.Paused, GameLifecycleState.Running),
            (GameLifecycleState.Running, GameLifecycleState.Stopping),
            (GameLifecycleState.Stopping, GameLifecycleState.Stopped),
            (GameLifecycleState.Stopped, GameLifecycleState.Running),
            (GameLifecycleState.Running, GameLifecycleState.Stopping),
            (GameLifecycleState.Stopping, GameLifecycleState.Stopped),
            (GameLifecycleState.Stopped, GameLifecycleState.Disposed));
    }

    [Test]
    public async Task Lifecycle_RepeatedCalls_AreIdempotentAndDoNotDuplicateScheduling()
    {
        var clock = new FakeClock();
        var scheduler = new ManualGameUpdateScheduler();
        var game = new RecordingGame();
        await using var host = new GameHost(game, clock: clock, scheduler: scheduler);

        await host.InitializeAsync();
        await host.InitializeAsync();
        game.InitializeCount.Should().Be(1);

        await host.LoadAsync();
        await host.LoadAsync();
        game.LoadCount.Should().Be(1);

        host.Start();
        host.Start();
        game.StartedCount.Should().Be(1);
        scheduler.ActivationCount.Should().Be(1);

        host.Pause();
        host.Pause();
        game.PausedCount.Should().Be(1);

        host.Resume();
        host.Resume();
        game.ResumedCount.Should().Be(1);
        scheduler.ActivationCount.Should().Be(2);

        host.Stop();
        host.Stop();
        game.StoppedCount.Should().Be(1);

        await host.ShutdownAsync();
        await host.ShutdownAsync();
        game.UnloadCount.Should().Be(1);
        game.ShutdownCount.Should().Be(1);

        await host.DisposeAsync();
        await host.DisposeAsync();
        host.Dispose();
        game.DisposeCount.Should().Be(1);
    }

    [Test]
    public async Task Lifecycle_InvalidTransitions_ThrowDeterministicExceptions()
    {
        var game = new RecordingGame();
        using var host = new GameHost(game, clock: new FakeClock(), scheduler: new ManualGameUpdateScheduler());

        await FluentActions.Invoking(() => host.LoadAsync()).Should().ThrowAsync<InvalidOperationException>();
        FluentActions.Invoking(() => host.Start()).Should().Throw<InvalidOperationException>();
        FluentActions.Invoking(() => host.Pause()).Should().Throw<InvalidOperationException>();
        FluentActions.Invoking(() => host.Resume()).Should().Throw<InvalidOperationException>();
        FluentActions.Invoking(() => host.Stop()).Should().Throw<InvalidOperationException>();

        await host.InitializeAsync();
        FluentActions.Invoking(() => host.Start()).Should().Throw<InvalidOperationException>();

        await host.LoadAsync();
        FluentActions.Invoking(() => host.Pause()).Should().Throw<InvalidOperationException>();
        FluentActions.Invoking(() => host.Resume()).Should().Throw<InvalidOperationException>();
        FluentActions.Invoking(() => host.Stop()).Should().Throw<InvalidOperationException>();

        host.Start();
        host.Pause();
        FluentActions.Invoking(() => host.Start()).Should().Throw<InvalidOperationException>();

        await host.ShutdownAsync();
        FluentActions.Invoking(() => host.Start()).Should().Throw<InvalidOperationException>();
        await FluentActions.Invoking(() => host.InitializeAsync()).Should().ThrowAsync<InvalidOperationException>();

        host.Dispose();
        FluentActions.Invoking(() => host.Start()).Should().Throw<ObjectDisposedException>();
        await FluentActions.Invoking(() => host.InitializeAsync()).Should().ThrowAsync<ObjectDisposedException>();
    }

    [Test]
    public async Task Lifecycle_FailureAndCancellation_CleanUpAndRollbackState()
    {
        var initFailGame = new RecordingGame
        {
            OnInitializeHandler = _ => throw new InvalidOperationException("Init boom")
        };
        using var initHost = new GameHost(initFailGame, clock: new FakeClock(), scheduler: new ManualGameUpdateScheduler());

        await FluentActions.Invoking(() => initHost.InitializeAsync()).Should().ThrowAsync<InvalidOperationException>();
        initHost.State.Should().Be(GameLifecycleState.Uninitialized);
        initFailGame.ShutdownCount.Should().Be(1);

        var loadFailGame = new RecordingGame
        {
            OnLoadHandler = _ => throw new InvalidOperationException("Load boom")
        };
        using var loadHost = new GameHost(loadFailGame, clock: new FakeClock(), scheduler: new ManualGameUpdateScheduler());
        await loadHost.InitializeAsync();
        await FluentActions.Invoking(() => loadHost.LoadAsync()).Should().ThrowAsync<InvalidOperationException>();
        loadHost.State.Should().Be(GameLifecycleState.Initialized);
        loadFailGame.UnloadCount.Should().Be(1);
        FluentActions.Invoking(() => loadHost.Start()).Should().Throw<InvalidOperationException>();

        using var cts = new CancellationTokenSource();
        cts.Cancel();
        var cancelGame = new RecordingGame();
        using var cancelHost = new GameHost(cancelGame, clock: new FakeClock(), scheduler: new ManualGameUpdateScheduler());
        await FluentActions.Invoking(() => cancelHost.InitializeAsync(cts.Token)).Should().ThrowAsync<OperationCanceledException>();
        cancelHost.State.Should().Be(GameLifecycleState.Uninitialized);
    }

    [Test]
    public async Task Timing_FixedAndVariableUpdates_AccumulateAndBoundCatchUp()
    {
        var clock = new FakeClock();
        var scheduler = new ManualGameUpdateScheduler();
        var game = new RecordingGame();
        var options = new GameRuntimeOptions
        {
            FixedTimeStep = TimeSpan.FromMilliseconds(10),
            MaxElapsedTime = TimeSpan.FromMilliseconds(100),
            MaxFixedUpdatesPerFrame = 3
        };

        using var host = new GameHost(game, options, clock, scheduler);
        await host.StartAsync();

        // Zero elapsed time
        host.Step().Should().BeTrue();
        game.FixedTimes.Should().BeEmpty();
        game.VariableTimes.Should().HaveCount(1);
        game.VariableTimes[0].ElapsedGameTime.Should().Be(TimeSpan.Zero);

        // Sub-step accumulation (6 ms < 10 ms)
        clock.Advance(TimeSpan.FromMilliseconds(6));
        host.Step().Should().BeTrue();
        game.FixedTimes.Should().BeEmpty();
        game.VariableTimes[^1].Alpha.Should().BeApproximately(0.6f, 0.001f);

        // Multiple fixed updates in one frame (6 ms + 25 ms = 31 ms -> 3 fixed updates of 10 ms, 1 ms remainder)
        clock.Advance(TimeSpan.FromMilliseconds(25));
        host.Step().Should().BeTrue();
        game.FixedTimes.Should().HaveCount(3);
        game.FixedTimes.Should().OnlyContain(t => t.IsFixedTimeStep && t.ElapsedGameTime == TimeSpan.FromMilliseconds(10));
        game.VariableTimes[^1].TotalGameTime.Should().Be(TimeSpan.FromMilliseconds(31));
        game.VariableTimes[^1].Alpha.Should().BeApproximately(0.1f, 0.001f);

        // Catch-up limit & long-frame clamp (500 ms clamped to 100 ms -> capped at 3 fixed updates, excess dropped)
        clock.Advance(TimeSpan.FromMilliseconds(500));
        host.Step().Should().BeTrue();
        game.FixedTimes.Should().HaveCount(6);
        game.VariableTimes[^1].ElapsedGameTime.Should().Be(TimeSpan.FromMilliseconds(100));
        game.VariableTimes[^1].IsRunningSlowly.Should().BeTrue();
        host.AccumulatedFixedTime.Should().Be(TimeSpan.Zero);

        // Negative clock protection
        clock.Rewind(TimeSpan.FromMilliseconds(20));
        host.Step().Should().BeTrue();
        game.VariableTimes[^1].ElapsedGameTime.Should().Be(TimeSpan.Zero);
    }

    [Test]
    public async Task Timing_PauseResumeAndSuspension_ExcludeInactiveDuration()
    {
        var clock = new FakeClock();
        var scheduler = new ManualGameUpdateScheduler();
        var lifecycle = new GameApplicationLifecycle();
        var game = new RecordingGame();
        using var host = new GameHost(game, clock: clock, scheduler: scheduler, applicationLifecycle: lifecycle);
        await host.StartAsync();

        clock.Advance(TimeSpan.FromMilliseconds(20));
        host.Step();
        var totalBeforePause = host.CurrentGameTime.TotalGameTime;

        host.Pause();
        clock.Advance(TimeSpan.FromSeconds(30));
        host.Step().Should().BeFalse();

        host.Resume();
        clock.Advance(TimeSpan.FromMilliseconds(16));
        host.Step().Should().BeTrue();
        game.VariableTimes[^1].ElapsedGameTime.Should().Be(TimeSpan.FromMilliseconds(16));
        host.CurrentGameTime.TotalGameTime.Should().Be(totalBeforePause + TimeSpan.FromMilliseconds(16));

        // System suspension & duplicate notifications
        lifecycle.NotifySuspending();
        lifecycle.NotifySuspending();
        host.State.Should().Be(GameLifecycleState.Paused);
        clock.Advance(TimeSpan.FromMinutes(2));

        lifecycle.NotifyResumed();
        lifecycle.NotifyResumed();
        host.State.Should().Be(GameLifecycleState.Running);
        clock.Advance(TimeSpan.FromMilliseconds(10));
        host.Step().Should().BeTrue();
        game.VariableTimes[^1].ElapsedGameTime.Should().Be(TimeSpan.FromMilliseconds(10));
    }

    [Test]
    public async Task Scheduling_PreventsOverlap_AndSeparatesRenderFromUpdates()
    {
        var clock = new FakeClock();
        var scheduler = new ManualGameUpdateScheduler();
        var reentrantAttemptResult = true;
        RecordingGame? game = null;
        game = new RecordingGame
        {
            OnUpdateHandler = _ =>
            {
                reentrantAttemptResult = game!.Host!.Step();
            }
        };

        using var host = new GameHost(game, clock: clock, scheduler: scheduler);
        await host.StartAsync();

        clock.Advance(TimeSpan.FromMilliseconds(16));
        scheduler.TriggerTick().Should().BeTrue();
        reentrantAttemptResult.Should().BeFalse();
        game.VariableTimes.Should().HaveCount(1);
        game.DrawTimes.Should().BeEmpty();

        // Render without forcing updates
        host.Render().Should().BeTrue();
        host.Render().Should().BeTrue();
        game.DrawTimes.Should().HaveCount(2);
        game.VariableTimes.Should().HaveCount(1);

        // Render while paused
        host.Pause();
        host.Render().Should().BeTrue();
        game.DrawTimes.Should().HaveCount(3);
        game.VariableTimes.Should().HaveCount(1);

        host.Dispose();
        host.Step().Should().BeFalse();
        host.Render().Should().BeFalse();
    }

    [Test]
    public async Task Host2D_IntegratesSceneAndSurfaceWithout3DRenderer()
    {
        // Verify Orbit.Engine has zero 3D or Silk references
        var referencedAssemblies = typeof(Game).Assembly.GetReferencedAssemblies().Select(a => a.Name).ToArray();
        referencedAssemblies.Should().NotContain(name => name != null && (name.Contains("Orbit3D") || name.Contains("Silk") || name.Contains("Assimp")));

        var clock = new FakeClock();
        var scheduler = new ManualGameUpdateScheduler();
        var scene = new Test2DScene();
        var obj = new Test2DObject();
        scene.Add(obj);
        var surface = new FakeSurface2D();

        using var game = new SceneGame2D(scene, surface);
        using var host = new GameHost(
            game,
            new GameRuntimeOptions
            {
                FixedTimeStep = TimeSpan.FromMilliseconds(10),
                RenderOnScheduledTick = true
            },
            clock,
            scheduler);

        await host.StartAsync();
        surface.Scene.Should().BeSameAs(scene);
        surface.RedrawCount.Should().Be(1);

        clock.Advance(TimeSpan.FromMilliseconds(25));
        scheduler.TriggerTick().Should().BeTrue();

        obj.FixedStepCount.Should().Be(2);
        obj.LastVariableMilliseconds.Should().BeApproximately(25.0, 0.001);
        surface.RedrawCount.Should().Be(2);

        await host.ShutdownAsync();
        surface.Scene.Should().BeNull();
    }

    [Test]
    public void LegacyGameSceneManager_PreservesCompatibility_AndPreventsDuplicateUpdateChains()
    {
        var clock = new FakeClock();
        var dispatcher = new QueueingDispatcher();
        var sceneInstance = new TrackingMockScene();
        var manager = new GameSceneManager(
            dispatcher,
            MockServiceScopeFactory.ThatProvides(
                () => MockServiceScope.WithServiceProvider(
                    MockServiceProvider.ThatProvides(
                        (typeof(TrackingMockScene), () => sceneInstance)))),
            clock);

        manager.State.Should().Be(GameState.Empty);

        // Transition directly via Start/Pause/Complete/GameOver without requiring WinUI GraphicsView COM activation on headless Windows
        var observedStates = new List<GameState>();
        manager.StateChanged += (_, e) => observedStates.Add(e.State);

        clock.Advance(TimeSpan.FromMilliseconds(16));
        manager.Start();
        manager.Start(); // Repeated Start should not schedule a second loop
        dispatcher.ScheduledActions.Should().HaveCount(1);

        clock.Advance(TimeSpan.FromMilliseconds(20));
        dispatcher.RunNext();
        dispatcher.ScheduledActions.Should().HaveCount(1);

        manager.Pause();
        manager.State.Should().Be(GameState.Paused);
        // Running stale queued callback after Pause must be a no-op
        dispatcher.RunNext();
        dispatcher.ScheduledActions.Should().BeEmpty();

        manager.Complete();
        manager.State.Should().Be(GameState.Completed);

        manager.GameOver();
        manager.State.Should().Be(GameState.GameOver);

        manager.Stop();
        manager.State.Should().Be(GameState.Loaded);

        observedStates.Should().ContainInOrder(
            GameState.Started,
            GameState.Paused,
            GameState.Completed,
            GameState.GameOver,
            GameState.Loaded);
    }

    [Test]
    public async Task DispatcherScheduler_StartsTicksAndStopsDeterministically()
    {
        var clock = new FakeClock();
        var timerDispatcher = new FakeTimerDispatcher();
        using var scheduler = new DispatcherGameUpdateScheduler(timerDispatcher);
        var game = new RecordingGame();
        using var host = new GameHost(game, clock: clock, scheduler: scheduler);

        await host.StartAsync();
        scheduler.IsRunning.Should().BeTrue();
        timerDispatcher.ActiveTimer.Should().NotBeNull();
        timerDispatcher.ActiveTimer!.IsRunning.Should().BeTrue();

        clock.Advance(TimeSpan.FromMilliseconds(16));
        timerDispatcher.ActiveTimer.FireTick();
        game.VariableTimes.Should().HaveCount(1);

        host.Pause();
        scheduler.IsRunning.Should().BeFalse();
        timerDispatcher.ActiveTimer.FireTick();
        game.VariableTimes.Should().HaveCount(1);
    }

    private sealed class TrackingMockScene : GameScene
    {
        public int UpdateCalls { get; private set; }
        public override void Update(double millisecondsSinceLastUpdate)
        {
            UpdateCalls++;
            base.Update(millisecondsSinceLastUpdate);
        }
    }

    private sealed class QueueingDispatcher : IDispatcher
    {
        public Queue<Action> ScheduledActions { get; } = new();
        public bool IsDispatchRequired => false;
        public IDispatcherTimer CreateTimer() => throw new NotSupportedException();
        public bool Dispatch(Action action)
        {
            action();
            return true;
        }

        public bool DispatchDelayed(TimeSpan delay, Action action)
        {
            ScheduledActions.Enqueue(action);
            return true;
        }

        public void RunNext()
        {
            if (ScheduledActions.TryDequeue(out var next))
                next();
        }
    }

    private sealed class FakeTimerDispatcher : IDispatcher
    {
        public FakeDispatcherTimer? ActiveTimer { get; private set; }
        public bool IsDispatchRequired => false;

        public IDispatcherTimer CreateTimer()
        {
            ActiveTimer = new FakeDispatcherTimer();
            return ActiveTimer;
        }

        public bool Dispatch(Action action)
        {
            action();
            return true;
        }

        public bool DispatchDelayed(TimeSpan delay, Action action)
        {
            action();
            return true;
        }
    }

    private sealed class FakeDispatcherTimer : IDispatcherTimer
    {
        public TimeSpan Interval { get; set; }
        public bool IsRepeating { get; set; }
        public bool IsRunning { get; private set; }
        public event EventHandler? Tick;

        public void Start() => IsRunning = true;
        public void Stop() => IsRunning = false;
        public void FireTick() => Tick?.Invoke(this, EventArgs.Empty);
    }

    private sealed class FakeClock : IGameClock
    {
        public TimeSpan CurrentTime { get; private set; }

        public void Advance(TimeSpan delta) => CurrentTime += delta;

        public void Rewind(TimeSpan delta) => CurrentTime -= delta;
    }

    private sealed class FakeSurface2D : IGameSurface2D
    {
        public IGameScene? Scene { get; set; }
        public int RedrawCount { get; private set; }
        public void RequestRedraw() => RedrawCount++;
    }

    private sealed class Test2DScene : GameScene;

    private sealed class Test2DObject : GameObject, IFixedUpdate
    {
        public int FixedStepCount { get; private set; }
        public double LastVariableMilliseconds { get; private set; }

        public void FixedUpdate(GameTime gameTime) => FixedStepCount++;

        public override void Update(double millisecondsSinceLastUpdate)
        {
            base.Update(millisecondsSinceLastUpdate);
            LastVariableMilliseconds = millisecondsSinceLastUpdate;
        }

        public override void Render(ICanvas canvas, RectF dimensions)
        {
        }
    }

    private sealed class RecordingGame : Game
    {
        public int InitializeCount { get; private set; }
        public int LoadCount { get; private set; }
        public int StartedCount { get; private set; }
        public int PausedCount { get; private set; }
        public int ResumedCount { get; private set; }
        public int StoppedCount { get; private set; }
        public int UnloadCount { get; private set; }
        public int ShutdownCount { get; private set; }
        public int DisposeCount { get; private set; }

        public List<GameTime> FixedTimes { get; } = [];
        public List<GameTime> VariableTimes { get; } = [];
        public List<GameTime> DrawTimes { get; } = [];

        public Func<CancellationToken, Task>? OnInitializeHandler { get; init; }
        public Func<CancellationToken, Task>? OnLoadHandler { get; init; }
        public Action<GameTime>? OnUpdateHandler { get; init; }

        protected override async Task OnInitializeAsync(CancellationToken cancellationToken = default)
        {
            InitializeCount++;
            if (OnInitializeHandler is not null)
                await OnInitializeHandler(cancellationToken);
        }

        protected override async Task OnLoadAsync(CancellationToken cancellationToken = default)
        {
            LoadCount++;
            if (OnLoadHandler is not null)
                await OnLoadHandler(cancellationToken);
        }

        protected override void OnStarted() => StartedCount++;
        protected override void OnPaused() => PausedCount++;
        protected override void OnResumed() => ResumedCount++;
        protected override void OnStopped() => StoppedCount++;
        protected override Task OnUnloadAsync(CancellationToken cancellationToken = default)
        {
            UnloadCount++;
            return Task.CompletedTask;
        }

        protected override Task OnShutdownAsync(CancellationToken cancellationToken = default)
        {
            ShutdownCount++;
            return Task.CompletedTask;
        }

        protected override void FixedUpdate(GameTime gameTime) => FixedTimes.Add(gameTime);

        protected override void Update(GameTime gameTime)
        {
            VariableTimes.Add(gameTime);
            OnUpdateHandler?.Invoke(gameTime);
        }

        protected override void Draw(GameTime gameTime) => DrawTimes.Add(gameTime);

        protected override void Dispose(bool disposing)
        {
            if (disposing)
                DisposeCount++;
            base.Dispose(disposing);
        }
    }
}
