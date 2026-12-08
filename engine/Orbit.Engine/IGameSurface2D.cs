#nullable enable

namespace Orbit.Engine;

/// <summary>
/// Optional interface for gameplay scenes or objects that participate in deterministic fixed-timestep updates.
/// </summary>
public interface IFixedUpdate
{
    /// <summary>
    /// Advances fixed-timestep state using the configured fixed interval.
    /// </summary>
    /// <param name="gameTime">Fixed-step timing snapshot.</param>
    void FixedUpdate(GameTime gameTime);
}

/// <summary>
/// Optional interface for gameplay scenes or objects that consume backend-neutral <see cref="GameTime"/> snapshots during variable updates.
/// </summary>
public interface IGameTimeUpdate
{
    /// <summary>
    /// Advances variable-step state using the supplied <paramref name="gameTime"/>.
    /// </summary>
    /// <param name="gameTime">Variable-step timing snapshot.</param>
    void Update(GameTime gameTime);
}

/// <summary>
/// Represents an optional 2D presentation target (such as <see cref="GameSceneView"/>) that displays an <see cref="IGameScene"/>
/// without requiring a live WinUI/MAUI control tree during unit tests.
/// </summary>
public interface IGameSurface2D
{
    /// <summary>
    /// Gets or sets the 2D scene bound to this surface.
    /// </summary>
    IGameScene? Scene { get; set; }

    /// <summary>
    /// Requests a non-blocking redraw on the surface's presentation path.
    /// </summary>
    void RequestRedraw();
}

/// <summary>
/// Reusable <see cref="Game"/> implementation that coordinates a <see cref="GameSceneManager"/>, active <see cref="IGameScene"/> lifecycle,
/// immediate/deferred scene transitions, and an optional <see cref="IGameSurface2D"/>
/// while preserving the <c>GameSceneView -&gt; GraphicsView -&gt; IDrawable -&gt; ICanvas</c> rendering path.
/// </summary>
public class SceneGame2D : Game
{
    private readonly Func<CancellationToken, Task<IGameScene>>? sceneFactory;
    private readonly bool ownsSceneManager;

    /// <summary>
    /// Initializes a new instance of the <see cref="SceneGame2D"/> class for derived classes that register scenes on <see cref="SceneManager"/>
    /// or call <see cref="SetCurrentScene"/> during <see cref="OnLoadAsync"/>.
    /// </summary>
    /// <param name="surface">Optional 2D presentation surface.</param>
    /// <param name="serviceScopeFactory">Optional service scope factory for per-scene dependency scopes.</param>
    protected SceneGame2D(IGameSurface2D? surface = null, IServiceScopeFactory? serviceScopeFactory = null)
        : this(new GameSceneManager(serviceScopeFactory), surface, ownsSceneManager: true)
    {
    }

    /// <summary>
    /// Initializes a new instance of the <see cref="SceneGame2D"/> class using an externally supplied <see cref="GameSceneManager"/>.
    /// </summary>
    /// <param name="sceneManager">The scene manager used to coordinate scenes for this game.</param>
    /// <param name="surface">Optional 2D presentation surface.</param>
    /// <param name="ownsSceneManager">Whether disposing this game also disposes <paramref name="sceneManager"/>.</param>
    public SceneGame2D(GameSceneManager sceneManager, IGameSurface2D? surface = null, bool ownsSceneManager = false)
    {
        ArgumentNullException.ThrowIfNull(sceneManager);
        SceneManager = sceneManager;
        this.ownsSceneManager = ownsSceneManager;
        SceneManager.BindToGameHost(ShouldActivateIncomingScenes);
        if (surface is not null)
        {
            SceneManager.AttachSurface(surface);
        }
    }

    /// <summary>
    /// Initializes a new instance of the <see cref="SceneGame2D"/> class with an existing scene instance.
    /// </summary>
    /// <param name="scene">The initial 2D scene to run.</param>
    /// <param name="surface">Optional 2D presentation surface.</param>
    public SceneGame2D(IGameScene scene, IGameSurface2D? surface = null)
        : this(new GameSceneManager(), surface, ownsSceneManager: true)
    {
        ArgumentNullException.ThrowIfNull(scene);
        sceneFactory = _ => Task.FromResult(scene);
    }

    /// <summary>
    /// Initializes a new instance of the <see cref="SceneGame2D"/> class with a synchronous scene factory invoked during <see cref="OnLoadAsync"/>.
    /// </summary>
    /// <param name="sceneFactory">Factory that creates the initial <see cref="IGameScene"/> during loading.</param>
    /// <param name="surface">Optional 2D presentation surface.</param>
    public SceneGame2D(Func<IGameScene> sceneFactory, IGameSurface2D? surface = null)
        : this(new GameSceneManager(), surface, ownsSceneManager: true)
    {
        ArgumentNullException.ThrowIfNull(sceneFactory);
        this.sceneFactory = _ => Task.FromResult(sceneFactory());
    }

    /// <summary>
    /// Initializes a new instance of the <see cref="SceneGame2D"/> class with an asynchronous scene factory invoked during <see cref="OnLoadAsync"/>.
    /// </summary>
    /// <param name="sceneFactory">Asynchronous factory that creates the initial <see cref="IGameScene"/> during loading.</param>
    /// <param name="surface">Optional 2D presentation surface.</param>
    public SceneGame2D(Func<CancellationToken, Task<IGameScene>> sceneFactory, IGameSurface2D? surface = null)
        : this(new GameSceneManager(), surface, ownsSceneManager: true)
    {
        ArgumentNullException.ThrowIfNull(sceneFactory);
        this.sceneFactory = sceneFactory;
    }

    /// <summary>
    /// Gets the 2D scene manager coordinating scenes and transitions for this game.
    /// </summary>
    public GameSceneManager SceneManager { get; }

    /// <summary>
    /// Gets the currently loaded 2D scene, if any.
    /// </summary>
    public IGameScene? CurrentScene => SceneManager.CurrentScene;

    /// <summary>
    /// Gets the currently attached 2D surface, if any.
    /// </summary>
    public IGameSurface2D? Surface => SceneManager.Surface;

    /// <summary>
    /// Attaches or replaces the 2D presentation surface without recreating gameplay state.
    /// </summary>
    /// <param name="gameSurface">The 2D surface to attach, or <see langword="null"/> to run headlessly.</param>
    public void AttachSurface(IGameSurface2D? gameSurface)
    {
        SceneManager.AttachSurface(gameSurface);
        Host?.NotifySurfaceAvailabilityChanged(gameSurface is not null);
    }

    /// <summary>
    /// Detaches the currently bound 2D surface without losing scene or gameplay state.
    /// </summary>
    public void DetachSurface()
    {
        SceneManager.DetachSurface();
        Host?.NotifySurfaceAvailabilityChanged(false);
    }

    /// <summary>
    /// Assigns the current 2D scene directly, ensuring it is initialized and loaded, and synchronizes any attached <see cref="IGameSurface2D"/>.
    /// </summary>
    /// <param name="scene">The scene to set, or <see langword="null"/> to unload the current scene.</param>
    protected void SetCurrentScene(IGameScene? scene)
    {
        SceneManager.CommitDirectSceneFromHost(scene, activateIncoming: ShouldActivateIncomingScenes());
    }

    /// <inheritdoc />
    protected internal override async Task OnLoadAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (sceneFactory is null)
            return;

        var loadedScene = await sceneFactory(cancellationToken).ConfigureAwait(false)
            ?? throw new InvalidOperationException("The 2D scene factory returned null.");

        await SceneManager.TransitionToAsync(
            loadedScene,
            new SceneTransitionOptions
            {
                Mode = SceneTransitionMode.Immediate,
                ActivateIncomingScene = false,
                UnloadPreviousScene = true
            },
            cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc />
    protected internal override void OnStarted()
    {
        if (SceneManager.CurrentScene is { LifecycleState: SceneLifecycleState.Loaded or SceneLifecycleState.Inactive })
        {
            SceneManager.ActivateCurrentScene();
        }
    }

    /// <inheritdoc />
    protected internal override Task OnUnloadAsync(CancellationToken cancellationToken = default)
    {
        if (!SceneManager.IsDisposed)
        {
            SceneManager.UnloadCurrentScene();
        }

        return Task.CompletedTask;
    }

    /// <inheritdoc />
    protected internal override void FixedUpdate(GameTime gameTime)
    {
        SceneManager.FixedUpdate(gameTime);
    }

    /// <inheritdoc />
    protected internal override void Update(GameTime gameTime)
    {
        SceneManager.Update(gameTime);
    }

    /// <inheritdoc />
    protected internal override void Draw(GameTime gameTime)
    {
        SceneManager.Surface?.RequestRedraw();
    }

    /// <inheritdoc />
    protected override void Dispose(bool disposing)
    {
        if (disposing && ownsSceneManager && !SceneManager.IsDisposed)
        {
            SceneManager.Dispose();
        }

        base.Dispose(disposing);
    }

    private bool ShouldActivateIncomingScenes() =>
        State is GameLifecycleState.Running or GameLifecycleState.Paused;
}
