#nullable enable

namespace Orbit.Engine;

/// <summary>
/// Interface definition representing an object in a 2D game scene.
/// </summary>
public interface IGameObject : IRender, IUpdate, IComponentHost, IDisposable
{
    /// <summary>
    /// Gets or sets an optional logical name for this game object.
    /// </summary>
    string Name { get; set; }

    /// <summary>
    /// Gets the bounds of the <see cref="IGameObject"/>.
    /// </summary>
    RectF Bounds { get; }

    /// <summary>
    /// Gets or sets a value indicating whether this object renders visually while active.
    /// Invisible objects still execute gameplay updates and fixed updates when active.
    /// </summary>
    bool IsVisible { get; set; }

    /// <summary>
    /// Gets a value indicating whether this object and all ancestor objects in its container chain are active.
    /// </summary>
    bool IsActiveInHierarchy { get; }

    /// <summary>
    /// Gets the parent container currently owning this object, or <see langword="null"/> when detached.
    /// </summary>
    IGameObjectContainer? Parent { get; }

    /// <summary>
    /// Gets or sets the current <see cref="GameScene"/> that the <see cref="IGameObject"/> is a part of.
    /// </summary>
    GameScene? CurrentScene { get; set; }

    /// <summary>
    /// Requests safe deferred destruction of this object, its child objects, and its attached components.
    /// </summary>
    void Destroy();
}
