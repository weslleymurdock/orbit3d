using Orbit.Engine;
using Orbit3D.Engine.Graphics;

namespace Orbit3D.Engine;

/// <summary>
/// Manages backend-neutral <see cref="Scene3D"/> registration, dependency scopes, explicit scene lifecycle transitions,
/// immediate and deferred replacement, and <see cref="GameSceneView3D"/> synchronization.
/// </summary>
public sealed class SceneManager3D : ISceneManager<Scene3D>
{
    private readonly SceneManagerCore<Scene3D> core;
    private readonly object viewLock = new();
    private GameSceneView3D? sceneView;
    private Func<bool>? hostActivationPolicy;
    private bool isStandaloneActive = true;

    /// <summary>
    /// Initializes a new instance of the <see cref="SceneManager3D"/> class.
    /// </summary>
    /// <param name="serviceScopeFactory">Optional factory used to create per-scene dependency scopes.</param>
    /// <param name="sceneView">Optional 3D scene view metadata container to synchronize with <see cref="CurrentScene"/>.</param>
    public SceneManager3D(IServiceScopeFactory? serviceScopeFactory = null, GameSceneView3D? sceneView = null)
    {
        this.sceneView = sceneView;
        core = new SceneManagerCore<Scene3D>(
            serviceScopeFactory,
            ShouldAutoActivateIncomingScene,
            OnCoreCurrentSceneAssigned);
    }

    /// <inheritdoc />
    public Scene3D? CurrentScene => core.CurrentScene;

    /// <inheritdoc />
    public bool IsTransitionInProgress => core.IsTransitionInProgress;

    /// <inheritdoc />
    public bool HasPendingTransition => core.HasPendingTransition;

    /// <inheritdoc />
    public bool IsDisposed => core.IsDisposed;

    /// <summary>
    /// Gets the currently attached <see cref="GameSceneView3D"/>, if any.
    /// </summary>
    public GameSceneView3D? SceneView
    {
        get
        {
            lock (viewLock)
                return sceneView;
        }
    }

    /// <inheritdoc />
    public event EventHandler<SceneChangedEventArgs<Scene3D>>? SceneChanged
    {
        add => core.SceneChanged += value;
        remove => core.SceneChanged -= value;
    }

    /// <summary>
    /// Attaches or replaces the <see cref="GameSceneView3D"/> synchronized with <see cref="CurrentScene"/>.
    /// </summary>
    /// <param name="view">The 3D scene view to bind, or <see langword="null"/> to detach.</param>
    public void AttachSceneView(GameSceneView3D? view)
    {
        ObjectDisposedException.ThrowIf(IsDisposed, this);
        var active = CurrentScene;
        lock (viewLock)
        {
            sceneView = view;
        }

        if (view is not null)
        {
            if (active is not null)
                view.SetScene(active);
            else
                view.ClearScene();
        }
    }

    /// <summary>
    /// Detaches any currently bound <see cref="GameSceneView3D"/> without modifying <see cref="CurrentScene"/>.
    /// </summary>
    public void DetachSceneView()
    {
        lock (viewLock)
        {
            sceneView = null;
        }
    }

    /// <inheritdoc />
    public void RegisterScene(string sceneKey, Func<IServiceProvider?, CancellationToken, Task<Scene3D>> factory) =>
        core.RegisterScene(sceneKey, factory);

    /// <inheritdoc />
    public void RegisterScene(string sceneKey, Func<Scene3D> factory) =>
        core.RegisterScene(sceneKey, factory);

    /// <inheritdoc />
    public void RegisterScene<TConcreteScene>(string? sceneKey = null)
        where TConcreteScene : Scene3D =>
        core.RegisterScene<TConcreteScene>(sceneKey);

    /// <summary>
    /// Registers a concrete 3D scene <see cref="Type"/> under an optional lookup key.
    /// </summary>
    /// <param name="sceneType">Concrete scene type assignable to <see cref="Scene3D"/>.</param>
    /// <param name="sceneKey">Optional lookup key.</param>
    public void RegisterScene(Type sceneType, string? sceneKey = null) =>
        core.RegisterSceneType(sceneType, sceneKey);

    /// <inheritdoc />
    public Task<Scene3D> TransitionToAsync(
        string sceneKey,
        SceneTransitionOptions? options = null,
        CancellationToken cancellationToken = default) =>
        core.TransitionToKeyAsync(sceneKey, options, cancellationToken);

    /// <inheritdoc />
    public Task<TConcreteScene> TransitionToAsync<TConcreteScene>(
        SceneTransitionOptions? options = null,
        CancellationToken cancellationToken = default)
        where TConcreteScene : Scene3D =>
        core.TransitionToTypeAsync<TConcreteScene>(options, cancellationToken);

    /// <summary>
    /// Transitions to a 3D scene of the specified <paramref name="sceneType"/>.
    /// </summary>
    /// <param name="sceneType">Target scene type assignable to <see cref="Scene3D"/>.</param>
    /// <param name="options">Optional transition configuration.</param>
    /// <param name="cancellationToken">Cancellation token for scene resolution and loading.</param>
    /// <returns>The newly committed scene instance.</returns>
    public Task<Scene3D> TransitionToAsync(
        Type sceneType,
        SceneTransitionOptions? options = null,
        CancellationToken cancellationToken = default) =>
        core.TransitionToTypeAsync(sceneType, options, cancellationToken);

    /// <inheritdoc />
    public Task<Scene3D> TransitionToAsync(
        Scene3D scene,
        SceneTransitionOptions? options = null,
        CancellationToken cancellationToken = default) =>
        core.TransitionToInstanceAsync(scene, options, cancellationToken);

    /// <inheritdoc />
    public void RequestTransition(string sceneKey, bool unloadPreviousScene = true) =>
        core.RequestTransitionByKey(sceneKey, unloadPreviousScene);

    /// <inheritdoc />
    public void RequestTransition<TConcreteScene>(bool unloadPreviousScene = true)
        where TConcreteScene : Scene3D =>
        core.RequestTransitionByType(typeof(TConcreteScene), unloadPreviousScene);

    /// <summary>
    /// Queues a non-blocking deferred transition to <paramref name="sceneType"/> for the next safe lifecycle boundary.
    /// </summary>
    /// <param name="sceneType">Target scene type assignable to <see cref="Scene3D"/>.</param>
    /// <param name="unloadPreviousScene">Whether to unload and dispose the outgoing scene.</param>
    public void RequestTransition(Type sceneType, bool unloadPreviousScene = true) =>
        core.RequestTransitionByType(sceneType, unloadPreviousScene);

    /// <inheritdoc />
    public void RequestTransition(Scene3D scene, bool unloadPreviousScene = true) =>
        core.RequestTransitionToInstance(scene, unloadPreviousScene);

    /// <inheritdoc />
    public Task<bool> ExecutePendingTransitionsAsync(CancellationToken cancellationToken = default) =>
        core.ExecutePendingTransitionsAsync(cancellationToken);

    /// <inheritdoc />
    public void ActivateCurrentScene()
    {
        isStandaloneActive = true;
        core.ActivateCurrentScene();
    }

    /// <inheritdoc />
    public void DeactivateCurrentScene()
    {
        isStandaloneActive = false;
        core.DeactivateCurrentScene();
    }

    /// <inheritdoc />
    public void UnloadCurrentScene() =>
        core.UnloadCurrentScene();

    /// <summary>
    /// Advances deterministic fixed-timestep updates on <see cref="CurrentScene"/> when active.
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
    /// and flushes any queued deferred 3D scene transition at the post-update safe boundary.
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
    public void Dispose() =>
        core.Dispose();

    internal void BindToGameHost(Func<bool> shouldAutoActivateScene)
    {
        hostActivationPolicy = shouldAutoActivateScene;
    }

    private bool ShouldAutoActivateIncomingScene() =>
        hostActivationPolicy is not null ? hostActivationPolicy() : isStandaloneActive;

    private void OnCoreCurrentSceneAssigned(Scene3D? scene)
    {
        GameSceneView3D? activeView;
        lock (viewLock)
        {
            activeView = sceneView;
        }

        if (activeView is not null)
        {
            if (scene is not null)
                activeView.SetScene(scene);
            else
                activeView.ClearScene();
        }
    }
}
