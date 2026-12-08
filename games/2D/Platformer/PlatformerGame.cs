using Orbit.Engine;
using Platformer.GameScenes;

namespace Platformer;

/// <summary>
/// 2D Platformer game entry point hosted by the unified <see cref="GameHost"/> runtime.
/// Preserves the <c>GameSceneView -&gt; GraphicsView -&gt; IDrawable -&gt; ICanvas</c> rendering path without requiring any 3D renderer.
/// </summary>
public sealed class PlatformerGame : SceneGame2D
{
    private static readonly string? DiagnosticsLogFile = Environment.GetEnvironmentVariable("ORBIT3D_DIAGNOSTICS_LOG");
    private readonly IServiceScopeFactory serviceScopeFactory;
    private IServiceScope? sceneScope;
    private long variableUpdateCount;
    private long drawRequestCount;

    public PlatformerGame(IServiceScopeFactory serviceScopeFactory)
    {
        ArgumentNullException.ThrowIfNull(serviceScopeFactory);
        this.serviceScopeFactory = serviceScopeFactory;
    }

    public long FixedStepCount { get; private set; }

    protected override Task OnInitializeAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        FixedStepCount = 0;
        return Task.CompletedTask;
    }

    protected override Task OnLoadAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        sceneScope?.Dispose();
        sceneScope = serviceScopeFactory.CreateScope();
        var firstScene = sceneScope.ServiceProvider.GetRequiredService<FirstScene>();
        SetCurrentScene(firstScene);
        return Task.CompletedTask;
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

        if (!string.IsNullOrWhiteSpace(DiagnosticsLogFile) && (drawRequestCount == 1 || drawRequestCount % 30 == 0))
        {
            var sceneRendered = (CurrentScene as FirstScene)?.RenderedFrames ?? 0;
            try
            {
                File.AppendAllText(
                    DiagnosticsLogFile,
                    $"{DateTime.UtcNow:O} HostState={State};TotalTime={gameTime.TotalSeconds:F3};Updates={variableUpdateCount};FixedUpdates={FixedStepCount};Draws={drawRequestCount};CanvasFrames={sceneRendered}{Environment.NewLine}");
            }
            catch
            {
            }
        }
    }

    protected override async Task OnUnloadAsync(CancellationToken cancellationToken = default)
    {
        await base.OnUnloadAsync(cancellationToken).ConfigureAwait(false);
        sceneScope?.Dispose();
        sceneScope = null;
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            sceneScope?.Dispose();
            sceneScope = null;
        }

        base.Dispose(disposing);
    }
}
