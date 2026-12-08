#nullable enable

using System.Diagnostics;

namespace Orbit.Engine;

/// <summary>
/// Provides a monotonic time source for the game runtime.
/// </summary>
public interface IGameClock
{
    /// <summary>
    /// Gets the current monotonic elapsed time relative to the clock's origin.
    /// </summary>
    TimeSpan CurrentTime { get; }
}

/// <summary>
/// High-resolution monotonic game clock backed by <see cref="Stopwatch"/>.
/// </summary>
public sealed class SystemGameClock : IGameClock
{
    private readonly long originTimestamp = Stopwatch.GetTimestamp();

    /// <summary>
    /// Gets a shared process-wide monotonic <see cref="SystemGameClock"/> instance.
    /// </summary>
    public static SystemGameClock Instance { get; } = new();

    /// <summary>
    /// Initializes a new instance of the <see cref="SystemGameClock"/> class.
    /// </summary>
    public SystemGameClock()
    {
    }

    /// <inheritdoc />
    public TimeSpan CurrentTime => Stopwatch.GetElapsedTime(originTimestamp);
}
