#nullable enable

namespace Orbit.Engine;

/// <summary>
/// Shared, allocation-minimal component storage and lifecycle dispatcher used by both 2D <see cref="GameObject"/>
/// and 3D <c>Node3D</c> without coupling their spatial hierarchies.
/// </summary>
internal struct ComponentHostCore
{
    private List<IGameComponent>? components;
    private IGameComponent[]? cachedSnapshot;

    public IReadOnlyList<IGameComponent> Components => GetSnapshot();

    public int Count => components?.Count ?? 0;

    public IGameComponent[] GetSnapshot()
    {
        if (components is null || components.Count == 0)
            return [];

        return cachedSnapshot ??= components.ToArray();
    }

    public TComponent Add<TComponent>(
        IComponentHost owner,
        TComponent component,
        bool ownerInitialized,
        bool ownerEffectivelyActive,
        long currentPassToken)
        where TComponent : class, IGameComponent
    {
        ArgumentNullException.ThrowIfNull(owner);
        ArgumentNullException.ThrowIfNull(component);
        ObjectDisposedException.ThrowIf(owner.IsDisposed, owner);

        if (owner.IsDestroyed || owner.IsPendingDestruction)
            throw new InvalidOperationException($"Cannot attach a component to '{owner.GetType().Name}' while it is destroyed or pending destruction.");
        ObjectDisposedException.ThrowIf(component.IsDisposed, component);
        if (component.IsDestroyed || component.IsPendingDestruction)
            throw new InvalidOperationException($"Component '{component.GetType().Name}' has been destroyed and cannot be attached.");
        if (component.Owner is not null)
            throw new InvalidOperationException($"Component '{component.GetType().Name}' is already attached to an owner.");

        components ??= [];
        if (components.Contains(component))
            throw new InvalidOperationException($"Component '{component.GetType().Name}' is already attached to this owner.");

        if (component is GameComponent gameComponent)
        {
            gameComponent.AttachToOwnerInternal(owner, currentPassToken);
        }

        components.Add(component);
        cachedSnapshot = null;

        if (component is GameComponent managedComponent)
        {
            if (ownerInitialized)
            {
                managedComponent.EnsureInitializedInternal();
            }

            if (ownerEffectivelyActive)
            {
                managedComponent.RefreshActivationState(ownerEffectivelyActive: true);
            }
        }

        return component;
    }

    public bool Remove(IComponentHost owner, IGameComponent component)
    {
        ArgumentNullException.ThrowIfNull(component);
        if (components is null || components.Count == 0)
            return false;

        var index = components.IndexOf(component);
        if (index < 0)
            return false;

        components.RemoveAt(index);
        cachedSnapshot = null;

        if (component is GameComponent gameComponent && ReferenceEquals(gameComponent.Owner, owner))
        {
            gameComponent.DetachFromOwnerInternal();
        }

        return true;
    }

    public TComponent? Get<TComponent>()
        where TComponent : class, IGameComponent
    {
        if (components is null)
            return null;

        for (var i = 0; i < components.Count; i++)
        {
            var candidate = components[i];
            if (!candidate.IsPendingDestruction && !candidate.IsDestroyed && !candidate.IsDisposed && candidate is TComponent typed)
                return typed;
        }

        return null;
    }

    public void GetAll<TComponent>(ICollection<TComponent> results)
        where TComponent : class, IGameComponent
    {
        ArgumentNullException.ThrowIfNull(results);
        if (components is null)
            return;

        for (var i = 0; i < components.Count; i++)
        {
            var candidate = components[i];
            if (!candidate.IsPendingDestruction && !candidate.IsDestroyed && !candidate.IsDisposed && candidate is TComponent typed)
                results.Add(typed);
        }
    }

    public void InitializeAll(IComponentHost owner)
    {
        var snapshot = GetSnapshot();
        for (var i = 0; i < snapshot.Length; i++)
        {
            var component = snapshot[i];
            if (component.IsPendingDestruction || component.IsDestroyed || component.IsDisposed)
                continue;
            if (component is GameComponent gameComponent && ReferenceEquals(gameComponent.Owner, owner))
            {
                gameComponent.EnsureInitializedInternal();
            }
        }
    }

    public void RefreshActivationAll(IComponentHost owner, bool ownerEffectivelyActive)
    {
        var snapshot = GetSnapshot();
        if (ownerEffectivelyActive)
        {
            for (var i = 0; i < snapshot.Length; i++)
            {
                var component = snapshot[i];
                if (component.IsPendingDestruction || component.IsDestroyed || component.IsDisposed)
                    continue;
                if (component is GameComponent gameComponent && ReferenceEquals(gameComponent.Owner, owner))
                {
                    gameComponent.RefreshActivationState(ownerEffectivelyActive: true);
                }
            }
        }
        else
        {
            for (var i = snapshot.Length - 1; i >= 0; i--)
            {
                var component = snapshot[i];
                if (component is GameComponent gameComponent && ReferenceEquals(gameComponent.Owner, owner))
                {
                    gameComponent.RefreshActivationState(ownerEffectivelyActive: false);
                }
            }
        }
    }

    public void FixedUpdateAll(IComponentHost owner, GameTime gameTime, long passToken)
    {
        var snapshot = GetSnapshot();
        for (var i = 0; i < snapshot.Length; i++)
        {
            if (owner.IsPendingDestruction || owner.IsDestroyed || owner.IsDisposed || !owner.IsEffectivelyActive)
                return;

            var component = snapshot[i];
            if (component.IsPendingDestruction || component.IsDestroyed || component.IsDisposed || !component.IsEnabled)
                continue;

            if (component is GameComponent gameComponent)
            {
                if (ReferenceEquals(gameComponent.Owner, owner))
                {
                    gameComponent.ExecuteFixedUpdateInternal(gameTime, passToken);
                }
            }
            else if (component is IFixedUpdate fixedComponent)
            {
                fixedComponent.FixedUpdate(gameTime);
            }
        }
    }

    public void VariableUpdateAll(IComponentHost owner, GameTime gameTime, long passToken)
    {
        var snapshot = GetSnapshot();
        for (var i = 0; i < snapshot.Length; i++)
        {
            if (owner.IsPendingDestruction || owner.IsDestroyed || owner.IsDisposed || !owner.IsEffectivelyActive)
                return;

            var component = snapshot[i];
            if (component.IsPendingDestruction || component.IsDestroyed || component.IsDisposed || !component.IsEnabled)
                continue;

            if (component is GameComponent gameComponent)
            {
                if (ReferenceEquals(gameComponent.Owner, owner))
                {
                    gameComponent.ExecuteVariableUpdateInternal(gameTime, passToken);
                }
            }
            else if (component is IGameTimeUpdate timeAwareComponent)
            {
                timeAwareComponent.Update(gameTime);
            }
            else if (component is IUpdate legacyUpdate)
            {
                legacyUpdate.Update(gameTime.ElapsedMilliseconds);
            }
        }
    }

    public void MarkAllPendingDestruction()
    {
        if (components is null)
            return;

        for (var i = 0; i < components.Count; i++)
        {
            if (components[i] is GameComponent gameComponent)
            {
                gameComponent.MarkPendingDestructionInternal();
            }
        }
    }

    public void CompleteComponentDestruction(IComponentHost owner, IGameComponent component)
    {
        if (components is not null)
        {
            var index = components.IndexOf(component);
            if (index >= 0)
            {
                components.RemoveAt(index);
                cachedSnapshot = null;
            }
        }

        if (component is GameComponent gameComponent)
        {
            if (ReferenceEquals(gameComponent.Owner, owner) || gameComponent.Owner is null)
            {
                gameComponent.CompleteDestructionInternal();
            }
        }
        else if (!component.IsDisposed)
        {
            component.Dispose();
        }
    }

    public void DestroyAndDisposeAll(IComponentHost owner)
    {
        if (components is null || components.Count == 0)
            return;

        var snapshot = GetSnapshot();
        components.Clear();
        cachedSnapshot = null;

        for (var i = snapshot.Length - 1; i >= 0; i--)
        {
            var component = snapshot[i];
            if (component is GameComponent gameComponent)
            {
                if (ReferenceEquals(gameComponent.Owner, owner) || gameComponent.Owner is null)
                {
                    gameComponent.CompleteDestructionInternal();
                }
            }
            else if (!component.IsDisposed)
            {
                component.Dispose();
            }
        }
    }
}
