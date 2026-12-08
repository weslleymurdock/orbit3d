#nullable enable

namespace Orbit.Engine;

/// <summary>
/// Represents a backend-neutral snapshot of game timing values for a single update or render callback.
/// </summary>
public readonly record struct GameTime
{
    /// <summary>
    /// Initializes a new instance of the <see cref="GameTime"/> struct.
    /// </summary>
    /// <param name="totalGameTime">Total active gameplay time elapsed since the game started, excluding paused or suspended intervals.</param>
    /// <param name="elapsedGameTime">Gameplay time elapsed for the current step.</param>
    /// <param name="isFixedTimeStep">Whether this snapshot corresponds to a fixed-timestep update.</param>
    /// <param name="isRunningSlowly">Whether the runtime clamped a long frame or reached the fixed-update catch-up limit during the current frame.</param>
    /// <param name="frameCount">Monotonically increasing variable-update frame count.</param>
    /// <param name="fixedUpdateCount">Monotonically increasing fixed-update step count.</param>
    /// <param name="alpha">Normalized fixed-step interpolation remainder in the range [0, 1].</param>
    public GameTime(
        TimeSpan totalGameTime,
        TimeSpan elapsedGameTime,
        bool isFixedTimeStep = false,
        bool isRunningSlowly = false,
        long frameCount = 0,
        long fixedUpdateCount = 0,
        float alpha = 0f)
    {
        if (totalGameTime < TimeSpan.Zero)
            throw new ArgumentOutOfRangeException(nameof(totalGameTime), "Total game time cannot be negative.");
        if (elapsedGameTime < TimeSpan.Zero)
            throw new ArgumentOutOfRangeException(nameof(elapsedGameTime), "Elapsed game time cannot be negative.");
        if (frameCount < 0)
            throw new ArgumentOutOfRangeException(nameof(frameCount), "Frame count cannot be negative.");
        if (fixedUpdateCount < 0)
            throw new ArgumentOutOfRangeException(nameof(fixedUpdateCount), "Fixed update count cannot be negative.");
        if (!float.IsFinite(alpha))
            throw new ArgumentOutOfRangeException(nameof(alpha), "Interpolation factor must be finite.");

        TotalGameTime = totalGameTime;
        ElapsedGameTime = elapsedGameTime;
        IsFixedTimeStep = isFixedTimeStep;
        IsRunningSlowly = isRunningSlowly;
        FrameCount = frameCount;
        FixedUpdateCount = fixedUpdateCount;
        Alpha = Math.Clamp(alpha, 0f, 1f);
    }

    /// <summary>
    /// Gets the total active gameplay time elapsed since execution started, excluding paused and suspended durations.
    /// </summary>
    public TimeSpan TotalGameTime { get; }

    /// <summary>
    /// Gets the gameplay time elapsed for the current update or draw step.
    /// </summary>
    public TimeSpan ElapsedGameTime { get; }

    /// <summary>
    /// Gets a value indicating whether the current callback is a fixed-timestep update.
    /// </summary>
    public bool IsFixedTimeStep { get; }

    /// <summary>
    /// Gets a value indicating whether the current frame exceeded <see cref="GameRuntimeOptions.MaxElapsedTime"/>
    /// or reached <see cref="GameRuntimeOptions.MaxFixedUpdatesPerFrame"/>.
    /// </summary>
    public bool IsRunningSlowly { get; }

    /// <summary>
    /// Gets the monotonically increasing variable-update frame index.
    /// </summary>
    public long FrameCount { get; }

    /// <summary>
    /// Gets the monotonically increasing fixed-update step count.
    /// </summary>
    public long FixedUpdateCount { get; }

    /// <summary>
    /// Gets the normalized fixed-timestep accumulator remainder in the range [0, 1] for optional render interpolation.
    /// </summary>
    public float Alpha { get; }

    /// <summary>
    /// Gets <see cref="TotalGameTime"/> expressed in seconds.
    /// </summary>
    public double TotalSeconds => TotalGameTime.TotalSeconds;

    /// <summary>
    /// Gets <see cref="ElapsedGameTime"/> expressed in seconds.
    /// </summary>
    public double ElapsedSeconds => ElapsedGameTime.TotalSeconds;

    /// <summary>
    /// Gets <see cref="ElapsedGameTime"/> expressed in milliseconds.
    /// </summary>
    public double ElapsedMilliseconds => ElapsedGameTime.TotalMilliseconds;
}
