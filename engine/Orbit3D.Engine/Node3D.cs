using System.Numerics;
using Orbit.Engine;

namespace Orbit3D.Engine;

/// <summary>
/// Represents a node in the 3D scene hierarchy with spatial <see cref="Transform3D"/> propagation,
/// composable <see cref="IGameComponent"/> behaviors, deterministic lifecycle callbacks, active/visible state,
/// and safe deferred destruction. Remains spatially independent from 2D <see cref="GameObject"/>.
/// </summary>
public class Node3D : IComponentLifecycleOwner, IDisposable
{
    private readonly List<Node3D> children = [];
    private Node3D[]? cachedChildrenSnapshot;
    private ComponentHostCore componentHost;
    private Scene3D? scene;
    private bool isActive = true;
    private bool isInitialized;
    private bool isActivatedInRuntime;
    private bool isPendingDestruction;
    private bool isDestroyed;
    private bool isDisposed;
    private int localTraversalDepth;

    internal bool IsSceneRoot { get; set; }
    internal long AttachedPassToken { get; set; }
    internal long LastFixedUpdatePassToken { get; set; }
    internal long LastVariableUpdatePassToken { get; set; }

    /// <summary>
    /// Gets or sets the name of the node.
    /// </summary>
    public string Name { get; set; } = string.Empty;

    /// <summary>
    /// Gets the transform of this node.
    /// </summary>
    public Transform3D Transform { get; } = new();

    /// <summary>
    /// Gets the world matrix for this node.
    /// </summary>
    public Matrix4x4 WorldMatrix => Transform.WorldMatrix;

    /// <summary>
    /// Gets or sets a value indicating whether this node is locally active.
    /// When <see langword="false"/>, gameplay updates and render-queue traversal are suppressed for this node and all of its descendants.
    /// </summary>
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

    /// <summary>
    /// Gets a value indicating whether this node and all ancestor nodes in its hierarchy are active
    /// and neither pending destruction nor disposed.
    /// </summary>
    public bool IsActiveInHierarchy
    {
        get
        {
            if (!isActive || isPendingDestruction || isDestroyed || isDisposed)
                return false;

            var current = Parent;
            while (current is not null)
            {
                if (!current.isActive || current.isPendingDestruction || current.isDestroyed || current.isDisposed)
                    return false;

                current = current.Parent;
            }

            return true;
        }
    }

    /// <inheritdoc />
    public bool IsEffectivelyActive =>
        IsActiveInHierarchy &&
        scene is { IsParticipatingAsActive: true };

    /// <summary>
    /// Gets or sets a value indicating whether this node's <see cref="Model"/> participates in render-queue generation.
    /// Invisible nodes continue receiving gameplay updates and fixed updates while active.
    /// </summary>
    public bool IsVisible { get; set; } = true;

    /// <summary>
    /// Gets or sets the model associated with this node, if any.
    /// External <see cref="Model3D"/> assets are not owned or disposed when a node is destroyed.
    /// </summary>
    public Model3D? Model { get; set; }

    /// <summary>
    /// Gets the parent node, or <see langword="null"/> if this node is unparented or is a scene root.
    /// </summary>
    public Node3D? Parent { get; private set; }

    /// <summary>
    /// Gets the <see cref="Scene3D"/> currently owning this node, or <see langword="null"/> when detached from a scene.
    /// </summary>
    public Scene3D? Scene => scene;

    /// <summary>
    /// Gets the list of child nodes in deterministic attachment order.
    /// </summary>
    public IReadOnlyList<Node3D> Children => children;

    /// <inheritdoc />
    public bool IsInitialized => isInitialized;

    /// <inheritdoc />
    public bool IsPendingDestruction => isPendingDestruction;

    /// <inheritdoc />
    public bool IsDestroyed => isDestroyed;

    /// <inheritdoc />
    public bool IsDisposed => isDisposed;

    /// <inheritdoc />
    public IReadOnlyList<IGameComponent> Components => componentHost.Components;

    long IComponentLifecycleOwner.CurrentUpdatePassToken => scene?.CurrentUpdatePassToken ?? 0;

    /// <summary>
    /// Enumerates all descendants of this node in deterministic depth-first pre-order using mutation-safe snapshots.
    /// </summary>
    public IEnumerable<Node3D> EnumerateDescendants()
    {
        var snapshot = GetChildrenSnapshot();
        for (var i = 0; i < snapshot.Length; i++)
        {
            var child = snapshot[i];
            if (!ReferenceEquals(child.Parent, this))
                continue;

            yield return child;
            foreach (var descendant in child.EnumerateDescendants())
            {
                yield return descendant;
            }
        }
    }

    /// <summary>
    /// Attaches an unparented <paramref name="child"/> node to this node.
    /// Rejects duplicate attachments and nodes already parented elsewhere; use <see cref="SetParent"/> to reparent an attached node.
    /// </summary>
    /// <param name="child">The child node to attach.</param>
    public void AddChild(Node3D child)
    {
        ArgumentNullException.ThrowIfNull(child);
        if (child.IsSceneRoot)
            throw new InvalidOperationException("Cannot attach a Scene3D RootNode as a child of another node.");
        if (ReferenceEquals(child.Parent, this))
            throw new InvalidOperationException("The Node3D is already attached to this parent.");
        if (child.Parent is not null)
            throw new InvalidOperationException("The Node3D already belongs to another parent. Detach it first or call SetParent to reparent.");

        child.SetParent(this);
    }

    /// <summary>
    /// Detaches <paramref name="child"/> from this node without destroying or disposing it.
    /// </summary>
    /// <param name="child">The child node to remove.</param>
    /// <returns><see langword="true"/> if <paramref name="child"/> was a child of this node and was detached; otherwise <see langword="false"/>.</returns>
    public bool RemoveChild(Node3D child)
    {
        ArgumentNullException.ThrowIfNull(child);
        if (!ReferenceEquals(child.Parent, this))
            return false;

        child.SetParent(null);
        return true;
    }

    /// <summary>
    /// Sets or changes the parent of this node, updating the <see cref="Transform3D"/> hierarchy,
    /// <see cref="Scene"/> ownership, and runtime activation state without duplicating updates.
    /// </summary>
    /// <param name="parent">The target parent node, or <see langword="null"/> to detach.</param>
    public void SetParent(Node3D? parent)
    {
        if (IsSceneRoot)
            throw new InvalidOperationException("The RootNode of a Scene3D cannot be reparented.");

        ObjectDisposedException.ThrowIf(isDisposed, this);
        if (isDestroyed || isPendingDestruction)
            throw new InvalidOperationException("Cannot reparent a Node3D that is destroyed or pending destruction.");

        if (ReferenceEquals(parent, this))
            throw new ArgumentException("A node cannot be its own parent.", nameof(parent));

        if (parent is not null)
        {
            ObjectDisposedException.ThrowIf(parent.isDisposed, parent);
            if (parent.isDestroyed || parent.isPendingDestruction)
                throw new InvalidOperationException("Cannot parent a Node3D to a node that is destroyed or pending destruction.");
            if (parent.scene is { LifecycleState: SceneLifecycleState.Unloading or SceneLifecycleState.Unloaded or SceneLifecycleState.Disposed })
                throw new InvalidOperationException($"Cannot attach a Node3D to scene '{parent.scene.Name}' in state '{parent.scene.LifecycleState}'.");
            if (IsDescendantOf(parent, this))
                throw new ArgumentException("A node cannot be parented to one of its descendants.", nameof(parent));
        }

        if (ReferenceEquals(Parent, parent))
            return;

        var oldParent = Parent;
        var oldScene = scene;
        var newScene = parent?.scene;
        var willRemainActiveInSameScene =
            parent is not null &&
            ReferenceEquals(oldScene, newScene) &&
            isActive &&
            parent.IsEffectivelyActive;

        if (!willRemainActiveInSameScene)
        {
            DeactivateSubtreeInternal();
        }

        if (oldParent is not null)
        {
            oldParent.children.Remove(this);
            oldParent.cachedChildrenSnapshot = null;
        }

        Parent = parent;

        if (parent is not null)
        {
            parent.children.Add(this);
            parent.cachedChildrenSnapshot = null;
        }

        Transform.SetParent(parent?.Transform);

        if (!ReferenceEquals(oldScene, newScene))
        {
            AttachedPassToken = newScene?.CurrentUpdatePassToken ?? 0;
            AssignSceneRecursiveInternal(newScene);
        }

        if (parent is not null && (parent.isInitialized || (newScene?.ShouldInitializeAttachedNodes ?? false)))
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
            currentPassToken: scene?.CurrentUpdatePassToken ?? 0);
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

    /// <summary>
    /// Requests safe deferred destruction of this node, its descendant nodes, and all attached components.
    /// External <see cref="Model3D"/> assets referenced by <see cref="Model"/> are never disposed.
    /// </summary>
    public void Destroy()
    {
        if (IsSceneRoot)
            throw new InvalidOperationException("The RootNode of a Scene3D cannot be destroyed directly; unload or dispose the Scene3D instead.");

        if (isDestroyed || isDisposed || isPendingDestruction)
            return;

        MarkSubtreePendingDestructionInternal();

        if (scene is not null)
        {
            scene.EnqueueNodeDestructionInternal(this);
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

        if (IsSceneRoot && scene is { IsDisposed: false, LifecycleState: not SceneLifecycleState.Unloading and not SceneLifecycleState.Unloaded })
        {
            throw new InvalidOperationException("The RootNode of a live Scene3D cannot be disposed independently of its owning Scene3D.");
        }

        MarkSubtreePendingDestructionInternal();
        CompleteDestructionInternal();
        GC.SuppressFinalize(this);
    }

    /// <summary>
    /// Invoked when this node becomes part of a <see cref="Scene3D"/> hierarchy.
    /// </summary>
    /// <param name="attachedScene">The scene this node joined.</param>
    protected virtual void OnAttachedToScene(Scene3D attachedScene)
    {
    }

    /// <summary>
    /// Invoked when this node is detached from its <see cref="Scene3D"/> hierarchy.
    /// </summary>
    /// <param name="detachedScene">The scene this node left.</param>
    protected virtual void OnDetachedFromScene(Scene3D detachedScene)
    {
    }

    /// <summary>
    /// Invoked at most once when this node initializes within a <see cref="Scene3D"/>.
    /// </summary>
    protected virtual void OnInitialize()
    {
    }

    /// <summary>
    /// Invoked when this node enters active participation within an active <see cref="Scene3D"/>.
    /// </summary>
    protected virtual void OnActivated()
    {
    }

    /// <summary>
    /// Invoked when this node exits active participation due to deactivation, detachment, or destruction.
    /// </summary>
    protected virtual void OnDeactivated()
    {
    }

    /// <summary>
    /// Advances deterministic fixed-timestep gameplay logic for this node while active.
    /// </summary>
    /// <param name="gameTime">Fixed-step timing snapshot.</param>
    protected virtual void OnFixedUpdate(GameTime gameTime)
    {
    }

    /// <summary>
    /// Advances variable-timestep gameplay logic for this node while active.
    /// </summary>
    /// <param name="gameTime">Variable-step timing snapshot.</param>
    protected virtual void OnUpdate(GameTime gameTime)
    {
    }

    /// <summary>
    /// Invoked once when this node is destroyed prior to <see cref="Dispose(bool)"/>.
    /// </summary>
    protected virtual void OnDestroyed()
    {
    }

    /// <summary>
    /// Releases managed and unmanaged resources owned exclusively by this node.
    /// Does not dispose shared <see cref="Model3D"/> assets.
    /// </summary>
    /// <param name="disposing"><see langword="true"/> when called deterministically via <see cref="Dispose()"/> or <see cref="Destroy()"/>.</param>
    protected virtual void Dispose(bool disposing)
    {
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
        if (scene is not null)
        {
            scene.EnqueueComponentDestructionInternal(this, component);
            return;
        }

        if (localTraversalDepth > 0)
            return;

        componentHost.CompleteComponentDestruction(this, component);
    }

    internal Node3D[] GetChildrenSnapshot()
    {
        if (children.Count == 0)
            return [];

        return cachedChildrenSnapshot ??= children.ToArray();
    }

    internal void BindAsSceneRootInternal(Scene3D owningScene)
    {
        IsSceneRoot = true;
        scene = owningScene;
    }

    internal void AssignSceneRecursiveInternal(Scene3D? targetScene)
    {
        if (ReferenceEquals(scene, targetScene))
            return;

        var previousScene = scene;
        scene = targetScene;

        if (previousScene is not null && !IsSceneRoot)
        {
            OnDetachedFromScene(previousScene);
        }

        if (targetScene is not null && !IsSceneRoot)
        {
            OnAttachedToScene(targetScene);
        }

        var snapshot = GetChildrenSnapshot();
        for (var i = 0; i < snapshot.Length; i++)
        {
            var child = snapshot[i];
            if (ReferenceEquals(child.Parent, this))
            {
                child.AssignSceneRecursiveInternal(targetScene);
            }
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

        var snapshot = GetChildrenSnapshot();
        for (var i = 0; i < snapshot.Length; i++)
        {
            var child = snapshot[i];
            if (ReferenceEquals(child.Parent, this))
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

            var snapshot = GetChildrenSnapshot();
            for (var i = 0; i < snapshot.Length; i++)
            {
                var child = snapshot[i];
                if (ReferenceEquals(child.Parent, this))
                {
                    child.RefreshSubtreeActivationInternal();
                }
            }
        }
        else
        {
            DeactivateSubtreeInternal();
        }
    }

    internal void DeactivateSubtreeInternal()
    {
        var snapshot = GetChildrenSnapshot();
        for (var i = snapshot.Length - 1; i >= 0; i--)
        {
            var child = snapshot[i];
            if (ReferenceEquals(child.Parent, this))
            {
                child.DeactivateSubtreeInternal();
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
        localTraversalDepth++;
        try
        {
            componentHost.FixedUpdateAll(this, gameTime, passToken);

            if (isPendingDestruction || isDestroyed || isDisposed || !IsEffectivelyActive)
                return;

            OnFixedUpdate(gameTime);
            if (this is IFixedUpdate fixedTarget && !isPendingDestruction && !isDestroyed && !isDisposed && IsEffectivelyActive)
            {
                fixedTarget.FixedUpdate(gameTime);
            }

            if (isPendingDestruction || isDestroyed || isDisposed || !IsEffectivelyActive)
                return;

            var snapshot = GetChildrenSnapshot();
            for (var i = 0; i < snapshot.Length; i++)
            {
                var child = snapshot[i];
                if (ReferenceEquals(child.Parent, this))
                {
                    child.ExecuteFixedUpdateInternal(gameTime, passToken);
                }
            }
        }
        finally
        {
            localTraversalDepth--;
        }
    }

    internal void ExecuteVariableUpdateInternal(GameTime gameTime, long passToken)
    {
        if (!CanExecutePass(passToken, isFixedStep: false))
            return;

        LastVariableUpdatePassToken = passToken;
        localTraversalDepth++;
        try
        {
            componentHost.VariableUpdateAll(this, gameTime, passToken);

            if (isPendingDestruction || isDestroyed || isDisposed || !IsEffectivelyActive)
                return;

            OnUpdate(gameTime);
            if (this is IGameTimeUpdate timeTarget && !isPendingDestruction && !isDestroyed && !isDisposed && IsEffectivelyActive)
            {
                timeTarget.Update(gameTime);
            }

            if (isPendingDestruction || isDestroyed || isDisposed || !IsEffectivelyActive)
                return;

            var snapshot = GetChildrenSnapshot();
            for (var i = 0; i < snapshot.Length; i++)
            {
                var child = snapshot[i];
                if (ReferenceEquals(child.Parent, this))
                {
                    child.ExecuteVariableUpdateInternal(gameTime, passToken);
                }
            }
        }
        finally
        {
            localTraversalDepth--;
        }
    }

    internal void MarkSubtreePendingDestructionInternal()
    {
        if (isDestroyed || isDisposed)
            return;

        if (!IsSceneRoot)
        {
            isPendingDestruction = true;
        }

        componentHost.MarkAllPendingDestruction();

        var snapshot = GetChildrenSnapshot();
        for (var i = 0; i < snapshot.Length; i++)
        {
            var child = snapshot[i];
            if (ReferenceEquals(child.Parent, this))
            {
                child.MarkSubtreePendingDestructionInternal();
            }
        }
    }

    internal void CompleteComponentDestructionInternal(IGameComponent component)
    {
        componentHost.CompleteComponentDestruction(this, component);
    }

    internal void DestroyOwnedSubtreeForSceneUnloadInternal()
    {
        var snapshot = GetChildrenSnapshot();
        for (var i = snapshot.Length - 1; i >= 0; i--)
        {
            var child = snapshot[i];
            if (ReferenceEquals(child.Parent, this) || !child.IsDisposed)
            {
                child.MarkSubtreePendingDestructionInternal();
                child.CompleteDestructionInternal();
            }
        }

        children.Clear();
        cachedChildrenSnapshot = null;
        componentHost.DestroyAndDisposeAll(this);

        if (isActivatedInRuntime)
        {
            isActivatedInRuntime = false;
            OnDeactivated();
        }
    }

    internal void CompleteDestructionInternal()
    {
        if (isDisposed)
            return;

        isPendingDestruction = true;

        var snapshot = GetChildrenSnapshot();
        for (var i = snapshot.Length - 1; i >= 0; i--)
        {
            var child = snapshot[i];
            if (ReferenceEquals(child.Parent, this) || !child.IsDisposed)
            {
                child.CompleteDestructionInternal();
            }
        }

        children.Clear();
        cachedChildrenSnapshot = null;

        componentHost.DestroyAndDisposeAll(this);

        if (isActivatedInRuntime)
        {
            isActivatedInRuntime = false;
            OnDeactivated();
        }

        var parent = Parent;
        if (parent is not null)
        {
            parent.children.Remove(this);
            parent.cachedChildrenSnapshot = null;
            Parent = null;
            Transform.SetParent(null);
            AttachedPassToken = 0;
        }

        var previousScene = scene;
        scene = null;
        if (previousScene is not null && !IsSceneRoot)
        {
            OnDetachedFromScene(previousScene);
        }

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

    private static bool IsDescendantOf(Node3D candidate, Node3D ancestor)
    {
        var current = candidate;
        while (current is not null)
        {
            if (ReferenceEquals(current, ancestor))
                return true;

            current = current.Parent;
        }

        return false;
    }
}
