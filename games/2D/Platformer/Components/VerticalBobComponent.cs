using Orbit.Engine;

namespace Platformer.Components;

/// <summary>
/// Composable 2D behavior component that applies deterministic sinusoidal vertical oscillation to collectible objects.
/// </summary>
public sealed class VerticalBobComponent : GameComponent<GameObject>
{
    private readonly float amplitudePixels;
    private readonly float frequencyRadians;
    private readonly float phaseOffset;
    private double accumulatedSeconds;

    public VerticalBobComponent(float amplitudePixels = 6f, float frequencyRadians = 3.5f, float phaseOffset = 0f)
    {
        this.amplitudePixels = amplitudePixels;
        this.frequencyRadians = frequencyRadians;
        this.phaseOffset = phaseOffset;
    }

    public float CurrentOffsetY { get; private set; }

    protected override void OnDeactivated()
    {
        CurrentOffsetY = 0f;
    }

    protected override void Update(GameTime gameTime)
    {
        accumulatedSeconds += gameTime.ElapsedSeconds;
        CurrentOffsetY = MathF.Sin((float)(accumulatedSeconds * frequencyRadians) + phaseOffset) * amplitudePixels;
    }
}
