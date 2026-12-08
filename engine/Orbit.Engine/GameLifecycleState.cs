#nullable enable

namespace Orbit.Engine;

/// <summary>
/// Defines the deterministic lifecycle phases of a unified <see cref="Game"/> and <see cref="IGameHost"/>.
/// </summary>
public enum GameLifecycleState
{
    /// <summary>
    /// The runtime has been constructed but not yet initialized.
    /// </summary>
    Uninitialized = 0,

    /// <summary>
    /// The runtime is currently executing <see cref="IGameHost.InitializeAsync"/>.
    /// </summary>
    Initializing = 1,

    /// <summary>
    /// The runtime has completed initialization and is ready to load initial content.
    /// </summary>
    Initialized = 2,

    /// <summary>
    /// The runtime is currently executing <see cref="IGameHost.LoadAsync"/>.
    /// </summary>
    Loading = 3,

    /// <summary>
    /// The runtime is initialized and loaded, and is ready to start execution via <see cref="IGameHost.Start"/>.
    /// </summary>
    Ready = 4,

    /// <summary>
    /// The runtime is actively scheduling and executing gameplay updates.
    /// </summary>
    Running = 5,

    /// <summary>
    /// Gameplay updates are paused; elapsed time does not accumulate while paused.
    /// </summary>
    Paused = 6,

    /// <summary>
    /// The runtime is halting scheduled callbacks and transitioning to <see cref="Stopped"/>.
    /// </summary>
    Stopping = 7,

    /// <summary>
    /// Gameplay execution is stopped and no update callbacks remain scheduled.
    /// </summary>
    Stopped = 8,

    /// <summary>
    /// The runtime and its owned resources have been deterministically disposed.
    /// </summary>
    Disposed = 9
}

/// <summary>
/// Provides data for the <see cref="IGameHost.StateChanged"/> event.
/// </summary>
public sealed class GameLifecycleStateChangedEventArgs : EventArgs
{
    /// <summary>
    /// Initializes a new instance of the <see cref="GameLifecycleStateChangedEventArgs"/> class.
    /// </summary>
    /// <param name="previousState">The lifecycle state prior to the transition.</param>
    /// <param name="currentState">The lifecycle state after the transition.</param>
    public GameLifecycleStateChangedEventArgs(GameLifecycleState previousState, GameLifecycleState currentState)
    {
        PreviousState = previousState;
        CurrentState = currentState;
    }

    /// <summary>
    /// Gets the lifecycle state prior to the transition.
    /// </summary>
    public GameLifecycleState PreviousState { get; }

    /// <summary>
    /// Gets the lifecycle state after the transition.
    /// </summary>
    public GameLifecycleState CurrentState { get; }
}
