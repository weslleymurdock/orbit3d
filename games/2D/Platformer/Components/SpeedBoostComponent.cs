using Orbit.Engine;
using Platformer.GameObjects;

namespace Platformer.Components;

/// <summary>
/// Runtime-attachable component that increases <see cref="PinkMan"/> horizontal movement speed while attached and enabled.
/// </summary>
public sealed class SpeedBoostComponent : GameComponent<PinkMan>
{
    public SpeedBoostComponent(double multiplier = 1.75)
    {
        if (multiplier <= 0)
            throw new ArgumentOutOfRangeException(nameof(multiplier));

        Multiplier = multiplier;
    }

    public double Multiplier { get; }

    public long ActiveFrames { get; private set; }

    protected override void Update(GameTime gameTime)
    {
        ActiveFrames++;
    }
}
