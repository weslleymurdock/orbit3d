#nullable enable

namespace Orbit.Engine;

/// <summary>
/// Schedules periodic gameplay update callbacks for an <see cref="IGameHost"/> without coupling timing logic to a specific UI framework or graphics backend.
/// </summary>
public interface IGameUpdateScheduler : IDisposable
{
    /// <summary>
    /// Gets a value indicating whether the scheduler is currently active.
    /// </summary>
    bool IsRunning { get; }

    /// <summary>
    /// Starts scheduling <paramref name="tickCallback"/> at the requested <paramref name="interval"/>.
    /// Calling <see cref="Start"/> while already running must not create duplicate active loops.
    /// </summary>
    /// <param name="interval">Target interval between ticks.</param>
    /// <param name="tickCallback">Callback invoked on each scheduled tick.</param>
    void Start(TimeSpan interval, Action tickCallback);

    /// <summary>
    /// Stops scheduling further callbacks. Safe to call repeatedly.
    /// </summary>
    void Stop();
}

/// <summary>
/// Deterministic, manually driven <see cref="IGameUpdateScheduler"/> for unit tests and externally pumped hosts.
/// </summary>
public sealed class ManualGameUpdateScheduler : IGameUpdateScheduler
{
    private readonly object syncLock = new();
    private Action? callback;
    private bool disposed;

    /// <summary>
    /// Gets the number of times <see cref="Start"/> transitioned the scheduler from stopped to running.
    /// </summary>
    public int ActivationCount { get; private set; }

    /// <summary>
    /// Gets the most recently configured scheduling interval.
    /// </summary>
    public TimeSpan Interval { get; private set; }

    /// <inheritdoc />
    public bool IsRunning { get; private set; }

    /// <inheritdoc />
    public void Start(TimeSpan interval, Action tickCallback)
    {
        ArgumentNullException.ThrowIfNull(tickCallback);
        if (interval < TimeSpan.Zero)
            throw new ArgumentOutOfRangeException(nameof(interval));

        lock (syncLock)
        {
            ObjectDisposedException.ThrowIf(disposed, this);
            if (IsRunning)
                return;

            Interval = interval;
            callback = tickCallback;
            IsRunning = true;
            ActivationCount++;
        }
    }

    /// <inheritdoc />
    public void Stop()
    {
        lock (syncLock)
        {
            IsRunning = false;
            callback = null;
        }
    }

    /// <summary>
    /// Executes one scheduled tick if the scheduler is currently running.
    /// </summary>
    /// <returns><see langword="true"/> if the scheduler was active and invoked its callback; otherwise <see langword="false"/>.</returns>
    public bool TriggerTick()
    {
        Action? activeCallback;
        lock (syncLock)
        {
            if (disposed || !IsRunning || callback is null)
                return false;

            activeCallback = callback;
        }

        activeCallback();
        return true;
    }

    /// <inheritdoc />
    public void Dispose()
    {
        lock (syncLock)
        {
            if (disposed)
                return;

            disposed = true;
            IsRunning = false;
            callback = null;
        }
    }
}

/// <summary>
/// Schedules gameplay update ticks on a MAUI <see cref="IDispatcher"/> using a single reusable <see cref="IDispatcherTimer"/> without per-frame allocations.
/// </summary>
public sealed class DispatcherGameUpdateScheduler : IGameUpdateScheduler
{
    private static readonly TimeSpan MinimumInterval = TimeSpan.FromMilliseconds(1);
    private readonly IDispatcher dispatcher;
    private readonly EventHandler timerTickHandler;
    private readonly object syncLock = new();
    private IDispatcherTimer? timer;
    private Action? callback;
    private bool disposed;
    private volatile bool isRunning;

    /// <summary>
    /// Initializes a new instance of the <see cref="DispatcherGameUpdateScheduler"/> class.
    /// </summary>
    /// <param name="dispatcher">The MAUI dispatcher that owns the timer callbacks.</param>
    public DispatcherGameUpdateScheduler(IDispatcher dispatcher)
    {
        ArgumentNullException.ThrowIfNull(dispatcher);
        this.dispatcher = dispatcher;
        timerTickHandler = OnTimerTick;
    }

    /// <inheritdoc />
    public bool IsRunning => isRunning;

    /// <inheritdoc />
    public void Start(TimeSpan interval, Action tickCallback)
    {
        ArgumentNullException.ThrowIfNull(tickCallback);
        if (interval < TimeSpan.Zero)
            throw new ArgumentOutOfRangeException(nameof(interval));

        var effectiveInterval = interval > MinimumInterval ? interval : MinimumInterval;
        lock (syncLock)
        {
            ObjectDisposedException.ThrowIf(disposed, this);
            if (isRunning)
                return;

            callback = tickCallback;
            isRunning = true;
            StartTimerOnDispatcher(effectiveInterval);
        }
    }

    /// <inheritdoc />
    public void Stop()
    {
        IDispatcherTimer? activeTimer;
        lock (syncLock)
        {
            if (!isRunning && timer is null)
                return;

            isRunning = false;
            callback = null;
            activeTimer = timer;
            timer = null;
        }

        if (activeTimer is not null)
            StopTimerOnDispatcher(activeTimer);
    }

    /// <inheritdoc />
    public void Dispose()
    {
        IDispatcherTimer? activeTimer;
        lock (syncLock)
        {
            if (disposed)
                return;

            disposed = true;
            isRunning = false;
            callback = null;
            activeTimer = timer;
            timer = null;
        }

        if (activeTimer is not null)
            StopTimerOnDispatcher(activeTimer);
    }

    private void StartTimerOnDispatcher(TimeSpan effectiveInterval)
    {
        if (dispatcher.IsDispatchRequired)
        {
            dispatcher.Dispatch(() => CreateAndStartTimer(effectiveInterval));
            return;
        }

        CreateAndStartTimer(effectiveInterval);
    }

    private void CreateAndStartTimer(TimeSpan effectiveInterval)
    {
        lock (syncLock)
        {
            if (disposed || !isRunning || timer is not null)
                return;

            var created = dispatcher.CreateTimer();
            created.IsRepeating = true;
            created.Interval = effectiveInterval;
            created.Tick += timerTickHandler;
            timer = created;
            created.Start();
        }
    }

    private void StopTimerOnDispatcher(IDispatcherTimer activeTimer)
    {
        if (dispatcher.IsDispatchRequired)
        {
            dispatcher.Dispatch(() =>
            {
                activeTimer.Tick -= timerTickHandler;
                activeTimer.Stop();
            });
            return;
        }

        activeTimer.Tick -= timerTickHandler;
        activeTimer.Stop();
    }

    private void OnTimerTick(object? sender, EventArgs e)
    {
        var activeCallback = callback;
        if (!isRunning || disposed || activeCallback is null)
            return;

        activeCallback();
    }
}

/// <summary>
/// Schedules gameplay update ticks asynchronously using <see cref="PeriodicTimer"/> without busy-waiting when no UI dispatcher is present.
/// </summary>
public sealed class PeriodicTimerGameUpdateScheduler : IGameUpdateScheduler
{
    private static readonly TimeSpan MinimumInterval = TimeSpan.FromMilliseconds(1);
    private readonly object syncLock = new();
    private CancellationTokenSource? loopCts;
    private PeriodicTimer? periodicTimer;
    private Task? loopTask;
    private bool disposed;
    private volatile bool isRunning;

    /// <inheritdoc />
    public bool IsRunning => isRunning;

    /// <inheritdoc />
    public void Start(TimeSpan interval, Action tickCallback)
    {
        ArgumentNullException.ThrowIfNull(tickCallback);
        if (interval < TimeSpan.Zero)
            throw new ArgumentOutOfRangeException(nameof(interval));

        var effectiveInterval = interval > MinimumInterval ? interval : MinimumInterval;
        lock (syncLock)
        {
            ObjectDisposedException.ThrowIf(disposed, this);
            if (isRunning)
                return;

            var cts = new CancellationTokenSource();
            var timer = new PeriodicTimer(effectiveInterval);
            loopCts = cts;
            periodicTimer = timer;
            isRunning = true;
            loopTask = RunLoopAsync(timer, tickCallback, cts.Token);
        }
    }

    /// <inheritdoc />
    public void Stop()
    {
        StopCore(waitForCompletion: true);
    }

    /// <inheritdoc />
    public void Dispose()
    {
        lock (syncLock)
        {
            if (disposed)
                return;

            disposed = true;
        }

        StopCore(waitForCompletion: true);
    }

    private void StopCore(bool waitForCompletion)
    {
        CancellationTokenSource? cts;
        PeriodicTimer? timer;
        Task? activeLoop;
        lock (syncLock)
        {
            isRunning = false;
            cts = loopCts;
            timer = periodicTimer;
            activeLoop = loopTask;
            loopCts = null;
            periodicTimer = null;
            loopTask = null;
        }

        try
        {
            cts?.Cancel();
            timer?.Dispose();
            if (waitForCompletion && activeLoop is not null && !activeLoop.IsCompleted)
            {
                activeLoop.Wait(TimeSpan.FromSeconds(2));
            }
        }
        catch (AggregateException)
        {
        }
        finally
        {
            cts?.Dispose();
        }
    }

    private async Task RunLoopAsync(PeriodicTimer timer, Action tickCallback, CancellationToken cancellationToken)
    {
        try
        {
            while (await timer.WaitForNextTickAsync(cancellationToken).ConfigureAwait(false))
            {
                if (!isRunning || cancellationToken.IsCancellationRequested)
                    break;

                tickCallback();
            }
        }
        catch (OperationCanceledException)
        {
        }
        catch (ObjectDisposedException)
        {
        }
    }
}
