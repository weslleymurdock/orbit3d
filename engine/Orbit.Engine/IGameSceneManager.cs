#nullable enable

namespace Orbit.Engine;

/// <summary>
/// Interface definition representing a manager capable of coordinating 2D <see cref="IGameScene"/> registration,
/// lifecycle activation/deactivation, loading/unloading, deterministic transitions, and legacy <see cref="GameState"/> compatibility.
/// </summary>
public interface IGameSceneManager : ISceneManager<IGameScene>
{
    /// <summary>
    /// Gets the legacy gameplay state of the manager.
    /// </summary>
    GameState State { get; }

    /// <summary>
    /// Event raised when the <see cref="State"/> property changes.
    /// </summary>
    event EventHandler<GameStateChangedEventArgs>? StateChanged;

    /// <summary>
    /// Attaches an optional <see cref="IGameSurface2D"/> presentation target (such as <see cref="GameSceneView"/>)
    /// synchronized automatically on scene changes.
    /// </summary>
    /// <param name="surface">The 2D surface to bind, or <see langword="null"/> for headless operation.</param>
    void AttachSurface(IGameSurface2D? surface);

    /// <summary>
    /// Detaches any currently bound <see cref="IGameSurface2D"/> without unloading the active scene.
    /// </summary>
    void DetachSurface();

    /// <summary>
    /// Moves the currently loaded <see cref="GameScene"/> into a completed state (<see cref="GameState.Completed"/>).
    /// </summary>
    void Complete();

    /// <summary>
    /// Moves the currently loaded <see cref="GameScene"/> into a failed state (<see cref="GameState.GameOver"/>).
    /// </summary>
    void GameOver();

    /// <summary>
    /// Loads the supplied <typeparamref name="TScene"/> into the supplied <paramref name="gameSceneView"/>.
    /// Creates a dedicated <see cref="IServiceScope"/> when configured with an <see cref="IServiceScopeFactory"/>.
    /// </summary>
    /// <typeparam name="TScene">An implementation of <see cref="IGameScene"/> to load.</typeparam>
    /// <param name="gameSceneView">The destination <see cref="GameSceneView"/> to display.</param>
    void LoadScene<TScene>(GameSceneView gameSceneView)
        where TScene : IGameScene;

    /// <summary>
    /// Loads the supplied <paramref name="sceneType"/> into the supplied <paramref name="gameSceneView"/>.
    /// Creates a dedicated <see cref="IServiceScope"/> when configured with an <see cref="IServiceScopeFactory"/>.
    /// </summary>
    /// <param name="sceneType">An implementation of <see cref="IGameScene"/> to load.</param>
    /// <param name="gameSceneView">The destination <see cref="GameSceneView"/> to display.</param>
    void LoadScene(Type sceneType, GameSceneView gameSceneView);

    /// <summary>
    /// Pauses the currently running <see cref="GameScene"/> (<see cref="GameState.Paused"/>).
    /// </summary>
    void Pause();

    /// <summary>
    /// Starts the currently loaded <see cref="GameScene"/> (<see cref="GameState.Started"/>) and activates its lifecycle.
    /// </summary>
    void Start();

    /// <summary>
    /// Stops the currently running <see cref="GameScene"/> (<see cref="GameState.Loaded"/>).
    /// </summary>
    void Stop();
}
