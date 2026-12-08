#nullable enable

namespace Orbit.Engine;

/// <summary>
/// Shared, thread-safe, dimension-neutral scene lifecycle and transition coordinator used by
/// 2D <see cref="GameSceneManager"/> and 3D <c>SceneManager3D</c>.
/// </summary>
/// <typeparam name="TScene">Scene contract implementing <see cref="ISceneLifecycle"/>.</typeparam>
internal sealed class SceneManagerCore<TScene> : IDisposable
    where TScene : class, ISceneLifecycle
{
    private readonly IServiceScopeFactory? serviceScopeFactory;
    private readonly Func<bool> defaultShouldActivate;
    private readonly Action<TScene?>? onCurrentSceneAssigned;
    private readonly object syncLock = new();
    private readonly Dictionary<string, Func<IServiceProvider?, CancellationToken, Task<TScene>>> factoriesByKey =
        new(StringComparer.Ordinal);
    private readonly Dictionary<Type, Func<IServiceProvider?, CancellationToken, Task<TScene>>> factoriesByType = [];
    private readonly Dictionary<TScene, IServiceScope> ownedScopes = new(ReferenceEqualityComparer.Instance);
    private readonly HashSet<TScene> retainedInactiveScenes = new(ReferenceEqualityComparer.Instance);

    private TScene? currentScene;
    private PendingRequest? pendingRequest;
    private Task? inFlightDeferredPumpTask;
    private bool isTransitionInProgress;
    private bool isDisposed;

    public SceneManagerCore(
        IServiceScopeFactory? serviceScopeFactory,
        Func<bool> defaultShouldActivate,
        Action<TScene?>? onCurrentSceneAssigned = null)
    {
        ArgumentNullException.ThrowIfNull(defaultShouldActivate);
        this.serviceScopeFactory = serviceScopeFactory;
        this.defaultShouldActivate = defaultShouldActivate;
        this.onCurrentSceneAssigned = onCurrentSceneAssigned;
    }

    public TScene? CurrentScene
    {
        get
        {
            lock (syncLock)
                return currentScene;
        }
    }

    public bool IsTransitionInProgress
    {
        get
        {
            lock (syncLock)
                return isTransitionInProgress;
        }
    }

    public bool HasPendingTransition
    {
        get
        {
            lock (syncLock)
                return pendingRequest is not null;
        }
    }

    public bool IsDisposed
    {
        get
        {
            lock (syncLock)
                return isDisposed;
        }
    }

    public event EventHandler<SceneChangedEventArgs<TScene>>? SceneChanged;

    public void RegisterScene(string sceneKey, Func<IServiceProvider?, CancellationToken, Task<TScene>> factory)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sceneKey);
        ArgumentNullException.ThrowIfNull(factory);

        lock (syncLock)
        {
            ThrowIfDisposedLocked();
            factoriesByKey[sceneKey] = factory;
        }
    }

    public void RegisterScene(string sceneKey, Func<TScene> factory)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sceneKey);
        ArgumentNullException.ThrowIfNull(factory);

        RegisterScene(sceneKey, (_, ct) =>
        {
            ct.ThrowIfCancellationRequested();
            return Task.FromResult(factory());
        });
    }

    public void RegisterScene<TConcreteScene>(string? sceneKey = null)
        where TConcreteScene : TScene
    {
        RegisterSceneType(typeof(TConcreteScene), sceneKey);
    }

    public void RegisterSceneType(Type sceneType, string? sceneKey = null)
    {
        ArgumentNullException.ThrowIfNull(sceneType);
        if (!typeof(TScene).IsAssignableFrom(sceneType) || sceneType.IsAbstract || sceneType.IsInterface)
        {
            throw new ArgumentException(
                $"Type '{sceneType.FullName}' must be a concrete type assignable to '{typeof(TScene).Name}'.",
                nameof(sceneType));
        }

        Task<TScene> Factory(IServiceProvider? scopedProvider, CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            return Task.FromResult(ResolveFromProviderOrActivator(sceneType, scopedProvider));
        }

        lock (syncLock)
        {
            ThrowIfDisposedLocked();
            factoriesByType[sceneType] = Factory;
            if (!string.IsNullOrWhiteSpace(sceneKey))
            {
                factoriesByKey[sceneKey] = Factory;
            }
            else
            {
                factoriesByKey[sceneType.Name] = Factory;
                if (sceneType.FullName is not null)
                {
                    factoriesByKey[sceneType.FullName] = Factory;
                }
            }
        }
    }

    public Task<TScene> TransitionToKeyAsync(
        string sceneKey,
        SceneTransitionOptions? options = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sceneKey);
        var resolvedOptions = options ?? SceneTransitionOptions.Default;

        return EnqueueOrExecuteAsync(
            ( manager, ct ) => manager.CreateFromRegisteredKeyAsync(sceneKey, ct),
            resolvedOptions,
            cancellationToken);
    }

    public async Task<TConcreteScene> TransitionToTypeAsync<TConcreteScene>(
        SceneTransitionOptions? options = null,
        CancellationToken cancellationToken = default)
        where TConcreteScene : TScene
    {
        var scene = await TransitionToTypeAsync(typeof(TConcreteScene), options, cancellationToken).ConfigureAwait(false);
        return (TConcreteScene)scene;
    }

    public Task<TScene> TransitionToTypeAsync(
        Type sceneType,
        SceneTransitionOptions? options = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(sceneType);
        if (!typeof(TScene).IsAssignableFrom(sceneType))
        {
            throw new ArgumentException($"Type '{sceneType.FullName}' does not implement '{typeof(TScene).Name}'.", nameof(sceneType));
        }

        var resolvedOptions = options ?? SceneTransitionOptions.Default;
        return EnqueueOrExecuteAsync(
            (manager, ct) => manager.CreateFromTypeAsync(sceneType, ct),
            resolvedOptions,
            cancellationToken);
    }

    public Task<TScene> TransitionToInstanceAsync(
        TScene scene,
        SceneTransitionOptions? options = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(scene);
        ObjectDisposedException.ThrowIf(scene.IsDisposed, scene);

        var resolvedOptions = options ?? SceneTransitionOptions.Default;
        return EnqueueOrExecuteAsync(
            (_, ct) =>
            {
                ct.ThrowIfCancellationRequested();
                return Task.FromResult((Scene: scene, Scope: (IServiceScope?)null, IsNewlyCreated: false));
            },
            resolvedOptions,
            cancellationToken);
    }

    public void RequestTransitionByKey(string sceneKey, bool unloadPreviousScene = true)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sceneKey);
        QueueFireAndForgetDeferred(
            (manager, ct) => manager.CreateFromRegisteredKeyAsync(sceneKey, ct),
            new SceneTransitionOptions
            {
                Mode = SceneTransitionMode.Deferred,
                UnloadPreviousScene = unloadPreviousScene
            });
    }

    public void RequestTransitionByType(Type sceneType, bool unloadPreviousScene = true)
    {
        ArgumentNullException.ThrowIfNull(sceneType);
        if (!typeof(TScene).IsAssignableFrom(sceneType))
        {
            throw new ArgumentException($"Type '{sceneType.FullName}' does not implement '{typeof(TScene).Name}'.", nameof(sceneType));
        }

        QueueFireAndForgetDeferred(
            (manager, ct) => manager.CreateFromTypeAsync(sceneType, ct),
            new SceneTransitionOptions
            {
                Mode = SceneTransitionMode.Deferred,
                UnloadPreviousScene = unloadPreviousScene
            });
    }

    public void RequestTransitionToInstance(TScene scene, bool unloadPreviousScene = true)
    {
        ArgumentNullException.ThrowIfNull(scene);
        ObjectDisposedException.ThrowIf(scene.IsDisposed, scene);

        QueueFireAndForgetDeferred(
            (_, ct) =>
            {
                ct.ThrowIfCancellationRequested();
                return Task.FromResult((Scene: scene, Scope: (IServiceScope?)null, IsNewlyCreated: false));
            },
            new SceneTransitionOptions
            {
                Mode = SceneTransitionMode.Deferred,
                UnloadPreviousScene = unloadPreviousScene
            });
    }

    public async Task<bool> ExecutePendingTransitionsAsync(CancellationToken cancellationToken = default)
    {
        PendingRequest? requestToRun;
        lock (syncLock)
        {
            ThrowIfDisposedLocked();
            if (isTransitionInProgress || pendingRequest is null)
                return false;

            requestToRun = pendingRequest;
            pendingRequest = null;
            isTransitionInProgress = true;
        }

        requestToRun.DisposeRegistration();

        using var linkedCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, requestToRun.CancellationToken);
        try
        {
            var committed = await ExecuteCoreTransitionLockedEnteredAsync(
                requestToRun.Resolver,
                requestToRun.Options,
                linkedCts.Token).ConfigureAwait(false);
            requestToRun.CompletionSource.TrySetResult(committed);
            return true;
        }
        catch (OperationCanceledException oce)
        {
            requestToRun.CompletionSource.TrySetCanceled(oce.CancellationToken);
            if (!requestToRun.IsFireAndForget || cancellationToken.IsCancellationRequested)
                throw;

            return false;
        }
        catch (Exception ex)
        {
            requestToRun.CompletionSource.TrySetException(ex);
            if (!requestToRun.IsFireAndForget)
                throw;

            throw;
        }
        finally
        {
            lock (syncLock)
            {
                isTransitionInProgress = false;
            }
        }
    }

    public void PumpPendingTransitionsFromStep()
    {
        lock (syncLock)
        {
            if (isDisposed || isTransitionInProgress || pendingRequest is null)
                return;
            if (inFlightDeferredPumpTask is { IsCompleted: false })
                return;
        }

        var pumpTask = ExecutePendingTransitionsAsync(CancellationToken.None);
        if (!pumpTask.IsCompleted)
        {
            lock (syncLock)
            {
                inFlightDeferredPumpTask = pumpTask;
            }
        }
        else
        {
            // Surface synchronous transition exceptions deterministically during Step().
            pumpTask.GetAwaiter().GetResult();
        }
    }

    public void CommitSceneSynchronously(
        TScene? scene,
        IServiceScope? scope,
        bool activateIncoming,
        bool unloadPrevious = true)
    {
        TScene? previousScene;
        IServiceScope? previousScope = null;

        lock (syncLock)
        {
            ThrowIfDisposedLocked();
            if (isTransitionInProgress)
                throw new InvalidOperationException("Cannot replace scene synchronously while a transition is in progress.");

            if (ReferenceEquals(currentScene, scene))
            {
                scope?.Dispose();
                if (scene is not null && activateIncoming && scene.LifecycleState is SceneLifecycleState.Loaded or SceneLifecycleState.Inactive)
                {
                    scene.Activate();
                }

                return;
            }

            CancelPendingLocked();
            isTransitionInProgress = true;
            previousScene = currentScene;
        }

        try
        {
            if (scene is not null)
            {
                if (scene.LifecycleState == SceneLifecycleState.Created)
                    scene.Initialize();
                if (scene.LifecycleState == SceneLifecycleState.Initialized)
                    scene.LoadAsync(CancellationToken.None).GetAwaiter().GetResult();
            }
        }
        catch
        {
            SafeCleanupFailedCandidate(scene, scope);
            lock (syncLock)
            {
                isTransitionInProgress = false;
            }

            throw;
        }

        try
        {
            if (previousScene is not null && previousScene.LifecycleState == SceneLifecycleState.Active)
            {
                previousScene.Deactivate();
            }

            lock (syncLock)
            {
                currentScene = scene;
                if (scene is not null)
                {
                    retainedInactiveScenes.Remove(scene);
                    if (scope is not null)
                        ownedScopes[scene] = scope;
                }

                if (previousScene is not null)
                {
                    if (unloadPrevious)
                    {
                        retainedInactiveScenes.Remove(previousScene);
                        if (ownedScopes.Remove(previousScene, out var removedScope))
                            previousScope = removedScope;
                    }
                    else
                    {
                        retainedInactiveScenes.Add(previousScene);
                    }
                }
            }

            onCurrentSceneAssigned?.Invoke(scene);

            if (scene is not null && activateIncoming && scene.LifecycleState is SceneLifecycleState.Loaded or SceneLifecycleState.Inactive)
            {
                scene.Activate();
            }

            if (previousScene is not null && unloadPrevious)
            {
                SafeUnloadAndDisposeScene(previousScene, previousScope);
            }
        }
        finally
        {
            lock (syncLock)
            {
                isTransitionInProgress = false;
            }
        }

        SceneChanged?.Invoke(this, new SceneChangedEventArgs<TScene>(previousScene, scene));
    }

    public void ActivateCurrentScene()
    {
        TScene? scene;
        lock (syncLock)
        {
            ThrowIfDisposedLocked();
            scene = currentScene;
        }

        if (scene is null)
            throw new InvalidOperationException("No current scene is loaded to activate.");

        scene.Activate();
    }

    public void DeactivateCurrentScene()
    {
        TScene? scene;
        lock (syncLock)
        {
            ThrowIfDisposedLocked();
            scene = currentScene;
        }

        if (scene is null)
            return;

        if (scene.LifecycleState == SceneLifecycleState.Active)
        {
            scene.Deactivate();
        }
    }

    public void UnloadCurrentScene()
    {
        CommitSceneSynchronously(scene: null, scope: null, activateIncoming: false, unloadPrevious: true);
    }

    public void Dispose()
    {
        TScene? activeCurrent;
        List<(TScene Scene, IServiceScope? Scope)> scenesToDispose = [];

        lock (syncLock)
        {
            if (isDisposed)
                return;

            isDisposed = true;
            CancelPendingLocked();

            activeCurrent = currentScene;
            currentScene = null;

            if (activeCurrent is not null)
            {
                ownedScopes.Remove(activeCurrent, out var activeScope);
                retainedInactiveScenes.Remove(activeCurrent);
                scenesToDispose.Add((activeCurrent, activeScope));
            }

            foreach (var retained in retainedInactiveScenes)
            {
                ownedScopes.Remove(retained, out var retainedScope);
                scenesToDispose.Add((retained, retainedScope));
            }

            retainedInactiveScenes.Clear();

            foreach (var orphanPair in ownedScopes)
            {
                scenesToDispose.Add((orphanPair.Key, orphanPair.Value));
            }

            ownedScopes.Clear();
            factoriesByKey.Clear();
            factoriesByType.Clear();
        }

        try
        {
            onCurrentSceneAssigned?.Invoke(null);
        }
        catch
        {
        }

        for (var i = 0; i < scenesToDispose.Count; i++)
        {
            var (scene, scope) = scenesToDispose[i];
            SafeUnloadAndDisposeScene(scene, scope);
        }
    }

    private Task<TScene> EnqueueOrExecuteAsync(
        Func<SceneManagerCore<TScene>, CancellationToken, Task<(TScene Scene, IServiceScope? Scope, bool IsNewlyCreated)>> resolver,
        SceneTransitionOptions options,
        CancellationToken cancellationToken)
    {
        if (options.Mode == SceneTransitionMode.Deferred)
        {
            return EnqueueDeferredInternal(resolver, options, isFireAndForget: false, cancellationToken);
        }

        lock (syncLock)
        {
            ThrowIfDisposedLocked();
            if (isTransitionInProgress)
            {
                throw new InvalidOperationException("A scene transition is already in progress.");
            }

            CancelPendingLocked();
            isTransitionInProgress = true;
        }

        return ExecuteImmediateTransitionEnteredAsync(resolver, options, cancellationToken);
    }

    private async Task<TScene> ExecuteImmediateTransitionEnteredAsync(
        Func<SceneManagerCore<TScene>, CancellationToken, Task<(TScene Scene, IServiceScope? Scope, bool IsNewlyCreated)>> resolver,
        SceneTransitionOptions options,
        CancellationToken cancellationToken)
    {
        try
        {
            return await ExecuteCoreTransitionLockedEnteredAsync(resolver, options, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            lock (syncLock)
            {
                isTransitionInProgress = false;
            }
        }
    }

    private void QueueFireAndForgetDeferred(
        Func<SceneManagerCore<TScene>, CancellationToken, Task<(TScene Scene, IServiceScope? Scope, bool IsNewlyCreated)>> resolver,
        SceneTransitionOptions options)
    {
        _ = EnqueueDeferredInternal(resolver, options, isFireAndForget: true, CancellationToken.None);
    }

    private Task<TScene> EnqueueDeferredInternal(
        Func<SceneManagerCore<TScene>, CancellationToken, Task<(TScene Scene, IServiceScope? Scope, bool IsNewlyCreated)>> resolver,
        SceneTransitionOptions options,
        bool isFireAndForget,
        CancellationToken cancellationToken)
    {
        lock (syncLock)
        {
            ThrowIfDisposedLocked();
            cancellationToken.ThrowIfCancellationRequested();

            CancelPendingLocked();

            var request = new PendingRequest(resolver, options, isFireAndForget, cancellationToken);
            pendingRequest = request;

            if (cancellationToken.CanBeCanceled)
            {
                request.AttachCancellation(() => CancelSpecificPendingRequest(request, cancellationToken));
            }

            return request.CompletionSource.Task;
        }
    }

    private async Task<TScene> ExecuteCoreTransitionLockedEnteredAsync(
        Func<SceneManagerCore<TScene>, CancellationToken, Task<(TScene Scene, IServiceScope? Scope, bool IsNewlyCreated)>> resolver,
        SceneTransitionOptions options,
        CancellationToken cancellationToken)
    {
        TScene? candidateScene = null;
        IServiceScope? candidateScope = null;

        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            var resolved = await resolver(this, cancellationToken).ConfigureAwait(false);
            candidateScene = resolved.Scene ?? throw new InvalidOperationException("Scene factory returned null.");
            candidateScope = resolved.Scope;

            ObjectDisposedException.ThrowIf(candidateScene.IsDisposed, candidateScene);

            lock (syncLock)
            {
                ThrowIfDisposedLocked();
                if (ReferenceEquals(candidateScene, currentScene))
                {
                    throw new InvalidOperationException($"Scene '{candidateScene.Name}' is already the current scene.");
                }
            }

            cancellationToken.ThrowIfCancellationRequested();
            if (candidateScene.LifecycleState == SceneLifecycleState.Created)
            {
                candidateScene.Initialize();
            }

            cancellationToken.ThrowIfCancellationRequested();
            if (candidateScene.LifecycleState == SceneLifecycleState.Initialized)
            {
                await candidateScene.LoadAsync(cancellationToken).ConfigureAwait(false);
            }

            cancellationToken.ThrowIfCancellationRequested();
        }
        catch
        {
            SafeCleanupFailedCandidate(candidateScene, candidateScope);
            throw;
        }

        TScene? previousScene;
        IServiceScope? previousScope = null;
        bool shouldActivate;

        lock (syncLock)
        {
            if (isDisposed)
            {
                SafeCleanupFailedCandidate(candidateScene, candidateScope);
                throw new ObjectDisposedException(nameof(SceneManagerCore<TScene>));
            }

            previousScene = currentScene;
            shouldActivate = options.ActivateIncomingScene ?? defaultShouldActivate();
        }

        if (previousScene is not null && previousScene.LifecycleState == SceneLifecycleState.Active)
        {
            previousScene.Deactivate();
        }

        lock (syncLock)
        {
            currentScene = candidateScene;
            retainedInactiveScenes.Remove(candidateScene);
            if (candidateScope is not null)
            {
                ownedScopes[candidateScene] = candidateScope;
            }

            if (previousScene is not null)
            {
                if (options.UnloadPreviousScene)
                {
                    retainedInactiveScenes.Remove(previousScene);
                    if (ownedScopes.Remove(previousScene, out var removedScope))
                    {
                        previousScope = removedScope;
                    }
                }
                else
                {
                    retainedInactiveScenes.Add(previousScene);
                }
            }
        }

        onCurrentSceneAssigned?.Invoke(candidateScene);

        if (shouldActivate && candidateScene.LifecycleState is SceneLifecycleState.Loaded or SceneLifecycleState.Inactive)
        {
            candidateScene.Activate();
        }

        if (previousScene is not null && options.UnloadPreviousScene)
        {
            SafeUnloadAndDisposeScene(previousScene, previousScope);
        }

        SceneChanged?.Invoke(this, new SceneChangedEventArgs<TScene>(previousScene, candidateScene));
        return candidateScene;
    }

    private async Task<(TScene Scene, IServiceScope? Scope, bool IsNewlyCreated)> CreateFromRegisteredKeyAsync(
        string sceneKey,
        CancellationToken cancellationToken)
    {
        Func<IServiceProvider?, CancellationToken, Task<TScene>> factory;
        lock (syncLock)
        {
            ThrowIfDisposedLocked();
            if (!factoriesByKey.TryGetValue(sceneKey, out factory!))
            {
                throw new KeyNotFoundException($"No scene is registered with key '{sceneKey}'.");
            }
        }

        IServiceScope? scope = serviceScopeFactory?.CreateScope();
        try
        {
            var scene = await factory(scope?.ServiceProvider, cancellationToken).ConfigureAwait(false);
            if (scene is null)
            {
                scope?.Dispose();
                throw new InvalidOperationException($"Registered scene factory for key '{sceneKey}' returned null.");
            }

            return (scene, scope, true);
        }
        catch
        {
            scope?.Dispose();
            throw;
        }
    }

    private async Task<(TScene Scene, IServiceScope? Scope, bool IsNewlyCreated)> CreateFromTypeAsync(
        Type sceneType,
        CancellationToken cancellationToken)
    {
        Func<IServiceProvider?, CancellationToken, Task<TScene>>? registeredFactory;
        lock (syncLock)
        {
            ThrowIfDisposedLocked();
            factoriesByType.TryGetValue(sceneType, out registeredFactory);
        }

        IServiceScope? scope = serviceScopeFactory?.CreateScope();
        try
        {
            TScene scene;
            if (registeredFactory is not null)
            {
                scene = await registeredFactory(scope?.ServiceProvider, cancellationToken).ConfigureAwait(false);
            }
            else
            {
                cancellationToken.ThrowIfCancellationRequested();
                scene = ResolveFromProviderOrActivator(sceneType, scope?.ServiceProvider);
            }

            if (scene is null)
            {
                scope?.Dispose();
                throw new InvalidOperationException($"Scene resolution for type '{sceneType.FullName}' returned null.");
            }

            return (scene, scope, true);
        }
        catch
        {
            scope?.Dispose();
            throw;
        }
    }

    private static TScene ResolveFromProviderOrActivator(Type sceneType, IServiceProvider? serviceProvider)
    {
        if (serviceProvider is not null)
        {
            return (TScene)serviceProvider.GetRequiredService(sceneType);
        }

        var created = Activator.CreateInstance(sceneType)
            ?? throw new InvalidOperationException(
                $"Could not construct scene '{sceneType.FullName}'. Register a scene factory or configure an IServiceScopeFactory.");
        return (TScene)created;
    }

    private void CancelSpecificPendingRequest(PendingRequest target, CancellationToken token)
    {
        var cancelled = false;
        lock (syncLock)
        {
            if (ReferenceEquals(pendingRequest, target))
            {
                pendingRequest = null;
                cancelled = true;
            }
        }

        if (cancelled)
        {
            target.DisposeRegistration();
            target.CompletionSource.TrySetCanceled(token);
        }
    }

    private void CancelPendingLocked()
    {
        var existing = pendingRequest;
        pendingRequest = null;
        if (existing is not null)
        {
            existing.DisposeRegistration();
            existing.CompletionSource.TrySetCanceled();
        }
    }

    private void SafeCleanupFailedCandidate(TScene? candidateScene, IServiceScope? candidateScope)
    {
        if (candidateScene is not null)
        {
            bool isRetainedOrCurrent;
            lock (syncLock)
            {
                isRetainedOrCurrent = ReferenceEquals(candidateScene, currentScene) || retainedInactiveScenes.Contains(candidateScene);
            }

            if (!isRetainedOrCurrent)
            {
                try
                {
                    if (candidateScene.LifecycleState == SceneLifecycleState.Active)
                        candidateScene.Deactivate();
                    if (candidateScene.LifecycleState is SceneLifecycleState.Loaded or SceneLifecycleState.Inactive)
                        candidateScene.Unload();
                    if (!candidateScene.IsDisposed)
                        candidateScene.Dispose();
                }
                catch
                {
                }
            }
        }

        try
        {
            candidateScope?.Dispose();
        }
        catch
        {
        }
    }

    private static void SafeUnloadAndDisposeScene(TScene scene, IServiceScope? scope)
    {
        try
        {
            if (scene.LifecycleState == SceneLifecycleState.Active)
                scene.Deactivate();
            if (scene.LifecycleState is SceneLifecycleState.Loaded or SceneLifecycleState.Inactive)
                scene.Unload();
            if (!scene.IsDisposed)
                scene.Dispose();
        }
        finally
        {
            scope?.Dispose();
        }
    }

    private void ThrowIfDisposedLocked()
    {
        ObjectDisposedException.ThrowIf(isDisposed, this);
    }

    private sealed class PendingRequest
    {
        private CancellationTokenRegistration registration;

        public PendingRequest(
            Func<SceneManagerCore<TScene>, CancellationToken, Task<(TScene Scene, IServiceScope? Scope, bool IsNewlyCreated)>> resolver,
            SceneTransitionOptions options,
            bool isFireAndForget,
            CancellationToken cancellationToken)
        {
            Resolver = resolver;
            Options = options;
            IsFireAndForget = isFireAndForget;
            CancellationToken = cancellationToken;
            CompletionSource = new TaskCompletionSource<TScene>(TaskCreationOptions.RunContinuationsAsynchronously);
        }

        public Func<SceneManagerCore<TScene>, CancellationToken, Task<(TScene Scene, IServiceScope? Scope, bool IsNewlyCreated)>> Resolver { get; }
        public SceneTransitionOptions Options { get; }
        public bool IsFireAndForget { get; }
        public CancellationToken CancellationToken { get; }
        public TaskCompletionSource<TScene> CompletionSource { get; }

        public void AttachCancellation(Action callback)
        {
            registration = CancellationToken.Register(callback);
        }

        public void DisposeRegistration()
        {
            registration.Dispose();
        }
    }
}
