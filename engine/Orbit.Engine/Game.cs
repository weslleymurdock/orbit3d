#nullable enable

namespace Orbit.Engine;

/// <summary>
/// Base programmatic entry point for a 2D, 3D, or mixed 2D/3D Orbit game coordinated by an <see cref="IGameHost"/>.
/// </summary>
public abstract class Game : IDisposable, IAsyncDisposable
{
    private int disposedState;

    /// <summary>
    /// Gets the host currently coordinating this game instance, if attached.
    /// </summary>
    public IGameHost? Host { get; internal set; }

    /// <summary>
    /// Gets the current lifecycle state of this game.
    /// </summary>
    public GameLifecycleState State =>
        IsDisposed
            ? GameLifecycleState.Disposed
            : (Host?.State ?? GameLifecycleState.Uninitialized);

    /// <summary>
    /// Gets the most recent <see cref="GameTime"/> snapshot produced by the host.
    /// </summary>
    public GameTime CurrentGameTime => Host?.CurrentGameTime ?? default;

    /// <summary>
    /// Gets a value indicating whether this game instance has been disposed.
    /// </summary>
    public bool IsDisposed => Volatile.Read(ref disposedState) != 0;

    /// <summary>
    /// Initializes runtime state before content loading begins.
    /// </summary>
    /// <param name="cancellationToken">Cancellation token for initialization.</param>
    /// <returns>A task representing the asynchronous initialization operation.</returns>
    protected internal virtual Task OnInitializeAsync(CancellationToken cancellationToken = default) =>
        Task.CompletedTask;

    /// <summary>
    /// Loads initial content and prepares initial scenes or gameplay state.
    /// </summary>
    /// <param name="cancellationToken">Cancellation token for loading.</param>
    /// <returns>A task representing the asynchronous load operation.</returns>
    protected internal virtual Task OnLoadAsync(CancellationToken cancellationToken = default) =>
        Task.CompletedTask;

    /// <summary>
    /// Invoked when the host transitions into <see cref="GameLifecycleState.Running"/> from <see cref="GameLifecycleState.Ready"/> or <see cref="GameLifecycleState.Stopped"/>.
    /// </summary>
    protected internal virtual void OnStarted()
    {
    }

    /// <summary>
    /// Invoked when gameplay execution transitions from <see cref="GameLifecycleState.Running"/> to <see cref="GameLifecycleState.Paused"/>.
    /// </summary>
    protected internal virtual void OnPaused()
    {
    }

    /// <summary>
    /// Invoked when gameplay execution resumes from <see cref="GameLifecycleState.Paused"/> to <see cref="GameLifecycleState.Running"/>.
    /// </summary>
    protected internal virtual void OnResumed()
    {
    }

    /// <summary>
    /// Invoked when gameplay execution transitions into <see cref="GameLifecycleState.Stopped"/>.
    /// </summary>
    protected internal virtual void OnStopped()
    {
    }

    /// <summary>
    /// Unloads runtime content during shutdown or after a failed load phase.
    /// </summary>
    /// <param name="cancellationToken">Cancellation token for unloading.</param>
    /// <returns>A task representing the asynchronous unload operation.</returns>
    protected internal virtual Task OnUnloadAsync(CancellationToken cancellationToken = default) =>
        Task.CompletedTask;

    /// <summary>
    /// Releases runtime services during shutdown or after a failed initialization phase.
    /// </summary>
    /// <param name="cancellationToken">Cancellation token for shutdown.</param>
    /// <returns>A task representing the asynchronous shutdown operation.</returns>
    protected internal virtual Task OnShutdownAsync(CancellationToken cancellationToken = default) =>
        Task.CompletedTask;

    /// <summary>
    /// Advances deterministic fixed-timestep gameplay logic.
    /// </summary>
    /// <param name="gameTime">Fixed-step timing snapshot where <see cref="GameTime.IsFixedTimeStep"/> is <see langword="true"/>.</param>
    protected internal virtual void FixedUpdate(GameTime gameTime)
    {
    }

    /// <summary>
    /// Advances variable-timestep gameplay logic once per update tick.
    /// </summary>
    /// <param name="gameTime">Variable-step timing snapshot where <see cref="GameTime.IsFixedTimeStep"/> is <see langword="false"/>.</param>
    protected internal virtual void Update(GameTime gameTime)
    {
    }

    /// <summary>
    /// Coordinates presentation or redraw invalidation independently of gameplay updates.
    /// GPU backends that own dedicated graphics contexts invoke context-bound rendering on their native surface callbacks.
    /// </summary>
    /// <param name="gameTime">Current draw timing snapshot.</param>
    protected internal virtual void Draw(GameTime gameTime)
    {
    }

    /// <summary>
    /// Releases managed and unmanaged resources owned by this game.
    /// </summary>
    /// <param name="disposing"><see langword="true"/> when called from <see cref="Dispose()"/> or <see cref="DisposeAsync()"/>.</param>
    protected virtual void Dispose(bool disposing)
    {
    }

    /// <summary>
    /// Asynchronously releases resources owned by this game.
    /// </summary>
    /// <returns>A <see cref="ValueTask"/> representing the asynchronous disposal operation.</returns>
    protected virtual ValueTask DisposeAsyncCore()
    {
        Dispose(disposing: true);
        return ValueTask.CompletedTask;
    }

    /// <inheritdoc />
    public void Dispose()
    {
        if (Interlocked.Exchange(ref disposedState, 1) != 0)
            return;

        Dispose(disposing: true);
        GC.SuppressFinalize(this);
    }

    /// <inheritdoc />
    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref disposedState, 1) != 0)
            return;

        await DisposeAsyncCore().ConfigureAwait(false);
        GC.SuppressFinalize(this);
    }
}
