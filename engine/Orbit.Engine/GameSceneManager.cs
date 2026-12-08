#nullable enable

namespace Orbit.Engine;

/// <summary>
/// Manages 2D <see cref="IGameScene"/> registration, dependency scopes, explicit scene lifecycle transitions,
/// immediate and deferred scene replacement, and <see cref="GameHost"/> integration while preserving backward compatibility
/// with standalone <see cref="IGameSceneManager"/> applications.
/// </summary>
public class GameSceneManager : IGameSceneManager
{
    private readonly IDispatcher? dispatcher;
    private readonly IServiceScopeFactory? serviceScopeFactory;
    private readonly IGameClock clock;
    private readonly SceneManagerCore<IGameScene> core;
    private readonly object surfaceLock = new();

    private IGameSurface2D? surface;
    private double callbackMilliseconds = 16;
    private double frameRate = 62.5;
    private GameState gameState;
    private TimeSpan lastUpdate;
    private int loopGeneration;
    private Func<bool>? hostActivationPolicy;
    private bool useHostScheduling;

    /// <summary>
    /// Initializes a new instance of the <see cref="GameSceneManager"/> class for <see cref="GameHost"/>-coordinated or headless 2D games.
    /// </summary>
    /// <param name="serviceScopeFactory">Optional <see cref="IServiceScopeFactory"/> used to create per-scene service scopes.</param>
    public GameSceneManager(IServiceScopeFactory? serviceScopeFactory = null)
        : this(dispatcher: null, serviceScopeFactory, SystemGameClock.Instance)
    {
    }

    /// <summary>
    /// Creates a new instance of <see cref="GameSceneManager"/>.
    /// </summary>
    /// <param name="dispatcher">The <see cref="IDispatcher"/> implementation used for standalone legacy looping when not hosted by <see cref="GameHost"/>.</param>
    /// <param name="serviceScopeFactory">The <see cref="IServiceScopeFactory"/> implementation used to manage per-scene scoped service lifetimes.</param>
    public GameSceneManager(
        IDispatcher? dispatcher,
        IServiceScopeFactory? serviceScopeFactory)
        : this(dispatcher, serviceScopeFactory, SystemGameClock.Instance)
    {
    }

    /// <summary>
    /// Creates a new instance of <see cref="GameSceneManager"/> with an explicit monotonic <see cref="IGameClock"/>.
    /// </summary>
    /// <param name="dispatcher">The <see cref="IDispatcher"/> implementation used for standalone legacy looping when not hosted by <see cref="GameHost"/>.</param>
    /// <param name="serviceScopeFactory">The <see cref="IServiceScopeFactory"/> implementation used to manage per-scene scoped service lifetimes.</param>
    /// <param name="clock">The monotonic <see cref="IGameClock"/> used to measure frame deltas in standalone mode.</param>
    public GameSceneManager(
        IDispatcher? dispatcher,
        IServiceScopeFactory? serviceScopeFactory,
        IGameClock? clock)
    {
        this.dispatcher = dispatcher;
        this.serviceScopeFactory = serviceScopeFactory;
        this.clock = clock ?? SystemGameClock.Instance;
        core = new SceneManagerCore<IGameScene>(
            serviceScopeFactory,
            ShouldAutoActivateIncomingScene,
            OnCoreCurrentSceneAssigned);
    }

    /// <inheritdoc />
    public IGameScene? CurrentScene => core.CurrentScene;

    /// <inheritdoc />
    public bool IsTransitionInProgress => core.IsTransitionInProgress;

    /// <inheritdoc />
    public bool HasPendingTransition => core.HasPendingTransition;

    /// <inheritdoc />
    public bool IsDisposed => core.IsDisposed;

    /// <summary>
    /// Gets the currently attached 2D presentation surface, if any.
    /// </summary>
    public IGameSurface2D? Surface
    {
        get
        {
            lock (surfaceLock)
                return surface;
        }
    }

    /// <summary>
    /// Gets or sets the target frame rate in frames per second for standalone legacy <see cref="IDispatcher"/> mode.
    /// </summary>
    public double FrameRate
    {
        get => frameRate;
        set
        {
            frameRate = value;
            callbackMilliseconds = value != 0 ? 1000d / value : 0;
        }
    }

    /// <inheritdoc />
    public GameState State
    {
        get => gameState;
        set
        {
            ObjectDisposedException.ThrowIf(IsDisposed, this);
            var previousState = gameState;
            gameState = value;
            var generation = Interlocked.Increment(ref loopGeneration);
            if (value == GameState.Started && previousState != GameState.Started)
            {
                lastUpdate = clock.CurrentTime;
                var scene = CurrentScene;
                if (scene is { LifecycleState: SceneLifecycleState.Loaded or SceneLifecycleState.Inactive })
                {
                    scene.Activate();
                }
            }

            if (!useHostScheduling)
            {
                UpdateScene(generation);
            }

            StateChanged?.Invoke(this, new GameStateChangedEventArgs(value));
        }
    }

    /// <inheritdoc />
    public event EventHandler<GameStateChangedEventArgs>? StateChanged;

    /// <inheritdoc />
    public event EventHandler<SceneChangedEventArgs<IGameScene>>? SceneChanged
    {
        add => core.SceneChanged += value;
        remove => core.SceneChanged -= value;
    }

    /// <inheritdoc />
    public void AttachSurface(IGameSurface2D? surface)
    {
        ObjectDisposedException.ThrowIf(IsDisposed, this);
        var activeScene = CurrentScene;
        lock (surfaceLock)
        {
            this.surface = surface;
        }

        if (surface is not null && activeScene is not null)
        {
            surface.Scene = activeScene;
            surface.RequestRedraw();
        }
    }

    /// <inheritdoc />
    public void DetachSurface()
    {
        lock (surfaceLock)
        {
            surface = null;
        }
    }

    /// <inheritdoc />
    public void RegisterScene(string sceneKey, Func<IServiceProvider?, CancellationToken, Task<IGameScene>> factory) =>
        core.RegisterScene(sceneKey, factory);

    /// <inheritdoc />
    public void RegisterScene(string sceneKey, Func<IGameScene> factory) =>
        core.RegisterScene(sceneKey, factory);

    /// <inheritdoc />
    public void RegisterScene<TConcreteScene>(string? sceneKey = null)
        where TConcreteScene : IGameScene =>
        core.RegisterScene<TConcreteScene>(sceneKey);

    /// <summary>
    /// Registers a concrete 2D scene <see cref="Type"/> under an optional lookup key.
    /// </summary>
    /// <param name="sceneType">Concrete scene type implementing <see cref="IGameScene"/>.</param>
    /// <param name="sceneKey">Optional lookup key.</param>
    public void RegisterScene(Type sceneType, string? sceneKey = null) =>
        core.RegisterSceneType(sceneType, sceneKey);

    /// <inheritdoc />
    public Task<IGameScene> TransitionToAsync(
        string sceneKey,
        SceneTransitionOptions? options = null,
        CancellationToken cancellationToken = default) =>
        core.TransitionToKeyAsync(sceneKey, options, cancellationToken);

    /// <inheritdoc />
    public Task<TConcreteScene> TransitionToAsync<TConcreteScene>(
        SceneTransitionOptions? options = null,
        CancellationToken cancellationToken = default)
        where TConcreteScene : IGameScene =>
        core.TransitionToTypeAsync<TConcreteScene>(options, cancellationToken);

    /// <summary>
    /// Transitions to a scene of the specified <paramref name="sceneType"/>.
    /// </summary>
    /// <param name="sceneType">Target scene type implementing <see cref="IGameScene"/>.</param>
    /// <param name="options">Optional transition configuration.</param>
    /// <param name="cancellationToken">Cancellation token for scene resolution and loading.</param>
    /// <returns>The newly committed scene instance.</returns>
    public Task<IGameScene> TransitionToAsync(
        Type sceneType,
        SceneTransitionOptions? options = null,
        CancellationToken cancellationToken = default) =>
        core.TransitionToTypeAsync(sceneType, options, cancellationToken);

    /// <inheritdoc />
    public Task<IGameScene> TransitionToAsync(
        IGameScene scene,
        SceneTransitionOptions? options = null,
        CancellationToken cancellationToken = default) =>
        core.TransitionToInstanceAsync(scene, options, cancellationToken);

    /// <inheritdoc />
    public void RequestTransition(string sceneKey, bool unloadPreviousScene = true) =>
        core.RequestTransitionByKey(sceneKey, unloadPreviousScene);

    /// <inheritdoc />
    public void RequestTransition<TConcreteScene>(bool unloadPreviousScene = true)
        where TConcreteScene : IGameScene =>
        core.RequestTransitionByType(typeof(TConcreteScene), unloadPreviousScene);

    /// <summary>
    /// Queues a non-blocking deferred transition to <paramref name="sceneType"/> for the next safe lifecycle boundary.
    /// </summary>
    /// <param name="sceneType">Target scene type implementing <see cref="IGameScene"/>.</param>
    /// <param name="unloadPreviousScene">Whether to unload and dispose the outgoing scene.</param>
    public void RequestTransition(Type sceneType, bool unloadPreviousScene = true) =>
        core.RequestTransitionByType(sceneType, unloadPreviousScene);

    /// <inheritdoc />
    public void RequestTransition(IGameScene scene, bool unloadPreviousScene = true) =>
        core.RequestTransitionToInstance(scene, unloadPreviousScene);

    /// <inheritdoc />
    public Task<bool> ExecutePendingTransitionsAsync(CancellationToken cancellationToken = default) =>
        core.ExecutePendingTransitionsAsync(cancellationToken);

    /// <inheritdoc />
    public void ActivateCurrentScene()
    {
        core.ActivateCurrentScene();
        if (useHostScheduling)
        {
            gameState = GameState.Started;
        }
    }

    /// <inheritdoc />
    public void DeactivateCurrentScene()
    {
        core.DeactivateCurrentScene();
        if (useHostScheduling && CurrentScene is not null)
        {
            gameState = GameState.Loaded;
        }
    }

    /// <inheritdoc />
    public void UnloadCurrentScene()
    {
        core.UnloadCurrentScene();
        if (useHostScheduling)
        {
            gameState = GameState.Empty;
        }
    }

    /// <inheritdoc />
    public void LoadScene<TScene>(GameSceneView gameSceneView)
        where TScene : IGameScene
    {
        LoadScene(typeof(TScene), gameSceneView);
    }

    /// <inheritdoc />
    public void LoadScene(Type sceneType, GameSceneView gameSceneView)
    {
        ArgumentNullException.ThrowIfNull(sceneType);
        ArgumentNullException.ThrowIfNull(gameSceneView);
        ObjectDisposedException.ThrowIf(IsDisposed, this);

        lock (surfaceLock)
        {
            surface = gameSceneView;
        }

        IServiceScope? scope = null;
        IGameScene resolvedScene;
        try
        {
            if (serviceScopeFactory is not null)
            {
                scope = serviceScopeFactory.CreateScope();
                resolvedScene = (IGameScene)scope.ServiceProvider.GetRequiredService(sceneType);
            }
            else
            {
                resolvedScene = (IGameScene)(Activator.CreateInstance(sceneType)
                    ?? throw new InvalidOperationException($"Failed to construct scene '{sceneType.FullName}'."));
            }
        }
        catch
        {
            scope?.Dispose();
            throw;
        }

        core.CommitSceneSynchronously(resolvedScene, scope, activateIncoming: false, unloadPrevious: true);
        State = GameState.Loaded;
    }

    /// <inheritdoc />
    public void Complete()
    {
        State = GameState.Completed;
    }

    /// <inheritdoc />
    public void GameOver()
    {
        State = GameState.GameOver;
    }

    /// <inheritdoc />
    public void Pause()
    {
        State = GameState.Paused;
    }

    /// <inheritdoc />
    public void Start()
    {
        ObjectDisposedException.ThrowIf(IsDisposed, this);
        if (gameState == GameState.Started)
        {
            var current = CurrentScene;
            if (current is { LifecycleState: SceneLifecycleState.Loaded or SceneLifecycleState.Inactive })
            {
                current.Activate();
            }

            return;
        }

        lastUpdate = clock.CurrentTime;
        State = GameState.Started;
    }

    /// <inheritdoc />
    public void Stop()
    {
        ObjectDisposedException.ThrowIf(IsDisposed, this);
        if (CurrentScene is { LifecycleState: SceneLifecycleState.Active } activeScene)
        {
            activeScene.Deactivate();
        }

        State = GameState.Loaded;
    }

    /// <summary>
    /// Advances fixed-timestep updates on <see cref="CurrentScene"/> when active.
    /// Used by <see cref="SceneGame2D"/> / <see cref="GameHost"/> without running a second timer loop.
    /// </summary>
    /// <param name="gameTime">Fixed-step timing snapshot.</param>
    public void FixedUpdate(GameTime gameTime)
    {
        if (IsDisposed)
            return;

        CurrentScene?.FixedUpdate(gameTime);
    }

    /// <summary>
    /// Advances variable-timestep updates on <see cref="CurrentScene"/> when active,
    /// and executes any queued deferred scene transition at the post-update safe boundary.
    /// </summary>
    /// <param name="gameTime">Variable-step timing snapshot.</param>
    public void Update(GameTime gameTime)
    {
        if (IsDisposed)
            return;

        CurrentScene?.Update(gameTime);
        core.PumpPendingTransitionsFromStep();
    }

    /// <inheritdoc />
    public void Dispose()
    {
        if (IsDisposed)
            return;

        Interlocked.Increment(ref loopGeneration);
        gameState = GameState.Empty;
        core.Dispose();
        lock (surfaceLock)
        {
            surface = null;
        }

        GC.SuppressFinalize(this);
    }

    internal void BindToGameHost(Func<bool> shouldAutoActivateScene)
    {
        useHostScheduling = true;
        hostActivationPolicy = shouldAutoActivateScene;
        Interlocked.Increment(ref loopGeneration);
    }

    internal void CommitDirectSceneFromHost(IGameScene? scene, bool activateIncoming)
    {
        core.CommitSceneSynchronously(scene, scope: null, activateIncoming, unloadPrevious: true);
        gameState = scene is null
            ? GameState.Empty
            : (activateIncoming ? GameState.Started : GameState.Loaded);
    }

    private bool ShouldAutoActivateIncomingScene()
    {
        if (hostActivationPolicy is not null)
            return hostActivationPolicy();

        return gameState == GameState.Started;
    }

    private void OnCoreCurrentSceneAssigned(IGameScene? scene)
    {
        IGameSurface2D? activeSurface;
        lock (surfaceLock)
        {
            activeSurface = surface;
        }

        if (activeSurface is not null)
        {
            if (scene is not null)
            {
                activeSurface.Scene = scene;
                activeSurface.RequestRedraw();
            }
            else
            {
                activeSurface.Scene = null;
            }
        }
    }

    private void UpdateScene(int generation)
    {
        if (IsDisposed || useHostScheduling || gameState != GameState.Started || generation != Volatile.Read(ref loopGeneration))
        {
            return;
        }

        var currentUpdate = clock.CurrentTime;
        var timeSinceLastUpdate = currentUpdate - lastUpdate;
        if (timeSinceLastUpdate < TimeSpan.Zero)
        {
            timeSinceLastUpdate = TimeSpan.Zero;
        }
        else if (timeSinceLastUpdate > GameRuntimeOptions.DefaultMaxElapsedTime)
        {
            timeSinceLastUpdate = GameRuntimeOptions.DefaultMaxElapsedTime;
        }

        lastUpdate = currentUpdate;

        CurrentScene?.Update(timeSinceLastUpdate.TotalMilliseconds);
        core.PumpPendingTransitionsFromStep();

        IGameSurface2D? activeSurface;
        lock (surfaceLock)
        {
            activeSurface = surface;
        }

        activeSurface?.RequestRedraw();

        var postUpdate = clock.CurrentTime;
        var updateDuration = callbackMilliseconds - Math.Max(0d, (postUpdate - currentUpdate).TotalMilliseconds);
        var delayUntilNextUpdate = Math.Clamp(updateDuration, 0, callbackMilliseconds);

        dispatcher?.DispatchDelayed(
            TimeSpan.FromMilliseconds(delayUntilNextUpdate),
            () =>
            {
                UpdateScene(generation);
            });
    }
}
