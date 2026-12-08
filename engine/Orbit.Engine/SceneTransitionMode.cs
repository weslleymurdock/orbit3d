#nullable enable

namespace Orbit.Engine;

/// <summary>
/// Specifies when a requested scene transition is executed by a scene manager.
/// </summary>
public enum SceneTransitionMode
{
    /// <summary>
    /// Initializes and loads the replacement scene immediately, replacing the current scene once loading succeeds.
    /// Cannot be invoked re-entrantly while another immediate transition is already executing.
    /// </summary>
    Immediate = 0,

    /// <summary>
    /// Queues the replacement request and executes it at the next safe lifecycle boundary
    /// (such as after the current gameplay update pass completes or when <c>ExecutePendingTransitionsAsync</c> is invoked).
    /// Repeated deferred requests supersede earlier unstarted pending requests deterministically.
    /// </summary>
    Deferred = 1
}

/// <summary>
/// Configures how the outgoing scene is handled when a scene transition commits.
/// </summary>
public sealed record SceneTransitionOptions
{
    /// <summary>
    /// Shared default transition options (immediate replacement, unload and dispose previous scene, activate replacement when manager is active).
    /// </summary>
    public static SceneTransitionOptions Default { get; } = new();

    /// <summary>
    /// Gets the transition execution timing mode.
    /// </summary>
    public SceneTransitionMode Mode { get; init; } = SceneTransitionMode.Immediate;

    /// <summary>
    /// Gets a value indicating whether the outgoing scene should be unloaded and disposed after deactivation.
    /// When <see langword="false"/>, the outgoing scene is deactivated to <see cref="SceneLifecycleState.Inactive"/> and retained intact.
    /// </summary>
    public bool UnloadPreviousScene { get; init; } = true;

    /// <summary>
    /// Gets an optional override controlling whether the incoming scene is activated upon commit.
    /// When <see langword="null"/>, the manager activates the incoming scene if the manager is currently active.
    /// </summary>
    public bool? ActivateIncomingScene { get; init; }
}

/// <summary>
/// Provides data for scene transition completion notifications.
/// </summary>
/// <typeparam name="TScene">The managed scene contract type.</typeparam>
public sealed class SceneChangedEventArgs<TScene> : EventArgs
    where TScene : class, ISceneLifecycle
{
    /// <summary>
    /// Initializes a new instance of the <see cref="SceneChangedEventArgs{TScene}"/> class.
    /// </summary>
    /// <param name="previousScene">The outgoing scene, or <see langword="null"/> if none was loaded.</param>
    /// <param name="currentScene">The newly committed current scene, or <see langword="null"/> if unloaded.</param>
    public SceneChangedEventArgs(TScene? previousScene, TScene? currentScene)
    {
        PreviousScene = previousScene;
        CurrentScene = currentScene;
    }

    /// <summary>
    /// Gets the outgoing scene prior to the transition, if any.
    /// </summary>
    public TScene? PreviousScene { get; }

    /// <summary>
    /// Gets the active or loaded current scene after the transition, if any.
    /// </summary>
    public TScene? CurrentScene { get; }
}

/// <summary>
/// Dimension-neutral contract for registering, resolving, activating, deactivating, unloading,
/// and deterministically transitioning scenes of type <typeparamref name="TScene"/>.
/// </summary>
/// <typeparam name="TScene">The dimension-specific scene type implementing <see cref="ISceneLifecycle"/>.</typeparam>
public interface ISceneManager<TScene> : IDisposable
    where TScene : class, ISceneLifecycle
{
    /// <summary>
    /// Gets the currently committed scene managed by this instance, if any.
    /// </summary>
    TScene? CurrentScene { get; }

    /// <summary>
    /// Gets a value indicating whether a scene transition is actively initializing, loading, or committing.
    /// </summary>
    bool IsTransitionInProgress { get; }

    /// <summary>
    /// Gets a value indicating whether a deferred scene transition request is queued for the next safe boundary.
    /// </summary>
    bool HasPendingTransition { get; }

    /// <summary>
    /// Gets a value indicating whether this scene manager has been disposed.
    /// </summary>
    bool IsDisposed { get; }

    /// <summary>
    /// Raised whenever <see cref="CurrentScene"/> changes after a load, transition, or unload commits.
    /// </summary>
    event EventHandler<SceneChangedEventArgs<TScene>>? SceneChanged;

    /// <summary>
    /// Registers a named scene factory with optional scoped <see cref="IServiceProvider"/> and <see cref="CancellationToken"/> access.
    /// </summary>
    /// <param name="sceneKey">Unique key used to resolve the scene.</param>
    /// <param name="factory">Factory creating a new scene instance.</param>
    void RegisterScene(string sceneKey, Func<IServiceProvider?, CancellationToken, Task<TScene>> factory);

    /// <summary>
    /// Registers a named synchronous scene factory.
    /// </summary>
    /// <param name="sceneKey">Unique key used to resolve the scene.</param>
    /// <param name="factory">Synchronous factory creating a new scene instance.</param>
    void RegisterScene(string sceneKey, Func<TScene> factory);

    /// <summary>
    /// Registers a concrete scene type under an optional key (defaulting to the type's full name and simple name).
    /// </summary>
    /// <typeparam name="TConcreteScene">Concrete scene type to register.</typeparam>
    /// <param name="sceneKey">Optional lookup key.</param>
    void RegisterScene<TConcreteScene>(string? sceneKey = null)
        where TConcreteScene : TScene;

    /// <summary>
    /// Transitions to a registered scene identified by <paramref name="sceneKey"/>.
    /// Does not unload or dispose the current scene until the replacement initializes and loads successfully.
    /// </summary>
    /// <param name="sceneKey">Registered scene key.</param>
    /// <param name="options">Optional transition configuration.</param>
    /// <param name="cancellationToken">Cancellation token for scene resolution and loading.</param>
    /// <returns>The newly committed scene instance.</returns>
    Task<TScene> TransitionToAsync(
        string sceneKey,
        SceneTransitionOptions? options = null,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Transitions to a scene of type <typeparamref name="TConcreteScene"/> resolved via registered factory, scoped DI, or default construction.
    /// Does not unload or dispose the current scene until the replacement initializes and loads successfully.
    /// </summary>
    /// <typeparam name="TConcreteScene">Target scene type.</typeparam>
    /// <param name="options">Optional transition configuration.</param>
    /// <param name="cancellationToken">Cancellation token for scene resolution and loading.</param>
    /// <returns>The newly committed scene instance.</returns>
    Task<TConcreteScene> TransitionToAsync<TConcreteScene>(
        SceneTransitionOptions? options = null,
        CancellationToken cancellationToken = default)
        where TConcreteScene : TScene;

    /// <summary>
    /// Transitions to the supplied <paramref name="scene"/> instance.
    /// Does not unload or dispose the current scene until <paramref name="scene"/> initializes and loads successfully.
    /// </summary>
    /// <param name="scene">Target scene instance.</param>
    /// <param name="options">Optional transition configuration.</param>
    /// <param name="cancellationToken">Cancellation token for scene loading.</param>
    /// <returns>The committed <paramref name="scene"/> instance.</returns>
    Task<TScene> TransitionToAsync(
        TScene scene,
        SceneTransitionOptions? options = null,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Queues a non-blocking deferred transition to <paramref name="sceneKey"/> to execute at the next safe lifecycle boundary.
    /// Supersedes any earlier unstarted deferred transition request.
    /// </summary>
    /// <param name="sceneKey">Registered scene key.</param>
    /// <param name="unloadPreviousScene">Whether to unload and dispose the outgoing scene.</param>
    void RequestTransition(string sceneKey, bool unloadPreviousScene = true);

    /// <summary>
    /// Queues a non-blocking deferred transition to <typeparamref name="TConcreteScene"/> to execute at the next safe lifecycle boundary.
    /// Supersedes any earlier unstarted deferred transition request.
    /// </summary>
    /// <typeparam name="TConcreteScene">Target scene type.</typeparam>
    /// <param name="unloadPreviousScene">Whether to unload and dispose the outgoing scene.</param>
    void RequestTransition<TConcreteScene>(bool unloadPreviousScene = true)
        where TConcreteScene : TScene;

    /// <summary>
    /// Queues a non-blocking deferred transition to <paramref name="scene"/> to execute at the next safe lifecycle boundary.
    /// Supersedes any earlier unstarted deferred transition request.
    /// </summary>
    /// <param name="scene">Target scene instance.</param>
    /// <param name="unloadPreviousScene">Whether to unload and dispose the outgoing scene.</param>
    void RequestTransition(TScene scene, bool unloadPreviousScene = true);

    /// <summary>
    /// Executes any queued deferred scene transition at a safe lifecycle boundary.
    /// </summary>
    /// <param name="cancellationToken">Cancellation token for the pending transition.</param>
    /// <returns><see langword="true"/> if a pending transition was executed and committed; otherwise <see langword="false"/>.</returns>
    Task<bool> ExecutePendingTransitionsAsync(CancellationToken cancellationToken = default);

    /// <summary>
    /// Activates <see cref="CurrentScene"/> if it is loaded or inactive.
    /// </summary>
    void ActivateCurrentScene();

    /// <summary>
    /// Deactivates <see cref="CurrentScene"/> without unloading or disposing it.
    /// </summary>
    void DeactivateCurrentScene();

    /// <summary>
    /// Deactivates (if active), unloads, and disposes <see cref="CurrentScene"/> and its associated dependency scope.
    /// </summary>
    void UnloadCurrentScene();
}
