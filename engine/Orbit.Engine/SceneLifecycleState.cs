#nullable enable

namespace Orbit.Engine;

/// <summary>
/// Defines the explicit, deterministic lifecycle states of an Orbit 2D or 3D scene.
/// </summary>
public enum SceneLifecycleState
{
    /// <summary>
    /// The scene instance has been constructed and has not yet been initialized.
    /// </summary>
    Created = 0,

    /// <summary>
    /// The scene is currently executing synchronous initialization via <see cref="ISceneLifecycle.Initialize"/>.
    /// </summary>
    Initializing = 1,

    /// <summary>
    /// The scene has completed one-time initialization and is ready to load content via <see cref="ISceneLifecycle.LoadAsync"/>.
    /// </summary>
    Initialized = 2,

    /// <summary>
    /// The scene is currently executing asynchronous loading via <see cref="ISceneLifecycle.LoadAsync"/>.
    /// </summary>
    Loading = 3,

    /// <summary>
    /// The scene has loaded its content and objects and is ready to be activated via <see cref="ISceneLifecycle.Activate"/>.
    /// </summary>
    Loaded = 4,

    /// <summary>
    /// The scene is currently transitioning into active gameplay participation via <see cref="ISceneLifecycle.Activate"/>.
    /// </summary>
    Activating = 5,

    /// <summary>
    /// The scene is active and participates in fixed updates, variable updates, and rendering.
    /// </summary>
    Active = 6,

    /// <summary>
    /// The scene is currently transitioning out of active gameplay participation via <see cref="ISceneLifecycle.Deactivate"/>.
    /// </summary>
    Deactivating = 7,

    /// <summary>
    /// The scene remains loaded in memory with its objects intact, but does not execute gameplay updates or render.
    /// Can be re-activated via <see cref="ISceneLifecycle.Activate"/> or unloaded via <see cref="ISceneLifecycle.Unload"/>.
    /// </summary>
    Inactive = 8,

    /// <summary>
    /// The scene is currently releasing scene-owned content and objects via <see cref="ISceneLifecycle.Unload"/>.
    /// </summary>
    Unloading = 9,

    /// <summary>
    /// The scene has released its owned content and objects and awaits final <see cref="IDisposable.Dispose"/>.
    /// </summary>
    Unloaded = 10,

    /// <summary>
    /// The scene and all scene-owned runtime objects and components have been deterministically disposed.
    /// </summary>
    Disposed = 11
}

/// <summary>
/// Provides data for the <see cref="ISceneLifecycle.LifecycleStateChanged"/> event.
/// </summary>
public sealed class SceneLifecycleStateChangedEventArgs : EventArgs
{
    /// <summary>
    /// Initializes a new instance of the <see cref="SceneLifecycleStateChangedEventArgs"/> class.
    /// </summary>
    /// <param name="previousState">The scene state prior to the transition.</param>
    /// <param name="currentState">The scene state after the transition.</param>
    public SceneLifecycleStateChangedEventArgs(SceneLifecycleState previousState, SceneLifecycleState currentState)
    {
        PreviousState = previousState;
        CurrentState = currentState;
    }

    /// <summary>
    /// Gets the scene lifecycle state prior to the transition.
    /// </summary>
    public SceneLifecycleState PreviousState { get; }

    /// <summary>
    /// Gets the scene lifecycle state after the transition.
    /// </summary>
    public SceneLifecycleState CurrentState { get; }
}

/// <summary>
/// Dimension-neutral contract for explicit scene initialization, loading, activation, deactivation,
/// unloading, deterministic updates, deferred destruction flushing, and disposal.
/// </summary>
public interface ISceneLifecycle : IDisposable
{
    /// <summary>
    /// Gets or sets an optional logical name identifying the scene.
    /// </summary>
    string Name { get; set; }

    /// <summary>
    /// Gets the current deterministic lifecycle state of the scene.
    /// </summary>
    SceneLifecycleState LifecycleState { get; }

    /// <summary>
    /// Gets a value indicating whether one-time scene initialization has completed.
    /// </summary>
    bool IsInitialized { get; }

    /// <summary>
    /// Gets a value indicating whether the scene's content is currently loaded (<see cref="SceneLifecycleState.Loaded"/>,
    /// <see cref="SceneLifecycleState.Activating"/>, <see cref="SceneLifecycleState.Active"/>,
    /// <see cref="SceneLifecycleState.Deactivating"/>, or <see cref="SceneLifecycleState.Inactive"/>).
    /// </summary>
    bool IsLoaded { get; }

    /// <summary>
    /// Gets a value indicating whether the scene is currently in <see cref="SceneLifecycleState.Active"/>.
    /// </summary>
    bool IsActive { get; }

    /// <summary>
    /// Gets a value indicating whether the scene has been disposed.
    /// </summary>
    bool IsDisposed { get; }

    /// <summary>
    /// Raised whenever <see cref="LifecycleState"/> changes.
    /// </summary>
    event EventHandler<SceneLifecycleStateChangedEventArgs>? LifecycleStateChanged;

    /// <summary>
    /// Executes one-time synchronous scene initialization, transitioning from <see cref="SceneLifecycleState.Created"/>
    /// to <see cref="SceneLifecycleState.Initialized"/>. Idempotent once initialized before unloading.
    /// </summary>
    void Initialize();

    /// <summary>
    /// Loads scene content asynchronously, transitioning from <see cref="SceneLifecycleState.Initialized"/>
    /// to <see cref="SceneLifecycleState.Loaded"/>. Idempotent while already loaded.
    /// </summary>
    /// <param name="cancellationToken">Cancellation token used to abort loading and clean up partial state.</param>
    /// <returns>A task representing the asynchronous load operation.</returns>
    Task LoadAsync(CancellationToken cancellationToken = default);

    /// <summary>
    /// Activates a <see cref="SceneLifecycleState.Loaded"/> or <see cref="SceneLifecycleState.Inactive"/> scene,
    /// transitioning it to <see cref="SceneLifecycleState.Active"/>. Idempotent when already active.
    /// </summary>
    void Activate();

    /// <summary>
    /// Deactivates an <see cref="SceneLifecycleState.Active"/> scene without destroying or unloading it,
    /// transitioning it to <see cref="SceneLifecycleState.Inactive"/>. Idempotent when already inactive.
    /// </summary>
    void Deactivate();

    /// <summary>
    /// Unloads a <see cref="SceneLifecycleState.Loaded"/> or <see cref="SceneLifecycleState.Inactive"/> scene,
    /// releasing scene-owned objects and resources and transitioning to <see cref="SceneLifecycleState.Unloaded"/>.
    /// Idempotent when already unloaded.
    /// </summary>
    void Unload();

    /// <summary>
    /// Advances deterministic fixed-timestep updates for all active objects and enabled components in this scene,
    /// followed by flushing pending deferred destructions. Executes only when <see cref="IsActive"/> is <see langword="true"/>.
    /// </summary>
    /// <param name="gameTime">Fixed-step timing snapshot.</param>
    void FixedUpdate(GameTime gameTime);

    /// <summary>
    /// Advances variable-timestep updates for all active objects and enabled components in this scene,
    /// followed by flushing pending deferred destructions. Executes only when <see cref="IsActive"/> is <see langword="true"/>.
    /// </summary>
    /// <param name="gameTime">Variable-step timing snapshot.</param>
    void Update(GameTime gameTime);

    /// <summary>
    /// Processes all pending deferred object and component destruction requests queued against this scene
    /// when called at a safe non-iterating boundary.
    /// </summary>
    void ProcessPendingDestructions();
}
