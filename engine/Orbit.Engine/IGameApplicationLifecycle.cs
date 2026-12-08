#nullable enable

namespace Orbit.Engine;

/// <summary>
/// Coordinates platform/MAUI application suspension, resume, window visibility, and termination notifications across active <see cref="IGameHost"/> instances.
/// </summary>
public interface IGameApplicationLifecycle
{
    /// <summary>
    /// Registers an <see cref="IGameHost"/> to receive application lifecycle notifications.
    /// </summary>
    /// <param name="host">The game host to register.</param>
    /// <returns>An <see cref="IDisposable"/> token that unregisters the host when disposed.</returns>
    IDisposable RegisterHost(IGameHost host);

    /// <summary>
    /// Unregisters a previously registered <see cref="IGameHost"/>.
    /// </summary>
    /// <param name="host">The game host to unregister.</param>
    void UnregisterHost(IGameHost host);

    /// <summary>
    /// Notifies all registered hosts that the application is entering background or suspended state.
    /// </summary>
    void NotifySuspending();

    /// <summary>
    /// Notifies all registered hosts that the application has resumed active foreground execution.
    /// </summary>
    void NotifyResumed();

    /// <summary>
    /// Notifies all registered hosts that the host window or presentation surface visibility changed.
    /// </summary>
    /// <param name="isVisible"><see langword="true"/> when visible; <see langword="false"/> when minimized or hidden.</param>
    void NotifyWindowVisibilityChanged(bool isVisible);

    /// <summary>
    /// Notifies all registered hosts that the application is terminating.
    /// </summary>
    void NotifyTerminating();
}

/// <summary>
/// Thread-safe default implementation of <see cref="IGameApplicationLifecycle"/>.
/// </summary>
public sealed class GameApplicationLifecycle : IGameApplicationLifecycle
{
    private readonly object syncLock = new();
    private readonly List<WeakReference<IGameHost>> hosts = [];
    private bool isSuspended;
    private bool isWindowVisible = true;

    /// <summary>
    /// Gets the number of currently tracked live hosts.
    /// </summary>
    public int RegisteredHostCount
    {
        get
        {
            lock (syncLock)
            {
                PruneDeadReferencesLocked();
                return hosts.Count;
            }
        }
    }

    /// <inheritdoc />
    public IDisposable RegisterHost(IGameHost host)
    {
        ArgumentNullException.ThrowIfNull(host);
        bool currentlySuspended;
        bool currentlyVisible;

        lock (syncLock)
        {
            PruneDeadReferencesLocked();
            var alreadyRegistered = false;
            for (var i = 0; i < hosts.Count; i++)
            {
                if (hosts[i].TryGetTarget(out var target) && ReferenceEquals(target, host))
                {
                    alreadyRegistered = true;
                    break;
                }
            }

            if (!alreadyRegistered)
            {
                hosts.Add(new WeakReference<IGameHost>(host));
            }

            currentlySuspended = isSuspended;
            currentlyVisible = isWindowVisible;
        }

        if (!currentlyVisible)
        {
            host.NotifySurfaceAvailabilityChanged(false);
        }

        if (currentlySuspended)
        {
            host.NotifyApplicationSuspended();
        }

        return new RegistrationToken(this, host);
    }

    /// <inheritdoc />
    public void UnregisterHost(IGameHost host)
    {
        if (host is null)
            return;

        lock (syncLock)
        {
            hosts.RemoveAll(reference => !reference.TryGetTarget(out var target) || ReferenceEquals(target, host));
        }
    }

    /// <inheritdoc />
    public void NotifySuspending()
    {
        IGameHost[] snapshot;
        lock (syncLock)
        {
            isSuspended = true;
            snapshot = GetLiveHostsSnapshotLocked();
        }

        for (var i = 0; i < snapshot.Length; i++)
        {
            snapshot[i].NotifyApplicationSuspended();
        }
    }

    /// <inheritdoc />
    public void NotifyResumed()
    {
        IGameHost[] snapshot;
        lock (syncLock)
        {
            isSuspended = false;
            snapshot = GetLiveHostsSnapshotLocked();
        }

        for (var i = 0; i < snapshot.Length; i++)
        {
            snapshot[i].NotifyApplicationResumed();
        }
    }

    /// <inheritdoc />
    public void NotifyWindowVisibilityChanged(bool isVisible)
    {
        IGameHost[] snapshot;
        lock (syncLock)
        {
            isWindowVisible = isVisible;
            snapshot = GetLiveHostsSnapshotLocked();
        }

        for (var i = 0; i < snapshot.Length; i++)
        {
            snapshot[i].NotifySurfaceAvailabilityChanged(isVisible);
            if (!isVisible)
                snapshot[i].NotifyApplicationSuspended();
            else
                snapshot[i].NotifyApplicationResumed();
        }
    }

    /// <inheritdoc />
    public void NotifyTerminating()
    {
        IGameHost[] snapshot;
        lock (syncLock)
        {
            snapshot = GetLiveHostsSnapshotLocked();
        }

        for (var i = 0; i < snapshot.Length; i++)
        {
            snapshot[i].NotifyApplicationTerminating();
        }
    }

    private IGameHost[] GetLiveHostsSnapshotLocked()
    {
        PruneDeadReferencesLocked();
        if (hosts.Count == 0)
            return [];

        var result = new List<IGameHost>(hosts.Count);
        for (var i = 0; i < hosts.Count; i++)
        {
            if (hosts[i].TryGetTarget(out var host))
                result.Add(host);
        }

        return result.ToArray();
    }

    private void PruneDeadReferencesLocked()
    {
        hosts.RemoveAll(static reference => !reference.TryGetTarget(out _));
    }

    private sealed class RegistrationToken(GameApplicationLifecycle owner, IGameHost host) : IDisposable
    {
        private GameApplicationLifecycle? activeOwner = owner;

        public void Dispose()
        {
            var targetOwner = Interlocked.Exchange(ref activeOwner, null);
            targetOwner?.UnregisterHost(host);
        }
    }
}
