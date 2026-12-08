#nullable enable

using System.Reflection;

namespace Orbit.Engine;

/// <summary>
/// Base class implementation for containing <see cref="GameObject"/> children with deterministic ordering
/// and allocation-minimal, mutation-safe snapshot traversal.
/// </summary>
public abstract class GameObjectContainer : IGameObjectContainer, IRender, IUpdate
{
    private readonly List<GameObject> children = [];
    private GameObject[]? cachedSnapshot;

    /// <inheritdoc />
    public IReadOnlyList<IGameObject> GameObjectsSnapshot => GetChildrenSnapshot();

    /// <summary>
    /// Gets the number of child objects currently attached to this container.
    /// </summary>
    public int ChildCount => children.Count;

    /// <inheritdoc />
    public void Add(GameObject gameObject)
    {
        ArgumentNullException.ThrowIfNull(gameObject);
        ValidateContainerCanAcceptChild(gameObject);

        if (ReferenceEquals(gameObject.ParentContainer, this))
            throw new InvalidOperationException("The GameObject is already attached to this container.");
        if (gameObject.ParentContainer is not null)
            throw new InvalidOperationException("The GameObject already belongs to another container. Remove it first or call SetParent to reparent.");

        var owningScene = ResolveOwningScene();
        gameObject.ParentContainer = this;
        gameObject.AttachedPassToken = owningScene?.CurrentUpdatePassToken ?? 0;
        children.Add(gameObject);
        cachedSnapshot = null;

        gameObject.AssignSceneInternal(owningScene);
        OnGameObjectAdded(gameObject);

        if (ShouldInitializeAttachedChildren && !gameObject.IsPendingDestruction && !gameObject.IsDestroyed && !gameObject.IsDisposed)
        {
            gameObject.EnsureSubtreeInitializedInternal();
        }

        if (!gameObject.IsPendingDestruction && !gameObject.IsDestroyed && !gameObject.IsDisposed)
        {
            gameObject.RefreshSubtreeActivationInternal();
        }
    }

    /// <inheritdoc />
    public void Remove(GameObject gameObject)
    {
        ArgumentNullException.ThrowIfNull(gameObject);

        var index = children.IndexOf(gameObject);
        if (index < 0)
            return;

        gameObject.DeactivateSubtreeForDetachInternal();
        children.RemoveAt(index);
        cachedSnapshot = null;

        try
        {
            OnGameObjectRemoved(gameObject);
        }
        finally
        {
            gameObject.ParentContainer = null;
            gameObject.AttachedPassToken = 0;
            gameObject.AssignSceneInternal(null);
        }
    }

    /// <summary>
    /// Lifecycle method called to inform a container that a <see cref="GameObject"/> has been added as a child of the container.
    /// </summary>
    /// <param name="gameObject">The <see cref="GameObject"/> that has been added to the container.</param>
    protected virtual void OnGameObjectAdded(GameObject gameObject)
    {
        gameObject.OnAdded();
    }

    /// <summary>
    /// Lifecycle method called to inform a container that a <see cref="GameObject"/> has been removed as a child of the container.
    /// </summary>
    /// <param name="gameObject">The <see cref="GameObject"/> that has been removed from the container.</param>
    protected virtual void OnGameObjectRemoved(GameObject gameObject)
    {
        gameObject.OnRemoved();
    }

    /// <summary>
    /// Loads an image from the specified embedded manifest resource name in the derived type's assembly.
    /// </summary>
    /// <param name="imageName">The name of the image resource.</param>
    /// <returns>The loaded image.</returns>
    protected Microsoft.Maui.Graphics.IImage LoadImage(string imageName)
    {
        var assembly = GetType().GetTypeInfo().Assembly;
        using var stream = assembly.GetManifestResourceStream(imageName)
            ?? throw new FileNotFoundException($"Embedded image resource '{imageName}' was not found in assembly '{assembly.FullName}'.", imageName);

#if WINDOWS
        return new Microsoft.Maui.Graphics.Win2D.W2DImageLoadingService().FromStream(stream);
#else
        return Microsoft.Maui.Graphics.Platform.PlatformImage.FromStream(stream);
#endif
    }

    /// <inheritdoc />
    public virtual void Render(ICanvas canvas, RectF dimensions)
    {
        var currentObjects = GetChildrenSnapshot();
        for (var i = 0; i < currentObjects.Length; i++)
        {
            var gameObject = currentObjects[i];
            if (!ReferenceEquals(gameObject.ParentContainer, this) ||
                !gameObject.IsActive ||
                !gameObject.IsVisible ||
                gameObject.IsPendingDestruction ||
                gameObject.IsDestroyed ||
                gameObject.IsDisposed)
            {
                continue;
            }

            ((IDrawable)gameObject).Draw(canvas, dimensions);
        }
    }

    /// <inheritdoc />
    public virtual void Update(double millisecondsSinceLastUpdate)
    {
        var scene = ResolveOwningScene();
        var gameTime = scene is { HasActiveStepGameTime: true }
            ? scene.ActiveStepGameTime
            : new GameTime(
                TimeSpan.FromMilliseconds(Math.Max(0d, millisecondsSinceLastUpdate)),
                TimeSpan.FromMilliseconds(Math.Max(0d, millisecondsSinceLastUpdate)));
        var passToken = scene?.CurrentUpdatePassToken ?? 0;

        DispatchVariableUpdateToChildrenInternal(gameTime, millisecondsSinceLastUpdate, passToken);
    }

    internal virtual bool ShouldInitializeAttachedChildren => false;

    internal virtual bool IsContainerEffectivelyActiveForChildren => true;

    internal virtual GameScene? ResolveOwningScene() => null;

    internal GameObject[] GetChildrenSnapshot()
    {
        if (children.Count == 0)
            return [];

        return cachedSnapshot ??= children.ToArray();
    }

    internal void ValidateContainerCanAcceptChild(GameObject candidate)
    {
        ValidateContainerIsAlive();
        ObjectDisposedException.ThrowIf(candidate.IsDisposed, candidate);

        if (candidate.IsDestroyed || candidate.IsPendingDestruction)
            throw new InvalidOperationException("Cannot attach a GameObject that is destroyed or pending destruction.");
        if (ReferenceEquals(candidate, this))
            throw new ArgumentException("A GameObject cannot be added to itself.", nameof(candidate));
        if (IsContainerDescendantOf(this, candidate))
            throw new ArgumentException("A GameObject cannot be parented to one of its descendants.", nameof(candidate));
    }

    internal virtual void ValidateContainerIsAlive()
    {
    }

    internal void DetachChildForReparentInternal(GameObject child)
    {
        var index = children.IndexOf(child);
        if (index >= 0)
        {
            children.RemoveAt(index);
            cachedSnapshot = null;
        }

        OnGameObjectRemoved(child);
        child.ParentContainer = null;
    }

    internal void AttachChildForReparentInternal(GameObject child, GameScene? targetScene)
    {
        child.ParentContainer = this;
        children.Add(child);
        cachedSnapshot = null;
        child.AssignSceneInternal(targetScene);
        OnGameObjectAdded(child);
    }

    internal void RemoveChildDirectForDestructionInternal(GameObject child)
    {
        var index = children.IndexOf(child);
        if (index >= 0)
        {
            children.RemoveAt(index);
            cachedSnapshot = null;
        }
    }

    internal void DispatchFixedUpdateToChildrenInternal(GameTime gameTime, long passToken)
    {
        var snapshot = GetChildrenSnapshot();
        for (var i = 0; i < snapshot.Length; i++)
        {
            var child = snapshot[i];
            if (!ReferenceEquals(child.ParentContainer, this))
                continue;

            child.ExecuteFixedUpdateInternal(gameTime, passToken);
        }
    }

    internal void DispatchVariableUpdateToChildrenInternal(GameTime gameTime, double millisecondsSinceLastUpdate, long passToken)
    {
        var snapshot = GetChildrenSnapshot();
        for (var i = 0; i < snapshot.Length; i++)
        {
            var child = snapshot[i];
            if (!ReferenceEquals(child.ParentContainer, this))
                continue;

            child.ExecuteVariableUpdateFromParentInternal(gameTime, millisecondsSinceLastUpdate, passToken);
        }
    }

    internal void DestroyAndDisposeChildrenInternal()
    {
        var snapshot = GetChildrenSnapshot();
        for (var i = snapshot.Length - 1; i >= 0; i--)
        {
            var child = snapshot[i];
            if (ReferenceEquals(child.ParentContainer, this) || !child.IsDisposed)
            {
                child.CompleteDestructionInternal();
            }
        }

        children.Clear();
        cachedSnapshot = null;
    }

    internal static bool IsContainerDescendantOf(GameObjectContainer candidateContainer, GameObject potentialAncestor)
    {
        var current = candidateContainer as GameObject;
        while (current is not null)
        {
            if (ReferenceEquals(current, potentialAncestor))
                return true;

            current = current.ParentContainer as GameObject;
        }

        return false;
    }
}
