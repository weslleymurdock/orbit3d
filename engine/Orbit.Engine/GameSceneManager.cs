namespace Orbit.Engine;

/// <summary>
/// Implementation of the <see cref="IGameSceneManager"/> interface, enabling support for the management of the life of a <see cref="GameScene"/>.
/// </summary>
public class GameSceneManager : IGameSceneManager
{
    /// <summary>
    /// Creates a new instance of <see cref="GameSceneManager"/>.
    /// </summary>
    /// <param name="dispatcher">The <see cref="IDispatcher"/> implementation, responsible for managing the game engine looping mechanism.</param>
    /// <param name="serviceScopeFactory">The <see cref="IServiceScopeFactory"/> implementation, responsible for enabling the ability to manage scoped service lifetimes.</param>
    public GameSceneManager(
        IDispatcher dispatcher,
        IServiceScopeFactory serviceScopeFactory)
        : this(dispatcher, serviceScopeFactory, SystemGameClock.Instance)
    {
    }

    /// <summary>
    /// Creates a new instance of <see cref="GameSceneManager"/> with an explicit monotonic <see cref="IGameClock"/>.
    /// </summary>
    /// <param name="dispatcher">The <see cref="IDispatcher"/> implementation, responsible for managing the game engine looping mechanism.</param>
    /// <param name="serviceScopeFactory">The <see cref="IServiceScopeFactory"/> implementation, responsible for enabling the ability to manage scoped service lifetimes.</param>
    /// <param name="clock">The monotonic <see cref="IGameClock"/> used to measure frame deltas.</param>
    public GameSceneManager(
        IDispatcher dispatcher,
        IServiceScopeFactory serviceScopeFactory,
        IGameClock clock)
    {
        this.dispatcher = dispatcher;
        this.serviceScopeFactory = serviceScopeFactory;
        this.clock = clock ?? SystemGameClock.Instance;
    }

    private readonly IDispatcher dispatcher;
    private readonly IServiceScopeFactory serviceScopeFactory;
    private readonly IGameClock clock;
    private IServiceScope serviceScope;
    private double callbackMilliseconds = 16;
    private double frameRate = 62.5;
    private GameState gameState;
    private GameSceneView gameSceneView;
    private TimeSpan lastUpdate;
    private int loopGeneration;

    /// <summary>
    /// Gets the currently loaded <see cref="GameScene"/>.
    /// </summary>
    public IGameScene CurrentScene { get; private set; }

    /// <summary>
    /// Gets the current frame rate in frames per second.
    /// </summary>
    public double FrameRate
    {
        get => frameRate;
        set
        {
            frameRate = value;
            callbackMilliseconds = value != 0 ? 1000d / value : 0;// TODO: Is this dangerous???
        }
    }

    /// <inheritdoc />
    public GameState State
    {
        get => gameState;
        set
        {
            var previousState = gameState;
            gameState = value;
            var generation = Interlocked.Increment(ref loopGeneration);
            if (value == GameState.Started && previousState != GameState.Started)
            {
                lastUpdate = clock.CurrentTime;
            }
            UpdateScene(generation);
            StateChanged?.Invoke(this, new GameStateChangedEventArgs(value));
        }
    }

    /// <inheritdoc />
    public event EventHandler<GameStateChangedEventArgs> StateChanged;

    /// <inheritdoc />
    public void LoadScene<TScene>(GameSceneView gameSceneView)
        where TScene : IGameScene
    {
        LoadScene(typeof(TScene), gameSceneView);
    }

    /// <inheritdoc />
    public void LoadScene(Type sceneType, GameSceneView gameSceneView)
    {
        this.serviceScope?.Dispose();

        this.serviceScope = this.serviceScopeFactory.CreateScope();

        var gameScene = (GameScene)this.serviceScope.ServiceProvider.GetRequiredService(sceneType);

        CurrentScene = gameScene;

        this.gameSceneView = gameSceneView;
        gameSceneView.Scene = gameScene;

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
        if (gameState == GameState.Started)
        {
            return;
        }

        lastUpdate = clock.CurrentTime;
        State = GameState.Started;
    }

    /// <inheritdoc />
    public void Stop()
    {
        State = GameState.Loaded;
    }

    private void UpdateScene(int generation)
    {
        if (gameState != GameState.Started || generation != Volatile.Read(ref loopGeneration))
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

        gameSceneView?.Invalidate();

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
