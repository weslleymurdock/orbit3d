#nullable enable

namespace Orbit.Engine;

/// <summary>
/// Configures update timing, fixed-timestep accumulation, catch-up bounds, frame pacing, and lifecycle behavior for a <see cref="GameHost"/>.
/// </summary>
public sealed record GameRuntimeOptions
{
    /// <summary>
    /// Default 60 Hz fixed timestep (16,666,667 nanoseconds / 166,666 ticks).
    /// </summary>
    public static readonly TimeSpan DefaultFixedTimeStep = TimeSpan.FromTicks(TimeSpan.TicksPerSecond / 60);

    /// <summary>
    /// Default 60 Hz target gameplay update interval.
    /// </summary>
    public static readonly TimeSpan DefaultTargetFrameTime = TimeSpan.FromTicks(TimeSpan.TicksPerSecond / 60);

    /// <summary>
    /// Default maximum elapsed frame delta (250 milliseconds) used to clamp long interruptions.
    /// </summary>
    public static readonly TimeSpan DefaultMaxElapsedTime = TimeSpan.FromMilliseconds(250);

    /// <summary>
    /// Gets the fixed simulation timestep duration. Must be greater than <see cref="TimeSpan.Zero"/>.
    /// </summary>
    public TimeSpan FixedTimeStep { get; init; } = DefaultFixedTimeStep;

    /// <summary>
    /// Gets the target interval between scheduled gameplay update ticks, or <see langword="null"/> when uncapped or externally driven.
    /// </summary>
    public TimeSpan? TargetFrameTime { get; init; } = DefaultTargetFrameTime;

    /// <summary>
    /// Gets the maximum raw elapsed time accepted by a single update step before clamping.
    /// </summary>
    public TimeSpan MaxElapsedTime { get; init; } = DefaultMaxElapsedTime;

    /// <summary>
    /// Gets the maximum number of fixed-timestep updates executed during a single frame before dropping excess accumulated time.
    /// </summary>
    public int MaxFixedUpdatesPerFrame { get; init; } = 5;

    /// <summary>
    /// Gets a value indicating whether fixed-timestep accumulation and <see cref="Game.FixedUpdate"/> callbacks are enabled.
    /// </summary>
    public bool IsFixedUpdateEnabled { get; init; } = true;

    /// <summary>
    /// Gets a value indicating whether application suspension automatically pauses a running game and resumes it when the application returns.
    /// </summary>
    public bool PauseOnApplicationSuspension { get; init; } = true;

    /// <summary>
    /// Gets a value indicating whether <see cref="IGameHost.Render"/> continues executing while the host is in <see cref="GameLifecycleState.Paused"/>.
    /// </summary>
    public bool RenderWhenPaused { get; init; } = true;

    /// <summary>
    /// Gets a value indicating whether scheduled update ticks automatically trigger <see cref="IGameHost.Render"/> after <see cref="IGameHost.Step"/>.
    /// Enable this for hosts whose presentation is driven by redraw invalidation (such as 2D <see cref="GameSceneView"/>) rather than an independent native render loop.
    /// </summary>
    public bool RenderOnScheduledTick { get; init; }

    /// <summary>
    /// Validates all configured options and throws an <see cref="ArgumentOutOfRangeException"/> if any setting is invalid.
    /// </summary>
    public void Validate()
    {
        if (FixedTimeStep <= TimeSpan.Zero)
            throw new ArgumentOutOfRangeException(nameof(FixedTimeStep), "FixedTimeStep must be greater than zero.");
        if (MaxElapsedTime <= TimeSpan.Zero)
            throw new ArgumentOutOfRangeException(nameof(MaxElapsedTime), "MaxElapsedTime must be greater than zero.");
        if (IsFixedUpdateEnabled && MaxElapsedTime < FixedTimeStep)
            throw new ArgumentOutOfRangeException(nameof(MaxElapsedTime), "MaxElapsedTime must be greater than or equal to FixedTimeStep when fixed updates are enabled.");
        if (MaxFixedUpdatesPerFrame < 1)
            throw new ArgumentOutOfRangeException(nameof(MaxFixedUpdatesPerFrame), "MaxFixedUpdatesPerFrame must be at least 1.");
        if (TargetFrameTime is { } target && target < TimeSpan.Zero)
            throw new ArgumentOutOfRangeException(nameof(TargetFrameTime), "TargetFrameTime cannot be negative.");
    }
}
