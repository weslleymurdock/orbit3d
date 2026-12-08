#nullable enable

namespace Orbit.Engine;

/// <summary>
/// Coordinates deterministic lifecycle transitions, monotonic timing, variable/fixed gameplay updates,
/// independent draw coordination, and application lifecycle notifications for a <see cref="Orbit.Engine.Game"/>.
/// </summary>
public interface IGameHost : IDisposable, IAsyncDisposable
{
    /// <summary>
    /// Gets the game instance managed by this host.
    /// </summary>
    Game Game { get; }

    /// <summary>
    /// Gets the current lifecycle state of the host.
    /// </summary>
    GameLifecycleState State { get; }

    /// <summary>
    /// Gets the immutable runtime options configured for this host.
    /// </summary>
    GameRuntimeOptions Options { get; }

    /// <summary>
    /// Gets the most recent gameplay <see cref="GameTime"/> snapshot.
    /// </summary>
    GameTime CurrentGameTime { get; }

    /// <summary>
    /// Gets the current accumulated fixed-timestep remainder.
    /// </summary>
    TimeSpan AccumulatedFixedTime { get; }

    /// <summary>
    /// Gets a value indicating whether <see cref="ShutdownAsync"/> has completed.
    /// </summary>
    bool IsShutDown { get; }

    /// <summary>
    /// Gets a value indicating whether the host has been notified that the application is currently suspended.
    /// </summary>
    bool IsApplicationSuspended { get; }

    /// <summary>
    /// Gets a value indicating whether an active presentation surface is currently available.
    /// </summary>
    bool IsSurfaceAvailable { get; }

    /// <summary>
    /// Raised whenever <see cref="State"/> transitions to a new <see cref="GameLifecycleState"/>.
    /// </summary>
    event EventHandler<GameLifecycleStateChangedEventArgs>? StateChanged;

    /// <summary>
    /// Initializes the game runtime from <see cref="GameLifecycleState.Uninitialized"/> to <see cref="GameLifecycleState.Initialized"/>.
    /// </summary>
    /// <param name="cancellationToken">Cancellation token for initialization.</param>
    Task InitializeAsync(CancellationToken cancellationToken = default);

    /// <summary>
    /// Loads initial game content and transitions from <see cref="GameLifecycleState.Initialized"/> to <see cref="GameLifecycleState.Ready"/>.
    /// </summary>
    /// <param name="cancellationToken">Cancellation token for loading.</param>
    Task LoadAsync(CancellationToken cancellationToken = default);

    /// <summary>
    /// Convenience method that initializes (if uninitialized), loads (if initialized), and starts execution (if ready or stopped).
    /// </summary>
    /// <param name="cancellationToken">Cancellation token for initialization and loading.</param>
    Task StartAsync(CancellationToken cancellationToken = default);

    /// <summary>
    /// Starts gameplay update scheduling from <see cref="GameLifecycleState.Ready"/> or <see cref="GameLifecycleState.Stopped"/>.
    /// </summary>
    void Start();

    /// <summary>
    /// Pauses gameplay update scheduling from <see cref="GameLifecycleState.Running"/>.
    /// </summary>
    void Pause();

    /// <summary>
    /// Resumes gameplay update scheduling from <see cref="GameLifecycleState.Paused"/> without accumulating paused wall-clock time.
    /// </summary>
    void Resume();

    /// <summary>
    /// Stops gameplay update scheduling from <see cref="GameLifecycleState.Running"/> or <see cref="GameLifecycleState.Paused"/>.
    /// </summary>
    void Stop();

    /// <summary>
    /// Halts all scheduled callbacks, waits for any in-flight update or render callback to finish, and unloads runtime state.
    /// </summary>
    /// <param name="cancellationToken">Cancellation token for unload and shutdown hooks.</param>
    Task ShutdownAsync(CancellationToken cancellationToken = default);

    /// <summary>
    /// Executes one deterministic update tick (zero or more bounded <see cref="Game.FixedUpdate"/> steps followed by one <see cref="Game.Update"/> step)
    /// when the host is in <see cref="GameLifecycleState.Running"/>.
    /// </summary>
    /// <returns><see langword="true"/> if an update step executed; <see langword="false"/> if the host is not running or a step is already in progress.</returns>
    bool Step();

    /// <summary>
    /// Executes one render callback independently of gameplay updates when the host is in a renderable state.
    /// </summary>
    /// <param name="renderCallback">Optional context-bound render action; defaults to <see cref="Game.Draw"/> when <see langword="null"/>.</param>
    /// <returns><see langword="true"/> if the render callback executed; otherwise <see langword="false"/>.</returns>
    bool Render(Action<GameTime>? renderCallback = null);

    /// <summary>
    /// Notifies the host that the enclosing application is entering background/suspended state.
    /// </summary>
    void NotifyApplicationSuspended();

    /// <summary>
    /// Notifies the host that the enclosing application has returned to the foreground/resumed state.
    /// </summary>
    void NotifyApplicationResumed();

    /// <summary>
    /// Notifies the host that the enclosing application is terminating so scheduled callbacks stop deterministically.
    /// </summary>
    void NotifyApplicationTerminating();

    /// <summary>
    /// Notifies the host when a presentation window or graphics surface becomes available or unavailable.
    /// </summary>
    /// <param name="isAvailable"><see langword="true"/> when a surface is available; otherwise <see langword="false"/>.</param>
    void NotifySurfaceAvailabilityChanged(bool isAvailable);
}
