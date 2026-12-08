using Orbit3D.Engine.Graphics;

namespace Orbit3D.Graphics.Silk;

/// <summary>
/// Adapts a <see cref="SilkGraphicsSurface"/> to the backend-neutral <see cref="IGraphicsRenderSurface"/> runtime contract.
/// </summary>
public sealed class SilkGraphicsRenderSurface : IGraphicsRenderSurface, IDisposable
{
    private readonly SilkGraphicsSurface surface;
    private SilkGraphicsContext? currentContext;
    private bool disposed;

    /// <summary>
    /// Initializes a new instance of the <see cref="SilkGraphicsRenderSurface"/> class wrapping <paramref name="surface"/>.
    /// </summary>
    /// <param name="surface">The native MAUI Silk graphics surface.</param>
    public SilkGraphicsRenderSurface(SilkGraphicsSurface surface)
    {
        ArgumentNullException.ThrowIfNull(surface);
        this.surface = surface;
        surface.ContextCreated += OnContextCreated;
        surface.ContextLost += OnContextLost;
        surface.SurfaceResized += OnSurfaceResized;
        surface.RenderFrame += OnRenderFrame;
    }

    /// <inheritdoc />
    public event EventHandler<GraphicsDeviceCreatedEventArgs>? DeviceCreated;

    /// <inheritdoc />
    public event EventHandler<GraphicsDeviceLostEventArgs>? DeviceLost;

    /// <inheritdoc />
    public event EventHandler<GraphicsSurfaceResizedEventArgs>? SurfaceResized;

    /// <inheritdoc />
    public event EventHandler? RenderFrame;

    /// <inheritdoc />
    public void Dispose()
    {
        if (disposed)
            return;

        disposed = true;
        surface.ContextCreated -= OnContextCreated;
        surface.ContextLost -= OnContextLost;
        surface.SurfaceResized -= OnSurfaceResized;
        surface.RenderFrame -= OnRenderFrame;
        currentContext = null;
    }

    private void OnContextCreated(object? sender, SilkGraphicsContextEventArgs args)
    {
        if (disposed)
            return;

        currentContext = args.Context;
        var device = SilkGraphicsFactory.CreateDevice(args.Context);
        var renderer = SilkGraphicsFactory.CreateRenderer(device);
        DeviceCreated?.Invoke(this, new GraphicsDeviceCreatedEventArgs(device, renderer));
    }

    private void OnContextLost(object? sender, SilkGraphicsContextEventArgs args)
    {
        if (disposed)
            return;

        var isCurrent = ReferenceEquals(currentContext, args.Context) && args.Context.IsCurrent;
        currentContext = null;
        DeviceLost?.Invoke(this, new GraphicsDeviceLostEventArgs(isCurrent));
    }

    private void OnSurfaceResized(object? sender, SilkGraphicsSurfaceResizedEventArgs args)
    {
        if (disposed)
            return;

        SurfaceResized?.Invoke(this, new GraphicsSurfaceResizedEventArgs(args.Width, args.Height));
    }

    private void OnRenderFrame(object? sender, EventArgs args)
    {
        if (disposed)
            return;

        RenderFrame?.Invoke(this, EventArgs.Empty);
    }
}

/// <summary>
/// Composition helpers connecting <see cref="SilkGraphicsSurface"/> to backend-neutral <see cref="Orbit3D.Engine"/> host contracts.
/// </summary>
public static class SilkGraphicsSurfaceExtensions
{
    /// <summary>
    /// Creates a backend-neutral <see cref="SilkGraphicsRenderSurface"/> adapter for this <see cref="SilkGraphicsSurface"/>.
    /// </summary>
    /// <param name="surface">The Silk graphics surface view.</param>
    /// <returns>An adapter implementing <see cref="IGraphicsRenderSurface"/>.</returns>
    public static SilkGraphicsRenderSurface CreateRenderSurface(this SilkGraphicsSurface surface) =>
        new(surface);
}
