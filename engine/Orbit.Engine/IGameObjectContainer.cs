#nullable enable

namespace Orbit.Engine;

/// <summary>
/// Interface definition for anything that can contain multiple <see cref="GameObject"/> instances,
/// such as <see cref="GameScene"/> and <see cref="GameObject"/>.
/// </summary>
public interface IGameObjectContainer : IRender, IUpdate
{
    /// <summary>
    /// Gets a stable, allocation-minimal read-only snapshot of the game objects currently attached to this container.
    /// </summary>
    IReadOnlyList<IGameObject> GameObjectsSnapshot { get; }

    /// <summary>
    /// Adds the supplied <paramref name="gameObject"/> to this <see cref="IGameObjectContainer"/>.
    /// Rejects duplicate attachments and objects already owned by another container.
    /// </summary>
    /// <param name="gameObject">The new <see cref="GameObject"/> to attach.</param>
    void Add(GameObject gameObject);

    /// <summary>
    /// Removes the supplied <paramref name="gameObject"/> from this <see cref="IGameObjectContainer"/> without destroying or disposing it.
    /// </summary>
    /// <param name="gameObject">The existing <see cref="GameObject"/> to detach.</param>
    void Remove(GameObject gameObject);
}
