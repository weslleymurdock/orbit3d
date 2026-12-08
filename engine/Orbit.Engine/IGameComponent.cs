#nullable enable

namespace Orbit.Engine;

/// <summary>
/// Dimension-neutral contract implemented by runtime objects (such as 2D <see cref="GameObject"/> and 3D nodes)
/// that own composable <see cref="IGameComponent"/> instances without coupling 2D and 3D spatial hierarchies.
/// </summary>
public interface IComponentHost
{
    /// <summary>
    /// Gets a value indicating whether this owner has completed its one-time initialization.
    /// </summary>
    bool IsInitialized { get; }

    /// <summary>
    /// Gets or sets a value indicating whether this owner is locally active.
    /// </summary>
    bool IsActive { get; set; }

    /// <summary>
    /// Gets a value indicating whether this owner, its ancestor hierarchy, and its enclosing scene are all active,
    /// and the owner is neither pending destruction nor disposed.
    /// </summary>
    bool IsEffectivelyActive { get; }

    /// <summary>
    /// Gets a value indicating whether deferred destruction has been requested for this owner.
    /// </summary>
    bool IsPendingDestruction { get; }

    /// <summary>
    /// Gets a value indicating whether this owner has been destroyed.
    /// </summary>
    bool IsDestroyed { get; }

    /// <summary>
    /// Gets a value indicating whether this owner has been disposed.
    /// </summary>
    bool IsDisposed { get; }

    /// <summary>
    /// Gets a snapshot or read-only view of the components currently attached to this owner in deterministic execution order.
    /// </summary>
    IReadOnlyList<IGameComponent> Components { get; }

    /// <summary>
    /// Attaches <paramref name="component"/> to this owner in deterministic execution order.
    /// </summary>
    /// <typeparam name="TComponent">The component type.</typeparam>
    /// <param name="component">The component instance to attach. Must not be owned by another host or disposed.</param>
    /// <returns>The attached <paramref name="component"/>.</returns>
    TComponent AddComponent<TComponent>(TComponent component)
        where TComponent : class, IGameComponent;

    /// <summary>
    /// Creates and attaches a new component of type <typeparamref name="TComponent"/>.
    /// </summary>
    /// <typeparam name="TComponent">The component type to construct and attach.</typeparam>
    /// <returns>The newly created and attached component.</returns>
    TComponent AddComponent<TComponent>()
        where TComponent : class, IGameComponent, new();

    /// <summary>
    /// Detaches <paramref name="component"/> from this owner without disposing it.
    /// </summary>
    /// <param name="component">The component to remove.</param>
    /// <returns><see langword="true"/> if <paramref name="component"/> was attached to this owner and removed; otherwise <see langword="false"/>.</returns>
    bool RemoveComponent(IGameComponent component);

    /// <summary>
    /// Finds the first attached component assignable to <typeparamref name="TComponent"/> that is not pending destruction, or <see langword="null"/>.
    /// </summary>
    /// <typeparam name="TComponent">Component type to query.</typeparam>
    /// <returns>The first matching component, or <see langword="null"/>.</returns>
    TComponent? GetComponent<TComponent>()
        where TComponent : class, IGameComponent;

    /// <summary>
    /// Attempts to find the first attached component assignable to <typeparamref name="TComponent"/> that is not pending destruction.
    /// </summary>
    /// <typeparam name="TComponent">Component type to query.</typeparam>
    /// <param name="component">When this method returns, contains the matching component if found; otherwise <see langword="null"/>.</param>
    /// <returns><see langword="true"/> if a matching component was found; otherwise <see langword="false"/>.</returns>
    bool TryGetComponent<TComponent>(out TComponent? component)
        where TComponent : class, IGameComponent;

    /// <summary>
    /// Populates <paramref name="results"/> with all attached components assignable to <typeparamref name="TComponent"/>
    /// that are not pending destruction, without allocating a return list.
    /// </summary>
    /// <typeparam name="TComponent">Component type to query.</typeparam>
    /// <param name="results">Destination collection cleared or appended to by the caller.</param>
    void GetComponents<TComponent>(ICollection<TComponent> results)
        where TComponent : class, IGameComponent;
}

/// <summary>
/// Internal interface used by <see cref="GameComponent"/> to notify its owning <see cref="IComponentHost"/>
/// of enable-state transitions and deferred destruction requests without exposing internal mutation hooks publicly.
/// </summary>
internal interface IComponentLifecycleOwner : IComponentHost
{
    long CurrentUpdatePassToken { get; }
    void NotifyComponentEnabledChanged(IGameComponent component);
    void RequestComponentDestruction(IGameComponent component);
}

/// <summary>
/// Represents a reusable, composable gameplay behavior attached to a single <see cref="IComponentHost"/> (such as a 2D <see cref="GameObject"/> or 3D node).
/// </summary>
public interface IGameComponent : IDisposable
{
    /// <summary>
    /// Gets the host that currently owns this component, or <see langword="null"/> when unattached.
    /// </summary>
    IComponentHost? Owner { get; }

    /// <summary>
    /// Gets or sets a value indicating whether this component participates in activation, fixed updates, and variable updates.
    /// Disabled components remain attached to their <see cref="Owner"/> without receiving update callbacks.
    /// </summary>
    bool IsEnabled { get; set; }

    /// <summary>
    /// Gets a value indicating whether one-time initialization has completed for this component.
    /// </summary>
    bool IsInitialized { get; }

    /// <summary>
    /// Gets a value indicating whether this component is currently active (attached to an effectively active owner, initialized, enabled, and not pending destruction).
    /// </summary>
    bool IsActive { get; }

    /// <summary>
    /// Gets a value indicating whether deferred destruction has been requested for this component.
    /// </summary>
    bool IsPendingDestruction { get; }

    /// <summary>
    /// Gets a value indicating whether this component has completed destruction.
    /// </summary>
    bool IsDestroyed { get; }

    /// <summary>
    /// Gets a value indicating whether this component has been disposed.
    /// </summary>
    bool IsDisposed { get; }

    /// <summary>
    /// Requests safe deferred destruction of this component. Immediately suppresses all subsequent callbacks,
    /// detaches from <see cref="Owner"/> at the next safe execution boundary (or immediately if unattached), and disposes owned resources.
    /// </summary>
    void Destroy();
}
