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
/// Reusable <see cref="Game"/> implementation that coordinates an <see cref="IGameScene"/> and an optional <see cref="IGameSurface2D"/>
/// while preserving the <c>GameSceneView -&gt; GraphicsView -&gt; IDrawable -&gt; ICanvas</c> rendering path.
/// </summary>
public class SceneGame2D : Game
{
    private readonly Func<CancellationToken, Task<IGameScene>>? sceneFactory;
    private readonly object surfaceLock = new();
    private IGameSurface2D? surface;

    /// <summary>
    /// Initializes a new instance of the <see cref="SceneGame2D"/> class for derived classes that assign <see cref="SetCurrentScene"/> during <see cref="OnLoadAsync"/>.
    /// </summary>
    /// <param name="surface">Optional 2D presentation surface.</param>
    protected SceneGame2D(IGameSurface2D? surface = null)
    {
        this.surface = surface;
    }

    /// <summary>
    /// Initializes a new instance of the <see cref="SceneGame2D"/> class with an existing scene instance.
    /// </summary>
    /// <param name="scene">The 2D scene to run.</param>
    /// <param name="surface">Optional 2D presentation surface.</param>
    public SceneGame2D(IGameScene scene, IGameSurface2D? surface = null)
    {
        ArgumentNullException.ThrowIfNull(scene);
        this.sceneFactory = _ => Task.FromResult(scene);
        this.surface = surface;
    }

    /// <summary>
    /// Initializes a new instance of the <see cref="SceneGame2D"/> class with a synchronous scene factory invoked during <see cref="OnLoadAsync"/>.
    /// </summary>
    /// <param name="sceneFactory">Factory that creates the initial <see cref="IGameScene"/> during loading.</param>
    /// <param name="surface">Optional 2D presentation surface.</param>
    public SceneGame2D(Func<IGameScene> sceneFactory, IGameSurface2D? surface = null)
    {
        ArgumentNullException.ThrowIfNull(sceneFactory);
        this.sceneFactory = _ => Task.FromResult(sceneFactory());
        this.surface = surface;
    }

    /// <summary>
    /// Initializes a new instance of the <see cref="SceneGame2D"/> class with an asynchronous scene factory invoked during <see cref="OnLoadAsync"/>.
    /// </summary>
    /// <param name="sceneFactory">Asynchronous factory that creates the initial <see cref="IGameScene"/> during loading.</param>
    /// <param name="surface">Optional 2D presentation surface.</param>
    public SceneGame2D(Func<CancellationToken, Task<IGameScene>> sceneFactory, IGameSurface2D? surface = null)
    {
        ArgumentNullException.ThrowIfNull(sceneFactory);
        this.sceneFactory = sceneFactory;
        this.surface = surface;
    }

    /// <summary>
    /// Gets the currently loaded 2D scene, if any.
    /// </summary>
    public IGameScene? CurrentScene { get; private set; }

    /// <summary>
    /// Gets the currently attached 2D surface, if any.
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
    /// Attaches or replaces the 2D presentation surface without recreating gameplay state.
    /// </summary>
    /// <param name="gameSurface">The 2D surface to attach, or <see langword="null"/> to run headlessly.</param>
    public void AttachSurface(IGameSurface2D? gameSurface)
    {
        IGameScene? activeScene;
        lock (surfaceLock)
        {
            surface = gameSurface;
            activeScene = CurrentScene;
        }

        if (gameSurface is not null && activeScene is not null)
        {
            gameSurface.Scene = activeScene;
            gameSurface.RequestRedraw();
        }
        Host?.NotifySurfaceAvailabilityChanged(gameSurface is not null);
    }

    /// <summary>
    /// Detaches the currently bound 2D surface without losing scene or gameplay state.
    /// </summary>
    public void DetachSurface()
    {
        lock (surfaceLock)
        {
            surface = null;
        }
        Host?.NotifySurfaceAvailabilityChanged(false);
    }

    /// <summary>
    /// Assigns the active 2D scene and synchronizes any attached <see cref="IGameSurface2D"/>.
    /// </summary>
    /// <param name="scene">The loaded scene to activate, or <see langword="null"/> to clear.</param>
    protected void SetCurrentScene(IGameScene? scene)
    {
        IGameSurface2D? activeSurface;
        lock (surfaceLock)
        {
            CurrentScene = scene;
            activeSurface = surface;
        }

        if (activeSurface is not null)
        {
            activeSurface.Scene = scene;
            if (scene is not null)
            {
                activeSurface.RequestRedraw();
            }
        }
    }

    /// <inheritdoc />
    protected internal override async Task OnLoadAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (sceneFactory is null)
            return;

        var loadedScene = await sceneFactory(cancellationToken).ConfigureAwait(false)
            ?? throw new InvalidOperationException("The 2D scene factory returned null.");

        SetCurrentScene(loadedScene);
    }

    /// <inheritdoc />
    protected internal override Task OnUnloadAsync(CancellationToken cancellationToken = default)
    {
        IGameSurface2D? activeSurface;
        IGameScene? unloadedScene;
        lock (surfaceLock)
        {
            activeSurface = surface;
            unloadedScene = CurrentScene;
            CurrentScene = null;
        }

        if (activeSurface is not null && ReferenceEquals(activeSurface.Scene, unloadedScene))
        {
            activeSurface.Scene = null;
        }

        if (unloadedScene is IDisposable disposableScene)
        {
            disposableScene.Dispose();
        }

        return Task.CompletedTask;
    }

    /// <inheritdoc />
    protected internal override void FixedUpdate(GameTime gameTime)
    {
        var activeScene = CurrentScene;
        if (activeScene is null)
            return;

        if (activeScene is IFixedUpdate fixedScene)
        {
            fixedScene.FixedUpdate(gameTime);
        }

        if (activeScene is GameObjectContainer container)
        {
            DispatchFixedUpdateToChildren(container, gameTime);
        }
    }

    /// <inheritdoc />
    protected internal override void Update(GameTime gameTime)
    {
        var activeScene = CurrentScene;
        if (activeScene is null)
            return;

        if (activeScene is IGameTimeUpdate timeAwareScene)
        {
            timeAwareScene.Update(gameTime);
        }
        else
        {
            activeScene.Update(gameTime.ElapsedMilliseconds);
        }
    }

    /// <inheritdoc />
    protected internal override void Draw(GameTime gameTime)
    {
        IGameSurface2D? activeSurface;
        lock (surfaceLock)
        {
            activeSurface = surface;
        }

        activeSurface?.RequestRedraw();
    }

    private static void DispatchFixedUpdateToChildren(GameObjectContainer container, GameTime gameTime)
    {
        var snapshot = container.GameObjectsSnapshot;
        for (var i = 0; i < snapshot.Count; i++)
        {
            var child = snapshot[i];
            if (child is IFixedUpdate fixedChild)
            {
                fixedChild.FixedUpdate(gameTime);
            }

            if (child is GameObjectContainer nestedContainer)
            {
                DispatchFixedUpdateToChildren(nestedContainer, gameTime);
            }
        }
    }
}
