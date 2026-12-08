namespace Orbit3D.Engine.Graphics;

/// <summary>
/// Backend-neutral contract representing an accelerated 3D graphics surface that owns a native graphics context and presentation timing.
/// All events are raised on the backend's valid graphics context thread.
/// </summary>
public interface IGraphicsRenderSurface
{
    /// <summary>
    /// Raised on the graphics thread when a graphics context becomes current and a new <see cref="IRenderDevice"/> and <see cref="IRenderer3D"/> are ready.
    /// </summary>
    event EventHandler<GraphicsDeviceCreatedEventArgs>? DeviceCreated;

    /// <summary>
    /// Raised on the graphics thread when the graphics context is lost, suspended, or replaced.
    /// </summary>
    event EventHandler<GraphicsDeviceLostEventArgs>? DeviceLost;

    /// <summary>
    /// Raised on the graphics thread when the drawable surface dimensions change.
    /// </summary>
    event EventHandler<GraphicsSurfaceResizedEventArgs>? SurfaceResized;

    /// <summary>
    /// Raised on the graphics thread when the native surface is ready to render a frame.
    /// </summary>
    event EventHandler? RenderFrame;
}

/// <summary>
/// Provides the newly created backend-neutral <see cref="IRenderDevice"/> and <see cref="IRenderer3D"/> for a surface context creation event.
/// </summary>
public sealed class GraphicsDeviceCreatedEventArgs : EventArgs
{
    /// <summary>
    /// Initializes a new instance of the <see cref="GraphicsDeviceCreatedEventArgs"/> class.
    /// </summary>
    /// <param name="device">The device bound to the current native graphics context.</param>
    /// <param name="renderer">The 3D renderer created for <paramref name="device"/>.</param>
    public GraphicsDeviceCreatedEventArgs(IRenderDevice device, IRenderer3D renderer)
    {
        ArgumentNullException.ThrowIfNull(device);
        ArgumentNullException.ThrowIfNull(renderer);
        Device = device;
        Renderer = renderer;
    }

    /// <summary>
    /// Gets the active render device.
    /// </summary>
    public IRenderDevice Device { get; }

    /// <summary>
    /// Gets the active 3D renderer.
    /// </summary>
    public IRenderer3D Renderer { get; }
}

/// <summary>
/// Provides context-affinity metadata when a native graphics context is lost or released.
/// </summary>
public sealed class GraphicsDeviceLostEventArgs : EventArgs
{
    /// <summary>
    /// Initializes a new instance of the <see cref="GraphicsDeviceLostEventArgs"/> class.
    /// </summary>
    /// <param name="isContextCurrent">Whether the native context is still current on the calling thread so GPU resources can be deleted deterministically.</param>
    public GraphicsDeviceLostEventArgs(bool isContextCurrent)
    {
        IsContextCurrent = isContextCurrent;
    }

    /// <summary>
    /// Gets a value indicating whether the native graphics context is current during this callback.
    /// </summary>
    public bool IsContextCurrent { get; }
}

/// <summary>
/// Provides pixel dimensions when a 3D graphics surface changes size.
/// </summary>
public sealed class GraphicsSurfaceResizedEventArgs : EventArgs
{
    /// <summary>
    /// Initializes a new instance of the <see cref="GraphicsSurfaceResizedEventArgs"/> class.
    /// </summary>
    /// <param name="width">Surface width in pixels.</param>
    /// <param name="height">Surface height in pixels.</param>
    public GraphicsSurfaceResizedEventArgs(int width, int height)
    {
        Width = width;
        Height = height;
    }

    /// <summary>
    /// Gets the surface width in pixels.
    /// </summary>
    public int Width { get; }

    /// <summary>
    /// Gets the surface height in pixels.
    /// </summary>
    public int Height { get; }
}
