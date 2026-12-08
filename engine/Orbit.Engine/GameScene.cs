#nullable enable

namespace Orbit.Engine;

/// <summary>
/// Base class definition representing a 2D scene or level in a game with explicit lifecycle state transitions,
/// deterministic object/component updates, and safe deferred destruction boundaries.
/// </summary>
public abstract class GameScene : GameObjectContainer, IGameScene
{
    private readonly Queue<PendingDestructionEntry> pendingDestructions = new();
    private SceneLifecycleState lifecycleState = SceneLifecycleState.Created;
    private bool hasInitialized;
    private int activeTraversalDepth;
    private long nextUpdatePassToken;
    private TimeSpan fallbackTotalTime;

    /// <summary>
    /// Initializes a new instance of the <see cref="GameScene"/> class.
    /// </summary>
    protected GameScene()
    {
        Name = GetType().Name;
    }

    /// <inheritdoc />
    public string Name { get; set; }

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
    internal bool HasActiveStepGameTime { get; private set; }
    internal GameTime ActiveStepGameTime { get; private set; }

    internal bool IsParticipatingAsActive =>
        lifecycleState is SceneLifecycleState.Activating or SceneLifecycleState.Active;

    internal override bool ShouldInitializeAttachedChildren =>
        hasInitialized &&
        lifecycleState is not (SceneLifecycleState.Created or SceneLifecycleState.Unloading or SceneLifecycleState.Unloaded or SceneLifecycleState.Disposed);

    internal override bool IsContainerEffectivelyActiveForChildren => IsParticipatingAsActive;

    internal override GameScene? ResolveOwningScene() => this;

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
            throw new InvalidOperationException($"Cannot initialize scene '{Name}' from state '{lifecycleState}'.");
        }

        TransitionTo(SceneLifecycleState.Initializing);
        activeTraversalDepth++;
        try
        {
            hasInitialized = true;
            OnInitialize();
            InitializeAttachedObjects();
        }
        catch
        {
            hasInitialized = false;
            activeTraversalDepth--;
            SafeCleanupAfterInitializeFailure();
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
            throw new InvalidOperationException($"Cannot load scene '{Name}' from state '{lifecycleState}'. Call Initialize() before LoadAsync().");
        }

        TransitionTo(SceneLifecycleState.Loading);
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            await OnLoadAsync(cancellationToken).ConfigureAwait(false);
            cancellationToken.ThrowIfCancellationRequested();

            InitializeAttachedObjects();
            FlushPendingDestructionsIfSafe();
            TransitionTo(SceneLifecycleState.Loaded);
        }
        catch
        {
            SafeCleanupAfterLoadFailure();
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
            throw new InvalidOperationException($"Cannot activate scene '{Name}' from state '{lifecycleState}'.");
        }

        var previousSteadyState = lifecycleState;
        TransitionTo(SceneLifecycleState.Activating);
        activeTraversalDepth++;
        try
        {
            OnActivated();
            var rootObjects = GetChildrenSnapshot();
            for (var i = 0; i < rootObjects.Length; i++)
            {
                var rootObject = rootObjects[i];
                if (ReferenceEquals(rootObject.ParentContainer, this))
                {
                    rootObject.RefreshSubtreeActivationInternal();
                }
            }
        }
        catch
        {
            activeTraversalDepth--;
            SafeRollbackActivation(previousSteadyState);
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
            throw new InvalidOperationException($"Cannot deactivate scene '{Name}' from state '{lifecycleState}'.");
        }

        TransitionTo(SceneLifecycleState.Deactivating);
        activeTraversalDepth++;
        try
        {
            var rootObjects = GetChildrenSnapshot();
            for (var i = rootObjects.Length - 1; i >= 0; i--)
            {
                var rootObject = rootObjects[i];
                if (ReferenceEquals(rootObject.ParentContainer, this))
                {
                    rootObject.DeactivateSubtreeForDetachInternal();
                }
            }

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
                $"Cannot unload scene '{Name}' from state '{lifecycleState}'. An active scene must be deactivated before unloading.");
        }

        TransitionTo(SceneLifecycleState.Unloading);
        try
        {
            FlushPendingDestructionsCore();
            DestroyAndDisposeChildrenInternal();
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
            DispatchFixedUpdateToChildrenInternal(gameTime, passToken);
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
        HasActiveStepGameTime = true;
        ActiveStepGameTime = gameTime;
        try
        {
            OnUpdate(gameTime);
            Update(gameTime.ElapsedMilliseconds);
        }
        finally
        {
            HasActiveStepGameTime = false;
            ActiveStepGameTime = default;
            EndUpdatePass();
        }
    }

    /// <inheritdoc />
    public override void Update(double millisecondsSinceLastUpdate)
    {
        if (lifecycleState != SceneLifecycleState.Active)
            return;

        if (HasActiveStepGameTime)
        {
            base.Update(millisecondsSinceLastUpdate);
            return;
        }

        var clampedElapsed = TimeSpan.FromMilliseconds(Math.Max(0d, millisecondsSinceLastUpdate));
        fallbackTotalTime += clampedElapsed;
        var synthesizedTime = new GameTime(fallbackTotalTime, clampedElapsed);

        var passToken = BeginUpdatePass();
        HasActiveStepGameTime = true;
        ActiveStepGameTime = synthesizedTime;
        try
        {
            OnUpdate(synthesizedTime);
            DispatchVariableUpdateToChildrenInternal(synthesizedTime, millisecondsSinceLastUpdate, passToken);
        }
        finally
        {
            HasActiveStepGameTime = false;
            ActiveStepGameTime = default;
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
            throw new InvalidOperationException($"Cannot dispose scene '{Name}' while in transitional or active callback state '{lifecycleState}'.");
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
            DestroyAndDisposeChildrenInternal();
            pendingDestructions.Clear();
        }

        Dispose(disposing: true);
        TransitionTo(SceneLifecycleState.Disposed);
        GC.SuppressFinalize(this);
    }

    /// <inheritdoc />
    void IDrawable.Draw(ICanvas canvas, RectF dirtyRect)
    {
        if (lifecycleState is SceneLifecycleState.Inactive
            or SceneLifecycleState.Deactivating
            or SceneLifecycleState.Unloading
            or SceneLifecycleState.Unloaded
            or SceneLifecycleState.Disposed)
        {
            return;
        }

        Render(canvas, dirtyRect);
    }

    /// <inheritdoc />
    protected override void OnGameObjectAdded(GameObject gameObject)
    {
        gameObject.AssignSceneInternal(this);
        base.OnGameObjectAdded(gameObject);
    }

    /// <summary>
    /// Invoked at most once during <see cref="Initialize"/> before <see cref="LoadAsync"/> runs.
    /// </summary>
    protected virtual void OnInitialize()
    {
    }

    /// <summary>
    /// Invoked asynchronously during <see cref="LoadAsync"/> to load scene content and construct initial objects.
    /// </summary>
    /// <param name="cancellationToken">Cancellation token for loading.</param>
    /// <returns>A task representing the asynchronous load work.</returns>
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
    /// Invoked once per fixed timestep during <see cref="FixedUpdate"/> before child objects update.
    /// </summary>
    /// <param name="gameTime">Fixed-step timing snapshot.</param>
    protected virtual void OnFixedUpdate(GameTime gameTime)
    {
    }

    /// <summary>
    /// Invoked once per variable update frame during <see cref="Update(GameTime)"/> before child objects update.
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

    internal override void ValidateContainerIsAlive()
    {
        ThrowIfDisposed();
        if (lifecycleState is SceneLifecycleState.Unloading or SceneLifecycleState.Unloaded)
        {
            throw new InvalidOperationException($"Cannot attach objects to scene '{Name}' in state '{lifecycleState}'.");
        }
    }

    internal void EnqueueObjectDestructionInternal(GameObject gameObject)
    {
        pendingDestructions.Enqueue(PendingDestructionEntry.ForObject(gameObject));
    }

    internal void EnqueueComponentDestructionInternal(GameObject owner, IGameComponent component)
    {
        pendingDestructions.Enqueue(PendingDestructionEntry.ForComponent(owner, component));
    }

    private void InitializeAttachedObjects()
    {
        var rootObjects = GetChildrenSnapshot();
        for (var i = 0; i < rootObjects.Length; i++)
        {
            var rootObject = rootObjects[i];
            if (ReferenceEquals(rootObject.ParentContainer, this))
            {
                rootObject.EnsureSubtreeInitializedInternal();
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

    private void SafeCleanupAfterInitializeFailure()
    {
        try
        {
            FlushPendingDestructionsCore();
            DestroyAndDisposeChildrenInternal();
            OnUnload();
        }
        catch
        {
            // Preserve original initialization exception.
        }
    }

    private void SafeCleanupAfterLoadFailure()
    {
        try
        {
            FlushPendingDestructionsCore();
            DestroyAndDisposeChildrenInternal();
            OnUnload();
        }
        catch
        {
            // Preserve original load exception.
        }
    }

    private void SafeRollbackActivation(SceneLifecycleState previousSteadyState)
    {
        TransitionTo(SceneLifecycleState.Deactivating);
        try
        {
            var rootObjects = GetChildrenSnapshot();
            for (var i = rootObjects.Length - 1; i >= 0; i--)
            {
                var rootObject = rootObjects[i];
                if (ReferenceEquals(rootObject.ParentContainer, this))
                {
                    rootObject.DeactivateSubtreeForDetachInternal();
                }
            }
        }
        catch
        {
        }

        TransitionTo(previousSteadyState);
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

    private readonly record struct PendingDestructionEntry(GameObject? Owner, IGameComponent? Component)
    {
        public static PendingDestructionEntry ForObject(GameObject target) => new(target, null);
        public static PendingDestructionEntry ForComponent(GameObject owner, IGameComponent component) => new(owner, component);
    }
}
