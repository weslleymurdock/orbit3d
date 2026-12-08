using Orbit.Engine;

namespace Orbit3D.Engine;

/// <summary>
/// Backend-neutral <see cref="GameComponent{TOwner}"/> that evaluates skeletal animation clips for a <see cref="Node3D"/>
/// during <see cref="Scene3D"/> updates without coupling animation playback to a graphics backend.
/// </summary>
public sealed class SkeletalAnimationComponent : GameComponent<Node3D>
{
    /// <summary>
    /// Initializes a new instance of the <see cref="SkeletalAnimationComponent"/> class.
    /// </summary>
    /// <param name="evaluator">The backend-neutral skeletal animation evaluator owned or driven by this component.</param>
    public SkeletalAnimationComponent(AnimationEvaluator evaluator)
    {
        ArgumentNullException.ThrowIfNull(evaluator);
        Evaluator = evaluator;
    }

    /// <summary>
    /// Initializes a new instance of the <see cref="SkeletalAnimationComponent"/> class for the supplied skeleton and clips.
    /// </summary>
    /// <param name="skeleton">Skeleton hierarchy and inverse-bind matrices.</param>
    /// <param name="clips">Animation clips available for playback.</param>
    public SkeletalAnimationComponent(Skeleton3D skeleton, IReadOnlyList<AnimationClip3D> clips)
        : this(new AnimationEvaluator(skeleton, clips))
    {
    }

    /// <summary>
    /// Gets the underlying backend-neutral skeletal animation evaluator.
    /// </summary>
    public AnimationEvaluator Evaluator { get; }

    /// <summary>
    /// Gets the total number of variable update evaluations executed while this component was active and enabled.
    /// </summary>
    public long EvaluationCount { get; private set; }

    /// <inheritdoc />
    protected override void Update(GameTime gameTime)
    {
        EvaluationCount++;
        Evaluator.Update(gameTime.ElapsedSeconds);
    }
}
