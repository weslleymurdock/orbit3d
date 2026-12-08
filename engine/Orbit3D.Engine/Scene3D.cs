using Orbit.Engine;

namespace Orbit3D.Engine;

/// <summary>
/// Represents a backend-neutral 3D scene containing a spatial <see cref="Node3D"/> hierarchy, cameras, lights,
/// explicit <see cref="ISceneLifecycle"/> phases, deterministic node/component updates, and safe deferred destruction.
/// CPU-side scene state is independent of graphics device contexts and survives GPU context loss/recreation.
/// </summary>
public class Scene3D : ISceneLifecycle
{
    private readonly Queue<PendingDestructionEntry> pendingDestructions = new();
    private SceneLifecycleState lifecycleState = SceneLifecycleState.Created;
    private bool hasInitialized;
    private int activeTraversalDepth;
    private long nextUpdatePassToken;

    /// <summary>
    /// Initializes a new instance of the <see cref="Scene3D"/> class.
    /// </summary>
    public Scene3D()
    {
        Name = GetType().Name;
        RootNode = new Node3D { Name = "Root" };
        RootNode.BindAsSceneRootInternal(this);
    }

    /// <inheritdoc />
    public string Name { get; set; }

    /// <summary>
    /// Gets the root node of the 3D scene hierarchy.
    /// </summary>
    public Node3D RootNode { get; }

    /// <summary>
    /// Gets or sets the main camera for the scene.
    /// </summary>
    public Camera3D? MainCamera { get; set; }

    /// <summary>
    /// Gets or sets the camera for the scene (alias for <see cref="MainCamera"/>).
    /// </summary>
    public Camera3D? Camera
    {
        get => MainCamera;
        set => MainCamera = value;
    }

    /// <summary>
    /// Gets the list of lights in the scene.
    /// </summary>
    public List<Light3D> Lights { get; } = [];

    /// <inheritdoc />
    public SceneLifecycleState LifecycleState => lifecycleState;

    /// <inheritdoc />
    public bool IsInitialized =>
        hasInitialized &&
        lifecycleState is not (SceneLifecycleState.Created or SceneLifecycleState.Initializing or SceneLifecycleState.Unloaded or SceneLifecycleState.Disposed);

    /// <inheritdoc />
    public bool IsLoaded =>
        lifecycleState is SceneLifecycleState.Loaded
            or SceneLifecycleState.Activating
            or SceneLifecycleState.Active
            or SceneLifecycleState.Deactivating
            or SceneLifecycleState.Inactive;

    /// <inheritdoc />
    public bool IsActive => lifecycleState == SceneLifecycleState.Active;

    /// <inheritdoc />
    public bool IsDisposed => lifecycleState == SceneLifecycleState.Disposed;

    /// <inheritdoc />
    public event EventHandler<SceneLifecycleStateChangedEventArgs>? LifecycleStateChanged;

    internal long CurrentUpdatePassToken { get; private set; }

    internal bool IsParticipatingAsActive =>
        lifecycleState is SceneLifecycleState.Activating or SceneLifecycleState.Active;

    internal bool ShouldInitializeAttachedNodes =>
        hasInitialized &&
        lifecycleState is not (SceneLifecycleState.Created or SceneLifecycleState.Unloading or SceneLifecycleState.Unloaded or SceneLifecycleState.Disposed);

    /// <inheritdoc />
    public void Initialize()
    {
        ThrowIfDisposed();

        if (lifecycleState is SceneLifecycleState.Initialized
            or SceneLifecycleState.Loaded
            or SceneLifecycleState.Active
            or SceneLifecycleState.Inactive)
        {
            return;
        }

        if (lifecycleState != SceneLifecycleState.Created)
        {
            throw new InvalidOperationException($"Cannot initialize 3D scene '{Name}' from state '{lifecycleState}'.");
        }

        TransitionTo(SceneLifecycleState.Initializing);
        activeTraversalDepth++;
        try
        {
            hasInitialized = true;
            OnInitialize();
            RootNode.EnsureSubtreeInitializedInternal();
        }
        catch
        {
            hasInitialized = false;
            activeTraversalDepth--;
            SafeCleanupAfterFailure();
            TransitionTo(SceneLifecycleState.Created);
            throw;
        }

        activeTraversalDepth--;
        FlushPendingDestructionsIfSafe();
        TransitionTo(SceneLifecycleState.Initialized);
    }

    /// <inheritdoc />
    public async Task LoadAsync(CancellationToken cancellationToken = default)
    {
        ThrowIfDisposed();

        if (lifecycleState is SceneLifecycleState.Loaded
            or SceneLifecycleState.Active
            or SceneLifecycleState.Inactive)
        {
            return;
        }

        if (lifecycleState != SceneLifecycleState.Initialized)
        {
            throw new InvalidOperationException($"Cannot load 3D scene '{Name}' from state '{lifecycleState}'. Call Initialize() before LoadAsync().");
        }

        TransitionTo(SceneLifecycleState.Loading);
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            await OnLoadAsync(cancellationToken).ConfigureAwait(false);
            cancellationToken.ThrowIfCancellationRequested();

            RootNode.EnsureSubtreeInitializedInternal();
            FlushPendingDestructionsIfSafe();
            TransitionTo(SceneLifecycleState.Loaded);
        }
        catch
        {
            SafeCleanupAfterFailure();
            if (lifecycleState == SceneLifecycleState.Loading)
            {
                TransitionTo(SceneLifecycleState.Initialized);
            }

            throw;
        }
    }

    /// <inheritdoc />
    public void Activate()
    {
        ThrowIfDisposed();

        if (lifecycleState == SceneLifecycleState.Active)
            return;

        if (lifecycleState is not (SceneLifecycleState.Loaded or SceneLifecycleState.Inactive))
        {
            throw new InvalidOperationException($"Cannot activate 3D scene '{Name}' from state '{lifecycleState}'.");
        }

        var previousSteadyState = lifecycleState;
        TransitionTo(SceneLifecycleState.Activating);
        activeTraversalDepth++;
        try
        {
            OnActivated();
            RootNode.RefreshSubtreeActivationInternal();
        }
        catch
        {
            activeTraversalDepth--;
            TransitionTo(SceneLifecycleState.Deactivating);
            try { RootNode.DeactivateSubtreeInternal(); } catch { }
            TransitionTo(previousSteadyState);
            throw;
        }

        activeTraversalDepth--;
        FlushPendingDestructionsIfSafe();
        TransitionTo(SceneLifecycleState.Active);
    }

    /// <inheritdoc />
    public void Deactivate()
    {
        ThrowIfDisposed();

        if (lifecycleState == SceneLifecycleState.Inactive)
            return;

        if (lifecycleState != SceneLifecycleState.Active)
        {
            throw new InvalidOperationException($"Cannot deactivate 3D scene '{Name}' from state '{lifecycleState}'.");
        }

        TransitionTo(SceneLifecycleState.Deactivating);
        activeTraversalDepth++;
        try
        {
            RootNode.DeactivateSubtreeInternal();
            OnDeactivated();
        }
        finally
        {
            activeTraversalDepth--;
        }

        FlushPendingDestructionsIfSafe();
        TransitionTo(SceneLifecycleState.Inactive);
    }

    /// <inheritdoc />
    public void Unload()
    {
        ThrowIfDisposed();

        if (lifecycleState == SceneLifecycleState.Unloaded)
            return;

        if (lifecycleState is not (SceneLifecycleState.Loaded or SceneLifecycleState.Inactive))
        {
            throw new InvalidOperationException(
                $"Cannot unload 3D scene '{Name}' from state '{lifecycleState}'. An active scene must be deactivated before unloading.");
        }

        TransitionTo(SceneLifecycleState.Unloading);
        try
        {
            FlushPendingDestructionsCore();
            RootNode.DestroyOwnedSubtreeForSceneUnloadInternal();
            Lights.Clear();
            MainCamera = null;
            OnUnload();
        }
        finally
        {
            pendingDestructions.Clear();
            TransitionTo(SceneLifecycleState.Unloaded);
        }
    }

    /// <inheritdoc />
    public void FixedUpdate(GameTime gameTime)
    {
        if (lifecycleState != SceneLifecycleState.Active)
            return;

        var passToken = BeginUpdatePass();
        try
        {
            OnFixedUpdate(gameTime);
            RootNode.ExecuteFixedUpdateInternal(gameTime, passToken);
        }
        finally
        {
            EndUpdatePass();
        }
    }

    /// <inheritdoc />
    public void Update(GameTime gameTime)
    {
        if (lifecycleState != SceneLifecycleState.Active)
            return;

        var passToken = BeginUpdatePass();
        try
        {
            OnUpdate(gameTime);
            RootNode.ExecuteVariableUpdateInternal(gameTime, passToken);
        }
        finally
        {
            EndUpdatePass();
        }
    }

    /// <inheritdoc />
    public void ProcessPendingDestructions()
    {
        if (lifecycleState == SceneLifecycleState.Disposed)
            return;
        if (activeTraversalDepth > 0)
            return;

        FlushPendingDestructionsCore();
    }

    /// <inheritdoc />
    public void Dispose()
    {
        if (lifecycleState == SceneLifecycleState.Disposed)
            return;

        if (activeTraversalDepth > 0 ||
            lifecycleState is SceneLifecycleState.Initializing
                or SceneLifecycleState.Loading
                or SceneLifecycleState.Activating
                or SceneLifecycleState.Deactivating
                or SceneLifecycleState.Unloading)
        {
            throw new InvalidOperationException($"Cannot dispose 3D scene '{Name}' while in transitional or active callback state '{lifecycleState}'.");
        }

        if (lifecycleState == SceneLifecycleState.Active)
        {
            try { Deactivate(); } catch { }
        }

        if (lifecycleState is SceneLifecycleState.Loaded or SceneLifecycleState.Inactive)
        {
            try { Unload(); } catch { }
        }
        else
        {
            FlushPendingDestructionsCore();
            RootNode.DestroyOwnedSubtreeForSceneUnloadInternal();
            Lights.Clear();
            MainCamera = null;
            pendingDestructions.Clear();
        }

        Dispose(disposing: true);
        TransitionTo(SceneLifecycleState.Disposed);
        RootNode.CompleteDestructionInternal();
        GC.SuppressFinalize(this);
    }

    /// <summary>
    /// Builds a render queue from the active and visible scene hierarchy.
    /// </summary>
    public RenderQueue3D BuildRenderQueue()
    {
        var queue = new RenderQueue3D();
        if (CanPopulateRenderQueue())
        {
            PopulateRenderQueue(RootNode, queue, 0);
        }

        return queue;
    }

    /// <summary>
    /// Builds a render queue and applies the active camera view/projection aspect ratio for runtime rendering.
    /// </summary>
    public RenderQueue3D BuildRenderQueue(Camera3D? camera, int viewportWidth = 0, int viewportHeight = 0)
    {
        if (camera is not null)
        {
            camera.AspectRatio = viewportWidth > 0 && viewportHeight > 0 ? viewportWidth / (float)viewportHeight : camera.AspectRatio;
        }

        var queue = new RenderQueue3D();
        if (CanPopulateRenderQueue())
        {
            PopulateRenderQueue(RootNode, queue, 0);
        }

        return queue;
    }

    /// <summary>
    /// Creates a render queue from the scene hierarchy.
    /// </summary>
    public RenderQueue3D CreateRenderQueue() => BuildRenderQueue();

    /// <summary>
    /// Gets a render queue from the scene hierarchy.
    /// </summary>
    public RenderQueue3D GetRenderQueue() => BuildRenderQueue();

    /// <summary>
    /// Invoked at most once during <see cref="Initialize"/> before <see cref="LoadAsync"/> runs.
    /// </summary>
    protected virtual void OnInitialize()
    {
    }

    /// <summary>
    /// Invoked asynchronously during <see cref="LoadAsync"/> to import/bind assets and construct nodes.
    /// </summary>
    /// <param name="cancellationToken">Cancellation token for loading.</param>
    /// <returns>A task representing the asynchronous load operation.</returns>
    protected virtual Task OnLoadAsync(CancellationToken cancellationToken = default) =>
        Task.CompletedTask;

    /// <summary>
    /// Invoked during <see cref="Activate"/> when the scene enters active gameplay participation.
    /// </summary>
    protected virtual void OnActivated()
    {
    }

    /// <summary>
    /// Invoked during <see cref="Deactivate"/> when the scene exits active gameplay participation without unloading.
    /// </summary>
    protected virtual void OnDeactivated()
    {
    }

    /// <summary>
    /// Invoked during <see cref="Unload"/> (or after a failed <see cref="LoadAsync"/>) to release scene-owned resources.
    /// </summary>
    protected virtual void OnUnload()
    {
    }

    /// <summary>
    /// Invoked once per fixed timestep during <see cref="FixedUpdate"/> before scene nodes update.
    /// </summary>
    /// <param name="gameTime">Fixed-step timing snapshot.</param>
    protected virtual void OnFixedUpdate(GameTime gameTime)
    {
    }

    /// <summary>
    /// Invoked once per variable update frame during <see cref="Update"/> before scene nodes update.
    /// </summary>
    /// <param name="gameTime">Variable-step timing snapshot.</param>
    protected virtual void OnUpdate(GameTime gameTime)
    {
    }

    /// <summary>
    /// Releases managed and unmanaged resources owned exclusively by this scene.
    /// </summary>
    /// <param name="disposing"><see langword="true"/> when called from <see cref="Dispose()"/>.</param>
    protected virtual void Dispose(bool disposing)
    {
    }

    internal void EnqueueNodeDestructionInternal(Node3D node)
    {
        pendingDestructions.Enqueue(PendingDestructionEntry.ForNode(node));
    }

    internal void EnqueueComponentDestructionInternal(Node3D owner, IGameComponent component)
    {
        pendingDestructions.Enqueue(PendingDestructionEntry.ForComponent(owner, component));
    }

    private bool CanPopulateRenderQueue() =>
        lifecycleState is not (SceneLifecycleState.Inactive
            or SceneLifecycleState.Deactivating
            or SceneLifecycleState.Unloading
            or SceneLifecycleState.Unloaded
            or SceneLifecycleState.Disposed);

    private static void PopulateRenderQueue(Node3D node, RenderQueue3D queue, int sortKey)
    {
        if (!node.IsActive || node.IsPendingDestruction || node.IsDestroyed || node.IsDisposed)
            return;

        if (node.Model is not null && node.IsVisible)
        {
            var world = node.WorldMatrix;
            var meshes = node.Model.Meshes;
            var materials = node.Model.Materials;
            for (var i = 0; i < meshes.Count; i++)
            {
                var mesh = meshes[i];
                var material = mesh.MaterialIndex >= 0 && mesh.MaterialIndex < materials.Count
                    ? materials[mesh.MaterialIndex]
                    : null;

                queue.Add(new RenderItem3D
                {
                    Node = node,
                    Mesh = mesh,
                    Material = material,
                    WorldMatrix = world,
                    IsVisible = mesh is not null && node.IsVisible,
                    SortKey = sortKey
                });
            }
        }

        var childSortKey = sortKey + 1;
        var childrenSnapshot = node.GetChildrenSnapshot();
        for (var i = 0; i < childrenSnapshot.Length; i++)
        {
            var child = childrenSnapshot[i];
            if (ReferenceEquals(child.Parent, node))
            {
                PopulateRenderQueue(child, queue, childSortKey);
            }
        }
    }

    private long BeginUpdatePass()
    {
        activeTraversalDepth++;
        var token = ++nextUpdatePassToken;
        CurrentUpdatePassToken = token;
        return token;
    }

    private void EndUpdatePass()
    {
        activeTraversalDepth--;
        if (activeTraversalDepth == 0)
        {
            CurrentUpdatePassToken = 0;
            FlushPendingDestructionsCore();
        }
    }

    private void FlushPendingDestructionsIfSafe()
    {
        if (activeTraversalDepth == 0)
        {
            FlushPendingDestructionsCore();
        }
    }

    private void FlushPendingDestructionsCore()
    {
        while (pendingDestructions.TryDequeue(out var entry))
        {
            if (entry.Component is not null && entry.Owner is not null)
            {
                if (!entry.Component.IsDisposed)
                {
                    entry.Owner.CompleteComponentDestructionInternal(entry.Component);
                }
            }
            else if (entry.Owner is not null && !entry.Owner.IsDisposed)
            {
                entry.Owner.CompleteDestructionInternal();
            }
        }
    }

    private void SafeCleanupAfterFailure()
    {
        try
        {
            FlushPendingDestructionsCore();
            RootNode.DestroyOwnedSubtreeForSceneUnloadInternal();
            Lights.Clear();
            MainCamera = null;
            OnUnload();
        }
        catch
        {
            // Preserve original initialize/load exception.
        }
    }

    private void ThrowIfDisposed()
    {
        ObjectDisposedException.ThrowIf(lifecycleState == SceneLifecycleState.Disposed, this);
    }

    private void TransitionTo(SceneLifecycleState nextState)
    {
        if (lifecycleState == nextState)
            return;

        var previous = lifecycleState;
        lifecycleState = nextState;
        LifecycleStateChanged?.Invoke(this, new SceneLifecycleStateChangedEventArgs(previous, nextState));
    }

    private readonly record struct PendingDestructionEntry(Node3D? Owner, IGameComponent? Component)
    {
        public static PendingDestructionEntry ForNode(Node3D target) => new(target, null);
        public static PendingDestructionEntry ForComponent(Node3D owner, IGameComponent component) => new(owner, component);
    }
}
