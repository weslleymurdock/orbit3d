#nullable enable

using Microsoft.Maui.Graphics;

namespace Orbit.Engine;

/// <summary>
/// Base class definition representing a 2D game object with hierarchical child containment,
/// composable <see cref="IGameComponent"/> behaviors, deterministic lifecycle hooks, active/visible controls,
/// and safe deferred destruction.
/// </summary>
public abstract class GameObject : GameObjectContainer, IGameObject, IDrawable, IComponentLifecycleOwner
{
    private ComponentHostCore componentHost;
    private GameScene? currentScene;
    private bool isActive = true;
    private bool isVisible = true;
    private bool isInitialized;
    private bool isActivatedInRuntime;
    private bool isPendingDestruction;
    private bool isDestroyed;
    private bool isDisposed;
    private bool isDispatchedByParentUpdate;
    private int localTraversalDepth;

    internal GameObjectContainer? ParentContainer { get; set; }
    internal long AttachedPassToken { get; set; }
    internal long LastFixedUpdatePassToken { get; set; }
    internal long LastVariableUpdatePassToken { get; set; }

    /// <inheritdoc />
    public string Name { get; set; } = string.Empty;

    /// <inheritdoc />
    public RectF Bounds { get; set; }

    /// <inheritdoc />
    public IGameObjectContainer? Parent => ParentContainer;

    /// <inheritdoc />
    public GameScene? CurrentScene
    {
        get => currentScene;
        set => AssignSceneInternal(value);
    }

    /// <inheritdoc />
    public bool IsActive
    {
        get => isActive;
        set
        {
            if (isActive == value)
                return;

            isActive = value;
            if (!isPendingDestruction && !isDestroyed && !isDisposed)
            {
                RefreshSubtreeActivationInternal();
            }
        }
    }

    /// <inheritdoc />
    public bool IsVisible
    {
        get => isVisible;
        set => isVisible = value;
    }

    /// <inheritdoc />
    public bool IsInitialized => isInitialized;

    /// <inheritdoc />
    public bool IsActiveInHierarchy
    {
        get
        {
            if (!isActive || isPendingDestruction || isDestroyed || isDisposed)
                return false;

            var ancestor = ParentContainer as GameObject;
            while (ancestor is not null)
            {
                if (!ancestor.isActive || ancestor.isPendingDestruction || ancestor.isDestroyed || ancestor.isDisposed)
                    return false;

                ancestor = ancestor.ParentContainer as GameObject;
            }

            return true;
        }
    }

    /// <inheritdoc />
    public bool IsEffectivelyActive =>
        IsActiveInHierarchy &&
        currentScene is { IsParticipatingAsActive: true };

    /// <inheritdoc />
    public bool IsPendingDestruction => isPendingDestruction;

    /// <inheritdoc />
    public bool IsDestroyed => isDestroyed;

    /// <inheritdoc />
    public bool IsDisposed => isDisposed;

    /// <inheritdoc />
    public IReadOnlyList<IGameComponent> Components => componentHost.Components;

    long IComponentLifecycleOwner.CurrentUpdatePassToken => currentScene?.CurrentUpdatePassToken ?? 0;

    internal override bool ShouldInitializeAttachedChildren =>
        isInitialized || (currentScene?.ShouldInitializeAttachedChildren ?? false);

    internal override bool IsContainerEffectivelyActiveForChildren => IsEffectivelyActive;

    internal override GameScene? ResolveOwningScene() => currentScene;

    /// <inheritdoc />
    void IDrawable.Draw(ICanvas canvas, RectF dirtyRect)
    {
        if (!isActive || !isVisible || isPendingDestruction || isDestroyed || isDisposed)
            return;

        canvas.SaveState();
        try
        {
            Render(canvas, dirtyRect);
        }
        finally
        {
            canvas.RestoreState();
        }
    }

    /// <summary>
    /// Reparents this object to <paramref name="newParent"/> (or detaches it when <paramref name="newParent"/> is <see langword="null"/>),
    /// preserving initialization state and preventing duplicate updates within the current update pass.
    /// </summary>
    /// <param name="newParent">The target parent container, or <see langword="null"/> to detach.</param>
    public void SetParent(IGameObjectContainer? newParent)
    {
        ObjectDisposedException.ThrowIf(isDisposed, this);
        if (isDestroyed || isPendingDestruction)
            throw new InvalidOperationException("Cannot reparent a GameObject that is destroyed or pending destruction.");
        if (ReferenceEquals(newParent, this))
            throw new ArgumentException("A GameObject cannot be its own parent.", nameof(newParent));

        if (ReferenceEquals(ParentContainer, newParent))
            return;

        if (newParent is null)
        {
            ParentContainer?.Remove(this);
            return;
        }

        if (newParent is not GameObjectContainer targetContainer)
            throw new ArgumentException("Unsupported IGameObjectContainer implementation.", nameof(newParent));

        targetContainer.ValidateContainerCanAcceptChild(this);

        if (ParentContainer is null)
        {
            targetContainer.Add(this);
            return;
        }

        var oldParent = ParentContainer;
        var oldScene = currentScene;
        var newScene = targetContainer.ResolveOwningScene();
        var willRemainActiveInSameScene =
            ReferenceEquals(oldScene, newScene) &&
            isActive &&
            targetContainer.IsContainerEffectivelyActiveForChildren;

        if (!willRemainActiveInSameScene)
        {
            DeactivateSubtreeForDetachInternal();
        }

        oldParent.DetachChildForReparentInternal(this);
        if (!ReferenceEquals(oldScene, newScene))
        {
            AttachedPassToken = newScene?.CurrentUpdatePassToken ?? 0;
        }

        targetContainer.AttachChildForReparentInternal(this, newScene);

        if (targetContainer.ShouldInitializeAttachedChildren)
        {
            EnsureSubtreeInitializedInternal();
        }

        RefreshSubtreeActivationInternal();
    }

    /// <inheritdoc />
    public TComponent AddComponent<TComponent>(TComponent component)
        where TComponent : class, IGameComponent
    {
        return componentHost.Add(
            this,
            component,
            ownerInitialized: isInitialized,
            ownerEffectivelyActive: IsEffectivelyActive,
            currentPassToken: currentScene?.CurrentUpdatePassToken ?? 0);
    }

    /// <inheritdoc />
    public TComponent AddComponent<TComponent>()
        where TComponent : class, IGameComponent, new() =>
        AddComponent(new TComponent());

    /// <inheritdoc />
    public bool RemoveComponent(IGameComponent component) =>
        componentHost.Remove(this, component);

    /// <inheritdoc />
    public TComponent? GetComponent<TComponent>()
        where TComponent : class, IGameComponent =>
        componentHost.Get<TComponent>();

    /// <inheritdoc />
    public bool TryGetComponent<TComponent>(out TComponent? component)
        where TComponent : class, IGameComponent
    {
        component = componentHost.Get<TComponent>();
        return component is not null;
    }

    /// <inheritdoc />
    public void GetComponents<TComponent>(ICollection<TComponent> results)
        where TComponent : class, IGameComponent =>
        componentHost.GetAll(results);

    /// <inheritdoc />
    public void Destroy()
    {
        if (isDestroyed || isDisposed || isPendingDestruction)
            return;

        MarkSubtreePendingDestructionInternal();

        if (currentScene is not null)
        {
            currentScene.EnqueueObjectDestructionInternal(this);
            return;
        }

        if (localTraversalDepth > 0)
            return;

        CompleteDestructionInternal();
    }

    /// <inheritdoc />
    public void Dispose()
    {
        if (isDisposed)
            return;

        MarkSubtreePendingDestructionInternal();
        CompleteDestructionInternal();
        GC.SuppressFinalize(this);
    }

    /// <inheritdoc />
    public override void Update(double millisecondsSinceLastUpdate)
    {
        if (isDispatchedByParentUpdate)
        {
            base.Update(millisecondsSinceLastUpdate);
            return;
        }

        // Direct Update(double) invocation outside a parent container dispatch.
        if (!IsActiveInHierarchy || isPendingDestruction || isDestroyed || isDisposed)
            return;
        if (currentScene is not null && !currentScene.IsActive)
            return;

        var gameTime = new GameTime(
            TimeSpan.FromMilliseconds(Math.Max(0d, millisecondsSinceLastUpdate)),
            TimeSpan.FromMilliseconds(Math.Max(0d, millisecondsSinceLastUpdate)));

        localTraversalDepth++;
        try
        {
            EnsureSubtreeInitializedInternal();
            componentHost.VariableUpdateAll(this, gameTime, passToken: 0);
            if (!isPendingDestruction && !isDestroyed && !isDisposed && IsActiveInHierarchy)
            {
                OnUpdate(gameTime);
            }

            if (!isPendingDestruction && !isDestroyed && !isDisposed && IsActiveInHierarchy)
            {
                base.Update(millisecondsSinceLastUpdate);
            }
        }
        finally
        {
            localTraversalDepth--;
            if (localTraversalDepth == 0 && isPendingDestruction && currentScene is null && !isDisposed)
            {
                CompleteDestructionInternal();
            }
        }
    }

    /// <summary>
    /// Lifecycle method called to inform this <see cref="GameObject"/> that it has been added to a container.
    /// </summary>
    public virtual void OnAdded()
    {
    }

    /// <summary>
    /// Lifecycle method called to inform this <see cref="GameObject"/> that it has been removed from a container.
    /// </summary>
    public virtual void OnRemoved()
    {
    }

    /// <summary>
    /// Invoked at most once when this <see cref="GameObject"/> initializes within a scene or runtime pass.
    /// </summary>
    protected virtual void OnInitialize()
    {
    }

    /// <summary>
    /// Invoked when this <see cref="GameObject"/> transitions into active participation within an active scene.
    /// </summary>
    protected virtual void OnActivated()
    {
    }

    /// <summary>
    /// Invoked when this <see cref="GameObject"/> transitions out of active participation due to deactivation, removal, or destruction.
    /// </summary>
    protected virtual void OnDeactivated()
    {
    }

    /// <summary>
    /// Advances deterministic fixed-timestep gameplay logic for this object while active.
    /// </summary>
    /// <param name="gameTime">Fixed-step timing snapshot.</param>
    protected virtual void OnFixedUpdate(GameTime gameTime)
    {
    }

    /// <summary>
    /// Advances variable-timestep gameplay logic for this object while active.
    /// </summary>
    /// <param name="gameTime">Variable-step timing snapshot.</param>
    protected virtual void OnUpdate(GameTime gameTime)
    {
    }

    /// <summary>
    /// Invoked once when this <see cref="GameObject"/> is destroyed prior to <see cref="Dispose(bool)"/>.
    /// </summary>
    protected virtual void OnDestroyed()
    {
    }

    /// <summary>
    /// Releases managed and unmanaged resources owned exclusively by this <see cref="GameObject"/>.
    /// </summary>
    /// <param name="disposing"><see langword="true"/> when called deterministically from <see cref="Dispose()"/> or <see cref="Destroy()"/>.</param>
    protected virtual void Dispose(bool disposing)
    {
    }

    /// <inheritdoc />
    protected override void OnGameObjectAdded(GameObject gameObject)
    {
        gameObject.AssignSceneInternal(currentScene);
        base.OnGameObjectAdded(gameObject);
    }

    /// <inheritdoc />
    protected override void OnGameObjectRemoved(GameObject gameObject)
    {
        base.OnGameObjectRemoved(gameObject);
        gameObject.AssignSceneInternal(null);
    }

    internal override void ValidateContainerIsAlive()
    {
        ObjectDisposedException.ThrowIf(isDisposed, this);
        if (isDestroyed || isPendingDestruction)
            throw new InvalidOperationException("Cannot modify children of a GameObject that is destroyed or pending destruction.");
    }

    void IComponentLifecycleOwner.NotifyComponentEnabledChanged(IGameComponent component)
    {
        if (component is GameComponent gameComponent && ReferenceEquals(gameComponent.Owner, this))
        {
            gameComponent.RefreshActivationState(IsEffectivelyActive);
        }
    }

    void IComponentLifecycleOwner.RequestComponentDestruction(IGameComponent component)
    {
        if (currentScene is not null)
        {
            currentScene.EnqueueComponentDestructionInternal(this, component);
            return;
        }

        if (localTraversalDepth > 0)
            return;

        componentHost.CompleteComponentDestruction(this, component);
    }

    internal void AssignSceneInternal(GameScene? scene)
    {
        if (ReferenceEquals(currentScene, scene))
            return;

        currentScene = scene;
        var childrenSnapshot = GetChildrenSnapshot();
        for (var i = 0; i < childrenSnapshot.Length; i++)
        {
            childrenSnapshot[i].AssignSceneInternal(scene);
        }
    }

    internal void EnsureSubtreeInitializedInternal()
    {
        if (isPendingDestruction || isDestroyed || isDisposed)
            return;

        if (!isInitialized)
        {
            isInitialized = true;
            OnInitialize();
        }

        componentHost.InitializeAll(this);

        var childrenSnapshot = GetChildrenSnapshot();
        for (var i = 0; i < childrenSnapshot.Length; i++)
        {
            var child = childrenSnapshot[i];
            if (ReferenceEquals(child.ParentContainer, this))
            {
                child.EnsureSubtreeInitializedInternal();
            }
        }
    }

    internal void RefreshSubtreeActivationInternal()
    {
        var shouldBeActive = IsEffectivelyActive;
        if (shouldBeActive)
        {
            EnsureSubtreeInitializedInternal();
            if (!isActivatedInRuntime && !isPendingDestruction && !isDestroyed && !isDisposed && IsEffectivelyActive)
            {
                isActivatedInRuntime = true;
                OnActivated();
            }

            componentHost.RefreshActivationAll(this, ownerEffectivelyActive: IsEffectivelyActive);

            var childrenSnapshot = GetChildrenSnapshot();
            for (var i = 0; i < childrenSnapshot.Length; i++)
            {
                var child = childrenSnapshot[i];
                if (ReferenceEquals(child.ParentContainer, this))
                {
                    child.RefreshSubtreeActivationInternal();
                }
            }
        }
        else
        {
            DeactivateSubtreeForDetachInternal();
        }
    }

    internal void DeactivateSubtreeForDetachInternal()
    {
        var childrenSnapshot = GetChildrenSnapshot();
        for (var i = childrenSnapshot.Length - 1; i >= 0; i--)
        {
            var child = childrenSnapshot[i];
            if (ReferenceEquals(child.ParentContainer, this))
            {
                child.DeactivateSubtreeForDetachInternal();
            }
        }

        componentHost.RefreshActivationAll(this, ownerEffectivelyActive: false);

        if (isActivatedInRuntime)
        {
            isActivatedInRuntime = false;
            OnDeactivated();
        }
    }

    internal void ExecuteFixedUpdateInternal(GameTime gameTime, long passToken)
    {
        if (!CanExecutePass(passToken, isFixedStep: true))
            return;

        LastFixedUpdatePassToken = passToken;
        componentHost.FixedUpdateAll(this, gameTime, passToken);

        if (isPendingDestruction || isDestroyed || isDisposed || !IsEffectivelyActive)
            return;

        OnFixedUpdate(gameTime);
        if (this is IFixedUpdate fixedUpdateTarget && !isPendingDestruction && !isDestroyed && !isDisposed && IsEffectivelyActive)
        {
            fixedUpdateTarget.FixedUpdate(gameTime);
        }

        if (!isPendingDestruction && !isDestroyed && !isDisposed && IsEffectivelyActive)
        {
            DispatchFixedUpdateToChildrenInternal(gameTime, passToken);
        }
    }

    internal void ExecuteVariableUpdateFromParentInternal(GameTime gameTime, double millisecondsSinceLastUpdate, long passToken)
    {
        if (!CanExecutePass(passToken, isFixedStep: false))
            return;

        LastVariableUpdatePassToken = passToken;
        componentHost.VariableUpdateAll(this, gameTime, passToken);

        if (isPendingDestruction || isDestroyed || isDisposed || !IsEffectivelyActive)
            return;

        OnUpdate(gameTime);
        if (this is IGameTimeUpdate timeAwareTarget && !isPendingDestruction && !isDestroyed && !isDisposed && IsEffectivelyActive)
        {
            timeAwareTarget.Update(gameTime);
        }

        if (isPendingDestruction || isDestroyed || isDisposed || !IsEffectivelyActive)
            return;

        var previousFlag = isDispatchedByParentUpdate;
        isDispatchedByParentUpdate = true;
        try
        {
            Update(millisecondsSinceLastUpdate);
        }
        finally
        {
            isDispatchedByParentUpdate = previousFlag;
        }
    }

    internal void MarkSubtreePendingDestructionInternal()
    {
        if (isDestroyed || isDisposed)
            return;

        isPendingDestruction = true;
        componentHost.MarkAllPendingDestruction();

        var childrenSnapshot = GetChildrenSnapshot();
        for (var i = 0; i < childrenSnapshot.Length; i++)
        {
            var child = childrenSnapshot[i];
            if (ReferenceEquals(child.ParentContainer, this))
            {
                child.MarkSubtreePendingDestructionInternal();
            }
        }
    }

    internal void CompleteComponentDestructionInternal(IGameComponent component)
    {
        componentHost.CompleteComponentDestruction(this, component);
    }

    internal void CompleteDestructionInternal()
    {
        if (isDisposed)
            return;

        isPendingDestruction = true;

        // Destroy children bottom-up first while parent relationship is still readable.
        DestroyAndDisposeChildrenInternal();

        // Deactivate and destroy all attached components.
        componentHost.DestroyAndDisposeAll(this);

        if (isActivatedInRuntime)
        {
            isActivatedInRuntime = false;
            OnDeactivated();
        }

        var parent = ParentContainer;
        if (parent is not null)
        {
            parent.RemoveChildDirectForDestructionInternal(this);
            try
            {
                OnRemoved();
            }
            finally
            {
                ParentContainer = null;
                AttachedPassToken = 0;
            }
        }

        currentScene = null;

        if (!isDestroyed)
        {
            isDestroyed = true;
            OnDestroyed();
        }

        isPendingDestruction = false;
        isDisposed = true;
        Dispose(disposing: true);
    }

    private bool CanExecutePass(long passToken, bool isFixedStep)
    {
        if (!IsEffectivelyActive || isPendingDestruction || isDestroyed || isDisposed)
            return false;

        if (passToken != 0)
        {
            if (AttachedPassToken == passToken)
                return false;

            if (isFixedStep)
            {
                if (LastFixedUpdatePassToken == passToken)
                    return false;
            }
            else if (LastVariableUpdatePassToken == passToken)
            {
                return false;
            }
        }

        return true;
    }
}
