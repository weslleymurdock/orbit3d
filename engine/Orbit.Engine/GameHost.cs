#nullable enable

namespace Orbit.Engine;

/// <summary>
/// Production implementation of <see cref="IGameHost"/> providing deterministic lifecycle state transitions,
/// monotonic <see cref="GameTime"/> calculation, bounded fixed-timestep accumulation, independent render coordination,
/// and MAUI application lifecycle integration.
/// </summary>
public sealed class GameHost : IGameHost
{
    private readonly Game game;
    private readonly IGameClock clock;
    private readonly IGameUpdateScheduler scheduler;
    private readonly bool ownsScheduler;
    private readonly Action scheduledTickAction;
    private readonly object stateLock = new();
    private readonly object executionGate = new();
    private IDisposable? lifecycleRegistration;

    private GameLifecycleState state = GameLifecycleState.Uninitialized;
    private bool isInitialized;
    private bool isLoaded;
    private bool isShutDown;
    private bool isApplicationSuspended;
    private bool wasRunningBeforeSuspension;
    private bool isSurfaceAvailable = true;

    private TimeSpan lastUpdateTimestamp;
    private TimeSpan lastRenderTimestamp;
    private bool hasRenderedFrame;
    private TimeSpan totalGameTime;
    private TimeSpan fixedTotalTime;
    private TimeSpan fixedAccumulator;
    private long frameCount;
    private long fixedUpdateCount;
    private GameTime currentGameTime;

    private int isStepInFlight;
    private int activeExecutionThreadId;

    /// <summary>
    /// Initializes a new instance of the <see cref="GameHost"/> class.
    /// </summary>
    /// <param name="game">The game instance managed by this host.</param>
    /// <param name="options">Optional runtime timing and lifecycle configuration.</param>
    /// <param name="clock">Optional monotonic clock; defaults to <see cref="SystemGameClock.Instance"/>.</param>
    /// <param name="scheduler">Optional update scheduler; defaults to <see cref="PeriodicTimerGameUpdateScheduler"/> when omitted.</param>
    /// <param name="applicationLifecycle">Optional application lifecycle coordinator to subscribe to.</param>
    /// <param name="ownsScheduler">Whether disposing this host also disposes <paramref name="scheduler"/>.</param>
    public GameHost(
        Game game,
        GameRuntimeOptions? options = null,
        IGameClock? clock = null,
        IGameUpdateScheduler? scheduler = null,
        IGameApplicationLifecycle? applicationLifecycle = null,
        bool ownsScheduler = true)
    {
        ArgumentNullException.ThrowIfNull(game);
        if (game.IsDisposed)
            throw new ObjectDisposedException(game.GetType().Name);
        if (game.Host is not null && !ReferenceEquals(game.Host, this))
            throw new InvalidOperationException("The supplied Game instance is already attached to another IGameHost.");

        var resolvedOptions = options ?? new GameRuntimeOptions();
        resolvedOptions.Validate();

        this.game = game;
        Options = resolvedOptions;
        this.clock = clock ?? SystemGameClock.Instance;
        if (scheduler is null)
        {
            this.scheduler = new PeriodicTimerGameUpdateScheduler();
            this.ownsScheduler = true;
        }
        else
        {
            this.scheduler = scheduler;
            this.ownsScheduler = ownsScheduler;
        }

        scheduledTickAction = OnScheduledTick;
        game.Host = this;

        if (applicationLifecycle is not null)
        {
            lifecycleRegistration = applicationLifecycle.RegisterHost(this);
        }
    }

    /// <inheritdoc />
    public Game Game => game;

    /// <inheritdoc />
    public GameRuntimeOptions Options { get; }

    /// <inheritdoc />
    public GameLifecycleState State
    {
        get
        {
            lock (stateLock)
                return state;
        }
    }

    /// <inheritdoc />
    public GameTime CurrentGameTime
    {
        get
        {
            lock (stateLock)
                return currentGameTime;
        }
    }

    /// <inheritdoc />
    public TimeSpan AccumulatedFixedTime
    {
        get
        {
            lock (stateLock)
                return fixedAccumulator;
        }
    }

    /// <inheritdoc />
    public bool IsShutDown
    {
        get
        {
            lock (stateLock)
                return isShutDown;
        }
    }

    /// <inheritdoc />
    public bool IsApplicationSuspended
    {
        get
        {
            lock (stateLock)
                return isApplicationSuspended;
        }
    }

    /// <inheritdoc />
    public bool IsSurfaceAvailable
    {
        get
        {
            lock (stateLock)
                return isSurfaceAvailable;
        }
    }

    /// <inheritdoc />
    public event EventHandler<GameLifecycleStateChangedEventArgs>? StateChanged;

    /// <inheritdoc />
    public async Task InitializeAsync(CancellationToken cancellationToken = default)
    {
        lock (stateLock)
        {
            ThrowIfDisposedLocked();
            if (isShutDown)
                throw new InvalidOperationException("Cannot initialize a game host that has already been shut down.");
            if (state == GameLifecycleState.Initialized)
                return;
            if (state != GameLifecycleState.Uninitialized)
                throw new InvalidOperationException($"Cannot initialize game host from state '{state}'.");

            TransitionLocked(GameLifecycleState.Initializing, out var changeArgs);
            RaiseStateChanged(changeArgs);
        }

        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            await game.OnInitializeAsync(cancellationToken).ConfigureAwait(false);

            GameLifecycleStateChangedEventArgs? completedArgs = null;
            lock (stateLock)
            {
                ThrowIfDisposedLocked();
                isInitialized = true;
                TransitionLocked(GameLifecycleState.Initialized, out completedArgs);
            }

            RaiseStateChanged(completedArgs);
        }
        catch
        {
            await SafeShutdownCleanupAsync().ConfigureAwait(false);
            GameLifecycleStateChangedEventArgs? rollbackArgs = null;
            lock (stateLock)
            {
                isInitialized = false;
                if (state == GameLifecycleState.Initializing)
                {
                    TransitionLocked(GameLifecycleState.Uninitialized, out rollbackArgs);
                }
            }

            RaiseStateChanged(rollbackArgs);
            throw;
        }
    }

    /// <inheritdoc />
    public async Task LoadAsync(CancellationToken cancellationToken = default)
    {
        lock (stateLock)
        {
            ThrowIfDisposedLocked();
            if (isShutDown)
                throw new InvalidOperationException("Cannot load content on a game host that has already been shut down.");
            if (state == GameLifecycleState.Ready)
                return;
            if (state != GameLifecycleState.Initialized)
                throw new InvalidOperationException($"Cannot load game host from state '{state}'. Call InitializeAsync before LoadAsync.");

            TransitionLocked(GameLifecycleState.Loading, out var changeArgs);
            RaiseStateChanged(changeArgs);
        }

        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            await game.OnLoadAsync(cancellationToken).ConfigureAwait(false);

            GameLifecycleStateChangedEventArgs? completedArgs = null;
            lock (stateLock)
            {
                ThrowIfDisposedLocked();
                isLoaded = true;
                TransitionLocked(GameLifecycleState.Ready, out completedArgs);
            }

            RaiseStateChanged(completedArgs);
        }
        catch
        {
            await SafeUnloadCleanupAsync().ConfigureAwait(false);
            GameLifecycleStateChangedEventArgs? rollbackArgs = null;
            lock (stateLock)
            {
                isLoaded = false;
                if (state == GameLifecycleState.Loading)
                {
                    TransitionLocked(GameLifecycleState.Initialized, out rollbackArgs);
                }
            }

            RaiseStateChanged(rollbackArgs);
            throw;
        }
    }

    /// <inheritdoc />
    public async Task StartAsync(CancellationToken cancellationToken = default)
    {
        var current = State;
        if (current == GameLifecycleState.Disposed)
            throw new ObjectDisposedException(nameof(GameHost));

        if (current == GameLifecycleState.Uninitialized)
        {
            await InitializeAsync(cancellationToken).ConfigureAwait(false);
            current = State;
        }

        if (current == GameLifecycleState.Initialized)
        {
            await LoadAsync(cancellationToken).ConfigureAwait(false);
            current = State;
        }

        if (current == GameLifecycleState.Running)
            return;

        Start();
    }

    /// <inheritdoc />
    public void Start()
    {
        GameLifecycleStateChangedEventArgs? stateArgs;
        bool suspendImmediately;

        lock (stateLock)
        {
            ThrowIfDisposedLocked();
            if (isShutDown)
                throw new InvalidOperationException("Cannot start a game host after ShutdownAsync has completed.");
            if (state == GameLifecycleState.Running)
                return;
            if (state is not (GameLifecycleState.Ready or GameLifecycleState.Stopped))
                throw new InvalidOperationException($"Cannot start game host from state '{state}'.");

            var now = clock.CurrentTime;
            lastUpdateTimestamp = now;
            lastRenderTimestamp = now;
            hasRenderedFrame = false;
            fixedAccumulator = TimeSpan.Zero;

            suspendImmediately = isApplicationSuspended && Options.PauseOnApplicationSuspension;
            if (suspendImmediately)
            {
                wasRunningBeforeSuspension = true;
                TransitionLocked(GameLifecycleState.Paused, out stateArgs);
            }
            else
            {
                TransitionLocked(GameLifecycleState.Running, out stateArgs);
            }
        }

        RaiseStateChanged(stateArgs);

        if (suspendImmediately)
        {
            game.OnPaused();
            return;
        }

        game.OnStarted();
        ActivateSchedulerIfRunning();
    }

    /// <inheritdoc />
    public void Pause()
    {
        GameLifecycleStateChangedEventArgs? stateArgs;
        lock (stateLock)
        {
            ThrowIfDisposedLocked();
            if (state == GameLifecycleState.Paused)
            {
                wasRunningBeforeSuspension = false;
                return;
            }

            if (state != GameLifecycleState.Running)
                throw new InvalidOperationException($"Cannot pause game host from state '{state}'.");

            wasRunningBeforeSuspension = false;
            TransitionLocked(GameLifecycleState.Paused, out stateArgs);
        }

        scheduler.Stop();
        RaiseStateChanged(stateArgs);
        game.OnPaused();
    }

    /// <inheritdoc />
    public void Resume()
    {
        GameLifecycleStateChangedEventArgs? stateArgs;
        lock (stateLock)
        {
            ThrowIfDisposedLocked();
            if (state == GameLifecycleState.Running)
                return;
            if (state != GameLifecycleState.Paused)
                throw new InvalidOperationException($"Cannot resume game host from state '{state}'.");

            if (isApplicationSuspended && Options.PauseOnApplicationSuspension)
            {
                wasRunningBeforeSuspension = true;
                return;
            }

            wasRunningBeforeSuspension = false;
            var now = clock.CurrentTime;
            lastUpdateTimestamp = now;
            lastRenderTimestamp = now;
            TransitionLocked(GameLifecycleState.Running, out stateArgs);
        }

        RaiseStateChanged(stateArgs);
        game.OnResumed();
        ActivateSchedulerIfRunning();
    }

    /// <inheritdoc />
    public void Stop()
    {
        GameLifecycleStateChangedEventArgs? stoppingArgs;
        GameLifecycleStateChangedEventArgs? stoppedArgs;

        lock (stateLock)
        {
            ThrowIfDisposedLocked();
            if (state == GameLifecycleState.Stopped)
                return;
            if (state is not (GameLifecycleState.Running or GameLifecycleState.Paused))
                throw new InvalidOperationException($"Cannot stop game host from state '{state}'.");

            wasRunningBeforeSuspension = false;
            fixedAccumulator = TimeSpan.Zero;
            TransitionLocked(GameLifecycleState.Stopping, out stoppingArgs);
        }

        scheduler.Stop();
        RaiseStateChanged(stoppingArgs);

        lock (stateLock)
        {
            if (state == GameLifecycleState.Stopping)
            {
                TransitionLocked(GameLifecycleState.Stopped, out stoppedArgs);
            }
            else
            {
                stoppedArgs = null;
            }
        }

        RaiseStateChanged(stoppedArgs);
        game.OnStopped();
    }

    /// <inheritdoc />
    public async Task ShutdownAsync(CancellationToken cancellationToken = default)
    {
        GameLifecycleStateChangedEventArgs? stoppingArgs = null;
        bool wasRunningOrPaused = false;

        lock (stateLock)
        {
            ThrowIfDisposedLocked();
            if (isShutDown)
                return;
            if (state is GameLifecycleState.Initializing or GameLifecycleState.Loading or GameLifecycleState.Stopping)
                throw new InvalidOperationException($"Cannot shut down game host while in transitional state '{state}'.");

            wasRunningOrPaused = state is GameLifecycleState.Running or GameLifecycleState.Paused;
            wasRunningBeforeSuspension = false;
            fixedAccumulator = TimeSpan.Zero;
            if (state is not (GameLifecycleState.Uninitialized or GameLifecycleState.Stopped))
            {
                TransitionLocked(GameLifecycleState.Stopping, out stoppingArgs);
            }
        }

        scheduler.Stop();
        DetachLifecycleRegistration();
        RaiseStateChanged(stoppingArgs);

        WaitForInFlightExecutionIfExternalThread();

        if (wasRunningOrPaused)
        {
            game.OnStopped();
        }

        bool shouldUnload;
        bool shouldShutdown;
        lock (stateLock)
        {
            shouldUnload = isLoaded;
            shouldShutdown = isInitialized;
            isLoaded = false;
            isInitialized = false;
        }

        Exception? unloadException = null;
        if (shouldUnload)
        {
            try
            {
                await game.OnUnloadAsync(cancellationToken).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                unloadException = ex;
            }
        }

        try
        {
            if (shouldShutdown)
            {
                await game.OnShutdownAsync(cancellationToken).ConfigureAwait(false);
            }
        }
        finally
        {
            GameLifecycleStateChangedEventArgs? stoppedArgs = null;
            lock (stateLock)
            {
                isShutDown = true;
                if (state != GameLifecycleState.Disposed && state != GameLifecycleState.Stopped)
                {
                    TransitionLocked(GameLifecycleState.Stopped, out stoppedArgs);
                }
            }

            RaiseStateChanged(stoppedArgs);
        }

        if (unloadException is not null)
        {
            System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(unloadException).Throw();
        }
    }

    /// <inheritdoc />
    public bool Step()
    {
        if (Interlocked.CompareExchange(ref isStepInFlight, 1, 0) != 0)
            return false;

        try
        {
            lock (executionGate)
            {
                Volatile.Write(ref activeExecutionThreadId, Environment.CurrentManagedThreadId);
                try
                {
                    TimeSpan clampedDelta;
                    bool runningSlowly = false;
                    var options = Options;

                    lock (stateLock)
                    {
                        if (state != GameLifecycleState.Running)
                            return false;

                        var now = clock.CurrentTime;
                        var rawDelta = now - lastUpdateTimestamp;
                        lastUpdateTimestamp = now;

                        if (rawDelta < TimeSpan.Zero)
                            rawDelta = TimeSpan.Zero;

                        if (rawDelta > options.MaxElapsedTime)
                        {
                            clampedDelta = options.MaxElapsedTime;
                            runningSlowly = true;
                        }
                        else
                        {
                            clampedDelta = rawDelta;
                        }

                        if (options.IsFixedUpdateEnabled)
                        {
                            fixedAccumulator += clampedDelta;
                        }
                    }

                    if (options.IsFixedUpdateEnabled)
                    {
                        var fixedStepsThisFrame = 0;
                        while (true)
                        {
                            GameTime fixedStepTime;
                            lock (stateLock)
                            {
                                if (state != GameLifecycleState.Running || fixedAccumulator < options.FixedTimeStep)
                                    break;

                                if (fixedStepsThisFrame >= options.MaxFixedUpdatesPerFrame)
                                {
                                    runningSlowly = true;
                                    fixedAccumulator = TimeSpan.Zero;
                                    break;
                                }

                                fixedAccumulator -= options.FixedTimeStep;
                                fixedStepsThisFrame++;
                                fixedUpdateCount++;
                                fixedTotalTime += options.FixedTimeStep;
                                fixedStepTime = new GameTime(
                                    totalGameTime: fixedTotalTime,
                                    elapsedGameTime: options.FixedTimeStep,
                                    isFixedTimeStep: true,
                                    isRunningSlowly: runningSlowly,
                                    frameCount: frameCount + 1,
                                    fixedUpdateCount: fixedUpdateCount,
                                    alpha: 0f);
                            }

                            game.FixedUpdate(fixedStepTime);
                        }
                    }

                    GameTime variableStepTime;
                    lock (stateLock)
                    {
                        if (state != GameLifecycleState.Running)
                            return false;

                        frameCount++;
                        totalGameTime += clampedDelta;
                        var alpha = options.IsFixedUpdateEnabled && options.FixedTimeStep > TimeSpan.Zero
                            ? (float)Math.Clamp(fixedAccumulator.TotalSeconds / options.FixedTimeStep.TotalSeconds, 0.0, 1.0)
                            : 0f;

                        variableStepTime = new GameTime(
                            totalGameTime: totalGameTime,
                            elapsedGameTime: clampedDelta,
                            isFixedTimeStep: false,
                            isRunningSlowly: runningSlowly,
                            frameCount: frameCount,
                            fixedUpdateCount: fixedUpdateCount,
                            alpha: alpha);
                        currentGameTime = variableStepTime;
                    }

                    game.Update(variableStepTime);
                    return true;
                }
                finally
                {
                    Volatile.Write(ref activeExecutionThreadId, 0);
                }
            }
        }
        finally
        {
            Volatile.Write(ref isStepInFlight, 0);
        }
    }

    /// <inheritdoc />
    public bool Render(Action<GameTime>? renderCallback = null)
    {
        lock (executionGate)
        {
            var previousThreadId = Volatile.Read(ref activeExecutionThreadId);
            Volatile.Write(ref activeExecutionThreadId, Environment.CurrentManagedThreadId);
            try
            {
                GameTime drawTime;
                lock (stateLock)
                {
                    var canRender = state == GameLifecycleState.Running ||
                                    (state == GameLifecycleState.Paused && Options.RenderWhenPaused);
                    if (!canRender || !isSurfaceAvailable)
                        return false;

                    var now = clock.CurrentTime;
                    TimeSpan renderDelta;
                    if (!hasRenderedFrame)
                    {
                        hasRenderedFrame = true;
                        renderDelta = TimeSpan.Zero;
                    }
                    else
                    {
                        renderDelta = now - lastRenderTimestamp;
                        if (renderDelta < TimeSpan.Zero)
                            renderDelta = TimeSpan.Zero;
                        else if (renderDelta > Options.MaxElapsedTime)
                            renderDelta = Options.MaxElapsedTime;
                    }

                    lastRenderTimestamp = now;
                    var alpha = Options.IsFixedUpdateEnabled && Options.FixedTimeStep > TimeSpan.Zero
                        ? (float)Math.Clamp(fixedAccumulator.TotalSeconds / Options.FixedTimeStep.TotalSeconds, 0.0, 1.0)
                        : 0f;

                    drawTime = new GameTime(
                        totalGameTime: totalGameTime,
                        elapsedGameTime: renderDelta,
                        isFixedTimeStep: false,
                        isRunningSlowly: currentGameTime.IsRunningSlowly,
                        frameCount: frameCount,
                        fixedUpdateCount: fixedUpdateCount,
                        alpha: alpha);
                }

                if (renderCallback is not null)
                    renderCallback(drawTime);
                else
                    game.Draw(drawTime);

                return true;
            }
            finally
            {
                Volatile.Write(ref activeExecutionThreadId, previousThreadId);
            }
        }
    }

    /// <inheritdoc />
    public void NotifyApplicationSuspended()
    {
        GameLifecycleStateChangedEventArgs? stateArgs = null;
        bool invokePaused = false;

        lock (stateLock)
        {
            if (state == GameLifecycleState.Disposed || isApplicationSuspended)
                return;

            isApplicationSuspended = true;
            if (!Options.PauseOnApplicationSuspension)
                return;

            if (state == GameLifecycleState.Running)
            {
                wasRunningBeforeSuspension = true;
                TransitionLocked(GameLifecycleState.Paused, out stateArgs);
                invokePaused = true;
            }
            else
            {
                wasRunningBeforeSuspension = false;
            }
        }

        if (invokePaused)
        {
            scheduler.Stop();
            RaiseStateChanged(stateArgs);
            game.OnPaused();
        }
    }

    /// <inheritdoc />
    public void NotifyApplicationResumed()
    {
        GameLifecycleStateChangedEventArgs? stateArgs = null;
        bool invokeResumed = false;

        lock (stateLock)
        {
            if (state == GameLifecycleState.Disposed || !isApplicationSuspended)
                return;

            isApplicationSuspended = false;
            var now = clock.CurrentTime;
            lastUpdateTimestamp = now;
            lastRenderTimestamp = now;

            if (Options.PauseOnApplicationSuspension &&
                wasRunningBeforeSuspension &&
                state == GameLifecycleState.Paused)
            {
                wasRunningBeforeSuspension = false;
                TransitionLocked(GameLifecycleState.Running, out stateArgs);
                invokeResumed = true;
            }
            else
            {
                wasRunningBeforeSuspension = false;
            }
        }

        if (invokeResumed)
        {
            RaiseStateChanged(stateArgs);
            game.OnResumed();
            ActivateSchedulerIfRunning();
        }
    }

    /// <inheritdoc />
    public void NotifyApplicationTerminating()
    {
        GameLifecycleStateChangedEventArgs? stoppingArgs = null;
        GameLifecycleStateChangedEventArgs? stoppedArgs = null;
        bool invokeStopped = false;

        lock (stateLock)
        {
            if (state is GameLifecycleState.Disposed or GameLifecycleState.Stopped or GameLifecycleState.Uninitialized)
                return;

            wasRunningBeforeSuspension = false;
            fixedAccumulator = TimeSpan.Zero;
            if (state is GameLifecycleState.Running or GameLifecycleState.Paused)
            {
                TransitionLocked(GameLifecycleState.Stopping, out stoppingArgs);
                invokeStopped = true;
            }
        }

        scheduler.Stop();
        RaiseStateChanged(stoppingArgs);

        if (invokeStopped)
        {
            lock (stateLock)
            {
                if (state == GameLifecycleState.Stopping)
                {
                    TransitionLocked(GameLifecycleState.Stopped, out stoppedArgs);
                }
            }

            RaiseStateChanged(stoppedArgs);
            game.OnStopped();
        }
    }

    /// <inheritdoc />
    public void NotifySurfaceAvailabilityChanged(bool isAvailable)
    {
        lock (stateLock)
        {
            if (state == GameLifecycleState.Disposed)
                return;

            isSurfaceAvailable = isAvailable;
            if (isAvailable)
            {
                lastRenderTimestamp = clock.CurrentTime;
            }
        }
    }

    /// <inheritdoc />
    public void Dispose()
    {
        GameLifecycleStateChangedEventArgs? stoppingArgs = null;
        GameLifecycleStateChangedEventArgs? disposedArgs;
        bool shouldUnload;
        bool shouldShutdown;
        bool invokeStopped = false;

        lock (stateLock)
        {
            if (state == GameLifecycleState.Disposed)
                return;

            if (state is GameLifecycleState.Running or GameLifecycleState.Paused)
            {
                TransitionLocked(GameLifecycleState.Stopping, out stoppingArgs);
                invokeStopped = true;
            }

            wasRunningBeforeSuspension = false;
            fixedAccumulator = TimeSpan.Zero;
            shouldUnload = isLoaded;
            shouldShutdown = isInitialized;
            isLoaded = false;
            isInitialized = false;
            isShutDown = true;
        }

        scheduler.Stop();
        DetachLifecycleRegistration();
        RaiseStateChanged(stoppingArgs);

        WaitForInFlightExecutionIfExternalThread();

        if (invokeStopped)
        {
            try { game.OnStopped(); } catch { }
        }

        if (shouldUnload)
        {
            try { game.OnUnloadAsync(CancellationToken.None).GetAwaiter().GetResult(); } catch { }
        }

        if (shouldShutdown)
        {
            try { game.OnShutdownAsync(CancellationToken.None).GetAwaiter().GetResult(); } catch { }
        }

        if (ownsScheduler)
        {
            scheduler.Dispose();
        }

        game.Dispose();

        lock (stateLock)
        {
            if (ReferenceEquals(game.Host, this))
                game.Host = null;

            TransitionLocked(GameLifecycleState.Disposed, out disposedArgs);
        }

        RaiseStateChanged(disposedArgs);
    }

    /// <inheritdoc />
    public async ValueTask DisposeAsync()
    {
        lock (stateLock)
        {
            if (state == GameLifecycleState.Disposed)
                return;
        }

        try
        {
            if (!IsShutDown && State is not (GameLifecycleState.Initializing or GameLifecycleState.Loading or GameLifecycleState.Stopping))
            {
                await ShutdownAsync(CancellationToken.None).ConfigureAwait(false);
            }
        }
        finally
        {
            scheduler.Stop();
            DetachLifecycleRegistration();
            WaitForInFlightExecutionIfExternalThread();

            if (ownsScheduler)
            {
                scheduler.Dispose();
            }

            await game.DisposeAsync().ConfigureAwait(false);

            GameLifecycleStateChangedEventArgs? disposedArgs = null;
            lock (stateLock)
            {
                if (ReferenceEquals(game.Host, this))
                    game.Host = null;

                if (state != GameLifecycleState.Disposed)
                {
                    TransitionLocked(GameLifecycleState.Disposed, out disposedArgs);
                }
            }

            RaiseStateChanged(disposedArgs);
        }
    }

    private void OnScheduledTick()
    {
        if (Step() && Options.RenderOnScheduledTick)
        {
            Render();
        }
    }

    private void ActivateSchedulerIfRunning()
    {
        TimeSpan interval;
        lock (stateLock)
        {
            if (state != GameLifecycleState.Running)
                return;

            interval = Options.TargetFrameTime is { } target && target > TimeSpan.Zero
                ? target
                : GameRuntimeOptions.DefaultTargetFrameTime;
        }

        scheduler.Start(interval, scheduledTickAction);
    }

    private void WaitForInFlightExecutionIfExternalThread()
    {
        if (Volatile.Read(ref activeExecutionThreadId) == Environment.CurrentManagedThreadId)
            return;

        lock (executionGate)
        {
            // Ensures any in-flight Step() or Render() on another thread has completed.
        }
    }

    private void DetachLifecycleRegistration()
    {
        var registration = Interlocked.Exchange(ref lifecycleRegistration, null);
        registration?.Dispose();
    }

    private async Task SafeUnloadCleanupAsync()
    {
        try
        {
            await game.OnUnloadAsync(CancellationToken.None).ConfigureAwait(false);
        }
        catch
        {
            // Preserve the original load exception.
        }
    }

    private async Task SafeShutdownCleanupAsync()
    {
        try
        {
            await game.OnShutdownAsync(CancellationToken.None).ConfigureAwait(false);
        }
        catch
        {
            // Preserve the original initialization exception.
        }
    }

    private void ThrowIfDisposedLocked()
    {
        if (state == GameLifecycleState.Disposed)
            throw new ObjectDisposedException(nameof(GameHost));
    }

    private void TransitionLocked(GameLifecycleState nextState, out GameLifecycleStateChangedEventArgs? eventArgs)
    {
        if (state == nextState)
        {
            eventArgs = null;
            return;
        }

        var previous = state;
        state = nextState;
        eventArgs = new GameLifecycleStateChangedEventArgs(previous, nextState);
    }

    private void RaiseStateChanged(GameLifecycleStateChangedEventArgs? eventArgs)
    {
        if (eventArgs is not null)
        {
            StateChanged?.Invoke(this, eventArgs);
        }
    }
}
