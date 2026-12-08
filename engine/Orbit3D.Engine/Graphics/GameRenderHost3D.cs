using Orbit.Engine;

namespace Orbit3D.Engine.Graphics;

/// <summary>
/// Coordinates a backend-neutral <see cref="IGraphicsRenderSurface"/> with an <see cref="IGameHost"/>,
/// managing device/renderer ownership, <see cref="GpuResourceCache"/> lifecycle, surface resizing, and thread-safe frame rendering
/// without forcing gameplay updates or recreating game state on context loss.
/// </summary>
public sealed class GameRenderHost3D : IDisposable
{
    private readonly Func<IGameHost?> hostAccessor;
    private readonly GameSceneView3D sceneView;
    private readonly GpuResourceCache gpuResourceCache;
    private readonly Action<IRenderDevice, IRenderer3D>? onDeviceCreated;
    private readonly Action? onDeviceLost;
    private readonly Action<int, int>? onSurfaceResized;
    private readonly Action<GameTime, IRenderDevice, IRenderer3D> onRenderFrame;
    private readonly object renderStateLock = new();

    private IGraphicsRenderSurface? attachedSurface;
    private IRenderDevice? activeDevice;
    private IRenderer3D? activeRenderer;
    private int surfaceWidth;
    private int surfaceHeight;
    private int contextCreationCount;
    private int contextLossCount;
    private long totalRenderedFrames;
    private bool disposed;

    /// <summary>
    /// Initializes a new instance of the <see cref="GameRenderHost3D"/> class.
    /// </summary>
    /// <param name="hostAccessor">Delegate returning the active <see cref="IGameHost"/> coordinating the game.</param>
    /// <param name="sceneView">The 3D scene view metadata owner.</param>
    /// <param name="gpuResourceCache">The GPU resource cache aligned with the active device.</param>
    /// <param name="onRenderFrame">Callback invoked on the graphics context thread to submit draw commands.</param>
    /// <param name="onDeviceCreated">Optional callback invoked on the graphics context thread when a device/renderer becomes ready.</param>
    /// <param name="onDeviceLost">Optional callback invoked on the graphics context thread before a lost device is disposed.</param>
    /// <param name="onSurfaceResized">Optional callback invoked when surface pixel dimensions change.</param>
    public GameRenderHost3D(
        Func<IGameHost?> hostAccessor,
        GameSceneView3D sceneView,
        GpuResourceCache gpuResourceCache,
        Action<GameTime, IRenderDevice, IRenderer3D> onRenderFrame,
        Action<IRenderDevice, IRenderer3D>? onDeviceCreated = null,
        Action? onDeviceLost = null,
        Action<int, int>? onSurfaceResized = null)
    {
        ArgumentNullException.ThrowIfNull(hostAccessor);
        ArgumentNullException.ThrowIfNull(sceneView);
        ArgumentNullException.ThrowIfNull(gpuResourceCache);
        ArgumentNullException.ThrowIfNull(onRenderFrame);

        this.hostAccessor = hostAccessor;
        this.sceneView = sceneView;
        this.gpuResourceCache = gpuResourceCache;
        this.onRenderFrame = onRenderFrame;
        this.onDeviceCreated = onDeviceCreated;
        this.onDeviceLost = onDeviceLost;
        this.onSurfaceResized = onSurfaceResized;
    }

    /// <summary>
    /// Gets a value indicating whether an active, undisposed graphics device and renderer are currently available.
    /// </summary>
    public bool HasActiveDevice
    {
        get
        {
            lock (renderStateLock)
                return activeDevice is { IsDisposed: false } && activeRenderer is { IsDisposed: false };
        }
    }

    /// <summary>
    /// Gets the current surface width in pixels.
    /// </summary>
    public int SurfaceWidth
    {
        get
        {
            lock (renderStateLock)
                return surfaceWidth;
        }
    }

    /// <summary>
    /// Gets the current surface height in pixels.
    /// </summary>
    public int SurfaceHeight
    {
        get
        {
            lock (renderStateLock)
                return surfaceHeight;
        }
    }

    /// <summary>
    /// Gets the number of graphics context creation events observed.
    /// </summary>
    public int ContextCreationCount => Volatile.Read(ref contextCreationCount);

    /// <summary>
    /// Gets the number of graphics context loss events observed.
    /// </summary>
    public int ContextLossCount => Volatile.Read(ref contextLossCount);

    /// <summary>
    /// Gets the total number of 3D frames rendered.
    /// </summary>
    public long TotalRenderedFrames => Interlocked.Read(ref totalRenderedFrames);

    /// <summary>
    /// Attaches a backend-neutral <see cref="IGraphicsRenderSurface"/> to this render host.
    /// </summary>
    /// <param name="surface">The graphics render surface to attach.</param>
    public void AttachSurface(IGraphicsRenderSurface surface)
    {
        ArgumentNullException.ThrowIfNull(surface);
        lock (renderStateLock)
        {
            ObjectDisposedException.ThrowIf(disposed, this);
            if (ReferenceEquals(attachedSurface, surface))
                return;

            DetachSurfaceLocked(disposeActiveDevice: false);
            attachedSurface = surface;
            surface.DeviceCreated += OnSurfaceDeviceCreated;
            surface.DeviceLost += OnSurfaceDeviceLost;
            surface.SurfaceResized += OnSurfaceResized;
            surface.RenderFrame += OnSurfaceRenderFrame;
        }
    }

    /// <summary>
    /// Detaches the currently attached <see cref="IGraphicsRenderSurface"/> without disposing CPU game state.
    /// </summary>
    public void DetachSurface()
    {
        lock (renderStateLock)
        {
            DetachSurfaceLocked(disposeActiveDevice: false);
        }
        hostAccessor()?.NotifySurfaceAvailabilityChanged(false);
    }

    /// <inheritdoc />
    public void Dispose()
    {
        lock (renderStateLock)
        {
            if (disposed)
                return;

            disposed = true;
            DetachSurfaceLocked(disposeActiveDevice: true);
        }
    }

    private void DetachSurfaceLocked(bool disposeActiveDevice)
    {
        if (attachedSurface is not null)
        {
            attachedSurface.DeviceCreated -= OnSurfaceDeviceCreated;
            attachedSurface.DeviceLost -= OnSurfaceDeviceLost;
            attachedSurface.SurfaceResized -= OnSurfaceResized;
            attachedSurface.RenderFrame -= OnSurfaceRenderFrame;
            attachedSurface = null;
        }

        if (disposeActiveDevice)
        {
            gpuResourceCache.Invalidate();
            activeRenderer?.Dispose();
            activeDevice?.Dispose();
            activeRenderer = null;
            activeDevice = null;
        }
    }

    private void OnSurfaceDeviceCreated(object? sender, GraphicsDeviceCreatedEventArgs args)
    {
        lock (renderStateLock)
        {
            if (disposed)
                return;

            if (activeDevice is not null && !ReferenceEquals(activeDevice, args.Device))
            {
                gpuResourceCache.Invalidate();
                activeRenderer?.Dispose();
                activeDevice.Dispose();
            }

            Interlocked.Increment(ref contextCreationCount);
            activeDevice = args.Device;
            activeRenderer = args.Renderer;
            gpuResourceCache.SetDevice(args.Device);
            sceneView.Initialize(args.Device, args.Renderer);
            if (surfaceWidth > 0 && surfaceHeight > 0)
            {
                sceneView.Surface.Resize(surfaceWidth, surfaceHeight);
                args.Renderer.Resize(surfaceWidth, surfaceHeight);
            }

            onDeviceCreated?.Invoke(args.Device, args.Renderer);
        }

        hostAccessor()?.NotifySurfaceAvailabilityChanged(true);
    }

    private void OnSurfaceDeviceLost(object? sender, GraphicsDeviceLostEventArgs args)
    {
        lock (renderStateLock)
        {
            if (disposed && activeDevice is null)
                return;

            Interlocked.Increment(ref contextLossCount);
            if (args.IsContextCurrent)
                gpuResourceCache.Clear();
            else
                gpuResourceCache.Invalidate();

            try
            {
                onDeviceLost?.Invoke();
            }
            finally
            {
                activeRenderer?.Dispose();
                activeDevice?.Dispose();
                activeRenderer = null;
                activeDevice = null;
            }
        }

        hostAccessor()?.NotifySurfaceAvailabilityChanged(false);
    }

    private void OnSurfaceResized(object? sender, GraphicsSurfaceResizedEventArgs args)
    {
        int width;
        int height;
        lock (renderStateLock)
        {
            if (disposed)
                return;

            surfaceWidth = Math.Max(args.Width, 0);
            surfaceHeight = Math.Max(args.Height, 0);
            width = surfaceWidth;
            height = surfaceHeight;

            sceneView.Surface.Resize(width, height);
            if (activeRenderer is { IsDisposed: false })
            {
                activeRenderer.Resize(width, height);
            }

            onSurfaceResized?.Invoke(width, height);
        }
    }

    private void OnSurfaceRenderFrame(object? sender, EventArgs args)
    {
        var host = hostAccessor();
        if (host is null)
            return;

        host.Render(gameTime =>
        {
            lock (renderStateLock)
            {
                if (disposed ||
                    activeDevice is null || activeDevice.IsDisposed ||
                    activeRenderer is null || activeRenderer.IsDisposed ||
                    surfaceWidth <= 0 || surfaceHeight <= 0)
                {
                    return;
                }

                onRenderFrame(gameTime, activeDevice, activeRenderer);
                Interlocked.Increment(ref totalRenderedFrames);
            }
        });
    }
}

/// <summary>
/// Backend-neutral base class for 3D games coordinated by an <see cref="IGameHost"/>.
/// Separates CPU gameplay updates (<see cref="Game.FixedUpdate"/> / <see cref="Game.Update"/>) from context-bound GPU rendering (<see cref="OnRender3D"/>).
/// </summary>
public abstract class Game3D : Game
{
    private readonly GameRenderHost3D renderHost;

    /// <summary>
    /// Initializes a new instance of the <see cref="Game3D"/> class.
    /// </summary>
    /// <param name="serviceScopeFactory">Optional service scope factory for per-scene dependency scopes in <see cref="SceneManager"/>.</param>
    protected Game3D(IServiceScopeFactory? serviceScopeFactory = null)
    {
        SceneView = new GameSceneView3D();
        SceneManager = new SceneManager3D(serviceScopeFactory, SceneView);
        SceneManager.BindToGameHost(ShouldActivateIncomingScenes);
        GpuResources = new GpuResourceCache();
        renderHost = new GameRenderHost3D(
            () => Host,
            SceneView,
            GpuResources,
            OnRender3D,
            OnGraphicsDeviceCreated,
            OnGraphicsDeviceLost,
            OnSurfaceResized);
    }

    /// <summary>
    /// Gets the backend-neutral 3D scene view metadata and active scene binding.
    /// </summary>
    public GameSceneView3D SceneView { get; }

    /// <summary>
    /// Gets the 3D scene manager coordinating scene lifecycle, activation, and transitions for this game.
    /// </summary>
    public SceneManager3D SceneManager { get; }

    /// <summary>
    /// Gets the currently bound 3D scene from <see cref="SceneManager"/> or <see cref="SceneView"/>.
    /// </summary>
    public Scene3D? CurrentScene => SceneManager.CurrentScene ?? SceneView.Scene;

    /// <summary>
    /// Gets the GPU resource cache automatically aligned with the active <see cref="IRenderDevice"/>.
    /// </summary>
    public GpuResourceCache GpuResources { get; }

    /// <summary>
    /// Gets the 3D render host coordinating graphics surface callbacks.
    /// </summary>
    public GameRenderHost3D RenderHost => renderHost;

    /// <summary>
    /// Gets a value indicating whether an active graphics context and device are currently bound.
    /// </summary>
    public bool HasActiveGraphicsContext => renderHost.HasActiveDevice;

    /// <summary>
    /// Gets the current graphics surface width in pixels.
    /// </summary>
    public int SurfaceWidth => renderHost.SurfaceWidth;

    /// <summary>
    /// Gets the current graphics surface height in pixels.
    /// </summary>
    public int SurfaceHeight => renderHost.SurfaceHeight;

    /// <summary>
    /// Gets the number of graphics context creation events handled by this game.
    /// </summary>
    public int ContextCreationCount => renderHost.ContextCreationCount;

    /// <summary>
    /// Gets the number of graphics context loss events handled by this game.
    /// </summary>
    public int ContextLossCount => renderHost.ContextLossCount;

    /// <summary>
    /// Gets the total number of 3D frames rendered by this game.
    /// </summary>
    public long TotalRenderedFrames => renderHost.TotalRenderedFrames;

    /// <summary>
    /// Attaches a backend-neutral <see cref="IGraphicsRenderSurface"/> so native render and context callbacks drive <see cref="OnRender3D"/>.
    /// </summary>
    /// <param name="surface">The graphics render surface to attach.</param>
    public void AttachRenderSurface(IGraphicsRenderSurface surface) =>
        renderHost.AttachSurface(surface);

    /// <summary>
    /// Detaches any currently attached <see cref="IGraphicsRenderSurface"/> without destroying gameplay state.
    /// </summary>
    public void DetachRenderSurface() =>
        renderHost.DetachSurface();

    /// <summary>
    /// Invoked on the graphics context thread when a new <see cref="IRenderDevice"/> and <see cref="IRenderer3D"/> become ready.
    /// Override to create device-owned shaders and pipelines.
    /// </summary>
    /// <param name="device">The newly created render device.</param>
    /// <param name="renderer">The newly created 3D renderer.</param>
    protected virtual void OnGraphicsDeviceCreated(IRenderDevice device, IRenderer3D renderer)
    {
    }

    /// <summary>
    /// Invoked on the graphics context thread when the graphics context is lost, before the device and renderer are disposed.
    /// </summary>
    protected virtual void OnGraphicsDeviceLost()
    {
    }

    /// <summary>
    /// Invoked when the 3D surface pixel dimensions change.
    /// </summary>
    /// <param name="width">New surface width in pixels.</param>
    /// <param name="height">New surface height in pixels.</param>
    protected virtual void OnSurfaceResized(int width, int height)
    {
    }

    /// <summary>
    /// Invoked on the valid graphics context thread to submit 3D rendering commands for the current frame.
    /// Must not advance simulation or gameplay timers; consume gameplay state updated by <see cref="Game.FixedUpdate"/> and <see cref="Game.Update"/>.
    /// </summary>
    /// <param name="gameTime">Render timing snapshot.</param>
    /// <param name="device">Active render device.</param>
    /// <param name="renderer">Active 3D renderer.</param>
    protected abstract void OnRender3D(GameTime gameTime, IRenderDevice device, IRenderer3D renderer);

    /// <inheritdoc />
    protected internal override void OnStarted()
    {
        if (SceneManager.CurrentScene is { LifecycleState: SceneLifecycleState.Loaded })
        {
            SceneManager.ActivateCurrentScene();
        }
        else if (SceneView.Scene is { LifecycleState: SceneLifecycleState.Loaded } directScene)
        {
            directScene.Activate();
        }
    }

    /// <inheritdoc />
    protected internal override void FixedUpdate(GameTime gameTime)
    {
        if (SceneManager.CurrentScene is not null)
        {
            SceneManager.FixedUpdate(gameTime);
        }
        else
        {
            SceneView.Scene?.FixedUpdate(gameTime);
        }
    }

    /// <inheritdoc />
    protected internal override void Update(GameTime gameTime)
    {
        if (SceneManager.CurrentScene is not null || SceneManager.HasPendingTransition)
        {
            SceneManager.Update(gameTime);
        }
        else
        {
            SceneView.Scene?.Update(gameTime);
        }
    }

    /// <inheritdoc />
    protected internal override Task OnUnloadAsync(CancellationToken cancellationToken = default)
    {
        if (!SceneManager.IsDisposed && SceneManager.CurrentScene is not null)
        {
            SceneManager.UnloadCurrentScene();
        }
        else
        {
            SceneView.ClearScene();
        }

        return Task.CompletedTask;
    }

    /// <inheritdoc />
    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            renderHost.Dispose();
            SceneManager.Dispose();
        }

        base.Dispose(disposing);
    }

    private bool ShouldActivateIncomingScenes() =>
        State is GameLifecycleState.Running or GameLifecycleState.Paused;
}
