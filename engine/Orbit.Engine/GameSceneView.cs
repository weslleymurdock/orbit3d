namespace Orbit.Engine;

/// <summary>
/// A <see cref="View"/> that can be added to your applications UI and enables the ability to render
/// a <see cref="GameScene"/>.
/// Provides full touch/mouse support through use of the <see cref="GraphicsView"/> interaction events.
/// </summary>
public class GameSceneView : GraphicsView, IGameSurface2D
{
    private readonly Action invalidateAction;

    /// <summary>
    /// Creates a new instance of <see cref="GameSceneView"/>.
    /// </summary>
    public GameSceneView()
    {
        BackgroundColor = Colors.Transparent;
        invalidateAction = Invalidate;
    }

    private IGameScene scene;

    /// <summary>
    /// Gets the currently loaded <see cref="IGameScene"/> implementation.
    /// </summary>
    public IGameScene Scene
    {
        get => scene;
        internal set
        {
            scene = value;
            Drawable = value;
        }
    }

    /// <inheritdoc />
    IGameScene IGameSurface2D.Scene
    {
        get => Scene;
        set => Scene = value;
    }

    /// <inheritdoc />
    public void RequestRedraw()
    {
        var activeDispatcher = Dispatcher;
        if (activeDispatcher is { IsDispatchRequired: true })
        {
            activeDispatcher.Dispatch(invalidateAction);
            return;
        }

        Invalidate();
    }
}
