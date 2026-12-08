using System.Globalization;
using Orbit.Engine;
using Platformer.GameScenes;

namespace Platformer;

/// <summary>
/// 2D Platformer game entry point hosted by the unified <see cref="GameHost"/> runtime and <see cref="GameSceneManager"/>.
/// Demonstrates multi-scene registration, immediate and deferred transitions, scene activation/deactivation,
/// runtime object and component attachment/removal, deferred destruction, and lifecycle diagnostics
/// while preserving the <c>GameSceneView -&gt; GraphicsView -&gt; IDrawable -&gt; ICanvas</c> rendering path.
/// </summary>
public sealed class PlatformerGame : SceneGame2D
{
    private static readonly string? DiagnosticsLogFile = Environment.GetEnvironmentVariable("ORBIT3D_DIAGNOSTICS_LOG");
    private long variableUpdateCount;
    private long drawRequestCount;
    private int transitionCount;

    public PlatformerGame(IServiceScopeFactory serviceScopeFactory)
        : base(surface: null, serviceScopeFactory: serviceScopeFactory)
    {
        ArgumentNullException.ThrowIfNull(serviceScopeFactory);

        SceneManager.RegisterScene(FirstScene.SceneKey, (sp, _) =>
        {
            var scene = sp!.GetRequiredService<FirstScene>();
            WireLevelCallbacks(scene, nextSceneKey: SecondScene.SceneKey);
            return Task.FromResult<IGameScene>(scene);
        });

        SceneManager.RegisterScene(SecondScene.SceneKey, (sp, _) =>
        {
            var scene = sp!.GetRequiredService<SecondScene>();
            WireLevelCallbacks(scene, nextSceneKey: FirstScene.SceneKey);
            return Task.FromResult<IGameScene>(scene);
        });

        SceneManager.SceneChanged += OnSceneChanged;
    }

    public long FixedStepCount { get; private set; }

    public int TransitionCount => Volatile.Read(ref transitionCount);

    public event Action<string>? DiagnosticsUpdated;

    protected override Task OnInitializeAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        FixedStepCount = 0;
        variableUpdateCount = 0;
        drawRequestCount = 0;
        transitionCount = 0;
        return Task.CompletedTask;
    }

    protected override async Task OnLoadAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        await SceneManager.TransitionToAsync(
            FirstScene.SceneKey,
            new SceneTransitionOptions
            {
                Mode = SceneTransitionMode.Immediate,
                ActivateIncomingScene = false,
                UnloadPreviousScene = true
            },
            cancellationToken).ConfigureAwait(false);
    }

    protected override void FixedUpdate(GameTime gameTime)
    {
        FixedStepCount++;
        base.FixedUpdate(gameTime);
    }

    protected override void Update(GameTime gameTime)
    {
        variableUpdateCount++;
        base.Update(gameTime);
    }

    protected override void Draw(GameTime gameTime)
    {
        drawRequestCount++;
        base.Draw(gameTime);

        if (drawRequestCount == 1 || drawRequestCount % 20 == 0)
        {
            PublishDiagnostics(logToFile: drawRequestCount == 1 || drawRequestCount % 30 == 0);
        }
    }

    public async Task<IGameScene> SwitchToNextSceneAsync(SceneTransitionMode mode = SceneTransitionMode.Immediate)
    {
        var nextKey = CurrentScene?.Name == FirstScene.SceneKey
            ? SecondScene.SceneKey
            : FirstScene.SceneKey;

        var result = await SceneManager.TransitionToAsync(
            nextKey,
            new SceneTransitionOptions
            {
                Mode = mode,
                UnloadPreviousScene = true
            }).ConfigureAwait(false);

        PublishDiagnostics(logToFile: true);
        return result;
    }

    public void RequestNextSceneDeferred()
    {
        var nextKey = CurrentScene?.Name == FirstScene.SceneKey
            ? SecondScene.SceneKey
            : FirstScene.SceneKey;

        SceneManager.RequestTransition(nextKey, unloadPreviousScene: true);
    }

    public bool ToggleCurrentSceneActive()
    {
        var scene = CurrentScene;
        if (scene is null)
            return false;

        if (scene.IsActive)
        {
            SceneManager.DeactivateCurrentScene();
        }
        else if (scene.LifecycleState is SceneLifecycleState.Loaded or SceneLifecycleState.Inactive)
        {
            SceneManager.ActivateCurrentScene();
        }

        Surface?.RequestRedraw();
        PublishDiagnostics(logToFile: true);
        return scene.IsActive;
    }

    public bool ToggleSpeedBoostComponent()
    {
        var enabled = (CurrentScene as PlatformerLevelScene)?.TogglePlayerSpeedBoostComponent() ?? false;
        Surface?.RequestRedraw();
        PublishDiagnostics(logToFile: true);
        return enabled;
    }

    public void SpawnBonusCherry()
    {
        (CurrentScene as PlatformerLevelScene)?.SpawnBonusCherry();
        Surface?.RequestRedraw();
        PublishDiagnostics(logToFile: true);
    }

    public bool RemoveCherryWithoutDestroying()
    {
        var removed = (CurrentScene as PlatformerLevelScene)?.RemoveFirstCherryWithoutDestroying() ?? false;
        Surface?.RequestRedraw();
        PublishDiagnostics(logToFile: true);
        return removed;
    }

    public bool DestroyCherryDeferred()
    {
        var requested = (CurrentScene as PlatformerLevelScene)?.DestroyFirstCherryDeferred() ?? false;
        if (CurrentScene is { IsActive: false })
        {
            CurrentScene.ProcessPendingDestructions();
        }

        Surface?.RequestRedraw();
        PublishDiagnostics(logToFile: true);
        return requested;
    }

    public string CaptureDiagnosticsText()
    {
        var level = CurrentScene as PlatformerLevelScene;
        var sceneName = CurrentScene?.Name ?? "None";
        var sceneState = CurrentScene?.LifecycleState.ToString() ?? "None";
        var objects = CurrentScene?.GameObjectsSnapshot.Count ?? 0;
        var cherries = level?.RemainingCherriesCount ?? 0;
        var components = level?.ActiveComponentCount ?? 0;
        var boost = level?.Player.HasSpeedBoost == true ? "On" : "Off";
        var destroyed = level?.DestroyedCherriesCount ?? 0;
        var spawned = level?.SpawnedBonusCount ?? 0;
        var canvasFrames = level?.RenderedFrames ?? 0;
        var totalSeconds = Host?.CurrentGameTime.TotalSeconds ?? 0.0;

        return string.Format(
            CultureInfo.InvariantCulture,
            "HostState={0};Scene={1};SceneState={2};Transitions={3};Objects={4};Cherries={5};Components={6};Boost={7};Spawned={8};Destroyed={9};TotalTime={10:F3};Updates={11};FixedUpdates={12};Draws={13};CanvasFrames={14}",
            State,
            sceneName,
            sceneState,
            TransitionCount,
            objects,
            cherries,
            components,
            boost,
            spawned,
            destroyed,
            totalSeconds,
            Interlocked.Read(ref variableUpdateCount),
            FixedStepCount,
            Interlocked.Read(ref drawRequestCount),
            canvasFrames);
    }

    private void PublishDiagnostics(bool logToFile)
    {
        var text = CaptureDiagnosticsText();
        DiagnosticsUpdated?.Invoke(text);

        if (logToFile && !string.IsNullOrWhiteSpace(DiagnosticsLogFile))
        {
            try
            {
                File.AppendAllText(DiagnosticsLogFile, $"{DateTime.UtcNow:O} {text}{Environment.NewLine}");
            }
            catch
            {
            }
        }
    }

    private void WireLevelCallbacks(PlatformerLevelScene scene, string nextSceneKey)
    {
        scene.AllCherriesCollected = () =>
        {
            if (!SceneManager.IsDisposed)
            {
                SceneManager.RequestTransition(nextSceneKey, unloadPreviousScene: true);
            }
        };
    }

    private void OnSceneChanged(object? sender, SceneChangedEventArgs<IGameScene> args)
    {
        if (args.CurrentScene is not null)
        {
            var count = Interlocked.Increment(ref transitionCount);
            if (count > 1)
            {
                PublishDiagnostics(logToFile: true);
            }
        }
    }
}
