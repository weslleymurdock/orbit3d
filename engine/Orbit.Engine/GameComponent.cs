#nullable enable

namespace Orbit.Engine;

/// <summary>
/// Base implementation of <see cref="IGameComponent"/> providing deterministic one-time initialization,
/// enable/disable activation transitions, fixed and variable update hooks, safe deferred destruction, and idempotent disposal.
/// </summary>
public abstract class GameComponent : IGameComponent
{
    private bool isEnabled = true;
    private bool isInitialized;
    private bool isActive;
    private bool isPendingDestruction;
    private bool isDestroyed;
    private bool isDisposed;

    internal long AttachedPassToken { get; set; }
    internal long LastFixedUpdatePassToken { get; set; }
    internal long LastVariableUpdatePassToken { get; set; }

    /// <inheritdoc />
    public IComponentHost? Owner { get; private set; }

    /// <inheritdoc />
    public bool IsEnabled
    {
        get => isEnabled;
        set
        {
            if (isEnabled == value)
                return;

            isEnabled = value;
            if (isPendingDestruction || isDestroyed || isDisposed)
                return;

            if (Owner is IComponentLifecycleOwner lifecycleOwner)
            {
                lifecycleOwner.NotifyComponentEnabledChanged(this);
            }
            else
            {
                RefreshActivationState(ownerEffectivelyActive: Owner?.IsEffectivelyActive == true);
            }
        }
    }

    /// <inheritdoc />
    public bool IsInitialized => isInitialized;

    /// <inheritdoc />
    public bool IsActive => isActive;

    /// <inheritdoc />
    public bool IsPendingDestruction => isPendingDestruction;

    /// <inheritdoc />
    public bool IsDestroyed => isDestroyed;

    /// <inheritdoc />
    public bool IsDisposed => isDisposed;

    /// <inheritdoc />
    public void Destroy()
    {
        if (isDestroyed || isDisposed || isPendingDestruction)
            return;

        isPendingDestruction = true;

        if (Owner is IComponentLifecycleOwner lifecycleOwner)
        {
            lifecycleOwner.RequestComponentDestruction(this);
            return;
        }

        if (Owner is not null)
        {
            Owner.RemoveComponent(this);
        }

        CompleteDestructionInternal();
    }

    /// <inheritdoc />
    public void Dispose()
    {
        if (isDisposed)
            return;

        if (Owner is not null && !isDestroyed)
        {
            Owner.RemoveComponent(this);
        }

        CompleteDestructionInternal();
        GC.SuppressFinalize(this);
    }

    /// <summary>
    /// Invoked immediately when this component is attached to an <see cref="IComponentHost"/>.
    /// </summary>
    protected virtual void OnAttached()
    {
    }

    /// <summary>
    /// Invoked at most once in the component's lifetime when its owner initializes (or upon attachment to an already initialized owner).
    /// </summary>
    protected virtual void OnInitialize()
    {
    }

    /// <summary>
    /// Invoked when the component becomes active (<see cref="IsEnabled"/> is <see langword="true"/> and <see cref="Owner"/> is effectively active).
    /// </summary>
    protected virtual void OnActivated()
    {
    }

    /// <summary>
    /// Invoked when an active component transitions to inactive due to disabling, owner/scene deactivation, removal, or destruction.
    /// </summary>
    protected virtual void OnDeactivated()
    {
    }

    /// <summary>
    /// Advances deterministic fixed-timestep behavior while <see cref="IsActive"/> is <see langword="true"/>.
    /// </summary>
    /// <param name="gameTime">Fixed-step timing snapshot.</param>
    protected virtual void FixedUpdate(GameTime gameTime)
    {
    }

    /// <summary>
    /// Advances variable-timestep behavior while <see cref="IsActive"/> is <see langword="true"/>.
    /// </summary>
    /// <param name="gameTime">Variable-step timing snapshot.</param>
    protected virtual void Update(GameTime gameTime)
    {
    }

    /// <summary>
    /// Invoked when this component is detached from its <see cref="Owner"/>.
    /// <see cref="Owner"/> remains accessible during this callback and is cleared immediately after.
    /// </summary>
    protected virtual void OnDetached()
    {
    }

    /// <summary>
    /// Invoked once when this component is destroyed prior to <see cref="Dispose(bool)"/>.
    /// </summary>
    protected virtual void OnDestroyed()
    {
    }

    /// <summary>
    /// Releases managed and unmanaged resources owned exclusively by this component.
    /// </summary>
    /// <param name="disposing"><see langword="true"/> when called deterministically via <see cref="Dispose()"/> or <see cref="Destroy()"/>.</param>
    protected virtual void Dispose(bool disposing)
    {
    }

    internal void AttachToOwnerInternal(IComponentHost owner, long currentPassToken)
    {
        ArgumentNullException.ThrowIfNull(owner);
        ObjectDisposedException.ThrowIf(isDisposed, this);

        if (isDestroyed || isPendingDestruction)
            throw new InvalidOperationException($"Component '{GetType().Name}' has been destroyed and cannot be attached.");
        if (Owner is not null)
            throw new InvalidOperationException($"Component '{GetType().Name}' is already attached to an owner.");

        ValidateOwnerBeforeAttach(owner);

        Owner = owner;
        AttachedPassToken = currentPassToken;
        OnAttached();
    }

    internal void EnsureInitializedInternal()
    {
        if (isInitialized || isPendingDestruction || isDestroyed || isDisposed)
            return;

        isInitialized = true;
        OnInitialize();
    }

    internal void RefreshActivationState(bool ownerEffectivelyActive)
    {
        var shouldBeActive = ownerEffectivelyActive &&
                             isEnabled &&
                             Owner is not null &&
                             !isPendingDestruction &&
                             !isDestroyed &&
                             !isDisposed;

        if (shouldBeActive)
        {
            EnsureInitializedInternal();
            if (!isActive && !isPendingDestruction && !isDestroyed && !isDisposed && isEnabled && Owner is not null)
            {
                isActive = true;
                OnActivated();
            }
        }
        else if (isActive)
        {
            isActive = false;
            OnDeactivated();
        }
    }

    internal void DetachFromOwnerInternal()
    {
        if (Owner is null)
            return;

        if (isActive)
        {
            isActive = false;
            OnDeactivated();
        }

        try
        {
            OnDetached();
        }
        finally
        {
            Owner = null;
            AttachedPassToken = 0;
        }
    }

    internal void ExecuteFixedUpdateInternal(GameTime gameTime, long passToken)
    {
        if (!CanExecuteUpdate(passToken, isFixedStep: true))
            return;

        LastFixedUpdatePassToken = passToken;
        FixedUpdate(gameTime);
    }

    internal void ExecuteVariableUpdateInternal(GameTime gameTime, long passToken)
    {
        if (!CanExecuteUpdate(passToken, isFixedStep: false))
            return;

        LastVariableUpdatePassToken = passToken;
        Update(gameTime);
    }

    internal void MarkPendingDestructionInternal()
    {
        if (!isDestroyed && !isDisposed)
        {
            isPendingDestruction = true;
        }
    }

    internal void CompleteDestructionInternal()
    {
        if (isDisposed)
            return;

        isPendingDestruction = true;
        if (isActive)
        {
            isActive = false;
            OnDeactivated();
        }

        if (Owner is not null)
        {
            try
            {
                OnDetached();
            }
            finally
            {
                Owner = null;
                AttachedPassToken = 0;
            }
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

    /// <summary>
    /// Validates that <paramref name="owner"/> is compatible with this component before attachment commits.
    /// </summary>
    /// <param name="owner">Candidate component host.</param>
    protected virtual void ValidateOwnerBeforeAttach(IComponentHost owner)
    {
    }

    private bool CanExecuteUpdate(long passToken, bool isFixedStep)
    {
        if (!isActive || !isEnabled || !isInitialized || isPendingDestruction || isDestroyed || isDisposed || Owner is null)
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

/// <summary>
/// Strongly-typed convenience base class for components constrained to a specific <see cref="IComponentHost"/> type
/// (such as <see cref="GameObject"/> in 2D or <c>Node3D</c> in 3D).
/// </summary>
/// <typeparam name="TOwner">Required owner type implementing <see cref="IComponentHost"/>.</typeparam>
public abstract class GameComponent<TOwner> : GameComponent
    where TOwner : class, IComponentHost
{
    /// <summary>
    /// Gets the strongly-typed owner of this component, or <see langword="null"/> when unattached.
    /// </summary>
    public TOwner? TypedOwner => Owner as TOwner;

    /// <inheritdoc />
    protected override void ValidateOwnerBeforeAttach(IComponentHost owner)
    {
        if (owner is not TOwner)
        {
            throw new InvalidOperationException(
                $"Component '{GetType().Name}' requires an owner of type '{typeof(TOwner).Name}', but received '{owner.GetType().Name}'.");
        }
    }
}
